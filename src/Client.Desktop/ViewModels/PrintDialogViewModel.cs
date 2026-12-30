using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Client.Service;
using Client.Service.Data;
using Shared.Contracts;
using Shared.Core;
using Shared.UI;

namespace Client.Desktop.ViewModels;

public sealed record FitModeOptionItem(PageFitMode Mode, string DisplayNameVi);
public sealed record InkDensityOptionItem(DotMatrixInkDensityMode Mode, string DisplayNameVi);

public sealed class PrintDialogViewModel : ObservableObject
{
    private readonly ClientRuntimeEngine _engine;
    private readonly CapturedJobMetadataDto _captured;
    private readonly Action<bool> _closeWindowCallback;

    private PrinterInfoDto? _selectedPrinter;
    private PaperSizeOptionDto? _selectedPaper;
    private PaperBinOptionDto? _selectedBin;
    private PrintResolutionOptionDto? _selectedResolution;

    private bool _isPortrait = true;
    private int _copies = 1;
    private bool _collate = true;
    private int _duplexIndex; // 0=Simplex, 1=LongEdge, 2=ShortEdge
    private int _colorIndex;  // 0=Monochrome, 1=Color
    private PageFitMode _selectedFitMode = PageFitMode.PhysicalSheetMatch;
    private double _customScalePercent = 100.0;
    private double _targetEdgeMarginMm;
    private bool _centerOnPage = true;
    private bool _autoRotate;
    private bool _trimTrailingBlankArea = true;
    private DotMatrixInkDensityMode _selectedInkDensityMode = DotMatrixInkDensityMode.NormalOriginal;

    private bool _useAllPages = true;
    private string _customPageRange = "";
    private int _pageSubsetIndex; // 0=All, 1=Odd, 2=Even

    private int _currentPageNumber = 1;
    private double _zoomPercent = 100.0;
    private BitmapSource? _previewImage;
    private double _previewCanvasWidth = 420;
    private double _previewCanvasHeight = 594;

    private bool _isConnected;
    private string _connectionBadgeText = "Đang kiểm tra máy chủ...";
    private bool _isFromOfflineCache;
    private string? _offlineWarningText;
    private bool _hasClippingWarning;
    private string? _clippingWarningText;
    private bool _hasSmartMemoryMatch;
    private string? _smartMemoryHintText;
    private string _dimensionsSummaryText = "";
    private string? _validationErrorText;
    private ClientSettingsEntity? _cachedSettings;
    private bool _suppressPreviewRender;

    public ObservableCollection<PrinterInfoDto> Printers { get; } = new();
    public ObservableCollection<PaperSizeOptionDto> PaperSizes { get; } = new();
    public ObservableCollection<PaperBinOptionDto> PaperBins { get; } = new();
    public ObservableCollection<PrintResolutionOptionDto> Resolutions { get; } = new();
    public IReadOnlyList<FitModeOptionItem> FitModeOptions { get; } = new[]
    {
        new FitModeOptionItem(PageFitMode.PhysicalSheetMatch, "Chuẩn 1:1 theo khổ giấy — Không cộng dồn lề (Mặc định)"),
        new FitModeOptionItem(PageFitMode.StretchFillEdgeToEdge, "In sát mép 4 cạnh tối đa — Tự cắt lề trắng & mở rộng sát 4 mép"),
        new FitModeOptionItem(PageFitMode.TightEdgeToEdge, "In sát mép (Giữ nguyên tỷ lệ 1:1 — Cho ảnh / bản vẽ)"),
        new FitModeOptionItem(PageFitMode.FitToPrintableArea, "Co vừa trong vùng in phần cứng"),
        new FitModeOptionItem(PageFitMode.ActualSize, "Kích thước thực tế (100%)"),
        new FitModeOptionItem(PageFitMode.ShrinkOversize, "Chỉ thu nhỏ trang quá khổ"),
        new FitModeOptionItem(PageFitMode.CustomScale, "Tỷ lệ tùy chỉnh (%)")
    };

    public IReadOnlyList<InkDensityOptionItem> InkDensityOptions { get; } = new[]
    {
        new InkDensityOptionItem(DotMatrixInkDensityMode.NormalOriginal, "Bình thường (Gốc — Cho ảnh & tài liệu màu)"),
        new InkDensityOptionItem(DotMatrixInkDensityMode.CrispBlack, "Đậm vừa — Khử hạt xám (Đen đặc 100%)"),
        new InkDensityOptionItem(DotMatrixInkDensityMode.BoldClear, "Đậm rõ — Khuyên dùng cho Máy in kim LQ-310"),
        new InkDensityOptionItem(DotMatrixInkDensityMode.ExtraBoldRibbon, "Siêu đậm — Cho ruy-băng nhạt / nét chữ mảnh")
    };

