namespace LlamaLauncher.Models;

public sealed class ModelFileItem
{
    public string Vendor { get; init; } = "未分组";
    public string FileName { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string DirectoryPath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public bool IsMmproj { get; init; }
    public int ShardCount { get; init; } = 1;

    public string SizeFormatted => FormatBytes(SizeBytes);

    public string DisplayLabel => ShardCount > 1
        ? $"[{Vendor}] {FileName} ({SizeFormatted}, 共 {ShardCount} 片)"
        : $"[{Vendor}] {FileName} ({SizeFormatted})";

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
        if (bytes >= 1024L * 1024)
            return $"{bytes / (1024.0 * 1024):0.#} MB";
        if (bytes >= 1024L)
            return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes} B";
    }

    public override string ToString() => DisplayLabel;
}
