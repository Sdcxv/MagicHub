using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace HwCharge
{
    internal sealed class CompositeFanController : IFanController
    {
        private readonly List<IFanController> _children = new List<IFanController>();
        private readonly Dictionary<string, IFanController> _owners = new Dictionary<string, IFanController>(StringComparer.OrdinalIgnoreCase);
        private readonly object _lock = new object();

        public CompositeFanController(IEnumerable<IFanController> controllers)
        {
            if (controllers == null) return;
            foreach (IFanController c in controllers)
            {
                if (c != null) _children.Add(c);
            }
        }

        public int ChildCount { get { return _children.Count; } }
        public string Name { get { return "CompositeFanController"; } }
        public int Priority { get { return 90; } }

        public bool CanRead
        {
            get
            {
                for (int i = 0; i < _children.Count; i++)
                {
                    if (_children[i].CanRead) return true;
                }
                return false;
            }
        }

        public bool CanControl
        {
            get
            {
                for (int i = 0; i < _children.Count; i++)
                {
                    if (_children[i].CanControl) return true;
                }
                return false;
            }
        }

        public List<FanChannelSample> ReadFans()
        {
            List<FanChannelSample> result = new List<FanChannelSample>();
            lock (_lock)
            {
                for (int i = 0; i < _children.Count; i++)
                {
                    IFanController child = _children[i];
                    List<FanChannelSample> samples = null;
                    try { samples = child.ReadFans(); } catch { }
                    if (samples == null) continue;
                    for (int j = 0; j < samples.Count; j++)
                    {
                        FanChannelSample s = samples[j];
                        if (s == null) continue;
                        result.Add(s);
                        if (!string.IsNullOrEmpty(s.Id))
                        {
                            _owners[s.Id] = child;
                        }
                    }
                }
            }
            return result;
        }

        public bool SetDuty(string id, int pct)
        {
            if (string.IsNullOrEmpty(id)) return false;

            IFanController owner = null;
            lock (_lock)
            {
                _owners.TryGetValue(id, out owner);
            }

            if (owner != null)
            {
                try { return owner.SetDuty(id, pct); }
                catch { return false; }
            }

            for (int i = 0; i < _children.Count; i++)
            {
                if (!_children[i].CanControl) continue;
                try
                {
                    if (_children[i].SetDuty(id, pct))
                    {
                        lock (_lock) { _owners[id] = _children[i]; }
                        return true;
                    }
                }
                catch { }
            }
            return false;
        }

        public bool RestoreAllAuto()
        {
            bool allOk = true;
            for (int i = 0; i < _children.Count; i++)
            {
                try
                {
                    if (!_children[i].RestoreAllAuto()) allOk = false;
                }
                catch
                {
                    allOk = false;
                }
            }
            return allOk;
        }
    }

    internal sealed class FanCurveService : IDisposable
    {
        private readonly object _lock = new object();
        private readonly IFanController _controller;
        private readonly Dictionary<string, FanCurveConfig> _configs = new Dictionary<string, FanCurveConfig>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FanCurveChannelState> _states = new Dictionary<string, FanCurveChannelState>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _groups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _tempSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _lastAppliedDuty = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private DateTime _resumeReapplyAfterUtc = DateTime.MinValue;
        private bool _eventsHooked;
        private bool _disposed;

        private volatile bool _enabled;

        public FanPreset CurrentPreset { get; set; }
        public FanTempSourceMode TempSourceMode { get; private set; }
        public bool LinkedToPerfTier { get; set; }
        public bool Enabled
        {
            get { return _enabled; }
            set { lock (_lock) { _enabled = value; } }
        }
        public IFanController Controller { get { return _controller; } }
        public Dictionary<string, FanCurveConfig> ChannelConfigs { get { return _configs; } }
        public Dictionary<string, FanCurveChannelState> ChannelStates { get { return _states; } }

        public FanCurveService(IFanController controller)
        {
            _controller = controller;
            CurrentPreset = FanPreset.Normal;
            TempSourceMode = FanTempSourceMode.MaxCpuGpu;
            LinkedToPerfTier = true;
            Enabled = false;
            HookLifecycleEvents();
        }

        public void SetTempSourceMode(FanTempSourceMode mode)
        {
            lock (_lock)
            {
                TempSourceMode = mode;
                string ts = ModeToTempSource(mode);
                List<string> keys = new List<string>(_tempSources.Keys);
                for (int i = 0; i < keys.Count; i++)
                {
                    string k = keys[i];
                    string grp = "Cpu";
                    _groups.TryGetValue(k, out grp);
                    if (!string.Equals(grp, "Gpu", StringComparison.OrdinalIgnoreCase))
                    {
                        _tempSources[k] = ts;
                    }
                }
                _lastAppliedDuty.Clear();
            }
        }

        private static string ModeToTempSource(FanTempSourceMode mode)
        {
            if (mode == FanTempSourceMode.Cpu) return "CpuPkg";
            if (mode == FanTempSourceMode.Gpu) return "GpuCore";
            if (mode == FanTempSourceMode.SystemMax) return "SystemMax";
            return "MaxCpuGpu";
        }

        private void HookLifecycleEvents()
        {
            try
            {
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _eventsHooked = true;
            }
            catch { }
        }

        private void UnhookLifecycleEvents()
        {
            if (!_eventsHooked) return;
            _eventsHooked = false;
            try { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; } catch { }
            try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        }

        private void OnProcessExit(object sender, EventArgs e)
        {
            RestoreAllAuto();
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                RestoreAllAuto();
            }
            else if (e.Mode == PowerModes.Resume)
            {
                lock (_lock)
                {
                    _resumeReapplyAfterUtc = DateTime.UtcNow.AddSeconds(3.0);
                    _lastAppliedDuty.Clear();
                }
            }
        }

        public void ConfigureFromProfile(DeviceProfile profile, List<FanChannelSample> detectedFans, FanPreset preset)
        {
            lock (_lock)
            {
                CurrentPreset = preset;
                _configs.Clear();
                _states.Clear();
                _groups.Clear();
                _tempSources.Clear();
                _lastAppliedDuty.Clear();

                if (detectedFans == null || detectedFans.Count == 0) return;

                for (int i = 0; i < detectedFans.Count; i++)
                {
                    FanChannelSample fan = detectedFans[i];
                    if (fan == null || string.IsNullOrEmpty(fan.Id) || !fan.CanControl || fan.IsPump || fan.IsGpu) continue;

                    FanChannelSpec spec = FindMatchingSpec(profile, fan);
                    if (spec != null && !spec.CanControl) continue;

                    // 主板 SuperIO 测速空口（0 RPM）跳过手动接管，保持 BIOS 原生自动模式
                    if (fan.Id.StartsWith("lpc/nct/", StringComparison.OrdinalIgnoreCase) && fan.Rpm == 0) continue;
                    string group = InferGroup(fan, spec);
                    string tempSource = ModeToTempSource(TempSourceMode);
                    int minDuty = (spec != null && spec.MinDutyPct >= 0 && spec.MinDutyPct <= 100)
                        ? spec.MinDutyPct
                        : (group == "Gpu" ? 30 : 25);

                    FanCurveConfig cfg = new FanCurveConfig();
                    cfg.ChannelId = fan.Id;
                    cfg.MinDutyPct = minDuty;
                    cfg.Points = FanCurveEngine.GetDefaultCurve(preset, group);
                    cfg.EmergencyTempC = (group == "Gpu") ? 88
                                       : ((profile != null && profile.Id == "morefine-m600-rembrandt") ? 92 : 95);

                    _configs[fan.Id] = cfg;
                    _states[fan.Id] = new FanCurveChannelState();
                    _groups[fan.Id] = group;
                    _tempSources[fan.Id] = tempSource;
                }
            }
        }

        private static FanChannelSpec FindMatchingSpec(DeviceProfile profile, FanChannelSample fan)
        {
            if (profile == null || profile.FanChannels == null) return null;
            for (int i = 0; i < profile.FanChannels.Count; i++)
            {
                FanChannelSpec s = profile.FanChannels[i];
                if (s == null) continue;
                if (string.Equals(s.HwId, fan.Id, StringComparison.OrdinalIgnoreCase)) return s;
            }
            for (int i = 0; i < profile.FanChannels.Count; i++)
            {
                FanChannelSpec s = profile.FanChannels[i];
                if (s == null) continue;
                if (!string.IsNullOrEmpty(s.Label) && string.Equals(s.Label, fan.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return s;
                }
            }
            return null;
        }

        private static string InferGroup(FanChannelSample fan, FanChannelSpec spec)
        {
            if (spec != null && !string.IsNullOrEmpty(spec.Group)) return spec.Group;
            string id = (fan.Id ?? "").ToLowerInvariant();
            string name = (fan.Name ?? "").ToLowerInvariant();
            if (id.StartsWith("nvml") || id.StartsWith("nvapi") || name.Contains("gpu")) return "Gpu";
            if (name.Contains("cpu")) return "Cpu";
            return "Chassis";
        }

        private static string InferTempSource(string group, FanChannelSpec spec)
        {
            if (spec != null && !string.IsNullOrEmpty(spec.TempSource))
            {
                string ts = spec.TempSource.Trim();
                if (string.Equals(ts, "CpuPkg", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ts, "GpuCore", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(ts, "MaxCpuGpu", StringComparison.OrdinalIgnoreCase))
                {
                    return ts;
                }
                if (ts.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0) return "GpuCore";
                if (ts.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0) return "CpuPkg";
            }
            if (string.Equals(group, "Gpu", StringComparison.OrdinalIgnoreCase)) return "GpuCore";
            if (string.Equals(group, "Cpu", StringComparison.OrdinalIgnoreCase)) return "CpuPkg";
            return "MaxCpuGpu";
        }

        public void ApplyPreset(FanPreset preset)
        {
            List<FanCurvePoint> custom = SettingsStore.GetCustomFanCurve(preset);
            ApplyCurveInternal(preset, custom);
        }

        public void ApplyCustomCurve(FanPreset preset, List<FanCurvePoint> customPoints)
        {
            ApplyCurveInternal(preset, customPoints);
        }

        private void ApplyCurveInternal(FanPreset preset, List<FanCurvePoint> customPoints)
        {
            List<FanCurvePoint> safeCustom = FanCurveEngine.SanitizeCurve(customPoints);
            lock (_lock)
            {
                CurrentPreset = preset;
                foreach (KeyValuePair<string, FanCurveConfig> kv in _configs)
                {
                    string group = "Cpu";
                    _groups.TryGetValue(kv.Key, out group);
                    if (safeCustom != null && safeCustom.Count >= 2)
                        kv.Value.Points = ClonePoints(safeCustom);
                    else
                        kv.Value.Points = FanCurveEngine.GetDefaultCurve(preset, group);
                }
                // 切换预设或修改曲线时重置通道状态，避免恒温下滞回阻止降占空比
                List<string> stateKeys = new List<string>(_states.Keys);
                for (int i = 0; i < stateKeys.Count; i++)
                {
                    _states[stateKeys[i]] = new FanCurveChannelState();
                }
                _lastAppliedDuty.Clear();
            }
        }

        private static List<FanCurvePoint> ClonePoints(List<FanCurvePoint> src)
        {
            List<FanCurvePoint> copy = new List<FanCurvePoint>(src.Count);
            for (int i = 0; i < src.Count; i++)
                copy.Add(new FanCurvePoint(src[i].TempC, src[i].DutyPct));
            return copy;
        }

        public int Tick(double cpuTempC, double gpuTempC, double dtSec)
        {
            double sysMax = Math.Max(cpuTempC, gpuTempC);
            return Tick(cpuTempC, gpuTempC, sysMax, dtSec);
        }

        public int Tick(double cpuTempC, double gpuTempC, double sysMaxTempC, double dtSec)
        {
            int updated = 0;
            lock (_lock)
            {
                if (_disposed || !_enabled || _controller == null || !_controller.CanControl || DateTime.UtcNow < _resumeReapplyAfterUtc)
                    return 0;

                foreach (KeyValuePair<string, FanCurveConfig> kv in _configs)
                {
                    string id = kv.Key;
                    FanCurveConfig cfg = kv.Value;
                    FanCurveChannelState state;
                    if (!_states.TryGetValue(id, out state)) continue;

                    string src = "CpuPkg";
                    _tempSources.TryGetValue(id, out src);

                    double temp = SelectTemperature(src, cpuTempC, gpuTempC, sysMaxTempC);
                    if (double.IsNaN(temp) || double.IsInfinity(temp) || temp <= 0.0) continue;

                    bool isEmergency;
                    int duty = state.Evaluate(temp, dtSec, cfg, out isEmergency);
                    if (isEmergency) duty = 100;

                    int prevDuty;
                    bool hasPrev = _lastAppliedDuty.TryGetValue(id, out prevDuty);
                    if (!isEmergency && hasPrev && prevDuty == duty) continue;

                    bool ok = false;
                    try { ok = _controller.SetDuty(id, duty); } catch { }
                    if (ok)
                    {
                        _lastAppliedDuty[id] = duty;
                        updated++;
                    }
                    else
                    {
                        _lastAppliedDuty.Remove(id);
                    }
                }
            }
            return updated;
        }

        private static double SelectTemperature(string source, double cpuTempC, double gpuTempC, double sysMaxTempC)
        {
            if (string.Equals(source, "SystemMax", StringComparison.OrdinalIgnoreCase))
                return sysMaxTempC > 0 ? sysMaxTempC : Math.Max(cpuTempC, gpuTempC);
            bool cpuValid = !double.IsNaN(cpuTempC) && !double.IsInfinity(cpuTempC) && cpuTempC > 0.0;
            bool gpuValid = !double.IsNaN(gpuTempC) && !double.IsInfinity(gpuTempC) && gpuTempC > 0.0;

            if (string.Equals(source, "GpuCore", StringComparison.OrdinalIgnoreCase))
            {
                return gpuValid ? gpuTempC : (cpuValid ? cpuTempC : -1.0);
            }
            if (string.Equals(source, "MaxCpuGpu", StringComparison.OrdinalIgnoreCase))
            {
                if (cpuValid && gpuValid) return Math.Max(cpuTempC, gpuTempC);
                if (cpuValid) return cpuTempC;
                if (gpuValid) return gpuTempC;
                return -1.0;
            }
            return cpuValid ? cpuTempC : (gpuValid ? gpuTempC : -1.0);
        }

        public void PauseAndRestoreAllAuto()
        {
            lock (_lock)
            {
                _enabled = false;
                _lastAppliedDuty.Clear();
                if (_controller != null)
                {
                    try { _controller.RestoreAllAuto(); } catch { }
                }
            }
        }

        public void RestoreAllAuto()
        {
            lock (_lock)
            {
                _lastAppliedDuty.Clear();
                if (_controller != null)
                {
                    try { _controller.RestoreAllAuto(); } catch { }
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _enabled = false;
            }
            UnhookLifecycleEvents();
            RestoreAllAuto();
        }
    }
}
