using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;

namespace HwCharge
{
    /// <summary>逻辑固定分区空间快照。</summary>
    internal sealed class LogicalDriveSample
    {
        public string Letter;      // 如 "C:"
        public string Label;       // 卷标
        public double TotalGb;
        public double FreeGb;
        public double UsedGb;
        public int UsedPct;
        public bool IsLowSpace;    // < 10% 且 < 15 GB
    }

    /// <summary>单块物理磁盘的内核 64 位累计字节快照（IOCTL_DISK_PERFORMANCE）。</summary>
    internal struct DiskByteTotals
    {
        public long ReadBytes;
        public long WriteBytes;
    }

    /// <summary>物理磁盘 SMART 生涯与健康快照。</summary>
    internal sealed class PhysicalDiskSmartSample
    {
        public int DriveIndex;
        public string Model;
        public bool IsNvme;
        public bool SmartValid;
        public int TempC;              // <= 0 表示不可用
        public int HealthPct;          // 0..100, < 0 表示不可用
        public double DataReadGb;      // < 0 表示不可用
        public double DataWrittenGb;   // < 0 表示不可用
        public long PowerOnHours;      // < 0 表示不可用
        public byte CriticalWarning;
        public bool DataFromHost;          // 读写累计来自系统性能计数器而非硬盘 SMART
        public bool WriteEstimatedFromTbw; // 固件不输出 0xF1（如东芝 TR200 群联 S11），按健康度与标称 TBW 推算
        public double CapacityGb;          // 物理盘容量（GB）
        public double TbwEstimatedGb;      // 按健康度与标称 TBW 估算的写入量（仅参考）
        public int RatedTbwTb;             // 官方标称寿命（TBW），> 0 时有效
        public string SourceTag;           // 诊断标签：NVMe-IOCTL / ATA-SMART / ATA-PT / WMI / TBW-Est / HostPerf
        public string RawWriteDebug;       // 诊断用：如 "0xF1=0x001234(32MiB)"

        public bool HasWarning
        {
            get
            {
                if (!SmartValid) return false;
                if (CriticalWarning != 0) return true;
                if (TempC >= 70) return true;
                if (HealthPct >= 0 && HealthPct <= 20) return true;
                return false;
            }
        }
    }

    /// <summary>
    /// 零第三方驱动多盘空间、物理盘累计字节（IOCTL_DISK_PERFORMANCE）与 NVMe/SATA SMART 读取器。
    /// 参考 CrystalDiskInfo 与 LibreHardwareMonitor (DiskInfoToolkit) 四级通道 + 字段级补齐：
    ///   L1: NVMe 原生 IOCTL_STORAGE_QUERY_PROPERTY (Health Info Log Page 0x02)
    ///   L2: SATA 直连 SMART_RCV_DRIVE_DATA (0x0007C088)
    ///   L3: SATA 直连 IOCTL_ATA_PASS_THROUGH (0x0004D02C)
    ///   L4: Windows 原生 MSFT_StorageReliabilityCounter + StorageDeviceTemperatureProperty + PNP 精确关联的 FailurePredictData
    ///   兜底: 仅当全部硬件 SMART 均缺累计写入时用 IOCTL_DISK_PERFORMANCE 并标记 DataFromHost=true。
    /// </summary>
    internal static class DiskSmartProvider
    {
        private const int MaxPhysicalDrives = 16;

        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        private const uint IOCTL_DISK_PERFORMANCE = 0x00070020;
        private const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;
        private const uint SMART_RCV_DRIVE_DATA = 0x0007C088;
        private const uint IOCTL_ATA_PASS_THROUGH = 0x0004D02C;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;

        private const int StorageDeviceProperty = 0;
        private const int StorageAdapterProtocolSpecificProperty = 49;
        private const int StorageDeviceTemperatureProperty = 52;
        private const int PropertyStandardQuery = 0;
        private const int ProtocolTypeNvme = 3;
        private const int NVMeDataTypeLogPage = 2;
        private const int NVMeLogPageHealthInfo = 0x02;

        private const ushort ATA_FLAGS_DATA_IN = 0x0002;
        private const byte ATA_SMART_CMD = 0xB0;
        private const byte SMART_READ_DATA = 0xD0;
        private const byte SMART_CYL_LOW = 0x4F;
        private const byte SMART_CYL_HIGH = 0xC2;

        [StructLayout(LayoutKind.Sequential)]
        private struct ATA_PASS_THROUGH_EX
        {
            public ushort Length;
            public ushort AtaFlags;
            public byte PathId;
            public byte TargetId;
            public byte Lun;
            public byte ReservedAsUchar;
            public uint DataTransferLength;
            public uint TimeOutValue;
            public uint ReservedAsUlong;
            public IntPtr DataBufferOffset;
            public ulong PreviousTaskFile;
            public ulong CurrentTaskFile;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            IntPtr hDevice,
            uint dwIoControlCode,
            byte[] lpInBuffer,
            int nInBufferSize,
            byte[] lpOutBuffer,
            int nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        private static readonly IntPtr INVALID_HANDLE = new IntPtr(-1);

        private static readonly object _driveLock = new object();
        private static DateTime _lastDrivesUtc = DateTime.MinValue;
        private static List<LogicalDriveSample> _cachedDrives = new List<LogicalDriveSample>();

        private static readonly object _smartLock = new object();
        private static DateTime _lastSmartUtc = DateTime.MinValue;
        private static List<PhysicalDiskSmartSample> _cachedSmarts = new List<PhysicalDiskSmartSample>();

        private static IntPtr OpenPhysicalDrive(int idx, uint access)
        {
            return CreateFileW(
                @"\\.\PhysicalDrive" + idx.ToString(),
                access,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);
        }

        private static bool IsValidHandle(IntPtr h)
        {
            return h != IntPtr.Zero && h != INVALID_HANDLE;
        }

