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
        Battery = 1,
        Monitor = 2,
        Tuning = 3,
        Settings = 4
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
    /// MagicHub v3 主壳窗口：固定 360×548 dip，公共顶栏 + 5 视图宿主 + 底部 48px 常驻导航坞。
    /// </summary>
    internal sealed class PanelWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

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
        private bool _isPinned;
        private DateTime _lastHiddenUtc = DateTime.MinValue;

        public DateTime LastDeactivateUtc { get; private set; }
        public PanelPage CurrentPage { get { return _currentPage; } }
        public bool IsDarkTheme { get { return _isDarkTheme; } }
        public bool IsPinned { get { return _isPinned; } }

        private Grid _pageHost;
        private Border _turboTopGlow;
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
        private BatteryPageController _batteryPage;
        private MonitorPageController _monitorPage;
        private TuningPageController _tuningPage;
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
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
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
            Height = 548;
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
                (TextBlock)shell.FindName("IcoDockBattery"),
                (TextBlock)shell.FindName("IcoDockMonitor"),
                (TextBlock)shell.FindName("IcoDockTuning"),
                (TextBlock)shell.FindName("IcoDockSettings")
            };
            _dockLabels = new[]
            {
                (TextBlock)shell.FindName("LblDockControl"),
                (TextBlock)shell.FindName("LblDockBattery"),
                (TextBlock)shell.FindName("LblDockMonitor"),
                (TextBlock)shell.FindName("LblDockTuning"),
                null
            };
            _dockIndicators = new[]
            {
                (Border)shell.FindName("IndDockControl"),
                (Border)shell.FindName("IndDockBattery"),
                (Border)shell.FindName("IndDockMonitor"),
                (Border)shell.FindName("IndDockTuning"),
                (Border)shell.FindName("IndDockSettings")
            };

            ((Button)shell.FindName("BtnDockControl")).Click  += delegate { NavigateTo(PanelPage.Control); };
            ((Button)shell.FindName("BtnDockBattery")).Click  += delegate { NavigateTo(PanelPage.Battery); };
            ((Button)shell.FindName("BtnDockMonitor")).Click  += delegate { NavigateTo(PanelPage.Monitor); };
            ((Button)shell.FindName("BtnDockTuning")).Click   += delegate { NavigateTo(PanelPage.Tuning); };
            ((Button)shell.FindName("BtnDockSettings")).Click += delegate { NavigateTo(PanelPage.Settings); };

            ((Button)shell.FindName("BtnToastClose")).Click += delegate { _host.DismissNotice(); };
            _btnPin.Click += delegate { TogglePin(); };
            _btnHeaderAction.Click += OnHeaderActionClick;

            ApplyThemeResources(SettingsStore.IsTaskbarDark());

            _homePage     = new HomePageController(_host, this);
            _batteryPage  = new BatteryPageController(_host, this);
            _monitorPage  = new MonitorPageController(_host, this);
            _tuningPage   = new TuningPageController(_host, this);
            _settingsPage = new SettingsPageController(_host, this);

            _pageHost.Children.Add(_homePage.Root);
            _pageHost.Children.Add(_batteryPage.Root);
            _pageHost.Children.Add(_monitorPage.Root);
            _pageHost.Children.Add(_tuningPage.Root);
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
            else if (_currentPage == PanelPage.Tuning)
            {
                _tuningPage.ResetToDefault();
            }
            else if (_currentPage == PanelPage.Battery)
            {
                _host.RefreshAllAsync(true);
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

            // 严格遵循 v3 色值规范
            Color ecoCol   = dark ? Color.FromRgb(0x22, 0xB5, 0x9B) : Color.FromRgb(0x0D, 0x94, 0x88);
            Color turboCol = dark ? Color.FromRgb(0xE5, 0x3E, 0x5B) : Color.FromRgb(0xDC, 0x26, 0x26);
            Color chgCol   = dark ? Color.FromRgb(0x34, 0xC7, 0x7B) : Color.FromRgb(0x16, 0xA3, 0x4A);
            Color warnCol  = dark ? Color.FromRgb(0xE6, 0x9B, 0x24) : Color.FromRgb(0xD9, 0x77, 0x06);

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
                // 高能模式面板顶部 14% 极轻红晕
                LinearGradientBrush glow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x24, turboCol.R, turboCol.G, turboCol.B), 0.0));
                glow.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, turboCol.R, turboCol.G, turboCol.B), 1.0));
                _turboTopGlow.Background = glow;
            }
            if (_homePage != null) _homePage.RefreshThemeBrushes();
            UpdateDockVisual();
            UpdatePinVisual();
        }

        private FrameworkElement GetPageElement(PanelPage page)
        {
            switch (page)
            {
                case PanelPage.Battery:  return _batteryPage.Root;
                case PanelPage.Monitor:  return _monitorPage.Root;
                case PanelPage.Tuning:   return _tuningPage.Root;
                case PanelPage.Settings: return _settingsPage.Root;
                default:                 return _homePage.Root;
            }
        }

        private void SetPageVisibility(PanelPage page)
        {
            _homePage.Root.Visibility     = (page == PanelPage.Control)  ? Visibility.Visible : Visibility.Collapsed;
            _batteryPage.Root.Visibility  = (page == PanelPage.Battery)  ? Visibility.Visible : Visibility.Collapsed;
            _monitorPage.Root.Visibility  = (page == PanelPage.Monitor)  ? Visibility.Visible : Visibility.Collapsed;
            _tuningPage.Root.Visibility   = (page == PanelPage.Tuning)   ? Visibility.Visible : Visibility.Collapsed;
            _settingsPage.Root.Visibility = (page == PanelPage.Settings) ? Visibility.Visible : Visibility.Collapsed;

            UpdateHeaderForPage(page);
            UpdateDockVisual();
        }

        private void UpdateHeaderForPage(PanelPage page)
        {
            switch (page)
            {
                case PanelPage.Battery:  _txtHeaderTitle.Text = "电池"; break;
                case PanelPage.Monitor:  _txtHeaderTitle.Text = "监控"; break;
                case PanelPage.Tuning:   _txtHeaderTitle.Text = "功耗调优"; break;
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
            else if (_currentPage == PanelPage.Tuning)
            {
                _icoHeaderAction.Visibility = Visibility.Collapsed;
                _txtHeaderAction.Text       = "恢复默认";
                _btnHeaderAction.Foreground = (Brush)Resources["TextSecondary"];
                _btnHeaderAction.IsEnabled  = !state.LowBatteryLocked;
                _btnHeaderAction.Visibility = Visibility.Visible;
            }
            else if (_currentPage == PanelPage.Battery && !state.ChargePending && state.ChargeSyncMismatch)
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
            for (int i = 0; i < 5; i++)
            {
                bool active = (i == cur);
                _dockIcons[i].Foreground = active ? pri : muted;
                if (_dockLabels[i] != null)
                {
                    _dockLabels[i].Foreground = active ? pri : muted;
                    _dockLabels[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                }
                _dockIndicators[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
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
            if (IsVisible && AnimationsAllowed && prevIdx != nextIdx)
            {
                double dx = (nextIdx > prevIdx) ? 8 : -8;
                TranslateTransform tt = new TranslateTransform(dx, 0);
                el.RenderTransform = tt;
                el.Opacity = 0;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dx, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
            }
            else
            {
                el.RenderTransform = null;
                el.Opacity = 1;
            }

            if (target == PanelPage.Settings) _settingsPage.OnNavigatedTo();
            else if (target == PanelPage.Tuning) _tuningPage.OnNavigatedTo();
            RenderFromHostSnapshot();
        }

        public void SelectMonitorTab(int idx)
        {
            _monitorPage.SelectTab(idx);
        }

        public void OpenAtActiveTrayScreen()
        {
            if (_lastHiddenUtc == DateTime.MinValue || (DateTime.UtcNow - _lastHiddenUtc).TotalSeconds > 15.0)
            {
                _currentPage = PanelPage.Control;
            }
            SetPageVisibility(_currentPage);
            if (_currentPage == PanelPage.Settings) _settingsPage.OnNavigatedTo();
            else if (_currentPage == PanelPage.Tuning) _tuningPage.OnNavigatedTo();
            RenderFromHostSnapshot();

            System.Drawing.Point mouse = Forms.Control.MousePosition;
            Forms.Screen screen = Forms.Screen.FromPoint(mouse);
            double dpiScale = GetScreenDpiScale(mouse);

            int physW = (int)Math.Round(Width * dpiScale);
            int physH = (int)Math.Round(Height * dpiScale);
            int margin = (int)Math.Round(12.0 * dpiScale);
            System.Drawing.Rectangle wa = screen.WorkingArea;

            int px, py;
            if (wa.Top > screen.Bounds.Top)
            {
                px = wa.Right - margin - physW;
                py = wa.Top + margin;
            }
            else if (wa.Left > screen.Bounds.Left)
            {
                px = wa.Left + margin;
                py = Math.Max(wa.Top + margin, wa.Bottom - margin - physH);
            }
            else
            {
                px = Math.Max(wa.Left + margin, wa.Right - margin - physW);
                py = Math.Max(wa.Top + margin, wa.Bottom - margin - physH);
            }

            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER | SWP_NOACTIVATE);
            Show();
            SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER);
            Activate();

            if (AnimationsAllowed)
            {
                _pageHost.Opacity = 0;
                TranslateTransform tt = new TranslateTransform(0, 8);
                _pageHost.RenderTransform = tt;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                _pageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease });
            }
            else
            {
                _pageHost.RenderTransform = null;
                _pageHost.Opacity = 1;
            }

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

        public void RenderFromHostSnapshot()
        {
            HubState state = _host.BuildSnapshot();

            bool isTurbo = (state.PerfTier == PerfTier.FullBoost);
            _turboTopGlow.Opacity = isTurbo ? 1.0 : 0.0;
            UpdateHeaderAction(state);

            switch (_currentPage)
            {
                case PanelPage.Control:  _homePage.Render(state); break;
                case PanelPage.Battery:  _batteryPage.Render(state); break;
                case PanelPage.Monitor:  _monitorPage.Render(state); break;
                case PanelPage.Tuning:   _tuningPage.Render(state); break;
                case PanelPage.Settings: _settingsPage.Render(state); break;
            }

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
                _toastBar.Visibility = Visibility.Collapsed;
                _toastVisible = false;
                return;
            }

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
                    CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    _toastBar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
                    _toastTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                }
                else
                {
                    _toastBar.Opacity = 1;
                    _toastTx.Y = 0;
                }
            }
        }
    }
}
