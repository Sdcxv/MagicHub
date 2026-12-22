using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
        Home = 0,
        Tuning = 1,
        Monitor = 2,
        Battery = 3,
        DisplayAudio = 4,
        Settings = 5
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
    /// MagicHub v2 主壳窗口：固定 360×560 dip，所有页面同高零跳动，
    /// Win11 Fluent 2 Mica Alt 背景、8px 同心外圆角、浮动不透明通知层与页面路由。
    /// </summary>
    internal sealed class PanelWindow : Window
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
        private const int DWMSBT_TABBEDWINDOW = 4;

        private readonly TrayHost _host;
        private readonly DispatcherTimer _liveTimer;
        private readonly DispatcherTimer _noticeTimer;

        private bool _forceClosing;
        private bool _isDarkTheme = true;
        private PanelPage _currentPage = PanelPage.Home;
        private bool _toastVisible;

        public DateTime LastDeactivateUtc { get; private set; }
        public PanelPage CurrentPage { get { return _currentPage; } }
        public bool IsDarkTheme { get { return _isDarkTheme; } }

        private Grid _pageHost;
        private Border _turboTopGlow;
        private Border _toastBar;
        private TranslateTransform _toastTx;
        private TextBlock _icoToast;
        private TextBlock _txtToast;

        private HomePageController _homePage;
        private TuningPageController _tuningPage;
        private MonitorPageController _monitorPage;
        private BatteryPageController _batteryPage;
        private DisplayAudioPageController _displayAudioPage;
        private SettingsPageController _settingsPage;

        public static bool AnimationsAllowed
        {
            get
            {
                try { return SystemParameters.ClientAreaAnimation; }
                catch { return true; }
            }
        }

        public PanelWindow(TrayHost host)
        {
            _host = host;
            LastDeactivateUtc = DateTime.MinValue;

            Title = "MagicHub";
            Width = 360;
            Height = 560;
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
            ApplyThemeResources(SettingsStore.IsTaskbarDark());

            Grid shell = XamlLoader.LoadResource<Grid>("PanelWindow.xaml");
            Content = shell;

            _pageHost     = (Grid)shell.FindName("PageHost");
            _turboTopGlow = (Border)shell.FindName("TurboTopGlow");
            _toastBar     = (Border)shell.FindName("ToastBar");
            _toastTx      = (TranslateTransform)shell.FindName("ToastTx");
            _icoToast     = (TextBlock)shell.FindName("IcoToast");
            _txtToast     = (TextBlock)shell.FindName("TxtToast");
            Button btnToastClose = (Button)shell.FindName("BtnToastClose");
            btnToastClose.Click += delegate { _host.DismissNotice(); };

            _homePage         = new HomePageController(_host, this);
            _tuningPage       = new TuningPageController(_host, this);
            _monitorPage      = new MonitorPageController(_host, this);
            _batteryPage      = new BatteryPageController(_host, this);
            _displayAudioPage = new DisplayAudioPageController(_host, this);
            _settingsPage     = new SettingsPageController(_host, this);

            _pageHost.Children.Add(_homePage.Root);
            _pageHost.Children.Add(_tuningPage.Root);
            _pageHost.Children.Add(_monitorPage.Root);
            _pageHost.Children.Add(_batteryPage.Root);
            _pageHost.Children.Add(_displayAudioPage.Root);
            _pageHost.Children.Add(_settingsPage.Root);

            SetPageVisibility(PanelPage.Home);

            SourceInitialized += OnSourceInitialized;
            Deactivated += OnWindowDeactivated;
            KeyDown += OnWindowKeyDown;
            Closing += OnWindowClosing;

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

            // 语义色严格遵循 v2 规范
            Color ecoCol   = Color.FromRgb(0x2B, 0xB5, 0xA0); // 省电青
            Color turboCol = dark ? Color.FromRgb(0xF4, 0x3F, 0x5E) : Color.FromRgb(0xDC, 0x26, 0x26); // 高能红
            Color chgCol   = Color.FromRgb(0x2E, 0xB8, 0x72); // 充电绿
            Color warnCol  = Color.FromRgb(0xF5, 0xA5, 0x24); // 警告琥珀
            Color errCol   = turboCol;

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
            Resources["DangerBrush"]    = new SolidColorBrush(errCol);
            Resources["TextOnAccent"]   = new SolidColorBrush(dark ? Color.FromRgb(0x10, 0x13, 0x18) : Colors.White);
            Resources["TextOnSemantic"] = new SolidColorBrush(Colors.White);

            if (dark)
            {
                Resources["PanelBg"]       = new SolidColorBrush(Color.FromArgb(240, 28, 30, 34));
                Resources["PanelRim"]      = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
                Resources["CardBg"]        = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                Resources["CardHoverBg"]   = new SolidColorBrush(Color.FromArgb(38, 255, 255, 255));
                Resources["CardRim"]       = new SolidColorBrush(Color.FromArgb(26, 255, 255, 255));
                Resources["SubSurfaceBg"]  = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["SubtleRim"]     = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
                Resources["TrackBg"]       = new SolidColorBrush(Color.FromArgb(32, 0, 0, 0));
                Resources["HoverTint"]     = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
                Resources["HoverRim"]      = new SolidColorBrush(Color.FromArgb(62, 255, 255, 255));
                Resources["DividerBrush"]  = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
                Resources["TextPrimary"]   = new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF8));
                Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(0xA6, 0xAE, 0xBC));
                Resources["TextMuted"]     = new SolidColorBrush(Color.FromRgb(0x7D, 0x85, 0x94));
                Resources["SwitchOffBg"]   = new SolidColorBrush(Color.FromArgb(28, 255, 255, 255));
                Resources["SwitchOffRim"]  = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255));
                Resources["ThumbOuterBg"]  = new SolidColorBrush(Color.FromRgb(0x2F, 0x33, 0x3B));
                // 严格不透明浮动通知（alpha = 255，绝不透出底部文字）
                Resources["ToastInfoBg"]   = new SolidColorBrush(Color.FromRgb(0x23, 0x28, 0x33));
                Resources["ToastInfoRim"]  = new SolidColorBrush(Color.FromRgb(0x3D, 0x46, 0x59));
                Resources["ToastErrBg"]    = new SolidColorBrush(Color.FromRgb(0x33, 0x1B, 0x20));
                Resources["ToastErrRim"]   = new SolidColorBrush(Color.FromRgb(0x88, 0x2A, 0x3A));
                Resources["TurboCardRim"]  = new SolidColorBrush(Color.FromArgb(140, 0xF4, 0x3F, 0x5E));
                Resources["TileActiveBg"]  = new SolidColorBrush(Color.FromArgb(46, ar, ag, ab));
                Resources["TileActiveRim"] = new SolidColorBrush(Color.FromArgb(140, ar, ag, ab));
                Resources["TileDangerBg"]  = new SolidColorBrush(Color.FromArgb(48, 0xF4, 0x3F, 0x5E));
                Resources["TileDangerRim"] = new SolidColorBrush(Color.FromArgb(150, 0xF4, 0x3F, 0x5E));
            }
            else
            {
                Resources["PanelBg"]       = new SolidColorBrush(Color.FromArgb(246, 246, 247, 250));
                Resources["PanelRim"]      = new SolidColorBrush(Color.FromArgb(34, 0, 0, 0));
                Resources["CardBg"]        = new SolidColorBrush(Color.FromArgb(235, 255, 255, 255));
                Resources["CardHoverBg"]   = new SolidColorBrush(Color.FromArgb(255, 250, 251, 253));
                Resources["CardRim"]       = new SolidColorBrush(Color.FromArgb(24, 0, 0, 0));
                Resources["SubSurfaceBg"]  = new SolidColorBrush(Color.FromArgb(14, 0, 0, 0));
                Resources["SubtleRim"]     = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
                Resources["TrackBg"]       = new SolidColorBrush(Color.FromArgb(16, 0, 0, 0));
                Resources["HoverTint"]     = new SolidColorBrush(Color.FromArgb(14, 0, 0, 0));
                Resources["HoverRim"]      = new SolidColorBrush(Color.FromArgb(48, 0, 0, 0));
                Resources["DividerBrush"]  = new SolidColorBrush(Color.FromArgb(18, 0, 0, 0));
                Resources["TextPrimary"]   = new SolidColorBrush(Color.FromRgb(0x18, 0x1A, 0x1F));
                Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(0x52, 0x5A, 0x67));
                Resources["TextMuted"]     = new SolidColorBrush(Color.FromRgb(0x74, 0x7D, 0x8B));
                Resources["SwitchOffBg"]   = new SolidColorBrush(Color.FromArgb(24, 0, 0, 0));
                Resources["SwitchOffRim"]  = new SolidColorBrush(Color.FromArgb(72, 0, 0, 0));
                Resources["ThumbOuterBg"]  = new SolidColorBrush(Colors.White);
                Resources["ToastInfoBg"]   = new SolidColorBrush(Colors.White);
                Resources["ToastInfoRim"]  = new SolidColorBrush(Color.FromRgb(0xCF, 0xD5, 0xDF));
                Resources["ToastErrBg"]    = new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
                Resources["ToastErrRim"]   = new SolidColorBrush(Color.FromRgb(0xE8, 0x9A, 0xA0));
                Resources["TurboCardRim"]  = new SolidColorBrush(Color.FromArgb(150, 0xDC, 0x26, 0x26));
                Resources["TileActiveBg"]  = new SolidColorBrush(Color.FromArgb(32, ar, ag, ab));
                Resources["TileActiveRim"] = new SolidColorBrush(Color.FromArgb(130, ar, ag, ab));
                Resources["TileDangerBg"]  = new SolidColorBrush(Color.FromArgb(30, 0xDC, 0x26, 0x26));
                Resources["TileDangerRim"] = new SolidColorBrush(Color.FromArgb(140, 0xDC, 0x26, 0x26));
            }
        }

        private FrameworkElement GetPageElement(PanelPage page)
        {
            switch (page)
            {
                case PanelPage.Tuning:       return _tuningPage.Root;
                case PanelPage.Monitor:      return _monitorPage.Root;
                case PanelPage.Battery:      return _batteryPage.Root;
                case PanelPage.DisplayAudio: return _displayAudioPage.Root;
                case PanelPage.Settings:     return _settingsPage.Root;
                default:                     return _homePage.Root;
            }
        }

        private void SetPageVisibility(PanelPage page)
        {
            _homePage.Root.Visibility         = (page == PanelPage.Home)         ? Visibility.Visible : Visibility.Collapsed;
            _tuningPage.Root.Visibility       = (page == PanelPage.Tuning)       ? Visibility.Visible : Visibility.Collapsed;
            _monitorPage.Root.Visibility      = (page == PanelPage.Monitor)      ? Visibility.Visible : Visibility.Collapsed;
            _batteryPage.Root.Visibility      = (page == PanelPage.Battery)      ? Visibility.Visible : Visibility.Collapsed;
            _displayAudioPage.Root.Visibility = (page == PanelPage.DisplayAudio) ? Visibility.Visible : Visibility.Collapsed;
            _settingsPage.Root.Visibility     = (page == PanelPage.Settings)     ? Visibility.Visible : Visibility.Collapsed;
        }

        public void NavigateTo(PanelPage target)
        {
            bool deeper = (target != PanelPage.Home && _currentPage == PanelPage.Home);
            _currentPage = target;
            SetPageVisibility(target);

            FrameworkElement el = GetPageElement(target);
            if (IsVisible && AnimationsAllowed)
            {
                TranslateTransform tt = new TranslateTransform(deeper ? 10 : -10, 0);
                el.RenderTransform = tt;
                el.Opacity = 0;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(deeper ? 10 : -10, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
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
            _currentPage = PanelPage.Home;
            SetPageVisibility(PanelPage.Home);
            RenderFromHostSnapshot();

            System.Drawing.Point mouse = Forms.Control.MousePosition;
            Forms.Screen screen = Forms.Screen.FromPoint(mouse);
            double dpiScale = GetScreenDpiScale(mouse);

            double waLeft   = screen.WorkingArea.Left / dpiScale;
            double waTop    = screen.WorkingArea.Top / dpiScale;
            double waRight  = screen.WorkingArea.Right / dpiScale;
            double waBottom = screen.WorkingArea.Bottom / dpiScale;
            double margin   = 12.0;

            if (screen.WorkingArea.Top > screen.Bounds.Top)
            {
                Left = waRight - margin - Width;
                Top  = waTop + margin;
            }
            else if (screen.WorkingArea.Left > screen.Bounds.Left)
            {
                Left = waLeft + margin;
                Top  = Math.Max(waTop + margin, waBottom - margin - Height);
            }
            else
            {
                Left = Math.Max(waLeft + margin, waRight - margin - Width);
                Top  = Math.Max(waTop + margin, waBottom - margin - Height);
            }

            Show();
            Activate();

            if (AnimationsAllowed)
            {
                _pageHost.Opacity = 0;
                TranslateTransform tt = new TranslateTransform(0, 8);
                _pageHost.RenderTransform = tt;
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
                _pageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = ease });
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
                if (_currentPage != PanelPage.Home) NavigateTo(PanelPage.Home);
                else HideFlyout();
                e.Handled = true;
            }
            else if (e.Key == Key.Left && (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt && _currentPage != PanelPage.Home)
            {
                NavigateTo(PanelPage.Home);
                e.Handled = true;
            }
        }

        private void OnWindowDeactivated(object sender, EventArgs e)
        {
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

        private void OnHostStateUpdated()
        {
            if (IsVisible) RenderFromHostSnapshot();
        }

        public void RenderFromHostSnapshot()
        {
            HubState state = _host.BuildSnapshot();

            // 高能顶部微光晕
            bool isTurbo = (state.PerfTier == PerfTier.FullBoost);
            _turboTopGlow.Opacity = isTurbo ? 1.0 : 0.0;

            switch (_currentPage)
            {
                case PanelPage.Home:         _homePage.Render(state); break;
                case PanelPage.Tuning:       _tuningPage.Render(state); break;
                case PanelPage.Monitor:      _monitorPage.Render(state); break;
                case PanelPage.Battery:      _batteryPage.Render(state); break;
                case PanelPage.DisplayAudio: _displayAudioPage.Render(state); break;
                case PanelPage.Settings:     _settingsPage.Render(state); break;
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
