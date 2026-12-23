using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using Client.Desktop;
using Client.Service;
using Client.Service.Data;
using Client.VirtualPrinter;
using Microsoft.EntityFrameworkCore;
using Shared.Contracts;
using Shared.Core;
using Shared.Networking;
using Forms = System.Windows.Forms;

namespace Client.Tray;

public partial class App : System.Windows.Application
{
    public const string SingleInstanceMutexName = @"Local\PhuocHaoSmartPrintClientTray";
    public const string ShowClientWindowEventName = @"Local\PhuocHaoSmartPrintClientShowEvent";

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private Forms.NotifyIcon? _notifyIcon;
    private Forms.ToolStripMenuItem? _statusItem;
    private ClientRuntimeEngine? _engine;
    private ClientSettingsAndQueueWindow? _settingsWindow;
    private CancellationTokenSource? _ipcListenCts;
    private bool _shownHideBalloonOnce;

    private Icon? _iconConnected;
    private Icon? _iconWarning;
    private Icon? _iconError;
    private Icon? _iconPrinting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            System.Windows.MessageBox.Show(
                $"Đã xảy ra lỗi giao diện Client:\n{args.Exception.Message}",
                "Phước Hào Smart Print Client",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        };

        bool isAutoStart = e.Args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));
        bool isPostInstall = e.Args.Any(a => string.Equals(a, "--postinstall", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            // Only open window when user explicitly clicked Desktop/Start Menu shortcut!
            if (!isAutoStart && !isPostInstall)
            {
                try
                {
                    using var evt = EventWaitHandle.OpenExisting(ShowClientWindowEventName);
                    evt.Set();
                }
                catch { }
            }
            Shutdown();
            return;
        }

        LoadTrayIcons();

        var dataRoot = AppPaths.GetClientDataRoot();
        var logger = LoggingConfigurator.CreateLogger(dataRoot, "client-tray");
        var dbOptions = new DbContextOptionsBuilder<ClientDbContext>()
            .UseSqlite($"Data Source={Path.Combine(dataRoot, "client.db")};Cache=Shared")
            .Options;

        _engine = new ClientRuntimeEngine(new TrayClientDbFactory(dbOptions), logger, dataRoot);
        _engine.ConnectionStateChanged += (state, summaryVi) =>
            Dispatcher.InvokeAsync(() => UpdateTrayVisualState(state, summaryVi));
        _engine.ToastNotificationRequested += (title, body, sev) =>
            Dispatcher.InvokeAsync(() => ShowToastNotification(title, body, sev));
        _engine.JobCapturedForInteractiveUi += captured =>
            Dispatcher.InvokeAsync(() => OpenPrintDialogInForeground(captured));

        bool externalServiceActive = await ProbeExternalClientServiceAsync();

        await _engine.StartAsync(
            hostVirtualPrinterListeners: !externalServiceActive,
            hostNamedPipeServer: !externalServiceActive);

        var settings = await _engine.GetSettingsAsync();
        if (isAutoStart && !settings.StartWithWindows)
        {
            Shutdown();
            return;
        }

        InitializeNotifyIcon();

        _ipcListenCts = new CancellationTokenSource();
        _showWindowEvent = CreateCrossElevationAutoResetEvent(ShowClientWindowEventName);
        _ = Task.Run(() => ListenForShowWindowSignalLoop(_ipcListenCts.Token));
        _ = Task.Run(() => PeriodicUpdateCheckLoopAsync(_ipcListenCts.Token));

        if (externalServiceActive)
        {
            _ = Task.Run(() => SubscribeToExternalServicePipeAsync(_ipcListenCts.Token));
        }

        // Window visibility rules:
        // 1) --autostart (Windows boot/logon): ALWAYS stay hidden in System Tray only!
        // 2) --postinstall (Installer finished): ONLY show window on first-time fresh install when never paired yet; stay hidden on upgrades!
        // 3) Direct user launch (Desktop/Start Menu shortcut): ALWAYS show window!
        bool isAlreadyPaired = !string.IsNullOrWhiteSpace(settings.PairedServerId);
        if (!isAutoStart && (!isPostInstall || !isAlreadyPaired))
        {
            OpenSettingsTab(0);
        }
    }

    private static EventWaitHandle CreateCrossElevationAutoResetEvent(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                var security = new System.Security.AccessControl.EventWaitHandleSecurity();
                security.AddAccessRule(new System.Security.AccessControl.EventWaitHandleAccessRule(
                    new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.AuthenticatedUserSid, null),
                    System.Security.AccessControl.EventWaitHandleRights.FullControl,
                    System.Security.AccessControl.AccessControlType.Allow));
                return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, security);
            }
            catch { }
        }
        return new EventWaitHandle(false, EventResetMode.AutoReset, name);
    }

    private void InitializeNotifyIcon()
    {
        var menu = new Forms.ContextMenuStrip();

        _statusItem = new Forms.ToolStripMenuItem("Trạng thái: Đang khởi tạo...") { Enabled = false };
        menu.Items.Add(_statusItem);
        menu.Items.Add(new Forms.ToolStripSeparator());

        menu.Items.Add("Mở Phước Hào Print Client", null, (_, _) => OpenSettingsTab(0)).Font =
            new Font(menu.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add("Danh sách máy in & Cài đặt", null, (_, _) => OpenSettingsTab(1));
        menu.Items.Add("Hàng đợi của tôi", null, (_, _) => OpenSettingsTab(2));
        menu.Items.Add("Clear hàng chờ in của tôi...", null, async (_, _) =>
        {
            if (_engine is null) return;
            var confirm = System.Windows.MessageBox.Show(
                "Xác nhận hủy toàn bộ các lệnh in đang chờ / đang treo của riêng máy tính này trên Máy chủ và cục bộ?\n(Không ảnh hưởng tới lệnh in của máy khác)",
                "Clear hàng chờ in của tôi",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            var (_, _, msg) = await _engine.ClearMyQueueEverywhereAsync();
            ShowToastNotification("Clear hàng chờ", msg, DiagnosticSeverity.Ok);
        });
        menu.Items.Add("Lịch sử in của tôi", null, (_, _) => OpenSettingsTab(3));
        menu.Items.Add(new Forms.ToolStripSeparator());

        menu.Items.Add("Kết nối lại Máy chủ", null, async (_, _) =>
        {
            if (_engine is not null) await _engine.TryConnectOrRediscoverAsync();
        });
        menu.Items.Add("Chọn Server / Ghép nối", null, (_, _) => OpenSettingsTab(0));
        menu.Items.Add("Kiểm tra & Sửa lỗi Máy in ảo", null, async (_, _) =>
        {
            var (ok, msg) = await VirtualPrinterRegistrationManager.EnsureRegisteredAsync();
            ShowToastNotification("Kiểm tra máy in ảo", msg, ok ? DiagnosticSeverity.Ok : DiagnosticSeverity.Warning);
        });
        menu.Items.Add("Kiểm tra cập nhật phần mềm...", null, async (_, _) =>
        {
            if (_engine is null) return;
            var upd = await _engine.CheckForUpdatesAsync(notifyIfAvailable: false);
            if (upd.HasUpdate)
            {
                OpenSettingsTab(3);
                ShowToastNotification(
                    $"Đã có bản cập nhật mới v{upd.LatestVersion}",
                    $"Nhấn 'Tải & Cập nhật ngay' trên cửa sổ để nâng cấp từ v{upd.CurrentVersion}.",
                    DiagnosticSeverity.Ok);
            }
            else
            {
                ShowToastNotification(
                    "Phiên bản mới nhất",
                    $"Bạn đang dùng Phước Hào Print Client bản mới nhất (v{upd.CurrentVersion}).",
                    DiagnosticSeverity.Ok);
            }
        });
        menu.Items.Add($"Hỗ trợ Zalo: {BrandConstants.AuthorName} ({BrandConstants.SupportPhoneFormatted})", null, (_, _) =>
        {
            SupportContactHelper.OpenZaloSupportInBrowser();
        });
        menu.Items.Add("Giới thiệu Phước Hào Smart Print", null, (_, _) =>
        {
            System.Windows.MessageBox.Show(
                $"PHƯỚC HÀO SMART PRINT — CLIENT v{BrandConstants.CurrentVersion}\n" +
                $"Đơn vị: {BrandConstants.CompanyName}\n" +
                $"Tác giả: {BrandConstants.AuthorName}  •  Hỗ trợ Zalo/SĐT: {BrandConstants.SupportPhoneFormatted}\n\n" +
                "Hệ thống quản lý và chia sẻ máy in thông minh qua mạng LAN nội bộ.\n" +
                "Nhấn Ctrl + P từ Word, Excel, Chrome, PDF... và chọn 'Phước Hào Smart Print' để in ngay!",
                "Giới thiệu sản phẩm",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Thoát hoàn toàn giao diện Client", null, (_, _) =>
        {
            if (_settingsWindow is not null)
            {
                _settingsWindow.HideOnCloseInsteadOfDestroy = false;
                _settingsWindow.Close();
            }
            Shutdown();
        });

        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _iconWarning ?? SystemIcons.Application,
            Text = "Phước Hào Smart Print Client",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => OpenSettingsTab(0);
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            if (_engine?.LatestUpdateResult?.HasUpdate == true)
                OpenSettingsTab(3);
            else
                OpenSettingsTab(0);
        };

        UpdateTrayVisualState(_engine!.CurrentTrayState, _engine.ConnectionSummaryVi);
    }

    private void OpenPrintDialogInForeground(CapturedJobMetadataDto captured)
    {
        if (_engine is null) return;
        if (!string.IsNullOrWhiteSpace(captured.UserName) &&
            !string.Equals(captured.UserName, Environment.UserName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var dlg = new PrintDialogWindow(_engine, captured);
        dlg.Show();
        dlg.Activate();
    }

    private void OpenSettingsTab(int tabIndex)
    {
        if (_engine is null) return;
        if (_settingsWindow is null)
        {
            _settingsWindow = new ClientSettingsAndQueueWindow(_engine, tabIndex)
            {
                HideOnCloseInsteadOfDestroy = true
            };
            _settingsWindow.RequestFullApplicationExitForUpdate += () => Shutdown();
            _settingsWindow.HiddenToTray += () =>
            {
                if (!_shownHideBalloonOnce && _notifyIcon is not null)
                {
                    _shownHideBalloonOnce = true;
                    _notifyIcon.ShowBalloonTip(
                        3500,
                        "Phước Hào Print Client đang chạy ngầm",
                        "Ứng dụng đã thu gọn xuống khay hệ thống và sẵn sàng nhận lệnh in Ctrl + P.",
                        Forms.ToolTipIcon.Info);
                }
            };
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }
        else
        {
            _settingsWindow.ActivateTab(tabIndex);
        }
    }

    private async Task PeriodicUpdateCheckLoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8), ct);
            while (!ct.IsCancellationRequested)
            {
                if (_engine is not null)
                {
                    await _engine.CheckForUpdatesAsync(notifyIfAvailable: true, ct: ct);
                }
                await Task.Delay(TimeSpan.FromHours(4), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch
        {
        }
    }

    private void ListenForShowWindowSignalLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _showWindowEvent is not null)
        {
            if (_showWindowEvent.WaitOne(500))
            {
                Dispatcher.InvokeAsync(() => OpenSettingsTab(0));
            }
        }
    }

    private void UpdateTrayVisualState(TrayStatusState state, string summaryVi)
    {
        if (_notifyIcon is null) return;

        _notifyIcon.Icon = state switch
        {
            TrayStatusState.Connected => _iconConnected ?? SystemIcons.Information,
            TrayStatusState.SendingPrintJob => _iconPrinting ?? SystemIcons.Information,
            TrayStatusState.WarningOrConnecting => _iconWarning ?? SystemIcons.Warning,
            _ => _iconError ?? SystemIcons.Error
        };

        var tooltip = $"Phước Hào Smart Print: {summaryVi}";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        if (_statusItem is not null)
            _statusItem.Text = summaryVi;
    }

    private async void ShowToastNotification(string titleVi, string bodyVi, DiagnosticSeverity severity)
    {
        if (_notifyIcon is null || _engine is null) return;
        var s = await _engine.GetSettingsAsync();
        if (!s.EnableToastNotifications) return;

        var tipIcon = severity switch
        {
            DiagnosticSeverity.Critical => Forms.ToolTipIcon.Error,
            DiagnosticSeverity.Warning => Forms.ToolTipIcon.Warning,
            _ => Forms.ToolTipIcon.Info
        };
        _notifyIcon.ShowBalloonTip(4000, titleVi, bodyVi, tipIcon);
    }

    private static async Task<bool> ProbeExternalClientServiceAsync()
    {
        try
        {
            var pong = await NamedPipeIpcClient.SendRequestAsync(
                BrandConstants.ClientNamedPipeName,
                new IpcEnvelopeDto("Ping", "{}"),
                timeoutMs: 600);
            return pong?.MessageType == "Pong";
        }
        catch
        {
            return false;
        }
    }

    private async Task SubscribeToExternalServicePipeAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", BrandConstants.ClientNamedPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(3000, ct);
                using var reader = new StreamReader(pipe, Encoding.UTF8);

                while (pipe.IsConnected && !ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line is null) break;
                    var env = JsonSerializer.Deserialize<IpcEnvelopeDto>(line);
                    if (env?.MessageType == "JobCaptured")
                    {
                        var job = JsonSerializer.Deserialize<CapturedJobMetadataDto>(env.PayloadJson);
                        if (job is not null)
                        {
                            await Dispatcher.InvokeAsync(() => OpenPrintDialogInForeground(job));
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await Task.Delay(2000, ct).ConfigureAwait(false);
            }
        }
    }

    private void LoadTrayIcons()
    {
        var assets = Path.Combine(AppContext.BaseDirectory, "Assets");
        _iconConnected = TryLoadIcon(Path.Combine(assets, "tray-connected.ico"));
        _iconWarning = TryLoadIcon(Path.Combine(assets, "tray-warning.ico"));
        _iconError = TryLoadIcon(Path.Combine(assets, "tray-error.ico"));
        _iconPrinting = TryLoadIcon(Path.Combine(assets, "tray-printing.ico"));
    }

    private static Icon? TryLoadIcon(string path) =>
        File.Exists(path) ? new Icon(path) : null;

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_ipcListenCts is not null)
        {
            await _ipcListenCts.CancelAsync();
            _ipcListenCts.Dispose();
        }
        _showWindowEvent?.Dispose();

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
        if (_engine is not null)
            await _engine.DisposeAsync();

        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private sealed class TrayClientDbFactory(DbContextOptions<ClientDbContext> options) : IDbContextFactory<ClientDbContext>
    {
        public ClientDbContext CreateDbContext() => new(options);
    }
}
