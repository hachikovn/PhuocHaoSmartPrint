using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Client.Service;
using Client.Service.Data;
using Client.VirtualPrinter;
using Shared.Contracts;
using Shared.Core;
using Shared.Networking;

namespace Client.Desktop;

public partial class ClientSettingsAndQueueWindow : Window
{
    private readonly ClientRuntimeEngine _engine;
    private UpdateCheckResultDto? _availableUpdate;
    private bool _isDownloadingUpdate;

    public bool HideOnCloseInsteadOfDestroy { get; set; } = true;
    public event Action? HiddenToTray;
    public event Action? RequestFullApplicationExitForUpdate;

    public ClientSettingsAndQueueWindow(ClientRuntimeEngine engine, int initialTabIndex = 0)
    {
        InitializeComponent();
        _engine = engine;
        HeaderTitleText.Text = $"  |  Quản lý Phước Hào Print Client  •  v{BrandConstants.CurrentVersion}";
        VersionSummaryText.Text = $"Phước Hào Print Client — Phiên bản hiện tại: v{BrandConstants.CurrentVersion}";
        MainTabs.SelectedIndex = initialTabIndex;

        _engine.UpdateAvailableDetected += upd =>
            Dispatcher.InvokeAsync(() => ApplyUpdateResultToUi(upd));
        _engine.QueueChanged += () =>
            Dispatcher.InvokeAsync(async () => await RefreshQueueAndHistoryTablesAsync());
        _engine.ConnectionStateChanged += (_, _) =>
            Dispatcher.InvokeAsync(async () => await RefreshPairingStatusBannerAsync());

        Loaded += async (_, _) =>
        {
            await LoadAllStateAsync();
            if (_engine.LatestUpdateResult is not null)
                ApplyUpdateResultToUi(_engine.LatestUpdateResult);
            else
                _ = CheckUpdateSilentAsync();
        };

        Closing += (_, e) =>
        {
            if (HideOnCloseInsteadOfDestroy)
            {
                e.Cancel = true;
                Hide();
                HiddenToTray?.Invoke();
            }
        };
    }

    public async void ActivateTab(int tabIndex)
    {
        MainTabs.SelectedIndex = tabIndex;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Topmost = true;
        Activate();
        Focus();
        Topmost = false;
        await LoadAllStateAsync();
        if (_engine.LatestUpdateResult is not null)
            ApplyUpdateResultToUi(_engine.LatestUpdateResult);
    }

    private async Task LoadAllStateAsync()
    {
        var s = await _engine.GetSettingsAsync();
        if (!string.IsNullOrWhiteSpace(s.ServerBaseUrl))
            ServerHostBox.Text = s.ServerBaseUrl;

        ApplyPairingStatusBanner(s);
        if (!string.IsNullOrWhiteSpace(s.PairedServerId) && !_engine.IsConnectedToServer)
        {
            _ = Task.Run(async () =>
            {
                await _engine.TryConnectOrRediscoverAsync();
                await Dispatcher.InvokeAsync(async () => await RefreshPairingStatusBannerAsync());
            });
        }

        ChkStartWithWindows.IsChecked = s.StartWithWindows;
        ChkAutoDiscover.IsChecked = s.AutoDiscoverLan;
        ChkEnableToast.IsChecked = s.EnableToastNotifications;
        ChkSmartDocumentMemory.IsChecked = s.EnableSmartDocumentMemory;
        ChkFastPrint.IsChecked = s.EnableFastPrintMode;

        int savedProfiles = SmartPrintMemoryService.CountSavedProfiles(s.DocumentSmartProfilesJson);
        BtnClearSmartMemory.Content = $"Xóa lịch sử ghi nhớ tài liệu ({savedProfiles} mẫu)";

        var printers = await _engine.FetchAvailablePrintersAsync();
        PreferredPrinterCombo.ItemsSource = printers.Printers;
        PreferredPrinterCombo.SelectedItem = printers.Printers.FirstOrDefault(p => p.Id == s.PreferredPrinterId)
                                             ?? printers.Printers.FirstOrDefault();

        var reg = VirtualPrinterRegistrationManager.InspectRegistration();
        VirtualPrinterStatusText.Text = reg.MessageVi;

        await RefreshQueueAndHistoryTablesAsync();
    }

