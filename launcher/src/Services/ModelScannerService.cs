using System.IO;
using System.Text.RegularExpressions;
using LlamaLauncher.Models;

namespace LlamaLauncher.Services;

public sealed record ModelScanResult(
    List<ModelFileItem> MainModels,
    List<ModelFileItem> MmprojModels);

public sealed class ModelScannerService
{
    private static readonly Regex ShardRegex = new(
        @"-(?<index>\d{5})-of-(?<total>\d{5})\.gguf$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public ModelScanResult Scan(string modelsDirectory)
    {
        var mainModels = new List<ModelFileItem>();
        var mmprojModels = new List<ModelFileItem>();

        var rootDir = PathHelper.ResolvePath(modelsDirectory);
        if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
        {
            return new ModelScanResult(mainModels, mmprojModels);
        }

        string[] allFiles;
        try
        {
            allFiles = Directory.GetFiles(rootDir, "*.gguf", SearchOption.AllDirectories);
        }
        catch
        {
            return new ModelScanResult(mainModels, mmprojModels);
        }

        // 先统计多片拆分模型总大小与分片数
        var shardGroupSizes = new Dictionary<string, (long TotalBytes, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in allFiles)
        {
            var fileName = Path.GetFileName(file);
            var match = ShardRegex.Match(fileName);
            if (!match.Success)
                continue;

            var dir = Path.GetDirectoryName(file) ?? string.Empty;
            var prefix = fileName[..match.Index];
            var key = $"{dir}|{prefix}";
            long length = TryGetFileLength(file);

            if (shardGroupSizes.TryGetValue(key, out var existing))
            {
                shardGroupSizes[key] = (existing.TotalBytes + length, existing.Count + 1);
            }
            else
            {
                shardGroupSizes[key] = (length, 1);
            }
        }

        foreach (var file in allFiles)
        {
            var fileName = Path.GetFileName(file);
            var dir = Path.GetDirectoryName(file) ?? string.Empty;
            var isMmproj = fileName.Contains("mmproj", StringComparison.OrdinalIgnoreCase);

            long sizeBytes = TryGetFileLength(file);
            int shardCount = 1;

            var match = ShardRegex.Match(fileName);
            if (match.Success)
            {
                var shardIndex = int.Parse(match.Groups["index"].Value);
                if (shardIndex != 1)
                {
                    // 非首片拆分模型直接跳过，仅保留 00001-of-xxxxx 作为加载入口
                    continue;
                }

                var prefix = fileName[..match.Index];
                var key = $"{dir}|{prefix}";
                if (shardGroupSizes.TryGetValue(key, out var groupInfo))
                {
                    sizeBytes = groupInfo.TotalBytes;
                    shardCount = groupInfo.Count;
                }
            }

            var vendor = ExtractVendor(rootDir, file);
            var item = new ModelFileItem
            {
                Vendor = vendor,
                FileName = fileName,
                RelativePath = PathHelper.ToStoredPath(file),
                FullPath = Path.GetFullPath(file),
                DirectoryPath = Path.GetFullPath(dir),
                SizeBytes = sizeBytes,
                IsMmproj = isMmproj,
                ShardCount = shardCount
            };

            if (isMmproj)
                mmprojModels.Add(item);
            else
                mainModels.Add(item);
        }

        mainModels.Sort((a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Vendor, b.Vendor);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName);
        });

        mmprojModels.Sort((a, b) =>
        {
            int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Vendor, b.Vendor);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.FileName, b.FileName);
        });

        return new ModelScanResult(mainModels, mmprojModels);
    }

    public static ModelFileItem? FindMatchingMmproj(string? mainModelPath, IReadOnlyList<ModelFileItem> mmprojModels)
    {
        if (string.IsNullOrWhiteSpace(mainModelPath) || mmprojModels.Count == 0)
            return null;

        var resolvedMain = PathHelper.ResolvePath(mainModelPath);
        var mainDir = Path.GetDirectoryName(resolvedMain);
        if (string.IsNullOrWhiteSpace(mainDir))
            return null;

        var sameDirMmprojs = mmprojModels
            .Where(m => string.Equals(m.DirectoryPath, mainDir, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (sameDirMmprojs.Count == 0)
            return null;

        if (sameDirMmprojs.Count == 1)
            return sameDirMmprojs[0];

        // 同目录有多个 mmproj 时，按文件名前缀最长公共前缀匹配
        var mainStem = Path.GetFileNameWithoutExtension(resolvedMain);
        return sameDirMmprojs
            .OrderByDescending(m => CommonPrefixLength(mainStem, Path.GetFileNameWithoutExtension(m.FileName)))
            .First();
    }

    private static int CommonPrefixLength(string a, string b)
    {
        int len = Math.Min(a.Length, b.Length);
        int i = 0;
        while (i < len && char.ToLowerInvariant(a[i]) == char.ToLowerInvariant(b[i]))
            i++;
        return i;
    }

    private static string ExtractVendor(string modelsRoot, string filePath)
    {
        var relative = Path.GetRelativePath(modelsRoot, filePath);
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? parts[0] : "未分组";
    }

    private static long TryGetFileLength(string filePath)
    {
        try
        {
            return new FileInfo(filePath).Length;
        }
        catch
        {
            return 0;
        }
    }
}
