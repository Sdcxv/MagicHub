using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace HwCharge
{
    internal interface IRing0Bus
    {
        bool IsAvailable { get; }
        string BackendName { get; }
        bool ReadIoPortByte(ushort port, out byte value);
        bool WriteIoPortByte(ushort port, byte value);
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
        private const string PawnModuleName = "IntelMSR.bin";
        private const uint OLS_DLL_NO_ERROR = 0;

        private static readonly object _staticLock = new object();
        private static WinRing0Bus _instance;

        private readonly object _syncRoot = new object();
        private readonly List<Action> _beforeShutdown = new List<Action>();
        private volatile bool _initialized;
        private volatile bool _available;
        private volatile bool _winringOk;
        private volatile bool _ioOk;
        private volatile bool _msrOk;
        private string _initError = "";
        private string _detail = "";
        private bool _processExitHooked;

        private IntPtr _inpoutHandle = new IntPtr(-1);
        private IntPtr _pawnHandle = IntPtr.Zero;
        private PawnExecFn _pawnExec;
        private PawnCloseFn _pawnClose;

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

        public string BackendName
        {
            get
            {
                EnsureInitialized();
                if (_winringOk) return "WinRing0x64";
                if (_ioOk && _msrOk) return "InpOut64+PawnIO";
                if (_ioOk) return "InpOut64";
                if (_msrOk) return "PawnIO";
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
                try
                {
                    if (IntPtr.Size != 8)
                    {
                        winringErr = "WinRing0x64 requires 64-bit process";
                        ioErr = winringErr;
                        msrErr = winringErr;
                    }
                    else
                    {
                        // 1) Legacy WinRing0x64 (full IO + MSR) when the driver files are supplied.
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
                            // 2) InpOut64 kernel driver (\\.\inpoutx64) for SuperIO IO ports.
                            IntPtr h = CreateFileW(InpOutDevice, GenericReadWrite, 0, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                            if (h != IntPtr.Zero && h != new IntPtr(-1))
                            {
                                _inpoutHandle = h;
                                _ioOk = true;
                            }
                            else
                            {
                                ioErr = "inpoutx64 unavailable";
                            }

                            // 3) PawnIO signed driver + official IntelMSR module for MSR access.
                            string pawnErr;
                            if (InitPawnIo(baseDir, out pawnErr))
                            {
                                _msrOk = true;
                            }
                            else
                            {
                                msrErr = "PawnIO " + pawnErr;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _initError = ex.Message ?? "Ring0 init error";
                }
                finally
                {
                    _available = _ioOk || _msrOk;
                    if (_available)
                    {
                        _initError = "";
                        List<string> parts = new List<string>();
                        parts.Add("IO=" + (_ioOk ? (_winringOk ? "WinRing0" : "InpOut64") : "unavailable(" + ioErr + ")"));
                        parts.Add("MSR=" + (_msrOk ? (_winringOk ? "WinRing0" : "PawnIO") : "unavailable(" + msrErr + ")"));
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

        private bool InitPawnIo(string baseDir, out string error)
        {
            error = "";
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

                PawnOpenFn open = (PawnOpenFn)Marshal.GetDelegateForFunctionPointer(pOpen, typeof(PawnOpenFn));
                PawnLoadFn load = (PawnLoadFn)Marshal.GetDelegateForFunctionPointer(pLoad, typeof(PawnLoadFn));
                _pawnExec = (PawnExecFn)Marshal.GetDelegateForFunctionPointer(pExec, typeof(PawnExecFn));
                _pawnClose = (PawnCloseFn)Marshal.GetDelegateForFunctionPointer(pClose, typeof(PawnCloseFn));

                string[] modCandidates = new string[]
                {
                    Path.Combine(baseDir, PawnModuleName),
                    Path.Combine(baseDir, "native", PawnModuleName),
                    Path.Combine(baseDir, "pawnio", PawnModuleName)
                };
                string modPath = null;
                for (int i = 0; i < modCandidates.Length; i++)
                {
                    if (File.Exists(modCandidates[i])) { modPath = modCandidates[i]; break; }
                }
                if (modPath == null)
                {
                    error = "module " + PawnModuleName + " missing";
                    return false;
                }

                IntPtr handle = IntPtr.Zero;
                int hr = open(out handle);
                if (hr != 0 || handle == IntPtr.Zero)
                {
                    error = string.Format("pawnio_open hr=0x{0:X8}", hr);
                    return false;
                }

                byte[] blob = File.ReadAllBytes(modPath);
                hr = load(handle, blob, new UIntPtr((uint)blob.Length));
                if (hr != 0)
                {
                    try { _pawnClose(handle); } catch { }
                    error = string.Format("pawnio_load hr=0x{0:X8}", hr);
                    return false;
                }

                _pawnHandle = handle;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private bool PawnReadMsr(uint index, out ulong value)
        {
            value = 0;
            if (_pawnHandle == IntPtr.Zero || _pawnExec == null) return false;
            try
            {
                ulong[] inBuf = new ulong[] { (ulong)index };
                ulong[] outBuf = new ulong[1];
                UIntPtr ret;
                int hr = _pawnExec(_pawnHandle, "ioctl_read_msr", inBuf, new UIntPtr(1), outBuf, new UIntPtr(1), out ret);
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
            if (_pawnHandle == IntPtr.Zero || _pawnExec == null) return false;
            try
            {
                ulong[] inBuf = new ulong[] { (ulong)index, value };
                ulong[] outBuf = new ulong[0];
                UIntPtr ret;
                int hr = _pawnExec(_pawnHandle, "ioctl_write_msr", inBuf, new UIntPtr(2), outBuf, new UIntPtr(0), out ret);
                return hr == 0;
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
                        if (_pawnHandle != IntPtr.Zero)
                        {
                            try { if (_pawnClose != null) _pawnClose(_pawnHandle); } catch { }
                            _pawnHandle = IntPtr.Zero;
                        }
                        if (_inpoutHandle != new IntPtr(-1) && _inpoutHandle != IntPtr.Zero)
                        {
                            try { CloseHandle(_inpoutHandle); } catch { }
                            _inpoutHandle = new IntPtr(-1);
                        }
                        _ioOk = false;
                        _msrOk = false;
                    }
                }
            }
        }

        public bool ReadIoPortByte(ushort port, out byte value)
        {
            value = 0;
            if (!IsAvailable) return false;
            try
            {
                if (_winringOk)
                {
                    value = NativeReadIoPortByte(port);
                    return true;
                }
                if (!_ioOk || _inpoutHandle == new IntPtr(-1)) return false;
                byte[] inBuf = new byte[] { (byte)(port & 0xFF), (byte)(port >> 8) };
                byte[] outBuf = new byte[1];
                int returned;
                bool ok = DeviceIoControl(_inpoutHandle, IoctlReadPortUchar, inBuf, 2, outBuf, 1, out returned, IntPtr.Zero);
                if (!ok) return false;
                value = outBuf[0];
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool WriteIoPortByte(ushort port, byte value)
        {
            if (!IsAvailable) return false;
            try
            {
                if (_winringOk)
                {
                    NativeWriteIoPortByte(port, value);
                    return true;
                }
                if (!_ioOk || _inpoutHandle == new IntPtr(-1)) return false;
                byte[] inBuf = new byte[] { (byte)(port & 0xFF), (byte)(port >> 8), value };
                int returned;
                return DeviceIoControl(_inpoutHandle, IoctlWritePortUchar, inBuf, 3, null, 0, out returned, IntPtr.Zero);
            }
            catch
            {
                return false;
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
