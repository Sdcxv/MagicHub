using System;
using System.Collections.Generic;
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

        // Hero Single View
        private readonly Grid _heroSingleView;
        private readonly TextBlock _txtPowerKind, _txtPowerVal, _txtLiveTemp, _txtLiveFreq, _lblCol3Title, _txtLiveFan;
        private readonly TextBlock _txtLiveBatPct, _icoLiveBatChg, _lblBatMetricTitle;
        private readonly StackPanel _batMetricCol;
        private readonly Canvas _powerSparkCanvas;

        // Hero Dual Core View (dGPU desktop)
        private readonly Grid _heroDualCoreView;
        private readonly TextBlock _txtDualTotalW, _txtDualCpuW, _txtDualCpuTemp, _txtDualCpuSub;
        private readonly TextBlock _txtDualGpuName, _txtDualGpuW, _txtDualGpuTemp, _txtDualGpuSub;
        private readonly TextBlock _txtDualVram, _txtDualRam, _lblDualThird, _txtDualThird;
        private readonly Canvas _dualPowerSparkCanvas;

        // Middle Adaptive Slots
        private readonly Border _cardScreenAudio, _cardDdcBright, _cardMiniEcFan;
        private readonly Grid _rowDesktopOverrideCards;
        private readonly ColumnDefinition _colOverrideFan, _colOverrideGap, _colOverrideGpu;
        private readonly Button _btnCycleFan, _btnCycleGpuProfile;
        private readonly TextBlock _txtOverrideFanRpm, _txtOverrideFanMode, _txtOverrideGpuProf;

        // Brightness (Laptop + Desktop DDC)
        private readonly TextBlock _icoHomeBright, _txtHomeBright, _txtDdcBright;
        private readonly Slider _sldHomeBright, _sldDdcBright;
        private readonly DispatcherTimer _brightDebounce;
        private bool _brightSuppress;
        private bool _brightDragging;
        private DateTime _brightHoldUntilUtc = DateTime.MinValue;

        // Audio (Laptop)
        private readonly Border _divBrightAudio;
        private readonly StackPanel _blockHomeAudio;
        private readonly TextBlock _lblHomeAudTitle;
        private readonly Border _homeAudTrackBorder, _homeAudPill;
        private readonly Grid _homeAudTrack;
        private readonly TranslateTransform _homeAudPillTx;
        private readonly Button _btnAudSmart, _btnAudComm, _btnAudMusic, _btnAudPure;
        private readonly TextBlock _lblAudSmart, _lblAudComm, _lblAudMusic, _lblAudPure;

        // Mini EC Fan (M600)
        private readonly Grid _miniFanTrack;
        private readonly Border _miniFanPill, _homeFanMiniBox;
        private readonly TranslateTransform _miniFanPillTx;
        private readonly Button _btnMiniFanSilent, _btnMiniFanNormal, _btnMiniFanPerf;
        private readonly TextBlock _lblMiniFanSilent, _lblMiniFanNormal, _lblMiniFanPerf;
        private readonly Canvas _homeFanMiniCanvas;

        // Quick Tiles
        private readonly ColumnDefinition _colMicTile, _colMicSpacer, _colHzSpacer, _colHzTile;
        private readonly Button _btnQuickMic, _btnQuickAwake, _btnQuickHz;
        private readonly TextBlock _icoQuickMic, _lblQuickMic, _txtQuickMic;
        private readonly StackPanel _awakeTileMulti;
        private readonly Grid _awakeTileSolo;
        private readonly TextBlock _icoQuickAwake, _lblQuickAwake, _txtQuickAwake;
        private readonly TextBlock _icoQuickAwakeSolo, _lblQuickAwakeSolo, _txtQuickAwakeSolo;
        private readonly TextBlock _icoQuickHz, _txtQuickHz;

        // Primary Mode Card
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
        private double _preferredHeight = 520.0;

        public double PreferredPanelHeight { get { return _preferredHeight; } }
        public bool HasMiddleCard
        {
            get
            {
                return (_cardScreenAudio != null && _cardScreenAudio.Visibility == Visibility.Visible)
                    || (_rowDesktopOverrideCards != null && _rowDesktopOverrideCards.Visibility == Visibility.Visible)
                    || (_cardDdcBright != null && _cardDdcBright.Visibility == Visibility.Visible)
                    || (_cardMiniEcFan != null && _cardMiniEcFan.Visibility == Visibility.Visible);
            }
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
                    || _sldDdcBright.IsMouseCaptureWithin
                    || _brightDebounce.IsEnabled
                    || DateTime.UtcNow < _brightHoldUntilUtc;
            }
        }

        public HomePageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("HomePage.xaml");

            _heroSingleView   = (Grid)Root.FindName("HeroSingleView");
            _txtPowerKind     = (TextBlock)Root.FindName("TxtPowerKind");
            _txtPowerVal      = (TextBlock)Root.FindName("TxtPowerVal");
            _powerSparkCanvas = (Canvas)Root.FindName("PowerSparkCanvas");
            _txtLiveTemp      = (TextBlock)Root.FindName("TxtLiveTemp");
            _txtLiveFreq      = (TextBlock)Root.FindName("TxtLiveFreq");
            _lblCol3Title     = (TextBlock)Root.FindName("LblCol3Title");
            _txtLiveFan       = (TextBlock)Root.FindName("TxtLiveFan");
            _txtLiveBatPct     = (TextBlock)Root.FindName("TxtLiveBatPct");
            _icoLiveBatChg     = (TextBlock)Root.FindName("IcoLiveBatChg");
            _lblBatMetricTitle = (TextBlock)Root.FindName("LblBatMetricTitle");
            _batMetricCol      = (StackPanel)Root.FindName("BatMetricCol");

            _heroDualCoreView     = (Grid)Root.FindName("HeroDualCoreView");
            _txtDualTotalW        = (TextBlock)Root.FindName("TxtDualTotalW");
            _dualPowerSparkCanvas = (Canvas)Root.FindName("DualPowerSparkCanvas");
            _txtDualCpuW          = (TextBlock)Root.FindName("TxtDualCpuW");
            _txtDualCpuTemp       = (TextBlock)Root.FindName("TxtDualCpuTemp");
            _txtDualCpuSub        = (TextBlock)Root.FindName("TxtDualCpuSub");
            _txtDualGpuName       = (TextBlock)Root.FindName("TxtDualGpuName");
            _txtDualGpuW          = (TextBlock)Root.FindName("TxtDualGpuW");
            _txtDualGpuTemp       = (TextBlock)Root.FindName("TxtDualGpuTemp");
            _txtDualGpuSub        = (TextBlock)Root.FindName("TxtDualGpuSub");
            _txtDualVram          = (TextBlock)Root.FindName("TxtDualVram");
            _txtDualRam           = (TextBlock)Root.FindName("TxtDualRam");
            _lblDualThird         = (TextBlock)Root.FindName("LblDualThird");
            _txtDualThird         = (TextBlock)Root.FindName("TxtDualThird");
            _heroDualCoreView.MouseLeftButtonUp += delegate
            {
                _win.NavigateTo(PanelPage.Monitor);
                _win.SelectMonitorTab(0);
            };

            _cardScreenAudio         = (Border)Root.FindName("CardScreenAudio");
            _cardDdcBright           = (Border)Root.FindName("CardDdcBright");
            _cardMiniEcFan           = (Border)Root.FindName("CardMiniEcFan");
            _rowDesktopOverrideCards = (Grid)Root.FindName("RowDesktopOverrideCards");
            _colOverrideFan          = (ColumnDefinition)Root.FindName("ColOverrideFan");
            _colOverrideGap          = (ColumnDefinition)Root.FindName("ColOverrideGap");
            _colOverrideGpu          = (ColumnDefinition)Root.FindName("ColOverrideGpu");
            _btnCycleFan             = (Button)Root.FindName("BtnCycleFan");
            _btnCycleGpuProfile      = (Button)Root.FindName("BtnCycleGpuProfile");
            _txtOverrideFanRpm       = (TextBlock)Root.FindName("TxtOverrideFanRpm");
            _txtOverrideFanMode      = (TextBlock)Root.FindName("TxtOverrideFanMode");
            _txtOverrideGpuProf      = (TextBlock)Root.FindName("TxtOverrideGpuProf");

            _btnCycleFan.Click        += delegate { _host.CycleFanPresetAsync(); };
            _btnCycleGpuProfile.Click += delegate { _host.CycleAfterburnerProfileAsync(); };

            _icoHomeBright = (TextBlock)Root.FindName("IcoHomeBright");
            _sldHomeBright = (Slider)Root.FindName("SldHomeBright");
            _txtHomeBright = (TextBlock)Root.FindName("TxtHomeBright");
            _sldDdcBright  = (Slider)Root.FindName("SldDdcBright");
            _txtDdcBright  = (TextBlock)Root.FindName("TxtDdcBright");

            _brightDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _brightDebounce.Tick += delegate
            {
                _brightDebounce.Stop();
                _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
                int target = (_cardDdcBright.Visibility == Visibility.Visible) ? (int)_sldDdcBright.Value : (int)_sldHomeBright.Value;
                _host.SetBrightnessAsync(target);
            };
            AttachBrightnessSlider(_sldHomeBright, _txtHomeBright);
            AttachBrightnessSlider(_sldDdcBright, _txtDdcBright);

            _divBrightAudio     = (Border)Root.FindName("DivBrightAudio");
            _blockHomeAudio     = (StackPanel)Root.FindName("BlockHomeAudio");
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

            _miniFanTrack      = (Grid)Root.FindName("MiniFanTrack");
            _miniFanPill       = (Border)Root.FindName("MiniFanPill");
            _miniFanPillTx     = (TranslateTransform)Root.FindName("MiniFanPillTx");
            _btnMiniFanSilent  = (Button)Root.FindName("BtnMiniFanSilent");
            _btnMiniFanNormal  = (Button)Root.FindName("BtnMiniFanNormal");
            _btnMiniFanPerf    = (Button)Root.FindName("BtnMiniFanPerf");
            _lblMiniFanSilent  = (TextBlock)Root.FindName("LblMiniFanSilent");
            _lblMiniFanNormal  = (TextBlock)Root.FindName("LblMiniFanNormal");
            _lblMiniFanPerf    = (TextBlock)Root.FindName("LblMiniFanPerf");
            _homeFanMiniBox    = (Border)Root.FindName("HomeFanMiniBox");
            _homeFanMiniCanvas = (Canvas)Root.FindName("HomeFanMiniCanvas");

            _miniFanTrack.SizeChanged += delegate
            {
                if (_lastFanIdx >= 0) PanelWindow.MoveSegmentedPill(_miniFanTrack, _miniFanPillTx, 3, _lastFanIdx, false, 150.0);
            };
            _btnMiniFanSilent.Click += delegate { _host.SetFanPresetAsync(FanPreset.Silent); };
            _btnMiniFanNormal.Click += delegate { _host.SetFanPresetAsync(FanPreset.Normal); };
            _btnMiniFanPerf.Click   += delegate { _host.SetFanPresetAsync(FanPreset.Performance); };

            _colMicTile    = (ColumnDefinition)Root.FindName("ColMicTile");
            _colMicSpacer  = (ColumnDefinition)Root.FindName("ColMicSpacer");
            _colHzSpacer   = (ColumnDefinition)Root.FindName("ColHzSpacer");
            _colHzTile     = (ColumnDefinition)Root.FindName("ColHzTile");
            _btnQuickMic   = (Button)Root.FindName("BtnQuickMic");
            _btnQuickAwake = (Button)Root.FindName("BtnQuickAwake");
            _btnQuickHz    = (Button)Root.FindName("BtnQuickHz");
            _icoQuickMic   = (TextBlock)Root.FindName("IcoQuickMic");
            _lblQuickMic   = (TextBlock)Root.FindName("LblQuickMic");
            _txtQuickMic   = (TextBlock)Root.FindName("TxtQuickMic");
            _awakeTileMulti    = (StackPanel)Root.FindName("AwakeTileMulti");
            _awakeTileSolo     = (Grid)Root.FindName("AwakeTileSolo");
            _icoQuickAwake     = (TextBlock)Root.FindName("IcoQuickAwake");
            _lblQuickAwake     = (TextBlock)Root.FindName("LblQuickAwake");
            _txtQuickAwake     = (TextBlock)Root.FindName("TxtQuickAwake");
            _icoQuickAwakeSolo = (TextBlock)Root.FindName("IcoQuickAwakeSolo");
            _lblQuickAwakeSolo = (TextBlock)Root.FindName("LblQuickAwakeSolo");
            _txtQuickAwakeSolo = (TextBlock)Root.FindName("TxtQuickAwakeSolo");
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

        private void AttachBrightnessSlider(Slider sld, TextBlock txt)
        {
            sld.PreviewMouseLeftButtonDown += delegate { _brightDragging = true; };
            sld.PreviewMouseLeftButtonUp   += delegate { _brightDragging = false; };
            sld.LostMouseCapture           += delegate { _brightDragging = false; };
            sld.ValueChanged += delegate
            {
                int v = (int)sld.Value;
                txt.Text = v + "%";
                if (!_brightSuppress)
                {
                    _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
                    _brightDebounce.Stop();
                    _brightDebounce.Start();
                }
            };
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
            Brush pri   = (Brush)_win.Resources["TextPrimary"];
            Brush sec   = (Brush)_win.Resources["TextSecondary"];
            Brush muted = (Brush)_win.Resources["TextMuted"];
            Color accent = (Color)_win.Resources["AccentColor"];
            Color gpuCol = (Color)_win.Resources["GpuColor"];

            bool hasBat  = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            bool hasAud  = s.Capabilities.HasFlag(DeviceCapabilities.HasAudioProfiles);
            bool hasDdc  = s.Capabilities.HasFlag(DeviceCapabilities.HasDdcBrightness);
            bool hasHz   = s.Capabilities.HasFlag(DeviceCapabilities.HasSwitchableRefreshRate);
            bool hasDgpu = !hasBat && s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu) && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
            bool hasFan  = s.Capabilities.HasFlag(DeviceCapabilities.HasFanControl);

            int pIdx = (int)s.PerfTier;
            Color tierColor = (pIdx == 0) ? (Color)_win.Resources["EcoColor"]
                            : (pIdx == 2) ? (Color)_win.Resources["TurboColor"]
                                          : accent;

            // 1. Hero 视图分流：独显台式机双核对等 vs 标准单核
            _heroSingleView.Visibility   = hasDgpu ? Visibility.Collapsed : Visibility.Visible;
            _heroDualCoreView.Visibility = hasDgpu ? Visibility.Visible : Visibility.Collapsed;

            if (hasDgpu)
            {
                RenderDualCoreHero(s, t, pri, accent, gpuCol);
            }
            else
            {
                RenderSingleHero(s, t, hasBat, hasFan, pri, sec, tierColor, pIdx);
            }

            // 2. 中段自适应槽位（互斥，绝不叠两排厚重三选一）
            if (hasBat)
            {
                _cardScreenAudio.Visibility         = Visibility.Visible;
                _rowDesktopOverrideCards.Visibility = Visibility.Collapsed;
                _cardDdcBright.Visibility           = Visibility.Collapsed;
                _cardMiniEcFan.Visibility           = Visibility.Collapsed;
                _preferredHeight = 520.0;

                RenderLaptopBrightness(s, pri, sec, muted);
                RenderLaptopAudio(s, hasAud, pri, sec, muted);
            }
            else if (hasDgpu)
            {
                _cardScreenAudio.Visibility = Visibility.Collapsed;
                _cardDdcBright.Visibility   = Visibility.Collapsed;
                _cardMiniEcFan.Visibility   = Visibility.Collapsed;

                bool showFanCard = hasFan;
                bool showAbCard  = s.AfterburnerAvailable;
                _rowDesktopOverrideCards.Visibility = (showFanCard || showAbCard) ? Visibility.Visible : Visibility.Collapsed;

                _btnCycleFan.Visibility        = showFanCard ? Visibility.Visible : Visibility.Collapsed;
                _btnCycleGpuProfile.Visibility = showAbCard ? Visibility.Visible : Visibility.Collapsed;
                _colOverrideFan.Width = showFanCard ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                _colOverrideGap.Width = (showFanCard && showAbCard) ? new GridLength(8) : new GridLength(0);
                _colOverrideGpu.Width = showAbCard ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

                if (showFanCard)
                {
                    int activeRpm = GetPrimaryChassisFanRpm(s);
                    _txtOverrideFanRpm.Text  = (activeRpm > 0) ? (activeRpm + " RPM") : (activeRpm == 0 ? "停转" : "--");
                    _txtOverrideFanMode.Text = s.FanControlActive ? FanCurveEngine.FormatFanPresetName(s.FanPreset) : "自动";
                }
                if (showAbCard)
                {
                    int activeAb = s.ActiveAfterburnerProfile;
                    _txtOverrideGpuProf.Text = (activeAb >= 1 && activeAb <= 5) ? ("档案 " + activeAb) : "未指定";
                }
                _preferredHeight = (showFanCard || showAbCard) ? 520.0 : 458.0;
            }
            else if (hasFan)
            {
                _cardScreenAudio.Visibility         = Visibility.Collapsed;
                _rowDesktopOverrideCards.Visibility = Visibility.Collapsed;
                _cardDdcBright.Visibility           = hasDdc ? Visibility.Visible : Visibility.Collapsed;
                _cardMiniEcFan.Visibility           = Visibility.Visible;
                bool soloAwakeRow = !s.MicAvailable && !hasHz;
                // 无外接屏亮度条时给足 78px（画布 70px）曲线空间；有 DDC 亮度条时压到 62px 保持总高 520px
                double boxH = hasDdc ? 62.0 : 78.0;
                double cvsH = boxH - 8.0;
                if (_homeFanMiniBox != null) _homeFanMiniBox.Height = boxH;
                if (_homeFanMiniCanvas != null) _homeFanMiniCanvas.Height = cvsH;
                double baseFanH = hasDdc ? 520.0 : 510.0;
                _preferredHeight = soloAwakeRow ? (baseFanH - 14.0) : baseFanH;

                if (hasDdc) RenderDesktopDdcSlider(s);
                RenderMiniEcFan(s, t, pri, sec, tierColor);
            }
            else
            {
                _cardScreenAudio.Visibility         = Visibility.Collapsed;
                _rowDesktopOverrideCards.Visibility = Visibility.Collapsed;
                _cardDdcBright.Visibility           = hasDdc ? Visibility.Visible : Visibility.Collapsed;
                _cardMiniEcFan.Visibility           = Visibility.Collapsed;
                bool soloAwakeRow = !s.MicAvailable && !hasHz;
                double baseDeskH = hasDdc ? 428.0 : 384.0;
                _preferredHeight = soloAwakeRow ? (baseDeskH - 14.0) : baseDeskH;

                if (hasDdc) RenderDesktopDdcSlider(s);
            }

            // 3. 快捷磁贴
            RenderQuickTiles(s, hasBat, hasHz, pri, sec);

            // 4. 底部唯一主模式条
            _btnPerfBal.IsEnabled   = !s.LowBatteryLocked;
            _btnPerfTurbo.IsEnabled = !s.LowBatteryLocked;
            _txtPerfMeta.Text       = BuildPerfMetaText(s, hasBat, hasDgpu, hasFan);
            _txtPerfMeta.Foreground = s.LowBatteryLocked ? (Brush)_win.Resources["WarnBrush"] : sec;
            _txtPerfMeta.FontWeight = s.LowBatteryLocked ? FontWeights.SemiBold : FontWeights.Normal;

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

        private void RenderDualCoreHero(HubState s, HardwareTelemetry t, Brush pri, Color cpuColor, Color gpuColor)
        {
            GpuSample g = s.PrimaryGpu;
            double cpuW = (t.CpuPackageWatts > 0.05) ? t.CpuPackageWatts : 0.0;
            double gpuW = (g != null && g.PowerWatts >= 0.0) ? g.PowerWatts : 0.0;
            double totalW = cpuW + gpuW;
            _txtDualTotalW.Text = (totalW > 0.05) ? string.Format("{0:F1}", totalW) : "--";

            Charts.DrawDualSeries(_dualPowerSparkCanvas, s.GpuPowerHist, gpuColor, s.CpuPkgHist, cpuColor, 0, 120.0, true, 166, 52, null, null, false);

            _txtDualCpuW.Text = (cpuW > 0.05) ? string.Format("{0:F1} W", cpuW) : "--";
            _txtDualCpuTemp.Text = (t.CpuTempC > 0) ? (t.CpuTempC + " °C") : "--";
            _txtDualCpuTemp.Foreground = (t.CpuTempC >= 88) ? (Brush)_win.Resources["TurboBrush"]
                                       : (t.CpuTempC >= 60) ? (Brush)_win.Resources["WarnBrush"] : pri;
            _txtDualCpuSub.Text = (t.CpuFreqGhz > 0.1)
                ? string.Format("{0}% · {1:F2} GHz", t.CpuLoadPct, t.CpuFreqGhz)
                : (t.CpuLoadPct + "%");

            _txtDualGpuName.Text = (g != null) ? FormatShortGpuName(g.Name) : "GPU";
            _txtDualGpuW.Text = (g != null && g.PowerWatts >= 0.0) ? string.Format("{0:F1} W", g.PowerWatts) : "--";
            _txtDualGpuTemp.Text = (g != null && g.TempC > 0) ? (g.TempC + " °C") : "--";
            _txtDualGpuTemp.Foreground = (g != null && g.TempC >= 82) ? (Brush)_win.Resources["TurboBrush"]
                                       : (g != null && g.TempC >= 60) ? (Brush)_win.Resources["GpuTempBrush"] : pri;
            if (g != null && g.CoreClockMHz > 0 && g.CoreVoltageMv > 0)
                _txtDualGpuSub.Text = string.Format("{0} MHz · {1} mV", g.CoreClockMHz, g.CoreVoltageMv);
            else if (g != null && g.CoreClockMHz > 0)
                _txtDualGpuSub.Text = string.Format("{0}% · {1} MHz", g.Load3dPct, g.CoreClockMHz);
            else if (g != null)
                _txtDualGpuSub.Text = g.Load3dPct + "%";
            else
                _txtDualGpuSub.Text = "--";

            if (g != null && g.VramTotalMb > 0)
                _txtDualVram.Text = string.Format("{0:F1}/{1:F0} G", g.VramUsedMb / 1024.0, g.VramTotalMb / 1024.0);
            else if (g != null && g.VramUsedMb > 0)
                _txtDualVram.Text = string.Format("{0:F1} G", g.VramUsedMb / 1024.0);
            else
                _txtDualVram.Text = "--";

            _txtDualRam.Text = (t.RamTotalGb > 0.1) ? (t.RamLoadPct + "%") : "--";

            if (t.BoardTempC > 0)
            {
                _lblDualThird.Text = "主板";
                _txtDualThird.Text = t.BoardTempC + " °C";
            }
            else
            {
                _lblDualThird.Text = "负载";
                _txtDualThird.Text = (g != null) ? (g.Load3dPct + "%") : (t.CpuLoadPct + "%");
            }
        }

        private void RenderSingleHero(HubState s, HardwareTelemetry t, bool hasBat, bool hasFan, Brush pri, Brush sec, Color tierColor, int pIdx)
        {
            bool showSys = hasBat && !t.OnAc && t.SystemWatts > 0.2;
            double mainW = showSys ? t.SystemWatts : t.CpuPackageWatts;
            _txtPowerKind.Text = showSys ? "整机功耗" : "CPU 功耗";
            _txtPowerVal.Text  = (mainW > 0.05) ? string.Format("{0:F1}", mainW) : "--";

            double strokeW = (pIdx == 0) ? 1.35 : (pIdx == 2 ? 1.9 : 1.6);
            Charts.DrawSparkline(_powerSparkCanvas, s.PowerHist, tierColor, 0, 8.5, true, 204, 42, null, null, strokeW, pIdx);

            _txtLiveTemp.Text = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtLiveTemp.Foreground = (t.CpuTempC >= 90) ? (Brush)_win.Resources["TurboBrush"]
                                    : (t.CpuTempC >= 75) ? (Brush)_win.Resources["WarnBrush"] : pri;
            _txtLiveFreq.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";

            int fanMax = GetMaxFanRpmAny(s, t);
            int maxDuty = GetMaxFanDutyAny(s);
            if (!hasBat && !hasFan && fanMax < 0 && maxDuty < 0)
            {
                _lblCol3Title.Text = "负载";
                _txtLiveFan.Text   = t.CpuLoadPct + "%";
            }
            else
            {
                _lblCol3Title.Text = "风扇";
                if (fanMax > 0) _txtLiveFan.Text = fanMax.ToString();
                else if (fanMax == 0 && maxDuty > 0) _txtLiveFan.Text = maxDuty + "%";
                else if (fanMax == 0) _txtLiveFan.Text = "停转";
                else if (maxDuty >= 0) _txtLiveFan.Text = maxDuty + "%";
                else _txtLiveFan.Text = "--";
            }

            if (hasBat)
            {
                _lblBatMetricTitle.Text = "电量";
                int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
                _txtLiveBatPct.Text = (pct >= 0) ? (pct + "%") : "--";
                if (t.FlowKind == PowerFlowKind.AcCharging)
                {
                    _txtLiveBatPct.Foreground = (Brush)_win.Resources["ChargeBrush"];
                    _icoLiveBatChg.Visibility = Visibility.Visible;
                }
                else if (t.OnAc)
                {
                    _txtLiveBatPct.Foreground = pri;
                    _icoLiveBatChg.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _txtLiveBatPct.Foreground = (pct > 0 && pct <= 20) ? (Brush)_win.Resources["WarnBrush"] : pri;
                    _icoLiveBatChg.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                _lblBatMetricTitle.Text = "内存";
                _txtLiveBatPct.Text = (t.RamTotalGb > 0.1) ? (t.RamLoadPct + "%") : "--";
                _txtLiveBatPct.Foreground = pri;
                _icoLiveBatChg.Visibility = Visibility.Collapsed;
            }
        }

        private void RenderLaptopBrightness(HubState s, Brush pri, Brush sec, Brush muted)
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

        private void RenderDesktopDdcSlider(HubState s)
        {
            bool canBright = s.BrightnessPct >= 0 && s.BrightnessPct <= 100;
            _sldDdcBright.IsEnabled = canBright;
            if (!canBright)
            {
                _txtDdcBright.Text = "--";
            }
            else if (!IsBrightnessBusy)
            {
                _brightSuppress = true;
                _sldDdcBright.Value = s.BrightnessPct;
                _txtDdcBright.Text  = s.BrightnessPct + "%";
                _brightSuppress = false;
            }
        }

        private void RenderLaptopAudio(HubState s, bool hasAud, Brush pri, Brush sec, Brush muted)
        {
            _blockHomeAudio.Visibility = hasAud ? Visibility.Visible : Visibility.Collapsed;
            _divBrightAudio.Visibility = hasAud ? Visibility.Visible : Visibility.Collapsed;
            if (!hasAud) return;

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

        private void RenderMiniEcFan(HubState s, HardwareTelemetry t, Brush pri, Brush sec, Color strokeColor)
        {
            bool fanActive = s.FanControlActive;
            int fanIdx = (s.FanPreset == FanPreset.Silent) ? 0
                       : (s.FanPreset == FanPreset.Performance) ? 2 : 1;
            if (_miniFanPill != null)
                _miniFanPill.Visibility = fanActive ? Visibility.Visible : Visibility.Collapsed;
            if (fanActive)
            {
                bool animFan = (_lastFanIdx >= 0 && _lastFanIdx != fanIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_miniFanTrack, _miniFanPillTx, 3, fanIdx, animFan, 150.0);
                _lastFanIdx = fanIdx;
            }
            SetSegText(_lblMiniFanSilent, fanActive && fanIdx == 0, pri, sec);
            SetSegText(_lblMiniFanNormal, fanActive && fanIdx == 1, pri, sec);
            SetSegText(_lblMiniFanPerf,   fanActive && fanIdx == 2, pri, sec);

            if (_homeFanMiniCanvas != null)
            {
                _homeFanMiniCanvas.Opacity = fanActive ? 1.0 : 0.40;
                DrawMiniFanCurve(s.FanPreset, t.CpuTempC, strokeColor);
            }
        }

        private void RenderQuickTiles(HubState s, bool hasBat, bool hasHz, Brush pri, Brush sec)
        {
            bool showMicTile = hasBat || s.MicAvailable;
            if (!showMicTile)
            {
                _btnQuickMic.Visibility = Visibility.Collapsed;
                if (_colMicTile != null) _colMicTile.Width = new GridLength(0);
                if (_colMicSpacer != null) _colMicSpacer.Width = new GridLength(0);
            }
            else
            {
                _btnQuickMic.Visibility = Visibility.Visible;
                if (_colMicTile != null) _colMicTile.Width = new GridLength(1, GridUnitType.Star);
                if (_colMicSpacer != null) _colMicSpacer.Width = new GridLength(8);
                if (!s.MicAvailable)
                {
                    _btnQuickMic.IsEnabled   = false;
                    _btnQuickMic.Opacity     = 0.55;
                    _icoQuickMic.Text        = "\uEC54";
                    _txtQuickMic.Text        = "无设备";
                    _btnQuickMic.Background  = (Brush)_win.Resources["CardBg"];
                    _btnQuickMic.BorderBrush = (Brush)_win.Resources["CardRim"];
                    _icoQuickMic.Foreground  = sec;
                    _lblQuickMic.Foreground  = sec;
                    _txtQuickMic.Foreground  = sec;
                }
                else
                {
                    _btnQuickMic.IsEnabled = true;
                    _btnQuickMic.Opacity   = 1.0;
                    _icoQuickMic.Text      = s.MicMuted ? "\uEC54" : "\uE720";
                    _txtQuickMic.Text      = s.MicMuted ? "已静音" : "正常";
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
                }
            }

            bool showHzTile = hasBat || hasHz;
            bool soloAwake = !showMicTile && !showHzTile;
            _btnQuickAwake.Height = soloAwake ? 38.0 : 52.0;
            if (_awakeTileMulti != null) _awakeTileMulti.Visibility = soloAwake ? Visibility.Collapsed : Visibility.Visible;
            if (_awakeTileSolo  != null) _awakeTileSolo.Visibility  = soloAwake ? Visibility.Visible : Visibility.Collapsed;

            string awakeTxt = s.KeepAwakeOn ? "已开启" : "关闭";
            _txtQuickAwake.Text = awakeTxt;
            if (_txtQuickAwakeSolo != null) _txtQuickAwakeSolo.Text = awakeTxt;
            if (s.KeepAwakeOn)
            {
                Brush onAcc = (Brush)_win.Resources["TextOnAccent"];
                _btnQuickAwake.Background  = (Brush)_win.Resources["AccentBrush"];
                _btnQuickAwake.BorderBrush = Brushes.Transparent;
                _icoQuickAwake.Foreground  = onAcc;
                _lblQuickAwake.Foreground  = onAcc;
                _lblQuickAwake.Opacity     = 0.82;
                _txtQuickAwake.Foreground  = onAcc;
                if (_icoQuickAwakeSolo != null) _icoQuickAwakeSolo.Foreground = onAcc;
                if (_lblQuickAwakeSolo != null) _lblQuickAwakeSolo.Foreground = onAcc;
                if (_txtQuickAwakeSolo != null) { _txtQuickAwakeSolo.Foreground = onAcc; _txtQuickAwakeSolo.Opacity = 0.88; }
            }
            else
            {
                _btnQuickAwake.Background  = (Brush)_win.Resources["CardBg"];
                _btnQuickAwake.BorderBrush = (Brush)_win.Resources["CardRim"];
                _icoQuickAwake.Foreground  = pri;
                _lblQuickAwake.Foreground  = sec;
                _lblQuickAwake.Opacity     = 1.0;
                _txtQuickAwake.Foreground  = pri;
                if (_icoQuickAwakeSolo != null) _icoQuickAwakeSolo.Foreground = pri;
                if (_lblQuickAwakeSolo != null) _lblQuickAwakeSolo.Foreground = pri;
                if (_txtQuickAwakeSolo != null) { _txtQuickAwakeSolo.Foreground = sec; _txtQuickAwakeSolo.Opacity = 1.0; }
            }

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
        }

        private static string BuildPerfMetaText(HubState s, bool hasBat, bool hasDgpu, bool hasFan)
        {
            if (s.LowBatteryLocked) return "低电量保护";

            if (hasDgpu)
            {
                List<string> parts = new List<string>(3);
                if (s.Smu != null && s.Smu.Ok && s.Smu.EffectiveSustainedLimitW > 0.5)
                    parts.Add(string.Format("{0:F0} W", s.Smu.EffectiveSustainedLimitW));
                if (hasFan)
                    parts.Add(s.FanControlActive ? FanCurveEngine.FormatFanPresetName(s.FanPreset) : "自动");
                if (s.AfterburnerAvailable && s.ActiveAfterburnerProfile >= 1 && s.ActiveAfterburnerProfile <= 5)
                    parts.Add("档 " + s.ActiveAfterburnerProfile.ToString());
                return string.Join(" · ", parts.ToArray());
            }

            string baseTxt = "";
            if (s.Smu != null && s.Smu.Ok)
            {
                double effW = s.Smu.EffectiveSustainedLimitW;
                baseTxt = (s.TuningPreset == TuningPreset.Custom)
                    ? string.Format("自定义 {0:F0} W", effW)
                    : string.Format("{0:F0} W · {1:F0} °C", effW, s.Smu.TctlTemp);
            }
            else if (hasBat && s.MaxFreqMhz > 0)
            {
                baseTxt = string.Format("{0:F1} GHz", s.MaxFreqMhz / 1000.0);
            }

            if (hasFan && !s.FanControlActive)
                return string.IsNullOrEmpty(baseTxt) ? "自动" : (baseTxt + " · 自动");

            return baseTxt;
        }

        private static int GetPrimaryChassisFanRpm(HubState s)
        {
            if (s.Fans == null || s.Fans.Count == 0) return -1;
            int cpuFan = -1;
            int otherFan = -1;
            for (int i = 0; i < s.Fans.Count; i++)
            {
                FanChannelSample f = s.Fans[i];
                if (f == null || f.IsPump || f.IsGpu || f.Rpm < 0) continue;
                if (!string.IsNullOrEmpty(f.Name) && f.Name.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0)
                    cpuFan = f.Rpm;
                else if (otherFan < 0)
                    otherFan = f.Rpm;
            }
            return (cpuFan >= 0) ? cpuFan : otherFan;
        }

        private static int GetMaxFanRpmAny(HubState s, HardwareTelemetry t)
        {
            int fanMax = Math.Max(t.Fan0Rpm, t.Fan1Rpm);
            if (s.Fans != null && s.Fans.Count > 0)
            {
                int listMax = -1;
                for (int i = 0; i < s.Fans.Count; i++)
                {
                    FanChannelSample f = s.Fans[i];
                    if (f != null && !f.IsPump && !f.IsGpu && f.Rpm > listMax) listMax = f.Rpm;
                }
                if (listMax >= 0) fanMax = listMax;
            }
            return fanMax;
        }

        private static int GetMaxFanDutyAny(HubState s)
        {
            int dutyMax = -1;
            if (s.Fans != null && s.Fans.Count > 0)
            {
                for (int i = 0; i < s.Fans.Count; i++)
                {
                    FanChannelSample f = s.Fans[i];
                    if (f != null && !f.IsPump && !f.IsGpu && f.DutyPct > dutyMax) dutyMax = f.DutyPct;
                }
            }
            return dutyMax;
        }

        private void DrawMiniFanCurve(FanPreset preset, int liveTempC, Color strokeColor)
        {
            if (_homeFanMiniCanvas == null) return;
            _homeFanMiniCanvas.Children.Clear();
            double w = _homeFanMiniCanvas.ActualWidth > 20 ? _homeFanMiniCanvas.ActualWidth : 294.0;
            double h = _homeFanMiniCanvas.Height > 20 ? _homeFanMiniCanvas.Height : (_homeFanMiniCanvas.ActualHeight > 20 ? _homeFanMiniCanvas.ActualHeight : 70.0);
            List<FanCurvePoint> pts = FanCurveEngine.GetDefaultCurve(preset, "Cpu");
            if (pts == null || pts.Count < 2) return;

            const double minT = 30.0;
            const double maxT = 100.0;
            const double padL = 8.0;
            const double padR = 10.0;
            const double padTop = 9.0;
            const double padBot = 14.0;
            double plotW = Math.Max(40.0, w - padL - padR);
            double plotH = Math.Max(20.0, h - padTop - padBot);

            Brush divBrush = (Brush)_win.Resources["DividerBrush"];
            Brush mutedBrush = (Brush)_win.Resources["TextMuted"];

            // 50% / 100% 参考虚线 + 底部温度刻度（30° / 65° / 100°）
            double[] yRefs = new double[] { 0.0, 50.0, 100.0 };
            for (int i = 0; i < yRefs.Length; i++)
            {
                double gy = padTop + (1.0 - yRefs[i] / 100.0) * plotH;
                Line gl = new Line
                {
                    X1 = padL, Y1 = gy, X2 = padL + plotW, Y2 = gy,
                    Stroke = divBrush, StrokeThickness = 1, Opacity = (i == 0 ? 0.75 : 0.45)
                };
                if (i == 1) gl.StrokeDashArray = new DoubleCollection { 3, 3 };
                _homeFanMiniCanvas.Children.Add(gl);
            }

            int[] xRefs = new int[] { 30, 65, 100 };
            for (int i = 0; i < xRefs.Length; i++)
            {
                double gx = padL + ((xRefs[i] - minT) / (maxT - minT)) * plotW;
                TextBlock lbl = new TextBlock
                {
                    Text = xRefs[i] + "°",
                    FontSize = 9,
                    Foreground = mutedBrush,
                    Opacity = 0.85
                };
                System.Windows.Documents.Typography.SetNumeralAlignment(lbl, FontNumeralAlignment.Tabular);
                double xOff = (i == 0) ? gx : ((i == xRefs.Length - 1) ? (gx - 20) : (gx - 8));
                Canvas.SetLeft(lbl, xOff);
                Canvas.SetTop(lbl, padTop + plotH + 1);
                _homeFanMiniCanvas.Children.Add(lbl);
            }

            PointCollection linePts = new PointCollection();
            PointCollection areaPts = new PointCollection();
            double firstX = padL;
            double lastX = padL + plotW;
            for (int i = 0; i < pts.Count; i++)
            {
                FanCurvePoint pt = pts[i];
                double x = padL + Math.Max(0.0, Math.Min(1.0, (pt.TempC - minT) / (maxT - minT))) * plotW;
                double y = padTop + (1.0 - Math.Max(0.0, Math.Min(1.0, pt.DutyPct / 100.0))) * plotH;
                if (i == 0)
                {
                    firstX = x;
                    areaPts.Add(new Point(firstX, padTop + plotH));
                }
                Point p = new Point(x, y);
                linePts.Add(p);
                areaPts.Add(p);
                lastX = x;
            }
            // 延伸至 100°C 平台，95°C 满载工作点始终落在曲线上，不超出、不悬空
            if (pts[pts.Count - 1].TempC < maxT)
            {
                double endY = padTop + (1.0 - Math.Max(0.0, Math.Min(1.0, pts[pts.Count - 1].DutyPct / 100.0))) * plotH;
                Point endP = new Point(padL + plotW, endY);
                linePts.Add(endP);
                areaPts.Add(endP);
                lastX = endP.X;
            }
            areaPts.Add(new Point(lastX, padTop + plotH));

            LinearGradientBrush fill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(56, strokeColor.R, strokeColor.G, strokeColor.B), 0.0));
            fill.GradientStops.Add(new GradientStop(Color.FromArgb(0, strokeColor.R, strokeColor.G, strokeColor.B), 1.0));
            _homeFanMiniCanvas.Children.Add(new Polygon { Points = areaPts, Fill = fill });
            _homeFanMiniCanvas.Children.Add(new Polyline
            {
                Points = linePts,
                Stroke = new SolidColorBrush(strokeColor),
                StrokeThickness = 2.0,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round
            });

            // 曲线关键节点小圆点（仅标真实配置节点）
            for (int i = 0; i < pts.Count; i++)
            {
                Ellipse node = new Ellipse
                {
                    Width = 4.6, Height = 4.6,
                    Fill = (Brush)_win.Resources["TrackBg"],
                    Stroke = new SolidColorBrush(Color.FromArgb(200, strokeColor.R, strokeColor.G, strokeColor.B)),
                    StrokeThickness = 1.4
                };
                Canvas.SetLeft(node, linePts[i].X - 2.3);
                Canvas.SetTop(node, linePts[i].Y - 2.3);
                _homeFanMiniCanvas.Children.Add(node);
            }

            // 当前温度工作点（跟随主色，95~100°C 仍完整留在区域内）
            if (liveTempC > 0)
            {
                double ct = Math.Max(minT, Math.Min(maxT, (double)liveTempC));
                double duty = pts[pts.Count - 1].DutyPct;
                if (ct <= pts[0].TempC) duty = pts[0].DutyPct;
                else
                {
                    for (int i = 0; i < pts.Count - 1; i++)
                    {
                        if (ct >= pts[i].TempC && ct <= pts[i + 1].TempC)
                        {
                            double span = Math.Max(1.0, pts[i + 1].TempC - pts[i].TempC);
                            duty = pts[i].DutyPct + (pts[i + 1].DutyPct - pts[i].DutyPct) * ((ct - pts[i].TempC) / span);
                            break;
                        }
                    }
                }
                double lx = padL + ((ct - minT) / (maxT - minT)) * plotW;
                double ly = padTop + (1.0 - Math.Max(0.0, Math.Min(1.0, duty / 100.0))) * plotH;
                _homeFanMiniCanvas.Children.Add(new Line
                {
                    X1 = lx, Y1 = ly, X2 = lx, Y2 = padTop + plotH,
                    Stroke = new SolidColorBrush(Color.FromArgb(130, strokeColor.R, strokeColor.G, strokeColor.B)),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2.5, 2.5 }
                });
                Ellipse halo = new Ellipse
                {
                    Width = 12.0, Height = 12.0,
                    Fill = new SolidColorBrush(Color.FromArgb(60, strokeColor.R, strokeColor.G, strokeColor.B))
                };
                Canvas.SetLeft(halo, lx - 6.0);
                Canvas.SetTop(halo, ly - 6.0);
                _homeFanMiniCanvas.Children.Add(halo);

                Ellipse live = new Ellipse
                {
                    Width = 7.0, Height = 7.0,
                    Fill = new SolidColorBrush(strokeColor),
                    Stroke = (Brush)_win.Resources["TrackBg"],
                    StrokeThickness = 1.5
                };
                Canvas.SetLeft(live, lx - 3.5);
                Canvas.SetTop(live, ly - 3.5);
                _homeFanMiniCanvas.Children.Add(live);
            }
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

            double durMs = (pIdx == 0) ? 3400 : (pIdx == 2 ? 1100 : 2100);
            double maxScale = (pIdx == 0) ? 1.55 : (pIdx == 2 ? 2.15 : 1.75);
            double peakOp = (pIdx == 0) ? 0.36 : (pIdx == 2 ? 0.62 : 0.44);

            DoubleAnimation ringScX = new DoubleAnimation(0.75, maxScale, TimeSpan.FromMilliseconds(durMs)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            DoubleAnimation ringScY = new DoubleAnimation(0.75, maxScale, TimeSpan.FromMilliseconds(durMs)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            DoubleAnimation ringOp  = new DoubleAnimation(peakOp, 0.0, TimeSpan.FromMilliseconds(durMs)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
            _modePulseRingSc.BeginAnimation(ScaleTransform.ScaleXProperty, ringScX);
            _modePulseRingSc.BeginAnimation(ScaleTransform.ScaleYProperty, ringScY);
            _modePulseRing.BeginAnimation(UIElement.OpacityProperty, ringOp);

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

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
