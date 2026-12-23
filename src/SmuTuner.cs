using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HwCharge
{
    public enum TuningPreset
    {
        Balanced = 0,    // 平衡（35W / 92℃ / 不限频）
        Quiet = 1,       // 省电（25W / 85℃ / 3.8 GHz）
        Performance = 2, // 高能（50W / 100℃ / 不限频）
        Custom = 3       // 自定义
    }

    /// <summary>5800H 功耗墙/温度墙调优，封装 libryzenadj.dll。写入重启即复位。</summary>
    public sealed class SmuLimits
    {
        public bool Ok;
        public string Error;
        public double StapmLimit, FastLimit, SlowLimit, ApuSlowLimit, TctlTemp;
        public double StapmValue, FastValue, SlowValue, TctlValue;

        public double EffectiveSustainedLimitW
        {
            get
            {
                if (StapmLimit > 0.5 && SlowLimit > 0.5)
                    return Math.Min(StapmLimit, SlowLimit);
                return (StapmLimit > 0.5) ? StapmLimit : SlowLimit;
            }
        }
    }

    public static class SmuTuner
    {
        private const string Dll = "libryzenadj.dll";
        private static IntPtr _ra = IntPtr.Zero;
        private static readonly object _lock = new object();
        private static string _initError;
        private static DateTime _lastInitFailUtc = DateTime.MinValue;
        private static int _minW = 10;
        private static int _maxW = 65;
        private static int _minTempC = 60;
        private static int _maxTempC = 100;

        public static void SetActiveBounds(int minW, int maxW, int minTempC, int maxTempC)
        {
            lock (_lock)
            {
                if (minW > 0 && maxW >= minW)
                {
                    _minW = minW;
                    _maxW = maxW;
                }
                if (minTempC > 0 && maxTempC >= minTempC)
                {
                    _minTempC = minTempC;
                    _maxTempC = maxTempC;
                }
            }
        }

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr init_ryzenadj();
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void cleanup_ryzenadj(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int init_table(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int refresh_table(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int set_stapm_limit(IntPtr ry, uint v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int set_fast_limit(IntPtr ry, uint v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int set_slow_limit(IntPtr ry, uint v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int set_apu_slow_limit(IntPtr ry, uint v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int set_tctl_temp(IntPtr ry, uint v);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_stapm_limit(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_fast_limit(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_slow_limit(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_apu_slow_limit(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_tctl_temp(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_stapm_value(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_fast_value(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_slow_value(IntPtr ry);
        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern float get_tctl_temp_value(IntPtr ry);

        public static bool IsInitialized
        {
            get { lock (_lock) { return _ra != IntPtr.Zero; } }
        }

        public static void ResetInitError()
        {
            lock (_lock)
            {
                _initError = null;
                _lastInitFailUtc = DateTime.MinValue;
            }
        }

        private static bool EnsureInit()
        {
            if (_ra != IntPtr.Zero) return true;
            if (_initError != null && (DateTime.UtcNow - _lastInitFailUtc).TotalSeconds < 5.0) return false;
            _initError = null;
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            if (!File.Exists(Path.Combine(dir, "libryzenadj.dll")) || !File.Exists(Path.Combine(dir, "WinRing0x64.sys")))
            {
                _initError = "缺少 libryzenadj.dll 或 WinRing0x64.sys";
                _lastInitFailUtc = DateTime.UtcNow;
                return false;
            }
            try
            {
                _ra = init_ryzenadj();
                if (_ra == IntPtr.Zero)
                {
                    _initError = "需要管理员权限或驱动未就绪";
                    _lastInitFailUtc = DateTime.UtcNow;
                    return false;
                }
                if (init_table(_ra) != 0)
                {
                    try { cleanup_ryzenadj(_ra); } catch { }
                    _initError = "读取 SMU 表失败";
                    _lastInitFailUtc = DateTime.UtcNow;
                    _ra = IntPtr.Zero;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                _initError = ex.Message;
                _lastInitFailUtc = DateTime.UtcNow;
                _ra = IntPtr.Zero;
                return false;
            }
        }

        public static SmuLimits Read()
        {
            lock (_lock)
            {
                SmuLimits r = new SmuLimits();
                if (!EnsureInit()) { r.Error = _initError; return r; }
                try
                {
                    if (refresh_table(_ra) != 0) { r.Error = "刷新 SMU 表失败"; return r; }
                    r.StapmLimit = get_stapm_limit(_ra); r.FastLimit = get_fast_limit(_ra);
                    r.SlowLimit = get_slow_limit(_ra); r.ApuSlowLimit = get_apu_slow_limit(_ra);
                    r.TctlTemp = get_tctl_temp(_ra);
                    r.StapmValue = get_stapm_value(_ra); r.FastValue = get_fast_value(_ra);
                    r.SlowValue = get_slow_value(_ra); r.TctlValue = get_tctl_temp_value(_ra);
                    r.Ok = true;
                }
                catch (Exception ex) { r.Error = ex.Message; }
                return r;
            }
        }

        /// <summary>写入功耗墙（瓦）与温度墙（℃）。任一参数为 0 表示不改。返回每项结果，0 成功。</summary>
        public static string Apply(int stapmW, int fastW, int slowW, int tctlC)
        {
            bool allOk;
            return ApplyWithStatus(stapmW, fastW, slowW, tctlC, out allOk);
        }

        public static string ApplyWithStatus(int stapmW, int fastW, int slowW, int tctlC, out bool ok)
        {
            ok = false;
            lock (_lock)
            {
                if (!EnsureInit()) return "失败：" + _initError;
                if ((stapmW != 0 && (stapmW < _minW || stapmW > _maxW)) || (fastW != 0 && (fastW < _minW || fastW > _maxW)) ||
                    (slowW != 0 && (slowW < _minW || slowW > _maxW)) || (tctlC != 0 && (tctlC < _minTempC || tctlC > _maxTempC)))
                    return "失败：参数超出允许范围";
                StringBuilder sb = new StringBuilder();
                int fails = 0;
                if (stapmW != 0) { int rc = set_stapm_limit(_ra, (uint)(stapmW * 1000)); if (rc != 0) fails++; sb.Append("持续功率 " + rc + "; "); }
                if (slowW != 0)  { int rc = set_slow_limit(_ra, (uint)(slowW * 1000)); if (rc != 0) fails++; set_apu_slow_limit(_ra, (uint)(slowW * 1000)); sb.Append("慢速功率 " + rc + "; "); }
                if (fastW != 0)  { int rc = set_fast_limit(_ra, (uint)(fastW * 1000)); if (rc != 0) fails++; sb.Append("瞬时功率 " + rc + "; "); }
                if (tctlC != 0)  { int rc = set_tctl_temp(_ra, (uint)tctlC); if (rc != 0) fails++; sb.Append("温度墙 " + rc + "; "); }
                ok = (fails == 0);
                return "返回码：" + sb.ToString();
            }
        }

        public static void GetPresetParams(TuningPreset preset, out int stapmW, out int fastW, out int slowW, out int tctlC, out int maxFreqMhz)
        {
            GetPresetParams(preset, null, out stapmW, out fastW, out slowW, out tctlC, out maxFreqMhz);
        }

        internal static void GetPresetParams(TuningPreset preset, DeviceProfile profile, out int stapmW, out int fastW, out int slowW, out int tctlC, out int maxFreqMhz)
        {
            PowerPresetSpec spec = null;
            if (profile != null)
            {
                if (preset == TuningPreset.Quiet) spec = profile.Quiet;
                else if (preset == TuningPreset.Performance) spec = profile.Performance;
                else if (preset == TuningPreset.Balanced) spec = profile.Balanced;
            }

            if (spec != null && spec.SustainedW > 0)
            {
                stapmW = spec.SustainedW;
                fastW = spec.FastW;
                slowW = spec.SlowW;
                tctlC = spec.TctlC;
                maxFreqMhz = spec.MaxFreqMhz;
                return;
            }

            switch (preset)
            {
                case TuningPreset.Quiet:
                    stapmW = 25; fastW = 30; slowW = 25; tctlC = 85; maxFreqMhz = 3800;
                    break;
                case TuningPreset.Performance:
                    stapmW = 50; fastW = 65; slowW = 54; tctlC = 100; maxFreqMhz = 0;
                    break;
                case TuningPreset.Custom:
                    stapmW = SettingsStore.GetTuneStapmW();
                    fastW = SettingsStore.GetTuneFastW();
                    slowW = SettingsStore.GetTuneSlowW();
                    tctlC = SettingsStore.GetTuneTctlC();
                    maxFreqMhz = SettingsStore.GetTuneMaxFreqMhz();
                    break;
                default: // Balanced / 平衡默认
                    stapmW = 35; fastW = 54; slowW = 45; tctlC = 92; maxFreqMhz = 0;
                    break;
            }
        }

        public static string FormatPresetName(TuningPreset p)
        {
            switch (p)
            {
                case TuningPreset.Quiet:       return "省电";
                case TuningPreset.Performance: return "高能";
                case TuningPreset.Custom:      return "自定义";
                default:                       return "平衡";
            }
        }
    }
}
