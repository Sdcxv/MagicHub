using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Win32;

namespace HwCharge
{
    /// <summary>M600 ITE EC-V14.6 只读指纹结果。</summary>
    internal sealed class MorefineEcProbe
    {
        public bool BusOk;
        public string BusError = "";
        public bool ReadOk;
        public string ReadError = "";
        public int Mode = -1;
        public int DutyRaw = -1;
        public int DutyPct = -1;
        public int TempC = -1;
        public int Temp2C = -1;
        public int Tach = -1;
        public int Rpm = -1;
        public bool SwitchOk;
        public bool RpmOk;
        public bool SmuOk;
        public bool TempClose;
        public int SmuTctlC = -1;
        public bool GateOk;
        public string GateReason = "";

        public string Describe()
        {
            if (!BusOk)
                return "Ring0 不可用：" + (string.IsNullOrEmpty(BusError) ? "unknown" : BusError);
            if (!ReadOk)
                return "EC 读取失败：" + (string.IsNullOrEmpty(ReadError) ? "timeout" : ReadError);

            string smuText = SmuOk
                ? string.Format("SMU Tctl={0} C | EC 0x62={1} C | diff={2} C", SmuTctlC, TempC, Math.Abs(TempC - SmuTctlC))
                : "SMU Tctl unavailable";
            string gateText = GateOk ? "PASS, control allowed" : ("FAIL, read-only (" + GateReason + ")");
            return string.Format("EC 0x4A=0x{0:X2} | EC 0x4B=0x{1:X2} ({2}%) | EC 0x62={3} C | EC 0x72={4} C | tach=0x{5:X4} | {6} RPM | {7} | {8}",
                Mode, DutyRaw, DutyPct, TempC, Temp2C, Tach, Rpm, smuText, gateText);
        }
    }

    /// <summary>
    /// 魔方 M600（ITE EC-V14.6）风扇控制器。
    /// 写入前必须通过只读指纹：|EC[0x62] - SMU Tctl| &lt;= 15 C、RPM 属于 {0} 或 500..7000、EC[0x4A] 属于 {0,1}。
    /// 退出、未处理异常、休眠、温度 &gt;= 92 C 时写回 EC[0x4A] = 0x00，交还 EC 自动曲线。
    /// </summary>
    internal sealed class MorefineEcFanController : IFanController, IDisposable
    {
        private const string ChannelId = "ec/0x4a-0x4b";
        private const byte EcDataPort = 0x62;
        private const byte EcCmdPort = 0x66;
        private const byte EcCmdRead = 0x80;
        private const byte EcCmdWrite = 0x81;
        private const int TachBase = 2156250;
        private const int EmergencyTempC = 92;
        private const int EmergencyReleaseC = 88;
        private const int ResumeRevalidateDelayMs = 3000;
        private const double ReprobeIntervalSec = 30.0;

        private readonly IRing0Bus _bus;
        private readonly object _lock = new object();
        private bool _canRead;
        private bool _canControl;
        private bool _hasValidatedGate;
        private bool _weEnteredManual;
        private bool _disposed;
        private bool _eventsHooked;
        private bool _highTempLatched;
        private bool _wasActiveBeforeSuspend;
        private string _gateReason = "";
        private Timer _resumeTimer;
        private int _lastTempC = -1;
        private int _lastTemp2C = -1;
        private DateTime _lastProbeUtc = DateTime.MinValue;

        public MorefineEcFanController(IRing0Bus bus)
        {
            _bus = bus;

            // 先挂生命周期事件与总线退出前回调，确保退出时先写回 0x4A 再卸载驱动。
            HookLifecycleEvents();
            WinRing0Bus wrBus = _bus as WinRing0Bus;
            if (wrBus != null)
            {
                wrBus.RegisterBeforeShutdown(delegate { OnBeforeBusShutdown(); });
            }

            MorefineEcProbe p = Probe(_bus);
            ApplyProbe(p);
            if (p.BusOk && p.ReadOk && p.GateOk && p.Mode == 1)
            {
                // 仅当通过指纹门禁且上次遗留手动模式时才写回自动，避免误写非 M600 设备 EC。
                SafeWriteAuto(true);
            }
        }

        public string Name { get { return "MorefineEcFanController"; } }
        public int Priority { get { return 120; } }
        public bool CanRead { get { lock (_lock) { return _canRead; } } }
        public bool CanControl { get { lock (_lock) { return _canControl; } } }
        public string GateReason { get { lock (_lock) { return _gateReason; } } }
        public int LastTempC { get { lock (_lock) { return _lastTempC; } } }
        public int LastTemp2C { get { lock (_lock) { return _lastTemp2C; } } }

