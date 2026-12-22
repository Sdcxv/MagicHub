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

        // Win11 原生任务栏 Flyout 跟随 SystemUsesLightTheme（非 AppsUseLightTheme）
        public static bool IsTaskbarDark()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("SystemUsesLightTheme");
                        if (val is int) return (int)val == 0;
                    }
                }
            }
            catch { }
            return true;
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
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(name);
                        if (val is int) return (int)val;
                    }
                }
            }
            catch { }
            return defaultVal;
        }

        private static string ReadString(string name, string defaultVal)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegistryKeyPath))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(name);
                        if (val is string) return (string)val;
                    }
                }
            }
            catch { }
            return defaultVal;
        }

        private static void WriteInt(string name, int value)
        {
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
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegistryKeyPath))
                {
                    if (key != null) key.SetValue(name, value ?? "", RegistryValueKind.String);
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

        public static bool GetFullReachedHigh() { return ReadInt("FullReachedHigh", 0) != 0; }
        public static void SetFullReachedHigh(bool val) { WriteInt("FullReachedHigh", val ? 1 : 0); }

        /// <summary>
        /// 按日桶记录近 3 天非工作时段离电分钟数（格式：20261218=12;20261217=5），
        /// 彻底解决单计数器滚雪球永不归零 Bug。
        /// </summary>
        public static int GetOffHoursDcMinutesLast3Days()
        {
            Dictionary<string, int> buckets = LoadDayBuckets();
            int total = 0;
            foreach (var kv in buckets) total += kv.Value;
            return total;
        }

        public static void AddOffHoursDcMinutesToday(int delta)
        {
            if (delta <= 0) return;
            Dictionary<string, int> buckets = LoadDayBuckets();
            string today = DateTime.Now.ToString("yyyyMMdd");
            int cur;
            buckets.TryGetValue(today, out cur);
            buckets[today] = Math.Min(720, cur + delta);
            SaveDayBuckets(buckets);
        }

        private static Dictionary<string, int> LoadDayBuckets()
        {
            var dict = new Dictionary<string, int>();
            DateTime cutoff = DateTime.Today.AddDays(-2);
            string raw = ReadString("OffHoursDayBuckets", "");
            foreach (string part in raw.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = part.Split('=');
                if (kv.Length != 2) continue;
                DateTime dt;
                int mins;
                if (DateTime.TryParseExact(kv[0], "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out dt)
                    && dt >= cutoff && int.TryParse(kv[1], out mins) && mins > 0)
                {
                    dict[kv[0]] = mins;
                }
            }
            return dict;
        }

        private static void SaveDayBuckets(Dictionary<string, int> dict)
        {
            var sb = new StringBuilder();
            foreach (var kv in dict)
            {
                if (sb.Length > 0) sb.Append(';');
                sb.Append(kv.Key).Append('=').Append(kv.Value);
            }
            WriteString("OffHoursDayBuckets", sb.ToString());
        }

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

        // 工作时段设置（区分工作日与周末）
        public static bool GetWorkdayEnabled() { return ReadInt("WorkdayEnabled", 1) != 0; }
        public static void SetWorkdayEnabled(bool v) { WriteInt("WorkdayEnabled", v ? 1 : 0); }
        public static int GetWorkdayStartHour() { return Math.Max(0, Math.Min(22, ReadInt("WorkdayStartHour", 8))); }
        public static void SetWorkdayStartHour(int h) { WriteInt("WorkdayStartHour", Math.Max(0, Math.Min(22, h))); }
        public static int GetWorkdayEndHour() { return Math.Max(1, Math.Min(23, ReadInt("WorkdayEndHour", 18))); }
        public static void SetWorkdayEndHour(int h) { WriteInt("WorkdayEndHour", Math.Max(1, Math.Min(23, h))); }

        public static bool GetWeekendEnabled() { return ReadInt("WeekendEnabled", 0) != 0; }
        public static void SetWeekendEnabled(bool v) { WriteInt("WeekendEnabled", v ? 1 : 0); }
        public static int GetWeekendStartHour() { return Math.Max(0, Math.Min(22, ReadInt("WeekendStartHour", 9))); }
        public static void SetWeekendStartHour(int h) { WriteInt("WeekendStartHour", Math.Max(0, Math.Min(22, h))); }
        public static int GetWeekendEndHour() { return Math.Max(1, Math.Min(23, ReadInt("WeekendEndHour", 18))); }
        public static void SetWeekendEndHour(int h) { WriteInt("WeekendEndHour", Math.Max(1, Math.Min(23, h))); }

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

        public static int GetTuneStapmW() { return Math.Max(15, Math.Min(65, ReadInt("TuneStapmW", 35))); }
        public static void SetTuneStapmW(int v) { WriteInt("TuneStapmW", Math.Max(15, Math.Min(65, v))); }

        public static int GetTuneFastW() { return Math.Max(15, Math.Min(65, ReadInt("TuneFastW", 54))); }
        public static void SetTuneFastW(int v) { WriteInt("TuneFastW", Math.Max(15, Math.Min(65, v))); }

        public static int GetTuneSlowW() { return Math.Max(15, Math.Min(65, ReadInt("TuneSlowW", 45))); }
        public static void SetTuneSlowW(int v) { WriteInt("TuneSlowW", Math.Max(15, Math.Min(65, v))); }

        public static int GetTuneTctlC() { return Math.Max(70, Math.Min(100, ReadInt("TuneTctlC", 95))); }
        public static void SetTuneTctlC(int v) { WriteInt("TuneTctlC", Math.Max(70, Math.Min(100, v))); }

        public static int GetTuneMaxFreqMhz() { return Math.Max(0, Math.Min(4500, ReadInt("TuneMaxFreqMhz", 0))); }
        public static void SetTuneMaxFreqMhz(int v) { WriteInt("TuneMaxFreqMhz", Math.Max(0, Math.Min(4500, v))); }

        public static bool GetTuneAutoApplyBoot() { return ReadInt("TuneAutoApplyBoot", 0) != 0; }
        public static void SetTuneAutoApplyBoot(bool v) { WriteInt("TuneAutoApplyBoot", v ? 1 : 0); }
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
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(10000);
                output = (stdout + " " + stderr).Trim();
                return proc.ExitCode;
            }
        }
    }
}
