using Jellyfin.Plugin.Vaultune.Storage;
using Jellyfin.Plugin.Vaultune.Services;
using Jellyfin.Plugin.Vaultune.Tasks;
using MediaBrowser.Model.Tasks;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.DataProtection;
namespace Jellyfin.Plugin.Vaultune;

public sealed class Registration : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost applicationHost)
    {
        services.AddSingleton(sp => new VaultuneStore(Path.Combine(sp.GetRequiredService<IApplicationPaths>().DataPath, "plugins", "Vaultune")));
        var keyDirectory=Path.Combine((Plugin.Instance?.DataFolderPath ?? throw new InvalidOperationException("Vaultune plugin is not initialized")),"plugins","Vaultune","keys");
        Directory.CreateDirectory(keyDirectory);
        services.AddDataProtection().SetApplicationName("Vaultune").PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
        services.AddHttpClient("VaultuneExternal",client=>client.Timeout=TimeSpan.FromSeconds(30));
        services.AddSingleton<AccountService>();
        services.AddSingleton<PlaylistService>();
        services.AddSingleton<LibraryMatcher>();
        services.AddSingleton<ImportService>();
        services.AddHostedService<ImportWorker>();
        services.AddSingleton<ToolStatus>();
        services.AddSingleton<IScheduledTask,CheckSourcesTask>();
        services.AddSingleton<IScheduledTask,CleanupTask>();
    }
}
