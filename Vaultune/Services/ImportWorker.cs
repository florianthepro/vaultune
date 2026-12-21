using Jellyfin.Plugin.Vaultune.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Vaultune.Services;

public sealed class ImportWorker : BackgroundService
{
    private readonly VaultuneStore _store;
    private readonly ImportService _imports;
    private readonly ToolStatus _tools;
    private readonly ILogger<ImportWorker> _logger;
    public ImportWorker(VaultuneStore store,ImportService imports,ToolStatus tools,ILogger<ImportWorker> logger)
    {_store=store;_imports=imports;_tools=tools;_logger=logger;}

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while(!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job=_store.ClaimNextImport();
                if(job is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(3),stoppingToken).ConfigureAwait(false);
                    continue;
                }
                var source=_store.Source(job.UserId,job.SourceId);
                var config=Plugin.Instance?.Configuration;
                var settings=config?.Users.FirstOrDefault(s=>s.UserId==job.UserId);
                if(source is null||config is null||!config.Enabled||!config.EnablePublicImports||settings?.Enabled!=true||settings.CanConfirm!=true||!config.EnabledServices.Contains(source.Service)||!settings.Services.Contains(source.Service))
                {
                    _store.UpdateImport(job.Id,"failed",job.Completed,job.Failed,"Import cancelled: source, service or user permission is no longer available");
                    continue;
                }
                var tools=await _tools.CheckAsync(stoppingToken).ConfigureAwait(false);
                if(new[]{"yt-dlp","ffmpeg","ffprobe"}.Any(name=>!tools.Any(t=>t.Name==name&&t.Available)))
                {
                    _store.UpdateImport(job.Id,"failed",job.Completed,job.Failed,"Import prerequisites missing: check yt-dlp, ffmpeg and ffprobe");
                    continue;
                }
                try
                {
                    var approved=_store.ApprovedSnapshot(job.Id);
                    if(approved is null)throw new InvalidOperationException("Confirmed playlist snapshot is missing; import cancelled.");
                    await _imports.RunAsync(source,config.DefaultLibraryPath,stoppingToken,job.Id,approved).ConfigureAwait(false);
                }
                catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested)
                {
                    _store.UpdateImport(job.Id,"queued",job.Completed,job.Failed,"Server stopped; confirmed import will resume after restart");
                    throw;
                }
                catch(Exception e)
                {
                    _logger.LogError("Vaultune import job {JobId} failed: {ErrorType}",job.Id,e.GetType().Name);
                    _store.UpdateImport(job.Id,"failed",job.Completed,job.Failed,"Import failed. Review server logs and retry.");
                }
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception e)
            {
                _logger.LogError("Vaultune worker error: {ErrorType}",e.GetType().Name);
                try {await Task.Delay(TimeSpan.FromSeconds(5),stoppingToken).ConfigureAwait(false);}
                catch(OperationCanceledException){break;}
            }
        }
    }
}
