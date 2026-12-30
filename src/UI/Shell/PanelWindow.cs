using System;
using System.Collections.Generic;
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
    /// MagicHub Quiet Fluent 主壳窗口：
    /// - 宽度固定 360 dip，同机型全页等高（B760M / MagicBook 520 dip，M600 480 dip），切页 Dock 永不跳动
    /// - 去页面大标题：控制页顶栏 32 dip（设备名+钉住）；监控/设置页顶栏 38 dip（文字型二级 Tab+钉住）
    /// - 支持 Ctrl+1/2/3 切主导航、Esc 返回/关闭、Win11 Mica Alt + 实时深浅色切换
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
        private RowDefinition _rowHeader;
        private Border _headerBorder;
        private TextBlock _txtDeviceHeader;
        private StackPanel _headerTabsHost;
        private Button _btnHeaderBack;
        private TextBlock _txtHeaderBack;
        private Action _headerBackAction;
        private readonly List<Button> _headerTabButtons = new List<Button>();
        private Grid _pageHost;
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
                tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(180)) { EasingFunction = FluentAnim.SoftOut });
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

            _rowHeader       = (RowDefinition)shell.FindName("RowHeader");
            _headerBorder    = (Border)shell.FindName("HeaderBorder");
            _txtDeviceHeader = (TextBlock)shell.FindName("TxtDeviceHeader");
            _headerTabsHost  = (StackPanel)shell.FindName("HeaderTabsHost");
            _btnHeaderBack   = (Button)shell.FindName("BtnHeaderBack");
            _txtHeaderBack   = (TextBlock)shell.FindName("TxtHeaderBack");
            _pageHost        = (Grid)shell.FindName("PageHost");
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
            _btnHeaderBack.Click += delegate { if (_headerBackAction != null) _headerBackAction(); };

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

        public void SetHeaderTabs(string[] labels, int activeIdx, Action<int> onSelect)
        {
            if (_headerTabsHost == null) return;
            _headerTabsHost.Children.Clear();
            _headerTabButtons.Clear();
            if (labels == null || labels.Length == 0) return;

            Style tabStyle = (Style)Resources["HeaderTabBtn"];
            for (int i = 0; i < labels.Length; i++)
            {
                int idx = i;
                Button btn = new Button
                {
                    Content = labels[i],
                    Style = tabStyle,
                    Tag = (i == activeIdx) ? "Active" : null
                };
                btn.Click += delegate { if (onSelect != null) onSelect(idx); };
                _headerTabButtons.Add(btn);
                _headerTabsHost.Children.Add(btn);
            }
        }

        public void SetHeaderBackMode(string title, Action onBack)
        {
            _headerBackAction = onBack;
            _txtHeaderBack.Text = title ?? "";
            _headerTabsHost.Visibility = Visibility.Collapsed;
            _btnHeaderBack.Visibility = Visibility.Visible;
        }

        public void ClearHeaderBackMode()
        {
            _headerBackAction = null;
            _btnHeaderBack.Visibility = Visibility.Collapsed;
            if (_currentPage != PanelPage.Control)
                _headerTabsHost.Visibility = Visibility.Visible;
        }

        public void UpdateHeaderTabActive(int activeIdx)
        {
            for (int i = 0; i < _headerTabButtons.Count; i++)
                _headerTabButtons[i].Tag = (i == activeIdx) ? "Active" : null;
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

            ApplyDipDimensions(clampedH);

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

            // Quiet Fluent 严格 4 类语义色
            Color greenCol = dark ? Color.FromRgb(0x6C, 0xCB, 0x5F) : Color.FromRgb(0x10, 0x7C, 0x10);
            Color warnCol  = dark ? Color.FromRgb(0xFC, 0xBF, 0x49) : Color.FromRgb(0x9D, 0x5D, 0x00);
            Color hotCol   = dark ? Color.FromRgb(0xFF, 0x6F, 0x61) : Color.FromRgb(0xC4, 0x2B, 0x1C);

            Resources["AccentColor"]    = accent;
            Resources["AccentBrush"]    = new SolidColorBrush(accent);
            Resources["AccentSoftBg"]   = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x22 : (byte)0x1E, ar, ag, ab));
            Resources["AccentSoftRim"]  = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x48 : (byte)0x40, ar, ag, ab));
            Resources["EcoColor"]       = greenCol;
            Resources["EcoBrush"]       = new SolidColorBrush(greenCol);
            Resources["TurboColor"]     = hotCol;
            Resources["TurboBrush"]     = new SolidColorBrush(hotCol);
            Resources["ChargeColor"]    = greenCol;
            Resources["ChargeBrush"]    = new SolidColorBrush(greenCol);
            Resources["OkBrush"]        = new SolidColorBrush(greenCol);
            Resources["WarnColor"]      = warnCol;
            Resources["WarnBrush"]      = new SolidColorBrush(warnCol);
            Resources["WarnSoftBg"]     = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x28 : (byte)0x20, warnCol.R, warnCol.G, warnCol.B));
            Resources["GpuColor"]       = greenCol;
            Resources["GpuBrush"]       = new SolidColorBrush(greenCol);
            Resources["GpuTempColor"]   = warnCol;
            Resources["GpuTempBrush"]   = new SolidColorBrush(warnCol);
            Resources["HotspotColor"]   = hotCol;
            Resources["HotspotBrush"]   = new SolidColorBrush(hotCol);
            Resources["PumpBarBrush"]   = new SolidColorBrush(greenCol);
            Resources["DangerBrush"]    = new SolidColorBrush(hotCol);
            Resources["DangerSoftBg"]   = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x28 : (byte)0x20, hotCol.R, hotCol.G, hotCol.B));
            Resources["TextOnAccent"]   = new SolidColorBrush(lightAccent ? Color.FromRgb(0x10, 0x13, 0x18) : Colors.White);
            Resources["TextOnSemantic"] = new SolidColorBrush(Colors.White);

            if (dark)
            {
                Resources["PanelBg"]       = new SolidColorBrush(Color.FromArgb(0xF5, 0x20, 0x23, 0x27));
                Resources["DockBg"]        = new SolidColorBrush(Color.FromArgb(0xF5, 0x1B, 0x1E, 0x22));
                Resources["PanelRim"]      = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
                Resources["CardBg"]        = new SolidColorBrush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
                Resources["CardHoverBg"]   = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
                Resources["CardRim"]       = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Resources["TrackBg"]       = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Resources["SegPillBg"]     = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
                Resources["SegPillRim"]    = Brushes.Transparent;
                Resources["DividerBrush"]  = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Resources["HoverTint"]     = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
                Resources["HoverRim"]      = new SolidColorBrush(Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
                Resources["PinActiveBg"]   = new SolidColorBrush(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF));
                Resources["TextPrimary"]   = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
                Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(0xA9, 0xB0, 0xB8));
                Resources["TextMuted"]     = new SolidColorBrush(Color.FromRgb(0x7A, 0x82, 0x8C));
                Resources["CoolBarBrush"]  = new SolidColorBrush(Color.FromRgb(0x6B, 0x74, 0x82));
                Resources["TileWarnBg"]    = new SolidColorBrush(Color.FromArgb(0x2E, ar, ag, ab));
                Resources["SwitchOffBg"]   = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
                Resources["SwitchOffRim"]  = new SolidColorBrush(Color.FromArgb(0x3D, 0xFF, 0xFF, 0xFF));
                Resources["ThumbOuterBg"]  = new SolidColorBrush(Color.FromRgb(0x2C, 0x30, 0x36));
                Resources["ToastInfoBg"]   = new SolidColorBrush(Color.FromRgb(0x26, 0x2A, 0x30));
                Resources["ToastInfoRim"]  = new SolidColorBrush(Color.FromRgb(0x3B, 0x41, 0x4C));
                Resources["ToastErrBg"]    = new SolidColorBrush(Color.FromRgb(0x32, 0x1E, 0x20));
                Resources["ToastErrRim"]   = new SolidColorBrush(Color.FromRgb(0x7A, 0x33, 0x38));
            }
            else
            {
                Resources["PanelBg"]       = new SolidColorBrush(Color.FromArgb(0xF6, 0xF3, 0xF3, 0xF3));
                Resources["DockBg"]        = new SolidColorBrush(Color.FromArgb(0xF6, 0xEC, 0xEE, 0xF0));
                Resources["PanelRim"]      = new SolidColorBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
                Resources["CardBg"]        = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
                Resources["CardHoverBg"]   = new SolidColorBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                Resources["CardRim"]       = new SolidColorBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
                Resources["TrackBg"]       = new SolidColorBrush(Color.FromArgb(0x12, 0x00, 0x00, 0x00));
                Resources["SegPillBg"]     = new SolidColorBrush(Colors.White);
                Resources["SegPillRim"]    = new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x00, 0x00));
                Resources["DividerBrush"]  = new SolidColorBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
                Resources["HoverTint"]     = new SolidColorBrush(Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
                Resources["HoverRim"]      = new SolidColorBrush(Color.FromArgb(0x28, 0x00, 0x00, 0x00));
                Resources["PinActiveBg"]   = new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
                Resources["TextPrimary"]   = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1B));
                Resources["TextSecondary"] = new SolidColorBrush(Color.FromRgb(0x5B, 0x63, 0x6D));
                Resources["TextMuted"]     = new SolidColorBrush(Color.FromRgb(0x7A, 0x82, 0x8C));
                Resources["CoolBarBrush"]  = new SolidColorBrush(Color.FromRgb(0x94, 0xA0, 0xAE));
                Resources["TileWarnBg"]    = new SolidColorBrush(Color.FromArgb(0x26, ar, ag, ab));
                Resources["SwitchOffBg"]   = new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00));
                Resources["SwitchOffRim"]  = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00));
                Resources["ThumbOuterBg"]  = new SolidColorBrush(Colors.White);
                Resources["ToastInfoBg"]   = new SolidColorBrush(Colors.White);
                Resources["ToastInfoRim"]  = new SolidColorBrush(Color.FromRgb(0xD2, 0xD6, 0xDC));
                Resources["ToastErrBg"]    = new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
                Resources["ToastErrRim"]   = new SolidColorBrush(Color.FromRgb(0xE8, 0xA0, 0xA8));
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

            bool isControl = (page == PanelPage.Control);
            _rowHeader.Height = new GridLength(isControl ? 32 : 38);
            _headerBorder.BorderThickness = isControl ? new Thickness(0) : new Thickness(0, 0, 0, 1);
            _txtDeviceHeader.Visibility = isControl ? Visibility.Visible : Visibility.Collapsed;
            _headerTabsHost.Visibility  = isControl ? Visibility.Collapsed : Visibility.Visible;
            _btnHeaderBack.Visibility   = Visibility.Collapsed;
            _headerBackAction = null;

            if (page == PanelPage.Monitor && _monitorPage != null)
                _monitorPage.SyncHeaderTabs();
            else if (page == PanelPage.Settings && _settingsPage != null)
                _settingsPage.SyncHeaderTabs();

            UpdateDockVisual();
        }

        private void UpdateDeviceHeader(HubState state)
        {
            if (_txtDeviceHeader == null || state == null) return;
            DeviceCapabilities caps = state.Capabilities;
            bool hasBat = caps.HasFlag(DeviceCapabilities.HasBattery);
            bool hasDgpu = caps.HasFlag(DeviceCapabilities.HasDiscreteGpu);

            string devName;
            if (hasDgpu)
            {
                string gpuShort = (state.PrimaryGpu != null && !string.IsNullOrEmpty(state.PrimaryGpu.Name))
                    ? state.PrimaryGpu.Name.Replace("NVIDIA GeForce ", "").Trim()
                    : "独显";
                devName = "B760M · " + gpuShort;
            }
            else if (hasBat)
            {
                string pwrTxt = state.Power.OnAc ? "交流供电" : "电池供电";
                devName = "MagicBook 16 · " + pwrTxt;
            }
            else
            {
                devName = "魔方 M600 · 交流供电";
            }
            _txtDeviceHeader.Text = devName;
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
                    _dockIndicators[i].Opacity = 0;
                    FluentAnim.AnimateOpacity(_dockIndicators[i], 1.0, 160, true);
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
            double dx = (nextIdx > prevIdx) ? 12 : -12;
            FluentAnim.SlideFadeIn(el, animatePage ? dx : 0, 0, 180, animatePage);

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
                if (_homePage != null) _homePage.ResetHeroFocus();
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

            FluentAnim.SlideFadeIn(_pageHost, 0, 8, 170, AnimationsAllowed);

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
            if (_settingsPage != null) _settingsPage.StopTimers();
            Close();
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.D1 || e.Key == Key.NumPad1) { NavigateTo(PanelPage.Control); e.Handled = true; return; }
                if (e.Key == Key.D2 || e.Key == Key.NumPad2) { NavigateTo(PanelPage.Monitor); e.Handled = true; return; }
                if (e.Key == Key.D3 || e.Key == Key.NumPad3) { NavigateTo(PanelPage.Settings); e.Handled = true; return; }
            }
            if (e.Key == Key.Escape)
            {
                if (_currentPage == PanelPage.Monitor && _monitorPage != null && _monitorPage.TryExitSubView())
                {
                    e.Handled = true;
                    return;
                }
                HideFlyout();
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

        /// <summary>同机型全页等高：B760M / MagicBook 520 dip，M600 480 dip；切页 Dock 位置零跳动。</summary>
        private void ApplyConstantDeviceHeight(HubState s)
        {
            bool isM600 = (s != null && !s.Capabilities.HasFlag(DeviceCapabilities.HasBattery) && !s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu));
            double desiredH = isM600 ? 480.0 : 520.0;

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
            UpdateDeviceHeader(state);

            switch (_currentPage)
            {
                case PanelPage.Control:  _homePage.Render(state); break;
                case PanelPage.Monitor:  _monitorPage.Render(state); break;
                case PanelPage.Settings: _settingsPage.Render(state); break;
            }

            ApplyConstantDeviceHeight(state);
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
                    DoubleAnimation fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = FluentAnim.CrispExit };
                    DoubleAnimation slideOut = new DoubleAnimation(8.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = FluentAnim.CrispExit };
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
                    _toastTx.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8.0, 0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = FluentAnim.SoftOut });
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
