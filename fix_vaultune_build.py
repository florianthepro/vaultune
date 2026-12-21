from pathlib import Path
import sys

root = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path.cwd()
account = root / 'Vaultune' / 'Services' / 'AccountService.cs'
registration = root / 'Vaultune' / 'Storage' / 'Registration.cs'
workflow = root / '.github' / 'workflows' / 'build.yml'
release = root / '.github' / 'workflows' / 'release.yml'
for path in (account, registration):
    if not path.is_file():
        raise SystemExit(f'Missing: {path}. Run from repository root or pass repository path.')

text = account.read_text(encoding='utf-8')
count = text.count('account.Value.')
if count == 0 and 'account.Value.' not in text:
    print('AccountService: no nullable-tuple Value accesses left to fix')
else:
    text = text.replace('account.Value.', 'account.')
    account.write_text(text, encoding='utf-8')
    print(f'AccountService: fixed {count} tuple member accesses')

text = registration.read_text(encoding='utf-8')
old = 'applicationHost.ApplicationPaths.DataPath'
new = '(Plugin.Instance?.DataFolderPath ?? throw new InvalidOperationException("Vaultune plugin is not initialized"))'
if old in text:
    text = text.replace(old, new)
    registration.write_text(text, encoding='utf-8')
    print('Registration: replaced unsupported IServerApplicationHost.ApplicationPaths')
else:
    print('Registration: unsupported ApplicationPaths expression not found')

for path in (workflow, release):
    if path.is_file():
        text = path.read_text(encoding='utf-8')
        text = text.replace('actions/checkout@v4', 'actions/checkout@v5')
        text = text.replace('actions/setup-python@v5', 'actions/setup-python@v6')
        text = text.replace('actions/setup-dotnet@v4', 'actions/setup-dotnet@v5')
        path.write_text(text, encoding='utf-8')
        print(f'Updated actions: {path.relative_to(root)}')

print('Patch applied. Commit and push, then inspect GitHub Actions Build and validate.')
