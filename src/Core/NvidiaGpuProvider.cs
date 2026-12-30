using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HwCharge
{
    internal sealed class NvidiaGpuProvider : IDisposable
    {
        private const int NVML_SUCCESS = 0;
        private const int NVML_ERROR_NOT_SUPPORTED = 3;
        private const int NVML_ERROR_NO_PERMISSION = 4;
        private const int NVML_TEMPERATURE_GPU = 0;
        private const int NVML_CLOCK_GRAPHICS = 0;
        private const int NVML_CLOCK_MEM = 2;

        private static readonly string[] NvmlCandidatePaths = new string[]
        {
            @"C:\Windows\System32\nvml.dll",
            @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll",
            "nvml.dll"
        };

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlMemory
        {
            public ulong Total;
            public ulong Free;
            public ulong Used;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint Gpu;
            public uint Memory;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlNoArgFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetCountFn(out uint count);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetHandleByIndexFn(uint index, out IntPtr device);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetNameFn(IntPtr device, byte[] name, uint length);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetTempFn(IntPtr device, int sensorType, out uint temp);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetUintFn(IntPtr device, out uint val);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetClockFn(IntPtr device, int clockType, out uint clockMhz);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetUtilFn(IntPtr device, out NvmlUtilization util);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetMemFn(IntPtr device, out NvmlMemory mem);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetFanSpeedV2Fn(IntPtr device, uint fan, out uint speed);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlSetFanSpeedV2Fn(IntPtr device, uint fan, uint speed);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlSetDefaultFanSpeedV2Fn(IntPtr device, uint fan);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvmlGetUlongFn(IntPtr device, out ulong val);

        private readonly object _lock = new object();
        private IntPtr _hMod = IntPtr.Zero;
        private bool _inited;
        private bool _disposed;
        private IntPtr _primaryDevice = IntPtr.Zero;
        private string _primaryName = "";
        private int _fanCount;
        private bool _canControlFans;

        private NvmlNoArgFn _fnShutdown;
        private NvmlGetNameFn _fnName;
        private NvmlGetTempFn _fnTemp;
        private NvmlGetUintFn _fnPower;
        private NvmlGetUintFn _fnPowerLimit;
        private NvmlGetUlongFn _fnThrottle;
        private NvmlGetUtilFn _fnUtil;
        private NvmlGetMemFn _fnMem;
        private NvmlGetClockFn _fnClock;
        private NvmlGetUintFn _fnNumFans;
        private NvmlGetFanSpeedV2Fn _fnGetFanV2;
        private NvmlGetUintFn _fnGetFanLegacy;
        private NvmlSetFanSpeedV2Fn _fnSetFanV2;
        private NvmlSetDefaultFanSpeedV2Fn _fnSetDefaultFanV2;

        public NvidiaGpuProvider()
        {
            Initialize();
        }

        public bool IsAvailable { get { return _inited && _primaryDevice != IntPtr.Zero; } }
        public bool AllowGpuFanWrite { get; set; }
        public bool CanControlFans { get { return IsAvailable && AllowGpuFanWrite && _canControlFans; } }
        public string PrimaryGpuName { get { return _primaryName; } }
        public int FanCount { get { return _fanCount; } }

        private static T LoadProc<T>(IntPtr hMod, string name, string fallbackName) where T : class
        {
            IntPtr p = GetProcAddress(hMod, name);
            if (p == IntPtr.Zero && !string.IsNullOrEmpty(fallbackName))
            {
                p = GetProcAddress(hMod, fallbackName);
            }
            if (p == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        private void Initialize()
        {
            lock (_lock)
            {
                try
                {
                    for (int i = 0; i < NvmlCandidatePaths.Length; i++)
                    {
                        string path = NvmlCandidatePaths[i];
                        if (path.IndexOf('\\') >= 0 && !File.Exists(path)) continue;
                        _hMod = LoadLibrary(path);
                        if (_hMod != IntPtr.Zero) break;
                    }
                    if (_hMod == IntPtr.Zero) return;

                    NvmlNoArgFn fnInit = LoadProc<NvmlNoArgFn>(_hMod, "nvmlInit_v2", "nvmlInit");
                    _fnShutdown = LoadProc<NvmlNoArgFn>(_hMod, "nvmlShutdown", null);
                    NvmlGetCountFn fnCount = LoadProc<NvmlGetCountFn>(_hMod, "nvmlDeviceGetCount_v2", "nvmlDeviceGetCount");
                    NvmlGetHandleByIndexFn fnHandle = LoadProc<NvmlGetHandleByIndexFn>(_hMod, "nvmlDeviceGetHandleByIndex_v2", "nvmlDeviceGetHandleByIndex");
                    _fnName = LoadProc<NvmlGetNameFn>(_hMod, "nvmlDeviceGetName", null);
                    _fnTemp = LoadProc<NvmlGetTempFn>(_hMod, "nvmlDeviceGetTemperature", null);
                    _fnPower = LoadProc<NvmlGetUintFn>(_hMod, "nvmlDeviceGetPowerUsage", null);
                    _fnPowerLimit = LoadProc<NvmlGetUintFn>(_hMod, "nvmlDeviceGetEnforcedPowerLimit", "nvmlDeviceGetPowerManagementLimit");
                    _fnThrottle = LoadProc<NvmlGetUlongFn>(_hMod, "nvmlDeviceGetCurrentClocksThrottleReasons", null);
                    _fnUtil = LoadProc<NvmlGetUtilFn>(_hMod, "nvmlDeviceGetUtilizationRates", null);
                    _fnMem = LoadProc<NvmlGetMemFn>(_hMod, "nvmlDeviceGetMemoryInfo", null);
                    _fnClock = LoadProc<NvmlGetClockFn>(_hMod, "nvmlDeviceGetClockInfo", null);
                    _fnNumFans = LoadProc<NvmlGetUintFn>(_hMod, "nvmlDeviceGetNumFans", null);
                    _fnGetFanV2 = LoadProc<NvmlGetFanSpeedV2Fn>(_hMod, "nvmlDeviceGetFanSpeed_v2", null);
                    _fnGetFanLegacy = LoadProc<NvmlGetUintFn>(_hMod, "nvmlDeviceGetFanSpeed", null);
                    _fnSetFanV2 = LoadProc<NvmlSetFanSpeedV2Fn>(_hMod, "nvmlDeviceSetFanSpeed_v2", null);
                    _fnSetDefaultFanV2 = LoadProc<NvmlSetDefaultFanSpeedV2Fn>(_hMod, "nvmlDeviceSetDefaultFanSpeed_v2", null);

                    if (fnInit == null || fnCount == null || fnHandle == null)
                    {
                        CleanupUnlocked();
                        return;
                    }

                    if (fnInit() != NVML_SUCCESS)
                    {
                        CleanupUnlocked();
                        return;
                    }
                    _inited = true;

                    uint count = 0;
                    if (fnCount(out count) != NVML_SUCCESS || count == 0)
                    {
                        CleanupUnlocked();
                        return;
                    }

                    IntPtr dev = IntPtr.Zero;
                    if (fnHandle(0, out dev) != NVML_SUCCESS || dev == IntPtr.Zero)
                    {
                        CleanupUnlocked();
                        return;
                    }
                    _primaryDevice = dev;

                    if (_fnName != null)
                    {
                        byte[] buf = new byte[96];
                        if (_fnName(dev, buf, (uint)buf.Length) == NVML_SUCCESS)
                        {
                            int len = Array.IndexOf(buf, (byte)0);
                            if (len < 0) len = buf.Length;
                            _primaryName = Encoding.ASCII.GetString(buf, 0, len).Trim();
                        }
                    }

                    uint numFans = 0;
                    if (_fnNumFans != null && _fnNumFans(dev, out numFans) == NVML_SUCCESS && numFans > 0)
                    {
                        _fanCount = (int)numFans;
                    }
                    else if (_fnGetFanLegacy != null)
                    {
                        uint dummy;
                        if (_fnGetFanLegacy(dev, out dummy) == NVML_SUCCESS)
                        {
                            _fanCount = 0;
                        }
                    }

                    _canControlFans = (_fnSetFanV2 != null && _fnSetDefaultFanV2 != null && _fanCount > 0);
                }
                catch
                {
                    CleanupUnlocked();
                }
            }
        }

        public GpuSample ReadPrimaryGpu()
        {
            GpuSample sample = new GpuSample();
            if (!IsAvailable) return sample;

            lock (_lock)
            {
                if (_disposed || !_inited || _primaryDevice == IntPtr.Zero) return sample;
                try
                {
                    sample.Name = _primaryName;
                    sample.IsDiscrete = true;
                    sample.FanRpm = -1;

                    uint val;
                    if (_fnTemp != null && _fnTemp(_primaryDevice, NVML_TEMPERATURE_GPU, out val) == NVML_SUCCESS)
                    {
                        sample.TempC = (int)val;
                    }
                    if (_fnPower != null && _fnPower(_primaryDevice, out val) == NVML_SUCCESS)
                    {
                        sample.PowerWatts = val / 1000.0;
                    }
                    if (_fnPowerLimit != null && _fnPowerLimit(_primaryDevice, out val) == NVML_SUCCESS && val > 10000)
                    {
                        sample.PowerLimitWatts = val / 1000.0;
                    }
                    if (_fnThrottle != null)
                    {
                        ulong tr;
                        if (_fnThrottle(_primaryDevice, out tr) == NVML_SUCCESS)
                        {
                            if ((tr & 0x60UL) != 0) sample.ThrottleHint = "温控限频";
                            else if ((tr & 0x04UL) != 0) sample.ThrottleHint = "功耗上限";
                        }
                    }

                    NvmlUtilization util;
                    if (_fnUtil != null && _fnUtil(_primaryDevice, out util) == NVML_SUCCESS)
                    {
                        sample.Load3dPct = (int)util.Gpu;
                    }

                    NvmlMemory mem;
                    if (_fnMem != null && _fnMem(_primaryDevice, out mem) == NVML_SUCCESS)
                    {
                        sample.VramUsedMb = (int)(mem.Used / (1024UL * 1024UL));
                        sample.VramTotalMb = (int)(mem.Total / (1024UL * 1024UL));
                    }

                    if (_fnClock != null)
                    {
                        uint clk;
                        if (_fnClock(_primaryDevice, NVML_CLOCK_GRAPHICS, out clk) == NVML_SUCCESS)
                        {
                            sample.CoreClockMHz = (int)clk;
                        }
                        if (_fnClock(_primaryDevice, NVML_CLOCK_MEM, out clk) == NVML_SUCCESS)
                        {
                            sample.MemoryClockMHz = (int)clk;
                        }
                    }

                    if (_fanCount > 0 && _fnGetFanV2 != null)
                    {
                        uint duty;
                        if (_fnGetFanV2(_primaryDevice, 0, out duty) == NVML_SUCCESS)
                        {
                            sample.FanDutyPct = (int)duty;
                        }
                    }
                    else if (_fnGetFanLegacy != null)
                    {
                        uint duty;
                        if (_fnGetFanLegacy(_primaryDevice, out duty) == NVML_SUCCESS)
                        {
                            sample.FanDutyPct = (int)duty;
                        }
                    }
                }
                catch { }
            }
            return sample;
        }

        public List<FanChannelSample> ReadFans()
        {
            List<FanChannelSample> list = new List<FanChannelSample>();
            if (!IsAvailable) return list;

            lock (_lock)
            {
                if (_disposed || !_inited || _primaryDevice == IntPtr.Zero) return list;
                try
                {
                    if (_fanCount > 0 && _fnGetFanV2 != null)
                    {
                        for (int i = 0; i < _fanCount; i++)
                        {
                            uint duty = 0;
                            int pct = -1;
                            if (_fnGetFanV2(_primaryDevice, (uint)i, out duty) == NVML_SUCCESS)
                            {
                                pct = (int)duty;
                            }
                            string id = "nvml/0/fan/" + i.ToString();
                            string name = _fanCount == 1 ? "GPU 风扇" : ("GPU 风扇 " + (i + 1).ToString());
                            FanChannelSample s = new FanChannelSample(id, name, -1, pct, AllowGpuFanWrite && _canControlFans);
                            s.IsGpu = true;
                            list.Add(s);
                        }
                    }
                    else if (_fnGetFanLegacy != null)
                    {
                        uint duty = 0;
                        if (_fnGetFanLegacy(_primaryDevice, out duty) == NVML_SUCCESS)
                        {
                            FanChannelSample s = new FanChannelSample("nvml/0/fan/all", "GPU 风扇", -1, (int)duty, false);
                            s.IsGpu = true;
                            list.Add(s);
                        }
                    }
                }
                catch { }
            }
            return list;
        }

        public bool SetFanDuty(int fanIndex, int pct)
        {
            if (!CanControlFans) return false;
            if (fanIndex < 0 || fanIndex >= _fanCount) return false;
            if (pct < 0) pct = 0;
            else if (pct > 100) pct = 100;

            lock (_lock)
            {
                if (_disposed || !_inited || _primaryDevice == IntPtr.Zero || _fnSetFanV2 == null) return false;
                try
                {
                    int rc = _fnSetFanV2(_primaryDevice, (uint)fanIndex, (uint)pct);
                    if (rc == NVML_SUCCESS) return true;
                    if (rc == NVML_ERROR_NO_PERMISSION || rc == NVML_ERROR_NOT_SUPPORTED)
                    {
                        _canControlFans = false;
                    }
                    return false;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool RestoreAllFansAuto()
        {
            if (!IsAvailable) return false;
            lock (_lock)
            {
                if (_disposed || !_inited || _primaryDevice == IntPtr.Zero || _fnSetDefaultFanV2 == null || _fanCount <= 0)
                {
                    return true;
                }
                bool allOk = true;
                try
                {
                    for (int i = 0; i < _fanCount; i++)
                    {
                        int rc = _fnSetDefaultFanV2(_primaryDevice, (uint)i);
                        if (rc != NVML_SUCCESS)
                        {
                            if (rc == NVML_ERROR_NO_PERMISSION || rc == NVML_ERROR_NOT_SUPPORTED)
                            {
                                _canControlFans = false;
                            }
                            allOk = false;
                        }
                    }
                }
                catch
                {
                    allOk = false;
                }
                return allOk;
            }
        }

        private void CleanupUnlocked()
        {
            _primaryDevice = IntPtr.Zero;
            _canControlFans = false;
            _fanCount = 0;
            if (_inited && _fnShutdown != null)
            {
                try { _fnShutdown(); } catch { }
            }
            _inited = false;
            if (_hMod != IntPtr.Zero)
            {
                try { FreeLibrary(_hMod); } catch { }
                _hMod = IntPtr.Zero;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                CleanupUnlocked();
            }
        }
    }

    internal sealed class NvidiaGpuFanController : IFanController
    {
        private readonly NvidiaGpuProvider _provider;

        public NvidiaGpuFanController(NvidiaGpuProvider provider)
        {
            _provider = provider;
        }

        public string Name { get { return "NvidiaGpuFanController"; } }
        public int Priority { get { return 70; } }
        public bool CanRead { get { return _provider != null && _provider.IsAvailable; } }
        public bool CanControl { get { return _provider != null && _provider.CanControlFans; } }

        public List<FanChannelSample> ReadFans()
        {
            if (_provider == null) return new List<FanChannelSample>();
            return _provider.ReadFans();
        }

        public bool SetDuty(string id, int pct)
        {
            if (_provider == null || !_provider.CanControlFans) return false;
            if (string.IsNullOrEmpty(id)) return false;

            const string prefix = "nvml/0/fan/";
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string suffix = id.Substring(prefix.Length);
            if (string.Equals(suffix, "all", StringComparison.OrdinalIgnoreCase))
            {
                return _provider.SetFanDuty(0, pct);
            }

            int idx;
            if (!int.TryParse(suffix, out idx)) return false;
            return _provider.SetFanDuty(idx, pct);
        }

        public bool RestoreAllAuto()
        {
            if (_provider == null || !_provider.CanControlFans) return true;
            return _provider.RestoreAllFansAuto();
        }
    }
}
