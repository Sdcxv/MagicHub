using System;
using System.Collections.Generic;

namespace HwCharge
{
    internal enum PerfTier
    {
        QuietMeeting = 0,
        BalancedOffice = 1,
        FullBoost = 2
    }

    internal enum NahimicAudioMode
    {
        Unavailable = -1,
        Smart = 0,
        Communication = 1,
        Music = 2,
        PureOff = 3
    }

    internal sealed class ThermalZoneSample
    {
        public string Name = "";
        public double TempC;

        public ThermalZoneSample() { }

        public ThermalZoneSample(string name, double tempC)
        {
            Name = name ?? "";
            TempC = tempC;
        }
    }

    internal sealed class FanChannelSample
    {
        public string Id = "";
        public string Name = "";
        public int Rpm = -1;
        public int DutyPct = -1;
        public bool CanControl;
        public bool IsPump;
        public bool IsGpu;

        public FanChannelSample() { }

        public FanChannelSample(string id, string name, int rpm, int dutyPct, bool canControl)
        {
            Id = id ?? "";
            Name = name ?? "";
            Rpm = rpm;
            DutyPct = dutyPct;
            CanControl = canControl;
        }
    }

    internal sealed class GpuSample
    {
        public string Name = "";
        public bool IsDiscrete;
        public int Load3dPct;
        public int TempC = -1;
        public int HotspotTempC = -1;
        public double PowerWatts = -1;
        public double PowerLimitWatts = -1;
        public int VramUsedMb;
        public int VramTotalMb;
        public int CoreClockMHz = 0;
        public int MemoryClockMHz = 0;
        public int CoreVoltageMv = 0;
        public int FanRpm = -1;
        public int FanDutyPct = -1;
        public string ThrottleHint = "";
        public bool FromAfterburner = false;
    }

    internal interface IPowerTuner
    {
        string Name { get; }
        int Priority { get; }
        bool SupportsHardwareLimits { get; }
        bool SupportsTempLimit { get; }
        SmuLimits ReadLimits();
        string ApplyPreset(TuningPreset preset, DeviceProfile profile, out bool ok);
        string ApplyCustom(int stapmW, int fastW, int slowW, int tctlC, out bool ok);
        PerfTier ReadPerfTier(bool onAc);
        bool ApplyPerfTier(PerfTier tier, bool onAc);
        int GetMaxFreqMhz(bool onAc);
        bool SetMaxFreqMhz(bool onAc, int mhz);
    }

    internal interface IBatteryChargeController
    {
        string Name { get; }
        int Priority { get; }
        bool IsSupported { get; }
        ChargeLimit GetLimit();
        ChargeLimit SetLimit(byte lower, byte upper);
        void ResetAccessBackoff();
    }

    internal interface IFanController
    {
        string Name { get; }
        int Priority { get; }
        bool CanRead { get; }
        bool CanControl { get; }
        List<FanChannelSample> ReadFans();
        bool SetDuty(string id, int pct);
        bool RestoreAllAuto();
    }

    internal interface IAudioProfileController
    {
        string Name { get; }
        int Priority { get; }
        bool IsSupported { get; }
        NahimicAudioMode ReadMode();
        bool ApplyMode(NahimicAudioMode mode);
    }

    internal interface IOemExtrasController
    {
        string Name { get; }
        int Priority { get; }
        bool IsSupported { get; }
        bool? GetFnLock();
        bool SetFnLock(bool standardFKeys);
        bool SetKbdBacklight(int level);
        int GetKbdTimeout();
        bool SetKbdTimeout(int seconds);
        bool SetMicLed(bool muted);
    }
}
