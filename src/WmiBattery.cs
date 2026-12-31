using System;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace HwCharge
{
    internal struct ChargeLimit
    {
        public byte Status;
        public byte Mode;
        public byte Lower;
        public byte Upper;
    }

    internal struct BatteryPowerStatus
    {
        public bool Available;
        public bool OnAc;
        public bool IsCharging;
        public int Percent;
    }

    internal static class WmiBatteryClient
    {
        private const string WmiNamespace = @"\\.\root\wmi";
        private const string InstancePath = @"OemWMIMethod.InstanceName='ACPI\PNP0C14\HWMI_0'";
        private const byte SubsystemPower = 0x03;
        private const byte CmdSetSmartMode = 0x15;
        private const byte CmdGetSmartMode = 0x16;
        private const byte CmdSetLegacyThresh = 0x10;
        private const byte CmdGetLegacyThresh = 0x11;
        private const byte DefaultMode = 0x01;
        private const byte DefaultP3 = 0x48;

        // 0 = unknown, 1 = SmartMode (0x15/0x16), 2 = Legacy GBTT/SBTT (0x10/0x11)
        private static int _protocolMode = 0;

        // 复用单一 WMI Scope 与 ManagementObject，杜绝高频调用泄漏句柄；无权限时冷却熔断
        private static readonly object _wmiLock = new object();
        private static ManagementScope _sharedScope;
        private static ManagementObject _sharedOemObj;
        private static DateTime _wmiDeniedUntilUtc = DateTime.MinValue;
        private static volatile bool _wmiNotPresent;

        public static void ResetAccessBackoff()
        {
            lock (_wmiLock) { _wmiDeniedUntilUtc = DateTime.MinValue; }
        }

        public static void DisposeSharedWmi()
        {
            lock (_wmiLock)
            {
                if (_sharedOemObj != null) { try { _sharedOemObj.Dispose(); } catch { } _sharedOemObj = null; }
                _sharedScope = null;
            }
        }

        public const int MinLower = 40;
        public const int MaxUpper = 100;

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte SystemStatusFlag;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

        private static ManagementScope GetScope()
        {
            if (_sharedScope == null || !_sharedScope.IsConnected)
            {
                _sharedScope = new ManagementScope(WmiNamespace);
                _sharedScope.Connect();
            }
            return _sharedScope;
        }

        private static readonly bool _isElevatedCached = ComputeIsElevated();

        private static bool ComputeIsElevated()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        public static bool IsElevated()
        {
            return _isElevatedCached;
        }

        public static BatteryPowerStatus GetBatteryPowerStatus()
        {
            SYSTEM_POWER_STATUS raw;
            BatteryPowerStatus result = new BatteryPowerStatus();
            if (!GetSystemPowerStatus(out raw)) return result;

            result.Available  = (raw.BatteryFlag & 128) == 0;
            result.OnAc       = raw.ACLineStatus == 1;
            result.IsCharging = (raw.BatteryFlag & 8) != 0;
            result.Percent    = raw.BatteryLifePercent <= 100 ? raw.BatteryLifePercent : -1;
            return result;
        }

        public static bool ValidateThresholds(int lower, int upper, out string error)
        {
            // 特例：允许 (0, 100) 表示关闭限充（全满充）
            if (lower == 0 && upper == 100)
            {
                error = null;
                return true;
            }
            if (lower < MinLower || upper > MaxUpper || lower >= upper)
            {
                error = string.Format("范围无效 {0}%..{1}%（要求 40 <= 下限 < 上限 <= 100）。", lower, upper);
                return false;
            }
            error = null;
            return true;
        }

        public static string ProbeRaw()
        {
            byte[] smart = SafeInvoke(SubsystemPower, CmdGetSmartMode);
            byte[] legacy = SafeInvoke(SubsystemPower, CmdGetLegacyThresh);
            return "Smart (03 16):  " + FormatHex(smart, 16) + Environment.NewLine
                 + "Legacy (03 11): " + FormatHex(legacy, 16);
        }

        public static string ProbeAllReadOnly()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Version (01 01 GVER):     " + FormatHex(SafeInvoke(0x01, 0x01), 12));
            sb.AppendLine("TempMap (02 01 GTSI):     " + FormatHex(SafeInvoke(0x02, 0x01), 12));
            sb.AppendLine("Battery (03 11 GBTT):     " + FormatHex(SafeInvoke(0x03, 0x11), 12));
            sb.AppendLine("Turbo   (04 0E GTUB):     " + FormatHex(SafeInvoke(0x04, 0x0E), 12));
            sb.AppendLine("FnLock  (04 06 GFRS):     " + FormatHex(SafeInvoke(0x04, 0x06), 12));
            sb.AppendLine("KbdTime (06 12 GKBT):     " + FormatHex(SafeInvoke(0x06, 0x12), 12));
            sb.AppendLine("Fan L   (02 08 00 GFNS):  " + FormatHex(SafeInvoke(0x02, 0x08, 0x00), 8));
            sb.AppendLine("Fan R   (02 08 01 GFNS):  " + FormatHex(SafeInvoke(0x02, 0x08, 0x01), 8));
            sb.AppendLine("TempCPU (02 02 00 TP00):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x00), 8));
            sb.AppendLine("TempGPU (02 02 01 TP01):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x01), 8));
            sb.AppendLine("TempSoC (02 02 05 TP04):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x05), 8));
            sb.AppendLine("TempBrd (02 02 06 TP0A):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x06), 8));
            sb.AppendLine("TempT02 (02 02 07 TP02):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x07), 8));
            sb.AppendLine("TempChg (02 02 08 TP03):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x08), 8));
            sb.AppendLine("TempMem (02 02 0B TP05):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x0B), 8));
            sb.AppendLine("TempBat (02 02 0E BTEM):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x0E), 8));
            sb.AppendLine("TempAmb (02 02 0F TP06):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x0F), 8));
            sb.AppendLine("TempT07 (02 02 15 TP07):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x15), 8));
            sb.AppendLine("TempT08 (02 02 16 TP08):  " + FormatHex(SafeInvoke(0x02, 0x02, 0x16), 8));
            sb.AppendLine("PwrAC   (02 05 00 GPCI):  " + FormatHex(SafeInvoke(0x02, 0x05, 0x00), 8));
            sb.AppendLine("PwrBat  (02 05 02 GPCI):  " + FormatHex(SafeInvoke(0x02, 0x05, 0x02), 8));
            sb.AppendLine("PD1 mV  (02 09 00 GCVA):  " + FormatHex(SafeInvoke(0x02, 0x09, 0x00), 8));
            sb.AppendLine("PD2 mV  (02 09 01 GCVA):  " + FormatHex(SafeInvoke(0x02, 0x09, 0x01), 8));
            sb.AppendLine("Bat mV  (02 09 20 GCVA):  " + FormatHex(SafeInvoke(0x02, 0x09, 0x20), 8));
            sb.AppendLine("Bat mA  (02 09 30 GCVA):  " + FormatHex(SafeInvoke(0x02, 0x09, 0x30), 8));
            return sb.ToString();
        }

        private static byte[] SafeInvoke(params byte[] payload)
        {
            try { return InvokeOemWmi(payload); }
            catch { return null; }
        }

        private static string FormatHex(byte[] buf, int maxLen)
        {
            if (buf == null) return "<null>";
            int n = Math.Min(buf.Length, maxLen);
            string[] parts = new string[n];
            for (int i = 0; i < n; i++) parts[i] = buf[i].ToString("X2");
            return string.Join(" ", parts) + " (len=" + buf.Length + ")";
        }

        public static ChargeLimit GetLimit()
        {
            int proto;
            lock (_wmiLock) { proto = _protocolMode; }
            if (proto != 2)
            {
                byte[] reply = InvokeOemWmi(new byte[] { SubsystemPower, CmdGetSmartMode });
                if (reply != null && reply.Length >= 5 && reply[0] == 0)
                {
                    lock (_wmiLock) { _protocolMode = 1; }
                    return new ChargeLimit
                    {
                        Status = reply[0],
                        Mode   = reply[1],
                        Lower  = reply[3],
                        Upper  = reply[4]
                    };
                }
            }

            byte[] legacyReply = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                legacyReply = InvokeOemWmi(new byte[] { SubsystemPower, CmdGetLegacyThresh });
                if (legacyReply != null && legacyReply.Length >= 3 && legacyReply[0] == 0) break;
            }

            if (legacyReply == null || legacyReply.Length < 3)
                throw new InvalidOperationException("BIOS 返回空数据。");
            if (legacyReply[0] != 0)
                throw new InvalidOperationException(string.Format("BIOS 返回错误码 0x{0:X2}。", legacyReply[0]));

            lock (_wmiLock) { _protocolMode = 2; }

            // DSDT GBTT (03 11) 固定布局: [0]=STAT, [1]=STCP(起充), [2]=SPCP(停充)
            byte start = legacyReply[1];
            byte end = legacyReply[2];

            // (0, 0) 代表关闭限充（满充至 100%）
            if (start == 0 && end == 0)
            {
                start = 0;
                end = 100;
            }

            return new ChargeLimit
            {
                Status = legacyReply[0],
                Mode   = 0x10,
                Lower  = start,
                Upper  = end
            };
        }

        /// <summary>
        /// 解除限充保护（充满到 100%）：BIOS 2.12 SBTT 要求 PCPV > TCPV，直接发 (0, 100)；
        /// 若旧机型拒绝 (0, 100)，再回退 (0,0)->60ms->(0,100) 或 (95,100)。
        /// </summary>
        public static ChargeLimit DisableLimit()
        {
            int proto;
            lock (_wmiLock) { proto = _protocolMode; }
            if (proto == 0)
            {
                try { GetLimit(); } catch { }
                lock (_wmiLock) { proto = _protocolMode; }
            }

            if (proto == 1)
            {
                return SetLimit(95, 100);
            }

            byte[] reply = InvokeOemWmi(new byte[] { SubsystemPower, CmdSetLegacyThresh, 0, 100 });
            if (reply == null || reply.Length < 1 || reply[0] != 0)
            {
                SafeInvoke(SubsystemPower, CmdSetLegacyThresh, 0, 0);
                Thread.Sleep(60);
                reply = InvokeOemWmi(new byte[] { SubsystemPower, CmdSetLegacyThresh, 0, 100 });
                if (reply == null || reply.Length < 1 || reply[0] != 0)
                    return SetLimit(95, 100);
            }
            return GetLimit();
        }

        public static ChargeLimit SetLimit(byte lower, byte upper)
        {
            if (lower == 0 && upper == 100)
            {
                return DisableLimit();
            }

            string validationError;
            if (!ValidateThresholds(lower, upper, out validationError))
                throw new ArgumentOutOfRangeException("upper", validationError);

            int proto;
            lock (_wmiLock) { proto = _protocolMode; }
            if (proto == 0)
            {
                try { GetLimit(); } catch { }
                lock (_wmiLock) { proto = _protocolMode; }
            }

            if (proto == 1)
            {
                byte[] setReply = InvokeOemWmi(new byte[]
                {
                    SubsystemPower, CmdSetSmartMode, DefaultMode, DefaultP3, lower, upper
                });
                if (setReply == null || setReply.Length < 1 || setReply[0] != 0)
                {
                    string st = (setReply != null && setReply.Length > 0) ? string.Format("0x{0:X2}", setReply[0]) : "null";
                    throw new InvalidOperationException("BIOS 拒绝限充设置 (" + st + ")。");
                }
                return GetLimit();
            }

            byte[] reply = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                reply = InvokeOemWmi(new byte[] { SubsystemPower, CmdSetLegacyThresh, lower, upper });
                if (reply != null && reply.Length >= 1 && reply[0] == 0) break;
            }
            if (reply == null || reply.Length < 1 || reply[0] != 0)
            {
                string st = (reply != null && reply.Length > 0) ? string.Format("0x{0:X2}", reply[0]) : "null";
                throw new InvalidOperationException("BIOS 拒绝限充指令 03 10 (" + st + ")。");
            }
            return GetLimit();
        }

        public static int GetBrightness()
        {
            lock (_wmiLock)
            {
                try
                {
                    ManagementScope scope = GetScope();
                    using (ManagementClass mc = new ManagementClass(scope, new ManagementPath("WmiMonitorBrightness"), null))
                    using (ManagementObjectCollection moc = mc.GetInstances())
                    {
                        foreach (ManagementObject mo in moc)
                        {
                            using (mo)
                            {
                                object val = mo["CurrentBrightness"];
                                if (val != null) return Convert.ToInt32(val);
                            }
                        }
                    }
                }
                catch { }
                return -1;
            }
        }

        public static bool SetBrightness(int percent)
        {
            int clamped = Math.Max(0, Math.Min(100, percent));
            lock (_wmiLock)
            {
                try
                {
                    ManagementScope scope = GetScope();
                    using (ManagementClass mc = new ManagementClass(scope, new ManagementPath("WmiMonitorBrightnessMethods"), null))
                    using (ManagementObjectCollection moc = mc.GetInstances())
                    {
                        foreach (ManagementObject mo in moc)
                        {
                            using (mo)
                            {
                                mo.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)clamped });
                                return true;
                            }
                        }
                    }
                }
                catch { return false; }
                return false;
            }
        }

        public static string FormatFriendlyError(Exception ex)
        {
            ManagementException mex = ex as ManagementException;
            if (mex != null)
            {
                if (mex.ErrorCode == ManagementStatus.AccessDenied)
                    return "无权访问 ROOT\\WMI，请以管理员身份运行。";
                if (mex.ErrorCode == ManagementStatus.NotFound || mex.ErrorCode == ManagementStatus.InvalidClass)
                    return "未检测到荣耀/华为 ACPI-WMI 接口。";
                return string.Format("WMI 错误 ({0})", mex.ErrorCode);
            }
            return ex.Message;
        }

        public static byte[] InvokeRaw(params byte[] payload)
        {
            return InvokeOemWmi(payload);
        }

        private static byte[] InvokeOemWmi(byte[] payload)
        {
            lock (_wmiLock)
            {
                if (_wmiNotPresent)
                    return null;
                if (DateTime.UtcNow < _wmiDeniedUntilUtc)
                    throw new UnauthorizedAccessException("无权访问 ROOT\\WMI，请以管理员身份运行。");

                try
                {
                    if (_sharedOemObj == null)
                    {
                        ManagementScope scope = GetScope();
                        _sharedOemObj = new ManagementObject(scope, new ManagementPath(InstancePath), null);
                    }

                    using (ManagementBaseObject inParams = _sharedOemObj.GetMethodParameters("OemWMIfun"))
                    {
                        byte[] input = new byte[64];
                        Array.Copy(payload, input, Math.Min(payload.Length, input.Length));
                        inParams["u8Input"] = input;

                        using (ManagementBaseObject outParams = _sharedOemObj.InvokeMethod("OemWMIfun", inParams, null))
                        {
                            if (outParams == null) return null;
                            return outParams["u8Output"] as byte[];
                        }
                    }
                }
                catch (ManagementException mex)
                {
                    if (_sharedOemObj != null) { try { _sharedOemObj.Dispose(); } catch { } _sharedOemObj = null; }
                    if (mex.ErrorCode == ManagementStatus.AccessDenied)
                    {
                        _sharedScope = null;
                        _wmiDeniedUntilUtc = DateTime.UtcNow.AddSeconds(60);
                    }
                    else if (mex.ErrorCode == ManagementStatus.InvalidClass || mex.ErrorCode == ManagementStatus.NotFound)
                    {
                        _wmiNotPresent = true;
                    }
                    throw;
                }
                catch
                {
                    if (_sharedOemObj != null) { try { _sharedOemObj.Dispose(); } catch { } _sharedOemObj = null; }
                    throw;
                }
            }
        }
    }
}
