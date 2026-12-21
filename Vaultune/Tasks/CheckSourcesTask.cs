using Jellyfin.Plugin.Vaultune.Storage;
using Jellyfin.Plugin.Vaultune.Services;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Vaultune.Tasks;

public sealed class CheckSourcesTask : IScheduledTask
{
    private readonly VaultuneStore _store;
    private readonly PlaylistService _playlists;
    private readonly AccountService _accounts;
    private readonly ILogger<CheckSourcesTask> _logger;
    public CheckSourcesTask(VaultuneStore store,PlaylistService playlists,AccountService accounts,ILogger<CheckSourcesTask> logger)
    {_store=store;_playlists=playlists;_accounts=accounts;_logger=logger;}
    public string Name=>"Vaultune: Check linked sources";
    public string Key=>"VaultuneCheckSources";
    public string Description=>"Detects changes in public linked playlists; never changes music files.";
    public string Category=>"Vaultune";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()=>[new TaskTriggerInfo{Type=TaskTriggerInfoType.DailyTrigger,TimeOfDayTicks=TimeSpan.FromHours(3).Ticks}];
    public async Task ExecuteAsync(IProgress<double> progress,CancellationToken cancellationToken)
    {
        var config=Plugin.Instance?.Configuration;
        if(config is null||!config.Enabled||!config.AllowAutoSync)return;
        var sources=_store.AllOngoing();
        for(var i=0;i<sources.Count;i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source=sources[i];
            var settings=config.Users.FirstOrDefault(s=>s.UserId==source.UserId);
            if(settings is not null&&settings.Enabled&&settings.CanAutoSync&&config.EnabledServices.Contains(source.Service)&&settings.Services.Contains(source.Service)&&(PlaylistService.Supported(source.Service,source.Url)||source.Service is "Spotify" or "AppleMusic"))
            {
                try
                {
                    var current=source.Service is "Spotify" or "AppleMusic"
                        ?await _accounts.TracksAsync(source.UserId,source.Service,source.ExternalId,cancellationToken).ConfigureAwait(false)
                        :await _playlists.FetchAsync(source.Service,source.Url,cancellationToken).ConfigureAwait(false);
                    _store.RecordCheck(source,current);
                }
                catch(Exception e) when(e is not OperationCanceledException){_logger.LogWarning("Vaultune source check failed for source {SourceId}: {ErrorType}",source.Id,e.GetType().Name);}
            }
            progress.Report(100d*(i+1)/sources.Count);
        }
    }
}
