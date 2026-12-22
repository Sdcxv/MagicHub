using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HwCharge
{
    internal struct ThermalSensorItem
    {
        public string Label;
        public int TempC;
    }

    /// <summary>MagicHub v2 矢量图表绘制器：折线 1.5px、12% 面积填充、当前点与极轻峰值参考标注。</summary>
    internal static class Charts
    {
        public static void DrawSparkline(Canvas canvas, double[] data, Color strokeColor, double minVal, double maxVal, bool autoScale, double fallbackWidth, double fallbackHeight, string refUnit = null, Brush refLabelBrush = null)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : fallbackWidth;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : fallbackHeight;
            if (w <= 4 || h <= 4 || data == null || data.Length == 0) return;

            double lo = minVal;
            double hi = maxVal;
            if (autoScale)
            {
                double peak = 0;
                for (int i = 0; i < data.Length; i++)
                    if (!double.IsNaN(data[i]) && data[i] > peak) peak = data[i];
                hi = Math.Max(maxVal, peak * 1.15);
            }
            if (hi <= lo) hi = lo + 1.0;

            double padY = 4.0;
            double usableH = Math.Max(4.0, h - padY * 2.0);
            int n = data.Length;

            PointCollection linePts = new PointCollection();
            PointCollection areaPts = new PointCollection();
            Point? firstPt = null;
            Point? lastPt = null;

            for (int i = 0; i < n; i++)
            {
                double v = data[i];
                if (double.IsNaN(v)) continue;
                double clamped = Math.Max(lo, Math.Min(hi, v));
                double x = (n == 1) ? w - 4 : (i * (w - 4.0) / (n - 1));
                double y = padY + (1.0 - (clamped - lo) / (hi - lo)) * usableH;
                Point p = new Point(x, y);
                if (!firstPt.HasValue)
                {
                    firstPt = p;
                    areaPts.Add(new Point(p.X, h));
                }
                linePts.Add(p);
                areaPts.Add(p);
                lastPt = p;
            }

            if (linePts.Count == 0 || !lastPt.HasValue) return;

            // 先绘制极轻峰值参考标注作为底层水印，避免与曲线前景打架
            if (refLabelBrush != null && h >= 44)
            {
                string hiStr;
                if (refUnit == " KB/s" && hi >= 1024.0)
                    hiStr = string.Format("{0:F1} MB/s", hi / 1024.0);
                else
                    hiStr = (hi >= 100 ? Math.Round(hi).ToString("F0") : (hi >= 10 ? hi.ToString("F0") : hi.ToString("F1"))) + (refUnit ?? "");

                TextBlock lblHi = new TextBlock
                {
                    Text = hiStr,
                    FontSize = 10,
                    Foreground = refLabelBrush,
                    Opacity = 0.72,
                    IsHitTestVisible = false
                };
                Typography.SetNumeralAlignment(lblHi, FontNumeralAlignment.Tabular);
                Canvas.SetLeft(lblHi, 2);
                Canvas.SetTop(lblHi, 0);
                canvas.Children.Add(lblHi);

                if (lo > 0.01)
                {
                    string loStr = Math.Round(lo).ToString("F0") + (refUnit ?? "");
                    TextBlock lblLo = new TextBlock
                    {
                        Text = loStr,
                        FontSize = 10,
                        Foreground = refLabelBrush,
                        Opacity = 0.65,
                        IsHitTestVisible = false
                    };
                    Typography.SetNumeralAlignment(lblLo, FontNumeralAlignment.Tabular);
                    Canvas.SetLeft(lblLo, 2);
                    Canvas.SetTop(lblLo, h - 13);
                    canvas.Children.Add(lblLo);
                }
            }

            if (linePts.Count >= 2)
            {
                areaPts.Add(new Point(lastPt.Value.X, h));
                LinearGradientBrush fill = new LinearGradientBrush
                {
                    StartPoint = new Point(0, 0),
                    EndPoint = new Point(0, 1)
                };
                fill.GradientStops.Add(new GradientStop(Color.FromArgb(32, strokeColor.R, strokeColor.G, strokeColor.B), 0.0));
                fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, strokeColor.R, strokeColor.G, strokeColor.B), 1.0));
                canvas.Children.Add(new Polygon { Points = areaPts, Fill = fill });

                Polyline pl = new Polyline
                {
                    Points = linePts,
                    Stroke = new SolidColorBrush(strokeColor),
                    StrokeThickness = 1.5,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                canvas.Children.Add(pl);
            }

            Ellipse dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = new SolidColorBrush(strokeColor)
            };
            Canvas.SetLeft(dot, lastPt.Value.X - 2.5);
            Canvas.SetTop(dot, lastPt.Value.Y - 2.5);
            canvas.Children.Add(dot);
        }

        /// <summary>正负双向充放电功率曲线：0 线居中，正值充电绿、负值放电琥珀。</summary>
        public static void DrawBidirectionalChart(Canvas canvas, double[] data, Color posColor, Color negColor, Brush zeroLineBrush, double fallbackWidth, double fallbackHeight)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : fallbackWidth;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : fallbackHeight;
            if (w <= 4 || h <= 4) return;

            double midY = Math.Round(h / 2.0) + 0.5;
            canvas.Children.Add(new Line
            {
                X1 = 0, Y1 = midY, X2 = w, Y2 = midY,
                Stroke = zeroLineBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            });

            if (data == null || data.Length == 0) return;

            double absMax = 15.0;
            for (int i = 0; i < data.Length; i++)
                if (!double.IsNaN(data[i]) && Math.Abs(data[i]) > absMax) absMax = Math.Abs(data[i]);
            absMax *= 1.15;

            int n = data.Length;
            double halfH = Math.Max(4.0, (h / 2.0) - 5.0);

            Point? prev = null;
            Point? last = null;
            double lastVal = 0;

            for (int i = 0; i < n; i++)
            {
                double v = data[i];
                if (double.IsNaN(v)) { prev = null; continue; }
                double x = (n == 1) ? w - 4 : (i * (w - 4.0) / (n - 1));
                double y = midY - (v / absMax) * halfH;
                Point cur = new Point(x, y);
                Color segColor = v >= 0 ? posColor : negColor;

                if (prev.HasValue)
                {
                    canvas.Children.Add(new Line
                    {
                        X1 = prev.Value.X, Y1 = prev.Value.Y,
                        X2 = cur.X, Y2 = cur.Y,
                        Stroke = new SolidColorBrush(segColor),
                        StrokeThickness = 1.6,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round
                    });
                }
                prev = cur;
                last = cur;
                lastVal = v;
            }

            if (last.HasValue)
            {
                Color dotC = lastVal >= 0 ? posColor : negColor;
                Ellipse dot = new Ellipse { Width = 5, Height = 5, Fill = new SolidColorBrush(dotC) };
                Canvas.SetLeft(dot, last.Value.X - 2.5);
                Canvas.SetTop(dot, last.Value.Y - 2.5);
                canvas.Children.Add(dot);
            }
        }

        /// <summary>散热热源排行横向条形图：最多 8 个传感器，按温度分色（<60℃ 青绿、60–74℃ 琥珀、>=75℃ 红）。</summary>
        public static void RenderHeatBars(StackPanel host, List<ThermalSensorItem> items, Brush coolBar, Brush warmBar, Brush hotBar, Brush trackBg, Brush textPrimary, Brush textMuted)
        {
            host.Children.Clear();
            if (items == null || items.Count == 0) return;

            items.Sort(delegate(ThermalSensorItem a, ThermalSensorItem b) { return b.TempC.CompareTo(a.TempC); });

            int maxCount = Math.Min(items.Count, 8);
            for (int i = 0; i < maxCount; i++)
            {
                ThermalSensorItem it = items[i];
                bool hot = it.TempC >= 75;
                bool warm = it.TempC >= 60 && !hot;
                Brush barBrush = hot ? hotBar : (warm ? warmBar : coolBar);
                double ratio = Math.Max(0.06, Math.Min(1.0, (it.TempC - 20.0) / 80.0));

                Grid row = new Grid { Margin = new Thickness(0, i == 0 ? 0 : 4, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });

                TextBlock lbl = new TextBlock
                {
                    Text = it.Label,
                    FontSize = 11,
                    Foreground = textMuted,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(lbl, 0);
                row.Children.Add(lbl);

                Grid barHost = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
                barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = trackBg });

                Grid fillGrid = new Grid();
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                Border fill = new Border { CornerRadius = new CornerRadius(2), Background = barBrush };
                Grid.SetColumn(fill, 0);
                fillGrid.Children.Add(fill);
                barHost.Children.Add(fillGrid);

                Grid.SetColumn(barHost, 1);
                row.Children.Add(barHost);

                TextBlock val = new TextBlock
                {
                    Text = it.TempC + " ℃",
                    FontSize = 12,
                    FontWeight = hot ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = hot ? hotBar : (warm ? warmBar : textPrimary),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
                Grid.SetColumn(val, 2);
                row.Children.Add(val);

                host.Children.Add(row);
            }
        }
    }
}
