using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HwCharge
{
    internal sealed class BatteryPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtWorkBadge, _txtPending, _txtHero, _txtNetW, _txtElec;
        private readonly TextBlock _txtModeDesc, _txtPdSpec, _txtPdCap, _txtPdBatFlow;
        private readonly TextBlock _lblAdaptive, _lblProtect, _lblFull, _txtCustomModeBadge, _txtScheduleHint;
        private readonly Border _modePill, _customModeBadge;
        private readonly Button _btnRetry, _btnApplyRange;
        private readonly TranslateTransform _modePillTx;
        private readonly Grid _modeTrack;
        private readonly Canvas _chartCanvas;
        private readonly TextBlock _txtCustomLow, _txtCustomUp;
        private readonly TextBlock _txtHealth, _txtCap, _txtCycles;

        // 工作时段限充控件
        private readonly StackPanel _scheduleBody;
        private readonly CheckBox _chkWorkday, _chkWeekend;
        private readonly TextBlock _txtWdStart, _txtWdEnd, _txtWeStart, _txtWeEnd;
        private readonly Button _btnWdStartMinus, _btnWdStartPlus, _btnWdEndMinus, _btnWdEndPlus;
        private readonly Button _btnWeStartMinus, _btnWeStartPlus, _btnWeEndMinus, _btnWeEndPlus;

        private int _customLow = 60;
        private int _customUp = 80;
        private bool _customDirty;
        private bool _suppress;
        private int _lastModeIdx = -1;
        private bool _modeIsCustom;

        public BatteryPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("BatteryPage.xaml");

            byte l, u;
            SettingsStore.GetCustomRange(out l, out u);
            _customLow = l;
            _customUp = u;

            ((Button)Root.FindName("BtnBack")).Click += delegate { _win.NavigateTo(PanelPage.Home); };

            _txtWorkBadge       = (TextBlock)Root.FindName("TxtBatWorkBadge");
            _txtPending         = (TextBlock)Root.FindName("TxtBatPending");
            _btnRetry           = (Button)Root.FindName("BtnBatRetry");
            _txtHero            = (TextBlock)Root.FindName("TxtBatHero");
            _txtNetW            = (TextBlock)Root.FindName("TxtBatNetW");
            _txtElec            = (TextBlock)Root.FindName("TxtBatElec");
            _chartCanvas        = (Canvas)Root.FindName("BatChartCanvas");
            _customModeBadge    = (Border)Root.FindName("CustomModeBadge");
            _txtCustomModeBadge = (TextBlock)Root.FindName("TxtCustomModeBadge");
            _modeTrack          = (Grid)Root.FindName("BatModeTrack");
            _modePill           = (Border)Root.FindName("BatModePill");
            _modePillTx         = (TranslateTransform)Root.FindName("BatModePillTx");
            _lblAdaptive        = (TextBlock)Root.FindName("LblModeAdaptive");
            _lblProtect         = (TextBlock)Root.FindName("LblModeProtect");
            _lblFull            = (TextBlock)Root.FindName("LblModeFull");
            _txtModeDesc        = (TextBlock)Root.FindName("TxtModeDesc");
            _txtPdSpec          = (TextBlock)Root.FindName("TxtPdSpec");
            _txtPdCap           = (TextBlock)Root.FindName("TxtPdCap");
            _txtPdBatFlow       = (TextBlock)Root.FindName("TxtPdBatFlow");

            _btnRetry.Click += delegate { _host.RefreshAllAsync(true); };

            _modeTrack.SizeChanged += delegate
            {
                if (!_modeIsCustom && _lastModeIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_modeTrack, _modePillTx, 3, _lastModeIdx, false, 298.0);
            };

            ((Button)Root.FindName("BtnModeAdaptive")).Click += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            ((Button)Root.FindName("BtnModeProtect")).Click  += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };
            ((Button)Root.FindName("BtnModeFull")).Click     += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };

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

            _scheduleBody    = (StackPanel)Root.FindName("ScheduleBody");
            _txtScheduleHint = (TextBlock)Root.FindName("TxtScheduleHint");
            _chkWorkday      = (CheckBox)Root.FindName("ChkWorkday");
            _chkWeekend      = (CheckBox)Root.FindName("ChkWeekend");
            _txtWdStart      = (TextBlock)Root.FindName("TxtWdStart");
            _txtWdEnd        = (TextBlock)Root.FindName("TxtWdEnd");
            _txtWeStart      = (TextBlock)Root.FindName("TxtWeStart");
            _txtWeEnd        = (TextBlock)Root.FindName("TxtWeEnd");
            _btnWdStartMinus = (Button)Root.FindName("BtnWdStartMinus");
            _btnWdStartPlus  = (Button)Root.FindName("BtnWdStartPlus");
            _btnWdEndMinus   = (Button)Root.FindName("BtnWdEndMinus");
            _btnWdEndPlus    = (Button)Root.FindName("BtnWdEndPlus");
            _btnWeStartMinus = (Button)Root.FindName("BtnWeStartMinus");
            _btnWeStartPlus  = (Button)Root.FindName("BtnWeStartPlus");
            _btnWeEndMinus   = (Button)Root.FindName("BtnWeEndMinus");
            _btnWeEndPlus    = (Button)Root.FindName("BtnWeEndPlus");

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

            _txtHealth = (TextBlock)Root.FindName("TxtBatHealth");
            _txtCap    = (TextBlock)Root.FindName("TxtBatCap");
            _txtCycles = (TextBlock)Root.FindName("TxtBatCycles");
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
            _btnWdStartMinus.IsEnabled = wd;
            _btnWdStartPlus.IsEnabled  = wd;
            _btnWdEndMinus.IsEnabled   = wd;
            _btnWdEndPlus.IsEnabled    = wd;
            _btnWeStartMinus.IsEnabled = we;
            _btnWeStartPlus.IsEnabled  = we;
            _btnWeEndMinus.IsEnabled   = we;
            _btnWeEndPlus.IsEnabled    = we;
        }

        public void Render(HubState s)
        {
            HardwareTelemetry t = s.Telemetry;
            int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
            _txtHero.Text = (pct >= 0) ? pct.ToString() : "--";

            // 右上角「工作时段」仅在自适应模式且处于工作时段时显示
            bool showWorkBadge = (s.ChargeMode == ChargeControlMode.Adaptive && s.InWorkWindow);
            _txtWorkBadge.Text = showWorkBadge ? "工作时段" : "";
            _txtPending.Visibility = s.ChargePending ? Visibility.Visible : Visibility.Collapsed;
            _btnRetry.Visibility   = (!s.ChargePending && s.ChargeSyncMismatch) ? Visibility.Visible : Visibility.Collapsed;

            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _txtNetW.Text = string.Format("充电 +{0:F1} W", Math.Abs(t.PowerWatts));
                _txtNetW.Foreground = (Brush)_win.Resources["ChargeBrush"];
            }
            else if (t.OnAc)
            {
                _txtNetW.Text = HomePageController.FormatAcIdleChargeStatus(s, pct);
                _txtNetW.Foreground = (Brush)_win.Resources["TextSecondary"];
            }
            else
            {
                _txtNetW.Text = string.Format("放电 -{0:F1} W", Math.Abs(t.PowerWatts));
                _txtNetW.Foreground = (Brush)_win.Resources["WarnBrush"];
            }

            string vStr = t.BatteryVoltsOk ? string.Format("{0:F2} V", t.BatteryVolts) : "-- V";
            string aStr = t.BatteryCurrentOk ? string.Format("{0:+0.0;-0.0;0.0} A", t.BatteryCurrentMa / 1000.0) : "-- A";
            string tStr = (t.BatteryTempC > 0) ? (t.BatteryTempC + " ℃") : "-- ℃";
            _txtElec.Text = string.Format("{0} · {1} · {2}", vStr, aStr, tStr);

            Charts.DrawBidirectionalChart(
                _chartCanvas,
                s.NetBatPowerHist,
                (Color)_win.Resources["ChargeColor"],
                (Color)_win.Resources["WarnColor"],
                (Brush)_win.Resources["DividerBrush"],
                300, 58);

            _modeIsCustom = (s.ChargeMode == ChargeControlMode.Custom);
            _customModeBadge.Visibility = _modeIsCustom ? Visibility.Visible : Visibility.Collapsed;
            if (_modeIsCustom)
            {
                _txtCustomModeBadge.Text = string.Format("自定义 {0}–{1}%", s.TargetLower, s.TargetUpper);
            }

            int idx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                    : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2 : 0;
            _modePill.Visibility = _modeIsCustom ? Visibility.Collapsed : Visibility.Visible;
            if (!_modeIsCustom)
            {
                bool animate = (_lastModeIdx >= 0 && _lastModeIdx != idx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_modeTrack, _modePillTx, 3, idx, animate, 298.0);
                _lastModeIdx = idx;
            }

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            SetSegText(_lblAdaptive, !_modeIsCustom && idx == 0, pri, sec);
            SetSegText(_lblProtect,  !_modeIsCustom && idx == 1, pri, sec);
            SetSegText(_lblFull,     !_modeIsCustom && idx == 2, pri, sec);

            if (s.ChargeMode == ChargeControlMode.Adaptive)
                _txtModeDesc.Text = s.InWorkWindow ? "工作时段已生效：插电上限 80%" : "非工作时段：上限 100%";
            else if (s.ChargeMode == ChargeControlMode.Protect70)
                _txtModeDesc.Text = "长期插电保护：固定保持 60–80%";
            else if (s.ChargeMode == ChargeControlMode.FullOnce)
                _txtModeDesc.Text = "临时放开至 100%，充满或拔电自动恢复";
            else
                _txtModeDesc.Text = string.Format("当前自定义生效：{0}–{1}%", s.TargetLower, s.TargetUpper);

            // 诚实电源协议信息（不再拿 CpuPkg + BatW 冒充总输入功率）
            if (t.OnAc)
            {
                string portName = (t.PdPort > 0) ? ("USB-C " + t.PdPort) : "已接电源";
                if (t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1)
                    _txtPdSpec.Text = string.Format("{0} · {1:F0} V / {2:F2} A", portName, t.PdVolts, t.PdCurrentAmps);
                else if (t.PdVolts > 1.0)
                    _txtPdSpec.Text = string.Format("{0} · {1:F0} V", portName, t.PdVolts);
                else
                    _txtPdSpec.Text = portName;

                _txtPdCap.Text = (t.PdContractWatts > 0) ? ("协议上限 " + t.PdContractWatts + " W") : "--";
            }
            else
            {
                _txtPdSpec.Text = "未接电源";
                _txtPdCap.Text  = "--";
            }

            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _txtPdBatFlow.Text = string.Format("电池净充 +{0:F1} W", Math.Abs(t.PowerWatts));
                _txtPdBatFlow.Foreground = (Brush)_win.Resources["ChargeBrush"];
            }
            else if (t.OnAc)
            {
                _txtPdBatFlow.Text = "直供停充";
                _txtPdBatFlow.Foreground = (Brush)_win.Resources["TextSecondary"];
            }
            else
            {
                _txtPdBatFlow.Text = string.Format("电池放电 -{0:F1} W", Math.Abs(t.PowerWatts));
                _txtPdBatFlow.Foreground = (Brush)_win.Resources["WarnBrush"];
            }

            UpdateApplyRangeStyle();

            // 工作时段卡片：非自适应模式置灰并显示提示
            bool isAdaptive = (s.ChargeMode == ChargeControlMode.Adaptive);
            _txtScheduleHint.Visibility = isAdaptive ? Visibility.Collapsed : Visibility.Visible;
            _scheduleBody.IsEnabled = isAdaptive;
            _scheduleBody.Opacity = isAdaptive ? 1.0 : 0.48;

            _suppress = true;
            _chkWorkday.IsChecked = SettingsStore.GetWorkdayEnabled();
            _chkWeekend.IsChecked = SettingsStore.GetWeekendEnabled();
            _suppress = false;
            UpdateScheduleTexts();
            UpdateScheduleEnableState();

            _txtHealth.Text = (t.HealthPercent > 1.0) ? string.Format("{0:F1}%", t.HealthPercent) : "--";
            _txtCap.Text    = (t.FullCapMwh > 1000) ? string.Format("{0:F1} Wh", t.FullCapMwh / 1000.0) : "--";
            _txtCycles.Text = (t.CycleCount > 0) ? (t.CycleCount + " 次") : "--";
        }

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
