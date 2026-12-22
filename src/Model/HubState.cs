using System;
using System.Collections.Generic;

namespace HwCharge
{
    /// <summary>MagicHub v2 只读界面快照，供各页面直接渲染。</summary>
    internal sealed class HubState
    {
        public HardwareTelemetry Telemetry;
        public BatteryPowerStatus Power;
        public DisplayTopologyInfo Display;
        public ChargeLimit ChargeLimit;
        public bool HasChargeLimit;
        public byte TargetLower;
        public byte TargetUpper;
        public ChargeControlMode ChargeMode;
        public bool ChargeSyncMismatch;
        public bool ChargePending;
        public PerfTier PerfTier;
        public bool LowBatteryLocked;
        public TuningPreset TuningPreset;
        public SmuLimits Smu;
        public int MaxFreqMhz;
        public int BrightnessPct;
        public bool FnLockOn;
        public bool MicMuted;
        public bool KeepAwakeOn;
        public int KbdBacklightLevel;
        public int KbdTimeoutSec;
        public NahimicAudioMode AudioMode;
        public string EcErrorText;
        public string StandbyAuditNote;
        public string NoticeText;
        public bool NoticeIsError;
        public bool InWorkWindow;

        public double[] CpuLoadHist;
        public double[] PowerHist;
        public double[] NetBatPowerHist;
        public double[] CpuFreqHist;
        public double[] TempHist;
        public double[] DiskHist;
        public double[] NetHist;
    }

    /// <summary>60 秒时间对齐环形缓冲。</summary>
    internal sealed class TelemetryRingBuffer
    {
        private readonly int _cap;
        private readonly object _lock = new object();
        private readonly List<double> _cpuLoad;
        private readonly List<double> _powerW;
        private readonly List<double> _netBatW;
        private readonly List<double> _cpuFreq;
        private readonly List<double> _tempC;
        private readonly List<double> _diskMBs;
        private readonly List<double> _netKBs;

        public TelemetryRingBuffer(int capacity)
        {
            _cap = Math.Max(10, capacity);
            _cpuLoad = new List<double>(_cap);
            _powerW  = new List<double>(_cap);
            _netBatW = new List<double>(_cap);
            _cpuFreq = new List<double>(_cap);
            _tempC   = new List<double>(_cap);
            _diskMBs = new List<double>(_cap);
            _netKBs  = new List<double>(_cap);
        }

        public void Push(double cpuLoad, double powerW, double netBatW, double cpuFreq, double tempC, double diskMBs, double netKBs)
        {
            lock (_lock)
            {
                AddTrim(_cpuLoad, cpuLoad);
                AddTrim(_powerW,  powerW);
                AddTrim(_netBatW, netBatW);
                AddTrim(_cpuFreq, cpuFreq);
                AddTrim(_tempC,   tempC);
                AddTrim(_diskMBs, diskMBs);
                AddTrim(_netKBs,  netKBs);
            }
        }

        private void AddTrim(List<double> list, double val)
        {
            list.Add(val);
            if (list.Count > _cap) list.RemoveAt(0);
        }

        public void CopyTo(HubState s)
        {
            lock (_lock)
            {
                s.CpuLoadHist     = _cpuLoad.ToArray();
                s.PowerHist       = _powerW.ToArray();
                s.NetBatPowerHist = _netBatW.ToArray();
                s.CpuFreqHist     = _cpuFreq.ToArray();
                s.TempHist        = _tempC.ToArray();
                s.DiskHist        = _diskMBs.ToArray();
                s.NetHist         = _netKBs.ToArray();
            }
        }
    }
}
