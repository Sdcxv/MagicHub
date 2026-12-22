using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using Forms = System.Windows.Forms;

namespace HwCharge
{
    internal sealed class FluentMenuItem
    {
        public string IconGlyph;
        public string Text;
        public bool IsChecked;
        public bool IsRadio;
        public bool IsSeparator;
        public bool IsDanger;
        public bool IsEnabled = true;
        public Action OnClick;

        public static FluentMenuItem Separator() { return new FluentMenuItem { IsSeparator = true }; }
    }

    /// <summary>
    /// 紧凑 Windows 11 原生 Fluent 2 Acrylic 右键菜单：
    /// - 172×26 dip 原生比例（告别臃肿大菜单），外圆角 8px / 内边距 4px / 行圆角 4px 严格同心
    /// - 单选组使用原生圆点标记，开关项使用勾选标记
    /// - 完全由 WPF SizeToContent 自动算高 + SWP_NOSIZE 定位，彻底杜绝跨 DPI 高度截断
    /// </summary>
    internal sealed class FluentContextMenuWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3;

        private const double MenuWidth = 172.0;
        private const double RowHeight = 26.0;
        private const double SepTotalHeight = 7.0;
        private const double OuterPad = 4.0;

        private readonly StackPanel _panel;
        private readonly Border _outerBorder;
        private readonly List<Border> _rowHoverLayers = new List<Border>();
        private readonly List<FluentMenuItem> _rowItems = new List<FluentMenuItem>();
        private readonly double _estimatedDipHeight;
        private int _selectedIndex = -1;
        private int _pressedIndex = -1;

        public FluentContextMenuWindow(IList<FluentMenuItem> items) : this(items, SettingsStore.IsTaskbarDark())
        {
        }

        internal FluentContextMenuWindow(IList<FluentMenuItem> items, bool dark)
        {
            Width = MenuWidth;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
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

            byte ar, ag, ab;
            SettingsStore.GetFluentAccentRgb(dark, out ar, out ag, out ab);
            SolidColorBrush accentBrush  = new SolidColorBrush(Color.FromRgb(ar, ag, ab));
            SolidColorBrush bgTint       = new SolidColorBrush(dark ? Color.FromArgb(0xE6, 0x20, 0x21, 0x25) : Color.FromArgb(0xEC, 0xF9, 0xF9, 0xFB));
            SolidColorBrush borderBrush  = new SolidColorBrush(dark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x00, 0x00));
            SolidColorBrush fgBrush      = new SolidColorBrush(dark ? Color.FromRgb(0xF3, 0xF4, 0xF6) : Color.FromRgb(0x18, 0x1A, 0x20));
            SolidColorBrush iconIdle     = new SolidColorBrush(dark ? Color.FromArgb(0xC8, 0xE5, 0xE7, 0xEB) : Color.FromArgb(0xC8, 0x28, 0x2C, 0x34));
            SolidColorBrush hoverBrush   = new SolidColorBrush(dark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
            SolidColorBrush sepBrush     = new SolidColorBrush(dark ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            SolidColorBrush dangerBrush  = new SolidColorBrush(dark ? Color.FromRgb(0xF2, 0x6B, 0x6B) : Color.FromRgb(0xC4, 0x2B, 0x1C));

            _panel = new StackPanel { Margin = new Thickness(OuterPad) };
            FontFamily iconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

            double calcH = OuterPad * 2 + 2; // padding + 1px border top/bottom

            foreach (FluentMenuItem item in items)
            {
                if (item.IsSeparator)
                {
                    _panel.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(8, 3, 8, 3),
                        Background = sepBrush
                    });
                    calcH += SepTotalHeight;
                    continue;
                }

                FluentMenuItem captured = item;
                calcH += RowHeight;

                Grid rowRoot = new Grid
                {
                    Height = RowHeight,
                    Background = Brushes.Transparent,
                    Cursor = captured.IsEnabled ? Cursors.Hand : Cursors.Arrow,
                    Opacity = captured.IsEnabled ? 1.0 : 0.40,
                    RenderTransformOrigin = new Point(0.5, 0.5)
                };
                ScaleTransform rowSc = new ScaleTransform(1.0, 1.0);
                rowRoot.RenderTransform = rowSc;

                Border hoverLayer = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = hoverBrush,
                    Opacity = 0.0,
                    IsHitTestVisible = false
                };
                rowRoot.Children.Add(hoverLayer);

