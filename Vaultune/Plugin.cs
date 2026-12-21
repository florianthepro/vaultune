using System.Globalization;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Jellyfin.Plugin.Vaultune.Configuration;

namespace Jellyfin.Plugin.Vaultune;

public sealed class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public static Plugin? Instance { get; private set; }
    public Plugin(IApplicationPaths paths, IXmlSerializer serializer) : base(paths, serializer) => Instance = this;
    public override string Name => "Vaultune";
    public override Guid Id => Guid.Parse("bca119e4-61f7-48be-9e2b-774de8455c6b");
    public IEnumerable<PluginPageInfo> GetPages() =>
    [new PluginPageInfo { Name = Name, EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.configPage.html", GetType().Namespace) },
     new PluginPageInfo { Name = "VaultuneUser", EmbeddedResourcePath = string.Format(CultureInfo.InvariantCulture, "{0}.Configuration.userPage.html", GetType().Namespace) }];
}