        public static MorefineEcProbe Probe(IRing0Bus bus)
        {
            MorefineEcProbe p = new MorefineEcProbe();
            if (bus == null)
            {
                p.BusError = "Ring0 bus missing";
                return p;
            }

            p.BusOk = bus.IsAvailable;
            if (!p.BusOk)
            {
                WinRing0Bus wr = bus as WinRing0Bus;
                p.BusError = (wr != null && !string.IsNullOrEmpty(wr.InitError)) ? wr.InitError : "WinRing0x64 unavailable";
                return p;
            }

            byte mode, duty, t1, t2, lo, hi;
            if (!EcRead(bus, 0x4A, out mode)) { p.ReadError = "EC 0x4A timeout"; return p; }
            if (!EcRead(bus, 0x4B, out duty)) { p.ReadError = "EC 0x4B timeout"; return p; }
            if (!EcRead(bus, 0x62, out t1)) { p.ReadError = "EC 0x62 timeout"; return p; }
            if (!EcRead(bus, 0x72, out t2)) { p.ReadError = "EC 0x72 timeout"; return p; }
            if (!EcRead(bus, 0x76, out lo)) { p.ReadError = "EC 0x76 timeout"; return p; }
            if (!EcRead(bus, 0x77, out hi)) { p.ReadError = "EC 0x77 timeout"; return p; }

            p.ReadOk = true;
            p.Mode = mode;
            p.DutyRaw = duty;
            p.DutyPct = (int)Math.Round(duty * 100.0 / 255.0);
            p.TempC = t1;
            p.Temp2C = t2;
            p.Tach = lo | (hi << 8);
            p.Rpm = p.Tach == 0 ? 0 : (TachBase / p.Tach);

            p.SwitchOk = (mode == 0 || mode == 1);
            p.RpmOk = (p.Rpm == 0) || (p.Rpm >= 500 && p.Rpm <= 7000);

            SmuLimits smu = SmuTuner.Read();
            p.SmuOk = smu != null && smu.Ok;
            if (p.SmuOk) p.SmuTctlC = (int)Math.Round(smu.TctlValue);
            p.TempClose = p.SmuOk && Math.Abs(p.TempC - p.SmuTctlC) <= 15;

            if (!p.SwitchOk) p.GateReason = string.Format("EC 0x4A=0x{0:X2} not in {{0,1}}", mode);
            else if (!p.SmuOk) p.GateReason = "SMU Tctl unavailable";
            else if (!p.TempClose) p.GateReason = string.Format("EC 0x62 vs SMU Tctl diff {0} C > 15 C", Math.Abs(p.TempC - p.SmuTctlC));
            else if (!p.RpmOk) p.GateReason = string.Format("RPM {0} not in {{0}} or 500..7000", p.Rpm);

            p.GateOk = p.SwitchOk && p.SmuOk && p.TempClose && p.RpmOk;
            return p;
        }

        private void ApplyProbe(MorefineEcProbe p)
        {
            lock (_lock)
            {
                _canRead = p.BusOk && p.ReadOk;
                _canControl = p.GateOk;
                if (p.GateOk) _hasValidatedGate = true;
                _gateReason = p.GateReason ?? "";
                _lastProbeUtc = DateTime.UtcNow;
                if (p.BusOk && p.ReadOk && p.TempC > 0 && p.TempC < 130) _lastTempC = p.TempC;
                if (p.BusOk && p.ReadOk && p.Temp2C > 0 && p.Temp2C < 130) _lastTemp2C = p.Temp2C;
            }
        }

        private bool ReadRaw(out byte mode, out byte duty, out byte tempC, out byte temp2C, out int rpm)
        {
            mode = 0; duty = 0; tempC = 0; temp2C = 0; rpm = -1;
            if (_bus == null || !_bus.IsAvailable) return false;

            byte lo, hi;
            if (!EcRead(_bus, 0x4A, out mode)) return false;
            if (!EcRead(_bus, 0x4B, out duty)) return false;
            if (!EcRead(_bus, 0x62, out tempC)) return false;
            if (!EcRead(_bus, 0x72, out temp2C)) return false;
            if (!EcRead(_bus, 0x76, out lo)) return false;
            if (!EcRead(_bus, 0x77, out hi)) return false;

            int tach = lo | (hi << 8);
            rpm = tach == 0 ? 0 : (TachBase / tach);
            return true;
        }

