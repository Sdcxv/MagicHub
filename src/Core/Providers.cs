using System;
using System.Collections.Generic;

namespace HwCharge
{
    internal sealed class HonorPowerTuner : IPowerTuner
    {
        public string Name { get { return "HonorPowerTuner"; } }
        public int Priority { get { return 100; } }
        public bool SupportsHardwareLimits { get { return true; } }
        public bool SupportsTempLimit { get { return true; } }

        public SmuLimits ReadLimits()
        {
            return SmuTuner.Read();
        }

        public string ApplyPreset(TuningPreset preset, DeviceProfile profile, out bool ok)
        {
            int stapmW, fastW, slowW, tctlC, maxFreqMhz;
            SmuTuner.GetPresetParams(preset, profile, out stapmW, out fastW, out slowW, out tctlC, out maxFreqMhz);
            return SmuTuner.ApplyWithStatus(stapmW, fastW, slowW, tctlC, out ok);
        }

        public string ApplyCustom(int stapmW, int fastW, int slowW, int tctlC, out bool ok)
        {
            return SmuTuner.ApplyWithStatus(stapmW, fastW, slowW, tctlC, out ok);
        }

        public PerfTier ReadPerfTier(bool onAc)
        {
            return HardwareControls.ReadCurrentPerfTier(onAc);
        }

        public bool ApplyPerfTier(PerfTier tier, bool onAc)
        {
            return HardwareControls.ApplyPerfTier(tier, onAc);
        }

        public int GetMaxFreqMhz(bool onAc)
        {
            return HardwareControls.GetMaxProcessorFreqMhz(onAc);
        }

        public bool SetMaxFreqMhz(bool onAc, int mhz)
        {
            return HardwareControls.SetMaxProcessorFreqMhz(onAc, mhz);
        }
    }

    internal sealed class AmdSmuPowerTuner : IPowerTuner
    {
        public string Name { get { return "AmdSmuPowerTuner"; } }
        public int Priority { get { return 80; } }
        public bool SupportsHardwareLimits { get { return true; } }
        public bool SupportsTempLimit { get { return true; } }
        // M600 的 BIOS 会把 STAPM 回读钳在 35 W，仅在确认命中 35W 钳位特征时补偿界面显示
        public bool PreferRequestedStapm { get; set; }
        private volatile int _requestedStapmW;

        public SmuLimits ReadLimits()
        {
            SmuLimits r = SmuTuner.Read();
            int reqW = _requestedStapmW;
            if (PreferRequestedStapm && r != null && r.Ok && reqW > 35
                && r.StapmLimit >= 34.0 && r.StapmLimit <= 36.0
                && r.SlowLimit >= reqW - 1.5)
            {
                r.StapmLimit = reqW;
            }
            return r;
        }

        public string ApplyPreset(TuningPreset preset, DeviceProfile profile, out bool ok)
        {
            if (profile != null)
            {
                SmuTuner.SetActiveBounds(profile.MinPowerW, profile.MaxPowerW, profile.MinTempC, profile.MaxTempC);
            }
            int stapmW, fastW, slowW, tctlC, maxFreqMhz;
            SmuTuner.GetPresetParams(preset, profile, out stapmW, out fastW, out slowW, out tctlC, out maxFreqMhz);
            string res = SmuTuner.ApplyWithStatus(stapmW, fastW, slowW, tctlC, out ok);
            if (PreferRequestedStapm && ok && stapmW > 0) _requestedStapmW = stapmW;
            return res;
        }

        public string ApplyCustom(int stapmW, int fastW, int slowW, int tctlC, out bool ok)
        {
            string res = SmuTuner.ApplyWithStatus(stapmW, fastW, slowW, tctlC, out ok);
            if (PreferRequestedStapm && ok && stapmW > 0) _requestedStapmW = stapmW;
            return res;
        }

        public PerfTier ReadPerfTier(bool onAc)
        {
            return HardwareControls.ReadCurrentPerfTier(onAc);
        }

        public bool ApplyPerfTier(PerfTier tier, bool onAc)
        {
            uint boost, fmax, cool;
            switch (tier)
            {
                case PerfTier.QuietMeeting:
                    boost = 4; fmax = 3800; cool = 0;
                    break;
                case PerfTier.BalancedOffice:
                    boost = 4; fmax = 0; cool = 1;
                    break;
                default:
                    boost = 2; fmax = 0; cool = 1;
                    break;
            }
            return HardwareControls.ApplyPowerPolicyRaw(onAc, boost, fmax, cool, null);
        }

