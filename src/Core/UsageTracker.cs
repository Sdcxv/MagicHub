using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace HwCharge
{
    /// <summary>1 天 / 7 天 / 30 天网络与磁盘累计统计快照（字节）。</summary>
    internal sealed class UsageSummary
    {
        public long NetRx1d, NetTx1d;
        public long NetRx7d, NetTx7d;
        public long NetRx30d, NetTx30d;

        public long DiskR1d, DiskW1d;
        public long DiskR7d, DiskW7d;
        public long DiskR30d, DiskW30d;
    }

    /// <summary>
    /// 高性能 30 天按日增量统计引擎（网络流量 + 磁盘读写量）：
    /// - 基于内核 64 位单调累计字节差值记账，绝不用高速率轮询积分漂移；
    /// - 仅保留最近 30 天按 yyyyMMdd 分桶（约 1.5 KB），每 5 分钟及退出/休眠原子落盘；
    /// - 自动处理开机清零、网卡重置与跨 00:00 切日。
    /// </summary>
    internal sealed class UsageTracker
    {
        private sealed class DayBucket
        {
            public long NetRx;
            public long NetTx;
            public long DiskR;
            public long DiskW;
        }

        private const int MaxDays = 30;
        private readonly object _lock = new object();
        private readonly Dictionary<string, DayBucket> _days = new Dictionary<string, DayBucket>(StringComparer.Ordinal);
        private readonly string _filePath;
        private readonly bool _persist;

        private bool _hasNetBase;
        private long _lastNetRx;
        private long _lastNetTx;

        private bool _hasDiskBase;
        private long _lastDiskR;
        private long _lastDiskW;

        private bool _dirty;
        private DateTime _lastFlushUtc = DateTime.UtcNow;

        public UsageTracker(bool persistToDisk)
            : this(persistToDisk, null)
        {
        }

        public UsageTracker(bool persistToDisk, string customFilePath)
        {
            _persist = persistToDisk;
            if (!string.IsNullOrEmpty(customFilePath))
            {
                _filePath = customFilePath;
            }
            else
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MagicHub");
                _filePath = Path.Combine(dir, "usage_30d.tsv");
            }
            if (_persist) LoadFromFile();
        }

        /// <summary>
        /// 按网卡 LUID/ID 独立算完的增量直接入账（彻底杜绝多网卡断开/重连导致总和回退引发的假流量暴增）。
        /// </summary>
        public void AddNetworkDelta(long deltaRxBytes, long deltaTxBytes, DateTime nowLocal, DateTime nowUtc)
        {
            const long sanityCap = 20L * 1024 * 1024 * 1024;
            lock (_lock)
            {
                if (deltaRxBytes > 0 && deltaRxBytes < sanityCap)
                {
                    GetOrCreateBucketLocked(nowLocal).NetRx += deltaRxBytes;
                    _dirty = true; _cachedSummary = null;
                }
                if (deltaTxBytes > 0 && deltaTxBytes < sanityCap)
                {
                    GetOrCreateBucketLocked(nowLocal).NetTx += deltaTxBytes;
                    _dirty = true; _cachedSummary = null;
                }
                MaybeFlushLocked(nowLocal, nowUtc);
            }
        }

        /// <summary>
        /// 按物理盘编号独立算完的增量直接入账（彻底杜绝热插拔移动硬盘引起总和回退误记）。
        /// </summary>
        public void AddDiskDelta(long deltaReadBytes, long deltaWriteBytes, DateTime nowLocal, DateTime nowUtc)
        {
            const long sanityCap = 50L * 1024 * 1024 * 1024;
            lock (_lock)
            {
                if (deltaReadBytes > 0 && deltaReadBytes < sanityCap)
                {
                    GetOrCreateBucketLocked(nowLocal).DiskR += deltaReadBytes;
                    _dirty = true; _cachedSummary = null;
                }
                if (deltaWriteBytes > 0 && deltaWriteBytes < sanityCap)
                {
                    GetOrCreateBucketLocked(nowLocal).DiskW += deltaWriteBytes;
                    _dirty = true; _cachedSummary = null;
                }
                MaybeFlushLocked(nowLocal, nowUtc);
            }
        }

        public void UpdateNetworkTotals(long totalRxBytes, long totalTxBytes, DateTime nowLocal, DateTime nowUtc)
        {
            if (totalRxBytes < 0 || totalTxBytes < 0) return;
            lock (_lock)
            {
                if (_hasNetBase)
                {
                    long dRx = (totalRxBytes >= _lastNetRx) ? (totalRxBytes - _lastNetRx) : totalRxBytes;
                    long dTx = (totalTxBytes >= _lastNetTx) ? (totalTxBytes - _lastNetTx) : totalTxBytes;
                    // 防异常超大跳变（单拍 > 20 GB 视为计数器重置噪音）
                    const long sanityCap = 20L * 1024 * 1024 * 1024;
                    if (dRx > 0 && dRx < sanityCap)
                    {
                        GetOrCreateBucketLocked(nowLocal).NetRx += dRx;
                        _dirty = true; _cachedSummary = null;
                    }
                    if (dTx > 0 && dTx < sanityCap)
                    {
                        GetOrCreateBucketLocked(nowLocal).NetTx += dTx;
                        _dirty = true; _cachedSummary = null;
                    }
                }
                _lastNetRx = totalRxBytes;
                _lastNetTx = totalTxBytes;
                _hasNetBase = true;
                MaybeFlushLocked(nowLocal, nowUtc);
            }
        }

        public void UpdateDiskTotals(bool ioctlOk, long totalReadBytes, long totalWriteBytes, double fallbackReadMBs, double fallbackWriteMBs, double dtSec, DateTime nowLocal, DateTime nowUtc)
        {
            lock (_lock)
            {
                if (ioctlOk && totalReadBytes >= 0 && totalWriteBytes >= 0)
                {
                    if (_hasDiskBase)
                    {
                        long dR = (totalReadBytes >= _lastDiskR) ? (totalReadBytes - _lastDiskR) : totalReadBytes;
                        long dW = (totalWriteBytes >= _lastDiskW) ? (totalWriteBytes - _lastDiskW) : totalWriteBytes;
                        const long sanityCap = 50L * 1024 * 1024 * 1024;
                        if (dR > 0 && dR < sanityCap)
                        {
                            GetOrCreateBucketLocked(nowLocal).DiskR += dR;
                            _dirty = true; _cachedSummary = null;
                        }
                        if (dW > 0 && dW < sanityCap)
                        {
                            GetOrCreateBucketLocked(nowLocal).DiskW += dW;
                            _dirty = true; _cachedSummary = null;
                        }
                    }
                    _lastDiskR = totalReadBytes;
                    _lastDiskW = totalWriteBytes;
                    _hasDiskBase = true;
                }
                else if (dtSec > 0.1 && dtSec <= 15.0)
                {
                    // 无权限时平滑降级为速率积分估算
                    long addR = (fallbackReadMBs > 0.01) ? (long)Math.Round(fallbackReadMBs * dtSec * 1024.0 * 1024.0) : 0;
                    long addW = (fallbackWriteMBs > 0.01) ? (long)Math.Round(fallbackWriteMBs * dtSec * 1024.0 * 1024.0) : 0;
                    if (addR > 0 || addW > 0)
                    {
                        DayBucket b = GetOrCreateBucketLocked(nowLocal);
                        b.DiskR += addR;
                        b.DiskW += addW;
                        _dirty = true; _cachedSummary = null;
                    }
                }
                MaybeFlushLocked(nowLocal, nowUtc);
            }
        }

        /// <summary>测试/导入辅助：向指定日期直接增加统计值。</summary>
        public void AddDayValues(DateTime dayLocal, long netRx, long netTx, long diskR, long diskW)
        {
            lock (_lock)
            {
                DayBucket b = GetOrCreateBucketLocked(dayLocal);
                b.NetRx += Math.Max(0, netRx);
                b.NetTx += Math.Max(0, netTx);
                b.DiskR += Math.Max(0, diskR);
                b.DiskW += Math.Max(0, diskW);
                _dirty = true; _cachedSummary = null;
            }
        }

        private UsageSummary _cachedSummary;
        private DateTime _cachedSummaryDate = DateTime.MinValue;

        public UsageSummary GetSummary(DateTime nowLocal)
        {
            DateTime today = nowLocal.Date;
            lock (_lock)
            {
                if (_cachedSummary != null && _cachedSummaryDate == today)
                    return _cachedSummary;

                UsageSummary sum = new UsageSummary();
                for (int offset = 0; offset < MaxDays; offset++)
                {
                    string key = today.AddDays(-offset).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    DayBucket b;
                    if (!_days.TryGetValue(key, out b)) continue;

                    sum.NetRx30d += b.NetRx;
                    sum.NetTx30d += b.NetTx;
                    sum.DiskR30d += b.DiskR;
                    sum.DiskW30d += b.DiskW;

                    if (offset < 7)
                    {
                        sum.NetRx7d += b.NetRx;
                        sum.NetTx7d += b.NetTx;
                        sum.DiskR7d += b.DiskR;
                        sum.DiskW7d += b.DiskW;
                    }
                    if (offset == 0)
                    {
                        sum.NetRx1d = b.NetRx;
                        sum.NetTx1d = b.NetTx;
                        sum.DiskR1d = b.DiskR;
                        sum.DiskW1d = b.DiskW;
                    }
                }
                _cachedSummary = sum;
                _cachedSummaryDate = today;
                return sum;
            }
        }

        public void Flush()
        {
            if (!_persist) return;
            lock (_lock)
            {
                if (!_dirty) return;
                PruneLocked(DateTime.Now);
                SaveToFileLocked();
                _dirty = false;
                _lastFlushUtc = DateTime.UtcNow;
            }
        }

        private DayBucket GetOrCreateBucketLocked(DateTime localDt)
        {
            string key = localDt.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            DayBucket b;
            if (!_days.TryGetValue(key, out b))
            {
                b = new DayBucket();
                _days[key] = b;
            }
            return b;
        }

        private void MaybeFlushLocked(DateTime nowLocal, DateTime nowUtc)
        {
            if (!_persist || !_dirty) return;
            if ((nowUtc - _lastFlushUtc).TotalSeconds < 300.0) return;
            PruneLocked(nowLocal);
            SaveToFileLocked();
            _dirty = false;
            _lastFlushUtc = nowUtc;
        }

        private void PruneLocked(DateTime nowLocal)
        {
            string cutoff = nowLocal.Date.AddDays(-(MaxDays - 1)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            List<string> stale = null;
            foreach (string k in _days.Keys)
            {
                if (string.CompareOrdinal(k, cutoff) < 0)
                {
                    if (stale == null) stale = new List<string>();
                    stale.Add(k);
                }
            }
            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++) _days.Remove(stale[i]);
            }
        }

        private void LoadFromFile()
        {
            try
            {
                if (!File.Exists(_filePath)) return;
                string[] lines = File.ReadAllLines(_filePath, Encoding.UTF8);
                lock (_lock)
                {
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i];
                        if (string.IsNullOrEmpty(line)) continue;
                        string[] p = line.Split('\t');
                        if (p.Length < 5 || p[0].Length != 8) continue;
                        long nr, nt, dr, dw;
                        if (long.TryParse(p[1], out nr) &&
                            long.TryParse(p[2], out nt) &&
                            long.TryParse(p[3], out dr) &&
                            long.TryParse(p[4], out dw))
                        {
                            _days[p[0]] = new DayBucket
                            {
                                NetRx = Math.Max(0, nr),
                                NetTx = Math.Max(0, nt),
                                DiskR = Math.Max(0, dr),
                                DiskW = Math.Max(0, dw)
                            };
                        }
                    }
                    PruneLocked(DateTime.Now);
                }
            }
            catch { }
        }

        private void SaveToFileLocked()
        {
            try
            {
                string dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                List<string> keys = new List<string>(_days.Keys);
                keys.Sort(StringComparer.Ordinal);
                StringBuilder sb = new StringBuilder(keys.Count * 48);
                for (int i = 0; i < keys.Count; i++)
                {
                    DayBucket b = _days[keys[i]];
                    sb.Append(keys[i]).Append('\t')
                      .Append(b.NetRx).Append('\t')
                      .Append(b.NetTx).Append('\t')
                      .Append(b.DiskR).Append('\t')
                      .Append(b.DiskW).AppendLine();
                }

                string tmp = _filePath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), Encoding.UTF8);
                if (File.Exists(_filePath))
                {
                    try { File.Replace(tmp, _filePath, null); return; } catch { }
                    try { File.Delete(_filePath); } catch { }
                }
                File.Move(tmp, _filePath);
            }
            catch { }
        }
    }
}
