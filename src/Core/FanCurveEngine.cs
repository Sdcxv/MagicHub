using System;
using System.Collections.Generic;

namespace HwCharge
{
    public enum FanPreset
    {
        Silent = 0,
        Normal = 1,
        Performance = 2,
        Custom = 3
    }

    public enum FanTempSourceMode
    {
        Cpu = 0,
        Gpu = 1,
        MaxCpuGpu = 2,
        SystemMax = 3
    }

    internal sealed class FanCurveConfig
    {
        public string ChannelId = "";
        public List<FanCurvePoint> Points = new List<FanCurvePoint>();
        public double EmaAlpha = 0.35;
        public double HysteresisC = 3.0;
        public double MaxStepUpPerSec = 8.0;
        public double MaxStepDownPerSec = 3.0;
        public int MinDutyPct = 20;
        public int EmergencyTempC = 95;
    }

    internal sealed class FanCurveChannelState
    {
        public double FilteredTempC;
        public double HysteresisTempC;
        public double LastEvalTempC;
        public double CurrentDutyPct;
        public bool EmergencyActive;
        public bool Initialized;

        public int Evaluate(double rawTempC, double dtSeconds, FanCurveConfig cfg, out bool isEmergency)
        {
            isEmergency = false;
            if (cfg == null)
            {
                return 50;
            }

            double dt = dtSeconds;
            if (double.IsNaN(dt) || double.IsInfinity(dt) || dt < 0.1) dt = 0.1;
            else if (dt > 5.0) dt = 5.0;

            double alpha = cfg.EmaAlpha;
            if (double.IsNaN(alpha) || alpha < 0.01) alpha = 0.01;
            else if (alpha > 1.0) alpha = 1.0;

            bool wasInitialized = Initialized;
            if (!Initialized)
            {
                FilteredTempC = rawTempC;
                HysteresisTempC = rawTempC;
                LastEvalTempC = rawTempC;
                Initialized = true;
            }
            else
            {
                FilteredTempC = alpha * rawTempC + (1.0 - alpha) * FilteredTempC;
            }

            if (rawTempC >= cfg.EmergencyTempC || FilteredTempC >= cfg.EmergencyTempC)
            {
                isEmergency = true;
                EmergencyActive = true;
                CurrentDutyPct = 100.0;
                HysteresisTempC = Math.Max(rawTempC, FilteredTempC);
                LastEvalTempC = HysteresisTempC;
                return 100;
            }

            EmergencyActive = false;

            if (wasInitialized)
            {
                // 将温度滞回与占空比降速斜率解耦：升温立刻跟随，降温超过滞回带后更新有效温度并持续平滑降速到位
                if (FilteredTempC >= HysteresisTempC)
                {
                    HysteresisTempC = FilteredTempC;
                }
                else if ((HysteresisTempC - FilteredTempC) >= cfg.HysteresisC)
                {
                    HysteresisTempC = FilteredTempC;
                }
                LastEvalTempC = HysteresisTempC;
            }

            double rawDuty = InterpolateCurve(cfg.Points, HysteresisTempC);
            if (rawDuty < 0.0) rawDuty = 0.0;
            else if (rawDuty > 100.0) rawDuty = 100.0;

            double targetDuty = rawDuty;
            if (targetDuty > 0.0 && rawDuty < cfg.MinDutyPct)
            {
                targetDuty = Math.Min(100.0, Math.Max(0.0, (double)cfg.MinDutyPct));
            }

            if (!wasInitialized)
            {
                CurrentDutyPct = targetDuty;
            }
            else
            {
                double maxUp = Math.Max(0.0, cfg.MaxStepUpPerSec) * dt;
                double maxDown = Math.Max(0.0, cfg.MaxStepDownPerSec) * dt;
                if (targetDuty > CurrentDutyPct + maxUp)
                {
                    CurrentDutyPct += maxUp;
                }
                else if (targetDuty < CurrentDutyPct - maxDown)
                {
                    CurrentDutyPct -= maxDown;
                }
                else
                {
                    CurrentDutyPct = targetDuty;
                }
            }

            if (CurrentDutyPct < 0.0) CurrentDutyPct = 0.0;
            else if (CurrentDutyPct > 100.0) CurrentDutyPct = 100.0;

            return (int)Math.Round(CurrentDutyPct);
        }

        private static double InterpolateCurve(List<FanCurvePoint> points, double tempC)
        {
            if (points == null || points.Count == 0) return 50.0;

            List<FanCurvePoint> sorted = new List<FanCurvePoint>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                if (points[i] != null) sorted.Add(points[i]);
            }
            if (sorted.Count == 0) return 50.0;

            sorted.Sort(delegate (FanCurvePoint a, FanCurvePoint b)
            {
                return a.TempC.CompareTo(b.TempC);
            });

            if (tempC <= sorted[0].TempC) return sorted[0].DutyPct;
            if (tempC >= sorted[sorted.Count - 1].TempC) return sorted[sorted.Count - 1].DutyPct;

            for (int i = 0; i < sorted.Count - 1; i++)
            {
                FanCurvePoint p0 = sorted[i];
                FanCurvePoint p1 = sorted[i + 1];
                if (tempC >= p0.TempC && tempC <= p1.TempC)
                {
                    int span = p1.TempC - p0.TempC;
                    if (span <= 0) return p1.DutyPct;
                    double t = (tempC - p0.TempC) / (double)span;
                    return p0.DutyPct + (p1.DutyPct - p0.DutyPct) * t;
                }
            }