        public int GetMaxFreqMhz(bool onAc)
        {
            return HardwareControls.GetMaxProcessorFreqMhz(onAc);
        }

        public bool SetMaxFreqMhz(bool onAc, int mhz)
        {
            return HardwareControls.SetMaxProcessorFreqMhz(onAc, mhz);
        }
    }

    internal sealed class IntelRaplPowerTuner : IPowerTuner
    {
        private readonly IntelRaplReader _reader;

        public IntelRaplPowerTuner(IntelRaplReader reader)
        {
            _reader = reader;
        }

        public string Name { get { return "IntelRaplPowerTuner"; } }
        public int Priority { get { return 85; } }
        public bool SupportsHardwareLimits { get { return _reader != null && _reader.IsAvailable; } }
        public bool SupportsTempLimit { get { return false; } }

        public SmuLimits ReadLimits()
        {
            if (_reader == null)
            {
                SmuLimits r = new SmuLimits();
                r.Ok = false;
                r.Error = "Intel RAPL 未初始化";
                return r;
            }
            return _reader.ReadLimits();
        }

        public string ApplyPreset(TuningPreset preset, DeviceProfile profile, out bool ok)
        {
            if (_reader == null)
            {
                ok = false;
                return "Intel RAPL 未初始化";
            }
            PowerPresetSpec spec = null;
            if (profile != null)
            {
                if (preset == TuningPreset.Quiet) spec = profile.Quiet;
                else if (preset == TuningPreset.Performance) spec = profile.Performance;
                else spec = profile.Balanced;
            }
            int pl1 = (spec != null && spec.SustainedW > 0) ? spec.SustainedW : 125;
            int pl2 = (spec != null && spec.FastW > 0) ? spec.FastW : 181;
            int slow = (spec != null && spec.SlowW > 0) ? spec.SlowW : pl1;
            int tctl = (spec != null && spec.TctlC > 0) ? spec.TctlC : 95;
            return _reader.ApplyCustom(pl1, pl2, slow, tctl, out ok);
        }

        public string ApplyCustom(int stapmW, int fastW, int slowW, int tctlC, out bool ok)
        {
            if (_reader == null)
            {
                ok = false;
                return "Intel RAPL 未初始化";
            }
            return _reader.ApplyCustom(stapmW, fastW, slowW, tctlC, out ok);
        }

        public PerfTier ReadPerfTier(bool onAc)
        {
            return HardwareControls.ReadCurrentPerfTier(onAc);
        }

        public bool ApplyPerfTier(PerfTier tier, bool onAc)
        {
            uint boost, fmax, cool;
            switch (tier)
            {
                case PerfTier.QuietMeeting:
                    boost = 4; fmax = 3800; cool = 0;
                    break;
                case PerfTier.BalancedOffice:
                    boost = 4; fmax = 0; cool = 1;
                    break;
                default:
                    boost = 2; fmax = 0; cool = 1;
                    break;
            }
            return HardwareControls.ApplyPowerPolicyRaw(onAc, boost, fmax, cool, null);
        }

        public int GetMaxFreqMhz(bool onAc)
        {
            return HardwareControls.GetMaxProcessorFreqMhz(onAc);
        }

        public bool SetMaxFreqMhz(bool onAc, int mhz)
        {
            return HardwareControls.SetMaxProcessorFreqMhz(onAc, mhz);
        }
    }

    internal sealed class WindowsPowerPlanTuner : IPowerTuner
    {
        public string Name { get { return "WindowsPowerPlanTuner"; } }
        public int Priority { get { return 10; } }
        public bool SupportsHardwareLimits { get { return false; } }
        public bool SupportsTempLimit { get { return false; } }

        public SmuLimits ReadLimits()
        {
            SmuLimits r = new SmuLimits();
            r.Ok = false;
            r.Error = "当前设备使用 Windows 电源计划";
            return r;
        }

        public string ApplyPreset(TuningPreset preset, DeviceProfile profile, out bool ok)
        {
            bool onAc = true;
            try
            {
                BatteryPowerStatus bps = WmiBatteryClient.GetBatteryPowerStatus();
                if (bps.Available) onAc = bps.OnAc;
            }
            catch { }

            PerfTier tier = PerfTier.BalancedOffice;
            if (preset == TuningPreset.Quiet) tier = PerfTier.QuietMeeting;
            else if (preset == TuningPreset.Performance) tier = PerfTier.FullBoost;

            ok = ApplyPerfTier(tier, onAc);
            return ok ? "已切换 Windows 电源档位" : "切换 Windows 电源档位失败";
        }

