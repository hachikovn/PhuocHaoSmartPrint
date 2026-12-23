using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using Server.Desktop.Services;
using Shared.Contracts;
using Shared.Core;
using Shared.UI;
using Application = System.Windows.Application;
using Clipboard = System.Windows.Clipboard;
using MessageBox = System.Windows.MessageBox;
using MessageBoxButton = System.Windows.MessageBoxButton;
using MessageBoxImage = System.Windows.MessageBoxImage;
using MessageBoxResult = System.Windows.MessageBoxResult;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace Server.Desktop.ViewModels;

public sealed class ChartBarItem
{
    public string Label { get; init; } = "";
    public int Value { get; init; }
    public double BarHeightPx { get; init; }
}

public sealed record ClearQueueScopeItem(string? ClientId, string DisplayLabel);

public sealed class ServerMainViewModel : ObservableObject
{
    private readonly ServerAdminApiService _api;

    private string _activeTab = "Overview";
    private bool _isSimulationMode;
    private bool _startWithWindows = true;
    private bool _hideToTrayOnClose = true;
    private bool _serviceConnected;
    private string _statusBannerText = "Đang kết nối dịch vụ Phước Hào Print Server...";
    private string _serverIpDisplay = "127.0.0.1";
    private string _primaryEndpointDisplay = $"127.0.0.1:{BrandConstants.DefaultServerHttpsPort}";
    private string _hostEndpointDisplay = $"{Environment.MachineName}:{BrandConstants.DefaultServerHttpsPort}";
    private int _httpsPort = BrandConstants.DefaultServerHttpsPort;
    private string _uptimeDisplay = "00:00:00";
    private string _serverNameDisplay = Environment.MachineName;
    private string _certFingerprintDisplay = "";
    private bool _spoolerHealthy = true;
    private bool _isAcceptingJobs = true;

    private bool _hasAvailableUpdate;
    private bool _isDownloadingUpdate;
    private string _updateBannerText = "";
    private string _updateActionButtonText = "Tải & Cập nhật ngay";
    private string _updateSettingsStatusText = "Nhấn 'Kiểm tra cập nhật' để kiểm tra phiên bản Server mới nhất từ GitHub.";
    private UpdateCheckResultDto? _latestUpdateInfo;

    public event Action? RequestFullApplicationExitForUpdate;

    private int _totalPrintersCount;
    private int _readyPrintersCount;
    private int _onlineClientsCount;
    private int _totalClientsCount;
    private int _queuedJobsCount;
    private int _jobsTodayCount;
    private int _completedTodayCount;
    private int _failedTodayCount;
    private int _expectedPagesStat;
    private int _actualPagesStat;

    private string _activePairingPin = "------";
    private string _newPinDepartment = "Văn phòng";
    private string _historySearchText = "";
    private int _selectedStatsDaysIndex = 1; // 0=Today, 1=7d, 2=30d, 3=365d

    private PrinterInfoDto? _selectedPrinter;
    private string _editPrinterFriendlyName = "";
    private string _editPrinterDepartment = "Dùng chung";
    private bool _editPrinterShared = true;
    private bool _editPrinterDefault;
    private int _editPrinterPriority = 10;

    private ClientNodeDto? _selectedClient;
    private string _editClientName = "";
    private string _editClientDepartment = "Văn phòng";
    private bool _editClientAuthorized = true;

    private PrintJobDto? _selectedQueueJob;
    private PrinterInfoDto? _redirectTargetPrinter;
    private ClearQueueScopeItem? _selectedClearQueueScope;

    public ObservableCollection<PrinterInfoDto> Printers { get; } = new();
    public ObservableCollection<PrinterInfoDto> PhysicalTargetPrinters { get; } = new();
    public ObservableCollection<ClientNodeDto> Clients { get; } = new();
    public ObservableCollection<ClearQueueScopeItem> ClearQueueScopes { get; } = new();
    public ObservableCollection<PrintJobDto> ActiveQueue { get; } = new();
    public ObservableCollection<PrintJobDto> HistoryJobs { get; } = new();
    public ObservableCollection<BreakdownStatItemDto> PrinterStats { get; } = new();
    public ObservableCollection<BreakdownStatItemDto> DepartmentStats { get; } = new();
    public ObservableCollection<ChartBarItem> SevenDayChart { get; } = new();
    public ObservableCollection<DiagnosticCheckItemDto> DiagnosticChecks { get; } = new();
    public ObservableCollection<AutoHealingEventDto> AutoHealingEvents { get; } = new();

