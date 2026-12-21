using System.Security.Claims;
using System.Text.Json;
using Jellyfin.Plugin.Vaultune.Configuration;
using Jellyfin.Plugin.Vaultune.Storage;
using Jellyfin.Plugin.Vaultune.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;

namespace Jellyfin.Plugin.Vaultune.Api;

[ApiController]
[Authorize]
[Route("Vaultune")]
public sealed class VaultuneController : ControllerBase
{
    private readonly VaultuneStore _store;
    private readonly PlaylistService _playlists;
    private readonly ImportService _imports;
    private readonly ToolStatus _tools;
    private readonly AccountService _accounts;
    private readonly LibraryMatcher _matcher;
    public VaultuneController(VaultuneStore store,PlaylistService playlists,ImportService imports,ToolStatus tools,AccountService accounts,LibraryMatcher matcher) { _store=store;_playlists=playlists;_imports=imports;_tools=tools;_accounts=accounts;_matcher=matcher; }
    private string? UserId => User.FindFirst("Jellyfin-UserId")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private PluginConfiguration Config => Plugin.Instance!.Configuration;
    private UserSettings? Settings => UserId is { } id ? Config.Users.FirstOrDefault(s=>s.UserId==id) : null;
    private IActionResult Error(string message,string code,int status=400) => StatusCode(status,new {ok=false,error=message,code});
    private bool Allowed => Config.Enabled && Settings?.Enabled==true;
    private bool ServiceAllowed(string service) => Config.EnabledServices.Contains(service,StringComparer.OrdinalIgnoreCase) && (Settings?.Services.Contains(service,StringComparer.OrdinalIgnoreCase)??false);
    [HttpGet("Status")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        if(UserId is null)return Error("Jellyfin identity unavailable","NO_IDENTITY",401);
        var checks=await _tools.CheckAsync(cancellationToken).ConfigureAwait(false);
        var reasons=ImportBlockers(checks);
        return Ok(new{ok=true,data=new{enabled=Allowed,services=Allowed?Config.EnabledServices.Where(ServiceAllowed):Array.Empty<string>(),confirmationRequired=true,publicPlaylistImportAvailable=reasons.Count==0,accountImportsAvailable=false,importBlockers=reasons,tools=checks}});
    }
    private List<string> ImportBlockers(IReadOnlyList<ToolAvailability> tools)
    {
        var reasons=new List<string>();
        if(!Allowed)reasons.Add("Vaultune is not enabled for this Jellyfin user.");
        if(!Config.EnablePublicImports)reasons.Add("The administrator has not enabled public-playlist imports.");
        if(Settings?.CanConfirm!=true)reasons.Add("This user cannot confirm imports.");
        if(string.IsNullOrWhiteSpace(Config.DefaultLibraryPath)||!Path.IsPathFullyQualified(Config.DefaultLibraryPath)||Path.GetPathRoot(Config.DefaultLibraryPath)==Path.GetFullPath(Config.DefaultLibraryPath)||!Directory.Exists(Config.DefaultLibraryPath))
            reasons.Add("Configure an existing absolute music-library directory.");
        foreach(var name in new[]{"yt-dlp","ffmpeg","ffprobe"})
            if(!tools.Any(t=>t.Name==name&&t.Available))reasons.Add(name+" is missing or failed its version check.");
        return reasons;
    }
    private async Task<IActionResult?> CheckImportReady(CancellationToken cancellationToken)
    {
        var tools=await _tools.CheckAsync(cancellationToken).ConfigureAwait(false);
        var reasons=ImportBlockers(tools);
        return reasons.Count==0?null:Error(string.Join(" ",reasons),"IMPORT_NOT_READY",503);
    }
    public sealed record PublicPreviewRequest(string Service,string Url);
    [HttpPost("PreviewPublic")]
    public async Task<IActionResult> PreviewPublic([FromBody] PublicPreviewRequest request,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null)return Error("Not permitted","FORBIDDEN",403);
        if(!ServiceAllowed(request.Service)||!PlaylistService.Supported(request.Service,request.Url))
            return Error("Only enabled public YouTube Music and SoundCloud playlists are supported","SERVICE_UNAVAILABLE",403);
        try
        {
            var snapshot=await _playlists.FetchAsync(request.Service,request.Url,cancellationToken).ConfigureAwait(false);
            return Ok(new{ok=true,data=new{snapshot.Name,tracks=snapshot.Tracks,trackCount=snapshot.Tracks.Count}});
        }
        catch(InvalidOperationException e){return Error(e.Message,"PREVIEW_UNAVAILABLE",503);}
    }
    [HttpGet("Sources")]
    public IActionResult Sources() => !Allowed || UserId is null ? Error("Vaultune is not enabled for this account","NOT_ENABLED",403) : Ok(new {ok=true,data=_store.Sources(UserId)});
    public sealed record CreateSource(string Service,string ExternalId,string Url,string Name,string Mode);
    [HttpPost("Sources")]
    public IActionResult Create([FromBody] CreateSource request)
    {
        if(!Allowed || UserId is null || Settings?.CanAddSources!=true)return Error("Source creation is not permitted","FORBIDDEN",403);
        if(string.IsNullOrWhiteSpace(request.Service)||!ServiceAllowed(request.Service))return Error("Service is not enabled","SERVICE_DISABLED",403);
        if(request.Mode is not ("once" or "ongoing"))return Error("Choose once or ongoing","INVALID_MODE");
        if(request.Mode=="ongoing" && (!Config.AllowAutoSync || Settings.CanAutoSync!=true))return Error("Ongoing sync is disabled","SYNC_DISABLED",403);
        if(string.IsNullOrWhiteSpace(request.ExternalId)||request.ExternalId.Length>256 || string.IsNullOrWhiteSpace(request.Name)||request.Name.Length>256)return Error("Source name or ID is invalid","INVALID_SOURCE");
        if(!Uri.TryCreate(request.Url,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length>0||request.Url.Length>2048)return Error("Use a public HTTPS source URL without credentials","INVALID_URL");
        var accountSource=request.Service is "Spotify" or "AppleMusic";
        if(accountSource)
        {
            if(!_accounts.Accounts(UserId).Any(a=>a.Service==request.Service))return Error("Connect the account before linking its playlist","ACCOUNT_REQUIRED",403);
            var valid=request.Service=="Spotify"
                ?uri.Host.Equals("open.spotify.com",StringComparison.OrdinalIgnoreCase)&&uri.AbsolutePath.TrimEnd('/').Equals("/playlist/"+request.ExternalId,StringComparison.Ordinal)
                :uri.Host.Equals("music.apple.com",StringComparison.OrdinalIgnoreCase)&&uri.AbsolutePath.TrimEnd('/').Equals("/library/playlist/"+Uri.EscapeDataString(request.ExternalId),StringComparison.Ordinal);
            if(!valid)return Error("Account playlist URL and ID do not match the expected service format","INVALID_SOURCE_URL");
        }
        else if(!PlaylistService.Supported(request.Service,request.Url))
            return Error("Only supported public playlists can be linked","SERVICE_UNAVAILABLE");
        if(_store.Sources(UserId).Count >= Math.Max(0,Settings.MaxSources??Config.MaxSourcesPerUser))return Error("Source quota reached","QUOTA_EXCEEDED");
        try {var source=_store.AddSource(UserId,request.Service,request.ExternalId,request.Url,request.Name,request.Mode);return Ok(new {ok=true,data=source});}
        catch(SqliteException e) when(e.SqliteErrorCode==19){return Error("Source is already linked","DUPLICATE_SOURCE",409);}
    }
    [HttpDelete("Sources/{id}")]
    public IActionResult Delete(string id) => !Allowed||UserId is null?Error("Not permitted","FORBIDDEN",403):_store.RemoveSource(UserId,id)?Ok(new{ok=true,data=new{removed=true,libraryUntouched=true}}):Error("Source not found","NOT_FOUND",404);
    public sealed record ModeRequest(string Mode);
    [HttpPatch("Sources/{id}/Mode")]
    public IActionResult ChangeMode(string id,[FromBody] ModeRequest request)
    {
        if(!Allowed||UserId is null)return Error("Not permitted","FORBIDDEN",403);
        if(request.Mode is not ("once" or "ongoing"))return Error("Choose once or ongoing","INVALID_MODE");
        if(request.Mode=="ongoing"&&(!Config.AllowAutoSync||Settings?.CanAutoSync!=true))
            return Error("Ongoing monitoring is disabled","SYNC_DISABLED",403);
        if(_store.Source(UserId,id) is null)return Error("Source not found","NOT_FOUND",404);
        var changed=_store.ChangeMode(UserId,id,request.Mode);
        return Ok(new{ok=true,data=new{changed,mode=request.Mode,libraryModified=false}});
    }
    [HttpGet("PendingUpdates")]
    public IActionResult Pending() => !Allowed||UserId is null?Error("Not permitted","FORBIDDEN",403):Ok(new{ok=true,data=_store.Pending(UserId)});
    [HttpPost("PendingUpdates/{id}/Reject")]
    public IActionResult Reject(string id) => !Allowed||UserId is null||Settings?.CanConfirm!=true?Error("Not permitted","FORBIDDEN",403):_store.Reject(UserId,id)?Ok(new{ok=true,data=new{rejected=true}}):Error("Pending update not found","NOT_FOUND",404);
    [HttpPost("PendingUpdates/{id}/Confirm")]
    public async Task<IActionResult> Confirm(string id,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null||Settings?.CanConfirm!=true)return Error("Not permitted","FORBIDDEN",403);
        var pending=_store.PendingItem(UserId,id);
        if(pending is null)return Error("Pending update not found","NOT_FOUND",404);
        var source=_store.Source(UserId,pending.SourceId);
        if(source is null||!ServiceAllowed(source.Service))return Error("Source is unavailable","SOURCE_UNAVAILABLE",403);
        using var diff=JsonDocument.Parse(pending.DiffJson);
        if(!diff.RootElement.TryGetProperty("newState",out var state))return Error("Pending update is invalid","INVALID_DIFF");
        var snapshot=state.Deserialize<PlaylistSnapshot>();
        if(snapshot is null)return Error("Pending update is invalid","INVALID_DIFF");
        if(!PlaylistService.Supported(source.Service,source.Url))return Error("Source cannot be imported","SERVICE_UNAVAILABLE",503);
        PlaylistSnapshot latest;
        try {latest=await _playlists.FetchAsync(source.Service,source.Url,cancellationToken).ConfigureAwait(false);}
        catch(InvalidOperationException e){return Error(e.Message,"SOURCE_CHECK_FAILED",503);}
        if(!snapshot.Tracks.Select(t=>t.Id).SequenceEqual(latest.Tracks.Select(t=>t.Id),StringComparer.Ordinal))
            return Error("The source changed after this update was detected. Refresh and review again before confirming.","STALE_PENDING_UPDATE",409);
        var blocked=await CheckImportReady(cancellationToken).ConfigureAwait(false);
        if(blocked is not null)return blocked;
        try
        {
            var progress=await _imports.RunAsync(source,Config.DefaultLibraryPath,cancellationToken).ConfigureAwait(false);
            if(progress.Status!="done")return Error("Some tracks failed. Pending update remains for retry","IMPORT_PARTIAL",409);
            if(!_store.ConfirmPending(UserId,id,source.Id,snapshot))return Error("Update was already processed","ALREADY_PROCESSED",409);
            return Ok(new{ok=true,data=new{confirmed=true,import=progress,removedTracksKept=true}});
        }
        catch(InvalidOperationException e){return Error(e.Message,"IMPORT_UNAVAILABLE",503);}
    }
    [HttpGet("History")]
    public IActionResult History() => !Allowed||UserId is null?Error("Not permitted","FORBIDDEN",403):Ok(new{ok=true,data=_store.History(UserId)});
    [HttpPost("Sources/{id}/Preview")]
    public async Task<IActionResult> Preview(string id,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null)return Error("Not permitted","FORBIDDEN",403);
        var source=_store.Source(UserId,id);
        if(source is null)return Error("Source not found","NOT_FOUND",404);
        try
        {
            var snapshot=source.Service is "Spotify" or "AppleMusic"
                ?await _accounts.TracksAsync(UserId,source.Service,source.ExternalId,cancellationToken).ConfigureAwait(false)
                :await _playlists.FetchAsync(source.Service,source.Url,cancellationToken).ConfigureAwait(false);
            return Ok(new{ok=true,data=new{snapshot.Name,tracks=snapshot.Tracks,trackCount=snapshot.Tracks.Count,publicPlaylistImportAvailable=Config.EnablePublicImports&&PlaylistService.Supported(source.Service,source.Url)}});
        }
        catch(InvalidOperationException e){return Error(e.Message,"PREVIEW_UNAVAILABLE",503);}
    }
    [HttpPost("Sources/{id}/Import")]
    public async Task<IActionResult> Import(string id,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null||Settings?.CanConfirm!=true)return Error("Import confirmation is not permitted","FORBIDDEN",403);
        var source=_store.Source(UserId,id);
        if(source is null)return Error("Source not found","NOT_FOUND",404);
        if(!ServiceAllowed(source.Service))return Error("Service is disabled","SERVICE_DISABLED",403);
        if(!PlaylistService.Supported(source.Service,source.Url))return Error("This service is not supported for public imports","SERVICE_UNAVAILABLE",503);
        var blocked=await CheckImportReady(cancellationToken).ConfigureAwait(false);
        if(blocked is not null)return blocked;
        try
        {
            var snapshot=await _playlists.FetchAsync(source.Service,source.Url,cancellationToken).ConfigureAwait(false);
            if(snapshot.Tracks.Count>Config.MaxTracksPerPlaylist)return Error("Playlist exceeds the configured track limit","QUOTA_EXCEEDED");
            var progress=_store.QueueImport(source,snapshot);
            return Accepted(new{ok=true,data=progress});
        }
        catch(InvalidOperationException e){return Error(e.Message,"IMPORT_UNAVAILABLE",503);}
    }
    [HttpGet("Imports")]
    public IActionResult Imports()
    {
        if(!Allowed||UserId is null)return Error("Not permitted","FORBIDDEN",403);
        return Ok(new{ok=true,data=_store.Imports(UserId)});
    }
    [HttpGet("Imports/{id}")]
    public IActionResult ImportStatus(string id)
    {
        if(!Allowed||UserId is null)return Error("Not permitted","FORBIDDEN",403);
        var item=_imports.Status(UserId,id);
        return item is null?Error("Import not found","NOT_FOUND",404):Ok(new{ok=true,data=item});
    }
    [HttpPost("Sources/{id}/Refresh")]
    public async Task<IActionResult> Refresh(string id,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null)return Error("Not permitted","FORBIDDEN",403);
        var source=_store.Source(UserId,id);
        if(source is null)return Error("Source not found","NOT_FOUND",404);
        if(source.Mode!="ongoing")return Error("This source is one-time only","NOT_ONGOING");
        try
        {
            var snapshot=source.Service is "Spotify" or "AppleMusic"
                ?await _accounts.TracksAsync(UserId,source.Service,source.ExternalId,cancellationToken).ConfigureAwait(false)
                :await _playlists.FetchAsync(source.Service,source.Url,cancellationToken).ConfigureAwait(false);
            var diff=_store.RecordCheck(source,snapshot);
            return Ok(new{ok=true,data=new{initialBaseline=diff is null,added=diff?.Added.Count??0,removed=diff?.Removed.Count??0,changedMetadata=diff?.ChangedMetadata.Count??0,applied=false}});
        }
        catch(InvalidOperationException e){return Error(e.Message,"REFRESH_UNAVAILABLE",503);}
    }
    [HttpGet("Accounts")]
    public IActionResult Accounts()=>!Allowed||UserId is null?Error("Not permitted","FORBIDDEN",403):Ok(new{ok=true,data=_accounts.Accounts(UserId)});
    [HttpPost("Accounts/Spotify/Connect")]
    public async Task<IActionResult> ConnectSpotify(CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null||!ServiceAllowed("Spotify"))return Error("Spotify is not enabled for this user","SERVICE_DISABLED",403);
        try
        {
            var (url,_)=await _accounts.BeginSpotifyAsync(UserId,Config.SpotifyClientId,Config.SpotifyRedirectUri,cancellationToken).ConfigureAwait(false);
            return Ok(new{ok=true,data=new{authorizationUrl=url}});
        }
        catch(InvalidOperationException e){return Error(e.Message,"SPOTIFY_NOT_CONFIGURED");}
    }
    [AllowAnonymous]
    [HttpGet("Accounts/Spotify/Callback")]
    public async Task<IActionResult> SpotifyCallback([FromQuery]string? code,[FromQuery]string? state,[FromQuery]string? error,CancellationToken cancellationToken)
    {
        if(error is not null||string.IsNullOrWhiteSpace(code)||string.IsNullOrWhiteSpace(state))
            return Content("Spotify authorization was cancelled or rejected. Return to Jellyfin and retry.","text/plain");
        try
        {
            await _accounts.CompleteSpotifyAsync(state,code,Config.SpotifyClientId,Config.SpotifyRedirectUri,cancellationToken).ConfigureAwait(false);
            Response.Headers.CacheControl="no-store";
            return Content("Spotify connected. Close this window and return to Vaultune.","text/plain");
        }
        catch(Exception){return Content("Spotify connection failed. Return to Vaultune and try again.","text/plain");}
    }
    public sealed record AppleConnection(string DeveloperToken,string MusicUserToken);
    [HttpPost("Accounts/AppleMusic/Connect")]
    public async Task<IActionResult> ConnectApple([FromBody] AppleConnection request,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null||!ServiceAllowed("AppleMusic"))return Error("Apple Music is not enabled for this user","SERVICE_DISABLED",403);
        try
        {
            await _accounts.ConnectAppleAsync(UserId,request.DeveloperToken,request.MusicUserToken,cancellationToken).ConfigureAwait(false);
            return Ok(new{ok=true,data=new{connected=true}});
        }
        catch(InvalidOperationException e){return Error(e.Message,"APPLE_CONNECTION_FAILED");}
    }
    [HttpDelete("Accounts/{service}")]
    public IActionResult Disconnect(string service)
    {
        if(!Allowed||UserId is null)return Error("Not permitted","FORBIDDEN",403);
        if(service is not ("Spotify" or "AppleMusic"))return Error("Unknown account service","INVALID_SERVICE");
        _accounts.Disconnect(UserId,service);
        return Ok(new{ok=true,data=new{disconnected=true,importedMusicKept=true}});
    }
    [HttpGet("Accounts/{service}/Playlists")]
    public async Task<IActionResult> AccountPlaylists(string service,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null||!ServiceAllowed(service))return Error("Service is not enabled","SERVICE_DISABLED",403);
        try{return Ok(new{ok=true,data=await _accounts.PlaylistsAsync(UserId,service,cancellationToken).ConfigureAwait(false)});}
        catch(InvalidOperationException e){return Error(e.Message,"PLAYLISTS_UNAVAILABLE",503);}
    }
    [HttpGet("Accounts/{service}/Playlists/{playlistId}/Matches")]
    public async Task<IActionResult> AccountMatches(string service,string playlistId,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null||!ServiceAllowed(service))return Error("Service is not enabled","SERVICE_DISABLED",403);
        try
        {
            var snapshot=await _accounts.TracksAsync(UserId,service,playlistId,cancellationToken).ConfigureAwait(false);
            var matches=_matcher.Match(snapshot.Tracks);
            return Ok(new{ok=true,data=new{total=matches.Count,matched=matches.Count(m=>m.JellyfinItemId is not null),tracks=matches,libraryModified=false}});
        }
        catch(InvalidOperationException e){return Error(e.Message,"MATCH_UNAVAILABLE",503);}
    }
    [HttpGet("Accounts/{service}/Playlists/{playlistId}/Tracks")]
    public async Task<IActionResult> AccountTracks(string service,string playlistId,CancellationToken cancellationToken)
    {
        if(!Allowed||UserId is null||!ServiceAllowed(service))return Error("Service is not enabled","SERVICE_DISABLED",403);
        try{return Ok(new{ok=true,data=await _accounts.TracksAsync(UserId,service,playlistId,cancellationToken).ConfigureAwait(false)});}
        catch(InvalidOperationException e){return Error(e.Message,"TRACKS_UNAVAILABLE",503);}
    }

}

