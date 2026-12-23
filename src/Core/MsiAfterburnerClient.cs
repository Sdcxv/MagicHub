using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace HwCharge
{
    internal sealed class MsiAfterburnerTelemetry
    {
        public bool Available;
        public string GpuName = "";
        public int TempC = -1;
        public int HotspotTempC = -1;
        public int LoadPct = -1;
        public double PowerWatts = -1.0;
        public int VramUsedMb = -1;
        public int CoreClockMHz = -1;
        public int CoreVoltageMv = -1;
        public int FanDutyPct = -1;
        public int FanRpm = -1;
    }

    internal sealed class MsiAfterburnerClient
    {
        private const uint FILE_MAP_READ = 0x0004;
        private const uint MAHM_SIGNATURE = 0x4D41484D; // 'MAHM'
        private const int MAX_PATH_ANSI = 260;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr OpenFileMappingA(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(IntPtr hFileMappingObject, uint dwDesiredAccess, uint dwFileOffsetHigh, uint dwFileOffsetLow, UIntPtr dwNumberOfBytesToMap);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private string _exePath;
        private bool _pathChecked;
        private DateTime _lastSlotScanUtc = DateTime.MinValue;
        private bool[] _cachedSlots = new bool[5];

        public MsiAfterburnerClient()
        {
            _exePath = FindExecutablePath();
            _pathChecked = true;
        }

        public string ExePath
        {
            get
            {
                if (!_pathChecked)
                {
                    _exePath = FindExecutablePath();
                    _pathChecked = true;
                }
                return _exePath;
            }
        }

        public bool IsInstalled
        {
            get { return !string.IsNullOrEmpty(ExePath) && File.Exists(ExePath); }
        }

        public bool IsProcessRunning
        {
            get
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName("MSIAfterburner");
                    bool running = (procs != null && procs.Length > 0);
                    if (procs != null)
                    {
                        for (int i = 0; i < procs.Length; i++) procs[i].Dispose();
                    }
                    return running;
                }
                catch { return false; }
            }
        }

        public bool IsAvailable
        {
            get { return IsInstalled || HasSharedMemory(); }
        }

        public static string FindExecutablePath()
        {
            // 1. Running process path
            try
            {
                Process[] procs = Process.GetProcessesByName("MSIAfterburner");
                if (procs != null)
                {
                    try
                    {
                        for (int i = 0; i < procs.Length; i++)
                        {
                            try
                            {
                                string p = procs[i].MainModule != null ? procs[i].MainModule.FileName : null;
                                if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
                            }
                            catch { }
                        }
                    }
                    finally
                    {
                        for (int i = 0; i < procs.Length; i++) procs[i].Dispose();
                    }
                }
            }
            catch { }

            // 2. Registry InstallPath
            string[] regPaths = new string[]
            {
                @"SOFTWARE\WOW6432Node\MSI\Afterburner",
                @"SOFTWARE\MSI\Afterburner"
            };
            for (int i = 0; i < regPaths.Length; i++)
            {
                try
                {
                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(regPaths[i]))
                    {
                        if (key != null)
                        {
                            string installPath = key.GetValue("InstallPath") as string;
                            if (!string.IsNullOrEmpty(installPath))
                            {
                                string exe = installPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                    ? installPath
                                    : Path.Combine(installPath, "MSIAfterburner.exe");
                                if (File.Exists(exe)) return exe;
                            }
                        }
                    }
                }
                catch { }
            }

            // 3. Default installation directories
            string[] candidates = new string[]
            {
                @"C:\Program Files (x86)\MSI Afterburner\MSIAfterburner.exe",
                @"C:\Program Files\MSI Afterburner\MSIAfterburner.exe"
            };
            for (int i = 0; i < candidates.Length; i++)
            {
                try { if (File.Exists(candidates[i])) return candidates[i]; } catch { }
            }
            return null;
        }

        public static bool HasSharedMemory()
        {
            IntPtr hMap = OpenMahmMapping();
            if (hMap == IntPtr.Zero) return false;
            CloseHandle(hMap);
            return true;
        }

        private static IntPtr OpenMahmMapping()
        {
            IntPtr h = OpenFileMappingA(FILE_MAP_READ, false, "MAHMSharedMemory");
            if (h == IntPtr.Zero) h = OpenFileMappingA(FILE_MAP_READ, false, @"Global\MAHMSharedMemory");
            return h;
        }

        public MsiAfterburnerTelemetry ReadTelemetry()
        {
            IntPtr hMap = OpenMahmMapping();
            if (hMap == IntPtr.Zero) return new MsiAfterburnerTelemetry();

            IntPtr pView = IntPtr.Zero;
            try
            {
                // First map header (32 bytes) to determine total buffer size dynamically
                pView = MapViewOfFile(hMap, FILE_MAP_READ, 0, 0, new UIntPtr(32));
                if (pView == IntPtr.Zero) return new MsiAfterburnerTelemetry();

                byte[] hdr = new byte[32];
                Marshal.Copy(pView, hdr, 0, 32);
                UnmapViewOfFile(pView);
                pView = IntPtr.Zero;

                uint sig = BitConverter.ToUInt32(hdr, 0);
                if (sig != MAHM_SIGNATURE) return new MsiAfterburnerTelemetry();

                uint headerSize = BitConverter.ToUInt32(hdr, 8);
                uint numEntries = BitConverter.ToUInt32(hdr, 12);
                uint entrySize = BitConverter.ToUInt32(hdr, 16);
                if (headerSize < 24 || numEntries > 1024 || entrySize < 1316 || entrySize > 8192)
                    return new MsiAfterburnerTelemetry();

                ulong totalBytes = (ulong)headerSize + (ulong)numEntries * (ulong)entrySize;
                if (headerSize >= 32)
                {
                    uint numGpuEntries = BitConverter.ToUInt32(hdr, 24);
                    uint gpuEntrySize = BitConverter.ToUInt32(hdr, 28);
                    if (numGpuEntries <= 16 && gpuEntrySize <= 8192)
                        totalBytes += (ulong)numGpuEntries * (ulong)gpuEntrySize;
                }
                if (totalBytes > 4UL * 1024UL * 1024UL) return new MsiAfterburnerTelemetry();

                pView = MapViewOfFile(hMap, FILE_MAP_READ, 0, 0, new UIntPtr((uint)totalBytes));
                if (pView == IntPtr.Zero) return new MsiAfterburnerTelemetry();

                byte[] fullBuf = new byte[(int)totalBytes];
                Marshal.Copy(pView, fullBuf, 0, fullBuf.Length);
                return ParseMahmBuffer(fullBuf);
            }
            catch
            {
                return new MsiAfterburnerTelemetry();
            }
            finally
            {
                if (pView != IntPtr.Zero) UnmapViewOfFile(pView);
                CloseHandle(hMap);
            }
        }

        internal static MsiAfterburnerTelemetry ParseMahmBuffer(byte[] buf)
        {
            MsiAfterburnerTelemetry res = new MsiAfterburnerTelemetry();
            if (buf == null || buf.Length < 24) return res;

            uint sig = BitConverter.ToUInt32(buf, 0);
            if (sig != MAHM_SIGNATURE) return res;

            uint headerSize = BitConverter.ToUInt32(buf, 8);
            uint numEntries = BitConverter.ToUInt32(buf, 12);
            uint entrySize = BitConverter.ToUInt32(buf, 16);
            if (headerSize < 24 || numEntries > 1024 || entrySize < 1316 || entrySize > 8192) return res;

            long entriesEnd = (long)headerSize + (long)numEntries * (long)entrySize;
            if (entriesEnd > buf.Length) return res;

            res.Available = true;

            for (uint i = 0; i < numEntries; i++)
            {
                int off = (int)(headerSize + i * entrySize);
                if (off + 1316 > buf.Length) break;

                float data = BitConverter.ToSingle(buf, off + 1300);
                if (float.IsNaN(data) || float.IsInfinity(data) || Math.Abs(data) > 1e20f) continue;

                uint dwGpu = (entrySize >= 1320 && off + 1320 <= buf.Length) ? BitConverter.ToUInt32(buf, off + 1316) : 0;
                uint dwSrcId = (entrySize >= 1324 && off + 1324 <= buf.Length) ? BitConverter.ToUInt32(buf, off + 1320) : 0xFFFFFFFF;

                // Only collect GPU 0 (or global entries marked 0xFFFFFFFF)
                if (dwGpu != 0 && dwGpu != 0xFFFFFFFF) continue;

                string name = ReadAnsiZ(buf, off, MAX_PATH_ANSI).Trim();
                string units = ReadAnsiZ(buf, off + 260, MAX_PATH_ANSI).Trim();
                string nameLower = name.ToLowerInvariant();
                string unitsLower = units.ToLowerInvariant();

                // Skip CPU entries by name/id when matching GPU metrics
                bool looksCpu = (nameLower.StartsWith("cpu") || nameLower.Contains("processor")) && !nameLower.Contains("gpu");
                if (looksCpu) continue;

                // GPU Hotspot temperature
                if (dwSrcId == 0x02 || nameLower == "gpu temperature2" || nameLower.Contains("hotspot") || nameLower.Contains("热点"))
                {
                    if (data > 0 && data < 150) res.HotspotTempC = (int)Math.Round(data);
                }
                // GPU Core temperature
                else if (dwSrcId == 0x00 || nameLower == "gpu temperature" || nameLower == "gpu 温度" || nameLower == "显卡温度")
                {
                    if (data > 0 && data < 150) res.TempC = (int)Math.Round(data);
                }
                // Fan speed %
                else if (dwSrcId == 0x10 || nameLower == "fan speed" || nameLower == "gpu fan speed")
                {
                    if (data >= 0 && data <= 100) res.FanDutyPct = (int)Math.Round(data);
                }
                // Fan RPM
                else if (dwSrcId == 0x11 || nameLower == "fan tachometer" || nameLower == "gpu fan tachometer")
                {
                    if (data >= 0 && data <= 15000) res.FanRpm = (int)Math.Round(data);
                }
                // Core clock MHz
                else if (dwSrcId == 0x20 || nameLower == "core clock" || nameLower == "gpu clock")
                {
                    if (data >= 0 && data <= 10000) res.CoreClockMHz = (int)Math.Round(data);
                }
                // GPU Usage %
                else if (dwSrcId == 0x30 || nameLower == "gpu usage")
                {
                    if (data >= 0 && data <= 100) res.LoadPct = (int)Math.Round(data);
                }
                // Memory Usage MB
                else if (dwSrcId == 0x31 || (nameLower == "memory usage" && unitsLower == "mb"))
                {
                    if (data >= 0 && data <= 262144) res.VramUsedMb = (int)Math.Round(data);
                }
                // Core voltage mV / V
                else if (dwSrcId == 0x40 || nameLower == "core voltage" || nameLower == "gpu voltage")
                {
                    if (data > 0)
                    {
                        if (unitsLower == "v" && data < 5.0f)
                            res.CoreVoltageMv = (int)Math.Round(data * 1000.0);
                        else
                            res.CoreVoltageMv = (int)Math.Round(data);
                    }
                }
                // Power W (ignore percentage power)
                else if (dwSrcId == 0x61 || ((nameLower == "power" || nameLower == "gpu power") && unitsLower == "w"))
                {
                    if (data >= 0 && data <= 1500) res.PowerWatts = Math.Round(data, 1);
                }
            }

            // Read GPU name from GPU entry block if present
            if (headerSize >= 32 && buf.Length >= 32)
            {
                uint numGpuEntries = BitConverter.ToUInt32(buf, 24);
                uint gpuEntrySize = BitConverter.ToUInt32(buf, 28);
                if (numGpuEntries > 0 && gpuEntrySize >= 780)
                {
                    int gpuOff = (int)entriesEnd;
                    if (gpuOff + 780 <= buf.Length)
                    {
                        string devName = ReadAnsiZ(buf, gpuOff + 520, MAX_PATH_ANSI).Trim();
                        if (!string.IsNullOrEmpty(devName)) res.GpuName = devName;
                    }
                }
            }

            return res;
        }

        private static string ReadAnsiZ(byte[] buf, int offset, int maxLen)
        {
            if (offset < 0 || offset >= buf.Length) return "";
            int end = Math.Min(buf.Length, offset + maxLen);
            int len = 0;
            while (offset + len < end && buf[offset + len] != 0) len++;
            if (len <= 0) return "";
            return Encoding.Default.GetString(buf, offset, len);
        }

        public bool[] ReadAvailableProfiles(bool forceRefresh = false)
        {
            DateTime now = DateTime.UtcNow;
            if (!forceRefresh && _lastSlotScanUtc != DateTime.MinValue && (now - _lastSlotScanUtc).TotalSeconds < 15.0)
            {
                bool[] copy = new bool[5];
                Array.Copy(_cachedSlots, copy, 5);
                return copy;
            }

            _lastSlotScanUtc = now;
            bool[] slots = new bool[5];
            if (!IsInstalled)
            {
                _cachedSlots = slots;
                return new bool[5];
            }

            try
            {
                string dir = Path.GetDirectoryName(ExePath);
                string profilesDir = Path.Combine(dir, "Profiles");
                if (Directory.Exists(profilesDir))
                {
                    string[] files = Directory.GetFiles(profilesDir, "VEN_10DE*.cfg");
                    if (files == null || files.Length == 0)
                    {
                        files = Directory.GetFiles(profilesDir, "VEN_*.cfg");
                    }
                    if (files != null)
                    {
                        for (int i = 0; i < files.Length; i++)
                        {
                            string fn = Path.GetFileName(files[i]);
                            if (string.Equals(fn, "MSIAfterburner.cfg", StringComparison.OrdinalIgnoreCase)) continue;
                            try
                            {
                                string txt = File.ReadAllText(files[i], Encoding.Default);
                                bool[] parsed = ParseProfileCfgText(txt);
                                for (int s = 0; s < 5; s++)
                                {
                                    if (parsed[s]) slots[s] = true;
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }

            _cachedSlots = slots;
            bool[] outCopy = new bool[5];
            Array.Copy(slots, outCopy, 5);
            return outCopy;
        }

        internal static bool[] ParseProfileCfgText(string iniText)
        {
            bool[] slots = new bool[5];
            if (string.IsNullOrEmpty(iniText)) return slots;

            int currentSlot = -1;
            string[] lines = iniText.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    string sec = line.Substring(1, line.Length - 2).Trim();
                    currentSlot = -1;
                    if (sec.StartsWith("Profile", StringComparison.OrdinalIgnoreCase) && sec.Length == 8)
                    {
                        int num;
                        if (int.TryParse(sec.Substring(7), out num) && num >= 1 && num <= 5)
                            currentSlot = num - 1;
                    }
                }
                else if (currentSlot >= 0 && line.IndexOf('=') > 0)
                {
                    slots[currentSlot] = true;
                }
            }
            return slots;
        }

        public bool SwitchProfile(int slot)
        {
            if (slot < 1 || slot > 5) return false;
            if (!IsInstalled) return false;
            try
            {
                string args = IsProcessRunning ? ("-Profile" + slot.ToString()) : ("-Profile" + slot.ToString() + " /s");
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = ExePath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(ExePath)
                };
                using (Process p = Process.Start(psi))
                {
                    return p != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public bool OpenPanel()
        {
            if (!IsInstalled) return false;
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = ExePath,
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(ExePath)
                });
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
