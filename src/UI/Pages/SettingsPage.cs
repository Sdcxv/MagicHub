using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class SettingsPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        // 顶部动态子切页：充电(0) | 功耗(1) | 风扇(3) | 系统(2)
        private readonly Grid _setTabTrack;
        private readonly ColumnDefinition _colTabSetCharge, _colTabSetFan;
        private readonly Border _setTabPill;
        private readonly Button _tabSetCharge, _tabSetFan;
        private readonly TranslateTransform _setTabPillTx;
        private readonly TextBlock[] _tabLabels;
        private readonly FrameworkElement[] _tabPanels;
        private int _activeTab = 0;
        private int _lastTab = -1;
        private bool _pendingTabIntro = false;
        private bool _hasChargeLimitTab = true;
        private bool _hasFanTab = false;

        // --- 子切页 3：风扇 ---
        private readonly Button _btnFanSilent, _btnFanNormal, _btnFanPerf, _btnFanRestoreAuto;
        private readonly Ellipse _dotFanSilent, _dotFanNormal, _dotFanPerf;
        private readonly CheckBox _chkFanLinked;
        private readonly StackPanel _fanChannelsHost;
        private readonly TextBlock _txtFanChannelsEmpty;
        private readonly TextBlock _lblSmartAlerts;

        public int ActiveTab { get { return _activeTab; } }

        // --- 子切页 0：充电 ---
        private readonly Grid _batModeTrack;
        private readonly TranslateTransform _batModePillTx;
        private readonly TextBlock _lblAdaptive, _lblProtect, _lblFull, _lblCustom, _txtModeDesc;
        private readonly StackPanel _panelAdaptiveConfig, _panelCustomConfig;
        private readonly StackPanel _wdTimeRow, _weTimeRow;
        private readonly CheckBox _chkWorkday, _chkWeekend;
        private readonly TextBlock _txtWdStart, _txtWdEnd, _txtWeStart, _txtWeEnd;
        private readonly Button _btnWdStartMinus, _btnWdStartPlus, _btnWdEndMinus, _btnWdEndPlus;
        private readonly Button _btnWeStartMinus, _btnWeStartPlus, _btnWeEndMinus, _btnWeEndPlus;
        private readonly TextBlock _txtCustomLow, _txtCustomUp;
        private readonly Button _btnApplyRange;
        private readonly Button _btnChargeLimitStatus;
        private readonly TextBlock _txtChargeLimitStatus;
        private int _customLow = 60;
        private int _customUp = 80;
        private bool _customDirty;
        private int _lastModeIdx = -1;

        // --- 子切页 1：功耗 ---
        private readonly TextBlock _txtPkg, _txtTemp, _txtFreq, _txtFreqCap;
        private readonly Button _cardQuiet, _cardBal, _cardPerf, _btnApplyCustom;
        private readonly Ellipse _dotQuiet, _dotBal, _dotPerf;
        private readonly Border _smuWarnBanner;
        private readonly StackPanel _smuSlidersBlock;
        private readonly Slider _sldStapm, _sldFast, _sldTemp, _sldFreq;
        private readonly TextBlock _txtValStapm, _txtValFast, _txtValTemp, _txtValFreq;
        private readonly CheckBox _chkBootApply;

        // --- 子切页 2：系统 ---
        private readonly Border _cardOemKeyboard;
        private readonly StackPanel _rowMeetingAuto, _rowMeetBright, _rowLowBatLock;
        private readonly Button _btnKbd0, _btnKbd1, _btnKbd2;
        private readonly Button _btnKbdTimeout;
        private readonly CheckBox _chkFnLock;
        private readonly CheckBox _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkAutoStart;
        private readonly Grid _meetBrightRow;
        private readonly TextBlock _txtMeetBright, _txtPrivStatus, _txtVersion;
        private readonly Slider _sldMeetBright;
        private readonly Button _btnElevate;
        private readonly DispatcherTimer _sliderSaveTimer;

        private bool _suppress;
        private bool _meetDragging;

        public bool IsMeetBrightBusy
        {
            get { return _meetDragging || _sldMeetBright.IsMouseCaptureWithin || _sliderSaveTimer.IsEnabled; }
        }

        public SettingsPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("SettingsPage.xaml");

            // 顶部动态子切页
            _setTabTrack     = (Grid)Root.FindName("SetTabTrack");
            _colTabSetCharge = (ColumnDefinition)Root.FindName("ColTabSetCharge");
            _colTabSetFan    = (ColumnDefinition)Root.FindName("ColTabSetFan");
            _setTabPill      = (Border)Root.FindName("SetTabPill");
            _tabSetCharge    = (Button)Root.FindName("TabSetCharge");
            _tabSetFan       = (Button)Root.FindName("TabSetFan");
            _setTabPillTx    = (TranslateTransform)Root.FindName("SetTabPillTx");
            _setTabTrack.SizeChanged += delegate
            {
                int tabCount;
                int visualIdx;
                int firstCol;
                ComputeVisibleTabLayout(_hasChargeLimitTab, _hasFanTab, _activeTab, out tabCount, out visualIdx, out firstCol);
                PanelWindow.MoveSegmentedPill(_setTabTrack, _setTabPillTx, tabCount, visualIdx, false, 324.0);
            };
            _tabLabels = new[]
            {
                (TextBlock)Root.FindName("LblTabSetCharge"),
                (TextBlock)Root.FindName("LblTabSetPower"),
                (TextBlock)Root.FindName("LblTabSetSystem"),
                (TextBlock)Root.FindName("LblTabSetFan")
            };
            _tabPanels = new FrameworkElement[]
            {
                (FrameworkElement)Root.FindName("PanelSetCharge"),
                (FrameworkElement)Root.FindName("PanelSetPower"),
                (FrameworkElement)Root.FindName("PanelSetSystem"),
                (FrameworkElement)Root.FindName("PanelSetFan")
            };

            _tabSetCharge.Click += delegate { SelectTab(0); };
            ((Button)Root.FindName("TabSetPower")).Click  += delegate { SelectTab(1); };
            _tabSetFan.Click    += delegate { SelectTab(3); };
            ((Button)Root.FindName("TabSetSystem")).Click += delegate { SelectTab(2); };

            // ================= 子切页 0：充电 =================
            byte l, u;
            SettingsStore.GetCustomRange(out l, out u);
            _customLow = l;
            _customUp = u;

            _batModeTrack  = (Grid)Root.FindName("BatModeTrack");
            _batModePillTx = (TranslateTransform)Root.FindName("BatModePillTx");
            _lblAdaptive   = (TextBlock)Root.FindName("LblModeAdaptive");
            _lblProtect    = (TextBlock)Root.FindName("LblModeProtect");
            _lblFull       = (TextBlock)Root.FindName("LblModeFull");
            _lblCustom     = (TextBlock)Root.FindName("LblModeCustom");
            _txtModeDesc   = (TextBlock)Root.FindName("TxtModeDesc");

            _batModeTrack.SizeChanged += delegate
            {
                if (_lastModeIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_batModeTrack, _batModePillTx, 4, _lastModeIdx, false, 300.0);
            };

            ((Button)Root.FindName("BtnModeAdaptive")).Click += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            ((Button)Root.FindName("BtnModeProtect")).Click  += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };
            ((Button)Root.FindName("BtnModeFull")).Click     += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };
            ((Button)Root.FindName("BtnModeCustom")).Click   += delegate
            {
                _customDirty = false;
                UpdateApplyRangeStyle();
                SettingsStore.SaveCustomRange((byte)_customLow, (byte)_customUp);
                _host.SwitchChargeModeAsync(ChargeControlMode.Custom);
            };

            _panelAdaptiveConfig = (StackPanel)Root.FindName("PanelAdaptiveConfig");
            _panelCustomConfig   = (StackPanel)Root.FindName("PanelCustomConfig");
            _wdTimeRow           = (StackPanel)Root.FindName("WdTimeRow");
            _weTimeRow           = (StackPanel)Root.FindName("WeTimeRow");
            _chkWorkday          = (CheckBox)Root.FindName("ChkWorkday");
            _chkWeekend          = (CheckBox)Root.FindName("ChkWeekend");
            _txtWdStart          = (TextBlock)Root.FindName("TxtWdStart");
            _txtWdEnd            = (TextBlock)Root.FindName("TxtWdEnd");
            _txtWeStart          = (TextBlock)Root.FindName("TxtWeStart");
            _txtWeEnd            = (TextBlock)Root.FindName("TxtWeEnd");
            _btnWdStartMinus     = (Button)Root.FindName("BtnWdStartMinus");
            _btnWdStartPlus      = (Button)Root.FindName("BtnWdStartPlus");
            _btnWdEndMinus       = (Button)Root.FindName("BtnWdEndMinus");
            _btnWdEndPlus        = (Button)Root.FindName("BtnWdEndPlus");
            _btnWeStartMinus     = (Button)Root.FindName("BtnWeStartMinus");
            _btnWeStartPlus      = (Button)Root.FindName("BtnWeStartPlus");
            _btnWeEndMinus       = (Button)Root.FindName("BtnWeEndMinus");
            _btnWeEndPlus        = (Button)Root.FindName("BtnWeEndPlus");

            _chkWorkday.Checked   += delegate { if (!_suppress) { SettingsStore.SetWorkdayEnabled(true);  UpdateScheduleEnableState(); _host.RefreshAllAsync(false); } };
            _chkWorkday.Unchecked += delegate { if (!_suppress) { SettingsStore.SetWorkdayEnabled(false); UpdateScheduleEnableState(); _host.RefreshAllAsync(false); } };
            _chkWeekend.Checked   += delegate { if (!_suppress) { SettingsStore.SetWeekendEnabled(true);  UpdateScheduleEnableState(); _host.RefreshAllAsync(false); } };
            _chkWeekend.Unchecked += delegate { if (!_suppress) { SettingsStore.SetWeekendEnabled(false); UpdateScheduleEnableState(); _host.RefreshAllAsync(false); } };

            _btnWdStartMinus.Click += delegate { AdjustHour(true,  true,  -1); };
            _btnWdStartPlus.Click  += delegate { AdjustHour(true,  true,   1); };
            _btnWdEndMinus.Click   += delegate { AdjustHour(true,  false, -1); };
            _btnWdEndPlus.Click    += delegate { AdjustHour(true,  false,  1); };
            _btnWeStartMinus.Click += delegate { AdjustHour(false, true,  -1); };
            _btnWeStartPlus.Click  += delegate { AdjustHour(false, true,   1); };
            _btnWeEndMinus.Click   += delegate { AdjustHour(false, false, -1); };
            _btnWeEndPlus.Click    += delegate { AdjustHour(false, false,  1); };

            _txtCustomLow  = (TextBlock)Root.FindName("TxtCustomLow");
            _txtCustomUp   = (TextBlock)Root.FindName("TxtCustomUp");
            _btnApplyRange = (Button)Root.FindName("BtnApplyRange");
            _txtCustomLow.Text = _customLow + "%";
            _txtCustomUp.Text  = _customUp + "%";

            ((Button)Root.FindName("BtnLowMinus")).Click += delegate { AdjustCustom(-5, 0); };
            ((Button)Root.FindName("BtnLowPlus")).Click  += delegate { AdjustCustom(5, 0); };
            ((Button)Root.FindName("BtnUpMinus")).Click  += delegate { AdjustCustom(0, -5); };
            ((Button)Root.FindName("BtnUpPlus")).Click   += delegate { AdjustCustom(0, 5); };
            _btnApplyRange.Click += delegate
            {
                _customDirty = false;
                UpdateApplyRangeStyle();
                SettingsStore.SaveCustomRange((byte)_customLow, (byte)_customUp);
                _host.SwitchChargeModeAsync(ChargeControlMode.Custom);
            };

            _btnChargeLimitStatus = (Button)Root.FindName("BtnChargeLimitStatus");
            _txtChargeLimitStatus = (TextBlock)Root.FindName("TxtChargeLimitStatus");
            _btnChargeLimitStatus.Click += delegate { _host.RefreshAllAsync(true); };

            // ================= 子切页 1：功耗 =================
            _txtPkg     = (TextBlock)Root.FindName("TxtTunePkg");
            _txtTemp    = (TextBlock)Root.FindName("TxtTuneTemp");
            _txtFreq    = (TextBlock)Root.FindName("TxtTuneFreq");
            _txtFreqCap = (TextBlock)Root.FindName("TxtTuneFreqCap");

            _cardQuiet = (Button)Root.FindName("CardQuiet");
            _cardBal   = (Button)Root.FindName("CardBal");
            _cardPerf  = (Button)Root.FindName("CardPerf");
            _dotQuiet  = (Ellipse)Root.FindName("DotQuiet");
            _dotBal    = (Ellipse)Root.FindName("DotBal");
            _dotPerf   = (Ellipse)Root.FindName("DotPerf");

            _cardQuiet.Click += delegate { SyncSlidersToPreset(TuningPreset.Quiet); _host.ApplyTuningPresetAsync(TuningPreset.Quiet); };
            _cardBal.Click   += delegate { SyncSlidersToPreset(TuningPreset.Balanced); _host.ApplyTuningPresetAsync(TuningPreset.Balanced); };
            _cardPerf.Click  += delegate { SyncSlidersToPreset(TuningPreset.Performance); _host.ApplyTuningPresetAsync(TuningPreset.Performance); };

            _smuWarnBanner   = (Border)Root.FindName("SmuWarnBanner");
            _smuSlidersBlock = (StackPanel)Root.FindName("SmuSlidersBlock");

            ((Button)Root.FindName("BtnRunAsAdmin")).Click += delegate { RestartAsAdministrator(); };

            _sldStapm       = (Slider)Root.FindName("SldStapm");
            _sldFast        = (Slider)Root.FindName("SldFast");
            _sldTemp        = (Slider)Root.FindName("SldTemp");
            _sldFreq        = (Slider)Root.FindName("SldFreq");
            _txtValStapm    = (TextBlock)Root.FindName("TxtValStapm");
            _txtValFast     = (TextBlock)Root.FindName("TxtValFast");
            _txtValTemp     = (TextBlock)Root.FindName("TxtValTemp");
            _txtValFreq     = (TextBlock)Root.FindName("TxtValFreq");
            _btnApplyCustom = (Button)Root.FindName("BtnApplyCustom");
            _chkBootApply   = (CheckBox)Root.FindName("ChkBootApply");

            _sldStapm.ValueChanged += delegate
            {
                int st = (int)_sldStapm.Value;
                _txtValStapm.Text = st + " W";
                if (!_suppress && _sldFast.Value < st)
                    _sldFast.Value = st;
            };
            _sldFast.ValueChanged += delegate
            {
                int fa = (int)_sldFast.Value;
                _txtValFast.Text = fa + " W";
                if (!_suppress && _sldStapm.Value > fa)
                    _sldStapm.Value = fa;
            };
            _sldTemp.ValueChanged += delegate { _txtValTemp.Text = ((int)_sldTemp.Value) + " ℃"; };
            _sldFreq.ValueChanged += delegate
            {
                int v = (int)_sldFreq.Value;
                _txtValFreq.Text = (v >= 4500) ? "无限制" : string.Format("{0:F1} GHz", v / 1000.0);
            };

            _btnApplyCustom.Click += delegate
            {
                int st = (int)_sldStapm.Value;
                int fa = Math.Max(st, (int)_sldFast.Value);
                int sl = Math.Max(st, Math.Min(fa, (st + fa) / 2));
                int tc = (int)_sldTemp.Value;
                int fr = ((int)_sldFreq.Value >= 4500) ? 0 : (int)_sldFreq.Value;
                _host.ApplyCustomTuningAsync(st, fa, sl, tc, fr);
            };

            _chkBootApply.Checked   += delegate { if (!_suppress) SettingsStore.SetTuneAutoApplyBoot(true); };
            _chkBootApply.Unchecked += delegate { if (!_suppress) SettingsStore.SetTuneAutoApplyBoot(false); };

            SyncSlidersToPreset((TuningPreset)SettingsStore.GetTuningPreset());

            // ================= 子切页 3：风扇 =================
            _btnFanSilent        = (Button)Root.FindName("BtnFanSilent");
            _btnFanNormal        = (Button)Root.FindName("BtnFanNormal");
            _btnFanPerf          = (Button)Root.FindName("BtnFanPerf");
            _dotFanSilent        = (Ellipse)Root.FindName("DotFanSilent");
            _dotFanNormal        = (Ellipse)Root.FindName("DotFanNormal");
            _dotFanPerf          = (Ellipse)Root.FindName("DotFanPerf");
            _chkFanLinked        = (CheckBox)Root.FindName("ChkFanLinked");
            _btnFanRestoreAuto   = (Button)Root.FindName("BtnFanRestoreAuto");
            _fanChannelsHost     = (StackPanel)Root.FindName("FanChannelsHost");
            _txtFanChannelsEmpty = (TextBlock)Root.FindName("TxtFanChannelsEmpty");

            _btnFanSilent.Click      += delegate { _host.SetFanPresetAsync(FanPreset.Silent); };
            _btnFanNormal.Click      += delegate { _host.SetFanPresetAsync(FanPreset.Normal); };
            _btnFanPerf.Click        += delegate { _host.SetFanPresetAsync(FanPreset.Performance); };
            _btnFanRestoreAuto.Click += delegate { _host.RestoreFansAutoAsync(); };
            _chkFanLinked.Checked    += delegate { if (!_suppress) _host.SetFanLinkedToPerf(true); };
            _chkFanLinked.Unchecked  += delegate { if (!_suppress) _host.SetFanLinkedToPerf(false); };

            // ================= 子切页 2：系统 =================
            _cardOemKeyboard = (Border)Root.FindName("CardOemKeyboard");
            _rowMeetingAuto  = (StackPanel)Root.FindName("RowMeetingAuto");
            _rowMeetBright   = (StackPanel)Root.FindName("RowMeetBright");
            _rowLowBatLock   = (StackPanel)Root.FindName("RowLowBatLock");

            ((Button)Root.FindName("BtnExit")).Click += delegate { _host.ExitApplication(); };

            _btnKbd0 = (Button)Root.FindName("BtnKbd0");
            _btnKbd1 = (Button)Root.FindName("BtnKbd1");
            _btnKbd2 = (Button)Root.FindName("BtnKbd2");
            _btnKbd0.Click += delegate { _host.SetKeyboardBacklightLevelAsync(0); };
            _btnKbd1.Click += delegate { _host.SetKeyboardBacklightLevelAsync(1); };
            _btnKbd2.Click += delegate { _host.SetKeyboardBacklightLevelAsync(2); };

            _btnKbdTimeout = (Button)Root.FindName("BtnKbdTimeout");
            _btnKbdTimeout.Click += delegate { _host.CycleKeyboardTimeoutAsync(); };

            _chkFnLock = (CheckBox)Root.FindName("ChkFnLock");
            _chkFnLock.Checked   += delegate { if (!_suppress) _host.SetFnLockAsync(true); };
            _chkFnLock.Unchecked += delegate { if (!_suppress) _host.SetFnLockAsync(false); };

            _chkMeetingAuto = (CheckBox)Root.FindName("ChkMeetingAuto");
            _meetBrightRow  = (Grid)Root.FindName("MeetBrightRow");
            _sldMeetBright  = (Slider)Root.FindName("SldMeetBright");
            _txtMeetBright  = (TextBlock)Root.FindName("TxtMeetBright");
            _chkLowBatLock  = (CheckBox)Root.FindName("ChkLowBatLock");
            _chkSmartAlerts = (CheckBox)Root.FindName("ChkSmartAlerts");
            _lblSmartAlerts = (TextBlock)Root.FindName("LblSmartAlerts");
            _chkAutoStart   = (CheckBox)Root.FindName("ChkAutoStart");
            _txtPrivStatus  = (TextBlock)Root.FindName("TxtPrivStatus");
            _btnElevate     = (Button)Root.FindName("BtnElevate");
            _txtVersion     = (TextBlock)Root.FindName("TxtVersion");

            _txtVersion.Text = SettingsStore.GetAppVersionText();

            _chkMeetingAuto.Checked += delegate
            {
                if (!_suppress)
                {
                    _host.SetMeetingAutoEnabledAsync(true);
                    _meetBrightRow.Visibility = Visibility.Visible;
                    FluentAnim.SlideFadeIn(_meetBrightRow, 0, -4, 180, _win.IsVisible);
                }
            };
            _chkMeetingAuto.Unchecked += delegate
            {
                if (!_suppress)
                {
                    _host.SetMeetingAutoEnabledAsync(false);
                    _meetBrightRow.Visibility = Visibility.Collapsed;
                }
            };

            _sliderSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _sliderSaveTimer.Tick += delegate
            {
                _sliderSaveTimer.Stop();
                SettingsStore.SetMeetingBrightness((int)_sldMeetBright.Value);
            };
            _sldMeetBright.PreviewMouseLeftButtonDown += delegate { _meetDragging = true; };
            _sldMeetBright.PreviewMouseLeftButtonUp   += delegate { _meetDragging = false; };
            _sldMeetBright.LostMouseCapture           += delegate { _meetDragging = false; };
            _sldMeetBright.ValueChanged += delegate
            {
                _txtMeetBright.Text = ((int)_sldMeetBright.Value) + "%";
                if (!_suppress) { _sliderSaveTimer.Stop(); _sliderSaveTimer.Start(); }
            };

            _chkLowBatLock.Checked += delegate
            {
                if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(true); _host.ReevaluateRulesNow(); }
            };
            _chkLowBatLock.Unchecked += delegate
            {
                if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(false); _host.ReevaluateRulesNow(); }
            };
            _chkSmartAlerts.Checked += delegate
            {
                if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(true); _host.ReevaluateRulesNow(); }
            };
            _chkSmartAlerts.Unchecked += delegate
            {
                if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(false); _host.ReevaluateRulesNow(); }
            };

            _chkAutoStart.Checked   += delegate { if (!_suppress) ApplyAutoStartAsync(true); };
            _chkAutoStart.Unchecked += delegate { if (!_suppress) ApplyAutoStartAsync(false); };

            _btnElevate.Click += delegate { RestartAsAdministrator(); };

            bool elevated = WmiBatteryClient.IsElevated();
            _txtPrivStatus.Text    = elevated ? "已开启" : "未开启";
            _btnElevate.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;

            // 为设置页全部拨动开关挂载仅点击触发的非线性弹性动画（初始化与读回保持瞬准零错位）
            CheckBox[] switches = new[]
            {
                _chkWorkday, _chkWeekend, _chkBootApply, _chkFnLock,
                _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkAutoStart, _chkFanLinked
            };
            for (int i = 0; i < switches.Length; i++) FluentAnim.AttachSwitchSpring(switches[i]);
        }

        public void SelectTab(int idx)
        {
            int next = Math.Max(0, Math.Min(3, idx));
            if (next != _activeTab)
            {
                _pendingTabIntro = true;
                _activeTab = next;
            }
            if (_activeTab == 1)
            {
                SyncSlidersToPreset(_host.CurrentTuningPreset);
                _host.RefreshSmuOnlyAsync();
            }
            else if (_activeTab == 2)
            {
                RefreshAutoStartAsync();
            }
            _win.RenderFromHostSnapshot();
        }

        public void ResetTuningToDefault()
        {
            _host.ResetTuningFactoryAsync();
            SyncSlidersToPreset(TuningPreset.Balanced);
        }

        public void OnNavigatedTo()
        {
            _pendingTabIntro = true;
            RefreshAutoStartAsync();
            if (_activeTab == 1)
            {
                SyncSlidersToPreset(_host.CurrentTuningPreset);
                _host.RefreshSmuOnlyAsync();
            }
        }

        private void RefreshAutoStartAsync()
        {
            Task.Run(delegate
            {
                bool enabled = false;
                try { enabled = TaskSchedulerHelper.IsAutoStartEnabled(); } catch { }
                _win.Dispatcher.BeginInvoke((Action)delegate
                {
                    _suppress = true;
                    _chkAutoStart.IsChecked = enabled;
                    _suppress = false;
                });
            });
        }

        private void AdjustCustom(int dl, int du)
        {
            int nl = Math.Max(40, Math.Min(95, _customLow + dl));
            int nu = Math.Max(45, Math.Min(100, _customUp + du));
            if (nl >= nu)
            {
                if (dl != 0) nl = nu - 5;
                else nu = nl + 5;
            }
            _customLow = nl;
            _customUp  = nu;
            _customDirty = true;
            _txtCustomLow.Text = _customLow + "%";
            _txtCustomUp.Text  = _customUp + "%";
            UpdateApplyRangeStyle();
        }

        private void UpdateApplyRangeStyle()
        {
            _btnApplyRange.Style = (Style)_win.Resources[_customDirty ? "PrimaryBtn" : "ActionBtn"];
        }

        private void AdjustHour(bool isWorkday, bool isStart, int delta)
        {
            int s = isWorkday ? SettingsStore.GetWorkdayStartHour() : SettingsStore.GetWeekendStartHour();
            int e = isWorkday ? SettingsStore.GetWorkdayEndHour()   : SettingsStore.GetWeekendEndHour();
            if (isStart)
            {
                s = Math.Max(0, Math.Min(e - 1, s + delta));
                if (isWorkday) SettingsStore.SetWorkdayStartHour(s);
                else           SettingsStore.SetWeekendStartHour(s);
            }
            else
            {
                e = Math.Max(s + 1, Math.Min(24, e + delta));
                if (isWorkday) SettingsStore.SetWorkdayEndHour(e);
                else           SettingsStore.SetWeekendEndHour(e);
            }
            UpdateScheduleTexts();
            _host.RefreshAllAsync(false);
        }

        private void UpdateScheduleTexts()
        {
            _txtWdStart.Text = string.Format("{0:D2}:00", SettingsStore.GetWorkdayStartHour());
            _txtWdEnd.Text   = string.Format("{0:D2}:00", SettingsStore.GetWorkdayEndHour());
            _txtWeStart.Text = string.Format("{0:D2}:00", SettingsStore.GetWeekendStartHour());
            _txtWeEnd.Text   = string.Format("{0:D2}:00", SettingsStore.GetWeekendEndHour());
        }

        private void UpdateScheduleEnableState()
        {
            bool wd = SettingsStore.GetWorkdayEnabled();
            bool we = SettingsStore.GetWeekendEnabled();
            _wdTimeRow.IsEnabled = wd;
            _wdTimeRow.Opacity   = wd ? 1.0 : 0.42;
            _weTimeRow.IsEnabled = we;
            _weTimeRow.Opacity   = we ? 1.0 : 0.42;
            _btnWdStartMinus.IsEnabled = wd;
            _btnWdStartPlus.IsEnabled  = wd;
            _btnWdEndMinus.IsEnabled   = wd;
            _btnWdEndPlus.IsEnabled    = wd;
            _btnWeStartMinus.IsEnabled = we;
            _btnWeStartPlus.IsEnabled  = we;
            _btnWeEndMinus.IsEnabled   = we;
            _btnWeEndPlus.IsEnabled    = we;
        }

        private void ApplyProfileSliderBounds()
        {
            if (_host.Hw == null || _host.Hw.Profile == null) return;
            DeviceProfile p = _host.Hw.Profile;
            bool prevSuppress = _suppress;
            _suppress = true;
            if (p.MinPowerW > 0 && p.MaxPowerW >= p.MinPowerW)
            {
                _sldStapm.Minimum = p.MinPowerW;
                _sldStapm.Maximum = p.MaxPowerW;
                _sldFast.Minimum  = p.MinPowerW;
                _sldFast.Maximum  = p.MaxPowerW;
            }
            if (p.MinTempC > 0 && p.MaxTempC >= p.MinTempC)
            {
                _sldTemp.Minimum = p.MinTempC;
                _sldTemp.Maximum = p.MaxTempC;
            }
            _suppress = prevSuppress;
        }

        private void SyncSlidersToPreset(TuningPreset preset)
        {
            ApplyProfileSliderBounds();
            DeviceProfile p = (_host.Hw != null) ? _host.Hw.Profile : null;
            int st, fa, sl, tc, fm;
            SmuTuner.GetPresetParams(preset, p, out st, out fa, out sl, out tc, out fm);
            double minW = _sldStapm.Minimum;
            double maxW = _sldStapm.Maximum;
            double minT = _sldTemp.Minimum;
            double maxT = _sldTemp.Maximum;
            _suppress = true;
            _sldStapm.Value = Math.Max(minW, Math.Min(maxW, st));
            _sldFast.Value  = Math.Max(minW, Math.Min(maxW, fa));
            _sldTemp.Value  = Math.Max(minT, Math.Min(maxT, tc));
            _sldFreq.Value  = (fm <= 0 || fm >= 4500) ? 4500 : Math.Max(2400, fm);
            _chkBootApply.IsChecked = SettingsStore.GetTuneAutoApplyBoot();

            _txtValStapm.Text = ((int)_sldStapm.Value) + " W";
            _txtValFast.Text  = ((int)_sldFast.Value) + " W";
            _txtValTemp.Text  = ((int)_sldTemp.Value) + " ℃";
            _txtValFreq.Text  = ((int)_sldFreq.Value >= 4500) ? "无限制" : string.Format("{0:F1} GHz", ((int)_sldFreq.Value) / 1000.0);
            _suppress = false;
        }

        private void RestartAsAdministrator()
        {
            try
            {
                string exe = Assembly.GetExecutingAssembly().Location;
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    Verb = "runas"
                });
                _host.ExitApplication();
            }
            catch
            {
                // 取消 UAC 静默不弹通知
            }
        }

        private void ApplyAutoStartAsync(bool enable)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            Task.Run(delegate
            {
                try
                {
                    TaskSchedulerHelper.SetAutoStart(enable, exe);
                    _host.ShowNotice(enable ? "已开启开机自启动" : "已关闭开机自启动", false);
                }
                catch (Exception ex)
                {
                    _host.ShowNotice(ex.Message, true);
                    RefreshAutoStartAsync();
                }
            });
        }

        private static void ComputeVisibleTabLayout(bool hasChgLim, bool hasFanTab, int activeTab, out int tabCount, out int visualIdx, out int firstCol)
        {
            System.Collections.Generic.List<int> order = new System.Collections.Generic.List<int>(4);
            if (hasChgLim) order.Add(0);
            order.Add(1);
            if (hasFanTab) order.Add(3);
            order.Add(2);

            tabCount = order.Count;
            firstCol = hasChgLim ? 0 : 1;
            visualIdx = order.IndexOf(activeTab);
            if (visualIdx < 0) visualIdx = 0;
        }

        public void Render(HubState s)
        {
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            Brush muted = (Brush)_win.Resources["TextMuted"];

            bool hasChgLim = s.Capabilities.HasFlag(DeviceCapabilities.HasChargeLimit);
            bool hasFanCtrl = s.Capabilities.HasFlag(DeviceCapabilities.HasFanControl);
            _hasChargeLimitTab = hasChgLim;
            _hasFanTab = hasFanCtrl;

            if (!hasChgLim)
            {
                _tabSetCharge.Visibility = Visibility.Collapsed;
                _colTabSetCharge.Width = new GridLength(0);
                if (_activeTab == 0) _activeTab = 1;
            }
            else
            {
                _tabSetCharge.Visibility = Visibility.Visible;
                _colTabSetCharge.Width = new GridLength(1, GridUnitType.Star);
            }

            if (!hasFanCtrl)
            {
                _tabSetFan.Visibility = Visibility.Collapsed;
                _colTabSetFan.Width = new GridLength(0);
                if (_activeTab == 3) _activeTab = 1;
            }
            else
            {
                _tabSetFan.Visibility = Visibility.Visible;
                _colTabSetFan.Width = new GridLength(1, GridUnitType.Star);
            }

            for (int i = 0; i < 4; i++)
            {
                _tabPanels[i].Visibility = (i == _activeTab) ? Visibility.Visible : Visibility.Collapsed;
                _tabLabels[i].Foreground = (i == _activeTab) ? pri : sec;
                _tabLabels[i].FontWeight = (i == _activeTab) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            int tabCount;
            int visualIdx;
            int firstCol;
            ComputeVisibleTabLayout(hasChgLim, hasFanCtrl, _activeTab, out tabCount, out visualIdx, out firstCol);
            Grid.SetColumn(_setTabPill, firstCol);

            bool tabChanged = (_lastTab >= 0 && _lastTab != _activeTab);
            bool animTab = (tabChanged && _win.IsVisible && PanelWindow.AnimationsAllowed);
            int prevVisIdx;
            int dummyCount;
            int dummyFirst;
            ComputeVisibleTabLayout(hasChgLim, hasFanCtrl, _lastTab, out dummyCount, out prevVisIdx, out dummyFirst);
            double slideDx = (_lastTab >= 0 && visualIdx > prevVisIdx) ? 12 : -12;
            PanelWindow.MoveSegmentedPill(_setTabTrack, _setTabPillTx, tabCount, visualIdx, animTab, 324.0);
            _lastTab = _activeTab;

            if (_pendingTabIntro && _win.IsVisible && PanelWindow.AnimationsAllowed)
            {
                FluentAnim.SlideFadeIn(_tabPanels[_activeTab], tabChanged ? slideDx : 0, tabChanged ? 0 : 8, 210, true);
            }
            _pendingTabIntro = false;

            if (_activeTab == 0)
            {
                RenderChargeTab(s, pri, sec, muted);
            }
            else if (_activeTab == 1)
            {
                ApplyProfileSliderBounds();
                RenderPowerTab(s);
            }
            else if (_activeTab == 3)
            {
                RenderFanTab(s, pri, sec, muted);
            }
            else
            {
                RenderSystemTab(s);
            }
        }

        private void RenderFanTab(HubState s, Brush pri, Brush sec, Brush muted)
        {
            StylePresetCard(_btnFanSilent, _dotFanSilent, s.FanPreset == FanPreset.Silent);
            StylePresetCard(_btnFanNormal, _dotFanNormal, s.FanPreset == FanPreset.Normal);
            StylePresetCard(_btnFanPerf,   _dotFanPerf,   s.FanPreset == FanPreset.Performance);

            _suppress = true;
            _chkFanLinked.IsChecked = s.FanLinkedToPerf;
            _suppress = false;

            _fanChannelsHost.Children.Clear();
            bool hasFans = (s.Fans != null && s.Fans.Count > 0);
            _txtFanChannelsEmpty.Visibility = hasFans ? Visibility.Collapsed : Visibility.Visible;
            if (!hasFans) return;

            Brush accentBrush = (Brush)_win.Resources["AccentBrush"];
            Brush trackBg = (Brush)_win.Resources["TrackBg"];
            int maxRows = Math.Min(s.Fans.Count, 6);
            for (int i = 0; i < maxRows; i++)
            {
                FanChannelSample f = s.Fans[i];
                if (f == null) continue;

                StackPanel item = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 7, 0, 0) };
                Grid top = new Grid { Margin = new Thickness(0, 0, 0, 3) };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock nameTb = new TextBlock
                {
                    Text = string.IsNullOrEmpty(f.Name) ? ("风扇 " + (i + 1)) : f.Name,
                    FontSize = 12,
                    Foreground = pri,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(nameTb, 0);
                top.Children.Add(nameTb);

                string valText = "--";
                if (f.Rpm > 0 && f.DutyPct >= 0) valText = string.Format("{0} RPM · {1}%", f.Rpm, f.DutyPct);
                else if (f.Rpm > 0) valText = f.Rpm + " RPM";
                else if (f.Rpm == 0 && f.DutyPct >= 0) valText = string.Format("停转 · {0}%", f.DutyPct);
                else if (f.Rpm == 0) valText = "停转";
                else if (f.DutyPct >= 0) valText = f.DutyPct + "%";

                TextBlock valTb = new TextBlock
                {
                    Text = valText,
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = sec,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Typography.SetNumeralAlignment(valTb, FontNumeralAlignment.Tabular);
                Grid.SetColumn(valTb, 1);
                top.Children.Add(valTb);
                item.Children.Add(top);

                double ratio = (f.DutyPct >= 0)
                    ? Math.Max(0.0, Math.Min(1.0, f.DutyPct / 100.0))
                    : ((f.Rpm > 0) ? Math.Max(0.05, Math.Min(1.0, f.Rpm / 3000.0)) : 0.0);
                Grid barHost = new Grid { Height = 4 };
                barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = trackBg });
                if (ratio > 0.005)
                {
                    Grid fg = new Grid();
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                    Border fill = new Border { CornerRadius = new CornerRadius(2), Background = accentBrush };
                    Grid.SetColumn(fill, 0);
                    fg.Children.Add(fill);
                    barHost.Children.Add(fg);
                }
                item.Children.Add(barHost);
                _fanChannelsHost.Children.Add(item);
            }
        }

        private void RenderChargeTab(HubState s, Brush pri, Brush sec, Brush muted)
        {
            int idx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                    : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2
                    : (s.ChargeMode == ChargeControlMode.Custom)    ? 3 : 0;

            bool animate = (_lastModeIdx >= 0 && _lastModeIdx != idx && _win.IsVisible && PanelWindow.AnimationsAllowed);
            PanelWindow.MoveSegmentedPill(_batModeTrack, _batModePillTx, 4, idx, animate, 300.0);
            _lastModeIdx = idx;

            SetSegText(_lblAdaptive, idx == 0, pri, sec);
            SetSegText(_lblProtect,  idx == 1, pri, sec);
            SetSegText(_lblFull,     idx == 2, pri, sec);
            SetSegText(_lblCustom,   idx == 3, pri, sec);

            if (s.ChargeMode == ChargeControlMode.Adaptive)
                _txtModeDesc.Text = "工作时段上限 80%，其余时间 100%";
            else if (s.ChargeMode == ChargeControlMode.Protect70)
                _txtModeDesc.Text = "保持电量在 60–80%";
            else if (s.ChargeMode == ChargeControlMode.FullOnce)
                _txtModeDesc.Text = "单次充满至 100%，之后自动恢复";
            else
                _txtModeDesc.Text = "按设定电量区间自动开始和停止充电";

            // 渐进披露：仅在对应模式下展开配置，带平滑渐入
            Visibility adpVis = (idx == 0) ? Visibility.Visible : Visibility.Collapsed;
            Visibility cusVis = (idx == 3) ? Visibility.Visible : Visibility.Collapsed;
            bool adpRevealed = (_panelAdaptiveConfig.Visibility != Visibility.Visible && adpVis == Visibility.Visible && animate);
            bool cusRevealed = (_panelCustomConfig.Visibility != Visibility.Visible && cusVis == Visibility.Visible && animate);
            _panelAdaptiveConfig.Visibility = adpVis;
            _panelCustomConfig.Visibility   = cusVis;
            if (adpRevealed) FluentAnim.SlideFadeIn(_panelAdaptiveConfig, 0, -4, 180, true);
            if (cusRevealed) FluentAnim.SlideFadeIn(_panelCustomConfig, 0, -4, 180, true);

            if (idx == 0)
            {
                _suppress = true;
                _chkWorkday.IsChecked = SettingsStore.GetWorkdayEnabled();
                _chkWeekend.IsChecked = SettingsStore.GetWeekendEnabled();
                _suppress = false;
                UpdateScheduleTexts();
                UpdateScheduleEnableState();
            }
            else if (idx == 3)
            {
                UpdateApplyRangeStyle();
            }

            // 当前限充状态小卡
            if (s.ChargePending)
            {
                _txtChargeLimitStatus.Text       = "同步中…";
                _txtChargeLimitStatus.Foreground = (Brush)_win.Resources["AccentBrush"];
                _btnChargeLimitStatus.IsHitTestVisible = false;
                _btnChargeLimitStatus.ToolTip = null;
            }
            else if (s.ChargeSyncMismatch)
            {
                _txtChargeLimitStatus.Text       = "未同步，点击重试";
                _txtChargeLimitStatus.Foreground = (Brush)_win.Resources["WarnBrush"];
                _btnChargeLimitStatus.IsHitTestVisible = true;
                _btnChargeLimitStatus.ToolTip = "点击重新同步充电上限";
            }
            else if (s.HasChargeLimit)
            {
                _txtChargeLimitStatus.Text = (s.ChargeLimit.Upper == 100 && s.ChargeLimit.Lower == 0)
                    ? "上限 100%"
                    : string.Format("{0}–{1}%", s.ChargeLimit.Lower, s.ChargeLimit.Upper);
                _txtChargeLimitStatus.Foreground = pri;
                _btnChargeLimitStatus.IsHitTestVisible = false;
                _btnChargeLimitStatus.ToolTip = null;
            }
            else
            {
                _txtChargeLimitStatus.Text       = "--";
                _txtChargeLimitStatus.Foreground = muted;
                _btnChargeLimitStatus.IsHitTestVisible = false;
                _btnChargeLimitStatus.ToolTip = null;
            }
        }

        private void RenderPowerTab(HubState s)
        {
            HardwareTelemetry t = s.Telemetry;
            _txtPkg.Text     = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
            _txtTemp.Text    = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtFreq.Text    = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
            _txtFreqCap.Text = (s.MaxFreqMhz > 0) ? string.Format("{0:F1} GHz", s.MaxFreqMhz / 1000.0) : "无限制";

            bool smuOk = s.Smu != null && s.Smu.Ok;
            bool locked = s.LowBatteryLocked;

            _cardQuiet.IsEnabled      = !locked;
            _cardBal.IsEnabled        = !locked;
            _cardPerf.IsEnabled       = !locked;
            _btnApplyCustom.IsEnabled = !locked;

            _sldStapm.IsEnabled = smuOk && !locked;
            _sldFast.IsEnabled  = smuOk && !locked;
            _sldTemp.IsEnabled  = smuOk && !locked;
            _smuSlidersBlock.Opacity = (smuOk && !locked) ? 1.0 : 0.42;
            _sldFreq.IsEnabled  = !locked;

            _smuWarnBanner.Visibility = smuOk ? Visibility.Collapsed : Visibility.Visible;

            StylePresetCard(_cardQuiet, _dotQuiet, IsPresetActive(s, TuningPreset.Quiet, smuOk));
            StylePresetCard(_cardBal,   _dotBal,   IsPresetActive(s, TuningPreset.Balanced, smuOk));
            StylePresetCard(_cardPerf,  _dotPerf,  IsPresetActive(s, TuningPreset.Performance, smuOk));
        }

        private bool IsPresetActive(HubState s, TuningPreset preset, bool smuOk)
        {
            if (s.TuningPreset != preset) return false;
            if (!smuOk) return true;
            int st, fa, sl, tc, fm;
            DeviceProfile p = (_host.Hw != null) ? _host.Hw.Profile : null;
            SmuTuner.GetPresetParams(preset, p, out st, out fa, out sl, out tc, out fm);
            return Math.Abs(s.Smu.StapmLimit - st) <= 1.5 && Math.Abs(s.Smu.TctlTemp - tc) <= 1.5;
        }

        private void RenderSystemTab(HubState s)
        {
            bool hasBat    = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            bool hasOemKbd = s.Capabilities.HasFlag(DeviceCapabilities.HasOemKeyboardExtras);

            _cardOemKeyboard.Visibility = hasOemKbd ? Visibility.Visible : Visibility.Collapsed;
            _rowMeetingAuto.Visibility  = hasBat ? Visibility.Visible : Visibility.Collapsed;
            _rowMeetBright.Visibility   = hasBat ? Visibility.Visible : Visibility.Collapsed;
            _rowLowBatLock.Visibility   = hasBat ? Visibility.Visible : Visibility.Collapsed;

            bool isAdmin = WmiBatteryClient.IsElevated();
            _btnKbd0.IsEnabled = isAdmin;
            _btnKbd1.IsEnabled = isAdmin;
            _btnKbd2.IsEnabled = isAdmin;

            int secT = s.KbdTimeoutSec;
            if (secT < 0)
            {
                _btnKbdTimeout.IsEnabled = false;
                _btnKbdTimeout.Content   = "--";
            }
            else
            {
                _btnKbdTimeout.IsEnabled = true;
                _btnKbdTimeout.Content   = (secT == 0) ? "常亮" : ((secT >= 60 && secT % 60 == 0) ? ((secT / 60) + " 分钟") : (secT + " 秒"));
            }

            bool meetOn = SettingsStore.GetMeetingAutoEnabled();
            _suppress = true;
            _chkFnLock.IsEnabled = s.FnLockOn.HasValue;
            _chkFnLock.IsChecked = s.FnLockOn.HasValue && s.FnLockOn.Value;

            _chkMeetingAuto.IsChecked = meetOn;
            if (!IsMeetBrightBusy)
            {
                _sldMeetBright.Value = SettingsStore.GetMeetingBrightness();
                _txtMeetBright.Text  = ((int)_sldMeetBright.Value) + "%";
            }
            _chkLowBatLock.IsChecked  = SettingsStore.GetLowBatteryLockEnabled();
            _chkSmartAlerts.IsChecked = SettingsStore.GetSmartAlertsEnabled();
            if (_lblSmartAlerts != null)
                _lblSmartAlerts.Text = hasBat ? "高温或慢充时提醒" : "高温时提醒";
            _suppress = false;

            _meetBrightRow.Visibility = (hasBat && meetOn) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void StylePresetCard(Button btn, Ellipse dot, bool selected)
        {
            bool wasVisible = (dot.Visibility == Visibility.Visible);
            btn.BorderBrush = (Brush)_win.Resources[selected ? "HoverRim" : "CardRim"];
            btn.Background  = (Brush)_win.Resources[selected ? "CardHoverBg" : "CardBg"];
            dot.Visibility  = selected ? Visibility.Visible : Visibility.Collapsed;
            if (selected && !wasVisible && _win.IsVisible && PanelWindow.AnimationsAllowed)
                FluentAnim.PopIn(dot, true, 200);
        }

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