    public string DocumentTitle => _captured.DocumentName;
    public int TotalPages => _captured.SourcePageCount;
    public string AllPagesLabel => $"Tất cả trang (1 - {_captured.SourcePageCount})";
    public string FooterMetaText =>
        $"{_captured.SourcePageCount} trang • {FormatBytes(_captured.FileSizeBytes)} • Khổ gốc: {_captured.SourceWidthMm:0.#}×{_captured.SourceHeightMm:0.#} mm";

    public bool IsConnected { get => _isConnected; set => SetProperty(ref _isConnected, value); }
    public string ConnectionBadgeText { get => _connectionBadgeText; set => SetProperty(ref _connectionBadgeText, value); }
    public bool IsFromOfflineCache { get => _isFromOfflineCache; set => SetProperty(ref _isFromOfflineCache, value); }
    public string? OfflineWarningText { get => _offlineWarningText; set => SetProperty(ref _offlineWarningText, value); }
    public bool HasClippingWarning { get => _hasClippingWarning; set => SetProperty(ref _hasClippingWarning, value); }
    public string? ClippingWarningText { get => _clippingWarningText; set => SetProperty(ref _clippingWarningText, value); }
    public bool HasSmartMemoryMatch { get => _hasSmartMemoryMatch; set => SetProperty(ref _hasSmartMemoryMatch, value); }
    public string? SmartMemoryHintText { get => _smartMemoryHintText; set => SetProperty(ref _smartMemoryHintText, value); }
    public string DimensionsSummaryText { get => _dimensionsSummaryText; set => SetProperty(ref _dimensionsSummaryText, value); }
    public string? ValidationErrorText { get => _validationErrorText; set => SetProperty(ref _validationErrorText, value); }

    public PrinterInfoDto? SelectedPrinter
    {
        get => _selectedPrinter;
        set
        {
            if (SetProperty(ref _selectedPrinter, value))
            {
                bool prevSuppress = _suppressPreviewRender;
                _suppressPreviewRender = true;
                try
                {
                    ApplySelectedPrinterCapabilities();
                    if (!prevSuppress && _cachedSettings is not null && value is not null)
                    {
                        var perPrinterLast = _engine.GetSavedTicketForPrinter(_cachedSettings, value.Id);
                        if (perPrinterLast is not null)
                            ApplyTicketToCurrentPrinterUi(perPrinterLast, preserveExactOrientation: false, allowEconomyResolutionFromTicket: false);
                    }
                }
                finally
                {
                    _suppressPreviewRender = prevSuppress;
                }

                OnPropertyChanged(nameof(SupportsDuplex));
                OnPropertyChanged(nameof(SupportsColor));
                OnPropertyChanged(nameof(PrinterStatusLabel));
                if (!_suppressPreviewRender)
                    _ = RenderPreviewAsync();
            }
        }
    }

    public bool SupportsDuplex => SelectedPrinter?.Capabilities.SupportsDuplex ?? false;
    public bool SupportsColor => SelectedPrinter?.Capabilities.SupportsColor ?? false;
    public string PrinterStatusLabel => SelectedPrinter is null
        ? "Chưa có máy in khả dụng"
        : $"{SelectedPrinter.StatusTextVi} • Phòng: {SelectedPrinter.Department}";

    public PaperSizeOptionDto? SelectedPaper
    {
        get => _selectedPaper;
        set
        {
            if (SetProperty(ref _selectedPaper, value))
            {
                AutoAlignOrientationToPaper(value);
                _ = RenderPreviewAsync();
            }
        }
    }

    public PaperBinOptionDto? SelectedBin
    {
        get => _selectedBin;
        set
        {
            if (SetProperty(ref _selectedBin, value) && !_suppressPreviewRender)
                _ = RenderPreviewAsync();
        }
    }
    public PrintResolutionOptionDto? SelectedResolution { get => _selectedResolution; set => SetProperty(ref _selectedResolution, value); }

    public bool IsPortrait
    {
        get => _isPortrait;
        set
        {
            if (SetProperty(ref _isPortrait, value))
            {
                OnPropertyChanged(nameof(IsLandscape));
                _ = RenderPreviewAsync();
            }
        }
    }

    public bool IsLandscape
    {
        get => !_isPortrait;
        set => IsPortrait = !value;
    }

    public int Copies
    {
        get => _copies;
        set
        {
            int max = SelectedPrinter?.Capabilities.MaxCopies ?? 99;
            SetProperty(ref _copies, Math.Clamp(value, 1, max));
        }
    }

    public bool Collate { get => _collate; set => SetProperty(ref _collate, value); }
    public int DuplexIndex { get => _duplexIndex; set => SetProperty(ref _duplexIndex, SupportsDuplex ? value : 0); }
    public int ColorIndex { get => _colorIndex; set => SetProperty(ref _colorIndex, SupportsColor ? value : 0); }

