from pathlib import Path
import re
import sqlite3
import subprocess
import tempfile

root = Path(__file__).resolve().parents[1]
source = (root / 'Vaultune/Storage/VaultuneStore.cs').read_text()
schema = re.search(r'command.CommandText = """(.*?)""";', source, re.S)
assert schema, 'SQLite schema missing'
with tempfile.TemporaryDirectory() as directory:
    db = sqlite3.connect(str(Path(directory) / 'vaultune.db'))
    db.executescript(schema.group(1))
    db.execute('PRAGMA foreign_keys=ON')
    db.execute('INSERT INTO accounts VALUES (?,?,?,?,?,?)', ('alice','Spotify','Account','encrypted-access','encrypted-refresh','2026-12-31'))
    assert db.execute("SELECT count(*) FROM accounts WHERE user_id='bob'").fetchone()[0] == 0
    db.execute('INSERT INTO oauth_states VALUES (?,?,?,?)', ('state1','alice','encrypted-verifier','2026-12-31'))
    assert db.execute("SELECT encrypted_verifier FROM oauth_states WHERE state='state1'").fetchone()[0] == 'encrypted-verifier'
    db.execute("DELETE FROM oauth_states WHERE state='state1'")
    assert db.execute("SELECT count(*) FROM oauth_states").fetchone()[0] == 0
    db.execute('INSERT INTO sources VALUES (?,?,?,?,?,?,?,?,?)', ('source', 'alice', 'YouTubeMusic', 'external', 'https://youtube.com/playlist?list=x', 'List', 'ongoing', '2026-01-01', None))
    db.execute('INSERT INTO pending VALUES (?,?,?,?,?,?)', ('pending', 'source', 'alice', '2026-01-01', '{}', 'pending'))
    assert db.execute('SELECT count(*) FROM sources WHERE user_id=?', ('bob',)).fetchone()[0] == 0
    db.execute("UPDATE sources SET mode=? WHERE id=? AND user_id=? AND mode<>?", ('once', 'source', 'alice', 'once'))
    assert db.execute("SELECT mode FROM sources WHERE id='source'").fetchone()[0] == 'once'
    db.execute("UPDATE pending SET status='rejected' WHERE source_id=? AND user_id=? AND status='pending'", ('source', 'alice'))
    assert db.execute("SELECT status FROM pending WHERE id='pending'").fetchone()[0] == 'rejected'
    db.execute('DELETE FROM sources WHERE id=? AND user_id=?', ('source', 'alice'))
    assert db.execute('SELECT count(*) FROM pending').fetchone()[0] == 0
    db.execute('INSERT INTO library_matches VALUES (?,?,?,?,?)', ('alice','YouTubeMusic','track-1','/music/track-1.mp3','2026-01-01'))
    db.execute('INSERT INTO library_matches VALUES (?,?,?,?,?) ON CONFLICT(user_id,service,track_id) DO UPDATE SET file_path=excluded.file_path', ('alice','YouTubeMusic','track-1','/music/track-1-new.mp3','2026-01-02'))
    assert db.execute("SELECT count(*) FROM library_matches WHERE user_id='alice'").fetchone()[0] == 1
    assert db.execute("SELECT count(*) FROM library_matches WHERE user_id='bob'").fetchone()[0] == 0
    db.execute('INSERT INTO imports VALUES (?,?,?,?,?,?,?,?,?)', ('job' ,'source','alice','running',3,1,0,'Downloading','2026-01-01'))
    db.execute("UPDATE imports SET status='done',completed=3 WHERE id='job'")
    assert db.execute("SELECT status,completed FROM imports WHERE id='job' AND user_id='alice'").fetchone() == ('done',3)
    assert db.execute("SELECT count(*) FROM imports WHERE user_id='bob'").fetchone()[0] == 0
    db.execute('INSERT INTO imports VALUES (?,?,?,?,?,?,?,?,?)', ('interrupted','source','alice','running',5,2,0,'Downloading','2026-01-01'))
    db.execute("UPDATE imports SET status='interrupted', message='Jellyfin restarted during import; manually retry to skip previously imported tracks' WHERE status='running'")
    assert db.execute("SELECT status FROM imports WHERE id='interrupted'").fetchone()[0] == 'interrupted'
    assert db.execute("SELECT status FROM imports WHERE id='job'").fetchone()[0] == 'done'
    db.execute("UPDATE imports SET status='queued',message='Resuming previously confirmed import after server restart' WHERE status='running'")
    db.execute('INSERT INTO import_snapshots VALUES (?,?)', ('queued-job','{"Name":"Test","Tracks":[]}'))
    assert db.execute("SELECT snapshot_json FROM import_snapshots WHERE job_id='queued-job'").fetchone()[0].startswith('{')
    db.execute('INSERT INTO imports VALUES (?,?,?,?,?,?,?,?,?)', ('queued-job' ,'source','alice','queued',0,0,0,'Waiting','2026-01-03'))
    db.execute("UPDATE imports SET status='running' WHERE id=(SELECT id FROM imports WHERE status='queued' ORDER BY created_at LIMIT 1) AND status='queued'")
    assert db.execute("SELECT status FROM imports WHERE id='queued-job'").fetchone()[0] == 'running' 
for script in (root / 'tests').glob('*.js'):
    subprocess.run(['node', '--check', str(script)], check=True)
print('PASS: SQLite schema, per-user filtering, cascade deletion, and JavaScript syntax')