        public List<FanChannelSample> ReadFans()
        {
            List<FanChannelSample> list = new List<FanChannelSample>(1);
            lock (_lock)
            {
                if (_disposed)
                {
                    list.Add(new FanChannelSample(ChannelId, "系统风扇", -1, -1, false));
                    return list;
                }

                byte mode, duty, tempC, temp2C;
                int rpm;
                bool ok = ReadRaw(out mode, out duty, out tempC, out temp2C, out rpm);
                if (ok)
                {
                    _canRead = true;
                    if (tempC > 0 && tempC < 130) _lastTempC = tempC;
                    if (temp2C > 0 && temp2C < 130) _lastTemp2C = temp2C;
                    // 高温急停兜底：即便 FanCurveService 因占空比未变跳过 SetDuty，ReadFans 也在 >=92°C 时立刻交还 EC 自动曲线
                    if (tempC >= EmergencyTempC && (_weEnteredManual || (_hasValidatedGate && mode == 1)))
                    {
                        _highTempLatched = true;
                        SafeWriteAuto(true);
                    }
                }
                else if (_bus == null || !_bus.IsAvailable) _canRead = false;

                list.Add(new FanChannelSample(
                    ChannelId,
                    "系统风扇",
                    ok ? rpm : -1,
                    ok ? (int)Math.Round(duty * 100.0 / 255.0) : -1,
                    _canControl));
            }
            return list;
        }

        public bool SetDuty(string id, int pct)
        {
            if (!string.Equals(id, ChannelId, StringComparison.OrdinalIgnoreCase)) return false;

            lock (_lock)
            {
                if (_disposed || _bus == null) return false;

                // 常规 2 秒轮询复用最近 30 秒内通过的 SMU/转速完整指纹，同时每次写前复验 EC[0x4A] 切换位与 EC[0x62] 温度
                int curTempC = 0;
                bool needFullProbe = !_canControl
                    || _lastProbeUtc == DateTime.MinValue
                    || (DateTime.UtcNow - _lastProbeUtc).TotalSeconds >= ReprobeIntervalSec;

                if (!needFullProbe)
                {
                    if (!_bus.IsAvailable)
                    {
                        _canRead = false;
                        _canControl = false;
                        return false;
                    }
                    byte swNow, tNow;
                    if (!EcRead(_bus, 0x4A, out swNow) || !EcRead(_bus, 0x62, out tNow))
                    {
                        return false;
                    }
                    if (swNow != 0x00 && swNow != 0x01)
                    {
                        // 外部工具或固件改写了 0x4A，强制触发完整指纹复验
                        needFullProbe = true;
                    }
                    else
                    {
                        curTempC = tNow;
                        if (curTempC > 0 && curTempC < 130) _lastTempC = curTempC;
                    }
                }

                if (needFullProbe)
                {
                    MorefineEcProbe p = Probe(_bus);
                    if (!p.BusOk || !p.ReadOk)
                    {
                        _canRead = false;
                        _canControl = false;
                        _gateReason = p.BusOk ? p.ReadError : p.BusError;
                        return false;
                    }

                    ApplyProbe(p);
                    if (!p.GateOk)
                    {
                        if (_weEnteredManual) SafeWriteAuto(false);
                        return false;
                    }
                    curTempC = p.TempC;
                }

                if (curTempC >= EmergencyTempC)
                {
                    // 高温急停：交还 EC 自动曲线（EC 原厂 93 C -> 95%，95 C -> 100%）。
                    _highTempLatched = true;
                    SafeWriteAuto(false);
                    return false;
                }

                if (_highTempLatched)
                {
                    if (curTempC > EmergencyReleaseC)
                    {
                        SafeWriteAuto(false);
                        return false;
                    }
                    _highTempLatched = false;
                }

                int clamped = Math.Max(0, Math.Min(100, pct));
                int raw = (int)Math.Round(clamped * 255.0 / 100.0);
                if (raw < 0) raw = 0;
                if (raw > 255) raw = 255;

                bool prevManual = _weEnteredManual;
                _weEnteredManual = true;
                if (!EcWrite(_bus, 0x4A, 0x01))
                {
                    _weEnteredManual = prevManual;
                    _canControl = false;
                    return false;
                }
                if (!EcWrite(_bus, 0x4B, (byte)raw))
                {
                    SafeWriteAuto(false);
                    return false;
                }
                _wasActiveBeforeSuspend = true;
                return true;
            }
        }

        public bool RestoreAllAuto()
        {
            lock (_lock)
            {
                _highTempLatched = false;
                return SafeWriteAuto(false);
            }
        }

        private bool SafeWriteAuto(bool allowIfValidated)
        {
            if (!_weEnteredManual && !(allowIfValidated && _hasValidatedGate)) return true;
            if (_bus == null || !_bus.IsAvailable) return false;
            try
            {
                bool ok = EcWrite(_bus, 0x4A, 0x00);
                if (ok) _weEnteredManual = false;
                return ok;
            }
            catch { return false; }
        }

