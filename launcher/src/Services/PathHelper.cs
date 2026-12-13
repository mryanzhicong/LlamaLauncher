using System.IO;

namespace LlamaLauncher.Services;

public static class PathHelper
{
    public static string BaseDirectory { get; } = DetectBaseDirectory();

    private static string DetectBaseDirectory()
    {
        var current = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var dir = new DirectoryInfo(current);

        // 第一轮：优先向上查找包含 bin\llama-server.exe 的真实运行根目录
        for (int i = 0; i < 10 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "bin", "llama-server.exe")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        // 第二轮：向上查找包含 models 或 PLAN.md 的根目录，跳过 C# 源码目录（避免源码 Models\ 文件夹在 Windows 大小写不敏感下误匹配）
        dir = new DirectoryInfo(current);
        for (int i = 0; i < 10 && dir != null; i++)
        {
            bool isSourceProjectDir = File.Exists(Path.Combine(dir.FullName, "LlamaLauncher.csproj"));
            if (!isSourceProjectDir &&
                (Directory.Exists(Path.Combine(dir.FullName, "models")) ||
                 File.Exists(Path.Combine(dir.FullName, "PLAN.md"))))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        // 若从其他工作目录启动，检查当前工作目录
        var cwd = Environment.CurrentDirectory;
        if (!File.Exists(Path.Combine(cwd, "LlamaLauncher.csproj")) &&
            (File.Exists(Path.Combine(cwd, "bin", "llama-server.exe")) ||
             Directory.Exists(Path.Combine(cwd, "models"))))
        {
            return Path.GetFullPath(cwd);
        }

        return current;
    }

    public static string ResolvePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var trimmed = path.Trim().Trim('"');
        if (Path.IsPathRooted(trimmed))
            return Path.GetFullPath(trimmed);

        return Path.GetFullPath(Path.Combine(BaseDirectory, trimmed));
    }

    public static string ToStoredPath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return string.Empty;

        try
        {
            var full = Path.GetFullPath(fullPath.Trim().Trim('"'));
            var baseFull = Path.GetFullPath(BaseDirectory);
            if (!baseFull.EndsWith(Path.DirectorySeparatorChar))
                baseFull += Path.DirectorySeparatorChar;

            if (full.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetRelativePath(BaseDirectory, full);
            }

            return full;
        }
        catch
        {
            return fullPath.Trim();
        }
    }
}
