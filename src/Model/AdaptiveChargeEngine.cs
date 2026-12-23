using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace HwCharge
{
    /// <summary>单次离电会话记录（用于学习真实离电习惯）。</summary>
    internal sealed class AdaptiveUnplugRecord
    {
        public long UnplugUtcTicks;
        public byte LocalHour;
        public byte LocalMinute;
        public bool IsWeekend;
        public int DurationMin;
        public int DropPct;
        public int MinPct;
        public bool HadManualFull;
        public double Weight;
    }

    /// <summary>负样本记录（预计离电窗口内未拔电，或用户点击“本次跳过”）。</summary>
    internal sealed class AdaptiveNegativeMark
    {
        public long MarkUtcTicks;
        public byte LocalHour;
        public bool IsWeekend;
        public double Penalty;
    }

    /// <summary>进行中的离电会话（持久化以跨越睡眠/重启）。</summary>
    internal sealed class AdaptiveActiveSession
    {
        public long StartUtcTicks;
        public byte LocalHour;
        public byte LocalMinute;
        public bool IsWeekend;
        public int StartPct;
        public int MinPct;
        public bool HadManualFull;
    }

    /// <summary>真自适应充电引擎的即时决策快照。</summary>
    internal sealed class AdaptiveDecision
    {
        public bool WantPrecharge;
        public bool HasLearnedWindow;
        public int PredictedUnplugMinOfDay;
        public int PrechargeStartMinOfDay;
        public int PrechargeEndMinOfDay;
        public bool SkippedToday;
        public int RecentValidSessions14d;
        public string StatusSummary;
        public string WindowKey;

        public AdaptiveDecision()
        {
            PredictedUnplugMinOfDay = -1;
            PrechargeStartMinOfDay = -1;
            PrechargeEndMinOfDay = -1;
            StatusSummary = "近 14 天长期插电，全天保持 60–80%";
            WindowKey = "";
        }
    }

    /// <summary>
    /// 真自适应电池护电引擎（纯本地、可解释、冷启动安全）：
    /// - 默认全天候护电 60–80%，绝不按固定下班时间瞎冲 100%；
    /// - 过滤短离电噪声（< 20 分钟且掉电 < 15% 忽略）；
    /// - 按工作日/周末双 24 小时时间轴 + 0.88^天 指数衰减学习规律离电点；
    /// - 同一日型 14 天内至少 2 次有效离电且净得分达标，才在预计离电前 60 分钟预充至 100%；
    /// - 超过预计离电点 60 分钟仍未拔电自动回落 60–80% 并记负样本，支持一键“本次跳过”。
    /// </summary>
    internal sealed class AdaptiveChargeEngine
    {
        private const int RetentionDays = 21;
        private const int MinClusterDays = 14;
        private const int MaxRecords = 64;
        private const int MaxNegatives = 64;
        private const double DailyDecay = 0.88;
        private const double TriggerThreshold = 1.15;
        private const int PrechargeLeadMin = 60;
        private const int PrechargeOverdueMin = 60;

        private readonly object _lock = new object();
        private readonly List<AdaptiveUnplugRecord> _records = new List<AdaptiveUnplugRecord>();
        private readonly List<AdaptiveNegativeMark> _negatives = new List<AdaptiveNegativeMark>();
        private AdaptiveActiveSession _active;
        private DateTime _skipUntilUtc = DateTime.MinValue;
        private DateTime _lastManualFullUtc = DateTime.MinValue;
        private string _lastArmedWindowKey = "";
        private int _lastArmedHour = -1;
        private bool _lastArmedIsWeekend;
        private string _lastExpiredPenaltyKey = "";
        private readonly bool _persist;

        public AdaptiveChargeEngine(bool loadAndPersist)
        {
            _persist = loadAndPersist;
            if (_persist) LoadFromStore();
        }

        public static double ComputeSessionWeight(int durationMin, int dropPct, int minPct, bool hadManualFull)
        {
            if (hadManualFull && (durationMin >= 10 || dropPct >= 10)) return 1.0;
            if (durationMin < 20 && dropPct < 15) return 0.0;
            if (dropPct >= 35 || (minPct > 0 && minPct < 30)) return 1.0;
            if (dropPct >= 15 || durationMin >= 30) return 0.6;
            return 0.0;
        }

        public void RecordManualFullRequested(DateTime nowUtc)
        {
            lock (_lock)
            {
                _lastManualFullUtc = nowUtc;
                if (_persist) SettingsStore.SetAdaptiveLastFullUtc(nowUtc);
            }
        }

        /// <summary>观察供电状态变化，自动记录并结算有效离电会话。</summary>
        public void ObservePower(bool onAc, int batteryPct, DateTime nowLocal, DateTime nowUtc)
        {
            lock (_lock)
            {
                if (batteryPct < 0 || batteryPct > 100) return;

                if (!onAc)
                {
                    // 拔电后清空“未拔电自动负样本”监控
                    _lastArmedWindowKey = "";
                    if (_active == null)
                    {
                        bool hadManual = (_lastManualFullUtc != DateTime.MinValue)
                            && (nowUtc - _lastManualFullUtc).TotalHours >= 0.0
                            && (nowUtc - _lastManualFullUtc).TotalHours <= 6.0;
                        _active = new AdaptiveActiveSession
                        {
                            StartUtcTicks = nowUtc.Ticks,
                            LocalHour = (byte)nowLocal.Hour,
                            LocalMinute = (byte)nowLocal.Minute,
                            IsWeekend = IsWeekendDay(nowLocal),
                            StartPct = batteryPct,
                            MinPct = batteryPct,
                            HadManualFull = hadManual
                        };
                        if (_persist) SaveActiveLocked();
                    }
                    else
                    {
                        if (batteryPct < _active.MinPct)
                        {
                            _active.MinPct = batteryPct;
                            if (_persist) SaveActiveLocked();
                        }
                    }
                }
                else
                {
                    if (_active != null)
                    {
                        SettleActiveSessionLocked(batteryPct, nowUtc);
                    }
                }
            }
        }

        /// <summary>用户主动点击“本次跳过”：立刻退出本次预充并记强负样本。</summary>
        public void SkipCurrentPrecharge(DateTime nowLocal, DateTime nowUtc)
        {
            lock (_lock)
            {
                AdaptiveDecision cur = EvaluateLocked(nowLocal, nowUtc, false);
                DateTime until = nowUtc.AddHours(4);
                int hourMark = nowLocal.Hour;
                if (cur.HasLearnedWindow && cur.PredictedUnplugMinOfDay >= 0)
                {
                    hourMark = (cur.PredictedUnplugMinOfDay / 60) % 24;
                    int nowMin = nowLocal.Hour * 60 + nowLocal.Minute;
                    int distToEnd = PositiveMod(cur.PrechargeEndMinOfDay - nowMin, 1440);
                    if (distToEnd > 0 && distToEnd <= 240)
                        until = nowUtc.AddMinutes(distToEnd + 30);
                }

                _skipUntilUtc = until;
                _lastArmedWindowKey = "";
                if (!string.IsNullOrEmpty(cur.WindowKey))
                    _lastExpiredPenaltyKey = cur.WindowKey;

                _negatives.Add(new AdaptiveNegativeMark
                {
                    MarkUtcTicks = nowUtc.Ticks,
                    LocalHour = (byte)hourMark,
                    IsWeekend = IsWeekendDay(nowLocal),
                    Penalty = 1.2
                });
                PruneLocked(nowUtc);
                if (_persist) SaveAllLocked();
            }
        }

        /// <summary>测试/导入辅助：直接注入一条历史离电会话。</summary>
        public void AddHistoricalSession(DateTime unplugLocal, DateTime unplugUtc, int durationMin, int dropPct, int minPct, bool hadManualFull)
        {
            double w = ComputeSessionWeight(durationMin, dropPct, minPct, hadManualFull);
            if (w <= 0.0) return;
            lock (_lock)
            {
                _records.Add(new AdaptiveUnplugRecord
                {
                    UnplugUtcTicks = unplugUtc.Ticks,
                    LocalHour = (byte)unplugLocal.Hour,
                    LocalMinute = (byte)unplugLocal.Minute,
                    IsWeekend = IsWeekendDay(unplugLocal),
                    DurationMin = durationMin,
                    DropPct = dropPct,
                    MinPct = minPct,
                    HadManualFull = hadManualFull,
                    Weight = w
                });
                PruneLocked(unplugUtc);
                if (_persist) SaveAllLocked();
            }
        }

        /// <summary>测试/导入辅助：直接注入一条负样本。</summary>
        public void AddNegativeMark(DateTime markLocal, DateTime markUtc, double penalty)
        {
            lock (_lock)
            {
                _negatives.Add(new AdaptiveNegativeMark
                {
                    MarkUtcTicks = markUtc.Ticks,
                    LocalHour = (byte)markLocal.Hour,
                    IsWeekend = IsWeekendDay(markLocal),
                    Penalty = penalty
                });
                PruneLocked(markUtc);
                if (_persist) SaveAllLocked();
            }
        }

        public AdaptiveDecision Evaluate(DateTime nowLocal, DateTime nowUtc)
        {
            lock (_lock)
            {
                return EvaluateLocked(nowLocal, nowUtc, true);
            }
        }

        private AdaptiveDecision EvaluateLocked(DateTime nowLocal, DateTime nowUtc, bool allowSideEffects)
        {
            PruneLocked(nowUtc);

            AdaptiveDecision res = new AdaptiveDecision();
            bool isWeekend = IsWeekendDay(nowLocal);

            int recent14 = 0;
            for (int i = 0; i < _records.Count; i++)
            {
                AdaptiveUnplugRecord r = _records[i];
                if (r.Weight <= 0.0) continue;
                double age = (nowUtc - new DateTime(r.UnplugUtcTicks, DateTimeKind.Utc)).TotalDays;
                if (age >= -0.05 && age <= MinClusterDays) recent14++;
            }
            res.RecentValidSessions14d = recent14;

            // 计算当前日型（工作日/周末）的 24 小时净得分与 14 天频次
            int bestHour = -1;
            double bestScore = -1e9;
            for (int h = 0; h < 24; h++)
            {
                double pos = 0.0;
                int cluster14 = 0;
                for (int i = 0; i < _records.Count; i++)
                {
                    AdaptiveUnplugRecord r = _records[i];
                    if (r.IsWeekend != isWeekend || r.Weight <= 0.0) continue;
                    int hd = HourCircularDist(r.LocalHour, h);
                    if (hd > 1) continue;
                    double age = Math.Max(0.0, (nowUtc - new DateTime(r.UnplugUtcTicks, DateTimeKind.Utc)).TotalDays);
                    if (age > RetentionDays) continue;
                    double decay = Math.Pow(DailyDecay, age);
                    double kernel = (hd == 0) ? 1.0 : 0.45;
                    pos += r.Weight * decay * kernel;
                    if (age <= MinClusterDays) cluster14++;
                }

                double neg = 0.0;
                for (int i = 0; i < _negatives.Count; i++)
                {
                    AdaptiveNegativeMark m = _negatives[i];
                    if (m.IsWeekend != isWeekend) continue;
                    int hd = HourCircularDist(m.LocalHour, h);
                    if (hd > 1) continue;
                    double age = Math.Max(0.0, (nowUtc - new DateTime(m.MarkUtcTicks, DateTimeKind.Utc)).TotalDays);
                    if (age > RetentionDays) continue;
                    double decay = Math.Pow(DailyDecay, age);
                    double kernel = (hd == 0) ? 1.0 : 0.50;
                    neg += m.Penalty * decay * kernel;
                }

                double net = pos - neg;
                if (cluster14 >= 2 && net >= TriggerThreshold && net > bestScore)
                {
                    bestScore = net;
                    bestHour = h;
                }
            }

            if (bestHour < 0)
            {
                res.HasLearnedWindow = false;
                res.WantPrecharge = false;
                res.StatusSummary = (recent14 == 0)
                    ? "近 14 天长期插电，全天保持 60–80%"
                    : "近 14 天拔电较少，全天保持 60–80%";
                return res;
            }

            // 计算聚类内加权平均离电分钟，取整到 15 分钟
            double sumW = 0.0;
            double sumOffset = 0.0;
            int centerMin = bestHour * 60 + 30;
            for (int i = 0; i < _records.Count; i++)
            {
                AdaptiveUnplugRecord r = _records[i];
                if (r.IsWeekend != isWeekend || r.Weight <= 0.0) continue;
                int hd = HourCircularDist(r.LocalHour, bestHour);
                if (hd > 1) continue;
                double age = Math.Max(0.0, (nowUtc - new DateTime(r.UnplugUtcTicks, DateTimeKind.Utc)).TotalDays);
                if (age > RetentionDays) continue;
                double w = r.Weight * Math.Pow(DailyDecay, age);
                int rMin = r.LocalHour * 60 + r.LocalMinute;
                int delta = SignedMinuteDelta(rMin, centerMin);
                sumOffset += delta * w;
                sumW += w;
            }
            int predMin = (sumW > 0.0)
                ? PositiveMod(centerMin + (int)Math.Round(sumOffset / sumW), 1440)
                : bestHour * 60;
            predMin = PositiveMod(((predMin + 7) / 15) * 15, 1440);

            int preStart = PositiveMod(predMin - PrechargeLeadMin, 1440);
            int preEnd = PositiveMod(predMin + PrechargeOverdueMin, 1440);
            int nowMin = nowLocal.Hour * 60 + nowLocal.Minute;
            int relFromStart = PositiveMod(nowMin - preStart, 1440);
            int windowSpan = PrechargeLeadMin + PrechargeOverdueMin;
            bool inWindow = (relFromStart <= windowSpan);

            string winKey = string.Format("{0:yyyyMMdd}_{1:D2}", nowLocal, bestHour);
            res.HasLearnedWindow = true;
            res.PredictedUnplugMinOfDay = predMin;
            res.PrechargeStartMinOfDay = preStart;
            res.PrechargeEndMinOfDay = preEnd;
            res.WindowKey = winKey;

            bool skipped = (_skipUntilUtc != DateTime.MinValue && nowUtc < _skipUntilUtc);
            res.SkippedToday = skipped && inWindow;
            res.WantPrecharge = inWindow && !skipped;

            if (allowSideEffects)
            {
                // 如果刚刚经历过一个预充窗口且全程插电超时回落，记一次轻负样本（连续 4~5 天未带走自动退回全天护电）
                if (!inWindow && !string.IsNullOrEmpty(_lastArmedWindowKey) && _lastArmedWindowKey != _lastExpiredPenaltyKey)
                {
                    _lastExpiredPenaltyKey = _lastArmedWindowKey;
                    _negatives.Add(new AdaptiveNegativeMark
                    {
                        MarkUtcTicks = nowUtc.Ticks,
                        LocalHour = (byte)Math.Max(0, Math.Min(23, _lastArmedHour)),
                        IsWeekend = _lastArmedIsWeekend,
                        Penalty = 0.7
                    });
                    _lastArmedWindowKey = "";
                    PruneLocked(nowUtc);
                    if (_persist) SaveAllLocked();
                }
                else if (res.WantPrecharge && _active == null)
                {
                    _lastArmedWindowKey = winKey;
                    _lastArmedHour = bestHour;
                    _lastArmedIsWeekend = isWeekend;
                }
            }

            string unplugTxt = FormatMinOfDay(predMin);
            string startTxt = FormatMinOfDay(preStart);
            if (res.SkippedToday)
            {
                res.StatusSummary = "已跳过本次预充，保持 60–80%";
            }
            else if (res.WantPrecharge)
            {
                res.StatusSummary = string.Format("预计 {0} 拔电，正在预充至 100%", unplugTxt);
            }
            else
            {
                res.StatusSummary = string.Format("习惯{0} {1} 拔电，{2} 起预充",
                    isWeekend ? "周末" : "工作日", unplugTxt, startTxt);
            }
            return res;
        }

        private void SettleActiveSessionLocked(int endPct, DateTime nowUtc)
        {
            AdaptiveActiveSession s = _active;
            _active = null;
            if (s == null) return;

            int minPct = Math.Min(s.MinPct, endPct);
            int dropPct = Math.Max(0, s.StartPct - minPct);
            double durMinD = (nowUtc - new DateTime(s.StartUtcTicks, DateTimeKind.Utc)).TotalMinutes;
            int durMin = (durMinD > 0.0 && durMinD < 20160.0) ? (int)Math.Round(durMinD) : 0;
            double w = ComputeSessionWeight(durMin, dropPct, minPct, s.HadManualFull);
            if (w > 0.0)
            {
                _records.Add(new AdaptiveUnplugRecord
                {
                    UnplugUtcTicks = s.StartUtcTicks,
                    LocalHour = s.LocalHour,
                    LocalMinute = s.LocalMinute,
                    IsWeekend = s.IsWeekend,
                    DurationMin = durMin,
                    DropPct = dropPct,
                    MinPct = minPct,
                    HadManualFull = s.HadManualFull,
                    Weight = w
                });
                PruneLocked(nowUtc);
            }
            if (_persist) SaveAllLocked();
        }

        private void PruneLocked(DateTime nowUtc)
        {
            long cutoff = nowUtc.AddDays(-RetentionDays).Ticks;
            for (int i = _records.Count - 1; i >= 0; i--)
            {
                if (_records[i].UnplugUtcTicks < cutoff) _records.RemoveAt(i);
            }
            while (_records.Count > MaxRecords) _records.RemoveAt(0);

            for (int i = _negatives.Count - 1; i >= 0; i--)
            {
                if (_negatives[i].MarkUtcTicks < cutoff) _negatives.RemoveAt(i);
            }
            while (_negatives.Count > MaxNegatives) _negatives.RemoveAt(0);
        }

        private static bool IsWeekendDay(DateTime dt)
        {
            return dt.DayOfWeek == DayOfWeek.Saturday || dt.DayOfWeek == DayOfWeek.Sunday;
        }

        private static int HourCircularDist(int h1, int h2)
        {
            int d = Math.Abs(h1 - h2);
            return Math.Min(d, 24 - d);
        }

        private static int PositiveMod(int val, int mod)
        {
            int r = val % mod;
            return (r < 0) ? (r + mod) : r;
        }

        private static int SignedMinuteDelta(int a, int b)
        {
            int d = a - b;
            if (d > 720) d -= 1440;
            if (d < -720) d += 1440;
            return d;
        }

        private static string FormatMinOfDay(int minOfDay)
        {
            int m = PositiveMod(minOfDay, 1440);
            return string.Format("{0:D2}:{1:D2}", m / 60, m % 60);
        }

        private void LoadFromStore()
        {
            try
            {
                _skipUntilUtc = SettingsStore.GetAdaptiveSkipUntilUtc();
                _lastManualFullUtc = SettingsStore.GetAdaptiveLastFullUtc();

                string rawRec = SettingsStore.GetAdaptiveSessionsRaw();
                if (!string.IsNullOrEmpty(rawRec))
                {
                    string[] items = rawRec.Split(';');
                    for (int i = 0; i < items.Length; i++)
                    {
                        if (string.IsNullOrEmpty(items[i])) continue;
                        string[] p = items[i].Split(',');
                        if (p.Length < 9) continue;
                        long ticks; int lh, lm, wk, dur, drop, minp, mf; double w;
                        if (long.TryParse(p[0], out ticks) &&
                            int.TryParse(p[1], out lh) &&
                            int.TryParse(p[2], out lm) &&
                            int.TryParse(p[3], out wk) &&
                            int.TryParse(p[4], out dur) &&
                            int.TryParse(p[5], out drop) &&
                            int.TryParse(p[6], out minp) &&
                            int.TryParse(p[7], out mf) &&
                            double.TryParse(p[8], NumberStyles.Float, CultureInfo.InvariantCulture, out w))
                        {
                            _records.Add(new AdaptiveUnplugRecord
                            {
                                UnplugUtcTicks = ticks,
                                LocalHour = (byte)Math.Max(0, Math.Min(23, lh)),
                                LocalMinute = (byte)Math.Max(0, Math.Min(59, lm)),
                                IsWeekend = (wk != 0),
                                DurationMin = dur,
                                DropPct = drop,
                                MinPct = minp,
                                HadManualFull = (mf != 0),
                                Weight = w
                            });
                        }
                    }
                }

                string rawNeg = SettingsStore.GetAdaptiveNegativesRaw();
                if (!string.IsNullOrEmpty(rawNeg))
                {
                    string[] items = rawNeg.Split(';');
                    for (int i = 0; i < items.Length; i++)
                    {
                        if (string.IsNullOrEmpty(items[i])) continue;
                        string[] p = items[i].Split(',');
                        if (p.Length < 4) continue;
                        long ticks; int lh, wk; double pen;
                        if (long.TryParse(p[0], out ticks) &&
                            int.TryParse(p[1], out lh) &&
                            int.TryParse(p[2], out wk) &&
                            double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out pen))
                        {
                            _negatives.Add(new AdaptiveNegativeMark
                            {
                                MarkUtcTicks = ticks,
                                LocalHour = (byte)Math.Max(0, Math.Min(23, lh)),
                                IsWeekend = (wk != 0),
                                Penalty = pen
                            });
                        }
                    }
                }

                string rawAct = SettingsStore.GetAdaptiveActiveRaw();
                if (!string.IsNullOrEmpty(rawAct))
                {
                    string[] p = rawAct.Split(',');
                    if (p.Length >= 7)
                    {
                        long ticks; int lh, lm, wk, sp, mp, mf;
                        if (long.TryParse(p[0], out ticks) &&
                            int.TryParse(p[1], out lh) &&
                            int.TryParse(p[2], out lm) &&
                            int.TryParse(p[3], out wk) &&
                            int.TryParse(p[4], out sp) &&
                            int.TryParse(p[5], out mp) &&
                            int.TryParse(p[6], out mf))
                        {
                            _active = new AdaptiveActiveSession
                            {
                                StartUtcTicks = ticks,
                                LocalHour = (byte)Math.Max(0, Math.Min(23, lh)),
                                LocalMinute = (byte)Math.Max(0, Math.Min(59, lm)),
                                IsWeekend = (wk != 0),
                                StartPct = sp,
                                MinPct = mp,
                                HadManualFull = (mf != 0)
                            };
                        }
                    }
                }
            }
            catch { }
        }

        private void SaveActiveLocked()
        {
            if (_active == null)
            {
                SettingsStore.SetAdaptiveActiveRaw("");
                return;
            }
            string s = string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6}",
                _active.StartUtcTicks, _active.LocalHour, _active.LocalMinute,
                _active.IsWeekend ? 1 : 0, _active.StartPct, _active.MinPct,
                _active.HadManualFull ? 1 : 0);
            SettingsStore.SetAdaptiveActiveRaw(s);
        }

        private void SaveAllLocked()
        {
            try
            {
                StringBuilder sb = new StringBuilder(_records.Count * 42);
                for (int i = 0; i < _records.Count; i++)
                {
                    if (i > 0) sb.Append(';');
                    AdaptiveUnplugRecord r = _records[i];
                    sb.AppendFormat(CultureInfo.InvariantCulture, "{0},{1},{2},{3},{4},{5},{6},{7},{8:F2}",
                        r.UnplugUtcTicks, r.LocalHour, r.LocalMinute, r.IsWeekend ? 1 : 0,
                        r.DurationMin, r.DropPct, r.MinPct, r.HadManualFull ? 1 : 0, r.Weight);
                }
                SettingsStore.SetAdaptiveSessionsRaw(sb.ToString());

                StringBuilder nb = new StringBuilder(_negatives.Count * 28);
                for (int i = 0; i < _negatives.Count; i++)
                {
                    if (i > 0) nb.Append(';');
                    AdaptiveNegativeMark m = _negatives[i];
                    nb.AppendFormat(CultureInfo.InvariantCulture, "{0},{1},{2},{3:F2}",
                        m.MarkUtcTicks, m.LocalHour, m.IsWeekend ? 1 : 0, m.Penalty);
                }
                SettingsStore.SetAdaptiveNegativesRaw(nb.ToString());
                SettingsStore.SetAdaptiveSkipUntilUtc(_skipUntilUtc);
                SaveActiveLocked();
            }
            catch { }
        }
    }
}
