using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace HwCharge
{
    internal enum PerfTier
    {
        QuietMeeting = 0,   // 省电静音：2.4GHz 封顶 + 关睿频 + 被动散热
        BalancedOffice = 1, // 平衡智能：BIOS 35W STAPM (离电 3.5G 均衡)
        FullBoost = 2       // 高能释放：BIOS 50W STAPM (离电全速)
    }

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
        public string InternalDeviceName;
        public string ActiveTargetDevice;
        public int CurrentHz;
        public int MinHz;
        public int MaxHz;
        public HashSet<int> SupportedRates;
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

        [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
        private static extern uint PowerSetActiveOverlayScheme(ref Guid OverlaySchemeGuid);

        [DllImport("powrprof.dll", EntryPoint = "PowerGetEffectiveOverlayScheme")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid EffectiveOverlayGuid);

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

        private static Guid OverlayBetterBattery  = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        private static Guid OverlayBalanced       = Guid.Empty;
        private static Guid OverlayMaxPerformance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");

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
        /// 从 BIOS (GTUB 04 0E) + 内核电源策略真实回读当前性能档位。
        /// </summary>
        public static PerfTier ReadCurrentPerfTier(bool onAc)
        {
            if (onAc)
            {
                bool? turbo = GetBiosTurboMode();
                if (turbo.HasValue && turbo.Value)
                    return PerfTier.FullBoost;
            }

            uint boost = ReadPowerValue(onAc, ref SubProcessor, ref GuidBoostMode, 2u);
            uint fmax  = ReadPowerValue(onAc, ref SubProcessor, ref GuidProcFreqMax, 0u);
            if (boost == 0 || (fmax > 0 && fmax <= 2600))
                return PerfTier.QuietMeeting;
            if (!onAc && ((boost == 3 || boost == 4) || (fmax > 0 && fmax <= 3700)))
                return PerfTier.BalancedOffice;
            if (onAc)
            {
                // 若无管理员权限读不到 GTUB，则以 Windows Boost 策略回退判断
                if (boost == 3 || boost == 4) return PerfTier.BalancedOffice;
                bool? turbo = GetBiosTurboMode();
                if (turbo.HasValue && !turbo.Value) return PerfTier.BalancedOffice;
            }
            return PerfTier.FullBoost;
        }

        /// <summary>
        /// 应用 BIOS 原生功耗墙 (STUB 04 0F: 35W ↔ 50W STAPM) + 内核睿频策略（零 Overlay 冲突）。
        /// </summary>
        public static void ApplyPerfTier(PerfTier tier, bool onAc)
        {
            if (onAc)
            {
                SetBiosTurboMode(tier == PerfTier.FullBoost);
            }

            Guid scheme;
            if (!TryGetActiveScheme(out scheme)) return;

            uint boost, fmax, cool;
            switch (tier)
            {
                case PerfTier.QuietMeeting:
                    boost = 0; fmax = 2400; cool = 0;
                    break;
                case PerfTier.BalancedOffice:
                    boost = 4; fmax = onAc ? 0u : 3500u; cool = 1;
                    break;
                default:
                    boost = 2; fmax = 0; cool = 1;
                    break;
            }

            if (onAc)
            {
                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidBoostMode, boost);
                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidProcFreqMax, fmax);
                PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidSysCoolPol, cool);
            }
            else
            {
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidBoostMode, boost);
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidProcFreqMax, fmax);
                PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref SubProcessor, ref GuidSysCoolPol, cool);
            }
            PowerSetActiveScheme(IntPtr.Zero, ref scheme);
        }

        // ==================== 2. 荣耀 BIOS 2.12 ACPI-WMI 原生硬件接口 ====================

        private static int _cachedPdPort = -1; // 0=Port1, 1=Port2
        private static DateTime _lastAuxEcUtc = DateTime.MinValue;
        private static int _auxGpuT = -1, _auxSocT = -1, _auxBoardT = -1, _auxChgT = -1, _auxMemT = -1, _auxPalmT = -1;
        private static double _auxBatVolts = 0;
        private static int _auxBatMa = 0;

        /// <summary>
        /// 读取 DSDT GCVA (02 09 20 / 30) 电芯实时电压 (V) 与有符号电流 (mA)。
        /// </summary>
        public static void ReadBatteryElectricalEc(out double volts, out int signedMa)
        {
            volts = 0;
            signedMa = 0;
            try
            {
                int mv = ReadGcvaWord(0x20);
                if (mv > 5000 && mv < 25000) volts = Math.Round(mv / 1000.0, 2);

                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x09, 0x30);
                if (r != null && r.Length >= 4 && r[0] == 0)
                {
                    int mag = r[2] | (r[3] << 8);
                    if (mag >= 0 && mag < 20000)
                        signedMa = (r[1] != 0) ? -mag : mag;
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
            try
            {
                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x02, sensorId);
                if (r != null && r.Length >= 3 && r[0] == 0)
                {
                    int val = (r[1] == 1) ? -r[2] : r[2];
                    if (val > 0 && val < 120) return val;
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
                // 1. 读 GPCI(02 05 00)：DSDT 定义为 (ACCH:ACCL) × PD_mV / 1e6
                byte[] r = WmiBatteryClient.InvokeRaw(0x02, 0x05, 0x00);
                if (r != null && r.Length >= 2 && r[0] == 0 && r[1] > 0 && r[1] < 240)
                {
                    acInputWatts = r[1];
                }

                // 2. 读 USB-C PD 协商电压 (GCVA 0x00/01, 50mV 步进) 与最大电流 (GCVA 0x10/11, 10mA 步进)
                int port = _cachedPdPort;
                int mv = 0;
                if (port == 0 || port == 1)
                {
                    mv = ReadGcvaWord((byte)port);
                    if (mv < 3000) port = -1;
                }
                if (port < 0)
                {
                    int mv0 = ReadGcvaWord(0x00);
                    if (mv0 >= 3000) { port = 0; mv = mv0; }
                    else
                    {
                        int mv1 = ReadGcvaWord(0x01);
                        if (mv1 >= 3000) { port = 1; mv = mv1; }
                    }
                    _cachedPdPort = port;
                }
                if (mv >= 3000 && port >= 0)
                {
                    pdPort = port + 1;
                    pdVolts = Math.Round(mv / 1000.0, 1);
                    int ma = ReadGcvaWord((byte)(0x10 + port));
                    if (ma >= 500 && ma <= 10000)
                        pdAmps = Math.Round(ma / 1000.0, 2);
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

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplaySettingsEx(string deviceName, int modeNum, ref DEVMODE devMode, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern int ChangeDisplaySettingsEx(string lpszDeviceName, ref DEVMODE lpDevMode, IntPtr hwnd, int dwflags, IntPtr lParam);

        public static DisplayTopologyInfo QueryDisplayTopology()
        {
            DisplayTopologyInfo info = new DisplayTopologyInfo
            {
                SupportedRates = new HashSet<int>(),
                CurrentHz = 60, MinHz = 60, MaxHz = 60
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
                            }
                        }
                    }
                }
            }
            catch { }

            // 优先操作内屏；若合盖仅外接屏则展示当前主屏刷新率（自动拔电联动仅允许操作内屏）
            info.ActiveTargetDevice = info.HasInternalPanel ? info.InternalDeviceName : null;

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
                            dm.dmDisplayFrequency >= 48)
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
                cur.dmFields = DM_DISPLAYFREQUENCY;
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

        public static bool? GetAllMicsMuted()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection col = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                // eCapture=1, DEVICE_STATE_ACTIVE=1
                if (enumerator.EnumAudioEndpoints(1, 1, out col) != 0 || col == null) return null;
                uint count;
                if (col.GetCount(out count) != 0 || count == 0) return null;

                bool allMuted = true;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null;
                    IAudioEndpointVolume vol = null;
                    try
                    {
                        if (col.Item(i, out dev) == 0 && dev != null)
                        {
                            object o;
                            if (dev.Activate(ref iid, 23, IntPtr.Zero, out o) == 0)
                            {
                                vol = o as IAudioEndpointVolume;
                                bool m;
                                if (vol != null && vol.GetMute(out m) == 0 && !m)
                                {
                                    allMuted = false;
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (vol != null) Marshal.ReleaseComObject(vol);
                        if (dev != null) Marshal.ReleaseComObject(dev);
                    }
                }
                return allMuted;
            }
            catch { return null; }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        public static bool SetAllMicsMuted(bool mute)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection col = null;
            bool anyOk = false;
            try
            {
                enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                if (enumerator.EnumAudioEndpoints(1, 1, out col) != 0 || col == null) return false;
                uint count;
                if (col.GetCount(out count) != 0 || count == 0) return false;

                Guid iid = typeof(IAudioEndpointVolume).GUID;
                Guid ctx = Guid.Empty;
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice dev = null;
                    IAudioEndpointVolume vol = null;
                    try
                    {
                        if (col.Item(i, out dev) == 0 && dev != null)
                        {
                            object o;
                            if (dev.Activate(ref iid, 23, IntPtr.Zero, out o) == 0)
                            {
                                vol = o as IAudioEndpointVolume;
                                if (vol != null && vol.SetMute(mute, ref ctx) == 0) anyOk = true;
                            }
                        }
                    }
                    finally
                    {
                        if (vol != null) Marshal.ReleaseComObject(vol);
                        if (dev != null) Marshal.ReleaseComObject(dev);
                    }
                }
                if (anyOk) SetMicMuteLed(mute);
                return anyOk;
            }
            catch { return false; }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        // ==================== 5. 演示防休眠 (Keep Awake) ====================

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint esFlags);
        private const uint ES_CONTINUOUS       = 0x80000000;
        private const uint ES_SYSTEM_REQUIRED  = 0x00000001;
        private const uint ES_DISPLAY_REQUIRED = 0x00000002;

        public static void SetKeepAwake(bool enable)
        {
            try
            {
                SetThreadExecutionState(enable ? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED) : ES_CONTINUOUS);
            }
            catch { }
        }

        public static void LaunchNahimic()
        {
            try { Process.Start("explorer.exe", @"shell:AppsFolder\A-Volute.Nahimic_w2gh52qy24etm!App"); }
            catch { }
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
        private static readonly object _gpuLock = new object();
        private static IntPtr _pdhGpuQuery = IntPtr.Zero;
        private static IntPtr _pdhGpu3d = IntPtr.Zero;
        private static IntPtr _pdhGpuDed = IntPtr.Zero;
        private static IntPtr _pdhGpuShr = IntPtr.Zero;
        private static bool _pdhGpuFailed = false;
        private static bool _pdhGpuPrimed = false;

        private static double SumPdhCounterArray(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return 0;
            uint bufSize = 0, count = 0;
            PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, IntPtr.Zero);
            if (bufSize == 0 || bufSize > 4 * 1024 * 1024) return 0;
            IntPtr buf = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, buf) != 0) return 0;
                int ptrSize = IntPtr.Size;
                int itemSize = (ptrSize == 8) ? 24 : 16; // szName + CStatus(4) + [pad(4)] + double(8)
                int statusOff = ptrSize;
                int valOff = (ptrSize == 8) ? 16 : 8;
                double sum = 0;
                for (uint i = 0; i < count; i++)
                {
                    IntPtr p = new IntPtr(buf.ToInt64() + i * (long)itemSize);
                    uint status = (uint)Marshal.ReadInt32(p, statusOff);
                    if (status == 0 || status == 1)
                    {
                        double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p, valOff));
                        if (!double.IsNaN(v) && !double.IsInfinity(v) && v > 0) sum += v;
                    }
                }
                return sum;
            }
            catch { return 0; }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public static void ReadGpuMetricsFast(out int load3dPct, out int dedMemMb, out int sharedMemMb)
        {
            load3dPct = 0;
            dedMemMb = 0;
            sharedMemMb = 0;
            if (_pdhGpuFailed) return;

            lock (_gpuLock)
            {
                try
                {
                    if (_pdhGpuQuery == IntPtr.Zero)
                    {
                        if (PdhOpenQuery(null, IntPtr.Zero, out _pdhGpuQuery) != 0 || _pdhGpuQuery == IntPtr.Zero)
                        {
                            _pdhGpuFailed = true;
                            return;
                        }
                        PdhAddEnglishCounter(_pdhGpuQuery, @"\GPU Engine(*engtype_3D*)\Utilization Percentage", IntPtr.Zero, out _pdhGpu3d);
                        PdhAddEnglishCounter(_pdhGpuQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _pdhGpuDed);
                        PdhAddEnglishCounter(_pdhGpuQuery, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _pdhGpuShr);
                        PdhCollectQueryData(_pdhGpuQuery);
                        _pdhGpuPrimed = true;
                        // 显存为瞬时值，首轮即可返回
                        dedMemMb = (int)Math.Round(SumPdhCounterArray(_pdhGpuDed) / 1048576.0);
                        sharedMemMb = (int)Math.Round(SumPdhCounterArray(_pdhGpuShr) / 1048576.0);
                        return;
                    }

                    if (PdhCollectQueryData(_pdhGpuQuery) == 0 && _pdhGpuPrimed)
                    {
                        double pct = SumPdhCounterArray(_pdhGpu3d);
                        load3dPct = Math.Max(0, Math.Min(100, (int)Math.Round(pct)));
                        dedMemMb = (int)Math.Round(SumPdhCounterArray(_pdhGpuDed) / 1048576.0);
                        sharedMemMb = (int)Math.Round(SumPdhCounterArray(_pdhGpuShr) / 1048576.0);
                    }
                }
                catch { _pdhGpuFailed = true; }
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
        private static bool _raplUnavailable = false;
        private static bool _acpiTempUnavailable = false;
        private static bool _diskUnavailable = false;
        private static readonly Queue<double> _rateWindow = new Queue<double>();

        // 物理网卡流量差分状态
        private static readonly object _netLock = new object();
        private static string _lastNetId = null;
        private static long _lastNetRx = 0;
        private static long _lastNetTx = 0;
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

        /// <summary>
        /// 0.02ms 纯内核快读实时 CPU 占用率（零 WMI / 零分配，供托盘图标实时驱动）。
        /// </summary>
        public static int ReadCpuLoadFast()
        {
            lock (_cpuCounterLock)
            {
                try
                {
                    if (_cpuLoadCounter == null)
                    {
                        _cpuLoadCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                        _cpuLoadCounter.NextValue();
                        return 0;
                    }
                    float load = _cpuLoadCounter.NextValue();
                    return Math.Max(0, Math.Min(100, (int)Math.Round(load)));
                }
                catch
                {
                    try
                    {
                        if (_cpuLoadCounter == null)
                        {
                            _cpuLoadCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", true);
                            _cpuLoadCounter.NextValue();
                            return 0;
                        }
                        float load = _cpuLoadCounter.NextValue();
                        return Math.Max(0, Math.Min(100, (int)Math.Round(load)));
                    }
                    catch { return 0; }
                }
            }
        }

        /// <summary>
        /// 0.03ms 纯内核快读 AMD 5800H RAPL 实时 CPU 封装功耗（W，免管理员、零 WMI、毫瓦精度）。
        /// </summary>
        public static double ReadCpuPackageWattsFast()
        {
            if (_raplUnavailable) return 0;
            lock (_cpuCounterLock)
            {
                try
                {
                    if (_raplPkgCounter == null)
                    {
                        _raplPkgCounter = new PerformanceCounter("Energy Meter", "Power", "RAPL_Package0_PKG", true);
                        _raplPkgCounter.NextValue();
                    }
                    float mw = _raplPkgCounter.NextValue();
                    if (mw > 100f && mw < 150000f) return Math.Round(mw / 1000.0, 2);
                }
                catch { _raplUnavailable = true; }
                return 0;
            }
        }

        /// <summary>
        /// 0.03ms 纯内核快读 ACPI 热区温度（°C，免管理员、零 WMI，作 EC 温感无权回退及后台采样源）。
        /// </summary>
        public static int ReadAcpiTempFast()
        {
            if (_acpiTempUnavailable) return -1;
            lock (_cpuCounterLock)
            {
                try
                {
                    if (_acpiTempCounter == null)
                    {
                        _acpiTempCounter = new PerformanceCounter("Thermal Zone Information", "Temperature", @"\_TZ.TZ01", true);
                    }
                    float kelvin = _acpiTempCounter.NextValue();
                    int c = (int)Math.Round(kelvin - 273.15);
                    if (c > 15 && c < 115) return c;
                }
                catch { _acpiTempUnavailable = true; }
                return -1;
            }
        }

        /// <summary>
        /// 0.03ms 快读当前离电整机放电功率或充电功率（带符号 W：>0 充电，<0 放电，0 直供）。
        /// </summary>
        public static double ReadBatteryRateWattsFast(out bool onAc)
        {
            onAc = true;
            SYSTEM_BATTERY_STATE sbs;
            if (CallNtPowerInformation(SystemBatteryStateLevel, IntPtr.Zero, 0, out sbs, (uint)Marshal.SizeOf(typeof(SYSTEM_BATTERY_STATE))) == 0)
            {
                onAc = sbs.AcOnLine;
                if (Math.Abs(sbs.Rate) > 150 && Math.Abs(sbs.Rate) < 150000)
                    return Math.Round(sbs.Rate / 1000.0, 2);
            }
            return 0;
        }

        /// <summary>
        /// 0.05ms 纯内核快读物理网卡状态与实时下行/上行速度（自动剔除 FlClash/Tailscale/Wintun/vEthernet 等虚拟隧道网卡）。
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
                            lower.Contains("wireguard") || lower.Contains("tap-") || lower.Contains("bluetooth"))
                            continue;

                        // 优先有线，其次无线
                        if (best == null ||
                            (best.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211 &&
                             t != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211))
                        {
                            best = nic;
                        }
                    }

                    if (best == null)
                    {
                        _lastNetId = null;
                        return;
                    }

                    connected = true;
                    kind = (best.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211) ? "Wi-Fi" : "以太网";
                    linkMbps = (best.Speed > 0 && best.Speed < 100000000000L) ? (int)Math.Round(best.Speed / 1000000.0) : 0;

                    var stats = best.GetIPv4Statistics();
                    long rx = stats.BytesReceived;
                    long tx = stats.BytesSent;
                    DateTime now = DateTime.UtcNow;

                    if (_lastNetId == best.Id && _lastNetSampleUtc != DateTime.MinValue)
                    {
                        double sec = (now - _lastNetSampleUtc).TotalSeconds;
                        if (sec >= 0.25 && sec <= 15.0)
                        {
                            if (rx >= _lastNetRx) downKBs = Math.Round((rx - _lastNetRx) / 1024.0 / sec, 1);
                            if (tx >= _lastNetTx) upKBs   = Math.Round((tx - _lastNetTx) / 1024.0 / sec, 1);
                        }
                    }

                    _lastNetId = best.Id;
                    _lastNetRx = rx;
                    _lastNetTx = tx;
                    _lastNetSampleUtc = now;
                }
                catch { }
            }
        }

        private static void ReadDiskStats(ref HardwareTelemetry t)
        {
            if (!_diskUnavailable)
            {
                lock (_cpuCounterLock)
                {
                    try
                    {
                        if (_diskTimeCounter == null)
                        {
                            _diskTimeCounter  = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", true);
                            _diskReadCounter  = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
                            _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
                            _diskTimeCounter.NextValue();
                            _diskReadCounter.NextValue();
                            _diskWriteCounter.NextValue();
                        }
                        t.DiskActivePct = Math.Max(0, Math.Min(100, (int)Math.Round(_diskTimeCounter.NextValue())));
                        t.DiskReadMBs   = Math.Round(_diskReadCounter.NextValue() / (1024.0 * 1024.0), 1);
                        t.DiskWriteMBs  = Math.Round(_diskWriteCounter.NextValue() / (1024.0 * 1024.0), 1);
                    }
                    catch { _diskUnavailable = true; }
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

        /// <summary>
        /// 0.03ms 快读磁盘总读写吞吐 (MB/s)，供后台波形环缓冲同步记录。
        /// </summary>
        public static double ReadDiskThroughputFast()
        {
            if (_diskUnavailable) return 0;
            lock (_cpuCounterLock)
            {
                try
                {
                    if (_diskTimeCounter == null)
                    {
                        _diskTimeCounter  = new PerformanceCounter("PhysicalDisk", "% Disk Time", "_Total", true);
                        _diskReadCounter  = new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total", true);
                        _diskWriteCounter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total", true);
                        _diskTimeCounter.NextValue();
                        _diskReadCounter.NextValue();
                        _diskWriteCounter.NextValue();
                        return 0;
                    }
                    double r = _diskReadCounter.NextValue() / (1024.0 * 1024.0);
                    double w = _diskWriteCounter.NextValue() / (1024.0 * 1024.0);
                    return Math.Round(Math.Max(0, r + w), 1);
                }
                catch { _diskUnavailable = true; return 0; }
            }
        }

        public static HardwareTelemetry ReadTelemetry(int currentEcUpper, bool? cachedTurbo = null)
        {
            HardwareTelemetry t = new HardwareTelemetry();
            t.CpuTempC = -1; t.GpuTempC = -1; t.SocTempC = -1;
            t.ChargerTempC = -1; t.MemTempC = -1; t.BatteryTempC = -1;
            t.PalmTempC = -1; t.ChassisTempC = -1;
            t.Fan0Rpm = -1; t.Fan1Rpm = -1;

            // 1. 0.05ms 内核直读电池功率/容量
            SYSTEM_BATTERY_STATE sbs;
            if (CallNtPowerInformation(SystemBatteryStateLevel, IntPtr.Zero, 0, out sbs, (uint)Marshal.SizeOf(typeof(SYSTEM_BATTERY_STATE))) == 0)
            {
                t.OnAc           = sbs.AcOnLine;
                t.IsCharging     = sbs.Charging;
                t.RemainingMwh   = (int)sbs.RemainingCapacity;
                t.FullCapMwh     = (int)sbs.MaxCapacity;
                if (sbs.MaxCapacity > 0)
                    t.BatteryPercent = Math.Max(0, Math.Min(100, (int)Math.Round(sbs.RemainingCapacity * 100.0 / sbs.MaxCapacity)));

                double w = (Math.Abs(sbs.Rate) < 200000) ? (sbs.Rate / 1000.0) : 0.0;
                t.PowerWatts = w;

                if (Math.Abs(w) >= 0.8)
                {
                    _rateWindow.Enqueue(w);
                    while (_rateWindow.Count > 4) _rateWindow.Dequeue();
                }
                else
                {
                    _rateWindow.Clear();
                }

                if (_rateWindow.Count > 0)
                {
                    double avgW = 0;
                    foreach (double v in _rateWindow) avgW += v;
                    avgW /= _rateWindow.Count;

                    if (avgW < -1.0 && t.RemainingMwh > 0)
                    {
                        double hrs = (t.RemainingMwh / 1000.0) / Math.Abs(avgW);
                        if (hrs > 0.05 && hrs < 30)
                        {
                            int h = (int)hrs;
                            int m = (int)Math.Round((hrs - h) * 60);
                            if (m == 60) { h++; m = 0; }
                            t.EtaText = (h > 0) ? string.Format("{0}h{1:D2}m", h, m) : string.Format("{0}m", Math.Max(1, m));
                        }
                    }
                    else if (avgW > 1.0 && t.FullCapMwh > 0 && currentEcUpper > 0)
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
                                    ? string.Format("→{0}% {1}h{2:D2}m", currentEcUpper, totalMins / 60, totalMins % 60)
                                    : string.Format("→{0}% {1}m", currentEcUpper, totalMins);
                            }
                        }
                    }
                }
            }

            // 2. 实时 RAPL CPU 封装功耗 + ACPI 热区 + BIOS 2.12 EC 全传感器（次级温区每 6s 低频刷新，兼顾全接口与极低开销）
            t.CpuPackageWatts = ReadCpuPackageWattsFast();
            int ecCpuT = GetEcTempC(0x00);
            t.CpuTempC     = (ecCpuT > 0) ? ecCpuT : ReadAcpiTempFast();
            t.BatteryTempC = GetEcTempC(0x0E);
            t.Fan0Rpm      = GetFanRpm(0x00);
            t.Fan1Rpm      = GetFanRpm(0x01);

            if ((DateTime.UtcNow - _lastAuxEcUtc).TotalSeconds >= 6)
            {
                _lastAuxEcUtc = DateTime.UtcNow;
                _auxGpuT   = GetEcTempC(0x01);
                _auxSocT   = GetEcTempC(0x05);
                _auxBoardT = GetEcTempC(0x06);
                _auxChgT   = GetEcTempC(0x08);
                _auxMemT   = GetEcTempC(0x0B);
                _auxPalmT  = GetEcTempC(0x0F);
                ReadBatteryElectricalEc(out _auxBatVolts, out _auxBatMa);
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

            // 若内核 Rate 为 0 但 EC 电流显著 (>40mA)，用 EC V*I 修正电池净功率
            if (Math.Abs(t.PowerWatts) < 0.2 && t.BatteryVolts > 5.0 && Math.Abs(t.BatteryCurrentMa) > 40)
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
                // 注意：GPCI(02 05 00) 为 ACCH:ACCL×PD电压，高功率 PD 适配器下常表现为协议上限（如 95W）。
                // AC 下 SystemWatts 保持 0，不误报为整机待机功耗；PD 协议上限单独在协议字段清晰标注。
                t.SystemWatts = 0;
                t.FlowKind = (t.IsCharging || t.PowerWatts > 0.35) ? PowerFlowKind.AcCharging : PowerFlowKind.AcBypass;
            }
            else
            {
                t.SystemWatts = Math.Round(Math.Abs(t.PowerWatts), 1);
                t.FlowKind    = PowerFlowKind.DcDischarging;
            }

            // 3. BIOS STAPM 功率墙估算（对照 DSDT 2.12 官方 UMAF==1 功耗表）
            t.BiosTurboActive = cachedTurbo;
            if (t.OnAc)
            {
                t.StapmLimitW = (cachedTurbo.HasValue && cachedTurbo.Value) ? 50 : 35;
            }
            else
            {
                if (t.BatteryPercent <= 20 || (t.BatteryTempC > 0 && t.BatteryTempC < 10)) t.StapmLimitW = 15;
                else if (t.BatteryPercent <= 60) t.StapmLimitW = 30;
                else t.StapmLimitW = 35;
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

            // 5. 低频刷新电池设计容量与循环次数（每 30 分钟一次）
            if ((DateTime.UtcNow - _lastStaticFetch).TotalMinutes >= 30 || _cachedCycles <= 0)
            {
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
            ReadGpuMetricsFast(out t.GpuLoadPct, out t.GpuDedMemMb, out t.GpuSharedMemMb);

            // 7. 磁盘实时读写 & C 盘空间 + 物理网络速率
            ReadDiskStats(ref t);
            ReadPhysicalNetworkFast(out t.NetConnected, out t.NetKind, out t.NetLinkMbps, out t.NetDownKBs, out t.NetUpKBs);

            return t;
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
            try
            {
                if (_cpuPerfCounter != null) { _cpuPerfCounter.Dispose(); _cpuPerfCounter = null; }
                if (_cpuLoadCounter != null) { _cpuLoadCounter.Dispose(); _cpuLoadCounter = null; }
                if (_raplPkgCounter != null) { _raplPkgCounter.Dispose(); _raplPkgCounter = null; }
                if (_acpiTempCounter != null) { _acpiTempCounter.Dispose(); _acpiTempCounter = null; }
                if (_diskTimeCounter != null) { _diskTimeCounter.Dispose(); _diskTimeCounter = null; }
                if (_diskReadCounter != null) { _diskReadCounter.Dispose(); _diskReadCounter = null; }
                if (_diskWriteCounter != null) { _diskWriteCounter.Dispose(); _diskWriteCounter = null; }
                lock (_gpuLock)
                {
                    if (_pdhGpuQuery != IntPtr.Zero) { PdhCloseQuery(_pdhGpuQuery); _pdhGpuQuery = IntPtr.Zero; }
                    _pdhGpu3d = IntPtr.Zero; _pdhGpuDed = IntPtr.Zero; _pdhGpuShr = IntPtr.Zero;
                    _pdhGpuPrimed = false;
                }
            }
            catch { }
        }
    }
}
