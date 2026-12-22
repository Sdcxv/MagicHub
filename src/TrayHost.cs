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
        private bool _lastFastOnAc = true;
        private int _lastFastTempC = -1;
        private readonly object _sampleLock = new object();
        private DateTime _lastSampleUtc = DateTime.MinValue;

        // 实时状态（供懒加载 Flyout 秒开直接渲染，零阻塞）
        public ChargeLimit LastLimit { get; private set; }
        public bool HasLimit { get; private set; }
        public byte TargetLower { get; private set; }
        public byte TargetUpper { get; private set; }
        public bool ChargeSyncMismatch { get; private set; }
        public bool ChargePending { get; private set; }
        public string LastNotice { get; private set; }
        public bool LastNoticeIsError { get; private set; }
        public DateTime LastNoticeExpireUtc { get; private set; }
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

        public void ShowNotice(string msg, bool isError)
        {
            LastNotice = msg;
            LastNoticeIsError = isError;
            LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(isError ? 4.5 : 2.8);
            NotifyUiUpdated();
        }

        public void DismissNotice()
        {
            LastNotice = null;
            LastNoticeIsError = false;
            NotifyUiUpdated();
        }

        public void DismissStandbyNote()
        {
            StandbyAuditNote = null;
            NotifyUiUpdated();
        }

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

            lock (_sampleLock)
            {
                if ((DateTime.UtcNow - _lastSampleUtc).TotalMilliseconds < 1200) return;
                _lastSampleUtc = DateTime.UtcNow;
            }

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
            _lastFastOnAc    = onAc;
            _lastFastTempC   = (tempC > 0) ? tempC : -1;

            // 5 通道严格时间对齐（缺失值写入 NaN，禁止跳步错位）
            lock (_histLock)
            {
                _cpuLoadHist.Add(load);
                _powerHist.Add(graphW > 0.05 ? graphW : double.NaN);
                _diskHist.Add(diskMBs);
                _netHist.Add(dnKBs + upKBs);
                _tempHist.Add(tempC > 0 ? (double)tempC : double.NaN);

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
                : (t.CpuPackageWatts > 0.1 ? t.CpuPackageWatts : 0);
            _lastFastPowerW = graphW;
            _lastFastOnAc   = t.OnAc;

            int tc = (t.CpuTempC > 0) ? t.CpuTempC : t.BatteryTempC;
            _lastFastTempC = (tc > 0) ? tc : -1;

            lock (_histLock)
            {
                _cpuLoadHist.Add(t.CpuLoadPct);
                _powerHist.Add(graphW > 0.05 ? graphW : double.NaN);
                _diskHist.Add(t.DiskReadMBs + t.DiskWriteMBs);
                _netHist.Add(t.NetDownKBs + t.NetUpKBs);
                _tempHist.Add(tc > 0 ? (double)tc : double.NaN);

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
        private bool _screenOffOnAc = true;
        private bool _acChangedDuringSleep = false;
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

            // 面板收起后适度回收（不强制 EmptyWorkingSet 避免下次秒开硬缺页卡顿）
            _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _trimTimer.Tick += delegate
            {
                _trimTimer.Stop();
                if (_flyout == null || !_flyout.IsVisible)
                    ProcessEfficiencyHelper.SetEcoMode(true);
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
            ProcessEfficiencyHelper.SetEcoMode(false);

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
            byte cl, cu;
            SettingsStore.GetCustomRange(out cl, out cu);
            string adaptActive = IsWorkHours(DateTime.Now) ? "当前 78%–85%" : "当前夜间档";
            string hzText = (LastDisplay.HasInternalPanel && !LastDisplay.IsCloned && LastDisplay.MaxHz > LastDisplay.MinHz)
                ? string.Format("内屏刷新率 · {0} Hz", LastDisplay.CurrentHz)
                : null;

            var items = new List<FluentMenuItem>
            {
                new FluentMenuItem { IconGlyph = "\uEC4A", Text = "省电模式", IsChecked = CurrentPerfTier == PerfTier.QuietMeeting, OnClick = delegate { SetPerfTierAsync(PerfTier.QuietMeeting); } },
                new FluentMenuItem { IconGlyph = "\uE950", Text = "平衡模式", IsChecked = CurrentPerfTier == PerfTier.BalancedOffice, OnClick = delegate { SetPerfTierAsync(PerfTier.BalancedOffice); } },
                new FluentMenuItem { IconGlyph = "\uE945", Text = "高性能模式", IsChecked = CurrentPerfTier == PerfTier.FullBoost, OnClick = delegate { SetPerfTierAsync(PerfTier.FullBoost); } },
                FluentMenuItem.Separator(),
                new FluentMenuItem { IconGlyph = "\uE83F", Text = "自适应（" + adaptActive + "）", IsChecked = mode == ChargeControlMode.Adaptive, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.Adaptive); } },
                new FluentMenuItem { IconGlyph = "\uEBA7", Text = "充满至 100%（6 小时）", IsChecked = mode == ChargeControlMode.FullOnce, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.FullOnce); } },
                new FluentMenuItem { IconGlyph = "\uEA18", Text = "长寿模式（40%–70%）", IsChecked = mode == ChargeControlMode.Protect70, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.Protect70); } },
                new FluentMenuItem { IconGlyph = "\uE713", Text = string.Format("自定义（{0}%–{1}%）", cl, cu), IsChecked = mode == ChargeControlMode.Custom, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.Custom); } },
                FluentMenuItem.Separator(),
                new FluentMenuItem { IconGlyph = MicMuted ? "\uEC54" : "\uE720", Text = MicMuted ? "取消麦克风静音" : "麦克风静音", IsChecked = MicMuted, OnClick = delegate { ToggleMicMuteAsync(); } },
                new FluentMenuItem { IconGlyph = "\uEC32", Text = "保持亮屏", IsChecked = KeepAwakeOn, OnClick = delegate { ToggleKeepAwake(); } },
                new FluentMenuItem { IconGlyph = "\uE7F6", Text = "音效 · " + FormatAudioMode(AudioMode), OnClick = delegate { CycleAudioModeAsync(); } },
                new FluentMenuItem { IconGlyph = "\uE706", Text = "键盘背光 · " + (KbdBacklightLevel == 0 ? "关闭" : (KbdBacklightLevel == 1 ? "低" : "高")), OnClick = delegate { CycleKeyboardBacklightLevelAsync(); } }
            };
            if (hzText != null)
                items.Add(new FluentMenuItem { IconGlyph = "\uE7F4", Text = hzText, OnClick = delegate { ToggleRefreshRateAsync(); } });
            items.Add(FluentMenuItem.Separator());
            items.Add(new FluentMenuItem { IconGlyph = "\uE713", Text = "打开面板", OnClick = delegate { ShowFlyout(); } });
            items.Add(new FluentMenuItem { IconGlyph = "\uE7E8", Text = "退出", IsDanger = true, OnClick = delegate { ExitApplication(); } });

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
                lock (_sampleLock)
                {
                    if ((DateTime.UtcNow - _lastSampleUtc).TotalMilliseconds < 900) return;
                    _lastSampleUtc = DateTime.UtcNow;
                }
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
                ShowNotice("已开启充满 100%，6 小时后自动恢复", false);
            }
            else
            {
                SettingsStore.SetFullUntilUtc(null);
                SettingsStore.SetFullReachedHigh(false);
            }
            _ecMismatchCount = 0;
            ChargePending = true;
            RefreshAllAsync(true);
        }

        public void SetPerfTierAsync(PerfTier target)
        {
            PerfTier prev = CurrentPerfTier;
            CurrentPerfTier = target;
            NotifyUiUpdated();

            Task.Run(delegate
            {
                bool onAc = WmiBatteryClient.GetBatteryPowerStatus().OnAc;
                bool ok = HardwareControls.ApplyPerfTier(target, onAc);
                if (onAc)
                {
                    BiosTurboActive = HardwareControls.GetBiosTurboMode();
                    if (ok) _savedAcPerfTier = target;
                }
                CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(onAc);
                if (!ok)
                {
                    if (CurrentPerfTier != target) CurrentPerfTier = prev;
                    LastNotice = "性能档位写入未完全生效（可能需要管理员权限）";
                    LastNoticeIsError = true;
                    LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(4);
                }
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
                if (!d.HasInternalPanel)
                {
                    ShowNotice("当前未启用内屏（已保护外接屏不被修改）", true);
                    return;
                }
                if (d.IsCloned)
                {
                    ShowNotice("当前为复制显示模式，暂不修改刷新率", true);
                    return;
                }
                if (d.MaxHz > d.MinHz)
                {
                    int target = (d.CurrentHz > d.MinHz) ? d.MinHz : d.MaxHz;
                    if (HardwareControls.SetDisplayRefreshRate(d.InternalDeviceName, target, d.SupportedRates))
                    {
                        LastDisplay = HardwareControls.QueryDisplayTopology();
                        if (WmiBatteryClient.GetBatteryPowerStatus().OnAc && target > 60)
                            _savedAcHz = target;
                    }
                    else
                    {
                        ShowNotice("切换内屏刷新率失败", true);
                    }
                }
                NotifyUiUpdated();
            });
        }

        public void ToggleFnLockAsync()
        {
            bool prev = FnLockOn;
            bool target = !FnLockOn;
            FnLockOn = target;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                if (!HardwareControls.SetFnLock(target))
                {
                    bool? real = HardwareControls.GetFnLock();
                    FnLockOn = real.HasValue ? real.Value : prev;
                    LastNotice = "切换 Fn 键锁失败（可能需要管理员权限）";
                    LastNoticeIsError = true;
                    LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(4);
                }
                NotifyUiUpdated();
            });
        }

        public void ToggleMicMuteAsync()
        {
            bool prev = MicMuted;
            bool target = !MicMuted;
            MicMuted = target;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                bool ok = HardwareControls.SetAllMicsMuted(target);
                bool? real = HardwareControls.GetAllMicsMuted();
                MicMuted = real.HasValue ? real.Value : (ok ? target : prev);
                if (!ok)
                {
                    LastNotice = "麦克风静音操作失败";
                    LastNoticeIsError = true;
                    LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(4);
                }
                NotifyUiUpdated();
            });
        }

        public void ToggleKeepAwake()
        {
            bool target = !KeepAwakeOn;
            if (HardwareControls.SetKeepAwake(target))
            {
                KeepAwakeOn = target;
            }
            else
            {
                LastNotice = "设置保持亮屏失败";
                LastNoticeIsError = true;
                LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(4);
            }
            NotifyUiUpdated();
        }

        public static string FormatAudioMode(NahimicAudioMode m)
        {
            switch (m)
            {
                case NahimicAudioMode.Smart:         return "智能音效";
                case NahimicAudioMode.Communication: return "人声增强";
                case NahimicAudioMode.Music:         return "音乐音效";
                case NahimicAudioMode.PureOff:       return "原始音频";
                default:                             return "不可用";
            }
        }

        public void CycleAudioModeAsync()
        {
            if (AudioMode == NahimicAudioMode.Unavailable) return;
            NahimicAudioMode prev = AudioMode;
            NahimicAudioMode next = (NahimicAudioMode)(((int)AudioMode + 1) % 4);
            AudioMode = next;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                bool ok = NahimicController.ApplyMode(next);
                NahimicAudioMode real = NahimicController.ReadCurrentMode();
                AudioMode = (real != NahimicAudioMode.Unavailable) ? real : (ok ? next : prev);
                if (!ok)
                {
                    LastNotice = "切换 Nahimic 音效失败";
                    LastNoticeIsError = true;
                    LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(4);
                }
                NotifyUiUpdated();
            });
        }

        public void SetKeyboardBacklightLevelAsync(int level)
        {
            int prev = KbdBacklightLevel;
            int clamped = Math.Max(0, Math.Min(2, level));
            if (KbdBacklightLevel == clamped) return;
            KbdBacklightLevel = clamped;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                if (!HardwareControls.SetKeyboardBacklightLevel(clamped))
                {
                    KbdBacklightLevel = prev;
                    LastNotice = "设置键盘背光失败（可能需要管理员权限）";
                    LastNoticeIsError = true;
                    LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(4);
                    NotifyUiUpdated();
                }
            });
        }

        public void CycleKeyboardBacklightLevelAsync()
        {
            SetKeyboardBacklightLevelAsync((KbdBacklightLevel + 1) % 3); // 0=关 -> 1=低 -> 2=高
        }

        public void CycleKeyboardTimeoutAsync()
        {
            int prev = KbdTimeoutSec;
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
                bool ok = HardwareControls.SetKeyboardTimeoutSeconds(next);
                int real = HardwareControls.GetKeyboardTimeoutSeconds();
                KbdTimeoutSec = (real >= 0) ? real : (ok ? next : prev);
                if (!ok)
                {
                    LastNotice = "设置背光自动熄灭失败（可能需要管理员权限）";
                    LastNoticeIsError = true;
                    LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(4);
                }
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
                _screenOffUtc = DateTime.UtcNow;
                _screenOffMwh = HardwareControls.ReadRemainingCapacityMwh();
                _screenOffOnAc = WmiBatteryClient.GetBatteryPowerStatus().OnAc;
                _acChangedDuringSleep = false;
            }
            else
            {
                // S0ix 亮屏唤醒审计（排除休眠期间插拔电源的情况）
                if (_screenOffUtc.HasValue && _screenOffMwh > 0 && !_screenOffOnAc && !_acChangedDuringSleep)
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
                            int fullCap = LastTelemetry.FullCapMwh > 0 ? LastTelemetry.FullCapMwh : 55000;
                            double dropPct = dropMwh * 100.0 / fullCap;
                            if (avgW > 2.0 || dropPct >= 10.0)
                            {
                                StandbyAuditNote = string.Format("上次待机 {0:F1} 小时掉电 {1:F0}%（平均 {2:F1} W）", hrs, dropPct, avgW);
                            }
                        }
                    }
                }
                _screenOffUtc = null;
                _screenOffMwh = -1;

                // S0ix 唤醒后 1.2 秒后台校验 EC 阈值（修复 S0ix 无 Resume 事件问题）
                _lastWakeSyncUtc = DateTime.UtcNow;
                Task.Run(delegate
                {
                    Thread.Sleep(1200);
                    SyncEcAndHardwareSnapshot(false);
                    NotifyUiUpdated();
                });
            }
        }

        private DateTime _lastWakeSyncUtc = DateTime.MinValue;

        private void OnSystemResumed()
        {
            if ((DateTime.UtcNow - _lastWakeSyncUtc).TotalSeconds < 3) return;
            _lastWakeSyncUtc = DateTime.UtcNow;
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
                    if (!_isScreenOn) _acChangedDuringSleep = true;

                    // 1. 临时满充外出归来自动回归自适应（独立于开会联动开关！）
                    if (cur.OnAc && SettingsStore.GetMode() == ChargeControlMode.FullOnce && SettingsStore.GetFullReachedHigh())
                    {
                        SettingsStore.SetMode(ChargeControlMode.Adaptive);
                        SettingsStore.SetFullUntilUtc(null);
                        SettingsStore.SetFullReachedHigh(false);
                        _ecMismatchCount = 0;
                        ShowNotice("已充饱并插回电源，自动恢复自适应充电模式", false);
                    }

                    // 2. 离电联动（纯内核切省电档位 + 带 2.5s 防抖的内屏刷新率/亮度；投屏防休眠开启时不闪切屏幕）
                    if (SettingsStore.GetMeetingAutoEnabled())
                    {
                        if (!cur.OnAc)
                        {
                            _savedAcPerfTier = CurrentPerfTier;
                            Task.Run(delegate
                            {
                                bool ok = HardwareControls.ApplyPerfTier(PerfTier.QuietMeeting, false);
                                CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(false);
                                if (ok) ShowNotice("已拔电，自动切至省电模式", false);
                                NotifyUiUpdated();
                            });
                        }
                        else
                        {
                            PerfTier restoreTier = _savedAcPerfTier;
                            Task.Run(delegate
                            {
                                bool ok = HardwareControls.ApplyPerfTier(restoreTier, true);
                                CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(true);
                                string tName = (restoreTier == PerfTier.QuietMeeting) ? "省电" : (restoreTier == PerfTier.FullBoost ? "高性能" : "平衡");
                                if (ok) ShowNotice("已插电，恢复" + tName + "模式", false);
                                NotifyUiUpdated();
                            });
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
            TargetLower = targetLower;
            TargetUpper = targetUpper;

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

                    satisfied = wantDisableLimit
                        ? (cur.Upper == 100)
                        : (cur.Lower == targetLower && cur.Upper == targetUpper);
                    _ecMismatchCount = satisfied ? 0 : (_ecMismatchCount + 1);
                }

                LastLimit = cur;
                HasLimit = true;
                ChargeSyncMismatch = !satisfied;
                ChargePending = false;
                EcErrorText = null;
                SettingsStore.SaveLastLimit(cur.Lower, cur.Upper);
            }
            catch (Exception ex)
            {
                HasLimit = false;
                ChargeSyncMismatch = false;
                ChargePending = false;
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
            int shownCpu = Math.Max(0, Math.Min(100, _lastFastCpuLoad));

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

            string lim = HasLimit ? (LastLimit.Upper == 100 && LastLimit.Lower == 0 ? "100%" : string.Format("{0}%–{1}%", LastLimit.Lower, LastLimit.Upper)) : "--";
            string pwrPart = (_lastFastPowerW > 0.2)
                ? (_lastFastOnAc ? string.Format(" CPU {0:F1}W", _lastFastPowerW) : string.Format(" 整机 {0:F1}W", _lastFastPowerW))
                : "";
            string tempPart = (_lastFastTempC > 0) ? (" " + _lastFastTempC + "°C") : "";
            string tip = string.Format("MagicHub · CPU {0}%{1}{2} · {3}% 限充 {4}", _lastFastCpuLoad, pwrPart, tempPart, LastPower.Percent, lim);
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