        public string ApplyCustom(int stapmW, int fastW, int slowW, int tctlC, out bool ok)
        {
            ok = false;
            return "当前设备不支持自定义功耗墙";
        }

        public PerfTier ReadPerfTier(bool onAc)
        {
            return HardwareControls.ReadCurrentPerfTier(onAc);
        }

        public bool ApplyPerfTier(PerfTier tier, bool onAc)
        {
            uint boost, fmax, cool;
            switch (tier)
            {
                case PerfTier.QuietMeeting:
                    boost = 4; fmax = 3800; cool = 0;
                    break;
                case PerfTier.BalancedOffice:
                    boost = 4; fmax = 0; cool = 1;
                    break;
                default:
                    boost = 2; fmax = 0; cool = 1;
                    break;
            }
            return HardwareControls.ApplyPowerPolicyRaw(onAc, boost, fmax, cool, null);
        }

        public int GetMaxFreqMhz(bool onAc)
        {
            return HardwareControls.GetMaxProcessorFreqMhz(onAc);
        }

        public bool SetMaxFreqMhz(bool onAc, int mhz)
        {
            return HardwareControls.SetMaxProcessorFreqMhz(onAc, mhz);
        }
    }

    internal sealed class HonorBatteryChargeController : IBatteryChargeController
    {
        public string Name { get { return "HonorBatteryChargeController"; } }
        public int Priority { get { return 100; } }
        public bool IsSupported { get { return true; } }

        public ChargeLimit GetLimit()
        {
            return WmiBatteryClient.GetLimit();
        }

        public ChargeLimit SetLimit(byte lower, byte upper)
        {
            return WmiBatteryClient.SetLimit(lower, upper);
        }

        public void ResetAccessBackoff()
        {
            WmiBatteryClient.ResetAccessBackoff();
        }
    }

    internal sealed class NullBatteryChargeController : IBatteryChargeController
    {
        public string Name { get { return "NullBatteryChargeController"; } }
        public int Priority { get { return 0; } }
        public bool IsSupported { get { return false; } }

        public ChargeLimit GetLimit()
        {
            return new ChargeLimit();
        }

        public ChargeLimit SetLimit(byte lower, byte upper)
        {
            return new ChargeLimit();
        }

        public void ResetAccessBackoff() { }
    }

    internal sealed class HonorFanReadOnlyController : IFanController
    {
        public string Name { get { return "HonorFanReadOnlyController"; } }
        public int Priority { get { return 100; } }
        public bool CanRead { get { return true; } }
        public bool CanControl { get { return false; } }

        public List<FanChannelSample> ReadFans()
        {
            List<FanChannelSample> list = new List<FanChannelSample>(2);
            int rpm0 = HardwareControls.GetFanRpm(0);
            int rpm1 = HardwareControls.GetFanRpm(1);
            list.Add(new FanChannelSample("ec/0x0208/0", "CPU 左风扇", rpm0, -1, false));
            list.Add(new FanChannelSample("ec/0x0208/1", "CPU 右风扇", rpm1, -1, false));
            return list;
        }

        public bool SetDuty(string id, int pct)
        {
            return false;
        }

        public bool RestoreAllAuto()
        {
            return true;
        }
    }

    internal sealed class NullFanController : IFanController
    {
        public string Name { get { return "NullFanController"; } }
        public int Priority { get { return 0; } }
        public bool CanRead { get { return false; } }
        public bool CanControl { get { return false; } }

        public List<FanChannelSample> ReadFans()
        {
            return new List<FanChannelSample>();
        }

        public bool SetDuty(string id, int pct)
        {
            return false;
        }

        public bool RestoreAllAuto()
        {
            return true;
        }
    }

    internal sealed class NahimicAudioProfileController : IAudioProfileController
    {
        private readonly bool _supported;

        public NahimicAudioProfileController()
        {
            _supported = (NahimicController.ReadCurrentMode() != NahimicAudioMode.Unavailable);
        }

        public string Name { get { return "NahimicAudioProfileController"; } }
        public int Priority { get { return 100; } }
        public bool IsSupported { get { return _supported; } }

