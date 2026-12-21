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
    /// MagicHub v0.8 — Windows 11 原生 Fluent 2 托盘飞出面板。
    /// 几何规范：外框 8px（对齐 DWM DWMWCP_ROUND=2），容器/轨道 6px（内边距 2px），
    /// 控件/磁贴/滑块 4px（严格同心 R_inner = R_outer - pad），零子元素越界裁切。
    /// 信息架构：主面板（1 秒扫完，聚焦电量 + 双主控 + 2×2 高频开关） / 监控与传感器 / 设置与外设。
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
        private int _activeDomain = 0; // 0=处理器, 1=散热, 2=存储, 3=网络
        private int _lastPerfIndex = -1;
        private int _lastChargeIndex = -1;
        private int _lastDomIndex = -1;
        private int _lastKbdIndex = -1;

        public DateTime LastDeactivateUtc { get; private set; }

        private int _customLower = 60;
        private int _customUpper = 80;

        // Root & 3 Views
        private Border _rootBorder;
        private Grid _viewHost;
        private FrameworkElement _mainView;
        private FrameworkElement _monitorView;
        private FrameworkElement _settingsView;

        // --- View 1: Main ---
        private TextBlock _txtBatPct;
        private Border _flowBadgeBorder;
        private TextBlock _txtFlowBadge;
        private Button _btnTopStatus;
        private TextBlock _txtTopStatus;
        private Canvas _batRailCanvas;
        private TextBlock _txtEcCaption;
        private TextBlock _txtPowerMeta;

        private TextBlock _txtPerfMeta;
        private Grid _perfTrackGrid;
        private Border _perfSliderPill;
        private TranslateTransform _perfSliderTx;
        private SolidColorBrush _perfPillBrush;
        private SolidColorBrush _perfPillBorderBrush;
        private Button _btnModeEco, _btnModeBal, _btnModeTurbo;
        private TextBlock _lblModeEco, _lblModeBal, _lblModeTurbo;

        private TextBlock _txtChargeMeta;
        private Grid _chargeTrackGrid;
        private Border _chargeSliderPill;
        private TranslateTransform _chargeSliderTx;
        private Button _segAdaptive, _segFull, _segProtect;
        private TextBlock _lblSegAdaptive, _lblSegFull, _lblSegProtect;

        private Button _tileMic, _tileAwake, _tileHz, _tileAudio;
        private TextBlock _icoMic, _subMic;
        private TextBlock _icoAwake, _subAwake;
        private TextBlock _icoHz, _subHz;
        private TextBlock _icoAudio, _subAudio;
        private Ellipse _ledMic, _ledAwake, _ledHz;
        private Border _pipA1, _pipA2, _pipA3, _pipA4;

        private TextBlock _txtFooterSpec;

        // --- View 2: Monitor & EC Sensors ---
        private Grid _domTrackGrid;
        private Border _domSliderPill;
        private TranslateTransform _domSliderTx;
        private Button _domBtnCpu, _domBtnTherm, _domBtnStore, _domBtnNet;
        private TextBlock _lblDomCpu, _lblDomTherm, _lblDomStore, _lblDomNet;

        private Canvas _graphCanvas;
        private TextBlock _txtGraphScale, _txtGraphNow;
        private Ellipse _graphDotPrimary, _graphDotSecondary;

        private TextBlock _mLbl1, _mVal1, _mLbl2, _mVal2, _mLbl3, _mVal3, _mLbl4, _mVal4;
        private TextBlock _txtGpuSummary, _insGpuLbl;
        private TextBlock _insCpuT, _insGpuT, _insSocT, _insMemT, _insChgT, _insPalmT, _insFans, _insBatElec, _insPowerWall;
        private TextBlock _txtBatHealthFull;

        // --- View 3: Settings & Peripherals ---
        private Grid _kbdTrackGrid;
        private Border _kbdSliderPill;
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
            Width = 344;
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
            _lastPerfIndex = -1;
            _lastChargeIndex = -1;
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
                Resources["SurfaceBrush"]        = new SolidColorBrush(Color.FromArgb(224, 24, 25, 30));
                Resources["SurfaceStrokeBrush"]  = MakeVerticalBorder(Color.FromArgb(36, 255, 255, 255), Color.FromArgb(16, 255, 255, 255));
                Resources["CardBgBrush"]         = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255));
                Resources["CardStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["WellBgBrush"]         = new SolidColorBrush(Color.FromArgb(68, 0, 0, 0));
                Resources["GraphBgBrush"]        = new SolidColorBrush(Color.FromArgb(52, 0, 0, 0));
                Resources["GraphGridBrush"]      = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));

                Resources["TileIdleBgBrush"]     = new SolidColorBrush(Color.FromArgb(13, 255, 255, 255));
                Resources["TileIdleStrokeBrush"] = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["TileHoverBgBrush"]    = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                Resources["TileOnBgBrush"]       = new SolidColorBrush(Color.FromArgb(26, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileOnStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(88, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]     = new SolidColorBrush(Color.FromArgb(34, 239, 68, 68));
                Resources["TileCritStrokeBrush"] = new SolidColorBrush(Color.FromArgb(110, 248, 113, 113));

                Resources["SegPillBgBrush"]      = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
                Resources["SegPillRimBrush"]     = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));
                Resources["DividerBrush"]        = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["TrackBgBrush"]        = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
                Resources["EcBandBrush"]         = new SolidColorBrush(Color.FromArgb(46, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]         = new SolidColorBrush(Color.FromArgb(220, 248, 250, 252));

                Resources["FlowNeutralBg"]       = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["FlowChgBg"]           = new SolidColorBrush(Color.FromArgb(32, 52, 211, 153));
                Resources["FlowDisBg"]           = new SolidColorBrush(Color.FromArgb(32, 251, 146, 60));

                Resources["TextPrimaryBrush"]    = new SolidColorBrush(Color.FromRgb(245, 247, 250));
                Resources["TextSecondaryBrush"]  = new SolidColorBrush(Color.FromRgb(180, 188, 202));
                Resources["TextMutedBrush"]      = new SolidColorBrush(Color.FromRgb(126, 134, 150));
                Resources["IconOffBrush"]        = new SolidColorBrush(Color.FromRgb(154, 162, 178));
                Resources["LedOffBrush"]         = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
                Resources["ThumbOuterBrush"]     = new SolidColorBrush(Color.FromRgb(56, 60, 68));
                Resources["ThumbBorderBrush"]    = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255));
                Resources["ToggleOffBorder"]     = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255));
                Resources["ToggleOffKnob"]       = new SolidColorBrush(Color.FromRgb(196, 202, 214));
            }
            else
            {
                Resources["SurfaceBrush"]        = new SolidColorBrush(Color.FromArgb(236, 243, 245, 248));
                Resources["SurfaceStrokeBrush"]  = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42));
                Resources["CardBgBrush"]         = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
                Resources["CardStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(18, 15, 23, 42));
                Resources["WellBgBrush"]         = new SolidColorBrush(Color.FromArgb(18, 15, 23, 42));
                Resources["GraphBgBrush"]        = new SolidColorBrush(Color.FromArgb(165, 248, 250, 252));
                Resources["GraphGridBrush"]      = new SolidColorBrush(Color.FromArgb(14, 15, 23, 42));

                Resources["TileIdleBgBrush"]     = new SolidColorBrush(Color.FromArgb(195, 255, 255, 255));
                Resources["TileIdleStrokeBrush"] = new SolidColorBrush(Color.FromArgb(18, 15, 23, 42));
                Resources["TileHoverBgBrush"]    = new SolidColorBrush(Colors.White);
                Resources["TileOnBgBrush"]       = new SolidColorBrush(Color.FromArgb(22, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileOnStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(84, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]     = new SolidColorBrush(Color.FromArgb(24, 220, 38, 38));
                Resources["TileCritStrokeBrush"] = new SolidColorBrush(Color.FromArgb(95, 220, 38, 38));

                Resources["SegPillBgBrush"]      = new SolidColorBrush(Colors.White);
                Resources["SegPillRimBrush"]     = new SolidColorBrush(Color.FromArgb(22, 15, 23, 42));
                Resources["DividerBrush"]        = new SolidColorBrush(Color.FromArgb(16, 15, 23, 42));
                Resources["TrackBgBrush"]        = new SolidColorBrush(Color.FromArgb(24, 15, 23, 42));
                Resources["EcBandBrush"]         = new SolidColorBrush(Color.FromArgb(34, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]         = new SolidColorBrush(Color.FromArgb(190, 15, 23, 42));

                Resources["FlowNeutralBg"]       = new SolidColorBrush(Color.FromArgb(14, 15, 23, 42));
                Resources["FlowChgBg"]           = new SolidColorBrush(Color.FromArgb(26, 5, 150, 105));
                Resources["FlowDisBg"]           = new SolidColorBrush(Color.FromArgb(26, 217, 119, 6));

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
            // 严格 Win11 Fluent 2 圆角体系：外框 8 | 容器/轨道 6 (pad 2) | 控件/磁贴/滑块 4 | 细轨 2
            // 不再放置贴顶部的直角彩条，不再铺满贴底部的直角色块，彻底杜绝圆角裁切伪影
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

    <Style x:Key='GhostChipBtn' TargetType='Button'>
      <Setter Property='Height' Value='24'/>
      <Setter Property='Padding' Value='8,0'/>
      <Setter Property='Background' Value='{DynamicResource TileIdleBgBrush}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextSecondaryBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource TileIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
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
                <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.75'/>
              </Trigger>
            </ControlTemplate.Triggers>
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

    <!-- Win11 Quick Settings 标准 4px 磁贴，舒适触控高度 -->
    <Style x:Key='QuickTileBtn' TargetType='Button'>
      <Setter Property='Height' Value='52'/>
      <Setter Property='Background' Value='{DynamicResource TileIdleBgBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource TileIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Padding' Value='12,0,11,0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}' RenderTransformOrigin='0.5,0.5'>
              <ContentPresenter VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.9'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='RenderTransform'>
                  <Setter.Value><ScaleTransform ScaleX='0.97' ScaleY='0.97'/></Setter.Value>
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

    <!-- ==================== 视图 1：主面板（克制、留白、1 秒扫完） ==================== -->
    <StackPanel x:Name='MainView'>

      <!-- 顶部 Hero：大号电量（唯一视觉焦点）+ 流向胶囊 + 精简工况入口 -->
      <StackPanel Margin='16,14,16,12'>
        <Grid>
          <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
            <TextBlock x:Name='TxtBatPct' Text='--%' FontSize='26' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='0,-2,0,0'/>
            <Border x:Name='FlowBadgeBorder' CornerRadius='4' Background='{DynamicResource FlowNeutralBg}' Padding='7,2' Margin='9,0,0,0' VerticalAlignment='Center'>
              <TextBlock x:Name='TxtFlowBadge' Text='停充直供' FontSize='11' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}'/>
            </Border>
          </StackPanel>
          <Button x:Name='BtnTopStatus' Style='{StaticResource GhostChipBtn}' HorizontalAlignment='Right' VerticalAlignment='Center' ToolTip='查看实时监控与 EC 传感器'>
            <StackPanel Orientation='Horizontal'>
              <TextBlock x:Name='TxtTopStatus' Text='--° · --%' FontSize='11' Typography.NumeralAlignment='Tabular' VerticalAlignment='Center'/>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE76C;' FontSize='8' Margin='5,1,0,0' VerticalAlignment='Center' Opacity='0.7'/>
            </StackPanel>
          </Button>
        </Grid>

        <Canvas x:Name='BatRailCanvas' Height='10' Margin='0,9,0,5' ClipToBounds='True'/>

        <Grid>
          <TextBlock x:Name='TxtEcCaption' Text='EC --' FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Left'/>
          <TextBlock x:Name='TxtPowerMeta' Text='' FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
        </Grid>
      </StackPanel>

      <!-- 核心主控 1：性能模式（外框 6px / pad 2px / 滑块 4px 严格同心） -->
      <StackPanel Margin='16,2,16,12'>
        <Grid Margin='1,0,1,5'>
          <TextBlock Text='性能模式' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
          <TextBlock x:Name='TxtPerfMeta' Text='平衡 · 35W' FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right'/>
        </Grid>
        <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
          <Grid x:Name='PerfTrackGrid' Height='28'>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='*'/>
            </Grid.ColumnDefinitions>
            <Border x:Name='PerfSliderPill' Grid.Column='0' CornerRadius='4' BorderThickness='1'>
              <Border.RenderTransform>
                <TranslateTransform x:Name='PerfSliderTx' X='0'/>
              </Border.RenderTransform>
            </Border>
            <Button x:Name='BtnModeEco' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
              <TextBlock x:Name='LblModeEco' Text='省电' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
            <Button x:Name='BtnModeBal' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
              <TextBlock x:Name='LblModeBal' Text='平衡' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
            <Button x:Name='BtnModeTurbo' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
              <TextBlock x:Name='LblModeTurbo' Text='高能' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
          </Grid>
        </Border>
      </StackPanel>

      <!-- 核心主控 2：充电保护（同心 6px / 2px / 4px） -->
      <StackPanel Margin='16,0,16,14'>
        <Grid Margin='1,0,1,5'>
          <TextBlock Text='充电保护' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
          <TextBlock x:Name='TxtChargeMeta' Text='工作日 80+ / 其余 70' FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right'/>
        </Grid>
        <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
          <Grid x:Name='ChargeTrackGrid' Height='28'>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='*'/>
            </Grid.ColumnDefinitions>
            <Border x:Name='ChargeSliderPill' Grid.Column='0' CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
              <Border.RenderTransform>
                <TranslateTransform x:Name='ChargeSliderTx' X='0'/>
              </Border.RenderTransform>
            </Border>
            <Button x:Name='SegAdaptive' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
              <TextBlock x:Name='LblSegAdaptive' Text='智能' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
            <Button x:Name='SegFull' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
              <TextBlock x:Name='LblSegFull' Text='满充' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
            <Button x:Name='SegProtect' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
              <TextBlock x:Name='LblSegProtect' Text='护电' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
          </Grid>
        </Border>
      </StackPanel>

      <!-- 高频 2×2 快捷磁贴（靠底部托盘热区，费茨定律最优落点，Win11 标准 4px 圆角） -->
      <UniformGrid Columns='2' Margin='12,0,12,10'>
        <Button x:Name='TileMic' Style='{StaticResource QuickTileBtn}' Margin='4'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='24'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoMic' FontFamily='{StaticResource IconFont}' Text='&#xE720;' FontSize='15' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='麦克风' FontSize='12' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubMic' Text='开启' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,0'/>
            </StackPanel>
            <Ellipse x:Name='LedMic' Grid.Column='2' Width='6' Height='6' Fill='{DynamicResource LedOffBrush}' VerticalAlignment='Center'/>
          </Grid>
        </Button>

        <Button x:Name='TileAwake' Style='{StaticResource QuickTileBtn}' Margin='4'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='24'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoAwake' FontFamily='{StaticResource IconFont}' Text='&#xEC32;' FontSize='15' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='防休眠' FontSize='12' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubAwake' Text='关闭' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,0'/>
            </StackPanel>
            <Ellipse x:Name='LedAwake' Grid.Column='2' Width='6' Height='6' Fill='{DynamicResource LedOffBrush}' VerticalAlignment='Center'/>
          </Grid>
        </Button>

        <Button x:Name='TileHz' Style='{StaticResource QuickTileBtn}' Margin='4'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='24'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoHz' FontFamily='{StaticResource IconFont}' Text='&#xE7F4;' FontSize='15' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='刷新率' FontSize='12' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubHz' Text='144 Hz' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,0'/>
            </StackPanel>
            <Ellipse x:Name='LedHz' Grid.Column='2' Width='6' Height='6' Fill='{DynamicResource LedOffBrush}' VerticalAlignment='Center'/>
          </Grid>
        </Button>

        <Button x:Name='TileAudio' Style='{StaticResource QuickTileBtn}' Margin='4'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='24'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoAudio' FontFamily='{StaticResource IconFont}' Text='&#xE7F6;' FontSize='15' Foreground='{DynamicResource AccentBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='Nahimic' FontSize='12' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubAudio' Text='智能' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,0'/>
            </StackPanel>
            <StackPanel Grid.Column='2' VerticalAlignment='Center'>
              <Border x:Name='PipA1' Width='4' Height='3' CornerRadius='1' Background='{DynamicResource AccentBrush}' Margin='0,1'/>
              <Border x:Name='PipA2' Width='4' Height='3' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,1'/>
              <Border x:Name='PipA3' Width='4' Height='3' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,1'/>
              <Border x:Name='PipA4' Width='4' Height='3' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,1'/>
            </StackPanel>
          </Grid>
        </Button>
      </UniformGrid>

      <!-- 极简底栏：内缩细分隔线，不贴死外圆角 -->
      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='16,0'/>
      <Grid Margin='16,6,10,8'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <TextBlock x:Name='TxtFooterSpec' Grid.Column='0' Text='HYM-WXX · BIOS 2.12' FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
        <StackPanel Grid.Column='1' Orientation='Horizontal' VerticalAlignment='Center'>
          <Button x:Name='BtnOpenMonitor' Style='{StaticResource GhostIconBtn}' ToolTip='监控与 EC 传感器'>
            <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE9D2;' FontSize='13'/>
          </Button>
          <Button x:Name='BtnRefresh' Style='{StaticResource GhostIconBtn}' ToolTip='刷新' Margin='2,0,0,0'>
            <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72C;' FontSize='12'/>
          </Button>
          <Button x:Name='BtnOpenSettings' Style='{StaticResource GhostIconBtn}' ToolTip='设置与外设' Margin='2,0,0,0'>
            <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE713;' FontSize='13'/>
          </Button>
        </StackPanel>
      </Grid>
    </StackPanel>

    <!-- ==================== 视图 2：更多 → 监控与传感器 ==================== -->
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

      <!-- 四大硬件域切换 Tabs（同心 6px / 2px / 4px） -->
      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2'>
        <Grid x:Name='DomTrackGrid' Height='26'>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
          </Grid.ColumnDefinitions>
          <Border x:Name='DomSliderPill' Grid.Column='0' CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
            <Border.RenderTransform>
              <TranslateTransform x:Name='DomSliderTx' X='0'/>
            </Border.RenderTransform>
          </Border>
          <Button x:Name='DomBtnCpu' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomCpu' Text='处理器' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='DomBtnTherm' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomTherm' Text='散热' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='DomBtnStore' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomStore' Text='存储' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='DomBtnNet' Grid.Column='3' Style='{StaticResource SlideSlotBtn}'>
            <TextBlock x:Name='LblDomNet' Text='网络' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
        </Grid>
      </Border>

      <!-- 60s 平滑波形卡 -->
      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource GraphBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1'>
        <Grid Height='84'>
          <Canvas x:Name='GraphCanvas' ClipToBounds='True'/>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='8,5,0,0' IsHitTestVisible='False'>
            <Ellipse x:Name='GraphDotPrimary' Width='5' Height='5' Fill='{DynamicResource AccentBrush}' VerticalAlignment='Center' Margin='0,0,5,0'/>
            <TextBlock x:Name='TxtGraphScale' Text='CPU 100% · 60s' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
          </StackPanel>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,5,8,0' IsHitTestVisible='False'>
            <Ellipse x:Name='GraphDotSecondary' Width='5' Height='5' Fill='{DynamicResource TurboBrush}' VerticalAlignment='Center' Margin='0,0,5,0' Visibility='Collapsed'/>
            <TextBlock x:Name='TxtGraphNow' Text='--' FontSize='10' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center'/>
          </StackPanel>
        </Grid>
      </Border>

      <!-- 选中域 2×2 核心指标 -->
      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <UniformGrid Columns='2'>
          <StackPanel Margin='0,0,6,8'>
            <TextBlock x:Name='MLbl1' Text='负载' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal1' Text='--' FontSize='15' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
          <StackPanel Margin='6,0,0,8'>
            <TextBlock x:Name='MLbl2' Text='封装功耗' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal2' Text='--' FontSize='15' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
          <StackPanel Margin='0,0,6,0'>
            <TextBlock x:Name='MLbl3' Text='主频' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal3' Text='--' FontSize='15' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
          <StackPanel Margin='6,0,0,0'>
            <TextBlock x:Name='MLbl4' Text='STAPM 墙' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
            <TextBlock x:Name='MVal4' Text='--' FontSize='15' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,1,0,0'/>
          </StackPanel>
        </UniformGrid>
      </Border>

      <!-- BIOS 2.12 EC 全传感器清单 + 实时核显状态 -->
      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <Grid Margin='0,0,0,8'>
            <TextBlock Text='主板 EC 传感器' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center'/>
            <TextBlock x:Name='TxtGpuSummary' Text='核显 3D --%' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
          </Grid>
          <UniformGrid Columns='3'>
            <StackPanel Margin='0,0,4,7'>
              <TextBlock Text='CPU' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsCpuT' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,7'>
              <TextBlock x:Name='InsGpuLbl' Text='核显' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsGpuT' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,7'>
              <TextBlock Text='供电' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsSocT' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='0,0,4,7'>
              <TextBlock Text='内存' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsMemT' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,7'>
              <TextBlock Text='充电 IC' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsChgT' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,7'>
              <TextBlock Text='掌托 / 芯' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsPalmT' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='0,0,4,0'>
              <TextBlock Text='双风扇' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsFans' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,0'>
              <TextBlock Text='电芯电气' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsBatElec' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,0'>
              <TextBlock Text='功耗墙 / PD' FontSize='10' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsPowerWall' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
          </UniformGrid>
        </StackPanel>
      </Border>

      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='16,0'/>
      <TextBlock x:Name='TxtBatHealthFull' Text='--' FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='16,8,16,10' TextTrimming='CharacterEllipsis'/>
    </StackPanel>

    <!-- ==================== 视图 3：更多 → 设置与外设 ==================== -->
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

      <!-- 外设控制（从主面板降级的低频硬件开关，按功能严格分行分组） -->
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
                <Border x:Name='KbdSliderPill' Grid.Column='0' CornerRadius='4' Background='{DynamicResource SegPillBgBrush}' BorderBrush='{DynamicResource SegPillRimBrush}' BorderThickness='1'>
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
            <Button x:Name='BtnKbdTimeout' Style='{StaticResource StdPillBtn}' Content='15s' MinWidth='56' Height='24' HorizontalAlignment='Right'/>
          </Grid>
          <CheckBox x:Name='ChkFnLock' Style='{StaticResource Win11Switch}' Content='Fn 键锁（F1–F12 优先）'/>
          <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='0,10,0,10'/>
          <Grid>
            <TextBlock Text='Nahimic 音效面板' FontSize='12' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Button x:Name='BtnNahimic' Style='{StaticResource StdPillBtn}' Content='打开' MinWidth='56' Height='24' HorizontalAlignment='Right'/>
          </Grid>
        </StackPanel>
      </Border>

      <!-- 自动化 -->
      <Border Margin='14,0,14,10' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <CheckBox x:Name='ChkAutoStart' Style='{StaticResource Win11Switch}' Content='开机静默自启' Margin='0,0,0,10'/>
          <CheckBox x:Name='ChkMeetingAuto' Style='{StaticResource Win11Switch}' Content='离电省电联动（72Hz · 平衡 · 降亮）' Margin='0,0,0,8'/>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='Auto'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='36'/>
            </Grid.ColumnDefinitions>
            <TextBlock Grid.Column='0' Text='离电亮度' FontSize='11.5' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='0,0,10,0'/>
            <Slider x:Name='MeetTargetSlider' Grid.Column='1' Style='{StaticResource Win11Slider}' Minimum='25' Maximum='75' Value='50'/>
            <TextBlock x:Name='TxtMeetTargetPct' Grid.Column='2' Text='50%' FontSize='11.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' HorizontalAlignment='Right'/>
          </Grid>
        </StackPanel>
      </Border>

      <!-- EC 自定义护电区间 -->
      <Border Margin='14,0,14,12' CornerRadius='6' Background='{DynamicResource CardBgBrush}' BorderBrush='{DynamicResource CardStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <Grid Margin='0,0,0,8'>
            <TextBlock Text='EC 自定义充电区间' FontSize='12' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Button x:Name='BtnApplyCustom' Style='{StaticResource PrimaryPillBtn}' Content='应用' Height='24' Padding='12,0' HorizontalAlignment='Right'/>
          </Grid>
          <UniformGrid Columns='2'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Left'>
              <TextBlock Text='起充' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
              <Button x:Name='BtnLowMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='8,0' Height='24'/>
              <TextBlock x:Name='TxtCustomLower' Text='60%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='34' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <Button x:Name='BtnLowPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='8,0' Height='24'/>
            </StackPanel>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
              <TextBlock Text='停充' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
              <Button x:Name='BtnUpMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='8,0' Height='24'/>
              <TextBlock x:Name='TxtCustomUpper' Text='80%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='36' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <Button x:Name='BtnUpPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='8,0' Height='24'/>
            </StackPanel>
          </UniformGrid>
          <TextBlock x:Name='TxtScheduleRule' Text='智能：工作日 07:30–18:00 78–85%，其余 40–70%' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,8,0,0'/>
        </StackPanel>
      </Border>

      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='16,0'/>
      <Grid Margin='16,7,14,9'>
        <TextBlock Text='MagicHub · v0.8' FontSize='11' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
        <Button x:Name='BtnExit' Style='{StaticResource DangerPillBtn}' Content='退出程序' Height='24' Padding='10,0' HorizontalAlignment='Right'/>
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

            Color initCol = (Color)Resources["AccentColor"];
            _perfPillBrush       = new SolidColorBrush(Color.FromArgb(40, initCol.R, initCol.G, initCol.B));
            _perfPillBorderBrush = new SolidColorBrush(Color.FromArgb(92, initCol.R, initCol.G, initCol.B));

            // View 1 bindings
            _txtBatPct       = (TextBlock)_rootBorder.FindName("TxtBatPct");
            _flowBadgeBorder = (Border)_rootBorder.FindName("FlowBadgeBorder");
            _txtFlowBadge    = (TextBlock)_rootBorder.FindName("TxtFlowBadge");
            _btnTopStatus    = (Button)_rootBorder.FindName("BtnTopStatus");
            _txtTopStatus    = (TextBlock)_rootBorder.FindName("TxtTopStatus");
            _batRailCanvas   = (Canvas)_rootBorder.FindName("BatRailCanvas");
            _txtEcCaption    = (TextBlock)_rootBorder.FindName("TxtEcCaption");
            _txtPowerMeta    = (TextBlock)_rootBorder.FindName("TxtPowerMeta");

            _txtPerfMeta    = (TextBlock)_rootBorder.FindName("TxtPerfMeta");
            _perfTrackGrid  = (Grid)_rootBorder.FindName("PerfTrackGrid");
            _perfSliderPill = (Border)_rootBorder.FindName("PerfSliderPill");
            _perfSliderTx   = (TranslateTransform)_rootBorder.FindName("PerfSliderTx");
            _perfSliderPill.Background  = _perfPillBrush;
            _perfSliderPill.BorderBrush = _perfPillBorderBrush;
            _btnModeEco     = (Button)_rootBorder.FindName("BtnModeEco");
            _btnModeBal     = (Button)_rootBorder.FindName("BtnModeBal");
            _btnModeTurbo   = (Button)_rootBorder.FindName("BtnModeTurbo");
            _lblModeEco     = (TextBlock)_rootBorder.FindName("LblModeEco");
            _lblModeBal     = (TextBlock)_rootBorder.FindName("LblModeBal");
            _lblModeTurbo   = (TextBlock)_rootBorder.FindName("LblModeTurbo");

            _txtChargeMeta    = (TextBlock)_rootBorder.FindName("TxtChargeMeta");
            _chargeTrackGrid  = (Grid)_rootBorder.FindName("ChargeTrackGrid");
            _chargeSliderPill = (Border)_rootBorder.FindName("ChargeSliderPill");
            _chargeSliderTx   = (TranslateTransform)_rootBorder.FindName("ChargeSliderTx");
            _segAdaptive      = (Button)_rootBorder.FindName("SegAdaptive");
            _segFull          = (Button)_rootBorder.FindName("SegFull");
            _segProtect       = (Button)_rootBorder.FindName("SegProtect");
            _lblSegAdaptive   = (TextBlock)_rootBorder.FindName("LblSegAdaptive");
            _lblSegFull       = (TextBlock)_rootBorder.FindName("LblSegFull");
            _lblSegProtect    = (TextBlock)_rootBorder.FindName("LblSegProtect");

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

            _txtFooterSpec = (TextBlock)_rootBorder.FindName("TxtFooterSpec");

            // View 2 bindings
            _domTrackGrid  = (Grid)_rootBorder.FindName("DomTrackGrid");
            _domSliderPill = (Border)_rootBorder.FindName("DomSliderPill");
            _domSliderTx   = (TranslateTransform)_rootBorder.FindName("DomSliderTx");
            _domBtnCpu     = (Button)_rootBorder.FindName("DomBtnCpu");
            _domBtnTherm   = (Button)_rootBorder.FindName("DomBtnTherm");
            _domBtnStore   = (Button)_rootBorder.FindName("DomBtnStore");
            _domBtnNet     = (Button)_rootBorder.FindName("DomBtnNet");
            _lblDomCpu     = (TextBlock)_rootBorder.FindName("LblDomCpu");
            _lblDomTherm   = (TextBlock)_rootBorder.FindName("LblDomTherm");
            _lblDomStore   = (TextBlock)_rootBorder.FindName("LblDomStore");
            _lblDomNet     = (TextBlock)_rootBorder.FindName("LblDomNet");

            _graphCanvas       = (Canvas)_rootBorder.FindName("GraphCanvas");
            _txtGraphScale     = (TextBlock)_rootBorder.FindName("TxtGraphScale");
            _txtGraphNow       = (TextBlock)_rootBorder.FindName("TxtGraphNow");
            _graphDotPrimary   = (Ellipse)_rootBorder.FindName("GraphDotPrimary");
            _graphDotSecondary = (Ellipse)_rootBorder.FindName("GraphDotSecondary");

            _mLbl1 = (TextBlock)_rootBorder.FindName("MLbl1"); _mVal1 = (TextBlock)_rootBorder.FindName("MVal1");
            _mLbl2 = (TextBlock)_rootBorder.FindName("MLbl2"); _mVal2 = (TextBlock)_rootBorder.FindName("MVal2");
            _mLbl3 = (TextBlock)_rootBorder.FindName("MLbl3"); _mVal3 = (TextBlock)_rootBorder.FindName("MVal3");
            _mLbl4 = (TextBlock)_rootBorder.FindName("MLbl4"); _mVal4 = (TextBlock)_rootBorder.FindName("MVal4");

            _txtGpuSummary    = (TextBlock)_rootBorder.FindName("TxtGpuSummary");
            _insGpuLbl        = (TextBlock)_rootBorder.FindName("InsGpuLbl");
            _insCpuT          = (TextBlock)_rootBorder.FindName("InsCpuT");
            _insGpuT          = (TextBlock)_rootBorder.FindName("InsGpuT");
            _insSocT          = (TextBlock)_rootBorder.FindName("InsSocT");
            _insMemT          = (TextBlock)_rootBorder.FindName("InsMemT");
            _insChgT          = (TextBlock)_rootBorder.FindName("InsChgT");
            _insPalmT         = (TextBlock)_rootBorder.FindName("InsPalmT");
            _insFans          = (TextBlock)_rootBorder.FindName("InsFans");
            _insBatElec       = (TextBlock)_rootBorder.FindName("InsBatElec");
            _insPowerWall     = (TextBlock)_rootBorder.FindName("InsPowerWall");
            _txtBatHealthFull = (TextBlock)_rootBorder.FindName("TxtBatHealthFull");

            // View 3 bindings
            _kbdTrackGrid     = (Grid)_rootBorder.FindName("KbdTrackGrid");
            _kbdSliderPill    = (Border)_rootBorder.FindName("KbdSliderPill");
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

            // Layout-dependent redraws
            _batRailCanvas.SizeChanged   += delegate { RenderBatteryRail(); };
            _graphCanvas.SizeChanged     += delegate { RenderGraph(); };
            _perfTrackGrid.SizeChanged   += delegate { UpdatePerfSliderVisual((int)_host.CurrentPerfTier, false); };
            _chargeTrackGrid.SizeChanged += delegate { UpdateChargeSliderVisual(GetChargeIndex(), false); };
            _domTrackGrid.SizeChanged    += delegate { UpdateDomSliderVisual(_activeDomain, false); };
            _kbdTrackGrid.SizeChanged    += delegate { UpdateKbdSliderVisual(ClampKbd(_host.KbdBacklightLevel), false); };

            // Navigation
            _btnTopStatus.Click                                       += delegate { SwitchView(VIEW_MONITOR); };
            ((Button)_rootBorder.FindName("BtnOpenMonitor")).Click    += delegate { SwitchView(VIEW_MONITOR); };
            ((Button)_rootBorder.FindName("BtnOpenSettings")).Click   += delegate { SwitchView(VIEW_SETTINGS); };
            ((Button)_rootBorder.FindName("BtnMonBack")).Click        += delegate { SwitchView(VIEW_MAIN); };
            ((Button)_rootBorder.FindName("BtnBack")).Click           += delegate { SwitchView(VIEW_MAIN); };
            ((Button)_rootBorder.FindName("BtnMonToSet")).Click       += delegate { SwitchView(VIEW_SETTINGS); };
            ((Button)_rootBorder.FindName("BtnSetToMon")).Click       += delegate { SwitchView(VIEW_MONITOR); };
            ((Button)_rootBorder.FindName("BtnRefresh")).Click        += delegate { _host.RefreshAllAsync(true); };
            ((Button)_rootBorder.FindName("BtnMonRefresh")).Click     += delegate { _host.RefreshAllAsync(true); };
            ((Button)_rootBorder.FindName("BtnSetRefresh")).Click     += delegate { _host.RefreshAllAsync(true); };
            ((Button)_rootBorder.FindName("BtnNahimic")).Click        += delegate { HardwareControls.LaunchNahimic(); HideFlyout(); };
            ((Button)_rootBorder.FindName("BtnExit")).Click           += delegate { _host.ExitApplication(); };

            // Main controls
            _btnModeEco.Click   += delegate { _host.SetPerfTierAsync(PerfTier.QuietMeeting); };
            _btnModeBal.Click   += delegate { _host.SetPerfTierAsync(PerfTier.BalancedOffice); };
            _btnModeTurbo.Click += delegate { _host.SetPerfTierAsync(PerfTier.FullBoost); };

            _segAdaptive.Click += delegate { if (SettingsStore.GetMode() != ChargeControlMode.Adaptive)  _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            _segFull.Click     += delegate { if (SettingsStore.GetMode() != ChargeControlMode.FullOnce)  _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };
            _segProtect.Click  += delegate { if (SettingsStore.GetMode() != ChargeControlMode.Protect70) _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };

            _tileMic.Click   += delegate { _host.ToggleMicMuteAsync(); };
            _tileAwake.Click += delegate { _host.ToggleKeepAwake(); };
            _tileHz.Click    += delegate { _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(700); _host.ToggleRefreshRateAsync(); };
            _tileAudio.Click += delegate { _host.CycleAudioModeAsync(); };

            // Monitor domain tabs
            _domBtnCpu.Click   += delegate { _activeDomain = 0; RenderFromHostSnapshot(); };
            _domBtnTherm.Click += delegate { _activeDomain = 1; RenderFromHostSnapshot(); };
            _domBtnStore.Click += delegate { _activeDomain = 2; RenderFromHostSnapshot(); };
            _domBtnNet.Click   += delegate { _activeDomain = 3; RenderFromHostSnapshot(); };

            // Settings & peripherals
            _btnKbd0.Click += delegate { SetKbdLevelTarget(0); };
            _btnKbd1.Click += delegate { SetKbdLevelTarget(1); };
            _btnKbd2.Click += delegate { SetKbdLevelTarget(2); };
            _chkFnLock.Click     += delegate { _host.ToggleFnLockAsync(); };
            _btnKbdTimeout.Click += delegate { _host.CycleKeyboardTimeoutAsync(); };
            _chkMeetingAuto.Click += delegate { _host.SetMeetingAutoEnabledAsync(_chkMeetingAuto.IsChecked == true); };

            _chkAutoStart.Click += delegate
            {
                bool target = _chkAutoStart.IsChecked == true;
                Task.Run(delegate
                {
                    try
                    {
                        TaskSchedulerHelper.SetAutoStart(target, Forms.Application.ExecutablePath);
                        Dispatcher.BeginInvoke((Action)delegate { _txtScheduleRule.Text = target ? "已启用开机自启" : "已关闭开机自启"; });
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

        private void SetKbdLevelTarget(int target)
        {
            _host.SetKeyboardBacklightLevelAsync(target);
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
            _lastPerfIndex = -1;
            _lastChargeIndex = -1;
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
            double measuredH = DesiredSize.Height > 40 ? DesiredSize.Height : 360;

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

            if (view == VIEW_MONITOR)
            {
                UpdateDomSliderVisual(_activeDomain, false);
                RenderGraph();
            }
            else if (view == VIEW_SETTINGS)
            {
                UpdateKbdSliderVisual(ClampKbd(_host.KbdBacklightLevel), false);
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

        private int GetChargeIndex()
        {
            ChargeControlMode m = SettingsStore.GetMode();
            if (m == ChargeControlMode.FullOnce)  return 1;
            if (m == ChargeControlMode.Protect70) return 2;
            return 0;
        }

        private Color GetModeColor(int perfIdx)
        {
            if (perfIdx == 0) return (Color)Resources["EcoColor"];
            if (perfIdx == 2) return (Color)Resources["TurboColor"];
            return (Color)Resources["AccentColor"];
        }

        private void AnimateSegmentedPill(Grid track, TranslateTransform tx, int count, int idx, bool animate)
        {
            double trackW = (track.ActualWidth > 40) ? track.ActualWidth : 306.0;
            double targetX = (trackW / count) * idx;
            if (animate && IsVisible)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            }
            else
            {
                tx.BeginAnimation(TranslateTransform.XProperty, null);
                tx.X = targetX;
            }
        }

        private void UpdatePerfSliderVisual(int perfIdx, bool animate)
        {
            AnimateSegmentedPill(_perfTrackGrid, _perfSliderTx, 3, perfIdx, animate);

            Color mc = GetModeColor(perfIdx);
            Color pillFill = _isDarkTheme
                ? Color.FromArgb(44, mc.R, mc.G, mc.B)
                : Color.FromArgb(30, mc.R, mc.G, mc.B);
            Color pillRim = Color.FromArgb(_isDarkTheme ? (byte)108 : (byte)86, mc.R, mc.G, mc.B);

            if (animate && IsVisible)
            {
                _perfPillBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(pillFill, TimeSpan.FromMilliseconds(190)));
                _perfPillBorderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(pillRim, TimeSpan.FromMilliseconds(190)));
            }
            else
            {
                _perfPillBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _perfPillBrush.Color = pillFill;
                _perfPillBorderBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _perfPillBorderBrush.Color = pillRim;
            }

            SetSegLabel(_lblModeEco,   perfIdx == 0);
            SetSegLabel(_lblModeBal,   perfIdx == 1);
            SetSegLabel(_lblModeTurbo, perfIdx == 2);
        }

        private void UpdateChargeSliderVisual(int idx, bool animate)
        {
            ChargeControlMode mode = SettingsStore.GetMode();
            if (mode == ChargeControlMode.Custom)
            {
                _chargeSliderPill.Visibility = Visibility.Hidden;
            }
            else
            {
                _chargeSliderPill.Visibility = Visibility.Visible;
                AnimateSegmentedPill(_chargeTrackGrid, _chargeSliderTx, 3, idx, animate);
            }

            SetSegLabel(_lblSegAdaptive, mode == ChargeControlMode.Adaptive);
            SetSegLabel(_lblSegFull,     mode == ChargeControlMode.FullOnce);
            SetSegLabel(_lblSegProtect,  mode == ChargeControlMode.Protect70);
        }

        private void UpdateDomSliderVisual(int idx, bool animate)
        {
            AnimateSegmentedPill(_domTrackGrid, _domSliderTx, 4, idx, animate);
            SetSegLabel(_lblDomCpu,   idx == 0);
            SetSegLabel(_lblDomTherm, idx == 1);
            SetSegLabel(_lblDomStore, idx == 2);
            SetSegLabel(_lblDomNet,   idx == 3);
        }

        private void UpdateKbdSliderVisual(int idx, bool animate)
        {
            AnimateSegmentedPill(_kbdTrackGrid, _kbdSliderTx, 3, idx, animate);
            SetSegLabel(_lblKbd0, idx == 0);
            SetSegLabel(_lblKbd1, idx == 1);
            SetSegLabel(_lblKbd2, idx == 2);
        }

        private void SetSegLabel(TextBlock tb, bool active)
        {
            tb.Foreground = active ? (Brush)Resources["TextPrimaryBrush"] : (Brush)Resources["TextMutedBrush"];
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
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
            Brush ledOff  = (Brush)Resources["LedOffBrush"];

            // --- View 1: Hero ---
            int pct = p.Percent >= 0 ? p.Percent : t.BatteryPercent;
            _txtBatPct.Text = pct + "%";

            int mainT = (t.CpuTempC > 0) ? t.CpuTempC : t.BatteryTempC;
            _txtTopStatus.Text = (mainT > 0)
                ? string.Format("{0}°C · {1}%", mainT, t.CpuLoadPct)
                : string.Format("CPU {0}%", t.CpuLoadPct);

            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowChgBg"];
                _txtFlowBadge.Foreground    = eco;
                _txtFlowBadge.Text          = (t.PowerWatts > 0.2) ? string.Format("充电 +{0:F1}W", t.PowerWatts) : "充电中";

                var parts = new List<string>();
                if (!string.IsNullOrEmpty(t.EtaText)) parts.Add(t.EtaText);
                if (t.PdVolts > 1.0) parts.Add("PD " + t.PdVolts.ToString("F0") + "V");
                else if (t.CpuPackageWatts > 0.1) parts.Add("CPU " + t.CpuPackageWatts.ToString("F1") + "W");
                _txtPowerMeta.Text = string.Join(" · ", parts.ToArray());
            }
            else if (t.FlowKind == PowerFlowKind.DcDischarging)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowDisBg"];
                _txtFlowBadge.Foreground    = turbo;
                double drawW = (t.SystemWatts > 0.2) ? t.SystemWatts : Math.Abs(t.PowerWatts);
                _txtFlowBadge.Text = (drawW > 0.2) ? string.Format("耗电 −{0:F1}W", drawW) : "离电供电";

                var parts = new List<string>();
                if (!string.IsNullOrEmpty(t.EtaText)) parts.Add("续航 " + t.EtaText);
                if (t.CpuPackageWatts > 0.1) parts.Add("CPU " + t.CpuPackageWatts.ToString("F1") + "W");
                _txtPowerMeta.Text = string.Join(" · ", parts.ToArray());
            }
            else
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowNeutralBg"];
                _txtFlowBadge.Foreground    = (Brush)Resources["TextSecondaryBrush"];
                _txtFlowBadge.Text          = "停充直供";

                var parts = new List<string>();
                if (t.PdVolts > 1.0) parts.Add("PD " + t.PdVolts.ToString("F0") + "V");
                if (t.CpuPackageWatts > 0.1) parts.Add("CPU " + t.CpuPackageWatts.ToString("F1") + "W");
                _txtPowerMeta.Text = string.Join(" · ", parts.ToArray());
            }

            if (!string.IsNullOrEmpty(_host.EcErrorText))
            {
                _txtEcCaption.Text = "EC 需管理员权限";
                _txtEcCaption.Foreground = warn;
            }
            else if (!string.IsNullOrEmpty(_host.StandbyAuditNote))
            {
                _txtEcCaption.Text = _host.StandbyAuditNote;
                _txtEcCaption.Foreground = warn;
            }
            else if (_host.HasLimit)
            {
                _txtEcCaption.Text = (_host.LastLimit.Upper == 100 && _host.LastLimit.Lower == 0)
                    ? "EC 不限充 (100%)"
                    : string.Format("EC 护电 {0}–{1}%", _host.LastLimit.Lower, _host.LastLimit.Upper);
                _txtEcCaption.Foreground = (Brush)Resources["TextMutedBrush"];
            }
            else
            {
                _txtEcCaption.Text = "EC 读取中";
                _txtEcCaption.Foreground = (Brush)Resources["TextMutedBrush"];
            }

            RenderBatteryRail();

            // --- View 1: 性能模式 ---
            int pIdx = (int)_host.CurrentPerfTier;
            _txtPerfMeta.Text = (pIdx == 0)
                ? "静音 · 2.4GHz"
                : (pIdx == 1
                    ? (p.OnAc ? "STAPM 35W" : "均衡 · 3.5GHz")
                    : (p.OnAc ? "STAPM 50W" : "全速 · 35W"));
            bool perfChanged = (_lastPerfIndex >= 0 && _lastPerfIndex != pIdx);
            _lastPerfIndex = pIdx;
            UpdatePerfSliderVisual(pIdx, perfChanged);

            // --- View 1: 充电保护 ---
            ChargeControlMode cmode = SettingsStore.GetMode();
            if (cmode == ChargeControlMode.FullOnce)
            {
                DateTime? until = SettingsStore.GetFullUntilUtc();
                TimeSpan rem = until.HasValue ? (until.Value - DateTime.UtcNow) : TimeSpan.Zero;
                _txtChargeMeta.Text = string.Format("剩余 {0}h{1:D2}m 自动恢复", (int)Math.Max(0, rem.TotalHours), Math.Max(0, rem.Minutes));
            }
            else if (cmode == ChargeControlMode.Protect70)
            {
                _txtChargeMeta.Text = "长效护电 40–70%";
            }
            else if (cmode == ChargeControlMode.Custom)
            {
                byte cl, cu;
                SettingsStore.GetCustomRange(out cl, out cu);
                _txtChargeMeta.Text = string.Format("自定义 {0}–{1}%", cl, cu);
            }
            else
            {
                _txtChargeMeta.Text = "工作日 80+ · 其余 70";
            }

            int cIdx = GetChargeIndex();
            bool chargeChanged = (_lastChargeIndex >= 0 && _lastChargeIndex != cIdx);
            _lastChargeIndex = cIdx;
            UpdateChargeSliderVisual(cIdx, chargeChanged);

            // --- View 1: 2×2 高频开关 ---
            _icoMic.Text = _host.MicMuted ? "\uEC54" : "\uE720";
            _subMic.Text = _host.MicMuted ? "已静音" : "开启";
            SetTileState(_tileMic, _icoMic, _ledMic, _host.MicMuted, true);

            _subAwake.Text = _host.KeepAwakeOn ? "常亮" : "关闭";
            SetTileState(_tileAwake, _icoAwake, _ledAwake, _host.KeepAwakeOn, false);

            bool highHz = (d.CurrentHz > d.MinHz && d.MaxHz > d.MinHz);
            _subHz.Text = d.CurrentHz + " Hz";
            SetTileState(_tileHz, _icoHz, _ledHz, highHz, false);

            NahimicAudioMode am = _host.AudioMode;
            _subAudio.Text = TrayHost.FormatAudioMode(am);
            bool audioOn = (am != NahimicAudioMode.Unavailable && am != NahimicAudioMode.PureOff);
            SetTileBorderOnly(_tileAudio, _icoAudio, audioOn);
            int aIdx = (am == NahimicAudioMode.Unavailable) ? 0 : ((int)am + 1);
            _pipA1.Background = (aIdx == 1) ? accent : ledOff;
            _pipA2.Background = (aIdx == 2) ? accent : ledOff;
            _pipA3.Background = (aIdx == 3) ? accent : ledOff;
            _pipA4.Background = (aIdx == 4) ? accent : ledOff;

            // --- View 1: 极简底栏 ---
            if (t.FullCapMwh > 0 && t.DesignCapMwh > 0)
            {
                _txtFooterSpec.Text = string.Format("健康 {0:F0}% · {1} 次", t.HealthPercent, t.CycleCount);
                _txtBatHealthFull.Text = string.Format("电芯 {0:F1} / {1:F1} Wh ({2:F1}%) · 循环 {3} 次",
                    t.FullCapMwh / 1000.0, t.DesignCapMwh / 1000.0, t.HealthPercent, t.CycleCount);
            }

            // --- View 2: 监控与传感器 ---
            bool domChanged = (_lastDomIndex >= 0 && _lastDomIndex != _activeDomain);
            _lastDomIndex = _activeDomain;
            UpdateDomSliderVisual(_activeDomain, domChanged);
            UpdateMonitorDomainCards(t);
            if (_currentView == VIEW_MONITOR) RenderGraph();

            int gpuMemSum = t.GpuDedMemMb + t.GpuSharedMemMb;
            _txtGpuSummary.Text = (gpuMemSum > 0)
                ? string.Format("Vega 核显 {0}% · 显存 {1}M", t.GpuLoadPct, gpuMemSum)
                : string.Format("Vega 核显 {0}%", t.GpuLoadPct);

            _insCpuT.Text  = FormatTemp(t.CpuTempC);
            if (t.GpuTempC > 0)
            {
                _insGpuLbl.Text = "核显";
                _insGpuT.Text   = FormatTemp(t.GpuTempC);
            }
            else if (t.BoardTempC > 0)
            {
                _insGpuLbl.Text = "主板 (TP0A)";
                _insGpuT.Text   = FormatTemp(t.BoardTempC);
            }
            else
            {
                _insGpuLbl.Text = "显存 (专/共)";
                _insGpuT.Text   = (gpuMemSum > 0)
                    ? string.Format("{0} / {1}M", t.GpuDedMemMb, t.GpuSharedMemMb)
                    : "--";
            }
            _insSocT.Text  = FormatTemp(t.SocTempC);
            _insMemT.Text  = FormatTemp(t.MemTempC);
            _insChgT.Text  = FormatTemp(t.ChargerTempC);
            _insPalmT.Text = (t.PalmTempC > 0 || t.BatteryTempC > 0)
                ? string.Format("{0} / {1} °C", (t.PalmTempC > 0 ? t.PalmTempC.ToString() : "--"), (t.BatteryTempC > 0 ? t.BatteryTempC.ToString() : "--"))
                : "--";
            _insFans.Text  = (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
                ? string.Format("{0} / {1}", Math.Max(0, t.Fan0Rpm), Math.Max(0, t.Fan1Rpm))
                : "需管理员";
            _insBatElec.Text = (t.BatteryVolts > 5.0)
                ? string.Format("{0:F2}V {1:+#;-#;0}mA", t.BatteryVolts, t.BatteryCurrentMa)
                : ((t.FullCapMwh > 0) ? ((t.FullCapMwh / 1000.0).ToString("F1") + " Wh") : "--");
            _insPowerWall.Text = (t.PdVolts > 1.0)
                ? string.Format("{0}W · {1:F0}V", t.StapmLimitW, t.PdVolts)
                : string.Format("{0}W", t.StapmLimitW);

            // --- View 3: 设置与外设 ---
            int kLv = ClampKbd(_host.KbdBacklightLevel);
            bool kbdChanged = (_lastKbdIndex >= 0 && _lastKbdIndex != kLv);
            _lastKbdIndex = kLv;
            UpdateKbdSliderVisual(kLv, kbdChanged);

            _suppressUi = true;
            _chkFnLock.IsChecked = _host.FnLockOn;
            _suppressUi = false;

            int kSec = _host.KbdTimeoutSec;
            _btnKbdTimeout.Content = (kSec == 0) ? "常亮" : ((kSec >= 60 && kSec % 60 == 0) ? ((kSec / 60) + "m") : (kSec + "s"));
        }

        private void UpdateMonitorDomainCards(HardwareTelemetry t)
        {
            if (_activeDomain == 0)
            {
                _mLbl1.Text = "CPU 负载"; _mVal1.Text = t.CpuLoadPct + "%";
                _mLbl2.Text = "封装功耗"; _mVal2.Text = (t.CpuPackageWatts > 0.1) ? (t.CpuPackageWatts.ToString("F1") + " W") : "--";
                _mLbl3.Text = "当前主频"; _mVal3.Text = (t.CpuFreqGhz > 0) ? (t.CpuFreqGhz.ToString("F2") + " GHz") : "--";
                _mLbl4.Text = "STAPM 墙"; _mVal4.Text = t.StapmLimitW + " W";
            }
            else if (_activeDomain == 1)
            {
                _mLbl1.Text = "CPU 温度"; _mVal1.Text = FormatTemp(t.CpuTempC);
                if (t.GpuTempC > 0) { _mLbl2.Text = "核显温度"; _mVal2.Text = FormatTemp(t.GpuTempC); }
                else if (t.BoardTempC > 0) { _mLbl2.Text = "主板温度"; _mVal2.Text = FormatTemp(t.BoardTempC); }
                else { _mLbl2.Text = "核显 3D 负载"; _mVal2.Text = t.GpuLoadPct + "%"; }
                _mLbl3.Text = "供电温度"; _mVal3.Text = FormatTemp(t.SocTempC);
                _mLbl4.Text = "双风扇 RPM";
                _mVal4.Text = (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
                    ? string.Format("{0} / {1}", Math.Max(0, t.Fan0Rpm), Math.Max(0, t.Fan1Rpm))
                    : "需管理员";
            }
            else if (_activeDomain == 2)
            {
                _mLbl1.Text = "内存占用"; _mVal1.Text = string.Format("{0:F1}/{1:F0}G ({2}%)", t.RamUsedGb, t.RamTotalGb, t.RamLoadPct);
                _mLbl2.Text = "磁盘读取"; _mVal2.Text = t.DiskReadMBs.ToString("F1") + " MB/s";
                _mLbl3.Text = "磁盘写入"; _mVal3.Text = t.DiskWriteMBs.ToString("F1") + " MB/s";
                _mLbl4.Text = "C 盘可用"; _mVal4.Text = (t.DiskCFreeGb > 0) ? (t.DiskCFreeGb.ToString("F0") + " GB") : "--";
            }
            else
            {
                _mLbl1.Text = "连接方式"; _mVal1.Text = t.NetConnected ? t.NetKind : "未连接";
                _mLbl2.Text = "链路速率"; _mVal2.Text = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "--";
                _mLbl3.Text = "实时下行"; _mVal3.Text = t.NetConnected ? (FormatSpeed(t.NetDownKBs) + "/s") : "--";
                _mLbl4.Text = "实时上行"; _mVal4.Text = t.NetConnected ? (FormatSpeed(t.NetUpKBs) + "/s") : "--";
            }
        }

        private static string FormatTemp(int c)
        {
            return (c > 0) ? (c + " °C") : "--";
        }

        private void SetTileState(Button tile, TextBlock icon, Ellipse led, bool isOn, bool isCritical)
        {
            if (isCritical && isOn)
            {
                tile.Background  = (Brush)Resources["TileCritBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileCritStrokeBrush"];
                icon.Foreground  = (Brush)Resources["CriticalBrush"];
                led.Fill         = (Brush)Resources["CriticalBrush"];
            }
            else if (isOn)
            {
                tile.Background  = (Brush)Resources["TileOnBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileOnStrokeBrush"];
                icon.Foreground  = (Brush)Resources["AccentBrush"];
                led.Fill         = (Brush)Resources["AccentBrush"];
            }
            else
            {
                tile.Background  = (Brush)Resources["TileIdleBgBrush"];
                tile.BorderBrush = (Brush)Resources["TileIdleStrokeBrush"];
                icon.Foreground  = (Brush)Resources["IconOffBrush"];
                led.Fill         = (Brush)Resources["LedOffBrush"];
            }
        }

        private void SetTileBorderOnly(Button tile, TextBlock icon, bool isOn)
        {
            tile.Background  = isOn ? (Brush)Resources["TileOnBgBrush"]     : (Brush)Resources["TileIdleBgBrush"];
            tile.BorderBrush = isOn ? (Brush)Resources["TileOnStrokeBrush"] : (Brush)Resources["TileIdleStrokeBrush"];
            icon.Foreground  = isOn ? (Brush)Resources["AccentBrush"]       : (Brush)Resources["IconOffBrush"];
        }

        private static string FormatSpeed(double kbs)
        {
            if (kbs >= 1024.0) return (kbs / 1024.0).ToString("F1") + "M";
            if (kbs >= 10.0)   return ((int)Math.Round(kbs)) + "K";
            if (kbs >= 0.5)    return kbs.ToString("F0") + "K";
            return "0K";
        }

        private void RenderGraph()
        {
            if (_graphCanvas == null) return;
            _graphCanvas.Children.Clear();

            double w = (_graphCanvas.ActualWidth > 60) ? _graphCanvas.ActualWidth : 314.0;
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
            double[] secondary = null;
            double minV = 0.0, maxV = 100.0;
            double secMax = 50.0;
            Color curveColor = GetModeColor((int)_host.CurrentPerfTier);

            if (_activeDomain == 0)
            {
                series = cpuArr;
                secondary = pwrArr;
                double pPeak = 0;
                for (int i = 0; i < pwrArr.Length; i++) if (pwrArr[i] > pPeak) pPeak = pwrArr[i];
                secMax = Math.Max(35.0, Math.Ceiling(pPeak / 10.0) * 10.0);
                _txtGraphScale.Text = "CPU 100% · 60s";
                _txtGraphNow.Text   = (pwrArr.Length > 0) ? string.Format("功耗 {0:F1}W", pwrArr[pwrArr.Length - 1]) : "";
            }
            else if (_activeDomain == 1)
            {
                series = tmpArr;
                minV = 25.0; maxV = 95.0;
                int lastT = (tmpArr.Length > 0) ? (int)tmpArr[tmpArr.Length - 1] : 50;
                _txtGraphScale.Text = "25–95 °C · 60s";
                _txtGraphNow.Text   = lastT + " °C";
                curveColor = (lastT >= 72) ? (Color)Resources["TurboColor"] : (Color)Resources["EcoColor"];
            }
            else if (_activeDomain == 2)
            {
                series = dskArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(10.0, Math.Ceiling((peak * 1.25) / 10.0) * 10.0);
                _txtGraphScale.Text = string.Format("0–{0:F0} MB/s · 60s", maxV);
                _txtGraphNow.Text   = (series.Length > 0) ? (series[series.Length - 1].ToString("F1") + " MB/s") : "";
                curveColor = (Color)Resources["AccentColor"];
            }
            else
            {
                series = netArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(256.0, Math.Ceiling((peak * 1.25) / 256.0) * 256.0);
                _txtGraphScale.Text = "0–" + FormatSpeed(maxV) + "/s · 60s";
                _txtGraphNow.Text   = (series.Length > 0) ? (FormatSpeed(series[series.Length - 1]) + "/s") : "";
                curveColor = (Color)Resources["AccentColor"];
            }

            if (_graphDotPrimary != null)
            {
                SolidColorBrush pb = new SolidColorBrush(curveColor);
                pb.Freeze();
                _graphDotPrimary.Fill = pb;
            }
            if (_graphDotSecondary != null)
            {
                _graphDotSecondary.Visibility = (secondary != null && secondary.Length >= 2) ? Visibility.Visible : Visibility.Collapsed;
            }

            if (series == null || series.Length == 0) return;
            if (series.Length == 1) series = new double[] { series[0], series[0] };

            int n = series.Length;
            double padTop = 20.0, padBot = 4.0, padRight = 5.0;
            double plotW = Math.Max(20.0, w - padRight);
            double plotH = Math.Max(16.0, h - padTop - padBot);

            if (secondary != null && secondary.Length >= 2)
            {
                int sn = secondary.Length;
                Point[] sPts = new Point[sn];
                for (int i = 0; i < sn; i++)
                {
                    double x = (sn > 1) ? (plotW * i / (sn - 1)) : plotW;
                    double norm = Math.Max(0.0, Math.Min(1.0, secondary[i] / secMax));
                    sPts[i] = new Point(x, padTop + plotH * (1.0 - norm));
                }
                _graphCanvas.Children.Add(new Path
                {
                    Data = BuildSmoothSpline(sPts, false, h),
                    Stroke = (Brush)Resources["TurboBrush"],
                    StrokeThickness = 1.2,
                    Opacity = 0.55
                });
            }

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

            double w = (_batRailCanvas.ActualWidth > 60) ? _batRailCanvas.ActualWidth : 310.0;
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
