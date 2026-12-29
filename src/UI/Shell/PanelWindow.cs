using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace HwCharge
{
    internal enum PanelPage
    {
        Control = 0,
        Monitor = 1,
        Settings = 2
    }

    internal static class XamlLoader
    {
        public static T LoadResource<T>(string resourceName) where T : class
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(resourceName))
            {
                if (s == null) throw new InvalidOperationException("找不到嵌入资源: " + resourceName);
                return (T)XamlReader.Load(s);
            }
        }
    }

    /// <summary>
    /// MagicHub 主壳窗口：固定 360×520 dip，公共顶栏 + 3 页正交宿主 + 底部 48px 常驻 3 等分导航坞。
    /// </summary>
    internal sealed class PanelWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private const int WM_DPICHANGED = 0x02E0;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3;
        private const int DWMSBT_TABBEDWINDOW = 4;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private readonly TrayHost _host;
        private readonly DispatcherTimer _liveTimer;
        private readonly DispatcherTimer _noticeTimer;

        private bool _forceClosing;
        private bool _isDarkTheme = true;
        private PanelPage _currentPage = PanelPage.Control;
        private bool _toastVisible;
        private int _toastGen;
        private int _lastDockIdx = -1;
        private bool _isPinned;
        private double _lastTargetHeight = 520.0;
        private DateTime _lastHiddenUtc = DateTime.MinValue;

        public DateTime LastDeactivateUtc { get; private set; }
        public PanelPage CurrentPage { get { return _currentPage; } }
        public bool IsDarkTheme { get { return _isDarkTheme; } }
        public bool IsPinned { get { return _isPinned; } }

        private Grid _shellRoot;
        private Grid _pageHost;
        private Border _turboTopGlow;
        private int _lastGlowTier = -1;
        private TextBlock _txtHeaderTitle;
        private Button _btnHeaderAction;
        private TextBlock _icoHeaderAction;
        private TextBlock _txtHeaderAction;
        private Button _btnPin;
        private TextBlock _icoPin;

        private TextBlock[] _dockIcons;
        private TextBlock[] _dockLabels;
        private Border[] _dockIndicators;

        private Border _toastBar;
        private TranslateTransform _toastTx;
        private TextBlock _icoToast;
        private TextBlock _txtToast;

        private HomePageController _homePage;
        private MonitorPageController _monitorPage;
        private SettingsPageController _settingsPage;

        public static bool AnimationsAllowed
        {
            get
            {
                try { return SystemParameters.ClientAreaAnimation; }
                catch { return true; }
            }
        }

        public static void MoveSegmentedPill(Grid track, TranslateTransform tx, int count, int idx, bool animate, double fallbackW)
        {
            if (track == null || tx == null || count <= 0) return;
            double w = track.ActualWidth > 40 ? track.ActualWidth : fallbackW;
            double targetX = (w / count) * idx;
            if (animate)
            {
                tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(220)) { EasingFunction = FluentAnim.SpringSettle });
            }
            else
            {
                tx.BeginAnimation(TranslateTransform.XProperty, null);
                tx.X = targetX;
            }
        }

        public PanelWindow(TrayHost host)
        {
            _host = host;
            LastDeactivateUtc = DateTime.MinValue;

            Title = "MagicHub";
            Width = 360;
            MinWidth = 360;
            MaxWidth = 360;
            Height = 520;
            SizeToContent = SizeToContent.Manual;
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

            ResourceDictionary tokens = XamlLoader.LoadResource<ResourceDictionary>("Tokens.xaml");
            if (Application.Current != null && Application.Current.Resources != null)
            {
                if (!Application.Current.Resources.Contains("CardBorder"))
                    Application.Current.Resources.MergedDictionaries.Add(tokens);
            }
            Resources.MergedDictionaries.Add(tokens);

            Grid shell = XamlLoader.LoadResource<Grid>("PanelWindow.xaml");
            _shellRoot = shell;
            Content = shell;

            _pageHost        = (Grid)shell.FindName("PageHost");
            _turboTopGlow    = (Border)shell.FindName("TurboTopGlow");
            _txtHeaderTitle  = (TextBlock)shell.FindName("TxtHeaderTitle");
            _btnHeaderAction = (Button)shell.FindName("BtnHeaderAction");
            _icoHeaderAction = (TextBlock)shell.FindName("IcoHeaderAction");
            _txtHeaderAction = (TextBlock)shell.FindName("TxtHeaderAction");
            _btnPin          = (Button)shell.FindName("BtnPin");
            _icoPin          = (TextBlock)shell.FindName("IcoPin");

            _toastBar = (Border)shell.FindName("ToastBar");
            _toastTx  = (TranslateTransform)shell.FindName("ToastTx");
            _icoToast = (TextBlock)shell.FindName("IcoToast");
            _txtToast = (TextBlock)shell.FindName("TxtToast");

            _dockIcons = new[]
            {
                (TextBlock)shell.FindName("IcoDockControl"),
                (TextBlock)shell.FindName("IcoDockMonitor"),
                (TextBlock)shell.FindName("IcoDockSettings")
            };
            _dockLabels = new[]
            {
                (TextBlock)shell.FindName("LblDockControl"),
                (TextBlock)shell.FindName("LblDockMonitor"),
                (TextBlock)shell.FindName("LblDockSettings")
            };
            _dockIndicators = new[]
            {
                (Border)shell.FindName("IndDockControl"),
                (Border)shell.FindName("IndDockMonitor"),
                (Border)shell.FindName("IndDockSettings")
            };

            ((Button)shell.FindName("BtnDockControl")).Click  += delegate { NavigateTo(PanelPage.Control); };
            ((Button)shell.FindName("BtnDockMonitor")).Click  += delegate { NavigateTo(PanelPage.Monitor); };
            ((Button)shell.FindName("BtnDockSettings")).Click += delegate { NavigateTo(PanelPage.Settings); };

            ((Button)shell.FindName("BtnToastClose")).Click += delegate { _host.DismissNotice(); };
            _btnPin.Click += delegate { TogglePin(); };
            _btnHeaderAction.Click += OnHeaderActionClick;

            ApplyThemeResources(SettingsStore.IsTaskbarDark());

            _homePage     = new HomePageController(_host, this);
            _monitorPage  = new MonitorPageController(_host, this);
            _settingsPage = new SettingsPageController(_host, this);

            _pageHost.Children.Add(_homePage.Root);
            _pageHost.Children.Add(_monitorPage.Root);
            _pageHost.Children.Add(_settingsPage.Root);

            _homePage.RefreshThemeBrushes();
            SetPageVisibility(PanelPage.Control);
            UpdatePinVisual();

            SourceInitialized += OnSourceInitialized;
            Deactivated += OnWindowDeactivated;
            KeyDown += OnWindowKeyDown;
            Closing += OnWindowClosing;
            PreviewMouseLeftButtonDown += OnShellMouseLeftButtonDown;

            _host.StateUpdated += OnHostStateUpdated;

            _liveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _liveTimer.Tick += delegate { if (IsVisible) _host.RefreshTelemetryOnlyAsync(); };

            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _noticeTimer.Tick += delegate
            {
                if (!string.IsNullOrEmpty(_host.LastNotice) && DateTime.UtcNow >= _host.LastNoticeExpireUtc)
                    _host.DismissNotice();
            };
        }

        private void OnHeaderActionClick(object sender, RoutedEventArgs e)
        {
            if (_currentPage == PanelPage.Monitor)
            {
                try
                {
                    Clipboard.SetText(_host.BuildAllReadingsText());
                    _host.ShowNotice("已复制全部读数", false);
                }
                catch { _host.ShowNotice("复制失败", true); }
            }
            else if (_currentPage == PanelPage.Settings)
            {
                if (_settingsPage.ActiveTab == 0)
                    _host.RefreshAllAsync(true);
                else if (_settingsPage.ActiveTab == 1)
                    _settingsPage.ResetTuningToDefault();
            }
        }

        private void OnShellMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            Point pt = e.GetPosition(this);
            if (pt.Y > 38) return;

            DependencyObject dep = e.OriginalSource as DependencyObject;
            while (dep != null)
            {
                if (dep is ButtonBase || dep is Slider || dep is Thumb) return;
                dep = VisualTreeHelper.GetParent(dep);
            }
            try { DragMove(); } catch { }
        }

        public void TogglePin()
        {
            _isPinned = !_isPinned;
            UpdatePinVisual();
        }

        private void UpdatePinVisual()
        {
            if (_btnPin == null || _icoPin == null) return;
            if (_isPinned)
            {
                _btnPin.Background = (Brush)Resources["PinActiveBg"];
                _icoPin.Foreground = (Brush)Resources["AccentBrush"];
                _icoPin.Text       = "\uE840";
                _btnPin.ToolTip    = "取消固定";
            }
            else
            {
                _btnPin.Background = Brushes.Transparent;
                _icoPin.Foreground = (Brush)Resources["TextSecondary"];
                _icoPin.Text       = "\uE718";
                _btnPin.ToolTip    = "固定窗口";
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            HwndSource src = HwndSource.FromHwnd(hwnd);
            if (src != null)
            {
                if (src.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;
                src.AddHook(WndProcHook);
            }
            ApplyDwmBackdrop(hwnd);
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_DPICHANGED && IsVisible)
            {
                Dispatcher.BeginInvoke((Action)delegate
                {
                    if (!IsVisible) return;
                    RecalibrateWindowAfterDpiChange();
                });
            }
            return IntPtr.Zero;
        }

        private void RecalibrateWindowAfterDpiChange()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            MonitorAnchorInfo anchor = TaskbarAnchorHelper.GetAnchorForWindow(hwnd);
            double winScale = TaskbarAnchorHelper.GetWindowDpiScale(hwnd, anchor.DpiScale);
            double clampedH = TaskbarAnchorHelper.ClampPanelDipHeight(anchor, _lastTargetHeight, winScale);

            MinWidth = 360.0; MaxWidth = 360.0; Width = 360.0;
            MinHeight = clampedH; MaxHeight = clampedH; Height = clampedH;
            if (_shellRoot != null) _shellRoot.Height = clampedH;

            int physW = (int)Math.Round(360.0 * winScale);
            int physH = (int)Math.Round(clampedH * winScale);
            TaskbarAnchorHelper.RECT cur;
            int px, py;
            if (TaskbarAnchorHelper.TryGetWindowRect(hwnd, out cur))
                TaskbarAnchorHelper.ComputeResizedPhysicalPos(anchor, cur, physW, physH, winScale, out px, out py);
            else
                TaskbarAnchorHelper.ComputePanelPhysicalPos(anchor, physW, physH, winScale, out px, out py);
            SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER | SWP_NOACTIVATE);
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
                int backdrop = DWMSBT_TABBEDWINDOW;
                if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) != 0)
                {
                    int fallback = DWMSBT_TRANSIENTWINDOW;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref fallback, sizeof(int));
                }
            }
            catch { }
        }

        public void ApplySystemTheme()
        {
            ApplyThemeResources(SettingsStore.IsTaskbarDark());
            ApplyDwmBackdrop(new WindowInteropHelper(this).Handle);
            RenderFromHostSnapshot();
        }

        public void ApplyThemeResources(bool dark)
        {
            _isDarkTheme = dark;
            byte ar, ag, ab;
            SettingsStore.GetFluentAccentRgb(dark, out ar, out ag, out ab);
            Color accent = Color.FromRgb(ar, ag, ab);
            bool lightAccent = (0.299 * ar + 0.587 * ag + 0.114 * ab) > 150.0;

            Color ecoCol     = dark ? Color.FromRgb(0x22, 0xB5, 0x9B) : Color.FromRgb(0x0D, 0x94, 0x88);
            Color turboCol   = dark ? Color.FromRgb(0xE5, 0x3E, 0x5B) : Color.FromRgb(0xDC, 0x26, 0x26);
            Color chgCol     = dark ? Color.FromRgb(0x34, 0xC7, 0x7B) : Color.FromRgb(0x16, 0xA3, 0x4A);
            Color warnCol    = dark ? Color.FromRgb(0xE6, 0x9B, 0x24) : Color.FromRgb(0xD9, 0x77, 0x06);
            Color gpuCol     = dark ? Color.FromRgb(0x5E, 0xD1, 0x85) : Color.FromRgb(0x16, 0xA3, 0x4A);
            Color gpuTempCol = dark ? Color.FromRgb(0xFF, 0x70, 0x43) : Color.FromRgb(0xEA, 0x58, 0x0C);
            Color hotspotCol = dark ? Color.FromRgb(0xFF, 0x5A, 0x36) : Color.FromRgb(0xDC, 0x26, 0x26);

            Resources["AccentColor"]    = accent;
            Resources["AccentBrush"]    = new SolidColorBrush(accent);
            Resources["EcoColor"]       = ecoCol;
            Resources["EcoBrush"]       = new SolidColorBrush(ecoCol);
            Resources["TurboColor"]     = turboCol;
            Resources["TurboBrush"]     = new SolidColorBrush(turboCol);
            Resources["ChargeColor"]    = chgCol;
            Resources["ChargeBrush"]    = new SolidColorBrush(chgCol);
            Resources["WarnColor"]      = warnCol;
            Resources["WarnBrush"]      = new SolidColorBrush(warnCol);
            Resources["GpuColor"]       = gpuCol;
            Resources["GpuBrush"]       = new SolidColorBrush(gpuCol);
            Resources["GpuTempColor"]   = gpuTempCol;
            Resources["GpuTempBrush"]   = new SolidColorBrush(gpuTempCol);
            Resources["HotspotColor"]   = hotspotCol;
            Resources["HotspotBrush"]   = new SolidColorBrush(hotspotCol);
            Resources["PumpBarBrush"]   = new SolidColorBrush(dark ? Color.FromRgb(0x5A, 0x62, 0x6D) : Color.FromRgb(0x94, 0xA3, 0xB8));
            Resources["DangerBrush"]    = new SolidColorBrush(turboCol);
            Resources["TextOnAccent"]   = new SolidColorBrush(lightAccent ? Color.FromRgb(0x10, 0x13, 0x18) : Colors.White);
            Resources["TextOnSemantic"] = new SolidColorBrush(Colors.White);

            if (dark)
            {
                Resources["PanelBg"]       = new SolidColorBrush(Color.FromArgb(0xF2, 0x1B, 0x1D, 0x21));
                Resources["DockBg"]        = new SolidColorBrush(Color.FromArgb(0xEB, 0x15, 0x17, 0x1B));
                Resources["PanelRim"]      = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
                Resources["CardBg"]        = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF));
                Resources["CardHoverBg"]   = new SolidColorBrush(Color.FromArgb(0x19, 0xFF, 0xFF, 0xFF));
                Resources["CardRim"]       = new SolidColorBrush(Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF));
                Resources["TrackBg"]       = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00));
                Resources["SegPillBg"]     = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
                Resources["SegPillRim"]    = Brushes.Transparent;
                Resources["DividerBrush"]  = new SolidColorBrush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF));
                Resources["HoverTint"]     = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Resources["HoverRim"]      = new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
                Resources["PinActiveBg"]   = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
                Resources["TextPrimary"]   = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA));
                Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(0x9C, 0xA3, 0xAF));
                Resources["TextMuted"]     = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
                Resources["CoolBarBrush"]  = new SolidColorBrush(Color.FromRgb(0x5B, 0x65, 0x77));
                Resources["TileWarnBg"]    = new SolidColorBrush(Color.FromRgb(0x2E, 0x23, 0x16));
                Resources["SwitchOffBg"]   = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
                Resources["SwitchOffRim"]  = new SolidColorBrush(Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF));
                Resources["ThumbOuterBg"]  = new SolidColorBrush(Color.FromRgb(0x2B, 0x2F, 0x37));
                Resources["ToastInfoBg"]   = new SolidColorBrush(Color.FromRgb(0x22, 0x26, 0x2E));
                Resources["ToastInfoRim"]  = new SolidColorBrush(Color.FromRgb(0x35, 0x3C, 0x4A));
                Resources["ToastErrBg"]    = new SolidColorBrush(Color.FromRgb(0x31, 0x1B, 0x20));
                Resources["ToastErrRim"]   = new SolidColorBrush(Color.FromRgb(0x7A, 0x2A, 0x38));
            }
            else
            {
                Resources["PanelBg"]       = new SolidColorBrush(Color.FromArgb(0xF5, 0xF3, 0xF4, 0xF6));
                Resources["DockBg"]        = new SolidColorBrush(Color.FromArgb(0xF5, 0xEC, 0xEE, 0xF2));
                Resources["PanelRim"]      = new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00));
                Resources["CardBg"]        = new SolidColorBrush(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF));
                Resources["CardHoverBg"]   = new SolidColorBrush(Colors.White);
                Resources["CardRim"]       = new SolidColorBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                Resources["TrackBg"]       = new SolidColorBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                Resources["SegPillBg"]     = new SolidColorBrush(Colors.White);
                Resources["SegPillRim"]    = new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
                Resources["DividerBrush"]  = new SolidColorBrush(Color.FromArgb(0x10, 0x00, 0x00, 0x00));
                Resources["HoverTint"]     = new SolidColorBrush(Color.FromArgb(0x0C, 0x00, 0x00, 0x00));
                Resources["HoverRim"]      = new SolidColorBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00));
                Resources["PinActiveBg"]   = new SolidColorBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                Resources["TextPrimary"]   = new SolidColorBrush(Color.FromRgb(0x14, 0x16, 0x1A));
                Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(0x55, 0x5C, 0x68));
                Resources["TextMuted"]     = new SolidColorBrush(Color.FromRgb(0x7B, 0x83, 0x92));
                Resources["CoolBarBrush"]  = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
                Resources["TileWarnBg"]    = new SolidColorBrush(Color.FromRgb(0xFE, 0xF3, 0xC7));
                Resources["SwitchOffBg"]   = new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
                Resources["SwitchOffRim"]  = new SolidColorBrush(Color.FromArgb(0x36, 0x00, 0x00, 0x00));
                Resources["ThumbOuterBg"]  = new SolidColorBrush(Colors.White);
                Resources["ToastInfoBg"]   = new SolidColorBrush(Colors.White);
                Resources["ToastInfoRim"]  = new SolidColorBrush(Color.FromRgb(0xD5, 0xDA, 0xE2));
                Resources["ToastErrBg"]    = new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
                Resources["ToastErrRim"]   = new SolidColorBrush(Color.FromRgb(0xE8, 0xA0, 0xA8));
            }

            if (_turboTopGlow != null)
            {
                LinearGradientBrush glow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                glow.GradientStops.Add(new GradientStop(Colors.Transparent, 0.0));
                glow.GradientStops.Add(new GradientStop(Colors.Transparent, 1.0));
                _turboTopGlow.Background = glow;
                _turboTopGlow.Opacity = 1.0;
                _lastGlowTier = -1;
            }
            if (_homePage != null) _homePage.RefreshThemeBrushes();
            UpdateDockVisual();
            UpdatePinVisual();
        }

        private FrameworkElement GetPageElement(PanelPage page)
        {
            switch (page)
            {
                case PanelPage.Monitor:  return _monitorPage.Root;
                case PanelPage.Settings: return _settingsPage.Root;
                default:                 return _homePage.Root;
            }
        }

        private void SetPageVisibility(PanelPage page)
        {
            _homePage.Root.Visibility     = (page == PanelPage.Control)  ? Visibility.Visible : Visibility.Collapsed;
            _monitorPage.Root.Visibility  = (page == PanelPage.Monitor)  ? Visibility.Visible : Visibility.Collapsed;
            _settingsPage.Root.Visibility = (page == PanelPage.Settings) ? Visibility.Visible : Visibility.Collapsed;

            UpdateHeaderForPage(page);
            UpdateDockVisual();
        }

        private void UpdateHeaderForPage(PanelPage page)
        {
            switch (page)
            {
                case PanelPage.Monitor:  _txtHeaderTitle.Text = "监控"; break;
                case PanelPage.Settings: _txtHeaderTitle.Text = "设置"; break;
                default:                 _txtHeaderTitle.Text = "MagicHub"; break;
            }
        }

        private void UpdateHeaderAction(HubState state)
        {
            if (_currentPage == PanelPage.Monitor)
            {
                _icoHeaderAction.Text       = "\uE8C8";
                _icoHeaderAction.Visibility = Visibility.Visible;
                _txtHeaderAction.Text       = "复制";
                _btnHeaderAction.Foreground = (Brush)Resources["TextSecondary"];
                _btnHeaderAction.IsEnabled  = true;
                _btnHeaderAction.Visibility = Visibility.Visible;
            }
            else if (_currentPage == PanelPage.Settings && _settingsPage.ActiveTab == 1)
            {
                _icoHeaderAction.Visibility = Visibility.Collapsed;
                _txtHeaderAction.Text       = "恢复默认";
                _btnHeaderAction.Foreground = (Brush)Resources["TextSecondary"];
                _btnHeaderAction.IsEnabled  = !state.LowBatteryLocked;
                _btnHeaderAction.Visibility = Visibility.Visible;
            }
            else if (_currentPage == PanelPage.Settings && _settingsPage.ActiveTab == 0 && !state.ChargePending && state.ChargeSyncMismatch)
            {
                _icoHeaderAction.Visibility = Visibility.Collapsed;
                _txtHeaderAction.Text       = "重试";
                _btnHeaderAction.Foreground = (Brush)Resources["WarnBrush"];
                _btnHeaderAction.IsEnabled  = true;
                _btnHeaderAction.Visibility = Visibility.Visible;
            }
            else
            {
                _btnHeaderAction.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateDockVisual()
        {
            if (_dockIcons == null) return;
            Brush pri = (Brush)Resources["TextPrimary"];
            Brush muted = (Brush)Resources["TextMuted"];
            int cur = (int)_currentPage;
            bool changed = (_lastDockIdx >= 0 && _lastDockIdx != cur && IsVisible && AnimationsAllowed);
            for (int i = 0; i < 3; i++)
            {
                bool active = (i == cur);
                _dockIcons[i].Foreground = active ? pri : muted;
                _dockLabels[i].Foreground = active ? pri : muted;
                _dockLabels[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                _dockIndicators[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                if (active && changed)
                {
                    _dockIndicators[i].RenderTransformOrigin = new Point(0.5, 0.5);
                    ScaleTransform sc = new ScaleTransform(0.0, 1.0);
                    _dockIndicators[i].RenderTransform = sc;
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = FluentAnim.FastOutSlowIn });

                    TranslateTransform tt = new TranslateTransform(0, -1.5);
                    _dockIcons[i].RenderTransform = tt;
                    tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-1.5, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = FluentAnim.SpringPop });
                }
                else
                {
                    _dockIndicators[i].RenderTransform = null;
                    _dockIcons[i].RenderTransform = null;
                }
            }
            _lastDockIdx = cur;
        }

        public void NavigateTo(PanelPage target)
        {
            if (_currentPage == PanelPage.Control && target != PanelPage.Control)
                _homePage.StopAnimations();

            int prevIdx = (int)_currentPage;
            int nextIdx = (int)target;
            _currentPage = target;
            SetPageVisibility(target);

            FrameworkElement el = GetPageElement(target);
            bool animatePage = (IsVisible && AnimationsAllowed && prevIdx != nextIdx);
            double dx = (nextIdx > prevIdx) ? 14 : -14;
            FluentAnim.SlideFadeIn(el, animatePage ? dx : 0, 0, 220, animatePage);

            if (target == PanelPage.Monitor) _monitorPage.OnNavigatedTo();
            else if (target == PanelPage.Settings) _settingsPage.OnNavigatedTo();
            RenderFromHostSnapshot();
        }

        public void SelectMonitorTab(int idx)
        {
            _monitorPage.SelectTab(idx);
        }

        public void SelectSettingsTab(int idx)
        {
            _settingsPage.SelectTab(idx);
        }

        public void OpenAtActiveTrayScreen()
        {
            if (_lastHiddenUtc == DateTime.MinValue || (DateTime.UtcNow - _lastHiddenUtc).TotalSeconds > 15.0)
            {
                _currentPage = PanelPage.Control;
            }
            SetPageVisibility(_currentPage);
            if (_currentPage == PanelPage.Settings) _settingsPage.OnNavigatedTo();
            RenderFromHostSnapshot();

            TaskbarAnchorHelper.POINT cursor = TaskbarAnchorHelper.GetPhysicalCursorPos();
            MonitorAnchorInfo anchor = TaskbarAnchorHelper.GetAnchorForPoint(cursor);
            double dpiScale = anchor.DpiScale;
            double clampedH = TaskbarAnchorHelper.ClampPanelDipHeight(anchor, _lastTargetHeight, dpiScale);
            ApplyDipDimensions(clampedH);

            int physW = (int)Math.Round(360.0 * dpiScale);
            int physH = (int)Math.Round(clampedH * dpiScale);
            int px, py;
            TaskbarAnchorHelper.ComputePanelPhysicalPos(anchor, physW, physH, dpiScale, out px, out py);

            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER | SWP_NOACTIVATE);
            Show();

            // 窗口落到目标显示器后再按窗口实际 DPI 校准一次，彻底杜绝跨屏/RDP 缩放裁切
            double winScale = TaskbarAnchorHelper.GetWindowDpiScale(hwnd, dpiScale);
            double finalH = TaskbarAnchorHelper.ClampPanelDipHeight(anchor, _lastTargetHeight, winScale);
            if (Math.Abs(finalH - clampedH) > 0.5) ApplyDipDimensions(finalH);
            int finalW = (int)Math.Round(360.0 * winScale);
            int finalPhysH = (int)Math.Round(finalH * winScale);
            if (finalW != physW || finalPhysH != physH)
            {
                TaskbarAnchorHelper.ComputePanelPhysicalPos(anchor, finalW, finalPhysH, winScale, out px, out py);
                physW = finalW;
                physH = finalPhysH;
            }
            SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER);
            Activate();

            FluentAnim.FlyoutEnter(_pageHost, AnimationsAllowed);

            _liveTimer.Start();
            _noticeTimer.Start();
        }

        private void ApplyDipDimensions(double dipH)
        {
            if (WindowState != WindowState.Normal) WindowState = WindowState.Normal;
            if (Math.Abs(Width - 360.0) > 0.5 || Math.Abs(MinWidth - 360.0) > 0.5 || Math.Abs(MaxWidth - 360.0) > 0.5)
            {
                MinWidth = 360.0; MaxWidth = 360.0; Width = 360.0;
            }
            if (Math.Abs(Height - dipH) > 0.5 || Math.Abs(MinHeight - dipH) > 0.5 || Math.Abs(MaxHeight - dipH) > 0.5)
            {
                MinHeight = dipH; MaxHeight = dipH; Height = dipH;
            }
            if (_shellRoot != null && Math.Abs(_shellRoot.Height - dipH) > 0.5)
                _shellRoot.Height = dipH;
        }

        public void HideFlyout()
        {
            _lastHiddenUtc = DateTime.UtcNow;
            _liveTimer.Stop();
            _noticeTimer.Stop();
            _homePage.StopAnimations();
            Hide();
        }

        public void ForceClose()
        {
            _forceClosing = true;
            _host.StateUpdated -= OnHostStateUpdated;
            _liveTimer.Stop();
            _noticeTimer.Stop();
            _homePage.StopAnimations();
            Close();
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                if (_currentPage != PanelPage.Control) NavigateTo(PanelPage.Control);
                else HideFlyout();
                e.Handled = true;
            }
            else if (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt && _currentPage != PanelPage.Control)
            {
                NavigateTo(PanelPage.Control);
                e.Handled = true;
            }
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
            LastDeactivateUtc = DateTime.UtcNow;
            if (_isPinned) return;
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

        private void OnHostStateUpdated()
        {
            if (IsVisible) RenderFromHostSnapshot();
        }

        private void ApplyAdaptiveHeight(HubState s)
        {
            double desiredH = 520.0;
            if (_currentPage == PanelPage.Control && _homePage != null)
                desiredH = _homePage.PreferredPanelHeight;

            _lastTargetHeight = desiredH;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            double targetH = desiredH;
            if (IsVisible && hwnd != IntPtr.Zero)
            {
                MonitorAnchorInfo anchor = TaskbarAnchorHelper.GetAnchorForWindow(hwnd);
                double winScale = TaskbarAnchorHelper.GetWindowDpiScale(hwnd, anchor.DpiScale);
                targetH = TaskbarAnchorHelper.ClampPanelDipHeight(anchor, desiredH, winScale);

                bool heightChanged = Math.Abs(Height - targetH) > 0.5 || Math.Abs(MinHeight - targetH) > 0.5 || Math.Abs(MaxHeight - targetH) > 0.5;
                ApplyDipDimensions(targetH);
                if (heightChanged)
                {
                    int physW = (int)Math.Round(360.0 * winScale);
                    int physH = (int)Math.Round(targetH * winScale);
                    TaskbarAnchorHelper.RECT cur;
                    int px, py;
                    if (TaskbarAnchorHelper.TryGetWindowRect(hwnd, out cur))
                        TaskbarAnchorHelper.ComputeResizedPhysicalPos(anchor, cur, physW, physH, winScale, out px, out py);
                    else
                        TaskbarAnchorHelper.ComputePanelPhysicalPos(anchor, physW, physH, winScale, out px, out py);
                    SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER | SWP_NOACTIVATE);
                }
            }
            else
            {
                ApplyDipDimensions(targetH);
            }
        }

        public void RenderFromHostSnapshot()
        {
            HubState state = _host.BuildSnapshot();

            int glowTier = (int)state.PerfTier;
            if (glowTier != _lastGlowTier && _turboTopGlow != null)
            {
                _lastGlowTier = glowTier;
                Color baseC = (glowTier == 0) ? (Color)Resources["EcoColor"]
                            : (glowTier == 2) ? (Color)Resources["TurboColor"]
                                              : (Color)Resources["AccentColor"];
                byte topAlpha = (glowTier == 0) ? (byte)0x1D
                              : (glowTier == 2) ? (byte)0x32
                                                : (byte)0x16;
                LinearGradientBrush lg = _turboTopGlow.Background as LinearGradientBrush;
                if (lg != null && lg.GradientStops.Count >= 2 && !lg.IsFrozen)
                {
                    bool animGlow = IsVisible && AnimationsAllowed;
                    Color target0 = Color.FromArgb(topAlpha, baseC.R, baseC.G, baseC.B);
                    Color target1 = Color.FromArgb(0x00, baseC.R, baseC.G, baseC.B);
                    if (animGlow)
                    {
                        lg.GradientStops[0].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(target0, TimeSpan.FromMilliseconds(320)) { EasingFunction = FluentAnim.SoftOut });
                        lg.GradientStops[1].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(target1, TimeSpan.FromMilliseconds(320)) { EasingFunction = FluentAnim.SoftOut });
                    }
                    else
                    {
                        lg.GradientStops[0].Color = target0;
                        lg.GradientStops[1].Color = target1;
                    }
                }
            }
            switch (_currentPage)
            {
                case PanelPage.Control:  _homePage.Render(state); break;
                case PanelPage.Monitor:  _monitorPage.Render(state); break;
                case PanelPage.Settings: _settingsPage.Render(state); break;
            }

            UpdateHeaderAction(state);
            ApplyAdaptiveHeight(state);
            UpdateToast(state);
        }

        private void UpdateToast(HubState state)
        {
            string msg = null;
            bool isErr = false;
            if (!string.IsNullOrEmpty(state.NoticeText))
            {
                msg = state.NoticeText;
                isErr = state.NoticeIsError;
            }
            else if (!string.IsNullOrEmpty(state.EcErrorText))
            {
                msg = state.EcErrorText;
                isErr = true;
            }
            else if (!string.IsNullOrEmpty(state.StandbyAuditNote))
            {
                msg = state.StandbyAuditNote;
                isErr = false;
            }

            if (string.IsNullOrEmpty(msg))
            {
                if (!_toastVisible)
                {
                    _toastBar.Visibility = Visibility.Collapsed;
                    return;
                }
                _toastVisible = false;
                int myGen = ++_toastGen;
                if (IsVisible && AnimationsAllowed)
                {
                    DoubleAnimation fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = FluentAnim.CrispExit };
                    DoubleAnimation slideOut = new DoubleAnimation(10.0, TimeSpan.FromMilliseconds(140)) { EasingFunction = FluentAnim.CrispExit };
                    fadeOut.Completed += delegate
                    {
                        if (_toastGen == myGen && !_toastVisible)
                            _toastBar.Visibility = Visibility.Collapsed;
                    };
                    _toastBar.BeginAnimation(OpacityProperty, fadeOut);
                    _toastTx.BeginAnimation(TranslateTransform.YProperty, slideOut);
                }
                else
                {
                    _toastBar.BeginAnimation(OpacityProperty, null);
                    _toastTx.BeginAnimation(TranslateTransform.YProperty, null);
                    _toastBar.Visibility = Visibility.Collapsed;
                }
                return;
            }

            _toastGen++;
            _txtToast.Text = msg;
            _toastBar.Background  = (Brush)Resources[isErr ? "ToastErrBg" : "ToastInfoBg"];
            _toastBar.BorderBrush = (Brush)Resources[isErr ? "ToastErrRim" : "ToastInfoRim"];
            _icoToast.Text        = isErr ? "\uE783" : "\uE946";
            _icoToast.Foreground  = (Brush)Resources[isErr ? "DangerBrush" : "AccentBrush"];
            _toastBar.Visibility  = Visibility.Visible;

            if (!_toastVisible)
            {
                _toastVisible = true;
                if (IsVisible && AnimationsAllowed)
                {
                    _toastBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = FluentAnim.SoftOut });
                    _toastTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = FluentAnim.SpringSettle });
                }
                else
                {
                    _toastBar.BeginAnimation(OpacityProperty, null);
                    _toastTx.BeginAnimation(TranslateTransform.YProperty, null);
                    _toastBar.Opacity = 1;
                    _toastTx.Y = 0;
                }
            }
        }
    }
}
