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
        public ThermalSensorItem(string label, int tempC) { Label = label; TempC = tempC; }
    }

    /// <summary>
    /// MagicHub 矢量图表绘制器（Quiet Fluent 性能红线版）：
    /// - 全部曲线与面积填充一律使用 StreamGeometry + Freeze()，严禁 BlurEffect / DropShadowEffect
    /// - 支持实时折线、双曲线、双向供电图、风扇曲线画布、M600 迷你风扇曲线、热源排行
    /// </summary>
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

        private static SolidColorBrush FrozenBrush(Color c)
        {
            SolidColorBrush b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static LinearGradientBrush FrozenVerticalFill(Color c, byte topAlpha)
        {
            LinearGradientBrush lg = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(topAlpha, c.R, c.G, c.B), 0.0));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1.0));
            lg.Freeze();
            return lg;
        }

        private static StreamGeometry BuildPolylineGeometry(List<Point> pts, bool closedToBottom, double bottomY)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                if (closedToBottom)
                {
                    ctx.BeginFigure(new Point(pts[0].X, bottomY), true, true);
                    ctx.LineTo(pts[0], true, false);
                    for (int i = 1; i < pts.Count; i++)
                        ctx.LineTo(pts[i], true, false);
                    ctx.LineTo(new Point(pts[pts.Count - 1].X, bottomY), true, false);
                }
                else
                {
                    ctx.BeginFigure(pts[0], false, false);
                    for (int i = 1; i < pts.Count; i++)
                        ctx.LineTo(pts[i], true, true);
                }
            }
            geo.Freeze();
            return geo;
        }

        private static void ComputeDynamicBounds(double[] a, double[] b, double hardMin, double minSpan, out double lo, out double hi)
        {
            double dMin = double.MaxValue;
            double dMax = double.MinValue;
            if (a != null)
            {
                for (int i = 0; i < a.Length; i++)
                {
                    double v = a[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (v < dMin) dMin = v;
                    if (v > dMax) dMax = v;
                }
            }
            if (b != null)
            {
                for (int i = 0; i < b.Length; i++)
                {
                    double v = b[i];
                    if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (v < dMin) dMin = v;
                    if (v > dMax) dMax = v;
                }
            }
            if (dMin > dMax)
            {
                lo = hardMin;
                hi = hardMin + Math.Max(1.0, minSpan);
                return;
            }

            double spread = dMax - dMin;
            double targetSpan = Math.Max(minSpan, spread * 1.38);
            double mid = (dMin + dMax) * 0.5;
            lo = mid - targetSpan * 0.5;
            hi = mid + targetSpan * 0.5;
            if (lo < hardMin)
            {
                lo = hardMin;
                hi = Math.Max(dMax + targetSpan * 0.14, hardMin + targetSpan);
            }
            if (hi <= lo) hi = lo + 1.0;
        }

        public static void DrawSparkline(Canvas canvas, double[] data, Color strokeColor, double minVal, double maxVal, bool autoScale, double fallbackWidth, double fallbackHeight, string refUnit = null, Brush refLabelBrush = null, double strokeThickness = 1.6, int headGlowTier = -1)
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
                double minSpan = (peak > 0 && peak < 15.0) ? Math.Max(1.2, peak * 0.35) : Math.Max(4.0, (maxVal - minVal) * 0.14);
                ComputeDynamicBounds(data, null, minVal, minSpan, out lo, out hi);
            }
            if (hi <= lo) hi = lo + 1.0;

            if (refLabelBrush != null && h >= 44)
                AddScaleLabel(canvas, FormatScaleVal(hi, refUnit), Math.Max(2, w - 42), 0, refLabelBrush, 0.65);

            PlotSeries(canvas, data, strokeColor, lo, hi, w, h, true, false, strokeThickness, headGlowTier);
        }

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
            if (refLabelBrush != null && h >= 38)
                AddScaleLabel(canvas, FormatScaleVal(hi, refUnit), 2, 0, refLabelBrush, 0.72);

            if (secondary != null && secondary.Length > 0)
                PlotSeries(canvas, secondary, secondaryColor, 0, hi, w, h, false, secondaryDashed, 1.3);
            if (primary != null && primary.Length > 0)
                PlotSeries(canvas, primary, primaryColor, 0, hi, w, h, true, false, 1.6);
        }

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
                double minSpan = Math.Max(6.0, (maxVal - minVal) * 0.12);
                ComputeDynamicBounds(seriesA, seriesB, minVal, minSpan, out lo, out hi);
            }
            if (hi <= lo) hi = lo + 1.0;

            if (refLabelBrush != null && h >= 44)
                AddScaleLabel(canvas, FormatScaleVal(hi, refUnit), Math.Max(2, w - 44), 0, refLabelBrush, 0.65);

            if (seriesB != null && seriesB.Length > 0)
                PlotSeries(canvas, seriesB, colorB, lo, hi, w, h, true, false, 1.5);
            if (seriesA != null && seriesA.Length > 0)
                PlotSeries(canvas, seriesA, colorA, lo, hi, w, h, true, false, 1.7);
        }

        /// <summary>M600 控制页紧凑 44px 迷你风扇曲线（StreamGeometry + 实时工作点）。</summary>
        public static void DrawMiniFanCurve(
            Canvas canvas,
            List<FanCurvePoint> points,
            double liveTempC,
            Color curveColor,
            Color liveColor,
            Brush gridBrush,
            double fallbackWidth,
            double fallbackHeight)
        {
            canvas.Children.Clear();
            double w = canvas.ActualWidth > 20 ? canvas.ActualWidth : fallbackWidth;
            double h = canvas.ActualHeight > 16 ? canvas.ActualHeight : fallbackHeight;
            if (points == null || points.Count < 2) return;

            List<FanCurvePoint> sorted = new List<FanCurvePoint>(points.Count);
            for (int i = 0; i < points.Count; i++)
                if (points[i] != null) sorted.Add(points[i]);
            sorted.Sort(delegate(FanCurvePoint a, FanCurvePoint b) { return a.TempC.CompareTo(b.TempC); });
            if (sorted.Count < 2) return;

            const double minT = 30.0;
            const double maxT = 100.0;
            double padY = 4.0;
            double plotH = Math.Max(8.0, h - padY * 2.0);

            if (gridBrush != null)
            {
                double midY = Math.Round(padY + plotH * 0.5) + 0.5;
                canvas.Children.Add(new Line
                {
                    X1 = 0, Y1 = midY, X2 = w, Y2 = midY,
                    Stroke = gridBrush, StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2, 3 },
                    IsHitTestVisible = false
                });
            }

            List<Point> pts = new List<Point>(sorted.Count + 1);
            for (int i = 0; i < sorted.Count; i++)
            {
                double tx = Math.Max(minT, Math.Min(maxT, (double)sorted[i].TempC));
                double ty = Math.Max(0.0, Math.Min(100.0, (double)sorted[i].DutyPct));
                double x = ((tx - minT) / (maxT - minT)) * w;
                double y = padY + (1.0 - ty / 100.0) * plotH;
                pts.Add(new Point(x, y));
            }
            if (sorted[sorted.Count - 1].TempC < maxT)
            {
                double endY = padY + (1.0 - Math.Max(0.0, Math.Min(100.0, (double)sorted[sorted.Count - 1].DutyPct)) / 100.0) * plotH;
                pts.Add(new Point(w, endY));
            }

            canvas.Children.Add(new Path
            {
                Data = BuildPolylineGeometry(pts, true, h),
                Fill = FrozenVerticalFill(curveColor, 44),
                IsHitTestVisible = false
            });
            canvas.Children.Add(new Path
            {
                Data = BuildPolylineGeometry(pts, false, h),
                Stroke = FrozenBrush(curveColor),
                StrokeThickness = 1.6,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            });

            if (liveTempC > 0 && !double.IsNaN(liveTempC) && !double.IsInfinity(liveTempC))
            {
                double clampedT = Math.Max(minT, Math.Min(maxT, liveTempC));
                double duty = InterpolateDuty(sorted, clampedT);
                double lx = ((clampedT - minT) / (maxT - minT)) * w;
                double ly = padY + (1.0 - duty / 100.0) * plotH;

                canvas.Children.Add(new Line
                {
                    X1 = lx, Y1 = ly, X2 = lx, Y2 = h,
                    Stroke = FrozenBrush(Color.FromArgb(140, liveColor.R, liveColor.G, liveColor.B)),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2, 2 },
                    IsHitTestVisible = false
                });
                Ellipse dot = new Ellipse
                {
                    Width = 7, Height = 7,
                    Fill = FrozenBrush(liveColor),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(dot, lx - 3.5);
                Canvas.SetTop(dot, ly - 3.5);
                canvas.Children.Add(dot);
            }
        }

        /// <summary>风扇温控曲线图（30°C..100°C × 0%..100%，StreamGeometry + Freeze）。</summary>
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

            double padL = 30.0;
            double padR = 10.0;
            double padT = 12.0;
            double padB = 18.0;
            double plotW = Math.Max(40.0, w - padL - padR);
            double plotH = Math.Max(30.0, h - padT - padB);

            const double minT = 30.0;
            const double maxT = 100.0;

            double[] yTicks = new double[] { 0, 50, 100 };
            for (int i = 0; i < yTicks.Length; i++)
            {
                double y = Math.Round(padT + (1.0 - yTicks[i] / 100.0) * plotH) + 0.5;
                Line ln = new Line
                {
                    X1 = padL, Y1 = y, X2 = padL + plotW, Y2 = y,
                    Stroke = gridBrush, StrokeThickness = 1, Opacity = (i == 0 ? 0.9 : 0.55),
                    IsHitTestVisible = false
                };
                if (i == 1) ln.StrokeDashArray = new DoubleCollection { 3, 3 };
                canvas.Children.Add(ln);

                TextBlock yl = new TextBlock
                {
                    Text = ((int)yTicks[i]).ToString() + "%",
                    FontSize = 10,
                    Foreground = labelBrush,
                    IsHitTestVisible = false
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
                        Stroke = gridBrush, StrokeThickness = 1, Opacity = 0.35,
                        IsHitTestVisible = false
                    });
                }
                TextBlock xl = new TextBlock
                {
                    Text = ((int)xTicks[i]).ToString() + "°",
                    FontSize = 10,
                    Foreground = labelBrush,
                    IsHitTestVisible = false
                };
                Typography.SetNumeralAlignment(xl, FontNumeralAlignment.Tabular);
                double xOff = (i == xTicks.Length - 1) ? (x - 22) : ((i == 0) ? x : (x - 8));
                Canvas.SetLeft(xl, xOff);
                Canvas.SetTop(xl, padT + plotH + 3);
                canvas.Children.Add(xl);
            }

            List<FanCurvePoint> sorted = new List<FanCurvePoint>(points.Count);
            for (int i = 0; i < points.Count; i++)
                if (points[i] != null) sorted.Add(points[i]);
            sorted.Sort(delegate(FanCurvePoint a, FanCurvePoint b) { return a.TempC.CompareTo(b.TempC); });
            if (sorted.Count < 2) return;

            List<Point> pts = new List<Point>(sorted.Count + 1);
            for (int i = 0; i < sorted.Count; i++)
            {
                double tx = Math.Max(minT, Math.Min(maxT, (double)sorted[i].TempC));
                double ty = Math.Max(0.0, Math.Min(100.0, (double)sorted[i].DutyPct));
                double x = padL + ((tx - minT) / (maxT - minT)) * plotW;
                double y = padT + (1.0 - ty / 100.0) * plotH;
                pts.Add(new Point(x, y));
            }
            if (sorted[sorted.Count - 1].TempC < maxT)
            {
                double endY = padT + (1.0 - Math.Max(0.0, Math.Min(100.0, (double)sorted[sorted.Count - 1].DutyPct)) / 100.0) * plotH;
                pts.Add(new Point(padL + plotW, endY));
            }

            canvas.Children.Add(new Path
            {
                Data = BuildPolylineGeometry(pts, true, padT + plotH),
                Fill = FrozenVerticalFill(curveColor, 46),
                IsHitTestVisible = false
            });
            canvas.Children.Add(new Path
            {
                Data = BuildPolylineGeometry(pts, false, padT + plotH),
                Stroke = FrozenBrush(curveColor),
                StrokeThickness = 2.0,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            });

            if (liveTempC > 0 && !double.IsNaN(liveTempC) && !double.IsInfinity(liveTempC))
            {
                double clampedT = Math.Max(minT, Math.Min(maxT, liveTempC));
                double duty = InterpolateDuty(sorted, clampedT);
                double lx = padL + ((clampedT - minT) / (maxT - minT)) * plotW;
                double ly = padT + (1.0 - duty / 100.0) * plotH;

                canvas.Children.Add(new Line
                {
                    X1 = lx, Y1 = ly, X2 = lx, Y2 = padT + plotH,
                    Stroke = FrozenBrush(Color.FromArgb(165, liveColor.R, liveColor.G, liveColor.B)),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2.5, 2.5 },
                    IsHitTestVisible = false
                });

                Ellipse halo = new Ellipse
                {
                    Width = 12, Height = 12,
                    Fill = FrozenBrush(Color.FromArgb(56, liveColor.R, liveColor.G, liveColor.B)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(halo, lx - 6);
                Canvas.SetTop(halo, ly - 6);
                canvas.Children.Add(halo);

                Ellipse liveDot = new Ellipse
                {
                    Width = 7, Height = 7,
                    Fill = FrozenBrush(liveColor),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(liveDot, lx - 3.5);
                Canvas.SetTop(liveDot, ly - 3.5);
                canvas.Children.Add(liveDot);

                if (badgeBg != null && h >= 100)
                {
                    TextBlock bTxt = new TextBlock
                    {
                        Text = string.Format("{0:F0}°C · {1:F0}%", Math.Round(liveTempC), Math.Round(duty)),
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = FrozenBrush(liveColor)
                    };
                    Typography.SetNumeralAlignment(bTxt, FontNumeralAlignment.Tabular);
                    Border badge = new Border
                    {
                        Background = badgeBg,
                        BorderBrush = FrozenBrush(Color.FromArgb(120, liveColor.R, liveColor.G, liveColor.B)),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(5, 1, 5, 1),
                        IsHitTestVisible = false,
                        Child = bTxt
                    };
                    double bx = (lx > padL + plotW * 0.58) ? Math.Max(padL + 2, lx - 78) : Math.Min(padL + plotW - 76, lx + 8);
                    double by = Math.Max(0, ly - 24);
                    Canvas.SetLeft(badge, bx);
                    Canvas.SetTop(badge, by);
                    canvas.Children.Add(badge);
                }
            }
        }

        public static double InterpolateDuty(List<FanCurvePoint> sorted, double tempC)
        {
            if (sorted == null || sorted.Count == 0) return 0;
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

            if (hasPos && hasNeg)
            {
                DrawBidirectionalWithScale(canvas, netBatW, chargeColor, dischargeColor, zeroLineBrush, refLabelBrush, w, h, Math.Max(maxPos, maxNeg));
                return true;
            }

            if (flowKind == PowerFlowKind.AcCharging || hasPos)
            {
                double[] mag = ExtractMagnitude(netBatW, true);
                DrawDualSparkline(canvas, mag, chargeColor, cpuPkgW, cpuColor, 10.0, w, h, " W", refLabelBrush, true);
                return false;
            }

            if (flowKind == PowerFlowKind.DcDischarging || hasNeg)
            {
                double[] mag = ExtractMagnitude(netBatW, false);
                DrawDualSparkline(canvas, mag, dischargeColor, cpuPkgW, cpuColor, 10.0, w, h, " W", refLabelBrush, true);
                return false;
            }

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

            if (refLabelBrush != null && h >= 38)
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
                StrokeDashArray = new DoubleCollection { 3, 3 },
                IsHitTestVisible = false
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
                StrokeDashArray = new DoubleCollection { 3, 3 },
                IsHitTestVisible = false
            });

            double absMax = Math.Max(10.0, Math.Ceiling(peakAbs * 1.38));
            if (refLabelBrush != null && h >= 38)
            {
                AddScaleLabel(canvas, string.Format("+{0:F0} W", absMax), 2, 0, refLabelBrush, 0.72);
                AddScaleLabel(canvas, "0 W", 2, Math.Max(12, midY - 12), refLabelBrush, 0.55);
                AddScaleLabel(canvas, string.Format("-{0:F0} W", absMax), 2, h - 13, refLabelBrush, 0.72);
            }

            int n = data.Length;
            double halfH = Math.Max(4.0, (h / 2.0) - 6.0);
            Point? prev = null, last = null;
            double prevVal = 0, lastVal = 0;

            SolidColorBrush posFill = FrozenBrush(Color.FromArgb(26, posColor.R, posColor.G, posColor.B));
            SolidColorBrush negFill = FrozenBrush(Color.FromArgb(26, negColor.R, negColor.G, negColor.B));
            SolidColorBrush posStroke = FrozenBrush(posColor);
            SolidColorBrush negStroke = FrozenBrush(negColor);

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
                        DrawBidirSegment(canvas, prev.Value, cross, midY, prevVal >= 0 ? posStroke : negStroke, prevVal >= 0 ? posFill : negFill);
                        DrawBidirSegment(canvas, cross, cur, midY, v >= 0 ? posStroke : negStroke, v >= 0 ? posFill : negFill);
                    }
                    else
                    {
                        bool isPos = (v > 0) || (v == 0 && prevVal >= 0);
                        DrawBidirSegment(canvas, prev.Value, cur, midY, isPos ? posStroke : negStroke, isPos ? posFill : negFill);
                    }
                }
                prev = cur;
                prevVal = v;
                last = cur;
                lastVal = v;
            }

            if (last.HasValue)
            {
                Ellipse dot = new Ellipse { Width = 5, Height = 5, Fill = (lastVal >= 0) ? posStroke : negStroke, IsHitTestVisible = false };
                Canvas.SetLeft(dot, last.Value.X - 2.5);
                Canvas.SetTop(dot, last.Value.Y - 2.5);
                canvas.Children.Add(dot);
            }
        }

        private static void DrawBidirSegment(Canvas canvas, Point a, Point b, double midY, Brush strokeBrush, Brush fillBrush)
        {
            if (Math.Abs(a.Y - midY) > 0.3 || Math.Abs(b.Y - midY) > 0.3)
            {
                StreamGeometry fg = new StreamGeometry();
                using (StreamGeometryContext ctx = fg.Open())
                {
                    ctx.BeginFigure(new Point(a.X, midY), true, true);
                    ctx.LineTo(a, true, false);
                    ctx.LineTo(b, true, false);
                    ctx.LineTo(new Point(b.X, midY), true, false);
                }
                fg.Freeze();
                canvas.Children.Add(new Path { Data = fg, Fill = fillBrush, IsHitTestVisible = false });
            }
            canvas.Children.Add(new Line
            {
                X1 = a.X, Y1 = a.Y,
                X2 = b.X, Y2 = b.Y,
                Stroke = strokeBrush,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            });
        }

        private static void PlotSeries(Canvas canvas, double[] data, Color strokeColor, double lo, double hi, double w, double h, bool withFill, bool dashed, double thickness, int headGlowTier = -1)
        {
            if (data == null || data.Length == 0) return;
            double padY = Math.Max(2.5, Math.Min(4.0, h * 0.16));
            double usableH = Math.Max(4.0, h - padY * 2.0);
            int n = data.Length;

            List<Point> pts = new List<Point>(n);
            for (int i = 0; i < n; i++)
            {
                double v = data[i];
                if (double.IsNaN(v)) continue;
                double clamped = Math.Max(lo, Math.Min(hi, v));
                double x = (n == 1) ? w - 4 : (i * (w - 4.0) / (n - 1));
                double y = padY + (1.0 - (clamped - lo) / (hi - lo)) * usableH;
                pts.Add(new Point(x, y));
            }

            if (pts.Count == 0) return;
            Point lastPt = pts[pts.Count - 1];

            if (pts.Count >= 2)
            {
                if (withFill)
                {
                    byte topA = (headGlowTier == 2) ? (byte)54 : (headGlowTier == 0 ? (byte)28 : (byte)38);
                    canvas.Children.Add(new Path
                    {
                        Data = BuildPolylineGeometry(pts, true, h),
                        Fill = FrozenVerticalFill(strokeColor, topA),
                        IsHitTestVisible = false
                    });
                }

                Path linePath = new Path
                {
                    Data = BuildPolylineGeometry(pts, false, h),
                    Stroke = FrozenBrush(dashed ? Color.FromArgb(200, strokeColor.R, strokeColor.G, strokeColor.B) : strokeColor),
                    StrokeThickness = thickness,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    IsHitTestVisible = false
                };
                if (dashed) linePath.StrokeDashArray = new DoubleCollection { 3, 2 };
                canvas.Children.Add(linePath);
            }

            if (withFill)
            {
                double dotSz = (headGlowTier == 2) ? 5.5 : 4.5;
                Ellipse dot = new Ellipse { Width = dotSz, Height = dotSz, Fill = FrozenBrush(strokeColor), IsHitTestVisible = false };
                Canvas.SetLeft(dot, lastPt.X - dotSz / 2.0);
                Canvas.SetTop(dot, lastPt.Y - dotSz / 2.0);
                canvas.Children.Add(dot);
            }
        }

        public static void RenderHeatBars(StackPanel host, List<ThermalSensorItem> items, Brush coolBar, Brush warmBar, Brush hotBar, Brush trackBg, Brush textPrimary, Brush textMuted, bool animateBars = false)
        {
            host.Children.Clear();
            if (items == null || items.Count == 0) return;

            items.Sort(delegate(ThermalSensorItem a, ThermalSensorItem b) { return b.TempC.CompareTo(a.TempC); });

            int maxCount = Math.Min(items.Count, 8);
            for (int i = 0; i < maxCount; i++)
            {
                ThermalSensorItem it = items[i];
                bool hot = it.TempC >= 85;
                bool warm = it.TempC >= 60 && !hot;
                Brush barBrush = hot ? hotBar : (warm ? warmBar : coolBar);
                double ratio = Math.Max(0.06, Math.Min(1.0, (it.TempC - 20.0) / 80.0));

                Grid row = new Grid { Height = 18, Margin = new Thickness(0, i == 0 ? 0 : 1, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

                TextBlock lbl = new TextBlock
                {
                    Text = it.Label,
                    FontSize = 12,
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
                    FluentAnim.ScaleBarX(fill, true, 180, i * 16);

                Grid.SetColumn(barHost, 1);
                row.Children.Add(barHost);

                TextBlock val = new TextBlock
                {
                    Text = it.TempC + " °C",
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
