using MediaBrowser.Model.Plugins;
namespace Jellyfin.Plugin.Vaultune.Configuration;

public sealed class UserSettings
{
    public string UserId { get; set; } = "";
    public bool Enabled { get; set; }
    public bool CanAddSources { get; set; } = true;
    public bool CanConfirm { get; set; } = true;
    public bool CanAutoSync { get; set; } = true;
    public List<string> Services { get; set; } = ["Spotify", "AppleMusic", "YouTubeMusic", "SoundCloud"];
    public int? MaxSources { get; set; }
}
public sealed class PluginConfiguration : BasePluginConfiguration
{
    public bool Enabled { get; set; } = true;
    public List<string> EnabledServices { get; set; } = ["Spotify", "AppleMusic", "YouTubeMusic", "SoundCloud"];
    public int MaxSourcesPerUser { get; set; } = 30;
    public int MaxTracksPerPlaylist { get; set; } = 1000;
    public int MaxTracksPerUser { get; set; } = 10000;
    public bool AllowAutoSync { get; set; } = true;
    public bool EnablePublicImports { get; set; } = false;
    public string SpotifyClientId { get; set; } = "";
    public string SpotifyRedirectUri { get; set; } = "";
    public string RemovalBehavior { get; set; } = "keep";
    public string AdminStorePath { get; set; } = "";
    public string DefaultLibraryPath { get; set; } = "/music/Vaultune";
    public int CheckIntervalHours { get; set; } = 24;
    public int HistoryRetentionDays { get; set; } = 90;
    public List<UserSettings> Users { get; set; } = [];
}