[ApiController]
[Authorize(Policy="RequiresElevation")]
[Route("Vaultune/Admin")]
public sealed class VaultuneAdminController : ControllerBase
{
    private readonly VaultuneStore _store;
    private readonly ToolStatus _tools;
    private readonly PlaylistService _playlists;
    public VaultuneAdminController(VaultuneStore store,ToolStatus tools,PlaylistService playlists){_store=store;_tools=tools;_playlists=playlists;}
    private PluginConfiguration Config => Plugin.Instance!.Configuration;
    [HttpGet("Config")]
    public IActionResult GetConfig()=>Ok(new{ok=true,data=Config});
    [HttpPut("Config")]
    public IActionResult PutConfig([FromBody] PluginConfiguration value)
    {
        if(string.IsNullOrWhiteSpace(value.DefaultLibraryPath)||!Path.IsPathFullyQualified(value.DefaultLibraryPath))return BadRequest(new{ok=false,error="An absolute library directory is required",code="INVALID_LIBRARY_PATH"});
        if(value.MaxSourcesPerUser<0||value.MaxSourcesPerUser>100000||value.MaxTracksPerPlaylist<0||value.MaxTracksPerUser<0||value.CheckIntervalHours<1||value.HistoryRetentionDays<1)return BadRequest(new{ok=false,error="Invalid quota or interval",code="INVALID_CONFIG"});
        var allowed=new[]{"Spotify","AppleMusic","YouTubeMusic","SoundCloud"};
        if(value.EnabledServices is null||value.Users is null||value.EnabledServices.Except(allowed,StringComparer.OrdinalIgnoreCase).Any())return BadRequest(new{ok=false,error="Unknown service",code="INVALID_SERVICE"});
        if(value.RemovalBehavior is not ("keep" or "local" or "move" or "delete"))return BadRequest(new{ok=false,error="Invalid removal behavior",code="INVALID_CONFIG"});
        Plugin.Instance!.UpdateConfiguration(value);
        return Ok(new{ok=true,data=new{saved=true}});
    }
    [HttpPost("Users/{id}/Sources")]
    public IActionResult AddUserSource(string id,[FromBody] VaultuneController.CreateSource request)
    {
        if(!Guid.TryParse(id,out _))return BadRequest(new{ok=false,error="Invalid user ID",code="INVALID_USER"});
        var settings=Config.Users.FirstOrDefault(s=>string.Equals(s.UserId,id,StringComparison.OrdinalIgnoreCase));
        if(settings is null||!settings.Enabled)return StatusCode(403,new{ok=false,error="Vaultune is not enabled for this user",code="NOT_ENABLED"});
        if(!Config.EnabledServices.Contains(request.Service,StringComparer.OrdinalIgnoreCase)||!settings.Services.Contains(request.Service,StringComparer.OrdinalIgnoreCase))
            return StatusCode(403,new{ok=false,error="Service is disabled for this user",code="SERVICE_DISABLED"});
        if(request.Mode is not ("once" or "ongoing")||request.Mode=="ongoing"&&(!Config.AllowAutoSync||!settings.CanAutoSync))
            return BadRequest(new{ok=false,error="Source mode is not permitted",code="INVALID_MODE"});
        if(string.IsNullOrWhiteSpace(request.Name)||request.Name.Length>256||string.IsNullOrWhiteSpace(request.ExternalId)||request.ExternalId.Length>256||string.IsNullOrWhiteSpace(request.Url)||request.Url.Length>2048||
           !(PlaylistService.Supported(request.Service,request.Url)||request.Service is "Spotify" or "AppleMusic"))
            return BadRequest(new{ok=false,error="Only public YouTube Music and SoundCloud playlist URLs are supported",code="INVALID_SOURCE"});
        if(_store.Sources(id).Count>=Math.Max(0,settings.MaxSources??Config.MaxSourcesPerUser))
            return BadRequest(new{ok=false,error="Source quota reached",code="QUOTA_EXCEEDED"});
        try{return Ok(new{ok=true,data=_store.AddSource(id,request.Service,request.ExternalId,request.Url,request.Name,request.Mode)});}
        catch(SqliteException e) when(e.SqliteErrorCode==19){return Conflict(new{ok=false,error="Source already linked",code="DUPLICATE_SOURCE"});}
    }
    [HttpPost("Users/{id}/Check")]
    public async Task<IActionResult> CheckUser(string id,CancellationToken cancellationToken)
    {
        if(!Guid.TryParse(id,out _))return BadRequest(new{ok=false,error="Invalid user ID",code="INVALID_USER"});
        var checkedCount=0;var changedCount=0;var errors=0;
        foreach(var source in _store.Sources(id).Where(s=>s.Mode=="ongoing"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(!PlaylistService.Supported(source.Service,source.Url))continue;
            try
            {
                var snapshot=await _playlists.FetchAsync(source.Service,source.Url,cancellationToken).ConfigureAwait(false);
                var diff=_store.RecordCheck(source,snapshot);
                checkedCount++;
                if(diff is not null&&(diff.Added.Count>0||diff.Removed.Count>0||diff.ChangedMetadata.Count>0))changedCount++;
            }
            catch(InvalidOperationException){errors++;}
        }
        return Ok(new{ok=true,data=new{checkedSources=checkedCount,changedSources=changedCount,errors,libraryModified=false}});
    }
    [HttpGet("PendingUpdates")]
    public IActionResult AllPending([FromQuery]string? userId)
    {
        if(userId is not null&&!Guid.TryParse(userId,out _))return BadRequest(new{ok=false,error="Invalid user ID",code="INVALID_USER"});
        var updates=userId is null?Config.Users.SelectMany(u=>_store.Pending(u.UserId)).ToArray():_store.Pending(userId).ToArray();
        return Ok(new{ok=true,data=updates});
    }
    [HttpPost("Users/{id}/PendingUpdates/{pendingId}/Reject")]
    public IActionResult RejectForUser(string id,string pendingId)
    {
        if(!Guid.TryParse(id,out _))return BadRequest(new{ok=false,error="Invalid user ID",code="INVALID_USER"});
        return _store.Reject(id,pendingId)?Ok(new{ok=true,data=new{rejected=true,libraryModified=false}}):NotFound(new{ok=false,error="Pending update not found",code="NOT_FOUND"});
    }
    [HttpGet("History")]
    public IActionResult History([FromQuery]string? userId)=>Ok(new{ok=true,data=_store.History(userId)});
    [HttpPost("Users/{id}/Reset")]
    public IActionResult Reset(string id){_store.Reset(id);return Ok(new{ok=true,data=new{reset=true,libraryUntouched=true}});}
    [HttpGet("Status")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        var tools=await _tools.CheckAsync(cancellationToken).ConfigureAwait(false);
        var pathReady=!string.IsNullOrWhiteSpace(Config.DefaultLibraryPath)&&Path.IsPathFullyQualified(Config.DefaultLibraryPath)&&Directory.Exists(Config.DefaultLibraryPath);
        var binariesReady=new[]{"yt-dlp","ffmpeg","ffprobe"}.All(name=>tools.Any(t=>t.Name==name&&t.Available));
        return Ok(new{ok=true,data=new{publicPlaylistImportAvailable=Config.Enabled&&Config.EnablePublicImports&&pathReady&&binariesReady,accountImportsAvailable=false,pathReady,tools,note="Imports require an existing writable music library, yt-dlp, ffmpeg and ffprobe. Spotify and Apple Music support metadata-only connections; protected-audio imports are unavailable."}});
    }
    [HttpGet("Overview")]
    public IActionResult Overview()
    {
        var counts=_store.Overview();
        return Ok(new{ok=true,data=new{sources=counts.Sources,pendingUpdates=counts.Pending,historyEntries=counts.History,activeImports=0,publicPlaylistImportEnabled=Config.EnablePublicImports,accountImportsAvailable=false}});
    }
    [HttpGet("Users")]
    public IActionResult Users()=>Ok(new{ok=true,data=Config.Users});
    [HttpPut("Users/{id}/Settings")]
    public IActionResult UpdateUser(string id,[FromBody] UserSettings settings)
    {
        if(!Guid.TryParse(id,out _)||!string.Equals(id,settings.UserId,StringComparison.OrdinalIgnoreCase))
            return BadRequest(new{ok=false,error="User ID mismatch",code="INVALID_USER"});
        var allowed=new[]{"Spotify","AppleMusic","YouTubeMusic","SoundCloud"};
        if(settings.Services is null||settings.Services.Except(allowed,StringComparer.OrdinalIgnoreCase).Any()||settings.MaxSources is <0 or >100000)
            return BadRequest(new{ok=false,error="Invalid user permissions",code="INVALID_SETTINGS"});
        var config=Config;
        config.Users.RemoveAll(u=>string.Equals(u.UserId,id,StringComparison.OrdinalIgnoreCase));
        config.Users.Add(settings);
        Plugin.Instance!.UpdateConfiguration(config);
        return Ok(new{ok=true,data=new{saved=true}});
    }
}
