using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using Forms = System.Windows.Forms;

namespace HwCharge
{
    internal sealed class FluentMenuItem
    {
        public string IconGlyph;
        public string Text;
        public bool IsChecked;
        public bool IsSeparator;
        public bool IsDanger;
        public bool IsEnabled = true;
        public Action OnClick;

        public static FluentMenuItem Separator() { return new FluentMenuItem { IsSeparator = true }; }
    }

    /// <summary>
    /// Windows 11 原生 Fluent 2 Acrylic 右键菜单：
    /// 外框 8px（与 DWM DWMWCP_ROUND 完全一致），内边距 4px，行圆角 4px（严格同心 8 - 4 = 4）。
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

        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3;

        private readonly StackPanel _panel;
        private readonly Border _outerBorder;
        private readonly List<Border> _rowBorders = new List<Border>();
        private readonly List<FluentMenuItem> _rowItems = new List<FluentMenuItem>();
        private int _selectedIndex = -1;
        private int _pressedIndex = -1;
        private readonly Brush _hoverBrush;

        public FluentContextMenuWindow(IList<FluentMenuItem> items)
        {
            Width = 212;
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

            bool dark = SettingsStore.IsTaskbarDark();
            byte ar, ag, ab;
            SettingsStore.GetFluentAccentRgb(dark, out ar, out ag, out ab);
            SolidColorBrush accentBrush = new SolidColorBrush(Color.FromRgb(ar, ag, ab));
            SolidColorBrush bgTint      = new SolidColorBrush(dark ? Color.FromArgb(224, 28, 29, 34) : Color.FromArgb(236, 246, 247, 249));
            SolidColorBrush borderBrush = new SolidColorBrush(dark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(24, 15, 23, 42));
            SolidColorBrush fgBrush     = new SolidColorBrush(dark ? Color.FromRgb(244, 246, 250) : Color.FromRgb(18, 23, 34));
            SolidColorBrush hoverBrush  = new SolidColorBrush(dark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(14, 15, 23, 42));
            SolidColorBrush sepBrush    = new SolidColorBrush(dark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(18, 15, 23, 42));
            SolidColorBrush dangerBrush = new SolidColorBrush(dark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(220, 38, 38));

            // 外框 8px，内边距 4px => 行圆角 4px（严格同心）
            _hoverBrush = hoverBrush;
            _panel = new StackPanel { Margin = new Thickness(4) };
            FontFamily iconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

            foreach (FluentMenuItem item in items)
            {
                if (item.IsSeparator)
                {
                    _panel.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(8, 4, 8, 4),
                        Background = sepBrush
                    });
                    continue;
                }

                FluentMenuItem captured = item;
                Border row = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 7, 10, 7),
                    Background = Brushes.Transparent,
                    Cursor = captured.IsEnabled ? Cursors.Hand : Cursors.Arrow,
                    Opacity = captured.IsEnabled ? 1.0 : 0.42
                };

                Grid g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock icon = new TextBlock
                {
                    FontFamily = iconFont,
                    Text = captured.IconGlyph ?? "",
                    FontSize = 13,
                    Foreground = captured.IsDanger ? dangerBrush : (captured.IsChecked ? accentBrush : fgBrush),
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
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(label, 1);
                g.Children.Add(label);

                if (captured.IsChecked)
                {
                    TextBlock chk = new TextBlock
                    {
                        FontFamily = iconFont,
                        Text = "\uE73E",
                        FontSize = 11,
                        Foreground = accentBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0)
                    };
                    Grid.SetColumn(chk, 2);
                    g.Children.Add(chk);
                }

                int rowIdx = _rowBorders.Count;
                _rowBorders.Add(row);
                _rowItems.Add(captured);

                row.Child = g;
                if (captured.IsEnabled)
                {
                    row.MouseEnter += delegate { SetSelectedRow(rowIdx); };
                    row.MouseLeave += delegate { if (_selectedIndex == rowIdx) SetSelectedRow(-1); if (_pressedIndex == rowIdx) _pressedIndex = -1; };
                    row.MouseLeftButtonDown += delegate { _pressedIndex = rowIdx; };
                    row.MouseLeftButtonUp += delegate
                    {
                        if (_pressedIndex != rowIdx) return;
                        _pressedIndex = -1;
                        Close();
                        if (captured.OnClick != null) captured.OnClick();
                    };
                }
                _panel.Children.Add(row);
            }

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
                else if (e.Key == Key.Down && _rowBorders.Count > 0)
                    MoveSelection(1);
                else if (e.Key == Key.Up && _rowBorders.Count > 0)
                    MoveSelection(-1);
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
            if (_selectedIndex >= 0 && _selectedIndex < _rowBorders.Count)
                _rowBorders[_selectedIndex].Background = Brushes.Transparent;
            _selectedIndex = idx;
            if (_selectedIndex >= 0 && _selectedIndex < _rowBorders.Count)
                _rowBorders[_selectedIndex].Background = _hoverBrush;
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
            _panel.Opacity = 0;
            Measure(new Size(Width, double.PositiveInfinity));
            double desiredH = DesiredSize.Height > 20 ? DesiredSize.Height : 260;

            System.Drawing.Point cur = Forms.Control.MousePosition;
            Forms.Screen scr = Forms.Screen.FromPoint(cur);
            System.Drawing.Rectangle wa = scr.WorkingArea;
            double dpiScale = GetScreenDpiScale(cur);

            int physW = (int)Math.Round(Width * dpiScale);
            int physH = (int)Math.Round(desiredH * dpiScale);
            int pad = (int)Math.Round(8.0 * dpiScale);

            int px = Math.Min(cur.X, wa.Right - physW - pad);
            px = Math.Max(wa.Left + pad, px);
            int py = (cur.Y - physH - pad >= wa.Top + pad)
                ? (cur.Y - physH - pad)
                : Math.Min(cur.Y + pad, wa.Bottom - physH - pad);
            py = Math.Max(wa.Top + pad, py);

            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER | SWP_NOACTIVATE);
            Show();
            SetWindowPos(hwnd, IntPtr.Zero, px, py, physW, physH, SWP_NOZORDER);
            Activate();

            bool openFromBelow = (cur.Y - physH - pad >= wa.Top + pad);
            FluentAnim.SlideFadeIn(_panel, 0, openFromBelow ? 8 : -8, 170, PanelWindow.AnimationsAllowed);
        }
    }
}