        /// <summary>枚举所有本地固定逻辑分区（30 秒缓存）。</summary>
        public static List<LogicalDriveSample> ReadLogicalDrives(bool forceRefresh)
        {
            lock (_driveLock)
            {
                DateTime now = DateTime.UtcNow;
                if (!forceRefresh && _cachedDrives.Count > 0 && (now - _lastDrivesUtc).TotalSeconds < 30.0)
                    return _cachedDrives;

                _lastDrivesUtc = now;
                List<LogicalDriveSample> list = new List<LogicalDriveSample>();
                try
                {
                    DriveInfo[] drives = DriveInfo.GetDrives();
                    for (int i = 0; i < drives.Length; i++)
                    {
                        DriveInfo di = drives[i];
                        try
                        {
                            if (di.DriveType != DriveType.Fixed || !di.IsReady || di.TotalSize <= 0) continue;
                            double totalGb = di.TotalSize / (1024.0 * 1024.0 * 1024.0);
                            double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                            double usedGb = Math.Max(0.0, totalGb - freeGb);
                            int usedPct = Math.Max(0, Math.Min(100, (int)Math.Round(usedGb * 100.0 / totalGb)));
                            string letter = (di.Name ?? "").TrimEnd('\\');
                            string label = "";
                            try { label = di.VolumeLabel ?? ""; } catch { }
                            list.Add(new LogicalDriveSample
                            {
                                Letter = letter,
                                Label = label,
                                TotalGb = Math.Round(totalGb, 1),
                                FreeGb = Math.Round(freeGb, 1),
                                UsedGb = Math.Round(usedGb, 1),
                                UsedPct = usedPct,
                                IsLowSpace = (usedPct >= 90 && freeGb < 15.0)
                            });
                        }
                        catch { }
                    }
                }
                catch { }

                if (list.Count > 0) _cachedDrives = list;
                return _cachedDrives;
            }
        }

        private static readonly object _diskPerfLock = new object();
        private static int[] _activeDriveIndices;
        private static DateTime _lastDriveScanUtc = DateTime.MinValue;
        private static readonly byte[] _diskPerfBuf = new byte[128];

        /// <summary>
        /// 按物理盘编号分别读取内核 64 位单调累计读写字节（IOCTL_DISK_PERFORMANCE），
        /// 供 Per-Disk 差值记账与实时吞吐同源使用，避免热插拔引起总和回绕误记。
        /// 缓存有效物理盘索引（30 秒重扫）以消除每 2 秒 28 次无效 CreateFileW。
        /// </summary>
        public static Dictionary<int, DiskByteTotals> ReadPhysicalDiskPerDriveBytes()
        {
            Dictionary<int, DiskByteTotals> result = new Dictionary<int, DiskByteTotals>();
            lock (_diskPerfLock)
            {
                DateTime now = DateTime.UtcNow;
                bool fullScan = (_activeDriveIndices == null || (now - _lastDriveScanUtc).TotalSeconds >= 30.0);
                List<int> found = fullScan ? new List<int>(4) : null;
                int count = fullScan ? MaxPhysicalDrives : _activeDriveIndices.Length;

                for (int i = 0; i < count; i++)
                {
                    int idx = fullScan ? i : _activeDriveIndices[i];
                    IntPtr h = OpenPhysicalDrive(idx, 0);
                    if (!IsValidHandle(h)) h = OpenPhysicalDrive(idx, GENERIC_READ);
                    if (!IsValidHandle(h)) continue;
                    if (fullScan) found.Add(idx);
                    try
                    {
                        uint ret;
                        if (DeviceIoControl(h, IOCTL_DISK_PERFORMANCE, null, 0, _diskPerfBuf, _diskPerfBuf.Length, out ret, IntPtr.Zero) && ret >= 16)
                        {
                            long rb = BitConverter.ToInt64(_diskPerfBuf, 0);
                            long wb = BitConverter.ToInt64(_diskPerfBuf, 8);
                            if (rb >= 0 && wb >= 0)
                            {
                                DiskByteTotals dt;
                                dt.ReadBytes = rb;
                                dt.WriteBytes = wb;
                                result[idx] = dt;
                            }
                        }
                    }
                    catch { }
                    finally { CloseHandle(h); }
                }

                if (fullScan)
                {
                    _activeDriveIndices = found.ToArray();
                    _lastDriveScanUtc = now;
                }
            }
            return result;
        }

        /// <summary>读取全部物理盘累计读写总字节（兼容旧调用）。</summary>
        public static bool ReadPhysicalDiskTotalBytes(out long totalReadBytes, out long totalWriteBytes)
        {
            totalReadBytes = 0;
            totalWriteBytes = 0;
            Dictionary<int, DiskByteTotals> map = ReadPhysicalDiskPerDriveBytes();
            if (map.Count == 0) return false;
            foreach (KeyValuePair<int, DiskByteTotals> kv in map)
            {
                totalReadBytes += kv.Value.ReadBytes;
                totalWriteBytes += kv.Value.WriteBytes;
            }
            return true;
        }

