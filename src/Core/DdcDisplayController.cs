using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace HwCharge
{
    internal sealed class ExternalMonitorInfo
    {
        public string DeviceName = "";
        public string Description = "";
        public bool SupportsDdcBrightness;
        public uint MinBrightness;
        public uint CurrentBrightness;
        public uint MaxBrightness;
        public int CurrentPct;
    }

    internal static class DdcDisplayHelper
    {
        private static readonly object _ddcLock = new object();
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEXW
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szPhysicalMonitorDescription;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEXW lpmi);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

        [DllImport("dxva2.dll", SetLastError = true)]
        private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

        private static bool IsVirtualDisplay(string deviceName, string description)
        {
            string combined = ((deviceName ?? "") + " " + (description ?? "")).ToUpperInvariant();
            return combined.Contains("RDP") || combined.Contains("MIRACAST") || combined.Contains("INDIRECT");
        }

        public static List<ExternalMonitorInfo> ProbeExternalMonitors()
        {
            lock (_ddcLock)
            {
                List<ExternalMonitorInfo> list = new List<ExternalMonitorInfo>();
            try
            {
                MonitorEnumProc callback = delegate (IntPtr hMon, IntPtr hdc, ref RECT rect, IntPtr data)
                {
                    try
                    {
                        MONITORINFOEXW mi = new MONITORINFOEXW();
                        mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEXW));
                        string devName = "";
                        if (GetMonitorInfoW(hMon, ref mi))
                        {
                            devName = mi.szDevice ?? "";
                        }

                        if (IsVirtualDisplay(devName, "")) return true;

                        uint count = 0;
                        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0 || count > 16)
                        {
                            return true;
                        }

                        PHYSICAL_MONITOR[] phys = new PHYSICAL_MONITOR[count];
                        bool gotPhys = false;
                        try
                        {
                            gotPhys = GetPhysicalMonitorsFromHMONITOR(hMon, count, phys);
                            if (!gotPhys) return true;

                            for (int i = 0; i < count; i++)
                            {
                                string desc = phys[i].szPhysicalMonitorDescription ?? "";
                                if (IsVirtualDisplay(devName, desc)) continue;

                                ExternalMonitorInfo info = new ExternalMonitorInfo();
                                info.DeviceName = devName;
                                info.Description = desc;

                                uint minB = 0, curB = 0, maxB = 0;
                                bool ok = GetMonitorBrightness(phys[i].hPhysicalMonitor, out minB, out curB, out maxB);
                                if (!ok)
                                {
                                    Thread.Sleep(30);
                                    ok = GetMonitorBrightness(phys[i].hPhysicalMonitor, out minB, out curB, out maxB);
                                }

                                if (ok && maxB > minB)
                                {
                                    info.SupportsDdcBrightness = true;
                                    info.MinBrightness = minB;
                                    info.CurrentBrightness = curB;
                                    info.MaxBrightness = maxB;
                                    int pctVal = (curB <= minB) ? 0
                                               : (curB >= maxB ? 100 : (int)Math.Round(((double)curB - (double)minB) * 100.0 / ((double)maxB - (double)minB)));
                                    info.CurrentPct = Math.Max(0, Math.Min(100, pctVal));
                                }
                                list.Add(info);
                            }
                        }
                        finally
                        {
                            if (gotPhys)
                            {
                                try { DestroyPhysicalMonitors(count, phys); } catch { }
                            }
                        }
                    }
                    catch { }
                    return true;
                };

                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            }
            catch { }
            return list;
            }
        }

        public static int GetPrimaryBrightnessPct()
        {
            try
            {
                List<ExternalMonitorInfo> monitors = ProbeExternalMonitors();
                for (int i = 0; i < monitors.Count; i++)
                {
                    if (monitors[i].SupportsDdcBrightness)
                    {
                        return monitors[i].CurrentPct;
                    }
                }
            }
            catch { }
            return -1;
        }

        public static bool SetAllBrightnessPct(int pct)
        {
            lock (_ddcLock)
            {
                int clamped = Math.Max(0, Math.Min(100, pct));
                int updated = 0;
            try
            {
                MonitorEnumProc callback = delegate (IntPtr hMon, IntPtr hdc, ref RECT rect, IntPtr data)
                {
                    try
                    {
                        MONITORINFOEXW mi = new MONITORINFOEXW();
                        mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEXW));
                        string devName = "";
                        if (GetMonitorInfoW(hMon, ref mi))
                        {
                            devName = mi.szDevice ?? "";
                        }
                        if (IsVirtualDisplay(devName, "")) return true;

                        uint count = 0;
                        if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count) || count == 0 || count > 16)
                        {
                            return true;
                        }

                        PHYSICAL_MONITOR[] phys = new PHYSICAL_MONITOR[count];
                        bool gotPhys = false;
                        try
                        {
                            gotPhys = GetPhysicalMonitorsFromHMONITOR(hMon, count, phys);
                            if (!gotPhys) return true;

                            for (int i = 0; i < count; i++)
                            {
                                string desc = phys[i].szPhysicalMonitorDescription ?? "";
                                if (IsVirtualDisplay(devName, desc)) continue;

                                uint minB = 0, curB = 0, maxB = 0;
                                bool ok = GetMonitorBrightness(phys[i].hPhysicalMonitor, out minB, out curB, out maxB);
                                if (!ok)
                                {
                                    Thread.Sleep(30);
                                    ok = GetMonitorBrightness(phys[i].hPhysicalMonitor, out minB, out curB, out maxB);
                                }
                                if (ok && maxB > minB)
                                {
                                    uint target = minB + (uint)Math.Round((maxB - minB) * (clamped / 100.0));
                                    if (target < minB) target = minB;
                                    if (target > maxB) target = maxB;
                                    if (SetMonitorBrightness(phys[i].hPhysicalMonitor, target))
                                    {
                                        updated++;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            if (gotPhys)
                            {
                                try { DestroyPhysicalMonitors(count, phys); } catch { }
                            }
                        }
                    }
                    catch { }
                    return true;
                };

                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
            }
            catch { }
            return updated > 0;
            }
        }
    }
}