    public PageFitMode SelectedFitMode
    {
        get => _selectedFitMode;
        set
        {
            if (SetProperty(ref _selectedFitMode, value))
            {
                OnPropertyChanged(nameof(IsCustomScaleSelected));
                OnPropertyChanged(nameof(IsEdgeMarginSelected));
                _ = RenderPreviewAsync();
            }
        }
    }

    public bool IsCustomScaleSelected => SelectedFitMode == PageFitMode.CustomScale;
    public bool IsEdgeMarginSelected => SelectedFitMode is PageFitMode.StretchFillEdgeToEdge or PageFitMode.TightEdgeToEdge;

    public double TargetEdgeMarginMm
    {
        get => _targetEdgeMarginMm;
        set
        {
            if (SetProperty(ref _targetEdgeMarginMm, Math.Clamp(value, 0.0, 35.0)))
                _ = RenderPreviewAsync();
        }
    }

    public double CustomScalePercent
    {
        get => _customScalePercent;
        set
        {
            if (SetProperty(ref _customScalePercent, Math.Clamp(value, 10, 400)))
                _ = RenderPreviewAsync();
        }
    }

    public bool CenterOnPage
    {
        get => _centerOnPage;
        set { if (SetProperty(ref _centerOnPage, value)) _ = RenderPreviewAsync(); }
    }

    public bool AutoRotate
    {
        get => _autoRotate;
        set { if (SetProperty(ref _autoRotate, value)) _ = RenderPreviewAsync(); }
    }

    public bool TrimTrailingBlankArea
    {
        get => _trimTrailingBlankArea;
        set
        {
            if (SetProperty(ref _trimTrailingBlankArea, value))
            {
                AutoAlignOrientationToPaper(SelectedPaper);
                _ = RenderPreviewAsync();
            }
        }
    }

    public DotMatrixInkDensityMode SelectedInkDensityMode
    {
        get => _selectedInkDensityMode;
        set
        {
            if (SetProperty(ref _selectedInkDensityMode, value))
                _ = RenderPreviewAsync();
        }
    }

    public bool UseAllPages
    {
        get => _useAllPages;
        set
        {
            if (SetProperty(ref _useAllPages, value))
                OnPropertyChanged(nameof(UseCustomPages));
        }
    }

    public bool UseCustomPages
    {
        get => !_useAllPages;
        set => UseAllPages = !value;
    }

    public string CustomPageRange { get => _customPageRange; set => SetProperty(ref _customPageRange, value); }
    public int PageSubsetIndex { get => _pageSubsetIndex; set => SetProperty(ref _pageSubsetIndex, value); }

    public int CurrentPageNumber
    {
        get => _currentPageNumber;
        set
        {
            var clamped = Math.Clamp(value, 1, Math.Max(1, TotalPages));
            if (SetProperty(ref _currentPageNumber, clamped))
                _ = RenderPreviewAsync();
        }
    }

    public double ZoomPercent
    {
        get => _zoomPercent;
        set
        {
            if (SetProperty(ref _zoomPercent, Math.Clamp(value, 40, 250)))
                UpdatePreviewDimensions();
        }
    }

    public BitmapSource? PreviewImage { get => _previewImage; set => SetProperty(ref _previewImage, value); }
    public double PreviewCanvasWidth { get => _previewCanvasWidth; set => SetProperty(ref _previewCanvasWidth, value); }
    public double PreviewCanvasHeight { get => _previewCanvasHeight; set => SetProperty(ref _previewCanvasHeight, value); }

    public RelayCommand PrevPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public RelayCommand IncreaseCopiesCommand { get; }
    public RelayCommand DecreaseCopiesCommand { get; }
    public RelayCommand ZoomInCommand { get; }
    public RelayCommand ZoomOutCommand { get; }
    public RelayCommand FitPageZoomCommand { get; }
    public RelayCommand FitWidthZoomCommand { get; }
    public RelayCommand OpenSettingsWindowCommand { get; }
    public AsyncRelayCommand SubmitPrintCommand { get; }
    public AsyncRelayCommand CancelPrintCommand { get; }

    public PrintDialogViewModel(
        ClientRuntimeEngine engine,
        CapturedJobMetadataDto captured,
        Action<bool> closeWindowCallback)
    {
        _engine = engine;
        _captured = captured;
        _closeWindowCallback = closeWindowCallback;
        _isPortrait = captured.SourceOrientation == PageOrientationMode.Portrait;

        PrevPageCommand = new RelayCommand(() => CurrentPageNumber--);
        NextPageCommand = new RelayCommand(() => CurrentPageNumber++);
        IncreaseCopiesCommand = new RelayCommand(() => Copies++);
        DecreaseCopiesCommand = new RelayCommand(() => Copies--);
        ZoomInCommand = new RelayCommand(() => ZoomPercent += 20);
        ZoomOutCommand = new RelayCommand(() => ZoomPercent -= 20);
        FitPageZoomCommand = new RelayCommand(() => ZoomPercent = 100);
        FitWidthZoomCommand = new RelayCommand(() => ZoomPercent = 135);
        OpenSettingsWindowCommand = new RelayCommand(OpenSettingsDialog);
        SubmitPrintCommand = new AsyncRelayCommand(SubmitConfirmedPrintAsync);
        CancelPrintCommand = new AsyncRelayCommand(CancelAndCloseAsync);
    }

