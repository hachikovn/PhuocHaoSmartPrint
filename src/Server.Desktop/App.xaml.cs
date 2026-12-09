using System.Drawing;
using System.IO;
using System.Windows;
using Server.Desktop.Services;
using Server.Desktop.ViewModels;
using Shared.Contracts;
using Shared.Core;
using Forms = System.Windows.Forms;

namespace Server.Desktop;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceMutexName = @"Local\PhuocHaoSmartPrintServerDesktop";
    private const string ShowWindowEventName = @"Local\PhuocHaoSmartPrintServerShowEvent";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private CancellationTokenSource? _ipcEventCts;
    private ServerAdminApiService? _apiService;
    private ServerMainViewModel? _viewModel;
    private MainWindow? _mainWindow;
    private Forms.NotifyIcon? _notifyIcon;
    private bool _allowTrueExit;
    private bool _shownHideBalloonOnce;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            try
            {
                var logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhuocHaoSmartPrint");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "server-desktop-error.log"),
                    $"[{DateTimeOffset.Now:o}] {args.Exception}\n\n");
            }
            catch { }

            System.Windows.MessageBox.Show(
                $"Lỗi giao diện Quản trị:\n{args.Exception.Message}",
                "Phước Hào Print Server",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        };

        bool isAutoStart = e.Args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
        var prefs = ServerUiPreferences.Load();
        if (isAutoStart && !prefs.StartWithWindows)
        {
            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            // Signal existing hidden/minimized instance to pop up to the foreground
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ShowWindowEventName);
                evt.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        _ipcEventCts = new CancellationTokenSource();
        _ = Task.Run(() => ListenForShowSignalLoop(_ipcEventCts.Token));

        _apiService = new ServerAdminApiService();
        _viewModel = new ServerMainViewModel(_apiService);
        _viewModel.RequestFullApplicationExitForUpdate += () =>
        {
            _allowTrueExit = true;
            _mainWindow?.Close();
            Shutdown();
        };

        InitializeServerTrayIcon();
        EnsureMainWindowCreated();

        if (!isAutoStart)
        {
            ShowAndActivateMainWindow();
        }

        await _viewModel.InitializeAsync();
    }

    private void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowTrueExit || _viewModel is { HideToTrayOnClose: false })
            return;

        e.Cancel = true;
        _mainWindow?.Hide();

        if (!_shownHideBalloonOnce && _notifyIcon is not null)
        {
            _shownHideBalloonOnce = true;
            _notifyIcon.ShowBalloonTip(
                3500,
                "Phước Hào Print Server đang chạy ngầm",
                "Bảng điều khiển đã thu gọn xuống khay hệ thống. Nhấp đúp biểu tượng PH để mở lại.",
                Forms.ToolTipIcon.Info);
        }
    }

    private void InitializeServerTrayIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "server.ico");
        var icon = File.Exists(iconPath) ? new Icon(iconPath) : SystemIcons.Application;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Phước Hào Print Server — Quản trị", null, (_, _) => ShowAndActivateMainWindow("Overview")).Font =
            new Font(menu.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Mở Tổng quan hệ thống", null, (_, _) => ShowAndActivateMainWindow("Overview"));
        menu.Items.Add("Quản lý máy in", null, (_, _) => ShowAndActivateMainWindow("Printers"));
        menu.Items.Add("Hàng đợi in", null, (_, _) => ShowAndActivateMainWindow("Queue"));
        menu.Items.Add("Bảo trì & Chẩn đoán", null, (_, _) => ShowAndActivateMainWindow("Diagnostics"));
        menu.Items.Add("Cấu hình hệ thống", null, (_, _) => ShowAndActivateMainWindow("Settings"));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Kiểm tra cập nhật phần mềm...", null, (_, _) =>
        {
            ShowAndActivateMainWindow("Overview");
            _viewModel?.CheckForUpdatesCommand.Execute(null);
        });
        menu.Items.Add($"Hỗ trợ Zalo: {BrandConstants.AuthorName} ({BrandConstants.SupportPhoneFormatted})", null, (_, _) =>
        {
            SupportContactHelper.OpenZaloSupportInBrowser();
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Thoát hoàn toàn giao diện Quản trị", null, (_, _) =>
        {
            _allowTrueExit = true;
            _mainWindow?.Close();
            Shutdown();
        });

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "Phước Hào Print Server — Quản trị",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => ShowAndActivateMainWindow();
    }

    private void EnsureMainWindowCreated()
    {
        if (_mainWindow is not null || _viewModel is null)
            return;

        var win = new MainWindow();
        win.Closing += OnMainWindowClosing;
        win.Closed += (_, _) => _mainWindow = null;
        win.DataContext = _viewModel;
        _mainWindow = win;
    }

    private void ShowAndActivateMainWindow(string? switchToTab = null)
    {
        EnsureMainWindowCreated();
        if (_mainWindow is null) return;
        if (!string.IsNullOrWhiteSpace(switchToTab) && _viewModel is not null)
            _viewModel.ActiveTab = switchToTab;

        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;

        _mainWindow.Topmost = true;
        _mainWindow.Activate();
        _mainWindow.Focus();
        _mainWindow.Topmost = false;
    }

    private void ListenForShowSignalLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _showWindowEvent is not null)
        {
            if (_showWindowEvent.WaitOne(500))
            {
                Dispatcher.InvokeAsync(() => ShowAndActivateMainWindow());
            }
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_ipcEventCts is not null)
        {
            await _ipcEventCts.CancelAsync();
            _ipcEventCts.Dispose();
        }
        _showWindowEvent?.Dispose();

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }

        if (_apiService is not null)
            await _apiService.DisposeAsync();

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
