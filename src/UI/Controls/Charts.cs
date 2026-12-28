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

    /// <summary>MagicHub 矢量图表绘制器：折线、双曲线、智能自适应功率动态图、热源排行。</summary>
    internal static class Charts
    {
        private static void AddScaleLabel(Canvas canvas, string text, double left, double top, Brush brush, double opacity)
        {
            TextBlock tb = new TextBlock
            {
                Text = text,
                FontSize = 10,
                Foreground = brush,
                Opacity = opacity,
                IsHitTestVisible = false
            };
            Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
            Canvas.SetLeft(tb, left);
            Canvas.SetTop(tb, top);
            canvas.Children.Add(tb);
        }

        private static string FormatScaleVal(double val, string refUnit)
        {
            if (Math.Abs(val) < 0.05) return "0" + (refUnit ?? "");
            if (refUnit == " KB/s" && val >= 1024.0)
                return string.Format("{0:F1} MB/s", val / 1024.0);
            string num = (val >= 100) ? Math.Round(val).ToString("F0")
                       : (val >= 10)  ? val.ToString("F0")
                                      : val.ToString("F1");
            return num + (refUnit ?? "");
        }

        public static void DrawSparkline(Canvas canvas, double[] data, Color strokeColor, double minVal, double maxVal, bool autoScale, double fallbackWidth, double fallbackHeight, string refUnit = null, Brush refLabelBrush = null, double strokeThickness = 1.5, int headGlowTier = -1)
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
                hi = Math.Max(maxVal, peak * 1.18);
            }
            if (hi <= lo) hi = lo + 1.0;

            if (refLabelBrush != null && h >= 42)
            {
                AddScaleLabel(canvas, FormatScaleVal(hi, refUnit), 2, 0, refLabelBrush, 0.72);
                if (lo > 0.01)
                    AddScaleLabel(canvas, FormatScaleVal(lo, refUnit), 2, h - 13, refLabelBrush, 0.62);
            }

            PlotSeries(canvas, data, strokeColor, lo, hi, w, h, true, false, strokeThickness, headGlowTier);
        }

        /// <summary>双通道实时曲线（主通道带面积填充 + 次通道虚线，共享紧致自适应量程）。</summary>
        public static void DrawDualSparkline(
            Canvas canvas,
            double[] primary, Color primaryColor,
            double[] secondary, Color secondaryColor,
            double minRangeMax,
            double fallbackWidth, double fallbackHeight,
            string refUnit, Brush refLabelBrush,
            bool secondaryDashed = false)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : fallbackWidth;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : fallbackHeight;
            if (w <= 4 || h <= 4) return;

            double peak = 0;
            if (primary != null)
                for (int i = 0; i < primary.Length; i++)
                    if (!double.IsNaN(primary[i]) && primary[i] > peak) peak = primary[i];
            if (secondary != null)
                for (int i = 0; i < secondary.Length; i++)
                    if (!double.IsNaN(secondary[i]) && secondary[i] > peak) peak = secondary[i];

            double hi = Math.Max(minRangeMax, peak * 1.18);
            if (refLabelBrush != null && h >= 42)
                AddScaleLabel(canvas, FormatScaleVal(hi, refUnit), 2, 0, refLabelBrush, 0.72);

            if (secondary != null && secondary.Length > 0)
                PlotSeries(canvas, secondary, secondaryColor, 0, hi, w, h, false, secondaryDashed, 1.3);
            if (primary != null && primary.Length > 0)
                PlotSeries(canvas, primary, primaryColor, 0, hi, w, h, true, false, 1.6);
        }

        /// <summary>双实线对比曲线（CPU + GPU 共享量程，均带柔和渐变填充和端点圆点）。</summary>
        public static void DrawDualSeries(
            Canvas canvas,
            double[] seriesA, Color colorA,
            double[] seriesB, Color colorB,
            double minVal, double maxVal, bool autoScale,
            double fallbackWidth, double fallbackHeight,
            string refUnit, Brush refLabelBrush,
            bool showMinLabel = true)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : fallbackWidth;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : fallbackHeight;
            if (w <= 4 || h <= 4) return;

            double lo = minVal;
            double hi = maxVal;
            if (autoScale)
            {
                double peak = 0;
                if (seriesA != null)
                    for (int i = 0; i < seriesA.Length; i++)
                        if (!double.IsNaN(seriesA[i]) && seriesA[i] > peak) peak = seriesA[i];
                if (seriesB != null)
                    for (int i = 0; i < seriesB.Length; i++)
                        if (!double.IsNaN(seriesB[i]) && seriesB[i] > peak) peak = seriesB[i];
                hi = Math.Max(maxVal, peak * 1.18);
            }
            if (hi <= lo) hi = lo + 1.0;

            if (refLabelBrush != null && h >= 42)
            {
                AddScaleLabel(canvas, FormatScaleVal(hi, refUnit), 2, 0, refLabelBrush, 0.72);
                if (showMinLabel)
                    AddScaleLabel(canvas, FormatScaleVal(lo, refUnit), 2, h - 13, refLabelBrush, 0.62);
            }

            if (seriesB != null && seriesB.Length > 0)
                PlotSeries(canvas, seriesB, colorB, lo, hi, w, h, true, false, 1.55);
            if (seriesA != null && seriesA.Length > 0)
                PlotSeries(canvas, seriesA, colorA, lo, hi, w, h, true, false, 1.75);
        }

        /// <summary>风扇温控曲线图（30°C..90°C × 0%..100%，含网格线、节点、实时工作点投影与读数徽章）。</summary>
        public static void DrawFanCurveChart(
            Canvas canvas,
            List<FanCurvePoint> points,
            double liveTempC,
            Color curveColor,
            Color liveColor,
            Brush gridBrush,
            Brush labelBrush,
            Brush badgeBg,
            double fallbackWidth,
            double fallbackHeight)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 40 ? canvas.ActualWidth : fallbackWidth;
            double h = canvas.ActualHeight > 30 ? canvas.ActualHeight : fallbackHeight;
            if (points == null || points.Count < 2) return;

            double padL = 28.0;
            double padR = 10.0;
            double padT = 10.0;
            double padB = 15.0;
            double plotW = Math.Max(40.0, w - padL - padR);
            double plotH = Math.Max(30.0, h - padT - padB);

            const double minT = 30.0;
            const double maxT = 100.0;

            // Grid lines
            double[] yTicks = new double[] { 0, 50, 100 };
            for (int i = 0; i < yTicks.Length; i++)
            {
                double y = Math.Round(padT + (1.0 - yTicks[i] / 100.0) * plotH) + 0.5;
                Line ln = new Line
                {
                    X1 = padL, Y1 = y, X2 = padL + plotW, Y2 = y,
                    Stroke = gridBrush, StrokeThickness = 1, Opacity = (i == 0 ? 0.9 : 0.55)
                };
                if (i == 1) ln.StrokeDashArray = new DoubleCollection { 3, 3 };
                canvas.Children.Add(ln);

                TextBlock yl = new TextBlock
                {
                    Text = ((int)yTicks[i]).ToString() + "%",
                    FontSize = 9,
                    Foreground = labelBrush
                };
                Typography.SetNumeralAlignment(yl, FontNumeralAlignment.Tabular);
                Canvas.SetLeft(yl, 0);
                Canvas.SetTop(yl, y - 6);
                canvas.Children.Add(yl);
            }

            double[] xTicks = new double[] { 30, 55, 80, 100 };
            for (int i = 0; i < xTicks.Length; i++)
            {
                double x = padL + ((xTicks[i] - minT) / (maxT - minT)) * plotW;
                if (i > 0 && i < xTicks.Length - 1)
                {
                    canvas.Children.Add(new Line
                    {
                        X1 = Math.Round(x) + 0.5, Y1 = padT,
                        X2 = Math.Round(x) + 0.5, Y2 = padT + plotH,
                        Stroke = gridBrush, StrokeThickness = 1, Opacity = 0.35
                    });
                }
                TextBlock xl = new TextBlock
                {
                    Text = ((int)xTicks[i]).ToString() + "°C",
                    FontSize = 9,
                    Foreground = labelBrush
                };
                Typography.SetNumeralAlignment(xl, FontNumeralAlignment.Tabular);
                double xOff = (i == xTicks.Length - 1) ? (x - 26) : ((i == 0) ? x : (x - 10));
                Canvas.SetLeft(xl, xOff);
                Canvas.SetTop(xl, padT + plotH + 2);
                canvas.Children.Add(xl);
            }

            // Curve polyline & fill
            List<FanCurvePoint> sorted = new List<FanCurvePoint>(points.Count);
            for (int i = 0; i < points.Count; i++)
                if (points[i] != null) sorted.Add(points[i]);
            sorted.Sort(delegate(FanCurvePoint a, FanCurvePoint b) { return a.TempC.CompareTo(b.TempC); });
            if (sorted.Count < 2) return;

            PointCollection linePts = new PointCollection();
            PointCollection areaPts = new PointCollection();
            double firstX = padL;
            double lastX = padL + plotW;
            for (int i = 0; i < sorted.Count; i++)
            {
                double tx = Math.Max(minT, Math.Min(maxT, (double)sorted[i].TempC));
                double ty = Math.Max(0.0, Math.Min(100.0, (double)sorted[i].DutyPct));
                double x = padL + ((tx - minT) / (maxT - minT)) * plotW;
                double y = padT + (1.0 - ty / 100.0) * plotH;
                if (i == 0)
                {
                    firstX = x;
                    areaPts.Add(new Point(firstX, padT + plotH));
                }
                Point p = new Point(x, y);
                linePts.Add(p);
                areaPts.Add(p);
                lastX = x;
            }
            if (sorted[sorted.Count - 1].TempC < maxT)
            {
                double endY = padT + (1.0 - Math.Max(0.0, Math.Min(100.0, (double)sorted[sorted.Count - 1].DutyPct)) / 100.0) * plotH;
                Point endP = new Point(padL + plotW, endY);
                linePts.Add(endP);
                areaPts.Add(endP);
                lastX = endP.X;
            }
            areaPts.Add(new Point(lastX, padT + plotH));

            LinearGradientBrush fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(48, curveColor.R, curveColor.G, curveColor.B), 0.0));
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, curveColor.R, curveColor.G, curveColor.B), 1.0));
            canvas.Children.Add(new Polygon { Points = areaPts, Fill = fill });
            canvas.Children.Add(new Polyline
            {
                Points = linePts,
                Stroke = new SolidColorBrush(curveColor),
                StrokeThickness = 1.9,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });

            for (int i = 0; i < linePts.Count; i++)
            {
                Ellipse nd = new Ellipse
                {
                    Width = 5, Height = 5,
                    Fill = badgeBg,
                    Stroke = new SolidColorBrush(curveColor),
                    StrokeThickness = 1.5
                };
                Canvas.SetLeft(nd, linePts[i].X - 2.5);
                Canvas.SetTop(nd, linePts[i].Y - 2.5);
                canvas.Children.Add(nd);
            }

            // Live operating point projection & badge
            if (liveTempC > 0 && !double.IsNaN(liveTempC) && !double.IsInfinity(liveTempC))
            {
                double clampedT = Math.Max(minT, Math.Min(maxT, liveTempC));
                double duty = InterpolateDuty(sorted, clampedT);
                double lx = padL + ((clampedT - minT) / (maxT - minT)) * plotW;
                double ly = padT + (1.0 - duty / 100.0) * plotH;

                Line vx = new Line
                {
                    X1 = lx, Y1 = ly, X2 = lx, Y2 = padT + plotH,
                    Stroke = new SolidColorBrush(Color.FromArgb(140, liveColor.R, liveColor.G, liveColor.B)),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2.5, 2.5 }
                };
                Line hx = new Line
                {
                    X1 = padL, Y1 = ly, X2 = lx, Y2 = ly,
                    Stroke = new SolidColorBrush(Color.FromArgb(120, liveColor.R, liveColor.G, liveColor.B)),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2.5, 2.5 }
                };
                canvas.Children.Add(vx);
                canvas.Children.Add(hx);

                Ellipse halo = new Ellipse
                {
                    Width = 11, Height = 11,
                    Fill = new SolidColorBrush(Color.FromArgb(56, liveColor.R, liveColor.G, liveColor.B))
                };
                Canvas.SetLeft(halo, lx - 5.5);
                Canvas.SetTop(halo, ly - 5.5);
                canvas.Children.Add(halo);

                Ellipse liveDot = new Ellipse
                {
                    Width = 6.5, Height = 6.5,
                    Fill = badgeBg,
                    Stroke = new SolidColorBrush(liveColor),
                    StrokeThickness = 2
                };
                Canvas.SetLeft(liveDot, lx - 3.25);
                Canvas.SetTop(liveDot, ly - 3.25);
                canvas.Children.Add(liveDot);

                string badgeText = string.Format("{0:F0}°C · {1:F0}%", Math.Round(liveTempC), Math.Round(duty));
                Border badge = new Border
                {
                    Background = badgeBg,
                    BorderBrush = new SolidColorBrush(Color.FromArgb(120, liveColor.R, liveColor.G, liveColor.B)),
                    BorderThickness = new Thickness(0.9),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(5, 1, 5, 1),
                    Child = new TextBlock
                    {
                        Text = badgeText,
                        FontSize = 9.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = new SolidColorBrush(liveColor)
                    }
                };
                double bx = (lx > padL + plotW * 0.55) ? Math.Max(padL + 4, lx - 72) : Math.Min(padL + plotW - 68, lx + 8);
                double by = Math.Max(1, ly - 22);
                Canvas.SetLeft(badge, bx);
                Canvas.SetTop(badge, by);
                canvas.Children.Add(badge);
            }
        }

        private static double InterpolateDuty(List<FanCurvePoint> sorted, double tempC)
        {
            if (tempC <= sorted[0].TempC) return sorted[0].DutyPct;
            if (tempC >= sorted[sorted.Count - 1].TempC) return sorted[sorted.Count - 1].DutyPct;
            for (int i = 0; i < sorted.Count - 1; i++)
            {
                FanCurvePoint a = sorted[i];
                FanCurvePoint b = sorted[i + 1];
                if (tempC >= a.TempC && tempC <= b.TempC)
                {
                    int span = b.TempC - a.TempC;
                    if (span <= 0) return b.DutyPct;
                    return a.DutyPct + (b.DutyPct - a.DutyPct) * ((tempC - a.TempC) / (double)span);
                }
            }
            return sorted[sorted.Count - 1].DutyPct;
        }

        /// <summary>
        /// 智能自适应供电功率动态图（绝不画死板平直线）：
        /// 1. 60s 内同时有输入(+W)与输出(-W) -> 0W 居中双向图（上绿输入 / 下琥珀输出），带正负量程标注与柔和面积填充；
        /// 2. 充电态 -> 0..Max 紧致量程，绿实线填充=电池输入(+W) + 蓝虚线=CPU 功耗(W)；
        /// 3. 放电态 -> 0..Max 紧致量程，琥珀实线填充=电池输出/整机耗电(W) + 蓝虚线=CPU 功耗(W)；
        /// 4. 插电未充放电(电池=0W) -> 紧致缩放绘制 CPU 实时功耗动态曲线（不画死平 0W 线）。
        /// 返回 true 表示当前处于双向输入/输出混合模式（调用方据此同步图例）。
        /// </summary>
        public static bool DrawPowerDynamicsChart(
            Canvas canvas,
            double[] netBatW,
            double[] cpuPkgW,
            PowerFlowKind flowKind,
            Color chargeColor,
            Color dischargeColor,
            Color cpuColor,
            Brush zeroLineBrush,
            Brush refLabelBrush,
            double fallbackWidth,
            double fallbackHeight,
            out double peakPosW,
            out double peakNegW)
        {
            peakPosW = 0;
            peakNegW = 0;
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 10 ? canvas.ActualWidth : fallbackWidth;
            double h = canvas.ActualHeight > 10 ? canvas.ActualHeight : fallbackHeight;
            if (w <= 4 || h <= 4) return false;

            bool hasPos = false, hasNeg = false;
            double maxPos = 0, maxNeg = 0;
            if (netBatW != null)
            {
                for (int i = 0; i < netBatW.Length; i++)
                {
                    double v = netBatW[i];
                    if (double.IsNaN(v)) continue;
                    if (v > 0.35) { hasPos = true; if (v > maxPos) maxPos = v; }
                    else if (v < -0.35) { hasNeg = true; if (-v > maxNeg) maxNeg = -v; }
                }
            }
            peakPosW = maxPos;
            peakNegW = maxNeg;

            // 模式 1：60 秒内出现插拔切换（同时包含充电输入与放电输出）-> 双向 0W 居中图
            if (hasPos && hasNeg)
            {
                DrawBidirectionalWithScale(canvas, netBatW, chargeColor, dischargeColor, zeroLineBrush, refLabelBrush, w, h, Math.Max(maxPos, maxNeg));
                return true;
            }

            // 模式 2：充电输入（绿=电池输入，蓝虚线=CPU 功耗）
            if (flowKind == PowerFlowKind.AcCharging || hasPos)
            {
                double[] mag = ExtractMagnitude(netBatW, true);
                DrawDualSparkline(canvas, mag, chargeColor, cpuPkgW, cpuColor, 10.0, w, h, " W", refLabelBrush, true);
                return false;
            }

            // 模式 3：放电输出（琥珀=电池输出/整机，蓝虚线=CPU 功耗）
            if (flowKind == PowerFlowKind.DcDischarging || hasNeg)
            {
                double[] mag = ExtractMagnitude(netBatW, false);
                DrawDualSparkline(canvas, mag, dischargeColor, cpuPkgW, cpuColor, 10.0, w, h, " W", refLabelBrush, true);
                return false;
            }

            // 模式 4：插电未充放电（电池=0W）-> 紧致动态量程绘制 CPU 实时功耗，避免死平直线
            double minC = double.MaxValue, maxC = 0;
            if (cpuPkgW != null)
            {
                for (int i = 0; i < cpuPkgW.Length; i++)
                {
                    double v = cpuPkgW[i];
                    if (double.IsNaN(v)) continue;
                    if (v < minC) minC = v;
                    if (v > maxC) maxC = v;
                }
            }
            if (maxC <= 0.1) { minC = 0; maxC = 15; }
            double lo = (minC > 5.0) ? Math.Floor(minC * 0.55) : 0.0;
            double hi = Math.Max(lo + 8.0, Math.Ceiling(maxC * 1.28));

            if (refLabelBrush != null && h >= 42)
                AddScaleLabel(canvas, FormatScaleVal(hi, " W"), 2, 0, refLabelBrush, 0.72);
            if (!HasValidPoint(cpuPkgW))
            {
                AddBaseline(canvas, w, h * 0.5, zeroLineBrush);
                return false;
            }
            PlotSeries(canvas, cpuPkgW, cpuColor, lo, hi, w, h, true, false, 1.6);
            return false;
        }

        private static bool HasValidPoint(double[] data)
        {
            if (data == null) return false;
            for (int i = 0; i < data.Length; i++)
                if (!double.IsNaN(data[i])) return true;
            return false;
        }

        private static void AddBaseline(Canvas canvas, double w, double y, Brush brush)
        {
            if (brush == null) return;
            double ry = Math.Round(y) + 0.5;
            canvas.Children.Add(new Line
            {
                X1 = 0, Y1 = ry, X2 = w, Y2 = ry,
                Stroke = brush, StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            });
        }

        private static double[] ExtractMagnitude(double[] signedData, bool positiveOnly)
        {
            if (signedData == null) return new double[0];
            double[] res = new double[signedData.Length];
            for (int i = 0; i < signedData.Length; i++)
            {
                double v = signedData[i];
                if (double.IsNaN(v)) { res[i] = double.NaN; continue; }
                res[i] = positiveOnly ? Math.Max(0, v) : Math.Max(0, -v);
            }
            return res;
        }

        private static void DrawBidirectionalWithScale(
            Canvas canvas, double[] data, Color posColor, Color negColor,
            Brush zeroLineBrush, Brush refLabelBrush, double w, double h, double peakAbs)
        {
            double midY = Math.Round(h / 2.0) + 0.5;
            canvas.Children.Add(new Line
            {
                X1 = 0, Y1 = midY, X2 = w, Y2 = midY,
                Stroke = zeroLineBrush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 3, 3 }
            });

            double absMax = Math.Max(10.0, Math.Ceiling(peakAbs * 1.38));
            if (refLabelBrush != null && h >= 42)
            {
                AddScaleLabel(canvas, string.Format("+{0:F0} W", absMax), 2, 0, refLabelBrush, 0.72);
                AddScaleLabel(canvas, "0 W", 2, Math.Max(12, midY - 12), refLabelBrush, 0.55);
                AddScaleLabel(canvas, string.Format("-{0:F0} W", absMax), 2, h - 13, refLabelBrush, 0.72);
            }

            int n = data.Length;
            double halfH = Math.Max(4.0, (h / 2.0) - 6.0);
            Point? prev = null, last = null;
            double prevVal = 0, lastVal = 0;

            SolidColorBrush posFill = new SolidColorBrush(Color.FromArgb(26, posColor.R, posColor.G, posColor.B));
            SolidColorBrush negFill = new SolidColorBrush(Color.FromArgb(26, negColor.R, negColor.G, negColor.B));

            for (int i = 0; i < n; i++)
            {
                double v = data[i];
                if (double.IsNaN(v)) { prev = null; continue; }
                double x = (n == 1) ? w - 4 : (i * (w - 4.0) / (n - 1));
                double y = midY - (v / absMax) * halfH;
                Point cur = new Point(x, y);

                if (prev.HasValue)
                {
                    bool crossesZero = (prevVal > 0 && v < 0) || (prevVal < 0 && v > 0);
                    if (crossesZero)
                    {
                        double ratio = Math.Abs(prevVal) / (Math.Abs(prevVal) + Math.Abs(v));
                        Point cross = new Point(prev.Value.X + (cur.X - prev.Value.X) * ratio, midY);
                        DrawBidirSegment(canvas, prev.Value, cross, midY, prevVal >= 0 ? posColor : negColor, prevVal >= 0 ? posFill : negFill);
                        DrawBidirSegment(canvas, cross, cur, midY, v >= 0 ? posColor : negColor, v >= 0 ? posFill : negFill);
                    }
                    else
                    {
                        bool isPos = (v > 0) || (v == 0 && prevVal >= 0);
                        DrawBidirSegment(canvas, prev.Value, cur, midY, isPos ? posColor : negColor, isPos ? posFill : negFill);
                    }
                }
                prev = cur;
                prevVal = v;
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

        private static void DrawBidirSegment(Canvas canvas, Point a, Point b, double midY, Color strokeColor, Brush fillBrush)
        {
            if (Math.Abs(a.Y - midY) > 0.3 || Math.Abs(b.Y - midY) > 0.3)
            {
                Polygon poly = new Polygon { Fill = fillBrush };
                poly.Points = new PointCollection { new Point(a.X, midY), a, b, new Point(b.X, midY) };
                canvas.Children.Add(poly);
            }
            canvas.Children.Add(new Line
            {
                X1 = a.X, Y1 = a.Y,
                X2 = b.X, Y2 = b.Y,
                Stroke = new SolidColorBrush(strokeColor),
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
        }

        private static void PlotSeries(Canvas canvas, double[] data, Color strokeColor, double lo, double hi, double w, double h, bool withFill, bool dashed, double thickness, int headGlowTier = -1)
        {
            if (data == null || data.Length == 0) return;
            double padY = 5.0;
            double usableH = Math.Max(4.0, h - padY * 2.0);
            int n = data.Length;

            PointCollection linePts = new PointCollection();
            PointCollection areaPts = new PointCollection();
            Point? firstPt = null, lastPt = null;

            for (int i = 0; i < n; i++)
            {
                double v = data[i];
                if (double.IsNaN(v)) continue;
                double clamped = Math.Max(lo, Math.Min(hi, v));
                double x = (n == 1) ? w - 6 : (i * (w - 6.0) / (n - 1));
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

            if (linePts.Count >= 2)
            {
                if (withFill)
                {
                    areaPts.Add(new Point(lastPt.Value.X, h));
                    byte topA = (headGlowTier == 2) ? (byte)54 : (headGlowTier == 0 ? (byte)26 : (byte)36);
                    LinearGradientBrush fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                    fill.GradientStops.Add(new GradientStop(Color.FromArgb(topA, strokeColor.R, strokeColor.G, strokeColor.B), 0.0));
                    fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, strokeColor.R, strokeColor.G, strokeColor.B), 1.0));
                    canvas.Children.Add(new Polygon { Points = areaPts, Fill = fill });
                }

                Polyline pl = new Polyline
                {
                    Points = linePts,
                    Stroke = new SolidColorBrush(dashed ? Color.FromArgb(200, strokeColor.R, strokeColor.G, strokeColor.B) : strokeColor),
                    StrokeThickness = thickness,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                if (dashed) pl.StrokeDashArray = new DoubleCollection { 3, 2 };
                canvas.Children.Add(pl);
            }

            if (withFill)
            {
                if (headGlowTier >= 0)
                {
                    double haloSz = (headGlowTier == 2) ? 13.0 : (headGlowTier == 1 ? 10.5 : 9.0);
                    byte haloA = (headGlowTier == 2) ? (byte)78 : (headGlowTier == 1 ? (byte)52 : (byte)38);
                    Ellipse halo = new Ellipse
                    {
                        Width = haloSz, Height = haloSz,
                        Fill = new SolidColorBrush(Color.FromArgb(haloA, strokeColor.R, strokeColor.G, strokeColor.B))
                    };
                    Canvas.SetLeft(halo, lastPt.Value.X - haloSz / 2.0);
                    Canvas.SetTop(halo, lastPt.Value.Y - haloSz / 2.0);
                    canvas.Children.Add(halo);
                }

                double dotSz = (headGlowTier == 2) ? 6.0 : 5.0;
                Ellipse dot = new Ellipse { Width = dotSz, Height = dotSz, Fill = new SolidColorBrush(strokeColor) };
                Canvas.SetLeft(dot, lastPt.Value.X - dotSz / 2.0);
                Canvas.SetTop(dot, lastPt.Value.Y - dotSz / 2.0);
                canvas.Children.Add(dot);
            }
        }

        /// <summary>散热热源排行横向条形图：最多 8 个传感器，按温度分色（<60℃ 中性、60–79℃ 琥珀、>=80℃ 红），支持切换入场交错动画。</summary>
        public static void RenderHeatBars(StackPanel host, List<ThermalSensorItem> items, Brush coolBar, Brush warmBar, Brush hotBar, Brush trackBg, Brush textPrimary, Brush textMuted, bool animateBars = false)
        {
            host.Children.Clear();
            if (items == null || items.Count == 0) return;

            items.Sort(delegate(ThermalSensorItem a, ThermalSensorItem b) { return b.TempC.CompareTo(a.TempC); });

            int maxCount = Math.Min(items.Count, 8);
            for (int i = 0; i < maxCount; i++)
            {
                ThermalSensorItem it = items[i];
                bool hot = it.TempC >= 80;
                bool warm = it.TempC >= 60 && !hot;
                Brush barBrush = hot ? hotBar : (warm ? warmBar : coolBar);
                double ratio = Math.Max(0.06, Math.Min(1.0, (it.TempC - 20.0) / 80.0));

                Grid row = new Grid { Height = 16, Margin = new Thickness(0, i == 0 ? 0 : 1, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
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

                if (animateBars)
                    FluentAnim.ScaleBarX(fill, true, 300, i * 24);

                Grid.SetColumn(barHost, 1);
                row.Children.Add(barHost);

                TextBlock val = new TextBlock
                {
                    Text = it.TempC + " ℃",
                    FontSize = 11,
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
