using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace HwCharge
{
    internal sealed class HomePageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtPowerKind, _txtPowerVal, _txtLiveTemp, _txtLiveFreq, _txtLiveLoad, _txtLiveFan;
        private readonly Canvas _powerSparkCanvas;

        private readonly Border _perfCard, _customTuneBadge, _lowBatBadge, _perfPill, _turboSweepBar;
        private readonly Canvas _turboSweepCanvas;
        private readonly TranslateTransform _turboSweepTx, _perfPillTx, _chgPillTx;
        private readonly Grid _perfTrackGrid, _chgTrackGrid;
        private readonly Button _btnPerfEco, _btnPerfBal, _btnPerfTurbo;
        private readonly TextBlock _lblPerfEco, _lblPerfBal, _lblPerfTurbo;
        private readonly TextBlock _lblLimit0, _lblLimit1, _lblLimit2;
        private readonly TextBlock _txtLimitSustained, _txtLimitFast, _txtLimitTemp, _txtPresetSummary;

        private readonly TextBlock _icoBat, _txtBatPct, _txtBatStatus, _txtBatRange;
        private readonly Border _chgPill;
        private readonly TextBlock _lblChgAdaptive, _lblChgProtect, _lblChgFull;

        private readonly Button _btnQuickMic, _btnQuickAwake, _btnQuickKbd, _btnQuickFn, _btnQuickHz, _btnQuickAudio;
        private readonly TextBlock _icoQuickMic, _icoQuickAwake, _icoQuickKbd, _icoQuickFn, _icoQuickHz, _icoQuickAudio;
        private readonly TextBlock _txtQuickMic, _txtQuickAwake, _txtQuickKbd, _txtQuickFn, _txtQuickHz, _txtQuickAudio;

        private int _lastPerfIdx = -1;
        private int _lastChgIdx = -1;
        private bool _chgIsCustom;
        private bool _turboAnimRunning;

        public HomePageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("HomePage.xaml");

            ((Button)Root.FindName("BtnLiveCard")).Click += delegate { _win.NavigateTo(PanelPage.Monitor); };
            _txtPowerKind     = (TextBlock)Root.FindName("TxtPowerKind");
            _txtPowerVal      = (TextBlock)Root.FindName("TxtPowerVal");
            _powerSparkCanvas = (Canvas)Root.FindName("PowerSparkCanvas");
            _txtLiveTemp      = (TextBlock)Root.FindName("TxtLiveTemp");
            _txtLiveFreq      = (TextBlock)Root.FindName("TxtLiveFreq");
            _txtLiveLoad      = (TextBlock)Root.FindName("TxtLiveLoad");
            _txtLiveFan       = (TextBlock)Root.FindName("TxtLiveFan");

            _perfCard          = (Border)Root.FindName("PerfCard");
            _customTuneBadge   = (Border)Root.FindName("CustomTuneBadge");
            _lowBatBadge       = (Border)Root.FindName("LowBatBadge");
            _turboSweepCanvas  = (Canvas)Root.FindName("TurboSweepCanvas");
            _turboSweepBar     = (Border)Root.FindName("TurboSweepBar");
            _turboSweepTx      = (TranslateTransform)Root.FindName("TurboSweepTx");
            _perfTrackGrid     = (Grid)Root.FindName("PerfTrackGrid");
            _perfPill          = (Border)Root.FindName("PerfPill");
            _perfPillTx        = (TranslateTransform)Root.FindName("PerfPillTx");
            _btnPerfEco        = (Button)Root.FindName("BtnPerfEco");
            _btnPerfBal        = (Button)Root.FindName("BtnPerfBal");
            _btnPerfTurbo      = (Button)Root.FindName("BtnPerfTurbo");
            _lblPerfEco        = (TextBlock)Root.FindName("LblPerfEco");
            _lblPerfBal        = (TextBlock)Root.FindName("LblPerfBal");
            _lblPerfTurbo      = (TextBlock)Root.FindName("LblPerfTurbo");
            _lblLimit0         = (TextBlock)Root.FindName("LblLimit0");
            _lblLimit1         = (TextBlock)Root.FindName("LblLimit1");
            _lblLimit2         = (TextBlock)Root.FindName("LblLimit2");
            _txtLimitSustained = (TextBlock)Root.FindName("TxtLimitSustained");
            _txtLimitFast      = (TextBlock)Root.FindName("TxtLimitFast");
            _txtLimitTemp      = (TextBlock)Root.FindName("TxtLimitTemp");
            _txtPresetSummary  = (TextBlock)Root.FindName("TxtPresetSummary");

            _perfTrackGrid.SizeChanged += delegate
            {
                if (_lastPerfIdx >= 0) PanelWindow.MoveSegmentedPill(_perfTrackGrid, _perfPillTx, 3, _lastPerfIdx, false, 294.0);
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

            ((Button)Root.FindName("BtnGoTuningRow")).Click += delegate { _win.NavigateTo(PanelPage.Tuning); };
            ((Button)Root.FindName("BtnGoBatteryHeader")).Click += delegate { _win.NavigateTo(PanelPage.Battery); };

            _icoBat         = (TextBlock)Root.FindName("IcoBat");
            _txtBatPct      = (TextBlock)Root.FindName("TxtBatPct");
            _txtBatStatus   = (TextBlock)Root.FindName("TxtBatStatus");
            _txtBatRange    = (TextBlock)Root.FindName("TxtBatRange");
            _chgTrackGrid   = (Grid)Root.FindName("ChgTrackGrid");
            _chgPill        = (Border)Root.FindName("ChgPill");
            _chgPillTx      = (TranslateTransform)Root.FindName("ChgPillTx");
            _lblChgAdaptive = (TextBlock)Root.FindName("LblChgAdaptive");
            _lblChgProtect  = (TextBlock)Root.FindName("LblChgProtect");
            _lblChgFull     = (TextBlock)Root.FindName("LblChgFull");

            _chgTrackGrid.SizeChanged += delegate
            {
                if (!_chgIsCustom && _lastChgIdx >= 0) PanelWindow.MoveSegmentedPill(_chgTrackGrid, _chgPillTx, 3, _lastChgIdx, false, 294.0);
            };

            ((Button)Root.FindName("BtnChgAdaptive")).Click += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            ((Button)Root.FindName("BtnChgProtect")).Click  += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };
            ((Button)Root.FindName("BtnChgFull")).Click     += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };

            _btnQuickMic   = (Button)Root.FindName("BtnQuickMic");
            _btnQuickAwake = (Button)Root.FindName("BtnQuickAwake");
            _btnQuickKbd   = (Button)Root.FindName("BtnQuickKbd");
            _btnQuickFn    = (Button)Root.FindName("BtnQuickFn");
            _btnQuickHz    = (Button)Root.FindName("BtnQuickHz");
            _btnQuickAudio = (Button)Root.FindName("BtnQuickAudio");

            _icoQuickMic   = (TextBlock)Root.FindName("IcoQuickMic");
            _icoQuickAwake = (TextBlock)Root.FindName("IcoQuickAwake");
            _icoQuickKbd   = (TextBlock)Root.FindName("IcoQuickKbd");
            _icoQuickFn    = (TextBlock)Root.FindName("IcoQuickFn");
            _icoQuickHz    = (TextBlock)Root.FindName("IcoQuickHz");
            _icoQuickAudio = (TextBlock)Root.FindName("IcoQuickAudio");

            _txtQuickMic   = (TextBlock)Root.FindName("TxtQuickMic");
            _txtQuickAwake = (TextBlock)Root.FindName("TxtQuickAwake");
            _txtQuickKbd   = (TextBlock)Root.FindName("TxtQuickKbd");
            _txtQuickFn    = (TextBlock)Root.FindName("TxtQuickFn");
            _txtQuickHz    = (TextBlock)Root.FindName("TxtQuickHz");
            _txtQuickAudio = (TextBlock)Root.FindName("TxtQuickAudio");

            _btnQuickMic.Click   += delegate { _host.ToggleMicMuteAsync(); };
            _btnQuickAwake.Click += delegate { _host.ToggleKeepAwake(); };
            _btnQuickKbd.Click   += delegate { _host.CycleKeyboardBacklightLevelAsync(); };
            _btnQuickFn.Click    += delegate { _host.ToggleFnLockAsync(); };
            _btnQuickHz.Click    += delegate { _host.ToggleRefreshRateAsync(); };
            _btnQuickAudio.Click += delegate { _host.CycleAudioModeAsync(); };

            ((Button)Root.FindName("NavTuning")).Click       += delegate { _win.NavigateTo(PanelPage.Tuning); };
            ((Button)Root.FindName("NavMonitor")).Click      += delegate { _win.NavigateTo(PanelPage.Monitor); };
            ((Button)Root.FindName("NavBattery")).Click      += delegate { _win.NavigateTo(PanelPage.Battery); };
            ((Button)Root.FindName("NavDisplayAudio")).Click += delegate { _win.NavigateTo(PanelPage.DisplayAudio); };
            ((Button)Root.FindName("NavSettings")).Click     += delegate { _win.NavigateTo(PanelPage.Settings); };
        }

        public void RefreshThemeBrushes()
        {
            if (_turboSweepBar == null) return;
            Color turbo = (Color)_win.Resources["TurboColor"];
            LinearGradientBrush lg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, turbo.R, turbo.G, turbo.B), 0.0));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, turbo.R, turbo.G, turbo.B), 0.5));
            lg.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, turbo.R, turbo.G, turbo.B), 1.0));
            _turboSweepBar.Background = lg;
        }

        public static string FormatAcIdleChargeStatus(HubState s, int pct)
        {
            if (pct >= 99 || (s.HasChargeLimit && s.ChargeLimit.Upper == 100 && pct >= 98))
                return "已充满 · 直供";
            if (s.ChargeMode == ChargeControlMode.Adaptive && s.InWorkWindow)
                return "工作时段已停充";
            if (s.ChargeMode == ChargeControlMode.Protect70)
                return "保护上限已停充";
            if (s.ChargeMode == ChargeControlMode.Custom)
                return "自定义上限已停充";
            return "插电直供";
        }

        public void Render(HubState s)
        {
            HardwareTelemetry t = s.Telemetry;

            // 1. 实时仪表
            bool showSys = !t.OnAc && t.SystemWatts > 0.2;
            double mainW = showSys ? t.SystemWatts : t.CpuPackageWatts;
            _txtPowerKind.Text = showSys ? "整机功耗" : "封装功耗";
            _txtPowerVal.Text  = (mainW > 0.05) ? string.Format("{0:F1}", mainW) : "--";

            int pIdx = (int)s.PerfTier;
            Color tierColor = (pIdx == 0) ? (Color)_win.Resources["EcoColor"]
                            : (pIdx == 2) ? (Color)_win.Resources["TurboColor"]
                                          : (Color)_win.Resources["AccentColor"];
            Charts.DrawSparkline(_powerSparkCanvas, s.PowerHist, tierColor, 0, 35, true, 150, 36);

            _txtLiveTemp.Text = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtLiveTemp.Foreground = (t.CpuTempC >= 85) ? (Brush)_win.Resources["TurboBrush"]
                                    : (t.CpuTempC >= 75) ? (Brush)_win.Resources["WarnBrush"]
                                                         : (Brush)_win.Resources["TextPrimary"];
            _txtLiveFreq.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
            _txtLiveLoad.Text = t.CpuLoadPct + "%";

            int fanMax = Math.Max(t.Fan0Rpm, t.Fan1Rpm);
            _txtLiveFan.Text = (fanMax < 0) ? "--" : (fanMax == 0 ? "停转" : (fanMax + " RPM"));

            // 2. 性能主角区
            _customTuneBadge.Visibility = (s.TuningPreset == TuningPreset.Custom) ? Visibility.Visible : Visibility.Collapsed;
            _lowBatBadge.Visibility = s.LowBatteryLocked ? Visibility.Visible : Visibility.Collapsed;
            _btnPerfBal.IsEnabled   = !s.LowBatteryLocked;
            _btnPerfTurbo.IsEnabled = !s.LowBatteryLocked;

            _perfPill.Background = new SolidColorBrush(tierColor);
            bool animatePerf = (_lastPerfIdx >= 0 && _lastPerfIdx != pIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
            PanelWindow.MoveSegmentedPill(_perfTrackGrid, _perfPillTx, 3, pIdx, animatePerf, 294.0);
            _lastPerfIdx = pIdx;

            Brush activeInk = (pIdx == 1) ? (Brush)_win.Resources["TextOnAccent"] : (Brush)_win.Resources["TextOnSemantic"];
            Brush idleInk   = (Brush)_win.Resources["TextSecondary"];
            SetSegText(_lblPerfEco,   pIdx == 0, activeInk, idleInk);
            SetSegText(_lblPerfBal,   pIdx == 1, activeInk, idleInk);
            SetSegText(_lblPerfTurbo, pIdx == 2, activeInk, idleInk);

            bool isTurbo = (pIdx == 2);
            _perfCard.BorderBrush = isTurbo ? (Brush)_win.Resources["TurboCardRim"] : (Brush)_win.Resources["CardRim"];
            UpdateTurboSweep(isTurbo);

            // 真实状态三格（绝不硬编码 95 ℃ / 假功率）
            if (s.Smu != null && s.Smu.Ok)
            {
                _lblLimit0.Text = "持续功率";
                _lblLimit1.Text = "瞬时功率";
                _lblLimit2.Text = "温度墙";
                _txtLimitSustained.Text = string.Format("{0:F0} W", s.Smu.StapmLimit);
                _txtLimitFast.Text      = string.Format("{0:F0} W", s.Smu.FastLimit);
                _txtLimitTemp.Text      = string.Format("{0:F0} ℃", s.Smu.TctlTemp);
                _txtLimitTemp.Foreground = (Brush)_win.Resources["TextPrimary"];
            }
            else
            {
                _lblLimit0.Text = "频率上限";
                _lblLimit1.Text = "BIOS 功率档";
                _lblLimit2.Text = "SMU 功耗墙";
                _txtLimitSustained.Text = (s.MaxFreqMhz > 0) ? string.Format("{0:F1} GHz", s.MaxFreqMhz / 1000.0) : "不限";
                _txtLimitFast.Text      = t.OnAc ? (((t.StapmLimitW > 0) ? t.StapmLimitW : (isTurbo ? 50 : 35)) + " W") : "离电限功";
                _txtLimitTemp.Text      = "需管理员";
                _txtLimitTemp.Foreground = (Brush)_win.Resources["TextMuted"];
            }

            if (s.TuningPreset == TuningPreset.Custom)
                _txtPresetSummary.Text = string.Format("自定义 {0}W · {1}℃", SettingsStore.GetTuneStapmW(), SettingsStore.GetTuneTctlC());
            else if (s.TuningPreset == TuningPreset.Quiet)
                _txtPresetSummary.Text = "静音 25W · 85℃";
            else if (s.TuningPreset == TuningPreset.Performance)
                _txtPresetSummary.Text = "性能 50W · 95℃";
            else
                _txtPresetSummary.Text = "出厂策略";

            // 3. 充电紧凑区
            int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
            _txtBatPct.Text = (pct >= 0) ? (pct + "%") : "--%";
            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _icoBat.Text = "\uEBA7";
                _icoBat.Foreground = (Brush)_win.Resources["ChargeBrush"];
                _txtBatStatus.Text = (t.PowerWatts > 0.3) ? string.Format("充电 +{0:F0} W", Math.Abs(t.PowerWatts)) : "充电中";
            }
            else if (t.OnAc)
            {
                _icoBat.Text = "\uE83F";
                _icoBat.Foreground = (Brush)_win.Resources["TextPrimary"];
                _txtBatStatus.Text = FormatAcIdleChargeStatus(s, pct);
            }
            else
            {
                _icoBat.Text = "\uE854";
                _icoBat.Foreground = (pct > 0 && pct <= 20) ? (Brush)_win.Resources["WarnBrush"] : (Brush)_win.Resources["TextPrimary"];
                _txtBatStatus.Text = !string.IsNullOrEmpty(t.EtaText) ? ("剩余 " + t.EtaText) : "电池供电";
            }

            if (s.ChargePending)
            {
                _txtBatRange.Text = "同步中…";
                _txtBatRange.Foreground = (Brush)_win.Resources["AccentBrush"];
            }
            else if (s.ChargeSyncMismatch)
            {
                _txtBatRange.Text = "未同步";
                _txtBatRange.Foreground = (Brush)_win.Resources["WarnBrush"];
            }
            else if (s.HasChargeLimit)
            {
                _txtBatRange.Text = (s.ChargeLimit.Upper == 100 && s.ChargeLimit.Lower == 0)
                    ? "上限 100%"
                    : string.Format("{0}–{1}%", s.ChargeLimit.Lower, s.ChargeLimit.Upper);
                _txtBatRange.Foreground = (Brush)_win.Resources["TextMuted"];
            }
            else
            {
                _txtBatRange.Text = "--";
                _txtBatRange.Foreground = (Brush)_win.Resources["TextMuted"];
            }

            int chgIdx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                       : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2 : 0;
            _chgIsCustom = (s.ChargeMode == ChargeControlMode.Custom);
            _chgPill.Visibility = _chgIsCustom ? Visibility.Collapsed : Visibility.Visible;
            if (!_chgIsCustom)
            {
                bool animateChg = (_lastChgIdx >= 0 && _lastChgIdx != chgIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_chgTrackGrid, _chgPillTx, 3, chgIdx, animateChg, 294.0);
                _lastChgIdx = chgIdx;
            }
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            SetSegText(_lblChgAdaptive, !_chgIsCustom && chgIdx == 0, pri, idleInk);
            SetSegText(_lblChgProtect,  !_chgIsCustom && chgIdx == 1, pri, idleInk);
            SetSegText(_lblChgFull,     !_chgIsCustom && chgIdx == 2, pri, idleInk);

            // 4. 3×2 带状态文字磁贴
            StyleQuickTile(_btnQuickMic, _icoQuickMic, _txtQuickMic, s.MicMuted, true);
            _icoQuickMic.Text = s.MicMuted ? "\uEC54" : "\uE720";
            _txtQuickMic.Text = s.MicMuted ? "已静音" : "正常";

            StyleQuickTile(_btnQuickAwake, _icoQuickAwake, _txtQuickAwake, s.KeepAwakeOn, false);
            _txtQuickAwake.Text = s.KeepAwakeOn ? "已开启" : "关闭";

            bool canHz = s.Display.HasInternalPanel && !s.Display.IsCloned && s.Display.MaxHz > s.Display.MinHz;
            _btnQuickHz.IsEnabled = canHz;
            StyleQuickTile(_btnQuickHz, _icoQuickHz, _txtQuickHz, canHz && s.Display.CurrentHz > s.Display.MinHz, false);
            _txtQuickHz.Text = !s.Display.HasInternalPanel ? "仅外接屏"
                             : s.Display.IsCloned          ? "复制模式"
                             : (s.Display.CurrentHz > 0 ? (s.Display.CurrentHz + " Hz") : "--");

            bool audioOk = s.AudioMode != NahimicAudioMode.Unavailable;
            _btnQuickAudio.IsEnabled = audioOk;
            StyleQuickTile(_btnQuickAudio, _icoQuickAudio, _txtQuickAudio, audioOk && s.AudioMode != NahimicAudioMode.PureOff, false);
            _txtQuickAudio.Text = TrayHost.FormatAudioMode(s.AudioMode);

            bool fnOk = s.FnLockOn.HasValue;
            _btnQuickFn.IsEnabled = fnOk;
            StyleQuickTile(_btnQuickFn, _icoQuickFn, _txtQuickFn, fnOk && s.FnLockOn.Value, false);
            _txtQuickFn.Text = !fnOk ? "需管理员" : (s.FnLockOn.Value ? "F1–F12" : "快捷键");

            StyleQuickTile(_btnQuickKbd, _icoQuickKbd, _txtQuickKbd, s.KbdBacklightLevel > 0, false);
            _txtQuickKbd.Text = (s.KbdBacklightLevel < 0) ? "点击切换"
                              : (s.KbdBacklightLevel == 0 ? "上次：关" : (s.KbdBacklightLevel == 1 ? "上次：低" : "上次：高"));
        }

        private void StyleQuickTile(Button btn, TextBlock ico, TextBlock stateTxt, bool active, bool warnStyle)
        {
            if (active && btn.IsEnabled)
            {
                btn.Background      = (Brush)_win.Resources[warnStyle ? "TileWarnBg" : "TileActiveBg"];
                btn.BorderBrush     = (Brush)_win.Resources[warnStyle ? "TileWarnRim" : "TileActiveRim"];
                ico.Foreground      = (Brush)_win.Resources[warnStyle ? "WarnBrush" : "AccentBrush"];
                stateTxt.Foreground = (Brush)_win.Resources[warnStyle ? "WarnBrush" : "AccentBrush"];
            }
            else
            {
                btn.Background      = (Brush)_win.Resources["CardBg"];
                btn.BorderBrush     = (Brush)_win.Resources["CardRim"];
                ico.Foreground      = (Brush)_win.Resources["TextPrimary"];
                stateTxt.Foreground = (Brush)_win.Resources[btn.IsEnabled ? "TextPrimary" : "TextMuted"];
            }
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
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame(330, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1400)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
                    anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(-90, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(3200))));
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