        public NahimicAudioMode ReadMode()
        {
            return NahimicController.ReadCurrentMode();
        }

        public bool ApplyMode(NahimicAudioMode mode)
        {
            return NahimicController.ApplyMode(mode);
        }
    }

    internal sealed class NullAudioProfileController : IAudioProfileController
    {
        public string Name { get { return "NullAudioProfileController"; } }
        public int Priority { get { return 0; } }
        public bool IsSupported { get { return false; } }

        public NahimicAudioMode ReadMode()
        {
            return NahimicAudioMode.Unavailable;
        }

        public bool ApplyMode(NahimicAudioMode mode)
        {
            return false;
        }
    }

    internal sealed class HonorOemExtrasController : IOemExtrasController
    {
        public string Name { get { return "HonorOemExtrasController"; } }
        public int Priority { get { return 100; } }
        public bool IsSupported { get { return true; } }

        public bool? GetFnLock()
        {
            return HardwareControls.GetFnLock();
        }

        public bool SetFnLock(bool standardFKeys)
        {
            return HardwareControls.SetFnLock(standardFKeys);
        }

        public bool SetKbdBacklight(int level)
        {
            return HardwareControls.SetKeyboardBacklightLevel(level);
        }

        public int GetKbdTimeout()
        {
            return HardwareControls.GetKeyboardTimeoutSeconds();
        }

        public bool SetKbdTimeout(int seconds)
        {
            return HardwareControls.SetKeyboardTimeoutSeconds(seconds);
        }

        public bool SetMicLed(bool muted)
        {
            return HardwareControls.SetMicMuteLed(muted);
        }
    }

    internal sealed class NullOemExtrasController : IOemExtrasController
    {
        public string Name { get { return "NullOemExtrasController"; } }
        public int Priority { get { return 0; } }
        public bool IsSupported { get { return false; } }

        public bool? GetFnLock()
        {
            return null;
        }

        public bool SetFnLock(bool standardFKeys)
        {
            return false;
        }

        public bool SetKbdBacklight(int level)
        {
            return false;
        }

        public int GetKbdTimeout()
        {
            return -1;
        }

        public bool SetKbdTimeout(int seconds)
        {
            return false;
        }

        public bool SetMicLed(bool muted)
        {
            return false;
        }
    }

    internal sealed class HardwareContext
    {
        public HardwareFingerprint Fingerprint;
        public DeviceProfile Profile;
        public DeviceCapabilities Capabilities;
        public IPowerTuner PowerTuner;
        public IBatteryChargeController BatteryCharge;
        public IFanController FanController;
        public IAudioProfileController AudioController;
        public IOemExtrasController OemExtras;
        public bool ExternalDdcSupported;
        public NvidiaGpuProvider NvidiaGpu { get; private set; }
        public MsiAfterburnerClient Afterburner { get; private set; }
        public IntelRaplReader IntelRapl { get; private set; }
        public NuvotonFanController NuvotonFans { get; private set; }
        public MorefineEcFanController MorefineFan { get; private set; }
        public FanCurveService FanService { get; private set; }

