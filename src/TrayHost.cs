using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace HwCharge
{
    internal sealed class TrayHost : IDisposable
    {
        // Win32 S0ix 亮/息屏电源通知
        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;
        private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
        private static Guid GUID_CONSOLE_DISPLAY_STATE = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");

        [StructLayout(LayoutKind.Sequential)]
        private struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public uint DataLength;
            public byte Data;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, int Flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

        private sealed class PowerMessageWindow : Forms.NativeWindow
        {
            public event Action<bool> ScreenStateChanged;
            public event Action SystemResumed;

            public PowerMessageWindow()
            {
                CreateHandle(new Forms.CreateParams { Caption = "MagicHub_MsgHost" });
            }

            protected override void WndProc(ref Forms.Message m)
            {
                if (m.Msg == WM_POWERBROADCAST)
                {
                    int wparam = m.WParam.ToInt32();
                    if (wparam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
                    {
                        POWERBROADCAST_SETTING ps = (POWERBROADCAST_SETTING)Marshal.PtrToStructure(m.LParam, typeof(POWERBROADCAST_SETTING));
                        if (ps.PowerSetting == GUID_CONSOLE_DISPLAY_STATE)
                        {
                            // 0=Off, 1=On, 2=Dimmed
                            bool isOn = (ps.Data != 0);
                            if (ScreenStateChanged != null) ScreenStateChanged(isOn);
                        }
                    }
                    else if (wparam == PBT_APMRESUMEAUTOMATIC)
                    {
                        if (SystemResumed != null) SystemResumed();
                    }
                }
                base.WndProc(ref m);
            }
        }

        private const int WorkStartMinute = 7 * 60 + 30;
        private const int WorkEndMinute   = 18 * 60;
        private const int FullOnceHours   = 6;

        private readonly Dispatcher _dispatcher;
        private readonly EventWaitHandle _showEvent;
        private readonly PowerMessageWindow _msgWin;
        private readonly IntPtr _powerNotifyHandle;
        private readonly Forms.NotifyIcon _trayIcon;
        private Drawing.Icon _currentTrayIcon;
        private string _lastIconKey = "";

        private FluentFlyoutWindow _flyout;
        private FluentContextMenuWindow _ctxMenu;

        private readonly DispatcherTimer _minuteTimer;
        private readonly DispatcherTimer _trayCpuTimer;
        private readonly DispatcherTimer _displayDebounceTimer;
        private readonly DispatcherTimer _trimTimer;
        private int _lastFastCpuLoad = 0;
        private double _lastFastPowerW = 0;
        private int _lastFastTempC = -1;

        // 实时状态（供懒加载 Flyout 秒开直接渲染，零阻塞）
        public ChargeLimit LastLimit { get; private set; }
        public bool HasLimit { get; private set; }
        public BatteryPowerStatus LastPower { get; private set; }
        public HardwareTelemetry LastTelemetry { get; private set; }
        public DisplayTopologyInfo LastDisplay { get; private set; }
        public PerfTier CurrentPerfTier { get; private set; }
        public bool? BiosTurboActive { get; private set; }
        public bool FnLockOn { get; private set; }
        public bool MicMuted { get; private set; }
        public bool KeepAwakeOn { get; private set; }
        public int KbdTimeoutSec { get; private set; }
        public int KbdBacklightLevel { get; private set; }
        public NahimicAudioMode AudioMode { get; private set; }
        public string EcErrorText { get; private set; }
        public string StandbyAuditNote { get; private set; }

        // 28 点实时趋势环缓冲（约 60 秒窗口，供 4 大硬件域波形实时绘制）
        private const int HistoryCapacity = 28;
        private readonly object _histLock = new object();
        private readonly List<double> _cpuLoadHist = new List<double>(HistoryCapacity);
        private readonly List<double> _powerHist   = new List<double>(HistoryCapacity);
        private readonly List<double> _diskHist    = new List<double>(HistoryCapacity);
        private readonly List<double> _netHist     = new List<double>(HistoryCapacity);
        private readonly List<double> _tempHist    = new List<double>(HistoryCapacity);

        public void CopyTelemetryHistory(out double[] cpuLoad, out double[] powerW, out double[] diskMBs, out double[] netKBs, out double[] tempC)
        {
            lock (_histLock)
            {
                cpuLoad = _cpuLoadHist.ToArray();
                powerW  = _powerHist.ToArray();
                diskMBs = _diskHist.ToArray();
                netKBs  = _netHist.ToArray();
                tempC   = _tempHist.ToArray();
            }
        }

        private void OnTrayCpuTick()
        {
            if (_disposed || !_isScreenOn) return;
            if (_flyout != null && _flyout.IsVisible) return;

            int load = HardwareControls.ReadCpuLoadFast();
            bool onAc;
            double batRateW = HardwareControls.ReadBatteryRateWattsFast(out onAc);
            double pkgW = HardwareControls.ReadCpuPackageWattsFast();
            double graphW = (!onAc && batRateW < -0.2) ? Math.Abs(batRateW) : pkgW;
            double diskMBs = HardwareControls.ReadDiskThroughputFast();
            int tempC = HardwareControls.ReadAcpiTempFast();

            bool netUp; string netKind; int netMbps; double dnKBs, upKBs;
            HardwareControls.ReadPhysicalNetworkFast(out netUp, out netKind, out netMbps, out dnKBs, out upKBs);

            _lastFastCpuLoad = load;
            _lastFastPowerW  = graphW;
            if (tempC > 0) _lastFastTempC = tempC;

            lock (_histLock)
            {
                _cpuLoadHist.Add(load);
                if (graphW > 0.05) _powerHist.Add(graphW);
                _diskHist.Add(diskMBs);
                _netHist.Add(dnKBs + upKBs);
                if (tempC > 0)     _tempHist.Add(tempC);

                if (_cpuLoadHist.Count > HistoryCapacity) _cpuLoadHist.RemoveAt(0);
                if (_powerHist.Count > HistoryCapacity)   _powerHist.RemoveAt(0);
                if (_diskHist.Count > HistoryCapacity)    _diskHist.RemoveAt(0);
                if (_netHist.Count > HistoryCapacity)     _netHist.RemoveAt(0);
                if (_tempHist.Count > HistoryCapacity)    _tempHist.RemoveAt(0);
            }

            UpdateTrayVisuals(!HasLimit);
        }

        private void PushTelemetrySample(HardwareTelemetry t)
        {
            _lastFastCpuLoad = t.CpuLoadPct;
            double graphW = (!t.OnAc && t.SystemWatts > 0.2)
                ? t.SystemWatts
                : (t.CpuPackageWatts > 0.1 ? t.CpuPackageWatts : t.SystemWatts);
            _lastFastPowerW = graphW;

            int tc = (t.CpuTempC > 0) ? t.CpuTempC : t.BatteryTempC;
            if (tc > 0) _lastFastTempC = tc;

            lock (_histLock)
            {
                _cpuLoadHist.Add(t.CpuLoadPct);
                if (graphW > 0.05) _powerHist.Add(graphW);
                _diskHist.Add(t.DiskReadMBs + t.DiskWriteMBs);
                _netHist.Add(t.NetDownKBs + t.NetUpKBs);
                if (tc > 0)        _tempHist.Add(tc);

                if (_cpuLoadHist.Count > HistoryCapacity) _cpuLoadHist.RemoveAt(0);
                if (_powerHist.Count > HistoryCapacity)   _powerHist.RemoveAt(0);
                if (_diskHist.Count > HistoryCapacity)    _diskHist.RemoveAt(0);
                if (_netHist.Count > HistoryCapacity)     _netHist.RemoveAt(0);
                if (_tempHist.Count > HistoryCapacity)    _tempHist.RemoveAt(0);
            }
        }

        public event Action StateUpdated;

        // 内部调度与防抖状态
        private bool _isScreenOn = true;
        private DateTime? _screenOffUtc;
        private int _screenOffMwh = -1;
        private bool? _lastOnAc;
        private int _savedAcHz = 144;
        private PerfTier _savedAcPerfTier = PerfTier.BalancedOffice;

        private int _pendingDisplayAction = 0; // 0=none, 1=ToBattery, 2=ToAc
        private DateTime _pendingDisplayExpireUtc = DateTime.MinValue;

        // EC 写入熔断保护
        private int _lastAttemptLower = -1;
        private int _lastAttemptUpper = -1;
        private int _ecMismatchCount = 0;
        private bool _disposed;

        public TrayHost(bool startHidden, EventWaitHandle showEvent)
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _showEvent = showEvent;
            EcErrorText = null;
            KbdTimeoutSec = 15;
            CurrentPerfTier = PerfTier.BalancedOffice;

            // Win11 EcoQoS 效能模式，后台几乎零能耗
            ProcessEfficiencyHelper.SetEcoMode(true);

            _msgWin = new PowerMessageWindow();
            _msgWin.ScreenStateChanged += OnScreenStateChanged;
            _msgWin.SystemResumed += OnSystemResumed;
            _powerNotifyHandle = RegisterPowerSettingNotification(_msgWin.Handle, ref GUID_CONSOLE_DISPLAY_STATE, 0);

            _trayIcon = new Forms.NotifyIcon { Visible = true };
            _trayIcon.MouseUp += OnTrayMouseUp;

            // 60 秒后台低频任务（EC 时段切换、离电日桶统计、满充倒计时）
            _minuteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _minuteTimer.Tick += delegate { OnMinuteTick(); };
            _minuteTimer.Start();

            // 2 秒极轻量内核 CPU 负载采样（0.02ms，零 WMI，仅亮屏且面板收起时驱动托盘动态图标）
            _trayCpuTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _trayCpuTimer.Tick += delegate { OnTrayCpuTick(); };
            _trayCpuTimer.Start();

            // 拔电/插电切屏 2.5 秒防抖计时器
            _displayDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
            _displayDebounceTimer.Tick += delegate
            {
                _displayDebounceTimer.Stop();
                TryExecutePendingDisplayAction();
            };

            // 面板收起后 8 秒自动回收工作集内存
            _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _trimTimer.Tick += delegate
            {
                _trimTimer.Stop();
                if (_flyout == null || !_flyout.IsVisible) ProcessEfficiencyHelper.TrimMemory();
            };

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            StartShowListenerThread();

            // 异步初始化硬件状态，绝不阻塞 UI / 不闪白窗
            Task.Run(delegate
            {
                InitializeHardwareAsync(startHidden);
            });
        }

        private void InitializeHardwareAsync(bool startHidden)
        {
            LastPower = WmiBatteryClient.GetBatteryPowerStatus();
            _lastOnAc = LastPower.OnAc;

            if (SettingsStore.GetMeetingAutoEnabled())
            {
                HardwareControls.EnsureMeetingEnergySaverPolicy(true);
            }

            LastDisplay = HardwareControls.QueryDisplayTopology();
            if (LastPower.OnAc && LastDisplay.HasInternalPanel && LastDisplay.CurrentHz > 60)
                _savedAcHz = LastDisplay.CurrentHz;
            else if (LastDisplay.HasInternalPanel && LastDisplay.MaxHz > 60)
                _savedAcHz = LastDisplay.MaxHz;

            if (LastPower.OnAc)
            {
                int br = WmiBatteryClient.GetBrightness();
                if (br >= 50) SettingsStore.SetSavedAcBrightness(br);
            }

            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(LastPower.OnAc);
            _savedAcPerfTier = HardwareControls.ReadCurrentPerfTier(true);

            SyncEcAndHardwareSnapshot(true);

            _dispatcher.BeginInvoke((Action)delegate
            {
                UpdateTrayVisuals(!HasLimit);
                if (!startHidden) ShowFlyout();
                else _trimTimer.Start();
            });
        }

        private void OnTrayMouseUp(object sender, Forms.MouseEventArgs e)
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                _dispatcher.BeginInvoke((Action)ToggleFlyout);
            }
            else if (e.Button == Forms.MouseButtons.Right)
            {
                _dispatcher.BeginInvoke((Action)ShowFluentContextMenu);
            }
        }

        public void ShowFlyout()
        {
            if (_ctxMenu != null && _ctxMenu.IsVisible) { try { _ctxMenu.Close(); } catch { } }
            _trimTimer.Stop();

            if (_flyout == null)
            {
                _flyout = new FluentFlyoutWindow(this);
                _flyout.IsVisibleChanged += delegate
                {
                    if (!_flyout.IsVisible) _trimTimer.Start();
                };
            }

            _flyout.OpenAtActiveTrayScreen();

            // 先秒开显示缓存，后台异步刷新全部状态与遥测
            RefreshAllAsync(false);
        }

        public void ToggleFlyout()
        {
            if (_flyout != null && _flyout.IsVisible)
            {
                _flyout.HideFlyout();
            }
            else if (_flyout == null || (DateTime.UtcNow - _flyout.LastDeactivateUtc).TotalMilliseconds > 220)
            {
                ShowFlyout();
            }
        }

        private void ShowFluentContextMenu()
        {
            if (_flyout != null && _flyout.IsVisible) _flyout.HideFlyout();
            if (_ctxMenu != null) { try { _ctxMenu.Close(); } catch { } }

            ChargeControlMode mode = SettingsStore.GetMode();
            var items = new List<FluentMenuItem>
            {
                new FluentMenuItem { IconGlyph = "\uE945", Text = "自适应（78%–85% / 40%–70%）", IsChecked = mode == ChargeControlMode.Adaptive, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.Adaptive); } },
                new FluentMenuItem { IconGlyph = "\uEBA7", Text = "充满至 100%（6 小时）", IsChecked = mode == ChargeControlMode.FullOnce, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.FullOnce); } },
                new FluentMenuItem { IconGlyph = "\uEA18", Text = "长寿模式（40%–70%）", IsChecked = mode == ChargeControlMode.Protect70, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.Protect70); } },
                FluentMenuItem.Separator(),
                new FluentMenuItem { IconGlyph = MicMuted ? "\uEC54" : "\uE720", Text = MicMuted ? "取消麦克风静音" : "麦克风静音", IsChecked = MicMuted, OnClick = delegate { ToggleMicMuteAsync(); } },
                new FluentMenuItem { IconGlyph = "\uEC32", Text = "保持亮屏", IsChecked = KeepAwakeOn, OnClick = delegate { ToggleKeepAwake(); } },
                new FluentMenuItem { IconGlyph = "\uE7F6", Text = "音效 · " + FormatAudioMode(AudioMode), OnClick = delegate { CycleAudioModeAsync(); } },
                new FluentMenuItem { IconGlyph = "\uE706", Text = "键盘背光 · " + (KbdBacklightLevel == 0 ? "关闭" : (KbdBacklightLevel == 1 ? "低" : "高")), OnClick = delegate { CycleKeyboardBacklightLevelAsync(); } },
                new FluentMenuItem { IconGlyph = "\uE765", Text = "Fn 键锁（优先 F1–F12）", IsChecked = FnLockOn, OnClick = delegate { ToggleFnLockAsync(); } },
                FluentMenuItem.Separator(),
                new FluentMenuItem { IconGlyph = "\uE713", Text = "打开面板", OnClick = delegate { ShowFlyout(); } },
                new FluentMenuItem { IconGlyph = "\uE7E8", Text = "退出", IsDanger = true, OnClick = delegate { ExitApplication(); } }
            };

            _ctxMenu = new FluentContextMenuWindow(items);
            _ctxMenu.ShowAtCursor();
        }

        public void RefreshAllAsync(bool resetBreaker)
        {
            Task.Run(delegate
            {
                if (resetBreaker)
                {
                    _ecMismatchCount = 0;
                    WmiBatteryClient.ResetAccessBackoff();
                }
                SyncEcAndHardwareSnapshot(resetBreaker);
                NotifyUiUpdated();
            });
        }

        public void RefreshTelemetryOnlyAsync()
        {
            Task.Run(delegate
            {
                LastPower = WmiBatteryClient.GetBatteryPowerStatus();
                LastTelemetry = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
                PushTelemetrySample(LastTelemetry);
                NotifyUiUpdated();
            });
        }

        public void SwitchChargeModeAsync(ChargeControlMode mode)
        {
            SettingsStore.SetMode(mode);
            if (mode == ChargeControlMode.FullOnce)
            {
                SettingsStore.SetFullUntilUtc(DateTime.UtcNow.AddHours(FullOnceHours));
                SettingsStore.SetFullReachedHigh(false);
            }
            else
            {
                SettingsStore.SetFullUntilUtc(null);
                SettingsStore.SetFullReachedHigh(false);
            }
            _ecMismatchCount = 0;
            RefreshAllAsync(true);
        }

        public void SetPerfTierAsync(PerfTier target)
        {
            if (CurrentPerfTier == target) return;
            CurrentPerfTier = target;
            if (LastPower.OnAc) _savedAcPerfTier = target;
            NotifyUiUpdated();

            bool onAc = LastPower.OnAc;
            Task.Run(delegate
            {
                HardwareControls.ApplyPerfTier(target, onAc);
                if (onAc) BiosTurboActive = HardwareControls.GetBiosTurboMode();
                CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(onAc);
                LastTelemetry = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
                PushTelemetrySample(LastTelemetry);
                NotifyUiUpdated();
            });
        }

        public void CyclePerfTierAsync()
        {
            PerfTier next = (PerfTier)(((int)CurrentPerfTier + 1) % 3);
            SetPerfTierAsync(next);
        }

        public void ToggleRefreshRateAsync()
        {
            Task.Run(delegate
            {
                DisplayTopologyInfo d = HardwareControls.QueryDisplayTopology();
                LastDisplay = d;
                if (d.MaxHz > d.MinHz)
                {
                    int target = (d.CurrentHz > d.MinHz) ? d.MinHz : d.MaxHz;
                    if (HardwareControls.SetDisplayRefreshRate(d.ActiveTargetDevice, target, d.SupportedRates))
                    {
                        LastDisplay = HardwareControls.QueryDisplayTopology();
                        if (LastPower.OnAc && LastDisplay.HasInternalPanel && target > 60)
                            _savedAcHz = target;
                    }
                }
                NotifyUiUpdated();
            });
        }

        public void ToggleFnLockAsync()
        {
            bool target = !FnLockOn;
            FnLockOn = target;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                if (!HardwareControls.SetFnLock(target))
                {
                    bool? real = HardwareControls.GetFnLock();
                    if (real.HasValue) FnLockOn = real.Value;
                }
                NotifyUiUpdated();
            });
        }

        public void ToggleMicMuteAsync()
        {
            bool target = !MicMuted;
            MicMuted = target;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                HardwareControls.SetAllMicsMuted(target);
                bool? real = HardwareControls.GetAllMicsMuted();
                if (real.HasValue) MicMuted = real.Value;
                NotifyUiUpdated();
            });
        }

        public void ToggleKeepAwake()
        {
            KeepAwakeOn = !KeepAwakeOn;
            HardwareControls.SetKeepAwake(KeepAwakeOn);
            NotifyUiUpdated();
        }

        public static string FormatAudioMode(NahimicAudioMode m)
        {
            switch (m)
            {
                case NahimicAudioMode.Smart:         return "智能";
                case NahimicAudioMode.Communication: return "人声";
                case NahimicAudioMode.Music:         return "音乐";
                case NahimicAudioMode.PureOff:       return "直通";
                default:                             return "--";
            }
        }

        public void CycleAudioModeAsync()
        {
            if (AudioMode == NahimicAudioMode.Unavailable) return;
            NahimicAudioMode next = (NahimicAudioMode)(((int)AudioMode + 1) % 4);
            AudioMode = next;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                NahimicController.ApplyMode(next);
                AudioMode = NahimicController.ReadCurrentMode();
                NotifyUiUpdated();
            });
        }

        public void SetKeyboardBacklightLevelAsync(int level)
        {
            int clamped = Math.Max(0, Math.Min(2, level));
            if (KbdBacklightLevel == clamped) return;
            KbdBacklightLevel = clamped;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                HardwareControls.SetKeyboardBacklightLevel(clamped);
            });
        }

        public void CycleKeyboardBacklightLevelAsync()
        {
            SetKeyboardBacklightLevelAsync((KbdBacklightLevel + 1) % 3); // 0=关 -> 1=低 -> 2=高
        }

        public void CycleKeyboardTimeoutAsync()
        {
            int[] steps = new int[] { 15, 60, 300, 0 };
            int next = 15;
            for (int i = 0; i < steps.Length; i++)
            {
                if (KbdTimeoutSec == steps[i]) { next = steps[(i + 1) % steps.Length]; break; }
            }
            KbdTimeoutSec = next;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                HardwareControls.SetKeyboardTimeoutSeconds(next);
                int real = HardwareControls.GetKeyboardTimeoutSeconds();
                if (real >= 0) KbdTimeoutSec = real;
                NotifyUiUpdated();
            });
        }

        public void SetMeetingAutoEnabledAsync(bool enabled)
        {
            SettingsStore.SetMeetingAutoEnabled(enabled);
            Task.Run(delegate { HardwareControls.EnsureMeetingEnergySaverPolicy(enabled); });
        }

        private void OnMinuteTick()
        {
            // 独立的离电分钟桶统计：仅屏幕亮着且未插电且非工作时段才计入
            DateTime nowLocal = DateTime.Now;
            BatteryPowerStatus pwr = WmiBatteryClient.GetBatteryPowerStatus();
            LastPower = pwr;
            if (_isScreenOn && !pwr.OnAc && !IsWorkHours(nowLocal))
            {
                SettingsStore.AddOffHoursDcMinutesToday(1);
            }

            Task.Run(delegate
            {
                SyncEcOnly(false);
                NotifyUiUpdated();
            });
        }

        private void OnScreenStateChanged(bool isOn)
        {
            _isScreenOn = isOn;
            if (!isOn)
            {
                // 记录息屏/进 S0ix 待机前电量，供唤醒后做待机掉电健康审计
                _screenOffUtc = DateTime.UtcNow;
                _screenOffMwh = HardwareControls.ReadRemainingCapacityMwh();
            }
            else
            {
                // S0ix 亮屏唤醒审计
                if (_screenOffUtc.HasValue && _screenOffMwh > 0)
                {
                    double hrs = (DateTime.UtcNow - _screenOffUtc.Value).TotalHours;
                    BatteryPowerStatus pwr = WmiBatteryClient.GetBatteryPowerStatus();
                    if (hrs >= 0.5 && !pwr.OnAc)
                    {
                        int nowMwh = HardwareControls.ReadRemainingCapacityMwh();
                        if (nowMwh > 0 && _screenOffMwh > nowMwh)
                        {
                            int dropMwh = _screenOffMwh - nowMwh;
                            double avgW = (dropMwh / 1000.0) / hrs;
                            double dropPct = (LastTelemetry.FullCapMwh > 0) ? (dropMwh * 100.0 / LastTelemetry.FullCapMwh) : 0;
                            if (avgW > 1.5 || dropPct >= 5.0)
                            {
                                StandbyAuditNote = string.Format("待机 {0:F1}h -{1:F0}% ({2:F1}W)", hrs, dropPct, avgW);
                            }
                            else
                            {
                                StandbyAuditNote = null;
                            }
                        }
                    }
                }
                _screenOffUtc = null;
                _screenOffMwh = -1;

                // S0ix 唤醒后 1.2 秒后台校验 EC 阈值（修复 S0ix 无 Resume 事件问题）
                Task.Run(delegate
                {
                    Thread.Sleep(1200);
                    SyncEcAndHardwareSnapshot(false);
                    NotifyUiUpdated();
                });
            }
        }

        private void OnSystemResumed()
        {
            Task.Run(delegate
            {
                Thread.Sleep(1500);
                SyncEcAndHardwareSnapshot(false);
                NotifyUiUpdated();
            });
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.StatusChange) return;

            _dispatcher.BeginInvoke((Action)delegate
            {
                BatteryPowerStatus cur = WmiBatteryClient.GetBatteryPowerStatus();
                bool prevOnAc = _lastOnAc.HasValue ? _lastOnAc.Value : cur.OnAc;
                LastPower = cur;

                if (prevOnAc != cur.OnAc)
                {
                    _lastOnAc = cur.OnAc;

                    // 1. 临时满充外出归来自动回归自适应（独立于开会联动开关！）
                    if (cur.OnAc && SettingsStore.GetMode() == ChargeControlMode.FullOnce && SettingsStore.GetFullReachedHigh())
                    {
                        SettingsStore.SetMode(ChargeControlMode.Adaptive);
                        SettingsStore.SetFullUntilUtc(null);
                        SettingsStore.SetFullReachedHigh(false);
                        _ecMismatchCount = 0;
                    }

                    // 2. 开会离电联动（带 2.5s 防抖 + DisplaySettingsChanged 延迟兑现；投屏防休眠开启时不闪切屏幕！）
                    if (SettingsStore.GetMeetingAutoEnabled())
                    {
                        // 性能档位可以立刻安全切换（纯内核参数，不闪屏）
                        if (!cur.OnAc)
                        {
                            Task.Run(delegate { HardwareControls.ApplyPerfTier(PerfTier.BalancedOffice, false); });
                        }
                        else
                        {
                            PerfTier restoreTier = _savedAcPerfTier;
                            Task.Run(delegate { HardwareControls.ApplyPerfTier(restoreTier, true); });
                        }

                        if (!KeepAwakeOn)
                        {
                            _pendingDisplayAction = cur.OnAc ? 2 : 1;
                            _pendingDisplayExpireUtc = DateTime.UtcNow.AddSeconds(10);
                            _displayDebounceTimer.Stop();
                            _displayDebounceTimer.Start();
                        }
                    }
                }

                RefreshAllAsync(false);
            });
        }

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            _dispatcher.BeginInvoke((Action)delegate
            {
                // 外接屏拔插/切回内屏事件：尝试兑现待处理的亮度与内屏刷新率动作，并重绘 DPI 托盘图标
                TryExecutePendingDisplayAction();
                _lastIconKey = "";
                UpdateTrayVisuals(!HasLimit);
            });
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            _dispatcher.BeginInvoke((Action)delegate
            {
                _lastIconKey = "";
                UpdateTrayVisuals(!HasLimit);
                if (_flyout != null) _flyout.ApplySystemTheme();
            });
        }

        private void TryExecutePendingDisplayAction()
        {
            if (_pendingDisplayAction == 0) return;
            if (DateTime.UtcNow > _pendingDisplayExpireUtc)
            {
                _pendingDisplayAction = 0;
                return;
            }

            int action = _pendingDisplayAction;
            Task.Run(delegate
            {
                DisplayTopologyInfo d = HardwareControls.QueryDisplayTopology();
                LastDisplay = d;

                // 严格只控制内屏 eDP，绝不碰外接显示器！
                if (!d.HasInternalPanel)
                {
                    // 内屏尚未激活（拔 Type-C 切屏过渡中），保留待兑现，等 DisplaySettingsChanged 再执行
                    return;
                }

                if (action == 1) // AC -> Battery（开会）
                {
                    int nowBr = WmiBatteryClient.GetBrightness();
                    int meetBr = SettingsStore.GetMeetingBrightness();
                    if (nowBr > meetBr) SettingsStore.SetSavedAcBrightness(nowBr);
                    bool brOk = WmiBatteryClient.SetBrightness(meetBr);

                    if (d.CurrentHz > d.MinHz && d.SupportedRates.Contains(d.MinHz))
                    {
                        _savedAcHz = d.CurrentHz;
                        HardwareControls.SetDisplayRefreshRate(d.InternalDeviceName, d.MinHz, d.SupportedRates);
                    }

                    if (brOk || nowBr < 0) _pendingDisplayAction = 0;
                }
                else if (action == 2) // Battery -> AC（回工位）
                {
                    WmiBatteryClient.SetBrightness(SettingsStore.GetSavedAcBrightness());
                    int targetHz = d.SupportedRates.Contains(_savedAcHz) ? _savedAcHz : d.MaxHz;
                    if (targetHz > d.CurrentHz)
                    {
                        HardwareControls.SetDisplayRefreshRate(d.InternalDeviceName, targetHz, d.SupportedRates);
                    }
                    _pendingDisplayAction = 0;
                }

                LastDisplay = HardwareControls.QueryDisplayTopology();
                NotifyUiUpdated();
            });
        }

        private static bool IsWorkHours(DateTime localNow)
        {
            if (localNow.DayOfWeek == DayOfWeek.Saturday || localNow.DayOfWeek == DayOfWeek.Sunday) return false;
            int mins = localNow.Hour * 60 + localNow.Minute;
            return mins >= WorkStartMinute && mins < WorkEndMinute;
        }

        private void SyncEcAndHardwareSnapshot(bool forceCheck)
        {
            SyncEcOnly(forceCheck);
            LastDisplay = HardwareControls.QueryDisplayTopology();
            BiosTurboActive = HardwareControls.GetBiosTurboMode();
            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(LastPower.OnAc);

            bool? fn = HardwareControls.GetFnLock();
            if (fn.HasValue) FnLockOn = fn.Value;

            bool? mic = HardwareControls.GetAllMicsMuted();
            if (mic.HasValue) MicMuted = mic.Value;

            int sec = HardwareControls.GetKeyboardTimeoutSeconds();
            if (sec >= 0) KbdTimeoutSec = sec;

            AudioMode = NahimicController.ReadCurrentMode();

            LastTelemetry = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
            PushTelemetrySample(LastTelemetry);
        }

        private void SyncEcOnly(bool forceCheck)
        {
            DateTime nowLocal = DateTime.Now;
            DateTime nowUtc = DateTime.UtcNow;
            LastPower = WmiBatteryClient.GetBatteryPowerStatus();

            ChargeControlMode mode = SettingsStore.GetMode();
            if (mode == ChargeControlMode.FullOnce)
            {
                if (LastPower.Percent >= 97) SettingsStore.SetFullReachedHigh(true);
                DateTime? until = SettingsStore.GetFullUntilUtc();
                if (!until.HasValue || nowUtc >= until.Value)
                {
                    mode = ChargeControlMode.Adaptive;
                    SettingsStore.SetMode(mode);
                    SettingsStore.SetFullUntilUtc(null);
                    SettingsStore.SetFullReachedHigh(false);
                    _ecMismatchCount = 0;
                }
            }

            byte targetLower, targetUpper;
            bool wantDisableLimit = false;

            if (mode == ChargeControlMode.FullOnce)
            {
                targetLower = 0; targetUpper = 100;
                wantDisableLimit = true;
            }
            else if (mode == ChargeControlMode.Protect70)
            {
                targetLower = 40; targetUpper = 70;
            }
            else if (mode == ChargeControlMode.Custom)
            {
                SettingsStore.GetCustomRange(out targetLower, out targetUpper);
            }
            else
            {
                if (IsWorkHours(nowLocal))
                {
                    targetLower = 78; targetUpper = 85;
                }
                else
                {
                    int offMins = SettingsStore.GetOffHoursDcMinutesLast3Days();
                    if (offMins >= 30) { targetLower = 60; targetUpper = 80; }
                    else               { targetLower = 40; targetUpper = 70; }
                }
            }

            if (_lastAttemptLower != targetLower || _lastAttemptUpper != targetUpper)
            {
                _lastAttemptLower = targetLower;
                _lastAttemptUpper = targetUpper;
                _ecMismatchCount = 0;
            }

            try
            {
                ChargeLimit cur = WmiBatteryClient.GetLimit();
                bool satisfied = wantDisableLimit
                    ? (cur.Upper == 100 && (cur.Lower == 0 || cur.Lower == 95))
                    : (cur.Lower == targetLower && cur.Upper == targetUpper);

                if (!satisfied && (_ecMismatchCount < 2 || forceCheck))
                {
                    cur = wantDisableLimit
                        ? WmiBatteryClient.DisableLimit()
                        : WmiBatteryClient.SetLimit(targetLower, targetUpper);

                    bool okNow = wantDisableLimit
                        ? (cur.Upper == 100)
                        : (cur.Lower == targetLower && cur.Upper == targetUpper);
                    _ecMismatchCount = okNow ? 0 : (_ecMismatchCount + 1);
                }

                LastLimit = cur;
                HasLimit = true;
                EcErrorText = null;
                SettingsStore.SaveLastLimit(cur.Lower, cur.Upper);
            }
            catch (Exception ex)
            {
                HasLimit = false;
                EcErrorText = WmiBatteryClient.FormatFriendlyError(ex);
            }
        }

        private void NotifyUiUpdated()
        {
            _dispatcher.BeginInvoke((Action)delegate
            {
                UpdateTrayVisuals(!HasLimit);
                if (StateUpdated != null) StateUpdated();
            });
        }

        private void UpdateTrayVisuals(bool hasError)
        {
            if (_disposed) return;
            bool darkTb = SettingsStore.IsTaskbarDark();
            int iconPx = Forms.SystemInformation.SmallIconSize.Width;
            int shownCpu = Math.Max(0, Math.Min(99, _lastFastCpuLoad));

            string key = string.Format("{0}|{1}|{2}|{3}|{4}", shownCpu, hasError, KeepAwakeOn, darkTb, iconPx);
            if (key != _lastIconKey)
            {
                _lastIconKey = key;
                Drawing.Icon next = TrayIconRenderer.CreateCpuBadgeIcon(shownCpu, hasError, KeepAwakeOn);
                Drawing.Icon prev = _currentTrayIcon;
                _currentTrayIcon = next;
                _trayIcon.Icon = next;
                if (prev != null) prev.Dispose();
            }

            string lim = HasLimit ? (LastLimit.Upper == 100 && LastLimit.Lower == 0 ? "100%" : string.Format("{0}-{1}%", LastLimit.Lower, LastLimit.Upper)) : "--";
            string pwrPart = (_lastFastPowerW > 0.2) ? string.Format(" {0:F1}W", _lastFastPowerW) : "";
            string tempPart = (_lastFastTempC > 0) ? (" " + _lastFastTempC + "°C") : "";
            string tip = string.Format("MagicHub · CPU {0}%{1}{2} · {3}% (EC {4})", _lastFastCpuLoad, pwrPart, tempPart, LastPower.Percent, lim);
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            _trayIcon.Text = tip;
        }

        private void StartShowListenerThread()
        {
            if (_showEvent == null) return;
            Thread t = new Thread((ThreadStart)delegate
            {
                while (!_disposed)
                {
                    try
                    {
                        if (_showEvent.WaitOne(1000) && !_disposed)
                            _dispatcher.BeginInvoke((Action)ShowFlyout);
                    }
                    catch { break; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public void ExitApplication()
        {
            Dispose();
            Application.Current.Shutdown();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (KeepAwakeOn) HardwareControls.SetKeepAwake(false);
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

            _minuteTimer.Stop();
            _trayCpuTimer.Stop();
            _displayDebounceTimer.Stop();
            _trimTimer.Stop();

            if (_powerNotifyHandle != IntPtr.Zero) UnregisterPowerSettingNotification(_powerNotifyHandle);
            if (_msgWin != null) _msgWin.DestroyHandle();
            if (_ctxMenu != null) { try { _ctxMenu.Close(); } catch { } }
            if (_flyout != null) { try { _flyout.ForceClose(); } catch { } }
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            if (_currentTrayIcon != null) _currentTrayIcon.Dispose();
            HardwareControls.DisposeResources();
            WmiBatteryClient.DisposeSharedWmi();
        }
    }
}
