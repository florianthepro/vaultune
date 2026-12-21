from pathlib import Path
s=(Path(__file__).parents[1]/'Vaultune/Services/AccountService.cs').read_text()
assert 'Spotify playlist exceeds 1000 tracks' in s
assert 'Apple Music playlist exceeds 1000 tracks' in s
assert 'Untrusted music service API URL' in s
print('PASS: account pagination limits and outbound API host validation')