                Grid g = new Grid { Margin = new Thickness(9, 0, 9, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock icon = new TextBlock
                {
                    FontFamily = iconFont,
                    Text = captured.IconGlyph ?? "",
                    FontSize = 12,
                    Foreground = captured.IsDanger ? dangerBrush : (captured.IsChecked ? accentBrush : iconIdle),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(icon, 0);
                g.Children.Add(icon);

                TextBlock label = new TextBlock
                {
                    Text = captured.Text,
                    FontSize = 12,
                    FontWeight = captured.IsChecked ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = captured.IsDanger ? dangerBrush : fgBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(label, 1);
                g.Children.Add(label);

                if (captured.IsChecked)
                {
                    if (captured.IsRadio)
                    {
                        Ellipse dot = new Ellipse
                        {
                            Width = 5,
                            Height = 5,
                            Fill = accentBrush,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(8, 0, 2, 0)
                        };
                        Grid.SetColumn(dot, 2);
                        g.Children.Add(dot);
                    }
                    else
                    {
                        TextBlock chk = new TextBlock
                        {
                            FontFamily = iconFont,
                            Text = "\uE73E",
                            FontSize = 10,
                            Foreground = accentBrush,
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(8, 0, 0, 0)
                        };
                        Grid.SetColumn(chk, 2);
                        g.Children.Add(chk);
                    }
                }

                rowRoot.Children.Add(g);

                int rowIdx = _rowHoverLayers.Count;
                _rowHoverLayers.Add(hoverLayer);
                _rowItems.Add(captured);

                if (captured.IsEnabled)
                {
                    rowRoot.MouseEnter += delegate { SetSelectedRow(rowIdx); };
                    rowRoot.MouseLeave += delegate
                    {
                        if (_selectedIndex == rowIdx) SetSelectedRow(-1);
                        if (_pressedIndex == rowIdx)
                        {
                            _pressedIndex = -1;
                            AnimateScale(rowSc, 1.0, 140);
                        }
                    };
                    rowRoot.MouseLeftButtonDown += delegate
                    {
                        _pressedIndex = rowIdx;
                        AnimateScale(rowSc, 0.975, 60);
                    };
                    rowRoot.MouseLeftButtonUp += delegate
                    {
                        if (_pressedIndex != rowIdx) return;
                        _pressedIndex = -1;
                        Close();
                        if (captured.OnClick != null) captured.OnClick();
                    };
                }
                _panel.Children.Add(rowRoot);
            }

            _estimatedDipHeight = calcH;

            _outerBorder = new Border
            {
                Background = bgTint,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = _panel
            };
            Content = _outerBorder;

            SourceInitialized += delegate
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                HwndSource src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null) src.CompositionTarget.BackgroundColor = Colors.Transparent;
                try
                {
                    int d = dark ? 1 : 0;
                    DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref d, sizeof(int));
                    int r = DWMWCP_ROUND;
                    DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref r, sizeof(int));
                    int b = DWMSBT_TRANSIENTWINDOW;
                    DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref b, sizeof(int));
                }
                catch { }
            };

            Deactivated += delegate { try { Close(); } catch { } };
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Escape) Close();
                else if (e.Key == Key.Down && _rowHoverLayers.Count > 0) MoveSelection(1);
                else if (e.Key == Key.Up && _rowHoverLayers.Count > 0) MoveSelection(-1);
                else if ((e.Key == Key.Enter || e.Key == Key.Space) && _selectedIndex >= 0 && _selectedIndex < _rowItems.Count)
                {
                    FluentMenuItem it = _rowItems[_selectedIndex];
                    if (it.IsEnabled)
                    {
                        Close();
                        if (it.OnClick != null) it.OnClick();
                    }
                }
            };
        }

        public double EstimatedDipHeight { get { return _estimatedDipHeight; } }

        private static void AnimateScale(ScaleTransform sc, double to, int ms)
        {
            if (!PanelWindow.AnimationsAllowed)
            {
                sc.ScaleX = to;
                sc.ScaleY = to;
                return;
            }
            IEasingFunction ease = (to < 1.0)
                ? (IEasingFunction)new QuadraticEase { EasingMode = EasingMode.EaseOut }
                : new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease });
        }

        private void MoveSelection(int dir)
        {
            int n = _rowItems.Count;
            if (n == 0) return;
            int idx = _selectedIndex;
            for (int step = 0; step < n; step++)
            {
                idx = (idx + dir + n) % n;
                if (_rowItems[idx].IsEnabled)
                {
                    SetSelectedRow(idx);
                    return;
                }
            }
        }

        private void SetSelectedRow(int idx)
        {
            if (_selectedIndex == idx) return;
            if (_selectedIndex >= 0 && _selectedIndex < _rowHoverLayers.Count)
                FluentAnim.AnimateOpacity(_rowHoverLayers[_selectedIndex], 0.0, 120, PanelWindow.AnimationsAllowed);
            _selectedIndex = idx;
            if (_selectedIndex >= 0 && _selectedIndex < _rowHoverLayers.Count)
                FluentAnim.AnimateOpacity(_rowHoverLayers[_selectedIndex], 1.0, 90, PanelWindow.AnimationsAllowed);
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

        public void ShowAtCursor()
        {
            System.Drawing.Point cur = Forms.Control.MousePosition;
            Forms.Screen scr = Forms.Screen.FromPoint(cur);
            System.Drawing.Rectangle wa = scr.WorkingArea;
            double dpiScale = GetScreenDpiScale(cur);

            // 先用精确行高推算首次位置，再用 SWP_NOSIZE 让 WPF 按实际内容自定高度（绝不截断！）
            int estW = (int)Math.Round(MenuWidth * dpiScale);
            int estH = (int)Math.Round(_estimatedDipHeight * dpiScale);
            int pad  = (int)Math.Round(8.0 * dpiScale);

            int px = Math.Max(wa.Left + pad, Math.Min(cur.X, wa.Right - estW - pad));
            bool openFromBelow = (cur.Y - estH - pad >= wa.Top + pad);
            int py = openFromBelow
                ? (cur.Y - estH - pad)
                : Math.Max(wa.Top + pad, Math.Min(cur.Y + pad, wa.Bottom - estH - pad));

            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            SetWindowPos(hwnd, IntPtr.Zero, px, py, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            Show();
            UpdateLayout();

            // 窗口实际渲染后，以真实 ActualWidth/ActualHeight 重新贴齐位置（仍保持 SWP_NOSIZE）
            int realW = (int)Math.Round((ActualWidth > 10 ? ActualWidth : MenuWidth) * dpiScale);
            int realH = (int)Math.Round((ActualHeight > 10 ? ActualHeight : _estimatedDipHeight) * dpiScale);
            px = Math.Max(wa.Left + pad, Math.Min(cur.X, wa.Right - realW - pad));
            openFromBelow = (cur.Y - realH - pad >= wa.Top + pad);
            py = openFromBelow
                ? (cur.Y - realH - pad)
                : Math.Max(wa.Top + pad, Math.Min(cur.Y + pad, wa.Bottom - realH - pad));

            SetWindowPos(hwnd, IntPtr.Zero, px, py, 0, 0, SWP_NOSIZE | SWP_NOZORDER);
            Activate();

            FluentAnim.SlideFadeIn(_panel, 0, openFromBelow ? 8 : -8, 160, PanelWindow.AnimationsAllowed);
        }
    }
}
