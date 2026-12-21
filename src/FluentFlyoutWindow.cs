using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

        private readonly TrayHost _host;
        private readonly DispatcherTimer _liveTimer;

        private bool _forceClosing;
        private bool _suppressUi;
        private DateTime _ignoreDeactivateUntil = DateTime.MinValue;
        private double _anchorBottomDip;
        private double _anchorRightDip;
        private bool _hasAnchor;
        private bool _isDarkTheme = true;

        // 4 大交互硬件域: 0=处理器, 1=散热, 2=存储, 3=网络
        private int _activeDomain = 0;
        private int _lastPerfIndex = -1;
        private int _lastChargeIndex = -1;

        public DateTime LastDeactivateUtc { get; private set; }

        private int _customLower = 60;
        private int _customUpper = 80;

        // Visual roots & mode atmosphere
        private Border _rootBorder;
        private Grid _viewHost;
        private FrameworkElement _mainView;
        private FrameworkElement _settingsView;
        private Border _modeTopRibbon;
        private Border _modeAmbientWash;
        private SolidColorBrush _modeRibbonBrush;
        private SolidColorBrush _modeWashBrush;

        // Tier 1A: Compute & Thermal Cabin
        private Grid _perfTrackGrid;
        private Border _perfSliderPill;
        private TranslateTransform _perfSliderTx;
        private SolidColorBrush _perfPillBrush;
        private SolidColorBrush _perfPillBorderBrush;
        private Button _btnModeEco, _btnModeBal, _btnModeTurbo;
        private TextBlock _lblModeEco, _lblModeBal, _lblModeTurbo;

        // 4 Interactive Domain Selector Cards (Master)
        private Button _domBtnCpu, _domBtnTherm, _domBtnStore, _domBtnNet;
        private TextBlock _domCpuVal, _domCpuSub;
        private TextBlock _domThermVal, _domThermSub;
        private TextBlock _domStoreVal, _domStoreSub;
        private TextBlock _domNetVal, _domNetSub;
        private Border _domBarCpu, _domBarTherm, _domBarStore, _domBarNet;
        private Border _domTrkCpu;

        // Unified 60s Graph + Domain Detail Strip (Detail)
        private Canvas _graphCanvas;
        private TextBlock _txtGraphScale, _txtGraphPeak, _txtDomainDetail;

        // Tier 1B: Power-Flow & EC Battery Guard Cabin
        private TextBlock _txtBatPct, _txtFlowBadge, _txtPowerChain, _txtEcBadge;
        private Border _flowBadgeBorder;
        private Canvas _batRailCanvas;
        private Grid _chargeTrackGrid;
        private Border _chargeSliderPill;
        private TranslateTransform _chargeSliderTx;
        private Button _segAdaptive, _segFull, _segProtect;
        private TextBlock _lblSegAdaptive, _lblSegFull, _lblSegProtect;

        // Tier 2: 3x2 Restrained Architectural Hardware Toggles
        private Button _tileMic, _tileAwake, _tileHz, _tileAudio, _tileKbd, _tileFnLock;
        private TextBlock _icoMic, _subMic;
        private TextBlock _icoAwake, _subAwake;
        private TextBlock _icoHz, _subHz;
        private TextBlock _icoAudio, _subAudio;
        private TextBlock _icoKbd, _subKbd;
        private TextBlock _icoFnLock, _subFnLock;
        private Ellipse _ledMic, _ledAwake, _ledHz, _ledFnLock;
        private Border _pipA1, _pipA2, _pipA3, _pipA4;
        private Border _pipK1, _pipK2;

        // Footer
        private TextBlock _txtFooterSpec;

        // Tier 3: Settings & Deep EC Sensor Inspector
        private CheckBox _chkAutoStart, _chkMeetingAuto;
        private Button _btnKbdTimeout;
        private Slider _meetTargetSlider;
        private TextBlock _txtMeetTargetPct, _txtCustomLower, _txtCustomUpper, _txtScheduleRule;
        private TextBlock _insCpuT, _insGpuT, _insSocT, _insMemT, _insChgT, _insPalmT, _insFans, _insBatElec, _insPowerWall;

        public FluentFlyoutWindow(TrayHost host)
        {
            _host = host;
            LastDeactivateUtc = DateTime.MinValue;

            Title = "MagicHub";
            Width = 380;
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
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) HideFlyout(); };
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
            RenderFromHostSnapshot();
        }

        public void ApplyThemeResources(bool dark)
        {
            _isDarkTheme = dark;

            // 克制精密仪表色系：92% 中性建筑磨砂玻璃 + 8% 精准信号色（绝不整块糊亮青砖块）
            Color signalBlue  = dark ? Color.FromRgb(96, 165, 250)  : Color.FromRgb(37, 99, 235);
            Color signalEco   = dark ? Color.FromRgb(52, 211, 153)  : Color.FromRgb(5, 150, 105);
            Color signalTurbo = dark ? Color.FromRgb(251, 146, 60)  : Color.FromRgb(217, 119, 6);
            Color signalWarn  = dark ? Color.FromRgb(250, 204, 21)  : Color.FromRgb(180, 83, 9);
            Color signalCrit  = dark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38);

            Resources["AccentColor"]   = signalBlue;
            Resources["EcoColor"]      = signalEco;
            Resources["TurboColor"]    = signalTurbo;
            Resources["AccentBrush"]     = new SolidColorBrush(signalBlue);
            Resources["PrimaryBtnBrush"] = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            Resources["EcoBrush"]      = new SolidColorBrush(signalEco);
            Resources["TurboBrush"]    = new SolidColorBrush(signalTurbo);
            Resources["WarnBrush"]     = new SolidColorBrush(signalWarn);
            Resources["CriticalBrush"] = new SolidColorBrush(signalCrit);

            if (dark)
            {
                Resources["SurfaceBrush"]         = new SolidColorBrush(Color.FromArgb(204, 20, 22, 27));
                Resources["SurfaceStrokeBrush"]   = MakeVerticalBorder(Color.FromArgb(38, 255, 255, 255), Color.FromArgb(16, 255, 255, 255));
                Resources["CabinBgBrush"]         = new SolidColorBrush(Color.FromArgb(13, 255, 255, 255));
                Resources["CabinStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["WellBgBrush"]          = new SolidColorBrush(Color.FromArgb(76, 0, 0, 0));
                Resources["GraphBgBrush"]         = new SolidColorBrush(Color.FromArgb(54, 0, 0, 0));
                Resources["GraphStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255));
                Resources["GraphGridBrush"]       = new SolidColorBrush(Color.FromArgb(13, 255, 255, 255));

                Resources["DomIdleBgBrush"]       = new SolidColorBrush(Color.FromArgb(8, 255, 255, 255));
                Resources["DomIdleStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(12, 255, 255, 255));
                Resources["DomActiveBgBrush"]     = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                Resources["DomActiveStrokeBrush"] = new SolidColorBrush(Color.FromArgb(95, signalBlue.R, signalBlue.G, signalBlue.B));

                Resources["TileIdleBgBrush"]      = new SolidColorBrush(Color.FromArgb(11, 255, 255, 255));
                Resources["TileIdleStrokeBrush"]  = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255));
                Resources["TileHoverBgBrush"]     = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
                Resources["TileOnBgBrush"]        = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                Resources["TileOnStrokeBrush"]    = new SolidColorBrush(Color.FromArgb(82, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]      = new SolidColorBrush(Color.FromArgb(34, 239, 68, 68));
                Resources["TileCritStrokeBrush"]  = new SolidColorBrush(Color.FromArgb(110, 248, 113, 113));

                Resources["ChargePillBgBrush"]    = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
                Resources["ChargePillRimBrush"]   = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
                Resources["FooterTintBrush"]      = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0));
                Resources["DividerBrush"]         = new SolidColorBrush(Color.FromArgb(16, 255, 255, 255));
                Resources["TrackBgBrush"]         = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
                Resources["EcBandBrush"]          = new SolidColorBrush(Color.FromArgb(42, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]          = new SolidColorBrush(Color.FromArgb(215, 248, 250, 252));

                Resources["FlowNeutralBg"]        = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["FlowChgBg"]            = new SolidColorBrush(Color.FromArgb(30, 52, 211, 153));
                Resources["FlowDisBg"]            = new SolidColorBrush(Color.FromArgb(30, 251, 146, 60));

                Resources["TextPrimaryBrush"]     = new SolidColorBrush(Color.FromRgb(244, 246, 250));
                Resources["TextSecondaryBrush"]   = new SolidColorBrush(Color.FromRgb(178, 186, 200));
                Resources["TextMutedBrush"]       = new SolidColorBrush(Color.FromRgb(120, 128, 144));
                Resources["IconOffBrush"]         = new SolidColorBrush(Color.FromRgb(150, 158, 174));
                Resources["LedOffBrush"]          = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
                Resources["ThumbOuterBrush"]      = new SolidColorBrush(Color.FromRgb(56, 60, 68));
                Resources["ThumbBorderBrush"]     = new SolidColorBrush(Color.FromArgb(55, 255, 255, 255));
                Resources["ToggleOffBorder"]      = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255));
                Resources["ToggleOffKnob"]        = new SolidColorBrush(Color.FromRgb(196, 202, 214));
            }
            else
            {
                Resources["SurfaceBrush"]         = new SolidColorBrush(Color.FromArgb(218, 244, 246, 249));
                Resources["SurfaceStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(22, 15, 23, 42));
                Resources["CabinBgBrush"]         = new SolidColorBrush(Color.FromArgb(175, 255, 255, 255));
                Resources["CabinStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(16, 15, 23, 42));
                Resources["WellBgBrush"]          = new SolidColorBrush(Color.FromArgb(16, 15, 23, 42));
                Resources["GraphBgBrush"]         = new SolidColorBrush(Color.FromArgb(135, 248, 250, 252));
                Resources["GraphStrokeBrush"]     = new SolidColorBrush(Color.FromArgb(16, 15, 23, 42));
                Resources["GraphGridBrush"]       = new SolidColorBrush(Color.FromArgb(12, 15, 23, 42));

                Resources["DomIdleBgBrush"]       = new SolidColorBrush(Color.FromArgb(95, 248, 250, 252));
                Resources["DomIdleStrokeBrush"]   = new SolidColorBrush(Color.FromArgb(12, 15, 23, 42));
                Resources["DomActiveBgBrush"]     = new SolidColorBrush(Colors.White);
                Resources["DomActiveStrokeBrush"] = new SolidColorBrush(Color.FromArgb(95, signalBlue.R, signalBlue.G, signalBlue.B));

                Resources["TileIdleBgBrush"]      = new SolidColorBrush(Color.FromArgb(155, 255, 255, 255));
                Resources["TileIdleStrokeBrush"]  = new SolidColorBrush(Color.FromArgb(15, 15, 23, 42));
                Resources["TileHoverBgBrush"]     = new SolidColorBrush(Colors.White);
                Resources["TileOnBgBrush"]        = new SolidColorBrush(Colors.White);
                Resources["TileOnStrokeBrush"]    = new SolidColorBrush(Color.FromArgb(88, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["TileCritBgBrush"]      = new SolidColorBrush(Color.FromArgb(24, 220, 38, 38));
                Resources["TileCritStrokeBrush"]  = new SolidColorBrush(Color.FromArgb(95, 220, 38, 38));

                Resources["ChargePillBgBrush"]    = new SolidColorBrush(Colors.White);
                Resources["ChargePillRimBrush"]   = new SolidColorBrush(Color.FromArgb(20, 15, 23, 42));
                Resources["FooterTintBrush"]      = new SolidColorBrush(Color.FromArgb(12, 15, 23, 42));
                Resources["DividerBrush"]         = new SolidColorBrush(Color.FromArgb(15, 15, 23, 42));
                Resources["TrackBgBrush"]         = new SolidColorBrush(Color.FromArgb(22, 15, 23, 42));
                Resources["EcBandBrush"]          = new SolidColorBrush(Color.FromArgb(34, signalBlue.R, signalBlue.G, signalBlue.B));
                Resources["EcTickBrush"]          = new SolidColorBrush(Color.FromArgb(180, 15, 23, 42));

                Resources["FlowNeutralBg"]        = new SolidColorBrush(Color.FromArgb(14, 15, 23, 42));
                Resources["FlowChgBg"]            = new SolidColorBrush(Color.FromArgb(24, 5, 150, 105));
                Resources["FlowDisBg"]            = new SolidColorBrush(Color.FromArgb(24, 217, 119, 6));

                Resources["TextPrimaryBrush"]     = new SolidColorBrush(Color.FromRgb(15, 23, 42));
                Resources["TextSecondaryBrush"]   = new SolidColorBrush(Color.FromRgb(64, 76, 94));
                Resources["TextMutedBrush"]       = new SolidColorBrush(Color.FromRgb(116, 128, 146));
                Resources["IconOffBrush"]         = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                Resources["LedOffBrush"]          = new SolidColorBrush(Color.FromArgb(34, 15, 23, 42));
                Resources["ThumbOuterBrush"]      = new SolidColorBrush(Colors.White);
                Resources["ThumbBorderBrush"]     = new SolidColorBrush(Color.FromArgb(32, 15, 23, 42));
                Resources["ToggleOffBorder"]      = new SolidColorBrush(Color.FromArgb(105, 15, 23, 42));
                Resources["ToggleOffKnob"]        = new SolidColorBrush(Color.FromRgb(100, 116, 139));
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
        BorderThickness='1' CornerRadius='10' ClipToBounds='True'>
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
            <Border x:Name='bd' CornerRadius='5' Background='{TemplateBinding Background}'>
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

    <!-- 四大硬件域主从选择卡 -->
    <Style x:Key='DomainCardBtn' TargetType='Button'>
      <Setter Property='Height' Value='48'/>
      <Setter Property='Background' Value='{DynamicResource DomIdleBgBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource DomIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='VerticalContentAlignment' Value='Stretch'/>
      <Setter Property='Padding' Value='7,5,7,5'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='6' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}' RenderTransformOrigin='0.5,0.5'>
              <ContentPresenter/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.92'/>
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

    <!-- 二级克制建筑感快捷开关（不糊刺眼色块，靠微光边框 + 信号灯点区分状态） -->
    <Style x:Key='ArchTileBtn' TargetType='Button'>
      <Setter Property='Height' Value='44'/>
      <Setter Property='Background' Value='{DynamicResource TileIdleBgBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource TileIdleStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
      <Setter Property='VerticalContentAlignment' Value='Center'/>
      <Setter Property='Padding' Value='9,0,9,0'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='7' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}' RenderTransformOrigin='0.5,0.5'>
              <ContentPresenter VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource TileHoverBgBrush}'/>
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
            <Border x:Name='bd' CornerRadius='5' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>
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
            <Border x:Name='bd' CornerRadius='5' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>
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
                      Background='Transparent' BorderBrush='{DynamicResource ToggleOffBorder}' BorderThickness='1.1' VerticalAlignment='Center'>
                <Ellipse x:Name='knob' Width='10.5' Height='10.5' Fill='{DynamicResource ToggleOffKnob}' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='3,0,0,0'/>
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
    <!-- 顶部克制模式光晕与 1.5px 信号线 -->
    <Border x:Name='ModeAmbientWash' Height='46' VerticalAlignment='Top' IsHitTestVisible='False' Opacity='0.09'>
      <Border.OpacityMask>
        <LinearGradientBrush StartPoint='0,0' EndPoint='0,1'>
          <GradientStop Color='#FFFFFFFF' Offset='0'/>
          <GradientStop Color='#00FFFFFF' Offset='1'/>
        </LinearGradientBrush>
      </Border.OpacityMask>
    </Border>
    <Border x:Name='ModeTopRibbon' Height='1.5' Margin='20,0,20,0' CornerRadius='0,0,1,1' Opacity='0.88' VerticalAlignment='Top' IsHitTestVisible='False'/>

    <!-- ==================== 一级+二级 主控与实时监测视图 ==================== -->
    <StackPanel x:Name='MainView'>

      <!-- 舱一：算力、存储、网络与散热一体舱（策略滑块 + 4域主从选择 + 60s曲线 + 域详情条） -->
      <Border Margin='12,12,12,8' CornerRadius='8' Background='{DynamicResource CabinBgBrush}' BorderBrush='{DynamicResource CabinStrokeBrush}' BorderThickness='1' Padding='10,9,10,9'>
        <StackPanel>
          <!-- 性能档位三段滑块 -->
          <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2.5'>
            <Grid x:Name='PerfTrackGrid' Height='26'>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='*'/>
              </Grid.ColumnDefinitions>
              <Border x:Name='PerfSliderPill' Grid.Column='0' CornerRadius='4.5' BorderThickness='1'>
                <Border.RenderTransform>
                  <TranslateTransform x:Name='PerfSliderTx' X='0'/>
                </Border.RenderTransform>
              </Border>
              <Button x:Name='BtnModeEco' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
                <TextBlock x:Name='LblModeEco' Text='省电 2.4G' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
              </Button>
              <Button x:Name='BtnModeBal' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
                <TextBlock x:Name='LblModeBal' Text='平衡 35W' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
              </Button>
              <Button x:Name='BtnModeTurbo' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
                <TextBlock x:Name='LblModeTurbo' Text='高能 50W' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
              </Button>
            </Grid>
          </Border>

          <!-- 4 大硬件域主从卡片（既是总览，点击又切换下方曲线与详情，彻底消除重复罗列） -->
          <UniformGrid Columns='4' Margin='0,8,0,7'>
            <!-- 0: 处理器 -->
            <Button x:Name='DomBtnCpu' Style='{StaticResource DomainCardBtn}' Margin='0,0,3,0'>
              <Grid>
                <Grid.RowDefinitions>
                  <RowDefinition Height='Auto'/>
                  <RowDefinition Height='*'/>
                  <RowDefinition Height='Auto'/>
                </Grid.RowDefinitions>
                <Grid Grid.Row='0'>
                  <TextBlock Text='处理器' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
                  <TextBlock x:Name='DomCpuSub' Text='--G' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
                </Grid>
                <TextBlock x:Name='DomCpuVal' Grid.Row='1' Text='--%' FontSize='13.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
                <Border x:Name='DomTrkCpu' Grid.Row='2' Height='2' CornerRadius='1' Background='{DynamicResource TrackBgBrush}'>
                  <Border x:Name='DomBarCpu' Height='2' CornerRadius='1' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
                </Border>
              </Grid>
            </Button>

            <!-- 1: 散热 -->
            <Button x:Name='DomBtnTherm' Style='{StaticResource DomainCardBtn}' Margin='1.5,0,1.5,0'>
              <Grid>
                <Grid.RowDefinitions>
                  <RowDefinition Height='Auto'/>
                  <RowDefinition Height='*'/>
                  <RowDefinition Height='Auto'/>
                </Grid.RowDefinitions>
                <Grid Grid.Row='0'>
                  <TextBlock Text='散热' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
                  <TextBlock x:Name='DomThermSub' Text='RPM' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
                </Grid>
                <TextBlock x:Name='DomThermVal' Grid.Row='1' Text='--°' FontSize='13.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
                <Border Grid.Row='2' Height='2' CornerRadius='1' Background='{DynamicResource TrackBgBrush}'>
                  <Border x:Name='DomBarTherm' Height='2' CornerRadius='1' Width='0' HorizontalAlignment='Left' Background='{DynamicResource EcoBrush}'/>
                </Border>
              </Grid>
            </Button>

            <!-- 2: 存储 -->
            <Button x:Name='DomBtnStore' Style='{StaticResource DomainCardBtn}' Margin='1.5,0,1.5,0'>
              <Grid>
                <Grid.RowDefinitions>
                  <RowDefinition Height='Auto'/>
                  <RowDefinition Height='*'/>
                  <RowDefinition Height='Auto'/>
                </Grid.RowDefinitions>
                <Grid Grid.Row='0'>
                  <TextBlock Text='存储' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
                  <TextBlock x:Name='DomStoreSub' Text='C:--' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
                </Grid>
                <TextBlock x:Name='DomStoreVal' Grid.Row='1' Text='--%' FontSize='13.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
                <Border Grid.Row='2' Height='2' CornerRadius='1' Background='{DynamicResource TrackBgBrush}'>
                  <Border x:Name='DomBarStore' Height='2' CornerRadius='1' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
                </Border>
              </Grid>
            </Button>

            <!-- 3: 网络 -->
            <Button x:Name='DomBtnNet' Style='{StaticResource DomainCardBtn}' Margin='3,0,0,0'>
              <Grid>
                <Grid.RowDefinitions>
                  <RowDefinition Height='Auto'/>
                  <RowDefinition Height='*'/>
                  <RowDefinition Height='Auto'/>
                </Grid.RowDefinitions>
                <Grid Grid.Row='0'>
                  <TextBlock Text='网络' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
                  <TextBlock x:Name='DomNetSub' Text='--' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right'/>
                </Grid>
                <TextBlock x:Name='DomNetVal' Grid.Row='1' Text='--' FontSize='12.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
                <Border Grid.Row='2' Height='2' CornerRadius='1' Background='{DynamicResource TrackBgBrush}'>
                  <Border x:Name='DomBarNet' Height='2' CornerRadius='1' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
                </Border>
              </Grid>
            </Button>
          </UniformGrid>

          <!-- 60s 统一精密平滑曲线 -->
          <Border CornerRadius='5' Background='{DynamicResource GraphBgBrush}' BorderBrush='{DynamicResource GraphStrokeBrush}' BorderThickness='1'>
            <Grid Height='52'>
              <Canvas x:Name='GraphCanvas' ClipToBounds='True'/>
              <TextBlock x:Name='TxtGraphScale' Text='100%' FontSize='9' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='6,3,0,0' IsHitTestVisible='False'/>
              <TextBlock x:Name='TxtGraphPeak' Text='60s' FontSize='9' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,3,6,0' IsHitTestVisible='False'/>
            </Grid>
          </Border>

          <!-- 选中硬件域深度传感器数据行 -->
          <TextBlock x:Name='TxtDomainDetail' Text='--' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' Margin='2,6,2,0' TextTrimming='CharacterEllipsis'/>
        </StackPanel>
      </Border>

      <!-- 舱二：供电物理链路与 EC 护电舱（供电端 → 负载端 | 电池净流 + 0-100% 护电窗 + 策略滑块） -->
      <Border Margin='12,0,12,8' CornerRadius='8' Background='{DynamicResource CabinBgBrush}' BorderBrush='{DynamicResource CabinStrokeBrush}' BorderThickness='1' Padding='10,9,10,9'>
        <StackPanel>
          <Grid>
            <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
              <TextBlock x:Name='TxtBatPct' Text='--%' FontSize='15' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
              <Border x:Name='FlowBadgeBorder' CornerRadius='4' Background='{DynamicResource FlowNeutralBg}' Padding='6,1.5' Margin='7,0,0,0' VerticalAlignment='Center'>
                <TextBlock x:Name='TxtFlowBadge' Text='直供 0.0W' FontSize='10.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}'/>
              </Border>
              <TextBlock x:Name='TxtPowerChain' Text='' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='7,0,0,0'/>
            </StackPanel>
            <TextBlock x:Name='TxtEcBadge' Text='EC --' FontSize='10.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
          </Grid>

          <Canvas x:Name='BatRailCanvas' Height='10' Margin='0,7,0,7' ClipToBounds='True'/>

          <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2.5'>
            <Grid x:Name='ChargeTrackGrid' Height='25'>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='*'/>
                <ColumnDefinition Width='*'/>
              </Grid.ColumnDefinitions>
              <Border x:Name='ChargeSliderPill' Grid.Column='0' CornerRadius='4.5' Background='{DynamicResource ChargePillBgBrush}' BorderBrush='{DynamicResource ChargePillRimBrush}' BorderThickness='1'>
                <Border.RenderTransform>
                  <TranslateTransform x:Name='ChargeSliderTx' X='0'/>
                </Border.RenderTransform>
              </Border>
              <Button x:Name='SegAdaptive' Grid.Column='0' Style='{StaticResource SlideSlotBtn}'>
                <TextBlock x:Name='LblSegAdaptive' Text='智能 80+/70' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
              </Button>
              <Button x:Name='SegFull' Grid.Column='1' Style='{StaticResource SlideSlotBtn}'>
                <TextBlock x:Name='LblSegFull' Text='满充 100%' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
              </Button>
              <Button x:Name='SegProtect' Grid.Column='2' Style='{StaticResource SlideSlotBtn}'>
                <TextBlock x:Name='LblSegProtect' Text='护电 40–70' FontSize='11' Foreground='{DynamicResource TextMutedBrush}'/>
              </Button>
            </Grid>
          </Border>
        </StackPanel>
      </Border>

      <!-- 二级快捷硬件矩阵（鼠标落点热区 · 3x2 克制磨砂玻璃 + 信号灯点，拒绝刺眼色块） -->
      <UniformGrid Columns='3' Margin='9,0,9,7'>
        <!-- 1. 麦克风 -->
        <Button x:Name='TileMic' Style='{StaticResource ArchTileBtn}' Margin='3'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='20'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoMic' FontFamily='{StaticResource IconFont}' Text='&#xE720;' FontSize='13.5' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='麦克风' FontSize='11' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubMic' Text='开启' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </StackPanel>
            <Ellipse x:Name='LedMic' Grid.Column='2' Width='5' Height='5' Fill='{DynamicResource LedOffBrush}' VerticalAlignment='Center'/>
          </Grid>
        </Button>

        <!-- 2. 防休眠 -->
        <Button x:Name='TileAwake' Style='{StaticResource ArchTileBtn}' Margin='3'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='20'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoAwake' FontFamily='{StaticResource IconFont}' Text='&#xEC32;' FontSize='13.5' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='防休眠' FontSize='11' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubAwake' Text='关闭' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </StackPanel>
            <Ellipse x:Name='LedAwake' Grid.Column='2' Width='5' Height='5' Fill='{DynamicResource LedOffBrush}' VerticalAlignment='Center'/>
          </Grid>
        </Button>

        <!-- 3. 内屏刷新率 -->
        <Button x:Name='TileHz' Style='{StaticResource ArchTileBtn}' Margin='3'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='20'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoHz' FontFamily='{StaticResource IconFont}' Text='&#xE7F4;' FontSize='13.5' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='刷新率' FontSize='11' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubHz' Text='144 Hz' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}'/>
            </StackPanel>
            <Ellipse x:Name='LedHz' Grid.Column='2' Width='5' Height='5' Fill='{DynamicResource LedOffBrush}' VerticalAlignment='Center'/>
          </Grid>
        </Button>

        <!-- 4. Nahimic 音效 -->
        <Button x:Name='TileAudio' Style='{StaticResource ArchTileBtn}' Margin='3'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='20'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoAudio' FontFamily='{StaticResource IconFont}' Text='&#xE7F6;' FontSize='13.5' Foreground='{DynamicResource AccentBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='Nahimic' FontSize='11' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubAudio' Text='智能' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </StackPanel>
            <StackPanel Grid.Column='2' VerticalAlignment='Center'>
              <Border x:Name='PipA1' Width='4' Height='2.5' CornerRadius='1' Background='{DynamicResource AccentBrush}' Margin='0,0.8'/>
              <Border x:Name='PipA2' Width='4' Height='2.5' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,0.8'/>
              <Border x:Name='PipA3' Width='4' Height='2.5' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,0.8'/>
              <Border x:Name='PipA4' Width='4' Height='2.5' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,0.8'/>
            </StackPanel>
          </Grid>
        </Button>

        <!-- 5. 键盘背光 (BIOS SLIV) -->
        <Button x:Name='TileKbd' Style='{StaticResource ArchTileBtn}' Margin='3'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='20'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoKbd' FontFamily='{StaticResource IconFont}' Text='&#xE706;' FontSize='13.5' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='背光' FontSize='11' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubKbd' Text='关闭' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </StackPanel>
            <StackPanel Grid.Column='2' VerticalAlignment='Center'>
              <Border x:Name='PipK2' Width='4' Height='4.5' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,1'/>
              <Border x:Name='PipK1' Width='4' Height='4.5' CornerRadius='1' Background='{DynamicResource LedOffBrush}' Margin='0,1'/>
            </StackPanel>
          </Grid>
        </Button>

        <!-- 6. Fn 键锁 -->
        <Button x:Name='TileFnLock' Style='{StaticResource ArchTileBtn}' Margin='3'>
          <Grid>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='20'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='Auto'/>
            </Grid.ColumnDefinitions>
            <TextBlock x:Name='IcoFnLock' FontFamily='{StaticResource IconFont}' Text='&#xE765;' FontSize='13.5' Foreground='{DynamicResource IconOffBrush}' VerticalAlignment='Center'/>
            <StackPanel Grid.Column='1' VerticalAlignment='Center'>
              <TextBlock Text='Fn 锁' FontSize='11' FontWeight='Medium' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <TextBlock x:Name='SubFnLock' Text='F1–F12' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </StackPanel>
            <Ellipse x:Name='LedFnLock' Grid.Column='2' Width='5' Height='5' Fill='{DynamicResource LedOffBrush}' VerticalAlignment='Center'/>
          </Grid>
        </Button>
      </UniformGrid>

      <!-- 底栏：电芯寿命摘要 + 刷新 / 三级设置与传感器入口 -->
      <Border BorderThickness='0,1,0,0' BorderBrush='{DynamicResource DividerBrush}' Background='{DynamicResource FooterTintBrush}' Padding='14,5,8,5'>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
          </Grid.ColumnDefinitions>
          <TextBlock x:Name='TxtFooterSpec' Grid.Column='0' Text='HYM-WXX · BIOS 2.12' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
          <StackPanel Grid.Column='1' Orientation='Horizontal' VerticalAlignment='Center'>
            <Button x:Name='BtnRefresh' Style='{StaticResource GhostIconBtn}' ToolTip='刷新'>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72C;' FontSize='12'/>
            </Button>
            <Button x:Name='BtnOpenSettings' Style='{StaticResource GhostIconBtn}' ToolTip='设置与传感器档案'>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE713;' FontSize='13'/>
            </Button>
          </StackPanel>
        </Grid>
      </Border>
    </StackPanel>

    <!-- ==================== 三级：自动化设置与全主板 EC 传感器档案 ==================== -->
    <StackPanel x:Name='SettingsView' Visibility='Collapsed'>
      <Grid Margin='8,8,12,6'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto'/>
          <ColumnDefinition Width='*'/>
          <ColumnDefinition Width='Auto'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnBack' Grid.Column='0' Style='{StaticResource GhostIconBtn}'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72B;' FontSize='12.5'/>
        </Button>
        <TextBlock Grid.Column='1' Text='设置与硬件传感器' FontSize='13' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='6,0,0,0'/>
        <TextBlock Grid.Column='2' Text='HYM-WXX · 2.12' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
      </Grid>

      <!-- 1. 自动化与外设参数 -->
      <Border Margin='12,2,12,8' CornerRadius='8' Background='{DynamicResource CabinBgBrush}' BorderBrush='{DynamicResource CabinStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <CheckBox x:Name='ChkAutoStart' Style='{StaticResource Win11Switch}' Content='开机静默自启' Margin='0,0,0,10'/>
          <CheckBox x:Name='ChkMeetingAuto' Style='{StaticResource Win11Switch}' Content='离电省电联动（72Hz · 平衡 · 降亮度）' Margin='0,0,0,8'/>
          <Grid Margin='0,0,0,8'>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='Auto'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='36'/>
            </Grid.ColumnDefinitions>
            <TextBlock Grid.Column='0' Text='离电亮度' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='0,0,10,0'/>
            <Slider x:Name='MeetTargetSlider' Grid.Column='1' Style='{StaticResource Win11Slider}' Minimum='25' Maximum='75' Value='50'/>
            <TextBlock x:Name='TxtMeetTargetPct' Grid.Column='2' Text='50%' FontSize='11.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' HorizontalAlignment='Right'/>
          </Grid>
          <Grid>
            <TextBlock Text='键盘背光自动熄灭' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
              <Button x:Name='BtnKbdTimeout' Style='{StaticResource StdPillBtn}' Content='15s' Margin='0,0,6,0'/>
              <Button x:Name='BtnNahimic' Style='{StaticResource StdPillBtn}' Content='Nahimic 面板'/>
            </StackPanel>
          </Grid>
        </StackPanel>
      </Border>

      <!-- 2. EC 自定义限充区间 -->
      <Border Margin='12,0,12,8' CornerRadius='8' Background='{DynamicResource CabinBgBrush}' BorderBrush='{DynamicResource CabinStrokeBrush}' BorderThickness='1' Padding='12,10'>
        <StackPanel>
          <Grid Margin='0,0,0,8'>
            <TextBlock Text='EC 充电阈值区间' FontSize='12' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Button x:Name='BtnApplyCustom' Style='{StaticResource PrimaryPillBtn}' Content='应用区间' Height='24' Padding='10,0' HorizontalAlignment='Right'/>
          </Grid>
          <UniformGrid Columns='2'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Left'>
              <TextBlock Text='起充' FontSize='11' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
              <Button x:Name='BtnLowMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='8,0' Height='24'/>
              <TextBlock x:Name='TxtCustomLower' Text='60%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='36' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <Button x:Name='BtnLowPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='8,0' Height='24'/>
            </StackPanel>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
              <TextBlock Text='停充' FontSize='11' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
              <Button x:Name='BtnUpMinus' Style='{StaticResource StdPillBtn}' Content='−' Padding='8,0' Height='24'/>
              <TextBlock x:Name='TxtCustomUpper' Text='80%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='38' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
              <Button x:Name='BtnUpPlus' Style='{StaticResource StdPillBtn}' Content='+' Padding='8,0' Height='24'/>
            </StackPanel>
          </UniformGrid>
          <TextBlock x:Name='TxtScheduleRule' Text='智能时段：工作日 07:30–18:00 78–85% · 其余 40–70%' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,7,0,0'/>
        </StackPanel>
      </Border>

      <!-- 3. 主板 BIOS 2.12 EC 全传感器实时矩阵 -->
      <Border Margin='12,0,12,8' CornerRadius='8' Background='{DynamicResource CabinBgBrush}' BorderBrush='{DynamicResource CabinStrokeBrush}' BorderThickness='1' Padding='12,9'>
        <StackPanel>
          <TextBlock Text='主板 EC 传感器实时读数' FontSize='11.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' Margin='0,0,0,7'/>
          <UniformGrid Columns='3'>
            <StackPanel Margin='0,0,4,6'>
              <TextBlock Text='CPU (TP00)' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsCpuT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,6'>
              <TextBlock Text='核显 (TP01)' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsGpuT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,6'>
              <TextBlock Text='供电 (TP04)' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsSocT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='0,0,4,6'>
              <TextBlock Text='内存 (TP05)' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsMemT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,6'>
              <TextBlock Text='充电IC (TP03)' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsChgT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,6'>
              <TextBlock Text='掌托 / 电芯' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsPalmT' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='0,0,4,0'>
              <TextBlock Text='双风扇 (GFNS)' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsFans' Text='--' FontSize='11' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='2,0,2,0'>
              <TextBlock Text='电芯电气 (GCVA)' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsBatElec' Text='--' FontSize='11' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
            <StackPanel Margin='4,0,0,0'>
              <TextBlock Text='功耗墙 / PD' FontSize='9.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='InsPowerWall' Text='--' FontSize='11' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}'/>
            </StackPanel>
          </UniformGrid>
        </StackPanel>
      </Border>

      <Border BorderThickness='0,1,0,0' BorderBrush='{DynamicResource DividerBrush}' Background='{DynamicResource FooterTintBrush}' Padding='14,6'>
        <Grid>
          <TextBlock Text='MagicHub · Native Win32 / ACPI-WMI' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center'/>
          <Button x:Name='BtnExit' Style='{StaticResource DangerPillBtn}' Content='退出程序' HorizontalAlignment='Right'/>
        </Grid>
      </Border>
    </StackPanel>
  </Grid>
</Border>";

            _rootBorder = (Border)XamlReader.Parse(xaml);
            Content = _rootBorder;

            _viewHost        = (Grid)_rootBorder.FindName("ViewHost");
            _mainView        = (FrameworkElement)_rootBorder.FindName("MainView");
            _settingsView    = (FrameworkElement)_rootBorder.FindName("SettingsView");
            _modeTopRibbon   = (Border)_rootBorder.FindName("ModeTopRibbon");
            _modeAmbientWash = (Border)_rootBorder.FindName("ModeAmbientWash");

            Color initCol = (Color)Resources["AccentColor"];
            _modeRibbonBrush     = new SolidColorBrush(initCol);
            _modeWashBrush       = new SolidColorBrush(initCol);
            _perfPillBrush       = new SolidColorBrush(Color.FromArgb(40, initCol.R, initCol.G, initCol.B));
            _perfPillBorderBrush = new SolidColorBrush(Color.FromArgb(95, initCol.R, initCol.G, initCol.B));
            _modeTopRibbon.Background   = _modeRibbonBrush;
            _modeAmbientWash.Background = _modeWashBrush;

            _perfTrackGrid  = (Grid)_rootBorder.FindName("PerfTrackGrid");
            _perfSliderPill = (Border)_rootBorder.FindName("PerfSliderPill");
            _perfSliderTx   = (TranslateTransform)_rootBorder.FindName("PerfSliderTx");
            _perfSliderPill.Background  = _perfPillBrush;
            _perfSliderPill.BorderBrush = _perfPillBorderBrush;

            _btnModeEco   = (Button)_rootBorder.FindName("BtnModeEco");
            _btnModeBal   = (Button)_rootBorder.FindName("BtnModeBal");
            _btnModeTurbo = (Button)_rootBorder.FindName("BtnModeTurbo");
            _lblModeEco   = (TextBlock)_rootBorder.FindName("LblModeEco");
            _lblModeBal   = (TextBlock)_rootBorder.FindName("LblModeBal");
            _lblModeTurbo = (TextBlock)_rootBorder.FindName("LblModeTurbo");

            _domBtnCpu   = (Button)_rootBorder.FindName("DomBtnCpu");
            _domBtnTherm = (Button)_rootBorder.FindName("DomBtnTherm");
            _domBtnStore = (Button)_rootBorder.FindName("DomBtnStore");
            _domBtnNet   = (Button)_rootBorder.FindName("DomBtnNet");

            _domCpuVal   = (TextBlock)_rootBorder.FindName("DomCpuVal");
            _domCpuSub   = (TextBlock)_rootBorder.FindName("DomCpuSub");
            _domThermVal = (TextBlock)_rootBorder.FindName("DomThermVal");
            _domThermSub = (TextBlock)_rootBorder.FindName("DomThermSub");
            _domStoreVal = (TextBlock)_rootBorder.FindName("DomStoreVal");
            _domStoreSub = (TextBlock)_rootBorder.FindName("DomStoreSub");
            _domNetVal   = (TextBlock)_rootBorder.FindName("DomNetVal");
            _domNetSub   = (TextBlock)_rootBorder.FindName("DomNetSub");

            _domTrkCpu   = (Border)_rootBorder.FindName("DomTrkCpu");
            _domBarCpu   = (Border)_rootBorder.FindName("DomBarCpu");
            _domBarTherm = (Border)_rootBorder.FindName("DomBarTherm");
            _domBarStore = (Border)_rootBorder.FindName("DomBarStore");
            _domBarNet   = (Border)_rootBorder.FindName("DomBarNet");

            _graphCanvas     = (Canvas)_rootBorder.FindName("GraphCanvas");
            _txtGraphScale   = (TextBlock)_rootBorder.FindName("TxtGraphScale");
            _txtGraphPeak    = (TextBlock)_rootBorder.FindName("TxtGraphPeak");
            _txtDomainDetail = (TextBlock)_rootBorder.FindName("TxtDomainDetail");

            _txtBatPct       = (TextBlock)_rootBorder.FindName("TxtBatPct");
            _flowBadgeBorder = (Border)_rootBorder.FindName("FlowBadgeBorder");
            _txtFlowBadge    = (TextBlock)_rootBorder.FindName("TxtFlowBadge");
            _txtPowerChain   = (TextBlock)_rootBorder.FindName("TxtPowerChain");
            _txtEcBadge      = (TextBlock)_rootBorder.FindName("TxtEcBadge");
            _batRailCanvas   = (Canvas)_rootBorder.FindName("BatRailCanvas");

            _chargeTrackGrid  = (Grid)_rootBorder.FindName("ChargeTrackGrid");
            _chargeSliderPill = (Border)_rootBorder.FindName("ChargeSliderPill");
            _chargeSliderTx   = (TranslateTransform)_rootBorder.FindName("ChargeSliderTx");
            _segAdaptive      = (Button)_rootBorder.FindName("SegAdaptive");
            _segFull          = (Button)_rootBorder.FindName("SegFull");
            _segProtect       = (Button)_rootBorder.FindName("SegProtect");
            _lblSegAdaptive   = (TextBlock)_rootBorder.FindName("LblSegAdaptive");
            _lblSegFull       = (TextBlock)_rootBorder.FindName("LblSegFull");
            _lblSegProtect    = (TextBlock)_rootBorder.FindName("LblSegProtect");

            _tileMic    = (Button)_rootBorder.FindName("TileMic");
            _icoMic     = (TextBlock)_rootBorder.FindName("IcoMic");
            _subMic     = (TextBlock)_rootBorder.FindName("SubMic");
            _ledMic     = (Ellipse)_rootBorder.FindName("LedMic");

            _tileAwake  = (Button)_rootBorder.FindName("TileAwake");
            _icoAwake   = (TextBlock)_rootBorder.FindName("IcoAwake");
            _subAwake   = (TextBlock)_rootBorder.FindName("SubAwake");
            _ledAwake   = (Ellipse)_rootBorder.FindName("LedAwake");

            _tileHz     = (Button)_rootBorder.FindName("TileHz");
            _icoHz      = (TextBlock)_rootBorder.FindName("IcoHz");
            _subHz      = (TextBlock)_rootBorder.FindName("SubHz");
            _ledHz      = (Ellipse)_rootBorder.FindName("LedHz");

            _tileAudio  = (Button)_rootBorder.FindName("TileAudio");
            _icoAudio   = (TextBlock)_rootBorder.FindName("IcoAudio");
            _subAudio   = (TextBlock)_rootBorder.FindName("SubAudio");
            _pipA1      = (Border)_rootBorder.FindName("PipA1");
            _pipA2      = (Border)_rootBorder.FindName("PipA2");
            _pipA3      = (Border)_rootBorder.FindName("PipA3");
            _pipA4      = (Border)_rootBorder.FindName("PipA4");

            _tileKbd    = (Button)_rootBorder.FindName("TileKbd");
            _icoKbd     = (TextBlock)_rootBorder.FindName("IcoKbd");
            _subKbd     = (TextBlock)_rootBorder.FindName("SubKbd");
            _pipK1      = (Border)_rootBorder.FindName("PipK1");
            _pipK2      = (Border)_rootBorder.FindName("PipK2");

            _tileFnLock = (Button)_rootBorder.FindName("TileFnLock");
            _icoFnLock  = (TextBlock)_rootBorder.FindName("IcoFnLock");
            _subFnLock  = (TextBlock)_rootBorder.FindName("SubFnLock");
            _ledFnLock  = (Ellipse)_rootBorder.FindName("LedFnLock");

            _txtFooterSpec    = (TextBlock)_rootBorder.FindName("TxtFooterSpec");
            _chkAutoStart     = (CheckBox)_rootBorder.FindName("ChkAutoStart");
            _chkMeetingAuto   = (CheckBox)_rootBorder.FindName("ChkMeetingAuto");
            _btnKbdTimeout    = (Button)_rootBorder.FindName("BtnKbdTimeout");
            _meetTargetSlider = (Slider)_rootBorder.FindName("MeetTargetSlider");
            _txtMeetTargetPct = (TextBlock)_rootBorder.FindName("TxtMeetTargetPct");
            _txtCustomLower   = (TextBlock)_rootBorder.FindName("TxtCustomLower");
            _txtCustomUpper   = (TextBlock)_rootBorder.FindName("TxtCustomUpper");
            _txtScheduleRule  = (TextBlock)_rootBorder.FindName("TxtScheduleRule");

            _insCpuT      = (TextBlock)_rootBorder.FindName("InsCpuT");
            _insGpuT      = (TextBlock)_rootBorder.FindName("InsGpuT");
            _insSocT      = (TextBlock)_rootBorder.FindName("InsSocT");
            _insMemT      = (TextBlock)_rootBorder.FindName("InsMemT");
            _insChgT      = (TextBlock)_rootBorder.FindName("InsChgT");
            _insPalmT     = (TextBlock)_rootBorder.FindName("InsPalmT");
            _insFans      = (TextBlock)_rootBorder.FindName("InsFans");
            _insBatElec   = (TextBlock)_rootBorder.FindName("InsBatElec");
            _insPowerWall = (TextBlock)_rootBorder.FindName("InsPowerWall");

            _graphCanvas.SizeChanged     += delegate { RenderGraph(); };
            _batRailCanvas.SizeChanged   += delegate { RenderBatteryRail(); };
            _perfTrackGrid.SizeChanged   += delegate { UpdatePerfSliderVisual((int)_host.CurrentPerfTier, false); };
            _chargeTrackGrid.SizeChanged += delegate { UpdateChargeSliderVisual(GetChargeIndex(), false); };

            _domBtnCpu.Click   += delegate { _activeDomain = 0; RenderFromHostSnapshot(); };
            _domBtnTherm.Click += delegate { _activeDomain = 1; RenderFromHostSnapshot(); };
            _domBtnStore.Click += delegate { _activeDomain = 2; RenderFromHostSnapshot(); };
            _domBtnNet.Click   += delegate { _activeDomain = 3; RenderFromHostSnapshot(); };

            _btnModeEco.Click   += delegate { _host.SetPerfTierAsync(PerfTier.QuietMeeting); };
            _btnModeBal.Click   += delegate { _host.SetPerfTierAsync(PerfTier.BalancedOffice); };
            _btnModeTurbo.Click += delegate { _host.SetPerfTierAsync(PerfTier.FullBoost); };

            ((Button)_rootBorder.FindName("BtnRefresh")).Click      += delegate { _host.RefreshAllAsync(true); };
            ((Button)_rootBorder.FindName("BtnOpenSettings")).Click += delegate { SwitchView(true); };
            ((Button)_rootBorder.FindName("BtnBack")).Click         += delegate { SwitchView(false); };
            ((Button)_rootBorder.FindName("BtnNahimic")).Click      += delegate { HardwareControls.LaunchNahimic(); HideFlyout(); };
            ((Button)_rootBorder.FindName("BtnExit")).Click         += delegate { _host.ExitApplication(); };

            _segAdaptive.Click += delegate { if (SettingsStore.GetMode() != ChargeControlMode.Adaptive) _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            _segFull.Click     += delegate { if (SettingsStore.GetMode() != ChargeControlMode.FullOnce) _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };
            _segProtect.Click  += delegate { if (SettingsStore.GetMode() != ChargeControlMode.Protect70) _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };

            _tileMic.Click       += delegate { _host.ToggleMicMuteAsync(); };
            _tileAwake.Click     += delegate { _host.ToggleKeepAwake(); };
            _tileHz.Click        += delegate { _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(700); _host.ToggleRefreshRateAsync(); };
            _tileAudio.Click     += delegate { _host.CycleAudioModeAsync(); };
            _tileKbd.Click       += delegate { _host.CycleKeyboardBacklightLevelAsync(); };
            _tileFnLock.Click    += delegate { _host.ToggleFnLockAsync(); };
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
                SwitchView(false);
            };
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
            SwitchView(false);
            _lastPerfIndex = -1;
            _lastChargeIndex = -1;
            RenderFromHostSnapshot();

            System.Drawing.Point mouse = Forms.Control.MousePosition;
            Forms.Screen screen = Forms.Screen.FromPoint(mouse);
            double dpiScale = GetScreenDpiScale(mouse);

            double waLeft   = screen.WorkingArea.Left / dpiScale;
            double waTop    = screen.WorkingArea.Top / dpiScale;
            double waRight  = screen.WorkingArea.Right / dpiScale;
            double waBottom = screen.WorkingArea.Bottom / dpiScale;

            Measure(new Size(Width, double.PositiveInfinity));
            double measuredH = DesiredSize.Height > 40 ? DesiredSize.Height : 510;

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
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            _viewHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });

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

        private void SwitchView(bool showSettings)
        {
            FrameworkElement target = showSettings ? _settingsView : _mainView;
            _mainView.Visibility     = showSettings ? Visibility.Collapsed : Visibility.Visible;
            _settingsView.Visibility = showSettings ? Visibility.Visible   : Visibility.Collapsed;
            UpdateLayout();

            if (IsVisible)
            {
                TranslateTransform tt = new TranslateTransform(showSettings ? 10 : -10, 0);
                target.RenderTransform = tt;
                target.Opacity = 0;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(showSettings ? 10 : -10, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
            }

            if (showSettings)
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

        private void UpdatePerfSliderVisual(int perfIdx, bool animate)
        {
            double trackW = (_perfTrackGrid.ActualWidth > 60) ? _perfTrackGrid.ActualWidth : 329.0;
            double targetX = (trackW / 3.0) * perfIdx;

            Color mc = GetModeColor(perfIdx);
            Color pillFill = _isDarkTheme
                ? Color.FromArgb(42, mc.R, mc.G, mc.B)
                : Color.FromArgb(30, mc.R, mc.G, mc.B);
            Color pillRim = Color.FromArgb(_isDarkTheme ? (byte)105 : (byte)85, mc.R, mc.G, mc.B);

            if (animate && IsVisible)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                _perfSliderTx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
                _modeRibbonBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(mc, TimeSpan.FromMilliseconds(240)));
                _modeWashBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(mc, TimeSpan.FromMilliseconds(240)));
                _perfPillBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(pillFill, TimeSpan.FromMilliseconds(200)));
                _perfPillBorderBrush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(pillRim, TimeSpan.FromMilliseconds(200)));
            }
            else
            {
                _perfSliderTx.BeginAnimation(TranslateTransform.XProperty, null);
                _perfSliderTx.X = targetX;
                _modeRibbonBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _modeRibbonBrush.Color = mc;
                _modeWashBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _modeWashBrush.Color = mc;
                _perfPillBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _perfPillBrush.Color = pillFill;
                _perfPillBorderBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _perfPillBorderBrush.Color = pillRim;
            }

            Brush pri = (Brush)Resources["TextPrimaryBrush"];
            Brush mut = (Brush)Resources["TextMutedBrush"];
            _lblModeEco.Foreground   = (perfIdx == 0) ? pri : mut;
            _lblModeEco.FontWeight   = (perfIdx == 0) ? FontWeights.SemiBold : FontWeights.Normal;
            _lblModeBal.Foreground   = (perfIdx == 1) ? pri : mut;
            _lblModeBal.FontWeight   = (perfIdx == 1) ? FontWeights.SemiBold : FontWeights.Normal;
            _lblModeTurbo.Foreground = (perfIdx == 2) ? pri : mut;
            _lblModeTurbo.FontWeight = (perfIdx == 2) ? FontWeights.SemiBold : FontWeights.Normal;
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
                double trackW = (_chargeTrackGrid.ActualWidth > 60) ? _chargeTrackGrid.ActualWidth : 329.0;
                double targetX = (trackW / 3.0) * idx;
                if (animate && IsVisible)
                {
                    CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    _chargeSliderTx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(185)) { EasingFunction = ease });
                }
                else
                {
                    _chargeSliderTx.BeginAnimation(TranslateTransform.XProperty, null);
                    _chargeSliderTx.X = targetX;
                }
            }

            Brush pri = (Brush)Resources["TextPrimaryBrush"];
            Brush mut = (Brush)Resources["TextMutedBrush"];
            _lblSegAdaptive.Foreground = (mode == ChargeControlMode.Adaptive)  ? pri : mut;
            _lblSegAdaptive.FontWeight = (mode == ChargeControlMode.Adaptive)  ? FontWeights.SemiBold : FontWeights.Normal;
            _lblSegFull.Foreground     = (mode == ChargeControlMode.FullOnce)  ? pri : mut;
            _lblSegFull.FontWeight     = (mode == ChargeControlMode.FullOnce)  ? FontWeights.SemiBold : FontWeights.Normal;
            _lblSegProtect.Foreground  = (mode == ChargeControlMode.Protect70) ? pri : mut;
            _lblSegProtect.FontWeight  = (mode == ChargeControlMode.Protect70) ? FontWeights.SemiBold : FontWeights.Normal;
        }

        public void RenderFromHostSnapshot()
        {
            HardwareTelemetry t = _host.LastTelemetry;
            BatteryPowerStatus p = _host.LastPower;
            DisplayTopologyInfo d = _host.LastDisplay;

            Brush accent   = (Brush)Resources["AccentBrush"];
            Brush eco      = (Brush)Resources["EcoBrush"];
            Brush turbo    = (Brush)Resources["TurboBrush"];
            Brush warn     = (Brush)Resources["WarnBrush"];
            Brush crit     = (Brush)Resources["CriticalBrush"];
            Brush iconOff  = (Brush)Resources["IconOffBrush"];
            Brush ledOff   = (Brush)Resources["LedOffBrush"];

            // 1. 顶部三档功耗策略
            int pIdx = (int)_host.CurrentPerfTier;
            _lblModeEco.Text   = "省电 2.4G";
            _lblModeBal.Text   = p.OnAc ? "平衡 35W" : "均衡 3.5G";
            _lblModeTurbo.Text = p.OnAc ? "高能 50W" : "全速 35W";
            bool perfChanged = (_lastPerfIndex >= 0 && _lastPerfIndex != pIdx);
            _lastPerfIndex = pIdx;
            UpdatePerfSliderVisual(pIdx, perfChanged);

            // 2. 四大硬件域主从卡片与微进度条
            SetDomainSelectionVisual(_domBtnCpu,   _activeDomain == 0);
            SetDomainSelectionVisual(_domBtnTherm, _activeDomain == 1);
            SetDomainSelectionVisual(_domBtnStore, _activeDomain == 2);
            SetDomainSelectionVisual(_domBtnNet,   _activeDomain == 3);

            double domBarW = (_domTrkCpu.ActualWidth > 16) ? _domTrkCpu.ActualWidth : 66.0;

            // Domain 0: 处理器
            _domCpuVal.Text = t.CpuLoadPct + "%";
            _domCpuSub.Text = (t.CpuFreqGhz > 0) ? (t.CpuFreqGhz.ToString("F1") + "G") : "--";
            AnimateBar(_domBarCpu, domBarW, t.CpuLoadPct / 100.0, t.CpuLoadPct >= 85 ? turbo : accent);

            // Domain 1: 散热
            int mainT = (t.CpuTempC > 0) ? t.CpuTempC : t.BatteryTempC;
            _domThermVal.Text = (mainT > 0) ? (mainT + "°C") : "--°";
            if (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
            {
                int avgRpm = (Math.Max(0, t.Fan0Rpm) + Math.Max(0, t.Fan1Rpm)) / 2;
                _domThermSub.Text = (avgRpm == 0) ? "停转" : ((avgRpm >= 1000) ? ((avgRpm / 1000.0).ToString("F1") + "k") : avgRpm.ToString());
            }
            else
            {
                _domThermSub.Text = (t.BatteryTempC > 0) ? ("芯" + t.BatteryTempC + "°") : "ACPI";
            }
            double thRatio = (mainT > 0) ? Math.Max(0.06, Math.Min(1.0, (mainT - 25.0) / 70.0)) : 0.0;
            AnimateBar(_domBarTherm, domBarW, thRatio, mainT >= 80 ? crit : (mainT >= 68 ? turbo : eco));

            // Domain 2: 存储
            _domStoreVal.Text = t.RamLoadPct + "%";
            _domStoreSub.Text = (t.DiskCFreeGb > 0) ? ("余" + t.DiskCFreeGb.ToString("F0") + "G") : "--";
            AnimateBar(_domBarStore, domBarW, t.RamLoadPct / 100.0, t.RamLoadPct >= 88 ? warn : accent);

            // Domain 3: 网络
            if (t.NetConnected)
            {
                _domNetVal.Text = "↓" + FormatSpeed(t.NetDownKBs);
                _domNetSub.Text = (t.NetLinkMbps >= 1000)
                    ? string.Format("{0:F1}G", t.NetLinkMbps / 1000.0)
                    : (t.NetLinkMbps > 0 ? (t.NetLinkMbps + "M") : t.NetKind);
                double netMB = (t.NetDownKBs + t.NetUpKBs) / 1024.0;
                double netRatio = Math.Max(0.08, Math.Min(1.0, Math.Log10(1.0 + netMB * 4.0) / 1.8));
                AnimateBar(_domBarNet, domBarW, netRatio, accent);
            }
            else
            {
                _domNetVal.Text = "离线";
                _domNetSub.Text = "--";
                AnimateBar(_domBarNet, domBarW, 0, accent);
            }

            // 统一波形 + 选中域深度传感器行
            RenderGraph();
            _txtDomainDetail.Text = BuildDomainDetailLine(t);

            // 3. 供电物理链路（清晰区分 供电来源 / 整机或封装负载 / 电芯净流）
            int pct = p.Percent >= 0 ? p.Percent : t.BatteryPercent;
            _txtBatPct.Text = pct + "%";

            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowChgBg"];
                _txtFlowBadge.Foreground    = eco;
                _txtFlowBadge.Text          = (t.PowerWatts > 0.2) ? string.Format("⚡ 充电 +{0:F1}W", t.PowerWatts) : "⚡ 充电中";

                var parts = new List<string>();
                if (!string.IsNullOrEmpty(t.EtaText)) parts.Add(t.EtaText);
                if (t.AcInputWatts > 1.0) parts.Add("适配器 " + t.AcInputWatts.ToString("F0") + "W");
                else if (t.PdVolts > 1.0) parts.Add("PD " + t.PdVolts.ToString("F0") + "V");
                _txtPowerChain.Text = string.Join(" · ", parts.ToArray());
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
                _txtPowerChain.Text = string.Join(" · ", parts.ToArray());
            }
            else
            {
                // AcBypass: 插电已达护电区间，电芯 0 净流零磨损
                _flowBadgeBorder.Background = (Brush)Resources["FlowNeutralBg"];
                _txtFlowBadge.Foreground    = (Brush)Resources["TextSecondaryBrush"];
                _txtFlowBadge.Text          = "停充直供";

                var parts = new List<string>();
                if (t.PdVolts > 1.0) parts.Add("PD " + t.PdVolts.ToString("F0") + "V");
                if (t.SystemWatts > 1.5) parts.Add("整机 " + t.SystemWatts.ToString("F0") + "W");
                else if (t.CpuPackageWatts > 0.1) parts.Add("CPU " + t.CpuPackageWatts.ToString("F1") + "W");
                _txtPowerChain.Text = string.Join(" · ", parts.ToArray());
            }

            if (!string.IsNullOrEmpty(_host.EcErrorText))
            {
                _txtEcBadge.Text = "需管理员";
                _txtEcBadge.Foreground = warn;
            }
            else if (!string.IsNullOrEmpty(_host.StandbyAuditNote))
            {
                _txtEcBadge.Text = _host.StandbyAuditNote;
                _txtEcBadge.Foreground = warn;
            }
            else if (_host.HasLimit)
            {
                _txtEcBadge.Text = (_host.LastLimit.Upper == 100 && _host.LastLimit.Lower == 0)
                    ? "EC 100%"
                    : string.Format("EC {0}–{1}%", _host.LastLimit.Lower, _host.LastLimit.Upper);
                _txtEcBadge.Foreground = (Brush)Resources["TextSecondaryBrush"];
            }
            else
            {
                _txtEcBadge.Text = "EC --";
                _txtEcBadge.Foreground = (Brush)Resources["TextMutedBrush"];
            }

            RenderBatteryRail();

            ChargeControlMode cmode = SettingsStore.GetMode();
            if (cmode == ChargeControlMode.FullOnce)
            {
                DateTime? until = SettingsStore.GetFullUntilUtc();
                TimeSpan rem = until.HasValue ? (until.Value - DateTime.UtcNow) : TimeSpan.Zero;
                _lblSegFull.Text = string.Format("满充 {0}h{1:D2}m", (int)Math.Max(0, rem.TotalHours), Math.Max(0, rem.Minutes));
            }
            else
            {
                _lblSegFull.Text = "满充 100%";
            }

            int cIdx = GetChargeIndex();
            bool chargeChanged = (_lastChargeIndex >= 0 && _lastChargeIndex != cIdx);
            _lastChargeIndex = cIdx;
            UpdateChargeSliderVisual(cIdx, chargeChanged);

            // 4. 二级克制建筑感快捷矩阵
            // 麦克风（唯一使用警示红玻璃的关键隐私开关）
            _icoMic.Text = _host.MicMuted ? "\uEC54" : "\uE720";
            _subMic.Text = _host.MicMuted ? "已静音" : "开启";
            SetArchTileState(_tileMic, _icoMic, _ledMic, _host.MicMuted, true);

            // 防休眠
            _subAwake.Text = _host.KeepAwakeOn ? "常亮" : "关闭";
            SetArchTileState(_tileAwake, _icoAwake, _ledAwake, _host.KeepAwakeOn, false);

            // 刷新率
            bool highHz = (d.CurrentHz > d.MinHz && d.MaxHz > d.MinHz);
            _subHz.Text = d.CurrentHz + " Hz";
            SetArchTileState(_tileHz, _icoHz, _ledHz, highHz, false);

            // Nahimic
            NahimicAudioMode am = _host.AudioMode;
            _subAudio.Text = TrayHost.FormatAudioMode(am);
            bool audioOn = (am != NahimicAudioMode.Unavailable && am != NahimicAudioMode.PureOff);
            SetArchTileBorderOnly(_tileAudio, _icoAudio, audioOn);
            int aIdx = (am == NahimicAudioMode.Unavailable) ? 0 : ((int)am + 1);
            _pipA1.Background = (aIdx == 1) ? accent : ledOff;
            _pipA2.Background = (aIdx == 2) ? accent : ledOff;
            _pipA3.Background = (aIdx == 3) ? accent : ledOff;
            _pipA4.Background = (aIdx == 4) ? accent : ledOff;

            // 键盘背光 (BIOS SLIV)
            int kLv = _host.KbdBacklightLevel;
            _subKbd.Text = (kLv == 0) ? "关闭" : (kLv == 1 ? "低亮" : "高亮");
            SetArchTileBorderOnly(_tileKbd, _icoKbd, kLv > 0);
            _pipK1.Background = (kLv >= 1) ? accent : ledOff;
            _pipK2.Background = (kLv >= 2) ? accent : ledOff;

            // Fn 锁
            _subFnLock.Text = _host.FnLockOn ? "F1–F12" : "媒体键";
            SetArchTileState(_tileFnLock, _icoFnLock, _ledFnLock, _host.FnLockOn, false);

            // 5. 底栏与三级 EC 传感器全矩阵
            if (t.FullCapMwh > 0 && t.DesignCapMwh > 0)
            {
                string extraElec = (t.BatteryVolts > 5.0) ? string.Format(" · {0:F2}V", t.BatteryVolts) : "";
                string extraTemp = (t.BatteryTempC > 0) ? string.Format(" · {0}°C", t.BatteryTempC) : "";
                _txtFooterSpec.Text = string.Format("{0:F1}/{1:F1}Wh ({2:F1}%) · {3}次{4}{5}",
                    t.FullCapMwh / 1000.0, t.DesignCapMwh / 1000.0, t.HealthPercent, t.CycleCount, extraElec, extraTemp);
            }

            int kSec = _host.KbdTimeoutSec;
            _btnKbdTimeout.Content = (kSec == 0) ? "常亮" : ((kSec >= 60 && kSec % 60 == 0) ? ((kSec / 60) + "m") : (kSec + "s"));

            // 三级全主板传感器读数填充
            _insCpuT.Text  = FormatTemp(t.CpuTempC);
            _insGpuT.Text  = FormatTemp(t.GpuTempC);
            _insSocT.Text  = FormatTemp(t.SocTempC);
            _insMemT.Text  = FormatTemp(t.MemTempC);
            _insChgT.Text  = FormatTemp(t.ChargerTempC);
            _insPalmT.Text = string.Format("{0} / {1}", FormatTemp(t.PalmTempC), FormatTemp(t.BatteryTempC));
            _insFans.Text  = (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
                ? string.Format("{0} / {1}", Math.Max(0, t.Fan0Rpm), Math.Max(0, t.Fan1Rpm))
                : "需管理员";
            _insBatElec.Text = (t.BatteryVolts > 5.0)
                ? string.Format("{0:F2}V {1:+#;-#;0}mA", t.BatteryVolts, t.BatteryCurrentMa)
                : ((t.FullCapMwh > 0) ? ((t.FullCapMwh / 1000.0).ToString("F1") + " Wh") : "--");
            _insPowerWall.Text = (t.PdVolts > 1.0)
                ? string.Format("STAPM {0}W · {1:F0}V", t.StapmLimitW, t.PdVolts)
                : string.Format("STAPM {0}W", t.StapmLimitW);
        }

        private static string FormatTemp(int c)
        {
            return (c > 0) ? (c + " °C") : "--";
        }

        private string BuildDomainDetailLine(HardwareTelemetry t)
        {
            if (_activeDomain == 0)
            {
                string pkg = (t.CpuPackageWatts > 0.1) ? string.Format("CPU 封装 {0:F1} W", t.CpuPackageWatts) : "5800H";
                string sys = (t.SystemWatts > 1.5) ? string.Format(" · 整机 {0:F1} W", t.SystemWatts) : "";
                return string.Format("{0}{1} · STAPM 墙 {2} W · 主频 {3:F2} GHz", pkg, sys, t.StapmLimitW, t.CpuFreqGhz);
            }
            if (_activeDomain == 1)
            {
                var zones = new List<string>();
                if (t.CpuTempC > 0)     zones.Add("CPU " + t.CpuTempC + "°");
                if (t.GpuTempC > 0)     zones.Add("核显 " + t.GpuTempC + "°");
                if (t.SocTempC > 0)     zones.Add("供电 " + t.SocTempC + "°");
                if (t.MemTempC > 0)     zones.Add("内存 " + t.MemTempC + "°");
                if (t.PalmTempC > 0)    zones.Add("掌托 " + t.PalmTempC + "°");
                if (t.BatteryTempC > 0) zones.Add("电芯 " + t.BatteryTempC + "°");
                if (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
                    zones.Add(string.Format("风扇 {0}/{1}", Math.Max(0, t.Fan0Rpm), Math.Max(0, t.Fan1Rpm)));
                return (zones.Count > 0) ? string.Join(" · ", zones.ToArray()) : "ACPI 热区传感器就绪";
            }
            if (_activeDomain == 2)
            {
                return string.Format("内存 {0:F1}/{1:F1}G ({2}%) · 读 {3:F1} / 写 {4:F1} MB/s · C盘余 {5:F0}G",
                    t.RamUsedGb, t.RamTotalGb, t.RamLoadPct, t.DiskReadMBs, t.DiskWriteMBs, t.DiskCFreeGb);
            }
            if (t.NetConnected)
            {
                string link = (t.NetLinkMbps > 0) ? (" (" + t.NetLinkMbps + " Mbps)") : "";
                return string.Format("{0}{1} · 下行 ↓ {2}/s · 上行 ↑ {3}/s",
                    t.NetKind, link, FormatSpeed(t.NetDownKBs), FormatSpeed(t.NetUpKBs));
            }
            return "物理网络未连接";
        }

        private void SetDomainSelectionVisual(Button btn, bool active)
        {
            btn.Background  = active ? (Brush)Resources["DomActiveBgBrush"]     : (Brush)Resources["DomIdleBgBrush"];
            btn.BorderBrush = active ? (Brush)Resources["DomActiveStrokeBrush"] : (Brush)Resources["DomIdleStrokeBrush"];
        }

        private void SetArchTileState(Button tile, TextBlock icon, Ellipse led, bool isOn, bool isCritical)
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

        private void SetArchTileBorderOnly(Button tile, TextBlock icon, bool isOn)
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

        private void AnimateBar(Border fill, double trackWidth, double ratio, Brush brush)
        {
            double clamped = Math.Max(0.0, Math.Min(1.0, ratio));
            double targetW = Math.Round(trackWidth * clamped);
            fill.Background = brush;

            if (IsVisible && fill.ActualWidth >= 0)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                fill.BeginAnimation(FrameworkElement.WidthProperty,
                    new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            }
            else
            {
                fill.BeginAnimation(FrameworkElement.WidthProperty, null);
                fill.Width = targetW;
            }
        }

        private void RenderGraph()
        {
            if (_graphCanvas == null) return;
            _graphCanvas.Children.Clear();

            double w = (_graphCanvas.ActualWidth > 60) ? _graphCanvas.ActualWidth : 332.0;
            double h = (_graphCanvas.ActualHeight > 20) ? _graphCanvas.ActualHeight : 52.0;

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
                // 处理器域：主线 CPU 负载 %，叠加淡色副线 CPU 封装功耗 W（量纲分离但同框参照）
                series = cpuArr;
                secondary = pwrArr;
                double pPeak = 0;
                for (int i = 0; i < pwrArr.Length; i++) if (pwrArr[i] > pPeak) pPeak = pwrArr[i];
                secMax = Math.Max(35.0, Math.Ceiling(pPeak / 10.0) * 10.0);
                _txtGraphScale.Text = "CPU 100%";
                _txtGraphPeak.Text  = (pwrArr.Length > 0) ? string.Format("功耗 {0:F1}W", pwrArr[pwrArr.Length - 1]) : "60s";
            }
            else if (_activeDomain == 1)
            {
                series = tmpArr;
                minV = 25.0; maxV = 95.0;
                _txtGraphScale.Text = "25–95 °C";
                _txtGraphPeak.Text  = "60s";
                int lastT = (tmpArr.Length > 0) ? (int)tmpArr[tmpArr.Length - 1] : 50;
                curveColor = (lastT >= 72) ? (Color)Resources["TurboColor"] : (Color)Resources["EcoColor"];
            }
            else if (_activeDomain == 2)
            {
                series = dskArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(10.0, Math.Ceiling((peak * 1.25) / 10.0) * 10.0);
                _txtGraphScale.Text = string.Format("磁盘 {0:F0} MB/s", maxV);
                _txtGraphPeak.Text  = "60s";
                curveColor = (Color)Resources["AccentColor"];
            }
            else
            {
                series = netArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(256.0, Math.Ceiling((peak * 1.25) / 256.0) * 256.0);
                _txtGraphScale.Text = "网络 " + FormatSpeed(maxV) + "/s";
                _txtGraphPeak.Text  = "60s";
                curveColor = (Color)Resources["AccentColor"];
            }

            if (series == null || series.Length == 0) return;
            if (series.Length == 1) series = new double[] { series[0], series[0] };

            int n = series.Length;
            double padTop = 10.0, padBot = 2.5, padRight = 4.0;
            double plotW = Math.Max(20.0, w - padRight);
            double plotH = Math.Max(10.0, h - padTop - padBot);

            // 副线（CPU 功耗走势）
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
                PathGeometry sGeo = BuildSmoothSpline(sPts, false, h);
                _graphCanvas.Children.Add(new Path
                {
                    Data = sGeo,
                    Stroke = (Brush)Resources["TurboBrush"],
                    StrokeThickness = 1.15,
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

            PathGeometry areaGeo = BuildSmoothSpline(pts, true, h);
            LinearGradientBrush areaGrad = new LinearGradientBrush(
                Color.FromArgb(_isDarkTheme ? (byte)48 : (byte)36, curveColor.R, curveColor.G, curveColor.B),
                Color.FromArgb(2, curveColor.R, curveColor.G, curveColor.B),
                new Point(0, 0), new Point(0, 1));
            areaGrad.Freeze();
            _graphCanvas.Children.Add(new Path { Data = areaGeo, Fill = areaGrad });

            PathGeometry lineGeo = BuildSmoothSpline(pts, false, h);
            SolidColorBrush strokeBrush = new SolidColorBrush(curveColor);
            strokeBrush.Freeze();
            _graphCanvas.Children.Add(new Path
            {
                Data = lineGeo,
                Stroke = strokeBrush,
                StrokeThickness = 1.65,
                StrokeLineJoin = PenLineJoin.Round
            });

            // 末端信号圆点
            Point last = pts[n - 1];
            Ellipse dot = new Ellipse { Width = 4.5, Height = 4.5, Fill = strokeBrush };
            Canvas.SetLeft(dot, last.X - 2.25);
            Canvas.SetTop(dot, last.Y - 2.25);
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

            double w = (_batRailCanvas.ActualWidth > 60) ? _batRailCanvas.ActualWidth : 334.0;
            double h = (_batRailCanvas.ActualHeight > 4) ? _batRailCanvas.ActualHeight : 10.0;
            double barH = 5.0;
            double barY = (h - barH) / 2.0;

            Border track = new Border
            {
                Width = w, Height = barH, CornerRadius = new CornerRadius(2.5),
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
                    Width = Math.Max(2, x2 - x1), Height = barH, CornerRadius = new CornerRadius(1.5),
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
                Width = Math.Max(5, w * (pct / 100.0)), Height = barH, CornerRadius = new CornerRadius(2.5),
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

                Rectangle tLow = new Rectangle { Width = 1.5, Height = h - 2, RadiusX = 0.75, RadiusY = 0.75, Fill = tick, Opacity = 0.45 };
                Canvas.SetLeft(tLow, Math.Max(0, Math.Min(w - 1.5, xLow - 0.75)));
                Canvas.SetTop(tLow, 1);
                _batRailCanvas.Children.Add(tLow);

                Rectangle tUp = new Rectangle { Width = 2.0, Height = h, RadiusX = 1.0, RadiusY = 1.0, Fill = tick, Opacity = 0.92 };
                Canvas.SetLeft(tUp, Math.Max(0, Math.Min(w - 2.0, xUp - 1.0)));
                Canvas.SetTop(tUp, 0);
                _batRailCanvas.Children.Add(tUp);
            }
        }
    }
}
