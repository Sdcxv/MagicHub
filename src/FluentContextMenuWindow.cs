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
    internal sealed class FluentMenuOption
    {
        public string Text;
        public bool IsEnabled = true;
        public Color? AccentColor;
        public Func<bool> ReadEnabled = null;
        public Action OnSelect;
    }

    internal sealed class FluentMenuItem
    {
        public string IconGlyph;
        public string Text;
        public bool IsChecked;
        public bool IsRadio = false;
        public bool IsSeparator;
        public bool IsDanger;
        public bool IsEnabled = true;
        public bool AutoClose = true;
        public Action OnClick;

        // 可选：单行分段选择组（省电/平衡/高能、充电模式、音效等）
        public string GroupHeader;
        public List<FluentMenuOption> Options;
        public int SelectedOptionIndex = -1;

        // 可选：菜单保持打开时用于回读真实状态
        public Func<bool> ReadChecked;
        public Func<string> ReadText;
        public Func<string> ReadIconGlyph;
        public Func<bool> ReadEnabled = null;
        public Func<int> ReadSelectedIndex;

        public bool IsSegmented { get { return Options != null && Options.Count > 0; } }

        public static FluentMenuItem Separator() { return new FluentMenuItem { IsSeparator = true }; }

        public static FluentMenuItem Segmented(string header, List<FluentMenuOption> options, int selectedIndex, Func<int> readSelectedIndex = null)
        {
            return new FluentMenuItem
            {
                GroupHeader = header,
                Options = options,
                SelectedOptionIndex = selectedIndex,
                ReadSelectedIndex = readSelectedIndex,
                AutoClose = false
            };
        }
    }

    /// <summary>
    /// 紧凑 Windows 11 原生 Fluent 2 Acrylic 右键菜单：
    /// - 204 dip 紧凑宽度，外圆角 8px / 内边距 4px / 行圆角 4px 同心
    /// - 支持单行分段切换（性能 / 充电 / 音效）与原地确认开关（点击不直接关闭，点外部或 Esc 关闭）
    /// - 完全由 WPF SizeToContent 自动算高 + SWP_NOSIZE 定位，杜绝跨 DPI 高度截断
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

        private const double MenuWidth = 204.0;
        private const double RowHeight = 26.0;
        private const double SegHeaderHeight = 14.0;
        private const double SegGap = 3.0;
        private const double SegTrackHeight = 26.0;
        private const double SegMarginTop = 3.0;
        private const double SegMarginBottom = 4.0;
        private const double SepTotalHeight = 7.0;
        private const double OuterPad = 4.0;
        private const double SegTrackPad = 2.0;

        private sealed class RowBinding
        {
            public FluentMenuItem Item;
            public Grid RowRoot;
            public Border HoverLayer;
            public TextBlock Icon;
            public TextBlock Label;
            public FrameworkElement CheckMark;
            public Brush ActiveIconBrush;
            public Brush IdleIconBrush;
            public Brush DangerBrush;
        }

        private sealed class SegBinding
        {
            public FluentMenuItem Item;
            public Grid TrackGrid;
            public Border Pill;
            public TranslateTransform PillTx;
            public SolidColorBrush PillBg;
            public SolidColorBrush PillRim;
            public List<Border> Cells = new List<Border>();
            public List<TextBlock> Labels = new List<TextBlock>();
            public List<Border> Hovers = new List<Border>();
            public int CurrentIndex = -1;
            public bool Dark;
            public Color NeutralPillBg;
            public Color NeutralPillRim;
            public Brush AccentBrush;
            public Brush FgBrush;
            public Brush MutedBrush;
        }

        private readonly StackPanel _panel;
        private readonly Border _outerBorder;
        private readonly List<RowBinding> _rows = new List<RowBinding>();
        private readonly List<SegBinding> _segs = new List<SegBinding>();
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
            SolidColorBrush accentBrush   = new SolidColorBrush(Color.FromRgb(ar, ag, ab));
            SolidColorBrush bgTint        = new SolidColorBrush(dark ? Color.FromArgb(0xE8, 0x20, 0x21, 0x25) : Color.FromArgb(0xEE, 0xF9, 0xF9, 0xFB));
            SolidColorBrush borderBrush   = new SolidColorBrush(dark ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x00, 0x00));
            SolidColorBrush fgBrush       = new SolidColorBrush(dark ? Color.FromRgb(0xF3, 0xF4, 0xF6) : Color.FromRgb(0x18, 0x1A, 0x20));
            SolidColorBrush mutedBrush    = new SolidColorBrush(dark ? Color.FromArgb(0xA6, 0xE5, 0xE7, 0xEB) : Color.FromArgb(0xA8, 0x2B, 0x30, 0x3A));
            SolidColorBrush iconIdle      = new SolidColorBrush(dark ? Color.FromArgb(0xC8, 0xE5, 0xE7, 0xEB) : Color.FromArgb(0xC8, 0x28, 0x2C, 0x34));
            SolidColorBrush hoverBrush    = new SolidColorBrush(dark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
            SolidColorBrush segTrackBg    = new SolidColorBrush(dark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0C, 0x00, 0x00, 0x00));
            SolidColorBrush segHoverBg    = new SolidColorBrush(dark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x09, 0x00, 0x00, 0x00));
            Color neutralPillBg           = dark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0xFF, 0xFF, 0xFF);
            Color neutralPillRim          = dark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00);
            SolidColorBrush sepBrush      = new SolidColorBrush(dark ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            SolidColorBrush dangerBrush   = new SolidColorBrush(dark ? Color.FromRgb(0xF2, 0x6B, 0x6B) : Color.FromRgb(0xC4, 0x2B, 0x1C));

            _panel = new StackPanel { Margin = new Thickness(OuterPad) };
            FontFamily iconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

            double calcH = OuterPad * 2 + 2; // 外边距 + 1px 上下边框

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

                if (item.IsSegmented)
                {
                    StackPanel grp = new StackPanel
                    {
                        Margin = new Thickness(5, SegMarginTop, 5, SegMarginBottom)
                    };
                    TextBlock hdr = new TextBlock
                    {
                        Text = item.GroupHeader ?? "",
                        FontSize = 11,
                        Height = SegHeaderHeight,
                        LineHeight = SegHeaderHeight,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        Foreground = mutedBrush,
                        Margin = new Thickness(3, 0, 0, SegGap)
                    };
                    grp.Children.Add(hdr);

                    Border track = new Border
                    {
                        Height = SegTrackHeight,
                        CornerRadius = new CornerRadius(5),
                        Background = segTrackBg,
                        Padding = new Thickness(SegTrackPad)
                    };

                    Grid trackGrid = new Grid();
                    int optCount = item.Options.Count;
                    for (int i = 0; i < optCount; i++)
                        trackGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    TranslateTransform pillTx = new TranslateTransform(0, 0);
                    SolidColorBrush pillBg = new SolidColorBrush(neutralPillBg);
                    SolidColorBrush pillRim = new SolidColorBrush(neutralPillRim);
                    Border pill = new Border
                    {
                        CornerRadius = new CornerRadius(3.5),
                        Background = pillBg,
                        BorderBrush = pillRim,
                        BorderThickness = new Thickness(1),
                        RenderTransform = pillTx,
                        IsHitTestVisible = false,
                        Visibility = (item.SelectedOptionIndex >= 0 && item.SelectedOptionIndex < optCount)
                            ? Visibility.Visible
                            : Visibility.Collapsed
                    };
                    Grid.SetColumn(pill, 0);
                    trackGrid.Children.Add(pill);

                    SegBinding sb = new SegBinding
                    {
                        Item = item,
                        TrackGrid = trackGrid,
                        Pill = pill,
                        PillTx = pillTx,
                        PillBg = pillBg,
                        PillRim = pillRim,
                        CurrentIndex = item.SelectedOptionIndex,
                        Dark = dark,
                        NeutralPillBg = neutralPillBg,
                        NeutralPillRim = neutralPillRim,
                        AccentBrush = accentBrush,
                        FgBrush = fgBrush,
                        MutedBrush = mutedBrush
                    };

                    double cellW = (MenuWidth - 2 - OuterPad * 2 - 10 - SegTrackPad * 2) / optCount;
                    for (int i = 0; i < optCount; i++)
                    {
                        int optIdx = i;
                        FluentMenuOption opt = item.Options[i];

                        Border cell = new Border
                        {
                            Background = Brushes.Transparent,
                            CornerRadius = new CornerRadius(3.5),
                            Cursor = opt.IsEnabled ? Cursors.Hand : Cursors.Arrow,
                            Opacity = opt.IsEnabled ? 1.0 : 0.36,
                            RenderTransformOrigin = new Point(0.5, 0.5)
                        };
                        ScaleTransform cellSc = new ScaleTransform(1.0, 1.0);
                        cell.RenderTransform = cellSc;

                        Grid cellGrid = new Grid();
                        Border segHover = new Border
                        {
                            CornerRadius = new CornerRadius(3.5),
                            Background = segHoverBg,
                            Opacity = 0.0,
                            IsHitTestVisible = false
                        };
                        cellGrid.Children.Add(segHover);

                        TextBlock lbl = new TextBlock
                        {
                            Text = opt.Text ?? "",
                            FontSize = 11.5,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        cellGrid.Children.Add(lbl);
                        cell.Child = cellGrid;

                        sb.Cells.Add(cell);
                        sb.Labels.Add(lbl);
                        sb.Hovers.Add(segHover);

                        bool pressed = false;
                        cell.MouseEnter += delegate
                        {
                            if (!opt.IsEnabled || sb.CurrentIndex == optIdx) return;
                            FluentAnim.AnimateOpacity(segHover, 1.0, 80, PanelWindow.AnimationsAllowed);
                        };
                        cell.MouseLeave += delegate
                        {
                            FluentAnim.AnimateOpacity(segHover, 0.0, 110, PanelWindow.AnimationsAllowed);
                            if (pressed)
                            {
                                pressed = false;
                                AnimateScale(cellSc, 1.0, 140);
                            }
                        };
                        cell.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                        {
                            if (!opt.IsEnabled) return;
                            pressed = true;
                            AnimateScale(cellSc, 0.94, 55);
                            e.Handled = true;
                        };
                        cell.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                        {
                            if (!pressed) return;
                            pressed = false;
                            AnimateScale(cellSc, 1.0, 160);
                            e.Handled = true;
                            if (!opt.IsEnabled) return;
                            FluentAnim.AnimateOpacity(segHover, 0.0, 80, PanelWindow.AnimationsAllowed);
                            ApplySegSelection(sb, optIdx, true);
                            if (opt.OnSelect != null) opt.OnSelect();
                        };

                        Grid.SetColumn(cell, i);
                        trackGrid.Children.Add(cell);
                    }

                    // 初始静态定位（无动画），Loaded 后若宽度变化再精准校正一次
                    ApplySegSelection(sb, item.SelectedOptionIndex, false, cellW);
                    trackGrid.SizeChanged += delegate
                    {
                        if (sb.TrackGrid.ActualWidth > 10 && sb.CurrentIndex >= 0)
                            PositionPill(sb, sb.CurrentIndex, false, sb.TrackGrid.ActualWidth / sb.Item.Options.Count);
                    };

                    track.Child = trackGrid;
                    grp.Children.Add(track);
                    _panel.Children.Add(grp);
                    _segs.Add(sb);

                    calcH += SegMarginTop + SegHeaderHeight + SegGap + SegTrackHeight + SegMarginBottom;
                    continue;
                }

                // 普通行（切换项 / 操作项）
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

                FrameworkElement checkMark;
                if (captured.IsRadio)
                {
                    checkMark = new Ellipse
                    {
                        Width = 5,
                        Height = 5,
                        Fill = accentBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 2, 0),
                        Opacity = captured.IsChecked ? 1.0 : 0.0
                    };
                }
                else
                {
                    checkMark = new TextBlock
                    {
                        FontFamily = iconFont,
                        Text = "\uE73E",
                        FontSize = 10,
                        Foreground = accentBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0),
                        Opacity = captured.IsChecked ? 1.0 : 0.0
                    };
                }
                Grid.SetColumn(checkMark, 2);
                g.Children.Add(checkMark);

                rowRoot.Children.Add(g);

                RowBinding rb = new RowBinding
                {
                    Item = captured,
                    RowRoot = rowRoot,
                    HoverLayer = hoverLayer,
                    Icon = icon,
                    Label = label,
                    CheckMark = checkMark,
                    ActiveIconBrush = accentBrush,
                    IdleIconBrush = iconIdle,
                    DangerBrush = dangerBrush
                };

                int rowIdx = _rows.Count;
                _rows.Add(rb);

                rowRoot.MouseEnter += delegate
                {
                    if (!captured.IsEnabled) return;
                    SetSelectedRow(rowIdx);
                };
                rowRoot.MouseLeave += delegate
                {
                    if (_selectedIndex == rowIdx) SetSelectedRow(-1);
                    if (_pressedIndex == rowIdx)
                    {
                        _pressedIndex = -1;
                        AnimateScale(rowSc, 1.0, 140);
                    }
                };
                rowRoot.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    if (!captured.IsEnabled) return;
                    _pressedIndex = rowIdx;
                    AnimateScale(rowSc, 0.975, 60);
                    e.Handled = true;
                };
                rowRoot.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    if (_pressedIndex != rowIdx) return;
                    _pressedIndex = -1;
                    AnimateScale(rowSc, 1.0, 160);
                    e.Handled = true;
                    if (!captured.IsEnabled) return;
                    ActivateRow(rb);
                };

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
                else if (e.Key == Key.Down && _rows.Count > 0) MoveSelection(1);
                else if (e.Key == Key.Up && _rows.Count > 0) MoveSelection(-1);
                else if ((e.Key == Key.Enter || e.Key == Key.Space) && _selectedIndex >= 0 && _selectedIndex < _rows.Count)
                {
                    RowBinding rb = _rows[_selectedIndex];
                    if (rb.Item.IsEnabled) ActivateRow(rb);
                }
            };
        }

        public double EstimatedDipHeight { get { return _estimatedDipHeight; } }

        private void ActivateRow(RowBinding rb)
        {
            if (rb.Item.AutoClose)
            {
                Close();
                if (rb.Item.OnClick != null) rb.Item.OnClick();
                return;
            }

            // 原地切换开关：立即反馈视觉变化，菜单保持打开等待用户确认
            if (rb.Item.ReadChecked != null)
            {
                bool next = !rb.Item.IsChecked;
                rb.Item.IsChecked = next;
                ApplyRowVisual(rb, true);
            }
            if (rb.Item.OnClick != null) rb.Item.OnClick();
        }

        private void ApplyRowVisual(RowBinding rb, bool animateCheck)
        {
            FluentMenuItem it = rb.Item;
            rb.RowRoot.Opacity = it.IsEnabled ? 1.0 : 0.40;
            rb.RowRoot.Cursor = it.IsEnabled ? Cursors.Hand : Cursors.Arrow;

            if (it.ReadText != null) rb.Label.Text = it.ReadText() ?? it.Text;
            if (it.ReadIconGlyph != null) rb.Icon.Text = it.ReadIconGlyph() ?? it.IconGlyph;

            rb.Icon.Foreground = it.IsDanger ? rb.DangerBrush : (it.IsChecked ? rb.ActiveIconBrush : rb.IdleIconBrush);
            rb.Label.FontWeight = it.IsChecked ? FontWeights.SemiBold : FontWeights.Normal;

            double targetOp = it.IsChecked ? 1.0 : 0.0;
            if (animateCheck)
                FluentAnim.AnimateOpacity(rb.CheckMark, targetOp, 140, PanelWindow.AnimationsAllowed);
            else
                rb.CheckMark.Opacity = targetOp;
        }

        private void ApplySegSelection(SegBinding sb, int idx, bool animate, double fallbackCellW = 0)
        {
            int n = sb.Item.Options.Count;
            bool valid = (idx >= 0 && idx < n);
            sb.CurrentIndex = idx;
            sb.Item.SelectedOptionIndex = idx;
            sb.Pill.Visibility = valid ? Visibility.Visible : Visibility.Collapsed;

            Color targetBg = sb.NeutralPillBg;
            Color targetRim = sb.NeutralPillRim;
            Color? semantic = valid ? sb.Item.Options[idx].AccentColor : null;
            if (semantic.HasValue)
            {
                Color c = semantic.Value;
                targetBg = Color.FromArgb(sb.Dark ? (byte)0x38 : (byte)0x20, c.R, c.G, c.B);
                targetRim = Color.FromArgb(sb.Dark ? (byte)0x6E : (byte)0x4D, c.R, c.G, c.B);
            }

            if (animate && PanelWindow.AnimationsAllowed)
            {
                sb.PillBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetBg, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                sb.PillRim.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetRim, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else
            {
                sb.PillBg.BeginAnimation(SolidColorBrush.ColorProperty, null);
                sb.PillRim.BeginAnimation(SolidColorBrush.ColorProperty, null);
                sb.PillBg.Color = targetBg;
                sb.PillRim.Color = targetRim;
            }

            for (int i = 0; i < n; i++)
            {
                FluentMenuOption opt = sb.Item.Options[i];
                bool isSel = (i == idx);
                sb.Cells[i].Opacity = opt.IsEnabled ? 1.0 : 0.36;
                sb.Cells[i].Cursor = opt.IsEnabled ? Cursors.Hand : Cursors.Arrow;
                sb.Labels[i].FontWeight = isSel ? FontWeights.SemiBold : FontWeights.Normal;
                if (isSel && semantic.HasValue)
                    sb.Labels[i].Foreground = new SolidColorBrush(semantic.Value);
                else if (isSel)
                    sb.Labels[i].Foreground = sb.FgBrush;
                else
                    sb.Labels[i].Foreground = sb.MutedBrush;
            }

            if (valid)
            {
                double cellW = (sb.TrackGrid.ActualWidth > 10) ? (sb.TrackGrid.ActualWidth / n) : fallbackCellW;
                if (cellW > 0) PositionPill(sb, idx, animate, cellW);
            }
        }

        private static void PositionPill(SegBinding sb, int idx, bool animate, double cellW)
        {
            double targetX = idx * cellW;
            if (animate && PanelWindow.AnimationsAllowed)
            {
                DoubleAnimation anim = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(220))
                {
                    EasingFunction = new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut }
                };
                sb.PillTx.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else
            {
                sb.PillTx.BeginAnimation(TranslateTransform.XProperty, null);
                sb.PillTx.X = targetX;
            }
        }

        /// <summary>
        /// 从真实硬件快照同步所有分段组和开关行状态（异步操作成功或回滚后自动校正）
        /// </summary>
        public void SyncState()
        {
            foreach (SegBinding sb in _segs)
            {
                for (int i = 0; i < sb.Item.Options.Count; i++)
                {
                    FluentMenuOption opt = sb.Item.Options[i];
                    if (opt.ReadEnabled != null) opt.IsEnabled = opt.ReadEnabled();
                }
                int nextIdx = (sb.Item.ReadSelectedIndex != null) ? sb.Item.ReadSelectedIndex() : sb.CurrentIndex;
                ApplySegSelection(sb, nextIdx, nextIdx != sb.CurrentIndex);
            }

            foreach (RowBinding rb in _rows)
            {
                bool changed = false;
                if (rb.Item.ReadEnabled != null) rb.Item.IsEnabled = rb.Item.ReadEnabled();
                if (rb.Item.ReadChecked != null)
                {
                    bool nextChk = rb.Item.ReadChecked();
                    if (nextChk != rb.Item.IsChecked) { rb.Item.IsChecked = nextChk; changed = true; }
                }
                ApplyRowVisual(rb, changed);
            }
        }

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
            int n = _rows.Count;
            if (n == 0) return;
            int idx = _selectedIndex;
            for (int step = 0; step < n; step++)
            {
                idx = (idx + dir + n) % n;
                if (_rows[idx].Item.IsEnabled)
                {
                    SetSelectedRow(idx);
                    return;
                }
            }
        }

        private void SetSelectedRow(int idx)
        {
            if (_selectedIndex == idx) return;
            if (_selectedIndex >= 0 && _selectedIndex < _rows.Count)
                FluentAnim.AnimateOpacity(_rows[_selectedIndex].HoverLayer, 0.0, 120, PanelWindow.AnimationsAllowed);
            _selectedIndex = idx;
            if (_selectedIndex >= 0 && _selectedIndex < _rows.Count)
                FluentAnim.AnimateOpacity(_rows[_selectedIndex].HoverLayer, 1.0, 90, PanelWindow.AnimationsAllowed);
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
