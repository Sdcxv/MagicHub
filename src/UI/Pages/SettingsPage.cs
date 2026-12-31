using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class SettingsPageController
    {
        private enum SettingsTabKind { Charge, Power, Fan, System }

        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly ScrollViewer _viewCharge;
        private readonly Grid _viewPower, _viewFan, _viewSystem;

        // 充电
        private readonly Grid _chgTrack;
        private readonly Border _chgPill;
        private readonly TranslateTransform _chgPillTx;
        private readonly TextBlock _lblChgAdaptive, _lblChgProtect, _lblChgFull, _lblChgCustom;
        private readonly StackPanel _blockChgCustom, _chgStatusHost;
        private readonly Border _blockAdaptiveSummary;
        private readonly TextBlock _txtAdaptiveSummary;
        private readonly Button _btnSkipPrecharge;
        private readonly Slider _sldChgUpper, _sldChgLower;
        private readonly TextBlock _txtChgUpperVal, _txtChgLowerVal;
        private int _lastChgIdx = -1;

        // 功耗
        private readonly Border _warnPowerNoAdmin;
        private readonly TextBlock _txtPowerWarn;
        private readonly Button _btnElevatePow;
        private readonly TextBlock _lblRb0, _valRb0, _lblRb1, _valRb1, _lblRb2, _valRb2;
        private readonly StackPanel _powerEditBody, _blockSldTctl, _blockPowerAb;
        private readonly Grid _tunePresetTrack;
        private readonly Border _tunePresetPill;
        private readonly TranslateTransform _tunePresetPillTx;
        private readonly TextBlock _lblTuneQuiet, _lblTuneBal, _lblTunePerf;
        private readonly TextBlock _lblSldStapm, _txtSldStapm, _lblSldFast, _txtSldFast, _txtSldTctl;
        private readonly Slider _sldStapm, _sldFast, _sldTctl;
        private readonly CheckBox _chkBootApply;
        private readonly Button _btnPowerReset, _btnPowerApply;
        private readonly Button[] _abBtns;
        private readonly TextBlock[] _abLbls;
        private bool _tuningDirty;
        private int _lastTuneIdx = -1;

        // 风扇曲线
        private readonly Grid _fanPresetTrack, _fanSrcTrack;
        private readonly Border _fanPresetPill, _fanSrcPill;
        private readonly TranslateTransform _fanPresetPillTx, _fanSrcPillTx;
        private readonly TextBlock _lblFanSetSilent, _lblFanSetNormal, _lblFanSetPerf;
        private readonly TextBlock _lblFanSrcCpu, _lblFanSrcGpu, _lblFanSrcMax, _lblFanSrcSys;
        private readonly StackPanel _blockFanTempSrc;
        private readonly Canvas _fanCurveCanvas;
        private readonly TextBlock _txtFanLiveRead;
        private readonly Button _btnResetFanCurve;
        private readonly StackPanel _fanLiveBarsHost;
        private readonly CheckBox _chkFanLinkPerf;
        private readonly TextBlock _txtFanState;
        private readonly Button _btnRestoreFanAuto;
        private List<FanCurvePoint> _editCurve = new List<FanCurvePoint>();
        private FanPreset _editCurvePreset = FanPreset.Normal;
        private int _selectedNodeIdx = -1;
        private int _dragNodeIdx = -1;
        private readonly DispatcherTimer _curveApplyDebounce;
        private int _lastFanPresetIdx = -1;
        private int _lastFanSrcIdx = -1;

        // 系统
        private readonly Grid _trayStyleTrack;
        private readonly Border _trayStylePill;
        private readonly TranslateTransform _trayStylePillTx;
        private readonly TextBlock _lblTraySpark, _lblTrayRing, _txtAdminOk, _txtVersion, _txtMeetBright, _txtKbdTimeout;
        private readonly CheckBox _chkAutoStart, _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkFnLock;
        private readonly StackPanel _blockMeetBright, _blockKbdExtras;
        private readonly Slider _sldMeetBright;
        private readonly Button _btnKbd0, _btnKbd1, _btnKbd2, _btnKbdTimeout;
        private readonly TextBlock _lblKbd0, _lblKbd1, _lblKbd2;
        private readonly Button _btnElevateSys;
        private readonly StackPanel _blockDataSources, _dataSourcesHost;
        private int _lastTrayStyleIdx = -1;

        private readonly List<SettingsTabKind> _tabs = new List<SettingsTabKind>();
        private int _activeTabIdx;
        private bool _suppress;
        private HubState _lastState;

        public int ActiveTab { get { return _activeTabIdx; } }

        public void StopTimers()
        {
            if (_curveApplyDebounce != null) _curveApplyDebounce.Stop();
        }

        public SettingsPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("SettingsPage.xaml");

            _viewCharge = (ScrollViewer)Root.FindName("ViewCharge");
            _viewPower  = (Grid)Root.FindName("ViewPower");
            _viewFan    = (Grid)Root.FindName("ViewFan");
            _viewSystem = (Grid)Root.FindName("ViewSystem");

            // 充电
            _chgTrack       = (Grid)Root.FindName("ChgTrack");
            _chgPill        = (Border)Root.FindName("ChgPill");
            _chgPillTx      = (TranslateTransform)Root.FindName("ChgPillTx");
            _lblChgAdaptive = (TextBlock)Root.FindName("LblChgAdaptive");
            _lblChgProtect  = (TextBlock)Root.FindName("LblChgProtect");
            _lblChgFull     = (TextBlock)Root.FindName("LblChgFull");
            _lblChgCustom   = (TextBlock)Root.FindName("LblChgCustom");
            _blockChgCustom       = (StackPanel)Root.FindName("BlockChgCustom");
            _blockAdaptiveSummary = (Border)Root.FindName("BlockAdaptiveSummary");
            _txtAdaptiveSummary   = (TextBlock)Root.FindName("TxtAdaptiveSummary");
            _btnSkipPrecharge     = (Button)Root.FindName("BtnSkipPrecharge");
            _sldChgUpper          = (Slider)Root.FindName("SldChgUpper");
            _sldChgLower    = (Slider)Root.FindName("SldChgLower");
            _txtChgUpperVal = (TextBlock)Root.FindName("TxtChgUpperVal");
            _txtChgLowerVal = (TextBlock)Root.FindName("TxtChgLowerVal");
            _chgStatusHost  = (StackPanel)Root.FindName("ChgStatusHost");

            // 功耗
            _warnPowerNoAdmin = (Border)Root.FindName("WarnPowerNoAdmin");
            _txtPowerWarn     = (TextBlock)Root.FindName("TxtPowerWarn");
            _btnElevatePow    = (Button)Root.FindName("BtnElevatePow");
            _lblRb0           = (TextBlock)Root.FindName("LblRb0");
            _valRb0           = (TextBlock)Root.FindName("ValRb0");
            _lblRb1           = (TextBlock)Root.FindName("LblRb1");
            _valRb1           = (TextBlock)Root.FindName("ValRb1");
            _lblRb2           = (TextBlock)Root.FindName("LblRb2");
            _valRb2           = (TextBlock)Root.FindName("ValRb2");
            _powerEditBody    = (StackPanel)Root.FindName("PowerEditBody");
            _tunePresetTrack  = (Grid)Root.FindName("TunePresetTrack");
            _tunePresetPill   = (Border)Root.FindName("TunePresetPill");
            _tunePresetPillTx = (TranslateTransform)Root.FindName("TunePresetPillTx");
            _lblTuneQuiet     = (TextBlock)Root.FindName("LblTuneQuiet");
            _lblTuneBal       = (TextBlock)Root.FindName("LblTuneBal");
            _lblTunePerf      = (TextBlock)Root.FindName("LblTunePerf");
            _lblSldStapm      = (TextBlock)Root.FindName("LblSldStapm");
            _txtSldStapm      = (TextBlock)Root.FindName("TxtSldStapm");
            _sldStapm         = (Slider)Root.FindName("SldStapm");
            _lblSldFast       = (TextBlock)Root.FindName("LblSldFast");
            _txtSldFast       = (TextBlock)Root.FindName("TxtSldFast");
            _sldFast          = (Slider)Root.FindName("SldFast");
            _blockSldTctl     = (StackPanel)Root.FindName("BlockSldTctl");
            _txtSldTctl       = (TextBlock)Root.FindName("TxtSldTctl");
            _sldTctl          = (Slider)Root.FindName("SldTctl");
            _chkBootApply     = (CheckBox)Root.FindName("ChkBootApply");
            _blockPowerAb     = (StackPanel)Root.FindName("BlockPowerAb");
            _btnPowerReset    = (Button)Root.FindName("BtnPowerReset");
            _btnPowerApply    = (Button)Root.FindName("BtnPowerApply");

            _abBtns = new Button[6];
            _abLbls = new TextBlock[6];
            for (int i = 0; i < 6; i++)
            {
                _abBtns[i] = (Button)Root.FindName("BtnAb" + i);
                _abLbls[i] = (TextBlock)Root.FindName("LblAb" + i);
            }

            // 风扇
            _fanPresetTrack    = (Grid)Root.FindName("FanPresetTrack");
            _fanPresetPill     = (Border)Root.FindName("FanPresetPill");
            _fanPresetPillTx   = (TranslateTransform)Root.FindName("FanPresetPillTx");
            _lblFanSetSilent   = (TextBlock)Root.FindName("LblFanSetSilent");
            _lblFanSetNormal   = (TextBlock)Root.FindName("LblFanSetNormal");
            _lblFanSetPerf     = (TextBlock)Root.FindName("LblFanSetPerf");
            _blockFanTempSrc   = (StackPanel)Root.FindName("BlockFanTempSrc");
            _fanSrcTrack       = (Grid)Root.FindName("FanSrcTrack");
            _fanSrcPill        = (Border)Root.FindName("FanSrcPill");
            _fanSrcPillTx      = (TranslateTransform)Root.FindName("FanSrcPillTx");
            _lblFanSrcCpu      = (TextBlock)Root.FindName("LblFanSrcCpu");
            _lblFanSrcGpu      = (TextBlock)Root.FindName("LblFanSrcGpu");
            _lblFanSrcMax      = (TextBlock)Root.FindName("LblFanSrcMax");
            _lblFanSrcSys      = (TextBlock)Root.FindName("LblFanSrcSys");
            _fanCurveCanvas    = (Canvas)Root.FindName("FanCurveCanvas");
            _txtFanLiveRead    = (TextBlock)Root.FindName("TxtFanLiveRead");
            _btnResetFanCurve  = (Button)Root.FindName("BtnResetFanCurve");
            _fanLiveBarsHost   = (StackPanel)Root.FindName("FanLiveBarsHost");
            _chkFanLinkPerf    = (CheckBox)Root.FindName("ChkFanLinkPerf");
            _txtFanState       = (TextBlock)Root.FindName("TxtFanState");
            _btnRestoreFanAuto = (Button)Root.FindName("BtnRestoreFanAuto");

            // 系统
            _trayStyleTrack   = (Grid)Root.FindName("TrayStyleTrack");
            _trayStylePill    = (Border)Root.FindName("TrayStylePill");
            _trayStylePillTx  = (TranslateTransform)Root.FindName("TrayStylePillTx");
            _lblTraySpark     = (TextBlock)Root.FindName("LblTraySpark");
            _lblTrayRing      = (TextBlock)Root.FindName("LblTrayRing");
            _chkAutoStart     = (CheckBox)Root.FindName("ChkAutoStart");
            _chkMeetingAuto   = (CheckBox)Root.FindName("ChkMeetingAuto");
            _blockMeetBright  = (StackPanel)Root.FindName("BlockMeetBright");
            _sldMeetBright    = (Slider)Root.FindName("SldMeetBright");
            _txtMeetBright    = (TextBlock)Root.FindName("TxtMeetBright");
            _chkLowBatLock    = (CheckBox)Root.FindName("ChkLowBatLock");
            _chkSmartAlerts   = (CheckBox)Root.FindName("ChkSmartAlerts");
            _chkFnLock        = (CheckBox)Root.FindName("ChkFnLock");
            _blockKbdExtras   = (StackPanel)Root.FindName("BlockKbdExtras");
            _btnKbd0          = (Button)Root.FindName("BtnKbd0");
            _btnKbd1          = (Button)Root.FindName("BtnKbd1");
            _btnKbd2          = (Button)Root.FindName("BtnKbd2");
            _lblKbd0          = (TextBlock)Root.FindName("LblKbd0");
            _lblKbd1          = (TextBlock)Root.FindName("LblKbd1");
            _lblKbd2          = (TextBlock)Root.FindName("LblKbd2");
            _btnKbdTimeout    = (Button)Root.FindName("BtnKbdTimeout");
            _txtKbdTimeout    = (TextBlock)Root.FindName("TxtKbdTimeout");
            _txtAdminOk       = (TextBlock)Root.FindName("TxtAdminOk");
            _btnElevateSys    = (Button)Root.FindName("BtnElevateSys");
            _blockDataSources = (StackPanel)Root.FindName("BlockDataSources");
            _dataSourcesHost  = (StackPanel)Root.FindName("DataSourcesHost");
            _txtVersion       = (TextBlock)Root.FindName("TxtVersion");

            _curveApplyDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _curveApplyDebounce.Tick += delegate
            {
                _curveApplyDebounce.Stop();
                if (_editCurve.Count >= 2)
                    _host.SetCustomFanCurve(_editCurvePreset, ClonePoints(_editCurve));
            };

            WireEvents();
            SyncSlidersToPreset((TuningPreset)SettingsStore.GetTuningPreset());
        }

        private void WireEvents()
        {
            // 充电
            ((Button)Root.FindName("BtnChgAdaptive")).Click += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            ((Button)Root.FindName("BtnChgProtect")).Click  += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };
            ((Button)Root.FindName("BtnChgFull")).Click     += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };
            ((Button)Root.FindName("BtnChgCustom")).Click   += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Custom); };
            _btnSkipPrecharge.Click += delegate { _host.SkipAdaptivePrechargeAsync(); };

            _sldChgUpper.ValueChanged += delegate
            {
                if (_suppress) return;
                int up = (int)Math.Round(_sldChgUpper.Value);
                int lo = (int)Math.Round(_sldChgLower.Value);
                if (lo >= up) { lo = Math.Max(40, up - 10); _suppress = true; _sldChgLower.Value = lo; _suppress = false; }
                _txtChgUpperVal.Text = up + "%";
                _txtChgLowerVal.Text = lo + "%";
                SettingsStore.SaveCustomRange((byte)lo, (byte)up);
                _host.SwitchChargeModeAsync(ChargeControlMode.Custom);
            };
            _sldChgLower.ValueChanged += delegate
            {
                if (_suppress) return;
                int lo = (int)Math.Round(_sldChgLower.Value);
                int up = (int)Math.Round(_sldChgUpper.Value);
                if (lo >= up) { up = Math.Min(100, lo + 10); _suppress = true; _sldChgUpper.Value = up; _suppress = false; }
                _txtChgUpperVal.Text = up + "%";
                _txtChgLowerVal.Text = lo + "%";
                SettingsStore.SaveCustomRange((byte)lo, (byte)up);
                _host.SwitchChargeModeAsync(ChargeControlMode.Custom);
            };

            // 功耗
            ((Button)Root.FindName("BtnElevatePow")).Click += delegate { _host.RestartElevated(); };
            ((Button)Root.FindName("BtnTuneQuiet")).Click  += delegate { _tuningDirty = false; SyncSlidersToPreset(TuningPreset.Quiet); _host.ApplyTuningPresetAsync(TuningPreset.Quiet); };
            ((Button)Root.FindName("BtnTuneBal")).Click    += delegate { _tuningDirty = false; SyncSlidersToPreset(TuningPreset.Balanced); _host.ApplyTuningPresetAsync(TuningPreset.Balanced); };
            ((Button)Root.FindName("BtnTunePerf")).Click   += delegate { _tuningDirty = false; SyncSlidersToPreset(TuningPreset.Performance); _host.ApplyTuningPresetAsync(TuningPreset.Performance); };

            RoutedPropertyChangedEventHandler<double> onPowerSlider = delegate(object sender, RoutedPropertyChangedEventArgs<double> e)
            {
                if (_suppress) return;
                int st = (int)Math.Round(_sldStapm.Value);
                int fa = (int)Math.Round(_sldFast.Value);
                if (sender == _sldStapm && fa < st)
                {
                    fa = st;
                    _suppress = true;
                    _sldFast.Value = fa;
                    _suppress = false;
                }
                else if (sender == _sldFast && st > fa)
                {
                    st = fa;
                    _suppress = true;
                    _sldStapm.Value = st;
                    _suppress = false;
                }
                _txtSldStapm.Text = st + " W";
                _txtSldFast.Text  = fa + " W";
                _txtSldTctl.Text  = ((int)Math.Round(_sldTctl.Value)) + " °C";
                _tuningDirty = true;
                bool smuReady = (_lastState != null && _lastState.Smu != null && _lastState.Smu.Ok);
                bool locked = smuReady && !string.IsNullOrEmpty(_lastState.Smu.Error) && _lastState.Smu.Error.IndexOf("锁定", StringComparison.Ordinal) >= 0;
                _btnPowerApply.IsEnabled = (_lastState != null && _lastState.IsElevated && smuReady && !locked && !_lastState.LowBatteryLocked);
            };
            _sldStapm.ValueChanged += onPowerSlider;
            _sldFast.ValueChanged  += onPowerSlider;
            _sldTctl.ValueChanged  += onPowerSlider;

            _chkBootApply.Checked   += delegate { if (!_suppress) SettingsStore.SetTuneAutoApplyBoot(true); };
            _chkBootApply.Unchecked += delegate { if (!_suppress) SettingsStore.SetTuneAutoApplyBoot(false); };
            FluentAnim.AttachSwitchSpring(_chkBootApply);

            for (int i = 0; i < 6; i++)
            {
                int slot = i;
                _abBtns[i].Click += delegate { _host.ApplyAfterburnerProfileAsync(slot); };
            }

            _btnPowerReset.Click += delegate { _tuningDirty = false; _btnPowerApply.IsEnabled = false; _host.ResetTuningFactoryAsync(); };
            _btnPowerApply.Click += delegate
            {
                int st = (int)Math.Round(_sldStapm.Value);
                int fa = Math.Max(st, (int)Math.Round(_sldFast.Value));
                int tc = (int)Math.Round(_sldTctl.Value);
                _tuningDirty = false;
                _btnPowerApply.IsEnabled = false;
                _host.ApplyCustomTuningAsync(st, fa, st, tc, 0);
            };

            // 风扇
            ((Button)Root.FindName("BtnFanSetSilent")).Click += delegate { _host.SetFanPresetAsync(FanPreset.Silent); };
            ((Button)Root.FindName("BtnFanSetNormal")).Click += delegate { _host.SetFanPresetAsync(FanPreset.Normal); };
            ((Button)Root.FindName("BtnFanSetPerf")).Click   += delegate { _host.SetFanPresetAsync(FanPreset.Performance); };

            ((Button)Root.FindName("BtnFanSrcCpu")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.Cpu); };
            ((Button)Root.FindName("BtnFanSrcGpu")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.Gpu); };
            ((Button)Root.FindName("BtnFanSrcMax")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.MaxCpuGpu); };
            ((Button)Root.FindName("BtnFanSrcSys")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.SystemMax); };

            _chkFanLinkPerf.Checked   += delegate { if (!_suppress) _host.SetFanLinkedToPerf(true); };
            _chkFanLinkPerf.Unchecked += delegate { if (!_suppress) _host.SetFanLinkedToPerf(false); };
            FluentAnim.AttachSwitchSpring(_chkFanLinkPerf);
            _btnRestoreFanAuto.Click  += delegate { _host.RestoreFansAutoAsync(); };
            _btnResetFanCurve.Click   += delegate
            {
                _host.ResetCustomFanCurve(_editCurvePreset);
                _editCurve = NormalizeToFourNodes(FanCurveEngine.GetDefaultCurve(_editCurvePreset, "cpu"));
                RedrawInteractiveFanCurve();
            };

            _fanCurveCanvas.KeyDown += OnFanCurveKeyDown;
            _fanCurveCanvas.MouseMove += OnFanCurveMouseMove;
            _fanCurveCanvas.MouseLeftButtonUp += OnFanCurveMouseUp;
            _fanCurveCanvas.LostMouseCapture += delegate { _dragNodeIdx = -1; RedrawInteractiveFanCurve(); };

            // 系统
            ((Button)Root.FindName("BtnTraySpark")).Click += delegate { _host.SetTrayIconStyle(TrayIconStyle.Sparkline); };
            ((Button)Root.FindName("BtnTrayRing")).Click  += delegate { _host.SetTrayIconStyle(TrayIconStyle.Ring); };
            _chkAutoStart.Checked += delegate
            {
                if (_suppress) return;
                _cachedAutoStart = true;
                try { TaskSchedulerHelper.SetAutoStart(true, System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName); }
                catch { _cachedAutoStart = false; _host.ShowNotice("设置开机自启动失败", true); }
            };
            _chkAutoStart.Unchecked += delegate
            {
                if (_suppress) return;
                _cachedAutoStart = false;
                try { TaskSchedulerHelper.SetAutoStart(false, System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName); }
                catch { _cachedAutoStart = true; _host.ShowNotice("取消开机自启动失败", true); }
            };
            _chkMeetingAuto.Checked   += delegate { if (!_suppress) { _blockMeetBright.Visibility = Visibility.Visible; _host.SetMeetingAutoEnabledAsync(true); } };
            _chkMeetingAuto.Unchecked += delegate { if (!_suppress) { _blockMeetBright.Visibility = Visibility.Collapsed; _host.SetMeetingAutoEnabledAsync(false); } };
            _sldMeetBright.ValueChanged += delegate
            {
                if (_suppress) return;
                int v = (int)Math.Round(_sldMeetBright.Value);
                _txtMeetBright.Text = v + "%";
                SettingsStore.SetMeetingBrightness(v);
            };
            _btnKbd0.Click += delegate { _host.SetKeyboardBacklightLevelAsync(0); };
            _btnKbd1.Click += delegate { _host.SetKeyboardBacklightLevelAsync(1); };
            _btnKbd2.Click += delegate { _host.SetKeyboardBacklightLevelAsync(2); };
            _btnKbdTimeout.Click += delegate { _host.CycleKeyboardTimeoutAsync(); };
            _chkLowBatLock.Checked    += delegate { if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(true); _host.ReevaluateRulesNow(); } };
            _chkLowBatLock.Unchecked  += delegate { if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(false); _host.ReevaluateRulesNow(); } };
            _chkSmartAlerts.Checked   += delegate { if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(true); _host.ReevaluateRulesNow(); } };
            _chkSmartAlerts.Unchecked += delegate { if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(false); _host.ReevaluateRulesNow(); } };
            _chkFnLock.Checked        += delegate { if (!_suppress) _host.SetFnLockAsync(true); };
            _chkFnLock.Unchecked      += delegate { if (!_suppress) _host.SetFnLockAsync(false); };
            FluentAnim.AttachSwitchSpring(_chkAutoStart);
            FluentAnim.AttachSwitchSpring(_chkMeetingAuto);
            FluentAnim.AttachSwitchSpring(_chkLowBatLock);
            FluentAnim.AttachSwitchSpring(_chkSmartAlerts);
            FluentAnim.AttachSwitchSpring(_chkFnLock);

            _btnElevateSys.Click += delegate { _host.RestartElevated(); };
            ((Button)Root.FindName("BtnExit")).Click += delegate { _host.ExitApplication(); };
        }

        private void RebuildTabList()
        {
            DeviceCapabilities caps = _host.EffectiveCapabilities;
            bool hasChgLim = caps.HasFlag(DeviceCapabilities.HasChargeLimit);
            bool hasFanCtrl = caps.HasFlag(DeviceCapabilities.HasFanControl);

            _tabs.Clear();
            if (hasChgLim) _tabs.Add(SettingsTabKind.Charge);
            _tabs.Add(SettingsTabKind.Power);
            if (hasFanCtrl) _tabs.Add(SettingsTabKind.Fan);
            _tabs.Add(SettingsTabKind.System);

            if (_activeTabIdx < 0 || _activeTabIdx >= _tabs.Count) _activeTabIdx = 0;
        }

        public void SyncHeaderTabs()
        {
            RebuildTabList();
            string[] labels = new string[_tabs.Count];
            for (int i = 0; i < _tabs.Count; i++)
            {
                switch (_tabs[i])
                {
                    case SettingsTabKind.Charge: labels[i] = "充电"; break;
                    case SettingsTabKind.Power:  labels[i] = "功耗"; break;
                    case SettingsTabKind.Fan:    labels[i] = "风扇"; break;
                    default:                     labels[i] = "系统"; break;
                }
            }
            _win.SetHeaderTabs(labels, _activeTabIdx, SelectTab);
        }

        public void OnNavigatedTo()
        {
            SyncHeaderTabs();
            UpdateTabVisibility();
            if (_tabs.Count > 0 && _tabs[_activeTabIdx] == SettingsTabKind.Power)
            {
                SyncSlidersToPreset(_host.CurrentTuningPreset);
                _host.RefreshSmuOnlyAsync();
            }
        }

        public void SelectTab(int idx)
        {
            RebuildTabList();
            if (idx < 0 || idx >= _tabs.Count) idx = 0;
            _activeTabIdx = idx;
            _win.UpdateHeaderTabActive(_activeTabIdx);
            UpdateTabVisibility();
            if (_lastState != null) Render(_lastState);
        }

        public void ResetTuningToDefault()
        {
            _tuningDirty = false;
            _btnPowerApply.IsEnabled = false;
            _host.ResetTuningFactoryAsync();
        }

        private void UpdateTabVisibility()
        {
            SettingsTabKind cur = (_tabs.Count > 0 && _activeTabIdx < _tabs.Count) ? _tabs[_activeTabIdx] : SettingsTabKind.Power;
            _viewCharge.Visibility = (cur == SettingsTabKind.Charge) ? Visibility.Visible : Visibility.Collapsed;
            _viewPower.Visibility  = (cur == SettingsTabKind.Power)  ? Visibility.Visible : Visibility.Collapsed;
            _viewFan.Visibility    = (cur == SettingsTabKind.Fan)    ? Visibility.Visible : Visibility.Collapsed;
            _viewSystem.Visibility = (cur == SettingsTabKind.System) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SyncSlidersToPreset(TuningPreset preset)
        {
            DeviceProfile p = (_host.Hw != null) ? _host.Hw.Profile : null;
            int st, fa, sl, tc, fm;
            SmuTuner.GetPresetParams(preset, p, out st, out fa, out sl, out tc, out fm);

            _suppress = true;
            try
            {
                if (p != null)
                {
                    _sldStapm.Minimum = p.MinPowerW;
                    _sldStapm.Maximum = p.MaxPowerW;
                    _sldFast.Minimum  = p.MinPowerW;
                    _sldFast.Maximum  = p.MaxPowerW;
                    _sldTctl.Minimum  = p.MinTempC;
                    _sldTctl.Maximum  = p.MaxTempC;
                }
                _sldStapm.Value = Math.Max(_sldStapm.Minimum, Math.Min(_sldStapm.Maximum, st));
                _sldFast.Value  = Math.Max(_sldFast.Minimum,  Math.Min(_sldFast.Maximum, fa));
                _sldTctl.Value  = Math.Max(_sldTctl.Minimum,  Math.Min(_sldTctl.Maximum, tc));
                _txtSldStapm.Text = ((int)Math.Round(_sldStapm.Value)) + " W";
                _txtSldFast.Text  = ((int)Math.Round(_sldFast.Value)) + " W";
                _txtSldTctl.Text  = ((int)Math.Round(_sldTctl.Value)) + " °C";
            }
            finally { _suppress = false; }
        }

        public void Render(HubState s)
        {
            if (s == null) return;
            _lastState = s;
            RebuildTabList();
            UpdateTabVisibility();

            SettingsTabKind cur = _tabs[_activeTabIdx];
            switch (cur)
            {
                case SettingsTabKind.Charge: RenderChargeTab(s); break;
                case SettingsTabKind.Power:  RenderPowerTab(s);  break;
                case SettingsTabKind.Fan:    RenderFanTab(s);    break;
                case SettingsTabKind.System: RenderSystemTab(s); break;
            }
        }

        private void RenderChargeTab(HubState s)
        {
            int idx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                    : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2
                    : (s.ChargeMode == ChargeControlMode.Custom)    ? 3 : 0;
            PanelWindow.MoveSegmentedPill(_chgTrack, _chgPillTx, 4, idx, _win.IsVisible && _lastChgIdx >= 0 && _lastChgIdx != idx, 316);
            _lastChgIdx = idx;

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];
            TextBlock[] lbls = new TextBlock[] { _lblChgAdaptive, _lblChgProtect, _lblChgFull, _lblChgCustom };
            for (int i = 0; i < 4; i++)
            {
                lbls[i].Foreground = (i == idx) ? pri : sub;
                lbls[i].FontWeight = (i == idx) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            bool showAdaptive = (idx == 0) && (!string.IsNullOrEmpty(s.AdaptiveSummary) || s.AdaptivePrecharging);
            _blockAdaptiveSummary.Visibility = showAdaptive ? Visibility.Visible : Visibility.Collapsed;
            if (showAdaptive)
            {
                _txtAdaptiveSummary.Text = string.IsNullOrEmpty(s.AdaptiveSummary) ? "自适应学习中" : s.AdaptiveSummary;
                _btnSkipPrecharge.Visibility = s.AdaptivePrecharging ? Visibility.Visible : Visibility.Collapsed;
            }

            _blockChgCustom.Visibility = (idx == 3) ? Visibility.Visible : Visibility.Collapsed;
            if (idx == 3)
            {
                byte lo, up;
                SettingsStore.GetCustomRange(out lo, out up);
                _suppress = true;
                _sldChgUpper.Value = up;
                _sldChgLower.Value = lo;
                _txtChgUpperVal.Text = up + "%";
                _txtChgLowerVal.Text = lo + "%";
                _suppress = false;
            }

            _chgStatusHost.Children.Clear();
            Brush div = (Brush)_win.Resources["DividerBrush"];
            List<KeyValuePair<string, string>> rows = new List<KeyValuePair<string, string>>();
            if (s.Power.Percent >= 0) rows.Add(new KeyValuePair<string, string>("当前电量", s.Power.Percent + "%"));
            if (s.HasChargeLimit) rows.Add(new KeyValuePair<string, string>("护电上限", s.ChargeLimit.Upper + "%"));
            if (s.Telemetry.BatteryVoltsOk) rows.Add(new KeyValuePair<string, string>("电压", string.Format("{0:F2} V", s.Telemetry.BatteryVolts)));
            if (s.Telemetry.BatteryCurrentOk) rows.Add(new KeyValuePair<string, string>("电流", string.Format("{0:+0;-0;0} mA", s.Telemetry.BatteryCurrentMa)));
            if (s.Telemetry.HealthPercent > 1.0) rows.Add(new KeyValuePair<string, string>("健康度", string.Format("{0:F1}%", s.Telemetry.HealthPercent)));
            if (s.Telemetry.CycleCount > 0) rows.Add(new KeyValuePair<string, string>("循环次数", s.Telemetry.CycleCount + " 次"));

            AddSimpleKv2(_chgStatusHost, rows, pri, sub, div);
        }

        private bool? _cachedAutoStart;
        private bool _autoStartQuerying;

        private void QueryAutoStartAsyncIfNeeded()
        {
            if (_cachedAutoStart.HasValue || _autoStartQuerying) return;
            _autoStartQuerying = true;
            System.Threading.Tasks.Task.Run(delegate
            {
                bool val = false;
                try { val = TaskSchedulerHelper.IsAutoStartEnabled(); } catch { }
                _cachedAutoStart = val;
                _autoStartQuerying = false;
                _win.Dispatcher.BeginInvoke((Action)delegate
                {
                    if (_win.IsVisible && _lastState != null) RenderSystemTab(_lastState);
                });
            });
        }

        private void RenderPowerTab(HubState s)
        {
            bool hasDgpu = s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu);
            bool isIntel = (_host.Hw != null && _host.Hw.Profile != null)
                ? (_host.Hw.Profile.PowerBackend == PowerBackendKind.IntelRapl)
                : (s.ProfileId != null && (s.ProfileId.IndexOf("b760m", StringComparison.OrdinalIgnoreCase) >= 0 || s.ProfileId.IndexOf("intel", StringComparison.OrdinalIgnoreCase) >= 0));

            bool smuOk = (s.Smu != null && s.Smu.Ok);
            bool raplLocked = smuOk && !string.IsNullOrEmpty(s.Smu.Error) && s.Smu.Error.IndexOf("锁定", StringComparison.Ordinal) >= 0;
            bool canEditPower = s.IsElevated && smuOk && !raplLocked;
            if (!s.IsElevated)
            {
                _warnPowerNoAdmin.Visibility = Visibility.Visible;
                _txtPowerWarn.Text = "需要管理员权限";
                _btnElevatePow.Visibility = Visibility.Visible;
            }
            else if (!smuOk)
            {
                _warnPowerNoAdmin.Visibility = Visibility.Visible;
                _txtPowerWarn.Text = "功耗墙驱动未就绪";
                _btnElevatePow.Visibility = Visibility.Collapsed;
            }
            else if (raplLocked)
            {
                _warnPowerNoAdmin.Visibility = Visibility.Visible;
                _txtPowerWarn.Text = "BIOS 已锁定功耗墙，当前只读";
                _btnElevatePow.Visibility = Visibility.Collapsed;
            }
            else
            {
                _warnPowerNoAdmin.Visibility = Visibility.Collapsed;
            }

            _powerEditBody.Opacity = canEditPower ? 1.0 : 0.4;
            _powerEditBody.IsEnabled = canEditPower;
            _btnPowerReset.IsEnabled = canEditPower && !s.LowBatteryLocked;
            _btnPowerApply.IsEnabled = canEditPower && !s.LowBatteryLocked && _tuningDirty;

            // 顶部真实回读行
            _lblRb0.Text = isIntel ? "PL1 回读" : "持续墙";
            _valRb0.Text = smuOk ? string.Format("{0:F0} W", s.Smu.StapmLimit) : "—";
            _lblRb1.Text = isIntel ? "PL2 回读" : "瞬时墙";
            _valRb1.Text = smuOk ? string.Format("{0:F0} W", s.Smu.FastLimit) : "—";
            _lblRb2.Text = isIntel ? "封装温度" : "温度墙";
            _valRb2.Text = isIntel
                ? (s.Telemetry.CpuTempC > 0 ? (s.Telemetry.CpuTempC + " °C") : "—")
                : (smuOk ? string.Format("{0:F0} °C", s.Smu.TctlTemp) : "—");

            _lblSldStapm.Text = isIntel ? "持续功耗 (PL1)" : "持续功耗 (STAPM)";
            _lblSldFast.Text  = isIntel ? "瞬时功耗 (PL2)" : "瞬时功耗 (Fast)";
            _blockSldTctl.Visibility = isIntel ? Visibility.Collapsed : Visibility.Visible;

            int tIdx = (s.TuningPreset == TuningPreset.Quiet) ? 0
                     : (s.TuningPreset == TuningPreset.Balanced) ? 1
                     : (s.TuningPreset == TuningPreset.Performance) ? 2 : -1;
            _tunePresetPill.Visibility = (tIdx >= 0) ? Visibility.Visible : Visibility.Collapsed;
            if (tIdx >= 0)
                PanelWindow.MoveSegmentedPill(_tunePresetTrack, _tunePresetPillTx, 3, tIdx, _win.IsVisible && _lastTuneIdx >= 0 && _lastTuneIdx != tIdx, 316);
            _lastTuneIdx = tIdx;

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];
            TextBlock[] tLbls = new TextBlock[] { _lblTuneQuiet, _lblTuneBal, _lblTunePerf };
            for (int i = 0; i < 3; i++)
            {
                tLbls[i].Foreground = (i == tIdx) ? pri : sub;
                tLbls[i].FontWeight = (i == tIdx) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            if (!_tuningDirty && !s.TuningPending && smuOk)
            {
                _suppress = true;
                _sldStapm.Value = Math.Max(_sldStapm.Minimum, Math.Min(_sldStapm.Maximum, s.Smu.StapmLimit));
                _sldFast.Value  = Math.Max(_sldFast.Minimum,  Math.Min(_sldFast.Maximum, s.Smu.FastLimit));
                _sldTctl.Value  = Math.Max(_sldTctl.Minimum,  Math.Min(_sldTctl.Maximum, s.Smu.TctlTemp));
                _txtSldStapm.Text = ((int)Math.Round(_sldStapm.Value)) + " W";
                _txtSldFast.Text  = ((int)Math.Round(_sldFast.Value)) + " W";
                _txtSldTctl.Text  = ((int)Math.Round(_sldTctl.Value)) + " °C";
                _suppress = false;
            }

            _suppress = true;
            _chkBootApply.IsChecked = SettingsStore.GetTuneAutoApplyBoot();
            _suppress = false;

            // B760M Afterburner 档案切换
            bool showAb = hasDgpu && s.AfterburnerAvailable;
            _blockPowerAb.Visibility = showAb ? Visibility.Visible : Visibility.Collapsed;
            if (showAb)
            {
                Brush accBr = (Brush)_win.Resources["AccentBrush"];
                Brush accSoft = (Brush)_win.Resources["AccentSoftBg"];
                for (int i = 0; i < 6; i++)
                {
                    bool en = (i == 0) || (s.AfterburnerSlots != null && i - 1 < s.AfterburnerSlots.Length && s.AfterburnerSlots[i - 1]);
                    bool active = (s.ActiveAfterburnerProfile == i);
                    _abBtns[i].IsEnabled = en;
                    _abBtns[i].Background = active ? accSoft : Brushes.Transparent;
                    _abLbls[i].Foreground = active ? accBr : sub;
                    _abLbls[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }
        }

        private void RenderFanTab(HubState s)
        {
            bool hasDgpu = s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu);
            int pIdx = !s.FanControlActive ? -1
                     : (s.FanPreset == FanPreset.Silent ? 0 : (s.FanPreset == FanPreset.Performance ? 2 : 1));
            _fanPresetPill.Visibility = (pIdx >= 0) ? Visibility.Visible : Visibility.Collapsed;
            if (pIdx >= 0)
                PanelWindow.MoveSegmentedPill(_fanPresetTrack, _fanPresetPillTx, 3, pIdx, _win.IsVisible && _lastFanPresetIdx >= 0 && _lastFanPresetIdx != pIdx, 316);
            _lastFanPresetIdx = pIdx;

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];
            TextBlock[] fLbls = new TextBlock[] { _lblFanSetSilent, _lblFanSetNormal, _lblFanSetPerf };
            for (int i = 0; i < 3; i++)
            {
                fLbls[i].Foreground = (i == pIdx) ? pri : sub;
                fLbls[i].FontWeight = (i == pIdx) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            _blockFanTempSrc.Visibility = hasDgpu ? Visibility.Visible : Visibility.Collapsed;
            if (hasDgpu)
            {
                int srcIdx = (s.FanTempSource == FanTempSourceMode.Gpu) ? 1
                           : (s.FanTempSource == FanTempSourceMode.MaxCpuGpu) ? 2
                           : (s.FanTempSource == FanTempSourceMode.SystemMax) ? 3 : 0;
                PanelWindow.MoveSegmentedPill(_fanSrcTrack, _fanSrcPillTx, 4, srcIdx, _win.IsVisible && _lastFanSrcIdx >= 0 && _lastFanSrcIdx != srcIdx, 316);
                _lastFanSrcIdx = srcIdx;
                TextBlock[] sLbls = new TextBlock[] { _lblFanSrcCpu, _lblFanSrcGpu, _lblFanSrcMax, _lblFanSrcSys };
                for (int i = 0; i < 4; i++)
                {
                    sLbls[i].Foreground = (i == srcIdx) ? pri : sub;
                    sLbls[i].FontWeight = (i == srcIdx) ? FontWeights.SemiBold : FontWeights.Normal;
                }
            }

            // 同步当前曲线节点（非拖动时）
            if (_dragNodeIdx < 0 && (_editCurve.Count == 0 || _editCurvePreset != s.FanPreset))
            {
                _editCurvePreset = s.FanPreset;
                List<FanCurvePoint> src = FanCurveEngine.GetDefaultCurve(s.FanPreset, "cpu");
                if (_host.Hw != null && _host.Hw.FanService != null)
                {
                    foreach (FanCurveConfig cfg in _host.Hw.FanService.ChannelConfigs.Values)
                    {
                        if (cfg != null && cfg.Points != null && cfg.Points.Count >= 2) { src = cfg.Points; break; }
                    }
                }
                _editCurve = NormalizeToFourNodes(src);
            }

            RedrawInteractiveFanCurve();
            RenderFanLiveBars(s, hasDgpu);

            _suppress = true;
            _chkFanLinkPerf.IsChecked = s.FanLinkedToPerf;
            _suppress = false;

            _txtFanState.Text = s.FanControlActive ? "已接管" : (hasDgpu ? "BIOS 自动" : "自动");
            _txtFanState.Foreground = s.FanControlActive ? (Brush)_win.Resources["OkBrush"] : sub;
            _btnRestoreFanAuto.Content = hasDgpu ? "交还 BIOS" : "恢复自动";
            _btnRestoreFanAuto.IsEnabled = s.FanControlActive;
        }

        /// <summary>保留末尾高温保护节点（绝不截断 90°C 保护点）。</summary>
        private static List<FanCurvePoint> NormalizeToFourNodes(List<FanCurvePoint> src)
        {
            List<FanCurvePoint> res = new List<FanCurvePoint>(4);
            if (src != null && src.Count > 4)
            {
                // 丢弃低温过渡点或中间冗余点，始终保留最高温保护点 src[Count - 1]
                res.Add(new FanCurvePoint(src[0].TempC, src[0].DutyPct));
                res.Add(new FanCurvePoint(src[1].TempC, src[1].DutyPct));
                res.Add(new FanCurvePoint(src[src.Count - 2].TempC, src[src.Count - 2].DutyPct));
                res.Add(new FanCurvePoint(src[src.Count - 1].TempC, src[src.Count - 1].DutyPct));
            }
            else if (src != null && src.Count >= 2)
            {
                for (int i = 0; i < src.Count; i++) res.Add(new FanCurvePoint(src[i].TempC, src[i].DutyPct));
            }
            else
            {
                res.Add(new FanCurvePoint(40, 30));
                res.Add(new FanCurvePoint(60, 50));
                res.Add(new FanCurvePoint(78, 75));
                res.Add(new FanCurvePoint(90, 95));
            }
            EnforceCurveSafety(res);
            return res;
        }

        private void RenderFanLiveBars(HubState s, bool hasDgpu)
        {
            _fanLiveBarsHost.Children.Clear();
            if (s == null || s.Fans == null) return;
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];
            Brush accBr = (Brush)_win.Resources["AccentBrush"];
            Brush okBr = (Brush)_win.Resources["OkBrush"];
            Brush trkBr = (Brush)_win.Resources["TrackBg"];

            int shown = 0;
            for (int i = 0; i < s.Fans.Count && shown < 4; i++)
            {
                FanChannelSample f = s.Fans[i];
                if (f == null) continue;
                if (f.Rpm <= 0 && f.DutyPct < 0) continue;
                if (hasDgpu && f.Rpm == 0 && !f.IsPump && !f.IsGpu) continue;
                bool isRo = f.IsPump || f.IsGpu || !f.CanControl;
                double ratio = (f.DutyPct > 0 || f.Rpm <= 0)
                    ? Math.Max(0.05, Math.Min(1.0, f.DutyPct / 100.0))
                    : Math.Max(0.05, Math.Min(1.0, f.Rpm / 3000.0));
                string vTxt = hasDgpu
                    ? ((f.Rpm > 0 && f.DutyPct > 0) ? string.Format("{0} RPM · {1}%", f.Rpm, f.DutyPct)
                      : (f.Rpm > 0) ? (f.Rpm + " RPM") : (f.DutyPct >= 0 ? (f.DutyPct + "%") : "—"))
                    : ((f.DutyPct >= 0) ? (f.DutyPct + "%") : "—");

                Grid row = new Grid { Height = 20, Margin = new Thickness(0, shown == 0 ? 0 : 2, 0, 0) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });

                TextBlock l = new TextBlock { Text = f.Name + (isRo && hasDgpu ? " 只读" : ""), FontSize = 11, Foreground = pri, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid barHost = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
                barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = trkBr });
                Grid fg = new Grid();
                fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                fg.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = isRo ? sub : accBr });
                barHost.Children.Add(fg);

                TextBlock v = new TextBlock { Text = vTxt, FontSize = 11, Foreground = sub, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Typography.SetNumeralAlignment(v, FontNumeralAlignment.Tabular);
                Grid.SetColumn(l, 0); Grid.SetColumn(barHost, 1); Grid.SetColumn(v, 2);
                row.Children.Add(l); row.Children.Add(barHost); row.Children.Add(v);
                _fanLiveBarsHost.Children.Add(row);
                shown++;
            }
        }

        private static List<FanCurvePoint> ClonePoints(List<FanCurvePoint> src)
        {
            List<FanCurvePoint> res = new List<FanCurvePoint>(src.Count);
            for (int i = 0; i < src.Count; i++) res.Add(new FanCurvePoint(src[i].TempC, src[i].DutyPct));
            return res;
        }

        /// <summary>强制单调不降，且 >=90°C 节点占空比 >=70%。</summary>
        private static void EnforceCurveSafety(List<FanCurvePoint> pts)
        {
            for (int i = 0; i < pts.Count; i++)
            {
                int minT = (i == 0) ? 35 : (pts[i - 1].TempC + 5);
                int maxT = 100 - (pts.Count - 1 - i) * 5;
                pts[i].TempC = Math.Max(minT, Math.Min(maxT, pts[i].TempC));

                int minD = (i == 0) ? 20 : pts[i - 1].DutyPct;
                if (pts[i].TempC >= 90 && minD < 70) minD = 70;
                pts[i].DutyPct = Math.Max(minD, Math.Min(100, pts[i].DutyPct));
            }
        }

        private void RedrawInteractiveFanCurve()
        {
            if (_fanCurveCanvas == null || _editCurve.Count < 2) return;
            double w = _fanCurveCanvas.ActualWidth > 40 ? _fanCurveCanvas.ActualWidth : 320.0;
            double h = _fanCurveCanvas.ActualHeight > 30 ? _fanCurveCanvas.ActualHeight : 138.0;
            double liveT = (_lastState != null) ? _host.ComputeEffectiveFanTempC(_lastState) : 0;
            bool active = (_lastState != null && _lastState.FanControlActive);

            if (_txtFanLiveRead != null)
            {
                if (liveT > 0)
                {
                    double targetDuty = Charts.InterpolateDuty(_editCurve, liveT);
                    _txtFanLiveRead.Text = string.Format("当前温源 {0:F0}°C → {1:F0}%", Math.Round(liveT), Math.Round(targetDuty));
                }
                else
                {
                    _txtFanLiveRead.Text = "";
                }
            }

            Color curveCol = active ? (Color)_win.Resources["AccentColor"] : Color.FromRgb(0x7A, 0x82, 0x8C);
            Color liveCol  = (Color)_win.Resources["WarnColor"];
            Charts.DrawFanCurveChart(_fanCurveCanvas, _editCurve, liveT, curveCol, liveCol,
                (Brush)_win.Resources["DividerBrush"], (Brush)_win.Resources["TextSecondary"],
                (Brush)_win.Resources["ToastInfoBg"], w, h);

            double padL = 30.0, padR = 10.0, padT = 12.0, padB = 18.0;
            double plotW = Math.Max(40.0, w - padL - padR);
            double plotH = Math.Max(30.0, h - padT - padB);
            Brush panelBg = (Brush)_win.Resources["PanelBg"];
            SolidColorBrush accBr = new SolidColorBrush(curveCol);
            accBr.Freeze();

            for (int i = 0; i < _editCurve.Count; i++)
            {
                int idx = i;
                FanCurvePoint pt = _editCurve[i];
                double x = padL + ((pt.TempC - 30.0) / 70.0) * plotW;
                double y = padT + (1.0 - pt.DutyPct / 100.0) * plotH;
                bool activeNode = (i == _dragNodeIdx || i == _selectedNodeIdx);

                // 24px 透明命中区 + 11px 视觉圆点（拖动放大至 14px）
                Grid hit = new Grid { Width = 24, Height = 24, Background = Brushes.Transparent, Cursor = Cursors.Hand };
                double vis = activeNode ? 14.0 : 11.0;
                hit.Children.Add(new Ellipse
                {
                    Width = vis, Height = vis,
                    Fill = panelBg,
                    Stroke = accBr,
                    StrokeThickness = activeNode ? 2.6 : 2.0
                });
                hit.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    _selectedNodeIdx = idx;
                    _dragNodeIdx = idx;
                    _fanCurveCanvas.Focus();
                    _fanCurveCanvas.CaptureMouse();
                    RedrawInteractiveFanCurve();
                    e.Handled = true;
                };
                Canvas.SetLeft(hit, x - 12);
                Canvas.SetTop(hit, y - 12);
                _fanCurveCanvas.Children.Add(hit);

                if (activeNode)
                {
                    TextBlock bTxt = new TextBlock
                    {
                        Text = string.Format("{0}°C · {1}%", pt.TempC, pt.DutyPct),
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)_win.Resources["TextPrimary"]
                    };
                    Typography.SetNumeralAlignment(bTxt, FontNumeralAlignment.Tabular);
                    Border bubble = new Border
                    {
                        CornerRadius = new CornerRadius(4),
                        Background = (Brush)_win.Resources["ToastInfoBg"],
                        BorderBrush = (Brush)_win.Resources["ToastInfoRim"],
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(6, 2, 6, 2),
                        IsHitTestVisible = false,
                        Child = bTxt
                    };
                    double bx = Math.Max(padL, Math.Min(padL + plotW - 76, x - 34));
                    double by = Math.Max(0, y - 30);
                    Canvas.SetLeft(bubble, bx);
                    Canvas.SetTop(bubble, by);
                    _fanCurveCanvas.Children.Add(bubble);
                }
            }
        }

        private void OnFanCurveMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragNodeIdx < 0 || _dragNodeIdx >= _editCurve.Count) return;
            double w = _fanCurveCanvas.ActualWidth > 40 ? _fanCurveCanvas.ActualWidth : 320.0;
            double h = _fanCurveCanvas.ActualHeight > 30 ? _fanCurveCanvas.ActualHeight : 138.0;
            double padL = 30.0, padR = 10.0, padT = 12.0, padB = 18.0;
            double plotW = Math.Max(40.0, w - padL - padR);
            double plotH = Math.Max(30.0, h - padT - padB);

            Point pos = e.GetPosition(_fanCurveCanvas);
            int t = (int)Math.Round(30.0 + ((pos.X - padL) / plotW) * 70.0);
            int d = (int)Math.Round((1.0 - (pos.Y - padT) / plotH) * 100.0);
            _editCurve[_dragNodeIdx].TempC = t;
            _editCurve[_dragNodeIdx].DutyPct = d;
            EnforceCurveSafety(_editCurve);
            RedrawInteractiveFanCurve();
        }

        private void OnFanCurveMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragNodeIdx < 0) return;
            _dragNodeIdx = -1;
            if (_fanCurveCanvas.IsMouseCaptured) _fanCurveCanvas.ReleaseMouseCapture();
            RedrawInteractiveFanCurve();
            _curveApplyDebounce.Stop();
            _curveApplyDebounce.Start();
        }

        private void OnFanCurveKeyDown(object sender, KeyEventArgs e)
        {
            if (_selectedNodeIdx < 0 || _selectedNodeIdx >= _editCurve.Count) return;
            bool changed = false;
            if (e.Key == Key.Left)       { _editCurve[_selectedNodeIdx].TempC -= 1; changed = true; }
            else if (e.Key == Key.Right) { _editCurve[_selectedNodeIdx].TempC += 1; changed = true; }
            else if (e.Key == Key.Up)    { _editCurve[_selectedNodeIdx].DutyPct += 1; changed = true; }
            else if (e.Key == Key.Down)  { _editCurve[_selectedNodeIdx].DutyPct -= 1; changed = true; }
            if (changed)
            {
                EnforceCurveSafety(_editCurve);
                RedrawInteractiveFanCurve();
                _curveApplyDebounce.Stop();
                _curveApplyDebounce.Start();
                e.Handled = true;
            }
        }

        private void RenderSystemTab(HubState s)
        {
            int styleIdx = (s.TrayIconStyle == TrayIconStyle.Ring) ? 1 : 0;
            PanelWindow.MoveSegmentedPill(_trayStyleTrack, _trayStylePillTx, 2, styleIdx, _win.IsVisible && _lastTrayStyleIdx >= 0 && _lastTrayStyleIdx != styleIdx, 316);
            _lastTrayStyleIdx = styleIdx;

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];
            Brush okBr = (Brush)_win.Resources["OkBrush"];
            _lblTraySpark.Foreground = (styleIdx == 0) ? pri : sub;
            _lblTrayRing.Foreground  = (styleIdx == 1) ? pri : sub;
            _lblTraySpark.FontWeight = (styleIdx == 0) ? FontWeights.SemiBold : FontWeights.Normal;
            _lblTrayRing.FontWeight  = (styleIdx == 1) ? FontWeights.SemiBold : FontWeights.Normal;

            bool hasBat = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            bool hasKbd = s.Capabilities.HasFlag(DeviceCapabilities.HasOemKeyboardExtras);
            _chkMeetingAuto.Visibility = hasBat ? Visibility.Visible : Visibility.Collapsed;
            _chkLowBatLock.Visibility  = hasBat ? Visibility.Visible : Visibility.Collapsed;
            _chkFnLock.Visibility      = hasKbd ? Visibility.Visible : Visibility.Collapsed;
            _blockKbdExtras.Visibility = hasKbd ? Visibility.Visible : Visibility.Collapsed;

            bool meetOn = SettingsStore.GetMeetingAutoEnabled();
            _blockMeetBright.Visibility = (hasBat && meetOn) ? Visibility.Visible : Visibility.Collapsed;

            QueryAutoStartAsyncIfNeeded();
            _suppress = true;
            if (_cachedAutoStart.HasValue) _chkAutoStart.IsChecked = _cachedAutoStart.Value;
            _chkMeetingAuto.IsChecked = meetOn;
            int mb = SettingsStore.GetMeetingBrightness();
            _sldMeetBright.Value = mb;
            _txtMeetBright.Text = mb + "%";
            _chkLowBatLock.IsChecked  = SettingsStore.GetLowBatteryLockEnabled();
            _chkSmartAlerts.IsChecked = SettingsStore.GetSmartAlertsEnabled();
            if (hasKbd && s.FnLockOn.HasValue) _chkFnLock.IsChecked = s.FnLockOn.Value;
            _suppress = false;

            if (hasKbd)
            {
                TextBlock[] kl = new TextBlock[] { _lblKbd0, _lblKbd1, _lblKbd2 };
                for (int i = 0; i < 3; i++)
                {
                    bool act = (s.KbdBacklightLevel == i);
                    kl[i].Foreground = act ? pri : sub;
                    kl[i].FontWeight = act ? FontWeights.SemiBold : FontWeights.Normal;
                }
                _txtKbdTimeout.Text = (s.KbdTimeoutSec > 0) ? (s.KbdTimeoutSec + " 秒") : (s.KbdTimeoutSec == 0 ? "常亮" : "—");
            }

            _txtAdminOk.Visibility    = s.IsElevated ? Visibility.Visible : Visibility.Collapsed;
            _btnElevateSys.Visibility = s.IsElevated ? Visibility.Collapsed : Visibility.Visible;

            // 数据源状态列表
            _dataSourcesHost.Children.Clear();
            bool hasDs = (s.DataSources != null && s.DataSources.Count > 0);
            _blockDataSources.Visibility = hasDs ? Visibility.Visible : Visibility.Collapsed;
            if (hasDs)
            {
                for (int i = 0; i < s.DataSources.Count; i++)
                {
                    DataSourceStatusItem ds = s.DataSources[i];
                    Grid row = new Grid { Height = 24 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    TextBlock l = new TextBlock { Text = ds.Name, FontSize = 12, Foreground = pri, VerticalAlignment = VerticalAlignment.Center };
                    TextBlock r = new TextBlock { Text = ds.StatusText, FontSize = 12, FontWeight = ds.IsOk ? FontWeights.Medium : FontWeights.Normal, Foreground = ds.IsOk ? okBr : sub, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(l, 0); Grid.SetColumn(r, 1);
                    row.Children.Add(l); row.Children.Add(r);
                    _dataSourcesHost.Children.Add(row);
                }
            }

            _txtVersion.Text = "MagicHub v2.2";
        }

        private static void AddSimpleKv2(StackPanel host, List<KeyValuePair<string, string>> items, Brush pri, Brush sub, Brush div)
        {
            if (items.Count == 0) return;
            int rows = (items.Count + 1) / 2;
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border vLine = new Border { Width = 1, Background = div, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetColumn(vLine, 1);
            Grid.SetRowSpan(vLine, Math.Max(1, rows));
            g.Children.Add(vLine);

            for (int r = 0; r < rows; r++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(24) });
                for (int c = 0; c < 2; c++)
                {
                    int idx = r * 2 + c;
                    if (idx >= items.Count) continue;
                    Grid cell = new Grid();
                    cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    TextBlock l = new TextBlock { Text = items[idx].Key, FontSize = 12, Foreground = sub, VerticalAlignment = VerticalAlignment.Center };
                    TextBlock v = new TextBlock { Text = items[idx].Value, FontSize = 12, FontWeight = FontWeights.Medium, Foreground = pri, VerticalAlignment = VerticalAlignment.Center };
                    Typography.SetNumeralAlignment(v, FontNumeralAlignment.Tabular);
                    Grid.SetColumn(l, 0); Grid.SetColumn(v, 1);
                    cell.Children.Add(l); cell.Children.Add(v);
                    Grid.SetRow(cell, r); Grid.SetColumn(cell, c == 0 ? 0 : 2);
                    g.Children.Add(cell);
                }
            }
            host.Children.Add(g);
        }
    }
}