    private async Task RefreshPairingStatusBannerAsync()
    {
        try
        {
            var s = await _engine.GetSettingsAsync();
            ApplyPairingStatusBanner(s);
        }
        catch { }
    }

    private void ApplyPairingStatusBanner(ClientSettingsEntity s)
    {
        bool isPaired = !string.IsNullOrWhiteSpace(s.PairedServerId);
        if (!isPaired)
        {
            CurrentPairingStatusBorder.Background = new SolidColorBrush(Color.FromRgb(239, 246, 255)); // #EFF6FF
            CurrentPairingStatusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(147, 197, 253)); // #93C5FD
            CurrentPairingStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(30, 58, 138));     // #1E3A8A
            CurrentPairingStatusDetail.Foreground = new SolidColorBrush(Color.FromRgb(30, 64, 175));    // #1E40AF
            CurrentPairingStatusTitle.Text = "Chưa ghép nối với Máy chủ Print Server";
            CurrentPairingStatusDetail.Text = "Chỉ cần quét mạng LAN hoặc nhập Địa chỉ IP Máy chủ & Mã PIN 6 số 1 lần duy nhất bên dưới để bắt đầu sử dụng.";
            BtnQuickReconnectServer.Visibility = Visibility.Collapsed;
            return;
        }

        string serverLabel = string.IsNullOrWhiteSpace(s.PairedServerName) ? s.PairedServerId! : s.PairedServerName;
        string endpointLabel = string.IsNullOrWhiteSpace(s.ServerBaseUrl) ? "" : $" ({s.ServerBaseUrl})";

        if (_engine.IsConnectedToServer)
        {
            CurrentPairingStatusBorder.Background = new SolidColorBrush(Color.FromRgb(236, 253, 245)); // #ECFDF5
            CurrentPairingStatusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(134, 239, 172)); // #86EFAC
            CurrentPairingStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(22, 101, 52));     // #166534
            CurrentPairingStatusDetail.Foreground = new SolidColorBrush(Color.FromRgb(21, 128, 61));    // #15803D
            CurrentPairingStatusTitle.Text = $"✓ Đã ghép nối & Kết nối sẵn sàng: {serverLabel}{endpointLabel}";
            CurrentPairingStatusDetail.Text = "Bạn KHÔNG cần quét hay nhập lại mã PIN — cấu hình này tự động duy trì qua mọi lần khởi động máy và cập nhật phiên bản mới.";
            BtnQuickReconnectServer.Content = "Kiểm tra lại";
            BtnQuickReconnectServer.Visibility = Visibility.Visible;
        }
        else
        {
            CurrentPairingStatusBorder.Background = new SolidColorBrush(Color.FromRgb(255, 251, 235)); // #FFFBEB
            CurrentPairingStatusBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(252, 211, 77));  // #FCD34D
            CurrentPairingStatusTitle.Foreground = new SolidColorBrush(Color.FromRgb(146, 64, 14));     // #92400E
            CurrentPairingStatusDetail.Foreground = new SolidColorBrush(Color.FromRgb(180, 83, 9));      // #B45309
            CurrentPairingStatusTitle.Text = $"⟳ Đã ghi nhớ Máy chủ: {serverLabel}{endpointLabel} — {_engine.ConnectionSummaryVi}";
            CurrentPairingStatusDetail.Text = "Phần mềm đang tự động đồng bộ kết nối ngầm với Máy chủ đã ghép nối (không cần nhập lại mã PIN).";
            BtnQuickReconnectServer.Content = "Kết nối lại ngay";
            BtnQuickReconnectServer.Visibility = Visibility.Visible;
        }
    }

    private async void OnQuickReconnectServerClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            BtnQuickReconnectServer.IsEnabled = false;
            BtnQuickReconnectServer.Content = "Đang kết nối...";
            await _engine.TryConnectOrRediscoverAsync();
            await LoadAllStateAsync();
        }
        finally
        {
            BtnQuickReconnectServer.IsEnabled = true;
            await RefreshPairingStatusBannerAsync();
        }
    }

    private async Task RefreshQueueAndHistoryTablesAsync()
    {
        LocalQueueGrid.ItemsSource = await _engine.GetMyActiveQueueRowsAsync();
        ServerHistoryGrid.ItemsSource = await _engine.FetchMyServerHistoryAsync();
    }

    private async Task CheckUpdateSilentAsync()
    {
        try
        {
            var res = await _engine.CheckForUpdatesAsync(notifyIfAvailable: false);
            ApplyUpdateResultToUi(res);
        }
        catch
        {
            // Silent check failure is ignored
        }
    }

    private void ApplyUpdateResultToUi(UpdateCheckResultDto res)
    {
        if (res.HasUpdate)
        {
            _availableUpdate = res;
            UpdateBannerBorder.Visibility = Visibility.Visible;
            UpdateBannerTitleText.Text = $"Đã có phiên bản mới v{res.LatestVersion} (Nguồn: {res.SourceChannel}) — Bản hiện tại: v{res.CurrentVersion}";
            UpdateBannerDetailText.Text = string.IsNullOrWhiteSpace(res.ReleaseNotesVi)
                ? "Nhấn 'Tải & Cập nhật ngay' để tự động nâng cấp phần mềm."
                : res.ReleaseNotesVi;

            BtnInstallUpdateTab.Visibility = Visibility.Visible;
            UpdateCheckStatusText.Text = $"Phát hiện bản cập nhật mới v{res.LatestVersion} từ {res.SourceChannel}!";
        }
        else
        {
            _availableUpdate = null;
            UpdateBannerBorder.Visibility = Visibility.Collapsed;
            BtnInstallUpdateTab.Visibility = Visibility.Collapsed;
            UpdateCheckStatusText.Text = $"Bạn đang dùng bản mới nhất (v{res.CurrentVersion}). Đã kiểm tra lúc {DateTime.Now:HH:mm:ss}.";
        }
    }

    private async void OnCheckUpdateClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            BtnHeaderCheckUpdate.IsEnabled = false;
            BtnCheckUpdateTab.IsEnabled = false;
            UpdateCheckStatusText.Text = "Đang kiểm tra phiên bản mới từ Máy chủ LAN và GitHub...";

            var res = await _engine.CheckForUpdatesAsync(notifyIfAvailable: false);
            ApplyUpdateResultToUi(res);

            if (!res.HasUpdate)
            {
                MessageBox.Show(
                    $"Bạn đang sử dụng phiên bản Phước Hào Print Client mới nhất (v{res.CurrentVersion}).",
                    "Kiểm tra cập nhật",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            UpdateCheckStatusText.Text = $"Không thể kiểm tra cập nhật: {ex.Message}";
        }
        finally
        {
            BtnHeaderCheckUpdate.IsEnabled = true;
            BtnCheckUpdateTab.IsEnabled = true;
        }
    }

    private async void OnInstallUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null || _isDownloadingUpdate)
            return;

        _isDownloadingUpdate = true;
        BtnInstallUpdateBanner.IsEnabled = false;
        BtnInstallUpdateTab.IsEnabled = false;

        try
        {
            var progress = new Progress<int>(pct =>
            {
                var label = $"Đang tải... {pct}%";
                BtnInstallUpdateBanner.Content = label;
                BtnInstallUpdateTab.Content = label;
                UpdateCheckStatusText.Text = $"Đang tải gói nâng cấp v{_availableUpdate.LatestVersion} ({pct}%)...";
            });

            var (launched, msg) = await _engine.DownloadAndLaunchUpdateAsync(_availableUpdate, progress);
            UpdateCheckStatusText.Text = msg;

            if (launched)
            {
                HideOnCloseInsteadOfDestroy = false;
                if (RequestFullApplicationExitForUpdate is not null)
                    RequestFullApplicationExitForUpdate.Invoke();
                else
                    Application.Current?.Shutdown();
            }
            else
            {
                MessageBox.Show(msg, "Cập nhật phần mềm", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        finally
        {
            _isDownloadingUpdate = false;
            BtnInstallUpdateBanner.IsEnabled = true;
            BtnInstallUpdateTab.IsEnabled = true;
            BtnInstallUpdateBanner.Content = "Tải & Cập nhật ngay";
            BtnInstallUpdateTab.Content = "Cập nhật ngay";
        }
    }

    private async void OnScanLanClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            ScanStatusText.Text = "Đang dò tìm Phước Hào Print Server trong mạng LAN (UDP Broadcast & TCP 5443)...";
            var found = await UdpDiscoveryLocator.DiscoverServersAsync(_engine.DeviceId);
            DiscoveredGrid.ItemsSource = found;
            ScanStatusText.Text = found.Count > 0
                ? $"Tìm thấy {found.Count} máy chủ trong mạng LAN. Chọn máy chủ bên trên để tự điền địa chỉ."
                : "Không dò thấy máy chủ tự động — vui lòng nhập Địa chỉ IP Máy chủ xem tại mục 'Thông tin kết nối' trên Server.";
        }
        catch (Exception ex)
        {
            ScanStatusText.Text = $"Lỗi khi dò mạng LAN: {ex.Message}";
        }
    }

    private void OnDiscoveredSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DiscoveredGrid.SelectedItem is DiscoveredServerEndpoint ep)
            ServerHostBox.Text = ep.BaseHttpsUrl;
    }

    private async void OnPairButtonClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            PairResultText.Text = "Đang xác minh chứng chỉ TLS & ghép nối...";
            var res = await _engine.PairWithServerAsync(ServerHostBox.Text, PairingPinBox.Text);
            PairResultText.Text = res.MessageVi;
            if (res.Success)
            {
                await LoadAllStateAsync();
                MessageBox.Show(res.MessageVi, "Ghép nối thành công", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            PairResultText.Text = $"Lỗi khi lưu thông tin ghép nối: {ex.Message}";
        }
    }

    private async void OnSaveClientSettingsClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var pref = (PreferredPrinterCombo.SelectedItem as PrinterInfoDto)?.Id;
            await _engine.SaveSettingsAsync(
                ChkAutoDiscover.IsChecked == true,
                ServerHostBox.Text,
                pref,
                ChkEnableToast.IsChecked == true,
                ChkStartWithWindows.IsChecked == true,
                ChkFastPrint.IsChecked == true,
                ChkSmartDocumentMemory.IsChecked == true);
            MessageBox.Show("Đã lưu cấu hình Phước Hào Print Client.", "Thành công", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Không thể lưu cấu hình: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnClearSmartMemoryClicked(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "Xóa toàn bộ danh sách ghi nhớ máy in & thông số theo từng tài liệu đã in trước đó?",
            "Xóa bộ nhớ cấu hình thông minh",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;

        int removed = await _engine.ClearSmartDocumentMemoryAsync();
        await LoadAllStateAsync();
        MessageBox.Show($"Đã xóa {removed} mẫu cấu hình tài liệu đã ghi nhớ.", "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void OnRepairVirtualPrinterClicked(object sender, RoutedEventArgs e)
    {
        var (_, msg) = await VirtualPrinterRegistrationManager.EnsureRegisteredAsync();
        VirtualPrinterStatusText.Text = msg;
    }

    private void OnSetDefaultVirtualPrinterClicked(object sender, RoutedEventArgs e)
    {
        bool ok = VirtualPrinterRegistrationManager.SetAsWindowsDefaultPrinter();
        VirtualPrinterStatusText.Text = ok
            ? $"Đã đặt '{BrandConstants.VirtualPrinterName}' làm máy in mặc định của Windows."
            : "Không thể đặt máy in mặc định.";
    }

    private async void OnRefreshQueuesClicked(object sender, RoutedEventArgs e) =>
        await RefreshQueueAndHistoryTablesAsync();

    private async void OnCancelLocalJobClicked(object sender, RoutedEventArgs e)
    {
        if (LocalQueueGrid.SelectedItem is ClientQueueRowDto item)
        {
            await _engine.CancelMyJobEverywhereAsync(item.JobId);
            await RefreshQueueAndHistoryTablesAsync();
        }
    }

    private async void OnClearMyQueueClicked(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "Bạn có muốn hủy toàn bộ các lệnh in đang chờ / đang treo của riêng máy tính này (trên cả Máy chủ và cục bộ)?\n\nLưu ý: Các lệnh in của máy tính nhân viên khác sẽ KHÔNG bị ảnh hưởng.",
            "Xác nhận Clear hàng chờ của tôi",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            var (_, _, msg) = await _engine.ClearMyQueueEverywhereAsync();
            await RefreshQueueAndHistoryTablesAsync();
            MessageBox.Show(msg, "Clear hàng chờ", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Lỗi khi xóa hàng chờ: {ex.Message}", "Lỗi", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
