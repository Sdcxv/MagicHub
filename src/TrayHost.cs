using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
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
                            if (ScreenStateChanged != null) ScreenStateChanged(ps.Data != 0);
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

        private const int FullOnceHours = 6;

        private readonly Dispatcher _dispatcher;
        private readonly EventWaitHandle _showEvent;
        private readonly PowerMessageWindow _msgWin;
        private readonly IntPtr _powerNotifyHandle;
        private readonly Forms.NotifyIcon _trayIcon;
        private Drawing.Icon _currentTrayIcon;
        private string _lastIconKey = "";

        private PanelWindow _flyout;
        private FluentContextMenuWindow _ctxMenu;

        private readonly DispatcherTimer _minuteTimer;
        private readonly DispatcherTimer _trayCpuTimer;
        private readonly DispatcherTimer _displayDebounceTimer;
        private readonly DispatcherTimer _trimTimer;
        private readonly DispatcherTimer _bootTuneTimer;

        private readonly object _sampleLock = new object();
        private DateTime _lastSampleUtc = DateTime.MinValue;
        private readonly TelemetryRingBuffer _ring = new TelemetryRingBuffer(60);
        private readonly RulesEngine _rules = new RulesEngine();

        private int _lastFastCpuLoad = 0;
        private double _lastFastPowerW = 0;
        private bool _lastFastOnAc = true;
        private int _lastFastTempC = -1;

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
        public TuningPreset CurrentTuningPreset { get; private set; }
        public SmuLimits LastSmu { get; private set; }
        public int CurrentMaxFreqMhz { get; private set; }
        public int CurrentBrightness { get; private set; }
        public bool FnLockOn { get; private set; }
        public bool MicMuted { get; private set; }
        public bool KeepAwakeOn { get; private set; }
        public int KbdTimeoutSec { get; private set; }
        public int KbdBacklightLevel { get; private set; }
        public NahimicAudioMode AudioMode { get; private set; }
        public string EcErrorText { get; private set; }
        public string StandbyAuditNote { get; private set; }

        public event Action StateUpdated;

        private bool _isScreenOn = true;
        private DateTime? _screenOffUtc;
        private int _screenOffMwh = -1;
        private bool _screenOffOnAc = true;
        private bool _acChangedDuringSleep = false;
        private bool? _lastOnAc;
        private int _savedAcHz = 144;
        private PerfTier _savedAcPerfTier = PerfTier.BalancedOffice;
        private int _pendingDisplayAction = 0;
        private DateTime _pendingDisplayExpireUtc = DateTime.MinValue;
        private int _lastAttemptLower = -1;
        private int _lastAttemptUpper = -1;
        private int _ecMismatchCount = 0;
        private DateTime _lastWakeSyncUtc = DateTime.MinValue;
        private bool _disposed;

        public TrayHost(bool startHidden, EventWaitHandle showEvent)
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _showEvent = showEvent;
            EcErrorText = null;
            KbdTimeoutSec = 15;
            CurrentPerfTier = PerfTier.BalancedOffice;
            CurrentTuningPreset = (TuningPreset)SettingsStore.GetTuningPreset();
            CurrentBrightness = -1;

            ProcessEfficiencyHelper.SetEcoMode(true);

            _msgWin = new PowerMessageWindow();
            _msgWin.ScreenStateChanged += OnScreenStateChanged;
            _msgWin.SystemResumed += OnSystemResumed;
            _powerNotifyHandle = RegisterPowerSettingNotification(_msgWin.Handle, ref GUID_CONSOLE_DISPLAY_STATE, 0);

            _trayIcon = new Forms.NotifyIcon { Visible = true };
            _trayIcon.MouseUp += OnTrayMouseUp;

            _minuteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _minuteTimer.Tick += delegate { OnMinuteTick(); };
            _minuteTimer.Start();

            _trayCpuTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _trayCpuTimer.Tick += delegate { OnTrayCpuTick(); };
            _trayCpuTimer.Start();

            _displayDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
            _displayDebounceTimer.Tick += delegate
            {
                _displayDebounceTimer.Stop();
                TryExecutePendingDisplayAction();
            };

            _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _trimTimer.Tick += delegate
            {
                _trimTimer.Stop();
                if (_flyout == null || !_flyout.IsVisible)
                    ProcessEfficiencyHelper.SetEcoMode(true);
            };

            // 开机延迟 30 秒自动应用调优预设（防启动即崩溃循环）
            _bootTuneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _bootTuneTimer.Tick += delegate
            {
                _bootTuneTimer.Stop();
                if (SettingsStore.GetTuneAutoApplyBoot())
                {
                    TuningPreset saved = (TuningPreset)SettingsStore.GetTuningPreset();
                    if (saved != TuningPreset.Balanced) ApplyTuningPresetAsync(saved);
                }
            };
            if (SettingsStore.GetTuneAutoApplyBoot()) _bootTuneTimer.Start();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            StartShowListenerThread();

            Task.Run(delegate { InitializeHardwareAsync(startHidden); });
        }

        public HubState BuildSnapshot()
        {
            HubState s = new HubState
            {
                Telemetry          = LastTelemetry,
                Power              = LastPower,
                Display            = LastDisplay,
                ChargeLimit        = LastLimit,
                HasChargeLimit     = HasLimit,
                TargetLower        = TargetLower,
                TargetUpper        = TargetUpper,
                ChargeMode         = SettingsStore.GetMode(),
                ChargeSyncMismatch = ChargeSyncMismatch,
                ChargePending      = ChargePending,
                PerfTier           = CurrentPerfTier,
                LowBatteryLocked   = _rules.LowBatteryLocked,
                TuningPreset       = CurrentTuningPreset,
                Smu                = LastSmu,
                MaxFreqMhz         = CurrentMaxFreqMhz,
                BrightnessPct      = CurrentBrightness,
                FnLockOn           = FnLockOn,
                MicMuted           = MicMuted,
                KeepAwakeOn        = KeepAwakeOn,
                KbdBacklightLevel  = KbdBacklightLevel,
                KbdTimeoutSec      = KbdTimeoutSec,
                AudioMode          = AudioMode,
                EcErrorText        = EcErrorText,
                StandbyAuditNote   = StandbyAuditNote,
                NoticeText         = LastNotice,
                NoticeIsError      = LastNoticeIsError,
                InWorkWindow       = SettingsStore.IsInWorkWindow(DateTime.Now)
            };
            _ring.CopyTo(s);
            return s;
        }

        public void ShowNotice(string msg, bool isError)
        {
            LastNotice = msg;
            LastNoticeIsError = isError;
            LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(isError ? 4.5 : 3.0);
            NotifyUiUpdated();
        }

        public void DismissNotice()
        {
            LastNotice = null;
            LastNoticeIsError = false;
            StandbyAuditNote = null;
            NotifyUiUpdated();
        }

        private void PushTelemetrySample(HardwareTelemetry t)
        {
            _lastFastCpuLoad = t.CpuLoadPct;
            double graphW = (!t.OnAc && t.SystemWatts > 0.2)
                ? t.SystemWatts
                : (t.CpuPackageWatts > 0.1 ? t.CpuPackageWatts : 0);
            _lastFastPowerW = graphW;
            _lastFastOnAc   = t.OnAc;

            int maxT = t.CpuTempC;
            if (t.GpuTempC > maxT) maxT = t.GpuTempC;
            if (t.BoardTempC > maxT) maxT = t.BoardTempC;
            if (t.SocTempC > maxT) maxT = t.SocTempC;
            _lastFastTempC = (maxT > 0) ? maxT : -1;

            _ring.Push(
                t.CpuLoadPct,
                graphW > 0.05 ? graphW : double.NaN,
                t.PowerWatts,
                t.CpuFreqGhz > 0.1 ? t.CpuFreqGhz : double.NaN,
                maxT > 0 ? (double)maxT : double.NaN,
                t.DiskReadMBs + t.DiskWriteMBs,
                t.NetDownKBs + t.NetUpKBs);

            EvaluateRules(t, maxT);
        }

        private void EvaluateRules(HardwareTelemetry t, int maxTempC)
        {
            int pct = LastPower.Percent >= 0 ? LastPower.Percent : t.BatteryPercent;
            List<RuleAction> actions = _rules.Evaluate(
                t.OnAc,
                t.IsCharging,
                pct,
                maxTempC,
                t.PowerWatts,
                t.CpuPackageWatts,
                t.PdContractWatts,
                SettingsStore.GetLowBatteryLockEnabled(),
                SettingsStore.GetSmartAlertsEnabled(),
                DateTime.UtcNow);

            for (int i = 0; i < actions.Count; i++)
            {
                RuleAction a = actions[i];
                if (a.Kind == RuleActionKind.ForcePowerSaverLowBat)
                {
                    if (CurrentPerfTier != PerfTier.QuietMeeting)
                    {
                        HardwareControls.ApplyPerfTier(PerfTier.QuietMeeting, false);
                        CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(false);
                    }
                    if (!string.IsNullOrEmpty(a.Message)) ShowNotice(a.Message, false);
                }
                else if (a.Kind == RuleActionKind.NotifyHighTemp || a.Kind == RuleActionKind.NotifySlowCharger)
                {
                    if (!string.IsNullOrEmpty(a.Message)) ShowNotice(a.Message, a.IsError);
                }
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

            _ring.Push(
                load,
                graphW > 0.05 ? graphW : double.NaN,
                batRateW,
                double.NaN,
                tempC > 0 ? (double)tempC : double.NaN,
                diskMBs,
                dnKBs + upKBs);

            UpdateTrayVisuals(!HasLimit);
        }

        private void InitializeHardwareAsync(bool startHidden)
        {
            LastPower = WmiBatteryClient.GetBatteryPowerStatus();
            _lastOnAc = LastPower.OnAc;

            if (SettingsStore.GetMeetingAutoEnabled())
                HardwareControls.EnsureMeetingEnergySaverPolicy(true);

            LastDisplay = HardwareControls.QueryDisplayTopology();
            if (LastPower.OnAc && LastDisplay.HasInternalPanel && LastDisplay.CurrentHz > 60)
                _savedAcHz = LastDisplay.CurrentHz;
            else if (LastDisplay.HasInternalPanel && LastDisplay.MaxHz > 60)
                _savedAcHz = LastDisplay.MaxHz;

            CurrentBrightness = WmiBatteryClient.GetBrightness();
            if (LastPower.OnAc && CurrentBrightness >= 50)
                SettingsStore.SetSavedAcBrightness(CurrentBrightness);

            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(LastPower.OnAc);
            _savedAcPerfTier = HardwareControls.ReadCurrentPerfTier(true);
            CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(LastPower.OnAc);
            LastSmu = SmuTuner.Read();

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
            if (e.Button == Forms.MouseButtons.Left) _dispatcher.BeginInvoke((Action)ToggleFlyout);
            else if (e.Button == Forms.MouseButtons.Right) _dispatcher.BeginInvoke((Action)ShowFluentContextMenu);
        }

        public void ShowFlyout()
        {
            if (_ctxMenu != null && _ctxMenu.IsVisible) { try { _ctxMenu.Close(); } catch { } }
            _trimTimer.Stop();
            ProcessEfficiencyHelper.SetEcoMode(false);

            if (_flyout == null)
            {
                _flyout = new PanelWindow(this);
                _flyout.IsVisibleChanged += delegate
                {
                    if (!_flyout.IsVisible) _trimTimer.Start();
                };
            }

            _flyout.OpenAtActiveTrayScreen();
            RefreshAllAsync(false);
        }

        public void ToggleFlyout()
        {
            if (_flyout != null && _flyout.IsVisible)
                _flyout.HideFlyout();
            else if (_flyout == null || (DateTime.UtcNow - _flyout.LastDeactivateUtc).TotalMilliseconds > 220)
                ShowFlyout();
        }

        private void ShowFluentContextMenu()
        {
            if (_flyout != null && _flyout.IsVisible) _flyout.HideFlyout();
            if (_ctxMenu != null) { try { _ctxMenu.Close(); } catch { } }

            ChargeControlMode mode = SettingsStore.GetMode();
            string hzText = (LastDisplay.HasInternalPanel && !LastDisplay.IsCloned && LastDisplay.MaxHz > LastDisplay.MinHz)
                ? string.Format("刷新率 · {0} Hz", LastDisplay.CurrentHz)
                : null;

            var items = new List<FluentMenuItem>
            {
                new FluentMenuItem { IconGlyph = "\uEC4A", Text = "省电模式", IsChecked = CurrentPerfTier == PerfTier.QuietMeeting, OnClick = delegate { SetPerfTierAsync(PerfTier.QuietMeeting); } },
                new FluentMenuItem { IconGlyph = "\uE950", Text = "平衡模式", IsChecked = CurrentPerfTier == PerfTier.BalancedOffice, OnClick = delegate { SetPerfTierAsync(PerfTier.BalancedOffice); } },
                new FluentMenuItem { IconGlyph = "\uE945", Text = "高能模式", IsChecked = CurrentPerfTier == PerfTier.FullBoost, OnClick = delegate { SetPerfTierAsync(PerfTier.FullBoost); } },
                FluentMenuItem.Separator(),
                new FluentMenuItem { IconGlyph = "\uE83F", Text = "充电 · 自适应", IsChecked = mode == ChargeControlMode.Adaptive, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.Adaptive); } },
                new FluentMenuItem { IconGlyph = "\uEA18", Text = "充电 · 保护", IsChecked = mode == ChargeControlMode.Protect70, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.Protect70); } },
                new FluentMenuItem { IconGlyph = "\uEBA7", Text = "充电 · 充满一次", IsChecked = mode == ChargeControlMode.FullOnce, OnClick = delegate { SwitchChargeModeAsync(ChargeControlMode.FullOnce); } },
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
                    if ((DateTime.UtcNow - _lastSampleUtc).TotalMilliseconds < 800) return;
                    _lastSampleUtc = DateTime.UtcNow;
                }
                LastPower = WmiBatteryClient.GetBatteryPowerStatus();
                LastTelemetry = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
                PushTelemetrySample(LastTelemetry);
                NotifyUiUpdated();
            });
        }

        public void RefreshSmuOnlyAsync()
        {
            Task.Run(delegate
            {
                LastSmu = SmuTuner.Read();
                NotifyUiUpdated();
            });
        }

        public void SwitchChargeModeAsync(ChargeControlMode mode)
        {
            ChargeControlMode cur = SettingsStore.GetMode();
            if (mode == ChargeControlMode.FullOnce && cur != ChargeControlMode.FullOnce)
                SettingsStore.SetPrevChargeMode(cur);

            SettingsStore.SetMode(mode);
            if (mode == ChargeControlMode.FullOnce)
            {
                SettingsStore.SetFullUntilUtc(DateTime.UtcNow.AddHours(FullOnceHours));
                SettingsStore.SetFullReachedHigh(false);
                ShowNotice("已开启充满一次，充满或拔电后自动恢复", false);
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
            if (_rules.LowBatteryLocked && target != PerfTier.QuietMeeting)
            {
                ShowNotice("电量低于 20%，已锁定省电模式", false);
                return;
            }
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
                    ShowNotice("性能档位写入未生效，需要管理员权限", true);
                }
                LastTelemetry = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
                PushTelemetrySample(LastTelemetry);
                NotifyUiUpdated();
            });
        }

        public void ApplyTuningPresetAsync(TuningPreset preset)
        {
            CurrentTuningPreset = preset;
            SettingsStore.SetTuningPreset((int)preset);
            NotifyUiUpdated();

            Task.Run(delegate
            {
                int st, fa, sl, tc, fm;
                SmuTuner.GetPresetParams(preset, out st, out fa, out sl, out tc, out fm);
                bool onAc = WmiBatteryClient.GetBatteryPowerStatus().OnAc;

                bool freqOk = HardwareControls.SetMaxProcessorFreqMhz(onAc, fm);
                CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(onAc);

                bool smuOk;
                SmuTuner.ApplyWithStatus(st, fa, sl, tc, out smuOk);
                LastSmu = SmuTuner.Read();

                if (smuOk)
                    ShowNotice("已应用调优预设：" + SmuTuner.FormatPresetName(preset), false);
                else if (freqOk)
                    ShowNotice("已应用频率上限，功耗墙需要管理员权限", false);
                else
                    ShowNotice("调优写入失败", true);

                NotifyUiUpdated();
            });
        }

        public void ApplyCustomTuningAsync(int stapmW, int fastW, int slowW, int tctlC, int maxFreqMhz)
        {
            SettingsStore.SetTuneStapmW(stapmW);
            SettingsStore.SetTuneFastW(fastW);
            SettingsStore.SetTuneSlowW(slowW);
            SettingsStore.SetTuneTctlC(tctlC);
            SettingsStore.SetTuneMaxFreqMhz(maxFreqMhz);
            ApplyTuningPresetAsync(TuningPreset.Custom);
        }

        public void ResetTuningFactoryAsync()
        {
            CurrentTuningPreset = TuningPreset.Balanced;
            SettingsStore.SetTuningPreset((int)TuningPreset.Balanced);
            SettingsStore.SetTuneMaxFreqMhz(0);

            Task.Run(delegate
            {
                bool onAc = WmiBatteryClient.GetBatteryPowerStatus().OnAc;
                HardwareControls.SetMaxProcessorFreqMhz(onAc, 0);
                CurrentMaxFreqMhz = 0;
                bool ok;
                SmuTuner.ApplyWithStatus(35, 54, 45, 100, out ok);
                LastSmu = SmuTuner.Read();
                ShowNotice("已恢复出厂功耗墙与频率策略", false);
                NotifyUiUpdated();
            });
        }

        public void ToggleRefreshRateAsync()
        {
            SetRefreshRateTargetAsync(!(LastDisplay.CurrentHz > LastDisplay.MinHz));
        }

        public void SetRefreshRateTargetAsync(bool wantHigh)
        {
            Task.Run(delegate
            {
                DisplayTopologyInfo d = HardwareControls.QueryDisplayTopology();
                LastDisplay = d;
                if (!d.HasInternalPanel) { ShowNotice("当前未启用内屏", true); return; }
                if (d.IsCloned) { ShowNotice("复制显示模式暂不修改刷新率", true); return; }
                if (d.MaxHz > d.MinHz)
                {
                    int target = wantHigh ? d.MaxHz : d.MinHz;
                    if (HardwareControls.SetDisplayRefreshRate(d.InternalDeviceName, target, d.SupportedRates))
                    {
                        LastDisplay = HardwareControls.QueryDisplayTopology();
                        if (WmiBatteryClient.GetBatteryPowerStatus().OnAc && target > 60) _savedAcHz = target;
                    }
                    else ShowNotice("切换刷新率失败", true);
                }
                NotifyUiUpdated();
            });
        }

        public void SetBrightnessAsync(int pct)
        {
            CurrentBrightness = Math.Max(10, Math.Min(100, pct));
            Task.Run(delegate
            {
                if (WmiBatteryClient.SetBrightness(CurrentBrightness))
                {
                    if (WmiBatteryClient.GetBatteryPowerStatus().OnAc && CurrentBrightness >= 40)
                        SettingsStore.SetSavedAcBrightness(CurrentBrightness);
                }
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
                    ShowNotice("切换 Fn 键锁失败，需要管理员权限", true);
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
                if (!ok) ShowNotice("麦克风静音操作失败", true);
                NotifyUiUpdated();
            });
        }

        public void ToggleKeepAwake()
        {
            bool target = !KeepAwakeOn;
            if (HardwareControls.SetKeepAwake(target)) KeepAwakeOn = target;
            else ShowNotice("设置保持亮屏失败", true);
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
            SetAudioModeAsync((NahimicAudioMode)(((int)AudioMode + 1) % 4));
        }

        public void SetAudioModeAsync(NahimicAudioMode next)
        {
            if (AudioMode == NahimicAudioMode.Unavailable) return;
            NahimicAudioMode prev = AudioMode;
            AudioMode = next;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                bool ok = NahimicController.ApplyMode(next);
                NahimicAudioMode real = NahimicController.ReadCurrentMode();
                AudioMode = (real != NahimicAudioMode.Unavailable) ? real : (ok ? next : prev);
                if (!ok) ShowNotice("切换 Nahimic 音效失败", true);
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
                    ShowNotice("设置键盘背光失败，需要管理员权限", true);
                    NotifyUiUpdated();
                }
            });
        }

        public void CycleKeyboardBacklightLevelAsync()
        {
            SetKeyboardBacklightLevelAsync((KbdBacklightLevel + 1) % 3);
        }

        public void CycleKeyboardTimeoutAsync()
        {
            int prev = KbdTimeoutSec;
            int[] steps = new int[] { 15, 60, 300, 0 };
            int next = 15;
            for (int i = 0; i < steps.Length; i++)
                if (KbdTimeoutSec == steps[i]) { next = steps[(i + 1) % steps.Length]; break; }
            KbdTimeoutSec = next;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                bool ok = HardwareControls.SetKeyboardTimeoutSeconds(next);
                int real = HardwareControls.GetKeyboardTimeoutSeconds();
                KbdTimeoutSec = (real >= 0) ? real : (ok ? next : prev);
                if (!ok) ShowNotice("设置自动熄灭失败，需要管理员权限", true);
                NotifyUiUpdated();
            });
        }

        public void SetMeetingAutoEnabledAsync(bool enabled)
        {
            SettingsStore.SetMeetingAutoEnabled(enabled);
            Task.Run(delegate { HardwareControls.EnsureMeetingEnergySaverPolicy(enabled); });
        }

        public string BuildAllReadingsText()
        {
            HardwareTelemetry t = LastTelemetry;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("MagicHub 硬件读数快照  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("----------------------------------------");
            sb.AppendFormat("处理器: 负载 {0}% | 主频 {1:F2} GHz | 封装功耗 {2:F1} W | 温度 {3} ℃\r\n", t.CpuLoadPct, t.CpuFreqGhz, t.CpuPackageWatts, t.CpuTempC);
            if (LastSmu != null && LastSmu.Ok)
                sb.AppendFormat("SMU 限制: 持续 {0:F0} W | 瞬时 {1:F0} W | 慢速 {2:F0} W | 温度墙 {3:F0} ℃\r\n", LastSmu.StapmLimit, LastSmu.FastLimit, LastSmu.SlowLimit, LastSmu.TctlTemp);
            sb.AppendFormat("核显: 图形 {0}% | 专用显存 {1} MB | 共享内存 {2} MB\r\n", t.GpuLoadPct, t.GpuDedMemMb, t.GpuSharedMemMb);
            sb.AppendFormat("内存: {0:F1} / {1:F1} GB ({2}%)\r\n", t.RamUsedGb, t.RamTotalGb, t.RamLoadPct);
            sb.AppendFormat("风扇: 左 {0} 转 | 右 {1} 转\r\n", t.Fan0Rpm, t.Fan1Rpm);
            sb.AppendFormat("温区(℃): 处理器 {0} | 核显 {1} | 主板 {2} | 供电 {3} | 内存 {4} | 充电 {5} | 掌托 {6} | 电芯 {7}\r\n",
                t.CpuTempC, t.GpuTempC, t.BoardTempC, t.SocTempC, t.MemTempC, t.ChargerTempC, t.PalmTempC, t.BatteryTempC);
            sb.AppendFormat("供电: {0} | PD {1:F0}V/{2:F2}A ({3}W) | 电池 {4}% | 净功率 {5:F1}W | {6:F2}V {7}mA\r\n",
                t.OnAc ? "插电" : "离电", t.PdVolts, t.PdCurrentAmps, t.PdContractWatts, LastPower.Percent, t.PowerWatts, t.BatteryVolts, t.BatteryCurrentMa);
            sb.AppendFormat("电池档案: 健康度 {0:F1}% | 满充 {1} mWh | 设计 {2} mWh | 循环 {3} 次\r\n", t.HealthPercent, t.FullCapMwh, t.DesignCapMwh, t.CycleCount);
            sb.AppendFormat("存储: C 盘可用 {0:F1}/{1:F1} GB | 读 {2:F1} MB/s | 写 {3:F1} MB/s\r\n", t.DiskCFreeGb, t.DiskCTotalGb, t.DiskReadMBs, t.DiskWriteMBs);
            sb.AppendFormat("网络: {0} {1} Mbps | 下行 {2:F0} KB/s | 上行 {3:F0} KB/s\r\n", t.NetKind, t.NetLinkMbps, t.NetDownKBs, t.NetUpKBs);
            return sb.ToString();
        }

        private void OnMinuteTick()
        {
            LastPower = WmiBatteryClient.GetBatteryPowerStatus();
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
                                StandbyAuditNote = string.Format("上次待机 {0:F1} 小时耗电 {1:F0}%，平均 {2:F1} W", hrs, dropPct, avgW);
                        }
                    }
                }
                _screenOffUtc = null;
                _screenOffMwh = -1;

                _lastWakeSyncUtc = DateTime.UtcNow;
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

                    // 充满一次：拔电或充饱后插回，自动恢复之前的充电模式
                    if (SettingsStore.GetMode() == ChargeControlMode.FullOnce && (!cur.OnAc || SettingsStore.GetFullReachedHigh()))
                    {
                        ChargeControlMode restore = SettingsStore.GetPrevChargeMode();
                        SettingsStore.SetMode(restore);
                        SettingsStore.SetFullUntilUtc(null);
                        SettingsStore.SetFullReachedHigh(false);
                        _ecMismatchCount = 0;
                        ShowNotice("充满一次已结束，已恢复原充电模式", false);
                    }

                    // 拔电自动切省电，插电恢复之前档位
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
                                string tName = (restoreTier == PerfTier.QuietMeeting) ? "省电" : (restoreTier == PerfTier.FullBoost ? "高能" : "平衡");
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
            if (DateTime.UtcNow > _pendingDisplayExpireUtc) { _pendingDisplayAction = 0; return; }

            int action = _pendingDisplayAction;
            Task.Run(delegate
            {
                DisplayTopologyInfo d = HardwareControls.QueryDisplayTopology();
                LastDisplay = d;
                if (!d.HasInternalPanel) return;

                if (action == 1)
                {
                    int nowBr = WmiBatteryClient.GetBrightness();
                    int meetBr = SettingsStore.GetMeetingBrightness();
                    if (nowBr > meetBr) SettingsStore.SetSavedAcBrightness(nowBr);
                    bool brOk = WmiBatteryClient.SetBrightness(meetBr);
                    if (brOk) CurrentBrightness = meetBr;

                    if (d.CurrentHz > d.MinHz && d.SupportedRates.Contains(d.MinHz))
                    {
                        _savedAcHz = d.CurrentHz;
                        HardwareControls.SetDisplayRefreshRate(d.InternalDeviceName, d.MinHz, d.SupportedRates);
                    }
                    if (brOk || nowBr < 0) _pendingDisplayAction = 0;
                }
                else if (action == 2)
                {
                    int savedBr = SettingsStore.GetSavedAcBrightness();
                    if (WmiBatteryClient.SetBrightness(savedBr)) CurrentBrightness = savedBr;
                    int targetHz = d.SupportedRates.Contains(_savedAcHz) ? _savedAcHz : d.MaxHz;
                    if (targetHz > d.CurrentHz)
                        HardwareControls.SetDisplayRefreshRate(d.InternalDeviceName, targetHz, d.SupportedRates);
                    _pendingDisplayAction = 0;
                }

                LastDisplay = HardwareControls.QueryDisplayTopology();
                NotifyUiUpdated();
            });
        }

        private void SyncEcAndHardwareSnapshot(bool forceCheck)
        {
            SyncEcOnly(forceCheck);
            LastDisplay = HardwareControls.QueryDisplayTopology();
            BiosTurboActive = HardwareControls.GetBiosTurboMode();
            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(LastPower.OnAc);
            CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(LastPower.OnAc);

            int br = WmiBatteryClient.GetBrightness();
            if (br >= 0) CurrentBrightness = br;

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
                if (LastPower.Percent >= 98) SettingsStore.SetFullReachedHigh(true);
                DateTime? until = SettingsStore.GetFullUntilUtc();
                if (LastPower.Percent >= 99 || !until.HasValue || nowUtc >= until.Value)
                {
                    mode = SettingsStore.GetPrevChargeMode();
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
                targetLower = 60; targetUpper = 80;
            }
            else if (mode == ChargeControlMode.Custom)
            {
                SettingsStore.GetCustomRange(out targetLower, out targetUpper);
            }
            else // 自适应：工作时段（工作日/周末分别配置）上限 80%，其余 100%
            {
                if (SettingsStore.IsInWorkWindow(nowLocal))
                {
                    targetLower = 75; targetUpper = 80;
                }
                else
                {
                    targetLower = 0; targetUpper = 100;
                    wantDisableLimit = true;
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

            string lim = HasLimit ? (LastLimit.Upper == 100 && LastLimit.Lower == 0 ? "100%" : string.Format("{0}–{1}%", LastLimit.Lower, LastLimit.Upper)) : "--";
            string pwrPart = (_lastFastPowerW > 0.2)
                ? (_lastFastOnAc ? string.Format(" 封装 {0:F1}W", _lastFastPowerW) : string.Format(" 整机 {0:F1}W", _lastFastPowerW))
                : "";
            string tempPart = (_lastFastTempC > 0) ? (" " + _lastFastTempC + "℃") : "";
            string tip = string.Format("MagicHub · 负载 {0}%{1}{2} · 电量 {3}% 上限 {4}", _lastFastCpuLoad, pwrPart, tempPart, LastPower.Percent, lim);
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
            _bootTuneTimer.Stop();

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
