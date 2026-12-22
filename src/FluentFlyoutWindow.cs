using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HwCharge
{
    /// <summary>
    /// MagicHub v1.0-rc1 — Windows 11 原生 Fluent 2 托盘硬件面板。
    /// 圆角规范：8 / 6 / 4 / 2 整数 DIP 同心（外框 8px 对齐 DWM DWMWCP_ROUND=2）。
    /// 核心改进：真实硬件状态一致性、监控/设置等高零跳变、3 Tab 零重复监控、统一色彩语义、
    /// 完整 Tooltip / Hover / 键盘焦点、原生 Acrylic 通透感。
    /// </summary>
    internal sealed class FluentFlyoutWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3;

        private const int VIEW_MAIN = 0;
        private const int VIEW_MONITOR = 1;
        private const int VIEW_SETTINGS = 2;

        private readonly TrayHost _host;
        private readonly DispatcherTimer _liveTimer;
        private readonly DispatcherTimer _sliderSaveTimer;
        private readonly DispatcherTimer _noticeTimer;

        private bool _forceClosing;
        private bool _suppressUi;
        private DateTime _ignoreDeactivateUntil = DateTime.MinValue;
        private double _anchorTopDip = 12;
        private double _anchorBottomDip;
        private double _anchorRightDip;
        private bool _hasAnchor;
        private bool _isDarkTheme = true;

        private int _currentView = VIEW_MAIN;
        private int _activeMonTab = 0; // 0=处理器与散热, 1=供电与电池, 2=存储与网络
        private int _lastMonTab = -1;
        private int _lastKbdIndex = -1;

        public DateTime LastDeactivateUtc { get; private set; }

        private int _customLower = 60;
        private int _customUpper = 80;
        private byte _savedCustomLower = 60;
        private byte _savedCustomUpper = 80;

        private Border _rootBorder;
        private Grid _viewHost;
        private FrameworkElement _mainView;
        private FrameworkElement _monitorView;
        private FrameworkElement _settingsView;

        // 独立浮动提示条（脱离文档流，零布局抖动，跨 3 视图通用）
        private Border _alertBar;
        private TextBlock _icoAlertToast;
        private TextBlock _txtAlertBar;
        private TranslateTransform _alertBarTx;
        private bool _alertShown;

        // --- View 1: 主面板 ---
        private Border _turboAura;
        private Button _btnCpuCard;
        private Ellipse _dotModeStatus;
        private Ellipse _dotModeRing;
        private ScaleTransform _dotRingScale;
        private Border _turboSweepTrack;
        private Border _turboSweepBar;
        private TranslateTransform _turboSweepTx;
        private bool _turboAnimActive;
        private int _lastRenderedPerfIdx = -1;
        private Canvas _cpuSparkCanvas;
        private TextBlock _txtCpuLoad, _txtCpuFreq, _txtCpuTemp, _txtCpuWatts;

        private TextBlock _txtBatPct;
        private Border _flowBadgeBorder;
        private TextBlock _txtFlowBadge;
        private TextBlock _txtBatRightMeta;
        private Canvas _batRailCanvas;
        private Border _railTrack, _railBand, _railFill;
        private Rectangle _railTickLow, _railTickUp;
        private bool _railPulseActive;
        private TextBlock _txtChargeRangeCaption;
        private TextBlock _txtBatHealthShort;

        private Button _chipEco, _chipBal, _chipTurbo;
        private TextBlock _lblChipEco, _subChipEco, _lblChipBal, _subChipBal, _lblChipTurbo, _subChipTurbo;

        private Border _badgeCustomActive;
        private TextBlock _txtCustomBadge;
        private Button _chipAdaptive, _chipFull, _chipProtect;
        private TextBlock _lblChipAdaptive, _subChipAdaptive, _lblChipFull, _subChipFull, _lblChipProtect, _subChipProtect;

        private Button _tileMic, _tileAwake, _tileHz, _tileAudio;
        private TextBlock _icoMic, _subMic;
        private TextBlock _icoAwake, _subAwake;
        private TextBlock _icoHz, _lblHz, _subHz;
        private TextBlock _icoAudio, _subAudio;
        private Border _pipA1, _pipA2, _pipA3, _pipA4;

        private Button _btnFooterTicker;
        private TextBlock _txtFooterSpec;

        // --- View 2: 监控（5 个单一主题 Tab，固定等高，零 XX与XX） ---
        private Grid _monTabTrack;
        private TranslateTransform _monTabSliderTx;
        private Button _monBtnPerf, _monBtnTherm, _monBtnPwr, _monBtnDisk, _monBtnNet;
        private TextBlock _lblMonPerf, _lblMonTherm, _lblMonPwr, _lblMonDisk, _lblMonNet;
        private StackPanel _monPanelPerf, _monPanelTherm, _monPanelPwr, _monPanelDisk, _monPanelNet;

        private Canvas _graphCanvas;
        private TextBlock _txtGraphScale, _txtGraphNow;
        private Ellipse _graphDotPrimary;

        // Tab 0: 性能
        private TextBlock _cFreq, _cWatts, _cStapm;
        private TextBlock _cGpu3d, _cGpuDed, _cGpuShr;
        private TextBlock _mRamUsed, _mRamTotal, _mRamPct;

        // Tab 1: 散热
        private TextBlock _cFanL, _cFanR;
        private TextBlock _cTempCpu, _cTempBoard, _cTempSoc, _cTempMem, _cTempChg, _cTempPalm;

        // Tab 2: 供电
        private TextBlock _pPort, _pSpec, _pProtoW, _pInputW;
        private TextBlock _pFlow, _pBatV, _pBatA, _pBatTemp, _pBatCycles, _pBatCap;

        // Tab 3: 存储
        private TextBlock _iDiskFree, _iDiskR, _iDiskW;

        // Tab 4: 网络
        private TextBlock _iNetKind, _iNetLink, _iNetDown, _iNetUp;

        // --- View 3: 设置（与监控等高） ---
        private Grid _kbdTrackGrid;
        private TranslateTransform _kbdSliderTx;
        private Button _btnKbd0, _btnKbd1, _btnKbd2;
        private TextBlock _lblKbd0, _lblKbd1, _lblKbd2;
        private CheckBox _chkFnLock, _chkAutoStart, _chkMeetingAuto;
        private Button _btnKbdTimeout, _btnApplyCustom;
        private Slider _meetTargetSlider;
        private TextBlock _txtMeetTargetPct, _txtCustomLower, _txtCustomUpper, _txtScheduleRule, _txtVersion;

        public FluentFlyoutWindow(TrayHost host)
        {
            _host = host;
            LastDeactivateUtc = DateTime.MinValue;

            Title = "MagicHub";
            Width = 376;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            WindowChrome chrome = new WindowChrome
            {
                CaptionHeight = 0,
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(-1),
                ResizeBorderThickness = new Thickness(0)
            };
            WindowChrome.SetWindowChrome(this, chrome);

            ApplyThemeResources(SettingsStore.IsTaskbarDark());
            BuildXamlContent();
            LoadInitialControlValues();

            SourceInitialized += OnSourceInitialized;
            SizeChanged += OnWindowSizeChanged;
            Deactivated += OnWindowDeactivated;
            KeyDown += OnWindowKeyDown;
            Closing += OnWindowClosing;

            _host.StateUpdated += OnHostStateUpdated;

            _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _liveTimer.Tick += delegate { if (IsVisible) _host.RefreshTelemetryOnlyAsync(); };

            _sliderSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
            _sliderSaveTimer.Tick += delegate
            {
                _sliderSaveTimer.Stop();
                int v = ((int)Math.Round(_meetTargetSlider.Value / 5.0)) * 5;
                SettingsStore.SetMeetingBrightness(v);
            };

            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _noticeTimer.Tick += delegate
            {
                if (!string.IsNullOrEmpty(_host.LastNotice) && DateTime.UtcNow >= _host.LastNoticeExpireUtc)
                    _host.DismissNotice();
            };
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_currentView != VIEW_MAIN) SwitchView(VIEW_MAIN);
                else HideFlyout();
            }
            else if (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt && _currentView != VIEW_MAIN)
            {
                SwitchView(VIEW_MAIN);
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && _currentView != VIEW_MAIN)
            {
                SwitchView(_currentView == VIEW_MONITOR ? VIEW_SETTINGS : VIEW_MONITOR);
                e.Handled = true;
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            HwndSource src = HwndSource.FromHwnd(hwnd);
            if (src != null && src.CompositionTarget != null)
                src.CompositionTarget.BackgroundColor = Colors.Transparent;
            ApplyDwmBackdrop(hwnd);
        }

        private void ApplyDwmBackdrop(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                int dark = _isDarkTheme ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
                int backdrop = DWMSBT_TRANSIENTWINDOW;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            }
            catch { }
        }

        public void ApplySystemTheme()
        {
            ApplyThemeResources(SettingsStore.IsTaskbarDark());
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            ApplyDwmBackdrop(hwnd);
            _lastMonTab = -1;
            _lastKbdIndex = -1;
            RenderFromHostSnapshot();
        }

        public void ApplyThemeResources(bool dark)
        {
            _isDarkTheme = dark;

            // 单一语义色彩规范：
            // 蓝 (Accent): 激活的交互控件/开关
            // 绿 (Eco):    仅用于充电中 / 电池健康良好
            // 红 (Turbo):  高能模式（高性能 50 W）
            // 黄 (Warn):   高温 / 性能预警
            // 红 (Crit):   麦克风静音 / 低电量(<=20%) / 错误
            Color signalBlue  = dark ? Color.FromRgb(96, 165, 250)  : Color.FromRgb(37, 99, 235);
            Color signalGreen = dark ? Color.FromRgb(52, 211, 153)  : Color.FromRgb(5, 150, 105);
            Color signalTurbo = dark ? Color.FromRgb(244, 63, 94)   : Color.FromRgb(220, 38, 38);
            Color signalAmber = dark ? Color.FromRgb(251, 146, 60)  : Color.FromRgb(217, 119, 6);
            Color signalWarn  = dark ? Color.FromRgb(250, 204, 21)  : Color.FromRgb(180, 83, 9);
            Color signalCrit  = dark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38);

            Resources["AccentColor"]     = signalBlue;
            Resources["GreenColor"]      = signalGreen;
            Resources["TurboColor"]      = signalTurbo;
            Resources["AmberColor"]      = signalAmber;
            Resources["AccentBrush"]     = new SolidColorBrush(signalBlue);
            Resources["PrimaryBtnBrush"] = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            Resources["GreenBrush"]      = new SolidColorBrush(signalGreen);
            Resources["TurboBrush"]      = new SolidColorBrush(signalTurbo);
            Resources["AmberBrush"]      = new SolidColorBrush(signalAmber);
            Resources["WarnBrush"]       = new SolidColorBrush(signalWarn);
            Resources["CriticalBrush"]   = new SolidColorBrush(signalCrit);

            LinearGradientBrush turboAura = new LinearGradientBrush(
                Color.FromArgb(dark ? (byte)54 : (byte)32, signalTurbo.R, signalTurbo.G, signalTurbo.B),
                Color.FromArgb(0, signalTurbo.R, signalTurbo.G, signalTurbo.B),
                new Point(0, 0), new Point(0, 1));
            turboAura.Freeze();
            Resources["TurboAuraBrush"] = turboAura;

            LinearGradientBrush turboSweep = new LinearGradientBrush();
            turboSweep.StartPoint = new Point(0, 0.5);
            turboSweep.EndPoint = new Point(1, 0.5);
            turboSweep.GradientStops.Add(new GradientStop(Color.FromArgb(0, signalTurbo.R, signalTurbo.G, signalTurbo.B), 0.0));
            turboSweep.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)215 : (byte)185, signalTurbo.R, signalTurbo.G, signalTurbo.B), 0.35));
            turboSweep.GradientStops.Add(new GradientStop(dark ? Color.FromArgb(245, 255, 235, 238) : Color.FromArgb(230, 255, 241, 242), 0.5));
            turboSweep.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)215 : (byte)185, signalTurbo.R, signalTurbo.G, signalTurbo.B), 0.65));
            turboSweep.GradientStops.Add(new GradientStop(Color.FromArgb(0, signalTurbo.R, signalTurbo.G, signalTurbo.B), 1.0));
            turboSweep.Freeze();
            Resources["TurboSweepBrush"] = turboSweep;

            if (dark)
            {
                Resources["SurfaceBrush"]        = new SolidColorBrush(Color.FromArgb(204, 22, 24, 29));
                Resources["SurfaceStrokeBrush"]  = MakeVerticalBorder(Color.FromArgb(36, 255, 255, 255), Color.FromArgb(18, 255, 255, 255));
                Resources["CardBgBrush"]         = new SolidColorBrush(Color.FromArgb(15, 255, 255, 255));
                Resources["CardHoverBgBrush"]    = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                Resources["CardStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
                Resources["CardHoverRimBrush"]   = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
                Resources["WellBgBrush"]         = new SolidColorBrush(Color.FromArgb(72, 0, 0, 0));
                Resources["GraphBgBrush"]        = new SolidColorBrush(Color.FromArgb(52, 0, 0, 0));
                Resources["GraphGridBrush"]      = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255));

                Resources["ChipOnNeutralBg"]     = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
                Resources["ChipOnNeutralRim"]    = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));
                Resources["ChipOnBlueBg"]        = new SolidColorBrush(Color.FromArgb(36, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipOnBlueRim"]       = new SolidColorBrush(Color.FromArgb(115, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipOnAmberBg"]       = new SolidColorBrush(Color.FromArgb(36, signalAmber.R, signalAmber.G, signalAmber.B));
                Resources["ChipOnAmberRim"]      = new SolidColorBrush(Color.FromArgb(115, signalAmber.R, signalAmber.G, signalAmber.B));
                Resources["ChipOnTurboBg"]       = new SolidColorBrush(Color.FromArgb(50, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["ChipOnTurboRim"]      = new SolidColorBrush(Color.FromArgb(185, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["TurboCardRimBrush"]   = new SolidColorBrush(Color.FromArgb(108, signalTurbo.R, signalTurbo.G, signalTurbo.B));

                Resources["ToastInfoBg"]         = new SolidColorBrush(Color.FromArgb(255, 28, 33, 44));
                Resources["ToastInfoRim"]        = new SolidColorBrush(Color.FromArgb(105, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ToastErrBg"]          = new SolidColorBrush(Color.FromArgb(255, 44, 24, 29));
                Resources["ToastErrRim"]         = new SolidColorBrush(Color.FromArgb(145, 248, 113, 113));

                Resources["TileIdleBgBrush"]     = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));
                Resources["TileIdleStrokeBrush"] = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                Resources["TileHoverBgBrush"]    = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
                Resources["TileOnBgBrush"]       = new SolidColorBrush(Color.FromArgb(28, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileOnStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(95, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]     = new SolidColorBrush(Color.FromArgb(36, 239, 68, 68));
                Resources["TileCritStrokeBrush"] = new SolidColorBrush(Color.FromArgb(115, 248, 113, 113));

                Resources["AlertInfoBg"]         = new SolidColorBrush(Color.FromArgb(28, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["AlertErrBg"]          = new SolidColorBrush(Color.FromArgb(34, 239, 68, 68));
                Resources["SegPillBgBrush"]      = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));
                Resources["SegPillRimBrush"]     = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
                Resources["DividerBrush"]        = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["TrackBgBrush"]        = new SolidColorBrush(Color.FromArgb(32, 255, 255, 255));
                Resources["EcBandBrush"]         = new SolidColorBrush(Color.FromArgb(52, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]         = new SolidColorBrush(Color.FromArgb(230, 248, 250, 252));

                Resources["FlowNeutralBg"]       = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
                Resources["FlowChgBg"]           = new SolidColorBrush(Color.FromArgb(36, 52, 211, 153));

                Resources["TextPrimaryBrush"]    = new SolidColorBrush(Color.FromRgb(245, 247, 250));
                Resources["TextSecondaryBrush"]  = new SolidColorBrush(Color.FromRgb(186, 194, 208));
                Resources["TextMutedBrush"]      = new SolidColorBrush(Color.FromRgb(132, 140, 156));
                Resources["IconOffBrush"]        = new SolidColorBrush(Color.FromRgb(162, 170, 186));
                Resources["LedOffBrush"]         = new SolidColorBrush(Color.FromArgb(44, 255, 255, 255));
                Resources["ThumbOuterBrush"]     = new SolidColorBrush(Color.FromRgb(56, 60, 68));
                Resources["ThumbBorderBrush"]    = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255));
                Resources["ToggleOffBorder"]     = new SolidColorBrush(Color.FromArgb(124, 255, 255, 255));
                Resources["ToggleOffKnob"]       = new SolidColorBrush(Color.FromRgb(200, 206, 218));
                Resources["CurveNeutralColor"]   = Color.FromRgb(196, 204, 218);
            }
            else
            {
                Resources["SurfaceBrush"]        = new SolidColorBrush(Color.FromArgb(214, 244, 246, 249));
                Resources["SurfaceStrokeBrush"]  = new SolidColorBrush(Color.FromArgb(22, 15, 23, 42));
                Resources["CardBgBrush"]         = new SolidColorBrush(Color.FromArgb(196, 255, 255, 255));
                Resources["CardHoverBgBrush"]    = new SolidColorBrush(Colors.White);
                Resources["CardStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(20, 15, 23, 42));
                Resources["CardHoverRimBrush"]   = new SolidColorBrush(Color.FromArgb(40, 15, 23, 42));
                Resources["WellBgBrush"]         = new SolidColorBrush(Color.FromArgb(14, 15, 23, 42));
                Resources["GraphBgBrush"]        = new SolidColorBrush(Color.FromArgb(210, 248, 250, 252));
                Resources["GraphGridBrush"]      = new SolidColorBrush(Color.FromArgb(14, 15, 23, 42));

                Resources["ChipOnNeutralBg"]     = new SolidColorBrush(Colors.White);
                Resources["ChipOnNeutralRim"]    = new SolidColorBrush(Color.FromArgb(28, 15, 23, 42));
                Resources["ChipOnBlueBg"]        = new SolidColorBrush(Color.FromArgb(26, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipOnBlueRim"]       = new SolidColorBrush(Color.FromArgb(92, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipOnAmberBg"]       = new SolidColorBrush(Color.FromArgb(28, signalAmber.R, signalAmber.G, signalAmber.B));
                Resources["ChipOnAmberRim"]      = new SolidColorBrush(Color.FromArgb(92, signalAmber.R, signalAmber.G, signalAmber.B));
                Resources["ChipOnTurboBg"]       = new SolidColorBrush(Color.FromArgb(30, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["ChipOnTurboRim"]      = new SolidColorBrush(Color.FromArgb(145, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["TurboCardRimBrush"]   = new SolidColorBrush(Color.FromArgb(92, signalTurbo.R, signalTurbo.G, signalTurbo.B));

                Resources["ToastInfoBg"]         = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
                Resources["ToastInfoRim"]        = new SolidColorBrush(Color.FromArgb(92, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ToastErrBg"]          = new SolidColorBrush(Color.FromArgb(255, 254, 242, 242));
                Resources["ToastErrRim"]         = new SolidColorBrush(Color.FromArgb(128, 220, 38, 38));

                Resources["TileIdleBgBrush"]     = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
                Resources["TileIdleStrokeBrush"] = new SolidColorBrush(Color.FromArgb(22, 15, 23, 42));
                Resources["TileHoverBgBrush"]    = new SolidColorBrush(Colors.White);
                Resources["TileOnBgBrush"]       = new SolidColorBrush(Color.FromArgb(22, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileOnStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(88, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]     = new SolidColorBrush(Color.FromArgb(24, 220, 38, 38));
                Resources["TileCritStrokeBrush"] = new SolidColorBrush(Color.FromArgb(95, 220, 38, 38));

                Resources["AlertInfoBg"]         = new SolidColorBrush(Color.FromArgb(20, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["AlertErrBg"]          = new SolidColorBrush(Color.FromArgb(24, 220, 38, 38));
                Resources["SegPillBgBrush"]      = new SolidColorBrush(Colors.White);
                Resources["SegPillRimBrush"]     = new SolidColorBrush(Color.FromArgb(26, 15, 23, 42));
                Resources["DividerBrush"]        = new SolidColorBrush(Color.FromArgb(16, 15, 23, 42));
                Resources["TrackBgBrush"]        = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42));
                Resources["EcBandBrush"]         = new SolidColorBrush(Color.FromArgb(40, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]         = new SolidColorBrush(Color.FromArgb(200, 15, 23, 42));

                Resources["FlowNeutralBg"]       = new SolidColorBrush(Color.FromArgb(16, 15, 23, 42));
                Resources["FlowChgBg"]           = new SolidColorBrush(Color.FromArgb(28, 5, 150, 105));

                Resources["TextPrimaryBrush"]    = new SolidColorBrush(Color.FromRgb(15, 23, 42));
                Resources["TextSecondaryBrush"]  = new SolidColorBrush(Color.FromRgb(51, 65, 85));
                Resources["TextMutedBrush"]      = new SolidColorBrush(Color.FromRgb(94, 106, 124));
                Resources["IconOffBrush"]        = new SolidColorBrush(Color.FromRgb(71, 85, 105));
                Resources["LedOffBrush"]         = new SolidColorBrush(Color.FromArgb(38, 15, 23, 42));
                Resources["ThumbOuterBrush"]     = new SolidColorBrush(Colors.White);
                Resources["ThumbBorderBrush"]    = new SolidColorBrush(Color.FromArgb(32, 15, 23, 42));
                Resources["ToggleOffBorder"]     = new SolidColorBrush(Color.FromArgb(110, 15, 23, 42));
                Resources["ToggleOffKnob"]       = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                Resources["CurveNeutralColor"]   = Color.FromRgb(71, 85, 105);
            }
        }

        private static LinearGradientBrush MakeVerticalBorder(Color top, Color bottom)
        {
            LinearGradientBrush b = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
            b.Freeze();
            return b;
        }

        private void BuildXamlContent()
        {
            const string xaml = @"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Name='RootBorder'
        Background='{DynamicResource SurfaceBrush}'
        BorderBrush='{DynamicResource SurfaceStrokeBrush}'
        BorderThickness='1' CornerRadius='8'>
  <Border.Resources>
    <FontFamily x:Key='IconFont'>Segoe Fluent Icons, Segoe MDL2 Assets</FontFamily>

    <Style x:Key='Win11FocusVisual'>
      <Setter Property='Control.Template'>
        <Setter.Value>
          <ControlTemplate>
            <Rectangle Margin='-1' RadiusX='4' RadiusY='4' Stroke='{DynamicResource AccentBrush}' StrokeThickness='1.5'/>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='GhostIconBtn' TargetType='Button'>
      <Setter Property='Width' Value='30'/>
      <Setter Property='Height' Value='30'/>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='Foreground' Value='{DynamicResource TextSecondaryBrush}'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}'>
              <ContentPresenter x:Name='cp' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource TileHoverBgBrush}'/>
                <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='cp' Property='Opacity' Value='0.6'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='InteractiveCardBtn' TargetType='Button'>
      <Setter Property='Background' Value='{DynamicResource CardBgBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource CardStrokeBrush}'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='VerticalContentAlignment' Value='Stretch'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='6' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource CardHoverBgBrush}'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource CardHoverRimBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.88'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='TextLinkBtn' TargetType='Button'>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='Padding' Value='4,2'/>
      <Setter Property='HorizontalContentAlignment' Value='Left'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
              <ContentPresenter VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource TileHoverBgBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.7'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='SlideSlotBtn' TargetType='Button'>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource CardBgBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.75'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='ChipKeyBtn' TargetType='Button'>
      <Setter Property='Height' Value='42'/>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='BorderBrush' Value='Transparent'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' RenderTransformOrigin='0.5,0.5'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource CardHoverRimBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='RenderTransform'>
                  <Setter.Value><ScaleTransform ScaleX='0.96' ScaleY='0.96'/></Setter.Value>
                </Setter>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='HotStripBtn' TargetType='Button'>
      <Setter Property='Height' Value='64'/>
      <Setter Property='Background' Value='{DynamicResource TileIdleBgBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource TileIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='4,5' RenderTransformOrigin='0.5,0.5'>
              <ContentPresenter HorizontalAlignment='Stretch' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource TileHoverBgBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='RenderTransform'>
                  <Setter.Value><ScaleTransform ScaleX='0.96' ScaleY='0.96'/></Setter.Value>
                </Setter>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='StdPillBtn' TargetType='Button'>
      <Setter Property='Height' Value='28'/>
      <Setter Property='Padding' Value='10,0'/>
      <Setter Property='Background' Value='{DynamicResource TileIdleBgBrush}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource TileIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='FontSize' Value='11.5'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource TileHoverBgBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.78'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='DangerPillBtn' TargetType='Button' BasedOn='{StaticResource StdPillBtn}'>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource TileCritBgBrush}'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='{DynamicResource TileCritStrokeBrush}'/>
                <Setter Property='Foreground' Value='{DynamicResource CriticalBrush}'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Win11Switch' TargetType='CheckBox'>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
      <Setter Property='FontSize' Value='12'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='CheckBox'>
            <Border x:Name='row' CornerRadius='4' Background='Transparent' Padding='2,3'>
              <Grid>
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width='*'/>
                  <ColumnDefinition Width='Auto'/>
                </Grid.ColumnDefinitions>
                <ContentPresenter Grid.Column='0' VerticalAlignment='Center'/>
                <Border x:Name='track' Grid.Column='1' Width='36' Height='18' CornerRadius='9'
                        Background='Transparent' BorderBrush='{DynamicResource ToggleOffBorder}' BorderThickness='1' VerticalAlignment='Center'>
                  <Ellipse x:Name='knob' Width='10' Height='10' Fill='{DynamicResource ToggleOffKnob}' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='3,0,0,0'/>
                </Border>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='row' Property='Background' Value='{DynamicResource TileHoverBgBrush}'/>
              </Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='track' Property='Background' Value='{DynamicResource AccentBrush}'/>
                <Setter TargetName='track' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
                <Setter TargetName='knob' Property='Fill' Value='White'/>
                <Setter TargetName='knob' Property='HorizontalAlignment' Value='Right'/>
                <Setter TargetName='knob' Property='Margin' Value='0,0,3,0'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Win11Slider' TargetType='Slider'>
      <Setter Property='Height' Value='24'/>
      <Setter Property='IsMoveToPointEnabled' Value='True'/>
      <Setter Property='IsSnapToTickEnabled' Value='True'/>
      <Setter Property='TickFrequency' Value='5'/>
      <Setter Property='FocusVisualStyle' Value='{StaticResource Win11FocusVisual}'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Slider'>
            <Grid VerticalAlignment='Center' Background='Transparent'>
              <Border Height='4' CornerRadius='2' Background='{DynamicResource TrackBgBrush}' VerticalAlignment='Center'/>
              <Track x:Name='PART_Track'>
                <Track.DecreaseRepeatButton>
                  <RepeatButton Command='Slider.DecreaseLarge'>
                    <RepeatButton.Template>
                      <ControlTemplate TargetType='RepeatButton'>
                        <Border Height='4' CornerRadius='2,0,0,2' Background='{DynamicResource AccentBrush}' VerticalAlignment='Center'/>
                      </ControlTemplate>
                    </RepeatButton.Template>
                  </RepeatButton>
                </Track.DecreaseRepeatButton>
                <Track.IncreaseRepeatButton>
                  <RepeatButton Command='Slider.IncreaseLarge'>
                    <RepeatButton.Template>
                      <ControlTemplate TargetType='RepeatButton'>
                        <Border Background='Transparent' Height='16'/>
                      </ControlTemplate>
                    </RepeatButton.Template>
                  </RepeatButton>
                </Track.IncreaseRepeatButton>
                <Track.Thumb>
                  <Thumb Width='16' Height='16'>
                    <Thumb.Template>
                      <ControlTemplate TargetType='Thumb'>
                        <Grid>
                          <Ellipse Width='16' Height='16' Fill='{DynamicResource ThumbOuterBrush}' Stroke='{DynamicResource ThumbBorderBrush}' StrokeThickness='1'/>
                          <Ellipse Width='8' Height='8' Fill='{DynamicResource AccentBrush}'/>
                        </Grid>
                      </ControlTemplate>
                    </Thumb.Template>
                  </Thumb>
                </Track.Thumb>
              </Track>
            </Grid>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Border.Resources>

  <Grid x:Name='ViewHost'>

    <!-- 高能模式顶部氛围微光（仅 FullBoost 显示，零布局影响） -->
    <Border x:Name='TurboAura' VerticalAlignment='Top' Height='104' CornerRadius='7,7,0,0'
            Background='{DynamicResource TurboAuraBrush}' Opacity='0' IsHitTestVisible='False' Panel.ZIndex='0'/>

    <!-- ==================== 视图 1：主面板 ==================== -->
    <StackPanel x:Name='MainView' Panel.ZIndex='1'>

      <!-- 1. 处理器四要素同框（4 列等宽左对齐）+ 单线负载走势 -->
      <Button x:Name='BtnCpuCard' Style='{StaticResource InteractiveCardBtn}' Margin='14,14,14,10' Padding='12,10' ToolTip='查看处理器详情'>
        <StackPanel>
          <!-- 高能模式顶部扫描光束（仅 FullBoost 显示） -->
          <Border x:Name='TurboSweepTrack' Height='2' CornerRadius='1' Margin='-2,-6,-2,5' ClipToBounds='True' Visibility='Collapsed' IsHitTestVisible='False'>
            <Border x:Name='TurboSweepBar' Width='108' Height='2' CornerRadius='1' HorizontalAlignment='Left' Background='{DynamicResource TurboSweepBrush}'>
              <Border.RenderTransform>
                <TranslateTransform x:Name='TurboSweepTx' X='-110'/>
              </Border.RenderTransform>
            </Border>
          </Border>
          <Grid Margin='0,0,0,8'>
            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
              <Grid Width='10' Height='10' Margin='0,0,6,0' VerticalAlignment='Center'>
                <Ellipse x:Name='DotModeRing' Width='6' Height='6' Stroke='{DynamicResource TurboBrush}' StrokeThickness='1.3' Opacity='0' RenderTransformOrigin='0.5,0.5' IsHitTestVisible='False'>
                  <Ellipse.RenderTransform>
                    <ScaleTransform x:Name='DotRingScale' ScaleX='1' ScaleY='1'/>
                  </Ellipse.RenderTransform>
                </Ellipse>
                <Ellipse x:Name='DotModeStatus' Width='6' Height='6' Fill='{DynamicResource AccentBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
              </Grid>
              <TextBlock Text='处理器' FontSize='11.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            </StackPanel>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Center'>
              <TextBlock Text='详情' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='0,0,4,0'/>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE76C;' FontSize='8' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
            </StackPanel>
          </Grid>

          <UniformGrid Columns='4' Margin='0,0,0,8'>
            <StackPanel>
              <TextBlock Text='负载' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='TxtCpuLoad' Text='--%' FontSize='14' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,2,0,0'/>
            </StackPanel>
            <StackPanel>
              <TextBlock Text='频率' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='TxtCpuFreq' Text='--' FontSize='14' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,2,0,0'/>
            </StackPanel>
            <StackPanel>
              <TextBlock Text='温度' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='TxtCpuTemp' Text='--' FontSize='14' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,2,0,0'/>
            </StackPanel>
            <StackPanel>
              <TextBlock Text='功耗' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='TxtCpuWatts' Text='--' FontSize='14' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,2,0,0'/>
            </StackPanel>
          </UniformGrid>

          <Border CornerRadius='4' Background='{DynamicResource GraphBgBrush}'>
            <Canvas x:Name='CpuSparkCanvas' Height='34' ClipToBounds='True'/>
          </Border>
        </StackPanel>
      </Button>

      <!-- 2. 电池与供电协议（真实硬件充电范围轨永远可见，不被填充条遮挡） -->
      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10,12,9'>
        <StackPanel>
          <Grid>
            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
              <TextBlock x:Name='TxtBatPct' Text='--%' FontSize='22' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='0,-2,0,0'/>
              <Border x:Name='FlowBadgeBorder' CornerRadius='4' Background='{DynamicResource FlowNeutralBg}' Padding='6,2' Margin='8,0,0,0' VerticalAlignment='Center'>
                <TextBlock x:Name='TxtFlowBadge' Text='直供' FontSize='10.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}'/>
              </Border>
            </StackPanel>
            <TextBlock x:Name='TxtBatRightMeta' Text='' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
          </Grid>

          <Canvas x:Name='BatRailCanvas' Height='12' Margin='0,8,0,6' ClipToBounds='True'/>

          <Grid>
            <TextBlock x:Name='TxtChargeRangeCaption' Text='充电范围 --' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Left' TextTrimming='CharacterEllipsis'/>
            <TextBlock x:Name='TxtBatHealthShort' Text='' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
          </Grid>
        </StackPanel>
      </Border>

      <!-- 3. 并排硬件选择键：性能模式 | 充电模式（含自定义状态徽标） -->
      <Grid Margin='14,0,14,10'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='1.06*'/>
          <ColumnDefinition Width='8'/>
          <ColumnDefinition Width='1*'/>
        </Grid.ColumnDefinitions>

        <StackPanel Grid.Column='0'>
          <TextBlock Text='性能模式' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' Margin='2,0,0,4'/>
          <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
            <UniformGrid Columns='3'>
              <Button x:Name='ChipEco' Style='{StaticResource ChipKeyBtn}' ToolTip='限制频率至 2.4 GHz 并关闭睿频，安静省电'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipEco' Text='省电' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipEco' Text='静音' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipBal' Style='{StaticResource ChipKeyBtn}' ToolTip='日常均衡释放（插电长时 35 W，短时睿频可更高）'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipBal' Text='平衡' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipBal' Text='35 W' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipTurbo' Style='{StaticResource ChipKeyBtn}' ToolTip='释放最高性能（插电长时 50 W，风扇噪音更高）'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipTurbo' Text='高性能' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipTurbo' Text='50 W' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
            </UniformGrid>
          </Border>
        </StackPanel>

        <StackPanel Grid.Column='2'>
          <Grid Margin='2,0,0,4'>
            <TextBlock Text='充电模式' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
            <Border x:Name='BadgeCustomActive' CornerRadius='4' Background='{DynamicResource ChipOnBlueBg}' BorderBrush='{DynamicResource ChipOnBlueRim}' BorderThickness='1' Padding='5,0' HorizontalAlignment='Right' Visibility='Collapsed'>
              <TextBlock x:Name='TxtCustomBadge' Text='自定义' FontSize='9.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </Border>
          </Grid>
          <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
            <UniformGrid Columns='3'>
              <Button x:Name='ChipAdaptive' Style='{StaticResource ChipKeyBtn}' ToolTip='工作日 07:30–18:00 保持 78%–85%，其余时间自动切换 40%–70% 或 60%–80%'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipAdaptive' Text='自适应' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipAdaptive' Text='85%' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipFull' Style='{StaticResource ChipKeyBtn}' ToolTip='临时充满至 100%，6 小时后自动恢复自适应；再次点击可重新计时'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipFull' Text='充满' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipFull' Text='100%' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipProtect' Style='{StaticResource ChipKeyBtn}' ToolTip='固定限制充电范围为 40%–70%，适合长期插电办公'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipProtect' Text='长寿' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipProtect' Text='70%' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
            </UniformGrid>
          </Border>
        </StackPanel>
      </Grid>

      <!-- 4. 底部 4 列高频快捷操作（统一基线，去掉未激活灰点） -->
      <UniformGrid Columns='4' Margin='11,0,11,10'>
        <Button x:Name='TileMic' Style='{StaticResource HotStripBtn}' Margin='3,0' ToolTip='一键静音或恢复全部麦克风（同步 F7 指示灯）'>
          <Grid>
            <Grid.RowDefinitions>
              <RowDefinition Height='18'/>
              <RowDefinition Height='Auto'/>
              <RowDefinition Height='Auto'/>
            </Grid.RowDefinitions>
            <TextBlock x:Name='IcoMic' Grid.Row='0' FontFamily='{StaticResource IconFont}' Text='&#xE720;' FontSize='14' Foreground='{DynamicResource IconOffBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            <TextBlock Grid.Row='1' Text='麦克风' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center' Margin='0,2,0,0'/>
            <TextBlock x:Name='SubMic' Grid.Row='2' Text='开启' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
          </Grid>
        </Button>

        <Button x:Name='TileAwake' Style='{StaticResource HotStripBtn}' Margin='3,0' ToolTip='防止屏幕自动熄灭和系统进入睡眠'>
          <Grid>
            <Grid.RowDefinitions>
              <RowDefinition Height='18'/>
              <RowDefinition Height='Auto'/>
              <RowDefinition Height='Auto'/>
            </Grid.RowDefinitions>
            <TextBlock x:Name='IcoAwake' Grid.Row='0' FontFamily='{StaticResource IconFont}' Text='&#xEC32;' FontSize='14' Foreground='{DynamicResource IconOffBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            <TextBlock Grid.Row='1' Text='保持亮屏' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center' Margin='0,2,0,0'/>
            <TextBlock x:Name='SubAwake' Grid.Row='2' Text='关闭' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
          </Grid>
        </Button>

        <Button x:Name='TileHz' Style='{StaticResource HotStripBtn}' Margin='3,0' ToolTip='仅切换笔记本内屏刷新率，不修改外接显示器'>
          <Grid>
            <Grid.RowDefinitions>
              <RowDefinition Height='18'/>
              <RowDefinition Height='Auto'/>
              <RowDefinition Height='Auto'/>
            </Grid.RowDefinitions>
            <TextBlock x:Name='IcoHz' Grid.Row='0' FontFamily='{StaticResource IconFont}' Text='&#xE7F4;' FontSize='14' Foreground='{DynamicResource IconOffBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            <TextBlock x:Name='LblHz' Grid.Row='1' Text='内屏' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center' Margin='0,2,0,0'/>
            <TextBlock x:Name='SubHz' Grid.Row='2' Text='144 Hz' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Center'/>
          </Grid>
        </Button>

        <Button x:Name='TileAudio' Style='{StaticResource HotStripBtn}' Margin='3,0' ToolTip='循环切换音效：智能音效 / 人声增强 / 音乐音效 / 原始音频'>
          <Grid>
            <Grid.RowDefinitions>
              <RowDefinition Height='18'/>
              <RowDefinition Height='Auto'/>
              <RowDefinition Height='Auto'/>
            </Grid.RowDefinitions>
            <TextBlock x:Name='IcoAudio' Grid.Row='0' FontFamily='{StaticResource IconFont}' Text='&#xE7F6;' FontSize='14' Foreground='{DynamicResource AccentBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            <TextBlock x:Name='SubAudio' Grid.Row='1' Text='智能音效' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center' Margin='0,2,0,0'/>
            <StackPanel Grid.Row='2' Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center' Height='14'>
              <Border x:Name='PipA1' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource AccentBrush}' Margin='1,0'/>
              <Border x:Name='PipA2' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='1,0'/>
              <Border x:Name='PipA3' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='1,0'/>
              <Border x:Name='PipA4' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='1,0'/>
            </StackPanel>
          </Grid>
        </Button>
      </UniformGrid>

      <!-- 5. 极简底栏 -->
      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='14,0'/>
      <Grid Margin='10,5,10,6'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnFooterTicker' Grid.Column='0' Style='{StaticResource TextLinkBtn}' VerticalAlignment='Center' ToolTip='查看完整硬件监控'>
          <TextBlock x:Name='TxtFooterSpec' Text='内存 --% · C 盘可用 -- GB' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' TextTrimming='CharacterEllipsis'/>
        </Button>
        <StackPanel Grid.Column='1' Orientation='Horizontal' VerticalAlignment='Center'>
          <Button x:Name='BtnOpenMonitor' Style='{StaticResource GhostIconBtn}' ToolTip='更多：监控'>
            <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE9D2;' FontSize='13'/>
          </Button>
          <Button x:Name='BtnRefresh' Style='{StaticResource GhostIconBtn}' ToolTip='刷新' Margin='2,0,0,0'>
            <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72C;' FontSize='12'/>
          </Button>
          <Button x:Name='BtnOpenSettings' Style='{StaticResource GhostIconBtn}' ToolTip='更多：设置' Margin='2,0,0,0'>
            <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE713;' FontSize='13'/>
          </Button>
        </StackPanel>
      </Grid>
    </StackPanel>

    <!-- ==================== 视图 2：更多 → 监控（固定等高 544，零滚动条，3 Tab 零重复） ==================== -->
    <Grid x:Name='MonitorView' Height='544' Visibility='Collapsed'>
      <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='*'/>
      </Grid.RowDefinitions>

      <Grid Grid.Row='0' Margin='10,10,10,10'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto'/>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnMonBack' Grid.Column='0' Style='{StaticResource GhostIconBtn}' ToolTip='返回（Esc / Alt+←）'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72B;' FontSize='12'/>
        </Button>
        <Border Grid.Column='1' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2' Width='148' HorizontalAlignment='Center' VerticalAlignment='Center'>
          <UniformGrid Columns='2' Height='24'>
            <Border CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
              <TextBlock Text='监控' FontSize='11.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <Button x:Name='BtnMonToSet' Style='{StaticResource SlideSlotBtn}' ToolTip='切换到设置（Ctrl+Tab）'>
              <TextBlock Text='设置' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
          </UniformGrid>
        </Border>
        <Button x:Name='BtnMonRefresh' Grid.Column='2' Style='{StaticResource GhostIconBtn}' ToolTip='刷新'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72C;' FontSize='12'/>
        </Button>
      </Grid>

      <!-- 5 单主题分类 Tabs（性能 / 散热 / 供电 / 存储 / 网络） -->
      <Border Grid.Row='1' Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
        <Grid x:Name='MonTabTrack' Height='28'>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
          </Grid.ColumnDefinitions>
          <Border Grid.Column='0' CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
            <Border.RenderTransform>
              <TranslateTransform x:Name='MonTabSliderTx' X='0'/>
            </Border.RenderTransform>
          </Border>
          <Button x:Name='MonBtnPerf' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblMonPerf' Text='性能' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='MonBtnTherm' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblMonTherm' Text='散热' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='MonBtnPwr' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblMonPwr' Text='供电' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='MonBtnDisk' Grid.Column='3' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblMonDisk' Text='存储' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='MonBtnNet' Grid.Column='4' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblMonNet' Text='网络' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
        </Grid>
      </Border>

      <ScrollViewer Grid.Row='2' VerticalScrollBarVisibility='Hidden' HorizontalScrollBarVisibility='Disabled' Padding='14,0,14,12'>
        <StackPanel>
          <!-- 单线 60 秒趋势图（全部标明纵轴量程） -->
          <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource GraphBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1'>
            <Grid Height='84'>
              <Canvas x:Name='GraphCanvas' ClipToBounds='True'/>
              <StackPanel Orientation='Horizontal' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='8,5,0,0' IsHitTestVisible='False'>
                <Ellipse x:Name='GraphDotPrimary' Width='5' Height='5' Fill='{DynamicResource AccentBrush}' VerticalAlignment='Center' Margin='0,0,5,0'/>
                <TextBlock x:Name='TxtGraphScale' Text='处理器负载 (0–100%)' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
              </StackPanel>
              <TextBlock x:Name='TxtGraphNow' Text='--' FontSize='10.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,5,8,0' IsHitTestVisible='False'/>
            </Grid>
          </Border>

          <!-- Tab 0: 性能 -->
          <StackPanel x:Name='MonPanelPerf'>
            <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='处理器' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='3'>
                  <StackPanel Margin='0,0,4,0'>
                    <TextBlock Text='频率' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CFreq' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,0'>
                    <TextBlock Text='封装功耗' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CWatts' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,0'>
                    <TextBlock Text='长时功耗上限' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CStapm' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>

            <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='核显' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='3'>
                  <StackPanel Margin='0,0,4,0'>
                    <TextBlock Text='3D 占用' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CGpu3d' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,0'>
                    <TextBlock Text='专用显存' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CGpuDed' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,0'>
                    <TextBlock Text='共享内存' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CGpuShr' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>

            <Border CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='内存' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='3'>
                  <StackPanel Margin='0,0,4,0'>
                    <TextBlock Text='已用' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='MRamUsed' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,0'>
                    <TextBlock Text='总量' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='MRamTotal' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,0'>
                    <TextBlock Text='占用率' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='MRamPct' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>
          </StackPanel>

          <!-- Tab 1: 散热 -->
          <StackPanel x:Name='MonPanelTherm' Visibility='Collapsed'>
            <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='风扇' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='2'>
                  <StackPanel Margin='0,0,4,0'>
                    <TextBlock Text='左风扇' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CFanL' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,0'>
                    <TextBlock Text='右风扇' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CFanR' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>

            <Border CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='温度' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='3'>
                  <StackPanel Margin='0,0,4,8'>
                    <TextBlock Text='处理器' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CTempCpu' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,8'>
                    <TextBlock Text='主板' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CTempBoard' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,8'>
                    <TextBlock Text='供电模块' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CTempSoc' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='0,0,4,0'>
                    <TextBlock Text='内存' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CTempMem' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,0'>
                    <TextBlock Text='充电芯片' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CTempChg' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,0'>
                    <TextBlock Text='掌托' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='CTempPalm' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>
          </StackPanel>

          <!-- Tab 2: 供电 -->
          <StackPanel x:Name='MonPanelPwr' Visibility='Collapsed'>
            <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='USB-C 协议' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='2'>
                  <StackPanel Margin='0,0,6,8'>
                    <TextBlock Text='接口' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PPort' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='6,0,0,8'>
                    <TextBlock Text='协商规格' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PSpec' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='0,0,6,0'>
                    <TextBlock Text='协议上限' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PProtoW' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='6,0,0,0'>
                    <TextBlock Text='芯片读数' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PInputW' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>

            <Border CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='电池' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='3'>
                  <StackPanel Margin='0,0,4,8'>
                    <TextBlock Text='状态' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PFlow' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,8'>
                    <TextBlock Text='电压' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PBatV' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,8'>
                    <TextBlock Text='电流' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PBatA' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='0,0,4,0'>
                    <TextBlock Text='温度' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PBatTemp' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,0'>
                    <TextBlock Text='循环次数' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PBatCycles' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,0'>
                    <TextBlock Text='容量' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='PBatCap' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>
          </StackPanel>

          <!-- Tab 3: 存储 -->
          <StackPanel x:Name='MonPanelDisk' Visibility='Collapsed'>
            <Border CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='系统盘' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='3'>
                  <StackPanel Margin='0,0,4,0'>
                    <TextBlock Text='C 盘可用' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='IDiskFree' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='2,0,2,0'>
                    <TextBlock Text='读取' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='IDiskR' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='4,0,0,0'>
                    <TextBlock Text='写入' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='IDiskW' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>
          </StackPanel>

          <!-- Tab 4: 网络 -->
          <StackPanel x:Name='MonPanelNet' Visibility='Collapsed'>
            <Border CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
              <StackPanel>
                <TextBlock Text='网卡' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,8'/>
                <UniformGrid Columns='2'>
                  <StackPanel Margin='0,0,6,8'>
                    <TextBlock Text='连接类型' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='INetKind' Text='--' FontSize='12.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='6,0,0,8'>
                    <TextBlock Text='链路速率' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='INetLink' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='0,0,6,0'>
                    <TextBlock Text='下行速度' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='INetDown' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                  <StackPanel Margin='6,0,0,0'>
                    <TextBlock Text='上行速度' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
                    <TextBlock x:Name='INetUp' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  </StackPanel>
                </UniformGrid>
              </StackPanel>
            </Border>
          </StackPanel>
        </StackPanel>
      </ScrollViewer>
    </Grid>

    <!-- ==================== 视图 3：更多 → 设置（与监控严格等高 544，零滚动条） ==================== -->
    <Grid x:Name='SettingsView' Height='544' Visibility='Collapsed'>
      <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='*'/>
        <RowDefinition Height='Auto'/>
      </Grid.RowDefinitions>

      <Grid Grid.Row='0' Margin='10,10,10,10'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto'/>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnBack' Grid.Column='0' Style='{StaticResource GhostIconBtn}' ToolTip='返回（Esc / Alt+←）'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72B;' FontSize='12'/>
        </Button>
        <Border Grid.Column='1' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2' Width='148' HorizontalAlignment='Center' VerticalAlignment='Center'>
          <UniformGrid Columns='2' Height='24'>
            <Button x:Name='BtnSetToMon' Style='{StaticResource SlideSlotBtn}' ToolTip='切换到监控（Ctrl+Tab）'>
              <TextBlock Text='监控' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
            <Border CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
              <TextBlock Text='设置' FontSize='11.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
          </UniformGrid>
        </Border>
        <Button x:Name='BtnSetRefresh' Grid.Column='2' Style='{StaticResource GhostIconBtn}' ToolTip='刷新'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72C;' FontSize='12'/>
        </Button>
      </Grid>

      <ScrollViewer Grid.Row='1' VerticalScrollBarVisibility='Hidden' HorizontalScrollBarVisibility='Disabled' Padding='14,0,14,8'>
        <StackPanel>
          <!-- 键盘 -->
          <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
            <StackPanel>
              <Grid Margin='0,0,0,8'>
                <TextBlock Text='键盘背光' FontSize='12' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
                <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2' Width='132' HorizontalAlignment='Right'>
                  <Grid x:Name='KbdTrackGrid' Height='24'>
                    <Grid.ColumnDefinitions>
                      <ColumnDefinition Width='*'/>
                      <ColumnDefinition Width='*'/>
                      <ColumnDefinition Width='*'/>
                    </Grid.ColumnDefinitions>
                    <Border Grid.Column='0' CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
                      <Border.RenderTransform>
                        <TranslateTransform x:Name='KbdSliderTx' X='0'/>
                      </Border.RenderTransform>
                    </Border>
                    <Button x:Name='BtnKbd0' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
                      <TextBlock x:Name='LblKbd0' Text='关' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
                    </Button>
                    <Button x:Name='BtnKbd1' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
                      <TextBlock x:Name='LblKbd1' Text='低' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
                    </Button>
                    <Button x:Name='BtnKbd2' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
                      <TextBlock x:Name='LblKbd2' Text='高' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
                    </Button>
                  </Grid>
                </Border>
              </Grid>
              <Grid Margin='0,0,0,6'>
                <TextBlock Text='背光自动熄灭' FontSize='12' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
                <Button x:Name='BtnKbdTimeout' Style='{StaticResource StdPillBtn}' Content='15 秒' MinWidth='72' HorizontalAlignment='Right'/>
              </Grid>
              <CheckBox x:Name='ChkFnLock' Style='{StaticResource Win11Switch}' Content='Fn 键锁：F1–F12 优先'/>
            </StackPanel>
          </Border>

          <!-- 自动化 -->
          <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
            <StackPanel>
              <CheckBox x:Name='ChkAutoStart' Style='{StaticResource Win11Switch}' Content='开机自动启动' Margin='0,0,0,4'/>
              <CheckBox x:Name='ChkMeetingAuto' Style='{StaticResource Win11Switch}' Content='拔电自动省电' Margin='0,0,0,6'/>
              <Grid>
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width='Auto'/>
                  <ColumnDefinition Width='*'/>
                  <ColumnDefinition Width='38'/>
                </Grid.ColumnDefinitions>
                <TextBlock Grid.Column='0' Text='拔电目标亮度' FontSize='11.5' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='0,0,10,0'/>
                <Slider x:Name='MeetTargetSlider' Grid.Column='1' Style='{StaticResource Win11Slider}' Minimum='25' Maximum='75' Value='50'/>
                <TextBlock x:Name='TxtMeetTargetPct' Grid.Column='2' Text='50%' FontSize='11.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' HorizontalAlignment='Right'/>
              </Grid>
            </StackPanel>
          </Border>

          <!-- 自定义充电范围 -->
          <Border Margin='0,0,0,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
            <StackPanel>
              <Grid Margin='0,0,0,8'>
                <TextBlock Text='自定义充电范围' FontSize='12' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
                <Button x:Name='BtnApplyCustom' Style='{StaticResource StdPillBtn}' Content='应用' MinWidth='56' HorizontalAlignment='Right'/>
              </Grid>
              <UniformGrid Columns='2'>
                <StackPanel Orientation='Horizontal' HorizontalAlignment='Left'>
                  <TextBlock Text='开始' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
                  <Button x:Name='BtnLowMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='9,0' ToolTip='减少 5%'/>
                  <TextBlock x:Name='TxtCustomLower' Text='60%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='36' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  <Button x:Name='BtnLowPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='9,0' ToolTip='增加 5%'/>
                </StackPanel>
                <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
                  <TextBlock Text='停止' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
                  <Button x:Name='BtnUpMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='9,0' ToolTip='减少 5%'/>
                  <TextBlock x:Name='TxtCustomUpper' Text='80%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='38' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
                  <Button x:Name='BtnUpPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='9,0' ToolTip='增加 5%'/>
                </StackPanel>
              </UniformGrid>
              <TextBlock x:Name='TxtScheduleRule' Text='自适应：工作日 07:30–18:00 为 78%–85%，其余时间 40%–70%' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,8,0,0'/>
            </StackPanel>
          </Border>

          <!-- 音效应用入口（独立成卡，不和键盘背光混放） -->
          <Border CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,8'>
            <Grid>
              <TextBlock Text='Nahimic 音效控制面板' FontSize='12' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
              <Button x:Name='BtnNahimic' Style='{StaticResource StdPillBtn}' Content='打开' MinWidth='56' HorizontalAlignment='Right'/>
            </Grid>
          </Border>
        </StackPanel>
      </ScrollViewer>

      <Grid Grid.Row='2'>
        <Grid.RowDefinitions>
          <RowDefinition Height='Auto'/>
          <RowDefinition Height='Auto'/>
        </Grid.RowDefinitions>
        <Border Grid.Row='0' Height='1' Background='{DynamicResource DividerBrush}' Margin='14,0'/>
        <Grid Grid.Row='1' Margin='14,6,14,8'>
          <TextBlock x:Name='TxtVersion' Text='MagicHub' FontSize='11' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
          <Button x:Name='BtnExit' Style='{StaticResource DangerPillBtn}' Content='退出' Padding='12,0' HorizontalAlignment='Right'/>
        </Grid>
      </Grid>
    </Grid>

    <!-- 全局浮动通知 Toast（脱离文档流，绝不撑开窗口或挤动控件） -->
    <Border x:Name='AlertBar' VerticalAlignment='Bottom' HorizontalAlignment='Stretch'
            Margin='14,0,14,48' CornerRadius='6'
            Background='{DynamicResource ToastInfoBg}' BorderBrush='{DynamicResource ToastInfoRim}' BorderThickness='1'
            Padding='10,7' Panel.ZIndex='30' Visibility='Collapsed'>
      <Border.RenderTransform>
        <TranslateTransform x:Name='AlertBarTx' Y='0'/>
      </Border.RenderTransform>
      <Border.Effect>
        <DropShadowEffect BlurRadius='16' ShadowDepth='4' Direction='270' Color='#000000' Opacity='0.34'/>
      </Border.Effect>
      <Grid>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto'/>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <TextBlock x:Name='IcoAlertToast' Grid.Column='0' FontFamily='{StaticResource IconFont}' Text='&#xE946;' FontSize='12.5'
                   Foreground='{DynamicResource AccentBrush}' VerticalAlignment='Center' Margin='0,0,8,0'/>
        <TextBlock x:Name='TxtAlertBar' Grid.Column='1' Text='' FontSize='11' Foreground='{DynamicResource TextPrimaryBrush}'
                   TextWrapping='Wrap' LineHeight='15' VerticalAlignment='Center'/>
        <Button x:Name='BtnDismissAlert' Grid.Column='2' Style='{StaticResource GhostIconBtn}' Width='22' Height='22' Margin='6,0,0,0' ToolTip='关闭提示'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE711;' FontSize='8.5'/>
        </Button>
      </Grid>
    </Border>
  </Grid>
</Border>";

            _rootBorder = (Border)XamlReader.Parse(xaml);
            Content = _rootBorder;

            _viewHost     = (Grid)_rootBorder.FindName("ViewHost");
            _mainView     = (FrameworkElement)_rootBorder.FindName("MainView");
            _monitorView  = (FrameworkElement)_rootBorder.FindName("MonitorView");
            _settingsView = (FrameworkElement)_rootBorder.FindName("SettingsView");

            _alertBar      = (Border)_rootBorder.FindName("AlertBar");
            _icoAlertToast = (TextBlock)_rootBorder.FindName("IcoAlertToast");
            _txtAlertBar   = (TextBlock)_rootBorder.FindName("TxtAlertBar");
            _alertBarTx    = (TranslateTransform)_rootBorder.FindName("AlertBarTx");

            _turboAura       = (Border)_rootBorder.FindName("TurboAura");
            _btnCpuCard      = (Button)_rootBorder.FindName("BtnCpuCard");
            _dotModeStatus   = (Ellipse)_rootBorder.FindName("DotModeStatus");
            _dotModeRing     = (Ellipse)_rootBorder.FindName("DotModeRing");
            _dotRingScale    = (ScaleTransform)_rootBorder.FindName("DotRingScale");
            _turboSweepTrack = (Border)_rootBorder.FindName("TurboSweepTrack");
            _turboSweepBar   = (Border)_rootBorder.FindName("TurboSweepBar");
            _turboSweepTx    = (TranslateTransform)_rootBorder.FindName("TurboSweepTx");
            _cpuSparkCanvas  = (Canvas)_rootBorder.FindName("CpuSparkCanvas");
            _txtCpuLoad     = (TextBlock)_rootBorder.FindName("TxtCpuLoad");
            _txtCpuFreq     = (TextBlock)_rootBorder.FindName("TxtCpuFreq");
            _txtCpuTemp     = (TextBlock)_rootBorder.FindName("TxtCpuTemp");
            _txtCpuWatts    = (TextBlock)_rootBorder.FindName("TxtCpuWatts");

            _txtBatPct             = (TextBlock)_rootBorder.FindName("TxtBatPct");
            _flowBadgeBorder       = (Border)_rootBorder.FindName("FlowBadgeBorder");
            _txtFlowBadge          = (TextBlock)_rootBorder.FindName("TxtFlowBadge");
            _txtBatRightMeta       = (TextBlock)_rootBorder.FindName("TxtBatRightMeta");
            _batRailCanvas         = (Canvas)_rootBorder.FindName("BatRailCanvas");
            _txtChargeRangeCaption = (TextBlock)_rootBorder.FindName("TxtChargeRangeCaption");
            _txtBatHealthShort     = (TextBlock)_rootBorder.FindName("TxtBatHealthShort");

            // 原地复用电池轨子控件（避免每 2 秒 Clear 重建导致呼吸动画抽搐）
            _railTrack   = new Border { Height = 4, CornerRadius = new CornerRadius(2) };
            _railBand    = new Border { Height = 8, CornerRadius = new CornerRadius(2), Visibility = Visibility.Collapsed };
            _railFill    = new Border { Height = 4, CornerRadius = new CornerRadius(2) };
            _railTickLow = new Rectangle { Width = 2, Height = 10, RadiusX = 1, RadiusY = 1, Opacity = 0.5, Visibility = Visibility.Collapsed };
            _railTickUp  = new Rectangle { Width = 2, Height = 12, RadiusX = 1, RadiusY = 1, Opacity = 0.95, Visibility = Visibility.Collapsed };
            _batRailCanvas.Children.Add(_railTrack);
            _batRailCanvas.Children.Add(_railBand);
            _batRailCanvas.Children.Add(_railFill);
            _batRailCanvas.Children.Add(_railTickLow);
            _batRailCanvas.Children.Add(_railTickUp);

            _chipEco      = (Button)_rootBorder.FindName("ChipEco");
            _chipBal      = (Button)_rootBorder.FindName("ChipBal");
            _chipTurbo    = (Button)_rootBorder.FindName("ChipTurbo");
            _lblChipEco   = (TextBlock)_rootBorder.FindName("LblChipEco");
            _subChipEco   = (TextBlock)_rootBorder.FindName("SubChipEco");
            _lblChipBal   = (TextBlock)_rootBorder.FindName("LblChipBal");
            _subChipBal   = (TextBlock)_rootBorder.FindName("SubChipBal");
            _lblChipTurbo = (TextBlock)_rootBorder.FindName("LblChipTurbo");
            _subChipTurbo = (TextBlock)_rootBorder.FindName("SubChipTurbo");

            _badgeCustomActive = (Border)_rootBorder.FindName("BadgeCustomActive");
            _txtCustomBadge    = (TextBlock)_rootBorder.FindName("TxtCustomBadge");
            _chipAdaptive      = (Button)_rootBorder.FindName("ChipAdaptive");
            _chipFull          = (Button)_rootBorder.FindName("ChipFull");
            _chipProtect       = (Button)_rootBorder.FindName("ChipProtect");
            _lblChipAdaptive   = (TextBlock)_rootBorder.FindName("LblChipAdaptive");
            _subChipAdaptive   = (TextBlock)_rootBorder.FindName("SubChipAdaptive");
            _lblChipFull       = (TextBlock)_rootBorder.FindName("LblChipFull");
            _subChipFull       = (TextBlock)_rootBorder.FindName("SubChipFull");
            _lblChipProtect    = (TextBlock)_rootBorder.FindName("LblChipProtect");
            _subChipProtect    = (TextBlock)_rootBorder.FindName("SubChipProtect");

            _tileMic   = (Button)_rootBorder.FindName("TileMic");
            _icoMic    = (TextBlock)_rootBorder.FindName("IcoMic");
            _subMic    = (TextBlock)_rootBorder.FindName("SubMic");

            _tileAwake = (Button)_rootBorder.FindName("TileAwake");
            _icoAwake  = (TextBlock)_rootBorder.FindName("IcoAwake");
            _subAwake  = (TextBlock)_rootBorder.FindName("SubAwake");

            _tileHz    = (Button)_rootBorder.FindName("TileHz");
            _icoHz     = (TextBlock)_rootBorder.FindName("IcoHz");
            _lblHz     = (TextBlock)_rootBorder.FindName("LblHz");
            _subHz     = (TextBlock)_rootBorder.FindName("SubHz");

            _tileAudio = (Button)_rootBorder.FindName("TileAudio");
            _icoAudio  = (TextBlock)_rootBorder.FindName("IcoAudio");
            _subAudio  = (TextBlock)_rootBorder.FindName("SubAudio");
            _pipA1     = (Border)_rootBorder.FindName("PipA1");
            _pipA2     = (Border)_rootBorder.FindName("PipA2");
            _pipA3     = (Border)_rootBorder.FindName("PipA3");
            _pipA4     = (Border)_rootBorder.FindName("PipA4");

            _btnFooterTicker = (Button)_rootBorder.FindName("BtnFooterTicker");
            _txtFooterSpec   = (TextBlock)_rootBorder.FindName("TxtFooterSpec");

            _monTabTrack     = (Grid)_rootBorder.FindName("MonTabTrack");
            _monTabSliderTx  = (TranslateTransform)_rootBorder.FindName("MonTabSliderTx");
            _monBtnPerf      = (Button)_rootBorder.FindName("MonBtnPerf");
            _monBtnTherm     = (Button)_rootBorder.FindName("MonBtnTherm");
            _monBtnPwr       = (Button)_rootBorder.FindName("MonBtnPwr");
            _monBtnDisk      = (Button)_rootBorder.FindName("MonBtnDisk");
            _monBtnNet       = (Button)_rootBorder.FindName("MonBtnNet");
            _lblMonPerf      = (TextBlock)_rootBorder.FindName("LblMonPerf");
            _lblMonTherm     = (TextBlock)_rootBorder.FindName("LblMonTherm");
            _lblMonPwr       = (TextBlock)_rootBorder.FindName("LblMonPwr");
            _lblMonDisk      = (TextBlock)_rootBorder.FindName("LblMonDisk");
            _lblMonNet       = (TextBlock)_rootBorder.FindName("LblMonNet");
            _monPanelPerf    = (StackPanel)_rootBorder.FindName("MonPanelPerf");
            _monPanelTherm   = (StackPanel)_rootBorder.FindName("MonPanelTherm");
            _monPanelPwr     = (StackPanel)_rootBorder.FindName("MonPanelPwr");
            _monPanelDisk    = (StackPanel)_rootBorder.FindName("MonPanelDisk");
            _monPanelNet     = (StackPanel)_rootBorder.FindName("MonPanelNet");
            _graphCanvas     = (Canvas)_rootBorder.FindName("GraphCanvas");
            _txtGraphScale   = (TextBlock)_rootBorder.FindName("TxtGraphScale");
            _txtGraphNow     = (TextBlock)_rootBorder.FindName("TxtGraphNow");
            _graphDotPrimary = (Ellipse)_rootBorder.FindName("GraphDotPrimary");

            _cFreq      = (TextBlock)_rootBorder.FindName("CFreq");
            _cWatts     = (TextBlock)_rootBorder.FindName("CWatts");
            _cStapm     = (TextBlock)_rootBorder.FindName("CStapm");
            _cGpu3d     = (TextBlock)_rootBorder.FindName("CGpu3d");
            _cGpuDed    = (TextBlock)_rootBorder.FindName("CGpuDed");
            _cGpuShr    = (TextBlock)_rootBorder.FindName("CGpuShr");
            _mRamUsed   = (TextBlock)_rootBorder.FindName("MRamUsed");
            _mRamTotal  = (TextBlock)_rootBorder.FindName("MRamTotal");
            _mRamPct    = (TextBlock)_rootBorder.FindName("MRamPct");

            _cFanL      = (TextBlock)_rootBorder.FindName("CFanL");
            _cFanR      = (TextBlock)_rootBorder.FindName("CFanR");
            _cTempCpu   = (TextBlock)_rootBorder.FindName("CTempCpu");
            _cTempBoard = (TextBlock)_rootBorder.FindName("CTempBoard");
            _cTempSoc   = (TextBlock)_rootBorder.FindName("CTempSoc");
            _cTempMem   = (TextBlock)_rootBorder.FindName("CTempMem");
            _cTempChg   = (TextBlock)_rootBorder.FindName("CTempChg");
            _cTempPalm  = (TextBlock)_rootBorder.FindName("CTempPalm");

            _pPort      = (TextBlock)_rootBorder.FindName("PPort");
            _pSpec      = (TextBlock)_rootBorder.FindName("PSpec");
            _pProtoW    = (TextBlock)_rootBorder.FindName("PProtoW");
            _pInputW    = (TextBlock)_rootBorder.FindName("PInputW");
            _pFlow      = (TextBlock)_rootBorder.FindName("PFlow");
            _pBatV      = (TextBlock)_rootBorder.FindName("PBatV");
            _pBatA      = (TextBlock)_rootBorder.FindName("PBatA");
            _pBatTemp   = (TextBlock)_rootBorder.FindName("PBatTemp");
            _pBatCycles = (TextBlock)_rootBorder.FindName("PBatCycles");
            _pBatCap    = (TextBlock)_rootBorder.FindName("PBatCap");

            _iDiskFree = (TextBlock)_rootBorder.FindName("IDiskFree");
            _iDiskR    = (TextBlock)_rootBorder.FindName("IDiskR");
            _iDiskW    = (TextBlock)_rootBorder.FindName("IDiskW");
            _iNetKind  = (TextBlock)_rootBorder.FindName("INetKind");
            _iNetLink  = (TextBlock)_rootBorder.FindName("INetLink");
            _iNetDown  = (TextBlock)_rootBorder.FindName("INetDown");
            _iNetUp    = (TextBlock)_rootBorder.FindName("INetUp");

            _kbdTrackGrid     = (Grid)_rootBorder.FindName("KbdTrackGrid");
            _kbdSliderTx      = (TranslateTransform)_rootBorder.FindName("KbdSliderTx");
            _btnKbd0          = (Button)_rootBorder.FindName("BtnKbd0");
            _btnKbd1          = (Button)_rootBorder.FindName("BtnKbd1");
            _btnKbd2          = (Button)_rootBorder.FindName("BtnKbd2");
            _lblKbd0          = (TextBlock)_rootBorder.FindName("LblKbd0");
            _lblKbd1          = (TextBlock)_rootBorder.FindName("LblKbd1");
            _lblKbd2          = (TextBlock)_rootBorder.FindName("LblKbd2");
            _chkFnLock        = (CheckBox)_rootBorder.FindName("ChkFnLock");
            _chkAutoStart     = (CheckBox)_rootBorder.FindName("ChkAutoStart");
            _chkMeetingAuto   = (CheckBox)_rootBorder.FindName("ChkMeetingAuto");
            _btnKbdTimeout    = (Button)_rootBorder.FindName("BtnKbdTimeout");
            _btnApplyCustom   = (Button)_rootBorder.FindName("BtnApplyCustom");
            _meetTargetSlider = (Slider)_rootBorder.FindName("MeetTargetSlider");
            _txtMeetTargetPct = (TextBlock)_rootBorder.FindName("TxtMeetTargetPct");
            _txtCustomLower   = (TextBlock)_rootBorder.FindName("TxtCustomLower");
            _txtCustomUpper   = (TextBlock)_rootBorder.FindName("TxtCustomUpper");
            _txtScheduleRule  = (TextBlock)_rootBorder.FindName("TxtScheduleRule");
            _txtVersion       = (TextBlock)_rootBorder.FindName("TxtVersion");

            try
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version;
                _txtVersion.Text = (v != null && (v.Major > 0 || v.Minor > 0))
                    ? string.Format("MagicHub v{0}.{1}.{2}", v.Major, v.Minor, v.Build)
                    : "MagicHub v0.11.0";
            }
            catch { _txtVersion.Text = "MagicHub v0.11.0"; }

            _batRailCanvas.SizeChanged  += delegate { RenderBatteryRail(); };
            _cpuSparkCanvas.SizeChanged += delegate { RenderCpuSpark(); };
            _graphCanvas.SizeChanged    += delegate { RenderGraph(); };
            _monTabTrack.SizeChanged    += delegate { AnimateSegmentedPill(_monTabTrack, _monTabSliderTx, 3, _activeMonTab, false); };
            _kbdTrackGrid.SizeChanged   += delegate { AnimateSegmentedPill(_kbdTrackGrid, _kbdSliderTx, 3, ClampKbd(_host.KbdBacklightLevel), false); };

            _btnCpuCard.Click                                       += delegate { SwitchView(VIEW_MONITOR); };
            _btnFooterTicker.Click                                  += delegate { SwitchView(VIEW_MONITOR); };
            ((Button)_rootBorder.FindName("BtnOpenMonitor")).Click  += delegate { SwitchView(VIEW_MONITOR); };
            ((Button)_rootBorder.FindName("BtnOpenSettings")).Click += delegate { SwitchView(VIEW_SETTINGS); };
            ((Button)_rootBorder.FindName("BtnMonBack")).Click      += delegate { SwitchView(VIEW_MAIN); };
            ((Button)_rootBorder.FindName("BtnBack")).Click         += delegate { SwitchView(VIEW_MAIN); };
            ((Button)_rootBorder.FindName("BtnMonToSet")).Click     += delegate { SwitchView(VIEW_SETTINGS); };
            ((Button)_rootBorder.FindName("BtnSetToMon")).Click     += delegate { SwitchView(VIEW_MONITOR); };
            ((Button)_rootBorder.FindName("BtnRefresh")).Click      += delegate { _host.RefreshAllAsync(true); };
            ((Button)_rootBorder.FindName("BtnMonRefresh")).Click   += delegate { _host.RefreshAllAsync(true); };
            ((Button)_rootBorder.FindName("BtnSetRefresh")).Click   += delegate { _host.RefreshAllAsync(true); };
            ((Button)_rootBorder.FindName("BtnDismissAlert")).Click += delegate
            {
                if (!string.IsNullOrEmpty(_host.LastNotice)) _host.DismissNotice();
                else _host.DismissStandbyNote();
            };
            ((Button)_rootBorder.FindName("BtnNahimic")).Click += delegate
            {
                try { HardwareControls.LaunchNahimic(); HideFlyout(); }
                catch { _host.ShowNotice("未能打开 Nahimic 控制面板，请确认已安装", true); }
            };
            ((Button)_rootBorder.FindName("BtnExit")).Click += delegate { _host.ExitApplication(); };

            _chipEco.Click      += delegate { _host.SetPerfTierAsync(PerfTier.QuietMeeting); };
            _chipBal.Click      += delegate { _host.SetPerfTierAsync(PerfTier.BalancedOffice); };
            _chipTurbo.Click    += delegate { _host.SetPerfTierAsync(PerfTier.FullBoost); };
            _chipAdaptive.Click += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            _chipFull.Click     += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); }; // 再次点击可续时 6h
            _chipProtect.Click  += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };

            _tileMic.Click   += delegate { _host.ToggleMicMuteAsync(); };
            _tileAwake.Click += delegate { _host.ToggleKeepAwake(); };
            _tileHz.Click    += delegate { _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(1500); _host.ToggleRefreshRateAsync(); };
            _tileAudio.Click += delegate { _host.CycleAudioModeAsync(); };

            _monBtnPerf.Click  += delegate { _activeMonTab = 0; RenderFromHostSnapshot(); };
            _monBtnTherm.Click += delegate { _activeMonTab = 1; RenderFromHostSnapshot(); };
            _monBtnPwr.Click   += delegate { _activeMonTab = 2; RenderFromHostSnapshot(); };
            _monBtnDisk.Click  += delegate { _activeMonTab = 3; RenderFromHostSnapshot(); };
            _monBtnNet.Click   += delegate { _activeMonTab = 4; RenderFromHostSnapshot(); };

            _btnKbd0.Click        += delegate { _host.SetKeyboardBacklightLevelAsync(0); };
            _btnKbd1.Click        += delegate { _host.SetKeyboardBacklightLevelAsync(1); };
            _btnKbd2.Click        += delegate { _host.SetKeyboardBacklightLevelAsync(2); };
            _chkFnLock.Click      += delegate { _host.ToggleFnLockAsync(); };
            _btnKbdTimeout.Click  += delegate { _host.CycleKeyboardTimeoutAsync(); };
            _chkMeetingAuto.Click += delegate { _host.SetMeetingAutoEnabledAsync(_chkMeetingAuto.IsChecked == true); };

            _chkAutoStart.Click += delegate
            {
                bool target = _chkAutoStart.IsChecked == true;
                Task.Run(delegate
                {
                    try
                    {
                        TaskSchedulerHelper.SetAutoStart(target, Forms.Application.ExecutablePath);
                        _host.ShowNotice(target ? "已启用开机自动启动" : "已关闭开机自动启动", false);
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.BeginInvoke((Action)delegate { _chkAutoStart.IsChecked = !target; });
                        _host.ShowNotice("修改自启失败：" + ex.Message, true);
                    }
                });
            };

            _meetTargetSlider.ValueChanged += delegate
            {
                if (_suppressUi) return;
                _txtMeetTargetPct.Text = ((int)Math.Round(_meetTargetSlider.Value)) + "%";
                _sliderSaveTimer.Stop();
                _sliderSaveTimer.Start();
            };

            ((Button)_rootBorder.FindName("BtnLowMinus")).Click += delegate { AdjustCustom(-5, 0); };
            ((Button)_rootBorder.FindName("BtnLowPlus")).Click  += delegate { AdjustCustom(5, 0); };
            ((Button)_rootBorder.FindName("BtnUpMinus")).Click  += delegate { AdjustCustom(0, -5); };
            ((Button)_rootBorder.FindName("BtnUpPlus")).Click   += delegate { AdjustCustom(0, 5); };
            _btnApplyCustom.Click += delegate
            {
                SettingsStore.SaveCustomRange((byte)_customLower, (byte)_customUpper);
                _savedCustomLower = (byte)_customLower;
                _savedCustomUpper = (byte)_customUpper;
                UpdateApplyCustomHighlight();
                _host.SwitchChargeModeAsync(ChargeControlMode.Custom);
                SwitchView(VIEW_MAIN);
            };
        }

        private static int ClampKbd(int lv)
        {
            if (lv < 0) return 0;
            if (lv > 2) return 2;
            return lv;
        }

        private void LoadInitialControlValues()
        {
            _suppressUi = true;
            try
            {
                _chkMeetingAuto.IsChecked = SettingsStore.GetMeetingAutoEnabled();
                int meetBr = SettingsStore.GetMeetingBrightness();
                _meetTargetSlider.Value = meetBr;
                _txtMeetTargetPct.Text = meetBr + "%";

                byte cl, cu;
                SettingsStore.GetCustomRange(out cl, out cu);
                _customLower = cl;
                _customUpper = cu;
                _savedCustomLower = cl;
                _savedCustomUpper = cu;
                _txtCustomLower.Text = cl + "%";
                _txtCustomUpper.Text = cu + "%";
                UpdateApplyCustomHighlight();
            }
            finally { _suppressUi = false; }
        }

        private void UpdateApplyCustomHighlight()
        {
            bool dirty = (_customLower != _savedCustomLower || _customUpper != _savedCustomUpper || SettingsStore.GetMode() != ChargeControlMode.Custom);
            if (dirty)
            {
                _btnApplyCustom.Background  = (Brush)Resources["PrimaryBtnBrush"];
                _btnApplyCustom.Foreground  = Brushes.White;
                _btnApplyCustom.BorderBrush = Brushes.Transparent;
                _btnApplyCustom.FontWeight  = FontWeights.SemiBold;
            }
            else
            {
                _btnApplyCustom.Background  = (Brush)Resources["TileIdleBgBrush"];
                _btnApplyCustom.Foreground  = (Brush)Resources["TextPrimaryBrush"];
                _btnApplyCustom.BorderBrush = (Brush)Resources["TileIdleStrokeBrush"];
                _btnApplyCustom.FontWeight  = FontWeights.Normal;
            }
        }

        public void OpenAtActiveTrayScreen()
        {
            SwitchView(VIEW_MAIN);
            _lastMonTab = -1;
            _lastKbdIndex = -1;
            RenderFromHostSnapshot();

            System.Drawing.Point mouse = Forms.Control.MousePosition;
            Forms.Screen screen = Forms.Screen.FromPoint(mouse);
            double dpiScale = GetScreenDpiScale(mouse);

            double waLeft   = screen.WorkingArea.Left / dpiScale;
            double waTop    = screen.WorkingArea.Top / dpiScale;
            double waRight  = screen.WorkingArea.Right / dpiScale;
            double waBottom = screen.WorkingArea.Bottom / dpiScale;

            Measure(new Size(Width, double.PositiveInfinity));
            double measuredH = DesiredSize.Height > 40 ? DesiredSize.Height : 340;

            double margin = 12.0;
            _anchorTopDip    = waTop + margin;
            _anchorRightDip  = waRight - margin;
            _anchorBottomDip = waBottom - margin;
            _hasAnchor = true;

            if (screen.WorkingArea.Top > screen.Bounds.Top)
            {
                Left = _anchorRightDip - Width;
                Top  = _anchorTopDip;
                _hasAnchor = false;
            }
            else if (screen.WorkingArea.Left > screen.Bounds.Left)
            {
                Left = waLeft + margin;
                Top  = Math.Max(_anchorTopDip, _anchorBottomDip - measuredH);
            }
            else
            {
                Left = Math.Max(waLeft + margin, _anchorRightDip - Width);
                Top  = Math.Max(_anchorTopDip, _anchorBottomDip - measuredH);
            }

            _viewHost.Opacity = 0;
            TranslateTransform tt = new TranslateTransform(0, 8);
            _viewHost.RenderTransform = tt;

            Show();
            Activate();

            ExponentialEase ease = new ExponentialEase { Exponent = 4.5, EasingMode = EasingMode.EaseOut };
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
            _viewHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });

            _liveTimer.Start();
            _noticeTimer.Start();
        }

        private static double GetScreenDpiScale(System.Drawing.Point pt)
        {
            try
            {
                IntPtr hMon = MonitorFromPoint(new POINT { X = pt.X, Y = pt.Y }, 2);
                uint dx, dy;
                if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out dx, out dy) == 0 && dx >= 96)
                    return dx / 96.0;
            }
            catch { }
            return 1.0;
        }

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_hasAnchor && IsVisible && ActualHeight > 40)
                Top = Math.Max(_anchorTopDip, _anchorBottomDip - ActualHeight);
        }

        public void HideFlyout()
        {
            _liveTimer.Stop();
            _noticeTimer.Stop();
            StopTurboAnimations();
            Hide();
        }

        public void ForceClose()
        {
            _forceClosing = true;
            _host.StateUpdated -= OnHostStateUpdated;
            _liveTimer.Stop();
            _sliderSaveTimer.Stop();
            _noticeTimer.Stop();
            StopTurboAnimations();
            Close();
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            if (DateTime.UtcNow < _ignoreDeactivateUntil) return;
            LastDeactivateUtc = DateTime.UtcNow;
            HideFlyout();
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_forceClosing)
            {
                e.Cancel = true;
                HideFlyout();
            }
        }

        private void SwitchView(int view)
        {
            bool goingDeeper = (view > _currentView);
            _currentView = view;

            _mainView.Visibility     = (view == VIEW_MAIN)     ? Visibility.Visible : Visibility.Collapsed;
            _monitorView.Visibility  = (view == VIEW_MONITOR)  ? Visibility.Visible : Visibility.Collapsed;
            _settingsView.Visibility = (view == VIEW_SETTINGS) ? Visibility.Visible : Visibility.Collapsed;
            UpdateLayout();

            FrameworkElement target = (view == VIEW_MAIN) ? _mainView : (view == VIEW_MONITOR ? _monitorView : _settingsView);
            if (IsVisible)
            {
                TranslateTransform tt = new TranslateTransform(goingDeeper ? 8 : -8, 0);
                target.RenderTransform = tt;
                target.Opacity = 0;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(goingDeeper ? 8 : -8, 0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
                target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)) { EasingFunction = ease });
            }

            RenderFromHostSnapshot();
            if (view == VIEW_SETTINGS)
            {
                Task.Run(delegate
                {
                    bool enabled = false;
                    try { enabled = TaskSchedulerHelper.IsAutoStartEnabled(); } catch { }
                    Dispatcher.BeginInvoke((Action)delegate
                    {
                        _suppressUi = true;
                        _chkAutoStart.IsChecked = enabled;
                        _suppressUi = false;
                    });
                });
            }
        }

        private void AdjustCustom(int dLow, int dUp)
        {
            int nextLow = Math.Max(40, Math.Min(95, _customLower + dLow));
            int nextUp  = Math.Max(45, Math.Min(100, _customUpper + dUp));
            if (nextLow >= nextUp)
            {
                if (dLow != 0) nextLow = nextUp - 5;
                else nextUp = nextLow + 5;
            }
            _customLower = nextLow;
            _customUpper = nextUp;
            _txtCustomLower.Text = _customLower + "%";
            _txtCustomUpper.Text = _customUpper + "%";
            UpdateApplyCustomHighlight();
        }

        private void OnHostStateUpdated()
        {
            if (IsVisible) RenderFromHostSnapshot();
        }

        private void AnimateSegmentedPill(Grid track, TranslateTransform tx, int count, int idx, bool animate)
        {
            double trackW = (track.ActualWidth > 40) ? track.ActualWidth : 344.0;
            double targetX = (trackW / count) * idx;
            if (animate && IsVisible)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(175)) { EasingFunction = ease });
            }
            else
            {
                tx.BeginAnimation(TranslateTransform.XProperty, null);
                tx.X = targetX;
            }
        }

        private void SetSegLabel(TextBlock tb, bool active)
        {
            tb.Foreground = active ? (Brush)Resources["TextPrimaryBrush"] : (Brush)Resources["TextMutedBrush"];
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        private static string FormatTimeoutLabel(int sec)
        {
            if (sec <= 0) return "常亮";
            if (sec >= 60 && sec % 60 == 0) return (sec / 60) + " 分钟";
            return sec + " 秒";
        }

        private static string FormatVolts(double v)
        {
            return (Math.Abs(v - Math.Round(v)) < 0.05) ? string.Format("{0:F0} V", v) : string.Format("{0:F1} V", v);
        }

        private static string FormatProtocolText(HardwareTelemetry t)
        {
            if (!t.OnAc) return "未接电源";
            int capW = (t.PdContractWatts > 0) ? t.PdContractWatts : (int)Math.Round(t.AcInputWatts);
            if (t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1)
                return string.Format("USB-C {0} · {1} / {2:F2} A ({3} W)", (t.PdPort > 0 ? t.PdPort.ToString() : ""), FormatVolts(t.PdVolts), t.PdCurrentAmps, capW);
            if (t.PdVolts > 1.0 && capW > 5)
                return string.Format("USB-C · {0} ({1} W)", FormatVolts(t.PdVolts), capW);
            if (t.PdVolts > 1.0)
                return string.Format("USB-C · {0}", FormatVolts(t.PdVolts));
            if (capW > 5)
                return string.Format("协议上限 {0} W", capW);
            return "已接电源";
        }

        public void RenderFromHostSnapshot()
        {
            HardwareTelemetry t = _host.LastTelemetry;
            BatteryPowerStatus p = _host.LastPower;
            DisplayTopologyInfo d = _host.LastDisplay;

            if (_currentView == VIEW_MAIN) RenderMainView(t, p, d);
            else if (_currentView == VIEW_MONITOR) { UpdateTurboEffects((int)_host.CurrentPerfTier, false); RenderMonitorView(t); }
            else { UpdateTurboEffects((int)_host.CurrentPerfTier, false); RenderSettingsView(d); }

            UpdateToastBar();
        }

        private void UpdateTurboEffects(int pIdx, bool allowFullFx)
        {
            bool turbo = (pIdx == 2);
            bool switchedIntoTurbo = (_lastRenderedPerfIdx >= 0 && _lastRenderedPerfIdx != 2 && turbo);
            _lastRenderedPerfIdx = pIdx;

            Brush turboRim = (Brush)Resources["TurboCardRimBrush"];
            Brush idleRim  = (Brush)Resources["CardStrokeBrush"];
            _btnCpuCard.BorderBrush = turbo ? turboRim : idleRim;

            if (!turbo)
            {
                StopTurboAnimations();
                return;
            }

            if (allowFullFx)
            {
                _turboSweepTrack.Visibility = Visibility.Visible;
                _turboAura.Opacity = 0.72;
            }
            else
            {
                _turboSweepTrack.Visibility = Visibility.Collapsed;
                _turboAura.Opacity = 0.36;
            }

            if (allowFullFx && IsVisible)
            {
                if (!_turboAnimActive)
                {
                    _turboAnimActive = true;

                    // 1. 状态点声呐脉冲环
                    var sAnim = new DoubleAnimation(1.0, 2.9, TimeSpan.FromMilliseconds(1250))
                    {
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    };
                    var oAnim = new DoubleAnimation(0.88, 0.0, TimeSpan.FromMilliseconds(1250))
                    {
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    };
                    _dotRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, sAnim);
                    _dotRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, sAnim);
                    _dotModeRing.BeginAnimation(OpacityProperty, oAnim);

                    // 2. 顶部红色光束扫描（带停顿，克制有机械感）
                    var sweep = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                    sweep.KeyFrames.Add(new DiscreteDoubleKeyFrame(-120, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    sweep.KeyFrames.Add(new EasingDoubleKeyFrame(360, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1150)),
                        new CubicEase { EasingMode = EasingMode.EaseInOut }));
                    sweep.KeyFrames.Add(new DiscreteDoubleKeyFrame(360, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1850))));
                    _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, sweep);

                    // 3. 顶部微光呼吸
                    _turboAura.BeginAnimation(OpacityProperty, new DoubleAnimation(0.82, 0.36, TimeSpan.FromMilliseconds(1400))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    });
                }

                // 切入高能瞬间点火反馈
                if (switchedIntoTurbo)
                {
                    ScaleTransform st = new ScaleTransform(1.0, 1.0);
                    _chipTurbo.RenderTransformOrigin = new Point(0.5, 0.5);
                    _chipTurbo.RenderTransform = st;
                    var punch = new DoubleAnimationUsingKeyFrames();
                    punch.KeyFrames.Add(new EasingDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(45))));
                    punch.KeyFrames.Add(new EasingDoubleKeyFrame(1.05, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)),
                        new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                    punch.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240)),
                        new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, punch);
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, punch);

                    _turboAura.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.48, TimeSpan.FromMilliseconds(480))
                    {
                        EasingFunction = new ExponentialEase { Exponent = 3.5, EasingMode = EasingMode.EaseOut }
                    });
                }
            }
            else if (!IsVisible && _turboAnimActive)
            {
                StopTurboAnimations();
                _btnCpuCard.BorderBrush = turboRim;
                _turboSweepTrack.Visibility = allowFullFx ? Visibility.Visible : Visibility.Collapsed;
                _turboAura.Opacity = allowFullFx ? 0.72 : 0.36;
            }
        }

        private void StopTurboAnimations()
        {
            _turboAnimActive = false;
            _dotRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _dotRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _dotRingScale.ScaleX = 1.0;
            _dotRingScale.ScaleY = 1.0;
            _dotModeRing.BeginAnimation(OpacityProperty, null);
            _dotModeRing.Opacity = 0;

            _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, null);
            _turboSweepTx.X = -110;
            _turboSweepTrack.Visibility = Visibility.Collapsed;

            _turboAura.BeginAnimation(OpacityProperty, null);
            _turboAura.Opacity = 0;
        }

        private void UpdateToastBar()
        {
            string msg = null;
            bool isErr = false;
            if (!string.IsNullOrEmpty(_host.LastNotice) && DateTime.UtcNow < _host.LastNoticeExpireUtc)
            {
                msg = _host.LastNotice;
                isErr = _host.LastNoticeIsError;
            }
            else if (!string.IsNullOrEmpty(_host.StandbyAuditNote))
            {
                msg = _host.StandbyAuditNote;
                isErr = true;
            }

            if (string.IsNullOrEmpty(msg))
            {
                _alertShown = false;
                _alertBar.BeginAnimation(OpacityProperty, null);
                _alertBarTx.BeginAnimation(TranslateTransform.YProperty, null);
                _alertBar.Visibility = Visibility.Collapsed;
                return;
            }

            _alertBar.Background  = isErr ? (Brush)Resources["ToastErrBg"]  : (Brush)Resources["ToastInfoBg"];
            _alertBar.BorderBrush = isErr ? (Brush)Resources["ToastErrRim"] : (Brush)Resources["ToastInfoRim"];
            _icoAlertToast.Text       = isErr ? "\uEA39" : "\uE946";
            _icoAlertToast.Foreground = isErr ? (Brush)Resources["CriticalBrush"] : (Brush)Resources["AccentBrush"];
            _txtAlertBar.Text         = msg;
            _alertBar.Visibility      = Visibility.Visible;

            if (!_alertShown && IsVisible)
            {
                _alertShown = true;
                ExponentialEase ease = new ExponentialEase { Exponent = 4.0, EasingMode = EasingMode.EaseOut };
                _alertBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                _alertBarTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease });
            }
            else
            {
                _alertBar.Opacity = 1.0;
                _alertBarTx.Y = 0;
            }
        }

        private void RenderMainView(HardwareTelemetry t, BatteryPowerStatus p, DisplayTopologyInfo d)
        {
            Brush accent = (Brush)Resources["AccentBrush"];
            Brush green  = (Brush)Resources["GreenBrush"];
            Brush turbo  = (Brush)Resources["TurboBrush"];
            Brush warn   = (Brush)Resources["WarnBrush"];
            Brush crit   = (Brush)Resources["CriticalBrush"];
            Brush pri    = (Brush)Resources["TextPrimaryBrush"];
            Brush sec    = (Brush)Resources["TextSecondaryBrush"];
            Brush mut    = (Brush)Resources["TextMutedBrush"];
            Brush ledOff = (Brush)Resources["LedOffBrush"];

            int pIdx = (int)_host.CurrentPerfTier;
            _dotModeStatus.Fill = (pIdx == 2) ? turbo : (pIdx == 1 ? accent : sec);
            UpdateTurboEffects(pIdx, true);
            _txtCpuLoad.Text    = t.CpuLoadPct + "%";
            _txtCpuFreq.Text    = (t.CpuFreqGhz > 0) ? (t.CpuFreqGhz.ToString("F2") + " GHz") : "--";
            _txtCpuTemp.Text    = (t.CpuTempC > 0) ? (t.CpuTempC + " °C") : "--";
            _txtCpuWatts.Text   = (t.CpuPackageWatts > 0.1) ? (t.CpuPackageWatts.ToString("F1") + " W") : "--";
            RenderCpuSpark();

            // 电池与供电协议（色彩语义单一：绿=充电，中性=直供/放电，红=<=20%）
            int pct = p.Percent >= 0 ? p.Percent : t.BatteryPercent;
            _txtBatPct.Text = pct + "%";

            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowChgBg"];
                _txtFlowBadge.Foreground    = green;
                _txtFlowBadge.Text          = (t.PowerWatts > 0.2) ? string.Format("充电中 +{0:F1} W", t.PowerWatts) : "充电中";
                _txtBatRightMeta.Text       = FormatProtocolText(t);
            }
            else if (t.FlowKind == PowerFlowKind.DcDischarging)
            {
                _flowBadgeBorder.Background = (pct <= 20) ? (Brush)Resources["AlertErrBg"] : (Brush)Resources["FlowNeutralBg"];
                _txtFlowBadge.Foreground    = (pct <= 20) ? crit : sec;
                double drawW = (t.SystemWatts > 0.2) ? t.SystemWatts : Math.Abs(t.PowerWatts);
                _txtFlowBadge.Text          = (drawW > 0.2) ? string.Format("整机 −{0:F1} W", drawW) : "使用电池";
                _txtBatRightMeta.Text       = !string.IsNullOrEmpty(t.EtaText) ? ("预计 " + t.EtaText) : "";
            }
            else
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowNeutralBg"];
                _txtFlowBadge.Foreground    = sec;
                _txtFlowBadge.Text          = "直供";
                _txtBatRightMeta.Text       = FormatProtocolText(t);
            }

            // 充电范围文案（绝不被 StandbyAuditNote 覆盖；真实反映错误/切换中/未同步）
            if (!string.IsNullOrEmpty(_host.EcErrorText))
            {
                _txtChargeRangeCaption.Text = _host.EcErrorText;
                _txtChargeRangeCaption.Foreground = warn;
            }
            else if (_host.ChargePending)
            {
                _txtChargeRangeCaption.Text = string.Format("正在切换至 {0}%–{1}%", _host.TargetLower, _host.TargetUpper);
                _txtChargeRangeCaption.Foreground = accent;
            }
            else if (_host.HasLimit)
            {
                string hwRange = (_host.LastLimit.Upper == 100 && _host.LastLimit.Lower == 0)
                    ? "100%"
                    : string.Format("{0}%–{1}%", _host.LastLimit.Lower, _host.LastLimit.Upper);
                if (_host.ChargeSyncMismatch)
                {
                    _txtChargeRangeCaption.Text = string.Format("硬件仍为 {0}（未同步）", hwRange);
                    _txtChargeRangeCaption.Foreground = warn;
                }
                else
                {
                    _txtChargeRangeCaption.Text = (hwRange == "100%") ? "充电范围 100%（未限制）" : ("充电范围 " + hwRange);
                    _txtChargeRangeCaption.Foreground = mut;
                }
            }
            else
            {
                _txtChargeRangeCaption.Text = "正在读取充电范围";
                _txtChargeRangeCaption.Foreground = mut;
            }

            if (t.FlowKind == PowerFlowKind.AcCharging && !string.IsNullOrEmpty(t.EtaText))
                _txtBatHealthShort.Text = "预计 " + t.EtaText;
            else if (t.HealthPercent > 0)
                _txtBatHealthShort.Text = string.Format("健康度 {0:F0}%", t.HealthPercent);
            else
                _txtBatHealthShort.Text = "";

            RenderBatteryRail();

            // 性能模式（统一口径，不混用 W / GHz）
            _subChipEco.Text   = "静音";
            _subChipBal.Text   = p.OnAc ? "35 W" : "均衡";
            _subChipTurbo.Text = p.OnAc ? "50 W" : "全速";
            SetChipStyle(_chipEco,   _lblChipEco,   _subChipEco,   pIdx == 0, "ChipOnNeutralBg", "ChipOnNeutralRim");
            SetChipStyle(_chipBal,   _lblChipBal,   _subChipBal,   pIdx == 1, "ChipOnBlueBg",    "ChipOnBlueRim");
            SetChipStyle(_chipTurbo, _lblChipTurbo, _subChipTurbo, pIdx == 2, "ChipOnTurboBg",   "ChipOnTurboRim");
            if (pIdx == 2)
            {
                _lblChipTurbo.Foreground = turbo;
                _subChipTurbo.Foreground = turbo;
            }

            // 充电模式（Custom 显式高亮徽标）
            ChargeControlMode cmode = SettingsStore.GetMode();
            if (cmode == ChargeControlMode.Custom)
            {
                byte cl, cu;
                SettingsStore.GetCustomRange(out cl, out cu);
                _txtCustomBadge.Text = string.Format("自定义 {0}%–{1}%", cl, cu);
                _badgeCustomActive.Visibility = Visibility.Visible;
            }
            else
            {
                _badgeCustomActive.Visibility = Visibility.Collapsed;
            }

            if (cmode == ChargeControlMode.FullOnce)
            {
                DateTime? until = SettingsStore.GetFullUntilUtc();
                TimeSpan rem = until.HasValue ? (until.Value - DateTime.UtcNow) : TimeSpan.Zero;
                int h = (int)Math.Max(0, rem.TotalHours);
                int m = Math.Max(0, rem.Minutes);
                _subChipFull.Text = (h > 0) ? string.Format("{0}时{1:D2}分", h, m) : string.Format("{0}分钟", Math.Max(1, m));
            }
            else
            {
                _subChipFull.Text = "100%";
            }
            SetChipStyle(_chipAdaptive, _lblChipAdaptive, _subChipAdaptive, cmode == ChargeControlMode.Adaptive,  "ChipOnNeutralBg", "ChipOnNeutralRim");
            SetChipStyle(_chipFull,     _lblChipFull,     _subChipFull,     cmode == ChargeControlMode.FullOnce,  "ChipOnNeutralBg", "ChipOnNeutralRim");
            SetChipStyle(_chipProtect,  _lblChipProtect,  _subChipProtect,  cmode == ChargeControlMode.Protect70, "ChipOnNeutralBg", "ChipOnNeutralRim");

            // 4 列高频开关（刷新率不做假蓝/灰开关）
            _icoMic.Text = _host.MicMuted ? "\uEC54" : "\uE720";
            _subMic.Text = _host.MicMuted ? "已静音" : "开启";
            SetHotTileState(_tileMic, _icoMic, _subMic, _host.MicMuted, true);

            _subAwake.Text = _host.KeepAwakeOn ? "开启" : "关闭";
            SetHotTileState(_tileAwake, _icoAwake, _subAwake, _host.KeepAwakeOn, false);

            _lblHz.Text = d.HasInternalPanel ? "内屏" : "外接";
            _subHz.Text = d.CurrentHz + " Hz";
            _tileHz.Background  = (Brush)Resources["TileIdleBgBrush"];
            _tileHz.BorderBrush = (Brush)Resources["TileIdleStrokeBrush"];
            _icoHz.Foreground   = (Brush)Resources["IconOffBrush"];
            _subHz.Foreground   = sec;

            NahimicAudioMode am = _host.AudioMode;
            _subAudio.Text = TrayHost.FormatAudioMode(am);
            bool audioOn = (am != NahimicAudioMode.Unavailable && am != NahimicAudioMode.PureOff);
            _tileAudio.Background  = audioOn ? (Brush)Resources["TileOnBgBrush"]     : (Brush)Resources["TileIdleBgBrush"];
            _tileAudio.BorderBrush = audioOn ? (Brush)Resources["TileOnStrokeBrush"] : (Brush)Resources["TileIdleStrokeBrush"];
            _icoAudio.Foreground   = audioOn ? accent : (Brush)Resources["IconOffBrush"];
            _subAudio.Foreground   = audioOn ? pri    : sec;
            int aIdx = (am == NahimicAudioMode.Unavailable) ? 0 : ((int)am + 1);
            _pipA1.Background = (aIdx == 1) ? accent : ledOff;
            _pipA2.Background = (aIdx == 2) ? accent : ledOff;
            _pipA3.Background = (aIdx == 3) ? accent : ledOff;
            _pipA4.Background = (aIdx == 4) ? accent : ledOff;

            _txtFooterSpec.Text = string.Format("内存 {0}% · C 盘可用 {1:F0} GB", t.RamLoadPct, t.DiskCFreeGb);
        }

        private void RenderMonitorView(HardwareTelemetry t)
        {
            bool tabChanged = (_lastMonTab >= 0 && _lastMonTab != _activeMonTab);
            _lastMonTab = _activeMonTab;
            AnimateSegmentedPill(_monTabTrack, _monTabSliderTx, 5, _activeMonTab, tabChanged);
            SetSegLabel(_lblMonPerf,  _activeMonTab == 0);
            SetSegLabel(_lblMonTherm, _activeMonTab == 1);
            SetSegLabel(_lblMonPwr,   _activeMonTab == 2);
            SetSegLabel(_lblMonDisk,  _activeMonTab == 3);
            SetSegLabel(_lblMonNet,   _activeMonTab == 4);

            _monPanelPerf.Visibility  = (_activeMonTab == 0) ? Visibility.Visible : Visibility.Collapsed;
            _monPanelTherm.Visibility = (_activeMonTab == 1) ? Visibility.Visible : Visibility.Collapsed;
            _monPanelPwr.Visibility   = (_activeMonTab == 2) ? Visibility.Visible : Visibility.Collapsed;
            _monPanelDisk.Visibility  = (_activeMonTab == 3) ? Visibility.Visible : Visibility.Collapsed;
            _monPanelNet.Visibility   = (_activeMonTab == 4) ? Visibility.Visible : Visibility.Collapsed;

            RenderGraph();

            if (_activeMonTab == 0)
            {
                _cFreq.Text     = (t.CpuFreqGhz > 0) ? (t.CpuFreqGhz.ToString("F2") + " GHz") : "--";
                _cWatts.Text    = (t.CpuPackageWatts > 0.1) ? (t.CpuPackageWatts.ToString("F1") + " W") : "--";
                _cStapm.Text    = t.StapmLimitW + " W";
                _cGpu3d.Text    = t.GpuLoadPct + "%";
                _cGpuDed.Text   = t.GpuDedMemMb + " MB";
                _cGpuShr.Text   = t.GpuSharedMemMb + " MB";
                _mRamUsed.Text  = (t.RamTotalGb > 0) ? string.Format("{0:F1} GB", t.RamUsedGb) : "--";
                _mRamTotal.Text = (t.RamTotalGb > 0) ? string.Format("{0:F0} GB", t.RamTotalGb) : "--";
                _mRamPct.Text   = (t.RamTotalGb > 0) ? (t.RamLoadPct + "%") : "--";
            }
            else if (_activeMonTab == 1)
            {
                _cFanL.Text      = (t.Fan0Rpm >= 0) ? (t.Fan0Rpm + " RPM") : "需管理员";
                _cFanR.Text      = (t.Fan1Rpm >= 0) ? (t.Fan1Rpm + " RPM") : "需管理员";
                _cTempCpu.Text   = FormatTemp(t.CpuTempC);
                _cTempBoard.Text = (t.BoardTempC > 0) ? FormatTemp(t.BoardTempC) : FormatTemp(t.GpuTempC);
                _cTempSoc.Text   = FormatTemp(t.SocTempC);
                _cTempMem.Text   = FormatTemp(t.MemTempC);
                _cTempChg.Text   = FormatTemp(t.ChargerTempC);
                _cTempPalm.Text  = FormatTemp(t.PalmTempC);
            }
            else if (_activeMonTab == 2)
            {
                _pPort.Text      = !t.OnAc ? "未接电源" : (t.PdPort > 0 ? ("USB-C " + t.PdPort) : "USB-C");
                _pSpec.Text      = !t.OnAc ? "--" : (t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1
                    ? string.Format("{0} / {1:F2} A", FormatVolts(t.PdVolts), t.PdCurrentAmps)
                    : (t.PdVolts > 1.0 ? FormatVolts(t.PdVolts) : "--"));
                _pProtoW.Text    = (t.PdContractWatts > 0) ? (t.PdContractWatts + " W") : "--";
                _pInputW.Text    = (t.AcInputWatts > 1.0) ? string.Format("{0:F0} W", t.AcInputWatts) : "--";
                _pFlow.Text      = (t.FlowKind == PowerFlowKind.AcCharging)
                    ? ((t.PowerWatts > 0.2) ? string.Format("充电中 +{0:F1} W", t.PowerWatts) : "充电中")
                    : (t.FlowKind == PowerFlowKind.DcDischarging
                        ? ((t.SystemWatts > 0.2) ? string.Format("整机 −{0:F1} W", t.SystemWatts) : "使用电池")
                        : "直供");
                _pBatV.Text      = (t.BatteryVolts > 5.0) ? string.Format("{0:F2} V", t.BatteryVolts) : "--";
                _pBatA.Text      = (t.BatteryVolts > 5.0) ? string.Format("{0:+#;-#;0} mA", t.BatteryCurrentMa) : "--";
                _pBatTemp.Text   = FormatTemp(t.BatteryTempC);
                _pBatCycles.Text = (t.CycleCount > 0) ? (t.CycleCount + " 次") : "--";
                _pBatCap.Text    = (t.FullCapMwh > 0 && t.DesignCapMwh > 0)
                    ? string.Format("{0:F1}/{1:F1} Wh", t.FullCapMwh / 1000.0, t.DesignCapMwh / 1000.0)
                    : "--";
            }
            else if (_activeMonTab == 3)
            {
                _iDiskFree.Text = (t.DiskCFreeGb > 0) ? (t.DiskCFreeGb.ToString("F0") + " GB") : "--";
                _iDiskR.Text    = t.DiskReadMBs.ToString("F1") + " MB/s";
                _iDiskW.Text    = t.DiskWriteMBs.ToString("F1") + " MB/s";
            }
            else
            {
                _iNetKind.Text  = t.NetConnected ? t.NetKind : "未连接";
                _iNetLink.Text  = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "--";
                _iNetDown.Text  = t.NetConnected ? (FormatSpeed(t.NetDownKBs) + "/s") : "--";
                _iNetUp.Text    = t.NetConnected ? (FormatSpeed(t.NetUpKBs) + "/s") : "--";
            }
        }

        private void RenderSettingsView(DisplayTopologyInfo d)
        {
            int kLv = ClampKbd(_host.KbdBacklightLevel);
            bool kbdChanged = (_lastKbdIndex >= 0 && _lastKbdIndex != kLv);
            _lastKbdIndex = kLv;
            AnimateSegmentedPill(_kbdTrackGrid, _kbdSliderTx, 3, kLv, kbdChanged);
            SetSegLabel(_lblKbd0, kLv == 0);
            SetSegLabel(_lblKbd1, kLv == 1);
            SetSegLabel(_lblKbd2, kLv == 2);

            _suppressUi = true;
            _chkFnLock.IsChecked = _host.FnLockOn;
            _suppressUi = false;

            _btnKbdTimeout.Content = FormatTimeoutLabel(_host.KbdTimeoutSec);
            _chkMeetingAuto.Content = (d.HasInternalPanel && d.MaxHz > d.MinHz)
                ? string.Format("拔电自动省电（{0} Hz · 省电 · 降亮度）", d.MinHz)
                : "拔电自动省电（省电 · 降亮度）";
            UpdateApplyCustomHighlight();
        }

        private void SetChipStyle(Button btn, TextBlock lbl, TextBlock sub, bool active, string bgKey, string rimKey)
        {
            btn.Background  = active ? (Brush)Resources[bgKey]  : Brushes.Transparent;
            btn.BorderBrush = active ? (Brush)Resources[rimKey] : Brushes.Transparent;
            lbl.Foreground  = active ? (Brush)Resources["TextPrimaryBrush"]   : (Brush)Resources["TextMutedBrush"];
            lbl.FontWeight  = active ? FontWeights.SemiBold                   : FontWeights.Normal;
            sub.Foreground  = active ? (Brush)Resources["TextSecondaryBrush"] : (Brush)Resources["TextMutedBrush"];
        }

        private void SetHotTileState(Button tile, TextBlock icon, TextBlock sub, bool isOn, bool isCritical)
        {
            if (isCritical && isOn)
            {
                tile.Background  = (Brush)Resources["TileCritBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileCritStrokeBrush"];
                icon.Foreground  = (Brush)Resources["CriticalBrush"];
                sub.Foreground   = (Brush)Resources["CriticalBrush"];
            }
            else if (isOn)
            {
                tile.Background  = (Brush)Resources["TileOnBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileOnStrokeBrush"];
                icon.Foreground  = (Brush)Resources["AccentBrush"];
                sub.Foreground   = (Brush)Resources["AccentBrush"];
            }
            else
            {
                tile.Background  = (Brush)Resources["TileIdleBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileIdleStrokeBrush"];
                icon.Foreground  = (Brush)Resources["IconOffBrush"];
                sub.Foreground   = (Brush)Resources["TextMutedBrush"];
            }
        }

        private static string FormatTemp(int c)
        {
            return (c > -40 && c < 120 && c != 0) ? (c + " °C") : "--";
        }

        private static string FormatSpeed(double kbs)
        {
            if (kbs >= 1024.0) return (kbs / 1024.0).ToString("F1") + " MB";
            if (kbs >= 0.5)    return ((int)Math.Round(kbs)) + " KB";
            return "0 KB";
        }

        private void RenderCpuSpark()
        {
            if (_cpuSparkCanvas == null) return;
            _cpuSparkCanvas.Children.Clear();

            double w = (_cpuSparkCanvas.ActualWidth > 40) ? _cpuSparkCanvas.ActualWidth : 322.0;
            double h = (_cpuSparkCanvas.ActualHeight > 12) ? _cpuSparkCanvas.ActualHeight : 34.0;

            Brush gridBrush = (Brush)Resources["GraphGridBrush"];
            double gy = Math.Round(h * 0.5) + 0.5;
            _cpuSparkCanvas.Children.Add(new Line { X1 = 0, Y1 = gy, X2 = w, Y2 = gy, Stroke = gridBrush, StrokeThickness = 1 });

            double[] cpuArr, pwrArr, dskArr, netArr, tmpArr;
            _host.CopyTelemetryHistory(out cpuArr, out pwrArr, out dskArr, out netArr, out tmpArr);
            if (cpuArr == null || cpuArr.Length < 2) return;

            double padTop = 4.0, padBot = 2.0;
            double plotH = Math.Max(8.0, h - padTop - padBot);
            int pIdx = (int)_host.CurrentPerfTier;
            Color curveColor = (pIdx == 2) ? (Color)Resources["TurboColor"] : (pIdx == 1 ? (Color)Resources["AccentColor"] : (Color)Resources["CurveNeutralColor"]);

            Point[] pts = new Point[cpuArr.Length];
            for (int i = 0; i < cpuArr.Length; i++)
            {
                double v = double.IsNaN(cpuArr[i]) ? 0 : cpuArr[i];
                double x = (w * i) / (cpuArr.Length - 1);
                double norm = Math.Max(0.0, Math.Min(1.0, v / 100.0));
                pts[i] = new Point(x, padTop + plotH * (1.0 - norm));
            }

            LinearGradientBrush areaGrad = new LinearGradientBrush(
                Color.FromArgb(pIdx == 2 ? (_isDarkTheme ? (byte)76 : (byte)48) : (_isDarkTheme ? (byte)50 : (byte)34), curveColor.R, curveColor.G, curveColor.B),
                Color.FromArgb(0, curveColor.R, curveColor.G, curveColor.B),
                new Point(0, 0), new Point(0, 1));
            areaGrad.Freeze();
            _cpuSparkCanvas.Children.Add(new Path { Data = BuildSmoothSpline(pts, true, h), Fill = areaGrad });

            SolidColorBrush strokeBrush = new SolidColorBrush(curveColor);
            strokeBrush.Freeze();
            _cpuSparkCanvas.Children.Add(new Path
            {
                Data = BuildSmoothSpline(pts, false, h),
                Stroke = strokeBrush,
                StrokeThickness = (pIdx == 2) ? 1.9 : 1.6,
                StrokeLineJoin = PenLineJoin.Round
            });

            if (pIdx == 2 && pts.Length > 0)
            {
                Point last = pts[pts.Length - 1];
                SolidColorBrush haloBrush = new SolidColorBrush(Color.FromArgb(95, curveColor.R, curveColor.G, curveColor.B));
                haloBrush.Freeze();
                Ellipse halo = new Ellipse { Width = 10, Height = 10, Fill = haloBrush };
                Canvas.SetLeft(halo, last.X - 5);
                Canvas.SetTop(halo, last.Y - 5);
                _cpuSparkCanvas.Children.Add(halo);

                Ellipse core = new Ellipse { Width = 4.5, Height = 4.5, Fill = strokeBrush };
                Canvas.SetLeft(core, last.X - 2.25);
                Canvas.SetTop(core, last.Y - 2.25);
                _cpuSparkCanvas.Children.Add(core);
            }
        }

        private void RenderGraph()
        {
            if (_graphCanvas == null) return;
            _graphCanvas.Children.Clear();

            double w = (_graphCanvas.ActualWidth > 60) ? _graphCanvas.ActualWidth : 346.0;
            double h = (_graphCanvas.ActualHeight > 20) ? _graphCanvas.ActualHeight : 84.0;

            Brush gridBrush = (Brush)Resources["GraphGridBrush"];
            for (int r = 1; r <= 2; r++)
            {
                double gy = Math.Round(h * r / 3.0) + 0.5;
                _graphCanvas.Children.Add(new Line { X1 = 0, Y1 = gy, X2 = w, Y2 = gy, Stroke = gridBrush, StrokeThickness = 1 });
            }
            for (int c = 1; c <= 4; c++)
            {
                double gx = Math.Round(w * c / 5.0) + 0.5;
                _graphCanvas.Children.Add(new Line { X1 = gx, Y1 = 0, X2 = gx, Y2 = h, Stroke = gridBrush, StrokeThickness = 1 });
            }

            double[] cpuArr, pwrArr, dskArr, netArr, tmpArr;
            _host.CopyTelemetryHistory(out cpuArr, out pwrArr, out dskArr, out netArr, out tmpArr);

            double[] series;
            double minV = 0.0, maxV = 100.0;
            Color curveColor = (Color)Resources["AccentColor"];

            if (_activeMonTab == 0)
            {
                series = cpuArr;
                double last = GetLastValid(series);
                _txtGraphScale.Text = "处理器负载 (0–100%)";
                _txtGraphNow.Text   = double.IsNaN(last) ? "--" : (Math.Round(last) + "%");
                if (_host.CurrentPerfTier == PerfTier.FullBoost)
                    curveColor = (Color)Resources["TurboColor"];
            }
            else if (_activeMonTab == 1)
            {
                series = tmpArr;
                minV = 30.0; maxV = 100.0;
                double last = GetLastValid(series);
                _txtGraphScale.Text = "处理器温度 (30–100 °C)";
                _txtGraphNow.Text   = double.IsNaN(last) ? "--" : (Math.Round(last) + " °C");
                curveColor = (!double.IsNaN(last) && last >= 75)
                    ? (Color)Resources["TurboColor"]
                    : (Color)Resources["AmberColor"];
            }
            else if (_activeMonTab == 2)
            {
                series = pwrArr;
                double peak = GetMaxValid(series);
                maxV = Math.Max(30.0, Math.Ceiling((peak * 1.25) / 10.0) * 10.0);
                double last = GetLastValid(series);
                _txtGraphScale.Text = string.Format("实时功率 (0–{0:F0} W)", maxV);
                _txtGraphNow.Text   = double.IsNaN(last) ? "--" : string.Format("{0:F1} W", last);
                curveColor = _host.LastPower.IsCharging
                    ? (Color)Resources["GreenColor"]
                    : (_host.LastPower.OnAc ? (Color)Resources["AccentColor"] : (Color)Resources["CurveNeutralColor"]);
            }
            else if (_activeMonTab == 3)
            {
                series = dskArr;
                double peak = GetMaxValid(series);
                maxV = Math.Max(10.0, Math.Ceiling((peak * 1.25) / 10.0) * 10.0);
                double last = GetLastValid(series);
                _txtGraphScale.Text = string.Format("磁盘吞吐 (0–{0:F0} MB/s)", maxV);
                _txtGraphNow.Text   = double.IsNaN(last) ? "--" : string.Format("{0:F1} MB/s", last);
            }
            else
            {
                series = netArr;
                double peak = GetMaxValid(series);
                maxV = Math.Max(256.0, Math.Ceiling((peak * 1.25) / 256.0) * 256.0);
                double last = GetLastValid(series);
                _txtGraphScale.Text = "网络吞吐 (0–" + FormatSpeed(maxV) + "/s)";
                _txtGraphNow.Text   = double.IsNaN(last) ? "--" : (FormatSpeed(last) + "/s");
            }

            SolidColorBrush dotBrush = new SolidColorBrush(curveColor);
            dotBrush.Freeze();
            _graphDotPrimary.Fill = dotBrush;

            var validPts = new List<Point>();
            if (series == null || series.Length == 0) return;
            double padTop = 22.0, padBot = 5.0, padRight = 6.0;
            double plotW = Math.Max(20.0, w - padRight);
            double plotH = Math.Max(16.0, h - padTop - padBot);

            int n = series.Length;
            for (int i = 0; i < n; i++)
            {
                if (double.IsNaN(series[i])) continue;
                double x = (n > 1) ? (plotW * i / (n - 1)) : plotW;
                double norm = Math.Max(0.0, Math.Min(1.0, (series[i] - minV) / (maxV - minV)));
                validPts.Add(new Point(x, padTop + plotH * (1.0 - norm)));
            }
            if (validPts.Count == 0) return;
            if (validPts.Count == 1) validPts.Add(new Point(plotW, validPts[0].Y));

            Point[] pts = validPts.ToArray();
            LinearGradientBrush areaGrad = new LinearGradientBrush(
                Color.FromArgb(_isDarkTheme ? (byte)46 : (byte)34, curveColor.R, curveColor.G, curveColor.B),
                Color.FromArgb(2, curveColor.R, curveColor.G, curveColor.B),
                new Point(0, 0), new Point(0, 1));
            areaGrad.Freeze();
            _graphCanvas.Children.Add(new Path { Data = BuildSmoothSpline(pts, true, h), Fill = areaGrad });
            _graphCanvas.Children.Add(new Path
            {
                Data = BuildSmoothSpline(pts, false, h),
                Stroke = dotBrush,
                StrokeThickness = 1.8,
                StrokeLineJoin = PenLineJoin.Round
            });

            Point lastPt = pts[pts.Length - 1];
            Ellipse dot = new Ellipse { Width = 5, Height = 5, Fill = dotBrush };
            Canvas.SetLeft(dot, lastPt.X - 2.5);
            Canvas.SetTop(dot, lastPt.Y - 2.5);
            _graphCanvas.Children.Add(dot);
        }

        private static double GetLastValid(double[] arr)
        {
            if (arr == null) return double.NaN;
            for (int i = arr.Length - 1; i >= 0; i--)
                if (!double.IsNaN(arr[i])) return arr[i];
            return double.NaN;
        }

        private static double GetMaxValid(double[] arr)
        {
            double peak = 0;
            if (arr == null) return peak;
            for (int i = 0; i < arr.Length; i++)
                if (!double.IsNaN(arr[i]) && arr[i] > peak) peak = arr[i];
            return peak;
        }

        private static PathGeometry BuildSmoothSpline(Point[] pts, bool closeToBottom, double bottomY)
        {
            PathFigure fig = new PathFigure
            {
                StartPoint = closeToBottom ? new Point(pts[0].X, bottomY) : pts[0],
                IsClosed = closeToBottom
            };
            if (closeToBottom) fig.Segments.Add(new LineSegment(pts[0], false));

            int n = pts.Length;
            for (int i = 0; i < n - 1; i++)
            {
                Point p0 = (i > 0) ? pts[i - 1] : pts[i];
                Point p1 = pts[i];
                Point p2 = pts[i + 1];
                Point p3 = (i + 2 < n) ? pts[i + 2] : pts[i + 1];

                Point cp1 = new Point(p1.X + (p2.X - p0.X) / 6.0, p1.Y + (p2.Y - p0.Y) / 6.0);
                Point cp2 = new Point(p2.X - (p3.X - p1.X) / 6.0, p2.Y - (p3.Y - p1.Y) / 6.0);
                fig.Segments.Add(new BezierSegment(cp1, cp2, p2, true));
            }
            if (closeToBottom) fig.Segments.Add(new LineSegment(new Point(pts[n - 1].X, bottomY), false));

            PathGeometry geo = new PathGeometry();
            geo.Figures.Add(fig);
            geo.Freeze();
            return geo;
        }

        private void RenderBatteryRail()
        {
            if (_batRailCanvas == null || _railTrack == null) return;

            double w = (_batRailCanvas.ActualWidth > 40) ? _batRailCanvas.ActualWidth : 322.0;
            double h = (_batRailCanvas.ActualHeight > 4) ? _batRailCanvas.ActualHeight : 12.0;
            double barY = Math.Round((h - 4.0) / 2.0);

            _railTrack.Width = w;
            _railTrack.Background = (Brush)Resources["TrackBgBrush"];
            Canvas.SetLeft(_railTrack, 0);
            Canvas.SetTop(_railTrack, barY);

            int pct = _host.LastPower.Percent >= 0 ? _host.LastPower.Percent : _host.LastTelemetry.BatteryPercent;
            pct = Math.Max(0, Math.Min(100, pct));

            bool hasRange = _host.HasLimit && _host.LastLimit.Upper > 0 && !(_host.LastLimit.Lower == 0 && _host.LastLimit.Upper == 100);
            if (hasRange)
            {
                double x1 = w * (_host.LastLimit.Lower / 100.0);
                double x2 = w * (_host.LastLimit.Upper / 100.0);
                _railBand.Width = Math.Max(2, x2 - x1);
                _railBand.Background = (Brush)Resources["EcBandBrush"];
                _railBand.Visibility = Visibility.Visible;
                Canvas.SetLeft(_railBand, x1);
                Canvas.SetTop(_railBand, barY - 2);

                Brush tick = (Brush)Resources["EcTickBrush"];
                _railTickLow.Fill = tick;
                _railTickLow.Visibility = Visibility.Visible;
                Canvas.SetLeft(_railTickLow, Math.Max(0, Math.Min(w - 2, Math.Round(x1) - 1)));
                Canvas.SetTop(_railTickLow, barY - 3);

                _railTickUp.Fill = tick;
                _railTickUp.Visibility = Visibility.Visible;
                Canvas.SetLeft(_railTickUp, Math.Max(0, Math.Min(w - 2, Math.Round(x2) - 1)));
                Canvas.SetTop(_railTickUp, barY - 4);
            }
            else
            {
                _railBand.Visibility = Visibility.Collapsed;
                _railTickLow.Visibility = Visibility.Collapsed;
                _railTickUp.Visibility = Visibility.Collapsed;
            }

            // 绿=充电中，红=低电量(<=20%)，蓝/中性=正常
            Brush fill = (pct <= 20)
                ? (Brush)Resources["CriticalBrush"]
                : (_host.LastPower.IsCharging ? (Brush)Resources["GreenBrush"] : (Brush)Resources["AccentBrush"]);
            _railFill.Width = (pct == 0) ? 0 : Math.Max(4, w * (pct / 100.0));
            _railFill.Background = fill;
            Canvas.SetLeft(_railFill, 0);
            Canvas.SetTop(_railFill, barY);

            bool shouldPulse = (_host.LastPower.IsCharging && IsVisible);
            if (shouldPulse && !_railPulseActive)
            {
                _railPulseActive = true;
                _railFill.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.58, TimeSpan.FromMilliseconds(950))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
            }
            else if (!shouldPulse && _railPulseActive)
            {
                _railPulseActive = false;
                _railFill.BeginAnimation(OpacityProperty, null);
                _railFill.Opacity = 1.0;
            }
        }
    }
}
