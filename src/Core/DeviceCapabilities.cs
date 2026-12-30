using System;
using System.Collections.Generic;
using System.Management;

namespace HwCharge
{
    [Flags]
    internal enum DeviceCapabilities
    {
        None = 0,
        HasBattery = 1 << 0,
        HasChargeLimit = 1 << 1,
        HasCpuPowerLimit = 1 << 2,
        HasWindowsPerfTiers = 1 << 3,
        HasFanRead = 1 << 4,
        HasFanControl = 1 << 5,
        HasDiscreteGpu = 1 << 6,
        HasGpuFanControl = 1 << 7,
        HasInternalPanel = 1 << 8,
        HasDdcBrightness = 1 << 9,
        HasSwitchableRefreshRate = 1 << 10,
        HasAudioProfiles = 1 << 11,
        HasOemKeyboardExtras = 1 << 12,
        HasAfterburner = 1 << 13
    }

    internal enum CpuVendorKind
    {
        Unknown = 0,
        Amd = 1,
        Intel = 2
    }

    internal enum PowerBackendKind
    {
        WindowsPowerPlan = 0,
        AmdSmu = 1,
        IntelRapl = 2
    }

    internal sealed class HardwareFingerprint
    {
        public string SystemVendor = "";
        public string SystemModel = "";
        public string BoardVendor = "";
        public string BoardProduct = "";
        public string BiosVersion = "";
        public string CpuName = "";
        public CpuVendorKind CpuVendor = CpuVendorKind.Unknown;
        public List<string> GpuNames = new List<string>();
        public bool HasDiscreteGpu;
        public bool HasBattery;
        public bool HasHonorWmi;
    }