        public static HardwareContext Create(HardwareFingerprint overrideFp = null, bool probeDdc = true)
        {
            HardwareContext ctx = new HardwareContext();
            HardwareFingerprint fp = overrideFp ?? HardwareFingerprinter.Detect();
            DeviceProfile profile = DeviceProfileRegistry.Match(fp);

            ctx.Fingerprint = fp;
            ctx.Profile = profile;

            SmuTuner.SetActiveBounds(profile.MinPowerW, profile.MaxPowerW, profile.MinTempC, profile.MaxTempC);

            // Nvidia NVML probe (fan writes disabled by default to respect MSI Afterburner)
            ctx.NvidiaGpu = new NvidiaGpuProvider();
            if (ctx.NvidiaGpu != null) ctx.NvidiaGpu.AllowGpuFanWrite = false;

            // MSI Afterburner probe (MAHMSharedMemory + Profiles\*.cfg + -Profile1..5)
            ctx.Afterburner = new MsiAfterburnerClient();

            // PowerTuner selection (highest priority wins)
            List<IPowerTuner> powerCandidates = new List<IPowerTuner>();
            powerCandidates.Add(new WindowsPowerPlanTuner());
            if (fp.CpuVendor == CpuVendorKind.Intel)
            {
                ctx.IntelRapl = new IntelRaplReader(WinRing0Bus.Instance, profile);
                powerCandidates.Add(new IntelRaplPowerTuner(ctx.IntelRapl));
            }
            if (profile.PowerBackend == PowerBackendKind.AmdSmu)
            {
                powerCandidates.Add(new AmdSmuPowerTuner());
                if (fp.HasHonorWmi)
                {
                    powerCandidates.Add(new HonorPowerTuner());
                }
            }
            ctx.PowerTuner = PickBestPower(powerCandidates);
            if (ctx.PowerTuner is AmdSmuPowerTuner && profile.Id == "morefine-m600-rembrandt")
                ((AmdSmuPowerTuner)ctx.PowerTuner).PreferRequestedStapm = true;

            // BatteryCharge selection
            List<IBatteryChargeController> batCandidates = new List<IBatteryChargeController>();
            batCandidates.Add(new NullBatteryChargeController());
            if (fp.HasHonorWmi && fp.HasBattery)
            {
                batCandidates.Add(new HonorBatteryChargeController());
            }
            ctx.BatteryCharge = PickBestBattery(batCandidates);

            // FanController selection
            List<IFanController> fanChildren = new List<IFanController>();
            if (fp.HasHonorWmi)
            {
                fanChildren.Add(new HonorFanReadOnlyController());
            }
            else if (!fp.HasBattery)
            {
                if (profile.Id == "morefine-m600-rembrandt")
                {
                    // M600：ITE EC-V14.6，经 WinRing0Bus 访问 0x62/0x66；指纹不通过时 CanControl=false。
                    ctx.MorefineFan = new MorefineEcFanController(WinRing0Bus.Instance);
                    fanChildren.Add(ctx.MorefineFan);
                }
                else
                {
                    ctx.NuvotonFans = NuvotonFanController.Probe(WinRing0Bus.Instance, profile, true);
                    if (ctx.NuvotonFans != null)
                    {
                        fanChildren.Add(ctx.NuvotonFans);
                    }
                }
                if (ctx.NvidiaGpu != null && ctx.NvidiaGpu.IsAvailable)
                {
                    fanChildren.Add(new NvidiaGpuFanController(ctx.NvidiaGpu));
                }
            }
            if (fanChildren.Count > 0)
            {
                ctx.FanController = new CompositeFanController(fanChildren);
            }
            else
            {
                ctx.FanController = new NullFanController();
            }

            // FanCurveService initialization
            ctx.FanService = new FanCurveService(ctx.FanController);
            if (ctx.FanController.CanRead)
            {
                try
                {
                    List<FanChannelSample> detected = ctx.FanController.ReadFans();
                    ctx.FanService.ConfigureFromProfile(profile, detected, FanPreset.Normal);
                }
                catch { }
            }

            // AudioController selection
            NahimicAudioProfileController nahimic = new NahimicAudioProfileController();
            if (nahimic.IsSupported)
            {
                ctx.AudioController = nahimic;
            }
            else
            {
                ctx.AudioController = new NullAudioProfileController();
            }

            // OemExtras selection
            List<IOemExtrasController> oemCandidates = new List<IOemExtrasController>();
            oemCandidates.Add(new NullOemExtrasController());
            if (fp.HasHonorWmi)
            {
                oemCandidates.Add(new HonorOemExtrasController());
            }
            ctx.OemExtras = PickBestOem(oemCandidates);

            DeviceCapabilities caps = DeviceCapabilities.HasWindowsPerfTiers;
            if (fp.HasBattery) caps |= DeviceCapabilities.HasBattery;
            if (ctx.BatteryCharge.IsSupported) caps |= DeviceCapabilities.HasChargeLimit;
            if (ctx.PowerTuner.SupportsHardwareLimits) caps |= DeviceCapabilities.HasCpuPowerLimit;
            if (ctx.FanController.CanRead) caps |= DeviceCapabilities.HasFanRead;
            if (ctx.FanController.CanControl) caps |= DeviceCapabilities.HasFanControl;
            if ((ctx.NvidiaGpu != null && ctx.NvidiaGpu.IsAvailable) || fp.HasDiscreteGpu) caps |= DeviceCapabilities.HasDiscreteGpu;
            if (ctx.NvidiaGpu != null && ctx.NvidiaGpu.CanControlFans) caps |= DeviceCapabilities.HasGpuFanControl;
            if (ctx.Afterburner != null && ctx.Afterburner.IsAvailable) caps |= DeviceCapabilities.HasAfterburner;
            if (ctx.AudioController.IsSupported) caps |= DeviceCapabilities.HasAudioProfiles;
            if (ctx.OemExtras.IsSupported) caps |= DeviceCapabilities.HasOemKeyboardExtras;
            ctx.Capabilities = caps;

            DisplayTopologyInfo disp = HardwareControls.QueryDisplayTopology();
            ctx.RefreshDisplayCapabilities(disp, probeDdc);

            return ctx;
        }

