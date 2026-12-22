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

        private readonly Border _perfCard, _lowBatBadge, _perfPill;
        private readonly Canvas _turboSweepCanvas;
        private readonly TranslateTransform _turboSweepTx, _perfPillTx, _chgPillTx;
        private readonly Grid _perfTrackGrid, _chgTrackGrid;
        private readonly Button _btnPerfEco, _btnPerfBal, _btnPerfTurbo;
        private readonly TextBlock _lblPerfEco, _lblPerfBal, _lblPerfTurbo;
        private readonly TextBlock _txtLimitSustained, _txtLimitFast, _txtLimitTemp, _txtPresetSummary;

        private readonly TextBlock _icoBat, _txtBatPct, _txtBatStatus, _txtBatRange;
        private readonly Border _chgPill;
        private readonly TextBlock _lblChgAdaptive, _lblChgProtect, _lblChgFull;

        private readonly Button _btnQuickMic, _btnQuickAwake, _btnQuickKbd, _btnQuickFn, _btnQuickHz, _btnQuickAudio;
        private readonly TextBlock _icoQuickMic, _icoQuickAwake, _icoQuickKbd, _icoQuickFn, _icoQuickHz, _icoQuickAudio;

        private int _lastPerfIdx = -1;
        private int _lastChgIdx = -1;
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

            _perfCard         = (Border)Root.FindName("PerfCard");
            _lowBatBadge      = (Border)Root.FindName("LowBatBadge");
            _turboSweepCanvas = (Canvas)Root.FindName("TurboSweepCanvas");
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
            _txtLimitSustained = (TextBlock)Root.FindName("TxtLimitSustained");
            _txtLimitFast      = (TextBlock)Root.FindName("TxtLimitFast");
            _txtLimitTemp      = (TextBlock)Root.FindName("TxtLimitTemp");
            _txtPresetSummary  = (TextBlock)Root.FindName("TxtPresetSummary");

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
            Charts.DrawSparkline(_powerSparkCanvas, s.PowerHist, tierColor, 0, 35, true, 148, 44);

            _txtLiveTemp.Text = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtLiveTemp.Foreground = (t.CpuTempC >= 85) ? (Brush)_win.Resources["TurboBrush"]
                                    : (t.CpuTempC >= 75) ? (Brush)_win.Resources["WarnBrush"]
                                                         : (Brush)_win.Resources["TextPrimary"];
            _txtLiveFreq.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
            _txtLiveLoad.Text = t.CpuLoadPct + "%";

            int fanMax = Math.Max(t.Fan0Rpm, t.Fan1Rpm);
            _txtLiveFan.Text = (fanMax >= 0) ? (fanMax + " 转") : "--";

            // 2. 性能主角区
            _lowBatBadge.Visibility = s.LowBatteryLocked ? Visibility.Visible : Visibility.Collapsed;
            _btnPerfBal.IsEnabled   = !s.LowBatteryLocked;
            _btnPerfTurbo.IsEnabled = !s.LowBatteryLocked;

            _perfPill.Background = new SolidColorBrush(tierColor);
            bool animatePerf = (_lastPerfIdx >= 0 && _lastPerfIdx != pIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
            MovePill(_perfTrackGrid, _perfPillTx, 3, pIdx, animatePerf, 294.0);
            _lastPerfIdx = pIdx;

            Brush activeInk = (pIdx == 1) ? (Brush)_win.Resources["TextOnAccent"] : (Brush)_win.Resources["TextOnSemantic"];
            Brush idleInk   = (Brush)_win.Resources["TextSecondary"];
            SetSegText(_lblPerfEco,   pIdx == 0, activeInk, idleInk);
            SetSegText(_lblPerfBal,   pIdx == 1, activeInk, idleInk);
            SetSegText(_lblPerfTurbo, pIdx == 2, activeInk, idleInk);

            bool isTurbo = (pIdx == 2);
            _perfCard.BorderBrush = isTurbo ? (Brush)_win.Resources["TurboCardRim"] : (Brush)_win.Resources["CardRim"];
            UpdateTurboSweep(isTurbo);

            // 当前档生效限制（优先真实 SMU 读数，无 SMU 时回退 BIOS 功率表）
            if (s.Smu != null && s.Smu.Ok)
            {
                _txtLimitSustained.Text = string.Format("{0:F0} W", s.Smu.StapmLimit);
                _txtLimitFast.Text      = string.Format("{0:F0} W", s.Smu.FastLimit);
                _txtLimitTemp.Text      = string.Format("{0:F0} ℃", s.Smu.TctlTemp);
            }
            else
            {
                int stapm = (t.StapmLimitW > 0) ? t.StapmLimitW : (isTurbo ? 50 : 35);
                int fastW = isTurbo ? 65 : (pIdx == 0 ? 25 : 54);
                _txtLimitSustained.Text = stapm + " W";
                _txtLimitFast.Text      = fastW + " W";
                _txtLimitTemp.Text      = "95 ℃";
            }
            _txtPresetSummary.Text = SmuTuner.FormatPresetName(s.TuningPreset);

            // 3. 充电紧凑区
            int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
            _txtBatPct.Text = (pct >= 0) ? (pct + "%") : "--%";
            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _icoBat.Text = "\uEBA7";
                _icoBat.Foreground = (Brush)_win.Resources["ChargeBrush"];
                _txtBatStatus.Text = (t.PowerWatts > 0.3) ? string.Format("充电 {0:F0} W", t.PowerWatts) : "充电中";
            }
            else if (t.OnAc)
            {
                _icoBat.Text = "\uE83F";
                _icoBat.Foreground = (Brush)_win.Resources["TextPrimary"];
                _txtBatStatus.Text = s.InWorkWindow ? "工作时段已停充" : "插电直供";
            }
            else
            {
                _icoBat.Text = "\uE854";
                _icoBat.Foreground = (pct > 0 && pct <= 20) ? (Brush)_win.Resources["WarnBrush"] : (Brush)_win.Resources["TextPrimary"];
                _txtBatStatus.Text = !string.IsNullOrEmpty(t.EtaText) ? ("剩余 " + t.EtaText) : "电池供电";
            }

            if (s.HasChargeLimit)
            {
                _txtBatRange.Text = (s.ChargeLimit.Upper == 100 && s.ChargeLimit.Lower == 0)
                    ? "上限 100%"
                    : string.Format("{0}–{1}%", s.ChargeLimit.Lower, s.ChargeLimit.Upper);
            }
            else
            {
                _txtBatRange.Text = "--";
            }

            int chgIdx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                       : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2 : 0;
            bool isCustom = (s.ChargeMode == ChargeControlMode.Custom);
            _chgPill.Visibility = isCustom ? Visibility.Collapsed : Visibility.Visible;
            if (!isCustom)
            {
                bool animateChg = (_lastChgIdx >= 0 && _lastChgIdx != chgIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                MovePill(_chgTrackGrid, _chgPillTx, 3, chgIdx, animateChg, 294.0);
                _lastChgIdx = chgIdx;
            }
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            SetSegText(_lblChgAdaptive, !isCustom && chgIdx == 0, pri, idleInk);
            SetSegText(_lblChgProtect,  !isCustom && chgIdx == 1, pri, idleInk);
            SetSegText(_lblChgFull,     !isCustom && chgIdx == 2, pri, idleInk);

            // 4. 快捷开关 6 图标
            StyleQuickTile(_btnQuickMic, _icoQuickMic, s.MicMuted, true);
            _icoQuickMic.Text = s.MicMuted ? "\uEC54" : "\uE720";
            _btnQuickMic.ToolTip = s.MicMuted ? "麦克风：已静音" : "麦克风：正常";

            StyleQuickTile(_btnQuickAwake, _icoQuickAwake, s.KeepAwakeOn, false);
            _btnQuickAwake.ToolTip = s.KeepAwakeOn ? "保持亮屏：已开启" : "保持亮屏：关闭";

            StyleQuickTile(_btnQuickKbd, _icoQuickKbd, s.KbdBacklightLevel > 0, false);
            string kbdTxt = (s.KbdBacklightLevel == 0) ? "关闭" : (s.KbdBacklightLevel == 1 ? "低" : "高");
            _btnQuickKbd.ToolTip = "键盘背光：" + kbdTxt;

            StyleQuickTile(_btnQuickFn, _icoQuickFn, s.FnLockOn, false);
            _btnQuickFn.ToolTip = s.FnLockOn ? "Fn 键锁：F1–F12 优先" : "Fn 键锁：快捷键优先";

            bool canHz = s.Display.HasInternalPanel && !s.Display.IsCloned && s.Display.MaxHz > s.Display.MinHz;
            _btnQuickHz.IsEnabled = canHz;
            StyleQuickTile(_btnQuickHz, _icoQuickHz, canHz && s.Display.CurrentHz > s.Display.MinHz, false);
            _btnQuickHz.ToolTip = canHz ? ("内屏刷新率：" + s.Display.CurrentHz + " Hz") : "内屏刷新率：当前不可切换";

            bool audioOk = s.AudioMode != NahimicAudioMode.Unavailable;
            _btnQuickAudio.IsEnabled = audioOk;
            StyleQuickTile(_btnQuickAudio, _icoQuickAudio, audioOk && s.AudioMode != NahimicAudioMode.PureOff, false);
            _btnQuickAudio.ToolTip = "音效：" + TrayHost.FormatAudioMode(s.AudioMode);
        }

        private void StyleQuickTile(Button btn, TextBlock ico, bool active, bool danger)
        {
            if (active)
            {
                btn.Background  = (Brush)_win.Resources[danger ? "TileDangerBg" : "TileActiveBg"];
                btn.BorderBrush = (Brush)_win.Resources[danger ? "TileDangerRim" : "TileActiveRim"];
                ico.Foreground  = (Brush)_win.Resources[danger ? "DangerBrush" : "AccentBrush"];
            }
            else
            {
                btn.Background  = (Brush)_win.Resources["CardBg"];
                btn.BorderBrush = (Brush)_win.Resources["CardRim"];
                ico.Foreground  = (Brush)_win.Resources["TextPrimary"];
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

        private static void MovePill(Grid track, TranslateTransform tx, int count, int idx, bool animate, double fallbackW)
        {
            double w = track.ActualWidth > 40 ? track.ActualWidth : fallbackW;
            double targetX = (w / count) * idx;
            if (animate)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                tx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            }
            else
            {
                tx.BeginAnimation(TranslateTransform.XProperty, null);
                tx.X = targetX;
            }
        }

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
