using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.Vaultune.Storage;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Vaultune.Services;

public sealed record ImportProgress(string Id,string SourceId,string UserId,string Status,int Total,int Completed,int Failed,string Message);

public sealed class ImportService
{
    private readonly VaultuneStore _store;
    private readonly PlaylistService _playlists;
    private readonly ITaskManager _tasks;
    private readonly ILogger<ImportService> _logger;
    private readonly ConcurrentDictionary<string,SemaphoreSlim> _userLocks=new();
    public ImportService(VaultuneStore store,PlaylistService playlists,ITaskManager tasks,ILogger<ImportService> logger)
    {_store=store;_playlists=playlists;_tasks=tasks;_logger=logger;}

    public ImportProgress? Status(string userId,string id)=>_store.Import(userId,id);

    public async Task<ImportProgress> RunAsync(SourceRecord source,string libraryRoot,CancellationToken cancellationToken,string? queuedJobId=null,PlaylistSnapshot? approvedSnapshot=null)
    {
        if(!PlaylistService.Supported(source.Service,source.Url))throw new InvalidOperationException("This service cannot be imported using the public playlist connector.");
        if(string.IsNullOrWhiteSpace(libraryRoot)||!Path.IsPathFullyQualified(libraryRoot)||Path.GetPathRoot(libraryRoot)==Path.GetFullPath(libraryRoot)||!Directory.Exists(libraryRoot))
            throw new InvalidOperationException("The administrator must configure an existing absolute music-library directory.");
        var gate=_userLocks.GetOrAdd(source.UserId,_=>new SemaphoreSlim(1,1));
        if(!await gate.WaitAsync(0,cancellationToken).ConfigureAwait(false))throw new InvalidOperationException("An import is already running for this user. Wait until it completes.");
        try
        {
            var snapshot=approvedSnapshot??await _playlists.FetchAsync(source.Service,source.Url,cancellationToken).ConfigureAwait(false);
            var config=Plugin.Instance!.Configuration;
            if(snapshot.Tracks.Count>config.MaxTracksPerPlaylist)throw new InvalidOperationException("Playlist exceeds the administrator's track limit.");
            var job=queuedJobId is null?_store.CreateImport(source,snapshot.Tracks.Count):_store.Import(source.UserId,queuedJobId)!;
            if(queuedJobId is not null)_store.SetImportTotal(job.Id,snapshot.Tracks.Count);
            var completed=0;var failed=0;
            try
            {
                foreach(var track in snapshot.Tracks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var currentConfig=Plugin.Instance!.Configuration;
                    var currentUser=currentConfig.Users.FirstOrDefault(u=>u.UserId==source.UserId);
                    if(!currentConfig.Enabled||!currentConfig.EnablePublicImports||currentUser?.Enabled!=true||currentUser.CanConfirm!=true||
                       !currentConfig.EnabledServices.Contains(source.Service)||!currentUser.Services.Contains(source.Service)||
                       _store.Source(source.UserId,source.Id) is null)
                        throw new InvalidOperationException("Import stopped because the source or user permission was revoked.");
                    var filename=SafeName(track.Artist)+" - "+SafeName(track.Title)+" - "+SafeName(track.Id);
                    var destination=Path.Combine(libraryRoot,"Vaultune",SafeName(source.Service),SafeName(source.Id));
                    Directory.CreateDirectory(destination);
                    var target=Path.Combine(destination,filename+".mp3");
                    var known=_store.ImportedFile(source.UserId,source.Service,track.Id);
                    var alreadyPresent=known is not null&&File.Exists(known)&&new FileInfo(known).Length>1024;
                    if(!alreadyPresent)
                    {
                        try
                        {
                            if(_store.ImportedTrackCount(source.UserId)>=config.MaxTracksPerUser)
                                throw new InvalidOperationException("The administrator's total imported-track quota has been reached.");
                            if(File.Exists(target))throw new InvalidOperationException("An untracked file already exists at the destination; refusing to adopt or overwrite it.");
                            await DownloadAsync(source,track,target,cancellationToken).ConfigureAwait(false);
                            if(!File.Exists(target)||new FileInfo(target).Length<=1024)
                                throw new InvalidOperationException("The track file is missing or invalid.");
                            _store.RecordImported(source.UserId,source.Service,track.Id,target);
                        }
                        catch(Exception e) when(e is not OperationCanceledException)
                        {
                            failed++;
                            _logger.LogWarning("Vaultune track import failed: {SourceId} {TrackId} {Error}",source.Id,track.Id,e.GetType().Name);
                        }
                    }
                    completed++;
                    _store.UpdateImport(job.Id,"running",completed,failed,failed>0?"Some tracks could not be downloaded":"Downloading");
                }
                var scan=_tasks.ScheduledTasks.FirstOrDefault(t=>t.ScheduledTask.Key=="RefreshLibrary");
                if(scan is not null)_tasks.QueueScheduledTask(scan.ScheduledTask,new TaskOptions());
                var status=failed==0?"done":"partial";
                _store.UpdateImport(job.Id,status,completed,failed,scan is null?"Library scan must be started by an administrator":"Library scan queued; verify imported items in Jellyfin");
                _store.Audit(source.UserId,"import_finished",source.Id,$"Tracks processed: {completed}; failed: {failed}");
                return _store.Import(source.UserId,job.Id)!;
            }
            catch(OperationCanceledException)
            {
                _store.UpdateImport(job.Id,"interrupted",completed,failed,"Import interrupted; retry to skip existing tracks");
                throw;
            }
            catch(Exception)
            {
                _store.UpdateImport(job.Id,"failed",completed,failed,"Import failed; retry after checking server logs");
                throw;
            }
        }
        finally {gate.Release();}
    }

