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
        private const uint OLS_DLL_NO_ERROR = 0;

        private static readonly object _staticLock = new object();
        private static WinRing0Bus _instance;

        private readonly object _syncRoot = new object();
        private readonly List<Action> _beforeShutdown = new List<Action>();
        private volatile bool _initialized;
        private volatile bool _available;
        private string _initError = "";
        private bool _processExitHooked;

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
            get { return "WinRing0x64"; }
        }

        public string InitError
        {
            get
            {
                EnsureInitialized();
                return _initError;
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
                try
                {
                    if (IntPtr.Size != 8)
                    {
                        _available = false;
                        _initError = "WinRing0x64 requires 64-bit process";
                        _initialized = true;
                        return;
                    }

                    string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    string dllPath = Path.Combine(baseDir, DllName);
                    string sysPath = Path.Combine(baseDir, SysName);
                    if (!File.Exists(dllPath) || !File.Exists(sysPath))
                    {
                        _available = false;
                        _initError = "Missing WinRing0x64.dll or WinRing0x64.sys";
                        _initialized = true;
                        return;
                    }

                    bool ok = NativeInitializeOls();
                    if (!ok)
                    {
                        _available = false;
                        _initError = "InitializeOls failed, requires Administrator or HVCI disabled";
                        _initialized = true;
                        return;
                    }

                    uint status = NativeGetDllStatus();
                    if (status != OLS_DLL_NO_ERROR)
                    {
                        try { NativeDeinitializeOls(); } catch { }
                        _available = false;
                        _initError = string.Format("WinRing0 status={0}", status);
                        _initialized = true;
                        return;
                    }

                    _available = true;
                    _initError = "";
                    if (!_processExitHooked)
                    {
                        _processExitHooked = true;
                        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                    }
                }
                catch (Exception ex)
                {
                    _available = false;
                    _initError = ex.Message ?? "WinRing0 init error";
                }
                finally
                {
                    _initialized = true;
                }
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
                        try { NativeDeinitializeOls(); } catch { }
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
                value = NativeReadIoPortByte(port);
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
                NativeWriteIoPortByte(port, value);
                return true;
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
                return NativeRdmsr(index, out eax, out edx);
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
                return NativeWrmsr(index, eax, edx);
            }
            catch
            {
                return false;
            }
        }
    }
}