        /// <summary>
        /// 读取全部物理盘 SMART（5 分钟缓存；L1 NVMe -> L2 ATA SMART -> L3 ATA Pass-Through -> L4 Windows 原生字段级补齐）。
        /// </summary>
        public static List<PhysicalDiskSmartSample> ReadPhysicalDiskSmart(bool forceRefresh)
        {
            lock (_smartLock)
            {
                DateTime now = DateTime.UtcNow;
                if (!forceRefresh && _cachedSmarts.Count > 0 && (now - _lastSmartUtc).TotalSeconds < 300.0)
                    return _cachedSmarts;

                _lastSmartUtc = now;
                List<PhysicalDiskSmartSample> list = new List<PhysicalDiskSmartSample>();

                for (int idx = 0; idx < MaxPhysicalDrives; idx++)
                {
                    // ATA Pass-Through / SMART_RCV_DRIVE_DATA 需要 GENERIC_READ | GENERIC_WRITE，失败时逐级降权打开
                    IntPtr h = OpenPhysicalDrive(idx, GENERIC_READ | GENERIC_WRITE);
                    bool hasRw = IsValidHandle(h);
                    if (!hasRw)
                    {
                        h = OpenPhysicalDrive(idx, GENERIC_READ);
                        if (!IsValidHandle(h)) h = OpenPhysicalDrive(idx, 0);
                    }
                    if (!IsValidHandle(h)) continue;

                    try
                    {
                        string model;
                        byte busType;
                        QueryStorageDeviceDescriptor(h, out model, out busType);

                        PhysicalDiskSmartSample sample = new PhysicalDiskSmartSample
                        {
                            DriveIndex = idx,
                            Model = string.IsNullOrEmpty(model) ? ("磁盘 " + idx) : model,
                            CapacityGb = QueryDiskCapacityGb(h),
                            TempC = -1,
                            HealthPct = -1,
                            DataReadGb = -1.0,
                            DataWrittenGb = -1.0,
                            PowerOnHours = -1,
                            SourceTag = ""
                        };

                        // L1: NVMe 原生 Health Info Log Page (0x02)
                        if (TryQueryNvmeHealthLog(h, sample))
                        {
                            sample.IsNvme = true;
                            sample.SmartValid = true;
                            sample.SourceTag = "NVMe-IOCTL";
                        }
                        else if (hasRw)
                        {
                            // L2: SATA 直连 SMART_RCV_DRIVE_DATA (0x0007C088)
                            byte[] smartTable;
                            if (TryQueryAtaSmartRcvData(h, idx, out smartTable))
                            {
                                if (ParseAtaSmartTable(smartTable, 0, sample))
                                {
                                    sample.SmartValid = true;
                                    sample.SourceTag = "ATA-SMART";
                                }
                            }
                            // L3: SATA 直连 IOCTL_ATA_PASS_THROUGH (0x0004D02C)
                            if (NeedsHardwareEnrichment(sample) && TryQueryAtaPassThrough(h, out smartTable))
                            {
                                if (ParseAtaSmartTable(smartTable, 0, sample))
                                {
                                    sample.SmartValid = true;
                                    AppendTag(sample, "ATA-PT");
                                }
                            }
                        }

                        // 若温度仍缺失，直接用当前句柄查 Windows 存储温度属性（免二次开句柄）
                        if (sample.TempC <= 0)
                        {
                            int tc = QueryStorageTemperature(h);
                            if (tc > 0 && tc < 120) sample.TempC = tc;
                        }

                        list.Add(sample);
                    }
                    catch { }
                    finally { CloseHandle(h); }
                }

                // L4a: MSFT_StorageReliabilityCounter（字段级补齐，不再因 SmartValid 短路）
                if (AnyNeedsEnrichment(list) || list.Count == 0)
                {
                    EnrichFromStorageWmi(list);
                }

                // L4b: root\wmi FailurePredictData（严格通过 Win32_DiskDrive.PNPDeviceID 精确匹配，彻底杜绝 _0 错配）
                if (AnyNeedsEnrichment(list))
                {
                    EnrichFromFailurePredictData(list);
                }

                // 针对已知固件不输出 0xF1 的型号（如东芝/铠侠 TR200 群联 S11），按容量标称 TBW 与剩余健康度诚实推算
                ApplyVendorTbwEstimation(list);

                // 最终兜底：仅当所有硬件 SMART 与 TBW 估算均不可用时，才用系统性能计数器补齐并标记 DataFromHost
                EnrichFromDiskPerformance(list);

                if (list.Count > 0) _cachedSmarts = list;
                return CloneSmarts(_cachedSmarts);
            }
        }

        private static bool NeedsHardwareEnrichment(PhysicalDiskSmartSample s)
        {
            if (s == null) return false;
            return s.TempC <= 0 || s.HealthPct < 0 || s.DataWrittenGb < 0 || s.PowerOnHours < 0;
        }

        private static bool AnyNeedsEnrichment(List<PhysicalDiskSmartSample> list)
        {
            for (int i = 0; i < list.Count; i++)
                if (NeedsHardwareEnrichment(list[i])) return true;
            return false;
        }

        private static void AppendTag(PhysicalDiskSmartSample s, string tag)
        {
            if (string.IsNullOrEmpty(tag)) return;
            if (string.IsNullOrEmpty(s.SourceTag)) s.SourceTag = tag;
            else if (s.SourceTag.IndexOf(tag, StringComparison.Ordinal) < 0) s.SourceTag = s.SourceTag + "+" + tag;
        }

        private static List<PhysicalDiskSmartSample> CloneSmarts(List<PhysicalDiskSmartSample> src)
        {
            List<PhysicalDiskSmartSample> copy = new List<PhysicalDiskSmartSample>(src.Count);
            for (int i = 0; i < src.Count; i++)
            {
                PhysicalDiskSmartSample s = src[i];
                copy.Add(new PhysicalDiskSmartSample
                {
                    DriveIndex = s.DriveIndex,
                    Model = s.Model,
                    IsNvme = s.IsNvme,
                    SmartValid = s.SmartValid,
                    TempC = s.TempC,
                    HealthPct = s.HealthPct,
                    DataReadGb = s.DataReadGb,
                    DataWrittenGb = s.DataWrittenGb,
                    PowerOnHours = s.PowerOnHours,
                    CriticalWarning = s.CriticalWarning,
                    DataFromHost = s.DataFromHost,
                    WriteEstimatedFromTbw = s.WriteEstimatedFromTbw,
                    CapacityGb = s.CapacityGb,
                    TbwEstimatedGb = s.TbwEstimatedGb,
                    RatedTbwTb = s.RatedTbwTb,
                    SourceTag = s.SourceTag,
                    RawWriteDebug = s.RawWriteDebug
                });
            }
            return copy;
        }

        private static double QueryDiskCapacityGb(IntPtr hDevice)
        {
            try
            {
                byte[] outBuf = new byte[16];
                uint ret;
                if (DeviceIoControl(hDevice, IOCTL_DISK_GET_LENGTH_INFO, null, 0, outBuf, outBuf.Length, out ret, IntPtr.Zero) && ret >= 8)
                {
                    long bytes = BitConverter.ToInt64(outBuf, 0);
                    if (bytes > 0) return Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1);
                }
            }
            catch { }
            return 0.0;
        }

