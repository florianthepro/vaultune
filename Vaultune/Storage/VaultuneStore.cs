using Microsoft.Data.Sqlite;
using System.Text.Json;
using Jellyfin.Plugin.Vaultune.Services;

namespace Jellyfin.Plugin.Vaultune.Storage;

public sealed record SourceRecord(string Id, string UserId, string Service, string ExternalId, string Url, string Name, string Mode, string CreatedAt, string? LastStateJson);
public sealed record PendingRecord(string Id, string SourceId, string UserId, string CreatedAt, string DiffJson, string Status);
public sealed record HistoryRecord(string Id, string UserId, string Action, string? SourceId, string Timestamp, string Detail);

public sealed class VaultuneStore
{
    private readonly string _connection;
    public VaultuneStore(string directory)
    {
        Directory.CreateDirectory(directory);
        var builder = new SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "vaultune.db"), Mode = SqliteOpenMode.ReadWriteCreate };
        _connection = builder.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;
            CREATE TABLE IF NOT EXISTS accounts (
              user_id TEXT NOT NULL, service TEXT NOT NULL, display_name TEXT NOT NULL,
              encrypted_access TEXT NOT NULL, encrypted_refresh TEXT NOT NULL, expires_at TEXT NOT NULL,
              PRIMARY KEY(user_id,service));
            CREATE TABLE IF NOT EXISTS oauth_states (
              state TEXT PRIMARY KEY, user_id TEXT NOT NULL, encrypted_verifier TEXT NOT NULL, expires_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS sources (
              id TEXT PRIMARY KEY, user_id TEXT NOT NULL, service TEXT NOT NULL,
              external_id TEXT NOT NULL, url TEXT NOT NULL, name TEXT NOT NULL,
              mode TEXT NOT NULL CHECK(mode IN ('once','ongoing')),
              created_at TEXT NOT NULL, last_state_json TEXT,
              UNIQUE(user_id, service, external_id));
            CREATE TABLE IF NOT EXISTS pending (
              id TEXT PRIMARY KEY, source_id TEXT NOT NULL REFERENCES sources(id) ON DELETE CASCADE,
              user_id TEXT NOT NULL, created_at TEXT NOT NULL, diff_json TEXT NOT NULL,
              status TEXT NOT NULL CHECK(status IN ('pending','confirmed','rejected')));
            CREATE TABLE IF NOT EXISTS library_matches (
              user_id TEXT NOT NULL, service TEXT NOT NULL, track_id TEXT NOT NULL,
              file_path TEXT NOT NULL, created_at TEXT NOT NULL,
              PRIMARY KEY(user_id,service,track_id));
            CREATE TABLE IF NOT EXISTS import_snapshots (
              job_id TEXT PRIMARY KEY, snapshot_json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS imports (
              id TEXT PRIMARY KEY, source_id TEXT NOT NULL, user_id TEXT NOT NULL,
              status TEXT NOT NULL, total INTEGER NOT NULL, completed INTEGER NOT NULL,
              failed INTEGER NOT NULL, message TEXT NOT NULL, created_at TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_imports_user ON imports(user_id);
            CREATE TABLE IF NOT EXISTS history (
              id TEXT PRIMARY KEY, user_id TEXT NOT NULL, action TEXT NOT NULL,
              source_id TEXT, ts TEXT NOT NULL, detail TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_sources_user ON sources(user_id);
            CREATE INDEX IF NOT EXISTS ix_pending_user ON pending(user_id,status);
            CREATE INDEX IF NOT EXISTS ix_history_user ON history(user_id,ts);
            """;
        command.ExecuteNonQuery();
        using var recover=db.CreateCommand();
        recover.CommandText="UPDATE imports SET status='queued', message='Resuming previously confirmed import after server restart' WHERE status='running'";
        recover.ExecuteNonQuery();
    }
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connection);
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return db;
    }
    public IReadOnlyList<ConnectedAccount> AccountSummaries(string userId)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT service,display_name FROM accounts WHERE user_id=$user";
        cmd.Parameters.AddWithValue("$user",userId);
        using var r=cmd.ExecuteReader();var items=new List<ConnectedAccount>();
        while(r.Read())items.Add(new(r.GetString(0),r.GetString(1),true));
        return items;
    }
    public (string Name,string Access,string Refresh,DateTimeOffset Expires)? AccountSecret(string userId,string service)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT display_name,encrypted_access,encrypted_refresh,expires_at FROM accounts WHERE user_id=$user AND service=$service";
        cmd.Parameters.AddWithValue("$user",userId);cmd.Parameters.AddWithValue("$service",service);
        using var r=cmd.ExecuteReader();
        return r.Read()?(r.GetString(0),r.GetString(1),r.GetString(2),DateTimeOffset.Parse(r.GetString(3),System.Globalization.CultureInfo.InvariantCulture)):null;
    }
    public void SaveAccount(string userId,string service,string name,string encryptedAccess,string encryptedRefresh,DateTimeOffset expires)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO accounts VALUES ($user,$service,$name,$access,$refresh,$expires) ON CONFLICT(user_id,service) DO UPDATE SET display_name=excluded.display_name,encrypted_access=excluded.encrypted_access,encrypted_refresh=excluded.encrypted_refresh,expires_at=excluded.expires_at";
        cmd.Parameters.AddWithValue("$user",userId);cmd.Parameters.AddWithValue("$service",service);cmd.Parameters.AddWithValue("$name",name);
        cmd.Parameters.AddWithValue("$access",encryptedAccess);cmd.Parameters.AddWithValue("$refresh",encryptedRefresh);cmd.Parameters.AddWithValue("$expires",expires.ToString("O"));
        cmd.ExecuteNonQuery();Audit(userId,"account_connected",null,service);
    }
    public void DisconnectAccount(string userId,string service)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        foreach(var sql in new[]{"DELETE FROM sources WHERE user_id=$user AND service=$service","DELETE FROM accounts WHERE user_id=$user AND service=$service"})
        {
            using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;
            cmd.Parameters.AddWithValue("$user",userId);cmd.Parameters.AddWithValue("$service",service);cmd.ExecuteNonQuery();
        }
        tx.Commit();Audit(userId,"account_disconnected",null,service);
    }
    public void SaveOAuthState(string state,string userId,string verifier,DateTimeOffset expires)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO oauth_states VALUES ($state,$user,$verifier,$expires)";
        cmd.Parameters.AddWithValue("$state",state);cmd.Parameters.AddWithValue("$user",userId);
        cmd.Parameters.AddWithValue("$verifier",verifier);cmd.Parameters.AddWithValue("$expires",expires.ToString("O"));cmd.ExecuteNonQuery();
    }
    public (string UserId,string Verifier,DateTimeOffset Expires)? ConsumeOAuthState(string state)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        using var read=db.CreateCommand();read.Transaction=tx;
        read.CommandText="SELECT user_id,encrypted_verifier,expires_at FROM oauth_states WHERE state=$state";
        read.Parameters.AddWithValue("$state",state);
        (string UserId,string Verifier,DateTimeOffset Expires)? result=null;
        using(var r=read.ExecuteReader())if(r.Read())result=(r.GetString(0),r.GetString(1),DateTimeOffset.Parse(r.GetString(2),System.Globalization.CultureInfo.InvariantCulture));
        using var delete=db.CreateCommand();delete.Transaction=tx;
        delete.CommandText="DELETE FROM oauth_states WHERE state=$state";delete.Parameters.AddWithValue("$state",state);delete.ExecuteNonQuery();
        tx.Commit();return result;
    }
    public string? ImportedFile(string userId,string service,string trackId)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT file_path FROM library_matches WHERE user_id=$user AND service=$service AND track_id=$track";
        cmd.Parameters.AddWithValue("$user",userId);cmd.Parameters.AddWithValue("$service",service);cmd.Parameters.AddWithValue("$track",trackId);
        return cmd.ExecuteScalar() as string;
    }
    public int ImportedTrackCount(string userId)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT COUNT(*) FROM library_matches WHERE user_id=$user";
        cmd.Parameters.AddWithValue("$user",userId);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
    public void RecordImported(string userId,string service,string trackId,string filePath)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO library_matches(user_id,service,track_id,file_path,created_at) VALUES ($user,$service,$track,$path,$time) ON CONFLICT(user_id,service,track_id) DO UPDATE SET file_path=excluded.file_path";
        cmd.Parameters.AddWithValue("$user",userId);cmd.Parameters.AddWithValue("$service",service);cmd.Parameters.AddWithValue("$track",trackId);
        cmd.Parameters.AddWithValue("$path",filePath);cmd.Parameters.AddWithValue("$time",DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }
    public ImportProgress QueueImport(SourceRecord source,PlaylistSnapshot approvedSnapshot)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        using var check=db.CreateCommand();check.Transaction=tx;
        check.CommandText="SELECT id FROM imports WHERE source_id=$source AND user_id=$user AND status IN ('queued','running') LIMIT 1";
        check.Parameters.AddWithValue("$source",source.Id);check.Parameters.AddWithValue("$user",source.UserId);
        if(check.ExecuteScalar() is string existing)
        {
            tx.Commit();
            return Import(source.UserId,existing)!;
        }
        var job=new ImportProgress(Guid.NewGuid().ToString("N"),source.Id,source.UserId,"queued",0,0,0,"Waiting for import worker");
        using var insert=db.CreateCommand();insert.Transaction=tx;
        insert.CommandText="INSERT INTO imports VALUES ($id,$source,$user,'queued',0,0,0,$message,$created)";
        insert.Parameters.AddWithValue("$id",job.Id);insert.Parameters.AddWithValue("$source",job.SourceId);
        insert.Parameters.AddWithValue("$user",job.UserId);insert.Parameters.AddWithValue("$message",job.Message);
        insert.Parameters.AddWithValue("$created",DateTimeOffset.UtcNow.ToString("O"));insert.ExecuteNonQuery();
        using var snapshotCmd=db.CreateCommand();snapshotCmd.Transaction=tx;
        snapshotCmd.CommandText="INSERT INTO import_snapshots VALUES ($id,$json)";
        snapshotCmd.Parameters.AddWithValue("$id",job.Id);
        snapshotCmd.Parameters.AddWithValue("$json",JsonSerializer.Serialize(approvedSnapshot));
        snapshotCmd.ExecuteNonQuery();
        tx.Commit();return job;
    }
    public PlaylistSnapshot? ApprovedSnapshot(string jobId)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT snapshot_json FROM import_snapshots WHERE job_id=$id";
        cmd.Parameters.AddWithValue("$id",jobId);
        return cmd.ExecuteScalar() is string json?JsonSerializer.Deserialize<PlaylistSnapshot>(json):null;
    }
    public ImportProgress? ClaimNextImport()
    {
        using var db=Open();using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="SELECT id,source_id,user_id,status,total,completed,failed,message FROM imports WHERE status='queued' ORDER BY created_at LIMIT 1";
        ImportProgress? item;
        using(var r=cmd.ExecuteReader())
            item=r.Read()?new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt32(4),r.GetInt32(5),r.GetInt32(6),r.GetString(7)):null;
        if(item is null){tx.Commit();return null;}
        using var update=db.CreateCommand();update.Transaction=tx;
        update.CommandText="UPDATE imports SET status='running',message='Starting confirmed import' WHERE id=$id AND status='queued'";
        update.Parameters.AddWithValue("$id",item.Id);
        if(update.ExecuteNonQuery()!=1){tx.Rollback();return null;}
        tx.Commit();return item with{Status="running",Message="Starting confirmed import"};
    }
    public ImportProgress CreateImport(SourceRecord source,int total)
    {
        var item=new ImportProgress(Guid.NewGuid().ToString("N"),source.Id,source.UserId,"running",total,0,0,"Downloading");
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="INSERT INTO imports VALUES ($id,$source,$user,$status,$total,0,0,$message,$created)";
        cmd.Parameters.AddWithValue("$id",item.Id);cmd.Parameters.AddWithValue("$source",item.SourceId);
        cmd.Parameters.AddWithValue("$user",item.UserId);cmd.Parameters.AddWithValue("$status",item.Status);
        cmd.Parameters.AddWithValue("$total",total);cmd.Parameters.AddWithValue("$message",item.Message);
        cmd.Parameters.AddWithValue("$created",DateTimeOffset.UtcNow.ToString("O"));cmd.ExecuteNonQuery();return item;
    }
    public void SetImportTotal(string id,int total)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="UPDATE imports SET total=$total WHERE id=$id AND status='running'";
        cmd.Parameters.AddWithValue("$total",total);cmd.Parameters.AddWithValue("$id",id);
        cmd.ExecuteNonQuery();
    }
    public void UpdateImport(string id,string status,int completed,int failed,string message)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="UPDATE imports SET status=$status,completed=$completed,failed=$failed,message=$message WHERE id=$id";
        cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$status",status);
        cmd.Parameters.AddWithValue("$completed",completed);cmd.Parameters.AddWithValue("$failed",failed);
        cmd.Parameters.AddWithValue("$message",message);cmd.ExecuteNonQuery();
    }
    public IReadOnlyList<ImportProgress> Imports(string userId)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,source_id,user_id,status,total,completed,failed,message FROM imports WHERE user_id=$user ORDER BY created_at DESC LIMIT 100";
        cmd.Parameters.AddWithValue("$user",userId);
        using var r=cmd.ExecuteReader();var results=new List<ImportProgress>();
        while(r.Read())results.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt32(4),r.GetInt32(5),r.GetInt32(6),r.GetString(7)));
        return results;
    }
    public ImportProgress? Import(string userId,string id)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,source_id,user_id,status,total,completed,failed,message FROM imports WHERE id=$id AND user_id=$user";
        cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$user",userId);
        using var r=cmd.ExecuteReader();return r.Read()?new ImportProgress(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetInt32(4),r.GetInt32(5),r.GetInt32(6),r.GetString(7)):null;
    }
    public IReadOnlyList<SourceRecord> Sources(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,user_id,service,external_id,url,name,mode,created_at,last_state_json FROM sources WHERE user_id=$user ORDER BY created_at DESC";
        cmd.Parameters.AddWithValue("$user", userId);
        using var r = cmd.ExecuteReader(); var items = new List<SourceRecord>();
        while (r.Read()) items.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),r.IsDBNull(8)?null:r.GetString(8)));
        return items;
    }
    public SourceRecord? Source(string userId, string id) => Sources(userId).FirstOrDefault(x => x.Id == id);
    public SourceRecord AddSource(string userId, string service, string externalId, string url, string name, string mode)
    {
        var record = new SourceRecord(Guid.NewGuid().ToString("N"),userId,service,externalId,url,name,mode,DateTimeOffset.UtcNow.ToString("O"),null);
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT INTO sources VALUES ($id,$user,$service,$external,$url,$name,$mode,$created,NULL)";
        cmd.Parameters.AddWithValue("$id",record.Id); cmd.Parameters.AddWithValue("$user",userId);
        cmd.Parameters.AddWithValue("$service",service); cmd.Parameters.AddWithValue("$external",externalId);
        cmd.Parameters.AddWithValue("$url",url); cmd.Parameters.AddWithValue("$name",name);
        cmd.Parameters.AddWithValue("$mode",mode); cmd.Parameters.AddWithValue("$created",record.CreatedAt);
        cmd.ExecuteNonQuery(); Audit(userId,"source_added",record.Id,"Source linked"); return record;
    }
    public bool RemoveSource(string userId,string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM sources WHERE id=$id AND user_id=$user";
        cmd.Parameters.AddWithValue("$id",id); cmd.Parameters.AddWithValue("$user",userId);
        var changed = cmd.ExecuteNonQuery()>0;
        if(changed) Audit(userId,"source_removed",id,"Source unlinked; library untouched");
        return changed;
    }
    public bool ChangeMode(string userId,string id,string mode)
    {
        if(mode is not ("once" or "ongoing"))return false;
        using var db=Open();using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="UPDATE sources SET mode=$mode WHERE id=$id AND user_id=$user AND mode<>$mode";
        cmd.Parameters.AddWithValue("$mode",mode);cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$user",userId);
        var changed=cmd.ExecuteNonQuery()>0;
        if(changed&&mode=="once")
        {
            using var pending=db.CreateCommand();pending.Transaction=tx;
            pending.CommandText="UPDATE pending SET status='rejected' WHERE source_id=$id AND user_id=$user AND status='pending'";
            pending.Parameters.AddWithValue("$id",id);pending.Parameters.AddWithValue("$user",userId);
            pending.ExecuteNonQuery();
        }
        tx.Commit();
        if(changed)Audit(userId,"mode_changed",id,"Mode changed to "+mode);
        return changed;
    }
    public IReadOnlyList<PendingRecord> Pending(string userId)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,source_id,user_id,created_at,diff_json,status FROM pending WHERE user_id=$user AND status='pending' ORDER BY created_at DESC";
        cmd.Parameters.AddWithValue("$user",userId);
        using var r = cmd.ExecuteReader(); var items = new List<PendingRecord>();
        while(r.Read()) items.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5)));
        return items;
    }
    public PendingRecord? PendingItem(string userId,string id)=>Pending(userId).FirstOrDefault(p=>p.Id==id);
    public bool ConfirmPending(string userId,string id,string sourceId,PlaylistSnapshot newState)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="UPDATE pending SET status='confirmed' WHERE id=$id AND user_id=$user AND source_id=$source AND status='pending'";
        cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$user",userId);cmd.Parameters.AddWithValue("$source",sourceId);
        if(cmd.ExecuteNonQuery()!=1){tx.Rollback();return false;}
        using var update=db.CreateCommand();update.Transaction=tx;
        update.CommandText="UPDATE sources SET last_state_json=$state WHERE id=$source AND user_id=$user";
        update.Parameters.AddWithValue("$state",JsonSerializer.Serialize(newState));update.Parameters.AddWithValue("$source",sourceId);update.Parameters.AddWithValue("$user",userId);
        if(update.ExecuteNonQuery()!=1){tx.Rollback();return false;}
        tx.Commit();Audit(userId,"update_confirmed",sourceId,"Pending update confirmed");return true;
    }
    public bool Reject(string userId,string id)
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE pending SET status='rejected' WHERE id=$id AND user_id=$user AND status='pending'";
        cmd.Parameters.AddWithValue("$id",id);cmd.Parameters.AddWithValue("$user",userId);
        var changed=cmd.ExecuteNonQuery()>0;
        if(changed) Audit(userId,"update_rejected",null,id);
        return changed;
    }
    public void Audit(string userId,string action,string? sourceId,string detail)
    {
        using var db = Open();using var cmd = db.CreateCommand();
        cmd.CommandText="INSERT INTO history VALUES ($id,$user,$action,$source,$ts,$detail)";
        cmd.Parameters.AddWithValue("$id",Guid.NewGuid().ToString("N"));cmd.Parameters.AddWithValue("$user",userId);
        cmd.Parameters.AddWithValue("$action",action);cmd.Parameters.AddWithValue("$source",(object?)sourceId??DBNull.Value);
        cmd.Parameters.AddWithValue("$ts",DateTimeOffset.UtcNow.ToString("O"));cmd.Parameters.AddWithValue("$detail",detail);
        cmd.ExecuteNonQuery();
    }
    public IReadOnlyList<HistoryRecord> History(string? userId)
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,user_id,action,source_id,ts,detail FROM history"+(userId is null?"":" WHERE user_id=$user")+" ORDER BY ts DESC LIMIT 500";
        if(userId is not null)cmd.Parameters.AddWithValue("$user",userId);
        using var r=cmd.ExecuteReader();var items=new List<HistoryRecord>();
        while(r.Read())items.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.IsDBNull(3)?null:r.GetString(3),r.GetString(4),r.GetString(5)));
        return items;
    }
    public IReadOnlyList<SourceRecord> AllOngoing()
    {
        using var db=Open();using var cmd=db.CreateCommand();
        cmd.CommandText="SELECT id,user_id,service,external_id,url,name,mode,created_at,last_state_json FROM sources WHERE mode='ongoing'";
        using var r=cmd.ExecuteReader();var items=new List<SourceRecord>();
        while(r.Read())items.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),r.IsDBNull(8)?null:r.GetString(8)));
        return items;
    }
    public TrackDiff? RecordCheck(SourceRecord source,PlaylistSnapshot current)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        using var verify=db.CreateCommand();verify.Transaction=tx;
        verify.CommandText="SELECT last_state_json FROM sources WHERE id=$id AND user_id=$user";
        verify.Parameters.AddWithValue("$id",source.Id);verify.Parameters.AddWithValue("$user",source.UserId);
        var value=verify.ExecuteScalar();
        if(value is null){tx.Rollback();return null;}
        var previous=value is string json?JsonSerializer.Deserialize<PlaylistSnapshot>(json):null;
        if(previous is null)
        {
            using var update=db.CreateCommand();update.Transaction=tx;
            update.CommandText="UPDATE sources SET last_state_json=$state WHERE id=$id AND user_id=$user";
            update.Parameters.AddWithValue("$state",JsonSerializer.Serialize(current));update.Parameters.AddWithValue("$id",source.Id);update.Parameters.AddWithValue("$user",source.UserId);
            update.ExecuteNonQuery();tx.Commit();return null;
        }
        var diff=PlaylistDiff.Compare(previous,current);
        if(diff.Added.Count>0||diff.Removed.Count>0||diff.ChangedMetadata.Count>0)
        {
            using var check=db.CreateCommand();check.Transaction=tx;
            check.CommandText="SELECT COUNT(*) FROM pending WHERE source_id=$id AND status='pending'";
            check.Parameters.AddWithValue("$id",source.Id);
            if(Convert.ToInt64(check.ExecuteScalar())==0)
            {
                using var insert=db.CreateCommand();insert.Transaction=tx;
                insert.CommandText="INSERT INTO pending VALUES ($id,$source,$user,$created,$diff,'pending')";
                insert.Parameters.AddWithValue("$id",Guid.NewGuid().ToString("N"));insert.Parameters.AddWithValue("$source",source.Id);
                insert.Parameters.AddWithValue("$user",source.UserId);insert.Parameters.AddWithValue("$created",DateTimeOffset.UtcNow.ToString("O"));
                insert.Parameters.AddWithValue("$diff",JsonSerializer.Serialize(new {added=diff.Added,removed=diff.Removed,changedMetadata=diff.ChangedMetadata,newState=current}));
                insert.ExecuteNonQuery();
            }
        }
        tx.Commit();return diff;
    }
    public (int Sources,int Pending,int History) Overview()
    {
        using var db=Open();
        long Count(string table,string? filter=null)
        {
            using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT COUNT(*) FROM "+table+(filter is null?"":" WHERE "+filter);
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
        return (checked((int)Count("sources")),checked((int)Count("pending","status='pending'")),checked((int)Count("history")));
    }
    public int Cleanup(int retentionDays)
    {
        var cutoff=DateTimeOffset.UtcNow.AddDays(-retentionDays).ToString("O");
        using var db=Open();using var tx=db.BeginTransaction();
        using var oldHistory=db.CreateCommand();oldHistory.Transaction=tx;
        oldHistory.CommandText="DELETE FROM history WHERE ts<$cutoff";
        oldHistory.Parameters.AddWithValue("$cutoff",cutoff);
        var count=oldHistory.ExecuteNonQuery();
        using var oldPending=db.CreateCommand();oldPending.Transaction=tx;
        oldPending.CommandText="UPDATE pending SET status='rejected' WHERE status='pending' AND created_at<$cutoff";
        oldPending.Parameters.AddWithValue("$cutoff",cutoff);
        count+=oldPending.ExecuteNonQuery();
        tx.Commit();return count;
    }
    public void Reset(string userId)
    {
        using var db=Open();using var tx=db.BeginTransaction();
        foreach(var sql in new[]{"DELETE FROM sources WHERE user_id=$user","DELETE FROM history WHERE user_id=$user","DELETE FROM accounts WHERE user_id=$user","DELETE FROM oauth_states WHERE user_id=$user"})
        {
            using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText=sql;cmd.Parameters.AddWithValue("$user",userId);cmd.ExecuteNonQuery();
        }
        tx.Commit();Audit(userId,"reset",null,"Vaultune source state reset; library untouched");
    }
}
