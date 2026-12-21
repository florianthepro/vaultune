using Jellyfin.Plugin.Vaultune.Storage;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.Vaultune.Tasks;

public sealed class CleanupTask : IScheduledTask
{
    private readonly VaultuneStore _store;
    public CleanupTask(VaultuneStore store)=>_store=store;
    public string Name=>"Vaultune: Cleanup history";
    public string Key=>"VaultuneCleanup";
    public string Description=>"Removes old audit records and rejects stale pending updates; never changes music files.";
    public string Category=>"Vaultune";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()=>[new TaskTriggerInfo{Type=TaskTriggerInfoType.IntervalTrigger,IntervalTicks=TimeSpan.FromDays(7).Ticks}];
    public Task ExecuteAsync(IProgress<double> progress,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var config=Plugin.Instance?.Configuration;
        if(config is not null)_store.Cleanup(Math.Max(1,config.HistoryRetentionDays));
        progress.Report(100);
        return Task.CompletedTask;
    }
}