    public string ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsOverviewTab));
                OnPropertyChanged(nameof(IsPrintersTab));
                OnPropertyChanged(nameof(IsClientsTab));
                OnPropertyChanged(nameof(IsQueueTab));
                OnPropertyChanged(nameof(IsHistoryTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                OnPropertyChanged(nameof(IsDiagnosticsTab));
            }
        }
    }

    public bool IsOverviewTab => ActiveTab == "Overview";
    public bool IsPrintersTab => ActiveTab == "Printers";
    public bool IsClientsTab => ActiveTab == "Clients";
    public bool IsQueueTab => ActiveTab == "Queue";
    public bool IsHistoryTab => ActiveTab == "History";
    public bool IsSettingsTab => ActiveTab == "Settings";
    public bool IsDiagnosticsTab => ActiveTab == "Diagnostics";

    public bool IsSimulationMode
    {
        get => _isSimulationMode;
        set
        {
            if (SetProperty(ref _isSimulationMode, value))
                _ = RefreshAllAsync();
        }
    }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            if (SetProperty(ref _startWithWindows, value))
                SaveUiPreferences();
        }
    }

    public bool HideToTrayOnClose
    {
        get => _hideToTrayOnClose;
        set
        {
            if (SetProperty(ref _hideToTrayOnClose, value))
                SaveUiPreferences();
        }
    }

    public string CurrentVersionDisplay => $"v{BrandConstants.CurrentVersion}";
    public string PrimaryEndpointDisplay { get => _primaryEndpointDisplay; set => SetProperty(ref _primaryEndpointDisplay, value); }
    public string HostEndpointDisplay { get => _hostEndpointDisplay; set => SetProperty(ref _hostEndpointDisplay, value); }
    public bool HasAvailableUpdate { get => _hasAvailableUpdate; set => SetProperty(ref _hasAvailableUpdate, value); }
    public bool IsNotDownloadingUpdate => !_isDownloadingUpdate;
    public string UpdateBannerText { get => _updateBannerText; set => SetProperty(ref _updateBannerText, value); }
    public string UpdateActionButtonText { get => _updateActionButtonText; set => SetProperty(ref _updateActionButtonText, value); }
    public string UpdateSettingsStatusText { get => _updateSettingsStatusText; set => SetProperty(ref _updateSettingsStatusText, value); }

    public bool ServiceConnected { get => _serviceConnected; set => SetProperty(ref _serviceConnected, value); }
    public string StatusBannerText { get => _statusBannerText; set => SetProperty(ref _statusBannerText, value); }
    public string ServerIpDisplay { get => _serverIpDisplay; set => SetProperty(ref _serverIpDisplay, value); }
    public int HttpsPort { get => _httpsPort; set => SetProperty(ref _httpsPort, value); }
    public string UptimeDisplay { get => _uptimeDisplay; set => SetProperty(ref _uptimeDisplay, value); }
    public string ServerNameDisplay { get => _serverNameDisplay; set => SetProperty(ref _serverNameDisplay, value); }
    public string CertFingerprintDisplay { get => _certFingerprintDisplay; set => SetProperty(ref _certFingerprintDisplay, value); }
    public bool SpoolerHealthy { get => _spoolerHealthy; set => SetProperty(ref _spoolerHealthy, value); }
    public bool IsAcceptingJobs { get => _isAcceptingJobs; set => SetProperty(ref _isAcceptingJobs, value); }

    public int TotalPrintersCount { get => _totalPrintersCount; set => SetProperty(ref _totalPrintersCount, value); }
    public int ReadyPrintersCount { get => _readyPrintersCount; set => SetProperty(ref _readyPrintersCount, value); }
    public int OnlineClientsCount { get => _onlineClientsCount; set => SetProperty(ref _onlineClientsCount, value); }
    public int TotalClientsCount { get => _totalClientsCount; set => SetProperty(ref _totalClientsCount, value); }
    public int QueuedJobsCount { get => _queuedJobsCount; set => SetProperty(ref _queuedJobsCount, value); }
    public int JobsTodayCount { get => _jobsTodayCount; set => SetProperty(ref _jobsTodayCount, value); }
    public int CompletedTodayCount { get => _completedTodayCount; set => SetProperty(ref _completedTodayCount, value); }
    public int FailedTodayCount { get => _failedTodayCount; set => SetProperty(ref _failedTodayCount, value); }
    public int ExpectedPagesStat { get => _expectedPagesStat; set => SetProperty(ref _expectedPagesStat, value); }
    public int ActualPagesStat { get => _actualPagesStat; set => SetProperty(ref _actualPagesStat, value); }

    public string ActivePairingPin { get => _activePairingPin; set => SetProperty(ref _activePairingPin, value); }
    public string NewPinDepartment { get => _newPinDepartment; set => SetProperty(ref _newPinDepartment, value); }
    public string HistorySearchText { get => _historySearchText; set => SetProperty(ref _historySearchText, value); }

    public int SelectedStatsDaysIndex
    {
        get => _selectedStatsDaysIndex;
        set
        {
            if (SetProperty(ref _selectedStatsDaysIndex, value))
                _ = LoadHistoryAndStatsAsync();
        }
    }

    public PrinterInfoDto? SelectedPrinter
    {
        get => _selectedPrinter;
        set
        {
            if (SetProperty(ref _selectedPrinter, value) && value is not null)
            {
                EditPrinterFriendlyName = value.FriendlyName;
                EditPrinterDepartment = value.Department;
                EditPrinterShared = value.IsSharedToClients;
                EditPrinterDefault = value.IsDefault;
                EditPrinterPriority = value.Priority;
            }
        }
    }

    public string EditPrinterFriendlyName { get => _editPrinterFriendlyName; set => SetProperty(ref _editPrinterFriendlyName, value); }
    public string EditPrinterDepartment { get => _editPrinterDepartment; set => SetProperty(ref _editPrinterDepartment, value); }
    public bool EditPrinterShared { get => _editPrinterShared; set => SetProperty(ref _editPrinterShared, value); }
    public bool EditPrinterDefault { get => _editPrinterDefault; set => SetProperty(ref _editPrinterDefault, value); }
    public int EditPrinterPriority { get => _editPrinterPriority; set => SetProperty(ref _editPrinterPriority, value); }

    public ClientNodeDto? SelectedClient
    {
        get => _selectedClient;
        set
        {
            if (SetProperty(ref _selectedClient, value) && value is not null)
            {
                EditClientName = value.DisplayName;
                EditClientDepartment = value.Department;
                EditClientAuthorized = value.IsAuthorized;
            }
        }
    }

    public string EditClientName { get => _editClientName; set => SetProperty(ref _editClientName, value); }
    public string EditClientDepartment { get => _editClientDepartment; set => SetProperty(ref _editClientDepartment, value); }
    public bool EditClientAuthorized { get => _editClientAuthorized; set => SetProperty(ref _editClientAuthorized, value); }

    public PrintJobDto? SelectedQueueJob { get => _selectedQueueJob; set => SetProperty(ref _selectedQueueJob, value); }
    public PrinterInfoDto? RedirectTargetPrinter { get => _redirectTargetPrinter; set => SetProperty(ref _redirectTargetPrinter, value); }
    public ClearQueueScopeItem? SelectedClearQueueScope { get => _selectedClearQueueScope; set => SetProperty(ref _selectedClearQueueScope, value); }

    public RelayCommand SwitchTabCommand { get; }
    public AsyncRelayCommand RefreshAllCommand { get; }
    public AsyncRelayCommand RefreshHardwarePrintersCommand { get; }
    public AsyncRelayCommand SavePrinterCommand { get; }
    public AsyncRelayCommand PrintTestPageCommand { get; }
    public AsyncRelayCommand TogglePausePrinterCommand { get; }
    public AsyncRelayCommand GeneratePairingPinCommand { get; }
    public RelayCommand CopyPairingPinCommand { get; }
    public RelayCommand CopyServerIpCommand { get; }
    public RelayCommand OpenZaloSupportCommand { get; }
    public AsyncRelayCommand CheckForUpdatesCommand { get; }
    public AsyncRelayCommand InstallAvailableUpdateCommand { get; }
    public AsyncRelayCommand SaveClientCommand { get; }
    public AsyncRelayCommand RevokeClientCommand { get; }
    public AsyncRelayCommand ClearSelectedClientQueueCommand { get; }
    public AsyncRelayCommand ClearQueueCommand { get; }
    public AsyncRelayCommand CancelJobCommand { get; }
    public AsyncRelayCommand PauseResumeJobCommand { get; }
    public AsyncRelayCommand BoostJobPriorityCommand { get; }
    public AsyncRelayCommand RetryJobCommand { get; }
    public AsyncRelayCommand RedirectJobCommand { get; }
    public AsyncRelayCommand ResolveUnknownCompletedCommand { get; }
    public AsyncRelayCommand ResolveUnknownReprintCommand { get; }
    public AsyncRelayCommand ToggleAcceptingJobsCommand { get; }
    public AsyncRelayCommand SearchHistoryCommand { get; }
    public RelayCommand ExportCsvCommand { get; }
    public RelayCommand ExportExcelCommand { get; }
    public AsyncRelayCommand RunDiagnosticsCommand { get; }
    public AsyncRelayCommand SafeRestartSpoolerCommand { get; }
    public AsyncRelayCommand ExportDiagnosticReportCommand { get; }

    public ServerMainViewModel(ServerAdminApiService api)
    {
        _api = api;
        var prefs = ServerUiPreferences.Load();
        _startWithWindows = prefs.StartWithWindows;
        _hideToTrayOnClose = prefs.HideToTrayOnClose;
        ServerUiPreferences.ApplyStartupRegistry(_startWithWindows);

        _api.JobUpdated += _ => Application.Current.Dispatcher.InvokeAsync(RefreshQueueAndKpiOnlyAsync);
        _api.PrintersUpdated += updatedList => Application.Current.Dispatcher.InvokeAsync(() =>
        {
            ApplyPrintersInPlace(updatedList);
            return RefreshQueueAndKpiOnlyAsync();
        });
        _api.ClientsUpdated += updatedClients => Application.Current.Dispatcher.InvokeAsync(() =>
        {
            ApplyClientsInPlace(updatedClients);
            return RefreshQueueAndKpiOnlyAsync();
        });
        _api.ServerHealthUpdated += _ => Application.Current.Dispatcher.InvokeAsync(RefreshQueueAndKpiOnlyAsync);
        _api.QueueCleared += res => Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            await RefreshQueueAndKpiOnlyAsync();
            if (!string.IsNullOrWhiteSpace(res.MessageVi))
                StatusBannerText = res.MessageVi;
        });

        var allScope = new ClearQueueScopeItem(null, "Tất cả máy Client (Clear hết)");
        ClearQueueScopes.Add(allScope);
        _selectedClearQueueScope = allScope;

        SwitchTabCommand = new RelayCommand(p => { if (p is string t) ActiveTab = t; });
        RefreshAllCommand = new AsyncRelayCommand(RefreshAllAsync);
        RefreshHardwarePrintersCommand = new AsyncRelayCommand(async () =>
        {
            await _api.RefreshPrintersAsync();
            await RefreshAllAsync();
        });
        SavePrinterCommand = new AsyncRelayCommand(SaveSelectedPrinterAsync);
        PrintTestPageCommand = new AsyncRelayCommand(PrintSelectedPrinterTestPageAsync);
        TogglePausePrinterCommand = new AsyncRelayCommand(TogglePauseSelectedPrinterAsync);
        GeneratePairingPinCommand = new AsyncRelayCommand(GenerateNewPinAsync);
        CopyPairingPinCommand = new RelayCommand(() =>
        {
            if (!string.IsNullOrWhiteSpace(ActivePairingPin))
                Clipboard.SetText(ActivePairingPin);
        });
        CopyServerIpCommand = new RelayCommand(() =>
        {
            if (!string.IsNullOrWhiteSpace(PrimaryEndpointDisplay))
                Clipboard.SetText(PrimaryEndpointDisplay);
        });
        OpenZaloSupportCommand = new RelayCommand(SupportContactHelper.OpenZaloSupportInBrowser);
        CheckForUpdatesCommand = new AsyncRelayCommand(() => CheckUpdatesAsync(showUpToDatePopup: true));
        InstallAvailableUpdateCommand = new AsyncRelayCommand(DownloadAndInstallServerUpdateAsync);
        SaveClientCommand = new AsyncRelayCommand(SaveSelectedClientAsync);
        RevokeClientCommand = new AsyncRelayCommand(RevokeSelectedClientAsync);
        ClearSelectedClientQueueCommand = new AsyncRelayCommand(ClearSelectedClientQueueAsync);
        ClearQueueCommand = new AsyncRelayCommand(ExecuteClearQueueByScopeAsync);
        CancelJobCommand = new AsyncRelayCommand(async p =>
        {
            var job = p as PrintJobDto ?? SelectedQueueJob;
            if (job is null) return;
            await _api.CancelJobAsync(job.JobId);
            await RefreshAllAsync();
        });
        PauseResumeJobCommand = new AsyncRelayCommand(async p =>
        {
            var job = p as PrintJobDto ?? SelectedQueueJob;
            if (job is null) return;
            bool pause = job.Status == PrintJobStatus.Queued;
            await _api.PauseOrResumeJobAsync(job.JobId, pause);
            await RefreshAllAsync();
        });
        BoostJobPriorityCommand = new AsyncRelayCommand(async p =>
        {
            var job = p as PrintJobDto ?? SelectedQueueJob;
            if (job is null) return;
            await _api.ChangeJobPriorityAsync(job.JobId, Math.Min(100, job.Priority + 10));
            await RefreshAllAsync();
        });
        RetryJobCommand = new AsyncRelayCommand(async p =>
        {
            var job = p as PrintJobDto ?? SelectedQueueJob;
            if (job is null) return;
            await _api.RetryJobAsync(job.JobId);
            await RefreshAllAsync();
        });
        RedirectJobCommand = new AsyncRelayCommand(RedirectSelectedJobAsync);
        ResolveUnknownCompletedCommand = new AsyncRelayCommand(async () =>
        {
            if (SelectedQueueJob is null) return;
            await _api.ResolveUnknownJobAsync(SelectedQueueJob.JobId, "MarkCompleted");
            await RefreshAllAsync();
        });
        ResolveUnknownReprintCommand = new AsyncRelayCommand(async () =>
        {
            if (SelectedQueueJob is null) return;
            var confirm = MessageBox.Show(
                $"Bạn đã kiểm tra máy in vật lý và chắc chắn tài liệu '{SelectedQueueJob.DocumentName}' CHƯA được in ra giấy?\n\nNhấn Yes để xác nhận in lại.",
                "Xác nhận chống in trùng",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm == MessageBoxResult.Yes)
            {
                await _api.ResolveUnknownJobAsync(SelectedQueueJob.JobId, "ReprintConfirmed");
                await RefreshAllAsync();
            }
        });
        ToggleAcceptingJobsCommand = new AsyncRelayCommand(async () =>
        {
            await _api.SetAcceptingJobsAsync(!IsAcceptingJobs);
            await RefreshAllAsync();
        });
        SearchHistoryCommand = new AsyncRelayCommand(LoadHistoryAndStatsAsync);
        ExportCsvCommand = new RelayCommand(ExportHistoryCsv);
        ExportExcelCommand = new RelayCommand(ExportHistoryExcel);
        RunDiagnosticsCommand = new AsyncRelayCommand(LoadDiagnosticsAsync);
        SafeRestartSpoolerCommand = new AsyncRelayCommand(async () =>
        {
            var (ok, msg) = await _api.RestartSpoolerAsync();
            MessageBox.Show(msg, ok ? "Hoàn tất" : "Thông báo an toàn", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            await LoadDiagnosticsAsync();
        });
        ExportDiagnosticReportCommand = new AsyncRelayCommand(ExportDiagnosticReportJsonAsync);
    }

    public async Task InitializeAsync()
    {
        var (ok, msg) = await _api.EnsureConnectedAsync();
        ServiceConnected = ok;
        StatusBannerText = msg;
        await RefreshAllAsync();
        _ = CheckUpdatesAsync(showUpToDatePopup: false);
    }

    public async Task RefreshAllAsync()
    {
        if (IsSimulationMode)
        {
            PopulateExplicitSimulationData();
            return;
        }

        if (!_api.IsConnected)
        {
            var (ok, msg) = await _api.EnsureConnectedAsync();
            ServiceConnected = ok;
            StatusBannerText = msg;
            if (!ok) return;
        }

        await RefreshQueueAndKpiOnlyAsync();

        var printers = await _api.GetAllPrintersAsync();
        ApplyPrintersInPlace(printers);

        var clients = await _api.GetClientsAsync();
        ApplyClientsInPlace(clients);

        var pins = await _api.GetPairingCodesAsync();
        ActivePairingPin = pins.FirstOrDefault()?.Code ?? "Nhấn Tạo mã mới";

        await LoadHistoryAndStatsAsync();
        if (IsDiagnosticsTab || DiagnosticChecks.Count == 0)
        {
            await LoadDiagnosticsAsync();
        }
    }

    private void ApplyPrintersInPlace(IReadOnlyList<PrinterInfoDto> incoming)
    {
        var previousSelectedId = SelectedPrinter?.Id;
        var previousRedirectId = RedirectTargetPrinter?.Id;

        SyncCollectionByKey(
            Printers,
            incoming,
            p => p.Id,
            (a, b) => a.FriendlyName == b.FriendlyName &&
                      a.PortName == b.PortName &&
                      a.DriverName == b.DriverName &&
                      a.IsSharedToClients == b.IsSharedToClients &&
                      a.IsDefault == b.IsDefault &&
                      a.Priority == b.Priority &&
                      a.HealthState == b.HealthState &&
                      a.StatusTextVi == b.StatusTextVi &&
                      a.QueueCount == b.QueueCount &&
                      a.PagesPrintedToday == b.PagesPrintedToday);

        var sharedPhysical = incoming.Where(p => !p.IsVirtualOrExcluded && p.IsSharedToClients).ToList();
        SyncCollectionByKey(
            PhysicalTargetPrinters,
            sharedPhysical,
            p => p.Id,
            (a, b) => a.FriendlyName == b.FriendlyName && a.StatusTextVi == b.StatusTextVi && a.QueueCount == b.QueueCount && a.PagesPrintedToday == b.PagesPrintedToday);

        if (previousSelectedId is not null)
        {
            var match = Printers.FirstOrDefault(p => p.Id == previousSelectedId);
            if (match is not null && !ReferenceEquals(_selectedPrinter, match))
            {
                _selectedPrinter = match;
                OnPropertyChanged(nameof(SelectedPrinter));
            }
        }
        else
        {
            SelectedPrinter = Printers.FirstOrDefault(p => !p.IsVirtualOrExcluded) ?? Printers.FirstOrDefault();
        }

        RedirectTargetPrinter = (previousRedirectId is not null ? PhysicalTargetPrinters.FirstOrDefault(p => p.Id == previousRedirectId) : null)
                                ?? PhysicalTargetPrinters.FirstOrDefault();
    }

    private void ApplyClientsInPlace(IReadOnlyList<ClientNodeDto> incoming)
    {
        var prevId = SelectedClient?.ClientId;
        SyncCollectionByKey(
            Clients,
            incoming,
            c => c.ClientId,
            (a, b) => a.DisplayName == b.DisplayName &&
                      a.Department == b.Department &&
                      a.IpAddress == b.IpAddress &&
                      a.IsOnline == b.IsOnline &&
                      a.IsAuthorized == b.IsAuthorized &&
                      a.TotalJobsSubmitted == b.TotalJobsSubmitted);

        if (prevId is not null)
        {
            var match = Clients.FirstOrDefault(c => c.ClientId == prevId);
            if (match is not null && !ReferenceEquals(_selectedClient, match))
            {
                _selectedClient = match;
                OnPropertyChanged(nameof(SelectedClient));
            }
        }
        else
        {
            SelectedClient = Clients.FirstOrDefault();
        }

        RebuildClearQueueScopes(incoming);
    }

    private void RebuildClearQueueScopes(IReadOnlyList<ClientNodeDto> clients)
    {
        var prevScopeClientId = SelectedClearQueueScope?.ClientId;
        var items = new List<ClearQueueScopeItem>
        {
            new(null, "Tất cả máy Client (Clear hết)")
        };

        foreach (var c in clients)
        {
            var userSuffix = string.IsNullOrWhiteSpace(c.LastUserName) ? c.IpAddress : c.LastUserName;
            items.Add(new ClearQueueScopeItem(c.ClientId, $"Chỉ máy: {c.DisplayName} ({userSuffix})"));
        }

        SyncCollectionByKey(
            ClearQueueScopes,
            items,
            x => x.ClientId ?? "__ALL__",
            (a, b) => a.DisplayLabel == b.DisplayLabel);

        SelectedClearQueueScope = ClearQueueScopes.FirstOrDefault(x =>
            string.Equals(x.ClientId, prevScopeClientId, StringComparison.OrdinalIgnoreCase))
            ?? ClearQueueScopes.FirstOrDefault();
    }

    private static void SyncCollectionByKey<T>(
        ObservableCollection<T> target,
        IReadOnlyList<T> source,
        Func<T, string> keySelector,
        Func<T, T, bool> unchangedComparer)
    {
        var sourceKeys = new HashSet<string>(source.Select(keySelector), StringComparer.OrdinalIgnoreCase);
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!sourceKeys.Contains(keySelector(target[i])))
                target.RemoveAt(i);
        }

        for (int i = 0; i < source.Count; i++)
        {
            var srcItem = source[i];
            var srcKey = keySelector(srcItem);

            int existingIdx = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (string.Equals(keySelector(target[j]), srcKey, StringComparison.OrdinalIgnoreCase))
                {
                    existingIdx = j;
                    break;
                }
            }

            if (existingIdx < 0)
            {
                if (i <= target.Count) target.Insert(i, srcItem);
                else target.Add(srcItem);
            }
            else
            {
                if (existingIdx != i && i < target.Count)
                    target.Move(existingIdx, i);

                if (!unchangedComparer(target[i], srcItem))
                    target[i] = srcItem;
            }
        }
    }

    private async Task RefreshQueueAndKpiOnlyAsync()
    {
        if (IsSimulationMode || !_api.IsConnected) return;

        var info = await _api.GetServerInfoAsync();
        if (info is not null)
        {
            ServiceConnected = true;
            ServerNameDisplay = info.ServerName;
            ServerIpDisplay = string.Join(", ", info.LocalIpAddresses);
            HttpsPort = info.HttpsPort;
            var primaryIp = info.LocalIpAddresses.FirstOrDefault(ip => !ip.StartsWith("172.", StringComparison.Ordinal))
                            ?? info.LocalIpAddresses.FirstOrDefault()
                            ?? "127.0.0.1";
            PrimaryEndpointDisplay = $"{primaryIp}:{info.HttpsPort}";
            var hostName = string.IsNullOrWhiteSpace(info.ServerHostName) ? Environment.MachineName : info.ServerHostName;
            HostEndpointDisplay = $"{hostName}:{info.HttpsPort}";
            CertFingerprintDisplay = info.CertThumbprintSha256;
            SpoolerHealthy = info.SpoolerRunning;
            IsAcceptingJobs = info.IsQueueAcceptingJobs;
            UptimeDisplay = TimeSpan.FromSeconds(info.UptimeSeconds).ToString(@"dd\.hh\:mm\:ss");

            TotalPrintersCount = info.TotalPrintersCount;
            ReadyPrintersCount = info.ReadyPrintersCount;
            OnlineClientsCount = info.OnlineClientsCount;
            TotalClientsCount = info.TotalClientsCount;
            QueuedJobsCount = info.QueuedJobsCount;
            JobsTodayCount = info.JobsTodayCount;
            CompletedTodayCount = info.CompletedTodayCount;
            FailedTodayCount = info.FailedTodayCount;

            StatusBannerText = info.SpoolerRunning && info.IsQueueAcceptingJobs
                ? "Hệ thống hoạt động ổn định"
                : !info.SpoolerRunning ? "Cảnh báo: Print Spooler đang dừng!" : "Đang tạm dừng nhận lệnh mới";
        }

        var q = await _api.GetActiveQueueAsync();
        var prevJobId = SelectedQueueJob?.JobId;
        SyncCollectionByKey(
            ActiveQueue,
            q,
            j => j.JobId.ToString("N"),
            (a, b) => a.Status == b.Status && a.Priority == b.Priority && a.TargetPrinterId == b.TargetPrinterId && a.ErrorMessageVi == b.ErrorMessageVi);
        SelectedQueueJob = (prevJobId.HasValue ? ActiveQueue.FirstOrDefault(j => j.JobId == prevJobId.Value) : null)
                           ?? ActiveQueue.FirstOrDefault();
    }

    private async Task LoadHistoryAndStatsAsync()
    {
        if (IsSimulationMode || !_api.IsConnected) return;

        DateTimeOffset fromUtc = SelectedStatsDaysIndex switch
        {
            0 => DateTimeOffset.Now.Date.ToUniversalTime(),
            1 => DateTimeOffset.UtcNow.AddDays(-7),
            2 => DateTimeOffset.UtcNow.AddDays(-30),
            _ => DateTimeOffset.UtcNow.AddDays(-365)
        };

        var hist = await _api.GetHistoryAsync(fromUtc, HistorySearchText);
        HistoryJobs.Clear();
        foreach (var h in hist) HistoryJobs.Add(h);

        var stats = await _api.GetStatisticsAsync(fromUtc);
        if (stats is not null)
        {
            ExpectedPagesStat = stats.TotalExpectedPages;
            ActualPagesStat = stats.TotalActualPagesVerified;

            PrinterStats.Clear();
            foreach (var ps in stats.ByPrinter) PrinterStats.Add(ps);

            DepartmentStats.Clear();
            foreach (var ds in stats.ByDepartment) DepartmentStats.Add(ds);

            SevenDayChart.Clear();
            int maxJobs = Math.Max(1, stats.Last7DaysActivity.Max(d => d.TotalJobs));
            foreach (var pt in stats.Last7DaysActivity)
            {
                double h = Math.Max(8, (pt.TotalJobs * 120.0) / maxJobs);
                SevenDayChart.Add(new ChartBarItem { Label = pt.DateLabel, Value = pt.TotalJobs, BarHeightPx = h });
            }
        }
    }

    private async Task LoadDiagnosticsAsync()
    {
        if (IsSimulationMode || !_api.IsConnected) return;
        var diag = await _api.RunDiagnosticsAsync();
        if (diag is null) return;

        DiagnosticChecks.Clear();
        foreach (var c in diag.Checks) DiagnosticChecks.Add(c);

        AutoHealingEvents.Clear();
        foreach (var e in diag.RecentHealingEvents) AutoHealingEvents.Add(e);
    }

    private async Task SaveSelectedPrinterAsync()
    {
        if (SelectedPrinter is null) return;
        bool ok = await _api.SavePrinterConfigAsync(SelectedPrinter.Id, new UpdatePrinterConfigRequest(
            EditPrinterFriendlyName,
            EditPrinterDepartment,
            EditPrinterShared,
            EditPrinterDefault,
            EditPrinterPriority,
            SelectedPrinter.RestrictToAllowedClients,
            SelectedPrinter.AllowedClientIds));

        if (!ok)
        {
            MessageBox.Show("Không thể lưu cấu hình (Chú ý: Không được bật chia sẻ đối với chính máy in ảo Phước Hào Smart Print).",
                "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        await RefreshAllAsync();
    }

    private async Task PrintSelectedPrinterTestPageAsync()
    {
        if (SelectedPrinter is null) return;
        var confirm = MessageBox.Show(
            $"Gửi 1 trang in thử Tiếng Việt ra máy in vật lý '{SelectedPrinter.FriendlyName}' ({SelectedPrinter.PortName})?",
            "Xác nhận in thử",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var (ok, msg) = await _api.PrintTestPageAsync(SelectedPrinter.Id);
        MessageBox.Show(msg, ok ? "Đã gửi trang in thử" : "Lỗi in thử", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async Task TogglePauseSelectedPrinterAsync()
    {
        if (SelectedPrinter is null) return;
        bool pause = SelectedPrinter.HealthState != PrinterHealthState.Paused;
        var (_, msg) = await _api.PausePrinterAsync(SelectedPrinter.Id, pause);
        MessageBox.Show(msg, "Trạng thái hàng đợi máy in", MessageBoxButton.OK, MessageBoxImage.Information);
        await RefreshAllAsync();
    }

    private async Task GenerateNewPinAsync()
    {
        var pin = await _api.CreatePairingCodeAsync(NewPinDepartment, 120);
        if (pin is not null)
            ActivePairingPin = pin.Code;
    }

    private async Task SaveSelectedClientAsync()
    {
        if (SelectedClient is null) return;
        await _api.UpdateClientAsync(SelectedClient.ClientId, new UpdateClientNodeRequest(
            EditClientName,
            EditClientDepartment,
            EditClientAuthorized,
            SelectedClient.PreferredPrinterId));
        await RefreshAllAsync();
    }

    private async Task RevokeSelectedClientAsync()
    {
        if (SelectedClient is null) return;
        var confirm = MessageBox.Show(
            $"Thu hồi quyền và ngắt kết nối máy '{SelectedClient.DisplayName}'?",
            "Xác nhận thu hồi quyền",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var (_, msg) = await _api.RevokeClientAsync(SelectedClient.ClientId);
        MessageBox.Show(msg, "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
        await RefreshAllAsync();
    }

    private async Task ClearSelectedClientQueueAsync()
    {
        if (SelectedClient is null) return;
        var confirm = MessageBox.Show(
            $"Xác nhận hủy toàn bộ các lệnh in đang chờ / đang treo của riêng máy '{SelectedClient.DisplayName}' ({SelectedClient.LastUserName})?\n\nLưu ý: Lệnh in của các máy Client khác sẽ KHÔNG bị ảnh hưởng.",
            "Xác nhận Clear hàng chờ của Client",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var res = await _api.ClearQueueAsync(SelectedClient.ClientId);
        if (res is not null)
        {
            MessageBox.Show(res.MessageVi, "Kết quả Clear hàng chờ", MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAllAsync();
        }
    }

    private async Task ExecuteClearQueueByScopeAsync()
    {
        var targetClientId = SelectedClearQueueScope?.ClientId;
        var scopeLabel = SelectedClearQueueScope?.DisplayLabel ?? "Tất cả máy Client (Clear hết)";

        string promptVi = string.IsNullOrWhiteSpace(targetClientId)
            ? "Bạn có chắc chắn muốn XÓA SẠCH TOÀN BỘ HÀNG CHỜ IN của TẤT CẢ các máy Client trên Máy chủ (bao gồm các lệnh đang chờ, tạm dừng, lỗi hoặc đang treo trên Spooler)?"
            : $"Bạn có chắc chắn muốn xóa toàn bộ các lệnh in đang chờ / đang treo của '{scopeLabel}'?\n\nCác máy Client khác hoàn toàn không bị ảnh hưởng.";

        var confirm = MessageBox.Show(
            promptVi,
            "Xác nhận Clear hàng chờ in",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        var res = await _api.ClearQueueAsync(targetClientId);
        if (res is not null)
        {
            MessageBox.Show(res.MessageVi, "Hoàn tất Clear hàng chờ", MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAllAsync();
        }
    }

    private async Task RedirectSelectedJobAsync()
    {
        if (SelectedQueueJob is null || RedirectTargetPrinter is null) return;
        var confirm = MessageBox.Show(
            $"Xác nhận chuyển lệnh in '{SelectedQueueJob.DocumentName}' sang máy in '{RedirectTargetPrinter.FriendlyName}'?",
            "Xác nhận chuyển máy in đích",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        var (ok, msg) = await _api.RedirectJobAsync(SelectedQueueJob.JobId, RedirectTargetPrinter.Id);
        MessageBox.Show(msg, ok ? "Đã chuyển máy in" : "Không thể chuyển", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        await RefreshAllAsync();
    }

    private void ExportHistoryCsv()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "CSV UTF-8 (*.csv)|*.csv",
            FileName = $"Lich_su_in_PhuocHao_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExporter.ExportJobsToCsv(dlg.FileName, HistoryJobs);
            MessageBox.Show($"Đã xuất báo cáo CSV thành công:\n{dlg.FileName}", "Xuất CSV", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ExportHistoryExcel()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Excel Workbook (*.xlsx)|*.xlsx",
            FileName = $"Thong_ke_in_PhuocHao_{DateTime.Now:yyyyMMdd_HHmm}.xlsx"
        };
        if (dlg.ShowDialog() == true)
        {
            ReportExporter.ExportJobsToExcel(dlg.FileName, HistoryJobs);
            MessageBox.Show($"Đã xuất báo cáo Excel (.xlsx) thành công:\n{dlg.FileName}", "Xuất Excel", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private async Task ExportDiagnosticReportJsonAsync()
    {
        var diag = await _api.RunDiagnosticsAsync();
        if (diag is null) return;
        var dlg = new SaveFileDialog
        {
            Filter = "Diagnostic Report JSON (*.json)|*.json",
            FileName = $"PhuocHao_Diagnostic_Report_{DateTime.Now:yyyyMMdd_HHmmss}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            var json = JsonSerializer.Serialize(diag, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(dlg.FileName, json);
            MessageBox.Show($"Đã lưu báo cáo chẩn đoán kỹ thuật:\n{dlg.FileName}", "Báo cáo chẩn đoán", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void PopulateExplicitSimulationData()
    {
        StatusBannerText = "[SIMULATION MODE] Đang hiển thị dữ liệu mô phỏng phục vụ kiểm thử giao diện";
        TotalPrintersCount = 3;
        ReadyPrintersCount = 3;
        OnlineClientsCount = 8;
        TotalClientsCount = 10;
        QueuedJobsCount = 2;
        JobsTodayCount = 42;
        CompletedTodayCount = 40;
        FailedTodayCount = 0;

        SevenDayChart.Clear();
        int[] vals = { 24, 38, 31, 45, 52, 48, 42 };
        for (int i = 0; i < 7; i++)
        {
            var d = DateTime.Now.AddDays(-(6 - i)).ToString("dd/MM");
            SevenDayChart.Add(new ChartBarItem { Label = d, Value = vals[i], BarHeightPx = vals[i] * 2.1 });
        }
    }

    private void SaveUiPreferences()
    {
        var existing = ServerUiPreferences.Load();
        existing.StartWithWindows = _startWithWindows;
        existing.HideToTrayOnClose = _hideToTrayOnClose;
        existing.Save();
    }

    private async Task CheckUpdatesAsync(bool showUpToDatePopup)
    {
        if (_isDownloadingUpdate)
            return;

        UpdateSettingsStatusText = "Đang kiểm tra phiên bản mới từ GitHub Releases...";
        var res = await AppUpdateService.CheckForUpdatesAsync(isServerRole: true);
        _latestUpdateInfo = res;
        HasAvailableUpdate = res.HasUpdate;
        if (res.HasUpdate)
        {
            UpdateBannerText = $"Đã có phiên bản mới v{res.LatestVersion} (Hiện tại: v{res.CurrentVersion}) — {res.ReleaseNotesVi}";
            UpdateSettingsStatusText = $"Đã có bản mới v{res.LatestVersion}: {res.ReleaseNotesVi}";

            if (showUpToDatePopup)
            {
                var confirm = MessageBox.Show(
                    $"Đã có phiên bản mới Phước Hào Print Server v{res.LatestVersion} (Phiên bản hiện tại: v{res.CurrentVersion}).\n\n" +
                    $"Nội dung nâng cấp:\n{res.ReleaseNotesVi}\n\n" +
                    "Bạn có muốn tự động tải về và cài đặt cập nhật ngay bây giờ không? (Toàn bộ cấu hình máy in và kết nối Client được giữ nguyên)",
                    $"Cập nhật Phước Hào Print Server v{res.LatestVersion}",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (confirm == MessageBoxResult.Yes)
                {
                    await DownloadAndInstallServerUpdateAsync();
                }
            }
        }
        else
        {
            UpdateSettingsStatusText = $"Bạn đang sử dụng phiên bản Server mới nhất (v{res.CurrentVersion}).";
            if (showUpToDatePopup)
            {
                MessageBox.Show(
                    $"Bạn đang sử dụng phiên bản Phước Hào Print Server mới nhất (v{res.CurrentVersion}).",
                    "Kiểm tra cập nhật",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }
    }

    private async Task DownloadAndInstallServerUpdateAsync()
    {
        if (_isDownloadingUpdate)
            return;

        if (_latestUpdateInfo is null || !_latestUpdateInfo.HasUpdate)
        {
            var fresh = await AppUpdateService.CheckForUpdatesAsync(isServerRole: true);
            _latestUpdateInfo = fresh;
            HasAvailableUpdate = fresh.HasUpdate;
            if (!fresh.HasUpdate)
            {
                MessageBox.Show(
                    $"Bạn đang sử dụng phiên bản Server mới nhất (v{fresh.CurrentVersion}).",
                    "Cập nhật phần mềm",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }
        }

        _isDownloadingUpdate = true;
        OnPropertyChanged(nameof(IsNotDownloadingUpdate));
        UpdateActionButtonText = "Đang tải...";
        UpdateBannerText = $"Đang tải gói nâng cấp Server v{_latestUpdateInfo.LatestVersion}... Vui lòng chờ giây lát.";
        UpdateSettingsStatusText = UpdateBannerText;

        try
        {
            var progress = new Progress<int>(pct =>
            {
                UpdateActionButtonText = $"Đang tải... {pct}%";
                UpdateBannerText = $"Đang tải gói nâng cấp Server v{_latestUpdateInfo.LatestVersion} ({pct}%)...";
                UpdateSettingsStatusText = UpdateBannerText;
            });

            var (launched, msg) = await AppUpdateService.DownloadAndLaunchUpdateAsync(_latestUpdateInfo, percentProgress: progress);
            UpdateSettingsStatusText = msg;

            if (launched)
            {
                RequestFullApplicationExitForUpdate?.Invoke();
            }
            else
            {
                MessageBox.Show(msg, "Cập nhật phần mềm", MessageBoxButton.OK, MessageBoxImage.Information);
                UpdateBannerText = $"Đã có phiên bản mới v{_latestUpdateInfo.LatestVersion} (Hiện tại: v{_latestUpdateInfo.CurrentVersion}) — {_latestUpdateInfo.ReleaseNotesVi}";
            }
        }
        finally
        {
            _isDownloadingUpdate = false;
            OnPropertyChanged(nameof(IsNotDownloadingUpdate));
            UpdateActionButtonText = "Tải & Cập nhật ngay";
        }
    }
}
