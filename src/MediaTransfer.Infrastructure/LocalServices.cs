using System.Runtime.InteropServices;
using System.Text.Json;
using MediaTransfer.Core;

namespace MediaTransfer.Infrastructure;

public sealed class DiskStorageProbe : IStorageProbe
{
    public StorageState Inspect(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
            return new(drive.AvailableFreeSpace, drive.DriveFormat);
        }
        // NAS semantics require separate qualification; mapped remote drives too.
        var root = Path.GetPathRoot(Path.GetFullPath(path))!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType == DriveType.Network)
            throw new IOException("NetworkDestinationNotQualified");
        if (!GetDiskFreeSpaceEx(path, out var available, out _, out _))
            throw new IOException("StorageUnavailable");
        return new(available > long.MaxValue ? long.MaxValue : (long)available, new DriveInfo(root).DriveFormat);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, out ulong total, out ulong free);
}

public sealed class JsonTransferLog(string path) : ITransferLog
{
    private readonly object sync = new();
    public void Event(string name, object fields)
    {
        lock (sync)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > 5 * 1024 * 1024)
                    File.Move(path, path + ".previous", overwrite: true);
                File.AppendAllText(path, JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, name, fields }) + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

public static class Services
{
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iPhoneMediaTransfer");
    public static string LogPath => Path.Combine(DataDirectory, "events.jsonl");
    public static string LastReportPath => Path.Combine(DataDirectory, "last-transfer.json");
    public static void Log(string name, object fields) => new JsonTransferLog(LogPath).Event(name, fields);
    public static (IMediaSource Source, IBackupIndex Index, TransferService Transfer) Create()
    {
        var source = new WpdMediaSource(Path.Combine(AppContext.BaseDirectory, "Imt.WpdWorker.exe"));
        var index = new SqliteBackupIndex(Path.Combine(DataDirectory, "backup.sqlite3"));
        var log = new JsonTransferLog(LogPath);
        return (source, index, new TransferService(source, index, new DiskStorageProbe(), log));
    }
}