        private static void QueryStorageDeviceDescriptor(IntPtr hDevice, out string model, out byte busType)
        {
            model = "";
            busType = 0;
            try
            {
                byte[] query = new byte[12];
                BitConverter.GetBytes(StorageDeviceProperty).CopyTo(query, 0);
                BitConverter.GetBytes(PropertyStandardQuery).CopyTo(query, 4);
                byte[] buf = new byte[1024];
                uint ret;
                if (!DeviceIoControl(hDevice, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, buf, buf.Length, out ret, IntPtr.Zero) || ret < 36)
                    return;

                busType = buf[28]; // STORAGE_DEVICE_DESCRIPTOR.BusType
                string vendor = ReadAsciiZ(buf, BitConverter.ToUInt32(buf, 12), ret);
                string prod = ReadAsciiZ(buf, BitConverter.ToUInt32(buf, 16), ret);
                if (!string.IsNullOrEmpty(prod))
                {
                    if (!string.IsNullOrEmpty(vendor) && prod.IndexOf(vendor, StringComparison.OrdinalIgnoreCase) < 0)
                        model = (vendor + " " + prod).Trim();
                    else
                        model = prod;
                }
            }
            catch { }
        }

        private static string ReadAsciiZ(byte[] buf, uint offset, uint limit)
        {
            if (offset == 0 || offset >= limit) return "";
            int end = (int)offset;
            while (end < limit && buf[end] != 0) end++;
            if (end <= (int)offset) return "";
            return Encoding.ASCII.GetString(buf, (int)offset, end - (int)offset).Trim();
        }

        /// <summary>L1: Windows 原生 NVMe Health Info Log Page (0x02)。</summary>
        private static bool TryQueryNvmeHealthLog(IntPtr hDevice, PhysicalDiskSmartSample target)
        {
            try
            {
                const int headerOffset = 8;
                const int protoDataSize = 40;
                const int logLen = 512;
                byte[] buf = new byte[headerOffset + protoDataSize + logLen];

                BitConverter.GetBytes(StorageAdapterProtocolSpecificProperty).CopyTo(buf, 0);
                BitConverter.GetBytes(PropertyStandardQuery).CopyTo(buf, 4);

                BitConverter.GetBytes(ProtocolTypeNvme).CopyTo(buf, headerOffset + 0);
                BitConverter.GetBytes(NVMeDataTypeLogPage).CopyTo(buf, headerOffset + 4);
                BitConverter.GetBytes(NVMeLogPageHealthInfo).CopyTo(buf, headerOffset + 8);
                BitConverter.GetBytes(0).CopyTo(buf, headerOffset + 12);
                BitConverter.GetBytes(protoDataSize).CopyTo(buf, headerOffset + 16);
                BitConverter.GetBytes(logLen).CopyTo(buf, headerOffset + 20);

                uint ret;
                if (!DeviceIoControl(hDevice, IOCTL_STORAGE_QUERY_PROPERTY, buf, buf.Length, buf, buf.Length, out ret, IntPtr.Zero))
                    return false;

                int dataOff = headerOffset + BitConverter.ToInt32(buf, headerOffset + 16);
                int dataLen = BitConverter.ToInt32(buf, headerOffset + 20);
                if (dataOff < headerOffset + protoDataSize || dataLen < 160 || dataOff + 160 > ret)
                    return false;

                byte crit = buf[dataOff + 0];
                ushort tempK = BitConverter.ToUInt16(buf, dataOff + 1);
                byte pctUsed = buf[dataOff + 5];
                ulong duReadLo = BitConverter.ToUInt64(buf, dataOff + 32);
                ulong duWriteLo = BitConverter.ToUInt64(buf, dataOff + 48);
                ulong pohLo = BitConverter.ToUInt64(buf, dataOff + 128);

                int tempC = (tempK >= 220 && tempK <= 420) ? (tempK - 273) : -1;
                int health = Math.Max(0, Math.Min(100, 100 - pctUsed));

                const double bytesPerUnit = 512000.0;
                const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
                double readGb = (duReadLo * bytesPerUnit) / bytesPerGb;
                double writeGb = (duWriteLo * bytesPerUnit) / bytesPerGb;

                target.CriticalWarning = crit;
                target.TempC = tempC;
                target.HealthPct = health;
                target.DataReadGb = Math.Round(readGb, 1);
                target.DataWrittenGb = Math.Round(writeGb, 1);
                target.PowerOnHours = (pohLo <= (ulong)long.MaxValue) ? (long)pohLo : -1;
                return true;
            }
            catch { return false; }
        }

        /// <summary>L2: 直连 SMART_RCV_DRIVE_DATA (0x0007C088) 读取 512 字节 ATA SMART 表。</summary>
        private static bool TryQueryAtaSmartRcvData(IntPtr hDevice, int driveIndex, out byte[] smart512)
        {
            smart512 = null;
            try
            {
                // SENDCMDINPARAMS (Pack=1, 32 bytes header):
                // [0..3] cBufferSize=512
                // [4..11] IDEREGS: Features=0xD0, SectorCount=1, SectorNumber=1, CylLow=0x4F, CylHigh=0xC2, DriveHead=0xA0, Command=0xB0, Reserved=0
                // [12] bDriveNumber
                byte[] inBuf = new byte[32];
                BitConverter.GetBytes(512u).CopyTo(inBuf, 0);
                inBuf[4] = SMART_READ_DATA;
                inBuf[5] = 1;
                inBuf[6] = 1;
                inBuf[7] = SMART_CYL_LOW;
                inBuf[8] = SMART_CYL_HIGH;
                inBuf[9] = 0xA0;
                inBuf[10] = ATA_SMART_CMD;
                inBuf[12] = (byte)(driveIndex & 0xFF);

                // SENDCMDOUTPARAMS (Pack=1): cBufferSize(4) + DRIVERSTATUS(12) + bBuffer(512) = 528 bytes
                byte[] outBuf = new byte[528];
                uint ret;
                if (!DeviceIoControl(hDevice, SMART_RCV_DRIVE_DATA, inBuf, inBuf.Length, outBuf, outBuf.Length, out ret, IntPtr.Zero))
                    return false;
                if (ret < 16 + 362) return false;
                if (outBuf[4] != 0) return false; // DRIVERSTATUS.bDriverError != 0

                smart512 = new byte[512];
                int copyLen = Math.Min(512, (int)ret - 16);
                Buffer.BlockCopy(outBuf, 16, smart512, 0, copyLen);
                return true;
            }
            catch { return false; }
        }

