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
        // 监听当前会话显示状态（支持本地与 RDP），不再用仅限物理主屏的 GUID_CONSOLE_DISPLAY_STATE
        private static Guid GUID_SESSION_DISPLAY_STATUS = new Guid("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");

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
                        if (ps.PowerSetting == GUID_SESSION_DISPLAY_STATUS)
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
        private readonly EventWaitHandle _exitEvent;
        private readonly PowerMessageWindow _msgWin;
        private readonly IntPtr _powerNotifyHandle;
        private readonly NativeTrayIcon _trayIcon;
        private string _lastIconKey = "";

        private PanelWindow _flyout;
        private FluentContextMenuWindow _ctxMenu;

        private readonly DispatcherTimer _minuteTimer;
        private readonly DispatcherTimer _trayCpuTimer;
        private readonly DispatcherTimer _trayAnimTimer;
        private readonly DispatcherTimer _displayDebounceTimer;
        private readonly DispatcherTimer _trimTimer;
        private readonly DispatcherTimer _bootTuneTimer;

        private readonly object _sampleLock = new object();
        private DateTime _lastSampleUtc = DateTime.MinValue;
        private DateTime _lastRingPushUtc = DateTime.MinValue;
        private DateTime _lastSmuRefreshUtc = DateTime.MinValue;
        private DateTime _lastUsageSampleUtc = DateTime.MinValue;
        private readonly TelemetryRingBuffer _ring = new TelemetryRingBuffer(30);
        private readonly RulesEngine _rules = new RulesEngine();
        private readonly AdaptiveChargeEngine _adaptive = new AdaptiveChargeEngine(true);
        private readonly UsageTracker _usage = new UsageTracker(true);
        private AdaptiveDecision _lastAdaptive = new AdaptiveDecision();
        private List<LogicalDriveSample> _lastDrives = new List<LogicalDriveSample>();
        private List<PhysicalDiskSmartSample> _lastSmarts = new List<PhysicalDiskSmartSample>();
        private UsageSummary _lastUsage = new UsageSummary();
        private TrayIconStyle _trayIconStyle = TrayIconStyle.Sparkline;
        private volatile TrayPulseKind _currentTrayPulse = TrayPulseKind.None;
        private int _trayAnimPhase;
        private DateTime _highCpuStartUtc = DateTime.MinValue;
        private DateTime _highMemStartUtc = DateTime.MinValue;
        private volatile bool _focusHighLoad;
        private volatile bool _focusHighMem;
        private volatile bool _focusLowDisk;
        private volatile bool _focusSmartWarn;
        private volatile bool _focusHighUsage;
        private string _ackDiskFocusDay = "";
        private string _ackUsageFocusDay = "";
        private readonly object _fanOpLock = new object();
        private int _fanOpSeq;
        private volatile bool _panelVisible;
        private bool _ecErrorDismissed;
        private string _lastEcErrorRaw;
        private DeviceCapabilities? _capabilitiesOverride;
        private GpuSample _testGpuOverride;
        private List<FanChannelSample> _testFansOverride;
        private bool? _testAbAvailableOverride;
        private bool[] _testAbSlotsOverride;
        private int? _testAbActiveOverride;
        private int[] _testAbBindingsOverride;
        private GpuSample _lastPrimaryGpu;
        private List<FanChannelSample> _lastFans;
        private DateTime _lastFanTickUtc = DateTime.MinValue;
        private DateTime _lastDimmTempUtc = DateTime.MinValue;
        private int _lastDimmTempC = -1;
        private string _lastDimmTempDetail = "";
        private int _lastSysBoardTempC = -1;
        private string _testDimmTempDetailOverride;
        private List<DataSourceStatusItem> _testDataSourcesOverride;
        private bool? _testElevatedOverride;
        private bool _hotplugProbePending;

        private int _lastFastCpuLoad = 0;
        private double _lastFastPowerW = 0;
        private bool _lastFastOnAc = true;
        private int _lastFastTempC = -1;

        public HardwareContext Hw { get; private set; }
        public DeviceCapabilities EffectiveCapabilities
        {
            get
            {
                if (_capabilitiesOverride.HasValue) return _capabilitiesOverride.Value;
                return (Hw != null) ? Hw.Capabilities : DeviceCapabilities.None;
            }
        }
        private bool HasTrayError
        {
            get
            {
                return EffectiveCapabilities.HasFlag(DeviceCapabilities.HasChargeLimit) && !HasLimit;
            }
        }

        internal void SetCapabilitiesOverrideForTest(DeviceCapabilities? caps)
        {
            _capabilitiesOverride = caps;
            NotifyUiUpdated();
        }

        internal void SetDesktopGpuFanSnapshotForTest(GpuSample gpu, List<FanChannelSample> fans)
        {
            _testGpuOverride = gpu;
            _testFansOverride = fans;
            NotifyUiUpdated();
        }

        internal void SetAfterburnerStateForTest(bool? available, bool[] slots, int? activeProfile, int[] bindings)
        {
            _testAbAvailableOverride = available;
            _testAbSlotsOverride = slots;
            _testAbActiveOverride = activeProfile;
            _testAbBindingsOverride = bindings;
            NotifyUiUpdated();
        }

        internal void SetQuietFluentExtrasForTest(string dimmDetail, List<DataSourceStatusItem> dataSources, bool? elevated)
        {
            _testDimmTempDetailOverride = dimmDetail;
            _testDataSourcesOverride = dataSources;
            _testElevatedOverride = elevated;
            NotifyUiUpdated();
        }

        public FanPreset CurrentFanPreset { get; private set; }
        public FanTempSourceMode CurrentFanTempSource { get; private set; }
        public bool FanLinkedToPerf { get; private set; }
        public int ActiveAfterburnerProfile { get; private set; }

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
        public bool? FnLockOn { get; private set; }
        public bool MicAvailable { get; private set; }
        public bool MicMuted { get; private set; }
        public bool KeepAwakeOn { get; private set; }
        public int KbdTimeoutSec { get; private set; }
        public int KbdBacklightLevel { get; private set; }
        public NahimicAudioMode AudioMode { get; private set; }
        public string EcErrorText { get; private set; }
        public string StandbyAuditNote { get; private set; }

        public event Action StateUpdated;

        private volatile bool _isScreenOn = true;
        private volatile bool _isSessionDisconnected;
        private volatile bool _isSessionLocked;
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
        private int _bootTuneAppliedInt;
        private int _bgTickBusy;
        private volatile bool _smuLimitsManagedByApp;
        private volatile bool _tuningPending;
        private DateTime _lastSmuDriftFixUtc = DateTime.MinValue;
        private int _smuApplySeq;
        private volatile bool _fanAutoPaused;
        private bool _disposed;

        public bool TuningPending { get { return _tuningPending; } }

        public TrayHost(bool startHidden, EventWaitHandle showEvent)
            : this(startHidden, showEvent, null)
        {
        }

        public TrayHost(bool startHidden, EventWaitHandle showEvent, EventWaitHandle exitEvent)
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            _showEvent = showEvent;
            _exitEvent = exitEvent;
            EcErrorText = null;
            KbdTimeoutSec = -1;
            KbdBacklightLevel = -1;
            FnLockOn = null;
            CurrentPerfTier = PerfTier.BalancedOffice;
            CurrentTuningPreset = (TuningPreset)SettingsStore.GetTuningPreset();
            CurrentBrightness = -1;

            Hw = HardwareContext.Create(null, true);
            CurrentFanPreset = (FanPreset)SettingsStore.GetFanPreset();
            CurrentFanTempSource = (FanTempSourceMode)SettingsStore.GetFanTempSource();
            FanLinkedToPerf = SettingsStore.GetFanLinkedToPerf();
            ActiveAfterburnerProfile = SettingsStore.GetActiveAfterburnerProfile();
            _fanAutoPaused = SettingsStore.GetFanAutoPaused();
            if (Hw != null && Hw.FanService != null)
            {
                Hw.FanService.LinkedToPerfTier = FanLinkedToPerf;
                Hw.FanService.SetTempSourceMode(CurrentFanTempSource);
                Hw.FanService.ApplyPreset(CurrentFanPreset);
                Hw.FanService.Enabled = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl) && !_fanAutoPaused;
            }
            HardwareControls.SkipGpuPdh = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu);
            HardwareControls.HasHonorWmi = (Hw != null && Hw.Fingerprint != null && Hw.Fingerprint.HasHonorWmi);

            ProcessEfficiencyHelper.SetEcoMode(true);

            _msgWin = new PowerMessageWindow();
            _msgWin.ScreenStateChanged += OnScreenStateChanged;
            _msgWin.SystemResumed += OnSystemResumed;
            _powerNotifyHandle = RegisterPowerSettingNotification(_msgWin.Handle, ref GUID_SESSION_DISPLAY_STATUS, 0);

            _trayIconStyle = (TrayIconStyle)SettingsStore.GetTrayIconStyle();

            // 仅在持续高负载且会话可见时启动的柔和呼吸动画定时器（500ms × 6 相位，常态完全停止）
            _trayAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _trayAnimTimer.Tick += delegate
            {
                if (_disposed || _currentTrayPulse == TrayPulseKind.None || !IsUiSessionActive())
                {
                    _trayAnimTimer.Stop();
                    _trayAnimPhase = 0;
                    return;
                }
                _trayAnimPhase = (_trayAnimPhase + 1) % 6;
                UpdateTrayVisuals(HasTrayError);
            };

            _trayIcon = new NativeTrayIcon();
            _trayIcon.LeftClick += delegate { _dispatcher.BeginInvoke((Action)ToggleFlyout); };
            _trayIcon.RightClick += delegate { _dispatcher.BeginInvoke((Action)ShowFluentContextMenu); };
            UpdateTrayVisuals(false);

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
                if (_hotplugProbePending)
                {
                    _hotplugProbePending = false;
                    RefreshHotplugDisplayAsync();
                }
            };

            _trimTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            _trimTimer.Tick += delegate
            {
                _trimTimer.Stop();
                if (_flyout == null || !_flyout.IsVisible)
                    ProcessEfficiencyHelper.SetEcoMode(true);
            };

            // 开机延迟自动应用调优预设（仅 --tray 后台自启时启用定时器；前台启动由 InitializeHardwareAsync 串行处理）
            _bootTuneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
            _bootTuneTimer.Tick += delegate
            {
                _bootTuneTimer.Stop();
                if (SettingsStore.GetTuneAutoApplyBoot()
                    && IsEffectivelyOnAc(LastPower)
                    && !_rules.LowBatteryLocked
                    && Interlocked.Exchange(ref _bootTuneAppliedInt, 1) == 0)
                {
                    TuningPreset saved = (TuningPreset)SettingsStore.GetTuningPreset();
                    if (saved != TuningPreset.Balanced) ApplyTuningPresetAsync(saved);
                }
            };
            if (startHidden && SettingsStore.GetTuneAutoApplyBoot()) _bootTuneTimer.Start();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;

            StartShowListenerThread();

            Task.Run(delegate { InitializeHardwareAsync(startHidden); });
        }

        public HubState BuildSnapshot()
        {
            AdaptiveDecision ad = _lastAdaptive ?? _adaptive.Evaluate(DateTime.Now, DateTime.UtcNow);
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
                TuningPending      = _tuningPending,
                Smu                = LastSmu,
                MaxFreqMhz         = CurrentMaxFreqMhz,
                BrightnessPct      = CurrentBrightness,
                FnLockOn           = FnLockOn,
                MicAvailable       = MicAvailable,
                MicMuted           = MicMuted,
                KeepAwakeOn        = KeepAwakeOn,
                KbdBacklightLevel  = KbdBacklightLevel,
                KbdTimeoutSec      = KbdTimeoutSec,
                AudioMode          = AudioMode,
                EcErrorText        = _ecErrorDismissed ? null : EcErrorText,
                StandbyAuditNote   = StandbyAuditNote,
                NoticeText         = LastNotice,
                NoticeIsError      = LastNoticeIsError,
                InWorkWindow       = !ad.WantPrecharge,
                AdaptiveSummary    = ad.StatusSummary,
                AdaptivePrecharging = ad.WantPrecharge,
                Capabilities       = EffectiveCapabilities,
                ProfileId          = (Hw != null && Hw.Profile != null) ? Hw.Profile.Id : "",
                ProfileDisplayName = (Hw != null && Hw.Profile != null) ? Hw.Profile.DisplayName : "",
                ThermalZones       = BuildThermalZoneSamples(LastTelemetry),
                Fans               = BuildEffectiveFans(LastTelemetry),
                Gpus               = BuildGpuSamples(LastTelemetry),
                FanPreset                = CurrentFanPreset,
                FanTempSource            = CurrentFanTempSource,
                FanLinkedToPerf          = FanLinkedToPerf,
                FanControlActive         = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl) && !_fanAutoPaused,
                PrimaryGpu               = GetEffectivePrimaryGpu(),
                AfterburnerAvailable     = GetEffectiveAbAvailable(),
                AfterburnerSlots         = GetEffectiveAbSlots(),
                ActiveAfterburnerProfile = GetEffectiveAbActiveProfile(),
                AfterburnerBindings      = GetEffectiveAbBindings(),
                Drives                   = _lastDrives ?? new List<LogicalDriveSample>(),
                DiskSmarts               = _lastSmarts ?? new List<PhysicalDiskSmartSample>(),
                Usage                    = _lastUsage ?? new UsageSummary(),
                TrayIconStyle            = _trayIconStyle,
                TrayPulse                = _currentTrayPulse,
                FocusHighLoad            = _focusHighLoad,
                FocusHighMem             = _focusHighMem,
                FocusLowDisk             = _focusLowDisk,
                FocusSmartWarn           = _focusSmartWarn,
                FocusHighUsage           = _focusHighUsage,
                IsElevated               = _testElevatedOverride.HasValue ? _testElevatedOverride.Value : WmiBatteryClient.IsElevated(),
                DimmTempDetail           = (_testDimmTempDetailOverride != null) ? _testDimmTempDetailOverride : (_lastDimmTempDetail ?? ""),
                DataSources              = BuildEffectiveDataSources()
            };
            if (Hw != null && Hw.NuvotonFans != null)
            {
                s.BoardVcoreMv = Hw.NuvotonFans.LastVcoreMv;
                s.BoardV33Mv   = Hw.NuvotonFans.LastV33Mv;
                s.BoardV3sbMv  = Hw.NuvotonFans.LastV3sbMv;
                s.BoardVbatMv  = Hw.NuvotonFans.LastVbatMv;
                s.BoardVttMv   = Hw.NuvotonFans.LastVttMv;
                s.BoardVasbMv  = Hw.NuvotonFans.LastVasbMv;
            }
            _ring.CopyTo(s);
            return s;
        }

        private List<DataSourceStatusItem> BuildEffectiveDataSources()
        {
            if (_testDataSourcesOverride != null) return _testDataSourcesOverride;
            List<DataSourceStatusItem> list = new List<DataSourceStatusItem>(6);
            DeviceCapabilities caps = EffectiveCapabilities;
            bool isIntel = (Hw != null && Hw.Fingerprint != null && Hw.Fingerprint.CpuVendor == CpuVendorKind.Intel);
            bool isAmd = (Hw != null && Hw.Fingerprint != null && Hw.Fingerprint.CpuVendor == CpuVendorKind.Amd);

            if (isIntel)
            {
                bool msrOk = (Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits);
                list.Add(new DataSourceStatusItem("PawnIO IntelMSR", msrOk ? "已加载" : "未就绪", msrOk));
                bool lpcOk = (Hw != null && Hw.NuvotonFans != null && Hw.NuvotonFans.CanRead);
                list.Add(new DataSourceStatusItem("PawnIO LpcIO", lpcOk ? "已加载" : "未就绪", lpcOk));
                bool smbusOk = WinRing0Bus.Instance.HasSmbus;
                list.Add(new DataSourceStatusItem("PawnIO SmbusI801", smbusOk ? "已加载" : "未就绪", smbusOk));
            }
            if (caps.HasFlag(DeviceCapabilities.HasDiscreteGpu))
            {
                bool nvOk = (Hw != null && Hw.NvidiaGpu != null && Hw.NvidiaGpu.IsAvailable) || (_testGpuOverride != null);
                list.Add(new DataSourceStatusItem("NVIDIA NVML", nvOk ? "可用" : "不可用", nvOk));
                bool abOk = GetEffectiveAbAvailable();
                list.Add(new DataSourceStatusItem("Afterburner MAHM", abOk ? "运行中" : "未运行", abOk));
            }
            if (caps.HasFlag(DeviceCapabilities.HasChargeLimit))
            {
                bool wmiOk = HasLimit || (Hw != null && Hw.Fingerprint != null && Hw.Fingerprint.HasHonorWmi);
                list.Add(new DataSourceStatusItem("HONOR WMI", wmiOk ? "可用" : "不可用", wmiOk));
            }
            if (isAmd)
            {
                bool smuOk = SmuTuner.IsInitialized || (LastSmu != null && LastSmu.Ok);
                list.Add(new DataSourceStatusItem("AMD SMU", smuOk ? "已加载" : "未就绪", smuOk));
            }
            if (Hw != null && Hw.MorefineFan != null)
            {
                bool ecOk = Hw.MorefineFan.CanRead;
                list.Add(new DataSourceStatusItem("ITE EC", ecOk ? "已加载" : "未就绪", ecOk));
            }
            return list;
        }

        private bool GetEffectiveAbAvailable()
        {
            if (_testAbAvailableOverride.HasValue) return _testAbAvailableOverride.Value;
            return (Hw != null && Hw.Afterburner != null && Hw.Afterburner.IsAvailable)
                || EffectiveCapabilities.HasFlag(DeviceCapabilities.HasAfterburner);
        }

        private bool[] GetEffectiveAbSlots()
        {
            if (_testAbSlotsOverride != null && _testAbSlotsOverride.Length == 5)
            {
                bool[] c = new bool[5];
                Array.Copy(_testAbSlotsOverride, c, 5);
                return c;
            }
            if (Hw != null && Hw.Afterburner != null)
                return Hw.Afterburner.ReadAvailableProfiles(false);
            return new bool[5];
        }

        private int GetEffectiveAbActiveProfile()
        {
            if (_testAbActiveOverride.HasValue) return _testAbActiveOverride.Value;
            return ActiveAfterburnerProfile;
        }

        private int[] GetEffectiveAbBindings()
        {
            if (_testAbBindingsOverride != null && _testAbBindingsOverride.Length == 3)
            {
                int[] c = new int[3];
                Array.Copy(_testAbBindingsOverride, c, 3);
                return c;
            }
            return new int[]
            {
                SettingsStore.GetAfterburnerProfileForTier(0),
                SettingsStore.GetAfterburnerProfileForTier(1),
                SettingsStore.GetAfterburnerProfileForTier(2)
            };
        }

        private GpuSample GetEffectivePrimaryGpu()
        {
            if (_testGpuOverride != null) return _testGpuOverride;
            return _lastPrimaryGpu;
        }

        private List<FanChannelSample> BuildEffectiveFans(HardwareTelemetry t)
        {
            if (_testFansOverride != null) return _testFansOverride;
            if (_lastFans != null && _lastFans.Count > 0) return _lastFans;
            return BuildFanSamples(t);
        }

        private List<ThermalZoneSample> BuildThermalZoneSamples(HardwareTelemetry t)
        {
            List<ThermalZoneSample> list = new List<ThermalZoneSample>(8);
            if (t.CpuTempC > 0)     list.Add(new ThermalZoneSample("处理器", t.CpuTempC));
            if (t.GpuTempC > 0)     list.Add(new ThermalZoneSample("核显", t.GpuTempC));
            if (t.BoardTempC > 0)   list.Add(new ThermalZoneSample("主板", t.BoardTempC));
            if (t.SocTempC > 0)     list.Add(new ThermalZoneSample("供电模块", t.SocTempC));
            if (t.MemTempC > 0)     list.Add(new ThermalZoneSample("内存", t.MemTempC));
            if (t.ChargerTempC > 0) list.Add(new ThermalZoneSample("充电芯片", t.ChargerTempC));
            if (t.PalmTempC > 0)    list.Add(new ThermalZoneSample("掌托", t.PalmTempC));
            if (t.BatteryTempC > 0) list.Add(new ThermalZoneSample("电芯", t.BatteryTempC));
            return list;
        }

        private List<FanChannelSample> BuildFanSamples(HardwareTelemetry t)
        {
            List<FanChannelSample> list = new List<FanChannelSample>();
            if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanRead))
            {
                list.Add(new FanChannelSample("ec/0x0208/0", "CPU 左风扇", t.Fan0Rpm, -1, false));
                list.Add(new FanChannelSample("ec/0x0208/1", "CPU 右风扇", t.Fan1Rpm, -1, false));
            }
            return list;
        }

        private List<GpuSample> BuildGpuSamples(HardwareTelemetry t)
        {
            List<GpuSample> list = new List<GpuSample>(1);
            GpuSample eff = GetEffectivePrimaryGpu();
            if (eff != null)
            {
                list.Add(eff);
                return list;
            }
            GpuSample g = new GpuSample();
            g.Name = (Hw != null && Hw.Fingerprint != null && Hw.Fingerprint.GpuNames.Count > 0)
                ? Hw.Fingerprint.GpuNames[0]
                : "GPU";
            g.IsDiscrete = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu);
            g.Load3dPct = t.GpuLoadPct;
            g.TempC = t.GpuTempC;
            g.VramUsedMb = t.GpuDedMemMb;
            list.Add(g);
            return list;
        }

        public void ShowNotice(string msg, bool isError)
        {
            ShowNoticeInternal(msg, isError, false);
        }

        private void ShowNoticeInternal(string msg, bool isError, bool balloonIfHidden)
        {
            LastNotice = msg;
            LastNoticeIsError = isError;
            LastNoticeExpireUtc = DateTime.UtcNow.AddSeconds(isError ? 4.5 : 3.0);
            if (balloonIfHidden && !_panelVisible && !string.IsNullOrEmpty(msg) && !_disposed)
            {
                _dispatcher.BeginInvoke((Action)delegate
                {
                    try
                    {
                        if (!_disposed && _trayIcon != null)
                            _trayIcon.ShowBalloonTip(3500, "MagicHub", msg, isError);
                    }
                    catch { }
                });
            }
            NotifyUiUpdated();
        }

        public void DismissNotice()
        {
            LastNotice = null;
            LastNoticeIsError = false;
            StandbyAuditNote = null;
            _ecErrorDismissed = true;
            NotifyUiUpdated();
        }

        private void PushTelemetrySample(HardwareTelemetry t)
        {
            UpdateTelemetryAndRing(t, true);
        }

        private void UpdateTelemetryAndRing(HardwareTelemetry t, bool forceRingPush)
        {
            _lastFastCpuLoad = t.CpuLoadPct;
            bool effOnAc = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery) ? t.OnAc : true;
            double graphW = (!effOnAc && t.SystemWatts > 0.2)
                ? t.SystemWatts
                : (t.CpuPackageWatts > 0.1 ? t.CpuPackageWatts : 0);
            _lastFastPowerW = graphW;
            _lastFastOnAc   = effOnAc;

            int maxT = t.CpuTempC;
            if (t.GpuTempC > maxT) maxT = t.GpuTempC;
            if (t.BoardTempC > maxT) maxT = t.BoardTempC;
            if (t.SocTempC > maxT) maxT = t.SocTempC;
            if (t.MemTempC > maxT) maxT = t.MemTempC;
            if (t.ChargerTempC > maxT) maxT = t.ChargerTempC;
            if (t.PalmTempC > maxT) maxT = t.PalmTempC;
            if (t.BatteryTempC > maxT) maxT = t.BatteryTempC;

            // 温度历史前后台统一采用 CpuTempC（无有效值时回退核心最高温）
            int coreMaxT = GetCoreMaxTempC(t);
            int histT = (t.CpuTempC > 0) ? t.CpuTempC : coreMaxT;
            _lastFastTempC = (histT > 0) ? histT : -1;

            DateTime now = DateTime.UtcNow;
            if (forceRingPush || _lastRingPushUtc == DateTime.MinValue || (now - _lastRingPushUtc).TotalMilliseconds >= 1900)
            {
                _lastRingPushUtc = now;
                GpuSample g = GetEffectivePrimaryGpu();
                bool hasDg = (g != null && g.IsDiscrete);
                _ring.Push(
                    t.CpuLoadPct,
                    graphW > 0.05 ? graphW : double.NaN,
                    t.CpuPackageWatts > 0.05 ? t.CpuPackageWatts : double.NaN,
                    t.PowerWatts,
                    histT > 0 ? (double)histT : double.NaN,
                    t.DiskReadMBs,
                    t.DiskWriteMBs,
                    t.NetDownKBs,
                    t.NetUpKBs,
                    hasDg ? (double)g.Load3dPct : double.NaN,
                    (hasDg && g.PowerWatts >= 0.0) ? g.PowerWatts : double.NaN,
                    (hasDg && g.TempC > 0) ? (double)g.TempC : double.NaN);
            }

            EvaluateRules(t.OnAc, t.IsCharging, LastPower.Percent >= 0 ? LastPower.Percent : t.BatteryPercent, coreMaxT, t.PowerWatts, t.CpuPackageWatts, t.PdContractWatts, false);
        }

        private static int GetCoreMaxTempC(HardwareTelemetry t)
        {
            int maxT = t.CpuTempC;
            if (t.GpuTempC > maxT) maxT = t.GpuTempC;
            if (t.BoardTempC > maxT) maxT = t.BoardTempC;
            if (t.SocTempC > maxT) maxT = t.SocTempC;
            return maxT;
        }

        public void ReevaluateRulesNow()
        {
            HardwareTelemetry t = LastTelemetry;
            int coreMaxT = GetCoreMaxTempC(t);
            int pct = LastPower.Percent >= 0 ? LastPower.Percent : t.BatteryPercent;
            EvaluateRules(t.OnAc, t.IsCharging, pct, coreMaxT, t.PowerWatts, t.CpuPackageWatts, t.PdContractWatts, false);
            NotifyUiUpdated();
        }

        private void EvaluateRules(bool onAc, bool isCharging, int pct, int maxTempC, double batChargeW, double cpuPkgW, int pdContractW, bool isBackground)
        {
            bool hasBat = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery);
            _rules.BackgroundMode = isBackground;
            List<RuleAction> actions = _rules.Evaluate(
                onAc,
                hasBat && isCharging,
                hasBat ? pct : -1,
                maxTempC,
                hasBat ? batChargeW : 0,
                cpuPkgW,
                hasBat ? pdContractW : 0,
                SettingsStore.GetLowBatteryLockEnabled() && hasBat,
                SettingsStore.GetSmartAlertsEnabled(),
                DateTime.UtcNow);

            for (int i = 0; i < actions.Count; i++)
            {
                RuleAction a = actions[i];
                if (a.Kind == RuleActionKind.ForcePowerSaverLowBat)
                {
                    if (!hasBat) continue;
                    _smuLimitsManagedByApp = false;
                    if (CurrentPerfTier != PerfTier.QuietMeeting)
                    {
                        HardwareControls.ApplyPerfTier(PerfTier.QuietMeeting, false);
                        if (SmuTuner.IsInitialized)
                        {
                            int st, fa, sl, tc, fm;
                            SmuTuner.GetPresetParams(TuningPreset.Quiet, Hw != null ? Hw.Profile : null, out st, out fa, out sl, out tc, out fm);
                            bool smuOk;
                            SmuTuner.ApplyWithStatus(st, fa, sl, tc, out smuOk);
                            _lastSmuRefreshUtc = DateTime.UtcNow;
                            LastSmu = SmuTuner.Read();
                        }
                        CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(false);
                        CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(false);
                        if (CurrentTuningPreset != TuningPreset.Custom)
                            CurrentTuningPreset = TuningPreset.Quiet;
                    }
                    if (!string.IsNullOrEmpty(a.Message)) ShowNoticeInternal(a.Message, false, isBackground);
                    else NotifyUiUpdated();
                }
                else if (a.Kind == RuleActionKind.ClearLowBatLock)
                {
                    NotifyUiUpdated();
                }
                else if (a.Kind == RuleActionKind.NotifyHighTemp)
                {
                    if (!string.IsNullOrEmpty(a.Message)) ShowNoticeInternal(a.Message, a.IsError, isBackground);
                }
                else if (a.Kind == RuleActionKind.NotifySlowCharger)
                {
                    if (hasBat && !string.IsNullOrEmpty(a.Message)) ShowNoticeInternal(a.Message, a.IsError, isBackground);
                }
            }
        }

        private bool IsUiSessionActive()
        {
            if (_isSessionDisconnected || _isSessionLocked) return false;
            // RDP 会话下物理显卡常报显示器关闭，只要远程会话已连接且未锁屏，任务栏就处于可见态
            if (Forms.SystemInformation.TerminalServerSession) return true;
            return _isScreenOn;
        }

        private void OnTrayCpuTick()
        {
            if (_disposed) return;
            bool panelOpen = _panelVisible || (_flyout != null && _flyout.IsVisible);
            if (panelOpen) return;

            bool uiActive = IsUiSessionActive();
            bool needHeadlessFan = !uiActive
                && Hw != null
                && Hw.FanService != null
                && !_fanAutoPaused
                && EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl);
            if (!uiActive && !needHeadlessFan) return;

            if (Interlocked.CompareExchange(ref _bgTickBusy, 1, 0) != 0) return;

            Task.Run(delegate
            {
                try
                {
                    if (_disposed) return;

                    DateTime now = DateTime.UtcNow;
                    lock (_sampleLock)
                    {
                        // 放宽防重入下限到 1500ms，避免上一次 WMI/SMU 耗时 200~300ms 导致 2s 节拍被漏掉变成 4s 卡顿
                        if ((now - _lastSampleUtc).TotalMilliseconds < 1500) return;
                        _lastSampleUtc = now;
                    }

                    // 息屏/锁屏/RDP 断开时：跳过托盘绘图与磁盘/网络/电池轮询省电；仅在主动接管风扇时极轻量维持温控
                    if (!uiActive)
                    {
                        if (needHeadlessFan)
                        {
                            double dummyW = 0.0;
                            int dummyT = 0;
                            RefreshDesktopSensorsAndTickFans(ref dummyW, ref dummyT, now);
                        }
                        return;
                    }

                    int load = HardwareControls.ReadCpuLoadFast();
                    bool onAc;
                    double batRateW = HardwareControls.ReadBatteryRateWattsFast(out onAc);
                    double pkgW = HardwareControls.ReadCpuPackageWattsFast();
                    double diskR, diskW;
                    HardwareControls.ReadDiskRatesFast(out diskR, out diskW);
                    int ecCpuT = HardwareControls.GetEcTempC(0x00);
                    int tempC = (ecCpuT > 0) ? ecCpuT : HardwareControls.ReadCpuTempFallbackC();

                    bool netUp; string netKind; int netMbps; double dnKBs, upKBs;
                    HardwareControls.ReadPhysicalNetworkFast(out netUp, out netKind, out netMbps, out dnKBs, out upKBs);

                    BatteryPowerStatus pwr = WmiBatteryClient.GetBatteryPowerStatus();
                    LastPower = pwr;
                    bool effOnAc = IsEffectivelyOnAc(pwr);
                    if (!EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery)) onAc = true;

                    double desktopCpuW = pkgW;
                    int desktopCpuT = tempC;
                    RefreshDesktopSensorsAndTickFans(ref desktopCpuW, ref desktopCpuT, now);
                    pkgW = desktopCpuW;
                    tempC = desktopCpuT;

                    int ramPct = HardwareControls.ReadRamLoadPctFast();
                    {
                        // 2s 快采无条件同步主板/内存温度最新读数，防止首次赋值后永久卡死并拉高 SystemMax 风扇温源
                        HardwareTelemetry snapRam = LastTelemetry;
                        if (ramPct >= 0) snapRam.RamLoadPct = ramPct;
                        bool hasHonor = (Hw != null && Hw.Fingerprint != null && Hw.Fingerprint.HasHonorWmi);
                        if (!hasHonor)
                        {
                            if (Hw != null && Hw.MorefineFan != null && Hw.MorefineFan.LastTemp2C > 0 && Hw.MorefineFan.LastTemp2C < 130)
                                snapRam.BoardTempC = Hw.MorefineFan.LastTemp2C;
                            else if (_lastSysBoardTempC > 0)
                                snapRam.BoardTempC = _lastSysBoardTempC;
                            if (_lastDimmTempC > 0)
                                snapRam.MemTempC = _lastDimmTempC;
                        }
                        LastTelemetry = snapRam;
                    }

                    double graphW = (!effOnAc && batRateW < -0.2) ? Math.Abs(batRateW) : pkgW;

                    _lastFastCpuLoad = load;
                    _lastFastPowerW  = graphW;
                    _lastFastOnAc    = effOnAc;
                    _lastFastTempC   = (tempC > 0) ? tempC : -1;

                    _lastRingPushUtc = now;
                    GpuSample g = GetEffectivePrimaryGpu();
                    bool hasDg = (g != null && g.IsDiscrete);
                    _ring.Push(
                        load,
                        graphW > 0.05 ? graphW : double.NaN,
                        pkgW > 0.05 ? pkgW : double.NaN,
                        batRateW,
                        tempC > 0 ? (double)tempC : double.NaN,
                        diskR,
                        diskW,
                        dnKBs,
                        upKBs,
                        hasDg ? (double)g.Load3dPct : double.NaN,
                        (hasDg && g.PowerWatts >= 0.0) ? g.PowerWatts : double.NaN,
                        (hasDg && g.TempC > 0) ? (double)g.TempC : double.NaN);

                    EvaluateRules(effOnAc, pwr.IsCharging, pwr.Percent, tempC, batRateW, pkgW, effOnAc ? LastTelemetry.PdContractWatts : 0, true);
                    SampleUsageAndFocus(load, tempC, ramPct >= 0 ? ramPct : LastTelemetry.RamLoadPct, diskR, diskW, now);
                    if (!_disposed)
                    {
                        _dispatcher.BeginInvoke((Action)delegate
                        {
                            UpdateTrayVisuals(HasTrayError);
                            if (_ctxMenu != null && _ctxMenu.IsVisible)
                            {
                                try { _ctxMenu.SyncState(); } catch { }
                            }
                        });
                    }
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _bgTickBusy, 0);
                }
            });
        }

        private int ReadActiveBrightness(DisplayTopologyInfo disp)
        {
            if (disp.HasInternalPanel)
                return WmiBatteryClient.GetBrightness();
            if (Hw != null && Hw.ExternalDdcSupported)
                return DdcDisplayHelper.GetPrimaryBrightnessPct();
            return -1;
        }

        private void InitializeHardwareAsync(bool startHidden)
        {
            LastPower = WmiBatteryClient.GetBatteryPowerStatus();
            _lastOnAc = LastPower.OnAc;

            if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery) && SettingsStore.GetMeetingAutoEnabled())
                HardwareControls.EnsureMeetingEnergySaverPolicy(true);

            LastDisplay = HardwareControls.QueryDisplayTopology();
            if (Hw != null) Hw.RefreshDisplayCapabilities(LastDisplay, false);

            if (LastPower.OnAc && LastDisplay.HasInternalPanel && LastDisplay.CurrentHz > 60)
                _savedAcHz = LastDisplay.CurrentHz;
            else if (LastDisplay.HasInternalPanel && LastDisplay.MaxHz > 60)
                _savedAcHz = LastDisplay.MaxHz;

            CurrentBrightness = ReadActiveBrightness(LastDisplay);
            if (LastPower.OnAc && LastDisplay.HasInternalPanel && CurrentBrightness >= 50)
                SettingsStore.SetSavedAcBrightness(CurrentBrightness);

            bool effOnAc = IsEffectivelyOnAc(LastPower);
            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(effOnAc);
            _savedAcPerfTier = HardwareControls.ReadCurrentPerfTier(true);
            SyncTuningPresetWithPerfTier();
            CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(effOnAc);
            LastSmu = ReadHardwareLimitsSafe();

            bool canAutoTune = !startHidden && SettingsStore.GetTuneAutoApplyBoot()
                && effOnAc
                && !_rules.LowBatteryLocked;
            if (canAutoTune)
            {
                TuningPreset saved = (TuningPreset)SettingsStore.GetTuningPreset();
                if (saved != TuningPreset.Balanced && Interlocked.Exchange(ref _bootTuneAppliedInt, 1) == 0)
                {
                    _dispatcher.BeginInvoke((Action)delegate { _bootTuneTimer.Stop(); });
                    ApplyTuningPresetSyncForBoot(saved, effOnAc);
                }
            }

            SyncEcAndHardwareSnapshot(true);

            _dispatcher.BeginInvoke((Action)delegate
            {
                UpdateTrayVisuals(HasTrayError);
                if (!startHidden) ShowFlyout();
                else _trimTimer.Start();
            });
        }

        private void RefreshMicState()
        {
            bool avail, muted;
            int ac, cc, hr;
            HardwareControls.ProbeMicState(out avail, out muted, out ac, out cc, out hr);
            MicAvailable = avail;
            MicMuted = avail && muted;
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
                    _panelVisible = _flyout.IsVisible;
                    if (!_flyout.IsVisible) _trimTimer.Start();
                };
            }

            _panelVisible = true;
            _flyout.OpenAtActiveTrayScreen();
            RefreshAllAsync(false);
        }

        public void ToggleFlyout()
        {
            if (_flyout != null && _flyout.IsVisible)
            {
                _flyout.HideFlyout();
                _panelVisible = false;
            }
            else if (_flyout == null || (DateTime.UtcNow - _flyout.LastDeactivateUtc).TotalMilliseconds > 220)
                ShowFlyout();
        }

        private void ShowFluentContextMenu()
        {
            if (_flyout != null && _flyout.IsVisible) _flyout.HideFlyout();
            if (_ctxMenu != null) { try { _ctxMenu.Close(); } catch { } }

            LastPower = WmiBatteryClient.GetBatteryPowerStatus();
            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(IsEffectivelyOnAc(LastPower));
            LastDisplay = HardwareControls.QueryDisplayTopology();
            RefreshMicState();

            bool dark = SettingsStore.IsTaskbarDark();
            byte ar, ag, ab;
            SettingsStore.GetFluentAccentRgb(dark, out ar, out ag, out ab);
            var accColor = System.Windows.Media.Color.FromRgb(ar, ag, ab);

            bool hasChgLim = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasChargeLimit);
            bool hasBat = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery);
            bool hasDgpu = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu);
            bool hasFanCtrl = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl);
            bool hasAb = GetEffectiveAbAvailable();

            Func<string> readSum1 = delegate
            {
                HardwareTelemetry t = LastTelemetry;
                string wStr = (t.CpuPackageWatts > 0.2) ? string.Format(" · {0:F0} W", t.CpuPackageWatts) : "";
                string tStr = (t.CpuTempC > 0) ? string.Format(" · {0} °C", t.CpuTempC) : "";
                return string.Format("CPU {0}%{1}{2}", t.CpuLoadPct, wStr, tStr);
            };
            Func<string> readSum2 = delegate
            {
                if (hasDgpu)
                {
                    GpuSample g = GetEffectivePrimaryGpu();
                    if (g != null && g.IsDiscrete)
                        return string.Format("GPU {0}% · {1:F0} W · {2} °C", g.Load3dPct, g.PowerWatts, g.TempC);
                }
                if (hasBat && LastPower.Percent >= 0)
                {
                    string lim = HasLimit ? string.Format(" · 上限 {0}%", LastLimit.Upper) : "";
                    return string.Format("电池 {0}% · {1}{2}", LastPower.Percent, LastPower.OnAc ? "交流供电" : "电池供电", lim);
                }
                return string.Format("内存 {0}% · {1:F1}/{2:F0} GB", LastTelemetry.RamLoadPct, LastTelemetry.RamUsedGb, LastTelemetry.RamTotalGb);
            };

            bool elevated = _testElevatedOverride.HasValue ? _testElevatedOverride.Value : WmiBatteryClient.IsElevated();
            Func<int> readPerfIdx = delegate
            {
                if (CurrentTuningPreset == TuningPreset.Custom) return -1;
                return CurrentPerfTier == PerfTier.QuietMeeting ? 0
                     : CurrentPerfTier == PerfTier.FullBoost ? 2 : 1;
            };
            Func<int> readChargeIdx = delegate
            {
                ChargeControlMode m = SettingsStore.GetMode();
                if (m == ChargeControlMode.Custom) return -1;
                return m == ChargeControlMode.Protect70 ? 1
                     : m == ChargeControlMode.FullOnce ? 2 : 0;
            };
            Func<int> readFanIdx = delegate
            {
                if (_fanAutoPaused) return -1;
                return CurrentFanPreset == FanPreset.Silent ? 0
                     : CurrentFanPreset == FanPreset.Performance ? 2 : 1;
            };
            Func<int> readAbIdx = delegate
            {
                int p = GetEffectiveAbActiveProfile();
                return (p >= 0 && p <= 5) ? p : 0;
            };
            Func<bool> readCanEco = delegate { return elevated; };
            Func<bool> readNotLowBat = delegate { return elevated && !_rules.LowBatteryLocked; };

            var perfOpts = new List<FluentMenuOption>
            {
                new FluentMenuOption { Text = "省电", AccentColor = accColor, IsEnabled = readCanEco(), ReadEnabled = readCanEco, OnSelect = delegate { SetPerfTierAsync(PerfTier.QuietMeeting); } },
                new FluentMenuOption { Text = "平衡", AccentColor = accColor, IsEnabled = readNotLowBat(), ReadEnabled = readNotLowBat, OnSelect = delegate { SetPerfTierAsync(PerfTier.BalancedOffice); } },
                new FluentMenuOption { Text = "高能", AccentColor = accColor, IsEnabled = readNotLowBat(), ReadEnabled = readNotLowBat, OnSelect = delegate { SetPerfTierAsync(PerfTier.FullBoost); } }
            };
            var fanOpts = new List<FluentMenuOption>
            {
                new FluentMenuOption { Text = "静谧", AccentColor = accColor, OnSelect = delegate { SetFanPresetAsync(FanPreset.Silent); } },
                new FluentMenuOption { Text = "常规", AccentColor = accColor, OnSelect = delegate { SetFanPresetAsync(FanPreset.Normal); } },
                new FluentMenuOption { Text = "性能", AccentColor = accColor, OnSelect = delegate { SetFanPresetAsync(FanPreset.Performance); } }
            };
            var chargeOpts = new List<FluentMenuOption>
            {
                new FluentMenuOption { Text = "自适应", AccentColor = accColor, OnSelect = delegate { SwitchChargeModeAsync(ChargeControlMode.Adaptive); } },
                new FluentMenuOption { Text = "保护", AccentColor = accColor, OnSelect = delegate { SwitchChargeModeAsync(ChargeControlMode.Protect70); } },
                new FluentMenuOption { Text = "满电", AccentColor = accColor, OnSelect = delegate { SwitchChargeModeAsync(ChargeControlMode.FullOnce); } }
            };

            var items = new List<FluentMenuItem>
            {
                FluentMenuItem.Summary(readSum1(), readSum2(), readSum1, readSum2),
                FluentMenuItem.Separator(),
                FluentMenuItem.Segmented("性能档位", perfOpts, readPerfIdx(), readPerfIdx)
            };

            if (hasFanCtrl)
                items.Add(FluentMenuItem.Segmented("风扇档位", fanOpts, readFanIdx(), readFanIdx));

            if (hasDgpu && hasAb)
            {
                bool[] slots = GetEffectiveAbSlots();
                var abOpts = new List<FluentMenuOption>();
                abOpts.Add(new FluentMenuOption { Text = "不切", AccentColor = accColor, OnSelect = delegate { ApplyAfterburnerProfileAsync(0); } });
                for (int s = 1; s <= 5; s++)
                {
                    int slotNum = s;
                    bool en = (slots != null && s - 1 < slots.Length && slots[s - 1]);
                    abOpts.Add(new FluentMenuOption
                    {
                        Text = s.ToString(),
                        AccentColor = accColor,
                        IsEnabled = en,
                        OnSelect = delegate { ApplyAfterburnerProfileAsync(slotNum); }
                    });
                }
                items.Add(FluentMenuItem.Segmented("显卡档案", abOpts, readAbIdx(), readAbIdx));
            }
            else if (hasChgLim)
            {
                items.Add(FluentMenuItem.Segmented("电池护电", chargeOpts, readChargeIdx(), readChargeIdx));
            }

            items.Add(FluentMenuItem.Separator());
            if (MicAvailable)
            {
                items.Add(new FluentMenuItem
                {
                    IconGlyph = MicMuted ? "\uEC54" : "\uE720",
                    Text = "麦克风静音",
                    IsChecked = MicMuted,
                    AutoClose = false,
                    ReadChecked = delegate { return MicMuted; },
                    ReadIconGlyph = delegate { return MicMuted ? "\uEC54" : "\uE720"; },
                    OnClick = delegate { ToggleMicMuteAsync(); }
                });
            }
            items.Add(new FluentMenuItem
            {
                IconGlyph = "\uEA80",
                Text = "保持亮屏",
                IsChecked = KeepAwakeOn,
                AutoClose = false,
                ReadChecked = delegate { return KeepAwakeOn; },
                OnClick = delegate { ToggleKeepAwake(); }
            });

            items.Add(FluentMenuItem.Separator());
            items.Add(new FluentMenuItem { IconGlyph = "\uE8A7", Text = "打开 MagicHub", AutoClose = true, OnClick = delegate { ShowFlyout(); } });
            items.Add(new FluentMenuItem { IconGlyph = "\uE7E8", Text = "退出", IsDanger = true, AutoClose = true, OnClick = delegate { ExitApplication(); } });

            _ctxMenu = new FluentContextMenuWindow(items);
            _ctxMenu.Closed += delegate { _ctxMenu = null; };
            _ctxMenu.ShowAtCursor();
        }

        public void RefreshAllAsync(bool resetBreaker)
        {
            Task.Run(delegate
            {
                if (resetBreaker)
                {
                    _ecMismatchCount = 0;
                    _ecErrorDismissed = false;
                    WmiBatteryClient.ResetAccessBackoff();
                }
                SyncEcAndHardwareSnapshot(resetBreaker);
                NotifyUiUpdated();
            });
        }

        private int _fgTickBusy;

        public void RefreshTelemetryOnlyAsync()
        {
            if (Interlocked.CompareExchange(ref _fgTickBusy, 1, 0) != 0) return;
            Task.Run(delegate
            {
                try
                {
                    DateTime now = DateTime.UtcNow;
                    lock (_sampleLock)
                    {
                        if ((now - _lastSampleUtc).TotalMilliseconds < 800) return;
                        _lastSampleUtc = now;
                    }
                    LastPower = WmiBatteryClient.GetBatteryPowerStatus();
                    HardwareTelemetry tele = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
                    double desktopCpuW = tele.CpuPackageWatts;
                    int desktopCpuT = tele.CpuTempC;
                    RefreshDesktopSensorsAndTickFans(ref desktopCpuW, ref desktopCpuT, now);
                    if (tele.CpuPackageWatts <= 0.05 && desktopCpuW > 0.05) tele.CpuPackageWatts = desktopCpuW;
                    if ((Hw != null && Hw.MorefineFan != null && desktopCpuT > 0) || (tele.CpuTempC <= 0 && desktopCpuT > 0))
                        tele.CpuTempC = desktopCpuT;
                    if (Hw != null && Hw.MorefineFan != null)
                    {
                        int m600T2 = Hw.MorefineFan.LastTemp2C;
                        if (m600T2 > 0 && m600T2 < 130) tele.BoardTempC = m600T2;
                    }
                    if (tele.BoardTempC <= 0 && _lastSysBoardTempC > 0)
                        tele.BoardTempC = _lastSysBoardTempC;
                    if (tele.MemTempC <= 0 && _lastDimmTempC > 0)
                        tele.MemTempC = _lastDimmTempC;
                    LastTelemetry = tele;
                    bool canRefreshLimits = SmuTuner.IsInitialized || (Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits);
                    if (canRefreshLimits && (now - _lastSmuRefreshUtc).TotalSeconds >= 4.0)
                    {
                        _lastSmuRefreshUtc = now;
                        LastSmu = ReadHardwareLimitsSafe();
                        ReassertSmuIfDrifted();
                    }
                    UpdateTelemetryAndRing(LastTelemetry, false);
                    SampleUsageAndFocus(LastTelemetry.CpuLoadPct, LastTelemetry.CpuTempC, LastTelemetry.RamLoadPct, LastTelemetry.DiskReadMBs, LastTelemetry.DiskWriteMBs, now);
                    NotifyUiUpdated();
                }
                catch { }
                finally
                {
                    Interlocked.Exchange(ref _fgTickBusy, 0);
                }
            });
        }

        public void RefreshSmuOnlyAsync()
        {
            Task.Run(delegate
            {
                if (IsSmuBackend() && !SmuTuner.IsInitialized) SmuTuner.ResetInitError();
                _lastSmuRefreshUtc = DateTime.UtcNow;
                LastSmu = ReadHardwareLimitsSafe();
                NotifyUiUpdated();
            });
        }

        public void SwitchChargeModeAsync(ChargeControlMode mode)
        {
            if (mode == ChargeControlMode.FullOnce && EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery) && !LastPower.OnAc)
            {
                ShowNotice("请先接通电源再开启充满一次", false);
                return;
            }
            ChargeControlMode cur = SettingsStore.GetMode();
            if (mode == ChargeControlMode.FullOnce && cur != ChargeControlMode.FullOnce)
                SettingsStore.SetPrevChargeMode(cur);

            SettingsStore.SetMode(mode);
            if (mode == ChargeControlMode.FullOnce)
            {
                SettingsStore.SetFullUntilUtc(DateTime.UtcNow.AddHours(FullOnceHours));
                SettingsStore.SetFullReachedHigh(false);
                _adaptive.RecordManualFullRequested(DateTime.UtcNow);
                ShowNotice("已开启充满一次，充满后自动恢复", false);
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

        public void SkipAdaptivePrechargeAsync()
        {
            DateTime nowLocal = DateTime.Now;
            DateTime nowUtc = DateTime.UtcNow;
            _adaptive.SkipCurrentPrecharge(nowLocal, nowUtc);
            _lastAdaptive = _adaptive.Evaluate(nowLocal, nowUtc);
            _ecMismatchCount = 0;
            ChargePending = true;
            ShowNotice("已跳过本次预充，保持 60–80%", false);
            RefreshAllAsync(true);
        }

        private static TuningPreset MapPerfTierToTuningPreset(PerfTier tier)
        {
            if (tier == PerfTier.QuietMeeting) return TuningPreset.Quiet;
            if (tier == PerfTier.FullBoost) return TuningPreset.Performance;
            return TuningPreset.Balanced;
        }

        private void SyncTuningPresetWithPerfTier()
        {
            if (CurrentTuningPreset != TuningPreset.Custom)
                CurrentTuningPreset = MapPerfTierToTuningPreset(CurrentPerfTier);
        }

        private bool IsEffectivelyOnAc(BatteryPowerStatus pwr)
        {
            return !EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery) || pwr.OnAc;
        }

        private bool IsSmuBackend()
        {
            return Hw == null || Hw.Profile == null || Hw.Profile.PowerBackend == PowerBackendKind.AmdSmu;
        }

        private bool SupportsTempLimit()
        {
            if (Hw != null && Hw.PowerTuner != null) return Hw.PowerTuner.SupportsTempLimit;
            return IsSmuBackend();
        }

        private SmuLimits ReadHardwareLimitsSafe()
        {
            if (Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits)
                return Hw.PowerTuner.ReadLimits();
            if (IsSmuBackend())
                return SmuTuner.Read();
            return null;
        }

        private bool IsPowerLimitDrifted(SmuLimits lim, int st, int fa, int tc)
        {
            if (lim == null || !lim.Ok) return false;
            if (st > 0 && Math.Abs(lim.EffectiveSustainedLimitW - st) > 1.5) return true;
            if (SupportsTempLimit())
            {
                if (tc > 0 && lim.TctlTemp > 1.0 && Math.Abs(lim.TctlTemp - tc) > 1.5) return true;
            }
            else
            {
                if (fa > 0 && lim.FastLimit > 0.5 && Math.Abs(lim.FastLimit - fa) > 1.5) return true;
            }
            return false;
        }

        private void SyncLinkedFanAndAfterburner(PerfTier tier)
        {
            if (Hw != null && Hw.FanService != null && Hw.FanService.LinkedToPerfTier)
            {
                lock (_fanOpLock)
                {
                    if (!_fanAutoPaused)
                    {
                        Interlocked.Increment(ref _fanOpSeq);
                        Hw.FanService.Enabled = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl);
                        FanPreset fp = MapPerfTierToFanPreset(tier);
                        CurrentFanPreset = fp;
                        SettingsStore.SetFanPreset((int)fp);
                        Hw.FanService.ApplyPreset(fp);
                    }
                }
            }

            int tierIdx = (int)tier;
            if (tierIdx >= 0 && tierIdx <= 2)
            {
                int[] abBindings = GetEffectiveAbBindings();
                bool[] abSlots = GetEffectiveAbSlots();
                int boundSlot = abBindings[tierIdx];
                if (boundSlot >= 1 && boundSlot <= 5 && abSlots[boundSlot - 1] && Hw != null && Hw.Afterburner != null)
                {
                    if (Hw.Afterburner.SwitchProfile(boundSlot))
                    {
                        ActiveAfterburnerProfile = boundSlot;
                        SettingsStore.SetActiveAfterburnerProfile(boundSlot);
                    }
                }
            }
        }

        private void ApplyHardwarePowerLimits(TuningPreset preset, int st, int fa, int sl, int tc, out bool smuOk)
        {
            smuOk = false;
            bool useProvider = (Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits);
            if (useProvider)
            {
                if (preset == TuningPreset.Custom)
                    Hw.PowerTuner.ApplyCustom(st, fa, sl, tc, out smuOk);
                else
                    Hw.PowerTuner.ApplyPreset(preset, Hw.Profile, out smuOk);
                _lastSmuRefreshUtc = DateTime.UtcNow;
                LastSmu = Hw.PowerTuner.ReadLimits();
            }
            else if (IsSmuBackend())
            {
                SmuTuner.ApplyWithStatus(st, fa, sl, tc, out smuOk);
                _lastSmuRefreshUtc = DateTime.UtcNow;
                LastSmu = SmuTuner.Read();
            }
            else
            {
                return;
            }

            if (!smuOk) return;
            _smuLimitsManagedByApp = true;

            // 部分机型 BIOS/EC 会异步改写 STAPM（如荣耀 5800H 周期性回写 30W），按有效持续功耗与支持项校验漂移
            Thread.Sleep(180);
            _lastSmuRefreshUtc = DateTime.UtcNow;
            LastSmu = ReadHardwareLimitsSafe();
            if (IsPowerLimitDrifted(LastSmu, st, fa, tc))
            {
                bool retryOk;
                if (useProvider)
                {
                    if (preset == TuningPreset.Custom) Hw.PowerTuner.ApplyCustom(st, fa, sl, tc, out retryOk);
                    else Hw.PowerTuner.ApplyPreset(preset, Hw.Profile, out retryOk);
                }
                else
                {
                    SmuTuner.ApplyWithStatus(st, fa, sl, tc, out retryOk);
                }
                Thread.Sleep(60);
                _lastSmuRefreshUtc = DateTime.UtcNow;
                LastSmu = ReadHardwareLimitsSafe();
            }

            int seq = Interlocked.Increment(ref _smuApplySeq);
            Task.Run(delegate
            {
                try
                {
                    Thread.Sleep(1200);
                    if (_disposed || _smuApplySeq != seq || CurrentTuningPreset != preset) return;
                    if (_rules.LowBatteryLocked || (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery) && !LastPower.OnAc)) return;
                    SmuLimits check = ReadHardwareLimitsSafe();
                    _lastSmuRefreshUtc = DateTime.UtcNow;
                    LastSmu = check;
                    if (IsPowerLimitDrifted(check, st, fa, tc))
                    {
                        bool useProvLater = (Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits);
                        bool lateOk;
                        if (useProvLater)
                        {
                            if (preset == TuningPreset.Custom) Hw.PowerTuner.ApplyCustom(st, fa, sl, tc, out lateOk);
                            else Hw.PowerTuner.ApplyPreset(preset, Hw.Profile, out lateOk);
                        }
                        else if (IsSmuBackend())
                        {
                            SmuTuner.ApplyWithStatus(st, fa, sl, tc, out lateOk);
                        }
                        _lastSmuRefreshUtc = DateTime.UtcNow;
                        LastSmu = ReadHardwareLimitsSafe();
                        NotifyUiUpdated();
                    }
                }
                catch { }
            });
        }

        private void ReassertSmuIfDrifted()
        {
            if (!_smuLimitsManagedByApp || _disposed || LastSmu == null || !LastSmu.Ok) return;
            if (_rules.LowBatteryLocked || (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery) && !LastPower.OnAc)) return;
            if ((DateTime.UtcNow - _lastSmuDriftFixUtc).TotalSeconds < 10.0) return;
            try
            {
                int st, fa, sl, tc, fm;
                SmuTuner.GetPresetParams(CurrentTuningPreset, Hw != null ? Hw.Profile : null, out st, out fa, out sl, out tc, out fm);
                if (IsPowerLimitDrifted(LastSmu, st, fa, tc))
                {
                    _lastSmuDriftFixUtc = DateTime.UtcNow;
                    bool useProvider = (Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits);
                    bool fixOk;
                    if (useProvider)
                    {
                        if (CurrentTuningPreset == TuningPreset.Custom) Hw.PowerTuner.ApplyCustom(st, fa, sl, tc, out fixOk);
                        else Hw.PowerTuner.ApplyPreset(CurrentTuningPreset, Hw.Profile, out fixOk);
                    }
                    else if (IsSmuBackend())
                    {
                        SmuTuner.ApplyWithStatus(st, fa, sl, tc, out fixOk);
                    }
                    _lastSmuRefreshUtc = DateTime.UtcNow;
                    LastSmu = ReadHardwareLimitsSafe();
                }
            }
            catch { }
        }

        private void ApplyTuningPresetSyncForBoot(TuningPreset preset, bool onAc)
        {
            int st, fa, sl, tc, fm;
            SmuTuner.GetPresetParams(preset, Hw != null ? Hw.Profile : null, out st, out fa, out sl, out tc, out fm);
            bool powerOk;
            if (preset == TuningPreset.Quiet)
                powerOk = HardwareControls.ApplyPerfTier(PerfTier.QuietMeeting, onAc);
            else if (preset == TuningPreset.Performance)
                powerOk = HardwareControls.ApplyPerfTier(PerfTier.FullBoost, onAc);
            else
                powerOk = HardwareControls.SetMaxProcessorFreqMhz(onAc, fm);

            if (onAc) BiosTurboActive = HardwareControls.GetBiosTurboMode();
            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(onAc);
            CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(onAc);
            if (onAc && powerOk) _savedAcPerfTier = CurrentPerfTier;
            CurrentTuningPreset = preset;

            // 冷启自动恢复功耗墙时不覆盖用户已持久化保存的手动风扇预设，避免重启后把手动常规档重置
            bool smuOk;
            ApplyHardwarePowerLimits(preset, st, fa, sl, tc, out smuOk);
        }

        private static FanPreset MapPerfTierToFanPreset(PerfTier tier)
        {
            if (tier == PerfTier.QuietMeeting) return FanPreset.Silent;
            if (tier == PerfTier.FullBoost) return FanPreset.Performance;
            return FanPreset.Normal;
        }

        public void SetFanPresetAsync(FanPreset preset)
        {
            int mySeq = Interlocked.Increment(ref _fanOpSeq);
            _fanAutoPaused = false;
            SettingsStore.SetFanAutoPaused(false);
            CurrentFanPreset = preset;
            SettingsStore.SetFanPreset((int)preset);
            NotifyUiUpdated();
            Task.Run(delegate
            {
                lock (_fanOpLock)
                {
                    if (Interlocked.CompareExchange(ref _fanOpSeq, 0, 0) != mySeq || _fanAutoPaused) return;
                    if (Hw != null && Hw.FanService != null)
                    {
                        Hw.FanService.Enabled = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl);
                        Hw.FanService.ApplyPreset(preset);
                        if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl))
                        {
                            double cpuT = (Hw.MorefineFan != null && Hw.MorefineFan.LastTempC > 0)
                                ? (double)Hw.MorefineFan.LastTempC
                                : (LastTelemetry.CpuTempC > 0 ? (double)LastTelemetry.CpuTempC : (double)_lastFastTempC);
                            double gpuT = (_lastPrimaryGpu != null && _lastPrimaryGpu.TempC > 0) ? (double)_lastPrimaryGpu.TempC : -1.0;
                            Hw.FanService.Tick(cpuT, gpuT, ComputeSystemMaxTempC(cpuT, gpuT), 2.0);
                        }
                    }
                }
                NotifyUiUpdated();
            });
        }

        public void SetFanLinkedToPerf(bool linked)
        {
            FanLinkedToPerf = linked;
            SettingsStore.SetFanLinkedToPerf(linked);
            if (Hw != null && Hw.FanService != null)
            {
                Hw.FanService.LinkedToPerfTier = linked;
            }
            if (linked)
            {
                FanPreset synced = MapPerfTierToFanPreset(CurrentPerfTier);
                SetFanPresetAsync(synced);
            }
            else
            {
                NotifyUiUpdated();
            }
        }

        public void SetFanTempSource(FanTempSourceMode mode)
        {
            CurrentFanTempSource = mode;
            SettingsStore.SetFanTempSource((int)mode);
            if (Hw != null && Hw.FanService != null)
            {
                Hw.FanService.SetTempSourceMode(mode);
            }
            NotifyUiUpdated();
        }

        public List<FanCurvePoint> GetActiveFanCurve(FanPreset preset)
        {
            List<FanCurvePoint> custom = SettingsStore.GetCustomFanCurve(preset);
            if (custom != null && custom.Count >= 2) return custom;
            return FanCurveEngine.GetDefaultCurve(preset, "Cpu");
        }

        public void SetCustomFanCurve(FanPreset preset, List<FanCurvePoint> pts)
        {
            if (pts == null || pts.Count < 2) return;
            SettingsStore.SaveCustomFanCurve(preset, pts);
            if (Hw != null && Hw.FanService != null)
            {
                Hw.FanService.ApplyCustomCurve(preset, pts);
            }
            ShowNotice("已更新风扇曲线", false);
            NotifyUiUpdated();
        }

        public void ResetCustomFanCurve(FanPreset preset)
        {
            SettingsStore.ClearCustomFanCurve(preset);
            if (Hw != null && Hw.FanService != null)
            {
                Hw.FanService.ApplyPreset(preset);
            }
            ShowNotice("已还原默认曲线", false);
            NotifyUiUpdated();
        }

        public double ComputeSystemMaxTempC(double cpuT, double gpuT)
        {
            double best = Math.Max(cpuT, gpuT);
            double boardT = (_lastSysBoardTempC > 0) ? (double)_lastSysBoardTempC : (double)LastTelemetry.BoardTempC;
            double memT = (_lastDimmTempC > 0) ? (double)_lastDimmTempC : (double)LastTelemetry.MemTempC;
            if (boardT > best) best = boardT;
            if (memT > best) best = memT;
            List<PhysicalDiskSmartSample> smarts = _lastSmarts;
            if (smarts != null)
            {
                for (int i = 0; i < smarts.Count; i++)
                {
                    if (smarts[i] != null && smarts[i].TempC > best && smarts[i].TempC < 110)
                        best = smarts[i].TempC;
                }
            }
            return best;
        }

        public void CycleFanPresetAsync()
        {
            FanPreset next = (CurrentFanPreset == FanPreset.Silent) ? FanPreset.Normal
                           : (CurrentFanPreset == FanPreset.Normal) ? FanPreset.Performance
                                                                    : FanPreset.Silent;
            SetFanPresetAsync(next);
        }

        public void CycleAfterburnerProfileAsync()
        {
            bool[] slots = GetEffectiveAbSlots();
            int cur = GetEffectiveAbActiveProfile();
            int next = 0;
            for (int step = 1; step <= 5; step++)
            {
                int cand = ((cur + step - 1) % 5) + 1;
                if (slots[cand - 1])
                {
                    next = cand;
                    break;
                }
            }
            if (next <= 0)
            {
                ShowNotice("未检测到 Afterburner 档案", false);
                return;
            }
            ApplyAfterburnerProfileAsync(next);
        }

        public int ComputeEffectiveFanTempC(HubState s)
        {
            if (s == null) return 0;
            int cpuT = s.Telemetry.CpuTempC;
            int gpuT = (s.PrimaryGpu != null && s.PrimaryGpu.TempC > 0) ? s.PrimaryGpu.TempC : 0;
            switch (s.FanTempSource)
            {
                case FanTempSourceMode.Gpu:
                    return (gpuT > 0) ? gpuT : cpuT;
                case FanTempSourceMode.MaxCpuGpu:
                    return Math.Max(cpuT, gpuT);
                case FanTempSourceMode.SystemMax:
                    int best = Math.Max(cpuT, gpuT);
                    if (s.Telemetry.BoardTempC > best) best = s.Telemetry.BoardTempC;
                    if (s.Telemetry.MemTempC > best) best = s.Telemetry.MemTempC;
                    if (s.DiskSmarts != null)
                    {
                        for (int i = 0; i < s.DiskSmarts.Count; i++)
                        {
                            if (s.DiskSmarts[i] != null && s.DiskSmarts[i].TempC > best && s.DiskSmarts[i].TempC < 110)
                                best = s.DiskSmarts[i].TempC;
                        }
                    }
                    return best;
                default:
                    return cpuT;
            }
        }

        private int _abApplySeq;

        public void ApplyAfterburnerProfileAsync(int slot)
        {
            ApplyAfterburnerProfileInternal(slot, null);
        }

        private void ApplyAfterburnerProfileInternal(int slot, int? bindTierOverride)
        {
            int seq = Interlocked.Increment(ref _abApplySeq);
            int tierIdx = bindTierOverride.HasValue ? bindTierOverride.Value : (int)CurrentPerfTier;
            bool bindable = tierIdx >= 0 && tierIdx <= 2 && (bindTierOverride.HasValue || CurrentTuningPreset != TuningPreset.Custom);
            bool testMode = _testAbActiveOverride.HasValue;
            if (slot == 0)
            {
                ActiveAfterburnerProfile = 0;
                if (!testMode) SettingsStore.SetActiveAfterburnerProfile(0);
                // 显式选择「不切」= 解除当前性能档位与档案槽的绑定，避免下次切档/开机自动应用时被旧绑定静默改回档案 N
                if (bindable)
                {
                    if (!testMode) SettingsStore.SetAfterburnerProfileForTier(tierIdx, 0);
                    if (_testAbBindingsOverride != null && _testAbBindingsOverride.Length == 3) _testAbBindingsOverride[tierIdx] = 0;
                }
                if (_testAbActiveOverride.HasValue) _testAbActiveOverride = 0;
                NotifyUiUpdated();
                return;
            }
            if (slot < 1 || slot > 5) return;
            int prev = ActiveAfterburnerProfile;
            int? prevTest = _testAbActiveOverride;
            int prevBinding = bindable ? GetEffectiveAbBindings()[tierIdx] : 0;
            ActiveAfterburnerProfile = slot;
            if (!testMode) SettingsStore.SetActiveAfterburnerProfile(slot);
            if (bindable)
            {
                if (!testMode) SettingsStore.SetAfterburnerProfileForTier(tierIdx, slot);
                if (_testAbBindingsOverride != null && _testAbBindingsOverride.Length == 3) _testAbBindingsOverride[tierIdx] = slot;
            }
            if (_testAbActiveOverride.HasValue) _testAbActiveOverride = slot;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                bool ok = (Hw != null && Hw.Afterburner != null) && Hw.Afterburner.SwitchProfile(slot);
                if (Interlocked.CompareExchange(ref _abApplySeq, 0, 0) != seq) return;
                if (!ok)
                {
                    ActiveAfterburnerProfile = prev;
                    if (!testMode) SettingsStore.SetActiveAfterburnerProfile(prev);
                    if (bindable)
                    {
                        if (!testMode) SettingsStore.SetAfterburnerProfileForTier(tierIdx, prevBinding);
                        if (_testAbBindingsOverride != null && _testAbBindingsOverride.Length == 3) _testAbBindingsOverride[tierIdx] = prevBinding;
                    }
                    if (prevTest.HasValue) _testAbActiveOverride = prevTest;
                    if (Hw != null && Hw.Afterburner != null && Hw.Afterburner.IsInstalled)
                        ShowNotice("切换 Afterburner 档案失败", true);
                }
                NotifyUiUpdated();
            });
        }

        public void SetAfterburnerProfileBinding(int tierIdx, int slot, bool applyNow)
        {
            if (tierIdx < 0 || tierIdx > 2) return;
            if (slot < 0 || slot > 5) slot = 0;
            if (!_testAbActiveOverride.HasValue) SettingsStore.SetAfterburnerProfileForTier(tierIdx, slot);
            if (_testAbBindingsOverride != null && _testAbBindingsOverride.Length == 3)
                _testAbBindingsOverride[tierIdx] = slot;
            if (applyNow && slot >= 1 && slot <= 5)
            {
                ApplyAfterburnerProfileInternal(slot, tierIdx);
                return;
            }
            NotifyUiUpdated();
        }

        public void OpenAfterburnerPanel()
        {
            Task.Run(delegate
            {
                bool ok = (Hw != null && Hw.Afterburner != null) && Hw.Afterburner.OpenPanel();
                if (!ok) ShowNotice("未找到 MSI Afterburner", true);
            });
        }

        public void RestoreFansAutoAsync()
        {
            int mySeq = Interlocked.Increment(ref _fanOpSeq);
            _fanAutoPaused = true;
            SettingsStore.SetFanAutoPaused(true);
            NotifyUiUpdated();
            Task.Run(delegate
            {
                bool didRestore = false;
                lock (_fanOpLock)
                {
                    if (Interlocked.CompareExchange(ref _fanOpSeq, 0, 0) != mySeq) return;
                    if (Hw != null && Hw.FanService != null)
                    {
                        Hw.FanService.PauseAndRestoreAllAuto();
                        didRestore = true;
                    }
                }
                if (didRestore) ShowNotice("已恢复自动风扇策略", false);
                NotifyUiUpdated();
            });
        }

        private void RefreshDesktopSensorsAndTickFans(ref double cpuPkgW, ref int cpuTempC, DateTime nowUtc)
        {
            if (Hw == null) return;
            try
            {
                GpuSample mergedGpu = Hw.ReadMergedPrimaryGpu();
                if (mergedGpu != null) _lastPrimaryGpu = mergedGpu;
            }
            catch { }

            try
            {
                if (Hw.IntelRapl != null && Hw.IntelRapl.IsAvailable)
                {
                    SmuLimits rapl = Hw.IntelRapl.ReadLimits();
                    if (rapl != null && rapl.Ok)
                    {
                        if (LastSmu == null || !LastSmu.Ok)
                            LastSmu = rapl;
                        if (cpuPkgW <= 0.05 && rapl.StapmValue > 0.05)
                            cpuPkgW = rapl.StapmValue;
                        // Intel 无电池桌面平台：MSR 封装温度优先于 ACPI 热区回退值
                        if (rapl.TctlValue > 1.0
                            && Hw.Fingerprint != null
                            && !Hw.Fingerprint.HasBattery
                            && Hw.Fingerprint.CpuVendor == CpuVendorKind.Intel)
                        {
                            cpuTempC = (int)Math.Round(rapl.TctlValue);
                        }
                        else if (cpuTempC <= 0)
                        {
                            cpuTempC = (int)Math.Round(rapl.TctlValue);
                        }
                    }
                }
            }
            catch { }

            try
            {
                bool panelVisible = (_flyout != null && _flyout.IsVisible);
                if (Hw.NuvotonFans != null) Hw.NuvotonFans.ReadVoltagesEnabled = panelVisible;
                if (Hw.FanController != null && Hw.FanController.CanRead)
                {
                    List<FanChannelSample> fans = Hw.FanController.ReadFans();
                    if (fans != null && _lastPrimaryGpu != null && _lastPrimaryGpu.FanRpm >= 0)
                    {
                        for (int i = 0; i < fans.Count; i++)
                        {
                            if (fans[i] != null && fans[i].IsGpu && fans[i].Rpm < 0)
                                fans[i].Rpm = _lastPrimaryGpu.FanRpm;
                        }
                    }
                    _lastFans = fans;
                    if (Hw.NuvotonFans != null && Hw.NuvotonFans.LastSysTempC > 0)
                        _lastSysBoardTempC = Hw.NuvotonFans.LastSysTempC;
                }
            }
            catch { }

            // PawnIO SmbusI801 内存温度（仅面板可见或温源=整机最高时按 4 秒缓存读取，常驻后台零 SMBus 占用）
            try
            {
                bool needDimm = (_flyout != null && _flyout.IsVisible) || (CurrentFanTempSource == FanTempSourceMode.SystemMax);
                if (needDimm && WinRing0Bus.Instance.HasSmbus && (_lastDimmTempUtc == DateTime.MinValue || (nowUtc - _lastDimmTempUtc).TotalSeconds >= 4.0))
                {
                    _lastDimmTempUtc = nowUtc;
                    int dimmT;
                    string dimmDetail;
                    if (WinRing0Bus.Instance.TryReadDimmMaxTempC(out dimmT, out dimmDetail) && dimmT > 0)
                    {
                        _lastDimmTempC = dimmT;
                        _lastDimmTempDetail = dimmDetail ?? "";
                    }
                }
            }
            catch { }

            // M600：ACPI 温区读数无效时，用 EC 0x62 温度驱动风扇曲线与界面温度。
            try
            {
                if (Hw.MorefineFan != null)
                {
                    int m600T = Hw.MorefineFan.LastTempC;
                    if (m600T > 0 && m600T < 130) cpuTempC = m600T;
                }
            }
            catch { }

            try
            {
                if (Hw.FanService != null && !_fanAutoPaused && EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl))
                {
                    double dt = (_lastFanTickUtc == DateTime.MinValue) ? 2.0 : (nowUtc - _lastFanTickUtc).TotalSeconds;
                    if (_lastFanTickUtc == DateTime.MinValue || dt >= 1.8)
                    {
                        _lastFanTickUtc = nowUtc;
                        double gpuT = (_lastPrimaryGpu != null && _lastPrimaryGpu.TempC > 0) ? (double)_lastPrimaryGpu.TempC : -1.0;
                        double cT = cpuTempC > 0 ? (double)cpuTempC : -1.0;
                        double sysMaxT = ComputeSystemMaxTempC(cT, gpuT);
                        Hw.FanService.Tick(cT, gpuT, sysMaxT, dt);
                    }
                }
            }
            catch { }
        }

        public void SetPerfTierAsync(PerfTier target)
        {
            if (_rules.LowBatteryLocked && target != PerfTier.QuietMeeting)
            {
                ShowNoticeInternal("电量低于 20%，已切换省电", false, true);
                return;
            }
            PerfTier prev = CurrentPerfTier;
            TuningPreset prevPreset = CurrentTuningPreset;
            TuningPreset nextPreset = MapPerfTierToTuningPreset(target);
            CurrentPerfTier = target;
            CurrentTuningPreset = nextPreset;
            _tuningPending = true;
            NotifyUiUpdated();

            Task.Run(delegate
            {
                try
                {
                    bool onAc = IsEffectivelyOnAc(WmiBatteryClient.GetBatteryPowerStatus());
                    bool ok = HardwareControls.ApplyPerfTier(target, onAc);
                    if (onAc)
                    {
                        BiosTurboActive = HardwareControls.GetBiosTurboMode();
                        if (ok) _savedAcPerfTier = target;
                    }

                    if (ok)
                    {
                        SettingsStore.SetTuningPreset((int)nextPreset);
                        SyncLinkedFanAndAfterburner(target);
                        // 同步写入对应预设功耗墙并刷新读数
                        if ((Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits)
                            || (IsSmuBackend() && (WmiBatteryClient.IsElevated() || SmuTuner.IsInitialized)))
                        {
                            int st, fa, sl, tc, fm;
                            SmuTuner.GetPresetParams(nextPreset, Hw != null ? Hw.Profile : null, out st, out fa, out sl, out tc, out fm);
                            bool smuOk;
                            ApplyHardwarePowerLimits(nextPreset, st, fa, sl, tc, out smuOk);
                        }
                    }

                    CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(onAc);
                    CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(onAc);
                    if (!ok)
                    {
                        if (CurrentPerfTier != target)
                        {
                            CurrentPerfTier = prev;
                            CurrentTuningPreset = prevPreset;
                        }
                        ShowNoticeInternal("切换性能模式需要管理员权限", true, true);
                    }
                    LastTelemetry = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
                    UpdateTelemetryAndRing(LastTelemetry, false);
                }
                finally
                {
                    _tuningPending = false;
                    NotifyUiUpdated();
                }
            });
        }

        public void ApplyTuningPresetAsync(TuningPreset preset)
        {
            if (_rules.LowBatteryLocked)
            {
                ShowNoticeInternal("电量低于 20%，已切换省电", false, true);
                return;
            }
            CurrentTuningPreset = preset;
            SettingsStore.SetTuningPreset((int)preset);
            if (preset == TuningPreset.Quiet) CurrentPerfTier = PerfTier.QuietMeeting;
            else if (preset == TuningPreset.Balanced) CurrentPerfTier = PerfTier.BalancedOffice;
            else if (preset == TuningPreset.Performance) CurrentPerfTier = PerfTier.FullBoost;
            _tuningPending = true;
            NotifyUiUpdated();

            Task.Run(delegate
            {
                try
                {
                    int st, fa, sl, tc, fm;
                    SmuTuner.GetPresetParams(preset, Hw != null ? Hw.Profile : null, out st, out fa, out sl, out tc, out fm);
                    bool onAc = IsEffectivelyOnAc(WmiBatteryClient.GetBatteryPowerStatus());

                    bool powerOk;
                    if (preset == TuningPreset.Quiet)
                        powerOk = HardwareControls.ApplyPerfTier(PerfTier.QuietMeeting, onAc);
                    else if (preset == TuningPreset.Balanced)
                        powerOk = HardwareControls.ApplyPerfTier(PerfTier.BalancedOffice, onAc);
                    else if (preset == TuningPreset.Performance)
                        powerOk = HardwareControls.ApplyPerfTier(PerfTier.FullBoost, onAc);
                    else
                        powerOk = HardwareControls.SetMaxProcessorFreqMhz(onAc, fm);

                    if (onAc) BiosTurboActive = HardwareControls.GetBiosTurboMode();
                    CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(onAc);
                    CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(onAc);
                    if (onAc && powerOk) _savedAcPerfTier = CurrentPerfTier;

                    bool smuOk;
                    ApplyHardwarePowerLimits(preset, st, fa, sl, tc, out smuOk);

                    // 联动风扇曲线与 MSI Afterburner 档案
                    if (preset != TuningPreset.Custom)
                        SyncLinkedFanAndAfterburner(CurrentPerfTier);

                    if (smuOk && powerOk)
                        ShowNotice("已应用" + SmuTuner.FormatPresetName(preset) + "设置", false);
                    else if (powerOk)
                        ShowNotice("已应用频率上限，调节功耗墙需要管理员权限", false);
                    else
                        ShowNotice("应用失败", true);
                }
                finally
                {
                    _tuningPending = false;
                    NotifyUiUpdated();
                }
            });
        }

        public void ApplyCustomTuningAsync(int stapmW, int fastW, int slowW, int tctlC, int maxFreqMhz)
        {
            if (_rules.LowBatteryLocked)
            {
                ShowNoticeInternal("电量低于 20%，已切换省电", false, true);
                return;
            }
            SettingsStore.SetTuneStapmW(stapmW);
            SettingsStore.SetTuneFastW(fastW);
            SettingsStore.SetTuneSlowW(slowW);
            SettingsStore.SetTuneTctlC(tctlC);
            SettingsStore.SetTuneMaxFreqMhz(maxFreqMhz);
            ApplyTuningPresetAsync(TuningPreset.Custom);
        }

        public void ResetTuningFactoryAsync()
        {
            if (_rules.LowBatteryLocked)
            {
                ShowNoticeInternal("电量低于 20%，已切换省电", false, true);
                return;
            }
            CurrentTuningPreset = TuningPreset.Balanced;
            CurrentPerfTier = PerfTier.BalancedOffice;
            SettingsStore.SetTuningPreset((int)TuningPreset.Balanced);
            SettingsStore.SetTuneMaxFreqMhz(0);
            _tuningPending = true;
            NotifyUiUpdated();

            Task.Run(delegate
            {
                try
                {
                    bool onAc = IsEffectivelyOnAc(WmiBatteryClient.GetBatteryPowerStatus());
                    bool powerOk = HardwareControls.ApplyPerfTier(PerfTier.BalancedOffice, onAc);
                    if (onAc) BiosTurboActive = HardwareControls.GetBiosTurboMode();
                    CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(onAc);
                    CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(onAc);

                    int st, fa, sl, tc, fm;
                    SmuTuner.GetPresetParams(TuningPreset.Balanced, Hw != null ? Hw.Profile : null, out st, out fa, out sl, out tc, out fm);
                    bool smuOk;
                    ApplyHardwarePowerLimits(TuningPreset.Balanced, st, fa, sl, tc, out smuOk);
                    SyncLinkedFanAndAfterburner(PerfTier.BalancedOffice);

                    if (smuOk && powerOk)
                        ShowNotice("已恢复默认设置", false);
                    else if (powerOk)
                        ShowNotice("已恢复频率设置，调节功耗墙需要管理员权限", false);
                    else
                        ShowNotice("恢复默认设置失败", true);
                }
                finally
                {
                    _tuningPending = false;
                    NotifyUiUpdated();
                }
            });
        }

        public void ToggleRefreshRateAsync()
        {
            bool currentlyHigh = LastDisplay.HasInternalPanel
                ? (LastDisplay.CurrentHz > LastDisplay.MinHz)
                : (LastDisplay.PrimaryExternalHz > LastDisplay.PrimaryExternalMinHz);
            SetRefreshRateTargetAsync(!currentlyHigh);
        }

        public void SetRefreshRateTargetAsync(bool wantHigh)
        {
            Task.Run(delegate
            {
                DisplayTopologyInfo d = HardwareControls.QueryDisplayTopology();
                LastDisplay = d;
                if (d.HasInternalPanel)
                {
                    if (d.IsCloned) { ShowNotice("复制模式无法修改刷新率", true); return; }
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
                }
                else if (d.HasPrimaryExternalSwitchableHz)
                {
                    int target = wantHigh ? d.PrimaryExternalMaxHz : d.PrimaryExternalMinHz;
                    if (HardwareControls.SetDisplayRefreshRate(d.PrimaryExternalDeviceName, target, d.PrimaryExternalRates))
                    {
                        LastDisplay = HardwareControls.QueryDisplayTopology();
                    }
                    else ShowNotice("切换刷新率失败", true);
                }
                else
                {
                    ShowNotice("当前显示器不支持切换刷新率", true);
                    return;
                }
                NotifyUiUpdated();
            });
        }

        public void SetBrightnessAsync(int pct)
        {
            int prev = CurrentBrightness;
            int target = Math.Max(0, Math.Min(100, pct));
            CurrentBrightness = target;
            Task.Run(delegate
            {
                bool ok = false;
                if (LastDisplay.HasInternalPanel)
                {
                    ok = WmiBatteryClient.SetBrightness(target);
                    if (ok && WmiBatteryClient.GetBatteryPowerStatus().OnAc && target >= 40)
                        SettingsStore.SetSavedAcBrightness(target);
                }
                else if (Hw != null && Hw.ExternalDdcSupported)
                {
                    ok = DdcDisplayHelper.SetAllBrightnessPct(target);
                }

                if (!ok)
                {
                    CurrentBrightness = prev;
                    ShowNoticeInternal("调节亮度失败", true, true);
                    NotifyUiUpdated();
                }
            });
        }

        public void ToggleFnLockAsync()
        {
            if (!EffectiveCapabilities.HasFlag(DeviceCapabilities.HasOemKeyboardExtras)) return;
            if (!FnLockOn.HasValue)
            {
                ShowNoticeInternal("锁定 Fn 键需要管理员权限", true, true);
                return;
            }
            SetFnLockAsync(!FnLockOn.Value);
        }

        public void SetFnLockAsync(bool target)
        {
            if (!EffectiveCapabilities.HasFlag(DeviceCapabilities.HasOemKeyboardExtras)) return;
            bool? prev = FnLockOn;
            FnLockOn = target;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                if (!HardwareControls.SetFnLock(target))
                {
                    bool? real = HardwareControls.GetFnLock();
                    FnLockOn = real.HasValue ? real : prev;
                    ShowNoticeInternal("切换 Fn 键锁定失败，需要管理员权限", true, true);
                }
                NotifyUiUpdated();
            });
        }

        public void ToggleMicMuteAsync()
        {
            SetMicMuteAsync(!MicMuted);
        }

        public void SetMicMuteAsync(bool target)
        {
            bool prev = MicMuted;
            if (MicAvailable)
            {
                MicMuted = target;
                NotifyUiUpdated();
            }
            Task.Run(delegate
            {
                int setHr;
                HardwareControls.MicMuteOutcome outcome = HardwareControls.SetAllMicsMutedEx(target, out setHr);
                bool avail, muted;
                int ac, cc, probeHr;
                HardwareControls.ProbeMicState(out avail, out muted, out ac, out cc, out probeHr);
                MicAvailable = avail;

                if (outcome == HardwareControls.MicMuteOutcome.Ok)
                {
                    MicMuted = avail ? muted : target;
                }
                else if (outcome == HardwareControls.MicMuteOutcome.NoActiveDevice)
                {
                    MicMuted = false;
                    ShowNoticeInternal("未检测到可用麦克风", false, true);
                }
                else
                {
                    MicMuted = avail ? muted : prev;
                    ShowNoticeInternal("切换麦克风静音失败", true, true);
                }
                NotifyUiUpdated();
            });
        }

        public void SetTrayIconStyle(TrayIconStyle style)
        {
            _trayIconStyle = style;
            SettingsStore.SetTrayIconStyle((int)style);
            _lastIconKey = "";
            NotifyUiUpdated();
        }

        public void AcknowledgeMonitorTabFocus(int tabIdx)
        {
            string today = DateTime.Now.ToString("yyyyMMdd");
            bool changed = false;
            if (tabIdx == 3) // 磁盘
            {
                if (_ackDiskFocusDay != today) { _ackDiskFocusDay = today; changed = true; }
                if (_ackUsageFocusDay != today) { _ackUsageFocusDay = today; changed = true; }
            }
            else if (tabIdx == 4) // 网络
            {
                if (_ackUsageFocusDay != today) { _ackUsageFocusDay = today; changed = true; }
            }
            if (changed)
            {
                RecomputeTrayPulse();
                NotifyUiUpdated();
            }
        }

        public void RefreshDiskSmartAsync(bool forceSmart)
        {
            Task.Run(delegate
            {
                try
                {
                    _lastDrives = DiskSmartProvider.ReadLogicalDrives(true);
                    _lastSmarts = DiskSmartProvider.ReadPhysicalDiskSmart(forceSmart);
                    _lastUsage = _usage.GetSummary(DateTime.Now);
                    EvaluateDiskAndUsageFocus(DateTime.Now);
                    NotifyUiUpdated();
                }
                catch { }
            });
        }

        private void SampleUsageAndFocus(int cpuLoad, int cpuTempC, int ramPct, double diskR, double diskW, DateTime nowUtc)
        {
            try
            {
                DateTime nowLocal = DateTime.Now;
                double dtSec = (_lastUsageSampleUtc == DateTime.MinValue) ? 2.0 : (nowUtc - _lastUsageSampleUtc).TotalSeconds;
                _lastUsageSampleUtc = nowUtc;

                long netDeltaRx, netDeltaTx;
                if (HardwareControls.ConsumePhysicalNetworkDeltas(out netDeltaRx, out netDeltaTx))
                    _usage.AddNetworkDelta(netDeltaRx, netDeltaTx, nowLocal, nowUtc);

                long diskDeltaR, diskDeltaW;
                if (HardwareControls.ConsumePhysicalDiskDeltas(out diskDeltaR, out diskDeltaW))
                {
                    _usage.AddDiskDelta(diskDeltaR, diskDeltaW, nowLocal, nowUtc);
                }
                else
                {
                    // 当 IOCTL 未产生增量（或仅走了 PerformanceCounter 兜底）时，仅在有速率时平滑记账
                    long diskReadB, diskWriteB;
                    bool ioctlOk = DiskSmartProvider.ReadPhysicalDiskTotalBytes(out diskReadB, out diskWriteB);
                    if (!ioctlOk)
                        _usage.UpdateDiskTotals(false, 0, 0, diskR, diskW, dtSec, nowLocal, nowUtc);
                }

                _lastUsage = _usage.GetSummary(nowLocal);
                _lastDrives = DiskSmartProvider.ReadLogicalDrives(false);
                _lastSmarts = DiskSmartProvider.ReadPhysicalDiskSmart(false);

                // 1. 持续高负载：CPU >= 90% 持续 30 秒，或核心温度 >= 90℃
                if (cpuLoad >= 90)
                {
                    if (_highCpuStartUtc == DateTime.MinValue) _highCpuStartUtc = nowUtc;
                }
                else if (cpuLoad < 80)
                {
                    _highCpuStartUtc = DateTime.MinValue;
                }
                bool sustainedCpu = (_highCpuStartUtc != DateTime.MinValue) && (nowUtc - _highCpuStartUtc).TotalSeconds >= 30.0;
                _focusHighLoad = sustainedCpu || (cpuTempC >= 90);

                // 2. 内存持续告急：>= 92% 持续 30 秒
                if (ramPct >= 92)
                {
                    if (_highMemStartUtc == DateTime.MinValue) _highMemStartUtc = nowUtc;
                }
                else if (ramPct < 85)
                {
                    _highMemStartUtc = DateTime.MinValue;
                }
                _focusHighMem = (_highMemStartUtc != DateTime.MinValue) && (nowUtc - _highMemStartUtc).TotalSeconds >= 30.0;

                EvaluateDiskAndUsageFocus(nowLocal);
            }
            catch { }
        }

        private void EvaluateDiskAndUsageFocus(DateTime nowLocal)
        {
            bool lowDisk = false;
            List<LogicalDriveSample> drives = _lastDrives;
            if (drives != null)
            {
                for (int i = 0; i < drives.Count; i++)
                {
                    if (drives[i] != null && drives[i].IsLowSpace) { lowDisk = true; break; }
                }
            }
            _focusLowDisk = lowDisk;

            bool smartWarn = false;
            List<PhysicalDiskSmartSample> smarts = _lastSmarts;
            if (smarts != null)
            {
                for (int i = 0; i < smarts.Count; i++)
                {
                    if (smarts[i] != null && smarts[i].HasWarning) { smartWarn = true; break; }
                }
            }
            _focusSmartWarn = smartWarn;

            UsageSummary u = _lastUsage;
            const long netDailyThresh = 50L * 1024 * 1024 * 1024;   // 50 GB / 天
            const long diskDailyThresh = 200L * 1024 * 1024 * 1024; // 200 GB / 天
            _focusHighUsage = (u != null) && ((u.NetRx1d + u.NetTx1d) >= netDailyThresh || u.DiskW1d >= diskDailyThresh);

            RecomputeTrayPulse();
        }

        private void RecomputeTrayPulse()
        {
            string today = DateTime.Now.ToString("yyyyMMdd");
            bool unackLowDisk = _focusLowDisk && (_ackDiskFocusDay != today);
            bool unackUsage = _focusHighUsage && (_ackUsageFocusDay != today);
            TrayPulseKind next = _focusHighLoad ? TrayPulseKind.HighLoad
                               : ((_focusHighMem || _focusSmartWarn || unackLowDisk || unackUsage) ? TrayPulseKind.FocusAlert : TrayPulseKind.None);
            _currentTrayPulse = next;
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
                case NahimicAudioMode.Smart:         return "智能";
                case NahimicAudioMode.Communication: return "人声";
                case NahimicAudioMode.Music:         return "音乐";
                case NahimicAudioMode.PureOff:       return "原声";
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
            if (!EffectiveCapabilities.HasFlag(DeviceCapabilities.HasAudioProfiles)) return;
            if (AudioMode == NahimicAudioMode.Unavailable) return;
            NahimicAudioMode prev = AudioMode;
            AudioMode = next;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                bool ok = NahimicController.ApplyMode(next);
                NahimicAudioMode real = NahimicController.ReadCurrentMode();
                AudioMode = (real != NahimicAudioMode.Unavailable) ? real : (ok ? next : prev);
                if (!ok) ShowNotice("切换音效失败", true);
                NotifyUiUpdated();
            });
        }

        public void SetKeyboardBacklightLevelAsync(int level)
        {
            if (!EffectiveCapabilities.HasFlag(DeviceCapabilities.HasOemKeyboardExtras)) return;
            int prev = KbdBacklightLevel;
            int clamped = Math.Max(0, Math.Min(2, level));
            KbdBacklightLevel = clamped;
            NotifyUiUpdated();
            Task.Run(delegate
            {
                if (!HardwareControls.SetKeyboardBacklightLevel(clamped))
                {
                    KbdBacklightLevel = prev;
                    ShowNoticeInternal("设置键盘背光失败，需要管理员权限", true, true);
                    NotifyUiUpdated();
                }
            });
        }

        public void CycleKeyboardBacklightLevelAsync()
        {
            int next = (KbdBacklightLevel < 0) ? 1 : ((KbdBacklightLevel + 1) % 3);
            SetKeyboardBacklightLevelAsync(next);
        }

        public void CycleKeyboardTimeoutAsync()
        {
            if (!EffectiveCapabilities.HasFlag(DeviceCapabilities.HasOemKeyboardExtras)) return;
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
                if (!ok) ShowNotice("设置背光熄灭失败，需要管理员权限", true);
                NotifyUiUpdated();
            });
        }

        public void SetMeetingAutoEnabledAsync(bool enabled)
        {
            SettingsStore.SetMeetingAutoEnabled(enabled);
            Task.Run(delegate { HardwareControls.EnsureMeetingEnergySaverPolicy(enabled); });
        }

        private static string FmtTemp(int c) { return (c > 0) ? (c + " ℃") : "--"; }
        private static string FmtFan(int rpm) { return (rpm < 0) ? "--" : (rpm == 0 ? "停转" : (rpm + " RPM")); }

        public string BuildAllReadingsText()
        {
            HardwareTelemetry t = LastTelemetry;
            bool hasBat = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery);
            bool hasChgLim = EffectiveCapabilities.HasFlag(DeviceCapabilities.HasChargeLimit);
            GpuSample dg = GetEffectivePrimaryGpu();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("MagicHub 硬件读数快照  " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("----------------------------------------");
            sb.AppendFormat("处理器: 负载 {0}% | 频率 {1} | CPU 功耗 {2} | 温度 {3}\r\n",
                t.CpuLoadPct,
                t.CpuFreqGhz > 0.1 ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--",
                t.CpuPackageWatts > 0.05 ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--",
                FmtTemp(t.CpuTempC));
            if (LastSmu != null && LastSmu.Ok)
            {
                double effW = LastSmu.EffectiveSustainedLimitW;
                sb.AppendFormat("功耗限制: 持续 {0:F0} W | 瞬时 {1:F0} W | 慢速 {2:F0} W | 温度墙 {3:F0} ℃\r\n", effW, LastSmu.FastLimit, LastSmu.SlowLimit, LastSmu.TctlTemp);
            }
            if (dg != null && dg.IsDiscrete)
            {
                string gpuName = string.IsNullOrEmpty(dg.Name) ? "GPU" : dg.Name;
                string vramTxt = (dg.VramTotalMb > 0)
                    ? string.Format("{0:F1}/{1:F0} GB", dg.VramUsedMb / 1024.0, dg.VramTotalMb / 1024.0)
                    : (dg.VramUsedMb > 0 ? string.Format("{0:F1} GB", dg.VramUsedMb / 1024.0) : "--");
                sb.AppendFormat("显卡: {0} | 负载 {1}% | 温度 {2}", gpuName, dg.Load3dPct, FmtTemp(dg.TempC));
                if (dg.HotspotTempC > 0) sb.AppendFormat(" | 热点 {0} ℃", dg.HotspotTempC);
                if (dg.PowerWatts >= 0.1) sb.AppendFormat(" | 功耗 {0:F1} W", dg.PowerWatts);
                if (dg.CoreClockMHz > 0) sb.AppendFormat(" | 频率 {0} MHz", dg.CoreClockMHz);
                if (dg.CoreVoltageMv > 0) sb.AppendFormat(" | 电压 {0} mV", dg.CoreVoltageMv);
                sb.AppendFormat(" | 显存 {0}", vramTxt);
                int abAct = GetEffectiveAbActiveProfile();
                if (GetEffectiveAbAvailable() && abAct >= 1 && abAct <= 5) sb.AppendFormat(" | AB 档案 {0}", abAct);
                sb.AppendLine();
            }
            else if (t.GpuLoadPct >= 0 || t.GpuDedMemMb > 0)
            {
                sb.AppendFormat("核显: 图形 {0}% | 专用显存 {1} | 共享内存 {2}\r\n",
                    t.GpuLoadPct,
                    t.GpuDedMemMb > 0 ? (t.GpuDedMemMb + " MB") : "--",
                    t.GpuSharedMemMb > 0 ? (t.GpuSharedMemMb + " MB") : "--");
            }
            sb.AppendFormat("内存: {0:F1} / {1:F1} GB ({2}%)\r\n", t.RamUsedGb, t.RamTotalGb, t.RamLoadPct);
            if (hasChgLim)
            {
                sb.AppendFormat("风扇: 左 {0} | 右 {1}\r\n", FmtFan(t.Fan0Rpm), FmtFan(t.Fan1Rpm));
            }
            else
            {
                List<FanChannelSample> fans = BuildEffectiveFans(t);
                if (fans != null && fans.Count > 0)
                {
                    List<string> fParts = new List<string>(fans.Count);
                    for (int i = 0; i < fans.Count; i++)
                    {
                        FanChannelSample f = fans[i];
                        if (f == null) continue;
                        string fn = string.IsNullOrEmpty(f.Name) ? ("风扇 " + (i + 1)) : f.Name;
                        string fv = (f.Rpm > 0 && f.DutyPct >= 0) ? string.Format("{0} RPM · {1}%", f.Rpm, f.DutyPct)
                                  : (f.Rpm > 0) ? (f.Rpm + " RPM")
                                  : (f.Rpm == 0 && f.DutyPct > 0) ? (f.DutyPct + "%")
                                  : (f.Rpm == 0) ? "停转"
                                  : (f.DutyPct >= 0 ? (f.DutyPct + "%") : "--");
                        fParts.Add(fn + " " + fv);
                    }
                    if (fParts.Count > 0) sb.AppendLine("风扇: " + string.Join(" | ", fParts.ToArray()));
                }
            }
            if (hasBat)
            {
                sb.AppendFormat("温区: 处理器 {0} | 核显 {1} | 主板 {2} | 供电 {3} | 内存 {4} | 充电 {5} | 掌托 {6} | 电芯 {7}\r\n",
                    FmtTemp(t.CpuTempC), FmtTemp(t.GpuTempC), FmtTemp(t.BoardTempC), FmtTemp(t.SocTempC),
                    FmtTemp(t.MemTempC), FmtTemp(t.ChargerTempC), FmtTemp(t.PalmTempC), FmtTemp(t.BatteryTempC));
                string pdPart = (t.OnAc && t.PdContractWatts > 0)
                    ? string.Format(" | PD {0:F0} V / {1:F2} A ({2} W)", t.PdVolts, t.PdCurrentAmps, t.PdContractWatts)
                    : "";
                string pctStr = LastPower.Percent >= 0 ? (LastPower.Percent + "%") : "--";
                string voltStr = t.BatteryVoltsOk ? string.Format("{0:F2} V", t.BatteryVolts) : "--";
                string ampStr = t.BatteryCurrentOk ? string.Format("{0:+0;-0;0} mA", t.BatteryCurrentMa) : "--";
                string flowName = (t.FlowKind == PowerFlowKind.AcCharging) ? "电池输入"
                                : (t.FlowKind == PowerFlowKind.DcDischarging) ? "电池输出"
                                : "已暂停充电";
                sb.AppendFormat("供电: {0} | {1}{2} | 电池 {3} | 净功率 {4:F1} W | {5} {6}\r\n",
                    t.OnAc ? "已接电源" : "使用电池", flowName, pdPart, pctStr, t.PowerWatts, voltStr, ampStr);
                sb.AppendFormat("电池信息: 健康度 {0} | 满充 {1} | 设计 {2} | 循环 {3}\r\n",
                    t.HealthPercent > 1.0 ? string.Format("{0:F1}%", t.HealthPercent) : "--",
                    t.FullCapMwh > 0 ? (t.FullCapMwh + " mWh") : "--",
                    t.DesignCapMwh > 0 ? (t.DesignCapMwh + " mWh") : "--",
                    t.CycleCount > 0 ? (t.CycleCount + " 次") : "--");
            }
            else
            {
                List<string> tz = new List<string>(5);
                if (t.CpuTempC > 0) tz.Add("处理器 " + t.CpuTempC + " ℃");
                if (t.SocTempC > 0) tz.Add("供电 " + t.SocTempC + " ℃");
                if (t.BoardTempC > 0) tz.Add("主板 " + t.BoardTempC + " ℃");
                if (!string.IsNullOrEmpty(_lastDimmTempDetail)) tz.Add("内存 " + _lastDimmTempDetail);
                else if (t.MemTempC > 0) tz.Add("内存 " + t.MemTempC + " ℃");
                if (tz.Count > 0) sb.AppendLine("温区: " + string.Join(" | ", tz.ToArray()));
                if (Hw != null && Hw.NuvotonFans != null)
                {
                    List<string> vp = new List<string>(6);
                    if (Hw.NuvotonFans.LastVcoreMv > 0) vp.Add(string.Format("核心 {0:F3} V", Hw.NuvotonFans.LastVcoreMv / 1000.0));
                    if (Hw.NuvotonFans.LastV33Mv > 0)   vp.Add(string.Format("+3.3V {0:F3} V", Hw.NuvotonFans.LastV33Mv / 1000.0));
                    if (Hw.NuvotonFans.LastV3sbMv > 0)  vp.Add(string.Format("待机 {0:F3} V", Hw.NuvotonFans.LastV3sbMv / 1000.0));
                    if (Hw.NuvotonFans.LastVbatMv > 0)  vp.Add(string.Format("纽扣 {0:F3} V", Hw.NuvotonFans.LastVbatMv / 1000.0));
                    if (Hw.NuvotonFans.LastVttMv > 0)   vp.Add(string.Format("VTT {0:F3} V", Hw.NuvotonFans.LastVttMv / 1000.0));
                    if (Hw.NuvotonFans.LastVasbMv > 0)  vp.Add(string.Format("AUX {0:F3} V", Hw.NuvotonFans.LastVasbMv / 1000.0));
                    if (vp.Count > 0) sb.AppendLine("主板电压: " + string.Join(" | ", vp.ToArray()));
                }
            }
            if (_lastDrives != null && _lastDrives.Count > 0)
            {
                List<string> dParts = new List<string>(_lastDrives.Count);
                for (int i = 0; i < _lastDrives.Count; i++)
                {
                    LogicalDriveSample d = _lastDrives[i];
                    dParts.Add(string.Format("{0} 可用 {1:F1}/{2:F0} GB ({3}%)", d.Letter, d.FreeGb, d.TotalGb, d.UsedPct));
                }
                sb.AppendLine("存储: " + string.Join(" | ", dParts.ToArray()));
            }
            else
            {
                sb.AppendFormat("存储: C 盘可用 {0:F1}/{1:F1} GB | 读 {2:F1} MB/s | 写 {3:F1} MB/s\r\n", t.DiskCFreeGb, t.DiskCTotalGb, t.DiskReadMBs, t.DiskWriteMBs);
            }
            if (_lastUsage != null)
            {
                sb.AppendFormat("磁盘读写: 今日 读 {0} / 写 {1} | 7天 读 {2} / 写 {3} | 30天 读 {4} / 写 {5}\r\n",
                    DiskSmartProvider.FormatBytesFromLong(_lastUsage.DiskR1d), DiskSmartProvider.FormatBytesFromLong(_lastUsage.DiskW1d),
                    DiskSmartProvider.FormatBytesFromLong(_lastUsage.DiskR7d), DiskSmartProvider.FormatBytesFromLong(_lastUsage.DiskW7d),
                    DiskSmartProvider.FormatBytesFromLong(_lastUsage.DiskR30d), DiskSmartProvider.FormatBytesFromLong(_lastUsage.DiskW30d));
            }
            if (_lastSmarts != null && _lastSmarts.Count > 0)
            {
                for (int i = 0; i < _lastSmarts.Count; i++)
                {
                    PhysicalDiskSmartSample sm = _lastSmarts[i];
                    if (sm == null || !sm.SmartValid) continue;
                    string rwPart;
                    if (sm.WriteEstimatedFromTbw && sm.DataWrittenGb >= 0)
                    {
                        string tbw = sm.RatedTbwTb > 0 ? string.Format(" (标称 {0} TBW)", sm.RatedTbwTb) : "";
                        rwPart = string.Format("估算写入 ≈ {0:F1} TB{1}", sm.DataWrittenGb / 1024.0, tbw);
                    }
                    else
                    {
                        string rTag = sm.DataFromHost ? "本次开机读" : "累计读";
                        string wTag = sm.DataFromHost ? "本次开机写" : "累计写";
                        rwPart = string.Format("{0} {1} | {2} {3}", rTag, DiskSmartProvider.FormatBytesAuto(sm.DataReadGb), wTag, DiskSmartProvider.FormatBytesAuto(sm.DataWrittenGb));
                        if (sm.TbwEstimatedGb > 0) rwPart += string.Format(" | 估算写入 ≈ {0:F1} TB", sm.TbwEstimatedGb / 1024.0);
                        if (sm.RatedTbwTb > 0) rwPart += " | 标称寿命 " + sm.RatedTbwTb + " TBW";
                    }
                    sb.AppendFormat("SMART 盘 {0} ({1}): 健康 {2} | 温度 {3} | {4}\r\n",
                        sm.DriveIndex, sm.Model,
                        sm.HealthPct >= 0 ? (sm.HealthPct + "%") : "--",
                        sm.TempC > 0 ? (sm.TempC + " ℃") : "--",
                        rwPart);
                }
            }
            sb.AppendFormat("网络: {0} {1} | 下行 {2:F0} KB/s | 上行 {3:F0} KB/s\r\n",
                string.IsNullOrEmpty(t.NetKind) ? "离线" : t.NetKind,
                t.NetConnected && t.NetLinkMbps > 0 ? (t.NetLinkMbps + " Mbps") : "--",
                t.NetDownKBs, t.NetUpKBs);
            if (_lastUsage != null)
            {
                sb.AppendFormat("网络流量: 今日 下行 {0} / 上行 {1} | 7天 {2} | 30天 {3}\r\n",
                    DiskSmartProvider.FormatBytesFromLong(_lastUsage.NetRx1d),
                    DiskSmartProvider.FormatBytesFromLong(_lastUsage.NetTx1d),
                    DiskSmartProvider.FormatBytesFromLong(_lastUsage.NetRx7d + _lastUsage.NetTx7d),
                    DiskSmartProvider.FormatBytesFromLong(_lastUsage.NetRx30d + _lastUsage.NetTx30d));
            }
            return sb.ToString();
        }

        private void OnMinuteTick()
        {
            LastPower = WmiBatteryClient.GetBatteryPowerStatus();
            if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery))
                _adaptive.ObservePower(LastPower.OnAc, LastPower.Percent, DateTime.Now, DateTime.UtcNow);
            Task.Run(delegate
            {
                if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasChargeLimit))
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

        private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (_disposed) return;
            switch (e.Reason)
            {
                case SessionSwitchReason.RemoteDisconnect:
                case SessionSwitchReason.ConsoleDisconnect:
                    _isSessionDisconnected = true;
                    _usage.Flush();
                    break;
                case SessionSwitchReason.SessionLock:
                    _isSessionLocked = true;
                    _usage.Flush();
                    break;
                case SessionSwitchReason.RemoteConnect:
                case SessionSwitchReason.ConsoleConnect:
                    _isSessionDisconnected = false;
                    _isSessionLocked = false;
                    _isScreenOn = true;
                    // RDP/本地会话重连后任务栏表面和 DPI 可能重建，强制刷新托盘图标
                    _dispatcher.BeginInvoke((Action)delegate
                    {
                        if (_disposed) return;
                        _lastIconKey = "";
                        UpdateTrayVisuals(HasTrayError);
                    });
                    break;
                case SessionSwitchReason.SessionUnlock:
                    _isSessionLocked = false;
                    _isScreenOn = true;
                    _dispatcher.BeginInvoke((Action)delegate
                    {
                        if (_disposed) return;
                        _lastIconKey = "";
                        UpdateTrayVisuals(HasTrayError);
                    });
                    break;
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
                if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery))
                    _adaptive.ObservePower(cur.OnAc, cur.Percent, DateTime.Now, DateTime.UtcNow);

                if (prevOnAc != cur.OnAc)
                {
                    _lastOnAc = cur.OnAc;
                    HardwareTelemetry snap = LastTelemetry;
                    snap.OnAc = cur.OnAc;
                    if (!cur.OnAc) snap.PdContractWatts = 0;
                    LastTelemetry = snap;
                    if (!_isScreenOn) _acChangedDuringSleep = true;

                    // 充满一次：拔电或充饱后插回，自动恢复之前的充电模式
                    if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasChargeLimit) && SettingsStore.GetMode() == ChargeControlMode.FullOnce && (!cur.OnAc || SettingsStore.GetFullReachedHigh()))
                    {
                        ChargeControlMode restore = SettingsStore.GetPrevChargeMode();
                        SettingsStore.SetMode(restore);
                        SettingsStore.SetFullUntilUtc(null);
                        SettingsStore.SetFullReachedHigh(false);
                        _ecMismatchCount = 0;
                        ShowNotice("充满一次已完成，已恢复原模式", false);
                    }

                    // 拔电自动切省电，插电恢复之前档位（串行执行快照刷新，避免与 RefreshAllAsync 并发抢跑）
                    bool handledInTask = false;
                    if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery) && SettingsStore.GetMeetingAutoEnabled())
                    {
                        handledInTask = true;
                        if (!cur.OnAc)
                        {
                            _savedAcPerfTier = CurrentPerfTier;
                            Task.Run(delegate
                            {
                                bool ok = HardwareControls.ApplyPerfTier(PerfTier.QuietMeeting, false);
                                CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(false);
                                CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(false);
                                LastSmu = ReadHardwareLimitsSafe();
                                SyncEcAndHardwareSnapshot(false);
                                if (ok) ShowNotice("已拔掉电源，切换至省电模式", false);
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
                                CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(true);
                                SyncTuningPresetWithPerfTier();
                                if (_smuLimitsManagedByApp)
                                {
                                    int st, fa, sl, tc, fm;
                                    SmuTuner.GetPresetParams(CurrentTuningPreset, Hw != null ? Hw.Profile : null, out st, out fa, out sl, out tc, out fm);
                                    bool smuOk;
                                    ApplyHardwarePowerLimits(CurrentTuningPreset, st, fa, sl, tc, out smuOk);
                                }
                                else
                                {
                                    LastSmu = ReadHardwareLimitsSafe();
                                }
                                SyncEcAndHardwareSnapshot(false);
                                string tName = (restoreTier == PerfTier.QuietMeeting) ? "省电" : (restoreTier == PerfTier.FullBoost ? "高能" : "平衡");
                                if (ok) ShowNotice("已接通电源，恢复" + tName + "模式", false);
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
                    if (!handledInTask) RefreshAllAsync(false);
                }
                else
                {
                    RefreshAllAsync(false);
                }
            });
        }

        private int _cachedIconPx = -1;

        private void OnDisplaySettingsChanged(object sender, EventArgs e)
        {
            _dispatcher.BeginInvoke((Action)delegate
            {
                _cachedIconPx = -1;
                TryExecutePendingDisplayAction();
                _hotplugProbePending = true;
                _displayDebounceTimer.Stop();
                _displayDebounceTimer.Start();
                _lastIconKey = "";
                UpdateTrayVisuals(HasTrayError);
                if (_flyout != null && _flyout.IsVisible)
                    _flyout.RecalibrateWindowAfterDpiChange();
            });
        }

        private void RefreshHotplugDisplayAsync()
        {
            Task.Run(delegate
            {
                DisplayTopologyInfo d = HardwareControls.QueryDisplayTopology();
                LastDisplay = d;
                if (Hw != null) Hw.RefreshDisplayCapabilities(d, true);
                CurrentBrightness = ReadActiveBrightness(d);
                NotifyUiUpdated();
            });
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            _dispatcher.BeginInvoke((Action)delegate
            {
                SettingsStore.InvalidateThemeCache();
                _lastIconKey = "";
                UpdateTrayVisuals(HasTrayError);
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
                if (Hw != null) Hw.RefreshDisplayCapabilities(d, true);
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
                if (Hw != null) Hw.RefreshDisplayCapabilities(LastDisplay, true);
                CurrentBrightness = ReadActiveBrightness(LastDisplay);
                NotifyUiUpdated();
            });
        }

        private void SyncEcAndHardwareSnapshot(bool forceCheck)
        {
            if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasChargeLimit))
            {
                SyncEcOnly(forceCheck);
            }
            else
            {
                LastPower = WmiBatteryClient.GetBatteryPowerStatus();
                HasLimit = false;
                ChargeSyncMismatch = false;
                ChargePending = false;
                EcErrorText = null;
                _lastEcErrorRaw = null;
                _ecErrorDismissed = false;
            }

            LastDisplay = HardwareControls.QueryDisplayTopology();
            BiosTurboActive = HardwareControls.GetBiosTurboMode();
            bool snapOnAc = IsEffectivelyOnAc(LastPower);
            CurrentPerfTier = HardwareControls.ReadCurrentPerfTier(snapOnAc);
            SyncTuningPresetWithPerfTier();
            CurrentMaxFreqMhz = HardwareControls.GetMaxProcessorFreqMhz(snapOnAc);

            CurrentBrightness = ReadActiveBrightness(LastDisplay);

            if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasOemKeyboardExtras))
            {
                FnLockOn = HardwareControls.GetFnLock();
                KbdTimeoutSec = HardwareControls.GetKeyboardTimeoutSeconds();
            }
            else
            {
                FnLockOn = null;
                KbdTimeoutSec = -1;
            }

            RefreshMicState();

            if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasAudioProfiles))
                AudioMode = NahimicController.ReadCurrentMode();
            else
                AudioMode = NahimicAudioMode.Unavailable;

            if (SmuTuner.IsInitialized || (Hw != null && Hw.PowerTuner != null && Hw.PowerTuner.SupportsHardwareLimits))
            {
                _lastSmuRefreshUtc = DateTime.UtcNow;
                LastSmu = ReadHardwareLimitsSafe();
                ReassertSmuIfDrifted();
            }

            LastTelemetry = HardwareControls.ReadTelemetry(HasLimit ? LastLimit.Upper : 0, BiosTurboActive);
            double desktopCpuW = LastTelemetry.CpuPackageWatts;
            int desktopCpuT = LastTelemetry.CpuTempC;
            RefreshDesktopSensorsAndTickFans(ref desktopCpuW, ref desktopCpuT, DateTime.UtcNow);
            if (LastTelemetry.CpuPackageWatts <= 0.05 && desktopCpuW > 0.05)
            {
                HardwareTelemetry patched = LastTelemetry;
                patched.CpuPackageWatts = desktopCpuW;
                LastTelemetry = patched;
            }
            if ((Hw != null && Hw.MorefineFan != null && desktopCpuT > 0) || (LastTelemetry.CpuTempC <= 0 && desktopCpuT > 0))
            {
                HardwareTelemetry patched2 = LastTelemetry;
                patched2.CpuTempC = desktopCpuT;
                LastTelemetry = patched2;
            }
            {
                HardwareTelemetry patched3 = LastTelemetry;
                if (Hw != null && Hw.MorefineFan != null && Hw.MorefineFan.LastTemp2C > 0 && Hw.MorefineFan.LastTemp2C < 130)
                    patched3.BoardTempC = Hw.MorefineFan.LastTemp2C;
                else if (patched3.BoardTempC <= 0 && _lastSysBoardTempC > 0)
                    patched3.BoardTempC = _lastSysBoardTempC;
                if (patched3.MemTempC <= 0 && _lastDimmTempC > 0)
                    patched3.MemTempC = _lastDimmTempC;
                LastTelemetry = patched3;
            }
            UpdateTelemetryAndRing(LastTelemetry, false);
            SampleUsageAndFocus(LastTelemetry.CpuLoadPct, LastTelemetry.CpuTempC, LastTelemetry.RamLoadPct, LastTelemetry.DiskReadMBs, LastTelemetry.DiskWriteMBs, DateTime.UtcNow);
        }

        private void SyncEcOnly(bool forceCheck)
        {
            DateTime nowLocal = DateTime.Now;
            DateTime nowUtc = DateTime.UtcNow;
            LastPower = WmiBatteryClient.GetBatteryPowerStatus();
            if (EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery))
                _adaptive.ObservePower(LastPower.OnAc, LastPower.Percent, nowLocal, nowUtc);
            _lastAdaptive = _adaptive.Evaluate(nowLocal, nowUtc);

            ChargeControlMode mode = SettingsStore.GetMode();
            if (mode == ChargeControlMode.FullOnce)
            {
                if (LastPower.Percent >= 98) SettingsStore.SetFullReachedHigh(true);
                DateTime? until = SettingsStore.GetFullUntilUtc();
                // 仅在已停充且 >=99%、或拔电、或超时时才退回原充电模式（避免 99% 刚点击即弹回）
                if ((!LastPower.IsCharging && LastPower.Percent >= 99) || !LastPower.OnAc || !until.HasValue || nowUtc >= until.Value)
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
            else // 真自适应：默认全天 60–80%，仅在学习到的规律离电前 1 小时预充至 100%
            {
                if (_lastAdaptive != null && _lastAdaptive.WantPrecharge)
                {
                    targetLower = 0; targetUpper = 100;
                    wantDisableLimit = true;
                }
                else
                {
                    targetLower = 60; targetUpper = 80;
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
                _lastEcErrorRaw = null;
                _ecErrorDismissed = false;
                SettingsStore.SaveLastLimit(cur.Lower, cur.Upper);
            }
            catch (Exception ex)
            {
                HasLimit = false;
                ChargeSyncMismatch = false;
                ChargePending = false;
                string err = WmiBatteryClient.FormatFriendlyError(ex);
                if (!string.Equals(err, _lastEcErrorRaw, StringComparison.Ordinal))
                {
                    _lastEcErrorRaw = err;
                    _ecErrorDismissed = false;
                }
                EcErrorText = err;
            }
        }

        private void NotifyUiUpdated()
        {
            if (_disposed) return;
            _dispatcher.BeginInvoke((Action)delegate
            {
                if (_disposed) return;
                UpdateTrayVisuals(HasTrayError);
                if (_ctxMenu != null && _ctxMenu.IsVisible)
                {
                    try { _ctxMenu.SyncState(); } catch { }
                }
                if (StateUpdated != null) StateUpdated();
            });
        }

        private void UpdateTrayVisuals(bool hasError)
        {
            if (_disposed) return;
            bool darkTb = SettingsStore.IsTaskbarDark();
            if (_cachedIconPx < 16) _cachedIconPx = TrayIconRenderer.GetTaskbarIconSize();
            int iconPx = _cachedIconPx;
            double[] cpuHist = _ring.CopyCpuLoad();
            // 单一数据源：托盘数字与趋势图最右一柱严格取自 _ring 同一帧，彻底杜绝数字和柱状图刷新不同步
            int shownCpu = (cpuHist != null && cpuHist.Length > 0 && !double.IsNaN(cpuHist[cpuHist.Length - 1]))
                ? Math.Max(0, Math.Min(100, (int)Math.Round(cpuHist[cpuHist.Length - 1])))
                : Math.Max(0, Math.Min(100, _lastFastCpuLoad));
            PerfTier tier = CurrentPerfTier;
            TrayPulseKind pulse = _currentTrayPulse;
            TrayIconStyle style = _trayIconStyle;

            // 按需启停 3 秒柔和呼吸动画定时器（常态或息屏/锁屏/RDP断开时彻底停止）
            if (_trayAnimTimer != null)
            {
                if (pulse != TrayPulseKind.None && IsUiSessionActive())
                {
                    if (!_trayAnimTimer.IsEnabled) _trayAnimTimer.Start();
                }
                else if (_trayAnimTimer.IsEnabled)
                {
                    _trayAnimTimer.Stop();
                    _trayAnimPhase = 0;
                }
            }

            int phaseKey = (pulse != TrayPulseKind.None) ? (_trayAnimPhase % 6) : 0;
            // Sparkline 与 Ring（32px 含底缺口趋势 / <32px 回落趋势）统一纳入趋势窗口作为缓存键，确保每 2 秒真实左移刷新
            string key = TrayIconRenderer.BuildSparklineCacheKey(style, cpuHist, shownCpu, hasError, KeepAwakeOn, darkTb, iconPx, tier, pulse, phaseKey);

            IntPtr nextHIcon = IntPtr.Zero;
            if (key != _lastIconKey)
            {
                _lastIconKey = key;
                nextHIcon = TrayIconRenderer.CreateTrayHIcon(style, cpuHist, shownCpu, hasError, KeepAwakeOn, tier, pulse, phaseKey, darkTb, iconPx);
            }

            string modeName = (tier == PerfTier.QuietMeeting) ? "省电"
                            : (tier == PerfTier.FullBoost)    ? "高能"
                                                              : "平衡";
            string line1 = "MagicHub  " + modeName;
            string line2 = BuildTooltipMetricsLine(shownCpu, _lastFastOnAc, _lastFastPowerW, _lastFastTempC);
            string line3;
            if (!EffectiveCapabilities.HasFlag(DeviceCapabilities.HasBattery))
            {
                GpuSample dg = GetEffectivePrimaryGpu();
                if (dg != null && dg.IsDiscrete && dg.TempC > 0)
                {
                    line3 = (dg.PowerWatts >= 1.0)
                        ? string.Format("GPU {0}℃  {1:F0} W", dg.TempC, dg.PowerWatts)
                        : string.Format("内存 {0}%  GPU {1}℃", LastTelemetry.RamLoadPct, dg.TempC);
                }
                else
                {
                    FanChannelSample primaryFan = null;
                    List<FanChannelSample> fans = BuildEffectiveFans(LastTelemetry);
                    if (fans != null)
                    {
                        for (int i = 0; i < fans.Count; i++)
                        {
                            if (fans[i] != null && !fans[i].IsPump && !fans[i].IsGpu)
                            {
                                primaryFan = fans[i];
                                break;
                            }
                        }
                    }
                    if (primaryFan != null && primaryFan.Rpm > 0)
                        line3 = string.Format("内存 {0}%  风扇 {1}", LastTelemetry.RamLoadPct, primaryFan.Rpm);
                    else if (primaryFan != null && primaryFan.DutyPct >= 0)
                        line3 = string.Format("内存 {0}%  风扇 {1}%", LastTelemetry.RamLoadPct, primaryFan.DutyPct);
                    else
                        line3 = string.Format("内存 {0}%", LastTelemetry.RamLoadPct);
                }
            }
            else
            {
                string lim = HasLimit
                    ? ((LastLimit.Upper == 100 && (LastLimit.Lower == 0 || LastLimit.Lower == 95)) ? "100%" : string.Format("{0}–{1}%", LastLimit.Lower, LastLimit.Upper))
                    : "--";
                string pctStr = (LastPower.Percent >= 0) ? (LastPower.Percent + "%") : "--";
                line3 = _lastFastOnAc
                    ? string.Format("电量 {0}  上限 {1}", pctStr, lim)
                    : ((_lastFastTempC > 0) ? string.Format("电量 {0}  {1} ℃", pctStr, _lastFastTempC) : ("电量 " + pctStr));
            }

            bool warmingUp = (cpuHist == null || cpuHist.Length == 0) && LastTelemetry.RamLoadPct <= 0 && _lastFastTempC <= 0;
            string tip = warmingUp ? "MagicHub  初始化中..." : (line1 + "\n" + line2 + "\n" + line3);
            if (tip.Length > 127) tip = tip.Substring(0, 127);
            if (_trayIcon != null) _trayIcon.Update(nextHIcon, tip);
        }

        private static string BuildTooltipMetricsLine(int cpuPct, bool onAc, double watts, int tempC)
        {
            string s = string.Format("CPU {0}%", cpuPct);
            if (watts > 0.2)
                s += onAc ? string.Format("  {0:F1} W", watts) : string.Format("  整机 {0:F1} W", watts);
            if (onAc && tempC > 0)
                s += string.Format("  {0} ℃", tempC);
            return s;
        }

        private void StartShowListenerThread()
        {
            if (_showEvent == null && _exitEvent == null) return;
            Thread t = new Thread((ThreadStart)delegate
            {
                List<WaitHandle> handles = new List<WaitHandle>(2);
                int showIdx = -1;
                int exitIdx = -1;
                if (_showEvent != null) { showIdx = handles.Count; handles.Add(_showEvent); }
                if (_exitEvent != null) { exitIdx = handles.Count; handles.Add(_exitEvent); }
                WaitHandle[] waitArr = handles.ToArray();

                while (!_disposed)
                {
                    try
                    {
                        int hit = WaitHandle.WaitAny(waitArr, 1000);
                        if (_disposed) break;
                        if (hit == showIdx)
                        {
                            _dispatcher.BeginInvoke((Action)ShowFlyout);
                        }
                        else if (hit == exitIdx)
                        {
                            _dispatcher.BeginInvoke((Action)ExitApplication);
                            break;
                        }
                    }
                    catch { break; }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        public void RestartElevated()
        {
            try
            {
                string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--tray --wait-instance",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                System.Diagnostics.Process.Start(psi);
                ExitApplication();
            }
            catch
            {
                ShowNotice("已取消管理员提权", false);
            }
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

            if (Hw != null)
            {
                if (Hw.FanService != null)
                {
                    try { Hw.FanService.Dispose(); } catch { }
                }
                if (Hw.MorefineFan != null)
                {
                    try { Hw.MorefineFan.Dispose(); } catch { }
                }
                if (Hw.NuvotonFans != null)
                {
                    try { Hw.NuvotonFans.RestoreAllAuto(); } catch { }
                }
                if (Hw.NvidiaGpu != null)
                {
                    try { Hw.NvidiaGpu.Dispose(); } catch { }
                }
            }

            if (KeepAwakeOn) HardwareControls.SetKeepAwake(false);
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;

            _usage.Flush();
            _minuteTimer.Stop();
            _trayCpuTimer.Stop();
            _trayAnimTimer.Stop();
            _displayDebounceTimer.Stop();
            _trimTimer.Stop();
            _bootTuneTimer.Stop();

            if (_powerNotifyHandle != IntPtr.Zero) UnregisterPowerSettingNotification(_powerNotifyHandle);
            if (_msgWin != null) _msgWin.DestroyHandle();
            if (_ctxMenu != null) { try { _ctxMenu.Close(); } catch { } }
            if (_flyout != null) { try { _flyout.ForceClose(); } catch { } }
            if (_trayIcon != null) _trayIcon.Dispose();
            HardwareControls.DisposeResources();
            WmiBatteryClient.DisposeSharedWmi();
        }
    }
}
