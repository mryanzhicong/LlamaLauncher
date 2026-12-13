using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using LlamaLauncher.Models;

namespace LlamaLauncher.Services;

public sealed record ProcessMetrics(double MemoryGb, TimeSpan Uptime);
public sealed record TokenSpeedMetrics(double? GenerationTps, double? PromptTps);

public sealed class LlamaProcessService : IDisposable
{
    private static readonly Regex PromptEvalTpsRegex = new(
        @"prompt\s+eval\s+time\s*=.*?,\s*(?<tps>\d+(?:\.\d+)?)\s*tokens\s+per\s+second",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex PromptProcessingTpsRegex = new(
        @"prompt\s+processing,.*?/\s*(?<tps>\d+(?:\.\d+)?)\s*tokens\s+per\s+second",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LiveGenTpsRegex = new(
        @"\btg\s*=\s*(?<tg>\d+(?:\.\d+)?)\s*t/s(?:,\s*tg_3s\s*=\s*(?<tg3s>\d+(?:\.\d+)?)\s*t/s)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex FinalGenTpsRegex = new(
        @"(?<!prompt\s)eval\s+time\s*=.*?,\s*(?<tps>\d+(?:\.\d+)?)\s*tokens\s+per\s+second",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly CommandBuilder _commandBuilder;
    private readonly HttpClient _httpClient;
    private readonly object _syncLock = new();

    private JobObject? _jobObject;
    private Process? _process;
    private CancellationTokenSource? _monitorCts;
    private DateTimeOffset _startTime;
    private volatile bool _stopRequested;
    private int _currentPort;
    private string _currentHealthHost = "127.0.0.1";
    private double? _lastGenTps;
    private double? _lastPromptTps;

    public event Action<ServerStatus, string?>? StatusChanged;
    public event Action<string>? LogReceived;
    public event Action<ProcessMetrics>? MetricsUpdated;
    public event Action<TokenSpeedMetrics>? TokenSpeedUpdated;

    public ServerStatus CurrentStatus { get; private set; } = ServerStatus.Stopped;
    public bool IsRunningOrLoading => CurrentStatus is ServerStatus.Loading or ServerStatus.Running;

    public LlamaProcessService(CommandBuilder commandBuilder)
    {
        _commandBuilder = commandBuilder;
        var handler = new HttpClientHandler { UseProxy = false };
        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(2)
        };
    }

    public (bool IsValid, string? ErrorMessage) ValidateBeforeStart(string llamaServerPath, ServerPreset preset)
    {
        var exePath = PathHelper.ResolvePath(llamaServerPath);
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return (false, $"未找到 llama-server 可执行文件：{exePath}");

        var modelPath = PathHelper.ResolvePath(preset.ModelPath);
        if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            return (false, $"未找到主模型文件：{modelPath}");

        if (preset.EnableVision)
        {
            var mmprojPath = PathHelper.ResolvePath(preset.MmprojPath);
            if (string.IsNullOrWhiteSpace(mmprojPath) || !File.Exists(mmprojPath))
                return (false, $"已启用视觉识图，但未找到 mmproj 文件：{mmprojPath}");
        }

        if (preset.Port is < 1 or > 65535)
            return (false, $"端口号无效：{preset.Port}（需在 1–65535 之间）");

        if (IsPortInUse(preset.Port))
            return (false, $"端口 {preset.Port} 已被其他程序占用，请更换端口或先停止占用进程。");

        return (true, null);
    }

    public async Task<(bool Started, string? ErrorMessage)> StartAsync(string llamaServerPath, ServerPreset preset)
    {
        if (IsRunningOrLoading)
            return (false, "服务已在运行中。");

        var (isValid, error) = ValidateBeforeStart(llamaServerPath, preset);
        if (!isValid)
        {
            EmitLog($"[启动校验失败] {error}");
            return (false, error);
        }

        var exePath = PathHelper.ResolvePath(llamaServerPath);
        var args = _commandBuilder.BuildArguments(preset);

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? PathHelper.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        _stopRequested = false;
        _currentPort = preset.Port;
        _currentHealthHost = ResolveHealthCheckHost(preset.Host);
        _startTime = DateTimeOffset.UtcNow;
        _lastGenTps = null;
        _lastPromptTps = null;
        TokenSpeedUpdated?.Invoke(new TokenSpeedMetrics(null, null));

        EmitLog($"[LlamaLauncher] 启动命令：{_commandBuilder.BuildPreview(llamaServerPath, preset)}");

        Process process;
        try
        {
            lock (_syncLock)
            {
                _jobObject?.Dispose();
                _jobObject = new JobObject();

                process = new Process
                {
                    StartInfo = startInfo,
                    EnableRaisingEvents = true
                };

                process.Exited += OnProcessExited;

                if (!process.Start())
                {
                    process.Dispose();
                    return (false, "无法启动 llama-server.exe 进程。");
                }

                if (!_jobObject.TryAddProcess(process.Handle))
                {
                    EmitLog("[LlamaLauncher] 警告：绑定 Win32 Job Object 未成功（可能当前环境已受父作业限制）。");
                }

                _process = process;
                _monitorCts?.Cancel();
                _monitorCts?.Dispose();
                _monitorCts = new CancellationTokenSource();
            }
        }
        catch (Exception ex)
        {
            SetStatus(ServerStatus.Error, $"启动失败：{ex.Message}");
            EmitLog($"[LlamaLauncher] 启动异常：{ex.Message}");
            return (false, ex.Message);
        }

        SetStatus(ServerStatus.Loading, "模型加载中...");

        var token = _monitorCts!.Token;
        _ = Task.Run(() => PumpStreamAsync(process.StandardOutput, token), token);
        _ = Task.Run(() => PumpStreamAsync(process.StandardError, token), token);
        _ = Task.Run(() => MonitorLoopAsync(process, _currentHealthHost, _currentPort, token), token);

        await Task.CompletedTask;
        return (true, null);
    }

    public async Task StopAsync()
    {
        Process? proc;
        CancellationTokenSource? cts;

        lock (_syncLock)
        {
            _stopRequested = true;
            proc = _process;
            cts = _monitorCts;
            _monitorCts = null;
        }

        cts?.Cancel();
        cts?.Dispose();

        if (proc != null)
        {
            try
            {
                if (!proc.HasExited)
                {
                    EmitLog("[LlamaLauncher] 正在停止 llama-server 进程...");
                    proc.Kill(entireProcessTree: true);
                    using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await proc.WaitForExitAsync(waitCts.Token);
                }
            }
            catch (Exception ex)
            {
                EmitLog($"[LlamaLauncher] 停止进程时发生提示：{ex.Message}");
            }
            finally
            {
                lock (_syncLock)
                {
                    if (ReferenceEquals(_process, proc))
                        _process = null;
                }
                proc.Exited -= OnProcessExited;
                proc.Dispose();
            }
        }

        lock (_syncLock)
        {
            _jobObject?.Dispose();
            _jobObject = null;
        }

        _lastGenTps = null;
        _lastPromptTps = null;
        MetricsUpdated?.Invoke(new ProcessMetrics(0, TimeSpan.Zero));
        TokenSpeedUpdated?.Invoke(new TokenSpeedMetrics(null, null));
        SetStatus(ServerStatus.Stopped, "已停止");
        EmitLog("[LlamaLauncher] 服务已停止。");
    }

    public async Task<(bool Started, string? ErrorMessage)> RestartAsync(string llamaServerPath, ServerPreset preset)
    {
        await StopAsync();
        await Task.Delay(300);
        return await StartAsync(llamaServerPath, preset);
    }

    private async Task PumpStreamAsync(StreamReader reader, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(token);
                if (line == null)
                    break;

                EmitLog(line);
                TryParseTokenSpeed(line);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            EmitLog($"[日志流结束] {ex.Message}");
        }
    }

    private async Task MonitorLoopAsync(Process process, string healthHost, int port, CancellationToken token)
    {
        var healthUrl = $"http://{healthHost}:{port}/health";
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                if (process.HasExited)
                    break;

                double memGb = 0;
                try
                {
                    process.Refresh();
                    memGb = process.WorkingSet64 / (1024.0 * 1024.0 * 1024.0);
                }
                catch
                {
                    // 进程可能刚退出
                }

                var uptime = DateTimeOffset.UtcNow - _startTime;
                MetricsUpdated?.Invoke(new ProcessMetrics(memGb, uptime));

                try
                {
                    using var response = await _httpClient.GetAsync(healthUrl, token);
                    if (response.StatusCode == HttpStatusCode.OK)
                    {
                        if (CurrentStatus != ServerStatus.Running)
                        {
                            SetStatus(ServerStatus.Running, "运行中");
                            EmitLog($"[LlamaLauncher] 健康检查通过，服务已就绪：http://{healthHost}:{port}");
                        }
                    }
                    else if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                    {
                        if (CurrentStatus != ServerStatus.Loading)
                        {
                            SetStatus(ServerStatus.Loading, "模型加载中...");
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // 启动初期端口尚未监听，保持 Loading 状态
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        var proc = sender as Process;
        int exitCode = 0;
        try
        {
            if (proc != null)
                exitCode = proc.ExitCode;
        }
        catch
        {
        }

        lock (_syncLock)
        {
            _monitorCts?.Cancel();
            if (ReferenceEquals(_process, proc))
                _process = null;
        }

        _lastGenTps = null;
        _lastPromptTps = null;
        MetricsUpdated?.Invoke(new ProcessMetrics(0, TimeSpan.Zero));
        TokenSpeedUpdated?.Invoke(new TokenSpeedMetrics(null, null));

        if (_stopRequested)
        {
            SetStatus(ServerStatus.Stopped, "已停止");
        }
        else if (exitCode != 0)
        {
            var msg = $"异常退出（退出码 {exitCode}）";
            EmitLog($"[LlamaLauncher] {msg}");
            SetStatus(ServerStatus.Error, msg);
        }
        else
        {
            EmitLog("[LlamaLauncher] llama-server 进程已退出。");
            SetStatus(ServerStatus.Stopped, "已停止");
        }
    }

    private void TryParseTokenSpeed(string line)
    {
        if (!line.Contains("t/s", StringComparison.OrdinalIgnoreCase) &&
            !line.Contains("tokens per second", StringComparison.OrdinalIgnoreCase))
            return;

        // 1. 生成过程中每 3 秒实时输出：n_gen = 216, tg = 9.61 t/s, tg_3s = 9.47 t/s
        var liveGenMatch = LiveGenTpsRegex.Match(line);
        if (liveGenMatch.Success)
        {
            var speedGroup = liveGenMatch.Groups["tg3s"].Success ? liveGenMatch.Groups["tg3s"] : liveGenMatch.Groups["tg"];
            if (double.TryParse(speedGroup.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var liveTps))
            {
                _lastGenTps = liveTps;
                TokenSpeedUpdated?.Invoke(new TokenSpeedMetrics(_lastGenTps, _lastPromptTps));
                return;
            }
        }

        // 2. 提示词预填实时进度：prompt processing, ..., t = 45.88 s / 36.86 tokens per second
        var promptProcMatch = PromptProcessingTpsRegex.Match(line);
        if (promptProcMatch.Success &&
            double.TryParse(promptProcMatch.Groups["tps"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var procTps))
        {
            _lastPromptTps = procTps;
            TokenSpeedUpdated?.Invoke(new TokenSpeedMetrics(_lastGenTps, _lastPromptTps));
            return;
        }

        // 3. 回合结束汇总：prompt eval time = ..., 36.86 tokens per second
        var promptEvalMatch = PromptEvalTpsRegex.Match(line);
        if (promptEvalMatch.Success &&
            double.TryParse(promptEvalMatch.Groups["tps"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var promptTps))
        {
            _lastPromptTps = promptTps;
            TokenSpeedUpdated?.Invoke(new TokenSpeedMetrics(_lastGenTps, _lastPromptTps));
            return;
        }

        // 4. 回合结束汇总：eval time = ..., 9.61 tokens per second（短回复未触发 tg_3s 时兜底）
        var finalGenMatch = FinalGenTpsRegex.Match(line);
        if (finalGenMatch.Success &&
            double.TryParse(finalGenMatch.Groups["tps"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var genTps))
        {
            _lastGenTps = genTps;
            TokenSpeedUpdated?.Invoke(new TokenSpeedMetrics(_lastGenTps, _lastPromptTps));
        }
    }

    private void SetStatus(ServerStatus status, string? detail)
    {
        CurrentStatus = status;
        StatusChanged?.Invoke(status, detail);
    }

    private void EmitLog(string message)
    {
        LogReceived?.Invoke(message);
    }

    private static string ResolveHealthCheckHost(string? configuredHost)
    {
        var h = (configuredHost ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(h) || h == "0.0.0.0" || h == "::")
            return "127.0.0.1";
        return h;
    }

    private static bool IsPortInUse(int port)
    {
        try
        {
            var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            return listeners.Any(ep => ep.Port == port);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            _stopRequested = true;
            _monitorCts?.Cancel();
            _monitorCts?.Dispose();
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
            }
            _process?.Dispose();
            _jobObject?.Dispose();
        }
        catch
        {
        }
        finally
        {
            _httpClient.Dispose();
        }
    }
}
