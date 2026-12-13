using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using LlamaLauncher.Models;

namespace LlamaLauncher.Services;

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string ConfigDirectory { get; }
    public string SettingsPath => Path.Combine(ConfigDirectory, "settings.json");
    public string PresetsPath => Path.Combine(ConfigDirectory, "presets.json");

    public ConfigService()
    {
        ConfigDirectory = Path.Combine(PathHelper.BaseDirectory, "config");
        Directory.CreateDirectory(ConfigDirectory);
    }

    public AppSettings LoadSettings()
    {
        if (File.Exists(SettingsPath))
        {
            try
            {
                var json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (settings != null)
                    return settings;
            }
            catch
            {
                // 配置损坏时回退默认值
            }
        }

        var defaults = new AppSettings();
        SaveSettings(defaults);
        return defaults;
    }

    public void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(SettingsPath, json);
    }

    public List<ServerPreset> LoadPresets(IReadOnlyList<ModelFileItem> mainModels, IReadOnlyList<ModelFileItem> mmprojModels)
    {
        if (File.Exists(PresetsPath))
        {
            try
            {
                var json = File.ReadAllText(PresetsPath);
                var presets = JsonSerializer.Deserialize<List<ServerPreset>>(json, JsonOptions);
                if (presets != null && presets.Count > 0)
                    return presets;
            }
            catch
            {
                // 预设文件损坏时回退默认预设
            }
        }

        var defaultPreset = CreateDefaultPreset(mainModels, mmprojModels);
        var list = new List<ServerPreset> { defaultPreset };
        SavePresets(list);
        return list;
    }

    public void SavePresets(IEnumerable<ServerPreset> presets)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var json = JsonSerializer.Serialize(presets.ToList(), JsonOptions);
        File.WriteAllText(PresetsPath, json);
    }

    public static ServerPreset CreateDefaultPreset(
        IReadOnlyList<ModelFileItem> mainModels,
        IReadOnlyList<ModelFileItem> mmprojModels)
    {
        var preferredModel = mainModels.FirstOrDefault(m =>
            m.FileName.Contains("gemma-4-26B", StringComparison.OrdinalIgnoreCase))
            ?? mainModels.FirstOrDefault();

        string modelPath = preferredModel?.RelativePath
            ?? @"models\google\gemma-4-26B-A4B-it-ultra-uncensored-heretic-Q4_K_M.gguf";

        ModelFileItem? matchedMmproj = null;
        if (preferredModel != null)
        {
            matchedMmproj = ModelScannerService.FindMatchingMmproj(preferredModel.FullPath, mmprojModels);
        }
        matchedMmproj ??= mmprojModels.FirstOrDefault(m =>
            m.FileName.Contains("gemma-4-26B", StringComparison.OrdinalIgnoreCase));

        string mmprojPath = matchedMmproj?.RelativePath
            ?? @"models\google\gemma-4-26B-A4B-it-mmproj-BF16.gguf";

        return new ServerPreset
        {
            Name = "Gemma-4-26B-A4B 聊天识图",
            ModelPath = modelPath,
            EnableVision = matchedMmproj != null || File.Exists(PathHelper.ResolvePath(mmprojPath)),
            MmprojPath = mmprojPath,
            Host = "0.0.0.0",
            Port = 8080,
            ApiKey = string.Empty,
            GpuLayers = 0,
            ContextSize = 8192,
            Threads = 12,
            BatchThreads = 16,
            ParallelSlots = 1,
            Reasoning = "off",
            UseJinja = true,
            Temperature = 1.0,
            TopP = 0.95,
            TopK = 64,
            ExtraArgs = string.Empty
        };
    }
}
