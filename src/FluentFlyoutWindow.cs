using System;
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

        // 0=CPU, 1=功耗, 2=网络, 3=温度
        private int _graphChannel = 0;
        private int _lastPerfIndex = -1;
        private int _lastChargeIndex = -1;

        public DateTime LastDeactivateUtc { get; private set; }

        private int _customLower = 60;
        private int _customUpper = 80;

        // Visual roots & ambient mode ribbon
        private Border _rootBorder;
        private Grid _viewHost;
        private FrameworkElement _mainView;
        private FrameworkElement _settingsView;
        private Border _modeTopRibbon;
        private Border _modeAmbientGlow;
        private SolidColorBrush _modeRibbonBrush;
        private SolidColorBrush _modeGlowBrush;

        // Hero 3-way Power Mode Switch (with sliding pill)
        private Grid _perfTrackGrid;
        private Border _perfSliderPill;
        private TranslateTransform _perfSliderTx;
        private SolidColorBrush _perfPillBrush;
        private Button _btnModeEco, _btnModeBal, _btnModeTurbo;
        private TextBlock _lblModeEco, _lblModeBal, _lblModeTurbo;

        // Zone 2: 4-Channel Win11 Task Manager Graph
        private RadioButton _tabCpu, _tabPower, _tabNet, _tabTemp;
        private TextBlock _txtGraphPrimary, _txtGraphAxisTop;
        private Canvas _graphCanvas;

        // Zone 3: 3x2 Complete Hardware Telemetry Matrix
        private TextBlock _mCpuVal, _mCpuSub;
        private TextBlock _mRamVal, _mRamSub;
        private TextBlock _mDskVal, _mDskSub;
        private TextBlock _mNetVal, _mNetSub;
        private TextBlock _mTmpVal, _mTmpSub;
        private TextBlock _mFanVal, _mFanSub;
        private Border _bCpu, _bRam, _bDsk, _bNet, _bTmp, _bFan0, _bFan1;
        private Border _tCpu, _tRam, _tDsk, _tNet, _tTmp, _tFan0, _tFan1;

        // Zone 4: Power Flow & EC Battery Guard (with sliding pill)
        private TextBlock _txtBatIcon, _txtBatPct, _txtFlowBadge, _txtBatEta, _txtEcRange;
        private Border _flowBadgeBorder;
        private Canvas _batRailCanvas;
        private Grid _chargeTrackGrid;
        private Border _chargeSliderPill;
        private TranslateTransform _chargeSliderTx;
        private Button _segAdaptive, _segFull, _segProtect;
        private TextBlock _lblSegAdaptive, _lblSegFull, _lblSegProtect;

        // Zone 5: 3x2 Ergonomic Win11 Quick Settings
        private ToggleButton _tileHz;
        private TextBlock _valHz;
        private ToggleButton _tileFnLock;
        private TextBlock _valFnLock;
        private Button _tileKbd;
        private TextBlock _valKbd;
        private Border _pipK1, _pipK2;

        private ToggleButton _tileMic;
        private TextBlock _icoMic, _valMic;
        private ToggleButton _tileAwake;
        private TextBlock _valAwake;
        private Button _tileAudio;
        private TextBlock _valAudio;
        private Border _pipA1, _pipA2, _pipA3, _pipA4;

        // Footer & Settings
        private TextBlock _txtFooterSpec;
        private CheckBox _chkAutoStart, _chkMeetingAuto;
        private Button _btnKbdTimeout;
        private Slider _meetTargetSlider;
        private TextBlock _txtMeetTargetPct, _txtCustomLower, _txtCustomUpper, _txtSettingsStatus;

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

            byte ar, ag, ab;
            SettingsStore.GetFluentAccentRgb(dark, out ar, out ag, out ab);
            Color accent = Color.FromRgb(ar, ag, ab);
            Color accentHover = dark
                ? Color.FromRgb((byte)Math.Min(255, ar + 12), (byte)Math.Min(255, ag + 12), (byte)Math.Min(255, ab + 12))
                : Color.FromRgb((byte)Math.Max(0, ar - 12), (byte)Math.Max(0, ag - 12), (byte)Math.Max(0, ab - 12));

            double luma = 0.2126 * ar + 0.7152 * ag + 0.0722 * ab;
            Color accentText = (luma > 145.0) ? Color.FromRgb(14, 16, 20) : Colors.White;

            Color eco   = dark ? Color.FromRgb(52, 211, 153) : Color.FromRgb(16, 163, 108);
            Color turbo = dark ? Color.FromRgb(251, 146, 60) : Color.FromRgb(224, 96, 16);
            Color warn  = dark ? Color.FromRgb(250, 204, 21) : Color.FromRgb(180, 100, 0);
            Color crit  = Color.FromRgb(196, 43, 28);
            Color critH = dark ? Color.FromRgb(214, 58, 42) : Color.FromRgb(176, 36, 22);

            Resources["AccentColor"]        = accent;
            Resources["EcoColor"]           = eco;
            Resources["TurboColor"]         = turbo;
            Resources["AccentBrush"]        = new SolidColorBrush(accent);
            Resources["AccentHoverBrush"]   = new SolidColorBrush(accentHover);
            Resources["AccentTextBrush"]    = new SolidColorBrush(accentText);
            Resources["AccentTextDimBrush"] = new SolidColorBrush(Color.FromArgb(68, accentText.R, accentText.G, accentText.B));
            Resources["EcoBrush"]           = new SolidColorBrush(eco);
            Resources["TurboBrush"]         = new SolidColorBrush(turbo);
            Resources["WarnBrush"]          = new SolidColorBrush(warn);
            Resources["CriticalBrush"]      = new SolidColorBrush(crit);
            Resources["CriticalHoverBrush"] = new SolidColorBrush(critH);

            if (dark)
            {
                Resources["SurfaceBrush"]       = new SolidColorBrush(Color.FromArgb(182, 28, 30, 34));
                Resources["SurfaceStrokeBrush"] = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
                Resources["FooterTintBrush"]    = new SolidColorBrush(Color.FromArgb(56, 0, 0, 0));
                Resources["WellBgBrush"]        = new SolidColorBrush(Color.FromArgb(68, 0, 0, 0));
                Resources["GraphBgBrush"]       = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0));
                Resources["GraphBorderBrush"]   = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                Resources["GraphGridBrush"]     = new SolidColorBrush(Color.FromArgb(15, 255, 255, 255));
                Resources["ControlBgBrush"]     = new SolidColorBrush(Color.FromArgb(15, 255, 255, 255));
                Resources["ControlHoverBrush"]  = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
                Resources["ControlStrokeBrush"] = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["PillBgBrush"]        = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
                Resources["PillStrokeBrush"]    = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
                Resources["DividerBrush"]       = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["TrackBgBrush"]       = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
                Resources["EcBandBrush"]        = new SolidColorBrush(Color.FromArgb(44, ar, ag, ab));
                Resources["EcTickBrush"]        = new SolidColorBrush(Color.FromArgb(215, 255, 255, 255));
                Resources["FlowNeutralBg"]      = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                Resources["FlowChgBg"]          = new SolidColorBrush(Color.FromArgb(34, 52, 211, 153));
                Resources["FlowDisBg"]          = new SolidColorBrush(Color.FromArgb(34, 251, 146, 60));
                Resources["TextPrimaryBrush"]   = new SolidColorBrush(Color.FromRgb(248, 250, 252));
                Resources["TextSecondaryBrush"] = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
                Resources["TextMutedBrush"]     = new SolidColorBrush(Color.FromArgb(136, 255, 255, 255));
                Resources["PipOffBrush"]        = new SolidColorBrush(Color.FromArgb(52, 255, 255, 255));
                Resources["ThumbOuterBrush"]    = new SolidColorBrush(Color.FromRgb(64, 66, 72));
                Resources["ThumbBorderBrush"]   = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));
                Resources["ToggleOffBorder"]    = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255));
                Resources["ToggleOffKnob"]      = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255));
            }
            else
            {
                Resources["SurfaceBrush"]       = new SolidColorBrush(Color.FromArgb(196, 243, 244, 246));
                Resources["SurfaceStrokeBrush"] = new SolidColorBrush(Color.FromArgb(22, 0, 0, 0));
                Resources["FooterTintBrush"]    = new SolidColorBrush(Color.FromArgb(14, 0, 0, 0));
                Resources["WellBgBrush"]        = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
                Resources["GraphBgBrush"]       = new SolidColorBrush(Color.FromArgb(155, 255, 255, 255));
                Resources["GraphBorderBrush"]   = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
                Resources["GraphGridBrush"]     = new SolidColorBrush(Color.FromArgb(14, 0, 0, 0));
                Resources["ControlBgBrush"]     = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
                Resources["ControlHoverBrush"]  = new SolidColorBrush(Color.FromArgb(236, 255, 255, 255));
                Resources["ControlStrokeBrush"] = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
                Resources["PillBgBrush"]        = new SolidColorBrush(Color.FromArgb(245, 255, 255, 255));
                Resources["PillStrokeBrush"]    = new SolidColorBrush(Color.FromArgb(22, 0, 0, 0));
                Resources["DividerBrush"]       = new SolidColorBrush(Color.FromArgb(16, 0, 0, 0));
                Resources["TrackBgBrush"]       = new SolidColorBrush(Color.FromArgb(24, 0, 0, 0));
                Resources["EcBandBrush"]        = new SolidColorBrush(Color.FromArgb(36, ar, ag, ab));
                Resources["EcTickBrush"]        = new SolidColorBrush(Color.FromArgb(185, 0, 0, 0));
                Resources["FlowNeutralBg"]      = new SolidColorBrush(Color.FromArgb(14, 0, 0, 0));
                Resources["FlowChgBg"]          = new SolidColorBrush(Color.FromArgb(28, 16, 163, 108));
                Resources["FlowDisBg"]          = new SolidColorBrush(Color.FromArgb(28, 224, 96, 16));
                Resources["TextPrimaryBrush"]   = new SolidColorBrush(Color.FromRgb(22, 24, 28));
                Resources["TextSecondaryBrush"] = new SolidColorBrush(Color.FromArgb(185, 0, 0, 0));
                Resources["TextMutedBrush"]     = new SolidColorBrush(Color.FromArgb(128, 0, 0, 0));
                Resources["PipOffBrush"]        = new SolidColorBrush(Color.FromArgb(42, 0, 0, 0));
                Resources["ThumbOuterBrush"]    = new SolidColorBrush(Colors.White);
                Resources["ThumbBorderBrush"]   = new SolidColorBrush(Color.FromArgb(32, 0, 0, 0));
                Resources["ToggleOffBorder"]    = new SolidColorBrush(Color.FromArgb(125, 0, 0, 0));
                Resources["ToggleOffKnob"]      = new SolidColorBrush(Color.FromArgb(155, 0, 0, 0));
            }
        }

        private void BuildXamlContent()
        {
            const string xaml = @"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Name='RootBorder'
        Background='{DynamicResource SurfaceBrush}'
        BorderBrush='{DynamicResource SurfaceStrokeBrush}'
        BorderThickness='1' CornerRadius='8' ClipToBounds='True'>
  <Border.Resources>
    <FontFamily x:Key='IconFont'>Segoe Fluent Icons, Segoe MDL2 Assets</FontFamily>

    <Style x:Key='Win11GhostIconBtn' TargetType='Button'>
      <Setter Property='Width' Value='30'/>
      <Setter Property='Height' Value='30'/>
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
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlHoverBrush}'/>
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

    <!-- 透明滑动槽内按键 -->
    <Style x:Key='SlideSegmentBtn' TargetType='Button'>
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

    <Style x:Key='Win11UnderlineTab' TargetType='RadioButton'>
      <Setter Property='Height' Value='26'/>
      <Setter Property='Padding' Value='7,0'/>
      <Setter Property='Background' Value='Transparent'/>
      <Setter Property='Foreground' Value='{DynamicResource TextMutedBrush}'/>
      <Setter Property='FontSize' Value='12'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='RadioButton'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
              <Grid>
                <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center' Margin='0,0,0,2'/>
                <Border x:Name='ind' Height='2.5' Width='14' CornerRadius='1.25' Background='Transparent' HorizontalAlignment='Center' VerticalAlignment='Bottom'/>
              </Grid>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlBgBrush}'/>
                <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
              </Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
                <Setter Property='FontWeight' Value='SemiBold'/>
                <Setter TargetName='ind' Property='Background' Value='{DynamicResource AccentBrush}'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <!-- Win11 Quick Settings 按压微缩弹回磁贴 -->
    <Style x:Key='Win11QuickToggle' TargetType='ToggleButton'>
      <Setter Property='Height' Value='42'/>
      <Setter Property='Background' Value='{DynamicResource ControlBgBrush}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource ControlStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='RenderTransformOrigin' Value='0.5,0.5'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ToggleButton'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' RenderTransformOrigin='0.5,0.5'>
              <Border.RenderTransform>
                <ScaleTransform x:Name='sc' ScaleX='1' ScaleY='1'/>
              </Border.RenderTransform>
              <ContentPresenter x:Name='cp' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlHoverBrush}'/>
              </Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource AccentBrush}'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='Transparent'/>
                <Setter Property='Foreground' Value='{DynamicResource AccentTextBrush}'/>
              </Trigger>
              <MultiTrigger>
                <MultiTrigger.Conditions>
                  <Condition Property='IsChecked' Value='True'/>
                  <Condition Property='IsMouseOver' Value='True'/>
                </MultiTrigger.Conditions>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource AccentHoverBrush}'/>
              </MultiTrigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='RenderTransform'>
                  <Setter.Value><ScaleTransform ScaleX='0.96' ScaleY='0.96'/></Setter.Value>
                </Setter>
                <Setter TargetName='cp' Property='Opacity' Value='0.82'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Win11QuickCriticalToggle' TargetType='ToggleButton' BasedOn='{StaticResource Win11QuickToggle}'>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='ToggleButton'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' RenderTransformOrigin='0.5,0.5'>
              <Border.RenderTransform>
                <ScaleTransform x:Name='sc' ScaleX='1' ScaleY='1'/>
              </Border.RenderTransform>
              <ContentPresenter x:Name='cp' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlHoverBrush}'/>
              </Trigger>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource CriticalBrush}'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='Transparent'/>
                <Setter Property='Foreground' Value='White'/>
              </Trigger>
              <MultiTrigger>
                <MultiTrigger.Conditions>
                  <Condition Property='IsChecked' Value='True'/>
                  <Condition Property='IsMouseOver' Value='True'/>
                </MultiTrigger.Conditions>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource CriticalHoverBrush}'/>
              </MultiTrigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='RenderTransform'>
                  <Setter.Value><ScaleTransform ScaleX='0.96' ScaleY='0.96'/></Setter.Value>
                </Setter>
                <Setter TargetName='cp' Property='Opacity' Value='0.82'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Win11QuickCycle' TargetType='Button'>
      <Setter Property='Height' Value='42'/>
      <Setter Property='Background' Value='{DynamicResource ControlBgBrush}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource ControlStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' RenderTransformOrigin='0.5,0.5'>
              <Border.RenderTransform>
                <ScaleTransform x:Name='sc' ScaleX='1' ScaleY='1'/>
              </Border.RenderTransform>
              <ContentPresenter x:Name='cp' HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Opacity' Value='0.92'/>
              </Trigger>
              <Trigger Property='IsPressed' Value='True'>
                <Setter TargetName='bd' Property='RenderTransform'>
                  <Setter.Value><ScaleTransform ScaleX='0.96' ScaleY='0.96'/></Setter.Value>
                </Setter>
                <Setter TargetName='cp' Property='Opacity' Value='0.82'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Win11StdBtn' TargetType='Button'>
      <Setter Property='Height' Value='28'/>
      <Setter Property='Padding' Value='10,0'/>
      <Setter Property='Background' Value='{DynamicResource ControlBgBrush}'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
      <Setter Property='BorderBrush' Value='{DynamicResource ControlStrokeBrush}'/>
      <Setter Property='BorderThickness' Value='1'/>
      <Setter Property='FontSize' Value='12'/>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource ControlHoverBrush}'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Win11AccentBtn' TargetType='Button' BasedOn='{StaticResource Win11StdBtn}'>
      <Setter Property='Background' Value='{DynamicResource AccentBrush}'/>
      <Setter Property='Foreground' Value='{DynamicResource AccentTextBrush}'/>
      <Setter Property='BorderBrush' Value='Transparent'/>
      <Setter Property='FontWeight' Value='SemiBold'/>
    </Style>

    <Style x:Key='Win11DangerBtn' TargetType='Button' BasedOn='{StaticResource Win11StdBtn}'>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' CornerRadius='4' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' Padding='{TemplateBinding Padding}'>
              <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='{DynamicResource CriticalBrush}'/>
                <Setter TargetName='bd' Property='BorderBrush' Value='Transparent'/>
                <Setter Property='Foreground' Value='White'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>

    <Style x:Key='Win11ToggleSwitch' TargetType='CheckBox'>
      <Setter Property='Cursor' Value='Hand'/>
      <Setter Property='Foreground' Value='{DynamicResource TextPrimaryBrush}'/>
      <Setter Property='FontSize' Value='12.5'/>
      <Setter Property='Template'>
        <Setter.Value>
          <ControlTemplate TargetType='CheckBox'>
            <Grid Background='Transparent'>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width='Auto'/>
                <ColumnDefinition Width='*'/>
              </Grid.ColumnDefinitions>
              <Border x:Name='track' Grid.Column='0' Width='38' Height='20' CornerRadius='10'
                      Background='Transparent' BorderBrush='{DynamicResource ToggleOffBorder}' BorderThickness='1' VerticalAlignment='Center'>
                <Ellipse x:Name='knob' Width='12' Height='12' Fill='{DynamicResource ToggleOffKnob}' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='3,0,0,0'/>
              </Border>
              <ContentPresenter Grid.Column='1' Margin='10,0,0,0' VerticalAlignment='Center'/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property='IsChecked' Value='True'>
                <Setter TargetName='track' Property='Background' Value='{DynamicResource AccentBrush}'/>
                <Setter TargetName='track' Property='BorderBrush' Value='{DynamicResource AccentBrush}'/>
                <Setter TargetName='knob' Property='Fill' Value='{DynamicResource AccentTextBrush}'/>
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
                        <Border Background='Transparent' Height='18'/>
                      </ControlTemplate>
                    </RepeatButton.Template>
                  </RepeatButton>
                </Track.IncreaseRepeatButton>
                <Track.Thumb>
                  <Thumb Width='18' Height='18'>
                    <Thumb.Template>
                      <ControlTemplate TargetType='Thumb'>
                        <Grid>
                          <Ellipse Width='18' Height='18' Fill='{DynamicResource ThumbOuterBrush}' Stroke='{DynamicResource ThumbBorderBrush}' StrokeThickness='1'/>
                          <Ellipse Width='9' Height='9' Fill='{DynamicResource AccentBrush}'/>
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
    <!-- 顶部模式氛围光晕 + 2px 光带（随 省电/智能/高能 平滑变色） -->
    <Border x:Name='ModeAmbientGlow' Height='54' VerticalAlignment='Top' IsHitTestVisible='False' Opacity='0.11'>
      <Border.OpacityMask>
        <LinearGradientBrush StartPoint='0,0' EndPoint='0,1'>
          <GradientStop Color='#FFFFFFFF' Offset='0'/>
          <GradientStop Color='#00FFFFFF' Offset='1'/>
        </LinearGradientBrush>
      </Border.OpacityMask>
    </Border>
    <Border x:Name='ModeTopRibbon' Height='2' Margin='8,0,8,0' CornerRadius='0,0,1,1' VerticalAlignment='Top' IsHitTestVisible='False'/>

    <!-- ==================== 主控制面板 ==================== -->
    <StackPanel x:Name='MainView'>

      <!-- 一、顶部三档功耗模式滑块（省电 / 智能 35W / 高能 50W — 实体滑块丝滑动效） -->
      <Border Margin='14,12,14,0' CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='3'>
        <Grid x:Name='PerfTrackGrid' Height='30'>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='*'/>
          </Grid.ColumnDefinitions>
          <!-- 滑动指示胶囊 -->
          <Border x:Name='PerfSliderPill' Grid.Column='0' CornerRadius='4' BorderThickness='1' BorderBrush='{DynamicResource PillStrokeBrush}'>
            <Border.RenderTransform>
              <TranslateTransform x:Name='PerfSliderTx' X='0'/>
            </Border.RenderTransform>
          </Border>
          <Button x:Name='BtnModeEco' Grid.Column='0' Style='{StaticResource SlideSegmentBtn}'>
            <TextBlock x:Name='LblModeEco' Text='省电' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='BtnModeBal' Grid.Column='1' Style='{StaticResource SlideSegmentBtn}'>
            <TextBlock x:Name='LblModeBal' Text='智能 35W' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
          <Button x:Name='BtnModeTurbo' Grid.Column='2' Style='{StaticResource SlideSegmentBtn}'>
            <TextBlock x:Name='LblModeTurbo' Text='高能 50W' FontSize='12' Foreground='{DynamicResource TextMutedBrush}'/>
          </Button>
        </Grid>
      </Border>

      <!-- 二、Win11 任务管理器四通道实时监测波形（CPU / 功耗 / 网络 / 温度） -->
      <StackPanel Margin='14,10,14,0'>
        <Grid Margin='0,0,0,6'>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Left' VerticalAlignment='Center'>
            <RadioButton x:Name='TabCpu' GroupName='GraphChan' Style='{StaticResource Win11UnderlineTab}' Content='CPU' IsChecked='True'/>
            <RadioButton x:Name='TabPower' GroupName='GraphChan' Style='{StaticResource Win11UnderlineTab}' Content='功耗' Margin='1,0,0,0'/>
            <RadioButton x:Name='TabNet' GroupName='GraphChan' Style='{StaticResource Win11UnderlineTab}' Content='网络' Margin='1,0,0,0'/>
            <RadioButton x:Name='TabTemp' GroupName='GraphChan' Style='{StaticResource Win11UnderlineTab}' Content='温度' Margin='1,0,0,0'/>
          </StackPanel>
          <TextBlock x:Name='TxtGraphPrimary' Text='--' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </Grid>

        <Border CornerRadius='4' Background='{DynamicResource GraphBgBrush}' BorderBrush='{DynamicResource GraphBorderBrush}' BorderThickness='1'>
          <Grid Height='54'>
            <Canvas x:Name='GraphCanvas' ClipToBounds='True'/>
            <TextBlock x:Name='TxtGraphAxisTop' Text='100%' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Left' VerticalAlignment='Top' Margin='6,3,0,0' IsHitTestVisible='False'/>
            <TextBlock Text='60s' FontSize='9.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' HorizontalAlignment='Right' VerticalAlignment='Top' Margin='0,3,6,0' IsHitTestVisible='False'/>
          </Grid>
        </Border>

        <!-- 三、3x2 全量硬件监测矩阵（CPU / 内存 / 磁盘 / 网络 / 温度 / 双风扇，丝滑动画进度条） -->
        <UniformGrid Columns='3' Margin='0,10,0,0'>
          <!-- CPU -->
          <StackPanel Margin='0,0,8,8'>
            <Grid>
              <TextBlock Text='CPU' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='MCpuVal' Text='--%' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right'/>
            </Grid>
            <TextBlock x:Name='MCpuSub' Text='-- GHz' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,3'/>
            <Border x:Name='TCpu' Height='2.5' CornerRadius='1.25' Background='{DynamicResource TrackBgBrush}'>
              <Border x:Name='BCpu' Height='2.5' CornerRadius='1.25' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
            </Border>
          </StackPanel>

          <!-- 内存 -->
          <StackPanel Margin='4,0,4,8'>
            <Grid>
              <TextBlock Text='内存' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='MRamVal' Text='--%' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right'/>
            </Grid>
            <TextBlock x:Name='MRamSub' Text='-- / --G' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,3'/>
            <Border x:Name='TRam' Height='2.5' CornerRadius='1.25' Background='{DynamicResource TrackBgBrush}'>
              <Border x:Name='BRam' Height='2.5' CornerRadius='1.25' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
            </Border>
          </StackPanel>

          <!-- 磁盘 -->
          <StackPanel Margin='8,0,0,8'>
            <Grid>
              <TextBlock Text='磁盘' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='MDskVal' Text='--%' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right'/>
            </Grid>
            <TextBlock x:Name='MDskSub' Text='C: --G' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,3'/>
            <Border x:Name='TDsk' Height='2.5' CornerRadius='1.25' Background='{DynamicResource TrackBgBrush}'>
              <Border x:Name='BDsk' Height='2.5' CornerRadius='1.25' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
            </Border>
          </StackPanel>

          <!-- 网络 -->
          <StackPanel Margin='0,0,8,0'>
            <Grid>
              <TextBlock Text='网络' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='MNetVal' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right'/>
            </Grid>
            <TextBlock x:Name='MNetSub' Text='↓0 ↑0' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,3' TextTrimming='CharacterEllipsis'/>
            <Border x:Name='TNet' Height='2.5' CornerRadius='1.25' Background='{DynamicResource TrackBgBrush}'>
              <Border x:Name='BNet' Height='2.5' CornerRadius='1.25' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
            </Border>
          </StackPanel>

          <!-- 温度 -->
          <StackPanel Margin='4,0,4,0'>
            <Grid>
              <TextBlock Text='温度' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='MTmpVal' Text='--°' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right'/>
            </Grid>
            <TextBlock x:Name='MTmpSub' Text='芯 --°' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,3'/>
            <Border x:Name='TTmp' Height='2.5' CornerRadius='1.25' Background='{DynamicResource TrackBgBrush}'>
              <Border x:Name='BTmp' Height='2.5' CornerRadius='1.25' Width='0' HorizontalAlignment='Left' Background='{DynamicResource EcoBrush}'/>
            </Border>
          </StackPanel>

          <!-- 双风扇 -->
          <StackPanel Margin='8,0,0,0'>
            <Grid>
              <TextBlock Text='风扇' FontSize='10.5' Foreground='{DynamicResource TextMutedBrush}'/>
              <TextBlock x:Name='MFanVal' Text='--' FontSize='11.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' HorizontalAlignment='Right'/>
            </Grid>
            <TextBlock x:Name='MFanSub' Text='RPM' FontSize='10' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,1,0,2.5'/>
            <StackPanel>
              <Border x:Name='TFan0' Height='1.8' CornerRadius='0.9' Background='{DynamicResource TrackBgBrush}' Margin='0,0,0,1.2'>
                <Border x:Name='BFan0' Height='1.8' CornerRadius='0.9' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
              </Border>
              <Border x:Name='TFan1' Height='1.8' CornerRadius='0.9' Background='{DynamicResource TrackBgBrush}'>
                <Border x:Name='BFan1' Height='1.8' CornerRadius='0.9' Width='0' HorizontalAlignment='Left' Background='{DynamicResource AccentBrush}'/>
              </Border>
            </StackPanel>
          </StackPanel>
        </UniformGrid>
      </StackPanel>

      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='14,10,14,10'/>

      <!-- 四、实时充/耗电功率流 + EC 电池护电（滑动胶囊） -->
      <StackPanel Margin='14,0,14,0'>
        <Grid>
          <StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
            <TextBlock x:Name='TxtBatIcon' FontFamily='{StaticResource IconFont}' Text='&#xEBA8;' FontSize='15' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='0,1,6,0'/>
            <TextBlock x:Name='TxtBatPct' Text='--%' FontSize='13' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
            <Border x:Name='FlowBadgeBorder' CornerRadius='4' Background='{DynamicResource FlowNeutralBg}' Padding='6,1.5' Margin='8,0,0,0' VerticalAlignment='Center'>
              <TextBlock x:Name='TxtFlowBadge' Text='直供' FontSize='10.5' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}'/>
            </Border>
            <TextBlock x:Name='TxtBatEta' Text='' FontSize='10.5' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='6,0,0,0'/>
          </StackPanel>
          <TextBlock x:Name='TxtEcRange' Text='EC --' FontSize='11' FontWeight='Medium' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Right' VerticalAlignment='Center'/>
        </Grid>

        <Canvas x:Name='BatRailCanvas' Height='10' Margin='0,7,0,7' ClipToBounds='True'/>

        <Border CornerRadius='6' Background='{DynamicResource WellBgBrush}' Padding='2.5'>
          <Grid x:Name='ChargeTrackGrid' Height='26'>
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='*'/>
              <ColumnDefinition Width='*'/>
            </Grid.ColumnDefinitions>
            <Border x:Name='ChargeSliderPill' Grid.Column='0' CornerRadius='4' Background='{DynamicResource PillBgBrush}' BorderBrush='{DynamicResource PillStrokeBrush}' BorderThickness='1'>
              <Border.RenderTransform>
                <TranslateTransform x:Name='ChargeSliderTx' X='0'/>
              </Border.RenderTransform>
            </Border>
            <Button x:Name='SegAdaptive' Grid.Column='0' Style='{StaticResource SlideSegmentBtn}'>
              <TextBlock x:Name='LblSegAdaptive' Text='智能' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
            <Button x:Name='SegFull' Grid.Column='1' Style='{StaticResource SlideSegmentBtn}'>
              <TextBlock x:Name='LblSegFull' Text='满充' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
            <Button x:Name='SegProtect' Grid.Column='2' Style='{StaticResource SlideSegmentBtn}'>
              <TextBlock x:Name='LblSegProtect' Text='护电' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}'/>
            </Button>
          </Grid>
        </Border>
      </StackPanel>

      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='14,10,14,10'/>

      <!-- 五、人体工学落点：Win11 原生 3x2 快捷硬件控制（含 BIOS SLIV 键盘背光） -->
      <UniformGrid Columns='3' Margin='10,0,10,6'>
        <!-- 刷新率 -->
        <StackPanel Margin='4,0,4,9'>
          <ToggleButton x:Name='TileHz' Style='{StaticResource Win11QuickToggle}'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center'>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE7F4;' FontSize='14' VerticalAlignment='Center' Margin='0,0,5,0'/>
              <TextBlock x:Name='ValHz' Text='144Hz' FontSize='12' FontWeight='SemiBold' Typography.NumeralAlignment='Tabular' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <TextBlock Text='刷新率' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Center' Margin='0,3.5,0,0'/>
        </StackPanel>

        <!-- Fn 锁定 -->
        <StackPanel Margin='4,0,4,9'>
          <ToggleButton x:Name='TileFnLock' Style='{StaticResource Win11QuickToggle}'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center'>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE765;' FontSize='14' VerticalAlignment='Center' Margin='0,0,5,0'/>
              <TextBlock x:Name='ValFnLock' Text='F1–12' FontSize='12' FontWeight='SemiBold' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <TextBlock Text='Fn 锁定' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Center' Margin='0,3.5,0,0'/>
        </StackPanel>

        <!-- 键盘背光 (BIOS SLIV 02 07) -->
        <StackPanel Margin='4,0,4,9'>
          <Button x:Name='TileKbd' Style='{StaticResource Win11QuickCycle}'>
            <Grid Width='100' Height='40'>
              <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center' Margin='0,0,0,3'>
                <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE706;' FontSize='13.5' VerticalAlignment='Center' Margin='0,0,5,0'/>
                <TextBlock x:Name='ValKbd' Text='关' FontSize='12' FontWeight='SemiBold' VerticalAlignment='Center'/>
              </StackPanel>
              <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Bottom' Margin='0,0,0,4'>
                <Border x:Name='PipK1' Width='10' Height='2' CornerRadius='1' Background='{DynamicResource PipOffBrush}' Margin='1.5,0'/>
                <Border x:Name='PipK2' Width='10' Height='2' CornerRadius='1' Background='{DynamicResource PipOffBrush}' Margin='1.5,0'/>
              </StackPanel>
            </Grid>
          </Button>
          <TextBlock Text='键盘背光' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Center' Margin='0,3.5,0,0'/>
        </StackPanel>

        <!-- 麦克风 -->
        <StackPanel Margin='4,0,4,4'>
          <ToggleButton x:Name='TileMic' Style='{StaticResource Win11QuickCriticalToggle}'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center'>
              <TextBlock x:Name='IcoMic' FontFamily='{StaticResource IconFont}' Text='&#xE720;' FontSize='14' VerticalAlignment='Center' Margin='0,0,5,0'/>
              <TextBlock x:Name='ValMic' Text='开启' FontSize='12' FontWeight='SemiBold' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <TextBlock Text='麦克风' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Center' Margin='0,3.5,0,0'/>
        </StackPanel>

        <!-- 防休眠 -->
        <StackPanel Margin='4,0,4,4'>
          <ToggleButton x:Name='TileAwake' Style='{StaticResource Win11QuickToggle}'>
            <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center'>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xEC32;' FontSize='14' VerticalAlignment='Center' Margin='0,0,5,0'/>
              <TextBlock x:Name='ValAwake' Text='关闭' FontSize='12' FontWeight='SemiBold' VerticalAlignment='Center'/>
            </StackPanel>
          </ToggleButton>
          <TextBlock Text='防休眠' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Center' Margin='0,3.5,0,0'/>
        </StackPanel>

        <!-- Nahimic -->
        <StackPanel Margin='4,0,4,4'>
          <Button x:Name='TileAudio' Style='{StaticResource Win11QuickCycle}'>
            <Grid Width='100' Height='40'>
              <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Center' Margin='0,0,0,3'>
                <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE7F6;' FontSize='14' VerticalAlignment='Center' Margin='0,0,5,0'/>
                <TextBlock x:Name='ValAudio' Text='智能' FontSize='12' FontWeight='SemiBold' VerticalAlignment='Center'/>
              </StackPanel>
              <StackPanel Orientation='Horizontal' HorizontalAlignment='Center' VerticalAlignment='Bottom' Margin='0,0,0,4'>
                <Border x:Name='PipA1' Width='6' Height='2' CornerRadius='1' Background='{DynamicResource AccentBrush}' Margin='1.5,0'/>
                <Border x:Name='PipA2' Width='6' Height='2' CornerRadius='1' Background='{DynamicResource PipOffBrush}' Margin='1.5,0'/>
                <Border x:Name='PipA3' Width='6' Height='2' CornerRadius='1' Background='{DynamicResource PipOffBrush}' Margin='1.5,0'/>
                <Border x:Name='PipA4' Width='6' Height='2' CornerRadius='1' Background='{DynamicResource PipOffBrush}' Margin='1.5,0'/>
              </StackPanel>
            </Grid>
          </Button>
          <TextBlock Text='Nahimic' FontSize='11' Foreground='{DynamicResource TextSecondaryBrush}' HorizontalAlignment='Center' Margin='0,3.5,0,0'/>
        </StackPanel>
      </UniformGrid>

      <!-- 六、底栏 -->
      <Border BorderThickness='0,1,0,0' BorderBrush='{DynamicResource DividerBrush}' Background='{DynamicResource FooterTintBrush}' CornerRadius='0,0,7,7' Padding='14,5,8,5'>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
          </Grid.ColumnDefinitions>
          <TextBlock x:Name='TxtFooterSpec' Grid.Column='0' Text='HYM-WXX · BIOS 2.12' FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
          <StackPanel Grid.Column='1' Orientation='Horizontal' VerticalAlignment='Center'>
            <Button x:Name='BtnRefresh' Style='{StaticResource Win11GhostIconBtn}'>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72C;' FontSize='12.5'/>
            </Button>
            <Button x:Name='BtnOpenSettings' Style='{StaticResource Win11GhostIconBtn}'>
              <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE713;' FontSize='13.5'/>
            </Button>
          </StackPanel>
        </Grid>
      </Border>
    </StackPanel>

    <!-- ==================== 设置子页 ==================== -->
    <StackPanel x:Name='SettingsView' Visibility='Collapsed'>
      <Grid Margin='8,10,14,8'>
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width='Auto'/>
          <ColumnDefinition Width='*'/>
        </Grid.ColumnDefinitions>
        <Button x:Name='BtnBack' Grid.Column='0' Style='{StaticResource Win11GhostIconBtn}'>
          <TextBlock FontFamily='{StaticResource IconFont}' Text='&#xE72B;' FontSize='13'/>
        </Button>
        <TextBlock Grid.Column='1' Text='设置' FontSize='14' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center' Margin='6,0,0,0'/>
      </Grid>

      <Border Height='1' Background='{DynamicResource DividerBrush}'/>

      <StackPanel Margin='16,14,16,12'>
        <CheckBox x:Name='ChkAutoStart' Style='{StaticResource Win11ToggleSwitch}' Content='开机自启' Margin='0,0,0,12'/>
        <CheckBox x:Name='ChkMeetingAuto' Style='{StaticResource Win11ToggleSwitch}' Content='离电省电' Margin='0,0,0,10'/>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='Auto'/>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='36'/>
          </Grid.ColumnDefinitions>
          <TextBlock Grid.Column='0' Text='离电亮度' FontSize='12' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' Margin='0,0,10,0'/>
          <Slider x:Name='MeetTargetSlider' Grid.Column='1' Style='{StaticResource Win11Slider}' Minimum='25' Maximum='75' Value='50'/>
          <TextBlock x:Name='TxtMeetTargetPct' Grid.Column='2' Text='50%' FontSize='12' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextSecondaryBrush}' VerticalAlignment='Center' HorizontalAlignment='Right'/>
        </Grid>
      </StackPanel>

      <Border Height='1' Background='{DynamicResource DividerBrush}' Margin='16,0,16,12'/>

      <StackPanel Margin='16,0,16,12'>
        <Grid Margin='0,0,0,10'>
          <TextBlock Text='EC 区间' FontSize='12.5' FontWeight='SemiBold' Foreground='{DynamicResource TextPrimaryBrush}' VerticalAlignment='Center'/>
          <Button x:Name='BtnApplyCustom' Style='{StaticResource Win11AccentBtn}' Content='应用' Height='26' Padding='12,0' HorizontalAlignment='Right'/>
        </Grid>
        <UniformGrid Columns='2'>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Left'>
            <TextBlock Text='下限' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
            <Button x:Name='BtnLowMinus' Style='{StaticResource Win11StdBtn}' Content='−' Padding='8,0' Height='26'/>
            <TextBlock x:Name='TxtCustomLower' Text='60%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='36' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
            <Button x:Name='BtnLowPlus' Style='{StaticResource Win11StdBtn}' Content='+' Padding='8,0' Height='26'/>
          </StackPanel>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Right'>
            <TextBlock Text='上限' FontSize='11.5' Foreground='{DynamicResource TextMutedBrush}' VerticalAlignment='Center' Margin='0,0,6,0'/>
            <Button x:Name='BtnUpMinus' Style='{StaticResource Win11StdBtn}' Content='−' Padding='8,0' Height='26'/>
            <TextBlock x:Name='TxtCustomUpper' Text='80%' FontSize='12' Typography.NumeralAlignment='Tabular' Width='38' TextAlignment='Center' VerticalAlignment='Center' Foreground='{DynamicResource TextPrimaryBrush}'/>
            <Button x:Name='BtnUpPlus' Style='{StaticResource Win11StdBtn}' Content='+' Padding='8,0' Height='26'/>
          </StackPanel>
        </UniformGrid>
        <TextBlock x:Name='TxtSettingsStatus' Text='07:30–18:00  78–85% · 其余 40–70%'
                   FontSize='11' Typography.NumeralAlignment='Tabular' Foreground='{DynamicResource TextMutedBrush}' Margin='0,10,0,0'/>
      </StackPanel>

      <Border BorderThickness='0,1,0,0' BorderBrush='{DynamicResource DividerBrush}' Background='{DynamicResource FooterTintBrush}' CornerRadius='0,0,7,7' Padding='14,8'>
        <Grid>
          <StackPanel Orientation='Horizontal' HorizontalAlignment='Left'>
            <Button x:Name='BtnKbdTimeout' Style='{StaticResource Win11StdBtn}' Content='背光超时 15s' Margin='0,0,6,0'/>
            <Button x:Name='BtnNahimic' Style='{StaticResource Win11StdBtn}' Content='Nahimic'/>
          </StackPanel>
          <Button x:Name='BtnExit' Style='{StaticResource Win11DangerBtn}' Content='退出' HorizontalAlignment='Right'/>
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
            _modeAmbientGlow = (Border)_rootBorder.FindName("ModeAmbientGlow");

            Color initAcc = (Color)Resources["AccentColor"];
            _modeRibbonBrush = new SolidColorBrush(initAcc);
            _modeGlowBrush   = new SolidColorBrush(initAcc);
            _perfPillBrush   = new SolidColorBrush(initAcc);
            _modeTopRibbon.Background   = _modeRibbonBrush;
            _modeAmbientGlow.Background = _modeGlowBrush;

            _perfTrackGrid  = (Grid)_rootBorder.FindName("PerfTrackGrid");
            _perfSliderPill = (Border)_rootBorder.FindName("PerfSliderPill");
            _perfSliderTx   = (TranslateTransform)_rootBorder.FindName("PerfSliderTx");
            _perfSliderPill.Background = _perfPillBrush;
            _btnModeEco     = (Button)_rootBorder.FindName("BtnModeEco");
            _btnModeBal     = (Button)_rootBorder.FindName("BtnModeBal");
            _btnModeTurbo   = (Button)_rootBorder.FindName("BtnModeTurbo");
            _lblModeEco     = (TextBlock)_rootBorder.FindName("LblModeEco");
            _lblModeBal     = (TextBlock)_rootBorder.FindName("LblModeBal");
            _lblModeTurbo   = (TextBlock)_rootBorder.FindName("LblModeTurbo");

            _tabCpu          = (RadioButton)_rootBorder.FindName("TabCpu");
            _tabPower        = (RadioButton)_rootBorder.FindName("TabPower");
            _tabNet          = (RadioButton)_rootBorder.FindName("TabNet");
            _tabTemp         = (RadioButton)_rootBorder.FindName("TabTemp");
            _txtGraphPrimary = (TextBlock)_rootBorder.FindName("TxtGraphPrimary");
            _txtGraphAxisTop = (TextBlock)_rootBorder.FindName("TxtGraphAxisTop");
            _graphCanvas     = (Canvas)_rootBorder.FindName("GraphCanvas");

            _mCpuVal = (TextBlock)_rootBorder.FindName("MCpuVal");
            _mCpuSub = (TextBlock)_rootBorder.FindName("MCpuSub");
            _mRamVal = (TextBlock)_rootBorder.FindName("MRamVal");
            _mRamSub = (TextBlock)_rootBorder.FindName("MRamSub");
            _mDskVal = (TextBlock)_rootBorder.FindName("MDskVal");
            _mDskSub = (TextBlock)_rootBorder.FindName("MDskSub");
            _mNetVal = (TextBlock)_rootBorder.FindName("MNetVal");
            _mNetSub = (TextBlock)_rootBorder.FindName("MNetSub");
            _mTmpVal = (TextBlock)_rootBorder.FindName("MTmpVal");
            _mTmpSub = (TextBlock)_rootBorder.FindName("MTmpSub");
            _mFanVal = (TextBlock)_rootBorder.FindName("MFanVal");
            _mFanSub = (TextBlock)_rootBorder.FindName("MFanSub");

            _bCpu  = (Border)_rootBorder.FindName("BCpu");
            _bRam  = (Border)_rootBorder.FindName("BRam");
            _bDsk  = (Border)_rootBorder.FindName("BDsk");
            _bNet  = (Border)_rootBorder.FindName("BNet");
            _bTmp  = (Border)_rootBorder.FindName("BTmp");
            _bFan0 = (Border)_rootBorder.FindName("BFan0");
            _bFan1 = (Border)_rootBorder.FindName("BFan1");
            _tCpu  = (Border)_rootBorder.FindName("TCpu");
            _tRam  = (Border)_rootBorder.FindName("TRam");
            _tDsk  = (Border)_rootBorder.FindName("TDsk");
            _tNet  = (Border)_rootBorder.FindName("TNet");
            _tTmp  = (Border)_rootBorder.FindName("TTmp");
            _tFan0 = (Border)_rootBorder.FindName("TFan0");
            _tFan1 = (Border)_rootBorder.FindName("TFan1");

            _txtBatIcon      = (TextBlock)_rootBorder.FindName("TxtBatIcon");
            _txtBatPct       = (TextBlock)_rootBorder.FindName("TxtBatPct");
            _flowBadgeBorder = (Border)_rootBorder.FindName("FlowBadgeBorder");
            _txtFlowBadge    = (TextBlock)_rootBorder.FindName("TxtFlowBadge");
            _txtBatEta       = (TextBlock)_rootBorder.FindName("TxtBatEta");
            _txtEcRange      = (TextBlock)_rootBorder.FindName("TxtEcRange");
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

            _tileHz     = (ToggleButton)_rootBorder.FindName("TileHz");
            _valHz      = (TextBlock)_rootBorder.FindName("ValHz");
            _tileFnLock = (ToggleButton)_rootBorder.FindName("TileFnLock");
            _valFnLock  = (TextBlock)_rootBorder.FindName("ValFnLock");
            _tileKbd    = (Button)_rootBorder.FindName("TileKbd");
            _valKbd     = (TextBlock)_rootBorder.FindName("ValKbd");
            _pipK1      = (Border)_rootBorder.FindName("PipK1");
            _pipK2      = (Border)_rootBorder.FindName("PipK2");

            _tileMic    = (ToggleButton)_rootBorder.FindName("TileMic");
            _icoMic     = (TextBlock)_rootBorder.FindName("IcoMic");
            _valMic     = (TextBlock)_rootBorder.FindName("ValMic");
            _tileAwake  = (ToggleButton)_rootBorder.FindName("TileAwake");
            _valAwake   = (TextBlock)_rootBorder.FindName("ValAwake");
            _tileAudio  = (Button)_rootBorder.FindName("TileAudio");
            _valAudio   = (TextBlock)_rootBorder.FindName("ValAudio");
            _pipA1      = (Border)_rootBorder.FindName("PipA1");
            _pipA2      = (Border)_rootBorder.FindName("PipA2");
            _pipA3      = (Border)_rootBorder.FindName("PipA3");
            _pipA4      = (Border)_rootBorder.FindName("PipA4");

            _txtFooterSpec     = (TextBlock)_rootBorder.FindName("TxtFooterSpec");
            _chkAutoStart      = (CheckBox)_rootBorder.FindName("ChkAutoStart");
            _chkMeetingAuto    = (CheckBox)_rootBorder.FindName("ChkMeetingAuto");
            _btnKbdTimeout     = (Button)_rootBorder.FindName("BtnKbdTimeout");
            _meetTargetSlider  = (Slider)_rootBorder.FindName("MeetTargetSlider");
            _txtMeetTargetPct  = (TextBlock)_rootBorder.FindName("TxtMeetTargetPct");
            _txtCustomLower    = (TextBlock)_rootBorder.FindName("TxtCustomLower");
            _txtCustomUpper    = (TextBlock)_rootBorder.FindName("TxtCustomUpper");
            _txtSettingsStatus = (TextBlock)_rootBorder.FindName("TxtSettingsStatus");

            _graphCanvas.SizeChanged     += delegate { RenderGraph(); };
            _batRailCanvas.SizeChanged   += delegate { RenderBatteryRail(); };
            _perfTrackGrid.SizeChanged   += delegate { UpdatePerfSliderVisual((int)_host.CurrentPerfTier, false); };
            _chargeTrackGrid.SizeChanged += delegate { UpdateChargeSliderVisual(GetChargeIndex(), false); };

            _tabCpu.Checked   += delegate { _graphChannel = 0; RenderFromHostSnapshot(); };
            _tabPower.Checked += delegate { _graphChannel = 1; RenderFromHostSnapshot(); };
            _tabNet.Checked   += delegate { _graphChannel = 2; RenderFromHostSnapshot(); };
            _tabTemp.Checked  += delegate { _graphChannel = 3; RenderFromHostSnapshot(); };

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

            _tileHz.Click        += delegate { _ignoreDeactivateUntil = DateTime.UtcNow.AddMilliseconds(700); _host.ToggleRefreshRateAsync(); };
            _tileFnLock.Click    += delegate { _host.ToggleFnLockAsync(); };
            _tileKbd.Click       += delegate { _host.CycleKeyboardBacklightLevelAsync(); };
            _tileMic.Click       += delegate { _host.ToggleMicMuteAsync(); };
            _tileAwake.Click     += delegate { _host.ToggleKeepAwake(); };
            _tileAudio.Click     += delegate { _host.CycleAudioModeAsync(); };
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
                        Dispatcher.BeginInvoke((Action)delegate { _txtSettingsStatus.Text = target ? "已启用开机自启" : "已关闭开机自启"; });
                    }
                    catch (Exception ex)
                    {
                        Dispatcher.BeginInvoke((Action)delegate
                        {
                            _chkAutoStart.IsChecked = !target;
                            _txtSettingsStatus.Text = ex.Message;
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
            double measuredH = DesiredSize.Height > 40 ? DesiredSize.Height : 540;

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
                TranslateTransform tt = new TranslateTransform(showSettings ? 12 : -12, 0);
                target.RenderTransform = tt;
                target.Opacity = 0;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(showSettings ? 12 : -12, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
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
            double trackW = (_perfTrackGrid.ActualWidth > 60) ? _perfTrackGrid.ActualWidth : 342.0;
            double segW = trackW / 3.0;
            double targetX = segW * perfIdx;

            Color modeCol = GetModeColor(perfIdx);
            Color pillCol = _isDarkTheme
                ? Color.FromArgb(62, modeCol.R, modeCol.G, modeCol.B)
                : Color.FromArgb(46, modeCol.R, modeCol.G, modeCol.B);

            if (animate && IsVisible)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                _perfSliderTx.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
                _modeRibbonBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(modeCol, TimeSpan.FromMilliseconds(260)));
                _modeGlowBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(modeCol, TimeSpan.FromMilliseconds(260)));
                _perfPillBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                    new ColorAnimation(pillCol, TimeSpan.FromMilliseconds(220)));
            }
            else
            {
                _perfSliderTx.BeginAnimation(TranslateTransform.XProperty, null);
                _perfSliderTx.X = targetX;
                _modeRibbonBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _modeRibbonBrush.Color = modeCol;
                _modeGlowBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _modeGlowBrush.Color = modeCol;
                _perfPillBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                _perfPillBrush.Color = pillCol;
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
                double trackW = (_chargeTrackGrid.ActualWidth > 60) ? _chargeTrackGrid.ActualWidth : 342.0;
                double targetX = (trackW / 3.0) * idx;
                if (animate && IsVisible)
                {
                    CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    _chargeSliderTx.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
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

            Brush accent     = (Brush)Resources["AccentBrush"];
            Brush accentTxt  = (Brush)Resources["AccentTextBrush"];
            Brush accentDim  = (Brush)Resources["AccentTextDimBrush"];
            Brush ctrlBg     = (Brush)Resources["ControlBgBrush"];
            Brush ctrlStroke = (Brush)Resources["ControlStrokeBrush"];
            Brush txtPri     = (Brush)Resources["TextPrimaryBrush"];
            Brush pipOff     = (Brush)Resources["PipOffBrush"];
            Brush eco        = (Brush)Resources["EcoBrush"];
            Brush turbo      = (Brush)Resources["TurboBrush"];
            Brush warn       = (Brush)Resources["WarnBrush"];
            Brush crit       = (Brush)Resources["CriticalBrush"];

            // 1. 顶部三档模式切换（带状态差异与平滑动效）
            int pIdx = (int)_host.CurrentPerfTier;
            _lblModeEco.Text   = "省电";
            _lblModeBal.Text   = p.OnAc ? "智能 35W" : "智能";
            _lblModeTurbo.Text = p.OnAc ? "高能 50W" : "释放 35W";
            bool perfChanged = (_lastPerfIndex >= 0 && _lastPerfIndex != pIdx);
            _lastPerfIndex = pIdx;
            UpdatePerfSliderVisual(pIdx, perfChanged);

            // 2. 四通道波形主读数
            if (_graphChannel == 0)
            {
                _txtGraphPrimary.Text = (t.CpuFreqGhz > 0)
                    ? string.Format("{0}% · {1:F2} GHz", t.CpuLoadPct, t.CpuFreqGhz)
                    : (t.CpuLoadPct + "%");
            }
            else if (_graphChannel == 1)
            {
                if (!t.OnAc && t.SystemWatts > 0.2)
                    _txtGraphPrimary.Text = (t.CpuPackageWatts > 0.1)
                        ? string.Format("耗电 -{0:F1}W · CPU {1:F1}W", t.SystemWatts, t.CpuPackageWatts)
                        : string.Format("耗电 -{0:F1}W", t.SystemWatts);
                else if (t.OnAc && t.PowerWatts > 0.5)
                    _txtGraphPrimary.Text = (t.CpuPackageWatts > 0.1)
                        ? string.Format("充电 +{0:F1}W · CPU {1:F1}W", t.PowerWatts, t.CpuPackageWatts)
                        : string.Format("充电 +{0:F1}W", t.PowerWatts);
                else if (t.CpuPackageWatts > 0.1)
                    _txtGraphPrimary.Text = (t.SystemWatts > 1.0)
                        ? string.Format("CPU {0:F1}W · 整机 {1:F0}W", t.CpuPackageWatts, t.SystemWatts)
                        : string.Format("CPU {0:F1}W · 直供", t.CpuPackageWatts);
                else
                    _txtGraphPrimary.Text = "STAPM " + t.StapmLimitW + "W";
            }
            else if (_graphChannel == 2)
            {
                _txtGraphPrimary.Text = t.NetConnected
                    ? string.Format("↓{0}  ↑{1}", FormatSpeed(t.NetDownKBs), FormatSpeed(t.NetUpKBs))
                    : "未连接";
            }
            else
            {
                int tc = (t.CpuTempC > 0) ? t.CpuTempC : t.BatteryTempC;
                string fStr = (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0) ? string.Format(" · {0} RPM", (Math.Max(0, t.Fan0Rpm) + Math.Max(0, t.Fan1Rpm)) / 2) : "";
                _txtGraphPrimary.Text = (tc > 0) ? (tc + "°C" + fStr) : "--°C";
            }

            RenderGraph();

            // 3. 3x2 全量硬件监测矩阵（平滑宽度动画）
            double colW = (_tCpu.ActualWidth > 20) ? _tCpu.ActualWidth : 106.0;

            _mCpuVal.Text = t.CpuLoadPct + "%";
            _mCpuSub.Text = t.CpuFreqGhz > 0 ? (t.CpuFreqGhz.ToString("F2") + " GHz") : "--";
            AnimateBar(_bCpu, colW, t.CpuLoadPct / 100.0, t.CpuLoadPct >= 85 ? turbo : accent);

            _mRamVal.Text = t.RamLoadPct + "%";
            _mRamSub.Text = t.RamTotalGb > 0 ? string.Format("{0:F1} / {1:F0}G", t.RamUsedGb, t.RamTotalGb) : "--";
            AnimateBar(_bRam, colW, t.RamLoadPct / 100.0, t.RamLoadPct >= 85 ? warn : accent);

            _mDskVal.Text = (t.DiskActivePct > 0) ? (t.DiskActivePct + "%") : (t.DiskCUsedPct + "%");
            double rwSum = t.DiskReadMBs + t.DiskWriteMBs;
            _mDskSub.Text = (rwSum >= 1.0)
                ? string.Format("R{0:F0} W{1:F0} MB/s", t.DiskReadMBs, t.DiskWriteMBs)
                : (t.DiskCFreeGb > 0 ? string.Format("C: 余 {0:F0}G", t.DiskCFreeGb) : "--");
            double dskRatio = (rwSum >= 1.0) ? Math.Min(1.0, t.DiskActivePct / 100.0) : (t.DiskCUsedPct / 100.0);
            AnimateBar(_bDsk, colW, dskRatio, t.DiskCUsedPct >= 90 ? warn : accent);

            if (t.NetConnected)
            {
                string linkStr = (t.NetLinkMbps >= 1000)
                    ? string.Format("{0:F1}G", t.NetLinkMbps / 1000.0)
                    : (t.NetLinkMbps > 0 ? (t.NetLinkMbps + "M") : "");
                _mNetVal.Text = string.IsNullOrEmpty(linkStr) ? t.NetKind : (t.NetKind + " " + linkStr);
                _mNetSub.Text = string.Format("↓{0} ↑{1}", FormatSpeed(t.NetDownKBs), FormatSpeed(t.NetUpKBs));
                double netTotalMB = (t.NetDownKBs + t.NetUpKBs) / 1024.0;
                double netRatio = Math.Max(0.06, Math.Min(1.0, Math.Log10(1.0 + netTotalMB * 4.0) / 1.8));
                AnimateBar(_bNet, colW, netRatio, accent);
            }
            else
            {
                _mNetVal.Text = "离线";
                _mNetSub.Text = "--";
                AnimateBar(_bNet, colW, 0, accent);
            }

            int mainT = (t.CpuTempC > 0) ? t.CpuTempC : t.BatteryTempC;
            _mTmpVal.Text = (mainT > 0) ? (mainT + "°C") : "--";
            _mTmpSub.Text = (t.BatteryTempC > 0) ? ("芯 " + t.BatteryTempC + "°") : "ACPI";
            double tmpRatio = (mainT > 0) ? Math.Max(0.06, Math.Min(1.0, (mainT - 25.0) / 70.0)) : 0.0;
            AnimateBar(_bTmp, colW, tmpRatio, mainT >= 80 ? crit : (mainT >= 68 ? turbo : eco));

            if (t.Fan0Rpm >= 0 || t.Fan1Rpm >= 0)
            {
                int f0 = Math.Max(0, t.Fan0Rpm);
                int f1 = Math.Max(0, t.Fan1Rpm);
                int avg = (f0 + f1) / 2;
                _mFanVal.Text = (avg == 0) ? "0" : ((avg >= 1000) ? ((avg / 1000.0).ToString("F1") + "k") : avg.ToString());
                _mFanSub.Text = (avg == 0) ? "停转"
                    : ((f0 >= 1000 || f1 >= 1000) ? string.Format("{0:F1} / {1:F1}k", f0 / 1000.0, f1 / 1000.0) : string.Format("{0} / {1}", f0, f1));
                AnimateBar(_bFan0, colW, f0 / 5500.0, f0 >= 4200 ? turbo : accent);
                AnimateBar(_bFan1, colW, f1 / 5500.0, f1 >= 4200 ? turbo : accent);
            }
            else
            {
                _mFanVal.Text = "--";
                _mFanSub.Text = "RPM";
                AnimateBar(_bFan0, colW, 0, accent);
                AnimateBar(_bFan1, colW, 0, accent);
            }

            // 4. 实时充/耗电功率流 + EC 护电
            int pct = p.Percent >= 0 ? p.Percent : t.BatteryPercent;
            _txtBatPct.Text = pct + "%";
            _txtBatIcon.Text = GetBatteryGlyph(pct, p.IsCharging);

            if (p.OnAc && t.PowerWatts > 0.3)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowChgBg"];
                _txtFlowBadge.Foreground    = eco;
                _txtFlowBadge.Text          = string.Format("充电 +{0:F1}W", t.PowerWatts);
                _txtBatEta.Text             = !string.IsNullOrEmpty(t.EtaText) ? t.EtaText : (t.PdVolts > 1 ? string.Format("PD {0:F0}V", t.PdVolts) : "");
            }
            else if (!p.OnAc && t.PowerWatts < -0.3)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowDisBg"];
                _txtFlowBadge.Foreground    = turbo;
                _txtFlowBadge.Text          = string.Format("耗电 -{0:F1}W", Math.Abs(t.PowerWatts));
                _txtBatEta.Text             = !string.IsNullOrEmpty(t.EtaText) ? t.EtaText : "";
            }
            else if (p.OnAc)
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowNeutralBg"];
                _txtFlowBadge.Foreground    = (Brush)Resources["TextSecondaryBrush"];
                _txtFlowBadge.Text          = "直供 0.0W";
                _txtBatEta.Text             = (t.PdVolts > 1.0) ? string.Format("PD {0:F0}V", t.PdVolts) : "";
            }
            else
            {
                _flowBadgeBorder.Background = (Brush)Resources["FlowNeutralBg"];
                _txtFlowBadge.Foreground    = (Brush)Resources["TextSecondaryBrush"];
                _txtFlowBadge.Text          = "离电";
                _txtBatEta.Text             = !string.IsNullOrEmpty(t.EtaText) ? t.EtaText : "";
            }

            if (!string.IsNullOrEmpty(_host.EcErrorText))
            {
                _txtEcRange.Text = "需管理员";
                _txtEcRange.Foreground = warn;
            }
            else if (!string.IsNullOrEmpty(_host.StandbyAuditNote))
            {
                _txtEcRange.Text = _host.StandbyAuditNote;
                _txtEcRange.Foreground = warn;
            }
            else if (_host.HasLimit)
            {
                _txtEcRange.Text = (_host.LastLimit.Upper == 100 && _host.LastLimit.Lower == 0)
                    ? "EC 100%"
                    : string.Format("EC {0}–{1}%", _host.LastLimit.Lower, _host.LastLimit.Upper);
                _txtEcRange.Foreground = (Brush)Resources["TextSecondaryBrush"];
            }
            else
            {
                _txtEcRange.Text = "EC --";
                _txtEcRange.Foreground = (Brush)Resources["TextMutedBrush"];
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
                _lblSegFull.Text = "满充";
            }

            int cIdx = GetChargeIndex();
            bool chargeChanged = (_lastChargeIndex >= 0 && _lastChargeIndex != cIdx);
            _lastChargeIndex = cIdx;
            UpdateChargeSliderVisual(cIdx, chargeChanged);

            // 5. 3x2 Win11 Quick Settings 快捷磁贴
            _tileHz.IsChecked = (d.CurrentHz > d.MinHz && d.MaxHz > d.MinHz);
            _valHz.Text = d.CurrentHz + "Hz";

            _tileFnLock.IsChecked = _host.FnLockOn;
            _valFnLock.Text = _host.FnLockOn ? "F1–12" : "媒体键";

            int kLv = _host.KbdBacklightLevel;
            bool kOn = (kLv > 0);
            _valKbd.Text = (kLv == 0) ? "关" : (kLv == 1 ? "低" : "高");
            _tileKbd.Background  = kOn ? accent : ctrlBg;
            _tileKbd.BorderBrush = kOn ? Brushes.Transparent : ctrlStroke;
            _tileKbd.Foreground  = kOn ? accentTxt : txtPri;
            _pipK1.Background = (kLv >= 1) ? accentTxt : pipOff;
            _pipK2.Background = (kLv >= 2) ? accentTxt : (kOn ? accentDim : pipOff);

            _tileMic.IsChecked = _host.MicMuted;
            _icoMic.Text = _host.MicMuted ? "\uEC54" : "\uE720";
            _valMic.Text = _host.MicMuted ? "已静音" : "开启";

            _tileAwake.IsChecked = _host.KeepAwakeOn;
            _valAwake.Text = _host.KeepAwakeOn ? "常亮" : "关闭";

            NahimicAudioMode am = _host.AudioMode;
            _valAudio.Text = TrayHost.FormatAudioMode(am);
            bool audioActive = (am != NahimicAudioMode.Unavailable && am != NahimicAudioMode.PureOff);
            _tileAudio.Background  = audioActive ? accent : ctrlBg;
            _tileAudio.BorderBrush = audioActive ? Brushes.Transparent : ctrlStroke;
            _tileAudio.Foreground  = audioActive ? accentTxt : txtPri;
            Brush pipOnA  = audioActive ? accentTxt : accent;
            Brush pipOffA = audioActive ? accentDim : pipOff;
            int aIdx = (am == NahimicAudioMode.Unavailable) ? 0 : ((int)am + 1);
            _pipA1.Background = (aIdx == 1) ? pipOnA : pipOffA;
            _pipA2.Background = (aIdx == 2) ? pipOnA : pipOffA;
            _pipA3.Background = (aIdx == 3) ? pipOnA : pipOffA;
            _pipA4.Background = (aIdx == 4) ? pipOnA : pipOffA;

            int kSec = _host.KbdTimeoutSec;
            _btnKbdTimeout.Content = "背光超时 " + ((kSec == 0) ? "常亮" : ((kSec >= 60 && kSec % 60 == 0) ? ((kSec / 60) + "m") : (kSec + "s")));

            if (t.FullCapMwh > 0 && t.DesignCapMwh > 0)
            {
                _txtFooterSpec.Text = string.Format("{0:F1} / {1:F1} Wh · {2:F1}% · {3} 次",
                    t.FullCapMwh / 1000.0, t.DesignCapMwh / 1000.0, t.HealthPercent, t.CycleCount);
            }
            else if (t.FullCapMwh > 0)
            {
                _txtFooterSpec.Text = string.Format("{0:F1} Wh · {1} 次", t.FullCapMwh / 1000.0, t.CycleCount);
            }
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
                    new DoubleAnimation(targetW, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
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

            double w = (_graphCanvas.ActualWidth > 60) ? _graphCanvas.ActualWidth : 344.0;
            double h = (_graphCanvas.ActualHeight > 20) ? _graphCanvas.ActualHeight : 54.0;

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

            double[] cpuArr, pwrArr, netArr, tmpArr;
            _host.CopyTelemetryHistory(out cpuArr, out pwrArr, out netArr, out tmpArr);

            double[] series;
            double minV = 0.0, maxV = 100.0;
            Color curveColor = GetModeColor((int)_host.CurrentPerfTier);

            if (_graphChannel == 1)
            {
                series = pwrArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(15.0, Math.Ceiling((peak * 1.25) / 5.0) * 5.0);
                _txtGraphAxisTop.Text = string.Format("{0:F0}W", maxV);
            }
            else if (_graphChannel == 2)
            {
                series = netArr;
                double peak = 0;
                for (int i = 0; i < series.Length; i++) if (series[i] > peak) peak = series[i];
                maxV = Math.Max(256.0, Math.Ceiling((peak * 1.25) / 256.0) * 256.0);
                _txtGraphAxisTop.Text = FormatSpeed(maxV) + "/s";
                curveColor = (Color)Resources["AccentColor"];
            }
            else if (_graphChannel == 3)
            {
                series = tmpArr;
                minV = 25.0; maxV = 95.0;
                _txtGraphAxisTop.Text = "95°C";
                curveColor = (Color)Resources["TurboColor"];
            }
            else
            {
                series = cpuArr;
                minV = 0.0; maxV = 100.0;
                _txtGraphAxisTop.Text = "100%";
            }

            if (series == null || series.Length == 0) return;
            if (series.Length == 1) series = new double[] { series[0], series[0] };

            int n = series.Length;
            double padTop = 8.0, padBot = 2.0;
            double plotH = Math.Max(10.0, h - padTop - padBot);

            Point[] pts = new Point[n];
            for (int i = 0; i < n; i++)
            {
                double x = (n > 1) ? (w * i / (n - 1)) : w;
                double norm = Math.Max(0.0, Math.Min(1.0, (series[i] - minV) / (maxV - minV)));
                double y = padTop + plotH * (1.0 - norm);
                pts[i] = new Point(x, y);
            }

            PathGeometry areaGeo = BuildSmoothSpline(pts, true, h);
            LinearGradientBrush areaGrad = new LinearGradientBrush(
                Color.FromArgb(_isDarkTheme ? (byte)56 : (byte)42, curveColor.R, curveColor.G, curveColor.B),
                Color.FromArgb(4, curveColor.R, curveColor.G, curveColor.B),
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

            double w = (_batRailCanvas.ActualWidth > 60) ? _batRailCanvas.ActualWidth : 346.0;
            double h = (_batRailCanvas.ActualHeight > 4) ? _batRailCanvas.ActualHeight : 10.0;
            double barH = 4.5;
            double barY = (h - barH) / 2.0;

            Border track = new Border
            {
                Width = w, Height = barH, CornerRadius = new CornerRadius(2.25),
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
                Width = Math.Max(4, w * (pct / 100.0)), Height = barH, CornerRadius = new CornerRadius(2.25),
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

                Rectangle tUp = new Rectangle { Width = 1.8, Height = h, RadiusX = 0.9, RadiusY = 0.9, Fill = tick, Opacity = 0.92 };
                Canvas.SetLeft(tUp, Math.Max(0, Math.Min(w - 1.8, xUp - 0.9)));
                Canvas.SetTop(tUp, 0);
                _batRailCanvas.Children.Add(tUp);
            }
        }

        private static string GetBatteryGlyph(int pct, bool charging)
        {
            if (charging) return "\uEBB2";
            if (pct >= 95) return "\uEBAA";
            if (pct >= 80) return "\uEBA8";
            if (pct >= 60) return "\uEBA6";
            if (pct >= 40) return "\uEBA4";
            if (pct >= 20) return "\uEBA2";
            return "\uEBA0";
        }
    }
}
