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
        public Action OnClick;

        public static FluentMenuItem Separator() { return new FluentMenuItem { IsSeparator = true }; }
    }

    /// <summary>
    /// 与 Win11 原生暗黑/浅色任务栏 100% 一体的 WPF Acrylic 右键菜单，
    /// 彻底替代割裂的 WinForms 白底 ContextMenuStrip。
    /// </summary>
    internal sealed class FluentContextMenuWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3;

        private readonly StackPanel _panel;
        private readonly Border _outerBorder;

        public FluentContextMenuWindow(IList<FluentMenuItem> items)
        {
            Width = 204;
            SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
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
            SolidColorBrush bgTint      = new SolidColorBrush(dark ? Color.FromArgb(46, 28, 29, 34) : Color.FromArgb(62, 249, 249, 250));
            SolidColorBrush borderBrush = new SolidColorBrush(dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0));
            SolidColorBrush fgBrush     = new SolidColorBrush(dark ? Color.FromRgb(245, 246, 248) : Color.FromRgb(22, 24, 29));
            SolidColorBrush hoverBrush  = new SolidColorBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
            SolidColorBrush sepBrush    = new SolidColorBrush(dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 0, 0, 0));
            SolidColorBrush dangerBrush = new SolidColorBrush(dark ? Color.FromRgb(248, 113, 113) : Color.FromRgb(200, 38, 38));

            _panel = new StackPanel { Margin = new Thickness(5) };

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
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(10, 7, 10, 7),
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand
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
                    FontSize = 12.5,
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
                        Margin = new Thickness(6, 0, 0, 0)
                    };
                    Grid.SetColumn(chk, 2);
                    g.Children.Add(chk);
                }

                row.Child = g;
                row.MouseEnter += delegate { row.Background = hoverBrush; };
                row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
                row.MouseLeftButtonUp += delegate
                {
                    Close();
                    if (captured.OnClick != null) captured.OnClick();
                };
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
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); };
        }

        public void ShowAtCursor()
        {
            _panel.Opacity = 0;
            Measure(new Size(Width, double.PositiveInfinity));
            double desiredH = DesiredSize.Height > 20 ? DesiredSize.Height : 220;

            System.Drawing.Point cur = Forms.Control.MousePosition;
            Forms.Screen scr = Forms.Screen.FromPoint(cur);
            System.Drawing.Rectangle wa = scr.WorkingArea;

            // 先 Show 创建 PresentationSource 以获得精准 DPI 矩阵
            double dpiScale = 1.0;
            try
            {
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                {
                    dpiScale = Math.Max(1.0, g.DpiX / 96.0);
                }
            }
            catch { }

            double curX = cur.X / dpiScale;
            double curY = cur.Y / dpiScale;
            double waLeft = wa.Left / dpiScale;
            double waTop = wa.Top / dpiScale;
            double waRight = wa.Right / dpiScale;
            double waBottom = wa.Bottom / dpiScale;

            double x = Math.Min(curX, waRight - Width - 8);
            x = Math.Max(waLeft + 8, x);
            double y = (curY - desiredH - 8 >= waTop + 8) ? (curY - desiredH - 8) : Math.Min(curY + 8, waBottom - desiredH - 8);

            Left = x;
            Top = y;
            Show();
            Activate();

            DoubleAnimation fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110));
            _panel.BeginAnimation(OpacityProperty, fade);
        }
    }
}
