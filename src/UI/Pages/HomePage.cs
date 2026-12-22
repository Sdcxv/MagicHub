using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class HomePageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtPowerKind, _txtPowerVal, _txtLiveTemp, _txtLiveFreq, _txtLiveLoad, _txtLiveFan;
        private readonly Canvas _powerSparkCanvas;

        private readonly TextBlock _icoBat, _txtBatPct, _txtBatStatus, _txtBatRange;
        private readonly Button _btnBatRange;
        private readonly Grid _chgTrackGrid;
        private readonly Border _chgPill;
        private readonly TranslateTransform _chgPillTx;
        private readonly TextBlock _lblChgAdaptive, _lblChgProtect, _lblChgFull;

        private readonly Button _btnQuickMic, _btnQuickAwake, _btnQuickHz, _btnQuickAudio;
        private readonly TextBlock _icoQuickMic, _lblQuickMic, _txtQuickMic;
        private readonly TextBlock _icoQuickAwake, _lblQuickAwake, _txtQuickAwake;
        private readonly TextBlock _icoQuickHz, _txtQuickHz;
        private readonly TextBlock _icoQuickAudio, _txtQuickAudio;

        private readonly TextBlock _icoHomeBright, _txtHomeBright;
        private readonly Slider _sldHomeBright;
        private readonly DispatcherTimer _brightDebounce;
        private bool _brightSuppress;
        private bool _brightDragging;
        private DateTime _brightHoldUntilUtc = DateTime.MinValue;

        private readonly Canvas _turboSweepCanvas;
        private readonly Border _turboSweepBar, _perfPill;
        private readonly TranslateTransform _turboSweepTx, _perfPillTx;
        private readonly Grid _perfTrackGrid;
        private readonly Button _btnPerfEco, _btnPerfBal, _btnPerfTurbo;
        private readonly TextBlock _lblPerfEco, _lblPerfBal, _lblPerfTurbo, _txtPerfMeta;

        private int _lastPerfIdx = -1;
        private int _lastChgIdx = -1;
        private bool _chgIsCustom;
        private bool _turboAnimRunning;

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
            _txtLiveLoad      = (TextBlock)Root.FindName("TxtLiveLoad");
            _txtLiveFan       = (TextBlock)Root.FindName("TxtLiveFan");

            _icoBat         = (TextBlock)Root.FindName("IcoBat");
            _txtBatPct      = (TextBlock)Root.FindName("TxtBatPct");
            _txtBatStatus   = (TextBlock)Root.FindName("TxtBatStatus");
            _txtBatRange    = (TextBlock)Root.FindName("TxtBatRange");
            _btnBatRange    = (Button)Root.FindName("BtnBatRange");
            _chgTrackGrid   = (Grid)Root.FindName("ChgTrackGrid");
            _chgPill        = (Border)Root.FindName("ChgPill");
            _chgPillTx      = (TranslateTransform)Root.FindName("ChgPillTx");
            _lblChgAdaptive = (TextBlock)Root.FindName("LblChgAdaptive");
            _lblChgProtect  = (TextBlock)Root.FindName("LblChgProtect");
            _lblChgFull     = (TextBlock)Root.FindName("LblChgFull");

            _btnBatRange.Click += delegate { _host.RefreshAllAsync(true); };
            _chgTrackGrid.SizeChanged += delegate
            {
                if (!_chgIsCustom && _lastChgIdx >= 0) PanelWindow.MoveSegmentedPill(_chgTrackGrid, _chgPillTx, 3, _lastChgIdx, false, 300.0);
            };
            ((Button)Root.FindName("BtnChgAdaptive")).Click += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            ((Button)Root.FindName("BtnChgProtect")).Click  += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };
            ((Button)Root.FindName("BtnChgFull")).Click     += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };

            _btnQuickMic   = (Button)Root.FindName("BtnQuickMic");
            _btnQuickAwake = (Button)Root.FindName("BtnQuickAwake");
            _btnQuickHz    = (Button)Root.FindName("BtnQuickHz");
            _btnQuickAudio = (Button)Root.FindName("BtnQuickAudio");

            _icoQuickMic   = (TextBlock)Root.FindName("IcoQuickMic");
            _lblQuickMic   = (TextBlock)Root.FindName("LblQuickMic");
            _txtQuickMic   = (TextBlock)Root.FindName("TxtQuickMic");
            _icoQuickAwake = (TextBlock)Root.FindName("IcoQuickAwake");
            _lblQuickAwake = (TextBlock)Root.FindName("LblQuickAwake");
            _txtQuickAwake = (TextBlock)Root.FindName("TxtQuickAwake");
            _icoQuickHz    = (TextBlock)Root.FindName("IcoQuickHz");
            _txtQuickHz    = (TextBlock)Root.FindName("TxtQuickHz");
            _icoQuickAudio = (TextBlock)Root.FindName("IcoQuickAudio");
            _txtQuickAudio = (TextBlock)Root.FindName("TxtQuickAudio");

            _btnQuickMic.Click   += delegate { _host.ToggleMicMuteAsync(); };
            _btnQuickAwake.Click += delegate { _host.ToggleKeepAwake(); };
            _btnQuickHz.Click    += delegate { _host.ToggleRefreshRateAsync(); };
            _btnQuickAudio.Click += delegate { _host.CycleAudioModeAsync(); };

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

            _turboSweepCanvas = (Canvas)Root.FindName("TurboSweepCanvas");
            _turboSweepBar    = (Border)Root.FindName("TurboSweepBar");
            _turboSweepTx     = (TranslateTransform)Root.FindName("TurboSweepTx");
            _perfTrackGrid    = (Grid)Root.FindName("PerfTrackGrid");
            _perfPill         = (Border)Root.FindName("PerfPill");
            _perfPillTx       = (TranslateTransform)Root.FindName("PerfPillTx");
            _btnPerfEco       = (Button)Root.FindName("BtnPerfEco");
            _btnPerfBal       = (Button)Root.FindName("BtnPerfBal");
            _btnPerfTurbo     = (Button)Root.FindName("BtnPerfTurbo");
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
            Color turbo = (Color)_win.Resources["TurboColor"];
            LinearGradientBrush lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, turbo.R, turbo.G, turbo.B), 0.0));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0xDD, turbo.R, turbo.G, turbo.B), 0.5));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, turbo.R, turbo.G, turbo.B), 1.0));
            _turboSweepBar.Background = lg;
        }

        public static string FormatAcIdleChargeStatus(HubState s, int pct)
        {
            if (pct >= 99 || (s.HasChargeLimit && s.ChargeLimit.Upper == 100 && pct >= 98))
                return "已充满";
            if ((s.ChargeMode == ChargeControlMode.Adaptive && s.InWorkWindow)
                || s.ChargeMode == ChargeControlMode.Protect70
                || s.ChargeMode == ChargeControlMode.Custom)
                return "已停充";
            return "使用电源";
        }

        public void Render(HubState s)
        {
            HardwareTelemetry t = s.Telemetry;
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            Brush muted = (Brush)_win.Resources["TextMuted"];

            // 1. 顶部实时遥测卡
            bool showSys = !t.OnAc && t.SystemWatts > 0.2;
            double mainW = showSys ? t.SystemWatts : t.CpuPackageWatts;
            _txtPowerKind.Text = showSys ? "整机功耗" : "CPU 功耗";
            _txtPowerVal.Text  = (mainW > 0.05) ? string.Format("{0:F1}", mainW) : "--";

            int pIdx = (int)s.PerfTier;
            Color tierColor = (pIdx == 0) ? (Color)_win.Resources["EcoColor"]
                            : (pIdx == 2) ? (Color)_win.Resources["TurboColor"]
                                          : (Color)_win.Resources["AccentColor"];
            Charts.DrawSparkline(_powerSparkCanvas, s.PowerHist, tierColor, 0, 35, true, 140, 36);

            _txtLiveTemp.Text = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtLiveTemp.Foreground = (t.CpuTempC >= 85) ? (Brush)_win.Resources["TurboBrush"]
                                    : (t.CpuTempC >= 75) ? (Brush)_win.Resources["WarnBrush"] : pri;
            _txtLiveFreq.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
            _txtLiveLoad.Text = t.CpuLoadPct + "%";

            int fanMax = Math.Max(t.Fan0Rpm, t.Fan1Rpm);
            _txtLiveFan.Text = (fanMax < 0) ? "--" : (fanMax == 0 ? "停转" : fanMax.ToString());

            // 2. 充电紧凑条
            int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
            _txtBatPct.Text = (pct >= 0) ? (pct + "%") : "--%";
            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _icoBat.Text = "\uEBA7";
                _icoBat.Foreground = (Brush)_win.Resources["ChargeBrush"];
                _txtBatStatus.Text = (t.PowerWatts > 0.3) ? string.Format("充电 {0:F0} W", Math.Abs(t.PowerWatts)) : "充电中";
            }
            else if (t.OnAc)
            {
                _icoBat.Text = "\uE83F";
                _icoBat.Foreground = pri;
                _txtBatStatus.Text = FormatAcIdleChargeStatus(s, pct);
            }
            else
            {
                _icoBat.Text = "\uE854";
                _icoBat.Foreground = (pct > 0 && pct <= 20) ? (Brush)_win.Resources["WarnBrush"] : pri;
                _txtBatStatus.Text = !string.IsNullOrEmpty(t.EtaText) ? ("剩余 " + t.EtaText) : "使用电池";
            }

            _chgIsCustom = (s.ChargeMode == ChargeControlMode.Custom);
            if (s.ChargePending)
            {
                _txtBatRange.Text = "同步中…";
                _txtBatRange.Foreground = (Brush)_win.Resources["AccentBrush"];
                _btnBatRange.IsHitTestVisible = false;
            }
            else if (s.ChargeSyncMismatch)
            {
                _txtBatRange.Text = "未同步";
                _txtBatRange.Foreground = (Brush)_win.Resources["WarnBrush"];
                _btnBatRange.IsHitTestVisible = true;
                _btnBatRange.ToolTip = "点击重新同步";
            }
            else if (_chgIsCustom)
            {
                _txtBatRange.Text = string.Format("自定义 {0}–{1}%", s.TargetLower, s.TargetUpper);
                _txtBatRange.Foreground = sec;
                _btnBatRange.IsHitTestVisible = false;
            }
            else if (s.HasChargeLimit)
            {
                _txtBatRange.Text = (s.ChargeLimit.Upper == 100 && s.ChargeLimit.Lower == 0)
                    ? "上限 100%"
                    : string.Format("{0}–{1}%", s.ChargeLimit.Lower, s.ChargeLimit.Upper);
                _txtBatRange.Foreground = muted;
                _btnBatRange.IsHitTestVisible = false;
            }
            else
            {
                _txtBatRange.Text = "--";
                _txtBatRange.Foreground = muted;
                _btnBatRange.IsHitTestVisible = false;
            }

            int chgIdx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                       : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2 : 0;
            _chgPill.Visibility = _chgIsCustom ? Visibility.Collapsed : Visibility.Visible;
            if (!_chgIsCustom)
            {
                bool animateChg = (_lastChgIdx >= 0 && _lastChgIdx != chgIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_chgTrackGrid, _chgPillTx, 3, chgIdx, animateChg, 300.0);
                _lastChgIdx = chgIdx;
            }
            SetSegText(_lblChgAdaptive, !_chgIsCustom && chgIdx == 0, pri, sec);
            SetSegText(_lblChgProtect,  !_chgIsCustom && chgIdx == 1, pri, sec);
            SetSegText(_lblChgFull,     !_chgIsCustom && chgIdx == 2, pri, sec);

            // 3. 2x2 磁贴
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

            // 刷新率：永远保持中性面，不亮蓝框
            bool canHz = s.Display.HasInternalPanel && !s.Display.IsCloned && s.Display.MaxHz > s.Display.MinHz;
            _btnQuickHz.IsEnabled   = canHz;
            _btnQuickHz.Background  = (Brush)_win.Resources["CardBg"];
            _btnQuickHz.BorderBrush = (Brush)_win.Resources["CardRim"];
            _icoQuickHz.Foreground  = pri;
            _txtQuickHz.Foreground  = pri;
            _txtQuickHz.Text = !s.Display.HasInternalPanel ? "外接显示器"
                             : s.Display.IsCloned          ? "复制模式"
                             : (s.Display.CurrentHz > 0 ? (s.Display.CurrentHz + " Hz") : "--");

            // 音效：永远保持中性面，每次点击文字立刻切换
            bool audioOk = s.AudioMode != NahimicAudioMode.Unavailable;
            _btnQuickAudio.IsEnabled   = audioOk;
            _btnQuickAudio.Background  = (Brush)_win.Resources["CardBg"];
            _btnQuickAudio.BorderBrush = (Brush)_win.Resources["CardRim"];
            _icoQuickAudio.Foreground  = pri;
            _txtQuickAudio.Foreground  = pri;
            _txtQuickAudio.Text        = TrayHost.FormatAudioMode(s.AudioMode);

            // 内屏亮度滑块（纯外接屏时禁用并显示 外接显示器）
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

            // 4. 性能模式主角卡（无红边框）
            _btnPerfBal.IsEnabled   = !s.LowBatteryLocked;
            _btnPerfTurbo.IsEnabled = !s.LowBatteryLocked;

            if (s.LowBatteryLocked)
            {
                _txtPerfMeta.Text       = "低电量省电";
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
                    : "不限频";
                _txtPerfMeta.Foreground = sec;
                _txtPerfMeta.FontWeight = FontWeights.Normal;
            }

            _perfPill.Background = new SolidColorBrush(tierColor);
            bool animatePerf = (_lastPerfIdx >= 0 && _lastPerfIdx != pIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
            PanelWindow.MoveSegmentedPill(_perfTrackGrid, _perfPillTx, 3, pIdx, animatePerf, 300.0);
            _lastPerfIdx = pIdx;

            Brush activeInk = (pIdx == 1) ? (Brush)_win.Resources["TextOnAccent"] : (Brush)_win.Resources["TextOnSemantic"];
            SetSegText(_lblPerfEco,   pIdx == 0, activeInk, sec);
            SetSegText(_lblPerfBal,   pIdx == 1, activeInk, sec);
            SetSegText(_lblPerfTurbo, pIdx == 2, activeInk, sec);

            UpdateTurboSweep(pIdx == 2);
        }

        private void UpdateTurboSweep(bool active)
        {
            if (active && _win.IsVisible && PanelWindow.AnimationsAllowed)
            {
                _turboSweepCanvas.Visibility = Visibility.Visible;
                if (!_turboAnimRunning)
                {
                    _turboAnimRunning = true;
                    DoubleAnimationUsingKeyFrames anim = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
                    anim.KeyFrames.Add(new LinearDoubleKeyFrame(-90, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame(340, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
                    anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-90, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(3400))));
                    _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, anim);
                }
            }
            else
            {
                StopAnimations();
            }
        }

        public void StopAnimations()
        {
            if (_turboAnimRunning)
            {
                _turboAnimRunning = false;
                _turboSweepTx.BeginAnimation(TranslateTransform.XProperty, null);
                _turboSweepTx.X = -90;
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
