using System;
using System.Collections.Generic;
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
    /// MagicHub — Windows 11 原生 Fluent 2 托盘硬件面板。
    /// 圆角规范：严格 8 / 6 / 4 / 2 整数 DIP 同心（外框 8px 对齐 DWM DWMWCP_ROUND=2，
    /// 容器/凹槽 6px + 内边距 2px → 内键/滑块 4px）。
    /// 信息组织：处理器四要素同框、电池与充电协议完整呈现、全部文案使用规范中文与标准单位。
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

        private bool _forceClosing;
        private bool _suppressUi;
        private DateTime _ignoreDeactivateUntil = DateTime.MinValue;
        private double _anchorBottomDip;
        private double _anchorRightDip;
        private bool _hasAnchor;
        private bool _isDarkTheme = true;

        private int _currentView = VIEW_MAIN;
        private int _activeDomain = 0; // 0=处理器, 1=温度与风扇, 2=内存与磁盘, 3=网络
        private int _lastDomIndex = -1;
        private int _lastKbdIndex = -1;

        public DateTime LastDeactivateUtc { get; private set; }

        private int _customLower = 60;
        private int _customUpper = 80;

        private Border _rootBorder;
        private Grid _viewHost;
        private FrameworkElement _mainView;
        private FrameworkElement _monitorView;
        private FrameworkElement _settingsView;

        // --- View 1: 主面板 ---
        private Button _btnCpuCard;
        private Ellipse _dotModeStatus;
        private Canvas _cpuSparkCanvas;
        private TextBlock _txtCpuLoad, _txtCpuFreq, _txtCpuTemp, _txtCpuWatts;

        private TextBlock _txtBatPct;
        private Border _flowBadgeBorder;
        private TextBlock _txtFlowBadge;
        private TextBlock _txtBatRightMeta;
        private Canvas _batRailCanvas;
        private TextBlock _txtChargeRangeCaption;
        private TextBlock _txtBatHealthShort;

        private Button _chipEco, _chipBal, _chipTurbo;
        private TextBlock _lblChipEco, _subChipEco, _lblChipBal, _subChipBal, _lblChipTurbo, _subChipTurbo;

        private Button _chipAdaptive, _chipFull, _chipProtect;
        private TextBlock _lblChipAdaptive, _subChipAdaptive, _lblChipFull, _subChipFull, _lblChipProtect, _subChipProtect;

        private Button _tileMic, _tileAwake, _tileHz, _tileAudio;
        private TextBlock _icoMic, _subMic;
        private TextBlock _icoAwake, _subAwake;
        private TextBlock _icoHz, _subHz;
        private TextBlock _icoAudio, _subAudio;
        private Ellipse _ledMic, _ledAwake, _ledHz;
        private Border _pipA1, _pipA2, _pipA3, _pipA4;

        private Button _btnFooterTicker;
        private TextBlock _txtFooterSpec;

        // --- View 2: 监控 ---
        private Grid _domTrackGrid;
        private TranslateTransform _domSliderTx;
        private Button _domBtnCpu, _domBtnTherm, _domBtnStore, _domBtnNet;
        private TextBlock _lblDomCpu, _lblDomTherm, _lblDomStore, _lblDomNet;

        private Canvas _graphCanvas;
        private TextBlock _txtGraphScale, _txtGraphNow;
        private Ellipse _graphDotPrimary;

        private TextBlock _mLbl1, _mVal1, _mLbl2, _mVal2, _mLbl3, _mVal3, _mLbl4, _mVal4;

        private TextBlock _pPortVal, _pLimitVal, _pBatElecVal, _pPowerLimitVal;
        private TextBlock _insCpuT, _insBoardLbl, _insBoardT, _insSocT, _insMemT, _insChgT, _insPalmT, _insBatT, _insFans, _insGpuInfo;
        private TextBlock _txtBatHealthFull;

        // --- View 3: 设置 ---
        private Grid _kbdTrackGrid;
        private TranslateTransform _kbdSliderTx;
        private Button _btnKbd0, _btnKbd1, _btnKbd2;
        private TextBlock _lblKbd0, _lblKbd1, _lblKbd2;
        private CheckBox _chkFnLock, _chkAutoStart, _chkMeetingAuto;
        private Button _btnKbdTimeout;
        private Slider _meetTargetSlider;
        private TextBlock _txtMeetTargetPct, _txtCustomLower, _txtCustomUpper, _txtScheduleRule;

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
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    if (_currentView != VIEW_MAIN) SwitchView(VIEW_MAIN);
                    else HideFlyout();
                }
            };
            Closing += OnWindowClosing;

            _host.StateUpdated += OnHostStateUpdated;

            _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _liveTimer.Tick += delegate { if (IsVisible) _host.RefreshTelemetryOnlyAsync(); };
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
            _lastDomIndex = -1;
            _lastKbdIndex = -1;
            RenderFromHostSnapshot();
        }

        public void ApplyThemeResources(bool dark)
        {
            _isDarkTheme = dark;

            Color signalBlue  = dark ? Color.FromRgb(96, 165, 250)  : Color.FromRgb(37, 99, 235);
            Color signalEco   = dark ? Color.FromRgb(52, 211, 153)  : Color.FromRgb(5, 150, 105);
            Color signalTurbo = dark ? Color.FromRgb(251, 146, 60)  : Color.FromRgb(217, 119, 6);
            Color signalWarn  = dark ? Color.FromRgb(250, 204, 21)  : Color.FromRgb(180, 83, 9);
            Color signalCrit  = dark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38);

            Resources["AccentColor"]     = signalBlue;
            Resources["EcoColor"]        = signalEco;
            Resources["TurboColor"]      = signalTurbo;
            Resources["AccentBrush"]     = new SolidColorBrush(signalBlue);
            Resources["PrimaryBtnBrush"] = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            Resources["EcoBrush"]        = new SolidColorBrush(signalEco);
            Resources["TurboBrush"]      = new SolidColorBrush(signalTurbo);
            Resources["WarnBrush"]       = new SolidColorBrush(signalWarn);
            Resources["CriticalBrush"]   = new SolidColorBrush(signalCrit);

            if (dark)
            {
                Resources["SurfaceBrush"]        = new SolidColorBrush(Color.FromArgb(228, 22, 24, 29));
                Resources["SurfaceStrokeBrush"]  = MakeVerticalBorder(Color.FromArgb(38, 255, 255, 255), Color.FromArgb(16, 255, 255, 255));
                Resources["CardBgBrush"]         = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));
                Resources["CardStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                Resources["WellBgBrush"]         = new SolidColorBrush(Color.FromArgb(72, 0, 0, 0));
                Resources["GraphBgBrush"]        = new SolidColorBrush(Color.FromArgb(52, 0, 0, 0));
                Resources["GraphGridBrush"]      = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));

                Resources["ChipEcoBgBrush"]      = new SolidColorBrush(Color.FromArgb(36, signalEco.R, signalEco.G, signalEco.B));
                Resources["ChipEcoRimBrush"]     = new SolidColorBrush(Color.FromArgb(115, signalEco.R, signalEco.G, signalEco.B));
                Resources["ChipBalBgBrush"]      = new SolidColorBrush(Color.FromArgb(34, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipBalRimBrush"]     = new SolidColorBrush(Color.FromArgb(115, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipTurboBgBrush"]    = new SolidColorBrush(Color.FromArgb(36, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["ChipTurboRimBrush"]   = new SolidColorBrush(Color.FromArgb(115, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["ChipChgOnBgBrush"]    = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
                Resources["ChipChgOnRimBrush"]   = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));

                Resources["TileIdleBgBrush"]     = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255));
                Resources["TileIdleStrokeBrush"] = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["TileHoverBgBrush"]    = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                Resources["TileOnBgBrush"]       = new SolidColorBrush(Color.FromArgb(26, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileOnStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(92, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]     = new SolidColorBrush(Color.FromArgb(34, 239, 68, 68));
                Resources["TileCritStrokeBrush"] = new SolidColorBrush(Color.FromArgb(115, 248, 113, 113));

                Resources["SegPillBgBrush"]      = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
                Resources["SegPillRimBrush"]     = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
                Resources["DividerBrush"]        = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["TrackBgBrush"]        = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
                Resources["EcBandBrush"]         = new SolidColorBrush(Color.FromArgb(50, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]         = new SolidColorBrush(Color.FromArgb(225, 248, 250, 252));

                Resources["FlowNeutralBg"]       = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                Resources["FlowChgBg"]           = new SolidColorBrush(Color.FromArgb(34, 52, 211, 153));
                Resources["FlowDisBg"]           = new SolidColorBrush(Color.FromArgb(34, 251, 146, 60));

                Resources["TextPrimaryBrush"]    = new SolidColorBrush(Color.FromRgb(245, 247, 250));
                Resources["TextSecondaryBrush"]  = new SolidColorBrush(Color.FromRgb(182, 190, 204));
                Resources["TextMutedBrush"]      = new SolidColorBrush(Color.FromRgb(126, 134, 150));
                Resources["IconOffBrush"]        = new SolidColorBrush(Color.FromRgb(154, 162, 178));
                Resources["LedOffBrush"]         = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255));
                Resources["ThumbOuterBrush"]     = new SolidColorBrush(Color.FromRgb(56, 60, 68));
                Resources["ThumbBorderBrush"]    = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255));
                Resources["ToggleOffBorder"]     = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255));
                Resources["ToggleOffKnob"]       = new SolidColorBrush(Color.FromRgb(196, 202, 214));
            }
            else
            {
                Resources["SurfaceBrush"]        = new SolidColorBrush(Color.FromArgb(238, 242, 244, 247));
                Resources["SurfaceStrokeBrush"]  = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42));
                Resources["CardBgBrush"]         = new SolidColorBrush(Color.FromArgb(205, 255, 255, 255));
                Resources["CardStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(18, 15, 23, 42));
                Resources["WellBgBrush"]         = new SolidColorBrush(Color.FromArgb(18, 15, 23, 42));
                Resources["GraphBgBrush"]        = new SolidColorBrush(Color.FromArgb(215, 250, 251, 253));
                Resources["GraphGridBrush"]      = new SolidColorBrush(Color.FromArgb(14, 15, 23, 42));

                Resources["ChipEcoBgBrush"]      = new SolidColorBrush(Color.FromArgb(28, signalEco.R, signalEco.G, signalEco.B));
                Resources["ChipEcoRimBrush"]     = new SolidColorBrush(Color.FromArgb(92, signalEco.R, signalEco.G, signalEco.B));
                Resources["ChipBalBgBrush"]      = new SolidColorBrush(Color.FromArgb(24, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipBalRimBrush"]     = new SolidColorBrush(Color.FromArgb(92, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["ChipTurboBgBrush"]    = new SolidColorBrush(Color.FromArgb(28, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["ChipTurboRimBrush"]   = new SolidColorBrush(Color.FromArgb(92, signalTurbo.R, signalTurbo.G, signalTurbo.B));
                Resources["ChipChgOnBgBrush"]    = new SolidColorBrush(Colors.White);
                Resources["ChipChgOnRimBrush"]   = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42));

                Resources["TileIdleBgBrush"]     = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
                Resources["TileIdleStrokeBrush"] = new SolidColorBrush(Color.FromArgb(18, 15, 23, 42));
                Resources["TileHoverBgBrush"]    = new SolidColorBrush(Colors.White);
                Resources["TileOnBgBrush"]       = new SolidColorBrush(Color.FromArgb(22, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileOnStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(88, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]     = new SolidColorBrush(Color.FromArgb(24, 220, 38, 38));
                Resources["TileCritStrokeBrush"] = new SolidColorBrush(Color.FromArgb(95, 220, 38, 38));

                Resources["SegPillBgBrush"]      = new SolidColorBrush(Colors.White);
                Resources["SegPillRimBrush"]     = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42));
                Resources["DividerBrush"]        = new SolidColorBrush(Color.FromArgb(16, 15, 23, 42));
                Resources["TrackBgBrush"]        = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42));
                Resources["EcBandBrush"]         = new SolidColorBrush(Color.FromArgb(36, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]         = new SolidColorBrush(Color.FromArgb(195, 15, 23, 42));

                Resources["FlowNeutralBg"]       = new SolidColorBrush(Color.FromArgb(14, 15, 23, 42));
                Resources["FlowChgBg"]           = new SolidColorBrush(Color.FromArgb(28, 5, 150, 105));
                Resources["FlowDisBg"]           = new SolidColorBrush(Color.FromArgb(28, 217, 119, 6));

                Resources["TextPrimaryBrush"]    = new SolidColorBrush(Color.FromRgb(15, 23, 42));
                Resources["TextSecondaryBrush"]  = new SolidColorBrush(Color.FromRgb(64, 76, 94));
                Resources["TextMutedBrush"]      = new SolidColorBrush(Color.FromRgb(112, 124, 142));
                Resources["IconOffBrush"]        = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                Resources["LedOffBrush"]         = new SolidColorBrush(Color.FromArgb(36, 15, 23, 42));
                Resources["ThumbOuterBrush"]     = new SolidColorBrush(Colors.White);
                Resources["ThumbBorderBrush"]    = new SolidColorBrush(Color.FromArgb(32, 15, 23, 42));
                Resources["ToggleOffBorder"]     = new SolidColorBrush(Color.FromArgb(105, 15, 23, 42));
                Resources["ToggleOffKnob"]       = new SolidColorBrush(Color.FromRgb(100, 116, 139));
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

    <Style x:Key='GhostIconBtn' TargetType='Button'>
      <Setter Property='Width' Value='28'/>
      <Setter Property='Height' Value='28'/>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='Foreground' Value='{DynamicResource TextSecondaryBrush}'/>
      <Setter Property='BorderThickness' Value='0'/>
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

    <Style x:Key='CardLinkBtn' TargetType='Button'>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='VerticalContentAlignment' Value='Stretch'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <ContentPresenter/>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='SlideSlotBtn' TargetType='Button'>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='BorderThickness' Value='0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border Background='Transparent'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='ChipKeyBtn' TargetType='Button'>
      <Setter Property='Height' Value='42'/>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='BorderBrush' Value='Transparent'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' RenderTransformOrigin='0.5,0.5'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.88'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='RenderTransform'>
                  <Setter.Value><ScaleTransform ScaleX='0.95' ScaleY='0.95'/></Setter.Value>
                </Setter>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='HotStripBtn' TargetType='Button'>
      <Setter Property='Height' Value='52'/>
      <Setter Property='Background' Value='{DynamicResource TileIdleBgBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource TileIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='4,5' RenderTransformOrigin='0.5,0.5'>
              <ContentPresenter HorizontalAlignment='Stretch' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.9'/>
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
      <Setter Property='Height' Value='26'/>
      <Setter Property='Padding' Value='10,0'/>
      <Setter Property='Background' Value='{DynamicResource TileIdleBgBrush}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource TileIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='FontSize' Value='11.5'/>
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
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='PrimaryPillBtn' TargetType='Button' BasedOn='{StaticResource StdPillBtn}'>
      <Setter Property='Background' Value='{DynamicResource PrimaryBtnBrush}'/>
      <Setter Property='Foreground' Value='White'/>
      <Setter Property='BorderBrush' Value='Transparent'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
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
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='CheckBox'>
            <Grid Background='Transparent'>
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
            <ControlTemplate.Triggers>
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
      <Setter Property='Height' Value='22'/>
      <Setter Property='IsMoveToPointEnabled' Value='True'/>
      <Setter Property='IsSnapToTickEnabled' Value='True'/>
      <Setter Property='TickFrequency' Value='5'/>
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

    <!-- ==================== 视图 1：主面板（按硬件域清晰分组，规范中文） ==================== -->
    <StackPanel x:Name='MainView'>

      <!-- 1. 处理器区块：负载、频率、温度、功耗四要素同框 + 单线负载走势 -->
      <Button x:Name='BtnCpuCard' Style='{StaticResource CardLinkBtn}' Margin='14,14,14,10' ToolTip='点击查看全部监控与传感器'>
        <Border CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10,12,10'>
          <StackPanel>
            <Grid Margin='0,0,0,8'>
              <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
                <Ellipse x:Name='DotModeStatus' Width='6' Height='6' Fill='{DynamicResource AccentBrush}' VerticalAlignment='Center' Margin='0,0,7,0'/>
                <TextBlock Text='处理器' FontSize='11.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
              </StackPanel>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE76C;' FontSize='8' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
            </Grid>

            <UniformGrid Columns='4' Margin='0,0,0,8'>
              <StackPanel>
                <TextBlock Text='负载' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
                <TextBlock x:Name='TxtCpuLoad' Text='--%' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,2,0,0'/>
              </StackPanel>
              <StackPanel>
                <TextBlock Text='频率' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
                <TextBlock x:Name='TxtCpuFreq' Text='-- GHz' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,2,0,0'/>
              </StackPanel>
              <StackPanel>
                <TextBlock Text='温度' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
                <TextBlock x:Name='TxtCpuTemp' Text='-- °C' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,2,0,0'/>
              </StackPanel>
              <StackPanel HorizontalAlignment='Right'>
                <TextBlock Text='功耗' FontSize='10' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
                <TextBlock x:Name='TxtCpuWatts' Text='-- W' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right' Margin='0,2,0,0'/>
              </StackPanel>
            </UniformGrid>

            <Border CornerRadius='4' Background='{DynamicResource GraphBgBrush}'>
              <Canvas x:Name='CpuSparkCanvas' Height='34' ClipToBounds='True'/>
            </Border>
          </StackPanel>
        </Border>
      </Button>

      <!-- 2. 电池与供电区块：电量、充放电状态、充电协议、充电范围 -->
      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10,12,9'>
        <StackPanel>
          <Grid>
            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
              <TextBlock x:Name='TxtBatPct' Text='--%' FontSize='22' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='0,-2,0,0'/>
              <Border x:Name='FlowBadgeBorder' CornerRadius='4' Background='{DynamicResource FlowNeutralBg}' Padding='6,2' Margin='8,0,0,0' VerticalAlignment='Center'>
                <TextBlock x:Name='TxtFlowBadge' Text='已停充' FontSize='10.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}'/>
              </Border>
            </StackPanel>
            <TextBlock x:Name='TxtBatRightMeta' Text='' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
          </Grid>

          <Canvas x:Name='BatRailCanvas' Height='10' Margin='0,8,0,6' ClipToBounds='True'/>

          <Grid>
            <TextBlock x:Name='TxtChargeRangeCaption' Text='充电范围 --' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Left'/>
            <TextBlock x:Name='TxtBatHealthShort' Text='' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
          </Grid>
        </StackPanel>
      </Border>

      <!-- 3. 并排双组硬件选择键：性能模式 | 充电模式（带实际数值，无生造词） -->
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
              <Button x:Name='ChipEco' Style='{StaticResource ChipKeyBtn}'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipEco' Text='省电' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipEco' Text='2.4 GHz' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipBal' Style='{StaticResource ChipKeyBtn}'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipBal' Text='平衡' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipBal' Text='35 W' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipTurbo' Style='{StaticResource ChipKeyBtn}'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipTurbo' Text='高性能' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipTurbo' Text='50 W' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
            </UniformGrid>
          </Border>
        </StackPanel>

        <StackPanel Grid.Column='2'>
          <TextBlock Text='充电模式' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' Margin='2,0,0,4'/>
          <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
            <UniformGrid Columns='3'>
              <Button x:Name='ChipAdaptive' Style='{StaticResource ChipKeyBtn}'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipAdaptive' Text='自适应' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipAdaptive' Text='78–85%' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipFull' Style='{StaticResource ChipKeyBtn}'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipFull' Text='充满' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipFull' Text='100%' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
              <Button x:Name='ChipProtect' Style='{StaticResource ChipKeyBtn}'>
                <StackPanel HorizontalAlignment='Center'>
                  <TextBlock x:Name='LblChipProtect' Text='长寿' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
                  <TextBlock x:Name='SubChipProtect' Text='40–70%' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center' Margin='0,1,0,0'/>
                </StackPanel>
              </Button>
            </UniformGrid>
          </Border>
        </StackPanel>
      </Grid>

      <!-- 4. 底部 4 列高频开关（紧贴托盘点击位置，完整名称 + 清晰状态） -->
      <UniformGrid Columns='4' Margin='11,0,11,10'>
        <Button x:Name='TileMic' Style='{StaticResource HotStripBtn}' Margin='3,0'>
          <StackPanel HorizontalAlignment='Center'>
            <Grid HorizontalAlignment='Center' Margin='0,0,0,3'>
              <TextBlock x:Name='IcoMic' FontFamily='{StaticResource IconFont}' Text='&#xE720;' FontSize='14' Foreground='{DynamicResource IconOffBrush}'/>
              <Ellipse x:Name='LedMic' Width='4' Height='4' Fill='{DynamicResource LedOffBrush}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,-1,-6,0'/>
            </Grid>
            <TextBlock Text='麦克风' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center'/>
            <TextBlock x:Name='SubMic' Text='开启' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
          </StackPanel>
        </Button>

        <Button x:Name='TileAwake' Style='{StaticResource HotStripBtn}' Margin='3,0'>
          <StackPanel HorizontalAlignment='Center'>
            <Grid HorizontalAlignment='Center' Margin='0,0,0,3'>
              <TextBlock x:Name='IcoAwake' FontFamily='{StaticResource IconFont}' Text='&#xEC32;' FontSize='14' Foreground='{DynamicResource IconOffBrush}'/>
              <Ellipse x:Name='LedAwake' Width='4' Height='4' Fill='{DynamicResource LedOffBrush}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,-1,-6,0'/>
            </Grid>
            <TextBlock Text='保持亮屏' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center'/>
            <TextBlock x:Name='SubAwake' Text='关闭' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
          </StackPanel>
        </Button>

        <Button x:Name='TileHz' Style='{StaticResource HotStripBtn}' Margin='3,0'>
          <StackPanel HorizontalAlignment='Center'>
            <Grid HorizontalAlignment='Center' Margin='0,0,0,3'>
              <TextBlock x:Name='IcoHz' FontFamily='{StaticResource IconFont}' Text='&#xE7F4;' FontSize='14' Foreground='{DynamicResource IconOffBrush}'/>
              <Ellipse x:Name='LedHz' Width='4' Height='4' Fill='{DynamicResource LedOffBrush}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,-1,-6,0'/>
            </Grid>
            <TextBlock Text='刷新率' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center'/>
            <TextBlock x:Name='SubHz' Text='144 Hz' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Center'/>
          </StackPanel>
        </Button>

        <Button x:Name='TileAudio' Style='{StaticResource HotStripBtn}' Margin='3,0'>
          <StackPanel HorizontalAlignment='Center'>
            <TextBlock x:Name='IcoAudio' FontFamily='{StaticResource IconFont}' Text='&#xE7F6;' FontSize='14' Foreground='{DynamicResource AccentBrush}' HorizontalAlignment='Center' Margin='0,0,0,2'/>
            <TextBlock x:Name='SubAudio' Text='智能音效' FontSize='10.5' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center'/>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' Margin='0,3,0,0'>
              <Border x:Name='PipA1' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource AccentBrush}' Margin='1,0'/>
              <Border x:Name='PipA2' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='1,0'/>
              <Border x:Name='PipA3' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='1,0'/>
              <Border x:Name='PipA4' Width='5' Height='2' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='1,0'/>
            </StackPanel>
          </StackPanel>
        </Button>
      </UniformGrid>

      <!-- 5. 极简底栏：内存 / C 盘概览 + 监控 / 刷新 / 设置 -->
      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='14,0'/>
      <Grid Margin='14,6,10,7'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnFooterTicker' Grid.Column='0' Style='{StaticResource CardLinkBtn}' VerticalAlignment='Center' ToolTip='查看完整硬件监控'>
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

    <!-- ==================== 视图 2：更多 → 监控（全部详细技术参数） ==================== -->
    <StackPanel x:Name='MonitorView' Visibility='Collapsed'>
      <Grid Margin='10,10,10,10'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto'/>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnMonBack' Grid.Column='0' Style='{StaticResource GhostIconBtn}' ToolTip='返回'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72B;' FontSize='12'/>
        </Button>
        <Border Grid.Column='1' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2' Width='148' HorizontalAlignment='Center' VerticalAlignment='Center'>
          <UniformGrid Columns='2' Height='24'>
            <Border CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
              <TextBlock Text='监控' FontSize='11.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <Button x:Name='BtnMonToSet' Style='{StaticResource SlideSlotBtn}'>
              <TextBlock Text='设置' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
          </UniformGrid>
        </Border>
        <Button x:Name='BtnMonRefresh' Grid.Column='2' Style='{StaticResource GhostIconBtn}' ToolTip='刷新'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72C;' FontSize='12'/>
        </Button>
      </Grid>

      <!-- 四大硬件分类 Tabs -->
      <Border Margin='14,0,14,9' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
        <Grid x:Name='DomTrackGrid' Height='26'>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
          </Grid.ColumnDefinitions>
          <Border Grid.Column='0' CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
            <Border.RenderTransform>
              <TranslateTransform x:Name='DomSliderTx' X='0'/>
            </Border.RenderTransform>
          </Border>
          <Button x:Name='DomBtnCpu' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomCpu' Text='处理器' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='DomBtnTherm' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomTherm' Text='温度与风扇' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='DomBtnStore' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomStore' Text='内存与磁盘' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='DomBtnNet' Grid.Column='3' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomNet' Text='网络' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
        </Grid>
      </Border>

      <!-- 单线 60 秒趋势图（每页只画一条明确指标，不混量纲） -->
      <Border Margin='14,0,14,9' CornerRadius='6' Background='{DynamicResource GraphBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1'>
        <Grid Height='76'>
          <Canvas x:Name='GraphCanvas' ClipToBounds='True'/>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='8,5,0,0' IsHitTestVisible='False'>
            <Ellipse x:Name='GraphDotPrimary' Width='5' Height='5' Fill='{DynamicResource AccentBrush}' VerticalAlignment='Center' Margin='0,0,5,0'/>
            <TextBlock x:Name='TxtGraphScale' Text='处理器负载 · 60 秒' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
          </StackPanel>
          <TextBlock x:Name='TxtGraphNow' Text='--' FontSize='10' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,5,8,0' IsHitTestVisible='False'/>
        </Grid>
      </Border>

      <!-- 选中分类 2×2 指标 -->
      <Border Margin='14,0,14,9' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,9'>
        <UniformGrid Columns='2'>
          <StackPanel Margin='0,0,6,7'>
            <TextBlock x:Name='MLbl1' Text='负载' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal1' Text='--' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
          <StackPanel Margin='6,0,0,7'>
            <TextBlock x:Name='MLbl2' Text='功耗' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal2' Text='--' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
          <StackPanel Margin='0,0,6,0'>
            <TextBlock x:Name='MLbl3' Text='频率' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal3' Text='--' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
          <StackPanel Margin='6,0,0,0'>
            <TextBlock x:Name='MLbl4' Text='持续功耗上限' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal4' Text='--' FontSize='14.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
        </UniformGrid>
      </Border>

      <!-- 供电与充电协议卡片（完整保留，物理含义明确） -->
      <Border Margin='14,0,14,9' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,9'>
        <StackPanel>
          <TextBlock Text='供电与充电协议' FontSize='10.5' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,7'/>
          <UniformGrid Columns='2'>
            <StackPanel Margin='0,0,6,6'>
              <TextBlock Text='充电接口' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='PPortVal' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' TextTrimming='CharacterEllipsis'/>
            </StackPanel>
            <StackPanel Margin='6,0,0,6'>
              <TextBlock Text='适配器上限' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='PLimitVal' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='0,0,6,0'>
              <TextBlock Text='电池电压与电流' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='PBatElecVal' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='6,0,0,0'>
              <TextBlock Text='当前供电状态' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='PPowerLimitVal' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
          </UniformGrid>
        </StackPanel>
      </Border>

      <!-- 主板温度、风扇与核显 -->
      <Border Margin='14,0,14,9' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,9'>
        <StackPanel>
          <TextBlock Text='主板传感器与核显' FontSize='10.5' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' Margin='0,0,0,7'/>
          <UniformGrid Columns='3'>
            <StackPanel Margin='0,0,4,6'>
              <TextBlock Text='处理器' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsCpuT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,6'>
              <TextBlock x:Name='InsBoardLbl' Text='主板' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsBoardT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,6'>
              <TextBlock Text='供电模块' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsSocT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='0,0,4,6'>
              <TextBlock Text='内存' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsMemT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,6'>
              <TextBlock Text='充电芯片' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsChgT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,6'>
              <TextBlock Text='掌托' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsPalmT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='0,0,4,0'>
              <TextBlock Text='电池温度' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsBatT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,0'>
              <TextBlock Text='双风扇转速' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsFans' Text='--' FontSize='11' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,0'>
              <TextBlock Text='核显与显存' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsGpuInfo' Text='--' FontSize='11' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
          </UniformGrid>
        </StackPanel>
      </Border>

      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='16,0'/>
      <TextBlock x:Name='TxtBatHealthFull' Text='--' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='16,7,16,9' TextTrimming='CharacterEllipsis'/>
    </StackPanel>

    <!-- ==================== 视图 3：更多 → 设置 ==================== -->
    <StackPanel x:Name='SettingsView' Visibility='Collapsed'>
      <Grid Margin='10,10,10,10'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto'/>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnBack' Grid.Column='0' Style='{StaticResource GhostIconBtn}' ToolTip='返回'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72B;' FontSize='12'/>
        </Button>
        <Border Grid.Column='1' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2' Width='148' HorizontalAlignment='Center' VerticalAlignment='Center'>
          <UniformGrid Columns='2' Height='24'>
            <Button x:Name='BtnSetToMon' Style='{StaticResource SlideSlotBtn}'>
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

      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <Grid Margin='0,0,0,9'>
            <TextBlock Text='键盘背光' FontSize='12' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2' Width='132' HorizontalAlignment='Right'>
              <Grid x:Name='KbdTrackGrid' Height='22'>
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
          <Grid Margin='0,0,0,9'>
            <TextBlock Text='背光自动熄灭' FontSize='12' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Button x:Name='BtnKbdTimeout' Style='{StaticResource StdPillBtn}' Content='15 秒' MinWidth='64' Height='24' HorizontalAlignment='Right'/>
          </Grid>
          <CheckBox x:Name='ChkFnLock' Style='{StaticResource Win11Switch}' Content='Fn 键锁（优先 F1–F12）'/>
          <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='0,10,0,10'/>
          <Grid>
            <TextBlock Text='Nahimic 音效面板' FontSize='12' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Button x:Name='BtnNahimic' Style='{StaticResource StdPillBtn}' Content='打开' MinWidth='64' Height='24' HorizontalAlignment='Right'/>
          </Grid>
        </StackPanel>
      </Border>

      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <CheckBox x:Name='ChkAutoStart' Style='{StaticResource Win11Switch}' Content='开机自动启动' Margin='0,0,0,10'/>
          <CheckBox x:Name='ChkMeetingAuto' Style='{StaticResource Win11Switch}' Content='拔电自动省电（72 Hz · 平衡 · 降低亮度）' Margin='0,0,0,8'/>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='Auto'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='36'/>
            </Grid.ColumnDefinitions>
            <TextBlock Grid.Column='0' Text='拔电目标亮度' FontSize='11.5' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='0,0,10,0'/>
            <Slider x:Name='MeetTargetSlider' Grid.Column='1' Style='{StaticResource Win11Slider}' Minimum='25' Maximum='75' Value='50'/>
            <TextBlock x:Name='TxtMeetTargetPct' Grid.Column='2' Text='50%' FontSize='11.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' HorizontalAlignment='Right'/>
          </Grid>
        </StackPanel>
      </Border>

      <Border Margin='14,0,14,12' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <Grid Margin='0,0,0,8'>
            <TextBlock Text='自定义充电范围' FontSize='12' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Button x:Name='BtnApplyCustom' Style='{StaticResource PrimaryPillBtn}' Content='应用' Height='24' Padding='12,0' HorizontalAlignment='Right'/>
          </Grid>
          <UniformGrid Columns='2'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Left'>
              <TextBlock Text='开始' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
              <Button x:Name='BtnLowMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='8,0' Height='24'/>
              <TextBlock x:Name='TxtCustomLower' Text='60%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='34' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <Button x:Name='BtnLowPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='8,0' Height='24'/>
            </StackPanel>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
              <TextBlock Text='停止' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
              <Button x:Name='BtnUpMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='8,0' Height='24'/>
              <TextBlock x:Name='TxtCustomUpper' Text='80%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='36' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <Button x:Name='BtnUpPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='8,0' Height='24'/>
            </StackPanel>
          </UniformGrid>
          <TextBlock x:Name='TxtScheduleRule' Text='自适应：工作日 07:30–18:00 为 78%–85%，其余时间 40%–70%' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,8,0,0'/>
        </StackPanel>
      </Border>

      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='16,0'/>
      <Grid Margin='16,7,14,9'>
        <TextBlock Text='MagicHub · BIOS 2.12' FontSize='11' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
        <Button x:Name='BtnExit' Style='{StaticResource DangerPillBtn}' Content='退出' Height='24' Padding='12,0' HorizontalAlignment='Right'/>
      </Grid>
    </StackPanel>
  </Grid>