        /// <summary>L3: 直连 IOCTL_ATA_PASS_THROUGH (0x0004D02C) 发送 ATA SMART READ DATA。</summary>
        private static bool TryQueryAtaPassThrough(IntPtr hDevice, out byte[] smart512)
        {
            smart512 = null;
            try
            {
                int hdrSize = Marshal.SizeOf(typeof(ATA_PASS_THROUGH_EX));
                int totalSize = hdrSize + 512;
                byte[] buf = new byte[totalSize];

                ATA_PASS_THROUGH_EX apt = new ATA_PASS_THROUGH_EX();
                apt.Length = (ushort)hdrSize;
                apt.AtaFlags = ATA_FLAGS_DATA_IN;
                apt.DataTransferLength = 512;
                apt.TimeOutValue = 5;
                apt.DataBufferOffset = new IntPtr(hdrSize);
                // CurrentTaskFile 8 bytes (LE packed into ulong):
                // [0]=Features(0xD0), [1]=Count(1), [2]=LbaLow(1), [3]=CylLow(0x4F), [4]=CylHigh(0xC2), [5]=Dev(0xA0), [6]=Cmd(0xB0), [7]=0
                apt.CurrentTaskFile =
                    ((ulong)SMART_READ_DATA) |
                    ((ulong)1 << 8) |
                    ((ulong)1 << 16) |
                    ((ulong)SMART_CYL_LOW << 24) |
                    ((ulong)SMART_CYL_HIGH << 32) |
                    ((ulong)0xA0 << 40) |
                    ((ulong)ATA_SMART_CMD << 48);

                IntPtr ptr = Marshal.AllocHGlobal(hdrSize);
                try
                {
                    Marshal.StructureToPtr(apt, ptr, false);
                    Marshal.Copy(ptr, buf, 0, hdrSize);
                }
                finally { Marshal.FreeHGlobal(ptr); }

                uint ret;
                if (!DeviceIoControl(hDevice, IOCTL_ATA_PASS_THROUGH, buf, buf.Length, buf, buf.Length, out ret, IntPtr.Zero))
                    return false;
                if (ret < (uint)(hdrSize + 362)) return false;

                smart512 = new byte[512];
                int copyLen = Math.Min(512, (int)ret - hdrSize);
                Buffer.BlockCopy(buf, hdrSize, smart512, 0, copyLen);
                return true;
            }
            catch { return false; }
        }

        private enum AtaWriteUnitKind
        {
            Lba512B = 0,
            Units32MiB = 1,
            Units1GiB = 2
        }

        /// <summary>
        /// 参考 CrystalDiskInfo / DiskInfoToolkit 的主流 SATA SSD 0xF1/0xF2 单位识别表。
        /// </summary>
        private static AtaWriteUnitKind ResolveAtaWriteUnit(string model)
        {
            string m = (model ?? "").ToUpperInvariant();
            // Toshiba / Kioxia SATA SSD (TR200 / Q300 / OCZ / Exceria SATA) 使用 32 MiB 单位
            if (m.Contains("TR200") || m.Contains("TOSHIBA") || m.Contains("KIOXIA") || m.Contains("OCZ"))
                return AtaWriteUnitKind.Units32MiB;
            // Intel SATA SSD (530/535/540s/545s/S3500/S4500 等) 0xE1/0xF1 使用 32 MiB 单位
            if (m.Contains("INTEL") && (m.Contains("SSDSC") || m.Contains("SSDSA") || m.Contains("SSD")))
                return AtaWriteUnitKind.Units32MiB;
            // Silicon Motion / ADATA / Transcend / TeamGroup 等常见 SMI 2258/2259 SATA SSD 使用 32 MiB 单位
            if (m.Contains("ADATA") || m.Contains("SU650") || m.Contains("SU800") || m.Contains("SMI") || m.Contains("TRANSCEND"))
                return AtaWriteUnitKind.Units32MiB;
            // Kingston / SandForce / 部分 Phison SATA SSD (SA400/A400/UV400/UV500/KC600) 多用 1 GiB 单位
            if (m.Contains("KINGSTON") || m.Contains("SA400") || m.Contains("SUV400") || m.Contains("SUV500") || m.Contains("SHSS"))
                return AtaWriteUnitKind.Units1GiB;
            // 默认标准 ATA (Samsung 850/860/870, WD Blue/Green, SanDisk, Crucial, Seagate 等)：512B LBA
            return AtaWriteUnitKind.Lba512B;
        }

        private static double ConvertAtaUnitsToGb(ulong raw48, AtaWriteUnitKind unit, out string unitLabel)
        {
            if (unit == AtaWriteUnitKind.Units32MiB)
            {
                unitLabel = "32MiB";
                return (raw48 * 32.0) / 1024.0;
            }
            if (unit == AtaWriteUnitKind.Units1GiB)
            {
                unitLabel = "1GiB";
                return (double)raw48;
            }
            unitLabel = "512B";
            return (raw48 * 512.0) / (1024.0 * 1024.0 * 1024.0);
        }