    public async Task InitializeAsync()
    {
        var settings = await _engine.GetSettingsAsync();
        _cachedSettings = settings;
        var fetch = await _engine.FetchAvailablePrintersAsync();

        IsConnected = !fetch.IsFromOfflineCache && _engine.IsConnectedToServer;
        IsFromOfflineCache = fetch.IsFromOfflineCache;
        OfflineWarningText = fetch.WarningMessageVi;
        ConnectionBadgeText = IsConnected ? _engine.ConnectionSummaryVi : "Offline — Hàng đợi cục bộ";

        Printers.Clear();
        foreach (var p in fetch.Printers)
            Printers.Add(p);

        _suppressPreviewRender = true;
        try
        {
            SmartDocumentMatchResult? smartMatch = null;
            PrinterInfoDto? smartPrinter = null;

            if (settings.EnableSmartDocumentMemory)
            {
                smartMatch = SmartPrintMemoryService.FindBestMatch(
                    settings.DocumentSmartProfilesJson,
                    _captured.DocumentName,
                    _captured.Sha256Checksum,
                    _captured.SourceWidthMm,
                    _captured.SourceHeightMm);

                if (smartMatch is not null)
                {
                    smartPrinter = Printers.FirstOrDefault(p => p.Id == smartMatch.Profile.Ticket.TargetPrinterId)
                                   ?? Printers.FirstOrDefault(p => string.Equals(
                                       p.FriendlyName,
                                       smartMatch.Profile.Ticket.TargetPrinterName,
                                       StringComparison.OrdinalIgnoreCase));
                }
            }

            if (smartMatch is not null && smartPrinter is not null)
            {
                SelectedPrinter = smartPrinter;
                ApplyTicketToCurrentPrinterUi(
                    smartMatch.Profile.Ticket,
                    preserveExactOrientation: true,
                    allowEconomyResolutionFromTicket: true);

                HasSmartMemoryMatch = true;
                SmartMemoryHintText = smartMatch.MatchKind == SmartMatchKind.TemplatePattern
                    ? $"Cấu hình thông minh: Nhận diện mẫu tương tự '{smartMatch.Profile.LastDocumentName}' → đã tự chọn sẵn '{smartPrinter.FriendlyName}' & thông số in."
                    : $"Cấu hình thông minh: Đã tự chọn sẵn máy in '{smartPrinter.FriendlyName}' & thông số từ lần in trước của tài liệu này.";
            }
            else
            {
                HasSmartMemoryMatch = false;
                SmartMemoryHintText = null;

                SelectedPrinter = Printers.FirstOrDefault(p => p.Id == settings.PreferredPrinterId)
                                  ?? Printers.FirstOrDefault(p => p.IsDefault)
                                  ?? Printers.FirstOrDefault();

                if (SelectedPrinter is not null)
                {
                    var last = _engine.GetSavedTicketForPrinter(settings, SelectedPrinter.Id);
                    if (last is not null)
                    {
                        ApplyTicketToCurrentPrinterUi(last, preserveExactOrientation: false, allowEconomyResolutionFromTicket: false);
                    }
                }
            }
        }
        finally
        {
            _suppressPreviewRender = false;
        }

        await RenderPreviewAsync();
    }

