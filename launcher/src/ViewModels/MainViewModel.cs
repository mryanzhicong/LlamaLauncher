using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LlamaLauncher.Models;
using LlamaLauncher.Services;
using Microsoft.Win32;

namespace LlamaLauncher.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxLogLines = 2000;

    private readonly ConfigService _configService;
    private readonly ModelScannerService _scannerService;
    private readonly CommandBuilder _commandBuilder;
    private readonly LlamaProcessService _processService;
    private readonly NetworkService _networkService;
    private readonly FirewallService _firewallService;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _logFlushTimer;
    private readonly DispatcherTimer _toastTimer;

    private readonly object _logLock = new();
    private readonly Queue<string> _logRingBuffer = new(MaxLogLines + 16);
    private volatile bool _logsDirty;

    private AppSettings _settings;
    private bool _isLoadingPreset;
    private bool _isUpdatingSelection;

    public ObservableCollection<ServerPreset> Presets { get; } = [];
    public ObservableCollection<ModelFileItem> MainModels { get; } = [];
    public ObservableCollection<ModelFileItem> MmprojModels { get; } = [];
    public ObservableCollection<NetworkAdapterOption> LanAdapters { get; } = [];

    public ObservableCollection<string> HostOptions { get; } = ["0.0.0.0", "127.0.0.1"];
    public IReadOnlyList<string> GpuLayerOptions { get; } = ["0", "20", "99"];
    public IReadOnlyList<string> ContextSizeOptions { get; } = ["2048", "4096", "8192", "16384", "32768"];
    public IReadOnlyList<string> ReasoningOptions { get; } = ["off", "on", "auto"];

    // 预设选择
    [ObservableProperty] private ServerPreset? _selectedPreset;

    // 路径与模型
    [ObservableProperty] private string _llamaServerPath = @"bin\llama-server.exe";
    [ObservableProperty] private string _modelPath = string.Empty;
    [ObservableProperty] private ModelFileItem? _selectedMainModel;
    [ObservableProperty] private bool _enableVision = true;
    [ObservableProperty] private string _mmprojPath = string.Empty;
    [ObservableProperty] private ModelFileItem? _selectedMmprojModel;
    [ObservableProperty] private string _modelScanSummary = string.Empty;
    [ObservableProperty] private string _modelsDirectoryToolTip = string.Empty;

    // 基础与网络
    [ObservableProperty] private string _host = "0.0.0.0";
    [ObservableProperty] private int _port = 8080;
    [ObservableProperty] private string _apiKey = string.Empty;

    // 硬件与性能
    [ObservableProperty] private int _gpuLayers = 0;
    [ObservableProperty] private int _contextSize = 8192;
    [ObservableProperty] private int _threads = 12;
    [ObservableProperty] private int _batchThreads = 16;
    [ObservableProperty] private int _parallelSlots = 1;

    // 对话与采样
    [ObservableProperty] private string _reasoning = "off";
    [ObservableProperty] private bool _useJinja = true;
    [ObservableProperty] private double _temperature = 1.0;
    [ObservableProperty] private double _topP = 0.95;
    [ObservableProperty] private int _topK = 64;
    [ObservableProperty] private string _extraArgs = string.Empty;

    // 命令预览
    [ObservableProperty] private string _commandPreview = string.Empty;

    // 运行状态与监控
    [ObservableProperty] private ServerStatus _status = ServerStatus.Stopped;
    [ObservableProperty] private string _statusText = "已停止";
    [ObservableProperty] private Brush _statusBadgeBackground = new SolidColorBrush(Color.FromRgb(110, 118, 129));
    [ObservableProperty] private string _memoryText = "--";
    [ObservableProperty] private string _speedText = "--";
    [ObservableProperty] private string _speedToolTip = "最近一次推理的每秒生成 Token 数（t/s）";
    [ObservableProperty] private string _uptimeText = "--";
    [ObservableProperty] private string _toastMessage = string.Empty;
    [ObservableProperty] private bool _isToastVisible;

    // 局域网与二维码
    [ObservableProperty] private NetworkAdapterOption? _selectedLanAdapter;
    [ObservableProperty] private string _localUrl = "http://127.0.0.1:8080";
    [ObservableProperty] private string _lanUrl = "http://127.0.0.1:8080";
    [ObservableProperty] private string _lanApiUrl = "http://127.0.0.1:8080/v1";
    [ObservableProperty] private bool _isLanAccessEnabled = true;
    [ObservableProperty] private bool _canSelectLanAdapter = true;
    [ObservableProperty] private BitmapImage? _qrCodeImage;

    // 日志与行为
    [ObservableProperty] private string _logText = string.Empty;
    [ObservableProperty] private bool _autoScrollLogs = true;
    [ObservableProperty] private bool _minimizeToTrayOnClose = true;

    public Func<string, string, string, string?>? PromptForText { get; set; }
    public event Action? LogsUpdated;

    public bool IsServerRunning => Status == ServerStatus.Running;
    public bool IsServerActive => Status is ServerStatus.Loading or ServerStatus.Running;
    public bool CanEditServerConfig => !IsServerActive;

    public MainViewModel()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _configService = new ConfigService();
        _scannerService = new ModelScannerService();
        _commandBuilder = new CommandBuilder();
        _processService = new LlamaProcessService(_commandBuilder);
        _networkService = new NetworkService();
        _firewallService = new FirewallService();

        _processService.StatusChanged += OnProcessStatusChanged;
        _processService.LogReceived += OnProcessLogReceived;
        _processService.MetricsUpdated += OnProcessMetricsUpdated;
        _processService.TokenSpeedUpdated += OnTokenSpeedUpdated;

        _logFlushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => FlushLogsToUi(), _dispatcher);
        _logFlushTimer.Start();

        _toastTimer = new DispatcherTimer(TimeSpan.FromSeconds(3.5), DispatcherPriority.Background, (s, _) =>
        {
            (s as DispatcherTimer)?.Stop();
            IsToastVisible = false;
        }, _dispatcher);

        _settings = _configService.LoadSettings();
        LlamaServerPath = _settings.LlamaServerPath;
        AutoScrollLogs = _settings.AutoScrollLogs;
        MinimizeToTrayOnClose = _settings.MinimizeToTrayOnClose;

        RefreshModelsCore(preserveSelection: false);
        LoadPresetsInitial();
        RefreshNetworkCore();
        UpdateCommandPreview();
        UpdateUrlsAndQr();
    }

    private void LoadPresetsInitial()
    {
        var loaded = _configService.LoadPresets(MainModels, MmprojModels);
        Presets.Clear();
        foreach (var p in loaded)
            Presets.Add(p);

        var target = Presets.FirstOrDefault(p => p.Id == _settings.LastPresetId) ?? Presets.FirstOrDefault();
        SelectedPreset = target;
    }

    partial void OnSelectedPresetChanged(ServerPreset? value)
    {
        if (value == null)
            return;

        _isLoadingPreset = true;
        try
        {
            ModelPath = value.ModelPath;
            EnableVision = value.EnableVision;
            MmprojPath = value.MmprojPath;
            Host = string.IsNullOrWhiteSpace(value.Host) ? "0.0.0.0" : value.Host;
            Port = value.Port is > 0 and <= 65535 ? value.Port : 8080;
            ApiKey = value.ApiKey ?? string.Empty;
            GpuLayers = value.GpuLayers;
            ContextSize = value.ContextSize > 0 ? value.ContextSize : 8192;
            Threads = value.Threads > 0 ? value.Threads : 12;
            BatchThreads = value.BatchThreads > 0 ? value.BatchThreads : 16;
            ParallelSlots = value.ParallelSlots > 0 ? value.ParallelSlots : 1;
            Reasoning = string.IsNullOrWhiteSpace(value.Reasoning) ? "off" : value.Reasoning;
            UseJinja = value.UseJinja;
            Temperature = value.Temperature;
            TopP = value.TopP;
            TopK = value.TopK;
            ExtraArgs = value.ExtraArgs ?? string.Empty;

            SyncModelDropdownSelections();

            _settings.LastPresetId = value.Id;
            _configService.SaveSettings(_settings);
        }
        finally
        {
            _isLoadingPreset = false;
        }

        UpdateCommandPreview();
        UpdateUrlsAndQr();
        DeletePresetCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedMainModelChanged(ModelFileItem? value)
    {
        if (_isLoadingPreset || _isUpdatingSelection || value == null)
            return;

        _isUpdatingSelection = true;
        try
        {
            ModelPath = value.RelativePath;
            AutoLinkSameDirectoryMmproj(value.FullPath);
        }
        finally
        {
            _isUpdatingSelection = false;
        }

        UpdateCommandPreview();
    }

    partial void OnSelectedMmprojModelChanged(ModelFileItem? value)
    {
        if (_isLoadingPreset || _isUpdatingSelection)
            return;

        _isUpdatingSelection = true;
        try
        {
            MmprojPath = value?.RelativePath ?? string.Empty;
            if (value != null && !EnableVision)
                EnableVision = true;
        }
        finally
        {
            _isUpdatingSelection = false;
        }

        UpdateCommandPreview();
    }

    partial void OnLlamaServerPathChanged(string value)
    {
        _settings.LlamaServerPath = value;
        _configService.SaveSettings(_settings);
        UpdateCommandPreview();
    }

    partial void OnModelPathChanged(string value) => UpdateCommandPreview();
    partial void OnEnableVisionChanged(bool value) => UpdateCommandPreview();
    partial void OnMmprojPathChanged(string value) => UpdateCommandPreview();
    partial void OnApiKeyChanged(string value) => UpdateCommandPreview();
    partial void OnGpuLayersChanged(int value) => UpdateCommandPreview();
    partial void OnContextSizeChanged(int value) => UpdateCommandPreview();
    partial void OnThreadsChanged(int value) => UpdateCommandPreview();
    partial void OnBatchThreadsChanged(int value) => UpdateCommandPreview();
    partial void OnParallelSlotsChanged(int value) => UpdateCommandPreview();
    partial void OnReasoningChanged(string value) => UpdateCommandPreview();
    partial void OnUseJinjaChanged(bool value) => UpdateCommandPreview();
    partial void OnTemperatureChanged(double value) => UpdateCommandPreview();
    partial void OnTopPChanged(double value) => UpdateCommandPreview();
    partial void OnTopKChanged(int value) => UpdateCommandPreview();
    partial void OnExtraArgsChanged(string value) => UpdateCommandPreview();

    partial void OnHostChanged(string value)
    {
        UpdateCommandPreview();
        UpdateUrlsAndQr();
    }

    partial void OnPortChanged(int value)
    {
        UpdateCommandPreview();
        UpdateUrlsAndQr();
    }

    partial void OnSelectedLanAdapterChanged(NetworkAdapterOption? value)
    {
        if (value != null)
        {
            _settings.PreferredLanIp = value.IpAddress;
            _configService.SaveSettings(_settings);
        }
        UpdateUrlsAndQr();
    }

    partial void OnAutoScrollLogsChanged(bool value)
    {
        _settings.AutoScrollLogs = value;
        _configService.SaveSettings(_settings);
    }

    partial void OnMinimizeToTrayOnCloseChanged(bool value)
    {
        _settings.MinimizeToTrayOnClose = value;
        _configService.SaveSettings(_settings);
    }

    private void AutoLinkSameDirectoryMmproj(string mainModelFullPath)
    {
        var matched = ModelScannerService.FindMatchingMmproj(mainModelFullPath, MmprojModels);
        if (matched != null)
        {
            SelectedMmprojModel = matched;
            MmprojPath = matched.RelativePath;
            EnableVision = true;
            SetToast($"已自动关联同目录视觉模块：{matched.FileName}");
        }
        else
        {
            SelectedMmprojModel = null;
            MmprojPath = string.Empty;
            EnableVision = false;
            SetToast("同目录未找到 mmproj 视觉模块，已自动关闭视觉识图（可手动选择）。");
        }
    }

    private void SyncModelDropdownSelections()
    {
        _isUpdatingSelection = true;
        try
        {
            SelectedMainModel = EnsureAndFindModelItem(MainModels, ModelPath, isMmproj: false);
            SelectedMmprojModel = EnsureAndFindModelItem(MmprojModels, MmprojPath, isMmproj: true);
        }
        finally
        {
            _isUpdatingSelection = false;
        }
    }

    private static ModelFileItem? EnsureAndFindModelItem(
        ObservableCollection<ModelFileItem> collection,
        string? configuredPath,
        bool isMmproj)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
            return null;

        var resolved = PathHelper.ResolvePath(configuredPath);
        var existing = collection.FirstOrDefault(m =>
            string.Equals(m.FullPath, resolved, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return existing;

        long size = 0;
        try
        {
            if (File.Exists(resolved))
                size = new FileInfo(resolved).Length;
        }
        catch
        {
        }

        var external = new ModelFileItem
        {
            Vendor = "外部",
            FileName = Path.GetFileName(resolved),
            RelativePath = PathHelper.ToStoredPath(resolved),
            FullPath = resolved,
            DirectoryPath = Path.GetDirectoryName(resolved) ?? string.Empty,
            SizeBytes = size,
            IsMmproj = isMmproj,
            ShardCount = 1
        };
        collection.Add(external);
        return external;
    }

    private ServerPreset BuildCurrentPresetSnapshot(string? idOverride = null, string? nameOverride = null) => new()
    {
        Id = idOverride ?? SelectedPreset?.Id ?? Guid.NewGuid().ToString("N"),
        Name = nameOverride ?? SelectedPreset?.Name ?? "默认预设",
        ModelPath = ModelPath.Trim(),
        EnableVision = EnableVision,
        MmprojPath = MmprojPath.Trim(),
        Host = string.IsNullOrWhiteSpace(Host) ? "0.0.0.0" : Host.Trim(),
        Port = Port is > 0 and <= 65535 ? Port : 8080,
        ApiKey = ApiKey.Trim(),
        GpuLayers = GpuLayers,
        ContextSize = ContextSize > 0 ? ContextSize : 8192,
        Threads = Threads > 0 ? Threads : 12,
        BatchThreads = BatchThreads > 0 ? BatchThreads : 16,
        ParallelSlots = ParallelSlots > 0 ? ParallelSlots : 1,
        Reasoning = string.IsNullOrWhiteSpace(Reasoning) ? "off" : Reasoning.Trim(),
        UseJinja = UseJinja,
        Temperature = Temperature,
        TopP = TopP,
        TopK = TopK,
        ExtraArgs = ExtraArgs.Trim()
    };

    private void UpdateCommandPreview()
    {
        CommandPreview = _commandBuilder.BuildPreview(LlamaServerPath, BuildCurrentPresetSnapshot());
    }

    private void UpdateUrlsAndQr()
    {
        var effectivePort = Port is > 0 and <= 65535 ? Port : 8080;
        var hostTrimmed = (Host ?? string.Empty).Trim();

        bool isWildcard = string.IsNullOrEmpty(hostTrimmed) || hostTrimmed == "0.0.0.0" || hostTrimmed == "::";
        bool isLoopback = string.Equals(hostTrimmed, "127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(hostTrimmed, "localhost", StringComparison.OrdinalIgnoreCase);

        if (isLoopback)
        {
            LocalUrl = $"http://127.0.0.1:{effectivePort}";
            IsLanAccessEnabled = false;
            CanSelectLanAdapter = false;
            LanUrl = LocalUrl;
        }
        else if (isWildcard)
        {
            LocalUrl = $"http://127.0.0.1:{effectivePort}";
            var lanIp = SelectedLanAdapter?.IpAddress ?? "127.0.0.1";
            IsLanAccessEnabled = true;
            CanSelectLanAdapter = true;
            LanUrl = $"http://{lanIp}:{effectivePort}";
        }
        else
        {
            // 绑定到指定网卡 IP（例如仅绑定移动热点 192.168.137.1）：自动同步右侧网卡显示并锁定，避免歧义
            var matchedAdapter = LanAdapters.FirstOrDefault(a =>
                string.Equals(a.IpAddress, hostTrimmed, StringComparison.OrdinalIgnoreCase));
            if (matchedAdapter != null && !ReferenceEquals(SelectedLanAdapter, matchedAdapter))
            {
                SelectedLanAdapter = matchedAdapter;
            }

            LocalUrl = $"http://{hostTrimmed}:{effectivePort}";
            IsLanAccessEnabled = true;
            CanSelectLanAdapter = false;
            LanUrl = LocalUrl;
        }

        LanApiUrl = $"{LanUrl}/v1";
        QrCodeImage = IsLanAccessEnabled ? _networkService.GenerateQrCode(LanUrl) : null;
    }

    [RelayCommand]
    private void RefreshModels()
    {
        RefreshModelsCore(preserveSelection: true);
        SetToast($"扫描完成：找到 {MainModels.Count} 个主模型、{MmprojModels.Count} 个视觉模块。");
    }

    private void RefreshModelsCore(bool preserveSelection)
    {
        var scan = _scannerService.Scan(_settings.ModelsDirectory);

        _isUpdatingSelection = true;
        try
        {
            MainModels.Clear();
            foreach (var item in scan.MainModels)
                MainModels.Add(item);

            MmprojModels.Clear();
            foreach (var item in scan.MmprojModels)
                MmprojModels.Add(item);
        }
        finally
        {
            _isUpdatingSelection = false;
        }

        if (preserveSelection)
            SyncModelDropdownSelections();

        var resolvedModelsDir = PathHelper.ResolvePath(_settings.ModelsDirectory);
        ModelScanSummary = $"已扫描 {MainModels.Count} 个主模型 · {MmprojModels.Count} 个视觉模块";
        ModelsDirectoryToolTip = $"当前模型目录：{resolvedModelsDir}";
    }

    [RelayCommand]
    private void SelectModelsFolder()
    {
        var currentDir = PathHelper.ResolvePath(_settings.ModelsDirectory);
        var dlg = new OpenFolderDialog
        {
            Title = "选择 GGUF 模型根目录（自动递归扫描子目录）",
            InitialDirectory = Directory.Exists(currentDir) ? currentDir : PathHelper.BaseDirectory
        };

        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.FolderName))
            return;

        _settings.ModelsDirectory = PathHelper.ToStoredPath(dlg.FolderName);
        _configService.SaveSettings(_settings);
        RefreshModelsCore(preserveSelection: true);
        SetToast($"已切换模型目录：{_settings.ModelsDirectory}（找到 {MainModels.Count} 个主模型、{MmprojModels.Count} 个视觉模块）");
    }

    [RelayCommand]
    private void OpenModelsFolder()
    {
        try
        {
            var dir = PathHelper.ResolvePath(_settings.ModelsDirectory);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetToast($"打开模型目录失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void RefreshNetwork()
    {
        RefreshNetworkCore();
        SetToast($"已刷新网卡列表，共检测到 {LanAdapters.Count} 个可用地址。");
    }

    private void RefreshNetworkCore()
    {
        var adapters = _networkService.GetLanIpv4Addresses();
        var previousIp = SelectedLanAdapter?.IpAddress ?? _settings.PreferredLanIp;

        LanAdapters.Clear();
        foreach (var adapter in adapters)
            LanAdapters.Add(adapter);

        SelectedLanAdapter = LanAdapters.FirstOrDefault(a =>
            string.Equals(a.IpAddress, previousIp, StringComparison.OrdinalIgnoreCase))
            ?? LanAdapters.FirstOrDefault();

        // 将本机网卡 IP（如移动热点 192.168.137.1）加入 --host 下拉候选项，方便一键单网卡绑定隔离
        HostOptions.Clear();
        HostOptions.Add("0.0.0.0");
        HostOptions.Add("127.0.0.1");
        foreach (var adapter in LanAdapters)
        {
            if (!HostOptions.Contains(adapter.IpAddress, StringComparer.OrdinalIgnoreCase))
                HostOptions.Add(adapter.IpAddress);
        }
    }

    [RelayCommand]
    private void BrowseLlamaServer()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 llama-server.exe",
            Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            InitialDirectory = GetInitialDirectory(LlamaServerPath, Path.Combine(PathHelper.BaseDirectory, "bin"))
        };
        if (dlg.ShowDialog() == true)
        {
            LlamaServerPath = PathHelper.ToStoredPath(dlg.FileName);
        }
    }

    [RelayCommand]
    private void BrowseMainModel()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择主模型 GGUF 文件",
            Filter = "GGUF 模型 (*.gguf)|*.gguf|所有文件 (*.*)|*.*",
            InitialDirectory = GetInitialDirectory(ModelPath, Path.Combine(PathHelper.BaseDirectory, "models"))
        };
        if (dlg.ShowDialog() == true)
        {
            ModelPath = PathHelper.ToStoredPath(dlg.FileName);
            SyncModelDropdownSelections();
            AutoLinkSameDirectoryMmproj(dlg.FileName);
            UpdateCommandPreview();
        }
    }

    [RelayCommand]
    private void BrowseMmproj()
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择视觉模块 mmproj GGUF 文件",
            Filter = "GGUF 视觉模块 (*.gguf)|*.gguf|所有文件 (*.*)|*.*",
            InitialDirectory = GetInitialDirectory(MmprojPath, Path.Combine(PathHelper.BaseDirectory, "models"))
        };
        if (dlg.ShowDialog() == true)
        {
            MmprojPath = PathHelper.ToStoredPath(dlg.FileName);
            EnableVision = true;
            SyncModelDropdownSelections();
            UpdateCommandPreview();
        }
    }

    [RelayCommand]
    private void SavePreset()
    {
        if (SelectedPreset == null)
        {
            SavePresetAs();
            return;
        }

        var updated = BuildCurrentPresetSnapshot(SelectedPreset.Id, SelectedPreset.Name);
        int idx = Presets.IndexOf(SelectedPreset);
        if (idx >= 0)
        {
            Presets[idx] = updated;
            _isLoadingPreset = true;
            SelectedPreset = updated;
            _isLoadingPreset = false;
        }

        _configService.SavePresets(Presets);
        _settings.LastPresetId = updated.Id;
        _configService.SaveSettings(_settings);
        SetToast($"预设“{updated.Name}”已保存。");
    }

    [RelayCommand]
    private void SavePresetAs()
    {
        var defaultName = SelectedPreset != null ? $"{SelectedPreset.Name} - 副本" : "新预设";
        var name = PromptForText?.Invoke("另存为预设", "请输入新预设名称：", defaultName);
        if (string.IsNullOrWhiteSpace(name))
            return;

        var created = BuildCurrentPresetSnapshot(Guid.NewGuid().ToString("N"), name.Trim());
        Presets.Add(created);
        SelectedPreset = created;
        _configService.SavePresets(Presets);
        SetToast($"已创建预设“{created.Name}”。");
    }

    [RelayCommand]
    private void NewPreset()
    {
        var name = PromptForText?.Invoke("新建预设", "请输入新预设名称：", $"预设 {Presets.Count + 1}");
        if (string.IsNullOrWhiteSpace(name))
            return;

        var preset = ConfigService.CreateDefaultPreset(MainModels, MmprojModels);
        preset.Id = Guid.NewGuid().ToString("N");
        preset.Name = name.Trim();

        Presets.Add(preset);
        SelectedPreset = preset;
        _configService.SavePresets(Presets);
        SetToast($"已新建预设“{preset.Name}”。");
    }

    [RelayCommand(CanExecute = nameof(CanDeletePreset))]
    private void DeletePreset()
    {
        if (SelectedPreset == null || Presets.Count <= 1)
            return;

        var target = SelectedPreset;
        var confirm = MessageBox.Show(
            $"确定删除预设“{target.Name}”吗？",
            "删除预设",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        int idx = Presets.IndexOf(target);
        Presets.Remove(target);
        SelectedPreset = Presets[Math.Clamp(idx, 0, Presets.Count - 1)];
        _configService.SavePresets(Presets);
        SetToast($"已删除预设“{target.Name}”。");
        DeletePresetCommand.NotifyCanExecuteChanged();
    }

    private bool CanDeletePreset() => Presets.Count > 1 && SelectedPreset != null;

    [RelayCommand]
    private void OpenPresetsFile()
    {
        try
        {
            if (!File.Exists(_configService.PresetsPath))
                _configService.SavePresets(Presets);

            try
            {
                Process.Start(new ProcessStartInfo(_configService.PresetsPath) { UseShellExecute = true });
            }
            catch
            {
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{_configService.PresetsPath}\"") { UseShellExecute = true });
            }

            SetToast($"已打开预设文件：{_configService.PresetsPath}");
        }
        catch (Exception ex)
        {
            SetToast($"打开预设文件失败：{ex.Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartServer))]
    public async Task StartServerAsync()
    {
        var snapshot = BuildCurrentPresetSnapshot();
        var (started, error) = await _processService.StartAsync(LlamaServerPath, snapshot);
        if (!started && !string.IsNullOrWhiteSpace(error))
        {
            SetToast(error);
            MessageBox.Show(error, "启动校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool CanStartServer() => !IsServerActive;

    [RelayCommand(CanExecute = nameof(CanStopServer))]
    public async Task StopServerAsync()
    {
        await _processService.StopAsync();
    }

    private bool CanStopServer() => IsServerActive;

    [RelayCommand(CanExecute = nameof(CanStopServer))]
    public async Task RestartServerAsync()
    {
        var snapshot = BuildCurrentPresetSnapshot();
        var (started, error) = await _processService.RestartAsync(LlamaServerPath, snapshot);
        if (!started && !string.IsNullOrWhiteSpace(error))
        {
            SetToast(error);
            MessageBox.Show(error, "重启失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    [RelayCommand]
    public void OpenWebUi()
    {
        try
        {
            Process.Start(new ProcessStartInfo(LocalUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetToast($"打开浏览器失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private void CopyCommand()
    {
        CopyToClipboard(CommandPreview, "已复制启动命令到剪贴板。");
    }

    [RelayCommand]
    private void CopyLanUrl()
    {
        CopyToClipboard(LanUrl, $"已复制局域网地址：{LanUrl}");
    }

    [RelayCommand]
    private void CopyLanApiUrl()
    {
        CopyToClipboard(LanApiUrl, $"已复制 API 地址：{LanApiUrl}");
    }

    [RelayCommand]
    private async Task AllowFirewallPortAsync()
    {
        var effectivePort = Port is > 0 and <= 65535 ? Port : 8080;
        var (success, message) = await _firewallService.AllowInboundPortAsync(effectivePort);
        AppendLog($"[防火墙] {message}");
        SetToast(message);
        if (!success)
        {
            MessageBox.Show(message, "防火墙配置", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    [RelayCommand]
    private void ClearLogs()
    {
        lock (_logLock)
        {
            _logRingBuffer.Clear();
            _logsDirty = false;
        }
        LogText = string.Empty;
    }

    [RelayCommand]
    private void CopyLogs()
    {
        CopyToClipboard(LogText, "已复制全部日志到剪贴板。");
    }

    private void OnProcessStatusChanged(ServerStatus newStatus, string? detail)
    {
        _dispatcher.InvokeAsync(() =>
        {
            Status = newStatus;
            StatusText = newStatus switch
            {
                ServerStatus.Stopped => "已停止",
                ServerStatus.Loading => "模型加载中...",
                ServerStatus.Running => "运行中",
                ServerStatus.Error => string.IsNullOrWhiteSpace(detail) ? "异常退出" : detail,
                _ => "未知"
            };

            StatusBadgeBackground = newStatus switch
            {
                ServerStatus.Stopped => new SolidColorBrush(Color.FromRgb(110, 118, 129)),
                ServerStatus.Loading => new SolidColorBrush(Color.FromRgb(217, 119, 6)),
                ServerStatus.Running => new SolidColorBrush(Color.FromRgb(22, 163, 74)),
                ServerStatus.Error => new SolidColorBrush(Color.FromRgb(220, 38, 38)),
                _ => new SolidColorBrush(Color.FromRgb(110, 118, 129))
            };

            OnPropertyChanged(nameof(IsServerRunning));
            OnPropertyChanged(nameof(IsServerActive));
            OnPropertyChanged(nameof(CanEditServerConfig));

            StartServerCommand.NotifyCanExecuteChanged();
            StopServerCommand.NotifyCanExecuteChanged();
            RestartServerCommand.NotifyCanExecuteChanged();
        });
    }

    private void OnProcessLogReceived(string line)
    {
        AppendLog(line);
    }

    private void AppendLog(string line)
    {
        lock (_logLock)
        {
            _logRingBuffer.Enqueue(line);
            while (_logRingBuffer.Count > MaxLogLines)
            {
                _logRingBuffer.Dequeue();
            }
            _logsDirty = true;
        }
    }

    private void FlushLogsToUi()
    {
        if (!_logsDirty)
            return;

        string snapshot;
        lock (_logLock)
        {
            if (!_logsDirty)
                return;

            var sb = new StringBuilder(_logRingBuffer.Count * 64);
            foreach (var line in _logRingBuffer)
            {
                sb.AppendLine(line);
            }
            snapshot = sb.ToString();
            _logsDirty = false;
        }

        LogText = snapshot;
        LogsUpdated?.Invoke();
    }

    private void OnProcessMetricsUpdated(ProcessMetrics metrics)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (metrics.MemoryGb <= 0 && metrics.Uptime <= TimeSpan.Zero)
            {
                MemoryText = "--";
                UptimeText = "--";
                return;
            }

            MemoryText = $"{metrics.MemoryGb:0.00} GB";
            UptimeText = metrics.Uptime.TotalHours >= 1
                ? $"{(int)metrics.Uptime.TotalHours:00}:{metrics.Uptime.Minutes:00}:{metrics.Uptime.Seconds:00}"
                : $"{metrics.Uptime.Minutes:00}:{metrics.Uptime.Seconds:00}";
        });
    }

    private void OnTokenSpeedUpdated(TokenSpeedMetrics speed)
    {
        _dispatcher.InvokeAsync(() =>
        {
            if (speed.GenerationTps is { } gen)
            {
                SpeedText = $"{gen:0.0} t/s";
                SpeedToolTip = speed.PromptTps is { } prompt
                    ? $"最近一次推理：生成 {gen:0.00} t/s · 提示词处理 {prompt:0.00} t/s"
                    : $"最近一次推理：生成 {gen:0.00} t/s";
            }
            else if (speed.PromptTps is { } promptOnly)
            {
                SpeedText = $"{promptOnly:0.0} t/s";
                SpeedToolTip = $"提示词处理中/最近一次：{promptOnly:0.00} t/s";
            }
            else
            {
                SpeedText = "--";
                SpeedToolTip = "最近一次推理的每秒生成 Token 数（t/s）";
            }
        });
    }

    private void CopyToClipboard(string text, string feedback)
    {
        try
        {
            Clipboard.SetText(text ?? string.Empty);
            SetToast(feedback);
        }
        catch (Exception ex)
        {
            SetToast($"复制失败：{ex.Message}");
        }
    }

    private void SetToast(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            IsToastVisible = false;
            ToastMessage = string.Empty;
            _toastTimer.Stop();
            return;
        }

        ToastMessage = message;
        IsToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private static string GetInitialDirectory(string currentPath, string fallbackDir)
    {
        var resolved = PathHelper.ResolvePath(currentPath);
        if (!string.IsNullOrWhiteSpace(resolved))
        {
            var dir = File.Exists(resolved) ? Path.GetDirectoryName(resolved) : resolved;
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                return dir;
        }

        return Directory.Exists(fallbackDir) ? fallbackDir : PathHelper.BaseDirectory;
    }

    public void Dispose()
    {
        _logFlushTimer.Stop();
        _toastTimer.Stop();
        _processService.StatusChanged -= OnProcessStatusChanged;
        _processService.LogReceived -= OnProcessLogReceived;
        _processService.MetricsUpdated -= OnProcessMetricsUpdated;
        _processService.TokenSpeedUpdated -= OnTokenSpeedUpdated;
        _processService.Dispose();
    }
}
