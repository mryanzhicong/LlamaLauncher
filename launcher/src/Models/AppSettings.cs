namespace LlamaLauncher.Models;

public sealed class AppSettings
{
    public string LlamaServerPath { get; set; } = @"bin\llama-server.exe";
    public string ModelsDirectory { get; set; } = "models";
    public string LastPresetId { get; set; } = string.Empty;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool AutoScrollLogs { get; set; } = true;
    public string PreferredLanIp { get; set; } = string.Empty;
}