    private void ApplyTicketToCurrentPrinterUi(
        PrintTicketDto saved,
        bool preserveExactOrientation,
        bool allowEconomyResolutionFromTicket)
    {
        _trimTrailingBlankArea = saved.TrimTrailingBlankArea;
        OnPropertyChanged(nameof(TrimTrailingBlankArea));
        _autoRotate = saved.AutoRotate;
        OnPropertyChanged(nameof(AutoRotate));
        _centerOnPage = saved.CenterOnPage;
        OnPropertyChanged(nameof(CenterOnPage));
        _collate = saved.Collate;
        OnPropertyChanged(nameof(Collate));
        _selectedFitMode = (!saved.HasExplicitFitModeChoice && saved.FitMode == PageFitMode.FitToPrintableArea)
            ? PageFitMode.PhysicalSheetMatch
            : saved.FitMode;
        OnPropertyChanged(nameof(SelectedFitMode));
        OnPropertyChanged(nameof(IsCustomScaleSelected));
        OnPropertyChanged(nameof(IsEdgeMarginSelected));
        _customScalePercent = saved.CustomScalePercent;
        OnPropertyChanged(nameof(CustomScalePercent));
        _targetEdgeMarginMm = Math.Clamp(saved.TargetEdgeMarginMm, 0.0, 35.0);
        OnPropertyChanged(nameof(TargetEdgeMarginMm));

        bool isDotMatrixHw = IsSelectedPrinterLikelyDotMatrix();
        if (saved.InkDensityMode != DotMatrixInkDensityMode.NormalOriginal)
        {
            _selectedInkDensityMode = saved.InkDensityMode;
        }
        else if (saved.HasExplicitFitModeChoice)
        {
            _selectedInkDensityMode = saved.EnhanceDotMatrixCrispness
                ? DotMatrixInkDensityMode.BoldClear
                : DotMatrixInkDensityMode.NormalOriginal;
        }
        else
        {
            _selectedInkDensityMode = isDotMatrixHw
                ? DotMatrixInkDensityMode.BoldClear
                : DotMatrixInkDensityMode.NormalOriginal;
        }
        OnPropertyChanged(nameof(SelectedInkDensityMode));

        var matchingPaper = PaperSizes.FirstOrDefault(x => x.PaperId == saved.PaperId)
                            ?? PaperSizes.FirstOrDefault(x =>
                                Math.Abs(x.WidthMm - saved.OutputWidthMm) <= 1.5 &&
                                Math.Abs(x.HeightMm - saved.OutputHeightMm) <= 1.5);
        if (matchingPaper is not null)
        {
            _selectedPaper = matchingPaper;
            OnPropertyChanged(nameof(SelectedPaper));
            if (preserveExactOrientation)
            {
                _isPortrait = saved.Orientation == PageOrientationMode.Portrait;
                OnPropertyChanged(nameof(IsPortrait));
                OnPropertyChanged(nameof(IsLandscape));
            }
            else
            {
                AutoAlignOrientationToPaper(matchingPaper);
            }
        }

        var matchingBin = PaperBins.FirstOrDefault(b => b.BinId == saved.BinId);
        if (matchingBin is not null)
            SelectedBin = matchingBin;

        // Only restore <300 DPI Economy/Draft if user explicitly saved it AND we are not auto-upgrading a dot-matrix printer to crisp Letter Quality
        bool isDotMatrixCrisp = _selectedInkDensityMode != DotMatrixInkDensityMode.NormalOriginal && IsSelectedPrinterLikelyDotMatrix();
        if ((allowEconomyResolutionFromTicket && (!isDotMatrixCrisp || saved.DpiX >= 240)) ||
            (saved.DpiX >= 300 && saved.DpiY >= 180))
        {
            var matchingRes = Resolutions.FirstOrDefault(r => r.DpiX == saved.DpiX && r.DpiY == saved.DpiY);
            if (matchingRes is not null)
                SelectedResolution = matchingRes;
        }

        if (SupportsColor)
        {
            // For Smart Document Memory match, honor exact saved Color/Monochrome choice; otherwise default to Normal Color!
            ColorIndex = allowEconomyResolutionFromTicket
                ? (saved.ColorMode == ColorOutputMode.Color ? 1 : 0)
                : 1;
        }
        else
        {
            ColorIndex = 0;
        }

        DuplexIndex = SupportsDuplex ? saved.Duplex switch
        {
            DuplexMode.VerticalLongEdge => 1,
            DuplexMode.HorizontalShortEdge => 2,
            _ => 0
        } : 0;
    }

    private void ApplySelectedPrinterCapabilities()
    {
        PaperSizes.Clear();
        PaperBins.Clear();
        Resolutions.Clear();

        if (SelectedPrinter is null)
            return;

        foreach (var ps in SelectedPrinter.Capabilities.PaperSizes)
        {
            var cleanName = CleanDriverString(ps.Name, $"Paper {ps.PaperId}");
            var cleanDisplay = CleanDriverDisplayPaper(cleanName, ps.DisplayName, ps.WidthMm, ps.HeightMm);
            PaperSizes.Add(ps with { Name = cleanName, DisplayName = cleanDisplay });
        }
        foreach (var b in SelectedPrinter.Capabilities.PaperBins)
        {
            var cleanBin = CleanDriverString(b.Name, $"Khay {b.BinId}");
            PaperBins.Add(b with { Name = cleanBin });
        }

        // Normalize resolution labels and order Normal ("Bình thường", 300..600 DPI) FIRST, Economy/Draft LAST
        var normalizedRes = SelectedPrinter.Capabilities.Resolutions
            .Select(SmartPrintMemoryService.NormalizeResolutionLabel)
            .OrderBy(r => (r.DpiX is >= 300 and <= 600 && r.DpiY is >= 180 and <= 600) ? 0 : (r.DpiX > 600 || r.DpiY > 600) ? 1 : 2)
            .ThenByDescending(r => r.DpiX <= 600 ? r.DpiY : -r.DpiX)
            .ThenByDescending(r => r.DpiX <= 600 ? r.DpiX : -r.DpiY)
            .ToList();

        foreach (var r in normalizedRes)
            Resolutions.Add(r);

        var defaultPaper = PaperSizes.FirstOrDefault(p => p.IsDefault) ?? PaperSizes.FirstOrDefault();
        _selectedPaper = defaultPaper;
        OnPropertyChanged(nameof(SelectedPaper));
        AutoAlignOrientationToPaper(defaultPaper);

        SelectedBin = PaperBins.FirstOrDefault();
        SelectedResolution = SmartPrintMemoryService.SelectNormalDefaultResolution(Resolutions);

        DuplexIndex = 0;
        // Default to Normal Standard Color when printer supports color; user chooses Monochrome manually when wanting economy!
        ColorIndex = SupportsColor ? 1 : 0;

        _selectedFitMode = PageFitMode.PhysicalSheetMatch;
        OnPropertyChanged(nameof(SelectedFitMode));
        OnPropertyChanged(nameof(IsCustomScaleSelected));
        OnPropertyChanged(nameof(IsEdgeMarginSelected));
        _targetEdgeMarginMm = 0.0;
        OnPropertyChanged(nameof(TargetEdgeMarginMm));

        _selectedInkDensityMode = IsSelectedPrinterLikelyDotMatrix()
            ? DotMatrixInkDensityMode.BoldClear
            : DotMatrixInkDensityMode.NormalOriginal;
        OnPropertyChanged(nameof(SelectedInkDensityMode));
    }

