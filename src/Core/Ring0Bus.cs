using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace HwCharge
{
    internal interface IRing0Bus
    {
        bool IsAvailable { get; }
        string BackendName { get; }
        bool ReadIoPortByte(ushort port, out byte value);
        bool WriteIoPortByte(ushort port, byte value);
        bool ExecuteIsaTransaction(Func<bool> action, int timeoutMs);
        bool Rdmsr(uint index, out uint eax, out uint edx);
        bool Wrmsr(uint index, uint eax, uint edx);
        object SyncRoot { get; }
    }

    internal sealed class WinRing0Bus : IRing0Bus
    {
        private const string DllName = "WinRing0x64.dll";
        private const string SysName = "WinRing0x64.sys";
        private const string InpOutDevice = "\\\\.\\inpoutx64";
        private const uint GenericReadWrite = 0xC0000000u;
        private const uint OpenExisting = 3;
        private const uint IoctlReadPortUchar = 0x9C402004u;
        private const uint IoctlWritePortUchar = 0x9C402008u;

        private const string PawnMsrModuleName = "IntelMSR.bin";
        private const string PawnLpcModuleName = "LpcIO.bin";
        private const string PawnSmbusModuleName = "SmbusI801.bin";
        private const ulong SmbusI801Identity = 0x31303869UL; // 'i801'
        private const uint OLS_DLL_NO_ERROR = 0;

        private const string IsaBusMutexName = "Global\\Access_ISABUS.HTP.Method";
        private const string SmBusMutexName = "Global\\Access_SMBUS.HTP.Method";

        private static readonly object _staticLock = new object();
        private static WinRing0Bus _instance;

        private readonly object _syncRoot = new object();
        private readonly object _smbusLock = new object();
        private readonly List<Action> _beforeShutdown = new List<Action>();
        private volatile bool _initialized;
        private volatile bool _available;
        private volatile bool _winringOk;
        private volatile bool _ioOk;
        private volatile bool _lpcPawnOk;
        private volatile bool _msrOk;
        private volatile bool _smbusOk;
        private string _initError = "";
        private string _detail = "";
        private bool _processExitHooked;
        [ThreadStatic]
        private static int _isaTxDepth;

        private IntPtr _inpoutHandle = new IntPtr(-1);
        private IntPtr _pawnLib = IntPtr.Zero;
        private PawnOpenFn _pawnOpen;
        private PawnLoadFn _pawnLoad;
        private PawnExecFn _pawnExec;
        private PawnCloseFn _pawnClose;

        private IntPtr _pawnMsrHandle = IntPtr.Zero;
        private IntPtr _pawnLpcHandle = IntPtr.Zero;
        private IntPtr _pawnSmbusHandle = IntPtr.Zero;

        private Mutex _isaMutex;
        private Mutex _smbusMutex;

        private bool _dimmScanned;
        private readonly List<byte> _dimmAddrs = new List<byte>();

        [DllImport(DllName, CallingConvention = CallingConvention.Winapi, EntryPoint = "InitializeOls")]
        private static extern bool NativeInitializeOls();

        [DllImport(DllName, CallingConvention = CallingConvention.Winapi, EntryPoint = "DeinitializeOls")]
        private static extern void NativeDeinitializeOls();

        [DllImport(DllName, CallingConvention = CallingConvention.Winapi, EntryPoint = "GetDllStatus")]
        private static extern uint NativeGetDllStatus();

        [DllImport(DllName, CallingConvention = CallingConvention.Winapi, EntryPoint = "ReadIoPortByte")]
        private static extern byte NativeReadIoPortByte(ushort port);

        [DllImport(DllName, CallingConvention = CallingConvention.Winapi, EntryPoint = "WriteIoPortByte")]
        private static extern void NativeWriteIoPortByte(ushort port, byte value);

        [DllImport(DllName, CallingConvention = CallingConvention.Winapi, EntryPoint = "Rdmsr")]
        private static extern bool NativeRdmsr(uint index, out uint eax, out uint edx);

        [DllImport(DllName, CallingConvention = CallingConvention.Winapi, EntryPoint = "Wrmsr")]
        private static extern bool NativeWrmsr(uint index, uint eax, uint edx);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(IntPtr h, uint ioctl, byte[] inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr LoadLibrary(string path);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr h, string name);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PawnOpenFn(out IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PawnLoadFn(IntPtr handle, byte[] blob, UIntPtr size);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PawnExecFn(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name, ulong[] inBuf, UIntPtr inSize, ulong[] outBuf, UIntPtr outSize, out UIntPtr retSize);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PawnCloseFn(IntPtr handle);

        private WinRing0Bus()
        {
        }

        public static WinRing0Bus Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_staticLock)
                    {
                        if (_instance == null)
                        {
                            _instance = new WinRing0Bus();
                        }
                    }
                }
                return _instance;
            }
        }

        public bool IsAvailable
        {
            get
            {
                EnsureInitialized();
                return _available;
            }
        }

        public bool HasSmbus
        {
            get
            {
                EnsureInitialized();
                return _smbusOk;
            }
        }

        public string BackendName
        {
            get
            {
                EnsureInitialized();
                if (_winringOk) return "WinRing0x64";
                if (_lpcPawnOk && _msrOk) return "PawnIO";
                if (_ioOk && _msrOk) return "InpOut64+PawnIO";
                if (_lpcPawnOk) return "PawnIO-LpcIO";
                if (_ioOk) return "InpOut64";
                if (_msrOk) return "PawnIO";
                if (_smbusOk) return "PawnIO-SMBus";
                return "None";
            }
        }

        public string InitError
        {
            get
            {
                EnsureInitialized();
                return _initError;
            }
        }

        public string BackendDetail
        {
            get
            {
                EnsureInitialized();
                return _detail;
            }
        }

        public object SyncRoot
        {
            get { return _syncRoot; }
        }

        private static Mutex TryCreateGlobalMutex(string name)
        {
            try
            {
                bool createdNew;
                return new Mutex(false, name, out createdNew);
            }
            catch
            {
                try { return Mutex.OpenExisting(name); } catch { return null; }
            }
        }

        private static bool AcquireMutex(Mutex m, int timeoutMs)
        {
            if (m == null) return false;
            try { return m.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { return true; }
            catch { return false; }
        }

        private static void ReleaseMutexSafe(Mutex m)
        {
            if (m == null) return;
            try { m.ReleaseMutex(); } catch { }
        }

        private void EnsureInitialized()
        {
            if (_initialized) return;
            lock (_staticLock)
            {
                if (_initialized) return;
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string winringErr = "";
                string ioErr = "";
                string msrErr = "";
                string smbusErr = "";
                try
                {
                    _isaMutex = TryCreateGlobalMutex(IsaBusMutexName);
                    _smbusMutex = TryCreateGlobalMutex(SmBusMutexName);

                    if (IntPtr.Size != 8)
                    {
                        winringErr = "64-bit process required";
                        ioErr = winringErr;
                        msrErr = winringErr;
                    }
                    else
                    {
                        // 1) Legacy WinRing0x64 (full IO + MSR) when supplied locally.
                        string dllPath = Path.Combine(baseDir, DllName);
                        string sysPath = Path.Combine(baseDir, SysName);
                        if (File.Exists(dllPath) && File.Exists(sysPath))
                        {
                            try
                            {
                                if (NativeInitializeOls())
                                {
                                    uint status = NativeGetDllStatus();
                                    if (status == OLS_DLL_NO_ERROR)
                                    {
                                        _winringOk = true;
                                    }
                                    else
                                    {
                                        try { NativeDeinitializeOls(); } catch { }
                                        winringErr = string.Format("WinRing0 status={0}", status);
                                    }
                                }
                                else
                                {
                                    winringErr = "InitializeOls failed";
                                }
                            }
                            catch (Exception ex)
                            {
                                winringErr = ex.Message;
                            }
                        }
                        else
                        {
                            winringErr = "missing WinRing0x64.dll/sys";
                        }

                        if (_winringOk)
                        {
                            _ioOk = true;
                            _msrOk = true;
                        }
                        else
                        {
                            // 2) PawnIO official signed driver: LpcIO.bin (SuperIO IO) + IntelMSR.bin (MSR) + SmbusI801.bin (DIMM temp).
                            string pawnLibErr;
                            if (EnsurePawnIoLibLoaded(baseDir, out pawnLibErr))
                            {
                                string lpcErr;
                                if (InitPawnLpc(baseDir, out lpcErr))
                                {
                                    _lpcPawnOk = true;
                                    _ioOk = true;
                                }
                                else
                                {
                                    ioErr = "LpcIO " + lpcErr;
                                }

                                string mErr;
                                if (LoadPawnModule(baseDir, PawnMsrModuleName, out _pawnMsrHandle, out mErr))
                                {
                                    _msrOk = true;
                                }
                                else
                                {
                                    msrErr = "PawnIO " + mErr;
                                }

                                string sErr;
                                if (InitPawnSmbus(baseDir, out sErr))
                                {
                                    _smbusOk = true;
                                }
                                else
                                {
                                    smbusErr = sErr;
                                }
                            }
                            else
                            {
                                ioErr = "PawnIO " + pawnLibErr;
                                msrErr = "PawnIO " + pawnLibErr;
                            }

                            // 3) Fallback IO backend: InpOut64 (\\.\inpoutx64) when PawnIO LpcIO is unavailable.
                            if (!_ioOk)
                            {
                                IntPtr h = CreateFileW(InpOutDevice, GenericReadWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                                if (h != IntPtr.Zero && h != new IntPtr(-1))
                                {
                                    _inpoutHandle = h;
                                    _ioOk = true;
                                }
                                else if (string.IsNullOrEmpty(ioErr))
                                {
                                    ioErr = "inpoutx64 unavailable";
                                }
                            }
                        }

                        // Even when WinRing0 is active, optionally load SmbusI801 if PawnIO is installed.
                        if (_winringOk && !_smbusOk)
                        {
                            string dummyErr;
                            if (EnsurePawnIoLibLoaded(baseDir, out dummyErr) && InitPawnSmbus(baseDir, out dummyErr))
                                _smbusOk = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _initError = ex.Message ?? "Ring0 init error";
                }
                finally
                {
                    _available = _ioOk || _msrOk || _smbusOk;
                    if (_available)
                    {
                        _initError = "";
                        List<string> parts = new List<string>();
                        string ioSrc = _winringOk ? "WinRing0" : (_lpcPawnOk ? "PawnIO-LpcIO" : (_ioOk ? "InpOut64" : "unavailable(" + ioErr + ")"));
                        string msrSrc = _winringOk ? "WinRing0" : (_msrOk ? "PawnIO" : "unavailable(" + msrErr + ")");
                        parts.Add("IO=" + ioSrc);
                        parts.Add("MSR=" + msrSrc);
                        if (_smbusOk) parts.Add("SMBus=PawnIO-i801");
                        else if (!string.IsNullOrEmpty(smbusErr)) parts.Add("SMBus=off");
                        _detail = string.Join(" | ", parts.ToArray());
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(_initError))
                        {
                            List<string> errs = new List<string>();
                            if (!string.IsNullOrEmpty(winringErr)) errs.Add(winringErr);
                            if (!string.IsNullOrEmpty(ioErr)) errs.Add(ioErr);
                            if (!string.IsNullOrEmpty(msrErr)) errs.Add(msrErr);
                            _initError = string.Join("; ", errs.ToArray());
                        }
                        _detail = _initError;
                    }
                    if (_available && !_processExitHooked)
                    {
                        _processExitHooked = true;
                        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                    }
                    _initialized = true;
                }
            }
        }

        private bool EnsurePawnIoLibLoaded(string baseDir, out string error)
        {
            error = "";
            if (_pawnLib != IntPtr.Zero && _pawnOpen != null && _pawnLoad != null && _pawnExec != null && _pawnClose != null)
                return true;

            try
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string[] libCandidates = new string[]
                {
                    Path.Combine(baseDir, "PawnIOLib.dll"),
                    Path.Combine(baseDir, "native", "PawnIOLib.dll"),
                    Path.Combine(programFiles, "PawnIO", "PawnIOLib.dll"),
                    "PawnIOLib.dll"
                };
                IntPtr lib = IntPtr.Zero;
                for (int i = 0; i < libCandidates.Length && lib == IntPtr.Zero; i++)
                {
                    try
                    {
                        if (libCandidates[i] != "PawnIOLib.dll" && !File.Exists(libCandidates[i])) continue;
                        lib = LoadLibrary(libCandidates[i]);
                    }
                    catch { }
                }
                if (lib == IntPtr.Zero)
                {
                    error = "PawnIOLib.dll not found";
                    return false;
                }

                IntPtr pOpen = GetProcAddress(lib, "pawnio_open");
                IntPtr pLoad = GetProcAddress(lib, "pawnio_load");
                IntPtr pExec = GetProcAddress(lib, "pawnio_execute");
                IntPtr pClose = GetProcAddress(lib, "pawnio_close");
                if (pOpen == IntPtr.Zero || pLoad == IntPtr.Zero || pExec == IntPtr.Zero || pClose == IntPtr.Zero)
                {
                    error = "PawnIOLib exports missing";
                    return false;
                }

                _pawnLib = lib;
                _pawnOpen = (PawnOpenFn)Marshal.GetDelegateForFunctionPointer(pOpen, typeof(PawnOpenFn));
                _pawnLoad = (PawnLoadFn)Marshal.GetDelegateForFunctionPointer(pLoad, typeof(PawnLoadFn));
                _pawnExec = (PawnExecFn)Marshal.GetDelegateForFunctionPointer(pExec, typeof(PawnExecFn));
                _pawnClose = (PawnCloseFn)Marshal.GetDelegateForFunctionPointer(pClose, typeof(PawnCloseFn));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private bool LoadPawnModule(string baseDir, string moduleName, out IntPtr handle, out string error)
        {
            handle = IntPtr.Zero;
            error = "";
            try
            {
                string[] modCandidates = new string[]
                {
                    Path.Combine(baseDir, moduleName),
                    Path.Combine(baseDir, "native", moduleName),
                    Path.Combine(baseDir, "pawnio", moduleName)
                };
                string modPath = null;
                for (int i = 0; i < modCandidates.Length; i++)
                {
                    if (File.Exists(modCandidates[i])) { modPath = modCandidates[i]; break; }
                }
                if (modPath == null)
                {
                    error = "module " + moduleName + " missing";
                    return false;
                }

                IntPtr h = IntPtr.Zero;
                int hr = _pawnOpen(out h);
                if (hr != 0 || h == IntPtr.Zero)
                {
                    error = string.Format("pawnio_open hr=0x{0:X8}", hr);
                    return false;
                }

                byte[] blob = File.ReadAllBytes(modPath);
                hr = _pawnLoad(h, blob, new UIntPtr((uint)blob.Length));
                if (hr != 0)
                {
                    try { _pawnClose(h); } catch { }
                    error = string.Format("pawnio_load hr=0x{0:X8}", hr);
                    return false;
                }

                handle = h;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 加载 PawnIO 官方 LpcIO.bin 并执行 select_slot -> 0x87 x2 -> find_bars -> 0xAA，
        /// 将 SuperIO HWM 8 字节 BAR 窗口（如 0x0A20..0x0A27）登记入模块白名单。
        /// </summary>
        private bool InitPawnLpc(string baseDir, out string error)
        {
            IntPtr h;
            if (!LoadPawnModule(baseDir, PawnLpcModuleName, out h, out error)) return false;

            bool needLock = (_isaMutex != null);
            bool gotLock = needLock && AcquireMutex(_isaMutex, 150);
            if (needLock && !gotLock)
            {
                try { _pawnClose(h); } catch { }
                error = "ISA mutex timeout";
                return false;
            }
            try
            {
                bool found = TryBootstrapLpcSlot(h, 0, 0x2E) || TryBootstrapLpcSlot(h, 1, 0x4E);
                if (!found)
                {
                    // 即使当前机器无 Nuvoton SuperIO，仍保留 slot 0 句柄供只读探测
                    ulong[] slot0 = new ulong[] { 0 };
                    ulong[] emptyOut = new ulong[0];
                    UIntPtr ret;
                    _pawnExec(h, "ioctl_select_slot", slot0, new UIntPtr(1), emptyOut, new UIntPtr(0), out ret);
                }
                _pawnLpcHandle = h;
                return true;
            }
            catch (Exception ex)
            {
                try { _pawnClose(h); } catch { }
                error = ex.Message;
                return false;
            }
            finally
            {
                if (gotLock) ReleaseMutexSafe(_isaMutex);
            }
        }

        private bool TryBootstrapLpcSlot(IntPtr h, ulong slot, ushort cfgPort)
        {
            ulong[] emptyOut = new ulong[0];
            UIntPtr ret;
            if (_pawnExec(h, "ioctl_select_slot", new ulong[] { slot }, new UIntPtr(1), emptyOut, new UIntPtr(0), out ret) != 0)
                return false;

            // Nuvoton / Winbond 标准解锁键 0x87 x2
            _pawnExec(h, "ioctl_pio_outb", new ulong[] { cfgPort, 0x87 }, new UIntPtr(2), emptyOut, new UIntPtr(0), out ret);
            _pawnExec(h, "ioctl_pio_outb", new ulong[] { cfgPort, 0x87 }, new UIntPtr(2), emptyOut, new UIntPtr(0), out ret);

            int hrBars = _pawnExec(h, "ioctl_find_bars", new ulong[0], new UIntPtr(0), emptyOut, new UIntPtr(0), out ret);

            // 退出配置态 0xAA
            _pawnExec(h, "ioctl_pio_outb", new ulong[] { cfgPort, 0xAA }, new UIntPtr(2), emptyOut, new UIntPtr(0), out ret);
            return hrBars == 0;
        }

        private bool InitPawnSmbus(string baseDir, out string error)
        {
            IntPtr h;
            if (!LoadPawnModule(baseDir, PawnSmbusModuleName, out h, out error)) return false;

            try
            {
                ulong[] outBuf = new ulong[3];
                UIntPtr ret;
                int hr = _pawnExec(h, "ioctl_identity", new ulong[0], new UIntPtr(0), outBuf, new UIntPtr(3), out ret);
                if (hr != 0 || outBuf[0] != SmbusI801Identity)
                {
                    try { _pawnClose(h); } catch { }
                    error = string.Format("identity hr=0x{0:X8}", hr);
                    return false;
                }
                _pawnSmbusHandle = h;
                return true;
            }
            catch (Exception ex)
            {
                try { _pawnClose(h); } catch { }
                error = ex.Message;
                return false;
            }
        }

        private bool PawnReadMsr(uint index, out ulong value)
        {
            value = 0;
            if (_pawnMsrHandle == IntPtr.Zero || _pawnExec == null) return false;
            try
            {
                ulong[] inBuf = new ulong[] { (ulong)index };
                ulong[] outBuf = new ulong[1];
                UIntPtr ret;
                int hr = _pawnExec(_pawnMsrHandle, "ioctl_read_msr", inBuf, new UIntPtr(1), outBuf, new UIntPtr(1), out ret);
                if (hr != 0) return false;
                value = outBuf[0];
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool PawnWriteMsr(uint index, ulong value)
        {
            if (_pawnMsrHandle == IntPtr.Zero || _pawnExec == null) return false;
            try
            {
                ulong[] inBuf = new ulong[] { (ulong)index, value };
                ulong[] outBuf = new ulong[0];
                UIntPtr ret;
                int hr = _pawnExec(_pawnMsrHandle, "ioctl_write_msr", inBuf, new UIntPtr(2), outBuf, new UIntPtr(0), out ret);
                return hr == 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 通过 PawnIO SmbusI801.bin 读取 JC-42.4 内存温度传感器（0x18..0x1F，reg 0x05 WORD_DATA + swap16 13-bit 0.0625℃/LSB）。
        /// 首次扫描后缓存有效 DIMM 地址，后续仅轮询存在传感器的槽位，全程持 Global\Access_SMBUS.HTP.Method 互斥锁。
        /// </summary>
        public bool TryReadDimmMaxTempC(out int maxTempC, out string detail)
        {
            maxTempC = -1;
            detail = "";
            if (!HasSmbus || _pawnSmbusHandle == IntPtr.Zero || _pawnExec == null) return false;

            lock (_smbusLock)
            {
                bool needLock = (_smbusMutex != null);
                bool gotLock = needLock && AcquireMutex(_smbusMutex, 120);
                if (needLock && !gotLock) return false;
                try
                {
                    if (!_dimmScanned)
                    {
                        _dimmScanned = true;
                        _dimmAddrs.Clear();
                        for (byte addr = 0x18; addr <= 0x1F; addr++)
                        {
                            double t;
                            if (ReadJc42TempUnlocked(addr, out t))
                                _dimmAddrs.Add(addr);
                        }
                    }

                    if (_dimmAddrs.Count == 0) return false;

                    double best = -1.0;
                    List<string> parts = new List<string>(_dimmAddrs.Count);
                    for (int i = 0; i < _dimmAddrs.Count; i++)
                    {
                        byte addr = _dimmAddrs[i];
                        double t;
                        if (ReadJc42TempUnlocked(addr, out t))
                        {
                            if (t > best) best = t;
                            parts.Add(string.Format("0x{0:X2}={1:F1}C", addr, t));
                        }
                    }

                    if (best > 0.0)
                    {
                        maxTempC = (int)Math.Round(best);
                        detail = string.Join(", ", parts.ToArray());
                        return true;
                    }
                    return false;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    if (gotLock) ReleaseMutexSafe(_smbusMutex);
                }
            }
        }

        private bool ReadJc42TempUnlocked(byte addr, out double tempC)
        {
            tempC = -1.0;
            try
            {
                // ioctl_smbus_xfer: {addr, read=1, reg=0x05, protocol=3 (WORD_DATA)}
                ulong[] inBuf = new ulong[] { (ulong)addr, 1UL, 0x05UL, 3UL };
                ulong[] outBuf = new ulong[1];
                UIntPtr ret;
                int hr = _pawnExec(_pawnSmbusHandle, "ioctl_smbus_xfer", inBuf, new UIntPtr(4), outBuf, new UIntPtr(1), out ret);
                if (hr != 0) return false;

                ushort raw = (ushort)(outBuf[0] & 0xFFFFUL);
                // Linux jc42 i2c_smbus_read_word_swapped 字节序修正
                ushort swapped = (ushort)(((raw & 0xFF) << 8) | (raw >> 8));
                int v = swapped & 0x1FFF;
                if ((v & 0x1000) != 0) v -= 0x2000;
                double c = v * 0.0625;
                if (c < 10.0 || c > 110.0) return false;
                tempC = c;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void OnProcessExit(object sender, EventArgs e)
        {
            Shutdown();
        }

        public void RegisterBeforeShutdown(Action callback)
        {
            if (callback == null) return;
            lock (_staticLock)
            {
                if (!_beforeShutdown.Contains(callback))
                    _beforeShutdown.Add(callback);
            }
        }

        public void Shutdown()
        {
            List<Action> callbacks = null;
            lock (_staticLock)
            {
                if (!_available) return;
                if (_beforeShutdown.Count > 0)
                {
                    callbacks = new List<Action>(_beforeShutdown);
                    _beforeShutdown.Clear();
                }
            }

            if (callbacks != null)
            {
                for (int i = 0; i < callbacks.Count; i++)
                {
                    try { callbacks[i](); } catch { }
                }
            }

            lock (_staticLock)
            {
                lock (_syncRoot)
                {
                    if (_available)
                    {
                        _available = false;
                        if (_winringOk)
                        {
                            try { NativeDeinitializeOls(); } catch { }
                            _winringOk = false;
                        }
                        if (_pawnMsrHandle != IntPtr.Zero)
                        {
                            try { if (_pawnClose != null) _pawnClose(_pawnMsrHandle); } catch { }
                            _pawnMsrHandle = IntPtr.Zero;
                        }
                        if (_pawnLpcHandle != IntPtr.Zero)
                        {
                            try { if (_pawnClose != null) _pawnClose(_pawnLpcHandle); } catch { }
                            _pawnLpcHandle = IntPtr.Zero;
                        }
                        lock (_smbusLock)
                        {
                            if (_pawnSmbusHandle != IntPtr.Zero)
                            {
                                try { if (_pawnClose != null) _pawnClose(_pawnSmbusHandle); } catch { }
                                _pawnSmbusHandle = IntPtr.Zero;
                            }
                            _smbusOk = false;
                        }
                        if (_inpoutHandle != new IntPtr(-1) && _inpoutHandle != IntPtr.Zero)
                        {
                            try { CloseHandle(_inpoutHandle); } catch { }
                            _inpoutHandle = new IntPtr(-1);
                        }
                        _ioOk = false;
                        _lpcPawnOk = false;
                        _msrOk = false;
                    }
                }
            }
        }

        public bool ExecuteIsaTransaction(Func<bool> action, int timeoutMs)
        {
            if (action == null || !IsAvailable) return false;
            lock (_syncRoot)
            {
                bool acquired = false;
                if (_isaTxDepth == 0 && _isaMutex != null)
                {
                    acquired = AcquireMutex(_isaMutex, timeoutMs > 0 ? timeoutMs : 150);
                    if (!acquired) return false;
                }
                _isaTxDepth++;
                try
                {
                    return action();
                }
                finally
                {
                    _isaTxDepth--;
                    if (acquired) ReleaseMutexSafe(_isaMutex);
                }
            }
        }

        public bool ReadIoPortByte(ushort port, out byte value)
        {
            value = 0;
            if (!IsAvailable) return false;
            bool acquired = false;
            if (_isaTxDepth == 0 && _isaMutex != null)
            {
                acquired = AcquireMutex(_isaMutex, 100);
                if (!acquired) return false;
            }
            try
            {
                if (_winringOk)
                {
                    value = NativeReadIoPortByte(port);
                    return true;
                }
                if (_lpcPawnOk && _pawnLpcHandle != IntPtr.Zero && _pawnExec != null)
                {
                    ulong[] inBuf = new ulong[] { (ulong)port };
                    ulong[] outBuf = new ulong[1];
                    UIntPtr ret;
                    int hr = _pawnExec(_pawnLpcHandle, "ioctl_pio_inb", inBuf, new UIntPtr(1), outBuf, new UIntPtr(1), out ret);
                    if (hr != 0) return false;
                    value = (byte)(outBuf[0] & 0xFFUL);
                    return true;
                }
                if (!_ioOk || _inpoutHandle == new IntPtr(-1)) return false;
                byte[] inpIn = new byte[] { (byte)(port & 0xFF), (byte)(port >> 8) };
                byte[] inpOut = new byte[1];
                int returned;
                bool ok = DeviceIoControl(_inpoutHandle, IoctlReadPortUchar, inpIn, 2, inpOut, 1, out returned, IntPtr.Zero);
                if (!ok) return false;
                value = inpOut[0];
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (acquired) ReleaseMutexSafe(_isaMutex);
            }
        }

        public bool WriteIoPortByte(ushort port, byte value)
        {
            if (!IsAvailable) return false;
            bool acquired = false;
            if (_isaTxDepth == 0 && _isaMutex != null)
            {
                acquired = AcquireMutex(_isaMutex, 100);
                if (!acquired) return false;
            }
            try
            {
                if (_winringOk)
                {
                    NativeWriteIoPortByte(port, value);
                    return true;
                }
                if (_lpcPawnOk && _pawnLpcHandle != IntPtr.Zero && _pawnExec != null)
                {
                    ulong[] inBuf = new ulong[] { (ulong)port, (ulong)value };
                    ulong[] outBuf = new ulong[0];
                    UIntPtr ret;
                    int hr = _pawnExec(_pawnLpcHandle, "ioctl_pio_outb", inBuf, new UIntPtr(2), outBuf, new UIntPtr(0), out ret);
                    return hr == 0;
                }
                if (!_ioOk || _inpoutHandle == new IntPtr(-1)) return false;
                byte[] inpIn = new byte[] { (byte)(port & 0xFF), (byte)(port >> 8), value };
                int returned;
                return DeviceIoControl(_inpoutHandle, IoctlWritePortUchar, inpIn, 3, null, 0, out returned, IntPtr.Zero);
            }
            catch
            {
                return false;
            }
            finally
            {
                if (acquired) ReleaseMutexSafe(_isaMutex);
            }
        }

        public bool Rdmsr(uint index, out uint eax, out uint edx)
        {
            eax = 0;
            edx = 0;
            if (!IsAvailable) return false;
            try
            {
                if (_winringOk)
                {
                    return NativeRdmsr(index, out eax, out edx);
                }
                if (!_msrOk) return false;
                ulong v;
                if (!PawnReadMsr(index, out v)) return false;
                eax = (uint)(v & 0xFFFFFFFFUL);
                edx = (uint)(v >> 32);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool Wrmsr(uint index, uint eax, uint edx)
        {
            if (!IsAvailable) return false;
            try
            {
                if (_winringOk)
                {
                    return NativeWrmsr(index, eax, edx);
                }
                if (!_msrOk) return false;
                ulong v = ((ulong)edx << 32) | (ulong)eax;
                return PawnWriteMsr(index, v);
            }
            catch
            {
                return false;
            }
        }
    }
}