        private void OnBeforeBusShutdown()
        {
            lock (_lock)
            {
                if (_disposed) return;
                SafeWriteAuto(false);
            }
        }

        private void HookLifecycleEvents()
        {
            try
            {
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
                AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                SystemEvents.PowerModeChanged += OnPowerModeChanged;
                _eventsHooked = true;
            }
            catch { }
        }

        private void UnhookLifecycleEvents()
        {
            if (!_eventsHooked) return;
            _eventsHooked = false;
            try { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; } catch { }
            try { AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException; } catch { }
            try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        }

        private void OnProcessExit(object sender, EventArgs e)
        {
            lock (_lock)
            {
                if (_disposed) return;
                SafeWriteAuto(false);
            }
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            lock (_lock)
            {
                if (_disposed) return;
                SafeWriteAuto(false);
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                lock (_lock)
                {
                    if (_disposed) return;
                    _wasActiveBeforeSuspend = _wasActiveBeforeSuspend || _weEnteredManual;
                    _highTempLatched = false;
                    SafeWriteAuto(false);
                }
            }
            else if (e.Mode == PowerModes.Resume)
            {
                lock (_lock)
                {
                    if (_disposed || !_wasActiveBeforeSuspend) return;
                    if (_resumeTimer != null) { try { _resumeTimer.Dispose(); } catch { } _resumeTimer = null; }
                    _resumeTimer = new Timer(OnResumeTimer, null, ResumeRevalidateDelayMs, Timeout.Infinite);
                }
            }
        }

        private void OnResumeTimer(object state)
        {
            Timer t = Interlocked.Exchange(ref _resumeTimer, null);
            if (t != null) { try { t.Dispose(); } catch { } }
            lock (_lock)
            {
                if (_disposed) return;
                // 延迟 3 秒重新确认 EC 指纹；曲线状态由 FanCurveService 的恢复窗口重新下发。
                MorefineEcProbe p = Probe(_bus);
                ApplyProbe(p);
                if (!p.GateOk && _weEnteredManual) SafeWriteAuto(false);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _wasActiveBeforeSuspend = false;
                _highTempLatched = false;
                if (_resumeTimer != null) { try { _resumeTimer.Dispose(); } catch { } _resumeTimer = null; }
                UnhookLifecycleEvents();
                SafeWriteAuto(false);
            }
        }

        // ==================== ACPI EC 标准端口协议 ====================

        private static bool WaitIbfClear(IRing0Bus bus)
        {
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            int spins = 0;
            while (sw.ElapsedMilliseconds < 180)
            {
                byte status;
                if (!bus.ReadIoPortByte(EcCmdPort, out status)) return false;
                if ((status & 0x02) == 0) return true;
                spins++;
                if (spins < 32) Thread.SpinWait(200);
                else Thread.Sleep(1);
            }
            return false;
        }

        private static bool EcRead(IRing0Bus bus, byte register, out byte value)
        {
            value = 0;
            if (bus == null || !bus.IsAvailable) return false;
            lock (bus.SyncRoot)
            {
                if (!WaitIbfClear(bus)) return false;
                if (!bus.WriteIoPortByte(EcCmdPort, EcCmdRead)) return false;
                if (!WaitIbfClear(bus)) return false;
                if (!bus.WriteIoPortByte(EcDataPort, register)) return false;
                if (!WaitIbfClear(bus)) return false;

                // 实机 ITE EC-V14.6（BIOS SR500P03_P5C2V16）不置位 OBF：寄存器写入完成、IBF 清零后
                // 数据已经落在 0x62。先短暂轮询 OBF 兼容标准 ACPI EC，再直接读取数据端口。
                for (int i = 0; i < 2; i++)
                {
                    byte status;
                    if (!bus.ReadIoPortByte(EcCmdPort, out status)) return false;
                    if ((status & 0x01) != 0) break;
                    Thread.Sleep(1);
                }

                byte data;
                if (!bus.ReadIoPortByte(EcDataPort, out data)) return false;
                value = data;
                return true;
            }
        }

        private static bool EcWrite(IRing0Bus bus, byte register, byte value)
        {
            if (bus == null || !bus.IsAvailable) return false;
            lock (bus.SyncRoot)
            {
                if (!WaitIbfClear(bus)) return false;
                if (!bus.WriteIoPortByte(EcCmdPort, EcCmdWrite)) return false;
                if (!WaitIbfClear(bus)) return false;
                if (!bus.WriteIoPortByte(EcDataPort, register)) return false;
                if (!WaitIbfClear(bus)) return false;
                if (!bus.WriteIoPortByte(EcDataPort, value)) return false;
                return WaitIbfClear(bus);
            }
        }
    }
}
