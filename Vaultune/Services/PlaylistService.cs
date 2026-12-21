using System.Diagnostics;
using System.Text.Json;
using Jellyfin.Plugin.Vaultune.Storage;

namespace Jellyfin.Plugin.Vaultune.Services;

public sealed record TrackInfo(string Id,string Title,string Artist,string? Album,int Position);
public sealed record PlaylistSnapshot(string Name,IReadOnlyList<TrackInfo> Tracks);
public sealed record TrackDiff(IReadOnlyList<TrackInfo> Added,IReadOnlyList<TrackInfo> Removed,IReadOnlyList<TrackInfo> ChangedMetadata);

public static class PlaylistDiff
{
    public static TrackDiff Compare(PlaylistSnapshot previous,PlaylistSnapshot current)
    {
        var oldIds=previous.Tracks.Select(t=>t.Id).ToHashSet(StringComparer.Ordinal);
        var newIds=current.Tracks.Select(t=>t.Id).ToHashSet(StringComparer.Ordinal);
        var oldById=previous.Tracks.GroupBy(t=>t.Id,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.Ordinal);
        var changed=current.Tracks.Where(t=>oldById.TryGetValue(t.Id,out var old)&&(old.Title!=t.Title||old.Artist!=t.Artist||old.Album!=t.Album)).ToArray();
        return new(current.Tracks.Where(t=>!oldIds.Contains(t.Id)).ToArray(),previous.Tracks.Where(t=>!newIds.Contains(t.Id)).ToArray(),changed);
    }
}

public sealed class PlaylistService
{
    private readonly SemaphoreSlim _limit = new(2,2);
    private static readonly HashSet<string> YoutubeHosts=new(StringComparer.OrdinalIgnoreCase){"www.youtube.com","youtube.com","music.youtube.com","youtu.be"};
    private static readonly HashSet<string> SoundCloudHosts=new(StringComparer.OrdinalIgnoreCase){"soundcloud.com","www.soundcloud.com","m.soundcloud.com"};
    public static bool Supported(string service,string url)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length>0||uri.Port!=443)return false;
        return service switch
        {
            "YouTubeMusic"=>YoutubeHosts.Contains(uri.Host),
            "SoundCloud"=>SoundCloudHosts.Contains(uri.Host),
            _=>false
        };
    }
    public async Task<PlaylistSnapshot> FetchAsync(string service,string url,CancellationToken cancellationToken)
    {
        if(!Supported(service,url))throw new InvalidOperationException("Only public YouTube Music and SoundCloud URLs are supported for preview.");
        await _limit.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
        return await FetchLimitedAsync(service,url,cancellationToken).ConfigureAwait(false);
        }
        finally {_limit.Release();}
    }
    private static async Task<PlaylistSnapshot> FetchLimitedAsync(string service,string url,CancellationToken cancellationToken)
    {
        var start=new ProcessStartInfo("yt-dlp") {RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        foreach(var argument in new[]{"--flat-playlist","--dump-single-json","--no-warnings","--no-playlist-reverse","--skip-download","--ignore-config","--socket-timeout","15","--playlist-end","1001","--",url})start.ArgumentList.Add(argument);
        using var process=new Process {StartInfo=start};
        try {if(!process.Start())throw new InvalidOperationException("yt-dlp could not be started.");}
        catch(System.ComponentModel.Win32Exception){throw new InvalidOperationException("yt-dlp is missing on the Jellyfin server.");}
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var stdout=process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr=process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output=await stdout.ConfigureAwait(false);
            _=await stderr.ConfigureAwait(false);
            if(process.ExitCode!=0)throw new InvalidOperationException("The playlist could not be read. Check its public URL and server tool configuration.");
            if(output.Length>16_000_000)throw new InvalidOperationException("Playlist metadata is too large to preview safely.");
            JsonDocument doc;
            try {doc=JsonDocument.Parse(output);}
            catch(JsonException){throw new InvalidOperationException("The playlist service returned unreadable metadata.");}
            using (doc)
            {
            var root=doc.RootElement;
            var title=Get(root,"title")??"Playlist";
            var entries=root.TryGetProperty("entries",out var list)&&list.ValueKind==JsonValueKind.Array?list.EnumerateArray().ToArray():new[]{root};
            if(entries.Length>1000)throw new InvalidOperationException("Playlist contains more than 1000 entries; this version refuses to silently truncate it.");
            var tracks=new List<TrackInfo>();
            var position=0;
            foreach(var entry in entries)
            {
                position++;
                if(entry.ValueKind!=JsonValueKind.Object)continue;
                var id=service=="SoundCloud"?(Get(entry,"url")??Get(entry,"webpage_url")??Get(entry,"id")):(Get(entry,"id")??Get(entry,"url"));
                if(string.IsNullOrWhiteSpace(id))continue;
                tracks.Add(new TrackInfo(id,Get(entry,"title")??"Unknown title",Get(entry,"artist")??Get(entry,"uploader")??"Unknown artist",Get(entry,"album"),position));
            }
            return new PlaylistSnapshot(title,tracks);
            }
        }
        catch(OperationCanceledException) when(!cancellationToken.IsCancellationRequested)
        {throw new InvalidOperationException("Playlist preview timed out after two minutes.");}
        finally
        {
            if(!process.HasExited)process.Kill(entireProcessTree:true);
        }
    }
    private static string? Get(JsonElement e,string name)=>e.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
}