    internal static class HardwareFingerprinter
    {
        public static HardwareFingerprint Detect()
        {
            HardwareFingerprint fp = new HardwareFingerprint();

            // Win32_ComputerSystem
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            fp.SystemVendor = SafeStr(mo["Manufacturer"]);
                            fp.SystemModel = SafeStr(mo["Model"]);
                            break;
                        }
                    }
                }
            }
            catch { }

            // Win32_BaseBoard
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            fp.BoardVendor = SafeStr(mo["Manufacturer"]);
                            fp.BoardProduct = SafeStr(mo["Product"]);
                            break;
                        }
                    }
                }
            }
            catch { }

            // Win32_BIOS
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            fp.BiosVersion = SafeStr(mo["SMBIOSBIOSVersion"]);
                            break;
                        }
                    }
                }
            }
            catch { }

            // Win32_Processor
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name, Manufacturer FROM Win32_Processor"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            fp.CpuName = SafeStr(mo["Name"]);
                            string cpuMfg = SafeStr(mo["Manufacturer"]);
                            fp.CpuVendor = ParseCpuVendor(cpuMfg, fp.CpuName);
                            break;
                        }
                    }
                }
            }
            catch { }

            // Win32_VideoController
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo)
                        {
                            string gpuName = SafeStr(mo["Name"]);
                            if (gpuName.Length == 0) continue;
                            fp.GpuNames.Add(gpuName);
                            if (IsDiscreteGpuName(gpuName))
                            {
                                fp.HasDiscreteGpu = true;
                            }
                        }
                    }
                }
            }
            catch { }

            // Battery presence
            try
            {
                BatteryPowerStatus bps = WmiBatteryClient.GetBatteryPowerStatus();
                fp.HasBattery = bps.Available;
            }
            catch { fp.HasBattery = false; }

            // HONOR / HUAWEI WMI probe (only when SMBIOS hints at HONOR/HUAWEI/HYM-)
            if (LooksLikeHonorPlatform(fp))
            {
                fp.HasHonorWmi = CheckHonorWmiPresent();
            }

            return fp;
        }

        private static string SafeStr(object value)
        {
            if (value == null) return "";
            string s = Convert.ToString(value);
            return s == null ? "" : s.Trim();
        }

        private static CpuVendorKind ParseCpuVendor(string mfg, string cpuName)
        {
            string combined = ((mfg ?? "") + " " + (cpuName ?? "")).ToUpperInvariant();
            if (combined.Contains("AUTHENTICAMD") || combined.Contains("AMD") || combined.Contains("RYZEN"))
                return CpuVendorKind.Amd;
            if (combined.Contains("GENUINEINTEL") || combined.Contains("INTEL") || combined.Contains("CORE(") || combined.Contains("CORE "))
                return CpuVendorKind.Intel;
            return CpuVendorKind.Unknown;
        }

        private static bool IsDiscreteGpuName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string u = name.ToUpperInvariant();
            if (u.Contains("NVIDIA") || u.Contains("GEFORCE") || u.Contains("RTX") ||
                u.Contains("GTX") || u.Contains("QUADRO") || u.Contains("RADEON RX") ||
                u.Contains("INTEL ARC"))
            {
                return true;
            }
            return false;
        }

        private static bool LooksLikeHonorPlatform(HardwareFingerprint fp)
        {
            return ContainsIgnoreCase(fp.SystemVendor, "HONOR") ||
                   ContainsIgnoreCase(fp.SystemVendor, "HUAWEI") ||
                   ContainsIgnoreCase(fp.BoardVendor, "HONOR") ||
                   ContainsIgnoreCase(fp.BoardVendor, "HUAWEI") ||
                   ContainsIgnoreCase(fp.SystemModel, "HYM-");
        }

        private static bool CheckHonorWmiPresent()
        {
            try
            {
                ManagementScope scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using (ManagementObject mo = new ManagementObject(scope, new ManagementPath(@"OemWMIMethod.InstanceName='ACPI\PNP0C14\HWMI_0'"), null))
                {
                    mo.Get();
                    return true;
                }
            }
            catch (ManagementException mex)
            {
                if (mex.ErrorCode == ManagementStatus.AccessDenied)
                {
                    return HasAcpiHwmiDevice();
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private static bool HasAcpiHwmiDevice()
        {
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_PnPEntity WHERE DeviceID LIKE 'ACPI\\\\PNP0C14\\\\HWMI%'"))
                using (ManagementObjectCollection col = s.Get())
                {
                    foreach (ManagementObject mo in col)
                    {
                        using (mo) { return true; }
                    }
                }
            }
            catch { }
            return false;
        }

        internal static bool ContainsIgnoreCase(string haystack, string needle)
        {
            if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle)) return false;
            return haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    internal sealed class PowerPresetSpec
    {
        public int SustainedW;
        public int FastW;
        public int SlowW;
        public int TctlC;
        public int MaxFreqMhz;

        public PowerPresetSpec() { }

        public PowerPresetSpec(int sustainedW, int fastW, int slowW, int tctlC, int maxFreqMhz)
        {
            SustainedW = sustainedW;
            FastW = fastW;
            SlowW = slowW;
            TctlC = tctlC;
            MaxFreqMhz = maxFreqMhz;
        }
    }

    internal sealed class FanCurvePoint
    {
        public int TempC;
        public int DutyPct;

        public FanCurvePoint() { }

        public FanCurvePoint(int tempC, int dutyPct)
        {
            TempC = tempC;
            DutyPct = dutyPct;
        }
    }

    internal sealed class FanChannelSpec
    {
        public string HwId = "";
        public string Label = "";
        public string Group = "";
        public string TempSource = "";
        public int MinDutyPct = 20;
        public bool CanControl;

        public FanChannelSpec() { }

        public FanChannelSpec(string hwId, string label, string group, string tempSource, int minDutyPct, bool canControl)
        {
            HwId = hwId ?? "";
            Label = label ?? "";
            Group = group ?? "";
            TempSource = tempSource ?? "";
            MinDutyPct = minDutyPct;
            CanControl = canControl;
        }
    }

    internal sealed class DeviceProfile
    {
        public string Id = "";
        public string DisplayName = "";
        public PowerBackendKind PowerBackend = PowerBackendKind.WindowsPowerPlan;
        public int MinPowerW = 10;
        public int MaxPowerW = 65;
        public int MinTempC = 60;
        public int MaxTempC = 100;
        public PowerPresetSpec Quiet = new PowerPresetSpec();
        public PowerPresetSpec Balanced = new PowerPresetSpec();
        public PowerPresetSpec Performance = new PowerPresetSpec();
        public List<FanChannelSpec> FanChannels = new List<FanChannelSpec>();
        public string Notes = "";
    }

    internal static class DeviceProfileRegistry
    {
        public static DeviceProfile Match(HardwareFingerprint fp)
        {
            if (fp == null) return BuildGenericWindows();

            bool isHonorOrHuawei =
                HardwareFingerprinter.ContainsIgnoreCase(fp.SystemVendor, "HONOR") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.SystemVendor, "HUAWEI") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.BoardVendor, "HONOR") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.BoardVendor, "HUAWEI");

            // 1. Honor MagicBook 16 5800H
            if (HardwareFingerprinter.ContainsIgnoreCase(fp.SystemModel, "HYM-WXX") ||
                (isHonorOrHuawei && HardwareFingerprinter.ContainsIgnoreCase(fp.CpuName, "5800H")))
            {
                return BuildHonorMagicBook16();
            }

            // 2. Morefine M600 Rembrandt（必须同时满足无电池 AMD 平台 + 机型/BIOS 特征，避免误伤其他 Morefine 机型或其他 7735HS 主机）
            bool isMorefineVendor =
                HardwareFingerprinter.ContainsIgnoreCase(fp.SystemVendor, "Morefine") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.BoardVendor, "Morefine");
            bool isRembrandtCpu =
                HardwareFingerprinter.ContainsIgnoreCase(fp.CpuName, "7735HS") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.CpuName, "6900HX") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.CpuName, "6800H") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.CpuName, "7840HS") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.CpuName, "Rembrandt");
            if (!fp.HasBattery && fp.CpuVendor == CpuVendorKind.Amd && (
                HardwareFingerprinter.ContainsIgnoreCase(fp.SystemModel, "M600") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.BoardProduct, "M600") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.BiosVersion, "SR500P03") ||
                HardwareFingerprinter.ContainsIgnoreCase(fp.BiosVersion, "RMB18HDF") ||
                (isMorefineVendor && isRembrandtCpu)))
            {
                return BuildMorefineM600();
            }

            // 3. Colorful B760M 超级黑刃 V20 + i5-14600KF + RTX 3080
            if (HardwareFingerprinter.ContainsIgnoreCase(fp.BoardVendor, "Colorful") &&
                HardwareFingerprinter.ContainsIgnoreCase(fp.BoardProduct, "B760M") &&
                fp.CpuVendor == CpuVendorKind.Intel &&
                HardwareFingerprinter.ContainsIgnoreCase(fp.CpuName, "14600KF") &&
                fp.HasDiscreteGpu && !fp.HasBattery)
            {
                return BuildColorfulB760M14600KfRtx3080();
            }

            // 3b. Colorful B760M V20 (generic fallback for other B760M boards)
            if (HardwareFingerprinter.ContainsIgnoreCase(fp.BoardVendor, "Colorful") &&
                HardwareFingerprinter.ContainsIgnoreCase(fp.BoardProduct, "B760M"))
            {
                return BuildColorfulB760M();
            }

            // 4. Generic fallbacks
            if (fp.CpuVendor == CpuVendorKind.Amd)
            {
                return BuildGenericAmdApu();
            }

            if (fp.CpuVendor == CpuVendorKind.Intel && !fp.HasBattery)
            {
                return BuildGenericIntelDesktop();
            }

            return BuildGenericWindows();
        }

        private static DeviceProfile BuildHonorMagicBook16()
        {
            DeviceProfile p = new DeviceProfile();
            p.Id = "honor-magicbook16-5800h";
            p.DisplayName = "HONOR MagicBook 16 R7-5800H";
            p.PowerBackend = PowerBackendKind.AmdSmu;
            p.MinPowerW = 10;
            p.MaxPowerW = 65;
            p.MinTempC = 60;
            p.MaxTempC = 100;
            p.Quiet = new PowerPresetSpec(25, 30, 25, 85, 3800);
            p.Balanced = new PowerPresetSpec(35, 54, 45, 92, 0);
            p.Performance = new PowerPresetSpec(50, 65, 54, 100, 0);
            p.FanChannels.Add(new FanChannelSpec("ec/0x0208/0", "CPU 左风扇", "Cpu", "EC TP00", 20, false));
            p.FanChannels.Add(new FanChannelSpec("ec/0x0208/1", "CPU 右风扇", "Cpu", "EC TP00", 20, false));
            p.Notes = "HONOR ACPI-WMI + AMD SMU";
            return p;
        }

        private static DeviceProfile BuildMorefineM600()
        {
            DeviceProfile p = new DeviceProfile();
            p.Id = "morefine-m600-rembrandt";
            p.DisplayName = "Morefine M600 Rembrandt";
            p.PowerBackend = PowerBackendKind.AmdSmu;
            p.MinPowerW = 15;
            p.MaxPowerW = 65;
            p.MinTempC = 60;
            p.MaxTempC = 98;
            p.Quiet = new PowerPresetSpec(20, 25, 20, 75, 3600);
            p.Balanced = new PowerPresetSpec(35, 45, 38, 85, 0);
            p.Performance = new PowerPresetSpec(54, 65, 54, 95, 0);
            p.FanChannels.Add(new FanChannelSpec("ec/0x4a-0x4b", "ITE EC-V14.6 风扇", "Cpu", "EC 0x62", 25, true));
            p.Notes = "ITE EC-V14.6: 0x4A manual switch, 0x4B duty, 0x62 APU temp, 0x72 secondary, 0x76/0x77 tach; control gated by read-only fingerprint";
            return p;
        }

        private static DeviceProfile BuildColorfulB760M14600KfRtx3080()
        {
            DeviceProfile p = new DeviceProfile();
            p.Id = "colorful-b760m-14600kf-rtx3080";
            p.DisplayName = "Colorful BATTLE-AX B760M-PLUS S WIFI7";
            p.PowerBackend = PowerBackendKind.IntelRapl;
            p.MinPowerW = 35;
            p.MaxPowerW = 400;
            p.MinTempC = 70;
            p.MaxTempC = 100;
            p.Quiet = new PowerPresetSpec(65, 115, 65, 85, 0);
            p.Balanced = new PowerPresetSpec(125, 181, 125, 92, 0);
            p.Performance = new PowerPresetSpec(253, 253, 253, 100, 0);
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/aio_pump", "AIO_PUMP", "Chassis", "CPU", 40, false));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/cha_fan1", "CHA_FAN1", "Chassis", "CPU", 25, true));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/cpu_fan", "CPU_FAN", "Cpu", "CPU", 25, true));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/cha_fan2_3", "CHA_FAN2/3", "Chassis", "CPU", 25, true));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/sysfan1", "SYSFAN1", "Chassis", "System", 25, true));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/sysfan3", "SYSFAN3", "Chassis", "System", 25, true));
            p.FanChannels.Add(new FanChannelSpec("nvapi/0/fan/all", "NVAPI GPU 风扇", "Gpu", "GPU", 30, false));
            p.Notes = "Nuvoton NCT5585D/NCT6796D HWM 0x0A20; Intel RAPL MSR PL1/PL2 + MSR package temp; MSI AB read-only";
            return p;
        }

        private static DeviceProfile BuildColorfulB760M()
        {
            DeviceProfile p = new DeviceProfile();
            p.Id = "colorful-b760m-v20";
            p.DisplayName = "Colorful B760M V20";
            p.PowerBackend = PowerBackendKind.IntelRapl;
            p.MinPowerW = 35;
            p.MaxPowerW = 253;
            p.MinTempC = 70;
            p.MaxTempC = 100;
            p.Quiet = new PowerPresetSpec(65, 115, 65, 85, 0);
            p.Balanced = new PowerPresetSpec(125, 181, 125, 92, 0);
            p.Performance = new PowerPresetSpec(253, 253, 253, 100, 0);
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/aio_pump", "AIO_PUMP", "Chassis", "CPU", 40, false));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/cha_fan1", "CHA_FAN1", "Chassis", "CPU", 25, false));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/cpu_fan", "CPU_FAN", "Cpu", "CPU", 25, false));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/cha_fan2_3", "CHA_FAN2/3", "Chassis", "CPU", 25, false));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/sysfan1", "SYSFAN1", "Chassis", "System", 25, false));
            p.FanChannels.Add(new FanChannelSpec("nct/0x0a20/sysfan3", "SYSFAN3", "Chassis", "System", 25, false));
            p.FanChannels.Add(new FanChannelSpec("nvapi/0/fan/all", "NVAPI GPU 风扇", "Gpu", "GPU", 30, false));
            p.Notes = "Nuvoton NCT5567D/NCT5585D HWM 0x0A20 + NVAPI GPU; Phase 1 read-only metadata";
            return p;
        }

        private static DeviceProfile BuildGenericAmdApu()
        {
            DeviceProfile p = new DeviceProfile();
            p.Id = "generic-amd-apu";
            p.DisplayName = "Generic AMD APU";
            p.PowerBackend = PowerBackendKind.AmdSmu;
            p.MinPowerW = 15;
            p.MaxPowerW = 65;
            p.MinTempC = 60;
            p.MaxTempC = 95;
            p.Quiet = new PowerPresetSpec(20, 25, 20, 80, 3600);
            p.Balanced = new PowerPresetSpec(35, 45, 38, 88, 0);
            p.Performance = new PowerPresetSpec(50, 65, 54, 95, 0);
            p.Notes = "Generic AMD SMU profile";
            return p;
        }

        private static DeviceProfile BuildGenericIntelDesktop()
        {
            DeviceProfile p = new DeviceProfile();
            p.Id = "generic-intel-desktop";
            p.DisplayName = "Generic Intel Desktop";
            p.PowerBackend = PowerBackendKind.IntelRapl;
            p.MinPowerW = 35;
            p.MaxPowerW = 181;
            p.MinTempC = 70;
            p.MaxTempC = 100;
            p.Quiet = new PowerPresetSpec(65, 95, 65, 85, 0);
            p.Balanced = new PowerPresetSpec(105, 145, 105, 92, 0);
            p.Performance = new PowerPresetSpec(145, 181, 145, 100, 0);
            p.Notes = "Generic Intel desktop profile";
            return p;
        }

        private static DeviceProfile BuildGenericWindows()
        {
            DeviceProfile p = new DeviceProfile();
            p.Id = "generic-windows";
            p.DisplayName = "Generic Windows Device";
            p.PowerBackend = PowerBackendKind.WindowsPowerPlan;
            p.MinPowerW = 10;
            p.MaxPowerW = 65;
            p.MinTempC = 60;
            p.MaxTempC = 100;
            p.Quiet = new PowerPresetSpec(20, 25, 20, 80, 3600);
            p.Balanced = new PowerPresetSpec(35, 45, 35, 90, 0);
            p.Performance = new PowerPresetSpec(45, 55, 45, 95, 0);
            p.Notes = "Windows power plan fallback";
            return p;
        }
    }
}
