using System;
using System.Collections.Generic;

namespace HwCharge
{
    /// <summary>MagicHub 只读界面快照，供各页面直接渲染。</summary>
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
        public bool? FnLockOn;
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

        public DeviceCapabilities Capabilities;
        public string ProfileId;
        public string ProfileDisplayName;
        public List<ThermalZoneSample> ThermalZones;
        public List<FanChannelSample> Fans;
        public List<GpuSample> Gpus;

        public FanPreset FanPreset;
        public bool FanLinkedToPerf;
        public bool FanControlActive;
        public GpuSample PrimaryGpu;

        public double[] CpuLoadHist;
        public double[] PowerHist;
        public double[] CpuPkgHist;
        public double[] NetBatPowerHist;
        public double[] TempHist;
        public double[] DiskReadHist;
        public double[] DiskWriteHist;
        public double[] NetDownHist;
        public double[] NetUpHist;
    }

    /// <summary>60 秒时间对齐环形缓冲（30 点 × 2 秒）。</summary>
    internal sealed class TelemetryRingBuffer
    {
        private readonly int _cap;
        private readonly object _lock = new object();
        private readonly List<double> _cpuLoad;
        private readonly List<double> _powerW;
        private readonly List<double> _cpuPkgW;
        private readonly List<double> _netBatW;
        private readonly List<double> _tempC;
        private readonly List<double> _diskR;
        private readonly List<double> _diskW;
        private readonly List<double> _netDn;
        private readonly List<double> _netUp;

        public TelemetryRingBuffer(int capacity)
        {
            _cap = Math.Max(10, capacity);
            _cpuLoad = new List<double>(_cap);
            _powerW  = new List<double>(_cap);
            _cpuPkgW = new List<double>(_cap);
            _netBatW = new List<double>(_cap);
            _tempC   = new List<double>(_cap);
            _diskR   = new List<double>(_cap);
            _diskW   = new List<double>(_cap);
            _netDn   = new List<double>(_cap);
            _netUp   = new List<double>(_cap);
        }

        public void Push(double cpuLoad, double powerW, double cpuPkgW, double netBatW, double tempC, double diskR, double diskW, double netDn, double netUp)
        {
            lock (_lock)
            {
                AddTrim(_cpuLoad, cpuLoad);
                AddTrim(_powerW,  powerW);
                AddTrim(_cpuPkgW, cpuPkgW);
                AddTrim(_netBatW, netBatW);
                AddTrim(_tempC,   tempC);
                AddTrim(_diskR,   diskR);
                AddTrim(_diskW,   diskW);
                AddTrim(_netDn,   netDn);
                AddTrim(_netUp,   netUp);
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
                s.CpuPkgHist      = _cpuPkgW.ToArray();
                s.NetBatPowerHist = _netBatW.ToArray();
                s.TempHist        = _tempC.ToArray();
                s.DiskReadHist    = _diskR.ToArray();
                s.DiskWriteHist   = _diskW.ToArray();
                s.NetDownHist     = _netDn.ToArray();
                s.NetUpHist       = _netUp.ToArray();
            }
        }
    }
}
