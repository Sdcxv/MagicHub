using System;
using System.Collections.Generic;

namespace HwCharge
{
    internal enum RuleActionKind
    {
        None = 0,
        ForcePowerSaverLowBat = 1,
        ClearLowBatLock = 2,
        NotifyHighTemp = 3,
        NotifySlowCharger = 4
    }

    internal struct RuleAction
    {
        public RuleActionKind Kind;
        public string RuleKey;
        public string Message;
        public bool IsError;
    }

    /// <summary>
    /// 自动化规则引擎（纯逻辑，支持离线单元测试）：
    /// 1. 电量 <= 20% 且未插电 -> 强制省电并锁定，提示原因
    /// 2. 温度 >= 85℃ 持续 10 秒 -> 提示建议降档，不自动降档（前台 30s 去重，后台 5 分钟去重）
    /// 3. 低功率 PD 协议 (<45W) 或低温低电量极慢充电 (<10W) 持续 2 分钟 -> 提示检查适配器或线材
    /// </summary>
    internal sealed class RulesEngine
    {
        private const int LowBatteryPct = 20;
        private const int HighTempThresholdC = 85;
        private const double HighTempDurationSec = 10.0;
        private const int LowPdAdapterThresholdW = 45;
        private const double SlowChargeDurationSec = 120.0;
        private const double DedupWindowSec = 30.0;
        private const double BackgroundHighTempDedupSec = 300.0;

        private DateTime? _highTempSinceUtc;
        private DateTime? _slowChargeSinceUtc;
        private bool _lowBatLocked;
        private readonly Dictionary<string, DateTime> _lastNotifiedUtc = new Dictionary<string, DateTime>();

        public bool BackgroundMode { get; set; }
        public bool LowBatteryLocked { get { return _lowBatLocked; } }
        public bool HighTempActive { get { return _highTempSinceUtc.HasValue; } }
        public bool SlowChargeActive { get { return _slowChargeSinceUtc.HasValue; } }

        public bool ShouldEmitNotice(string key, DateTime nowUtc)
        {
            double win = (BackgroundMode && key == "high_temp") ? BackgroundHighTempDedupSec : DedupWindowSec;
            DateTime last;
            if (_lastNotifiedUtc.TryGetValue(key, out last) && (nowUtc - last).TotalSeconds < win)
                return false;
            _lastNotifiedUtc[key] = nowUtc;
            return true;
        }

        public List<RuleAction> Evaluate(
            bool onAc,
            bool isCharging,
            int batteryPct,
            int maxTempC,
            double batChargeWatts,
            double cpuPkgWatts,
            int pdContractWatts,
            bool lowBatLockEnabled,
            bool alertsEnabled,
            DateTime nowUtc)
        {
            var actions = new List<RuleAction>();

            // 1. 低电量（<=20% 离电）强制省电锁定
            bool shouldLock = lowBatLockEnabled && !onAc && batteryPct > 0 && batteryPct <= LowBatteryPct;
            if (shouldLock && !_lowBatLocked)
            {
                _lowBatLocked = true;
                actions.Add(new RuleAction
                {
                    Kind = RuleActionKind.ForcePowerSaverLowBat,
                    RuleKey = "low_bat_lock",
                    Message = ShouldEmitNotice("low_bat_lock", nowUtc) ? "电量低于 20%，已锁定省电模式" : null,
                    IsError = false
                });
            }
            else if (!shouldLock && _lowBatLocked)
            {
                _lowBatLocked = false;
                actions.Add(new RuleAction
                {
                    Kind = RuleActionKind.ClearLowBatLock,
                    RuleKey = "low_bat_unlock",
                    Message = null,
                    IsError = false
                });
            }

            // 2. 高温 >= 85℃ 持续 10 秒 -> 仅提示，不自动降档
            if (alertsEnabled && maxTempC >= HighTempThresholdC)
            {
                if (!_highTempSinceUtc.HasValue) _highTempSinceUtc = nowUtc;
                else if ((nowUtc - _highTempSinceUtc.Value).TotalSeconds >= HighTempDurationSec)
                {
                    if (ShouldEmitNotice("high_temp", nowUtc))
                    {
                        actions.Add(new RuleAction
                        {
                            Kind = RuleActionKind.NotifyHighTemp,
                            RuleKey = "high_temp",
                            Message = "温度持续偏高，建议调低性能档位",
                            IsError = true
                        });
                    }
                }
            }
            else
            {
                _highTempSinceUtc = null;
            }

            // 3. 仅在低功率 PD 协议 (<45W) 或低温低电量下充电极慢 (<10W) 持续 2 分钟时提醒，杜绝 65W/100W 正常充电误报
            bool lowPdAdapter = onAc && pdContractWatts > 0 && pdContractWatts < LowPdAdapterThresholdW;
            bool lowRateCharge = onAc && isCharging && batteryPct > 0 && batteryPct < 60
                && maxTempC < 45 && batChargeWatts > 0.2 && batChargeWatts < 10.0;
            bool isSlow = alertsEnabled && (lowPdAdapter || lowRateCharge);
            if (isSlow)
            {
                if (!_slowChargeSinceUtc.HasValue) _slowChargeSinceUtc = nowUtc;
                else if ((nowUtc - _slowChargeSinceUtc.Value).TotalSeconds >= SlowChargeDurationSec)
                {
                    if (ShouldEmitNotice("slow_charge", nowUtc))
                    {
                        actions.Add(new RuleAction
                        {
                            Kind = RuleActionKind.NotifySlowCharger,
                            RuleKey = "slow_charge",
                            Message = "充电功率偏低，请检查适配器或线材",
                            IsError = false
                        });
                    }
                }
            }
            else
            {
                _slowChargeSinceUtc = null;
            }

            return actions;
        }
    }
}