    private bool IsSelectedPrinterLikelyDotMatrix()
    {
        if (SelectedPrinter is null)
            return false;

        int maxDpiY = SelectedPrinter.Capabilities.Resolutions.Count > 0
            ? SelectedPrinter.Capabilities.Resolutions.Max(r => r.DpiY)
            : 600;

        return PdfDocumentService.IsLikelyDotMatrixOrImpactPrinter(
            $"{SelectedPrinter.FriendlyName} {SelectedPrinter.SystemName} {SelectedPrinter.DriverName}",
            SelectedPrinter.Capabilities.SupportsColor,
            maxDpiY);
    }

    private static string CleanDriverString(string? raw, string fallback)
    {
        if (string.IsNullOrEmpty(raw)) return fallback;
        int nul = raw.IndexOf('\0');
        var clean = (nul >= 0 ? raw[..nul] : raw).Trim();
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean;
    }

    private static string CleanDriverDisplayPaper(string cleanName, string? rawDisplay, double wMm, double hMm)
    {
        if (cleanName.Contains("mm", StringComparison.OrdinalIgnoreCase) ||
            cleanName.Contains("cm", StringComparison.OrdinalIgnoreCase) ||
            cleanName.Contains(" in", StringComparison.OrdinalIgnoreCase) ||
            cleanName.Contains("inch", StringComparison.OrdinalIgnoreCase))
        {
            return cleanName;
        }

        if (!string.IsNullOrWhiteSpace(rawDisplay) && !rawDisplay.Contains('\0'))
            return rawDisplay.Trim();

        return $"{cleanName} ({wMm:0.#} × {hMm:0.#} mm)";
    }

    private void AutoAlignOrientationToPaper(PaperSizeOptionDto? paper)
    {
        if (paper is null || !File.Exists(_captured.LocalPdfPath))
            return;

        try
        {
            var (effW, effH, _) = PdfDocumentService.ResolveEffectivePageSizeMm(
                _captured.LocalPdfPath,
                0,
                paper.WidthMm,
                paper.HeightMm,
                _trimTrailingBlankArea);

            bool srcWide = effW > effH * 1.02;
            bool paperNativeWide = paper.WidthMm > paper.HeightMm * 1.02;

            // Match DEVMODE orientation to whether source aspect matches the paper's native Portrait feed aspect!
            // e.g. LQ-310 Half-A4 (210 x 148.5 mm) has paperNativeWide=true in DMORIENT_PORTRAIT (1),
            // so a 210x148.5 invoice stays IsPortrait=true (DMORIENT_PORTRAIT) instead of flipping 90 degrees!
            _isPortrait = (srcWide == paperNativeWide);
            OnPropertyChanged(nameof(IsPortrait));
            OnPropertyChanged(nameof(IsLandscape));
        }
        catch
        {
            // Keep current orientation on error
        }
    }

