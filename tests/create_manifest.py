import hashlib
import json
import sys
from datetime import datetime, timezone
from pathlib import Path

if len(sys.argv) != 4:
    raise SystemExit('Usage: create_manifest.py <plugin-zip> <version> <manifest-output>')
archive = Path(sys.argv[1])
version = sys.argv[2]
output = Path(sys.argv[3])
if not archive.is_file() or not archive.stat().st_size:
    raise SystemExit('Release ZIP missing or empty')
if not version.startswith('v') or not all(x.isdigit() for x in version[1:].split('.')) or len(version[1:].split('.')) != 4:
    raise SystemExit('Expected version tag vN.N.N.N')
version = version[1:]
source = f'https://github.com/florianthepro/vaultune/releases/download/v{version}/Vaultune_{version}.zip'
entry = {
    'guid': 'bca119e4-61f7-48be-9e2b-774de8455c6b',
    'name': 'Vaultune',
    'description': 'Confirmation-first music source tracking and import for Jellyfin.',
    'overview': 'Manage external music sources in Jellyfin.',
    'owner': 'Florian Kutzer',
    'category': 'Music',
    'versions': [{
        'version': version,
        'changelog': 'Jellyfin 12.4 verified release.',
        'targetAbi': '12.4.0.0',
        'sourceUrl': source,
        'checksum': hashlib.md5(archive.read_bytes()).hexdigest(),
        'timestamp': datetime.now(timezone.utc).isoformat(timespec='seconds'),
    }],
}
if output.exists():
    existing = json.loads(output.read_text())
    if not isinstance(existing, list):
        raise SystemExit('Manifest must be an array')
    for old in existing:
        if old.get('guid') == entry['guid']:
            entry['versions'].extend(x for x in old.get('versions', []) if x.get('version') != version)
            existing.remove(old)
            break
    existing.append(entry)
else:
    existing = [entry]
output.write_text(json.dumps(existing, indent=2, ensure_ascii=False) + '\n')
print('Manifest created:', output)