        public GpuSample ReadMergedPrimaryGpu()
        {
            MsiAfterburnerTelemetry ab = (Afterburner != null) ? Afterburner.ReadTelemetry() : null;
            GpuSample nv = (NvidiaGpu != null && NvidiaGpu.IsAvailable) ? NvidiaGpu.ReadPrimaryGpu() : null;
            if ((ab == null || !ab.Available) && nv == null) return null;

            GpuSample merged = (nv != null) ? nv : new GpuSample();
            merged.IsDiscrete = true;

            if (ab != null && ab.Available)
            {
                merged.FromAfterburner = true;
                if (!string.IsNullOrEmpty(ab.GpuName)) merged.Name = ab.GpuName;
                if (ab.TempC > 0) merged.TempC = ab.TempC;
                if (ab.HotspotTempC > 0) merged.HotspotTempC = ab.HotspotTempC;
                if (ab.LoadPct >= 0) merged.Load3dPct = ab.LoadPct;
                if (ab.PowerWatts >= 0.0) merged.PowerWatts = ab.PowerWatts;
                if (ab.VramUsedMb >= 0) merged.VramUsedMb = ab.VramUsedMb;
                if (ab.CoreClockMHz > 0) merged.CoreClockMHz = ab.CoreClockMHz;
                if (ab.CoreVoltageMv > 0) merged.CoreVoltageMv = ab.CoreVoltageMv;
                if (ab.FanDutyPct >= 0) merged.FanDutyPct = ab.FanDutyPct;
                if (ab.FanRpm >= 0) merged.FanRpm = ab.FanRpm;
            }
            return merged;
        }

        public void RefreshDisplayCapabilities(DisplayTopologyInfo disp, bool probeDdc)
        {
            if (disp.HasInternalPanel)
                Capabilities |= DeviceCapabilities.HasInternalPanel;
            else
                Capabilities &= ~DeviceCapabilities.HasInternalPanel;

            bool canSwitchHz = (disp.HasInternalPanel && !disp.IsCloned && disp.MaxHz > disp.MinHz) ||
                               (!disp.HasInternalPanel && disp.HasPrimaryExternalSwitchableHz);
            if (canSwitchHz)
                Capabilities |= DeviceCapabilities.HasSwitchableRefreshRate;
            else
                Capabilities &= ~DeviceCapabilities.HasSwitchableRefreshRate;

            if (probeDdc)
            {
                if (!disp.HasInternalPanel || disp.HasExternalMonitor)
                {
                    int pct = DdcDisplayHelper.GetPrimaryBrightnessPct();
                    ExternalDdcSupported = (pct >= 0);
                }
                else
                {
                    ExternalDdcSupported = false;
                }
            }

            if (ExternalDdcSupported)
                Capabilities |= DeviceCapabilities.HasDdcBrightness;
            else
                Capabilities &= ~DeviceCapabilities.HasDdcBrightness;
        }

        private static IPowerTuner PickBestPower(List<IPowerTuner> list)
        {
            IPowerTuner best = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                if (list[i].Priority > best.Priority) best = list[i];
            }
            return best;
        }

        private static IBatteryChargeController PickBestBattery(List<IBatteryChargeController> list)
        {
            IBatteryChargeController best = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                if (list[i].Priority > best.Priority) best = list[i];
            }
            return best;
        }

        private static IFanController PickBestFan(List<IFanController> list)
        {
            IFanController best = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                if (list[i].Priority > best.Priority) best = list[i];
            }
            return best;
        }

        private static IOemExtrasController PickBestOem(List<IOemExtrasController> list)
        {
            IOemExtrasController best = list[0];
            for (int i = 1; i < list.Count; i++)
            {
                if (list[i].Priority > best.Priority) best = list[i];
            }
            return best;
        }
    }
}
