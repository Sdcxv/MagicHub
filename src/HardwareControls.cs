using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HwCharge
{
    internal enum PowerFlowKind
    {
        AcBypass = 0,       // 插电停充直供 (0.0W 电池净流，零损耗)
        AcCharging = 1,     // 插电充电中 (+W 充入电芯)
        DcDischarging = 2   // 离电耗电中 (-W 整机由电芯供电)
    }

    internal struct HardwareTelemetry
    {
        public bool OnAc;
        public bool IsCharging;
        public PowerFlowKind FlowKind;
        public int BatteryPercent;
        public double PowerWatts;      // 电池净功率: >0 充电(+W), <0 放电(-W), 0 直供
        public double BatteryVolts;    // EC GCVA(0x20) 电芯实时电压 (V)
        public int BatteryCurrentMa;   // EC GCVA(0x30) 电芯实时电流 (带符号 mA)
        public bool BatteryVoltsOk;    // 电芯电压读数有效标志
        public bool BatteryCurrentOk;  // 电芯电流读数有效标志
        public double CpuPackageWatts; // AMD 5800H RAPL 实时封装功耗 (W)
        public double AcInputWatts;    // EC GPCI(00) 读值 (ACCH:ACCL×PD电压，高功率适配器下常为协议上限)
        public double PdVolts;         // Type-C PD 协商电压 (V, GCVA 0x00/01)
        public double PdCurrentAmps;   // Type-C PD 协商最大电流 (A, GCVA 0x10/11)
        public int PdContractWatts;    // PD 协议协商上限功率 = V × A (W)
        public int PdPort;             // 当前供电 Type-C 端口 (1/2, 0=未知/离电)
        public double SystemWatts;     // 真实整机功耗 (仅离电 DC=|PowerWatts| 有效; AC 保持 0)
        public int RemainingMwh;
        public int FullCapMwh;
        public int DesignCapMwh;
        public double HealthPercent;
        public int CycleCount;

        // BIOS 2.12 GTMP (02 02) 多点 EC 温度传感器 (-1 表示无权限/不可用)
        public int CpuTempC;           // 0x00 TP00 (回退 ACPI TZ01)
        public int GpuTempC;           // 0x01 TP01 Vega 核显区
        public int SocTempC;           // 0x05 TP04 SoC 供电区
        public int ChargerTempC;       // 0x08 TP03 充电 IC
        public int MemTempC;           // 0x0B TP05 DDR4 内存区
        public int BatteryTempC;       // 0x0E BTEM 电芯温度
        public int PalmTempC;          // 0x0F TP06 掌托/环境
        public int ChassisTempC;       // 兼容别名 (= PalmTempC / SocTempC)

        public int Fan0Rpm;            // EC 02 08 00 左风扇 RPM (-1 不可用)
        public int Fan1Rpm;            // EC 02 08 01 右风扇 RPM (-1 不可用)
        public double CpuFreqGhz;      // 真实主频
        public int CpuPerfPct;
        public int CpuLoadPct;         // 实时 CPU 占用率 %
        public int GpuLoadPct;         // 实时核显 3D 占用率 % (PDH 内核直读)
        public int GpuDedMemMb;        // 核显专用显存 MB
        public int GpuSharedMemMb;     // 核显共享内存 MB
        public int BoardTempC;         // 0x06 TP0A 主板关键控温区
        public double RamUsedGb;
        public double RamTotalGb;
        public int RamLoadPct;

        // 磁盘实时状态 (PhysicalDisk + DriveInfo C:)
        public int DiskActivePct;
        public double DiskReadMBs;
        public double DiskWriteMBs;
        public double DiskCFreeGb;
        public double DiskCTotalGb;
        public int DiskCUsedPct;

        // 物理网络状态（严格过滤虚拟网卡/TUN）
        public bool NetConnected;
        public string NetKind;         // "Wi-Fi" / "以太网" / "离线"
        public int NetLinkMbps;        // 物理协商速率 Mbps
        public double NetDownKBs;      // 实时下载 KB/s
        public double NetUpKBs;        // 实时上传 KB/s

        public bool? BiosTurboActive;  // BIOS 04 0E (GTUB): true=50W, false=35W
        public int StapmLimitW;        // 当前 BIOS STAPM 功率墙 (W)
        public string EtaText;         // "4h20m" / "→85% 18m"
    }

    internal struct DisplayTopologyInfo
    {
        public bool HasInternalPanel;
        public bool HasExternalMonitor;
        public bool IsCloned;
        public string InternalDeviceName;
        public string ActiveTargetDevice;
        public int CurrentHz;
        public int MinHz;
        public int MaxHz;
        public HashSet<int> SupportedRates;
        public bool HasPrimaryExternalSwitchableHz;
        public string PrimaryExternalDeviceName;
        public int PrimaryExternalHz;
        public int PrimaryExternalMinHz;
        public int PrimaryExternalMaxHz;
        public HashSet<int> PrimaryExternalRates;
    }

    internal static class HardwareControls
    {
        // ==================== 1. Win32 powrprof.dll 原生内核 API（零 powercfg.exe 子进程） ====================

        [DllImport("powrprof.dll")]
        private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, ref Guid SchemeGuid);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadACValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint AcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerReadDCValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, out uint DcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteACValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, uint AcValueIndex);

        [DllImport("powrprof.dll")]
        private static extern uint PowerWriteDCValueIndex(IntPtr RootPowerKey, ref Guid SchemeGuid, ref Guid SubGroupOfPowerSettingsGuid, ref Guid PowerSettingGuid, uint DcValueIndex);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr hMem);

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_BATTERY_STATE
        {
            [MarshalAs(UnmanagedType.U1)] public bool AcOnLine;
            [MarshalAs(UnmanagedType.U1)] public bool BatteryPresent;
            [MarshalAs(UnmanagedType.U1)] public bool Charging;
            [MarshalAs(UnmanagedType.U1)] public bool Discharging;
            public byte Spare1, Spare2, Spare3;
            public byte Tag;
            public uint MaxCapacity;
            public uint RemainingCapacity;
            public int Rate; // signed mW: >0 charging, <0 discharging
            public uint EstimatedTime;
            public uint DefaultAlert1;
            public uint DefaultAlert2;
        }

        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(int InformationLevel, IntPtr InputBuffer, uint InputBufferLength, out SYSTEM_BATTERY_STATE OutputBuffer, uint OutputBufferLength);

        private const int SystemBatteryStateLevel = 5;

        private static Guid SubProcessor     = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        private static Guid GuidBoostMode    = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
        private static Guid GuidProcFreqMax  = new Guid("75b0ae3f-bce0-45a7-8c89-c9611c25e100");
        private static Guid GuidSysCoolPol   = new Guid("94d3a615-a899-4ac5-ae2b-e4d8f634367f");
        private static Guid SubEnergySaver   = new Guid("de830923-a562-41af-a086-e3a2c6bad2da");
        private static Guid GuidEsThreshold  = new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");
        private static Guid GuidEsBrightness = new Guid("13d09884-f74e-474a-a852-b6bde8ad03a8");

        private static bool TryGetActiveScheme(out Guid scheme)
        {
            scheme = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out ptr) == 0 && ptr != IntPtr.Zero)
                {
                    scheme = (Guid)Marshal.PtrToStructure(ptr, typeof(Guid));
                    return true;
                }
            }
            catch { }
            finally { if (ptr != IntPtr.Zero) LocalFree(ptr); }
            return false;
        }

        private static uint ReadPowerValue(bool onAc, ref Guid sub, ref Guid setting, uint fallback)
        {
            Guid scheme;
            if (!TryGetActiveScheme(out scheme)) return fallback;
            uint val;
            uint res = onAc
                ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out val)
                : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out val);
            return res == 0 ? val : fallback;
        }

        private static void WritePowerValue(bool onAc, ref Guid sub, ref Guid setting, uint value)
        {
            Guid scheme;
            if (!TryGetActiveScheme(out scheme)) return;
            if (onAc) PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
            else      PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, value);
            PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        }

        /// <summary>
        /// 恢复并保持正常的系统低电量节能阈值 (20%)，绝不设成 100% 与系统互掐闪烁；
        /// 仅确保低电量节能触发时不二次压暗亮度 (ESBRIGHTNESS = 100)。
        /// </summary>
        public static void EnsureMeetingEnergySaverPolicy(bool enable)
        {
            if (!enable) return;
            uint curThresh = ReadPowerValue(false, ref SubEnergySaver, ref GuidEsThreshold, 20u);
            uint curBright = ReadPowerValue(false, ref SubEnergySaver, ref GuidEsBrightness, 100u);
            // 若之前曾被错设成 >50%（如 100%），强制恢复为正常 20%
            if (curThresh > 50u || curBright != 100u)
            {
                Guid scheme;
                if (!TryGetActiveScheme(out scheme)) return;
                if (curThresh > 50u)
                    PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubEnergySaver, ref GuidEsThreshold, 20u);
                if (curBright != 100u)
                    PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubEnergySaver, ref GuidEsBrightness, 100u);
                PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            }
        }

        /// <summary>
        /// 从内核电源策略 + BIOS (GTUB 04 0E) 真实回读当前性能档位（防止 GTUB 写入失败时覆盖实际限频态）。
        /// </summary>
        public static PerfTier ReadCurrentPerfTier(bool onAc)
        {
            uint boost = ReadPowerValue(onAc, ref SubProcessor, ref GuidBoostMode, 2u);
            uint fmax  = ReadPowerValue(onAc, ref SubProcessor, ref GuidProcFreqMax, 0u);
            if (boost == 0 || (fmax > 0 && fmax <= 3800))
                return PerfTier.QuietMeeting;
            if (boost == 3 || boost == 4)
                return PerfTier.BalancedOffice;
            if (onAc)
            {
                bool? turbo = GetBiosTurboMode();
                if (turbo.HasValue) return turbo.Value ? PerfTier.FullBoost : PerfTier.BalancedOffice;
            }
            return PerfTier.FullBoost;
        }

        public static bool ApplyPowerPolicyRaw(bool onAc, uint boost, uint fmaxMhz, uint cool, bool? biosTurbo)
        {
            bool biosOk = true;
            bool biosSupported = false;
            if (onAc && biosTurbo.HasValue)
            {
                // 仅 HONOR 平台存在 BIOS 睿频开关；M600 等非 HONOR 设备跳过该写入且不视为失败
                bool? curTurbo = GetBiosTurboMode();
                if (curTurbo.HasValue)
                {
                    biosSupported = true;
                    if (curTurbo.Value != biosTurbo.Value)
                        biosOk = SetBiosTurboMode(biosTurbo.Value);
                }
            }

            Guid scheme;
            if (!TryGetActiveScheme(out scheme)) return false;

            uint fval = (fmaxMhz == 0 || fmaxMhz >= 4450) ? 0u : Math.Max(1800u, Math.Min(4400u, fmaxMhz));
            uint r1, r2, r3, r4;
            if (onAc)
            {
                r1 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidBoostMode, boost);
                r2 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidProcFreqMax, fval);
                r3 = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidSysCoolPol, cool);
            }
            else
            {
                r1 = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidBoostMode, boost);
                r2 = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidProcFreqMax, fval);
                r3 = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidSysCoolPol, cool);
            }
            r4 = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            bool needBiosOk = biosSupported && biosTurbo.HasValue && biosTurbo.Value;
            return (r1 == 0 && r2 == 0 && r3 == 0 && r4 == 0) && (!needBiosOk || biosOk);
        }

        public static bool ApplyPerfTier(PerfTier tier, bool onAc)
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
            return ApplyPowerPolicyRaw(onAc, boost, fmax, cool, onAc ? (bool?)(tier == PerfTier.FullBoost) : null);
        }

        public static int GetMaxProcessorFreqMhz(bool onAc)
        {
            return (int)ReadPowerValue(onAc, ref SubProcessor, ref GuidProcFreqMax, 0u);
        }

        public static bool SetMaxProcessorFreqMhz(bool onAc, int mhz)
        {
            Guid scheme;
            if (!TryGetActiveScheme(out scheme)) return false;
            uint val = (mhz <= 0) ? 0u : (uint)Math.Max(1800, Math.Min(6000, mhz));
            uint r1 = onAc
                ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidProcFreqMax, val)
                : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidProcFreqMax, val);
            uint r2 = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
            return r1 == 0 && r2 == 0;
        }

        // ==================== 2. 荣耀 BIOS 2.12 ACPI-WMI 原生硬件接口 ====================

        private static int _cachedPdPort = -1; // 0=Port1, 1=Port2
        private static DateTime _lastAuxEcUtc = DateTime.MinValue;
        private static int _auxGpuT = -1, _auxSocT = -1, _auxBoardT = -1, _auxChgT = -1, _auxMemT = -1, _auxPalmT = -1;
        private static double _auxBatVolts = 0;
        private static int _auxBatMa = 0;
        private static bool _auxBatVoltsOk = false;
        private static bool _auxBatCurrentOk = false;

        /// <summary>
        /// 读取 DSDT GCVA (02 09 20 / 30) 电芯实时电压 (V) 与有符号电流 (mA)，带有效标志。
        /// </summary>
        public static void ReadBatteryElectricalEc(out double volts, out int signedMa, out bool voltsOk, out bool currentOk)
        {
            volts = 0;
            signedMa = 0;
            voltsOk = false;
            currentOk = false;
            try
            {
                int mv = ReadGcvaWord(0x20);
                if (mv > 5000 && mv < 25000)
                {
                    volts = Math.Round(mv / 1000.0, 2);
                    voltsOk = true;
                }

                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x09, 0x30);
                if (r != null && r.Length >= 4 && r[0] == 0)
                {
                    int mag = r[2] | (r[3] << 8);
                    if (mag >= 0 && mag < 20000)
                    {
                        signedMa = (r[1] != 0) ? -mag : mag;
                        currentOk = true;
                    }
                }
            }
            catch { }
        }

        public static bool? GetBiosTurboMode()
        {
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x04, 0x0E);
                if (r != null && r.Length >= 2 && r[0] == 0) return r[1] != 0;
            }
            catch { }
            return null;
        }

        public static bool SetBiosTurboMode(bool highPerf)
        {
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x04, 0x0F, highPerf ? (byte)1 : (byte)0);
                return r != null && r.Length >= 1 && r[0] == 0;
            }
            catch { return false; }
        }

        public static int GetEcTempC(byte sensorId)
        {
            if (!HasHonorWmi) return -1;
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x02, sensorId);
                if (r != null && r.Length >= 3 && r[0] == 0)
                {
                    int val = (r[1] == 1) ? -r[2] : r[2];
                    if (val > -40 && val < 120 && val != 0) return val;
                }
            }
            catch { }
            return -1;
        }

        public static int GetBatteryTempC()
        {
            return GetEcTempC(0x0E);
        }

        public static int GetFanRpm(byte fanIndex)
        {
            if (!HasHonorWmi) return -1;
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x08, fanIndex);
                if (r != null && r.Length >= 3 && r[0] == 0)
                {
                    int rpm = r[1] | (r[2] << 8);
                    if (rpm >= 0 && rpm <= 12000) return rpm;
                }
            }
            catch { }
            return -1;
        }

        public static bool SetKeyboardBacklightLevel(int level)
        {
            // DSDT SLIV (02 07): 0x00=关, 0x02=低亮, 0x04=高亮 -> 写入 EC 0x3B84
            try
            {
                byte code = (level <= 0) ? (byte)0x00 : ((level == 1) ? (byte)0x02 : (byte)0x04);
                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x07, code);
                return r != null && r.Length >= 1 && r[0] == 0;
            }
            catch { return false; }
        }

        public static void ReadAcAdapterPower(out double pdVolts, out double pdAmps, out int pdPort, out double acInputWatts)
        {
            pdVolts = 0;
            pdAmps = 0;
            pdPort = 0;
            acInputWatts = 0;
            try
            {
                // 1. 读 GPCI(02 05 00)：DSDT 定义为 (ACCH:ACCL) × PD_mV / 1e6 (1 字节整数 W，仅 >=12.8V 有效)
                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x05, 0x00);
                if (r != null && r.Length >= 2 && r[0] == 0 && r[1] > 0 && r[1] < 240)
                {
                    acInputWatts = r[1];
                }

                // 2. 同时对比 USB-C Port 1 与 Port 2（防止双口并插锁死低功率扩展坞端口）
                int mv0 = ReadGcvaWord(0x00);
                int ma0 = (mv0 >= 3000) ? ReadGcvaWord(0x10) : 0;
                long p0 = (long)mv0 * Math.Max(0, ma0);

                int mv1 = ReadGcvaWord(0x01);
                int ma1 = (mv1 >= 3000) ? ReadGcvaWord(0x11) : 0;
                long p1 = (long)mv1 * Math.Max(0, ma1);

                int bestPort = -1, bestMv = 0, bestMa = 0;
                if (p1 > p0 || (p1 == p0 && mv1 > mv0))
                {
                    if (mv1 >= 3000) { bestPort = 1; bestMv = mv1; bestMa = ma1; }
                }
                else
                {
                    if (mv0 >= 3000) { bestPort = 0; bestMv = mv0; bestMa = ma0; }
                }

                if (bestPort >= 0)
                {
                    _cachedPdPort = bestPort;
                    pdPort = bestPort + 1;
                    pdVolts = bestMv / 1000.0;
                    if (bestMa >= 500 && bestMa <= 10000)
                        pdAmps = bestMa / 1000.0;
                }
            }
            catch { }
        }

        private static int ReadGcvaWord(byte id)
        {
            byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x09, id);
            if (r != null && r.Length >= 4 && r[0] == 0)
            {
                return r[2] | (r[3] << 8);
            }
            return 0;
        }

        public static bool? GetFnLock()
        {
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x04, 0x06);
                if (r != null && r.Length >= 2 && r[0] == 0) return r[1] == 2;
            }
            catch { }
            return null;
        }

        public static bool SetFnLock(bool standardFKeys)
        {
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x04, 0x07, standardFKeys ? (byte)2 : (byte)1);
                return r != null && r.Length >= 1 && r[0] == 0;
            }
            catch { return false; }
        }

        public static int GetKeyboardTimeoutSeconds()
        {
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x06, 0x12);
                if (r != null && r.Length >= 3 && r[0] == 0) return r[1] | (r[2] << 8);
            }
            catch { }
            return -1;
        }

        public static bool SetKeyboardTimeoutSeconds(int seconds)
        {
            try
            {
                int clamped = Math.Max(0, Math.Min(3600, seconds));
                byte[] r = WmiBatteryClient.InvokeRaw(0x06, 0x11, (byte)(clamped & 0xFF), (byte)((clamped >> 8) & 0xFF));
                return r != null && r.Length >= 1 && r[0] == 0;
            }
            catch { return false; }
        }

        public static bool SetMicMuteLed(bool muted)
        {
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x04, 0x0B, muted ? (byte)1 : (byte)0);
                return r != null && r.Length >= 1 && r[0] == 0;
            }
            catch { return false; }
        }

        // ==================== 3. 显示拓扑精准识别（只控内屏 eDP，绝不污染外接屏） ====================

        private const uint QDC_ONLY_ACTIVE_PATHS = 2;
        private const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000;
        private const uint DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED = 11;
        private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_RATIONAL { public uint Numerator; public uint Denominator; }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_SOURCE_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_TARGET_INFO
        {
            public LUID adapterId;
            public uint id;
            public uint modeInfoIdx;
            public uint outputTechnology;
            public uint rotation;
            public uint scaling;
            public DISPLAYCONFIG_RATIONAL refreshRate;
            public uint scanLineOrdering;
            [MarshalAs(UnmanagedType.Bool)] public bool targetAvailable;
            public uint statusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_PATH_INFO
        {
            public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
            public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
            public uint flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DISPLAYCONFIG_MODE_INFO
        {
            public uint infoType;
            public uint id;
            public LUID adapterId;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 48)]
            public byte[] data;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            public uint type;
            public uint size;
            public LUID adapterId;
            public uint id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string viewGdiDeviceName;
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray, ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        }

        private const int ENUM_CURRENT_SETTINGS = -1;
        private const int DM_DISPLAYFREQUENCY = 0x00400000;
        private const int DISPLAY_DEVICE_ACTIVE = 0x00000001;
        private const int DISPLAY_DEVICE_PRIMARY_DEVICE = 0x00000004;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        }

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplaySettingsEx(string deviceName, int modeNum, ref DEVMODE devMode, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern int ChangeDisplaySettingsEx(string lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, int dwflags, IntPtr lParam);

        public static DisplayTopologyInfo QueryDisplayTopology()
        {
            DisplayTopologyInfo info = new DisplayTopologyInfo
            {
                SupportedRates = new HashSet<int>(),
                CurrentHz = 0, MinHz = 0, MaxHz = 0
            };

            try
            {
                uint pathCount, modeCount;
                if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) == 0 && pathCount > 0)
                {
                    DISPLAYCONFIG_PATH_INFO[] paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
                    DISPLAYCONFIG_MODE_INFO[] modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
                    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) == 0)
                    {
                        for (int i = 0; i < pathCount; i++)
                        {
                            uint tech = paths[i].targetInfo.outputTechnology;
                            bool isInternal = (tech == DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL || tech == DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED);

                            DISPLAYCONFIG_SOURCE_DEVICE_NAME srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                            srcName.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                            srcName.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                            srcName.adapterId = paths[i].sourceInfo.adapterId;
                            srcName.id = paths[i].sourceInfo.id;

                            string gdiName = null;
                            if (DisplayConfigGetDeviceInfo(ref srcName) == 0)
                                gdiName = srcName.viewGdiDeviceName;

                            if (isInternal)
                            {
                                info.HasInternalPanel = true;
                                if (!string.IsNullOrEmpty(gdiName)) info.InternalDeviceName = gdiName;
                            }
                            else
                            {
                                info.HasExternalMonitor = true;
                                if (!string.IsNullOrEmpty(gdiName) && !string.IsNullOrEmpty(info.InternalDeviceName) &&
                                    string.Equals(gdiName, info.InternalDeviceName, StringComparison.OrdinalIgnoreCase))
                                {
                                    info.IsCloned = true;
                                }
                            }
                        }
                        if (info.HasInternalPanel && info.HasExternalMonitor && !info.IsCloned)
                        {
                            for (int i = 0; i < pathCount; i++)
                            {
                                uint tech = paths[i].targetInfo.outputTechnology;
                                bool isExt = !(tech == DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL || tech == DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED);
                                if (!isExt) continue;
                                DISPLAYCONFIG_SOURCE_DEVICE_NAME srcName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                                srcName.type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                                srcName.size = (uint)Marshal.SizeOf(typeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                                srcName.adapterId = paths[i].sourceInfo.adapterId;
                                srcName.id = paths[i].sourceInfo.id;
                                if (DisplayConfigGetDeviceInfo(ref srcName) == 0 &&
                                    string.Equals(srcName.viewGdiDeviceName, info.InternalDeviceName, StringComparison.OrdinalIgnoreCase))
                                {
                                    info.IsCloned = true;
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            // 严格仅枚举内屏刷新率；合盖仅外接屏时绝不枚举外接屏冒充内屏
            if (!info.HasInternalPanel || string.IsNullOrEmpty(info.InternalDeviceName))
            {
                info.ActiveTargetDevice = null;
                info.CurrentHz = 0;
                info.MinHz = 0;
                info.MaxHz = 0;

                // 单独探测主外接显示器刷新率元数据，绝不污染内屏字段
                try
                {
                    string primaryDev = null;
                    string firstActiveDev = null;
                    for (uint i = 0; i < 32; i++)
                    {
                        DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
                        dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                        if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                        if ((dd.StateFlags & DISPLAY_DEVICE_ACTIVE) == 0) continue;
                        if (firstActiveDev == null) firstActiveDev = dd.DeviceName;
                        if ((dd.StateFlags & DISPLAY_DEVICE_PRIMARY_DEVICE) != 0)
                        {
                            primaryDev = dd.DeviceName;
                            break;
                        }
                    }
                    string extDev = primaryDev ?? firstActiveDev;
                    if (!string.IsNullOrEmpty(extDev))
                    {
                        DEVMODE curExt = new DEVMODE();
                        curExt.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                        if (EnumDisplaySettingsEx(extDev, ENUM_CURRENT_SETTINGS, ref curExt, 0))
                        {
                            info.PrimaryExternalDeviceName = extDev;
                            info.PrimaryExternalHz = curExt.dmDisplayFrequency;
                            info.PrimaryExternalMinHz = curExt.dmDisplayFrequency;
                            info.PrimaryExternalMaxHz = curExt.dmDisplayFrequency;
                            info.PrimaryExternalRates = new HashSet<int>();
                            info.PrimaryExternalRates.Add(curExt.dmDisplayFrequency);

                            DEVMODE dmExt = new DEVMODE();
                            dmExt.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                            for (int i = 0; EnumDisplaySettingsEx(extDev, i, ref dmExt, 0); i++)
                            {
                                if (dmExt.dmPelsWidth == curExt.dmPelsWidth &&
                                    dmExt.dmPelsHeight == curExt.dmPelsHeight &&
                                    dmExt.dmBitsPerPel == curExt.dmBitsPerPel &&
                                    dmExt.dmDisplayOrientation == curExt.dmDisplayOrientation &&
                                    dmExt.dmDisplayFlags == curExt.dmDisplayFlags &&
                                    dmExt.dmDisplayFrequency >= 40)
                                {
                                    info.PrimaryExternalRates.Add(dmExt.dmDisplayFrequency);
                                    if (dmExt.dmDisplayFrequency < info.PrimaryExternalMinHz) info.PrimaryExternalMinHz = dmExt.dmDisplayFrequency;
                                    if (dmExt.dmDisplayFrequency > info.PrimaryExternalMaxHz) info.PrimaryExternalMaxHz = dmExt.dmDisplayFrequency;
                                }
                            }
                            info.HasPrimaryExternalSwitchableHz = (info.PrimaryExternalMaxHz > info.PrimaryExternalMinHz);
                        }
                    }
                }
                catch { }
                return info;
            }
            info.ActiveTargetDevice = info.InternalDeviceName;

            try
            {
                DEVMODE cur = new DEVMODE();
                cur.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (EnumDisplaySettingsEx(info.ActiveTargetDevice, ENUM_CURRENT_SETTINGS, ref cur, 0))
                {
                    info.CurrentHz = cur.dmDisplayFrequency;
                    info.MinHz = info.CurrentHz;
                    info.MaxHz = info.CurrentHz;
                    info.SupportedRates.Add(info.CurrentHz);

                    DEVMODE dm = new DEVMODE();
                    dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                    for (int i = 0; EnumDisplaySettingsEx(info.ActiveTargetDevice, i, ref dm, 0); i++)
                    {
                        if (dm.dmPelsWidth == cur.dmPelsWidth &&
                            dm.dmPelsHeight == cur.dmPelsHeight &&
                            dm.dmBitsPerPel == cur.dmBitsPerPel &&
                            dm.dmDisplayOrientation == cur.dmDisplayOrientation &&
                            dm.dmDisplayFlags == cur.dmDisplayFlags &&
                            dm.dmDisplayFrequency >= 40)
                        {
                            info.SupportedRates.Add(dm.dmDisplayFrequency);
                            if (dm.dmDisplayFrequency < info.MinHz) info.MinHz = dm.dmDisplayFrequency;
                            if (dm.dmDisplayFrequency > info.MaxHz) info.MaxHz = dm.dmDisplayFrequency;
                        }
                    }
                }
            }
            catch { }

            return info;
        }

        /// <summary>
        /// 精确安全切刷新率：校验离散支持表，不传 CDS_UPDATEREGISTRY 避免永久污染外接屏配置。
        /// </summary>
        private const int DM_BITSPERPEL       = 0x00040000;
        private const int DM_PELSWIDTH        = 0x00080000;
        private const int DM_PELSHEIGHT       = 0x00100000;

        public static bool SetDisplayRefreshRate(string deviceName, int targetHz, HashSet<int> supportedRates)
        {
            if (supportedRates == null || !supportedRates.Contains(targetHz)) return false;
            try
            {
                DEVMODE cur = new DEVMODE();
                cur.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (!EnumDisplaySettingsEx(deviceName, ENUM_CURRENT_SETTINGS, ref cur, 0)) return false;
                if (cur.dmDisplayFrequency == targetHz) return true;

                cur.dmDisplayFrequency = targetHz;
                cur.dmFields = DM_DISPLAYFREQUENCY | DM_PELSWIDTH | DM_PELSHEIGHT | DM_BITSPERPEL;
                // flags = 0 (临时生效，绝不污染持久注册表)
                return ChangeDisplaySettingsEx(deviceName, ref cur, IntPtr.Zero, 0, IntPtr.Zero) == 0;
            }
            catch { return false; }
        }

        // ==================== 4. Core Audio 全活跃麦克风硬静音（严密 COM 释放，防副麦漏音） ====================

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorCom { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);
            [PreserveSig]
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int NotImpl1();
            int NotImpl2();
            int GetChannelCount(out int pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig]
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig]
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        internal enum MicMuteOutcome
        {
            Ok = 0,
            NoActiveDevice = 1,
            Failed = 2
        }

        public static void ProbeMicState(out bool available, out bool allMuted, out int activeCount, out int controllableCount, out int lastHr)
        {
            available = false;
            allMuted = false;
            activeCount = 0;
            controllableCount = 0;
            lastHr = 0;

            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection col = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                // eCapture=1, DEVICE_STATE_ACTIVE=1
                int hr = enumerator.EnumAudioEndpoints(1, 1, out col);
                lastHr = hr;
                if (hr != 0 || col == null) return;
                uint count;
                hr = col.GetCount(out count);
                lastHr = hr;
                if (hr != 0 || count == 0) return;

                activeCount = (int)count;
                bool anyUnmuted = false;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null;
                    object rawObj = null;
                    IAudioEndpointVolume vol = null;
                    try
                    {
                        if (col.Item(i, out dev) == 0 && dev != null)
                        {
                            int actHr = dev.Activate(ref iid, 23, IntPtr.Zero, out rawObj);
                            if (actHr != 0) actHr = dev.Activate(ref iid, 1, IntPtr.Zero, out rawObj);
                            if (actHr == 0)
                            {
                                vol = rawObj as IAudioEndpointVolume;
                                bool m;
                                if (vol != null)
                                {
                                    int getHr = vol.GetMute(out m);
                                    if (getHr == 0)
                                    {
                                        controllableCount++;
                                        if (!m) anyUnmuted = true;
                                    }
                                    else
                                    {
                                        lastHr = getHr;
                                    }
                                }
                            }
                            else
                            {
                                lastHr = actHr;
                            }
                        }
                    }
                    finally
                    {
                        if (vol != null) Marshal.ReleaseComObject(vol);
                        else if (rawObj != null) Marshal.ReleaseComObject(rawObj);
                        if (dev != null) Marshal.ReleaseComObject(dev);
                    }
                }
                if (controllableCount > 0)
                {
                    available = true;
                    allMuted = !anyUnmuted;
                }
            }
            catch (COMException cex) { lastHr = cex.ErrorCode; }
            catch { }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        public static bool? GetAllMicsMuted()
        {
            bool avail, muted;
            int ac, cc, hr;
            ProbeMicState(out avail, out muted, out ac, out cc, out hr);
            return avail ? (bool?)muted : null;
        }

        public static MicMuteOutcome SetAllMicsMutedEx(bool mute, out int lastHr)
        {
            lastHr = 0;
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection col = null;
            bool anyActivated = false;
            bool anyOk = false;
            try
            {
                enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                int hr = enumerator.EnumAudioEndpoints(1, 1, out col);
                lastHr = hr;
                if (hr != 0 || col == null) return MicMuteOutcome.NoActiveDevice;
                uint count;
                hr = col.GetCount(out count);
                lastHr = hr;
                if (hr != 0 || count == 0) return MicMuteOutcome.NoActiveDevice;

                Guid iid = typeof(IAudioEndpointVolume).GUID;
                Guid ctx = Guid.Empty;
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null;
                    object rawObj = null;
                    IAudioEndpointVolume vol = null;
                    try
                    {
                        if (col.Item(i, out dev) == 0 && dev != null)
                        {
                            int actHr = dev.Activate(ref iid, 23, IntPtr.Zero, out rawObj);
                            if (actHr != 0) actHr = dev.Activate(ref iid, 1, IntPtr.Zero, out rawObj);
                            if (actHr == 0)
                            {
                                vol = rawObj as IAudioEndpointVolume;
                                if (vol != null)
                                {
                                    anyActivated = true;
                                    int setHr = vol.SetMute(mute, ref ctx);
                                    if (setHr == 0) anyOk = true;
                                    else lastHr = setHr;
                                }
                            }
                            else
                            {
                                lastHr = actHr;
                            }
                        }
                    }
                    finally
                    {
                        if (vol != null) Marshal.ReleaseComObject(vol);
                        else if (rawObj != null) Marshal.ReleaseComObject(rawObj);
                        if (dev != null) Marshal.ReleaseComObject(dev);
                    }
                }
                if (anyOk)
                {
                    SetMicMuteLed(mute);
                    return MicMuteOutcome.Ok;
                }
                return anyActivated ? MicMuteOutcome.Failed : MicMuteOutcome.NoActiveDevice;
            }
            catch (COMException cex) { lastHr = cex.ErrorCode; return MicMuteOutcome.Failed; }
            catch { return MicMuteOutcome.Failed; }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        public static bool SetAllMicsMuted(bool mute)
        {
            int hr;
            return SetAllMicsMutedEx(mute, out hr) == MicMuteOutcome.Ok;
        }

        // ==================== 5. 演示防休眠 (Keep Awake) ====================

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);
        private const uint ES_CONTINUOUS       = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED  = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;

        public static bool SetKeepAwake(bool enable)
        {
            try
            {
                uint prev = SetThreadExecutionState(enable ? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED) : ES_CONTINUOUS);
                return prev != 0;
            }
            catch { return false; }
        }

        // ==================== 6. 超轻量实时遥测（内核 API + BIOS 2.12 EC 传感器） ====================

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        // PDH 零开销通配符查询 AMD Vega 核显 3D 占用率与显存（免管理员、零 WMI、单句柄复用）
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhOpenQuery(string szDataSource, IntPtr dwUserData, out IntPtr phQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhAddEnglishCounter(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

        [DllImport("pdh.dll")]
        private static extern int PdhCollectQueryData(IntPtr hQuery);

        [DllImport("pdh.dll")]
        private static extern int PdhCloseQuery(IntPtr hQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern int PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, out uint lpdwItemCount, IntPtr ItemBuffer);

        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const int PDH_MORE_DATA = unchecked((int)0x800007D2);
        private static readonly object _gpuLock = new object();
        private static IntPtr _pdhGpuQuery = IntPtr.Zero;
        private static IntPtr _pdhGpu3d = IntPtr.Zero;
        private static IntPtr _pdhGpuDed = IntPtr.Zero;
        private static IntPtr _pdhGpuShr = IntPtr.Zero;
        private static DateTime _pdhGpuRetryAfterUtc = DateTime.MinValue;
        private static bool _pdhGpuPrimed = false;
        private static string _primaryGpuLuidToken = null;

        private static int ReadPdhCounterItems(IntPtr counter, out string[] names, out double[] values)
        {
            names = null;
            values = null;
            if (counter == IntPtr.Zero) return 0;

            uint bufSize = 0, count = 0;
            int status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, IntPtr.Zero);
            for (int attempt = 0; attempt < 2 && bufSize > 0 && bufSize <= 4 * 1024 * 1024; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
                try
                {
                    status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, buf);
                    if (status == PDH_MORE_DATA) continue;
                    if (status != 0 || count == 0) return 0;

                    int ptrSize = IntPtr.Size;
                    int itemSize = (ptrSize == 8) ? 24 : 16;
                    int statusOff = ptrSize;
                    int valOff = (ptrSize == 8) ? 16 : 8;

                    names = new string[count];
                    values = new double[count];
                    int valid = 0;
                    for (uint i = 0; i < count; i++)
                    {
                        IntPtr p = new IntPtr(buf.ToInt64() + i * (long)itemSize);
                        uint cStatus = (uint)Marshal.ReadInt32(p, statusOff);
                        if (cStatus != 0 && cStatus != 1) continue;
                        double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p, valOff));
                        if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) continue;
                        IntPtr namePtr = Marshal.ReadIntPtr(p, 0);
                        names[valid] = (namePtr != IntPtr.Zero) ? Marshal.PtrToStringUni(namePtr) : "";
                        values[valid] = v;
                        valid++;
                    }
                    return valid;
                }
                catch { return 0; }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return 0;
        }

        private static void CloseGpuPdhLocked(bool backoff)
        {
            if (_pdhGpuQuery != IntPtr.Zero) { try { PdhCloseQuery(_pdhGpuQuery); } catch { } _pdhGpuQuery = IntPtr.Zero; }
            _pdhGpu3d = IntPtr.Zero; _pdhGpuDed = IntPtr.Zero; _pdhGpuShr = IntPtr.Zero;
            _pdhGpuPrimed = false;
            if (backoff) _pdhGpuRetryAfterUtc = DateTime.UtcNow.AddSeconds(20);
        }

        public static void ReadGpuMetricsFast(out int load3dPct, out int dedMemMb, out int sharedMemMb)
        {
            load3dPct = 0;
            dedMemMb = 0;
            sharedMemMb = 0;

            lock (_gpuLock)
            {
                if (DateTime.UtcNow < _pdhGpuRetryAfterUtc) return;
                try
                {
                    if (_pdhGpuQuery == IntPtr.Zero)
                    {
                        if (PdhOpenQuery(null, IntPtr.Zero, out _pdhGpuQuery) != 0 || _pdhGpuQuery == IntPtr.Zero)
                        {
                            CloseGpuPdhLocked(true);
                            return;
                        }
                        int s1 = PdhAddEnglishCounter(_pdhGpuQuery, @"\GPU Engine(*engtype_3D*)\Utilization Percentage", IntPtr.Zero, out _pdhGpu3d);
                        int s2 = PdhAddEnglishCounter(_pdhGpuQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _pdhGpuDed);
                        int s3 = PdhAddEnglishCounter(_pdhGpuQuery, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _pdhGpuShr);
                        if (s1 != 0 && s2 != 0 && s3 != 0) { CloseGpuPdhLocked(true); return; }
                        if (PdhCollectQueryData(_pdhGpuQuery) != 0) { CloseGpuPdhLocked(true); return; }
                        _pdhGpuPrimed = true;
                        // 显存为瞬时值，首轮即可识别主硬件 GPU LUID 并返回
                        string[] dn; double[] dv;
                        int dc = ReadPdhCounterItems(_pdhGpuDed, out dn, out dv);
                        double maxDed = -1;
                        for (int i = 0; i < dc; i++)
                        {
                            if (dv[i] > maxDed) { maxDed = dv[i]; _primaryGpuLuidToken = dn[i]; }
                        }
                        if (maxDed > 0) dedMemMb = (int)Math.Round(maxDed / 1048576.0);
                        string[] sn; double[] sv;
                        int sc = ReadPdhCounterItems(_pdhGpuShr, out sn, out sv);
                        for (int i = 0; i < sc; i++)
                        {
                            if (string.IsNullOrEmpty(_primaryGpuLuidToken) || string.Equals(sn[i], _primaryGpuLuidToken, StringComparison.OrdinalIgnoreCase))
                            { sharedMemMb = (int)Math.Round(sv[i] / 1048576.0); break; }
                        }
                        return;
                    }

                    if (PdhCollectQueryData(_pdhGpuQuery) != 0 || !_pdhGpuPrimed)
                    {
                        CloseGpuPdhLocked(true);
                        return;
                    }

                    // 1. 仅取专用显存最大的硬件 GPU LUID（过滤 Microsoft Basic Render Driver / 虚拟适配器）
                    string[] dedNames; double[] dedVals;
                    int dedCnt = ReadPdhCounterItems(_pdhGpuDed, out dedNames, out dedVals);
                    double bestDed = -1;
                    string bestLuid = _primaryGpuLuidToken;
                    for (int i = 0; i < dedCnt; i++)
                    {
                        if (dedVals[i] > bestDed) { bestDed = dedVals[i]; bestLuid = dedNames[i]; }
                    }
                    if (!string.IsNullOrEmpty(bestLuid)) _primaryGpuLuidToken = bestLuid;
                    if (bestDed >= 0) dedMemMb = (int)Math.Round(bestDed / 1048576.0);

                    // 2. 匹配同一 LUID 的共享显存
                    string[] shrNames; double[] shrVals;
                    int shrCnt = ReadPdhCounterItems(_pdhGpuShr, out shrNames, out shrVals);
                    for (int i = 0; i < shrCnt; i++)
                    {
                        if (string.IsNullOrEmpty(_primaryGpuLuidToken) || string.Equals(shrNames[i], _primaryGpuLuidToken, StringComparison.OrdinalIgnoreCase))
                        { sharedMemMb = (int)Math.Round(shrVals[i] / 1048576.0); break; }
                    }

                    // 3. 仅汇总同一 LUID 的 3D 引擎占用（上限夹紧至 100%）
                    string[] eNames; double[] eVals;
                    int eCnt = ReadPdhCounterItems(_pdhGpu3d, out eNames, out eVals);
                    double sum3d = 0;
                    for (int i = 0; i < eCnt; i++)
                    {
                        if (string.IsNullOrEmpty(_primaryGpuLuidToken) ||
                            (eNames[i] != null && eNames[i].IndexOf(_primaryGpuLuidToken, StringComparison.OrdinalIgnoreCase) >= 0))
                        {
                            sum3d += eVals[i];
                        }
                    }
                    load3dPct = Math.Max(0, Math.Min(100, (int)Math.Round(sum3d)));
                }
                catch { CloseGpuPdhLocked(true); }
            }
        }

        private static int _baseCpuMhz = 0;
        private static int _cachedDesignCap = 0;
        private static int _cachedFullCap = 0;
        private static int _cachedCycles = 0;
        private static DateTime _lastStaticFetch = DateTime.MinValue;
        private static PerformanceCounter _cpuPerfCounter;
        private static PerformanceCounter _cpuLoadCounter;
        private static PerformanceCounter _raplPkgCounter;
        private static PerformanceCounter _acpiTempCounter;
        private static PerformanceCounter _diskTimeCounter;
        private static PerformanceCounter _diskReadCounter;
        private static PerformanceCounter _diskWriteCounter;
        private static DateTime _raplRetryAfterUtc = DateTime.MinValue;
        private static DateTime _acpiTempRetryAfterUtc = DateTime.MinValue;
        private static DateTime _diskRetryAfterUtc = DateTime.MinValue;
        private static string _sysDiskInstance = null;
        private static readonly object _rateLock = new object();
        private static bool? _rateLastOnAc = null;
        private static readonly Queue<double> _rateWindow = new Queue<double>();
        private static bool? _lastTelemetryOnAc = null;
        private static bool? _lastTelemetryCharging = null;
        private static int _lastGoodAcpiTempC = -1;

        // 物理网卡流量差分状态
        private static readonly object _netLock = new object();
        private static DateTime _lastNetSampleUtc = DateTime.MinValue;
        private static DateTime _lastDriveSampleUtc = DateTime.MinValue;
        private static double _cachedDiskFreeGb = 0;
        private static double _cachedDiskTotalGb = 0;
        private static int _cachedDiskUsedPct = 0;

        private static int GetNominalCpuMhz()
        {
            if (_baseCpuMhz > 0) return _baseCpuMhz;
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("~MHz");
                        if (v is int && (int)v > 500) { _baseCpuMhz = (int)v; return _baseCpuMhz; }
                    }
                }
            }
            catch { }
            _baseCpuMhz = 3200;
            return _baseCpuMhz;
        }

        public static int ReadRemainingCapacityMwh()
        {
            SYSTEM_BATTERY_STATE sbs;
            if (CallNtPowerInformation(SystemBatteryStateLevel, IntPtr.Zero, 0, out sbs, (uint)Marshal.SizeOf(typeof(SYSTEM_BATTERY_STATE))) == 0)
            {
                return (int)sbs.RemainingCapacity;
            }
            return -1;
        }

        private static readonly object _cpuCounterLock = new object();

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out ulong lpIdleTime, out ulong lpKernelTime, out ulong lpUserTime);

        private static bool _hasSysTimesBase;
        private static ulong _prevSysIdle;
        private static ulong _prevSysKernel;
        private static ulong _prevSysUser;
        private static int _lastSysCpuLoad;

        /// <summary>
        /// 0.005ms 纯 Win32 内核 GetSystemTimes 实时 CPU 占用率（零 PDH 注册表依赖、零托管分配、参考 TrafficMonitor / System Informer）。
        /// </summary>
        public static int ReadCpuLoadFast()
        {
            lock (_cpuCounterLock)
            {
                try
                {
                    ulong idle, kernel, user;
                    if (GetSystemTimes(out idle, out kernel, out user))
                    {
                        if (_hasSysTimesBase)
                        {
                            ulong dIdle = idle - _prevSysIdle;
                            ulong dKernel = kernel - _prevSysKernel;
                            ulong dUser = user - _prevSysUser;
                            ulong dTotal = dKernel + dUser;
                            if (dTotal > 0)
                            {
                                ulong busy = (dTotal > dIdle) ? (dTotal - dIdle) : 0;
                                _lastSysCpuLoad = Math.Max(0, Math.Min(100, (int)Math.Round(busy * 100.0 / dTotal)));
                            }
                        }
                        _prevSysIdle = idle;
                        _prevSysKernel = kernel;
                        _prevSysUser = user;
                        _hasSysTimesBase = true;
                        return _lastSysCpuLoad;
                    }
                }
                catch { }

                try
                {
                    if (_cpuLoadCounter == null)
                    {
                        _cpuLoadCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                        _cpuLoadCounter.NextValue();
                        return _lastSysCpuLoad;
                    }
                    float load = _cpuLoadCounter.NextValue();
                    _lastSysCpuLoad = Math.Max(0, Math.Min(100, (int)Math.Round(load)));
                    return _lastSysCpuLoad;
                }
                catch { return _lastSysCpuLoad; }
            }
        }

        public static double ReadCpuPackageWattsFast()
        {
            lock (_cpuCounterLock)
            {
                if (DateTime.UtcNow < _raplRetryAfterUtc) return 0;
                try
                {
                    if (_raplPkgCounter == null)
                    {
                        _raplPkgCounter = new PerformanceCounter("Energy Meter", "Power", "RAPL_Package0_PKG", true);
                        _raplPkgCounter.NextValue();
                        return 0; // 首拍仅初始化，避免微秒级双采得到垃圾值
                    }
                    float mw = _raplPkgCounter.NextValue();
                    if (mw > 100f && mw < 200000f) return Math.Round(mw / 1000.0, 2);
                }
                catch
                {
                    try { if (_raplPkgCounter != null) _raplPkgCounter.Dispose(); } catch { }
                    _raplPkgCounter = null;
                    _raplRetryAfterUtc = DateTime.UtcNow.AddSeconds(20);
                }
                return 0;
            }
        }

        public static int ReadAcpiTempFast()
        {
            lock (_cpuCounterLock)
            {
                if (DateTime.UtcNow < _acpiTempRetryAfterUtc) return -1;
                try
                {
                    if (_acpiTempCounter == null)
                    {
                        try
                        {
                            _acpiTempCounter = new PerformanceCounter("Thermal Zone Information", "Temperature", @"\_TZ.TZ01", true);
                            _acpiTempCounter.NextValue();
                        }
                        catch
                        {
                            try { if (_acpiTempCounter != null) _acpiTempCounter.Dispose(); } catch { }
                            _acpiTempCounter = null;

                            PerformanceCounterCategory cat = new PerformanceCounterCategory("Thermal Zone Information");
                            string[] names = cat.GetInstanceNames();
                            if (names != null && names.Length > 0)
                            {
                                _acpiTempCounter = new PerformanceCounter("Thermal Zone Information", "Temperature", names[0], true);
                            }
                            else
                            {
                                _acpiTempRetryAfterUtc = DateTime.UtcNow.AddSeconds(20);
                                return -1;
                            }
                        }
                    }
                    float kelvin = _acpiTempCounter.NextValue();
                    int c = (int)Math.Round(kelvin - 273.15);
                    // DSDT TZ01._TMP 互斥锁超时时会返回假兜底 0x0B74 (20.2°C)
                    if (c == 20 && _lastGoodAcpiTempC >= 30) return _lastGoodAcpiTempC;
                    if (c > 10 && c < 115) { _lastGoodAcpiTempC = c; return c; }
                }
                catch
                {
                    try { if (_acpiTempCounter != null) _acpiTempCounter.Dispose(); } catch { }
                    _acpiTempCounter = null;
                    _acpiTempRetryAfterUtc = DateTime.UtcNow.AddSeconds(20);
                }
                return -1;
            }
        }

        private static int _intelTjMaxC = -1;
        private static bool _intelTjMaxTried;

        /// <summary>Intel 平台经 Ring0 读取 MSR 封装温度（0x1A2 TjMax 与 0x1B1/0x19C 差值），不可用返回 -1。</summary>
        public static int ReadIntelPackageTempC()
        {
            try
            {
                WinRing0Bus bus = WinRing0Bus.Instance;
                if (bus == null || !bus.IsAvailable) return -1;
                uint eax, edx;
                if (!_intelTjMaxTried || _intelTjMaxC <= 0)
                {
                    _intelTjMaxTried = true;
                    if (bus.Rdmsr(0x1A2, out eax, out edx))
                    {
                        int tj = (int)((eax >> 16) & 0xFF);
                        if (tj >= 50 && tj <= 130) _intelTjMaxC = tj;
                    }
                }
                int tjMax = (_intelTjMaxC > 0) ? _intelTjMaxC : 100;
                if (bus.Rdmsr(0x1B1, out eax, out edx))
                {
                    uint delta = (eax >> 16) & 0x7Fu;
                    int t = tjMax - (int)delta;
                    if (t > 0 && t <= 125) return t;
                }
                if (bus.Rdmsr(0x19C, out eax, out edx) && (eax & 0x80000000u) != 0)
                {
                    uint delta = (eax >> 16) & 0x7Fu;
                    int t = tjMax - (int)delta;
                    if (t > 0 && t <= 125) return t;
                }
            }
            catch { }
            return -1;
        }

        /// <summary>CPU 温度回退链：真实封装温度（Intel MSR）优先，否则 ACPI 热区。</summary>
        public static int ReadCpuTempFallbackC()
        {
            int msr = ReadIntelPackageTempC();
            if (msr > 0) return msr;
            return ReadAcpiTempFast();
        }

        public static double ReadBatteryRateWattsFast(out bool onAc)
        {
            onAc = true;
            SYSTEM_BATTERY_STATE sbs;
            if (CallNtPowerInformation(SystemBatteryStateLevel, IntPtr.Zero, 0, out sbs, (uint)Marshal.SizeOf(typeof(SYSTEM_BATTERY_STATE))) == 0)
            {
                onAc = sbs.AcOnLine;
                if (Math.Abs(sbs.Rate) > 150 && Math.Abs(sbs.Rate) < 200000)
                    return Math.Round(sbs.Rate / 1000.0, 2);
            }
            return 0;
        }

        private static long _lastAllNetRx = -1;
        private static long _lastAllNetTx = -1;
        private static readonly Dictionary<string, long[]> _perNicPrev = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
        private static long _pendingNetDeltaRx;
        private static long _pendingNetDeltaTx;

        public static bool GetLastPhysicalNetworkTotals(out long totalRxBytes, out long totalTxBytes)
        {
            lock (_netLock)
            {
                totalRxBytes = _lastAllNetRx;
                totalTxBytes = _lastAllNetTx;
                return _lastAllNetRx >= 0 && _lastAllNetTx >= 0;
            }
        }

        /// <summary>取出自上次消费以来按物理网卡独立累加的字节增量（彻底避免多网卡断连引起的假回绕）。</summary>
        public static bool ConsumePhysicalNetworkDeltas(out long deltaRxBytes, out long deltaTxBytes)
        {
            lock (_netLock)
            {
                deltaRxBytes = _pendingNetDeltaRx;
                deltaTxBytes = _pendingNetDeltaTx;
                _pendingNetDeltaRx = 0;
                _pendingNetDeltaTx = 0;
                return deltaRxBytes > 0 || deltaTxBytes > 0;
            }
        }

        /// <summary>
        /// 物理网卡状态与实时下行/上行速度（自动剔除虚拟隧道网卡），
        /// 按网卡 ID 独立算差值汇总，使实时网速与 1/7/30 天流量统计 100% 同源、零回绕假流量。
        /// </summary>
        public static void ReadPhysicalNetworkFast(out bool connected, out string kind, out int linkMbps, out double downKBs, out double upKBs)
        {
            connected = false;
            kind = "离线";
            linkMbps = 0;
            downKBs = 0;
            upKBs = 0;

            lock (_netLock)
            {
                try
                {
                    System.Net.NetworkInformation.NetworkInterface best = null;
                    bool bestHasGw = false;
                    long sumRx = 0;
                    long sumTx = 0;
                    long tickDeltaRx = 0;
                    long tickDeltaTx = 0;
                    bool anyPhysStats = false;
                    HashSet<string> activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    var nics = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces();
                    foreach (var nic in nics)
                    {
                        if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
                        var t = nic.NetworkInterfaceType;
                        if (t != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 &&
                            t != System.Net.NetworkInformation.NetworkInterfaceType.Ethernet &&
                            t != System.Net.NetworkInformation.NetworkInterfaceType.GigabitEthernet &&
                            t != System.Net.NetworkInformation.NetworkInterfaceType.FastEthernetT)
                            continue;

                        string name = (nic.Name ?? "") + " " + (nic.Description ?? "");
                        string lower = name.ToLowerInvariant();
                        if (lower.Contains("virtual") || lower.Contains("vethernet") || lower.Contains("wsl") ||
                            lower.Contains("hyper-v") || lower.Contains("vmware") || lower.Contains("vbox") ||
                            lower.Contains("clash") || lower.Contains("tailscale") || lower.Contains("wintun") ||
                            lower.Contains("wireguard") || lower.Contains("tap-") || lower.Contains("bluetooth") ||
                            lower.Contains("zerotier") || lower.Contains("hamachi") || lower.Contains("radmin") ||
                            lower.Contains("openvpn") || lower.Contains("loopback") || lower.Contains("npcap") ||
                            lower.Contains("rndis") || lower.Contains("xbox"))
                            continue;

                        string id = nic.Id ?? name;
                        activeIds.Add(id);

                        try
                        {
                            var st = nic.GetIPStatistics();
                            long curRx = st.BytesReceived;
                            long curTx = st.BytesSent;
                            if (curRx >= 0 && curTx >= 0)
                            {
                                sumRx += curRx;
                                sumTx += curTx;
                                anyPhysStats = true;

                                long[] prev;
                                if (_perNicPrev.TryGetValue(id, out prev))
                                {
                                    long dRx = (curRx >= prev[0]) ? (curRx - prev[0]) : 0;
                                    long dTx = (curTx >= prev[1]) ? (curTx - prev[1]) : 0;
                                    const long cap = 10L * 1024 * 1024 * 1024;
                                    if (dRx > 0 && dRx < cap) tickDeltaRx += dRx;
                                    if (dTx > 0 && dTx < cap) tickDeltaTx += dTx;
                                    prev[0] = curRx;
                                    prev[1] = curTx;
                                }
                                else
                                {
                                    _perNicPrev[id] = new long[] { curRx, curTx };
                                }
                            }
                        }
                        catch { }

                        bool hasGw = false;
                        try { hasGw = nic.GetIPProperties().GatewayAddresses.Count > 0; } catch { }

                        if (best == null || (hasGw && !bestHasGw) ||
                            (hasGw == bestHasGw && best.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 &&
                             t != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211))
                        {
                            best = nic;
                            bestHasGw = hasGw;
                        }
                    }

                    // 清理已断开网卡的旧基线，确保重连后重新建立基线、绝不产生假增量
                    if (_perNicPrev.Count > activeIds.Count)
                    {
                        List<string> stale = new List<string>();
                        foreach (string k in _perNicPrev.Keys)
                            if (!activeIds.Contains(k)) stale.Add(k);
                        for (int i = 0; i < stale.Count; i++) _perNicPrev.Remove(stale[i]);
                    }

                    if (anyPhysStats)
                    {
                        _lastAllNetRx = sumRx;
                        _lastAllNetTx = sumTx;
                        _pendingNetDeltaRx += tickDeltaRx;
                        _pendingNetDeltaTx += tickDeltaTx;
                    }

                    if (best == null)
                    {
                        _lastNetSampleUtc = DateTime.MinValue;
                        return;
                    }

                    connected = true;
                    kind = (best.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211) ? "Wi-Fi" : "以太网";
                    linkMbps = (best.Speed > 0 && best.Speed < 100000000000L) ? (int)Math.Round(best.Speed / 1000000.0) : 0;

                    DateTime now = DateTime.UtcNow;
                    if (_lastNetSampleUtc != DateTime.MinValue)
                    {
                        double sec = (now - _lastNetSampleUtc).TotalSeconds;
                        if (sec >= 0.25 && sec <= 15.0)
                        {
                            downKBs = Math.Round(tickDeltaRx / 1024.0 / sec, 1);
                            upKBs   = Math.Round(tickDeltaTx / 1024.0 / sec, 1);
                        }
                    }
                    _lastNetSampleUtc = now;
                }
                catch { }
            }
        }

        private static string ResolveSystemDiskInstance()
        {
            // 多盘机器上使用 _Total 汇总全盘实时吞吐，不再遗漏 D/E 等数据盘读写
            _sysDiskInstance = "_Total";
            return _sysDiskInstance;
        }

        private static bool EnsureDiskCountersLocked()
        {
            if (_diskTimeCounter != null) return false;
            string inst = ResolveSystemDiskInstance();
            _diskTimeCounter  = new PerformanceCounter("PhysicalDisk", "% Disk Time", inst, true);
            _diskReadCounter  = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", inst, true);
            _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", inst, true);
            _diskTimeCounter.NextValue();
            _diskReadCounter.NextValue();
            _diskWriteCounter.NextValue();
            return true; // 首拍仅 priming
        }

        private static void DisposeDiskCountersLocked()
        {
            try { if (_diskTimeCounter != null) _diskTimeCounter.Dispose(); } catch { }
            try { if (_diskReadCounter != null) _diskReadCounter.Dispose(); } catch { }
            try { if (_diskWriteCounter != null) _diskWriteCounter.Dispose(); } catch { }
            _diskTimeCounter = null; _diskReadCounter = null; _diskWriteCounter = null;
            _diskRetryAfterUtc = DateTime.UtcNow.AddSeconds(20);
        }

        private static void ReadDiskStats(ref HardwareTelemetry t)
        {
            double ioR, ioW;
            bool gotIoctl = TrySampleDiskRatesViaIoctl(out ioR, out ioW);
            if (gotIoctl)
            {
                t.DiskReadMBs  = ioR;
                t.DiskWriteMBs = ioW;
            }

            lock (_cpuCounterLock)
            {
                if (DateTime.UtcNow >= _diskRetryAfterUtc)
                {
                    try
                    {
                        if (!EnsureDiskCountersLocked())
                        {
                            t.DiskActivePct = Math.Max(0, Math.Min(100, (int)Math.Round(_diskTimeCounter.NextValue())));
                            if (!gotIoctl)
                            {
                                t.DiskReadMBs   = Math.Round(Math.Max(0, _diskReadCounter.NextValue()) / (1024.0 * 1024.0), 1);
                                t.DiskWriteMBs  = Math.Round(Math.Max(0, _diskWriteCounter.NextValue()) / (1024.0 * 1024.0), 1);
                            }
                        }
                    }
                    catch { DisposeDiskCountersLocked(); }
                }
            }

            if ((DateTime.UtcNow - _lastDriveSampleUtc).TotalSeconds >= 30 || _cachedDiskTotalGb <= 0)
            {
                _lastDriveSampleUtc = DateTime.UtcNow;
                try
                {
                    System.IO.DriveInfo di = new System.IO.DriveInfo("C");
                    if (di.IsReady && di.TotalSize > 0)
                    {
                        _cachedDiskTotalGb = Math.Round(di.TotalSize / (1024.0 * 1024.0 * 1024.0), 0);
                        _cachedDiskFreeGb  = Math.Round(di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 0);
                        _cachedDiskUsedPct = Math.Max(0, Math.Min(100, (int)Math.Round((di.TotalSize - di.AvailableFreeSpace) * 100.0 / di.TotalSize)));
                    }
                }
                catch { }
            }
            t.DiskCTotalGb = _cachedDiskTotalGb;
            t.DiskCFreeGb  = _cachedDiskFreeGb;
            t.DiskCUsedPct = _cachedDiskUsedPct;
        }

        private static readonly object _diskIoctlLock = new object();
        private static readonly Dictionary<int, DiskByteTotals> _perDiskPrev = new Dictionary<int, DiskByteTotals>();
        private static DateTime _lastDiskIoctlUtc = DateTime.MinValue;
        private static long _pendingDiskDeltaR;
        private static long _pendingDiskDeltaW;

        /// <summary>取出自上次消费以来按物理盘编号独立累加的读写字节增量（防热插拔回绕）。</summary>
        public static bool ConsumePhysicalDiskDeltas(out long deltaReadBytes, out long deltaWriteBytes)
        {
            lock (_diskIoctlLock)
            {
                deltaReadBytes = _pendingDiskDeltaR;
                deltaWriteBytes = _pendingDiskDeltaW;
                _pendingDiskDeltaR = 0;
                _pendingDiskDeltaW = 0;
                return deltaReadBytes > 0 || deltaWriteBytes > 0;
            }
        }

        private static bool TrySampleDiskRatesViaIoctl(out double readMBs, out double writeMBs)
        {
            readMBs = 0;
            writeMBs = 0;
            Dictionary<int, DiskByteTotals> cur = DiskSmartProvider.ReadPhysicalDiskPerDriveBytes();
            if (cur == null || cur.Count == 0) return false;

            lock (_diskIoctlLock)
            {
                DateTime now = DateTime.UtcNow;
                long tickR = 0, tickW = 0;
                foreach (KeyValuePair<int, DiskByteTotals> kv in cur)
                {
                    DiskByteTotals prev;
                    if (_perDiskPrev.TryGetValue(kv.Key, out prev))
                    {
                        long dR = (kv.Value.ReadBytes >= prev.ReadBytes) ? (kv.Value.ReadBytes - prev.ReadBytes) : 0;
                        long dW = (kv.Value.WriteBytes >= prev.WriteBytes) ? (kv.Value.WriteBytes - prev.WriteBytes) : 0;
                        const long cap = 20L * 1024 * 1024 * 1024;
                        if (dR > 0 && dR < cap) tickR += dR;
                        if (dW > 0 && dW < cap) tickW += dW;
                    }
                    _perDiskPrev[kv.Key] = kv.Value;
                }
                // 清理已拔出盘的旧基线
                if (_perDiskPrev.Count > cur.Count)
                {
                    List<int> stale = new List<int>();
                    foreach (int k in _perDiskPrev.Keys)
                        if (!cur.ContainsKey(k)) stale.Add(k);
                    for (int i = 0; i < stale.Count; i++) _perDiskPrev.Remove(stale[i]);
                }

                _pendingDiskDeltaR += tickR;
                _pendingDiskDeltaW += tickW;

                if (_lastDiskIoctlUtc != DateTime.MinValue)
                {
                    double sec = (now - _lastDiskIoctlUtc).TotalSeconds;
                    if (sec >= 0.25 && sec <= 15.0)
                    {
                        readMBs = Math.Round(tickR / (1024.0 * 1024.0) / sec, 1);
                        writeMBs = Math.Round(tickW / (1024.0 * 1024.0) / sec, 1);
                    }
                }
                _lastDiskIoctlUtc = now;
                return true;
            }
        }

        public static void ReadDiskRatesFast(out double readMBs, out double writeMBs)
        {
            if (TrySampleDiskRatesViaIoctl(out readMBs, out writeMBs)) return;

            readMBs = 0;
            writeMBs = 0;
            lock (_cpuCounterLock)
            {
                if (DateTime.UtcNow < _diskRetryAfterUtc) return;
                try
                {
                    if (EnsureDiskCountersLocked()) return;
                    _diskTimeCounter.NextValue(); // 同步采样避免首拍多小时均值污染
                    readMBs  = Math.Round(Math.Max(0, _diskReadCounter.NextValue()) / (1024.0 * 1024.0), 1);
                    writeMBs = Math.Round(Math.Max(0, _diskWriteCounter.NextValue()) / (1024.0 * 1024.0), 1);
                }
                catch { DisposeDiskCountersLocked(); }
            }
        }

        public static double ReadDiskThroughputFast()
        {
            double r, w;
            ReadDiskRatesFast(out r, out w);
            return Math.Round(r + w, 1);
        }

        public static HardwareTelemetry ReadTelemetry(int currentEcUpper, bool? cachedTurbo = null)
        {
            HardwareTelemetry t = new HardwareTelemetry();
            t.CpuTempC = -1; t.GpuTempC = -1; t.SocTempC = -1;
            t.ChargerTempC = -1; t.MemTempC = -1; t.BatteryTempC = -1;
            t.PalmTempC = -1; t.ChassisTempC = -1;
            t.Fan0Rpm = -1; t.Fan1Rpm = -1;

            // 1. 0.05ms 内核直读电池功率/容量
            SYSTEM_BATTERY_STATE sbs = new SYSTEM_BATTERY_STATE();
            bool sbsValid = (CallNtPowerInformation(SystemBatteryStateLevel, IntPtr.Zero, 0, out sbs, (uint)Marshal.SizeOf(typeof(SYSTEM_BATTERY_STATE))) == 0);
            if (sbsValid)
            {
                t.OnAc           = sbs.AcOnLine;
                t.IsCharging     = sbs.Charging;
                t.RemainingMwh   = (int)sbs.RemainingCapacity;
                t.FullCapMwh     = (int)sbs.MaxCapacity;
                if (sbs.MaxCapacity > 0)
                    t.BatteryPercent = Math.Max(0, Math.Min(100, (int)Math.Round(sbs.RemainingCapacity * 100.0 / sbs.MaxCapacity)));

                double w = (Math.Abs(sbs.Rate) > 150 && Math.Abs(sbs.Rate) < 200000) ? (sbs.Rate / 1000.0) : 0.0;
                t.PowerWatts = w;

                double avgW = 0;
                lock (_rateLock)
                {
                    if (_rateLastOnAc.HasValue && _rateLastOnAc.Value != t.OnAc)
                    {
                        _rateWindow.Clear();
                    }
                    _rateLastOnAc = t.OnAc;

                    if (Math.Abs(w) >= 0.8)
                    {
                        if (_rateWindow.Count > 0)
                        {
                            double first = _rateWindow.Peek();
                            if ((first > 0 && w < 0) || (first < 0 && w > 0)) _rateWindow.Clear();
                        }
                        _rateWindow.Enqueue(w);
                        while (_rateWindow.Count > 4) _rateWindow.Dequeue();
                    }
                    else
                    {
                        _rateWindow.Clear();
                    }

                    if (_rateWindow.Count > 0)
                    {
                        foreach (double v in _rateWindow) avgW += v;
                        avgW /= _rateWindow.Count;
                    }
                }

                if (!t.OnAc && avgW < -1.0 && t.RemainingMwh > 0)
                {
                    double hrs = (t.RemainingMwh / 1000.0) / Math.Abs(avgW);
                    if (hrs > 0.05 && hrs < 30)
                    {
                        int h = (int)hrs;
                        int m = (int)Math.Round((hrs - h) * 60);
                        if (m == 60) { h++; m = 0; }
                        t.EtaText = (h > 0) ? string.Format("{0} 小时 {1:D2} 分", h, m) : string.Format("{0} 分钟", Math.Max(1, m));
                    }
                }
                else if (t.OnAc && avgW > 1.0 && t.FullCapMwh > 0 && currentEcUpper > 0)
                {
                    double targetMwh = t.FullCapMwh * (currentEcUpper / 100.0);
                    double needWh = (targetMwh - t.RemainingMwh) / 1000.0;
                    if (needWh > 0.3)
                    {
                        double hrs = needWh / avgW;
                        if (hrs < 12)
                        {
                            int totalMins = Math.Max(1, (int)Math.Round(hrs * 60));
                            t.EtaText = totalMins >= 60
                                ? string.Format("{0} 小时 {1:D2} 分", totalMins / 60, totalMins % 60)
                                : string.Format("{0} 分钟", totalMins);
                        }
                    }
                }
            }

            // 拔插电或充停状态变化时立即作废旧的 6s EC 电气缓存，杜绝跨状态误覆写
            if ((_lastTelemetryOnAc.HasValue && _lastTelemetryOnAc.Value != t.OnAc) ||
                (_lastTelemetryCharging.HasValue && _lastTelemetryCharging.Value != t.IsCharging))
            {
                _auxBatVolts = 0;
                _auxBatMa = 0;
                _auxBatVoltsOk = false;
                _auxBatCurrentOk = false;
                _lastAuxEcUtc = DateTime.MinValue;
            }
            _lastTelemetryOnAc = t.OnAc;
            _lastTelemetryCharging = t.IsCharging;

            // 2. 实时 RAPL CPU 封装功耗 + ACPI 热区 + BIOS 2.12 EC 全传感器（次级温区与电气每 2s 刷新，避免与电池速率脱节）
            t.CpuPackageWatts = ReadCpuPackageWattsFast();
            int ecCpuT = GetEcTempC(0x00);
            t.CpuTempC     = (ecCpuT > 0) ? ecCpuT : ReadCpuTempFallbackC();
            t.BatteryTempC = GetEcTempC(0x0E);
            t.Fan0Rpm      = GetFanRpm(0x00);
            t.Fan1Rpm      = GetFanRpm(0x01);

            if ((DateTime.UtcNow - _lastAuxEcUtc).TotalSeconds >= 2)
            {
                _lastAuxEcUtc = DateTime.UtcNow;
                _auxGpuT   = GetEcTempC(0x01);
                _auxSocT   = GetEcTempC(0x05);
                _auxBoardT = GetEcTempC(0x06);
                _auxChgT   = GetEcTempC(0x08);
                _auxMemT   = GetEcTempC(0x0B);
                _auxPalmT  = GetEcTempC(0x0F);
                ReadBatteryElectricalEc(out _auxBatVolts, out _auxBatMa, out _auxBatVoltsOk, out _auxBatCurrentOk);
            }
            t.GpuTempC         = _auxGpuT;
            t.SocTempC         = _auxSocT;
            t.BoardTempC       = _auxBoardT;
            t.ChargerTempC     = _auxChgT;
            t.MemTempC         = _auxMemT;
            t.PalmTempC        = _auxPalmT;
            t.ChassisTempC     = (_auxPalmT > 0) ? _auxPalmT : _auxSocT;
            t.BatteryVolts     = _auxBatVolts;
            t.BatteryCurrentMa = _auxBatMa;
            t.BatteryVoltsOk   = _auxBatVoltsOk;
            t.BatteryCurrentOk = _auxBatCurrentOk;

            // 内核确认已停充直供 (!Charging && !Discharging) 时，禁止用 EC 缓存反写电池功率或误显充电电流
            bool kernelIdleBypass = sbsValid && !sbs.Charging && !sbs.Discharging;
            if (kernelIdleBypass && Math.Abs(t.PowerWatts) < 0.2)
            {
                t.BatteryCurrentMa = 0;
            }
            else if (!kernelIdleBypass && Math.Abs(t.PowerWatts) < 0.2 && t.BatteryVoltsOk && t.BatteryCurrentOk && Math.Abs(t.BatteryCurrentMa) > 40)
            {
                t.PowerWatts = Math.Round(t.BatteryVolts * t.BatteryCurrentMa / 1000.0, 2);
            }

            if (t.OnAc)
            {
                double v, a, acW;
                int port;
                ReadAcAdapterPower(out v, out a, out port, out acW);
                t.PdVolts         = v;
                t.PdCurrentAmps   = a;
                t.PdPort          = port;
                t.PdContractWatts = (v > 1.0 && a > 0.1) ? (int)Math.Round(v * a) : 0;
                t.AcInputWatts    = acW;
                t.SystemWatts     = 0;

                // 杜绝“插电直供 0 W”与“+2.0 A”电流矛盾，同时严格尊重内核空闲直供标志
                bool ecCurrentCharging = !kernelIdleBypass && t.BatteryCurrentOk && t.BatteryCurrentMa >= 150;
                if (t.IsCharging || t.PowerWatts > 0.4 || ecCurrentCharging)
                {
                    t.FlowKind = PowerFlowKind.AcCharging;
                    if (t.PowerWatts <= 0.2 && t.BatteryVoltsOk && ecCurrentCharging)
                        t.PowerWatts = Math.Round(t.BatteryVolts * t.BatteryCurrentMa / 1000.0, 2);
                }
                else if (t.PowerWatts < -0.4)
                {
                    // 插电高负载时若触发电池辅助放电，诚实标为电池输出
                    t.FlowKind = PowerFlowKind.DcDischarging;
                }
                else
                {
                    t.FlowKind = PowerFlowKind.AcBypass;
                }
            }
            else
            {
                t.SystemWatts = Math.Round(Math.Abs(t.PowerWatts), 1);
                t.FlowKind    = PowerFlowKind.DcDischarging;
            }

            // 3. BIOS STAPM 功率墙估算（严格对照官方 DSDT 2.12 _Q64 UMAF==1 功耗表）
            t.BiosTurboActive = cachedTurbo;
            if (t.OnAc)
            {
                t.StapmLimitW = (cachedTurbo.HasValue && cachedTurbo.Value) ? 50 : 35;
            }
            else
            {
                bool isCold = (t.BatteryTempC > -40 && t.BatteryTempC < 10);
                if (isCold)
                    t.StapmLimitW = (t.BatteryPercent <= 60) ? 15 : 25;
                else if (t.BatteryPercent <= 20)
                    t.StapmLimitW = 25;
                else if (t.BatteryPercent <= 60)
                    t.StapmLimitW = 30;
                else
                    t.StapmLimitW = 35;
            }

            // 4. 内存实时占用 (GlobalMemoryStatusEx)
            try
            {
                MEMORYSTATUSEX ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
                {
                    double totalGb = ms.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                    double usedGb  = (ms.ullTotalPhys - ms.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
                    t.RamTotalGb = Math.Round(totalGb, 1);
                    t.RamUsedGb  = Math.Round(usedGb, 1);
                    t.RamLoadPct = (int)ms.dwMemoryLoad;
                }
            }
            catch { }

            // 5. 低频刷新电池设计容量与循环次数（仅物理电池存在时，每 30 分钟一次）
            if (sbsValid && sbs.BatteryPresent && (!_staticFetchedOnce || (DateTime.UtcNow - _lastStaticFetch).TotalMinutes >= 30))
            {
                _staticFetchedOnce = true;
                _lastStaticFetch = DateTime.UtcNow;
                if (t.FullCapMwh > 0) _cachedFullCap = t.FullCapMwh;
                QueryBatteryStaticOnce();
            }
            if (t.FullCapMwh <= 0) t.FullCapMwh = _cachedFullCap;
            t.DesignCapMwh = _cachedDesignCap;
            t.CycleCount = _cachedCycles;
            t.HealthPercent = (t.DesignCapMwh > 0 && t.FullCapMwh > 0)
                ? Math.Round(t.FullCapMwh * 100.0 / t.DesignCapMwh, 1)
                : 0;

            // 6. 标称基频 * 单例 PerformanceCounter 真实主频 + 实时 CPU 占用率
            lock (_cpuCounterLock)
            {
                try
                {
                    if (_cpuPerfCounter == null)
                    {
                        _cpuPerfCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                        _cpuPerfCounter.NextValue();
                    }
                    float pct = _cpuPerfCounter.NextValue();
                    if (pct > 5f && pct < 300f)
                    {
                        t.CpuPerfPct = (int)Math.Round(pct);
                        t.CpuFreqGhz = Math.Round((GetNominalCpuMhz() * pct / 100.0) / 1000.0, 2);
                    }
                }
                catch { }
            }

            t.CpuLoadPct = ReadCpuLoadFast();
            if (!SkipGpuPdh)
                ReadGpuMetricsFast(out t.GpuLoadPct, out t.GpuDedMemMb, out t.GpuSharedMemMb);

            // 7. 磁盘实时读写 & C 盘空间 + 物理网络速率
            ReadDiskStats(ref t);
            ReadPhysicalNetworkFast(out t.NetConnected, out t.NetKind, out t.NetLinkMbps, out t.NetDownKBs, out t.NetUpKBs);

            return t;
        }

        public static volatile bool SkipGpuPdh;
        public static volatile bool HasHonorWmi = true;

        private static bool _staticFetchedOnce;

        public static int ReadRamLoadPctFast()
        {
            try
            {
                MEMORYSTATUSEX ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
                    return (int)ms.dwMemoryLoad;
            }
            catch { }
            return -1;
        }

        private static void QueryBatteryStaticOnce()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"\\.\root\wmi", "SELECT DesignedCapacity FROM BatteryStaticData"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            int dc = Convert.ToInt32(mo["DesignedCapacity"]);
                            if (dc > 10000) _cachedDesignCap = dc;
                            break;
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher(@"\\.\root\wmi", "SELECT CycleCount FROM BatteryCycleCount"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo) { _cachedCycles = Convert.ToInt32(mo["CycleCount"]); break; }
                    }
                }
            }
            catch { }
        }

        public static void DisposeResources()
        {
            lock (_cpuCounterLock)
            {
                try { if (_cpuPerfCounter != null) { _cpuPerfCounter.Dispose(); _cpuPerfCounter = null; } } catch { }
                try { if (_cpuLoadCounter != null) { _cpuLoadCounter.Dispose(); _cpuLoadCounter = null; } } catch { }
                try { if (_raplPkgCounter != null) { _raplPkgCounter.Dispose(); _raplPkgCounter = null; } } catch { }
                try { if (_acpiTempCounter != null) { _acpiTempCounter.Dispose(); _acpiTempCounter = null; } } catch { }
                try { if (_diskTimeCounter != null) { _diskTimeCounter.Dispose(); _diskTimeCounter = null; } } catch { }
                try { if (_diskReadCounter != null) { _diskReadCounter.Dispose(); _diskReadCounter = null; } } catch { }
                try { if (_diskWriteCounter != null) { _diskWriteCounter.Dispose(); _diskWriteCounter = null; } } catch { }
            }
            lock (_gpuLock)
            {
                try { CloseGpuPdhLocked(false); } catch { }
            }
        }
    }
}