    private static async Task DownloadAsync(SourceRecord source,TrackInfo track,string destination,CancellationToken cancellationToken)
    {
        var url=source.Service switch
        {
            "YouTubeMusic" when Regex.IsMatch(track.Id,"^[A-Za-z0-9_-]{11}$",RegexOptions.CultureInvariant)=>"https://www.youtube.com/watch?v="+track.Id,
            "SoundCloud" when Uri.TryCreate(track.Id,UriKind.Absolute,out _)&&PlaylistService.Supported("SoundCloud",track.Id)=>track.Id,
            _=>throw new InvalidOperationException("The track has no supported public download URL.")
        };
        var staging=Path.Combine(Path.GetDirectoryName(destination)!,".vaultune-"+Guid.NewGuid().ToString("N"));
        var raw=staging+".mp3";
        var tagged=staging+"-tagged.mp3";
        try
        {
            await RunToolAsync("yt-dlp",["--no-playlist","--ignore-config","--no-progress","--no-overwrites","--extract-audio","--audio-format","mp3","--audio-quality","0","--socket-timeout","20","--retries","2","--output",staging+".%(ext)s","--",url],TimeSpan.FromMinutes(10),cancellationToken).ConfigureAwait(false);
            if(!File.Exists(raw)||new FileInfo(raw).Length<1024)throw new InvalidOperationException("The downloader did not produce a valid audio file.");
            await RunToolAsync("ffmpeg",["-hide_banner","-loglevel","error","-nostdin","-n","-i",raw,"-map","0:a:0","-c:a","copy","-metadata","title="+track.Title,"-metadata","artist="+track.Artist,"-metadata","album="+(track.Album??"Unknown Album"),"-metadata","track="+track.Position.ToString(System.Globalization.CultureInfo.InvariantCulture),"-id3v2_version","3",tagged],TimeSpan.FromMinutes(2),cancellationToken).ConfigureAwait(false);
            if(!File.Exists(tagged)||new FileInfo(tagged).Length<1024)throw new InvalidOperationException("Audio metadata tagging failed.");
            var codec=await RunToolAsync("ffprobe",["-v","error","-select_streams","a:0","-show_entries","stream=codec_name","-of","default=noprint_wrappers=1:nokey=1",tagged],TimeSpan.FromSeconds(20),cancellationToken).ConfigureAwait(false);
            if(!codec.Contains("mp3",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Downloaded audio could not be verified as MP3.");
            File.Move(tagged,destination,overwrite:false);
        }
        finally
        {
            foreach(var file in new[]{raw,tagged,staging+".part",staging+".mp3.part",staging+".webm",staging+".m4a"})
            {
                try {if(File.Exists(file))File.Delete(file);}catch(IOException){}
            }
        }
    }

    private static async Task<string> RunToolAsync(string tool,IEnumerable<string> arguments,TimeSpan limit,CancellationToken cancellationToken)
    {
        var start=new ProcessStartInfo(tool){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in arguments)start.ArgumentList.Add(arg);
        using var process=new Process{StartInfo=start};
        try {if(!process.Start())throw new InvalidOperationException(tool+" could not be started.");}
        catch(System.ComponentModel.Win32Exception){throw new InvalidOperationException(tool+" is missing on the server.");}
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(limit);
        try
        {
            var stdout=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output=await stdout.ConfigureAwait(false);
            _=await stderr.ConfigureAwait(false);
            if(process.ExitCode!=0)throw new InvalidOperationException(tool+" failed; see the server administrator for details.");
            return output;
        }
        catch(OperationCanceledException) when(!cancellationToken.IsCancellationRequested)
        {throw new InvalidOperationException(tool+" timed out.");}
        finally {if(!process.HasExited)process.Kill(entireProcessTree:true);}
    }

    private static string SafeName(string value)
    {
        var sanitized=Regex.Replace(value,"[^A-Za-z0-9 _.-]","_").Trim(' ','.');
        return string.IsNullOrWhiteSpace(sanitized)?"unknown":sanitized[..Math.Min(64,sanitized.Length)];
    }
}