    public async Task RenderPreviewAsync()
    {
        if (_suppressPreviewRender || !File.Exists(_captured.LocalPdfPath))
            return;

        int pageIdx = Math.Clamp(CurrentPageNumber - 1, 0, Math.Max(0, TotalPages - 1));
        double targetNativeWMm = SelectedPaper?.WidthMm ?? 210;
        double targetNativeHMm = SelectedPaper?.HeightMm ?? 297;
        var outOrientation = IsPortrait ? PageOrientationMode.Portrait : PageOrientationMode.Landscape;
        double targetOrientedW = outOrientation == PageOrientationMode.Landscape ? targetNativeHMm : targetNativeWMm;
        double targetOrientedH = outOrientation == PageOrientationMode.Landscape ? targetNativeWMm : targetNativeHMm;
        var fitMode = SelectedFitMode;
        var densityMode = SelectedInkDensityMode;
        bool crispDotMatrix = densityMode != DotMatrixInkDensityMode.NormalOriginal;
        double edgeMarginMm = TargetEdgeMarginMm;
        var hwMargins = SelectedPrinter?.Capabilities.DefaultPrintableArea;
        if (hwMargins is not null && IsBorderlessTrayOrPaperSelected(SelectedBin, SelectedPaper))
        {
            hwMargins = new PrintableAreaMmDto(
                hwMargins.PhysicalWidthMm,
                hwMargins.PhysicalHeightMm,
                0.0,
                0.0,
                hwMargins.PhysicalWidthMm,
                hwMargins.PhysicalHeightMm);
        }
        bool cropFourMargins = fitMode is PageFitMode.TightEdgeToEdge or PageFitMode.StretchFillEdgeToEdge;

        var (srcWMm, srcHMm, cropRegion) = await Task.Run(() =>
            PdfDocumentService.ResolveEffectivePageRegionMm(
                _captured.LocalPdfPath,
                pageIdx,
                targetOrientedW,
                targetOrientedH,
                TrimTrailingBlankArea,
                cropAllFourWhiteMargins: cropFourMargins));

        var placement = PageLayoutCalculator.ComputePlacement(
            srcWMm,
            srcHMm,
            targetNativeWMm,
            targetNativeHMm,
            hwMargins,
            outOrientation,
            fitMode,
            CustomScalePercent,
            CenterOnPage,
            AutoRotate,
            edgeMarginMm);

        HasClippingWarning = placement.HasClippingRisk;
        ClippingWarningText = placement.ClippingWarningVi;
        string cropNote = cropRegion is null
            ? ""
            : (cropFourMargins
                ? $" [Đã cắt sát lề trắng 4 cạnh • Cách mép ~{placement.DestLeftMm:0.#}mm]"
                : " [Đã tự cắt khoảng trắng cuối trang]");
        DimensionsSummaryText = $"Nội dung: {srcWMm:0.#}×{srcHMm:0.#} mm{cropNote}  →  Giấy đích: {placement.PaperWidthMm:0.#}×{placement.PaperHeightMm:0.#} mm ({placement.EffectiveScaleRatio * 100:0}%)";

        UpdatePreviewDimensions(placement.PaperWidthMm, placement.PaperHeightMm);

        // Render true WYSIWYG sheet bitmap off UI thread (exact position, scale, crispness, and margins on physical paper!)
        var (sheetPixels, sheetW, sheetH, sheetStride) = await Task.Run(() =>
        {
            double pxPerMm = Math.Clamp(900.0 / Math.Max(placement.PaperWidthMm, placement.PaperHeightMm), 2.2, 5.0);
            int paperPxW = Math.Clamp((int)Math.Round(placement.PaperWidthMm * pxPerMm), 240, 1400);
            int paperPxH = Math.Clamp((int)Math.Round(placement.PaperHeightMm * pxPerMm), 180, 1400);

            int destPxW = Math.Clamp((int)Math.Round(placement.DestWidthMm * pxPerMm), 32, 2400);
            int destPxH = Math.Clamp((int)Math.Round(placement.DestHeightMm * pxPerMm), 32, 2400);
            int destLeftPx = (int)Math.Round(placement.DestLeftMm * pxPerMm);
            int destTopPx = (int)Math.Round(placement.DestTopMm * pxPerMm);

            var rendered = PdfDocumentService.RenderPageBgra(
                _captured.LocalPdfPath,
                pageIdx,
                destPxW,
                destPxH,
                rotate90Degrees: placement.RotateSource90Degrees,
                forPrinting: crispDotMatrix,
                cropRegion: cropRegion,
                enhanceDotMatrixCrispBlack: crispDotMatrix,
                reinforceVerticalLines360Dpi: false,
                inkDensityMode: densityMode);

            int stride = paperPxW * 4;
            byte[] sheet = new byte[stride * paperPxH];
            Array.Fill(sheet, (byte)255); // Pure white physical paper sheet

            int copyStartY = Math.Max(0, destTopPx);
            int copyEndY = Math.Min(paperPxH, destTopPx + rendered.HeightPx);
            int copyStartX = Math.Max(0, destLeftPx);
            int copyEndX = Math.Min(paperPxW, destLeftPx + rendered.WidthPx);
            int rowByteCount = Math.Max(0, (copyEndX - copyStartX) * 4);

            if (rowByteCount > 0)
            {
                for (int sy = copyStartY; sy < copyEndY; sy++)
                {
                    int srcY = sy - destTopPx;
                    int srcX = copyStartX - destLeftPx;
                    Buffer.BlockCopy(
                        rendered.BgraPixels,
                        (srcY * rendered.StrideBytes) + (srcX * 4),
                        sheet,
                        (sy * stride) + (copyStartX * 4),
                        rowByteCount);
                }
            }

            return (sheet, paperPxW, paperPxH, stride);
        });

        var bitmapSource = BitmapSource.Create(
            sheetW,
            sheetH,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            sheetPixels,
            sheetStride);
        bitmapSource.Freeze();
        PreviewImage = bitmapSource;
    }

