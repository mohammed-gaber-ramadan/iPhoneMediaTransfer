namespace MediaTransfer.Core;

public sealed record DestinationDrive(string Root, bool IsReady, bool IsFixed, long AvailableBytes);

public static class DestinationRecommendation
{
    public const string FolderName = "iPhone Media";

    public static string Choose(IEnumerable<DestinationDrive> drives, string picturesPath)
    {
        var preferred = drives.FirstOrDefault(d => d.IsReady && d.IsFixed &&
            string.Equals(Path.GetPathRoot(d.Root), @"D:\", StringComparison.OrdinalIgnoreCase) && d.AvailableBytes > 0);
        return preferred != null ? Path.Combine(preferred.Root, FolderName) : Path.Combine(picturesPath, FolderName);
    }
}