</Border>";

            _rootBorder = (Border)XamlReader.Parse(xaml);
            Content = _rootBorder;

            _viewHost     = (Grid)_rootBorder.FindName("ViewHost");
            _mainView     = (FrameworkElement)_rootBorder.FindName("MainView");
            _monitorView  = (FrameworkElement)_rootBorder.FindName("MonitorView");
            _settingsView = (FrameworkElement)_rootBorder.FindName("SettingsView");

            _btnCpuCard     = (Button)_rootBorder.FindName("BtnCpuCard");
            _dotModeStatus  = (Ellipse)_rootBorder.FindName("DotModeStatus");
            _cpuSparkCanvas = (Canvas)_rootBorder.FindName("CpuSparkCanvas");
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

            _chipEco      = (Button)_rootBorder.FindName("ChipEco");
            _chipBal      = (Button)_rootBorder.FindName("ChipBal");
            _chipTurbo    = (Button)_rootBorder.FindName("ChipTurbo");
            _lblChipEco   = (TextBlock)_rootBorder.FindName("LblChipEco");
            _subChipEco   = (TextBlock)_rootBorder.FindName("SubChipEco");
            _lblChipBal   = (TextBlock)_rootBorder.FindName("LblChipBal");
            _subChipBal   = (TextBlock)_rootBorder.FindName("SubChipBal");
            _lblChipTurbo = (TextBlock)_rootBorder.FindName("LblChipTurbo");
            _subChipTurbo = (TextBlock)_rootBorder.FindName("SubChipTurbo");

            _chipAdaptive    = (Button)_rootBorder.FindName("ChipAdaptive");
            _chipFull        = (Button)_rootBorder.FindName("ChipFull");
            _chipProtect     = (Button)_rootBorder.FindName("ChipProtect");
            _lblChipAdaptive = (TextBlock)_rootBorder.FindName("LblChipAdaptive");
            _subChipAdaptive = (TextBlock)_rootBorder.FindName("SubChipAdaptive");
            _lblChipFull     = (TextBlock)_rootBorder.FindName("LblChipFull");
            _subChipFull     = (TextBlock)_rootBorder.FindName("SubChipFull");
            _lblChipProtect  = (TextBlock)_rootBorder.FindName("LblChipProtect");
            _subChipProtect  = (TextBlock)_rootBorder.FindName("SubChipProtect");

            _tileMic   = (Button)_rootBorder.FindName("TileMic");
            _icoMic    = (TextBlock)_rootBorder.FindName("IcoMic");
            _subMic    = (TextBlock)_rootBorder.FindName("SubMic");
            _ledMic    = (Ellipse)_rootBorder.FindName("LedMic");

            _tileAwake = (Button)_rootBorder.FindName("TileAwake");
            _icoAwake  = (TextBlock)_rootBorder.FindName("IcoAwake");
            _subAwake  = (TextBlock)_rootBorder.FindName("SubAwake");
            _ledAwake  = (Ellipse)_rootBorder.FindName("LedAwake");

            _tileHz    = (Button)_rootBorder.FindName("TileHz");
            _icoHz     = (TextBlock)_rootBorder.FindName("IcoHz");
            _subHz     = (TextBlock)_rootBorder.FindName("SubHz");
            _ledHz     = (Ellipse)_rootBorder.FindName("LedHz");

            _tileAudio = (Button)_rootBorder.FindName("TileAudio");
            _icoAudio  = (TextBlock)_rootBorder.FindName("IcoAudio");
            _subAudio  = (TextBlock)_rootBorder.FindName("SubAudio");
            _pipA1     = (Border)_rootBorder.FindName("PipA1");
            _pipA2     = (Border)_rootBorder.FindName("PipA2");
            _pipA3     = (Border)_rootBorder.FindName("PipA3");
            _pipA4     = (Border)_rootBorder.FindName("PipA4");

            _btnFooterTicker = (Button)_rootBorder.FindName("BtnFooterTicker");
            _txtFooterSpec   = (TextBlock)_rootBorder.FindName("TxtFooterSpec");

            _domTrackGrid    = (Grid)_rootBorder.FindName("DomTrackGrid");
            _domSliderTx     = (TranslateTransform)_rootBorder.FindName("DomSliderTx");
            _domBtnCpu       = (Button)_rootBorder.FindName("DomBtnCpu");
            _domBtnTherm     = (Button)_rootBorder.FindName("DomBtnTherm");
            _domBtnStore     = (Button)_rootBorder.FindName("DomBtnStore");
            _domBtnNet       = (Button)_rootBorder.FindName("DomBtnNet");
            _lblDomCpu       = (TextBlock)_rootBorder.FindName("LblDomCpu");
            _lblDomTherm     = (TextBlock)_rootBorder.FindName("LblDomTherm");
            _lblDomStore     = (TextBlock)_rootBorder.FindName("LblDomStore");
            _lblDomNet       = (TextBlock)_rootBorder.FindName("LblDomNet");
            _graphCanvas     = (Canvas)_rootBorder.FindName("GraphCanvas");
            _txtGraphScale   = (TextBlock)_rootBorder.FindName("TxtGraphScale");
            _txtGraphNow     = (TextBlock)_rootBorder.FindName("TxtGraphNow");
            _graphDotPrimary = (Ellipse)_rootBorder.FindName("GraphDotPrimary");

            _mLbl1 = (TextBlock)_rootBorder.FindName("MLbl1"); _mVal1 = (TextBlock)_rootBorder.FindName("MVal1");
            _mLbl2 = (TextBlock)_rootBorder.FindName("MLbl2"); _mVal2 = (TextBlock)_rootBorder.FindName("MVal2");
            _mLbl3 = (TextBlock)_rootBorder.FindName("MLbl3"); _mVal3 = (TextBlock)_rootBorder.FindName("MVal3");
            _mLbl4 = (TextBlock)_rootBorder.FindName("MLbl4"); _mVal4 = (TextBlock)_rootBorder.FindName("MVal4");

            _pPortVal       = (TextBlock)_rootBorder.FindName("PPortVal");
            _pLimitVal      = (TextBlock)_rootBorder.FindName("PLimitVal");
            _pBatElecVal    = (TextBlock)_rootBorder.FindName("PBatElecVal");
            _pPowerLimitVal = (TextBlock)_rootBorder.FindName("PPowerLimitVal");

            _insCpuT          = (TextBlock)_rootBorder.FindName("InsCpuT");
            _insBoardLbl      = (TextBlock)_rootBorder.FindName("InsBoardLbl");
            _insBoardT        = (TextBlock)_rootBorder.FindName("InsBoardT");
            _insSocT          = (TextBlock)_rootBorder.FindName("InsSocT");
            _insMemT          = (TextBlock)_rootBorder.FindName("InsMemT");
            _insChgT          = (TextBlock)_rootBorder.FindName("InsChgT");
            _insPalmT         = (TextBlock)_rootBorder.FindName("InsPalmT");
            _insBatT          = (TextBlock)_rootBorder.FindName("InsBatT");
            _insFans          = (TextBlock)_rootBorder.FindName("InsFans");
            _insGpuInfo       = (TextBlock)_rootBorder.FindName("InsGpuInfo");
            _txtBatHealthFull = (TextBlock)_rootBorder.FindName("TxtBatHealthFull");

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
            _meetTargetSlider = (Slider)_rootBorder.FindName("MeetTargetSlider");
            _txtMeetTargetPct = (TextBlock)_rootBorder.FindName("TxtMeetTargetPct");
            _txtCustomLower   = (TextBlock)_rootBorder.FindName("TxtCustomLower");
            _txtCustomUpper   = (TextBlock)_rootBorder.FindName("TxtCustomUpper");
            _txtScheduleRule  = (TextBlock)_rootBorder.FindName("TxtScheduleRule");

            _batRailCanvas.SizeChanged  += delegate { RenderBatteryRail(); };
            _cpuSparkCanvas.SizeChanged += delegate { RenderCpuSpark(); };
            _graphCanvas.SizeChanged    += delegate { RenderGraph(); };
            _domTrackGrid.SizeChanged   += delegate { AnimateSegmentedPill(_domTrackGrid, _domSliderTx, 4, _activeDomain, false); };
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
            ((Button)_rootBorder.FindName("BtnNahimic")).Click      += delegate { HardwareControls.LaunchNahimic(); HideFlyout(); };
            ((Button)_rootBorder.FindName("BtnExit")).Click         += delegate { _host.ExitApplication(); };

            _chipEco.Click      += delegate { _host.SetPerfTierAsync(PerfTier.QuietMeeting); };
            _chipBal.Click      += delegate { _host.SetPerfTierAsync(PerfTier.BalancedOffice); };
            _chipTurbo.Click    += delegate { _host.SetPerfTierAsync(PerfTier.FullBoost); };
            _chipAdaptive.Click += delegate { if (SettingsStore.GetMode() != ChargeControlMode.Adaptive)  _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            _chipFull.Click     += delegate { if (SettingsStore.GetMode() != ChargeControlMode.FullOnce)  _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };
            _chipProtect.Click  += delegate { if (SettingsStore.GetMode() != ChargeControlMode.Protect70) _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };

            _tileMic.Click   += delegate { _host.ToggleMicMuteAsync(); };
            _tileAwake.Click += delegate { _host.ToggleKeepAwake(); };
            _tileHz.Click    += delegate { _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(700); _host.ToggleRefreshRateAsync(); };
            _tileAudio.Click += delegate { _host.CycleAudioModeAsync(); };

            _domBtnCpu.Click   += delegate { _activeDomain = 0; RenderFromHostSnapshot(); };
            _domBtnTherm.Click += delegate { _activeDomain = 1; RenderFromHostSnapshot(); };
            _domBtnStore.Click += delegate { _activeDomain = 2; RenderFromHostSnapshot(); };
            _domBtnNet.Click   += delegate { _activeDomain = 3; RenderFromHostSnapshot(); };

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
                        Dispatcher.BeginInvoke((Action)delegate { _txtScheduleRule.Text = target ? "已启用开机自动启动" : "已关闭开机自动启动"; });
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.BeginInvoke((Action)delegate
                        {
                            _chkAutoStart.IsChecked = !target;
                            _txtScheduleRule.Text = ex.Message;
                        });
                    }
                });
            };

            _meetTargetSlider.ValueChanged += delegate
            {
                if (_suppressUi) return;
                _txtMeetTargetPct.Text = ((int)Math.Round(_meetTargetSlider.Value)) + "%";
            };
            _meetTargetSlider.PreviewMouseUp += delegate
            {
                int v = ((int)Math.Round(_meetTargetSlider.Value / 5.0)) * 5;
                SettingsStore.SetMeetingBrightness(v);
            };

            ((Button)_rootBorder.FindName("BtnLowMinus")).Click += delegate { AdjustCustom(-5, 0); };
            ((Button)_rootBorder.FindName("BtnLowPlus")).Click  += delegate { AdjustCustom(5, 0); };
            ((Button)_rootBorder.FindName("BtnUpMinus")).Click  += delegate { AdjustCustom(0, -5); };
            ((Button)_rootBorder.FindName("BtnUpPlus")).Click   += delegate { AdjustCustom(0, 5); };
            ((Button)_rootBorder.FindName("BtnApplyCustom")).Click += delegate
            {
                SettingsStore.SaveCustomRange((byte)_customLower, (byte)_customUpper);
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
                _txtCustomLower.Text = cl + "%";
                _txtCustomUpper.Text = cu + "%";
            }
            finally { _suppressUi = false; }
        }

        public void OpenAtActiveTrayScreen()
        {
            SwitchView(VIEW_MAIN);
            _lastDomIndex = -1;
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
            _anchorRightDip  = waRight - margin;
            _anchorBottomDip = waBottom - margin;
            _hasAnchor = true;

            if (screen.WorkingArea.Top > screen.Bounds.Top)
            {
                Left = _anchorRightDip - Width;
                Top  = waTop + margin;
                _hasAnchor = false;
            }
            else
            {
                Left = Math.Max(waLeft + margin, _anchorRightDip - Width);
                Top  = Math.Max(waTop + margin, _anchorBottomDip - measuredH);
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
                Top = Math.Max(12, _anchorBottomDip - ActualHeight);
        }

        public void HideFlyout()
        {
            _liveTimer.Stop();
            Hide();
        }

        public void ForceClose()
        {
            _forceClosing = true;
            _host.StateUpdated -= OnHostStateUpdated;
            _liveTimer.Stop();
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
                TranslateTransform tt = new TranslateTransform(goingDeeper ? 10 : -10, 0);
                target.RenderTransform = tt;
                target.Opacity = 0;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(goingDeeper ? 10 : -10, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
                target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
            }

            if (view == VIEW_MAIN)
            {
                RenderCpuSpark();
                RenderBatteryRail();
            }
            else if (view == VIEW_MONITOR)
            {
                AnimateSegmentedPill(_domTrackGrid, _domSliderTx, 4, _activeDomain, false);
                RenderGraph();
            }
            else if (view == VIEW_SETTINGS)
            {
                AnimateSegmentedPill(_kbdTrackGrid, _kbdSliderTx, 3, ClampKbd(_host.KbdBacklightLevel), false);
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
        }

        private void OnHostStateUpdated()
        {
            if (IsVisible) RenderFromHostSnapshot();
        }

        private Color GetModeColor(int perfIdx)
        {
            if (perfIdx == 0) return (Color)Resources["EcoColor"];
            if (perfIdx == 2) return (Color)Resources["TurboColor"];
            return (Color)Resources["AccentColor"];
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

        private static string FormatAudioShort(NahimicAudioMode m)
        {
            switch (m)
            {
                case NahimicAudioMode.Smart:         return "智能音效";
                case NahimicAudioMode.Communication: return "人声增强";
                case NahimicAudioMode.Music:         return "音乐音效";
                case NahimicAudioMode.PureOff:       return "原始音频";
                default:                             return "音效不可用";
            }
        }

        private static string FormatTimeoutLabel(int sec)
        {
            if (sec <= 0) return "常亮";
            if (sec >= 60 && sec % 60 == 0) return (sec / 60) + " 分钟";
            return sec + " 秒";
        }

        private static string FormatProtocolText(HardwareTelemetry t)
        {
            if (!t.OnAc) return "未接电源";
            int capW = (t.PdContractWatts > 0) ? t.PdContractWatts : (int)Math.Round(t.AcInputWatts);
            if (t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1)
                return string.Format("USB-C {0} · {1:F0}V {2:F2}A ({3}W)", (t.PdPort > 0 ? t.PdPort.ToString() : ""), t.PdVolts, t.PdCurrentAmps, capW);
            if (t.PdVolts > 1.0 && capW > 5)
                return string.Format("USB-C · {0:F0}V ({1}W)", t.PdVolts, capW);
            if (t.PdVolts > 1.0)
                return string.Format("USB-C · {0:F0}V", t.PdVolts);
            if (capW > 5)
                return string.Format("协议上限 {0}W", capW);
            return "已接电源";
        }

        public void RenderFromHostSnapshot()
        {
            HardwareTelemetry t = _host.LastTelemetry;
            BatteryPowerStatus p = _host.LastPower;
            DisplayTopologyInfo d = _host.LastDisplay;

            Brush accent  = (Brush)Resources["AccentBrush"];
            Brush eco     = (Brush)Resources["EcoBrush"];
            Brush turbo   = (Brush)Resources["TurboBrush"];
            Brush warn    = (Brush)Resources["WarnBrush"];
            Brush pri     = (Brush)Resources["TextPrimaryBrush"];
            Brush sec     = (Brush)Resources["TextSecondaryBrush"];
            Brush mut     = (Brush)Resources["TextMutedBrush"];
            Brush ledOff  = (Brush)Resources["LedOffBrush"];

            int pIdx = (int)_host.CurrentPerfTier;
            Color modeCol = GetModeColor(pIdx);
            SolidColorBrush modeBrush = new SolidColorBrush(modeCol);
            modeBrush.Freeze();

            // 1. 处理器四要素（全部严格属于 CPU）
            _dotModeStatus.Fill = modeBrush;
            _txtCpuLoad.Text    = t.CpuLoadPct + "%";
            _txtCpuFreq.Text    = (t.CpuFreqGhz > 0) ? (t.CpuFreqGhz.ToString("F2") + " GHz") : "--";
            _txtCpuTemp.Text    = (t.CpuTempC > 0) ? (t.CpuTempC + " °C") : "--";
            _txtCpuWatts.Text   = (t.CpuPackageWatts > 0.1) ? (t.CpuPackageWatts.ToString("F1") + " W") : "--";
            RenderCpuSpark();

            // 2. 电池与供电协议
            int pct = p.Percent >= 0 ? p.Percent : t.BatteryPercent;
            _txtBatPct.Text = pct + "%";

            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowChgBg"];
                _txtFlowBadge.Foreground    = eco;
                _txtFlowBadge.Text          = (t.PowerWatts > 0.2) ? string.Format("充电中 +{0:F1} W", t.PowerWatts) : "充电中";
                _txtBatRightMeta.Text       = FormatProtocolText(t);
            }
            else if (t.FlowKind == PowerFlowKind.DcDischarging)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowDisBg"];
                _txtFlowBadge.Foreground    = turbo;
                double drawW = (t.SystemWatts > 0.2) ? t.SystemWatts : Math.Abs(t.PowerWatts);
                _txtFlowBadge.Text          = (drawW > 0.2) ? string.Format("使用电池 −{0:F1} W", drawW) : "使用电池";
                _txtBatRightMeta.Text       = !string.IsNullOrEmpty(t.EtaText) ? ("预计可用 " + t.EtaText) : "";
            }
            else
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowNeutralBg"];
                _txtFlowBadge.Foreground    = sec;
                _txtFlowBadge.Text          = "已停充";
                _txtBatRightMeta.Text       = FormatProtocolText(t);
            }

            if (!string.IsNullOrEmpty(_host.EcErrorText))
            {
                _txtChargeRangeCaption.Text = "需要管理员权限读取充电范围";
                _txtChargeRangeCaption.Foreground = warn;
            }
            else if (!string.IsNullOrEmpty(_host.StandbyAuditNote))
            {
                _txtChargeRangeCaption.Text = _host.StandbyAuditNote;
                _txtChargeRangeCaption.Foreground = warn;
            }
            else if (_host.HasLimit)
            {
                _txtChargeRangeCaption.Text = (_host.LastLimit.Upper == 100 && _host.LastLimit.Lower == 0)
                    ? "充电范围 100%（未限制）"
                    : string.Format("充电范围 {0}%–{1}%", _host.LastLimit.Lower, _host.LastLimit.Upper);
                _txtChargeRangeCaption.Foreground = mut;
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

            // 3. 性能模式 & 充电模式
            _subChipEco.Text   = "2.4 GHz";
            _subChipBal.Text   = p.OnAc ? "35 W" : "3.5 GHz";
            _subChipTurbo.Text = p.OnAc ? "50 W" : "35 W";
            SetPerfChip(_chipEco,   _lblChipEco,   _subChipEco,   pIdx == 0, "ChipEcoBgBrush",   "ChipEcoRimBrush");
            SetPerfChip(_chipBal,   _lblChipBal,   _subChipBal,   pIdx == 1, "ChipBalBgBrush",   "ChipBalRimBrush");
            SetPerfChip(_chipTurbo, _lblChipTurbo, _subChipTurbo, pIdx == 2, "ChipTurboBgBrush", "ChipTurboRimBrush");

            ChargeControlMode cmode = SettingsStore.GetMode();
            if (cmode == ChargeControlMode.FullOnce)
            {
                DateTime? until = SettingsStore.GetFullUntilUtc();
                TimeSpan rem = until.HasValue ? (until.Value - DateTime.UtcNow) : TimeSpan.Zero;
                _subChipFull.Text = string.Format("{0}h {1:D2}m", (int)Math.Max(0, rem.TotalHours), Math.Max(0, rem.Minutes));
            }
            else
            {
                _subChipFull.Text = "100%";
            }
            SetChargeChip(_chipAdaptive, _lblChipAdaptive, _subChipAdaptive, cmode == ChargeControlMode.Adaptive);
            SetChargeChip(_chipFull,     _lblChipFull,     _subChipFull,     cmode == ChargeControlMode.FullOnce);
            SetChargeChip(_chipProtect,  _lblChipProtect,  _subChipProtect,  cmode == ChargeControlMode.Protect70);

            // 4. 底部 4 列快捷开关
            _icoMic.Text = _host.MicMuted ? "\uEC54" : "\uE720";
            _subMic.Text = _host.MicMuted ? "已静音" : "开启";
            SetHotTileState(_tileMic, _icoMic, _subMic, _ledMic, _host.MicMuted, true);

            _subAwake.Text = _host.KeepAwakeOn ? "开启" : "关闭";
            SetHotTileState(_tileAwake, _icoAwake, _subAwake, _ledAwake, _host.KeepAwakeOn, false);

            bool highHz = (d.CurrentHz > d.MinHz && d.MaxHz > d.MinHz);
            _subHz.Text = d.CurrentHz + " Hz";
            SetHotTileState(_tileHz, _icoHz, _subHz, _ledHz, highHz, false);

            NahimicAudioMode am = _host.AudioMode;
            _subAudio.Text = FormatAudioShort(am);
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

            // 5. 底栏摘要
            _txtFooterSpec.Text = string.Format("内存 {0}% · C 盘可用 {1:F0} GB", t.RamLoadPct, t.DiskCFreeGb);

            if (t.FullCapMwh > 0 && t.DesignCapMwh > 0)
            {
                _txtBatHealthFull.Text = string.Format("电池容量 {0:F1} / {1:F1} Wh（健康度 {2:F1}%）· 循环 {3} 次",
                    t.FullCapMwh / 1000.0, t.DesignCapMwh / 1000.0, t.HealthPercent, t.CycleCount);
            }

            // --- View 2: 监控 ---
            bool domChanged = (_lastDomIndex >= 0 && _lastDomIndex != _activeDomain);
            _lastDomIndex = _activeDomain;
            AnimateSegmentedPill(_domTrackGrid, _domSliderTx, 4, _activeDomain, domChanged);
            SetSegLabel(_lblDomCpu,   _activeDomain == 0);
            SetSegLabel(_lblDomTherm, _activeDomain == 1);
            SetSegLabel(_lblDomStore, _activeDomain == 2);
            SetSegLabel(_lblDomNet,   _activeDomain == 3);
            UpdateMonitorDomainCards(t);
            if (_currentView == VIEW_MONITOR) RenderGraph();

            // 供电与充电协议卡片（无截断、无重复）
            _pPortVal.Text = !t.OnAc
                ? "未接电源"
                : (t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1
                    ? string.Format("USB-C {0} · {1:F0}V / {2:F2}A", (t.PdPort > 0 ? t.PdPort.ToString() : ""), t.PdVolts, t.PdCurrentAmps)
                    : (t.PdVolts > 1.0 ? string.Format("USB-C · {0:F0}V", t.PdVolts) : "已接电源"));
            _pLimitVal.Text = (t.AcInputWatts > 1.0)
                ? string.Format("{0:F0} W", t.AcInputWatts)
                : ((t.PdContractWatts > 0) ? string.Format("{0} W", t.PdContractWatts) : "--");
            if (t.BatteryVolts > 5.0)
                _pBatElecVal.Text = string.Format("{0:F2} V · {1:+#;-#;0} mA", t.BatteryVolts, t.BatteryCurrentMa);
            else
                _pBatElecVal.Text = (t.FullCapMwh > 0) ? string.Format("{0:F1} Wh", t.FullCapMwh / 1000.0) : "--";
            if (t.FlowKind == PowerFlowKind.AcCharging)
                _pPowerLimitVal.Text = (t.PowerWatts > 0.2) ? string.Format("充电中 +{0:F1} W", t.PowerWatts) : "充电中";
            else if (t.FlowKind == PowerFlowKind.DcDischarging)
                _pPowerLimitVal.Text = (t.SystemWatts > 0.2) ? string.Format("使用电池 −{0:F1} W", t.SystemWatts) : "使用电池";
            else
                _pPowerLimitVal.Text = "已停充";

            // 主板传感器与核显
            _insCpuT.Text = FormatTemp(t.CpuTempC);
            if (t.GpuTempC > 0) { _insBoardLbl.Text = "核显温度"; _insBoardT.Text = FormatTemp(t.GpuTempC); }
            else                { _insBoardLbl.Text = "主板";     _insBoardT.Text = FormatTemp(t.BoardTempC); }
            _insSocT.Text  = FormatTemp(t.SocTempC);
            _insMemT.Text  = FormatTemp(t.MemTempC);
            _insChgT.Text  = FormatTemp(t.ChargerTempC);
            _insPalmT.Text = FormatTemp(t.PalmTempC);
            _insBatT.Text  = FormatTemp(t.BatteryTempC);
            _insFans.Text  = (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
                ? string.Format("{0} / {1} RPM", Math.Max(0, t.Fan0Rpm), Math.Max(0, t.Fan1Rpm))
                : "需管理员";
            int gpuTotalMb = t.GpuDedMemMb + t.GpuSharedMemMb;
            _insGpuInfo.Text = (gpuTotalMb > 0)
                ? string.Format("{0}% · {1} MB", t.GpuLoadPct, gpuTotalMb)
                : (t.GpuLoadPct + "%");

            // --- View 3: 设置 ---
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
        }

        private void SetPerfChip(Button btn, TextBlock lbl, TextBlock sub, bool active, string bgKey, string rimKey)
        {
            btn.Background  = active ? (Brush)Resources[bgKey]  : Brushes.Transparent;
            btn.BorderBrush = active ? (Brush)Resources[rimKey] : Brushes.Transparent;
            lbl.Foreground  = active ? (Brush)Resources["TextPrimaryBrush"]   : (Brush)Resources["TextMutedBrush"];
            lbl.FontWeight  = active ? FontWeights.SemiBold                   : FontWeights.Normal;
            sub.Foreground  = active ? (Brush)Resources["TextSecondaryBrush"] : (Brush)Resources["TextMutedBrush"];
        }

        private void SetChargeChip(Button btn, TextBlock lbl, TextBlock sub, bool active)
        {
            btn.Background  = active ? (Brush)Resources["ChipChgOnBgBrush"]  : Brushes.Transparent;
            btn.BorderBrush = active ? (Brush)Resources["ChipChgOnRimBrush"] : Brushes.Transparent;
            lbl.Foreground  = active ? (Brush)Resources["TextPrimaryBrush"]   : (Brush)Resources["TextMutedBrush"];
            lbl.FontWeight  = active ? FontWeights.SemiBold                   : FontWeights.Normal;
            sub.Foreground  = active ? (Brush)Resources["TextSecondaryBrush"] : (Brush)Resources["TextMutedBrush"];
        }

        private void SetHotTileState(Button tile, TextBlock icon, TextBlock sub, Ellipse led, bool isOn, bool isCritical)
        {
            if (isCritical && isOn)
            {
                tile.Background  = (Brush)Resources["TileCritBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileCritStrokeBrush"];
                icon.Foreground  = (Brush)Resources["CriticalBrush"];
                sub.Foreground   = (Brush)Resources["CriticalBrush"];
                led.Fill         = (Brush)Resources["CriticalBrush"];
            }
            else if (isOn)
            {
                tile.Background  = (Brush)Resources["TileOnBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileOnStrokeBrush"];
                icon.Foreground  = (Brush)Resources["AccentBrush"];
                sub.Foreground   = (Brush)Resources["AccentBrush"];
                led.Fill         = (Brush)Resources["AccentBrush"];
            }
            else
            {
                tile.Background  = (Brush)Resources["TileIdleBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileIdleStrokeBrush"];
                icon.Foreground  = (Brush)Resources["IconOffBrush"];
                sub.Foreground   = (Brush)Resources["TextMutedBrush"];
                led.Fill         = (Brush)Resources["LedOffBrush"];
            }
        }

        private void UpdateMonitorDomainCards(HardwareTelemetry t)
        {
            if (_activeDomain == 0)
            {
                _mLbl1.Text = "负载";         _mVal1.Text = t.CpuLoadPct + "%";
                _mLbl2.Text = "功耗";         _mVal2.Text = (t.CpuPackageWatts > 0.1) ? (t.CpuPackageWatts.ToString("F1") + " W") : "--";
                _mLbl3.Text = "频率";         _mVal3.Text = (t.CpuFreqGhz > 0) ? (t.CpuFreqGhz.ToString("F2") + " GHz") : "--";
                _mLbl4.Text = "持续功耗上限"; _mVal4.Text = t.StapmLimitW + " W";
            }
            else if (_activeDomain == 1)
            {
                _mLbl1.Text = "处理器温度"; _mVal1.Text = FormatTemp(t.CpuTempC);
                _mLbl2.Text = "核显 3D 负载"; _mVal2.Text = t.GpuLoadPct + "%";
                _mLbl3.Text = "供电模块温度"; _mVal3.Text = FormatTemp(t.SocTempC);
                _mLbl4.Text = "双风扇转速";
                _mVal4.Text = (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
                    ? string.Format("{0} / {1} RPM", Math.Max(0, t.Fan0Rpm), Math.Max(0, t.Fan1Rpm))
                    : "需管理员";
            }
            else if (_activeDomain == 2)
            {
                _mLbl1.Text = "内存占用"; _mVal1.Text = string.Format("{0:F1} / {1:F0} GB ({2}%)", t.RamUsedGb, t.RamTotalGb, t.RamLoadPct);
                _mLbl2.Text = "磁盘读取"; _mVal2.Text = t.DiskReadMBs.ToString("F1") + " MB/s";
                _mLbl3.Text = "磁盘写入"; _mVal3.Text = t.DiskWriteMBs.ToString("F1") + " MB/s";
                _mLbl4.Text = "C 盘可用"; _mVal4.Text = (t.DiskCFreeGb > 0) ? (t.DiskCFreeGb.ToString("F0") + " GB") : "--";
            }
            else
            {
                _mLbl1.Text = "连接类型"; _mVal1.Text = t.NetConnected ? t.NetKind : "未连接";
                _mLbl2.Text = "连接速率"; _mVal2.Text = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "--";
                _mLbl3.Text = "下行速度"; _mVal3.Text = t.NetConnected ? (FormatSpeed(t.NetDownKBs) + "/s") : "--";
                _mLbl4.Text = "上行速度"; _mVal4.Text = t.NetConnected ? (FormatSpeed(t.NetUpKBs) + "/s") : "--";
            }
        }

        private static string FormatTemp(int c)
        {
            return (c > 0) ? (c + " °C") : "--";
        }

        private static string FormatSpeed(double kbs)
        {
            if (kbs >= 1024.0) return (kbs / 1024.0).ToString("F1") + " MB";
            if (kbs >= 10.0)   return ((int)Math.Round(kbs)) + " KB";
            if (kbs >= 0.5)    return kbs.ToString("F0") + " KB";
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
            Color curveColor = GetModeColor((int)_host.CurrentPerfTier);

            Point[] pts = new Point[cpuArr.Length];
            for (int i = 0; i < cpuArr.Length; i++)
            {
                double x = (w * i) / (cpuArr.Length - 1);
                double norm = Math.Max(0.0, Math.Min(1.0, cpuArr[i] / 100.0));
                pts[i] = new Point(x, padTop + plotH * (1.0 - norm));
            }

            LinearGradientBrush areaGrad = new LinearGradientBrush(
                Color.FromArgb(_isDarkTheme ? (byte)52 : (byte)36, curveColor.R, curveColor.G, curveColor.B),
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
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round
            });
        }

        private void RenderGraph()
        {
            if (_graphCanvas == null) return;
            _graphCanvas.Children.Clear();

            double w = (_graphCanvas.ActualWidth > 60) ? _graphCanvas.ActualWidth : 346.0;
            double h = (_graphCanvas.ActualHeight > 20) ? _graphCanvas.ActualHeight : 76.0;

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
            Color curveColor = GetModeColor((int)_host.CurrentPerfTier);

            if (_activeDomain == 0)
            {
                series = cpuArr;
                _txtGraphScale.Text = "处理器负载 · 60 秒";
                _txtGraphNow.Text   = (series.Length > 0) ? (Math.Round(series[series.Length - 1]) + "%") : "--";
            }
            else if (_activeDomain == 1)
            {
                series = tmpArr;
                minV = 25.0; maxV = 95.0;
                int lastT = (tmpArr.Length > 0) ? (int)tmpArr[tmpArr.Length - 1] : 50;
                _txtGraphScale.Text = "处理器温度 · 60 秒";
                _txtGraphNow.Text   = lastT + " °C";
                curveColor = (lastT >= 72) ? (Color)Resources["TurboColor"] : (Color)Resources["EcoColor"];
            }
            else if (_activeDomain == 2)
            {
                series = dskArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(10.0, Math.Ceiling((peak * 1.25) / 10.0) * 10.0);
                _txtGraphScale.Text = string.Format("磁盘读写（上限 {0:F0} MB/s）· 60 秒", maxV);
                _txtGraphNow.Text   = (series.Length > 0) ? (series[series.Length - 1].ToString("F1") + " MB/s") : "";
                curveColor = (Color)Resources["AccentColor"];
            }
            else
            {
                series = netArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(256.0, Math.Ceiling((peak * 1.25) / 256.0) * 256.0);
                _txtGraphScale.Text = "网络吞吐 · 60 秒";
                _txtGraphNow.Text   = (series.Length > 0) ? (FormatSpeed(series[series.Length - 1]) + "/s") : "";
                curveColor = (Color)Resources["AccentColor"];
            }

            if (_graphDotPrimary != null)
            {
                SolidColorBrush pb = new SolidColorBrush(curveColor);
                pb.Freeze();
                _graphDotPrimary.Fill = pb;
            }

            if (series == null || series.Length == 0) return;
            if (series.Length == 1) series = new double[] { series[0], series[0] };

            int n = series.Length;
            double padTop = 20.0, padBot = 4.0, padRight = 5.0;
            double plotW = Math.Max(20.0, w - padRight);
            double plotH = Math.Max(16.0, h - padTop - padBot);

            Point[] pts = new Point[n];
            for (int i = 0; i < n; i++)
            {
                double x = (n > 1) ? (plotW * i / (n - 1)) : plotW;
                double norm = Math.Max(0.0, Math.Min(1.0, (series[i] - minV) / (maxV - minV)));
                pts[i] = new Point(x, padTop + plotH * (1.0 - norm));
            }

            LinearGradientBrush areaGrad = new LinearGradientBrush(
                Color.FromArgb(_isDarkTheme ? (byte)46 : (byte)34, curveColor.R, curveColor.G, curveColor.B),
                Color.FromArgb(2, curveColor.R, curveColor.G, curveColor.B),
                new Point(0, 0), new Point(0, 1));
            areaGrad.Freeze();
            _graphCanvas.Children.Add(new Path { Data = BuildSmoothSpline(pts, true, h), Fill = areaGrad });

            SolidColorBrush strokeBrush = new SolidColorBrush(curveColor);
            strokeBrush.Freeze();
            _graphCanvas.Children.Add(new Path
            {
                Data = BuildSmoothSpline(pts, false, h),
                Stroke = strokeBrush,
                StrokeThickness = 1.8,
                StrokeLineJoin = PenLineJoin.Round
            });

            Point last = pts[n - 1];
            Ellipse dot = new Ellipse { Width = 5, Height = 5, Fill = strokeBrush };
            Canvas.SetLeft(dot, last.X - 2.5);
            Canvas.SetTop(dot, last.Y - 2.5);
            _graphCanvas.Children.Add(dot);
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
            if (_batRailCanvas == null) return;
            _batRailCanvas.Children.Clear();

            double w = (_batRailCanvas.ActualWidth > 40) ? _batRailCanvas.ActualWidth : 322.0;
            double h = (_batRailCanvas.ActualHeight > 4) ? _batRailCanvas.ActualHeight : 10.0;
            double barH = 4.0;
            double barY = Math.Round((h - barH) / 2.0);

            Border track = new Border
            {
                Width = w, Height = barH, CornerRadius = new CornerRadius(2),
                Background = (Brush)Resources["TrackBgBrush"]
            };
            Canvas.SetLeft(track, 0);
            Canvas.SetTop(track, barY);
            _batRailCanvas.Children.Add(track);

            int pct = _host.LastPower.Percent >= 0 ? _host.LastPower.Percent : _host.LastTelemetry.BatteryPercent;
            pct = Math.Max(0, Math.Min(100, pct));

            bool hasRange = _host.HasLimit && _host.LastLimit.Upper > 0 && !(_host.LastLimit.Lower == 0 && _host.LastLimit.Upper == 100);
            if (hasRange)
            {
                double x1 = w * (_host.LastLimit.Lower / 100.0);
                double x2 = w * (_host.LastLimit.Upper / 100.0);
                Border band = new Border
                {
                    Width = Math.Max(2, x2 - x1), Height = barH, CornerRadius = new CornerRadius(1),
                    Background = (Brush)Resources["EcBandBrush"]
                };
                Canvas.SetLeft(band, x1);
                Canvas.SetTop(band, barY);
                _batRailCanvas.Children.Add(band);
            }

            Brush fill = (pct <= 20)
                ? (Brush)Resources["CriticalBrush"]
                : (_host.LastPower.IsCharging ? (Brush)Resources["EcoBrush"] : (Brush)Resources["AccentBrush"]);
            Border level = new Border
            {
                Width = Math.Max(4, w * (pct / 100.0)), Height = barH, CornerRadius = new CornerRadius(2),
                Background = fill
            };
            Canvas.SetLeft(level, 0);
            Canvas.SetTop(level, barY);
            _batRailCanvas.Children.Add(level);

            if (_host.LastPower.IsCharging && IsVisible)
            {
                level.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, 0.58, TimeSpan.FromMilliseconds(950))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                });
            }

            if (hasRange)
            {
                Brush tick = (Brush)Resources["EcTickBrush"];
                double xLow = Math.Round(w * (_host.LastLimit.Lower / 100.0));
                double xUp  = Math.Round(w * (_host.LastLimit.Upper / 100.0));

                Rectangle tLow = new Rectangle { Width = 2, Height = 8, RadiusX = 1, RadiusY = 1, Fill = tick, Opacity = 0.4 };
                Canvas.SetLeft(tLow, Math.Max(0, Math.Min(w - 2, xLow - 1)));
                Canvas.SetTop(tLow, barY - 2);
                _batRailCanvas.Children.Add(tLow);

                Rectangle tUp = new Rectangle { Width = 2, Height = 10, RadiusX = 1, RadiusY = 1, Fill = tick, Opacity = 0.92 };
                Canvas.SetLeft(tUp, Math.Max(0, Math.Min(w - 2, xUp - 1)));
                Canvas.SetTop(tUp, barY - 3);
                _batRailCanvas.Children.Add(tUp);
            }
        }
    }
}
