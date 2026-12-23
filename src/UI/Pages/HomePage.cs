using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class HomePageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtPowerKind, _txtPowerVal, _txtLiveTemp, _txtLiveFreq, _txtLiveFan;
        private readonly TextBlock _txtLiveBatPct, _icoLiveBatChg, _lblBatMetricTitle;
        private readonly StackPanel _batMetricCol;
        private readonly Canvas _powerSparkCanvas;

        private readonly Border _cardScreenAudio, _divBrightAudio, _divMiddleSlot2, _rowHomeFanMini;
        private readonly Grid _rowHomeBright, _blockHomeGpu, _homeFanTrack;
        private readonly StackPanel _blockHomeAudio, _blockHomeFan;
        private readonly ColumnDefinition _colHzSpacer, _colHzTile;

        private readonly TextBlock _txtHomeGpuName, _txtHomeGpuTemp, _txtHomeGpuPower, _txtHomeGpuLoad, _txtHomeGpuVram;
        private readonly TextBlock _txtHomeFanMeta;
        private readonly Canvas _homeFanMiniCanvas;
        private readonly Border _homeFanPill;
        private readonly TranslateTransform _homeFanPillTx;
        private readonly Button _btnFanSilent, _btnFanNormal, _btnFanPerf;
        private readonly TextBlock _lblFanSilent, _lblFanNormal, _lblFanPerf;

        private readonly TextBlock _icoHomeBright, _txtHomeBright;
        private readonly Slider _sldHomeBright;
        private readonly DispatcherTimer _brightDebounce;
        private bool _brightSuppress;
        private bool _brightDragging;
        private DateTime _brightHoldUntilUtc = DateTime.MinValue;

        private readonly TextBlock _lblHomeAudTitle;
        private readonly Border _homeAudTrackBorder, _homeAudPill;
        private readonly Grid _homeAudTrack;
        private readonly TranslateTransform _homeAudPillTx;
        private readonly Button _btnAudSmart, _btnAudComm, _btnAudMusic, _btnAudPure;
        private readonly TextBlock _lblAudSmart, _lblAudComm, _lblAudMusic, _lblAudPure;

        private readonly Button _btnQuickMic, _btnQuickAwake, _btnQuickHz;
        private readonly TextBlock _icoQuickMic, _lblQuickMic, _txtQuickMic;
        private readonly TextBlock _icoQuickAwake, _lblQuickAwake, _txtQuickAwake;
        private readonly TextBlock _icoQuickHz, _txtQuickHz;

        private readonly Canvas _turboSweepCanvas;
        private readonly Border _turboSweepBar, _perfPill;
        private readonly SolidColorBrush _perfPillBrush = new SolidColorBrush();
        private readonly SolidColorBrush _modeDotBrush = new SolidColorBrush();
        private readonly TranslateTransform _turboSweepTx, _perfPillTx;
        private readonly Ellipse _modePulseDot, _modePulseRing;
        private readonly ScaleTransform _modePulseRingSc;
        private readonly Grid _perfTrackGrid;
        private readonly Button _btnPerfEco, _btnPerfBal, _btnPerfTurbo;
        private readonly TextBlock _icoPerfEco, _icoPerfBal, _icoPerfTurbo;
        private readonly TextBlock _lblPerfEco, _lblPerfBal, _lblPerfTurbo, _txtPerfMeta;

        private int _lastPerfIdx = -1;
        private int _lastAudIdx = -1;
        private int _lastFanIdx = -1;
        private int _activeAnimMode = -1;
        private bool _turboAnimRunning;

        public bool HasMiddleCard
        {
            get { return _cardScreenAudio != null && _cardScreenAudio.Visibility == Visibility.Visible; }
        }

        internal static string FormatShortGpuName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "GPU";
            string s = raw.Trim();
            string[] prefixes = new string[] { "NVIDIA GeForce ", "AMD Radeon ", "GeForce ", "NVIDIA " };
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (s.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase))
                {
                    s = s.Substring(prefixes[i].Length).Trim();
                    break;
                }
            }
            return string.IsNullOrEmpty(s) ? "GPU" : s;
        }

        public bool IsBrightnessBusy
        {
            get
            {
                return _brightDragging
                    || _sldHomeBright.IsMouseCaptureWithin
                    || _brightDebounce.IsEnabled
                    || DateTime.UtcNow < _brightHoldUntilUtc;
            }
        }

        public HomePageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("HomePage.xaml");

            _txtPowerKind     = (TextBlock)Root.FindName("TxtPowerKind");
            _txtPowerVal      = (TextBlock)Root.FindName("TxtPowerVal");
            _powerSparkCanvas = (Canvas)Root.FindName("PowerSparkCanvas");
            _txtLiveTemp      = (TextBlock)Root.FindName("TxtLiveTemp");
            _txtLiveFreq      = (TextBlock)Root.FindName("TxtLiveFreq");
            _txtLiveFan       = (TextBlock)Root.FindName("TxtLiveFan");
            _txtLiveBatPct     = (TextBlock)Root.FindName("TxtLiveBatPct");
            _icoLiveBatChg     = (TextBlock)Root.FindName("IcoLiveBatChg");
            _lblBatMetricTitle = (TextBlock)Root.FindName("LblBatMetricTitle");
            _batMetricCol      = (StackPanel)Root.FindName("BatMetricCol");

            _cardScreenAudio = (Border)Root.FindName("CardScreenAudio");
            _rowHomeBright   = (Grid)Root.FindName("RowHomeBright");
            _divBrightAudio  = (Border)Root.FindName("DivBrightAudio");
            _divMiddleSlot2  = (Border)Root.FindName("DivMiddleSlot2");
            _blockHomeGpu    = (Grid)Root.FindName("BlockHomeGpu");
            _blockHomeFan    = (StackPanel)Root.FindName("BlockHomeFan");
            _blockHomeAudio  = (StackPanel)Root.FindName("BlockHomeAudio");
            _colHzSpacer     = (ColumnDefinition)Root.FindName("ColHzSpacer");
            _colHzTile       = (ColumnDefinition)Root.FindName("ColHzTile");

            _txtHomeGpuName  = (TextBlock)Root.FindName("TxtHomeGpuName");
            _txtHomeGpuTemp  = (TextBlock)Root.FindName("TxtHomeGpuTemp");
            _txtHomeGpuPower = (TextBlock)Root.FindName("TxtHomeGpuPower");
            _txtHomeGpuLoad  = (TextBlock)Root.FindName("TxtHomeGpuLoad");
            _txtHomeGpuVram  = (TextBlock)Root.FindName("TxtHomeGpuVram");
            _blockHomeGpu.MouseLeftButtonUp += delegate
            {
                _win.NavigateTo(PanelPage.Monitor);
                _win.SelectMonitorTab(0);
            };

            _txtHomeFanMeta    = (TextBlock)Root.FindName("TxtHomeFanMeta");
            _rowHomeFanMini    = (Border)Root.FindName("RowHomeFanMini");
            _homeFanMiniCanvas = (Canvas)Root.FindName("HomeFanMiniCanvas");
            _homeFanTrack      = (Grid)Root.FindName("HomeFanTrack");
            _homeFanPill       = (Border)Root.FindName("HomeFanPill");
            _homeFanPillTx     = (TranslateTransform)Root.FindName("HomeFanPillTx");
            _btnFanSilent      = (Button)Root.FindName("BtnHomeFanSilent");
            _btnFanNormal      = (Button)Root.FindName("BtnHomeFanNormal");
            _btnFanPerf        = (Button)Root.FindName("BtnHomeFanPerf");
            _lblFanSilent      = (TextBlock)Root.FindName("LblHomeFanSilent");
            _lblFanNormal      = (TextBlock)Root.FindName("LblHomeFanNormal");
            _lblFanPerf        = (TextBlock)Root.FindName("LblHomeFanPerf");

            _homeFanTrack.SizeChanged += delegate
            {
                if (_lastFanIdx >= 0) PanelWindow.MoveSegmentedPill(_homeFanTrack, _homeFanPillTx, 3, _lastFanIdx, false, 300.0);
            };
            _btnFanSilent.Click += delegate { _host.SetFanPresetAsync(FanPreset.Silent); };
            _btnFanNormal.Click += delegate { _host.SetFanPresetAsync(FanPreset.Normal); };
            _btnFanPerf.Click   += delegate { _host.SetFanPresetAsync(FanPreset.Performance); };

            _icoHomeBright = (TextBlock)Root.FindName("IcoHomeBright");
            _sldHomeBright = (Slider)Root.FindName("SldHomeBright");
            _txtHomeBright = (TextBlock)Root.FindName("TxtHomeBright");

            _brightDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _brightDebounce.Tick += delegate
            {
                _brightDebounce.Stop();
                _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
                _host.SetBrightnessAsync((int)_sldHomeBright.Value);
            };
            _sldHomeBright.PreviewMouseLeftButtonDown += delegate { _brightDragging = true; };
            _sldHomeBright.PreviewMouseLeftButtonUp   += delegate { _brightDragging = false; };
            _sldHomeBright.LostMouseCapture           += delegate { _brightDragging = false; };
            _sldHomeBright.ValueChanged += delegate
            {
                int v = (int)_sldHomeBright.Value;
                _txtHomeBright.Text = v + "%";
                if (!_brightSuppress)
                {
                    _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
                    _brightDebounce.Stop();
                    _brightDebounce.Start();
                }
            };

            _lblHomeAudTitle    = (TextBlock)Root.FindName("LblHomeAudTitle");
            _homeAudTrackBorder = (Border)Root.FindName("HomeAudTrackBorder");
            _homeAudTrack       = (Grid)Root.FindName("HomeAudTrack");
            _homeAudPill        = (Border)Root.FindName("HomeAudPill");
            _homeAudPillTx      = (TranslateTransform)Root.FindName("HomeAudPillTx");
            _btnAudSmart        = (Button)Root.FindName("BtnHomeAudSmart");
            _btnAudComm         = (Button)Root.FindName("BtnHomeAudComm");
            _btnAudMusic        = (Button)Root.FindName("BtnHomeAudMusic");
            _btnAudPure         = (Button)Root.FindName("BtnHomeAudPure");
            _lblAudSmart        = (TextBlock)Root.FindName("LblHomeAudSmart");
            _lblAudComm         = (TextBlock)Root.FindName("LblHomeAudComm");
            _lblAudMusic        = (TextBlock)Root.FindName("LblHomeAudMusic");
            _lblAudPure         = (TextBlock)Root.FindName("LblHomeAudPure");

            _homeAudTrack.SizeChanged += delegate
            {
                if (_lastAudIdx >= 0) PanelWindow.MoveSegmentedPill(_homeAudTrack, _homeAudPillTx, 4, _lastAudIdx, false, 300.0);
            };
            _btnAudSmart.Click += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Smart); };
            _btnAudComm.Click  += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Communication); };
            _btnAudMusic.Click += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Music); };
            _btnAudPure.Click  += delegate { _host.SetAudioModeAsync(NahimicAudioMode.PureOff); };

            _btnQuickMic   = (Button)Root.FindName("BtnQuickMic");
            _btnQuickAwake = (Button)Root.FindName("BtnQuickAwake");
            _btnQuickHz    = (Button)Root.FindName("BtnQuickHz");

            _icoQuickMic   = (TextBlock)Root.FindName("IcoQuickMic");
            _lblQuickMic   = (TextBlock)Root.FindName("LblQuickMic");
            _txtQuickMic   = (TextBlock)Root.FindName("TxtQuickMic");
            _icoQuickAwake = (TextBlock)Root.FindName("IcoQuickAwake");
            _lblQuickAwake = (TextBlock)Root.FindName("LblQuickAwake");
            _txtQuickAwake = (TextBlock)Root.FindName("TxtQuickAwake");
            _icoQuickHz    = (TextBlock)Root.FindName("IcoQuickHz");
            _txtQuickHz    = (TextBlock)Root.FindName("TxtQuickHz");

            _btnQuickMic.Click   += delegate { _host.ToggleMicMuteAsync(); };
            _btnQuickAwake.Click += delegate { _host.ToggleKeepAwake(); };
            _btnQuickHz.Click    += delegate { _host.ToggleRefreshRateAsync(); };

            _turboSweepCanvas = (Canvas)Root.FindName("TurboSweepCanvas");
            _turboSweepBar    = (Border)Root.FindName("TurboSweepBar");
            _turboSweepTx     = (TranslateTransform)Root.FindName("TurboSweepTx");
            _modePulseDot     = (Ellipse)Root.FindName("ModePulseDot");
            _modePulseRing    = (Ellipse)Root.FindName("ModePulseRing");
            _modePulseRingSc  = (ScaleTransform)Root.FindName("ModePulseRingSc");
            _modePulseDot.Fill  = _modeDotBrush;
            _modePulseRing.Fill = _modeDotBrush;
            _perfTrackGrid    = (Grid)Root.FindName("PerfTrackGrid");
            _perfPill         = (Border)Root.FindName("PerfPill");
            _perfPill.Background = _perfPillBrush;
            _perfPillTx       = (TranslateTransform)Root.FindName("PerfPillTx");
            _btnPerfEco       = (Button)Root.FindName("BtnPerfEco");
            _btnPerfBal       = (Button)Root.FindName("BtnPerfBal");
            _btnPerfTurbo     = (Button)Root.FindName("BtnPerfTurbo");
            _icoPerfEco       = (TextBlock)Root.FindName("IcoPerfEco");
            _icoPerfBal       = (TextBlock)Root.FindName("IcoPerfBal");
            _icoPerfTurbo     = (TextBlock)Root.FindName("IcoPerfTurbo");
            _lblPerfEco       = (TextBlock)Root.FindName("LblPerfEco");
            _lblPerfBal       = (TextBlock)Root.FindName("LblPerfBal");
            _lblPerfTurbo     = (TextBlock)Root.FindName("LblPerfTurbo");
            _txtPerfMeta      = (TextBlock)Root.FindName("TxtPerfMeta");

            _perfTrackGrid.SizeChanged += delegate
            {
                if (_lastPerfIdx >= 0) PanelWindow.MoveSegmentedPill(_perfTrackGrid, _perfPillTx, 3, _lastPerfIdx, false, 300.0);
            };

            _btnPerfEco.Click   += delegate { _host.SetPerfTierAsync(PerfTier.QuietMeeting); };
            _btnPerfBal.Click   += delegate { _host.SetPerfTierAsync(PerfTier.BalancedOffice); };
            _btnPerfTurbo.Click += delegate { _host.SetPerfTierAsync(PerfTier.FullBoost); };

            KeyEventHandler perfKeys = delegate(object s, KeyEventArgs e)
            {
                if (e.Key == Key.Left || e.Key == Key.Right)
                {
                    int cur = (int)_host.CurrentPerfTier;
                    int next = (e.Key == Key.Right) ? Math.Min(2, cur + 1) : Math.Max(0, cur - 1);
                    if (next != cur) _host.SetPerfTierAsync((PerfTier)next);
                    e.Handled = true;
                }
            };
            _btnPerfEco.PreviewKeyDown += perfKeys;
            _btnPerfBal.PreviewKeyDown += perfKeys;
            _btnPerfTurbo.PreviewKeyDown += perfKeys;
        }

        public void RefreshThemeBrushes()
        {
            if (_turboSweepBar == null) return;
            _activeAnimMode = -1;
            Color c = ((int)_host.CurrentPerfTier == 2) ? (Color)_win.Resources["TurboColor"] : (Color)_win.Resources["AccentColor"];
            byte a = ((int)_host.CurrentPerfTier == 2) ? (byte)0xE6 : (byte)0x70;
            RefreshSweepBrush(c, a);
        }

        public static string FormatAcIdleChargeStatus(HubState s, int pct)
        {
            if (pct >= 99 || (s.HasChargeLimit && s.ChargeLimit.Upper == 100 && pct >= 98))
                return "已充满";
            if ((s.ChargeMode == ChargeControlMode.Adaptive && s.InWorkWindow)
                || s.ChargeMode == ChargeControlMode.Protect70
                || s.ChargeMode == ChargeControlMode.Custom)
                return "已暂停充电";
            return "使用电源";
        }

        public void Render(HubState s)
        {
            HardwareTelemetry t = s.Telemetry;
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            Brush muted = (Brush)_win.Resources["TextMuted"];

            bool hasBat  = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            bool hasAud  = s.Capabilities.HasFlag(DeviceCapabilities.HasAudioProfiles);
            bool hasDdc  = s.Capabilities.HasFlag(DeviceCapabilities.HasDdcBrightness);
            bool hasHz   = s.Capabilities.HasFlag(DeviceCapabilities.HasSwitchableRefreshRate);
            bool hasDgpu = s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu) && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
            bool hasFan  = s.Capabilities.HasFlag(DeviceCapabilities.HasFanControl);

            // 1. 顶部紧凑实时状态卡
            bool showSys = hasBat && !t.OnAc && t.SystemWatts > 0.2;
            double mainW = showSys ? t.SystemWatts : t.CpuPackageWatts;
            _txtPowerKind.Text = showSys ? "整机功耗" : "CPU 功耗";
            _txtPowerVal.Text  = (mainW > 0.05) ? string.Format("{0:F1}", mainW) : "--";

            int pIdx = (int)s.PerfTier;
            Color tierColor = (pIdx == 0) ? (Color)_win.Resources["EcoColor"]
                            : (pIdx == 2) ? (Color)_win.Resources["TurboColor"]
                                          : (Color)_win.Resources["AccentColor"];
            double strokeW = (pIdx == 0) ? 1.35 : (pIdx == 2 ? 1.9 : 1.6);
            Charts.DrawSparkline(_powerSparkCanvas, s.PowerHist, tierColor, 0, 8.5, true, 204, 42, null, null, strokeW, pIdx);

            _txtLiveTemp.Text = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtLiveTemp.Foreground = (t.CpuTempC >= 90) ? (Brush)_win.Resources["TurboBrush"]
                                    : (t.CpuTempC >= 75) ? (Brush)_win.Resources["WarnBrush"] : pri;
            _txtLiveFreq.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";

            int fanMax = Math.Max(t.Fan0Rpm, t.Fan1Rpm);
            if (s.Fans != null && s.Fans.Count > 0)
            {
                int listMax = -1;
                for (int i = 0; i < s.Fans.Count; i++)
                {
                    if (s.Fans[i] != null && s.Fans[i].Rpm > listMax) listMax = s.Fans[i].Rpm;
                }
                if (listMax >= 0) fanMax = listMax;
            }
            _txtLiveFan.Text = (fanMax < 0) ? "--" : (fanMax == 0 ? "停转" : fanMax.ToString());

            // 电量列（无电池设备动态切换为内存占比）
            if (hasBat)
            {
                _lblBatMetricTitle.Text = "电量";
                int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
                _txtLiveBatPct.Text = (pct >= 0) ? (pct + "%") : "--";
                string flowText;
                if (t.FlowKind == PowerFlowKind.AcCharging)
                {
                    _txtLiveBatPct.Foreground = (Brush)_win.Resources["ChargeBrush"];
                    _icoLiveBatChg.Visibility = Visibility.Visible;
                    flowText = (t.PowerWatts > 0.3) ? string.Format("充电 {0:F1} W", Math.Abs(t.PowerWatts)) : "充电中";
                }
                else if (t.OnAc)
                {
                    _txtLiveBatPct.Foreground = pri;
                    _icoLiveBatChg.Visibility = Visibility.Collapsed;
                    flowText = FormatAcIdleChargeStatus(s, pct);
                }
                else
                {
                    _txtLiveBatPct.Foreground = (pct > 0 && pct <= 20) ? (Brush)_win.Resources["WarnBrush"] : pri;
                    _icoLiveBatChg.Visibility = Visibility.Collapsed;
                    flowText = (Math.Abs(t.PowerWatts) > 0.3) ? string.Format("放电 {0:F1} W", Math.Abs(t.PowerWatts)) : "使用电池";
                }
                string limText = s.HasChargeLimit
                    ? ((s.ChargeLimit.Upper == 100 && s.ChargeLimit.Lower == 0) ? "上限 100%" : string.Format("上限 {0}–{1}%", s.ChargeLimit.Lower, s.ChargeLimit.Upper))
                    : "充电上限未同步";
                _batMetricCol.ToolTip = flowText + " · " + limText;
            }
            else
            {
                _lblBatMetricTitle.Text = "内存";
                _txtLiveBatPct.Text = (t.RamTotalGb > 0.1) ? (t.RamLoadPct + "%") : "--";
                _txtLiveBatPct.Foreground = pri;
                _icoLiveBatChg.Visibility = Visibility.Collapsed;
                _batMetricCol.ToolTip = (t.RamTotalGb > 0.1)
                    ? string.Format("{0:F1} / {1:F1} GB", t.RamUsedGb, t.RamTotalGb)
                    : "内存信息不可用";
            }

            // 2. 中间自适应卡片：按设备能力互斥选择
            bool showBright = false;
            bool showAudio  = false;
            bool showGpu    = false;
            bool showFan    = false;
            bool showFanMini = false;

            if (hasBat)
            {
                showBright = true;
                showAudio  = hasAud;
            }
            else if (hasDgpu && hasFan)
            {
                showGpu = true;
                showFan = true;
            }
            else if (hasDdc && hasFan)
            {
                showBright = true;
                showFan    = true;
            }
            else if (hasFan)
            {
                showFan     = true;
                showFanMini = true;
            }
            else if (hasDdc)
            {
                showBright = true;
            }
            else if (hasDgpu)
            {
                showGpu = true;
            }

            _rowHomeBright.Visibility   = showBright ? Visibility.Visible : Visibility.Collapsed;
            _blockHomeGpu.Visibility    = showGpu ? Visibility.Visible : Visibility.Collapsed;
            _blockHomeAudio.Visibility  = showAudio ? Visibility.Visible : Visibility.Collapsed;
            _blockHomeFan.Visibility    = showFan ? Visibility.Visible : Visibility.Collapsed;
            _rowHomeFanMini.Visibility  = showFanMini ? Visibility.Visible : Visibility.Collapsed;
            _divBrightAudio.Visibility  = (showBright && showAudio) ? Visibility.Visible : Visibility.Collapsed;
            _divMiddleSlot2.Visibility  = ((showGpu || showBright) && showFan) ? Visibility.Visible : Visibility.Collapsed;
            _cardScreenAudio.Visibility = (showBright || showAudio || showGpu || showFan) ? Visibility.Visible : Visibility.Collapsed;

            if (showGpu && s.PrimaryGpu != null)
            {
                GpuSample g = s.PrimaryGpu;
                _txtHomeGpuName.Text = FormatShortGpuName(g.Name);
                _txtHomeGpuTemp.Text = (g.TempC > 0) ? (g.TempC + " ℃") : "--";
                _txtHomeGpuTemp.Foreground = (g.TempC >= 82) ? (Brush)_win.Resources["TurboBrush"]
                                           : (g.TempC >= 72) ? (Brush)_win.Resources["WarnBrush"] : pri;
                _txtHomeGpuPower.Text = (g.PowerWatts >= 0.5) ? string.Format("{0:F0} W", g.PowerWatts) : "--";
                _txtHomeGpuLoad.Text = g.Load3dPct + "%";
                if (g.VramTotalMb > 0)
                    _txtHomeGpuVram.Text = string.Format("{0:F1}/{1:F0} GB", g.VramUsedMb / 1024.0, g.VramTotalMb / 1024.0);
                else if (g.VramUsedMb > 0)
                    _txtHomeGpuVram.Text = string.Format("{0:F1} GB", g.VramUsedMb / 1024.0);
                else
                    _txtHomeGpuVram.Text = "--";
            }

            if (showFan)
            {
                int fanIdx = (s.FanPreset == FanPreset.Silent) ? 0
                           : (s.FanPreset == FanPreset.Performance) ? 2 : 1;
                bool animFan = (_lastFanIdx >= 0 && _lastFanIdx != fanIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_homeFanTrack, _homeFanPillTx, 3, fanIdx, animFan, 300.0);
                _lastFanIdx = fanIdx;
                SetSegText(_lblFanSilent, fanIdx == 0, pri, sec);
                SetSegText(_lblFanNormal, fanIdx == 1, pri, sec);
                SetSegText(_lblFanPerf,   fanIdx == 2, pri, sec);

                _txtHomeFanMeta.Text = FormatFanSummaryText(s);
                if (showFanMini)
                {
                    DrawMiniFanCurve(s.FanPreset, (Color)_win.Resources["AccentColor"]);
                }
            }

            if (showBright)
            {
                if (hasBat)
                {
                    bool hasInternal = s.Display.HasInternalPanel;
                    bool canBright = hasInternal && s.BrightnessPct >= 0 && s.BrightnessPct <= 100;
                    _sldHomeBright.IsEnabled = canBright;
                    _icoHomeBright.Foreground = canBright ? sec : muted;
                    if (!hasInternal)
                    {
                        _txtHomeBright.Text = "外接显示器";
                        _txtHomeBright.FontSize = 11;
                        _txtHomeBright.FontWeight = FontWeights.Normal;
                        _txtHomeBright.Foreground = muted;
                    }
                    else if (!canBright)
                    {
                        _txtHomeBright.Text = "--";
                        _txtHomeBright.FontSize = 12;
                        _txtHomeBright.FontWeight = FontWeights.SemiBold;
                        _txtHomeBright.Foreground = muted;
                    }
                    else
                    {
                        _txtHomeBright.FontSize = 12;
                        _txtHomeBright.FontWeight = FontWeights.SemiBold;
                        _txtHomeBright.Foreground = pri;
                        if (!IsBrightnessBusy)
                        {
                            _brightSuppress = true;
                            _sldHomeBright.Value = s.BrightnessPct;
                            _txtHomeBright.Text  = s.BrightnessPct + "%";
                            _brightSuppress = false;
                        }
                    }
                }
                else
                {
                    bool canBright = s.BrightnessPct >= 0 && s.BrightnessPct <= 100;
                    _sldHomeBright.IsEnabled = canBright;
                    _icoHomeBright.Foreground = canBright ? sec : muted;
                    if (!canBright)
                    {
                        _txtHomeBright.Text = "--";
                        _txtHomeBright.FontSize = 12;
                        _txtHomeBright.FontWeight = FontWeights.SemiBold;
                        _txtHomeBright.Foreground = muted;
                    }
                    else
                    {
                        _txtHomeBright.FontSize = 12;
                        _txtHomeBright.FontWeight = FontWeights.SemiBold;
                        _txtHomeBright.Foreground = pri;
                        if (!IsBrightnessBusy)
                        {
                            _brightSuppress = true;
                            _sldHomeBright.Value = s.BrightnessPct;
                            _txtHomeBright.Text  = s.BrightnessPct + "%";
                            _brightSuppress = false;
                        }
                    }
                }
            }

            // 屏幕音效卡 — 音效 4 段直选
            if (showAudio)
            {
                bool audOk = s.AudioMode != NahimicAudioMode.Unavailable;
                _lblHomeAudTitle.Foreground = audOk ? sec : muted;
                _homeAudTrackBorder.Opacity = audOk ? 1.0 : 0.45;
                _btnAudSmart.IsEnabled = audOk;
                _btnAudComm.IsEnabled  = audOk;
                _btnAudMusic.IsEnabled = audOk;
                _btnAudPure.IsEnabled  = audOk;
                _homeAudPill.Visibility = audOk ? Visibility.Visible : Visibility.Collapsed;

                int audIdx = (s.AudioMode == NahimicAudioMode.Communication) ? 1
                           : (s.AudioMode == NahimicAudioMode.Music)         ? 2
                           : (s.AudioMode == NahimicAudioMode.PureOff)       ? 3 : 0;
                if (audOk)
                {
                    bool animAud = (_lastAudIdx >= 0 && _lastAudIdx != audIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                    PanelWindow.MoveSegmentedPill(_homeAudTrack, _homeAudPillTx, 4, audIdx, animAud, 300.0);
                    _lastAudIdx = audIdx;
                }
                SetSegText(_lblAudSmart, audOk && audIdx == 0, pri, sec);
                SetSegText(_lblAudComm,  audOk && audIdx == 1, pri, sec);
                SetSegText(_lblAudMusic, audOk && audIdx == 2, pri, sec);
                SetSegText(_lblAudPure,  audOk && audIdx == 3, pri, sec);
            }

            // 3. 3 列快捷磁贴
            // 麦克风：静音态为哑光暖琥珀实底无框 + WarnBrush 图标与主文字
            _icoQuickMic.Text = s.MicMuted ? "\uEC54" : "\uE720";
            _txtQuickMic.Text = s.MicMuted ? "已静音" : "正常";
            if (s.MicMuted)
            {
                _btnQuickMic.Background  = (Brush)_win.Resources["TileWarnBg"];
                _btnQuickMic.BorderBrush = Brushes.Transparent;
                _icoQuickMic.Foreground  = (Brush)_win.Resources["WarnBrush"];
                _lblQuickMic.Foreground  = sec;
                _txtQuickMic.Foreground  = (Brush)_win.Resources["WarnBrush"];
            }
            else
            {
                _btnQuickMic.Background  = (Brush)_win.Resources["CardBg"];
                _btnQuickMic.BorderBrush = (Brush)_win.Resources["CardRim"];
                _icoQuickMic.Foreground  = pri;
                _lblQuickMic.Foreground  = sec;
                _txtQuickMic.Foreground  = pri;
            }

            // 保持亮屏：开启态为纯实心 AccentBrush 无框 + TextOnAccent
            _txtQuickAwake.Text = s.KeepAwakeOn ? "已开启" : "关闭";
            if (s.KeepAwakeOn)
            {
                Brush onAcc = (Brush)_win.Resources["TextOnAccent"];
                _btnQuickAwake.Background  = (Brush)_win.Resources["AccentBrush"];
                _btnQuickAwake.BorderBrush = Brushes.Transparent;
                _icoQuickAwake.Foreground  = onAcc;
                _lblQuickAwake.Foreground  = onAcc;
                _lblQuickAwake.Opacity     = 0.82;
                _txtQuickAwake.Foreground  = onAcc;
            }
            else
            {
                _btnQuickAwake.Background  = (Brush)_win.Resources["CardBg"];
                _btnQuickAwake.BorderBrush = (Brush)_win.Resources["CardRim"];
                _icoQuickAwake.Foreground  = pri;
                _lblQuickAwake.Foreground  = sec;
                _lblQuickAwake.Opacity     = 1.0;
                _txtQuickAwake.Foreground  = pri;
            }

            // 刷新率：永远保持中性面；无电池设备且不支持切换时折叠为 2 等分
            if (!hasBat)
            {
                if (!hasHz)
                {
                    _btnQuickHz.Visibility = Visibility.Collapsed;
                    _colHzSpacer.Width = new GridLength(0);
                    _colHzTile.Width = new GridLength(0);
                }
                else
                {
                    _btnQuickHz.Visibility = Visibility.Visible;
                    _colHzSpacer.Width = new GridLength(8);
                    _colHzTile.Width = new GridLength(1, GridUnitType.Star);
                    _btnQuickHz.IsEnabled   = true;
                    _btnQuickHz.Background  = (Brush)_win.Resources["CardBg"];
                    _btnQuickHz.BorderBrush = (Brush)_win.Resources["CardRim"];
                    _icoQuickHz.Foreground  = pri;
                    _txtQuickHz.Foreground  = pri;
                    int extHz = s.Display.HasInternalPanel ? s.Display.CurrentHz : s.Display.PrimaryExternalHz;
                    _txtQuickHz.Text = (extHz > 0) ? (extHz + " Hz") : "--";
                }
            }
            else
            {
                _btnQuickHz.Visibility = Visibility.Visible;
                _colHzSpacer.Width = new GridLength(8);
                _colHzTile.Width = new GridLength(1, GridUnitType.Star);
                bool canHz = s.Display.HasInternalPanel && !s.Display.IsCloned && s.Display.MaxHz > s.Display.MinHz;
                _btnQuickHz.IsEnabled   = canHz;
                _btnQuickHz.Background  = (Brush)_win.Resources["CardBg"];
                _btnQuickHz.BorderBrush = (Brush)_win.Resources["CardRim"];
                _icoQuickHz.Foreground  = pri;
                _txtQuickHz.Foreground  = pri;
                _txtQuickHz.Text = !s.Display.HasInternalPanel ? "外接屏"
                                 : s.Display.IsCloned          ? "复制模式"
                                 : (s.Display.CurrentHz > 0 ? (s.Display.CurrentHz + " Hz") : "--");
            }

            // 4. 性能模式主角卡（无红边框）
            _btnPerfBal.IsEnabled   = !s.LowBatteryLocked;
            _btnPerfTurbo.IsEnabled = !s.LowBatteryLocked;

            if (s.LowBatteryLocked)
            {
                _txtPerfMeta.Text       = "低电量保护";
                _txtPerfMeta.Foreground = (Brush)_win.Resources["WarnBrush"];
                _txtPerfMeta.FontWeight = FontWeights.SemiBold;
            }
            else if (s.Smu != null && s.Smu.Ok)
            {
                _txtPerfMeta.Text = (s.TuningPreset == TuningPreset.Custom)
                    ? string.Format("自定义 {0:F0}W", s.Smu.StapmLimit)
                    : string.Format("{0:F0}W · {1:F0}℃", s.Smu.StapmLimit, s.Smu.TctlTemp);
                _txtPerfMeta.Foreground = sec;
                _txtPerfMeta.FontWeight = FontWeights.Normal;
            }
            else
            {
                _txtPerfMeta.Text = (s.MaxFreqMhz > 0)
                    ? string.Format("{0:F1} GHz", s.MaxFreqMhz / 1000.0)
                    : "无限制";
                _txtPerfMeta.Foreground = sec;
                _txtPerfMeta.FontWeight = FontWeights.Normal;
            }

            bool animatePerf = (_lastPerfIdx >= 0 && _lastPerfIdx != pIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
            FluentAnim.AnimateBrushColor(_perfPillBrush, tierColor, 240, animatePerf);
            FluentAnim.AnimateBrushColor(_modeDotBrush, tierColor, 240, animatePerf);
            PanelWindow.MoveSegmentedPill(_perfTrackGrid, _perfPillTx, 3, pIdx, animatePerf, 300.0);
            _lastPerfIdx = pIdx;

            Brush activeInk = (pIdx == 1) ? (Brush)_win.Resources["TextOnAccent"] : (Brush)_win.Resources["TextOnSemantic"];
            SetSegText(_lblPerfEco,   pIdx == 0, activeInk, sec);
            SetSegText(_lblPerfBal,   pIdx == 1, activeInk, sec);
            SetSegText(_lblPerfTurbo, pIdx == 2, activeInk, sec);
            _icoPerfEco.Foreground   = (pIdx == 0) ? activeInk : sec;
            _icoPerfBal.Foreground   = (pIdx == 1) ? activeInk : sec;
            _icoPerfTurbo.Foreground = (pIdx == 2) ? activeInk : sec;

            UpdateModeAtmosphere(pIdx);
        }

        private void UpdateModeAtmosphere(int pIdx)
        {
            if (!_win.IsVisible || !PanelWindow.AnimationsAllowed)
            {
                StopAnimations();
                return;
            }

            if (_activeAnimMode == pIdx && _turboAnimRunning) return;
            _activeAnimMode = pIdx;
            _turboAnimRunning = true;

            // 状态点呼吸/声呐脉冲：省电(3.4s 舒缓静息) / 平衡(2.1s 智能节律) / 高能(1.1s 疾速声呐)
            double durMs = (pIdx == 0) ? 3400 : (pIdx == 2 ? 1100 : 2100);
            double maxScale = (pIdx == 0) ? 1.55 : (pIdx == 2 ? 2.15 : 1.75);
            double peakOp = (pIdx == 0) ? 0.36 : (pIdx == 2 ? 0.62 : 0.44);

            DoubleAnimation ringScX = new DoubleAnimation(0.75, maxScale, TimeSpan.FromMilliseconds(durMs))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            DoubleAnimation ringScY = new DoubleAnimation(0.75, maxScale, TimeSpan.FromMilliseconds(durMs))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            DoubleAnimation ringOp = new DoubleAnimation(peakOp, 0.0, TimeSpan.FromMilliseconds(durMs))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            _modePulseRingSc.BeginAnimation(ScaleTransform.ScaleXProperty, ringScX);
            _modePulseRingSc.BeginAnimation(ScaleTransform.ScaleYProperty, ringScY);
            _modePulseRing.BeginAnimation(UIElement.OpacityProperty, ringOp);

            // 顶边流光扫描：高能红色疾速掠过 / 平衡极轻缓扫 / 省电静谧隐藏
            if (pIdx == 2)
            {
                RefreshSweepBrush((Color)_win.Resources["TurboColor"], 0xE6);
                _turboSweepCanvas.Visibility = Visibility.Visible;
                DoubleAnimationUsingKeyFrames anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                anim.KeyFrames.Add(new LinearDoubleKeyFrame(-92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(340, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1250)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
                anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2400))));
                _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else if (pIdx == 1)
            {
                RefreshSweepBrush((Color)_win.Resources["AccentColor"], 0x70);
                _turboSweepCanvas.Visibility = Visibility.Visible;
                DoubleAnimationUsingKeyFrames anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                anim.KeyFrames.Add(new LinearDoubleKeyFrame(-92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
                anim.KeyFrames.Add(new EasingDoubleKeyFrame(340, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2400)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
                anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(4600))));
                _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else
            {
                _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, null);
                _turboSweepTx.X = -92;
                _turboSweepCanvas.Visibility = Visibility.Collapsed;
            }
        }

        private void RefreshSweepBrush(Color c, byte alpha)
        {
            if (_turboSweepBar == null) return;
            LinearGradientBrush lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 0.0));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, c.R, c.G, c.B), 0.5));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 1.0));
            _turboSweepBar.Background = lg;
        }

        public void StopAnimations()
        {
            _activeAnimMode = -1;
            if (_turboAnimRunning)
            {
                _turboAnimRunning = false;
                _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, null);
                _turboSweepTx.X = -92;
                _modePulseRingSc.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                _modePulseRingSc.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                _modePulseRing.BeginAnimation(UIElement.OpacityProperty, null);
                _modePulseRingSc.ScaleX = 1.0;
                _modePulseRingSc.ScaleY = 1.0;
                _modePulseRing.Opacity = 0.25;
            }
            _turboSweepCanvas.Visibility = Visibility.Collapsed;
        }

        private static string FormatFanSummaryText(HubState s)
        {
            if (s.Fans != null && s.Fans.Count > 0)
            {
                string first = "";
                string second = "";
                int count = 0;
                for (int i = 0; i < s.Fans.Count; i++)
                {
                    FanChannelSample f = s.Fans[i];
                    if (f == null || f.Rpm < 0) continue;
                    if (count == 0) first = f.Rpm.ToString();
                    else if (count == 1) second = f.Rpm.ToString();
                    count++;
                    if (count >= 2) break;
                }
                if (count >= 2) return first + " · " + second + " RPM";
                if (count == 1) return first + " RPM";
            }
            return FanCurveEngine.FormatFanPresetName(s.FanPreset);
        }

        private void DrawMiniFanCurve(FanPreset preset, Color strokeColor)
        {
            if (_homeFanMiniCanvas == null) return;
            _homeFanMiniCanvas.Children.Clear();
            double w = _homeFanMiniCanvas.ActualWidth > 20 ? _homeFanMiniCanvas.ActualWidth : 300.0;
            double h = _homeFanMiniCanvas.ActualHeight > 10 ? _homeFanMiniCanvas.ActualHeight : 28.0;
            System.Collections.Generic.List<FanCurvePoint> pts = FanCurveEngine.GetDefaultCurve(preset, "Cpu");
            if (pts == null || pts.Count < 2) return;

            double minT = 30.0;
            double maxT = 100.0;
            PointCollection linePts = new PointCollection();
            PointCollection areaPts = new PointCollection();
            double firstX = 0;
            double lastX = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                FanCurvePoint pt = pts[i];
                double x = 6.0 + Math.Max(0.0, Math.Min(1.0, (pt.TempC - minT) / (maxT - minT))) * (w - 12.0);
                double y = (h - 4.0) - Math.Max(0.0, Math.Min(1.0, pt.DutyPct / 100.0)) * (h - 8.0);
                if (i == 0)
                {
                    firstX = x;
                    areaPts.Add(new Point(firstX, h));
                }
                Point p = new Point(x, y);
                linePts.Add(p);
                areaPts.Add(p);
                lastX = x;
            }
            areaPts.Add(new Point(lastX, h));

            LinearGradientBrush fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(44, strokeColor.R, strokeColor.G, strokeColor.B), 0.0));
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, strokeColor.R, strokeColor.G, strokeColor.B), 1.0));
            _homeFanMiniCanvas.Children.Add(new Polygon { Points = areaPts, Fill = fill });
            _homeFanMiniCanvas.Children.Add(new Polyline
            {
                Points = linePts,
                Stroke = new SolidColorBrush(strokeColor),
                StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });
            for (int i = 0; i < linePts.Count; i++)
            {
                Ellipse dot = new Ellipse { Width = 3.5, Height = 3.5, Fill = new SolidColorBrush(strokeColor) };
                Canvas.SetLeft(dot, linePts[i].X - 1.75);
                Canvas.SetTop(dot, linePts[i].Y - 1.75);
                _homeFanMiniCanvas.Children.Add(dot);
            }
        }

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
