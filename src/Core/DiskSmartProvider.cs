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
        public bool DataFromHost;      // 读写累计来自系统性能计数器而非硬盘 SMART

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
    /// - 逻辑分区 30 秒缓存；
    /// - 物理盘 SMART 5 分钟缓存（0.3 ms/盘），避免高频唤醒磁盘或 WMI。
    /// </summary>
    internal static class DiskSmartProvider
    {
        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint IOCTL_DISK_PERFORMANCE = 0x00070020;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const int StorageDeviceTemperatureProperty = 52;

        private const int StorageDeviceProperty = 0;
        private const int StorageAdapterProtocolSpecificProperty = 49;
        private const int PropertyStandardQuery = 0;
        private const int ProtocolTypeNvme = 3;
        private const int NVMeDataTypeLogPage = 2;
        private const int NVMeLogPageHealthInfo = 0x02;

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

        /// <summary>枚举所有本地固定逻辑分区（30 秒缓存）。</summary>
        public static List<LogicalDriveSample> ReadLogicalDrives(bool forceRefresh)
        {
            lock (_driveLock)
            {
                DateTime now = DateTime.UtcNow;
                if (!forceRefresh && _cachedDrives.Count > 0 && (now - _lastDrivesUtc).TotalSeconds < 30.0)
                    return new List<LogicalDriveSample>(_cachedDrives);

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
                return new List<LogicalDriveSample>(_cachedDrives);
            }
        }

        /// <summary>
        /// 读取所有物理磁盘的内核 64 位单调累计读写字节（IOCTL_DISK_PERFORMANCE，零第三方驱动）。
        /// </summary>
        public static bool ReadPhysicalDiskTotalBytes(out long totalReadBytes, out long totalWriteBytes)
        {
            totalReadBytes = 0;
            totalWriteBytes = 0;
            bool anyOk = false;
            byte[] outBuf = new byte[128];

            for (int idx = 0; idx < 8; idx++)
            {
                IntPtr h = CreateFileW(
                    @"\\.\PhysicalDrive" + idx.ToString(),
                    0, // 元数据/性能查询无需写权限，普通或管理员句柄均可尝试
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero);
                if (h == IntPtr.Zero || h == INVALID_HANDLE)
                {
                    // 再尝试只读权限打开
                    h = CreateFileW(
                        @"\\.\PhysicalDrive" + idx.ToString(),
                        GENERIC_READ,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);
                }
                if (h == IntPtr.Zero || h == INVALID_HANDLE) continue;
                try
                {
                    uint ret;
                    if (DeviceIoControl(h, IOCTL_DISK_PERFORMANCE, null, 0, outBuf, outBuf.Length, out ret, IntPtr.Zero) && ret >= 16)
                    {
                        long rb = BitConverter.ToInt64(outBuf, 0);
                        long wb = BitConverter.ToInt64(outBuf, 8);
                        if (rb >= 0) totalReadBytes += rb;
                        if (wb >= 0) totalWriteBytes += wb;
                        anyOk = true;
                    }
                }
                catch { }
                finally { CloseHandle(h); }
            }
            return anyOk;
        }

        /// <summary>
        /// 读取全部物理盘 SMART（NVMe 原生 Health Log 优先，SATA/其他走 MSFT_StorageReliabilityCounter 兜底）。
        /// </summary>
        public static List<PhysicalDiskSmartSample> ReadPhysicalDiskSmart(bool forceRefresh)
        {
            lock (_smartLock)
            {
                DateTime now = DateTime.UtcNow;
                if (!forceRefresh && _cachedSmarts.Count > 0 && (now - _lastSmartUtc).TotalSeconds < 300.0)
                    return CloneSmarts(_cachedSmarts);

                _lastSmartUtc = now;
                List<PhysicalDiskSmartSample> list = new List<PhysicalDiskSmartSample>();

                for (int idx = 0; idx < 8; idx++)
                {
                    IntPtr h = CreateFileW(
                        @"\\.\PhysicalDrive" + idx.ToString(),
                        GENERIC_READ,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);
                    if (h == IntPtr.Zero || h == INVALID_HANDLE)
                    {
                        h = CreateFileW(
                            @"\\.\PhysicalDrive" + idx.ToString(),
                            0,
                            FILE_SHARE_READ | FILE_SHARE_WRITE,
                            IntPtr.Zero,
                            OPEN_EXISTING,
                            0,
                            IntPtr.Zero);
                    }
                    if (h == IntPtr.Zero || h == INVALID_HANDLE) continue;

                    try
                    {
                        string model = QueryStorageDeviceModel(h);
                        PhysicalDiskSmartSample sample = new PhysicalDiskSmartSample
                        {
                            DriveIndex = idx,
                            Model = string.IsNullOrEmpty(model) ? ("磁盘 " + idx) : model,
                            TempC = -1,
                            HealthPct = -1,
                            DataReadGb = -1.0,
                            DataWrittenGb = -1.0,
                            PowerOnHours = -1
                        };

                        if (TryQueryNvmeHealthLog(h, sample))
                        {
                            sample.IsNvme = true;
                            sample.SmartValid = true;
                        }
                        list.Add(sample);
                    }
                    catch { }
                    finally { CloseHandle(h); }
                }

                // 对未能通过 NVMe IOCTL 拿到数据的物理盘（SATA SSD/HDD 等），用 Windows 原生 Storage WMI 补齐
                bool needFallback = false;
                for (int i = 0; i < list.Count; i++)
                {
                    if (!list[i].SmartValid) { needFallback = true; break; }
                }
                if (needFallback || list.Count == 0)
                {
                    EnrichFromStorageWmi(list);
                }

                // SATA SSD/HDD 的完整 SMART 数据可能只出现在 root\wmi 的 FailurePredictData 中
                EnrichFromFailurePredictData(list);

                // 仍缺累计读写时，用物理盘性能计数器补齐（标记为系统累计，不冒充硬盘 SMART）
                EnrichFromDiskPerformance(list);

                // 仍未拿到盘温时，再走 Windows 存储温度属性；部分 SATA SSD 只能从这里拿到温度
                EnrichFromStorageTemperature(list);

                if (list.Count > 0) _cachedSmarts = list;
                return CloneSmarts(_cachedSmarts);
            }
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
                    DataFromHost = s.DataFromHost
                });
            }
            return copy;
        }

        private static string QueryStorageDeviceModel(IntPtr hDevice)
        {
            try
            {
                // STORAGE_PROPERTY_QUERY: PropertyId(4) + QueryType(4) + AdditionalParameters(4)
                byte[] query = new byte[12];
                BitConverter.GetBytes(StorageDeviceProperty).CopyTo(query, 0);
                BitConverter.GetBytes(PropertyStandardQuery).CopyTo(query, 4);
                byte[] buf = new byte[1024];
                uint ret;
                if (!DeviceIoControl(hDevice, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, buf, buf.Length, out ret, IntPtr.Zero) || ret < 36)
                    return "";

                // STORAGE_DEVICE_DESCRIPTOR: ProductIdOffset at offset 16 (uint)
                uint prodOff = BitConverter.ToUInt32(buf, 16);
                if (prodOff == 0 || prodOff >= ret) return "";
                int end = (int)prodOff;
                while (end < ret && buf[end] != 0) end++;
                if (end <= (int)prodOff) return "";
                return Encoding.ASCII.GetString(buf, (int)prodOff, end - (int)prodOff).Trim();
            }
            catch { return ""; }
        }

        /// <summary>
        /// 直调 Windows 10/11 原生 IOCTL_STORAGE_QUERY_PROPERTY 读取 NVMe Health Info Log Page (0x02)。
        /// 缓冲区布局：STORAGE_PROPERTY_QUERY(8) + STORAGE_PROTOCOL_SPECIFIC_DATA(40) + 512 字节 NVMe Log Page。
        /// </summary>
        private static bool TryQueryNvmeHealthLog(IntPtr hDevice, PhysicalDiskSmartSample target)
        {
            try
            {
                const int headerOffset = 8;      // PropertyId(4) + QueryType(4)
                const int protoDataSize = 40;    // sizeof(STORAGE_PROTOCOL_SPECIFIC_DATA)
                const int logLen = 512;
                int totalLen = headerOffset + protoDataSize + logLen;
                byte[] buf = new byte[totalLen];

                // STORAGE_PROPERTY_QUERY
                BitConverter.GetBytes(StorageAdapterProtocolSpecificProperty).CopyTo(buf, 0);
                BitConverter.GetBytes(PropertyStandardQuery).CopyTo(buf, 4);

                // STORAGE_PROTOCOL_SPECIFIC_DATA (at offset 8)
                BitConverter.GetBytes(ProtocolTypeNvme).CopyTo(buf, headerOffset + 0);       // ProtocolType
                BitConverter.GetBytes(NVMeDataTypeLogPage).CopyTo(buf, headerOffset + 4);    // DataType
                BitConverter.GetBytes(NVMeLogPageHealthInfo).CopyTo(buf, headerOffset + 8);  // ProtocolDataRequestValue = 0x02
                BitConverter.GetBytes(0).CopyTo(buf, headerOffset + 12);                     // ProtocolDataRequestSubValue
                BitConverter.GetBytes(protoDataSize).CopyTo(buf, headerOffset + 16);         // ProtocolDataOffset (from start of STORAGE_PROTOCOL_SPECIFIC_DATA)
                BitConverter.GetBytes(logLen).CopyTo(buf, headerOffset + 20);                // ProtocolDataLength

                uint ret;
                if (!DeviceIoControl(hDevice, IOCTL_STORAGE_QUERY_PROPERTY, buf, buf.Length, buf, buf.Length, out ret, IntPtr.Zero))
                    return false;

                // 输出结构体：STORAGE_PROTOCOL_DATA_DESCRIPTOR = Version(4) + Size(4) + STORAGE_PROTOCOL_SPECIFIC_DATA(40) + LogData(512)
                int dataOff = headerOffset + BitConverter.ToInt32(buf, headerOffset + 16);
                int dataLen = BitConverter.ToInt32(buf, headerOffset + 20);
                if (dataOff < headerOffset + protoDataSize || dataLen < 160 || dataOff + 160 > ret)
                    return false;

                // NVMe Spec 1.4 SMART / Health Information Log (Log Identifier 0x02):
                // [0]     Critical Warning (1 byte)
                // [1..2]  Composite Temperature (Kelvin, uint16 LE)
                // [5]     Percentage Used (0..255, 1 byte)
                // [32..47] Data Units Read (128-bit LE, unit = 1000 * 512 bytes = 512,000 bytes)
                // [48..63] Data Units Written (128-bit LE, unit = 512,000 bytes)
                // [128..143] Power On Hours (128-bit LE)
                byte crit = buf[dataOff + 0];
                ushort tempK = BitConverter.ToUInt16(buf, dataOff + 1);
                byte pctUsed = buf[dataOff + 5];
                ulong duReadLo = BitConverter.ToUInt64(buf, dataOff + 32);
                ulong duWriteLo = BitConverter.ToUInt64(buf, dataOff + 48);
                ulong pohLo = BitConverter.ToUInt64(buf, dataOff + 128);

                int tempC = (tempK >= 220 && tempK <= 420) ? (tempK - 273) : -1;
                int health = Math.Max(0, Math.Min(100, 100 - pctUsed));

                // 1 Data Unit = 512,000 bytes; 转换为 GiB (1024^3)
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

        private static void EnrichFromStorageWmi(List<PhysicalDiskSmartSample> list)
        {
            try
            {
                ManagementScope scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();

                Dictionary<string, int> deviceIdToIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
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
                            deviceIdToIndex[devId] = idx;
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
                                    PowerOnHours = -1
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
                            if (s == null || s.SmartValid) continue;

                            bool gotAny = false;
                            object tObj = mo["Temperature"];
                            if (tObj != null)
                            {
                                int tc = Convert.ToInt32(tObj);
                                if (tc > 0 && tc < 120) { s.TempC = tc; gotAny = true; }
                            }
                            object wObj = mo["Wear"];
                            if (wObj != null)
                            {
                                int wear = Convert.ToInt32(wObj);
                                if (wear >= 0 && wear <= 100) { s.HealthPct = 100 - wear; gotAny = true; }
                            }
                            object pObj = mo["PowerOnHours"];
                            if (pObj != null)
                            {
                                long poh = Convert.ToInt64(pObj);
                                if (poh >= 0) { s.PowerOnHours = poh; gotAny = true; }
                            }
                            if (gotAny) s.SmartValid = true;
                        }
                    }
                }
            }
            catch { }
        }

        private static void EnrichFromFailurePredictData(List<PhysicalDiskSmartSample> list)
        {
            try
            {
                ManagementScope scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                if (list.Count == 0) return;
                using (ManagementObjectSearcher ds = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName, VendorSpecific FROM MSStorageDriver_FailurePredictData")))
                using (ManagementObjectCollection dc = ds.Get())
                {
                    foreach (ManagementBaseObject mo in dc)
                    {
                        using (mo)
                        {
                            string inst = Convert.ToString(mo["InstanceName"] ?? "");
                            byte[] data = mo["VendorSpecific"] as byte[];
                            if (data == null || data.Length < 362) continue;
                            PhysicalDiskSmartSample s = FindByInstance(list, inst);
                            if (s == null || s.SmartValid) continue;

                            bool gotAny = false;
                            for (int i = 0; i < 30; i++)
                            {
                                int o = 2 + i * 12;
                                int id = data[o];
                                if (id == 0 || id == 255) continue;
                                if (id == 0xC2)
                                {
                                    int tc = data[o + 5];
                                    if (tc > 0 && tc < 120) { s.TempC = tc; gotAny = true; }
                                }
                                else if (id == 0x09)
                                {
                                    long poh = (long)data[o + 5] | ((long)data[o + 6] << 8) | ((long)data[o + 7] << 16) | ((long)data[o + 8] << 24);
                                    if (poh >= 0) { s.PowerOnHours = poh; gotAny = true; }
                                }
                                else if (id == 0xE7)
                                {
                                    int life = data[o + 3];
                                    if (life >= 0 && life <= 100) { s.HealthPct = life; gotAny = true; }
                                }
                                else if (id == 0xAD)
                                {
                                    // 东芝/铠侠 SATA SSD 用 0xAD 的归一化擦除计数表示寿命：100=0%，200=100%
                                    int eraseVal = data[o + 3];
                                    if (eraseVal >= 100 && eraseVal <= 200) { s.HealthPct = Math.Min(100, eraseVal - 100); gotAny = true; }
                                }
                                else if (id == 0xF1 || id == 0xF2)
                                {
                                    ulong units = (ulong)data[o + 5] | ((ulong)data[o + 6] << 8) | ((ulong)data[o + 7] << 16) | ((ulong)data[o + 8] << 24);
                                    // 东芝 TR200 的 0xF1/0xF2 原始值以 32 MB 为单位
                                    double gb = (units * 32.0) / 1024.0;
                                    if (id == 0xF1) s.DataWrittenGb = Math.Round(gb, 1);
                                    else s.DataReadGb = Math.Round(gb, 1);
                                    gotAny = true;
                                }
                            }
                            if (gotAny) s.SmartValid = true;
                        }
                    }
                }
            }
            catch { }
        }

        private static PhysicalDiskSmartSample FindByInstance(List<PhysicalDiskSmartSample> list, string inst)
        {
            int p = inst.LastIndexOf('_');
            int idx;
            if (p >= 0 && int.TryParse(inst.Substring(p + 1), out idx))
            {
                PhysicalDiskSmartSample byIndex = FindByIndex(list, idx);
                if (byIndex != null) return byIndex;
            }
            for (int i = 0; i < list.Count; i++)
            {
                string model = list[i].Model ?? "";
                if (model.Length > 0 && inst.IndexOf(model, StringComparison.OrdinalIgnoreCase) >= 0) return list[i];
            }
            return null;
        }

        private static void EnrichFromDiskPerformance(List<PhysicalDiskSmartSample> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                PhysicalDiskSmartSample s = list[i];
                if (s == null || s.DataReadGb >= 0 || s.DataWrittenGb >= 0) continue;
                try
                {
                    IntPtr h = CreateFileW(
                        @"\\.\PhysicalDrive" + s.DriveIndex.ToString(),
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);
                    if (h == IntPtr.Zero || h == INVALID_HANDLE) continue;
                    try
                    {
                        byte[] outBuf = new byte[128];
                        uint ret;
                        if (!DeviceIoControl(h, IOCTL_DISK_PERFORMANCE, null, 0, outBuf, outBuf.Length, out ret, IntPtr.Zero) || ret < 16)
                            continue;
                        long rb = BitConverter.ToInt64(outBuf, 0);
                        long wb = BitConverter.ToInt64(outBuf, 8);
                        if (rb < 0 || wb < 0) continue;
                        double gb = 1024.0 * 1024.0 * 1024.0;
                        s.DataReadGb = Math.Round(rb / gb, 1);
                        s.DataWrittenGb = Math.Round(wb / gb, 1);
                        s.DataFromHost = true;
                    }
                    finally { CloseHandle(h); }
                }
                catch { }
            }
        }

        private static void EnrichFromStorageTemperature(List<PhysicalDiskSmartSample> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                PhysicalDiskSmartSample s = list[i];
                if (s == null || s.TempC > 0) continue;
                try
                {
                    IntPtr h = CreateFileW(
                        @"\\.\PhysicalDrive" + s.DriveIndex.ToString(),
                        0,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        0,
                        IntPtr.Zero);
                    if (h == IntPtr.Zero || h == INVALID_HANDLE) continue;
                    try
                    {
                        byte[] query = new byte[12];
                        BitConverter.GetBytes(StorageDeviceTemperatureProperty).CopyTo(query, 0);
                        byte[] buf = new byte[1024];
                        uint ret;
                        bool okT = DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, query, query.Length, buf, buf.Length, out ret, IntPtr.Zero);
                        if (!okT || ret < 40)
                            continue;
                        int infoCount = BitConverter.ToUInt16(buf, 12);
                        if (infoCount <= 0) continue;
                        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR 在 24 字节头之后是 TemperatureInfo；温度字段偏移 26
                        short tc = BitConverter.ToInt16(buf, 26);
                        if (tc > 0 && tc < 120) s.TempC = tc;
                    }
                    finally { CloseHandle(h); }
                }
                catch { }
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