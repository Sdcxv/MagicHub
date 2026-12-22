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
    /// 2. 温度 >= 85℃ 持续 10 秒 -> 提示建议降档，不自动降档
    /// 3. 充电中功率 < 协议上限 70%（且电量 < 80%）持续 2 分钟 -> 提示检查适配器或线材
    /// 同类通知 30 秒内不重复。
    /// </summary>
    internal sealed class RulesEngine
    {
        private const int LowBatteryPct = 20;
        private const int HighTempThresholdC = 85;
        private const double HighTempDurationSec = 10.0;
        private const double SlowChargeRatio = 0.70;
        private const double SlowChargeDurationSec = 120.0;
        private const double DedupWindowSec = 30.0;

        private DateTime? _highTempSinceUtc;
        private DateTime? _slowChargeSinceUtc;
        private bool _lowBatLocked;
        private readonly Dictionary<string, DateTime> _lastNotifiedUtc = new Dictionary<string, DateTime>();

        public bool LowBatteryLocked { get { return _lowBatLocked; } }
        public bool HighTempActive { get { return _highTempSinceUtc.HasValue; } }
        public bool SlowChargeActive { get { return _slowChargeSinceUtc.HasValue; } }

        public bool ShouldEmitNotice(string key, DateTime nowUtc)
        {
            DateTime last;
            if (_lastNotifiedUtc.TryGetValue(key, out last) && (nowUtc - last).TotalSeconds < DedupWindowSec)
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

            // 3. 充电功率 < 协议上限 70%（电量 < 80% 避免恒压涓流误报）持续 2 分钟 -> 提示适配器或线材不足
            double estimatedInW = Math.Max(0, batChargeWatts) + Math.Max(0, cpuPkgWatts);
            bool isSlow = alertsEnabled && onAc && isCharging && batteryPct > 0 && batteryPct < 80
                && pdContractWatts >= 30 && estimatedInW > 1.0 && estimatedInW < pdContractWatts * SlowChargeRatio;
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
