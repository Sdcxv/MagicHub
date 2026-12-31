using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace HwCharge
{
    internal enum ChargeControlMode
    {
        Adaptive = 0,
        FullOnce = 1,
        Protect70 = 2,
        Custom = 3
    }

    internal static class SettingsStore
    {
        private const string RegistryKeyPath = @"Software\HwCharge";
        private static readonly object _cacheLock = new object();
        private static readonly Dictionary<string, int> _intCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> _strCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static bool? _taskbarDarkCache;

        public static void InvalidateThemeCache()
        {
            lock (_cacheLock) { _taskbarDarkCache = null; }
        }

        // Win11 原生任务栏 Flyout 跟随 SystemUsesLightTheme（非 AppsUseLightTheme）
        public static bool IsTaskbarDark()
        {
            lock (_cacheLock)
            {
                if (_taskbarDarkCache.HasValue) return _taskbarDarkCache.Value;
            }
            bool res = true;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("SystemUsesLightTheme");
                        if (val is int) res = (int)val == 0;
                    }
                }
            }
            catch { }
            lock (_cacheLock) { _taskbarDarkCache = res; }
            return res;
        }

        /// <summary>
        /// 直接读取 Win11 官方 AccentPalette（8 色阶 RGBA）：
        /// 深色模式取 Light2 (index 1)，浅色模式取 Dark1 (index 4)，与 Fluent 2 完全一致。
        /// </summary>
        public static void GetFluentAccentRgb(bool isDark, out byte r, out byte g, out byte b)
        {
            r = isDark ? (byte)96  : (byte)0;
            g = isDark ? (byte)205 : (byte)103;
            b = isDark ? (byte)255 : (byte)192;

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    if (key != null)
                    {
                        byte[] palette = key.GetValue("AccentPalette") as byte[];
                        if (palette != null && palette.Length >= 24)
                        {
                            // index 0=Light3, 1=Light2, 2=Light1, 3=Base, 4=Dark1, 5=Dark2
                            int offset = isDark ? 4 : 16;
                            r = palette[offset];
                            g = palette[offset + 1];
                            b = palette[offset + 2];
                            return;
                        }
                    }
                }
            }
            catch { }
        }

        private static int ReadInt(string name, int defaultVal)
        {
            lock (_cacheLock)
            {
                int cached;
                if (_intCache.TryGetValue(name, out cached)) return cached;
            }
            int result = defaultVal;
            bool found = false;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(name);
                        if (val is int) { result = (int)val; found = true; }
                    }
                }
            }
            catch { }
            if (found)
            {
                lock (_cacheLock) { _intCache[name] = result; }
            }
            return result;
        }

        private static string ReadString(string name, string defaultVal)
        {
            lock (_cacheLock)
            {
                string cached;
                if (_strCache.TryGetValue(name, out cached)) return cached;
            }
            string result = defaultVal;
            bool found = false;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(name);
                        if (val is string) { result = (string)val; found = true; }
                    }
                }
            }
            catch { }
            if (found)
            {
                lock (_cacheLock) { _strCache[name] = result; }
            }
            return result;
        }

        private static void WriteInt(string name, int value)
        {
            lock (_cacheLock) { _intCache[name] = value; }
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath))
                {
                    if (key != null) key.SetValue(name, value, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private static void WriteString(string name, string value)
        {
            string v = value ?? "";
            lock (_cacheLock) { _strCache[name] = v; }
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath))
                {
                    if (key != null) key.SetValue(name, v, RegistryValueKind.String);
                }
            }
            catch { }
        }

        public static void SaveLastLimit(byte lower, byte upper)
        {
            WriteInt("LastLower", lower);
            WriteInt("LastUpper", upper);
        }

        public static ChargeControlMode GetMode()
        {
            int m = ReadInt("ControlMode", (int)ChargeControlMode.Adaptive);
            return (m >= 0 && m <= 3) ? (ChargeControlMode)m : ChargeControlMode.Adaptive;
        }

        public static void SetMode(ChargeControlMode mode) { WriteInt("ControlMode", (int)mode); }

        public static bool GetMeetingAutoEnabled() { return ReadInt("MeetingAutoEnabled", 1) != 0; }
        public static void SetMeetingAutoEnabled(bool enabled) { WriteInt("MeetingAutoEnabled", enabled ? 1 : 0); }

        public static int GetMeetingBrightness() { return Math.Max(20, Math.Min(80, ReadInt("MeetingBrightness", 50))); }
        public static void SetMeetingBrightness(int value) { WriteInt("MeetingBrightness", Math.Max(20, Math.Min(80, value))); }

        public static int GetSavedAcBrightness() { return Math.Max(40, Math.Min(100, ReadInt("SavedAcBrightness", 80))); }
        public static void SetSavedAcBrightness(int value) { WriteInt("SavedAcBrightness", Math.Max(40, Math.Min(100, value))); }

        public static DateTime? GetFullUntilUtc()
        {
            long ticks;
            if (long.TryParse(ReadString("FullUntilUtcTicks", "0"), out ticks) && ticks > 0)
            {
                try { return new DateTime(ticks, DateTimeKind.Utc); } catch { }
            }
            return null;
        }

        public static void SetFullUntilUtc(DateTime? dtUtc)
        {
            WriteString("FullUntilUtcTicks", dtUtc.HasValue ? dtUtc.Value.ToUniversalTime().Ticks.ToString() : "0");
        }

        public static string GetAppVersionText()
        {
            try
            {
                Version v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null && (v.Major > 0 || v.Minor > 0))
                    return string.Format("MagicHub v{0}.{1}", v.Major, v.Minor);
            }
            catch { }
            return "MagicHub v2.2";
        }

        public static bool GetFullReachedHigh() { return ReadInt("FullReachedHigh", 0) != 0; }
        public static void SetFullReachedHigh(bool val) { WriteInt("FullReachedHigh", val ? 1 : 0); }

        public static void SaveCustomRange(byte lower, byte upper)
        {
            WriteInt("CustomLower", lower);
            WriteInt("CustomUpper", upper);
        }

        public static void GetCustomRange(out byte lower, out byte upper)
        {
            int l = ReadInt("CustomLower", 60);
            int u = ReadInt("CustomUpper", 80);
            if (l < 40) l = 40;
            if (u > 100) u = 100;
            if (l >= u) { l = 60; u = 80; }
            lower = (byte)l;
            upper = (byte)u;
        }

        public static ChargeControlMode GetPrevChargeMode()
        {
            int m = ReadInt("PrevControlMode", (int)ChargeControlMode.Adaptive);
            if (m == (int)ChargeControlMode.FullOnce || m < 0 || m > 3) return ChargeControlMode.Adaptive;
            return (ChargeControlMode)m;
        }
        public static void SetPrevChargeMode(ChargeControlMode mode)
        {
            if (mode != ChargeControlMode.FullOnce) WriteInt("PrevControlMode", (int)mode);
        }

        // 工作时段设置（区分工作日与周末，结束时间支持至 24:00）
        public static bool GetWorkdayEnabled() { return ReadInt("WorkdayEnabled", 1) != 0; }
        public static void SetWorkdayEnabled(bool v) { WriteInt("WorkdayEnabled", v ? 1 : 0); }
        public static int GetWorkdayStartHour() { return Math.Max(0, Math.Min(23, ReadInt("WorkdayStartHour", 8))); }
        public static void SetWorkdayStartHour(int h) { WriteInt("WorkdayStartHour", Math.Max(0, Math.Min(23, h))); }
        public static int GetWorkdayEndHour() { return Math.Max(1, Math.Min(24, ReadInt("WorkdayEndHour", 18))); }
        public static void SetWorkdayEndHour(int h) { WriteInt("WorkdayEndHour", Math.Max(1, Math.Min(24, h))); }

        public static bool GetWeekendEnabled() { return ReadInt("WeekendEnabled", 0) != 0; }
        public static void SetWeekendEnabled(bool v) { WriteInt("WeekendEnabled", v ? 1 : 0); }
        public static int GetWeekendStartHour() { return Math.Max(0, Math.Min(23, ReadInt("WeekendStartHour", 9))); }
        public static void SetWeekendStartHour(int h) { WriteInt("WeekendStartHour", Math.Max(0, Math.Min(23, h))); }
        public static int GetWeekendEndHour() { return Math.Max(1, Math.Min(24, ReadInt("WeekendEndHour", 18))); }
        public static void SetWeekendEndHour(int h) { WriteInt("WeekendEndHour", Math.Max(1, Math.Min(24, h))); }

        public static bool IsInWorkWindow(DateTime localNow)
        {
            bool isWeekend = (localNow.DayOfWeek == DayOfWeek.Saturday || localNow.DayOfWeek == DayOfWeek.Sunday);
            if (isWeekend)
            {
                if (!GetWeekendEnabled()) return false;
                int s = GetWeekendStartHour();
                int e = GetWeekendEndHour();
                return localNow.Hour >= s && localNow.Hour < e;
            }
            else
            {
                if (!GetWorkdayEnabled()) return false;
                int s = GetWorkdayStartHour();
                int e = GetWorkdayEndHour();
                return localNow.Hour >= s && localNow.Hour < e;
            }
        }

        // 规则开关
        public static bool GetLowBatteryLockEnabled() { return ReadInt("LowBatteryLockEnabled", 1) != 0; }
        public static void SetLowBatteryLockEnabled(bool v) { WriteInt("LowBatteryLockEnabled", v ? 1 : 0); }

        public static bool GetSmartAlertsEnabled() { return ReadInt("SmartAlertsEnabled", 1) != 0; }
        public static void SetSmartAlertsEnabled(bool v) { WriteInt("SmartAlertsEnabled", v ? 1 : 0); }

        // 5800H 调优预设与参数
        public static int GetTuningPreset() { return Math.Max(0, Math.Min(3, ReadInt("TuningPreset", 0))); }
        public static void SetTuningPreset(int p) { WriteInt("TuningPreset", Math.Max(0, Math.Min(3, p))); }

        public static int GetTuneStapmW() { return Math.Max(10, Math.Min(400, ReadInt("TuneStapmW", 35))); }
        public static void SetTuneStapmW(int v) { WriteInt("TuneStapmW", Math.Max(10, Math.Min(400, v))); }

        public static int GetTuneFastW() { return Math.Max(10, Math.Min(400, ReadInt("TuneFastW", 54))); }
        public static void SetTuneFastW(int v) { WriteInt("TuneFastW", Math.Max(10, Math.Min(400, v))); }

        public static int GetTuneSlowW() { return Math.Max(10, Math.Min(400, ReadInt("TuneSlowW", 45))); }
        public static void SetTuneSlowW(int v) { WriteInt("TuneSlowW", Math.Max(10, Math.Min(400, v))); }

        public static int GetTuneTctlC() { return Math.Max(60, Math.Min(100, ReadInt("TuneTctlC", 92))); }
        public static void SetTuneTctlC(int v) { WriteInt("TuneTctlC", Math.Max(60, Math.Min(100, v))); }

        public static int GetTuneMaxFreqMhz() { return Math.Max(0, Math.Min(6000, ReadInt("TuneMaxFreqMhz", 0))); }
        public static void SetTuneMaxFreqMhz(int v) { WriteInt("TuneMaxFreqMhz", Math.Max(0, Math.Min(6000, v))); }

        public static bool GetTuneAutoApplyBoot() { return ReadInt("TuneAutoApplyBoot", 0) != 0; }
        public static void SetTuneAutoApplyBoot(bool v) { WriteInt("TuneAutoApplyBoot", v ? 1 : 0); }

        // 风扇预设与联动
        public static int GetFanPreset() { return Math.Max(0, Math.Min(3, ReadInt("FanPreset", (int)FanPreset.Normal))); }
        public static void SetFanPreset(int preset) { WriteInt("FanPreset", Math.Max(0, Math.Min(3, preset))); }

        public static bool GetFanLinkedToPerf() { return ReadInt("FanLinkedToPerf", 1) != 0; }
        public static void SetFanLinkedToPerf(bool linked) { WriteInt("FanLinkedToPerf", linked ? 1 : 0); }

        public static int GetFanTempSource() { return Math.Max(0, Math.Min(3, ReadInt("FanTempSource", (int)FanTempSourceMode.MaxCpuGpu))); }
        public static void SetFanTempSource(int mode) { WriteInt("FanTempSource", Math.Max(0, Math.Min(3, mode))); }

        public static List<FanCurvePoint> GetCustomFanCurve(FanPreset preset)
        {
            string raw = ReadString("FanCurve_" + ((int)preset).ToString(), "");
            if (string.IsNullOrEmpty(raw)) return null;
            List<FanCurvePoint> pts = new List<FanCurvePoint>();
            try
            {
                string[] pairs = raw.Split(',');
                for (int i = 0; i < pairs.Length; i++)
                {
                    string[] kv = pairs[i].Split(':');
                    if (kv.Length != 2) continue;
                    int t, d;
                    if (int.TryParse(kv[0], out t) && int.TryParse(kv[1], out d))
                    {
                        if (t < 30) t = 30; else if (t > 100) t = 100;
                        if (d < 15) d = 15; else if (d > 100) d = 100;
                        pts.Add(new FanCurvePoint(t, d));
                    }
                }
            }
            catch { return null; }
            return pts.Count >= 2 ? FanCurveEngine.SanitizeCurve(pts) : null;
        }

        public static void SaveCustomFanCurve(FanPreset preset, List<FanCurvePoint> pts)
        {
            List<FanCurvePoint> safe = FanCurveEngine.SanitizeCurve(pts);
            if (safe == null || safe.Count < 2) return;
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            for (int i = 0; i < safe.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(safe[i].TempC).Append(':').Append(safe[i].DutyPct);
            }
            WriteString("FanCurve_" + ((int)preset).ToString(), sb.ToString());
        }

        public static void ClearCustomFanCurve(FanPreset preset)
        {
            WriteString("FanCurve_" + ((int)preset).ToString(), "");
        }

        public static bool GetFanAutoPaused() { return ReadInt("FanAutoPaused", 0) != 0; }
        public static void SetFanAutoPaused(bool paused) { WriteInt("FanAutoPaused", paused ? 1 : 0); }

        // 托盘图标风格：0 = 趋势折线（默认），1 = 数字圆环
        public static int GetTrayIconStyle() { return Math.Max(0, Math.Min(1, ReadInt("TrayIconStyle", 0))); }
        public static void SetTrayIconStyle(int style) { WriteInt("TrayIconStyle", Math.Max(0, Math.Min(1, style))); }

        // 真自适应充电习惯持久化
        public static string GetAdaptiveSessionsRaw() { return ReadString("AdaptiveSessions", ""); }
        public static void SetAdaptiveSessionsRaw(string raw) { WriteString("AdaptiveSessions", raw ?? ""); }

        public static string GetAdaptiveNegativesRaw() { return ReadString("AdaptiveNegatives", ""); }
        public static void SetAdaptiveNegativesRaw(string raw) { WriteString("AdaptiveNegatives", raw ?? ""); }

        public static string GetAdaptiveActiveRaw() { return ReadString("AdaptiveActiveDc", ""); }
        public static void SetAdaptiveActiveRaw(string raw) { WriteString("AdaptiveActiveDc", raw ?? ""); }

        public static DateTime GetAdaptiveSkipUntilUtc()
        {
            long ticks;
            if (long.TryParse(ReadString("AdaptiveSkipUntilUtcTicks", "0"), out ticks) && ticks > 0)
            {
                try { return new DateTime(ticks, DateTimeKind.Utc); } catch { }
            }
            return DateTime.MinValue;
        }
        public static void SetAdaptiveSkipUntilUtc(DateTime dtUtc)
        {
            WriteString("AdaptiveSkipUntilUtcTicks", (dtUtc > DateTime.MinValue) ? dtUtc.ToUniversalTime().Ticks.ToString() : "0");
        }

        public static DateTime GetAdaptiveLastFullUtc()
        {
            long ticks;
            if (long.TryParse(ReadString("AdaptiveLastFullUtcTicks", "0"), out ticks) && ticks > 0)
            {
                try { return new DateTime(ticks, DateTimeKind.Utc); } catch { }
            }
            return DateTime.MinValue;
        }
        public static void SetAdaptiveLastFullUtc(DateTime dtUtc)
        {
            WriteString("AdaptiveLastFullUtcTicks", (dtUtc > DateTime.MinValue) ? dtUtc.ToUniversalTime().Ticks.ToString() : "0");
        }

        // MSI Afterburner 档案联动（tier: 0=省电 1=平衡 2=高能；slot: 0=不切, 1..5=档案 1..5）
        public static int GetAfterburnerProfileForTier(int tier)
        {
            if (tier < 0 || tier > 2) return 0;
            return Math.Max(0, Math.Min(5, ReadInt("AbProfileTier" + tier.ToString(), 0)));
        }

        public static void SetAfterburnerProfileForTier(int tier, int slot)
        {
            if (tier < 0 || tier > 2) return;
            WriteInt("AbProfileTier" + tier.ToString(), Math.Max(0, Math.Min(5, slot)));
        }

        public static int GetActiveAfterburnerProfile() { return Math.Max(0, Math.Min(5, ReadInt("AbActiveProfile", 0))); }
        public static void SetActiveAfterburnerProfile(int slot) { WriteInt("AbActiveProfile", Math.Max(0, Math.Min(5, slot))); }
    }

    /// <summary>
    /// 进程极致轻量化控制：Win11 EcoQoS 效能模式 + 隐藏后自动回收工作集内存。
    /// </summary>
    internal static class ProcessEfficiencyHelper
    {
        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr hProcess, int ProcessInformationClass, ref PROCESS_POWER_THROTTLING_STATE ProcessInformation, int ProcessInformationSize);

        private const int ProcessPowerThrottling = 4;
        private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

        public static void SetEcoMode(bool enable)
        {
            try
            {
                PROCESS_POWER_THROTTLING_STATE state = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = 1,
                    ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    StateMask = enable ? PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0
                };
                SetProcessInformation(Process.GetCurrentProcess().Handle, ProcessPowerThrottling, ref state, Marshal.SizeOf(state));
            }
            catch { }
        }

        public static void TrimMemory()
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                EmptyWorkingSet(Process.GetCurrentProcess().Handle);
            }
            catch { }
        }
    }

    internal static class TaskSchedulerHelper
    {
        private const string TaskName = "HwCharge";

        public static bool IsAutoStartEnabled()
        {
            string output;
            return RunSchtasks("/Query /TN \"" + TaskName + "\"", out output) == 0;
        }

        public static void SetAutoStart(bool enabled, string exePath)
        {
            string output;
            if (!enabled)
            {
                int delCode = RunSchtasks("/Delete /TN \"" + TaskName + "\" /F", out output);
                if (delCode != 0 && IsAutoStartEnabled())
                    throw new InvalidOperationException("移除自启任务失败：" + output);
                return;
            }

            string userName;
            using (WindowsIdentity id = WindowsIdentity.GetCurrent()) { userName = id.Name; }

            string xml = BuildTaskXml(userName, exePath);
            string tempFile = Path.Combine(Path.GetTempPath(), "HwChargeTask_" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                File.WriteAllText(tempFile, xml, Encoding.Unicode);
                int createCode = RunSchtasks("/Create /TN \"" + TaskName + "\" /XML \"" + tempFile + "\" /F", out output);
                if (createCode != 0)
                    throw new InvalidOperationException("注册自启任务失败：" + output);
            }
            finally
            {
                try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
            }
        }

        private static string BuildTaskXml(string userId, string exePath)
        {
            string escapedUser = SecurityElement.Escape(userId);
            string escapedExe = SecurityElement.Escape(exePath);
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">");
            sb.AppendLine("  <RegistrationInfo><Description>MagicHub 荣耀硬件与电池自适应托盘控制中心</Description></RegistrationInfo>");
            sb.AppendLine("  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + escapedUser + "</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>");
            sb.AppendLine("  <Principals><Principal id=\"Author\"><UserId>" + escapedUser + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>");
            sb.AppendLine("  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>false</AllowHardTerminate><StartWhenAvailable>true</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>");
            sb.AppendLine("  <Actions Context=\"Author\"><Exec><Command>" + escapedExe + "</Command><Arguments>--tray</Arguments></Exec></Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        private static int RunSchtasks(string arguments, out string output)
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using (Process proc = Process.Start(psi))
            {
                StringBuilder errSb = new StringBuilder();
                proc.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) errSb.AppendLine(e.Data);
                };
                proc.BeginErrorReadLine();
                string stdout = proc.StandardOutput.ReadToEnd();
                if (!proc.WaitForExit(10000))
                {
                    try { proc.Kill(); } catch { }
                    output = "schtasks 超时";
                    return -1;
                }
                proc.WaitForExit();
                output = (stdout + " " + errSb.ToString()).Trim();
                return proc.ExitCode;
            }
        }
    }
}