        /// <summary>
        /// 解析 512 字节 ATA SMART 表（字段级补齐，仅填充仍缺失的字段，完整读取 48-bit 原始值）。
        /// </summary>
        private static bool ParseAtaSmartTable(byte[] data, int tableBaseOffset, PhysicalDiskSmartSample s)
        {
            if (data == null || data.Length < tableBaseOffset + 362) return false;

            int tempC2 = -1, tempBE = -1;
            int hE7 = -1, hCA = -1, hB1 = -1, hE9 = -1, hA9 = -1, hAD = -1;
            ulong rawF1 = 0, rawF2 = 0, rawF6 = 0, rawE1 = 0;
            bool hasF1 = false, hasF2 = false, hasF6 = false, hasE1 = false;
            long poh = -1;
            bool anyAttr = false;

            for (int i = 0; i < 30; i++)
            {
                int o = tableBaseOffset + 2 + i * 12;
                byte id = data[o];
                if (id == 0 || id == 0xFF) continue;
                anyAttr = true;

                byte current = data[o + 3];
                ulong raw48 =
                    ((ulong)data[o + 5]) |
                    ((ulong)data[o + 6] << 8) |
                    ((ulong)data[o + 7] << 16) |
                    ((ulong)data[o + 8] << 24) |
                    ((ulong)data[o + 9] << 32) |
                    ((ulong)data[o + 10] << 40);

                switch (id)
                {
                    case 0x05: // Reallocated Sectors Count
                    case 0xC4: // Reallocation Event Count
                    case 0xC5: // Current Pending Sector Count
                        if ((raw48 & 0xFFFFFFFFUL) > 0)
                            s.CriticalWarning |= 0x04;
                        break;
                    case 0x09: // Power-On Hours (通常低 32 位为小时数)
                        ulong pohVal = raw48 & 0xFFFFFFFFUL;
                        if (pohVal < 1000000UL) poh = (long)pohVal;
                        break;
                    case 0xC2: // Temperature Celsius
                        int t1 = (int)(raw48 & 0xFF);
                        if (t1 > 0 && t1 < 120) tempC2 = t1;
                        break;
                    case 0xBE: // Airflow Temperature
                        int t2 = (int)(raw48 & 0xFF);
                        if (t2 > 0 && t2 < 120) tempBE = t2;
                        break;
                    case 0xE7: // SSD Life Left
                        if (current <= 100) hE7 = current;
                        break;
                    case 0xCA: // Crucial/Micron Percent Lifetime Remaining
                        if (current <= 100) hCA = current;
                        else if (raw48 <= 100) hCA = 100 - (int)raw48;
                        break;
                    case 0xB1: // Samsung Wear Leveling Count
                        if (current >= 1 && current <= 100) hB1 = current;
                        break;
                    case 0xE9: // Intel/WD/SanDisk Media Wearout Indicator
                        if (current >= 1 && current <= 100) hE9 = current;
                        break;
                    case 0xA9: // Realtek/YMTC/Phison Remaining Life
                        if (current <= 100) hA9 = current;
                        break;
                    case 0xAD: // Wear Leveling / Erase Count (东芝 TR200: 100..200 => 0..100%)
                        if (current >= 100 && current <= 200) hAD = Math.Min(100, current - 100);
                        else if (current >= 1 && current < 100) hAD = current;
                        break;
                    case 0xF1: // Total LBAs / Host Writes
                        rawF1 = raw48;
                        hasF1 = true;
                        break;
                    case 0xF2: // Total LBAs / Host Reads
                        rawF2 = raw48;
                        hasF2 = true;
                        break;
                    case 0xF6: // Crucial/Micron Total Host Sector Writes (512B)
                        rawF6 = raw48;
                        hasF6 = true;
                        break;
                    case 0xE1: // Intel Host Writes (32 MiB)
                        rawE1 = raw48;
                        hasE1 = true;
                        break;
                }
            }

            if (!anyAttr) return false;

            bool filled = false;
            if (s.TempC <= 0)
            {
                int tc = (tempC2 > 0) ? tempC2 : tempBE;
                if (tc > 0) { s.TempC = tc; filled = true; }
            }
            if (s.PowerOnHours < 0 && poh >= 0)
            {
                s.PowerOnHours = poh;
                filled = true;
            }
            if (s.HealthPct < 0)
            {
                int h = (hE7 >= 0) ? hE7
                      : (hCA >= 0) ? hCA
                      : (hB1 >= 0) ? hB1
                      : (hE9 >= 0) ? hE9
                      : (hAD >= 0) ? hAD
                      : hA9;
                if (h >= 0) { s.HealthPct = h; filled = true; }
            }

            AtaWriteUnitKind unit = ResolveAtaWriteUnit(s.Model);
            string mUpper = (s.Model ?? "").ToUpperInvariant();
            bool isCrucial = mUpper.Contains("CRUCIAL") || mUpper.Contains("MICRON") || mUpper.Contains("CT");

            if (s.DataWrittenGb < 0)
            {
                if (isCrucial && hasF6 && rawF6 > 0)
                {
                    double gb = (rawF6 * 512.0) / (1024.0 * 1024.0 * 1024.0);
                    if (gb >= 0.0 && gb < 50000000.0)
                    {
                        s.DataWrittenGb = Math.Round(gb, 1);
                        s.RawWriteDebug = string.Format("0xF6=0x{0:X}(512B)", rawF6);
                        filled = true;
                    }
                }
                else if (hasF1 && rawF1 > 0)
                {
                    string uLbl;
                    double gb = ConvertAtaUnitsToGb(rawF1, unit, out uLbl);
                    if (gb >= 0.0 && gb < 50000000.0)
                    {
                        s.DataWrittenGb = Math.Round(gb, 1);
                        s.RawWriteDebug = string.Format("0xF1=0x{0:X}({1})", rawF1, uLbl);
                        filled = true;
                    }
                }
                else if (hasE1 && rawE1 > 0)
                {
                    double gb = (rawE1 * 32.0) / 1024.0;
                    if (gb >= 0.0 && gb < 50000000.0)
                    {
                        s.DataWrittenGb = Math.Round(gb, 1);
                        s.RawWriteDebug = string.Format("0xE1=0x{0:X}(32MiB)", rawE1);
                        filled = true;
                    }
                }
            }

            if (s.DataReadGb < 0 && hasF2 && rawF2 > 0)
            {
                string uLbl;
                double gb = ConvertAtaUnitsToGb(rawF2, unit, out uLbl);
                if (gb >= 0.0 && gb < 50000000.0)
                {
                    s.DataReadGb = Math.Round(gb, 1);
                    filled = true;
                }
            }

            return filled;
        }

