using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;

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

        // 顶部实时读数摘要行
        public bool IsSummaryHeader;
        public string SummaryLine1;
        public string SummaryLine2;
        public Func<string> ReadSummaryLine1;
        public Func<string> ReadSummaryLine2;

        // 单行分段选择组
        public string GroupHeader;
        public List<FluentMenuOption> Options;
        public int SelectedOptionIndex = -1;

        // 菜单保持打开时回读真实状态
        public Func<bool> ReadChecked = null;
        public Func<string> ReadText = null;
        public Func<string> ReadIconGlyph = null;
        public Func<bool> ReadEnabled = null;
        public Func<int> ReadSelectedIndex;

        public bool IsSegmented { get { return Options != null && Options.Count > 0; } }

        public static FluentMenuItem Separator() { return new FluentMenuItem { IsSeparator = true }; }

        public static FluentMenuItem Summary(string line1, string line2, Func<string> read1 = null, Func<string> read2 = null)
        {
            return new FluentMenuItem
            {
                IsSummaryHeader = true,
                SummaryLine1 = line1,
                SummaryLine2 = line2,
                ReadSummaryLine1 = read1,
                ReadSummaryLine2 = read2,
                AutoClose = false
            };
        }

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
    /// Quiet Fluent 280 dip 原生 Acrylic 右键菜单：
    /// - 顶部实时读数摘要，中间按机型动态显示分段与开关，点击分段/开关不关闭菜单
    /// - 仅点击「打开 MagicHub / 退出」或失焦/Esc 时关闭
    /// - 按 SHAppBarMessage(ABM_GETTASKBARPOS) 与当前显示器 DPI 精准贴边弹出
    /// </summary>
    internal sealed class FluentContextMenuWindow : Window
    {
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3;

        private const double MenuWidth = 280.0;
        private const double RowHeight = 32.0;
        private const double SegHeaderHeight = 16.0;
        private const double SegGap = 4.0;
        private const double SegTrackHeight = 32.0;
        private const double SegMarginTop = 4.0;
        private const double SegMarginBottom = 6.0;
        private const double SepTotalHeight = 9.0;
        private const double OuterPad = 8.0;
        private const double SegTrackPad = 2.0;

        private sealed class SummaryBinding
        {
            public FluentMenuItem Item;
            public TextBlock Txt1;
            public TextBlock Txt2;
        }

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
        private readonly List<SummaryBinding> _summaries = new List<SummaryBinding>();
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
            SolidColorBrush bgTint        = new SolidColorBrush(dark ? Color.FromArgb(0xF0, 0x20, 0x23, 0x27) : Color.FromArgb(0xF2, 0xF3, 0xF3, 0xF3));
            SolidColorBrush borderBrush   = new SolidColorBrush(dark ? Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1C, 0x00, 0x00, 0x00));
            SolidColorBrush fgBrush       = new SolidColorBrush(dark ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0x1B, 0x1B, 0x1B));
            SolidColorBrush mutedBrush    = new SolidColorBrush(dark ? Color.FromRgb(0xA9, 0xB0, 0xB8) : Color.FromRgb(0x5B, 0x63, 0x6D));
            SolidColorBrush iconIdle      = new SolidColorBrush(dark ? Color.FromRgb(0xA9, 0xB0, 0xB8) : Color.FromRgb(0x5B, 0x63, 0x6D));
            SolidColorBrush hoverBrush    = new SolidColorBrush(dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0E, 0x00, 0x00, 0x00));
            SolidColorBrush segTrackBg    = new SolidColorBrush(dark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x10, 0x00, 0x00, 0x00));
            SolidColorBrush segHoverBg    = new SolidColorBrush(dark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x09, 0x00, 0x00, 0x00));
            Color neutralPillBg           = dark ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromRgb(0xFF, 0xFF, 0xFF);
            Color neutralPillRim          = dark ? Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00);
            SolidColorBrush sepBrush      = new SolidColorBrush(dark ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            SolidColorBrush dangerBrush   = new SolidColorBrush(dark ? Color.FromRgb(0xFF, 0x6F, 0x61) : Color.FromRgb(0xC4, 0x2B, 0x1C));

            _panel = new StackPanel { Margin = new Thickness(OuterPad) };
            FontFamily iconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

            double calcH = OuterPad * 2 + 2;

            foreach (FluentMenuItem item in items)
            {
                if (item.IsSummaryHeader)
                {
                    StackPanel sp = new StackPanel { Margin = new Thickness(8, 4, 8, 4) };
                    TextBlock t1 = new TextBlock
                    {
                        Text = item.SummaryLine1 ?? "",
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = fgBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Typography.SetNumeralAlignment(t1, FontNumeralAlignment.Tabular);
                    sp.Children.Add(t1);

                    TextBlock t2 = null;
                    if (!string.IsNullOrEmpty(item.SummaryLine2) || item.ReadSummaryLine2 != null)
                    {
                        t2 = new TextBlock
                        {
                            Text = item.SummaryLine2 ?? "",
                            FontSize = 12,
                            Foreground = mutedBrush,
                            Margin = new Thickness(0, 2, 0, 0),
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        Typography.SetNumeralAlignment(t2, FontNumeralAlignment.Tabular);
                        sp.Children.Add(t2);
                        calcH += 44;
                    }
                    else
                    {
                        calcH += 26;
                    }

                    _summaries.Add(new SummaryBinding { Item = item, Txt1 = t1, Txt2 = t2 });
                    _panel.Children.Add(sp);
                    continue;
                }

                if (item.IsSeparator)
                {
                    _panel.Children.Add(new Border
                    {
                        Height = 1,
                        Margin = new Thickness(6, 4, 6, 4),
                        Background = sepBrush
                    });
                    calcH += SepTotalHeight;
                    continue;
                }

                if (item.IsSegmented)
                {
                    StackPanel grp = new StackPanel
                    {
                        Margin = new Thickness(6, SegMarginTop, 6, SegMarginBottom)
                    };
                    TextBlock hdr = new TextBlock
                    {
                        Text = item.GroupHeader ?? "",
                        FontSize = 12,
                        Height = SegHeaderHeight,
                        LineHeight = SegHeaderHeight,
                        LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                        Foreground = mutedBrush,
                        Margin = new Thickness(2, 0, 0, SegGap)
                    };
                    grp.Children.Add(hdr);

                    Border track = new Border
                    {
                        Height = SegTrackHeight,
                        CornerRadius = new CornerRadius(6),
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
                        CornerRadius = new CornerRadius(4),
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

                    double cellW = (MenuWidth - 2 - OuterPad * 2 - 12 - SegTrackPad * 2) / optCount;
                    for (int i = 0; i < optCount; i++)
                    {
                        int optIdx = i;
                        FluentMenuOption opt = item.Options[i];

                        Border cell = new Border
                        {
                            Background = Brushes.Transparent,
                            CornerRadius = new CornerRadius(4),
                            Cursor = opt.IsEnabled ? Cursors.Hand : Cursors.Arrow,
                            Opacity = opt.IsEnabled ? 1.0 : 0.40
                        };

                        Grid cellGrid = new Grid();
                        Border segHover = new Border
                        {
                            CornerRadius = new CornerRadius(4),
                            Background = segHoverBg,
                            Opacity = 0.0,
                            IsHitTestVisible = false
                        };
                        cellGrid.Children.Add(segHover);

                        TextBlock lbl = new TextBlock
                        {
                            Text = opt.Text ?? "",
                            FontSize = 12,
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
                            FluentAnim.AnimateOpacity(segHover, 1.0, 120, PanelWindow.AnimationsAllowed);
                        };
                        cell.MouseLeave += delegate
                        {
                            FluentAnim.AnimateOpacity(segHover, 0.0, 140, PanelWindow.AnimationsAllowed);
                            pressed = false;
                        };
                        cell.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                        {
                            if (!opt.IsEnabled) return;
                            pressed = true;
                            e.Handled = true;
                        };
                        cell.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                        {
                            if (!pressed) return;
                            pressed = false;
                            e.Handled = true;
                            if (!opt.IsEnabled) return;
                            FluentAnim.AnimateOpacity(segHover, 0.0, 100, PanelWindow.AnimationsAllowed);
                            ApplySegSelection(sb, optIdx, true);
                            if (opt.OnSelect != null) opt.OnSelect();
                        };

                        Grid.SetColumn(cell, i);
                        trackGrid.Children.Add(cell);
                    }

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

                FluentMenuItem captured = item;
                calcH += RowHeight;

                Grid rowRoot = new Grid
                {
                    Height = RowHeight,
                    Background = Brushes.Transparent,
                    Cursor = captured.IsEnabled ? Cursors.Hand : Cursors.Arrow,
                    Opacity = captured.IsEnabled ? 1.0 : 0.40
                };

                Border hoverLayer = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Background = hoverBrush,
                    Opacity = 0.0,
                    IsHitTestVisible = false
                };
                rowRoot.Children.Add(hoverLayer);

                Grid g = new Grid { Margin = new Thickness(10, 0, 10, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock icon = new TextBlock
                {
                    FontFamily = iconFont,
                    Text = captured.IconGlyph ?? "",
                    FontSize = 13,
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

                FrameworkElement checkMark = new TextBlock
                {
                    FontFamily = iconFont,
                    Text = "\uE73E",
                    FontSize = 11,
                    Foreground = accentBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(8, 0, 0, 0),
                    Opacity = captured.IsChecked ? 1.0 : 0.0
                };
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
                    if (_pressedIndex == rowIdx) _pressedIndex = -1;
                };
                rowRoot.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    if (!captured.IsEnabled) return;
                    _pressedIndex = rowIdx;
                    e.Handled = true;
                };
                rowRoot.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
                {
                    if (_pressedIndex != rowIdx) return;
                    _pressedIndex = -1;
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

            if (rb.Item.ReadChecked != null)
            {
                rb.Item.IsChecked = !rb.Item.IsChecked;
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
                FluentAnim.AnimateOpacity(rb.CheckMark, targetOp, 150, PanelWindow.AnimationsAllowed);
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
                targetBg = Color.FromArgb(sb.Dark ? (byte)0x30 : (byte)0x20, c.R, c.G, c.B);
                targetRim = Color.FromArgb(sb.Dark ? (byte)0x66 : (byte)0x48, c.R, c.G, c.B);
            }

            sb.PillBg.Color = targetBg;
            sb.PillRim.Color = targetRim;

            for (int i = 0; i < n; i++)
            {
                FluentMenuOption opt = sb.Item.Options[i];
                bool isSel = (i == idx);
                sb.Cells[i].Opacity = opt.IsEnabled ? 1.0 : 0.40;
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
                DoubleAnimation anim = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(170))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                sb.PillTx.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else
            {
                sb.PillTx.BeginAnimation(TranslateTransform.XProperty, null);
                sb.PillTx.X = targetX;
            }
        }

        public void SyncState()
        {
            foreach (SummaryBinding sum in _summaries)
            {
                if (sum.Item.ReadSummaryLine1 != null) sum.Txt1.Text = sum.Item.ReadSummaryLine1() ?? "";
                if (sum.Txt2 != null && sum.Item.ReadSummaryLine2 != null) sum.Txt2.Text = sum.Item.ReadSummaryLine2() ?? "";
            }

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
                FluentAnim.AnimateOpacity(_rows[_selectedIndex].HoverLayer, 1.0, 100, PanelWindow.AnimationsAllowed);
        }

        public void ShowAtCursor()
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            TaskbarAnchorHelper.POINT cur = TaskbarAnchorHelper.GetPhysicalCursorPos();
            MonitorAnchorInfo anchor = TaskbarAnchorHelper.GetAnchorForPoint(cur);
            double dpiScale = anchor.DpiScale;

            int estW = (int)Math.Round(MenuWidth * dpiScale);
            int estH = (int)Math.Round(_estimatedDipHeight * dpiScale);
            int px, py;
            bool openFromBelow;
            TaskbarAnchorHelper.ComputeCursorMenuPhysicalPos(anchor, cur, estW, estH, dpiScale, out px, out py, out openFromBelow);

            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            SetWindowPos(hwnd, IntPtr.Zero, px, py, estW, estH, SWP_NOZORDER | SWP_NOACTIVATE);
            Show();
            UpdateLayout();

            double winScale = TaskbarAnchorHelper.GetWindowDpiScale(hwnd, dpiScale);
            int realW = (int)Math.Round((ActualWidth > 10 ? ActualWidth : MenuWidth) * winScale);
            int realH = (int)Math.Round((ActualHeight > 10 ? ActualHeight : _estimatedDipHeight) * winScale);
            TaskbarAnchorHelper.ComputeCursorMenuPhysicalPos(anchor, cur, realW, realH, winScale, out px, out py, out openFromBelow);

            SetWindowPos(hwnd, IntPtr.Zero, px, py, realW, realH, SWP_NOZORDER);
            Activate();

            FluentAnim.SlideFadeIn(_panel, 0, openFromBelow ? 8 : -8, 160, PanelWindow.AnimationsAllowed);
        }
    }
}
