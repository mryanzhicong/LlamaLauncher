using System.Text.Json.Serialization;

namespace LlamaLauncher.Models;

public sealed class ServerPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "新预设";

    // 模型与视觉投影
    public string ModelPath { get; set; } = string.Empty;
    public bool EnableVision { get; set; } = true;
    public string MmprojPath { get; set; } = string.Empty;

    // 基础与网络
    public string Host { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 8080;
    public string ApiKey { get; set; } = string.Empty;

    // 硬件与性能
    public int GpuLayers { get; set; } = 0;
    public int ContextSize { get; set; } = 8192;
    public int Threads { get; set; } = 12;
    public int BatchThreads { get; set; } = 16;
    public int ParallelSlots { get; set; } = 1;

    // 对话与采样
    public string Reasoning { get; set; } = "off";
    public bool UseJinja { get; set; } = true;
    public double Temperature { get; set; } = 1.0;
    public double TopP { get; set; } = 0.95;
    public int TopK { get; set; } = 64;
    public string ExtraArgs { get; set; } = string.Empty;

    public ServerPreset Clone() => new()
    {
        Id = Id,
        Name = Name,
        ModelPath = ModelPath,
        EnableVision = EnableVision,
        MmprojPath = MmprojPath,
        Host = Host,
        Port = Port,
        ApiKey = ApiKey,
        GpuLayers = GpuLayers,
        ContextSize = ContextSize,
        Threads = Threads,
        BatchThreads = BatchThreads,
        ParallelSlots = ParallelSlots,
        Reasoning = Reasoning,
        UseJinja = UseJinja,
        Temperature = Temperature,
        TopP = TopP,
        TopK = TopK,
        ExtraArgs = ExtraArgs
    };

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "(未命名预设)" : Name;

    public override string ToString() => DisplayName;
}