        private static int QueryStorageTemperature(IntPtr hDevice)
        {
            try
            {
                byte[] query = new byte[12];
                BitConverter.GetBytes(StorageDeviceTemperatureProperty).CopyTo(query, 0);
                byte[] buf = new byte[1024];
                uint ret;
                if (!DeviceIoControl(hDevice, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, buf, buf.Length, out ret, IntPtr.Zero) || ret < 40)
                    return -1;
                int infoCount = BitConverter.ToUInt16(buf, 12);
                if (infoCount <= 0) return -1;
                short tc = BitConverter.ToInt16(buf, 26);
                return (tc > 0 && tc < 120) ? tc : -1;
            }
            catch { return -1; }
        }

        private static void EnrichFromStorageWmi(List<PhysicalDiskSmartSample> list)
        {
            try
            {
                ManagementScope scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();

                using (ManagementObjectSearcher ps = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, FriendlyName FROM MSFT_PhysicalDisk")))
                using (ManagementObjectCollection pc = ps.Get())
                {
                    foreach (ManagementBaseObject mo in pc)
                    {
                        using (mo)
                        {
                            string devId = Convert.ToString(mo["DeviceId"] ?? "").Trim();
                            string name = Convert.ToString(mo["FriendlyName"] ?? "").Trim();
                            int idx;
                            if (!int.TryParse(devId, out idx)) continue;
                            PhysicalDiskSmartSample existing = FindByIndex(list, idx);
                            if (existing == null)
                            {
                                list.Add(new PhysicalDiskSmartSample
                                {
                                    DriveIndex = idx,
                                    Model = string.IsNullOrEmpty(name) ? ("磁盘 " + idx) : name,
                                    TempC = -1,
                                    HealthPct = -1,
                                    DataReadGb = -1.0,
                                    DataWrittenGb = -1.0,
                                    PowerOnHours = -1,
                                    SourceTag = ""
                                });
                            }
                            else if (!string.IsNullOrEmpty(name) && existing.Model.StartsWith("磁盘 "))
                            {
                                existing.Model = name;
                            }
                        }
                    }
                }

                using (ManagementObjectSearcher rs = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, Temperature, Wear, PowerOnHours FROM MSFT_StorageReliabilityCounter")))
                using (ManagementObjectCollection rc = rs.Get())
                {
                    foreach (ManagementBaseObject mo in rc)
                    {
                        using (mo)
                        {
                            string devId = Convert.ToString(mo["DeviceId"] ?? "").Trim();
                            int idx;
                            if (!int.TryParse(devId, out idx)) continue;
                            PhysicalDiskSmartSample s = FindByIndex(list, idx);
                            if (s == null) continue;

                            bool gotAny = false;
                            object tObj = mo["Temperature"];
                            if (s.TempC <= 0 && tObj != null)
                            {
                                int tc = Convert.ToInt32(tObj);
                                if (tc > 0 && tc < 120) { s.TempC = tc; gotAny = true; }
                            }
                            object wObj = mo["Wear"];
                            if (s.HealthPct < 0 && wObj != null)
                            {
                                int wear = Convert.ToInt32(wObj);
                                if (wear >= 0 && wear <= 100) { s.HealthPct = 100 - wear; gotAny = true; }
                            }
                            object pObj = mo["PowerOnHours"];
                            if (s.PowerOnHours < 0 && pObj != null)
                            {
                                long poh = Convert.ToInt64(pObj);
                                if (poh >= 0) { s.PowerOnHours = poh; gotAny = true; }
                            }
                            if (gotAny)
                            {
                                s.SmartValid = true;
                                AppendTag(s, "StorageWMI");
                            }
                        }
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// L4b: 通过 Win32_DiskDrive.PNPDeviceID 精确建立 PhysicalDriveIndex 映射，再字段级补齐 FailurePredictData。
        /// 彻底修复之前截取 InstanceName 末尾 "_0" 导致所有 SATA 盘错配到 PhysicalDrive0 的缺陷。
        /// </summary>
        private static void EnrichFromFailurePredictData(List<PhysicalDiskSmartSample> list)
        {
            if (list.Count == 0) return;
            try
            {
                Dictionary<string, int> pnpToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    using (ManagementObjectSearcher sDrive = new ManagementObjectSearcher(@"\\.\root\cimv2", "SELECT Index, PNPDeviceID FROM Win32_DiskDrive"))
                    using (ManagementObjectCollection cDrive = sDrive.Get())
                    {
                        foreach (ManagementBaseObject mo in cDrive)
                        {
                            using (mo)
                            {
                                if (mo["Index"] == null) continue;
                                int idx = Convert.ToInt32(mo["Index"]);
                                string pnp = Convert.ToString(mo["PNPDeviceID"] ?? "").Trim();
                                if (!string.IsNullOrEmpty(pnp)) pnpToIndex[pnp] = idx;
                            }
                        }
                    }
                }
                catch { }

                ManagementScope scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using (ManagementObjectSearcher ds = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData")))
                using (ManagementObjectCollection dc = ds.Get())
                {
                    foreach (ManagementBaseObject mo in dc)
                    {
                        using (mo)
                        {
                            string inst = Convert.ToString(mo["InstanceName"] ?? "").Trim();
                            byte[] data = mo["VendorSpecific"] as byte[];
                            if (data == null || data.Length < 362) continue;

                            PhysicalDiskSmartSample s = MatchSampleByPnpInstance(list, pnpToIndex, inst);
                            if (s == null || !NeedsHardwareEnrichment(s)) continue;

                            if (ParseAtaSmartTable(data, 0, s))
                            {
                                s.SmartValid = true;
                                AppendTag(s, "WMI-SMART");
                            }
                        }
                    }
                }
            }
            catch { }
        }

        private static PhysicalDiskSmartSample MatchSampleByPnpInstance(
            List<PhysicalDiskSmartSample> list,
            Dictionary<string, int> pnpToIndex,
            string inst)
        {
            if (string.IsNullOrEmpty(inst)) return null;
            // 去掉 WMI 末尾的 "_0" 实例后缀，与 Win32_DiskDrive.PNPDeviceID 精确比对
            string norm = inst;
            int lastUs = norm.LastIndexOf('_');
            if (lastUs > 0) norm = norm.Substring(0, lastUs);

            int matchedIdx;
            if (pnpToIndex.TryGetValue(norm, out matchedIdx))
                return FindByIndex(list, matchedIdx);

            foreach (KeyValuePair<string, int> kv in pnpToIndex)
            {
                if (inst.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase) ||
                    kv.Key.StartsWith(norm, StringComparison.OrdinalIgnoreCase))
                {
                    return FindByIndex(list, kv.Value);
                }
            }

            // 最后退化到型号子串匹配（仅作无 PNP 映射时兜底）
            for (int i = 0; i < list.Count; i++)
            {
                string model = (list[i].Model ?? "").Trim();
                if (model.Length >= 4 && inst.IndexOf(model.Replace(' ', '_'), StringComparison.OrdinalIgnoreCase) >= 0)
                    return list[i];
            }
            return null;
        }

        /// <summary>
        /// 针对东芝/铠侠 TR200（群联 PS3111-S11 / TC58NC1010GSB 定制固件）：
        /// 固件本身不输出 0xF1/0xF2，但健康度百分比按官方 TBW 标尺线性递减（240GB=60TBW, 480GB=120TBW, 960GB=240TBW）。
        /// </summary>
        private static void ApplyVendorTbwEstimation(List<PhysicalDiskSmartSample> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                PhysicalDiskSmartSample s = list[i];
                if (s == null || s.HealthPct < 0 || s.HealthPct > 100) continue;
                string m = (s.Model ?? "").ToUpperInvariant();
                if (!m.Contains("TR200")) continue;

                // 根据实际二进制容量（240G≈223GiB, 480G≈447GiB, 960G≈894GiB）匹配官方 TBW 档位
                int ratedTbw;
                if (s.CapacityGb > 0 && s.CapacityGb < 340.0) ratedTbw = 60;
                else if (s.CapacityGb >= 340.0 && s.CapacityGb < 680.0) ratedTbw = 120;
                else if (s.CapacityGb >= 680.0) ratedTbw = 240;
                else ratedTbw = 120;

                double usedPct = Math.Max(0, 100 - s.HealthPct);
                double estimatedGb = Math.Round((usedPct / 100.0) * ratedTbw * 1024.0, 1);
                s.RatedTbwTb = ratedTbw;
                s.TbwEstimatedGb = estimatedGb;

                // 若真实 0xF1 已读到，保留硬件值，同时保留估算值用于界面交叉核对
                if (s.DataWrittenGb >= 0) continue;

                s.DataWrittenGb = estimatedGb;
                s.WriteEstimatedFromTbw = true;
                s.SmartValid = true;
                s.RawWriteDebug = string.Format("TR200({0:F0}GB,{1}TBW,wear={2}%)", s.CapacityGb, ratedTbw, usedPct);
                AppendTag(s, "TBW-Est");
            }
        }

        private static void EnrichFromDiskPerformance(List<PhysicalDiskSmartSample> list)
        {
            Dictionary<int, DiskByteTotals> perf = null;
            for (int i = 0; i < list.Count; i++)
            {
                PhysicalDiskSmartSample s = list[i];
                if (s == null || s.WriteEstimatedFromTbw || s.DataWrittenGb >= 0) continue;
                if (perf == null) perf = ReadPhysicalDiskPerDriveBytes();
                DiskByteTotals dt;
                if (!perf.TryGetValue(s.DriveIndex, out dt)) continue;

                double gb = 1024.0 * 1024.0 * 1024.0;
                bool usedHost = false;
                if (s.DataReadGb < 0)
                {
                    s.DataReadGb = Math.Round(dt.ReadBytes / gb, 1);
                    usedHost = true;
                }
                if (s.DataWrittenGb < 0)
                {
                    s.DataWrittenGb = Math.Round(dt.WriteBytes / gb, 1);
                    usedHost = true;
                }
                if (usedHost)
                {
                    s.DataFromHost = true;
                    AppendTag(s, "HostPerf");
                }
            }
        }

        private static PhysicalDiskSmartSample FindByIndex(List<PhysicalDiskSmartSample> list, int idx)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i].DriveIndex == idx) return list[i];
            return null;
        }

        public static string FormatBytesAuto(double gb)
        {
            if (gb < 0.0) return "--";
            if (gb >= 1024.0) return string.Format("{0:F2} TB", gb / 1024.0);
            if (gb >= 100.0)  return string.Format("{0:F0} GB", gb);
            if (gb >= 1.0)    return string.Format("{0:F1} GB", gb);
            return string.Format("{0:F0} MB", gb * 1024.0);
        }

        public static string FormatBytesFromLong(long bytes)
        {
            if (bytes < 0) return "--";
            double mb = bytes / (1024.0 * 1024.0);
            if (mb >= 1024.0 * 1024.0) return string.Format("{0:F2} TB", mb / (1024.0 * 1024.0));
            if (mb >= 10240.0)         return string.Format("{0:F1} GB", mb / 1024.0);
            if (mb >= 1024.0)          return string.Format("{0:F2} GB", mb / 1024.0);
            if (mb >= 10.0)            return string.Format("{0:F0} MB", mb);
            if (mb >= 0.1)             return string.Format("{0:F1} MB", mb);
            return string.Format("{0:F0} KB", bytes / 1024.0);
        }
    }
}