    private static bool IsBorderlessTrayOrPaperSelected(PaperBinOptionDto? bin, PaperSizeOptionDto? paper)
    {
        static bool ContainsBorderlessKeyword(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return false;
            return text.Contains("ko viền", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("không viền", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("tràn viền", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("borderless", StringComparison.OrdinalIgnoreCase);
        }

        return ContainsBorderlessKeyword(bin?.Name)
               || ContainsBorderlessKeyword(paper?.Name)
               || ContainsBorderlessKeyword(paper?.DisplayName);
    }

    private void UpdatePreviewDimensions(double? paperWMm = null, double? paperHMm = null)
    {
        double wMm = paperWMm ?? (IsPortrait ? (SelectedPaper?.WidthMm ?? 210) : (SelectedPaper?.HeightMm ?? 297));
        double hMm = paperHMm ?? (IsPortrait ? (SelectedPaper?.HeightMm ?? 297) : (SelectedPaper?.WidthMm ?? 210));
        double scale = ZoomPercent / 100.0;
        PreviewCanvasWidth = Math.Round(wMm * 1.95 * scale);
        PreviewCanvasHeight = Math.Round(hMm * 1.95 * scale);
    }

    private async Task SubmitConfirmedPrintAsync()
    {
        ValidationErrorText = null;
        if (SelectedPrinter is null)
        {
            ValidationErrorText = "Chưa có máy in đích nào. Vui lòng nhấn biểu tượng Cài đặt (góc phải trên) để ghép nối với Máy chủ.";
            return;
        }

        string rangeExpr = UseAllPages ? "" : CustomPageRange.Trim();
        var subset = (PageSubsetMode)PageSubsetIndex;
        var (rangeValid, rangeErr, _) = PageRangeParser.Parse(rangeExpr, TotalPages, subset);
        if (!rangeValid)
        {
            ValidationErrorText = rangeErr;
            return;
        }

        var duplex = DuplexIndex switch
        {
            1 => DuplexMode.VerticalLongEdge,
            2 => DuplexMode.HorizontalShortEdge,
            _ => DuplexMode.Simplex
        };

        var ticket = new PrintTicketDto(
            SelectedPrinter.Id,
            SelectedPrinter.FriendlyName,
            SelectedPaper?.PaperId ?? 9,
            SelectedPaper?.DisplayName ?? "A4 (210 × 297 mm)",
            SelectedPaper?.WidthMm ?? 210,
            SelectedPaper?.HeightMm ?? 297,
            IsPortrait ? PageOrientationMode.Portrait : PageOrientationMode.Landscape,
            Copies,
            Collate,
            SupportsDuplex ? duplex : DuplexMode.Simplex,
            SupportsColor && ColorIndex == 1 ? ColorOutputMode.Color : ColorOutputMode.Monochrome,
            SelectedBin?.BinId ?? 0,
            SelectedResolution?.DpiX ?? 300,
            SelectedResolution?.DpiY ?? 300,
            SelectedFitMode,
            CustomScalePercent,
            CenterOnPage,
            AutoRotate,
            rangeExpr,
            subset,
            TrimTrailingBlankArea,
            SelectedInkDensityMode != DotMatrixInkDensityMode.NormalOriginal,
            HasExplicitFitModeChoice: true,
            InkDensityMode: SelectedInkDensityMode,
            TargetEdgeMarginMm: TargetEdgeMarginMm);

        var (ok, msg) = await _engine.ConfirmAndEnqueueJobAsync(_captured.JobId, ticket);
        if (!ok)
        {
            ValidationErrorText = msg;
            return;
        }

        _closeWindowCallback(true);
    }

    private async Task CancelAndCloseAsync()
    {
        await _engine.CancelCapturedOrOfflineJobAsync(_captured.JobId);
        _closeWindowCallback(false);
    }

    private void OpenSettingsDialog()
    {
        var win = new ClientSettingsAndQueueWindow(_engine) { HideOnCloseInsteadOfDestroy = false };
        win.ShowDialog();
        _ = InitializeAsync();
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1024 * 1024
            ? $"{bytes / (1024.0 * 1024.0):0.00} MB"
            : $"{Math.Max(1, bytes / 1024)} KB";
}
