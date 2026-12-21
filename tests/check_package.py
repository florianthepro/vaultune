from pathlib import Path
import json
import re
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
project = ET.parse(root / 'Vaultune/Vaultune.csproj').getroot()
resources = [item.attrib['Include'] for item in project.findall('.//EmbeddedResource')]
for item in resources:
    assert (root / 'Vaultune' / item).is_file(), f'Missing embedded resource: {item}'
manifest = json.loads((root / 'meta.json').read_text())
plugin = (root / 'Vaultune/Plugin.cs').read_text()
assert manifest['guid'] in plugin
assert 'IHasWebPages' in plugin
assert 'keine produktionsreife Umsetzung' in (root / 'README.md').read_text()
assert (root / 'INSTALL.md').is_file()
assert json.loads((root / 'manifest.json').read_text()) == []
controller = (root / 'Vaultune/Api/VaultuneController.cs').read_text()
assert '[Authorize]' in controller and '[Authorize(Policy="RequiresElevation")]' in controller
assert 'SpotifyCallback' in controller and 'ConnectApple' in controller
print('PASS: project resources, manifest, authorization markers and status documentation')

configuration=(root / 'Vaultune/Configuration/PluginConfiguration.cs').read_text()
assert 'EnablePublicImports { get; set; } = false' in configuration
assert '"Spotify", "AppleMusic", "YouTubeMusic", "SoundCloud"' in configuration
controller=(root / 'Vaultune/Api/VaultuneController.cs').read_text()
assert 'CheckImportReady(cancellationToken)' in controller
assert 'IMPORT_NOT_READY' in controller
assert '"yt-dlp","ffmpeg","ffprobe"' in controller
print('PASS: default-deny imports and dependency checks present in source')

accounts=(root/'Vaultune/Services/AccountService.cs').read_text()
assert 'code_challenge_method=S256' in accounts
assert 'CreateProtector' in accounts and 'Protect(access)' in accounts
assert 'https://api.music.apple.com' in accounts
assert 'https://accounts.spotify.com/api/token' in accounts
assert (root/'integrations/jellyfin-web-navigation.js').exists()
print('PASS: account connector wiring and optional navigation resource')

import json as _json
from pathlib import Path as _Path
_root=_Path(__file__).resolve().parents[1]
_meta=_json.loads((_root/"meta.json").read_text())
assert _meta["targetAbi"]=="12.4.0"
assert "<TargetFramework>net10.0</TargetFramework>" in (_root/"Vaultune/Vaultune.csproj").read_text()
assert "Version=\"12.4.0\"" in (_root/"Vaultune/Vaultune.csproj").read_text()
print("PASS: Jellyfin 12.4 ABI, metadata and .NET 10 references agree")
