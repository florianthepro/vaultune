using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jellyfin.Plugin.Vaultune.Storage;
using Microsoft.AspNetCore.DataProtection;

namespace Jellyfin.Plugin.Vaultune.Services;

public sealed record ConnectedAccount(string Service,string DisplayName,bool Connected);

public sealed class AccountService
{
    private readonly VaultuneStore _store;
    private readonly IDataProtector _protector;
    private readonly HttpClient _http;
    public AccountService(VaultuneStore store,IDataProtectionProvider provider,IHttpClientFactory factory)
    {
        _store=store;
        _protector=provider.CreateProtector("Vaultune.ExternalAccounts.v1");
        _http=factory.CreateClient("VaultuneExternal");
    }
    public IReadOnlyList<ConnectedAccount> Accounts(string userId)=>_store.AccountSummaries(userId);
    public void Disconnect(string userId,string service)=>_store.DisconnectAccount(userId,service);
    public async Task<(string Url,string State)> BeginSpotifyAsync(string userId,string clientId,string redirectUri,CancellationToken token)
    {
        if(!Guid.TryParse(clientId,out _)||!Uri.TryCreate(redirectUri,UriKind.Absolute,out var redirect)||redirect.Scheme!="https"||
           redirect.UserInfo.Length>0||redirect.Fragment.Length>0||redirect.Query.Length>0||
           !redirect.AbsolutePath.EndsWith("/Vaultune/Accounts/Spotify/Callback",StringComparison.Ordinal))
            throw new InvalidOperationException("Administrator must configure a valid Spotify client ID and HTTPS callback URL.");
        var state=Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier=Base64Url(RandomNumberGenerator.GetBytes(64));
        var challenge=Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        _store.SaveOAuthState(state,userId,_protector.Protect(verifier),DateTimeOffset.UtcNow.AddMinutes(10));
        var url="https://accounts.spotify.com/authorize?response_type=code&client_id="+Uri.EscapeDataString(clientId)+
            "&redirect_uri="+Uri.EscapeDataString(redirectUri)+"&scope="+Uri.EscapeDataString("playlist-read-private playlist-read-collaborative")+
            "&code_challenge_method=S256&code_challenge="+Uri.EscapeDataString(challenge)+"&state="+Uri.EscapeDataString(state);
        await Task.CompletedTask;
        return (url,state);
    }
    public async Task CompleteSpotifyAsync(string state,string code,string clientId,string redirectUri,CancellationToken token)
    {
        var entry=_store.ConsumeOAuthState(state);
        if(entry is null||entry.Value.Expires<DateTimeOffset.UtcNow)throw new InvalidOperationException("Spotify authorization expired. Please reconnect.");
        var verifier=_protector.Unprotect(entry.Value.Verifier);
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://accounts.spotify.com/api/token")
        {Content=new FormUrlEncodedContent(new Dictionary<string,string>
        {{"grant_type","authorization_code"},{"code",code},{"redirect_uri",redirectUri},{"client_id",clientId},{"code_verifier",verifier}})};
        using var response=await _http.SendAsync(request,token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Spotify rejected authorization. Retry connecting the account.");
        using var data=JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        var access=data.RootElement.GetProperty("access_token").GetString()!;
        var refresh=data.RootElement.GetProperty("refresh_token").GetString()!;
        var expires=data.RootElement.GetProperty("expires_in").GetInt32();
        var name=await SpotifyDisplayNameAsync(access,token).ConfigureAwait(false);
        _store.SaveAccount(entry.Value.UserId,"Spotify",name,_protector.Protect(access),_protector.Protect(refresh),DateTimeOffset.UtcNow.AddSeconds(expires));
    }
    public async Task ConnectAppleAsync(string userId,string developerToken,string musicUserToken,CancellationToken token)
    {
        if(string.IsNullOrWhiteSpace(developerToken)||string.IsNullOrWhiteSpace(musicUserToken))throw new InvalidOperationException("Apple developer and music user tokens are required.");
        using var request=new HttpRequestMessage(HttpMethod.Get,"https://api.music.apple.com/v1/me/library/playlists?limit=1");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",developerToken);
        request.Headers.TryAddWithoutValidation("Music-User-Token",musicUserToken);
        using var response=await _http.SendAsync(request,token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Apple Music rejected the tokens. Check the developer token, Music User Token and account access.");
        _store.SaveAccount(userId,"AppleMusic","Apple Music",_protector.Protect(musicUserToken),_protector.Protect(developerToken),DateTimeOffset.UtcNow.AddDays(30));
    }
    public async Task<IReadOnlyList<(string Id,string Name,string Url)>> PlaylistsAsync(string userId,string service,CancellationToken token)
    {
        var results=new List<(string,string,string)>();
        if(service=="Spotify")
        {
            var access=await SpotifyAccessAsync(userId,token).ConfigureAwait(false);
            for(var offset=0;offset<500;offset+=50)
            {
                using var doc=await GetJsonAsync("https://api.spotify.com/v1/me/playlists?limit=50&offset="+offset,access,null,token).ConfigureAwait(false);
                foreach(var item in doc.RootElement.GetProperty("items").EnumerateArray())
                {
                    if(item.ValueKind!=JsonValueKind.Object)continue;
                    var id=Str(item,"id");if(id is null)continue;
                    results.Add((id,Str(item,"name")??"Playlist","https://open.spotify.com/playlist/"+id));
                }
                if(!doc.RootElement.TryGetProperty("next",out var next)||next.ValueKind==JsonValueKind.Null)break;
                if(offset==950)throw new InvalidOperationException("Spotify playlist exceeds 1000 tracks; refusing incomplete snapshot.");
            }
        }
        else if(service=="AppleMusic")
        {
            var account=_store.AccountSecret(userId,service)??throw new InvalidOperationException("Apple Music account is not connected.");
            var developer=_protector.Unprotect(account.Value.Refresh);
            var music=_protector.Unprotect(account.Value.Access);
            var next="https://api.music.apple.com/v1/me/library/playlists?limit=100";
            for(var page=0;page<10;page++)
            {
                using var doc=await GetJsonAsync(next,developer,music,token).ConfigureAwait(false);
                foreach(var item in doc.RootElement.GetProperty("data").EnumerateArray())
                {
                    var id=Str(item,"id");if(id is null)continue;
                    results.Add((id,item.TryGetProperty("attributes",out var attr)?Str(attr,"name")??"Playlist":"Playlist","https://music.apple.com/library/playlist/"+Uri.EscapeDataString(id)));
                }
                if(!doc.RootElement.TryGetProperty("next",out var n)||n.ValueKind!=JsonValueKind.String)break;
                if(page==9)throw new InvalidOperationException("Apple Music playlist exceeds 1000 tracks; refusing incomplete snapshot.");
                var relative=n.GetString()!;
                if(!relative.StartsWith("/v1/me/library/playlists",StringComparison.Ordinal))break;
                next="https://api.music.apple.com"+relative;
            }
        }
        else throw new InvalidOperationException("Unsupported account service.");
        return results;
    }
    public async Task<PlaylistSnapshot> TracksAsync(string userId,string service,string playlistId,CancellationToken token)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(playlistId,"^[A-Za-z0-9._-]{1,128}$"))throw new InvalidOperationException("Invalid playlist ID.");
        var tracks=new List<TrackInfo>();
        if(service=="Spotify")
        {
            var access=await SpotifyAccessAsync(userId,token).ConfigureAwait(false);
            for(var offset=0;offset<1000;offset+=50)
            {
                using var doc=await GetJsonAsync("https://api.spotify.com/v1/playlists/"+playlistId+"/items?limit=50&offset="+offset,access,null,token).ConfigureAwait(false);
                foreach(var item in doc.RootElement.GetProperty("items").EnumerateArray())
                {
                    if(!item.TryGetProperty("item",out var song)||song.ValueKind!=JsonValueKind.Object)continue;
                    var id=Str(song,"id");if(id is null)continue;
                    var artist=song.TryGetProperty("artists",out var artists)&&artists.ValueKind==JsonValueKind.Array?artists.EnumerateArray().Select(a=>Str(a,"name")).FirstOrDefault():null;
                    var album=song.TryGetProperty("album",out var a)?Str(a,"name"):null;
                    tracks.Add(new(id,Str(song,"name")??"Unknown",artist??"Unknown",album,tracks.Count+1));
                }
                if(!doc.RootElement.TryGetProperty("next",out var next)||next.ValueKind==JsonValueKind.Null)break;
                if(offset==950)throw new InvalidOperationException("Spotify playlist exceeds 1000 tracks; refusing incomplete snapshot.");
                if(offset==950)throw new InvalidOperationException("Spotify playlist exceeds 1000 tracks; refusing incomplete snapshot.");
            }
        }
        else if(service=="AppleMusic")
        {
            var account=_store.AccountSecret(userId,service)??throw new InvalidOperationException("Apple Music account is not connected.");
            var developer=_protector.Unprotect(account.Value.Refresh);var music=_protector.Unprotect(account.Value.Access);
            var next="https://api.music.apple.com/v1/me/library/playlists/"+playlistId+"/tracks?limit=100";
            for(var page=0;page<10;page++)
            {
                using var doc=await GetJsonAsync(next,developer,music,token).ConfigureAwait(false);
                foreach(var song in doc.RootElement.GetProperty("data").EnumerateArray())
                {
                    if(!song.TryGetProperty("attributes",out var attr))continue;
                    tracks.Add(new(Str(song,"id")??"unknown",Str(attr,"name")??"Unknown",Str(attr,"artistName")??"Unknown",Str(attr,"albumName"),tracks.Count+1));
                }
                if(!doc.RootElement.TryGetProperty("next",out var n)||n.ValueKind!=JsonValueKind.String)break;
                if(page==9)throw new InvalidOperationException("Apple Music playlist exceeds 1000 tracks; refusing incomplete snapshot.");
                var relative=n.GetString()!;
                if(!relative.StartsWith("/v1/me/library/playlists/"+playlistId+"/tracks",StringComparison.Ordinal))break;
                next="https://api.music.apple.com"+relative;
            }
        }
        else throw new InvalidOperationException("Unsupported account service.");
        return new PlaylistSnapshot(playlistId,tracks);
    }
    private async Task<string> SpotifyAccessAsync(string userId,CancellationToken token)
    {
        var account=_store.AccountSecret(userId,"Spotify")??throw new InvalidOperationException("Spotify account is not connected.");
        if(account.Value.Expires>DateTimeOffset.UtcNow.AddMinutes(1))return _protector.Unprotect(account.Value.Access);
        var clientId=Plugin.Instance!.Configuration.SpotifyClientId;
        using var request=new HttpRequestMessage(HttpMethod.Post,"https://accounts.spotify.com/api/token")
        {Content=new FormUrlEncodedContent(new Dictionary<string,string>{{"grant_type","refresh_token"},{"refresh_token",_protector.Unprotect(account.Value.Refresh)},{"client_id",clientId}})};
        using var response=await _http.SendAsync(request,token).ConfigureAwait(false);
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Spotify token expired. Reconnect the account.");
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        var access=doc.RootElement.GetProperty("access_token").GetString()!;
        var refresh=doc.RootElement.TryGetProperty("refresh_token",out var r)?r.GetString()??_protector.Unprotect(account.Value.Refresh):_protector.Unprotect(account.Value.Refresh);
        _store.SaveAccount(userId,"Spotify",account.Value.Name,_protector.Protect(access),_protector.Protect(refresh),DateTimeOffset.UtcNow.AddSeconds(doc.RootElement.GetProperty("expires_in").GetInt32()));
        return access;
    }
    private async Task<string> SpotifyDisplayNameAsync(string token,CancellationToken ct)
    {
        using var doc=await GetJsonAsync("https://api.spotify.com/v1/me",token,null,ct).ConfigureAwait(false);
        return Str(doc.RootElement,"display_name")??Str(doc.RootElement,"id")??"Spotify";
    }
    private async Task<JsonDocument> GetJsonAsync(string url,string bearer,string? musicUser,CancellationToken ct)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var target)||target.Scheme!="https"||
           (target.Host!="api.spotify.com"&&target.Host!="api.music.apple.com")||target.UserInfo.Length>0)
            throw new InvalidOperationException("Untrusted music service API URL.");
        using var req=new HttpRequestMessage(HttpMethod.Get,target);
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",bearer);
        if(musicUser is not null)req.Headers.TryAddWithoutValidation("Music-User-Token",musicUser);
        using var response=await _http.SendAsync(req,ct).ConfigureAwait(false);
        if(response.StatusCode==HttpStatusCode.TooManyRequests)throw new InvalidOperationException("Service rate limit reached. Retry later.");
        if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Music service request failed ("+(int)response.StatusCode+"). Reconnect if necessary.");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }
    private static string? Str(JsonElement obj,string name)=>obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var p)&&p.ValueKind==JsonValueKind.String?p.GetString():null;
    private static string Base64Url(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
}