            return sorted[sorted.Count - 1].DutyPct;
        }
    }

    internal static class FanCurveEngine
    {
        public static List<FanCurvePoint> GetDefaultCurve(FanPreset preset, string group)
        {
            string g = (group ?? "Cpu").Trim().ToLowerInvariant();
            List<FanCurvePoint> pts = new List<FanCurvePoint>();

            if (g == "chassis")
            {
                switch (preset)
                {
                    case FanPreset.Silent:
                        pts.Add(new FanCurvePoint(30, 20));
                        pts.Add(new FanCurvePoint(45, 25));
                        pts.Add(new FanCurvePoint(65, 45));
                        pts.Add(new FanCurvePoint(80, 65));
                        pts.Add(new FanCurvePoint(90, 95));
                        return pts;
                    case FanPreset.Performance:
                        pts.Add(new FanCurvePoint(30, 35));
                        pts.Add(new FanCurvePoint(35, 45));
                        pts.Add(new FanCurvePoint(55, 68));
                        pts.Add(new FanCurvePoint(75, 100));
                        pts.Add(new FanCurvePoint(85, 100));
                        return pts;
                    default:
                        pts.Add(new FanCurvePoint(30, 20));
                        pts.Add(new FanCurvePoint(40, 30));
                        pts.Add(new FanCurvePoint(60, 50));
                        pts.Add(new FanCurvePoint(80, 80));
                        pts.Add(new FanCurvePoint(90, 100));
                        return pts;
                }
            }

            if (g == "gpu")
            {
                switch (preset)
                {
                    case FanPreset.Silent:
                        pts.Add(new FanCurvePoint(40, 0));
                        pts.Add(new FanCurvePoint(55, 30));
                        pts.Add(new FanCurvePoint(68, 45));
                        pts.Add(new FanCurvePoint(78, 65));
                        pts.Add(new FanCurvePoint(85, 90));
                        return pts;
                    case FanPreset.Performance:
                        pts.Add(new FanCurvePoint(35, 35));
                        pts.Add(new FanCurvePoint(50, 50));
                        pts.Add(new FanCurvePoint(65, 70));
                        pts.Add(new FanCurvePoint(75, 88));
                        pts.Add(new FanCurvePoint(82, 100));
                        return pts;
                    default:
                        pts.Add(new FanCurvePoint(40, 30));
                        pts.Add(new FanCurvePoint(55, 42));
                        pts.Add(new FanCurvePoint(68, 58));
                        pts.Add(new FanCurvePoint(78, 78));
                        pts.Add(new FanCurvePoint(85, 100));
                        return pts;
                }
            }

            // Default: CPU curve (matches V6 spec nodes)
            switch (preset)
            {
                case FanPreset.Silent:
                    pts.Add(new FanCurvePoint(30, 20));
                    pts.Add(new FanCurvePoint(45, 25));
                    pts.Add(new FanCurvePoint(65, 45));
                    pts.Add(new FanCurvePoint(80, 65));
                    pts.Add(new FanCurvePoint(90, 95));
                    return pts;
                case FanPreset.Performance:
                    pts.Add(new FanCurvePoint(30, 35));
                    pts.Add(new FanCurvePoint(35, 45));
                    pts.Add(new FanCurvePoint(55, 68));
                    pts.Add(new FanCurvePoint(75, 100));
                    pts.Add(new FanCurvePoint(85, 100));
                    return pts;
                default:
                    pts.Add(new FanCurvePoint(30, 20));
                    pts.Add(new FanCurvePoint(40, 30));
                    pts.Add(new FanCurvePoint(60, 50));
                    pts.Add(new FanCurvePoint(80, 80));
                    pts.Add(new FanCurvePoint(90, 100));
                    return pts;
            }
        }

        /// <summary>
        /// 统一安全校验：温度单调递增、占空比单调不降、且确保 90°C 处占空比 >= 70%（防止拖到 89°C 绕过或脏注册表绕过）。
        /// </summary>
        public static List<FanCurvePoint> SanitizeCurve(List<FanCurvePoint> src)
        {
            if (src == null || src.Count < 2) return null;
            List<FanCurvePoint> pts = new List<FanCurvePoint>(src.Count + 1);
            for (int i = 0; i < src.Count; i++)
            {
                int t = Math.Max(30, Math.Min(100, src[i].TempC));
                int d = Math.Max(15, Math.Min(100, src[i].DutyPct));
                pts.Add(new FanCurvePoint(t, d));
            }
            pts.Sort(delegate(FanCurvePoint a, FanCurvePoint b) { return a.TempC.CompareTo(b.TempC); });
            for (int i = 0; i < pts.Count; i++)
            {
                if (i > 0)
                {
                    if (pts[i].TempC <= pts[i - 1].TempC) pts[i].TempC = Math.Min(100, pts[i - 1].TempC + 1);
                    if (pts[i].DutyPct < pts[i - 1].DutyPct) pts[i].DutyPct = pts[i - 1].DutyPct;
                }
                if (pts[i].TempC >= 90 && pts[i].DutyPct < 70)
                    pts[i].DutyPct = 70;
            }
            // 若最高温节点 < 90°C 且占空比 < 70%，追加 (90°C, 70%) 保护节点防止高温低转
            FanCurvePoint last = pts[pts.Count - 1];
            if (last.TempC < 90 && last.DutyPct < 70)
                pts.Add(new FanCurvePoint(90, 70));
            return pts;
        }

        public static string FormatFanPresetName(FanPreset p)
        {
            switch (p)
            {
                case FanPreset.Silent:      return "静谧";
                case FanPreset.Performance: return "性能";
                case FanPreset.Custom:      return "自定义";
                default:                    return "常规";
            }
        }
    }
}
