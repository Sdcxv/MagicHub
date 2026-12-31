using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace HwCharge
{
    internal static class SystemProbe
    {
        // ==================== Display enumeration ====================

        private const int DISPLAY_DEVICE_ACTIVE = 0x00000001;
        private const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public int StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }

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

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplayDevices(string lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Ansi)]
        private static extern bool EnumDisplaySettingsEx(string deviceName, int modeNum, ref DEVMODE devMode, uint dwFlags);

        // ==================== Dynamic NVML loader ====================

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
        private delegate int NvmlGetMemFn(IntPtr device, out NvmlMemory mem);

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

        // ==================== Public entry point ====================

        public static string RunReadOnlyReport()
        {
            StringBuilder sb = new StringBuilder();
            HardwareFingerprint fp = HardwareFingerprinter.Detect();
            DeviceProfile profile = DeviceProfileRegistry.Match(fp);
            bool elevated = false;
            try { elevated = WmiBatteryClient.IsElevated(); } catch { }

            // 1. SMBIOS
            sb.AppendLine("=== 1. SMBIOS & Hardware Fingerprint ===");
            sb.AppendLine(string.Format("System:   {0} | {1}", fp.SystemVendor, fp.SystemModel));
            sb.AppendLine(string.Format("Board:    {0} | {1}", fp.BoardVendor, fp.BoardProduct));
            sb.AppendLine(string.Format("BIOS:     {0}", fp.BiosVersion));
            sb.AppendLine(string.Format("CPU:      {0} (Vendor={1})", fp.CpuName, fp.CpuVendor));
            sb.AppendLine(string.Format("GPUs:     {0}", fp.GpuNames.Count > 0 ? string.Join("; ", fp.GpuNames.ToArray()) : "<none>"));
            sb.AppendLine(string.Format("Discrete: {0}", fp.HasDiscreteGpu));
            sb.AppendLine(string.Format("Battery:  {0}", fp.HasBattery));
            sb.AppendLine(string.Format("HonorWMI: {0}", fp.HasHonorWmi));
            sb.AppendLine(string.Format("Elevated: {0}", elevated));
            sb.AppendLine();

            // 2. DeviceProfile
            sb.AppendLine("=== 2. Matched DeviceProfile ===");
            sb.AppendLine(string.Format("Id:           {0}", profile.Id));
            sb.AppendLine(string.Format("DisplayName:  {0}", profile.DisplayName));
            sb.AppendLine(string.Format("PowerBackend: {0}", profile.PowerBackend));
            sb.AppendLine(string.Format("PowerBounds:  {0}..{1} W", profile.MinPowerW, profile.MaxPowerW));
            sb.AppendLine(string.Format("TempBounds:   {0}..{1} C", profile.MinTempC, profile.MaxTempC));
            sb.AppendLine(string.Format("FanChannels:  {0}", profile.FanChannels.Count));
            if (!string.IsNullOrEmpty(profile.Notes))
            {
                sb.AppendLine(string.Format("Notes:        {0}", profile.Notes));
            }
            sb.AppendLine();

            // 3. Displays & DDC/CI
            sb.AppendLine("=== 3. Displays & DDC/CI ===");
            AppendDisplaysReport(sb);
            sb.AppendLine();

            // 4. NVIDIA NVML
            sb.AppendLine("=== 4. NVIDIA NVML ===");
            AppendNvmlReport(sb);
            sb.AppendLine();

            // 5. AMD SMU
            sb.AppendLine("=== 5. AMD SMU ===");
            if (fp.CpuVendor == CpuVendorKind.Amd)
            {
                try
                {
                    SmuLimits r = SmuTuner.Read();
                    if (r.Ok)
                    {
                        sb.AppendLine(string.Format("STAPM: {0:F1} W (actual {1:F1} W)", r.StapmLimit, r.StapmValue));
                        sb.AppendLine(string.Format("Fast:  {0:F1} W (actual {1:F1} W)", r.FastLimit, r.FastValue));
                        sb.AppendLine(string.Format("Slow:  {0:F1} W (actual {1:F1} W)", r.SlowLimit, r.SlowValue));
                        sb.AppendLine(string.Format("Tctl:  {0:F1} C (actual {1:F1} C)", r.TctlTemp, r.TctlValue));
                    }
                    else
                    {
                        sb.AppendLine("SMU unavailable: " + (r.Error ?? "unknown"));
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine("SMU error: " + ex.Message);
                }
            }
            else
            {
                sb.AppendLine("Skipped (non-AMD CPU)");
            }
            sb.AppendLine();

            // 6. ACPI Thermal Zones
            sb.AppendLine("=== 6. ACPI Thermal Zones ===");
            AppendThermalZonesReport(sb);
            sb.AppendLine();

            // 7. HONOR WMI
            sb.AppendLine("=== 7. HONOR WMI ===");
            if (fp.HasHonorWmi)
            {
                if (!elevated)
                {
                    sb.AppendLine("Detected (ACPI\\PNP0C14\\HWMI), skipped raw queries (requires Administrator)");
                }
                else
                {
                    try
                    {
                        sb.Append(WmiBatteryClient.ProbeAllReadOnly());
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("HONOR WMI probe error: " + ex.Message);
                    }
                }
            }
            else
            {
                sb.AppendLine("Skipped (HonorWMI not detected)");
            }
            sb.AppendLine();

            // 8. Intel RAPL MSR
            sb.AppendLine("=== 8. Intel RAPL MSR ===");
            if (fp.CpuVendor == CpuVendorKind.Intel)
            {
                WinRing0Bus bus = WinRing0Bus.Instance;
                sb.AppendLine(string.Format("Ring0:    {0} | {1}", bus.BackendName, bus.BackendDetail));
                if (!bus.IsAvailable)
                {
                    sb.AppendLine("Ring0 unavailable: " + bus.InitError);
                }
                else
                {
                    try
                    {
                        IntelRaplReader rapl = new IntelRaplReader(bus, profile);
                        sb.Append(rapl.ReadSummary());
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("Intel RAPL probe error: " + ex.Message);
                    }
                }
            }
            else
            {
                sb.AppendLine("Skipped (non-Intel CPU)");
            }
            sb.AppendLine();

            // 9. Nuvoton SuperIO
            sb.AppendLine("=== 9. Nuvoton SuperIO ===");
            if (!fp.HasHonorWmi && !fp.HasBattery && profile.Id != "morefine-m600-rembrandt")
            {
                WinRing0Bus bus = WinRing0Bus.Instance;
                sb.AppendLine(string.Format("Ring0:    {0} | {1}", bus.BackendName, bus.BackendDetail));
                if (!bus.IsAvailable)
                {
                    sb.AppendLine("Ring0 unavailable: " + bus.InitError);
                }
                else
                {
                    try
                    {
                        NuvotonFanController nct = NuvotonFanController.Probe(bus, profile, true);
                        if (nct == null)
                        {
                            sb.AppendLine("No supported Nuvoton SuperIO chip detected");
                        }
                        else
                        {
                            nct.ReadFans(true);
                            sb.Append(nct.ReadChipSummary());
                            if (nct.LastSysTempC > 0)
                                sb.AppendLine(string.Format("SYSTIN (Board): {0} C", nct.LastSysTempC));
                            if (nct.LastVcoreMv > 0 || nct.LastV33Mv > 0 || nct.LastV3sbMv > 0 || nct.LastVbatMv > 0 || nct.LastVttMv > 0)
                                sb.AppendLine(string.Format("Board Voltages (NCT HWM): CPUVC {0} mV | +3.3V {1} mV | 3VSB {2} mV | VBAT {3} mV | VTT {4} mV | AVSB {5} mV",
                                    nct.LastVcoreMv, nct.LastV33Mv, nct.LastV3sbMv, nct.LastVbatMv, nct.LastVttMv, nct.LastVasbMv));
                        }
                        int dimmMaxT;
                        string dimmDetail;
                        if (bus.TryReadDimmMaxTempC(out dimmMaxT, out dimmDetail))
                        {
                            sb.AppendLine(string.Format("SMBus DIMM Temp: max {0} C ({1})", dimmMaxT, dimmDetail));
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine("Nuvoton SuperIO probe error: " + ex.Message);
                    }
                }
            }
            else if (profile.Id == "morefine-m600-rembrandt")
            {
                sb.AppendLine("Skipped (Morefine M600 uses ITE EC, see section 10)");
            }
            else
            {
                sb.AppendLine("Skipped (laptop/HONOR platform)");
            }
            sb.AppendLine();

            // 10. Morefine M600 ITE EC-V14.6
            sb.AppendLine("=== 10. Morefine M600 ITE EC-V14.6 ===");
            if (profile.Id == "morefine-m600-rembrandt")
            {
                try
                {
                    MorefineEcProbe ecp = MorefineEcFanController.Probe(WinRing0Bus.Instance);
                    sb.AppendLine(ecp.Describe());
                    if (ecp.BusOk && ecp.ReadOk)
                    {
                        sb.AppendLine(string.Format("Check: switch={0} | tempClose={1} | rpmRange={2} | gate={3}",
                            ecp.SwitchOk, ecp.TempClose, ecp.RpmOk, ecp.GateOk));
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine("EC probe error: " + ex.Message);
                }
            }
            else
            {
                sb.AppendLine("Skipped (non-M600 profile)");
            }
            sb.AppendLine();

            // 11. Audio Capture (Mic)
            sb.AppendLine("=== 11. Audio Capture (Mic) ===");
            AppendAudioCaptureReport(sb);
            sb.AppendLine();

            // 12. Disks & SMART
            sb.AppendLine("=== 12. Disks & SMART ===");
            AppendDiskSmartReport(sb);

            return sb.ToString();
        }

        private static void AppendDiskSmartReport(StringBuilder sb)
        {
            try
            {
                List<LogicalDriveSample> drives = DiskSmartProvider.ReadLogicalDrives(true);
                for (int i = 0; i < drives.Count; i++)
                {
                    LogicalDriveSample d = drives[i];
                    sb.AppendLine(string.Format("Drive {0} ({1}): Free {2:F1} / {3:F1} GB ({4}% used){5}",
                        d.Letter, string.IsNullOrEmpty(d.Label) ? "-" : d.Label,
                        d.FreeGb, d.TotalGb, d.UsedPct, d.IsLowSpace ? " [LOW]" : ""));
                }
                long rb, wb;
                if (DiskSmartProvider.ReadPhysicalDiskTotalBytes(out rb, out wb))
                {
                    sb.AppendLine(string.Format("IOCTL_DISK_PERFORMANCE: Read={0} | Write={1}",
                        DiskSmartProvider.FormatBytesFromLong(rb), DiskSmartProvider.FormatBytesFromLong(wb)));
                }
                List<PhysicalDiskSmartSample> smarts = DiskSmartProvider.ReadPhysicalDiskSmart(true);
                for (int i = 0; i < smarts.Count; i++)
                {
                    PhysicalDiskSmartSample s = smarts[i];
                    string src = string.IsNullOrEmpty(s.SourceTag) ? "None" : s.SourceTag;
                    string dbg = string.IsNullOrEmpty(s.RawWriteDebug) ? "" : (" | raw=" + s.RawWriteDebug);
                    string writeSuffix = s.WriteEstimatedFromTbw
                        ? string.Format(" (TBW-Est {0}TBW)", s.RatedTbwTb)
                        : (s.DataFromHost ? " (Host)" : "");
                    string writeVal = s.WriteEstimatedFromTbw
                        ? ("~" + DiskSmartProvider.FormatBytesAuto(s.DataWrittenGb))
                        : DiskSmartProvider.FormatBytesAuto(s.DataWrittenGb);
                    sb.AppendLine(string.Format("PhysicalDrive{0} ({1}, {2:F0}GiB) [{3} via {4}]: valid={5} | health={6} | temp={7} | read={8} | write={9}{10} | poh={11} | crit=0x{12:X2}{13}",
                        s.DriveIndex, s.Model, s.CapacityGb, s.IsNvme ? "NVMe" : "SATA/Other", src, s.SmartValid,
                        s.HealthPct >= 0 ? (s.HealthPct + "%") : "--",
                        s.TempC > 0 ? (s.TempC + " C") : "--",
                        DiskSmartProvider.FormatBytesAuto(s.DataReadGb),
                        writeVal,
                        writeSuffix,
                        s.PowerOnHours >= 0 ? (s.PowerOnHours + "h") : "--",
                        s.CriticalWarning, dbg));
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("Disk/SMART probe error: " + ex.Message);
            }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class ProbeMMDeviceEnumeratorCom { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProbeMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IProbeMMDeviceCollection ppDevices);
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IProbeMMDevice ppDevice);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProbeMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);
            [PreserveSig]
            int Item(uint nDevice, out IProbeMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProbeMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IProbeAudioEndpointVolume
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

        private static void AppendAudioCaptureReport(StringBuilder sb)
        {
            IProbeMMDeviceEnumerator enumerator = null;
            IProbeMMDeviceCollection col = null;
            try
            {
                enumerator = (IProbeMMDeviceEnumerator)(new ProbeMMDeviceEnumeratorCom());
                int hr = enumerator.EnumAudioEndpoints(1, 1, out col);
                if (hr != 0 || col == null)
                {
                    sb.AppendLine(string.Format("EnumAudioEndpoints failed: hr=0x{0:X8}", hr));
                    return;
                }
                uint count;
                hr = col.GetCount(out count);
                if (hr != 0)
                {
                    sb.AppendLine(string.Format("GetCount failed: hr=0x{0:X8}", hr));
                    return;
                }
                if (count == 0)
                {
                    sb.AppendLine("Active capture endpoints: 0 (no active microphone)");
                    return;
                }

                int controllable = 0;
                bool anyUnmuted = false;
                int lastHr = 0;
                Guid iid = typeof(IProbeAudioEndpointVolume).GUID;
                for (uint i = 0; i < count; i++)
                {
                    IProbeMMDevice dev = null;
                    object rawObj = null;
                    IProbeAudioEndpointVolume vol = null;
                    try
                    {
                        if (col.Item(i, out dev) == 0 && dev != null)
                        {
                            int actHr = dev.Activate(ref iid, 23, IntPtr.Zero, out rawObj);
                            if (actHr != 0) actHr = dev.Activate(ref iid, 1, IntPtr.Zero, out rawObj);
                            if (actHr == 0)
                            {
                                vol = rawObj as IProbeAudioEndpointVolume;
                                bool m;
                                if (vol != null)
                                {
                                    int getHr = vol.GetMute(out m);
                                    if (getHr == 0)
                                    {
                                        controllable++;
                                        if (!m) anyUnmuted = true;
                                    }
                                    else lastHr = getHr;
                                }
                            }
                            else lastHr = actHr;
                        }
                    }
                    finally
                    {
                        if (vol != null) Marshal.ReleaseComObject(vol);
                        else if (rawObj != null) Marshal.ReleaseComObject(rawObj);
                        if (dev != null) Marshal.ReleaseComObject(dev);
                    }
                }
                sb.AppendLine(string.Format("Active capture endpoints: {0} | controllable={1} | muted={2}{3}",
                    count, controllable, (controllable > 0 && !anyUnmuted),
                    lastHr != 0 ? string.Format(" | lastHr=0x{0:X8}", lastHr) : ""));
            }
            catch (Exception ex)
            {
                sb.AppendLine("Audio capture probe error: " + ex.Message);
            }
            finally
            {
                if (col != null) Marshal.ReleaseComObject(col);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        private static void AppendDisplaysReport(StringBuilder sb)
        {
            int activeCount = 0;
            try
            {
                for (uint i = 0; i < 32; i++)
                {
                    DISPLAY_DEVICE dd = new DISPLAY_DEVICE();
                    dd.cb = Marshal.SizeOf(typeof(DISPLAY_DEVICE));
                    if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
                    if ((dd.StateFlags & DISPLAY_DEVICE_ACTIVE) == 0) continue;

                    activeCount++;
                    DEVMODE cur = new DEVMODE();
                    cur.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                    if (EnumDisplaySettingsEx(dd.DeviceName, ENUM_CURRENT_SETTINGS, ref cur, 0))
                    {
                        SortedDictionary<int, bool> rates = new SortedDictionary<int, bool>();
                        rates[cur.dmDisplayFrequency] = true;
                        DEVMODE dm = new DEVMODE();
                        dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                        for (int m = 0; EnumDisplaySettingsEx(dd.DeviceName, m, ref dm, 0); m++)
                        {
                            if (dm.dmPelsWidth == cur.dmPelsWidth &&
                                dm.dmPelsHeight == cur.dmPelsHeight &&
                                dm.dmBitsPerPel == cur.dmBitsPerPel &&
                                dm.dmDisplayOrientation == cur.dmDisplayOrientation &&
                                dm.dmDisplayFlags == cur.dmDisplayFlags &&
                                dm.dmDisplayFrequency >= 24)
                            {
                                rates[dm.dmDisplayFrequency] = true;
                            }
                        }

                        List<string> rateStrs = new List<string>();
                        foreach (int hz in rates.Keys) rateStrs.Add(hz.ToString());
                        sb.AppendLine(string.Format("Display {0} ({1}): {2}x{3} @ {4} Hz | supported Hz: [{5}]",
                            dd.DeviceName, dd.DeviceString, cur.dmPelsWidth, cur.dmPelsHeight, cur.dmDisplayFrequency,
                            string.Join(", ", rateStrs.ToArray())));
                    }
                    else
                    {
                        sb.AppendLine(string.Format("Display {0} ({1}): <settings unavailable>", dd.DeviceName, dd.DeviceString));
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("Display enum error: " + ex.Message);
            }

            List<ExternalMonitorInfo> ddcMonitors = DdcDisplayHelper.ProbeExternalMonitors();
            if (activeCount == 0 && ddcMonitors.Count == 0)
            {
                sb.AppendLine("Headless / No physical display");
                return;
            }

            if (ddcMonitors.Count == 0)
            {
                sb.AppendLine("DDC/CI monitors: none detected");
            }
            else
            {
                for (int i = 0; i < ddcMonitors.Count; i++)
                {
                    ExternalMonitorInfo m = ddcMonitors[i];
                    if (m.SupportsDdcBrightness)
                    {
                        sb.AppendLine(string.Format("DDC {0} ({1}): supported, {2}% (raw {3} / [{4}..{5}])",
                            m.DeviceName, m.Description, m.CurrentPct, m.CurrentBrightness, m.MinBrightness, m.MaxBrightness));
                    }
                    else
                    {
                        sb.AppendLine(string.Format("DDC {0} ({1}): unsupported", m.DeviceName, m.Description));
                    }
                }
            }
        }

        private static void AppendNvmlReport(StringBuilder sb)
        {
            IntPtr hMod = IntPtr.Zero;
            bool inited = false;
            NvmlNoArgFn fnShutdown = null;
            try
            {
                string[] nvmlPaths = new string[]
                {
                    "nvml.dll",
                    @"C:\Windows\System32\nvml.dll",
                    @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll"
                };
                for (int i = 0; i < nvmlPaths.Length && hMod == IntPtr.Zero; i++)
                {
                    hMod = LoadLibrary(nvmlPaths[i]);
                }
                if (hMod == IntPtr.Zero)
                {
                    sb.AppendLine("nvml.dll not present");
                    return;
                }

                NvmlNoArgFn fnInit = LoadProc<NvmlNoArgFn>(hMod, "nvmlInit_v2", "nvmlInit");
                fnShutdown = LoadProc<NvmlNoArgFn>(hMod, "nvmlShutdown", null);
                NvmlGetCountFn fnCount = LoadProc<NvmlGetCountFn>(hMod, "nvmlDeviceGetCount_v2", "nvmlDeviceGetCount");
                NvmlGetHandleByIndexFn fnHandle = LoadProc<NvmlGetHandleByIndexFn>(hMod, "nvmlDeviceGetHandleByIndex_v2", "nvmlDeviceGetHandleByIndex");
                NvmlGetNameFn fnName = LoadProc<NvmlGetNameFn>(hMod, "nvmlDeviceGetName", null);
                NvmlGetTempFn fnTemp = LoadProc<NvmlGetTempFn>(hMod, "nvmlDeviceGetTemperature", null);
                NvmlGetUintFn fnPower = LoadProc<NvmlGetUintFn>(hMod, "nvmlDeviceGetPowerUsage", null);
                NvmlGetMemFn fnMem = LoadProc<NvmlGetMemFn>(hMod, "nvmlDeviceGetMemoryInfo", null);
                NvmlGetUintFn fnFan = LoadProc<NvmlGetUintFn>(hMod, "nvmlDeviceGetFanSpeed", null);

                if (fnInit == null || fnCount == null || fnHandle == null)
                {
                    sb.AppendLine("nvml.dll missing required exports");
                    return;
                }

                int rc = fnInit();
                if (rc != 0)
                {
                    sb.AppendLine(string.Format("nvmlInit failed: rc={0}", rc));
                    return;
                }
                inited = true;

                uint gpuCount = 0;
                if (fnCount(out gpuCount) != 0)
                {
                    sb.AppendLine("nvmlDeviceGetCount failed");
                    return;
                }

                sb.AppendLine(string.Format("GPU Count: {0}", gpuCount));
                for (uint i = 0; i < gpuCount; i++)
                {
                    IntPtr dev = IntPtr.Zero;
                    if (fnHandle(i, out dev) != 0 || dev == IntPtr.Zero) continue;

                    string name = "<unknown>";
                    if (fnName != null)
                    {
                        byte[] buf = new byte[96];
                        if (fnName(dev, buf, (uint)buf.Length) == 0)
                        {
                            int len = Array.IndexOf(buf, (byte)0);
                            if (len < 0) len = buf.Length;
                            name = Encoding.ASCII.GetString(buf, 0, len);
                        }
                    }

                    string tempStr = "N/A";
                    uint temp = 0;
                    if (fnTemp != null && fnTemp(dev, 0, out temp) == 0) tempStr = temp.ToString() + " C";

                    string pwrStr = "N/A";
                    uint mw = 0;
                    if (fnPower != null && fnPower(dev, out mw) == 0) pwrStr = string.Format("{0:F1} W", mw / 1000.0);

                    string memStr = "N/A";
                    NvmlMemory mem;
                    if (fnMem != null && fnMem(dev, out mem) == 0)
                    {
                        memStr = string.Format("{0} / {1} MiB", mem.Used / (1024UL * 1024UL), mem.Total / (1024UL * 1024UL));
                    }

                    string fanStr = "N/A";
                    uint fanPct = 0;
                    if (fnFan != null && fnFan(dev, out fanPct) == 0) fanStr = fanPct.ToString() + "%";

                    sb.AppendLine(string.Format("GPU[{0}] {1} | Temp={2} | Power={3} | VRAM={4} | Fan={5}",
                        i, name, tempStr, pwrStr, memStr, fanStr));
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("NVML error: " + ex.Message);
            }
            finally
            {
                if (inited && fnShutdown != null)
                {
                    try { fnShutdown(); } catch { }
                }
                if (hMod != IntPtr.Zero)
                {
                    try { FreeLibrary(hMod); } catch { }
                }
            }
        }

        private static void AppendThermalZonesReport(StringBuilder sb)
        {
            try
            {
                PerformanceCounterCategory cat = new PerformanceCounterCategory("Thermal Zone Information");
                string[] instances = cat.GetInstanceNames();
                if (instances == null || instances.Length == 0)
                {
                    sb.AppendLine("No thermal zone instances found");
                    return;
                }

                Array.Sort(instances, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < instances.Length; i++)
                {
                    string inst = instances[i];
                    try
                    {
                        using (PerformanceCounter pc = new PerformanceCounter("Thermal Zone Information", "Temperature", inst, true))
                        {
                            float kelvin = pc.NextValue();
                            double c = kelvin - 273.15;
                            sb.AppendLine(string.Format("{0}: {1:F1} C (raw {2:F1} K)", inst, c, kelvin));
                        }
                    }
                    catch (Exception ex)
                    {
                        sb.AppendLine(string.Format("{0}: error ({1})", inst, ex.Message));
                    }
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine("Thermal zone query error: " + ex.Message);
            }
        }
    }
}
