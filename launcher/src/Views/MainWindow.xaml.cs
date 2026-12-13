using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using LlamaLauncher.ViewModels;
using WinForms = System.Windows.Forms;

namespace LlamaLauncher.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private WinForms.NotifyIcon? _trayIcon;
    private WinForms.ToolStripMenuItem? _stopMenuItem;
    private Icon? _generatedTrayIcon;
    private bool _isExiting;
    private bool _trayHintShown;

    public MainWindow()
    {
        InitializeComponent();

        var ver = typeof(MainWindow).Assembly.GetName().Version;
        if (ver != null)
        {
            Title = $"LlamaLauncher v{ver.Major}.{ver.Minor}.{ver.Build} — llama.cpp 启动管理器";
        }

        _viewModel = new MainViewModel();
        _viewModel.PromptForText = ShowInputDialog;
        _viewModel.LogsUpdated += OnLogsUpdated;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        DataContext = _viewModel;

        InitializeTrayIcon();
        Loaded += (_, _) =>
        {
            ClampToWorkArea();
            DisableFocusVisuals(this);
        };
    }

    private void ClampToWorkArea()
    {
        var wa = SystemParameters.WorkArea;
        if (Width > wa.Width - 16)
            Width = Math.Max(MinWidth, wa.Width - 16);
        if (Height > wa.Height - 12)
            Height = Math.Max(MinHeight, wa.Height - 12);

        Left = Math.Max(wa.Left, wa.Left + (wa.Width - Width) / 2);
        Top = Math.Max(wa.Top, wa.Top + (wa.Height - Height) / 2);
    }

    private static void DisableFocusVisuals(DependencyObject root)
    {
        if (root is FrameworkElement fe)
        {
            fe.FocusVisualStyle = null;
        }

        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DisableFocusVisuals(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
        }
    }

    private string? ShowInputDialog(string title, string prompt, string defaultValue)
    {
        var dialog = new InputDialog(title, prompt, defaultValue)
        {
            Owner = this
        };
        return dialog.ShowDialog() == true ? dialog.ResultText : null;
    }

    private void OnLogsUpdated()
    {
        if (_viewModel.AutoScrollLogs)
        {
            LogTextBox.ScrollToEnd();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.StatusText) or nameof(MainViewModel.IsServerActive))
        {
            UpdateTrayState();
        }
    }

    private void InitializeTrayIcon()
    {
        _generatedTrayIcon = CreateAppIcon();

        var menu = new WinForms.ContextMenuStrip();

        var showItem = new WinForms.ToolStripMenuItem("显示主界面");
        showItem.Click += (_, _) => Dispatcher.Invoke(RestoreFromTray);

        var openUiItem = new WinForms.ToolStripMenuItem("打开 Web UI");
        openUiItem.Click += (_, _) => Dispatcher.Invoke(() => _viewModel.OpenWebUi());

        _stopMenuItem = new WinForms.ToolStripMenuItem("停止服务");
        _stopMenuItem.Enabled = _viewModel.IsServerActive;
        _stopMenuItem.Click += async (_, _) => await Dispatcher.InvokeAsync(async () => await _viewModel.StopServerAsync());

        var exitItem = new WinForms.ToolStripMenuItem("退出并停止服务");
        exitItem.Click += async (_, _) => await Dispatcher.InvokeAsync(ExitApplicationAsync);

        menu.Items.Add(showItem);
        menu.Items.Add(openUiItem);
        menu.Items.Add(_stopMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = _generatedTrayIcon,
            Text = "LlamaLauncher - 已停止",
            ContextMenuStrip = menu,
            Visible = true
        };

        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
    }

    private void UpdateTrayState()
    {
        if (_trayIcon != null)
        {
            var tip = $"LlamaLauncher - {_viewModel.StatusText}";
            _trayIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        }

        if (_stopMenuItem != null)
        {
            _stopMenuItem.Enabled = _viewModel.IsServerActive;
        }
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (!_isExiting && _viewModel.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();

            if (!_trayHintShown && _trayIcon != null)
            {
                _trayHintShown = true;
                _trayIcon.ShowBalloonTip(
                    2500,
                    "LlamaLauncher 已最小化到托盘",
                    "服务继续在后台运行，双击托盘图标可恢复界面，右键可完全退出。",
                    WinForms.ToolTipIcon.Info);
            }
            return;
        }

        if (!_isExiting)
        {
            e.Cancel = true;
            await ExitApplicationAsync();
            return;
        }

        base.OnClosing(e);
    }

    private async Task ExitApplicationAsync()
    {
        if (_isExiting)
            return;

        _isExiting = true;
        try
        {
            await _viewModel.StopServerAsync();
        }
        catch
        {
        }

        CleanupTrayIcon();
        _viewModel.LogsUpdated -= OnLogsUpdated;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Dispose();

        Application.Current.Shutdown();
    }

    private void CleanupTrayIcon()
    {
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _generatedTrayIcon?.Dispose();
        _generatedTrayIcon = null;
    }

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new LinearGradientBrush(
            new Rectangle(0, 0, 32, 32),
            Color.FromArgb(255, 22, 163, 74),
            Color.FromArgb(255, 14, 116, 144),
            45f);
        g.FillEllipse(bgBrush, 1, 1, 30, 30);

        using var font = new Font("Segoe UI", 16f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
        using var textBrush = new SolidBrush(Color.White);
        var sf = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center
        };
        g.DrawString("L", font, textBrush, new RectangleF(0, 1, 32, 31), sf);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = System.Drawing.Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
