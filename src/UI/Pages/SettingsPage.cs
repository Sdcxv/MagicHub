using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
        private readonly Button _btnFanSilent, _btnFanNormal, _btnFanPerf, _btnFanRestoreAuto, _btnFanResetCurve;
        private readonly Ellipse _dotFanSilent, _dotFanNormal, _dotFanPerf;
        private readonly Border _fanSrcSegBorder;
        private readonly Grid _fanSrcTrack;
        private readonly TranslateTransform _fanSrcPillTx;
        private readonly TextBlock _lblFanSrcCpu, _lblFanSrcGpu, _lblFanSrcMax, _lblFanSrcSys;
        private readonly Canvas _fanCurveCanvas;
        private readonly CheckBox _chkFanLinked;
        private readonly StackPanel _fanChannelsHost;
        private readonly TextBlock _txtFanChannelsEmpty;
        private int _lastFanSrcIdx = -1;
        private int _dragNodeIdx = -1;
        private List<FanCurvePoint> _dragCurvePts;
        private FanPreset _dragPreset;
        private double _lastFanLiveT = -1.0;
        private Color _lastFanLiveColor;

        public int ActiveTab { get { return _activeTab; } }

        // --- 子切页 0：充电 ---
        private readonly Grid _batModeTrack;
        private readonly TranslateTransform _batModePillTx;
        private readonly TextBlock _lblAdaptive, _lblProtect, _lblFull, _lblCustom, _txtModeDesc;
        private readonly StackPanel _panelAdaptiveConfig, _panelCustomConfig;
        private readonly TextBlock _txtAdaptiveStatus;
        private readonly Button _btnSkipPrecharge;
        private readonly TextBlock _txtCustomLow, _txtCustomUp;
        private readonly Button _btnApplyRange, _btnChargeLimitStatus;
        private readonly TextBlock _txtChargeLimitStatus;
        private int _customLow = 60;
        private int _customUp = 80;
        private bool _customDirty;
        private int _lastModeIdx = -1;

        // --- 子切页 1：功耗 ---
        private readonly Border _cardPowerMiniTelemetry, _cardAfterburnerProfile, _footerPowerDocked, _smuWarnBanner;
        private readonly StackPanel _rowTempSlider, _rowFreqSlider, _footerPowerInline, _smuSlidersBlock;
        private readonly TextBlock _txtPkg, _txtTemp, _txtFreq, _txtFreqCap;
        private readonly TextBlock _txtQuietSpec, _txtQuietSub, _txtBalSpec, _txtBalSub, _txtPerfSpec, _txtPerfSub;
        private readonly TextBlock _lblSldStapm, _lblSldFast, _txtSmuWarn;
        private readonly Button _cardQuiet, _cardBal, _cardPerf, _btnApplyCustom, _btnApplyCustomDesk, _btnRunAsAdmin;
        private readonly Ellipse _dotQuiet, _dotBal, _dotPerf;
        private readonly Slider _sldStapm, _sldFast, _sldTemp, _sldFreq;
        private readonly TextBlock _txtValStapm, _txtValFast, _txtValTemp, _txtValFreq;
        private readonly CheckBox _chkBootApply, _chkBootApplyDesk;
        private readonly Button[] _abBtns;
        private readonly Border[] _abPills;
        private readonly TextBlock[] _abLbls;
        private TuningPreset _lastSyncedPreset = (TuningPreset)(-1);
        private bool _slidersDirty = false;

        // --- 子切页 2：系统 ---
        private readonly Border _cardOemKeyboard;
        private readonly StackPanel _rowMeetingAuto, _rowMeetBright, _rowLowBatLock;
        private readonly Button _btnKbd0, _btnKbd1, _btnKbd2, _btnKbdTimeout, _btnElevate;
        private readonly CheckBox _chkFnLock, _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkAutoStart;
        private readonly Grid _trayStyleTrack;
        private readonly TranslateTransform _trayStylePillTx;
        private readonly TextBlock _lblTraySpark, _lblTrayRing;
        private int _lastTrayStyleIdx = -1;
        private readonly Grid _meetBrightRow;
        private readonly TextBlock _txtMeetBright, _txtPrivStatus, _txtVersion, _lblSmartAlerts;
        private readonly Slider _sldMeetBright;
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

            _setTabTrack     = (Grid)Root.FindName("SetTabTrack");
            _colTabSetCharge = (ColumnDefinition)Root.FindName("ColTabSetCharge");
            _colTabSetFan    = (ColumnDefinition)Root.FindName("ColTabSetFan");
            _setTabPill      = (Border)Root.FindName("SetTabPill");
            _tabSetCharge    = (Button)Root.FindName("TabSetCharge");
            _tabSetFan       = (Button)Root.FindName("TabSetFan");
            _setTabPillTx    = (TranslateTransform)Root.FindName("SetTabPillTx");
            _setTabTrack.SizeChanged += delegate
            {
                int tabCount, visualIdx, firstCol;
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
                if (_lastModeIdx >= 0) PanelWindow.MoveSegmentedPill(_batModeTrack, _batModePillTx, 4, _lastModeIdx, false, 300.0);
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
            _txtAdaptiveStatus   = (TextBlock)Root.FindName("TxtAdaptiveStatus");
            _btnSkipPrecharge    = (Button)Root.FindName("BtnSkipPrecharge");
            _btnSkipPrecharge.Click += delegate { _host.SkipAdaptivePrechargeAsync(); };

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
            _cardPowerMiniTelemetry = (Border)Root.FindName("CardPowerMiniTelemetry");
            _cardAfterburnerProfile = (Border)Root.FindName("CardAfterburnerProfile");
            _footerPowerDocked      = (Border)Root.FindName("FooterPowerDocked");
            _footerPowerInline      = (StackPanel)Root.FindName("FooterPowerInline");
            _rowTempSlider          = (StackPanel)Root.FindName("RowTempSlider");
            _rowFreqSlider          = (StackPanel)Root.FindName("RowFreqSlider");
            _lblSldStapm            = (TextBlock)Root.FindName("LblSldStapm");
            _lblSldFast             = (TextBlock)Root.FindName("LblSldFast");

            _txtPkg     = (TextBlock)Root.FindName("TxtTunePkg");
            _txtTemp    = (TextBlock)Root.FindName("TxtTuneTemp");
            _txtFreq    = (TextBlock)Root.FindName("TxtTuneFreq");
            _txtFreqCap = (TextBlock)Root.FindName("TxtTuneFreqCap");

            _cardQuiet    = (Button)Root.FindName("CardQuiet");
            _cardBal      = (Button)Root.FindName("CardBal");
            _cardPerf     = (Button)Root.FindName("CardPerf");
            _dotQuiet     = (Ellipse)Root.FindName("DotQuiet");
            _dotBal       = (Ellipse)Root.FindName("DotBal");
            _dotPerf      = (Ellipse)Root.FindName("DotPerf");
            _txtQuietSpec = (TextBlock)Root.FindName("TxtQuietSpec");
            _txtQuietSub  = (TextBlock)Root.FindName("TxtQuietSub");
            _txtBalSpec   = (TextBlock)Root.FindName("TxtBalSpec");
            _txtBalSub    = (TextBlock)Root.FindName("TxtBalSub");
            _txtPerfSpec  = (TextBlock)Root.FindName("TxtPerfSpec");
            _txtPerfSub   = (TextBlock)Root.FindName("TxtPerfSub");

            _cardQuiet.Click += delegate { SyncSlidersToPreset(TuningPreset.Quiet); _host.ApplyTuningPresetAsync(TuningPreset.Quiet); };
            _cardBal.Click   += delegate { SyncSlidersToPreset(TuningPreset.Balanced); _host.ApplyTuningPresetAsync(TuningPreset.Balanced); };
            _cardPerf.Click  += delegate { SyncSlidersToPreset(TuningPreset.Performance); _host.ApplyTuningPresetAsync(TuningPreset.Performance); };

            _smuWarnBanner   = (Border)Root.FindName("SmuWarnBanner");
            _txtSmuWarn      = (TextBlock)Root.FindName("TxtSmuWarn");
            _smuSlidersBlock = (StackPanel)Root.FindName("SmuSlidersBlock");
            _btnRunAsAdmin   = (Button)Root.FindName("BtnRunAsAdmin");
            _btnRunAsAdmin.Click += delegate { RestartAsAdministrator(); };

            _sldStapm           = (Slider)Root.FindName("SldStapm");
            _sldFast            = (Slider)Root.FindName("SldFast");
            _sldTemp            = (Slider)Root.FindName("SldTemp");
            _sldFreq            = (Slider)Root.FindName("SldFreq");
            _txtValStapm        = (TextBlock)Root.FindName("TxtValStapm");
            _txtValFast         = (TextBlock)Root.FindName("TxtValFast");
            _txtValTemp         = (TextBlock)Root.FindName("TxtValTemp");
            _txtValFreq         = (TextBlock)Root.FindName("TxtValFreq");
            _btnApplyCustom     = (Button)Root.FindName("BtnApplyCustom");
            _btnApplyCustomDesk = (Button)Root.FindName("BtnApplyCustomDesk");
            _chkBootApply       = (CheckBox)Root.FindName("ChkBootApply");
            _chkBootApplyDesk   = (CheckBox)Root.FindName("ChkBootApplyDesk");

            _sldStapm.ValueChanged += delegate
            {
                int st = (int)_sldStapm.Value;
                _txtValStapm.Text = st + " W";
                if (!_suppress)
                {
                    _slidersDirty = true;
                    if (_sldFast.Value < st) _sldFast.Value = st;
                }
            };
            _sldFast.ValueChanged += delegate
            {
                int fa = (int)_sldFast.Value;
                _txtValFast.Text = fa + " W";
                if (!_suppress)
                {
                    _slidersDirty = true;
                    if (_sldStapm.Value > fa) _sldStapm.Value = fa;
                }
            };
            _sldTemp.ValueChanged += delegate
            {
                _txtValTemp.Text = ((int)_sldTemp.Value) + " ℃";
                if (!_suppress) _slidersDirty = true;
            };
            _sldFreq.ValueChanged += delegate
            {
                int v = (int)_sldFreq.Value;
                _txtValFreq.Text = (v >= 4500) ? "无限制" : string.Format("{0:F1} GHz", v / 1000.0);
                if (!_suppress) _slidersDirty = true;
            };

            RoutedEventHandler applyHandler = delegate
            {
                _slidersDirty = false;
                int st = (int)_sldStapm.Value;
                int fa = Math.Max(st, (int)_sldFast.Value);
                int sl = Math.Max(st, Math.Min(fa, (st + fa) / 2));
                int tc = (int)_sldTemp.Value;
                int fr = (_rowFreqSlider.Visibility == Visibility.Visible && (int)_sldFreq.Value < 4500) ? (int)_sldFreq.Value : 0;
                _host.ApplyCustomTuningAsync(st, fa, sl, tc, fr);
            };
            _btnApplyCustom.Click     += applyHandler;
            _btnApplyCustomDesk.Click += applyHandler;

            _chkBootApply.Checked       += delegate { if (!_suppress) { SettingsStore.SetTuneAutoApplyBoot(true);  SyncBootChecks(true); } };
            _chkBootApply.Unchecked     += delegate { if (!_suppress) { SettingsStore.SetTuneAutoApplyBoot(false); SyncBootChecks(false); } };
            _chkBootApplyDesk.Checked   += delegate { if (!_suppress) { SettingsStore.SetTuneAutoApplyBoot(true);  SyncBootChecks(true); } };
            _chkBootApplyDesk.Unchecked += delegate { if (!_suppress) { SettingsStore.SetTuneAutoApplyBoot(false); SyncBootChecks(false); } };

            ((Button)Root.FindName("BtnOpenAfterburner")).Click += delegate { _host.OpenAfterburnerPanel(); };
            _abBtns = new Button[]
            {
                (Button)Root.FindName("BtnAbOff"),
                (Button)Root.FindName("BtnAb1"),
                (Button)Root.FindName("BtnAb2"),
                (Button)Root.FindName("BtnAb3"),
                (Button)Root.FindName("BtnAb4"),
                (Button)Root.FindName("BtnAb5")
            };
            _abPills = new Border[]
            {
                (Border)Root.FindName("PillAb0"),
                (Border)Root.FindName("PillAb1"),
                (Border)Root.FindName("PillAb2"),
                (Border)Root.FindName("PillAb3"),
                (Border)Root.FindName("PillAb4"),
                (Border)Root.FindName("PillAb5")
            };
            _abLbls = new TextBlock[]
            {
                (TextBlock)Root.FindName("LblAb0"),
                (TextBlock)Root.FindName("LblAb1"),
                (TextBlock)Root.FindName("LblAb2"),
                (TextBlock)Root.FindName("LblAb3"),
                (TextBlock)Root.FindName("LblAb4"),
                (TextBlock)Root.FindName("LblAb5")
            };
            for (int i = 0; i < 6; i++)
            {
                int slot = i;
                _abBtns[i].Click += delegate
                {
                    int tierIdx = (int)_host.CurrentPerfTier;
                    if (tierIdx >= 0 && tierIdx <= 2)
                        _host.SetAfterburnerProfileBinding(tierIdx, slot, slot >= 1);
                };
            }

            SyncSlidersToPreset((TuningPreset)SettingsStore.GetTuningPreset());

            // ================= 子切页 3：风扇 =================
            _btnFanSilent        = (Button)Root.FindName("BtnFanSilent");
            _btnFanNormal        = (Button)Root.FindName("BtnFanNormal");
            _btnFanPerf          = (Button)Root.FindName("BtnFanPerf");
            _dotFanSilent        = (Ellipse)Root.FindName("DotFanSilent");
            _dotFanNormal        = (Ellipse)Root.FindName("DotFanNormal");
            _dotFanPerf          = (Ellipse)Root.FindName("DotFanPerf");
            _fanSrcSegBorder     = (Border)Root.FindName("FanSrcSegBorder");
            _fanSrcTrack         = (Grid)Root.FindName("FanSrcTrack");
            _fanSrcPillTx        = (TranslateTransform)Root.FindName("FanSrcPillTx");
            _lblFanSrcCpu        = (TextBlock)Root.FindName("LblFanSrcCpu");
            _lblFanSrcGpu        = (TextBlock)Root.FindName("LblFanSrcGpu");
            _lblFanSrcMax        = (TextBlock)Root.FindName("LblFanSrcMax");
            _lblFanSrcSys        = (TextBlock)Root.FindName("LblFanSrcSys");
            _fanCurveCanvas      = (Canvas)Root.FindName("FanCurveCanvas");
            _chkFanLinked        = (CheckBox)Root.FindName("ChkFanLinked");
            _btnFanRestoreAuto   = (Button)Root.FindName("BtnFanRestoreAuto");
            _btnFanResetCurve    = (Button)Root.FindName("BtnFanResetCurve");
            _fanChannelsHost     = (StackPanel)Root.FindName("FanChannelsHost");
            _txtFanChannelsEmpty = (TextBlock)Root.FindName("TxtFanChannelsEmpty");

            _fanSrcTrack.SizeChanged += delegate
            {
                if (_lastFanSrcIdx >= 0) PanelWindow.MoveSegmentedPill(_fanSrcTrack, _fanSrcPillTx, 4, _lastFanSrcIdx, false, 144.0);
            };
            ((Button)Root.FindName("BtnFanSrcCpu")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.Cpu); };
            ((Button)Root.FindName("BtnFanSrcGpu")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.Gpu); };
            ((Button)Root.FindName("BtnFanSrcMax")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.MaxCpuGpu); };
            ((Button)Root.FindName("BtnFanSrcSys")).Click += delegate { _host.SetFanTempSource(FanTempSourceMode.SystemMax); };
            _btnFanResetCurve.Click += delegate { _host.ResetCustomFanCurve(_host.CurrentFanPreset); };

            _fanCurveCanvas.MouseLeftButtonDown += OnFanCurveMouseDown;
            _fanCurveCanvas.MouseMove           += OnFanCurveMouseMove;
            _fanCurveCanvas.MouseLeftButtonUp   += OnFanCurveMouseUp;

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
            _trayStyleTrack = (Grid)Root.FindName("TrayStyleTrack");
            _trayStylePillTx = (TranslateTransform)Root.FindName("TrayStylePillTx");
            _lblTraySpark   = (TextBlock)Root.FindName("LblTraySpark");
            _lblTrayRing    = (TextBlock)Root.FindName("LblTrayRing");
            _trayStyleTrack.SizeChanged += delegate
            {
                if (_lastTrayStyleIdx >= 0) PanelWindow.MoveSegmentedPill(_trayStyleTrack, _trayStylePillTx, 2, _lastTrayStyleIdx, false, 88.0);
            };
            ((Button)Root.FindName("BtnTraySpark")).Click += delegate { _host.SetTrayIconStyle(TrayIconStyle.Sparkline); };
            ((Button)Root.FindName("BtnTrayRing")).Click  += delegate { _host.SetTrayIconStyle(TrayIconStyle.Ring); };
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

            _chkLowBatLock.Checked   += delegate { if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(true);  _host.ReevaluateRulesNow(); } };
            _chkLowBatLock.Unchecked += delegate { if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(false); _host.ReevaluateRulesNow(); } };
            _chkSmartAlerts.Checked   += delegate { if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(true);  _host.ReevaluateRulesNow(); } };
            _chkSmartAlerts.Unchecked += delegate { if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(false); _host.ReevaluateRulesNow(); } };
            _chkAutoStart.Checked     += delegate { if (!_suppress) ApplyAutoStartAsync(true); };
            _chkAutoStart.Unchecked   += delegate { if (!_suppress) ApplyAutoStartAsync(false); };
            _btnElevate.Click         += delegate { RestartAsAdministrator(); };

            bool elevated = WmiBatteryClient.IsElevated();
            _txtPrivStatus.Text    = elevated ? "已开启" : "未开启";
            _btnElevate.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;

            CheckBox[] switches = new[]
            {
                _chkBootApply, _chkBootApplyDesk,
                _chkFnLock, _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkAutoStart, _chkFanLinked
            };
            for (int i = 0; i < switches.Length; i++) FluentAnim.AttachSwitchSpring(switches[i]);
        }

        private void SyncBootChecks(bool val)
        {
            _suppress = true;
            _chkBootApply.IsChecked = val;
            _chkBootApplyDesk.IsChecked = val;
            _suppress = false;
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
            bool hasChgLim = _host.EffectiveCapabilities.HasFlag(DeviceCapabilities.HasChargeLimit);
            bool hasFanCtrl = _host.EffectiveCapabilities.HasFlag(DeviceCapabilities.HasFanControl);
            if (!hasChgLim && _activeTab == 0) _activeTab = 1;
            if (!hasFanCtrl && _activeTab == 3) _activeTab = 1;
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

        private void ApplyProfileSliderBounds()
        {
            if (_host.Hw == null || _host.Hw.Profile == null) return;
            DeviceProfile p = _host.Hw.Profile;
            bool prevSuppress = _suppress;
            _suppress = true;
            if (p.MinPowerW > 0 && p.MaxPowerW >= p.MinPowerW)
            {
                _sldStapm.Minimum = p.MinPowerW; _sldStapm.Maximum = p.MaxPowerW;
                _sldFast.Minimum  = p.MinPowerW; _sldFast.Maximum  = p.MaxPowerW;
            }
            if (p.MinTempC > 0 && p.MaxTempC >= p.MinTempC)
            {
                _sldTemp.Minimum = p.MinTempC; _sldTemp.Maximum = p.MaxTempC;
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
            bool bootOn = SettingsStore.GetTuneAutoApplyBoot();
            _chkBootApply.IsChecked = bootOn;
            _chkBootApplyDesk.IsChecked = bootOn;
            _txtValStapm.Text = ((int)_sldStapm.Value) + " W";
            _txtValFast.Text  = ((int)_sldFast.Value) + " W";
            _txtValTemp.Text  = ((int)_sldTemp.Value) + " ℃";
            _txtValFreq.Text  = ((int)_sldFreq.Value >= 4500) ? "无限制" : string.Format("{0:F1} GHz", ((int)_sldFreq.Value) / 1000.0);
            _lastSyncedPreset = preset;
            _slidersDirty = false;
            _suppress = false;
        }

        private void RestartAsAdministrator()
        {
            try
            {
                string exe = Assembly.GetExecutingAssembly().Location;
                Process.Start(new ProcessStartInfo { FileName = exe, Arguments = "--wait-instance", UseShellExecute = true, Verb = "runas" });
                _host.ExitApplication();
            }
            catch { }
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
            List<int> order = new List<int>(4);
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

            _tabSetCharge.Visibility = hasChgLim ? Visibility.Visible : Visibility.Collapsed;
            _colTabSetCharge.Width   = hasChgLim ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            if (!hasChgLim && _activeTab == 0) _activeTab = 1;

            _tabSetFan.Visibility = hasFanCtrl ? Visibility.Visible : Visibility.Collapsed;
            _colTabSetFan.Width   = hasFanCtrl ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            if (!hasFanCtrl && _activeTab == 3) _activeTab = 1;

            for (int i = 0; i < 4; i++)
            {
                _tabPanels[i].Visibility = (i == _activeTab) ? Visibility.Visible : Visibility.Collapsed;
                _tabLabels[i].Foreground = (i == _activeTab) ? pri : sec;
                _tabLabels[i].FontWeight = (i == _activeTab) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            int tabCount, visualIdx, firstCol;
            ComputeVisibleTabLayout(hasChgLim, hasFanCtrl, _activeTab, out tabCount, out visualIdx, out firstCol);
            Grid.SetColumn(_setTabPill, firstCol);

            bool tabChanged = (_lastTab >= 0 && _lastTab != _activeTab);
            bool animTab = (tabChanged && _win.IsVisible && PanelWindow.AnimationsAllowed);
            int prevVisIdx, dummyCount, dummyFirst;
            ComputeVisibleTabLayout(hasChgLim, hasFanCtrl, _lastTab, out dummyCount, out prevVisIdx, out dummyFirst);
            double slideDx = (_lastTab >= 0 && visualIdx > prevVisIdx) ? 12 : -12;
            PanelWindow.MoveSegmentedPill(_setTabTrack, _setTabPillTx, tabCount, visualIdx, animTab, 324.0);
            _lastTab = _activeTab;

            if (_pendingTabIntro && _win.IsVisible && PanelWindow.AnimationsAllowed)
                FluentAnim.SlideFadeIn(_tabPanels[_activeTab], tabChanged ? slideDx : 0, tabChanged ? 0 : 8, 210, true);
            _pendingTabIntro = false;

            if (_activeTab == 0) RenderChargeTab(s, pri, sec, muted);
            else if (_activeTab == 1) { ApplyProfileSliderBounds(); RenderPowerTab(s, pri, sec, muted); }
            else if (_activeTab == 3) RenderFanTab(s, pri, sec, muted);
            else RenderSystemTab(s);
        }

        private void RenderFanTab(HubState s, Brush pri, Brush sec, Brush muted)
        {
            bool fanActive = s.FanControlActive;
            StylePresetCard(_btnFanSilent, _dotFanSilent, fanActive && s.FanPreset == FanPreset.Silent);
            StylePresetCard(_btnFanNormal, _dotFanNormal, fanActive && s.FanPreset == FanPreset.Normal);
            StylePresetCard(_btnFanPerf,   _dotFanPerf,   fanActive && s.FanPreset == FanPreset.Performance);

            bool hasDgpu = (s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete);
            _fanSrcSegBorder.Visibility = hasDgpu ? Visibility.Visible : Visibility.Collapsed;
            int srcIdx = (s.FanTempSource == FanTempSourceMode.Cpu) ? 0
                       : (s.FanTempSource == FanTempSourceMode.Gpu) ? 1
                       : (s.FanTempSource == FanTempSourceMode.SystemMax) ? 3 : 2;
            if (hasDgpu)
            {
                bool animSrc = (_lastFanSrcIdx >= 0 && _lastFanSrcIdx != srcIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_fanSrcTrack, _fanSrcPillTx, 4, srcIdx, animSrc, 144.0);
                _lastFanSrcIdx = srcIdx;
                SetSegText(_lblFanSrcCpu, srcIdx == 0, pri, sec);
                SetSegText(_lblFanSrcGpu, srcIdx == 1, pri, sec);
                SetSegText(_lblFanSrcMax, srcIdx == 2, pri, sec);
                SetSegText(_lblFanSrcSys, srcIdx == 3, pri, sec);
            }

            // 实时工作温度按所选参考源决定
            double cpuT = (s.Telemetry.CpuTempC > 0) ? (double)s.Telemetry.CpuTempC : -1.0;
            double gpuT = (hasDgpu && s.PrimaryGpu.TempC > 0) ? (double)s.PrimaryGpu.TempC : -1.0;
            double sysMaxT = _host.ComputeSystemMaxTempC(cpuT, gpuT);
            double liveT = (s.FanTempSource == FanTempSourceMode.Cpu) ? cpuT
                         : (s.FanTempSource == FanTempSourceMode.Gpu) ? (gpuT > 0 ? gpuT : cpuT)
                         : (s.FanTempSource == FanTempSourceMode.SystemMax) ? sysMaxT
                                                                            : Math.Max(cpuT, gpuT);

            List<FanCurvePoint> curvePts = (_dragNodeIdx >= 0 && _dragCurvePts != null)
                ? _dragCurvePts
                : _host.GetActiveFanCurve(s.FanPreset);
            bool hasCustomCurve = (SettingsStore.GetCustomFanCurve(s.FanPreset) != null);
            _btnFanResetCurve.Visibility = hasCustomCurve ? Visibility.Visible : Visibility.Collapsed;

            Color liveColor = (gpuT >= cpuT && gpuT > 0 && s.FanTempSource != FanTempSourceMode.Cpu)
                ? (Color)_win.Resources["GpuTempColor"]
                : (Color)_win.Resources["WarnColor"];
            _lastFanLiveT = liveT;
            _lastFanLiveColor = liveColor;
            Charts.DrawFanCurveChart(
                _fanCurveCanvas,
                curvePts,
                liveT,
                (Color)_win.Resources["AccentColor"],
                liveColor,
                (Brush)_win.Resources["DividerBrush"],
                muted,
                (Brush)_win.Resources["PanelBg"],
                308.0, 68.0);

            _suppress = true;
            _chkFanLinked.IsChecked = s.FanLinkedToPerf;
            _suppress = false;

            _fanChannelsHost.Children.Clear();
            bool hasFans = (s.Fans != null && s.Fans.Count > 0);
            _txtFanChannelsEmpty.Visibility = hasFans ? Visibility.Collapsed : Visibility.Visible;
            if (!hasFans) return;

            Brush accentBrush = (Brush)_win.Resources["AccentBrush"];
            Brush gpuBrush    = (Brush)_win.Resources["GpuBrush"];
            Brush pumpBrush   = (Brush)_win.Resources["PumpBarBrush"];
            Brush trackBg     = (Brush)_win.Resources["TrackBg"];

            // 排序：主动主板风扇 -> 显卡 -> 水泵
            List<FanChannelSample> ordered = new List<FanChannelSample>(s.Fans.Count);
            for (int i = 0; i < s.Fans.Count; i++)
                if (s.Fans[i] != null && !s.Fans[i].IsGpu && !s.Fans[i].IsPump) ordered.Add(s.Fans[i]);
            for (int i = 0; i < s.Fans.Count; i++)
                if (s.Fans[i] != null && s.Fans[i].IsGpu) ordered.Add(s.Fans[i]);
            for (int i = 0; i < s.Fans.Count; i++)
                if (s.Fans[i] != null && s.Fans[i].IsPump) ordered.Add(s.Fans[i]);

            int maxRows = Math.Min(ordered.Count, 4);
            for (int i = 0; i < maxRows; i++)
            {
                FanChannelSample f = ordered[i];
                StackPanel item = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 3.5, 0, 0) };
                Grid top = new Grid { Margin = new Thickness(0, 0, 0, 2) };
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Grid left = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                TextBlock nameTb = new TextBlock
                {
                    Text = string.IsNullOrEmpty(f.Name) ? ("风扇 " + (i + 1)) : f.Name,
                    FontSize = 11,
                    Foreground = f.IsPump ? sec : pri,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(nameTb, 0);
                left.Children.Add(nameTb);
                if (f.IsGpu || f.IsPump)
                {
                    Border badge = new Border
                    {
                        CornerRadius = new CornerRadius(3),
                        Background = trackBg,
                        Padding = new Thickness(4, 0, 4, 0),
                        Margin = new Thickness(5, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        Child = new TextBlock { Text = f.IsPump ? "水泵" : "显卡", FontSize = 9.5, Foreground = muted }
                    };
                    Grid.SetColumn(badge, 1);
                    left.Children.Add(badge);
                }
                Grid.SetColumn(left, 0);
                top.Children.Add(left);

                string valText = "--";
                if (f.Rpm > 0 && f.DutyPct >= 0) valText = string.Format("{0} · {1}%", f.Rpm, f.DutyPct);
                else if (f.Rpm > 0) valText = f.Rpm + " RPM";
                else if (f.Rpm == 0 && f.DutyPct > 0) valText = f.DutyPct + "%";
                else if (f.Rpm == 0) valText = "停转";
                else if (f.DutyPct >= 0) valText = f.DutyPct + "%";

                TextBlock valTb = new TextBlock
                {
                    Text = valText,
                    FontSize = 10.5,
                    FontWeight = f.IsPump ? FontWeights.Normal : FontWeights.SemiBold,
                    Foreground = f.IsPump ? muted : sec,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Typography.SetNumeralAlignment(valTb, FontNumeralAlignment.Tabular);
                Grid.SetColumn(valTb, 1);
                top.Children.Add(valTb);
                item.Children.Add(top);

                double ratio = (f.DutyPct >= 0) ? Math.Max(0.0, Math.Min(1.0, f.DutyPct / 100.0))
                             : ((f.Rpm > 0) ? Math.Max(0.05, Math.Min(1.0, f.Rpm / 3000.0)) : 0.0);
                Brush fillBrush = f.IsPump ? pumpBrush : (f.IsGpu ? gpuBrush : accentBrush);
                Grid barHost = new Grid { Height = 4 };
                barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = trackBg });
                if (ratio > 0.005)
                {
                    Grid fg = new Grid();
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                    Border fill = new Border { CornerRadius = new CornerRadius(2), Background = fillBrush };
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

            if (s.ChargeMode == ChargeControlMode.Adaptive)      _txtModeDesc.Text = "按拔电习惯护电，预计带走前 1 小时预充至 100%";
            else if (s.ChargeMode == ChargeControlMode.Protect70) _txtModeDesc.Text = "保持电量在 60–80%";
            else if (s.ChargeMode == ChargeControlMode.FullOnce)  _txtModeDesc.Text = "单次充满至 100%，之后自动恢复";
            else                                                  _txtModeDesc.Text = "按设定电量区间自动开始和停止充电";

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
                _txtAdaptiveStatus.Text = string.IsNullOrEmpty(s.AdaptiveSummary)
                    ? "近 14 天长期插电，全天保持 60–80%"
                    : s.AdaptiveSummary;
                _txtAdaptiveStatus.Foreground = s.AdaptivePrecharging ? (Brush)_win.Resources["ChargeBrush"] : pri;
                _btnSkipPrecharge.Visibility = s.AdaptivePrecharging ? Visibility.Visible : Visibility.Collapsed;
            }
            else if (idx == 3)
            {
                UpdateApplyRangeStyle();
            }

            if (s.ChargePending)
            {
                _txtChargeLimitStatus.Text = "同步中…";
                _txtChargeLimitStatus.Foreground = (Brush)_win.Resources["AccentBrush"];
                _btnChargeLimitStatus.IsHitTestVisible = false;
                _btnChargeLimitStatus.ToolTip = null;
            }
            else if (s.ChargeSyncMismatch)
            {
                _txtChargeLimitStatus.Text = "未同步，点击重试";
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
                _txtChargeLimitStatus.Text = "--";
                _txtChargeLimitStatus.Foreground = muted;
                _btnChargeLimitStatus.IsHitTestVisible = false;
                _btnChargeLimitStatus.ToolTip = null;
            }
        }

        private void RenderPowerTab(HubState s, Brush pri, Brush sec, Brush muted)
        {
            HardwareTelemetry t = s.Telemetry;
            if (!_slidersDirty && _lastSyncedPreset != s.TuningPreset)
                SyncSlidersToPreset(s.TuningPreset);
            bool hasBat = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            bool deskAbMode = !hasBat && s.AfterburnerAvailable;
            DeviceProfile p = (_host.Hw != null) ? _host.Hw.Profile : null;
            bool isIntelRapl = (p != null && p.PowerBackend == PowerBackendKind.IntelRapl);

            _cardPowerMiniTelemetry.Visibility = deskAbMode ? Visibility.Collapsed : Visibility.Visible;
            _rowTempSlider.Visibility          = (deskAbMode || isIntelRapl) ? Visibility.Collapsed : Visibility.Visible;
            _rowFreqSlider.Visibility          = deskAbMode ? Visibility.Collapsed : Visibility.Visible;
            _cardAfterburnerProfile.Visibility = deskAbMode ? Visibility.Visible : Visibility.Collapsed;
            _footerPowerInline.Visibility      = deskAbMode ? Visibility.Collapsed : Visibility.Visible;
            _footerPowerDocked.Visibility      = deskAbMode ? Visibility.Visible : Visibility.Collapsed;

            _lblSldStapm.Text = (deskAbMode || isIntelRapl) ? "PL1 持续功率" : "持续功率";
            _lblSldFast.Text  = (deskAbMode || isIntelRapl) ? "PL2 瞬时功率" : "瞬时功率";

            // 动态刷新 3 张预设卡文案（对齐当前机型与 AB 绑定）
            int qSt, qFa, qSl, qTc, qFm, bSt, bFa, bSl, bTc, bFm, pSt, pFa, pSl, pTc, pFm;
            SmuTuner.GetPresetParams(TuningPreset.Quiet,       p, out qSt, out qFa, out qSl, out qTc, out qFm);
            SmuTuner.GetPresetParams(TuningPreset.Balanced,    p, out bSt, out bFa, out bSl, out bTc, out bFm);
            SmuTuner.GetPresetParams(TuningPreset.Performance, p, out pSt, out pFa, out pSl, out pTc, out pFm);

            if (deskAbMode)
            {
                int[] binds = s.AfterburnerBindings ?? new int[3];
                _txtQuietSpec.Text = binds[0] >= 1 ? string.Format("{0} W · 档 {1}", qSt, binds[0]) : (qSt + " W");
                _txtBalSpec.Text   = binds[1] >= 1 ? string.Format("{0} W · 档 {1}", bSt, binds[1]) : (bSt + " W");
                _txtPerfSpec.Text  = binds[2] >= 1 ? string.Format("{0} W · 档 {1}", pSt, binds[2]) : (pSt + " W");
                _txtQuietSub.Visibility = Visibility.Collapsed;
                _txtBalSub.Visibility   = Visibility.Collapsed;
                _txtPerfSub.Visibility  = Visibility.Collapsed;

                bool[] slots = s.AfterburnerSlots ?? new bool[5];
                int curTier = (int)s.PerfTier;
                int curBound = (curTier >= 0 && curTier <= 2) ? binds[curTier] : 0;
                Brush pillBg = (Brush)_win.Resources["SegPillBg"];
                for (int i = 0; i < 6; i++)
                {
                    bool avail = (i == 0) || (slots[i - 1]);
                    bool active = (i == curBound);
                    _abBtns[i].IsEnabled = avail;
                    _abPills[i].Background = active ? pillBg : Brushes.Transparent;
                    _abLbls[i].Foreground = !avail ? muted : (active ? pri : sec);
                    _abLbls[i].FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
                    _abLbls[i].Opacity = avail ? 1.0 : 0.42;
                }
            }
            else
            {
                _txtQuietSpec.Text = string.Format("{0} W · {1} ℃", qSt, qTc);
                _txtBalSpec.Text   = string.Format("{0} W · {1} ℃", bSt, bTc);
                _txtPerfSpec.Text  = string.Format("{0} W · {1} ℃", pSt, pTc);
                _txtQuietSub.Text  = (qFm > 0) ? string.Format("{0:F1} GHz", qFm / 1000.0) : "默认";
                _txtBalSub.Text    = "默认";
                _txtPerfSub.Text   = "无限制";
                _txtQuietSub.Visibility = Visibility.Visible;
                _txtBalSub.Visibility   = Visibility.Visible;
                _txtPerfSub.Visibility  = Visibility.Visible;
            }

            _txtPkg.Text     = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
            _txtTemp.Text    = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtFreq.Text    = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
            _txtFreqCap.Text = (s.MaxFreqMhz > 0) ? string.Format("{0:F1} GHz", s.MaxFreqMhz / 1000.0) : "无限制";

            bool smuOk = s.Smu != null && s.Smu.Ok;
            bool locked = s.LowBatteryLocked;

            _cardQuiet.IsEnabled          = !locked;
            _cardBal.IsEnabled            = !locked;
            _cardPerf.IsEnabled           = !locked;
            _btnApplyCustom.IsEnabled     = !locked;
            _btnApplyCustomDesk.IsEnabled = !locked;

            _sldStapm.IsEnabled = smuOk && !locked;
            bool raplLocked = smuOk && s.Smu != null && !string.IsNullOrEmpty(s.Smu.Error) && s.Smu.Error.IndexOf("锁定", StringComparison.Ordinal) >= 0;
            bool canEditLimits = smuOk && !locked && !raplLocked;
            _sldStapm.IsEnabled = canEditLimits;
            _sldFast.IsEnabled  = canEditLimits;
            _sldTemp.IsEnabled  = canEditLimits;
            _smuSlidersBlock.Opacity = canEditLimits ? 1.0 : 0.42;
            _sldFreq.IsEnabled  = !locked;

            bool hasPwrCap = s.Capabilities.HasFlag(DeviceCapabilities.HasCpuPowerLimit);
            bool isElev = WmiBatteryClient.IsElevated();
            if (!smuOk && hasPwrCap && !isElev)
            {
                _txtSmuWarn.Text = "调节功耗墙需要管理员权限";
                _btnRunAsAdmin.Visibility = Visibility.Visible;
                _smuWarnBanner.Visibility = Visibility.Visible;
            }
            else if (!smuOk && hasPwrCap)
            {
                _txtSmuWarn.Text = (s.Smu != null && !string.IsNullOrEmpty(s.Smu.Error)) ? s.Smu.Error : "功耗驱动未就绪（需 PawnIO 或 WinRing0）";
                _btnRunAsAdmin.Visibility = Visibility.Collapsed;
                _smuWarnBanner.Visibility = Visibility.Visible;
            }
            else if (raplLocked)
            {
                _txtSmuWarn.Text = "BIOS 已锁定功耗墙，当前只读";
                _btnRunAsAdmin.Visibility = Visibility.Collapsed;
                _smuWarnBanner.Visibility = Visibility.Visible;
            }
            else
            {
                _smuWarnBanner.Visibility = Visibility.Collapsed;
            }

            if (!_slidersDirty && !s.TuningPending && (deskAbMode || isIntelRapl) && smuOk && _sldStapm.Minimum <= s.Smu.StapmLimit && s.Smu.StapmLimit <= _sldStapm.Maximum)
            {
                _suppress = true;
                _sldStapm.Value = Math.Round(s.Smu.StapmLimit);
                _txtValStapm.Text = ((int)_sldStapm.Value) + " W";
                if (s.Smu.FastLimit >= _sldFast.Minimum && s.Smu.FastLimit <= _sldFast.Maximum)
                {
                    _sldFast.Value = Math.Round(s.Smu.FastLimit);
                    _txtValFast.Text = ((int)_sldFast.Value) + " W";
                }
                _suppress = false;
            }

            bool skipTempCheck = deskAbMode || isIntelRapl;
            StylePresetCard(_cardQuiet, _dotQuiet, IsPresetActive(s, TuningPreset.Quiet, smuOk, skipTempCheck));
            StylePresetCard(_cardBal,   _dotBal,   IsPresetActive(s, TuningPreset.Balanced, smuOk, skipTempCheck));
            StylePresetCard(_cardPerf,  _dotPerf,  IsPresetActive(s, TuningPreset.Performance, smuOk, skipTempCheck));
        }

        private bool IsPresetActive(HubState s, TuningPreset preset, bool smuOk, bool deskAbMode)
        {
            if (s.TuningPreset != preset) return false;
            if (!smuOk) return true;
            int st, fa, sl, tc, fm;
            DeviceProfile p = (_host.Hw != null) ? _host.Hw.Profile : null;
            SmuTuner.GetPresetParams(preset, p, out st, out fa, out sl, out tc, out fm);
            double effW = s.Smu.EffectiveSustainedLimitW;
            if (deskAbMode) return Math.Abs(effW - st) <= 1.5;
            return Math.Abs(effW - st) <= 1.5 && Math.Abs(s.Smu.TctlTemp - tc) <= 1.5;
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

            int tsIdx = (s.TrayIconStyle == TrayIconStyle.Ring) ? 1 : 0;
            bool animTs = (_lastTrayStyleIdx >= 0 && _lastTrayStyleIdx != tsIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
            PanelWindow.MoveSegmentedPill(_trayStyleTrack, _trayStylePillTx, 2, tsIdx, animTs, 88.0);
            _lastTrayStyleIdx = tsIdx;
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            SetSegText(_lblTraySpark, tsIdx == 0, pri, sec);
            SetSegText(_lblTrayRing,  tsIdx == 1, pri, sec);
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

        private void OnFanCurveMouseDown(object sender, MouseButtonEventArgs e)
        {
            List<FanCurvePoint> src = _host.GetActiveFanCurve(_host.CurrentFanPreset);
            if (src == null || src.Count < 2) return;

            double w = _fanCurveCanvas.ActualWidth > 40 ? _fanCurveCanvas.ActualWidth : 308.0;
            double h = _fanCurveCanvas.ActualHeight > 30 ? _fanCurveCanvas.ActualHeight : 64.0;
            const double padL = 28.0, padR = 10.0, padT = 10.0, padB = 15.0;
            double plotW = Math.Max(40.0, w - padL - padR);
            double plotH = Math.Max(30.0, h - padT - padB);

            Point pos = e.GetPosition(_fanCurveCanvas);
            int bestIdx = -1;
            double bestDist = 26.0;
            for (int i = 0; i < src.Count; i++)
            {
                double nx = padL + ((src[i].TempC - 30.0) / 70.0) * plotW;
                double ny = padT + (1.0 - src[i].DutyPct / 100.0) * plotH;
                double d = Math.Sqrt((pos.X - nx) * (pos.X - nx) + (pos.Y - ny) * (pos.Y - ny));
                if (d < bestDist)
                {
                    bestDist = d;
                    bestIdx = i;
                }
            }
            if (bestIdx < 0) return;

            _dragPreset = _host.CurrentFanPreset;
            _dragCurvePts = new List<FanCurvePoint>(src.Count);
            for (int i = 0; i < src.Count; i++)
                _dragCurvePts.Add(new FanCurvePoint(src[i].TempC, src[i].DutyPct));
            _dragNodeIdx = bestIdx;
            _fanCurveCanvas.CaptureMouse();
            UpdateDraggedFanNode(pos.Y, plotH, padT);
            e.Handled = true;
        }

        private void OnFanCurveMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragNodeIdx < 0 || _dragCurvePts == null) return;
            double h = _fanCurveCanvas.ActualHeight > 30 ? _fanCurveCanvas.ActualHeight : 64.0;
            const double padT = 10.0, padB = 15.0;
            double plotH = Math.Max(30.0, h - padT - padB);
            UpdateDraggedFanNode(e.GetPosition(_fanCurveCanvas).Y, plotH, padT);
        }

        private void OnFanCurveMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragNodeIdx < 0 || _dragCurvePts == null) return;
            List<FanCurvePoint> committed = _dragCurvePts;
            FanPreset preset = _dragPreset;
            _dragNodeIdx = -1;
            _dragCurvePts = null;
            _fanCurveCanvas.ReleaseMouseCapture();
            _host.SetCustomFanCurve(preset, committed);
            e.Handled = true;
        }

        private void UpdateDraggedFanNode(double mouseY, double plotH, double padT)
        {
            if (_dragNodeIdx < 0 || _dragCurvePts == null || _dragNodeIdx >= _dragCurvePts.Count) return;
            double norm = 1.0 - (mouseY - padT) / plotH;
            int duty = (int)Math.Round(norm * 100.0);
            int minD = (_dragNodeIdx > 0) ? _dragCurvePts[_dragNodeIdx - 1].DutyPct : 15;
            int maxD = (_dragNodeIdx + 1 < _dragCurvePts.Count) ? _dragCurvePts[_dragNodeIdx + 1].DutyPct : 100;
            if (duty < minD) duty = minD;
            if (duty > maxD) duty = maxD;
            if (duty < 15) duty = 15;
            if (duty > 100) duty = 100;
            _dragCurvePts[_dragNodeIdx].DutyPct = duty;

            Charts.DrawFanCurveChart(
                _fanCurveCanvas,
                _dragCurvePts,
                _lastFanLiveT,
                (Color)_win.Resources["AccentColor"],
                _lastFanLiveColor,
                (Brush)_win.Resources["DividerBrush"],
                (Brush)_win.Resources["TextMuted"],
                (Brush)_win.Resources["PanelBg"],
                308.0, 68.0);
        }

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
