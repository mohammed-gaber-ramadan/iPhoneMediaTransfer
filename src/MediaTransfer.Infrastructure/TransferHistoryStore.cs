using System.Globalization;
using System.Text.Json;
using MediaTransfer.Core;
using Microsoft.Data.Sqlite;

namespace MediaTransfer.Infrastructure;

public sealed record TransferJobSummary(string Id, DeviceInfo Device, TransferOptions Options, string? AlbumName,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? FinishedAt, int Total, int Completed,
    int Skipped, int Failed, int Unfinished, bool IsActive)
{
    public int Retryable => Unfinished + Failed;
}

public sealed record TransferHistoryItem(MediaAsset Asset, TransferResult? Result, DateTimeOffset UpdatedAt, TransferStatus Status);
public sealed record TransferJobSnapshot(TransferJobSummary Summary, IReadOnlyList<TransferHistoryItem> Items);

public sealed class TransferHistoryStore : IDisposable
{
    private readonly string connectionString;
    private readonly string lockDirectory;
    private readonly Dictionary<string, FileStream> leases = new();
    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };

    public TransferHistoryStore(string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        lockDirectory = path + ".locks";
        Directory.CreateDirectory(lockDirectory);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, DefaultTimeout = 30 }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS transfer_jobs (
                id TEXT PRIMARY KEY, device_json TEXT NOT NULL, options_json TEXT NOT NULL, album TEXT,
                created TEXT NOT NULL, updated TEXT NOT NULL, finished TEXT);
            CREATE TABLE IF NOT EXISTS transfer_job_items (
                job_id TEXT NOT NULL REFERENCES transfer_jobs(id), ordinal INTEGER NOT NULL,
                media_key TEXT NOT NULL, asset_json TEXT NOT NULL, result_json TEXT,
                status TEXT NOT NULL, updated TEXT NOT NULL, PRIMARY KEY(job_id, media_key),
                UNIQUE(job_id, ordinal));
            """;
        command.ExecuteNonQuery();
    }

    public string Create(DeviceInfo device, TransferOptions options, IReadOnlyList<MediaAsset> assets, string? albumName = null)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = UtcNow();
        Acquire(id);
        try
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using var header = db.CreateCommand();
            header.Transaction = tx;
            header.CommandText = "INSERT INTO transfer_jobs VALUES ($id,$device,$options,$album,$now,$now,NULL)";
            header.Parameters.AddWithValue("$id", id);
            header.Parameters.AddWithValue("$device", JsonSerializer.Serialize(device, Json));
            header.Parameters.AddWithValue("$options", JsonSerializer.Serialize(options, Json));
            header.Parameters.AddWithValue("$album", (object?)albumName ?? DBNull.Value);
            header.Parameters.AddWithValue("$now", now);
            header.ExecuteNonQuery();

            using var item = db.CreateCommand();
            item.Transaction = tx;
            item.CommandText = """
                INSERT INTO transfer_job_items (job_id,ordinal,media_key,asset_json,status,updated)
                VALUES ($id,$ordinal,$key,$asset,'Pending',$now)
                """;
            item.Parameters.AddWithValue("$id", id);
            item.Parameters.AddWithValue("$now", now);
            var ordinal = item.Parameters.Add("$ordinal", SqliteType.Integer);
            var key = item.Parameters.Add("$key", SqliteType.Text);
            var data = item.Parameters.Add("$asset", SqliteType.Text);
            // Distinct selected originals remain visible even when policy skips their copy.
            var selection = assets.DistinctBy(asset => asset.StableKey).ToList();
            for (int i = 0; i < selection.Count; i++)
            {
                ordinal.Value = i;
                key.Value = selection[i].StableKey;
                data.Value = JsonSerializer.Serialize(selection[i], Json);
                item.ExecuteNonQuery();
            }
            tx.Commit();
            return id;
        }
        catch { Release(id); throw; }
    }

    public void Record(string jobId, TransferResult result, string? originalItemKey = null)
    {
        lock (leases)
        {
            RequireLease(jobId);
            using var db = Open();
            using var tx = db.BeginTransaction();
            using var item = db.CreateCommand();
            item.Transaction = tx;
            item.CommandText = """
                UPDATE transfer_job_items SET status=$status,result_json=$result,updated=$now
                WHERE job_id=$id AND media_key=$key AND status NOT IN ('Completed','Skipped')
                """;
            var now = UtcNow();
            item.Parameters.AddWithValue("$id", jobId);
            item.Parameters.AddWithValue("$key", originalItemKey ?? result.Asset.StableKey);
            item.Parameters.AddWithValue("$status", result.Status.ToString());
            item.Parameters.AddWithValue("$result", JsonSerializer.Serialize(result, Json));
            item.Parameters.AddWithValue("$now", now);
            if (item.ExecuteNonQuery() == 0)
            {
                item.CommandText = "SELECT COUNT(*) FROM transfer_job_items WHERE job_id=$id AND media_key=$key";
                if ((long)item.ExecuteScalar()! == 0) throw new InvalidOperationException("UnknownTransferHistoryItem");
            }
            else
            {
                using var header = db.CreateCommand();
                header.Transaction = tx;
                header.CommandText = "UPDATE transfer_jobs SET updated=$now WHERE id=$id";
                header.Parameters.AddWithValue("$id", jobId);
                header.Parameters.AddWithValue("$now", now);
                header.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void StartRetry(string jobId)
    {
        Acquire(jobId);
        try
        {
            using var db = Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                UPDATE transfer_jobs SET finished=NULL,updated=$now WHERE id=$id AND EXISTS
                (SELECT 1 FROM transfer_job_items WHERE job_id=$id AND status NOT IN ('Completed','Skipped'))
                """;
            cmd.Parameters.AddWithValue("$id", jobId);
            cmd.Parameters.AddWithValue("$now", UtcNow());
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("NoIncompleteHistoryItems");
        }
        catch { Release(jobId); throw; }
    }

    public void Finish(string jobId)
    {
        lock (leases)
        {
            RequireLease(jobId);
            try
            {
                using var db = Open();
                using var tx = db.BeginTransaction();
                using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE transfer_job_items SET status='Interrupted',updated=$now WHERE job_id=$id AND status IN ('Pending','Running');
                    UPDATE transfer_jobs SET finished=$now,updated=$now WHERE id=$id;
                    """;
                cmd.Parameters.AddWithValue("$id", jobId);
                cmd.Parameters.AddWithValue("$now", UtcNow());
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
            finally { Release(jobId); }
        }
    }

    private const string SummaryQuery = """
        SELECT j.id,j.device_json,j.options_json,j.album,j.created,j.updated,j.finished,COUNT(i.media_key),
            COUNT(CASE WHEN i.status='Completed' THEN 1 END),
            COUNT(CASE WHEN i.status='Skipped' THEN 1 END),
            COUNT(CASE WHEN i.status='Failed' THEN 1 END)
        FROM transfer_jobs j LEFT JOIN transfer_job_items i ON i.job_id=j.id
        """;

    public IReadOnlyList<TransferJobSummary> List()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = SummaryQuery + " GROUP BY j.id ORDER BY j.updated DESC,j.id";
        using var rows = cmd.ExecuteReader();
        var results = new List<TransferJobSummary>();
        while (rows.Read()) results.Add(Summary(rows));
        return results;
    }

    public TransferJobSnapshot? Read(string jobId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("$id", jobId);
        cmd.CommandText = SummaryQuery + " WHERE j.id=$id GROUP BY j.id";
        TransferJobSummary summary;
        using (var header = cmd.ExecuteReader())
        {
            if (!header.Read()) return null;
            summary = Summary(header);
        }
        cmd.CommandText = "SELECT asset_json,result_json,updated,status FROM transfer_job_items WHERE job_id=$id ORDER BY ordinal";
        using var rows = cmd.ExecuteReader();
        var items = new List<TransferHistoryItem>();
        while (rows.Read())
        {
            var status = Enum.Parse<TransferStatus>(rows.GetString(3));
            if (!summary.IsActive && status is TransferStatus.Pending or TransferStatus.Running) status = TransferStatus.Interrupted;
            items.Add(new(JsonSerializer.Deserialize<MediaAsset>(rows.GetString(0), Json)!,
                rows.IsDBNull(1) ? null : JsonSerializer.Deserialize<TransferResult>(rows.GetString(1), Json),
                Timestamp(rows.GetString(2)), status));
        }
        return new(summary, items);
    }

    private TransferJobSummary Summary(SqliteDataReader row)
    {
        var id = row.GetString(0);
        var total = row.GetInt32(7);
        var completed = row.GetInt32(8);
        var skipped = row.GetInt32(9);
        var failed = row.GetInt32(10);
        return new(id, JsonSerializer.Deserialize<DeviceInfo>(row.GetString(1), Json)!,
            JsonSerializer.Deserialize<TransferOptions>(row.GetString(2), Json)!,
            row.IsDBNull(3) ? null : row.GetString(3), Timestamp(row.GetString(4)), Timestamp(row.GetString(5)),
            row.IsDBNull(6) ? null : Timestamp(row.GetString(6)), total, completed, skipped, failed,
            total - completed - skipped - failed, row.IsDBNull(6) && IsActive(id));
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    private static string UtcNow() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Timestamp(string value) => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture);

    private string LockPath(string id) => Guid.TryParseExact(id, "N", out _)
        ? Path.Combine(lockDirectory, id + ".lock") : throw new ArgumentException("InvalidTransferJobId", nameof(id));

    private void Acquire(string id)
    {
        lock (leases)
        {
            if (leases.ContainsKey(id)) throw new InvalidOperationException("TransferJobAlreadyActive");
            // Windows releases the exclusive handle even if the transferring process crashes.
            leases.Add(id, new FileStream(LockPath(id), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose));
        }
    }

    private bool IsActive(string id)
    {
        try
        {
            using var probe = File.Open(LockPath(id), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { return true; }
    }

    private void RequireLease(string id)
    {
        if (!leases.ContainsKey(id)) throw new InvalidOperationException("TransferHistoryJobNotOpen");
    }

    private void Release(string id)
    {
        lock (leases)
        {
            if (leases.Remove(id, out var lease)) lease.Dispose();
        }
    }

    public void Dispose()
    {
        lock (leases)
        {
            foreach (var lease in leases.Values) lease.Dispose();
            leases.Clear();
        }
    }
}
