using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using MediaTransfer.Core;

namespace MediaTransfer.Infrastructure;

public sealed class SqliteBackupIndex : IBackupIndex
{
    private readonly string connectionString;
    public SqliteBackupIndex(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 30 }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS backups (
              media_key TEXT NOT NULL, destination TEXT NOT NULL COLLATE NOCASE,
              asset_json TEXT NOT NULL, size INTEGER NOT NULL, write_ticks INTEGER NOT NULL,
              sha256 TEXT, imported_at TEXT NOT NULL, PRIMARY KEY(media_key, destination));
            CREATE UNIQUE INDEX IF NOT EXISTS destination_index ON backups(destination);
            CREATE TABLE IF NOT EXISTS journal (
              job_id TEXT NOT NULL, media_key TEXT NOT NULL, device_id TEXT NOT NULL,
              asset_json TEXT NOT NULL, status TEXT NOT NULL, destination TEXT,
              error_code TEXT, updated_at TEXT NOT NULL, PRIMARY KEY(job_id, media_key));
            CREATE INDEX IF NOT EXISTS journal_device ON journal(device_id, status);
            PRAGMA user_version=1;
            """;
        command.ExecuteNonQuery();
    }
    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString); db.Open(); return db;
    }
    public Task<BackupEntry?> FindAsync(string key, string root, CancellationToken token, bool directChildrenOnly = false)
    {
        token.ThrowIfCancellationRequested();
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT asset_json,destination,size,write_ticks,sha256,imported_at FROM backups WHERE media_key=$key ORDER BY imported_at DESC";
        cmd.Parameters.AddWithValue("$key", key);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var destination = reader.GetString(1);
            try { DestinationPaths.EnsureUnderRoot(root, destination); }
            catch (IOException) { continue; }
            if (directChildrenOnly && !string.Equals(Path.GetDirectoryName(destination),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase)) continue;
            return Task.FromResult<BackupEntry?>(new(key, JsonSerializer.Deserialize<MediaAsset>(reader.GetString(0))!,
                destination, reader.GetInt64(2), reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture)));
        }
        return Task.FromResult<BackupEntry?>(null);
    }
    public Task RecordAsync(BackupEntry entry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var db = Open(); using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM backups WHERE destination=$path;
            INSERT INTO backups VALUES($key,$path,$asset,$size,$ticks,$sha,$at);
            """;
        cmd.Parameters.AddWithValue("$key", entry.Key); cmd.Parameters.AddWithValue("$path", entry.Destination);
        cmd.Parameters.AddWithValue("$asset", JsonSerializer.Serialize(entry.Asset));
        cmd.Parameters.AddWithValue("$size", entry.Size); cmd.Parameters.AddWithValue("$ticks", entry.DestinationWriteTicks);
        cmd.Parameters.AddWithValue("$sha", (object?)entry.Sha256 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$at", entry.ImportedAt.ToString("O"));
        cmd.ExecuteNonQuery(); tx.Commit(); return Task.CompletedTask;
    }
    public Task JournalAsync(string jobId, MediaAsset asset, TransferStatus status, string? destination, string? errorCode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO journal VALUES($job,$key,$device,$asset,$status,$path,$error,$at)
            ON CONFLICT(job_id,media_key) DO UPDATE SET status=$status,destination=$path,error_code=$error,updated_at=$at;
            """;
        cmd.Parameters.AddWithValue("$job", jobId); cmd.Parameters.AddWithValue("$key", asset.StableKey);
        cmd.Parameters.AddWithValue("$device", asset.DeviceId); cmd.Parameters.AddWithValue("$asset", JsonSerializer.Serialize(asset));
        cmd.Parameters.AddWithValue("$status", status.ToString()); cmd.Parameters.AddWithValue("$path", (object?)destination ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$error", (object?)errorCode ?? DBNull.Value); cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery(); return Task.CompletedTask;
    }
    public Task<IReadOnlyList<MediaAsset>> IncompleteAsync(string deviceId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = """
            WITH latest AS (
              SELECT *, ROW_NUMBER() OVER(PARTITION BY media_key ORDER BY updated_at DESC, rowid DESC) AS position
              FROM journal WHERE device_id=$device)
            SELECT asset_json FROM latest WHERE position=1 AND status IN ('Pending','Running','Failed','Cancelled','Interrupted');
            """;
        cmd.Parameters.AddWithValue("$device", deviceId); using var reader = cmd.ExecuteReader();
        var result = new List<MediaAsset>(); while (reader.Read()) result.Add(JsonSerializer.Deserialize<MediaAsset>(reader.GetString(0))!);
        return Task.FromResult<IReadOnlyList<MediaAsset>>(result);
    }
}
