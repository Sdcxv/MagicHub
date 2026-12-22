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

        private readonly TextBlock _txtWorkBadge, _txtHero, _txtNetW, _txtElec, _txtModeDesc, _txtProtoRatio;
        private readonly TextBlock _lblAdaptive, _lblProtect, _lblFull;
        private readonly Border _modePill, _protoFillBar;
        private readonly TranslateTransform _modePillTx;
        private readonly Grid _modeTrack;
        private readonly Canvas _chartCanvas;
        private readonly ColumnDefinition _colProtoFill, _colProtoRest;
        private readonly TextBlock _txtCustomLow, _txtCustomUp;
        private readonly TextBlock _txtHealth, _txtCap, _txtCycles;

        private int _customLow = 60;
        private int _customUp = 80;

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

            _txtWorkBadge  = (TextBlock)Root.FindName("TxtBatWorkBadge");
            _txtHero       = (TextBlock)Root.FindName("TxtBatHero");
            _txtNetW       = (TextBlock)Root.FindName("TxtBatNetW");
            _txtElec       = (TextBlock)Root.FindName("TxtBatElec");
            _chartCanvas   = (Canvas)Root.FindName("BatChartCanvas");
            _modeTrack     = (Grid)Root.FindName("BatModeTrack");
            _modePill      = (Border)Root.FindName("BatModePill");
            _modePillTx    = (TranslateTransform)Root.FindName("BatModePillTx");
            _lblAdaptive   = (TextBlock)Root.FindName("LblModeAdaptive");
            _lblProtect    = (TextBlock)Root.FindName("LblModeProtect");
            _lblFull       = (TextBlock)Root.FindName("LblModeFull");
            _txtModeDesc   = (TextBlock)Root.FindName("TxtModeDesc");
            _txtProtoRatio = (TextBlock)Root.FindName("TxtProtoRatio");
            _colProtoFill  = (ColumnDefinition)Root.FindName("ColProtoFill");
            _colProtoRest  = (ColumnDefinition)Root.FindName("ColProtoRest");
            _protoFillBar  = (Border)Root.FindName("ProtoFillBar");

            ((Button)Root.FindName("BtnModeAdaptive")).Click += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive); };
            ((Button)Root.FindName("BtnModeProtect")).Click  += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.Protect70); };
            ((Button)Root.FindName("BtnModeFull")).Click     += delegate { _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce); };

            _txtCustomLow = (TextBlock)Root.FindName("TxtCustomLow");
            _txtCustomUp  = (TextBlock)Root.FindName("TxtCustomUp");
            _txtCustomLow.Text = _customLow + "%";
            _txtCustomUp.Text  = _customUp + "%";

            ((Button)Root.FindName("BtnLowMinus")).Click += delegate { AdjustCustom(-5, 0); };
            ((Button)Root.FindName("BtnLowPlus")).Click  += delegate { AdjustCustom(5, 0); };
            ((Button)Root.FindName("BtnUpMinus")).Click  += delegate { AdjustCustom(0, -5); };
            ((Button)Root.FindName("BtnUpPlus")).Click   += delegate { AdjustCustom(0, 5); };
            ((Button)Root.FindName("BtnApplyRange")).Click += delegate
            {
                SettingsStore.SaveCustomRange((byte)_customLow, (byte)_customUp);
                _host.SwitchChargeModeAsync(ChargeControlMode.Custom);
            };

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
            _txtCustomLow.Text = _customLow + "%";
            _txtCustomUp.Text  = _customUp + "%";
        }

        public void Render(HubState s)
        {
            HardwareTelemetry t = s.Telemetry;
            int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
            _txtHero.Text = (pct >= 0) ? pct.ToString() : "--";
            _txtWorkBadge.Text = s.InWorkWindow ? "工作时段" : "";

            if (t.FlowKind == PowerFlowKind.AcCharging)
            {
                _txtNetW.Text = string.Format("充电 +{0:F1} W", Math.Abs(t.PowerWatts));
                _txtNetW.Foreground = (Brush)_win.Resources["ChargeBrush"];
            }
            else if (t.OnAc)
            {
                _txtNetW.Text = "插电直供 0 W";
                _txtNetW.Foreground = (Brush)_win.Resources["TextSecondary"];
            }
            else
            {
                _txtNetW.Text = string.Format("放电 -{0:F1} W", Math.Abs(t.PowerWatts));
                _txtNetW.Foreground = (Brush)_win.Resources["WarnBrush"];
            }

            string vStr = (t.BatteryVolts > 1.0) ? string.Format("{0:F2} V", t.BatteryVolts) : "-- V";
            string aStr = (t.BatteryVolts > 1.0) ? string.Format("{0:+0.0;-0.0;0.0} A", t.BatteryCurrentMa / 1000.0) : "-- A";
            string tStr = (t.BatteryTempC > 0) ? (t.BatteryTempC + " ℃") : "-- ℃";
            _txtElec.Text = string.Format("{0} · {1} · {2}", vStr, aStr, tStr);

            Charts.DrawBidirectionalChart(
                _chartCanvas,
                s.NetBatPowerHist,
                (Color)_win.Resources["ChargeColor"],
                (Color)_win.Resources["WarnColor"],
                (Brush)_win.Resources["DividerBrush"],
                300, 64);

            bool isCustom = (s.ChargeMode == ChargeControlMode.Custom);
            int idx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                    : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2 : 0;
            _modePill.Visibility = isCustom ? Visibility.Collapsed : Visibility.Visible;
            if (!isCustom)
            {
                double tw = _modeTrack.ActualWidth > 40 ? _modeTrack.ActualWidth : 298.0;
                _modePillTx.X = (tw / 3.0) * idx;
            }
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            _lblAdaptive.Foreground = (!isCustom && idx == 0) ? pri : sec;
            _lblProtect.Foreground  = (!isCustom && idx == 1) ? pri : sec;
            _lblFull.Foreground     = (!isCustom && idx == 2) ? pri : sec;

            if (s.ChargeMode == ChargeControlMode.Adaptive)
                _txtModeDesc.Text = s.InWorkWindow ? "工作时段已生效：插电上限 80%" : "非工作时段：上限 100%";
            else if (s.ChargeMode == ChargeControlMode.Protect70)
                _txtModeDesc.Text = "长期插电保护：固定保持 60–80%";
            else if (s.ChargeMode == ChargeControlMode.FullOnce)
                _txtModeDesc.Text = "临时放开至 100%，充满或拔电自动恢复";
            else
                _txtModeDesc.Text = string.Format("当前自定义生效：{0}–{1}%", s.TargetLower, s.TargetUpper);

            // 协议上限 vs 实际总输入
            if (t.OnAc && t.PdContractWatts > 0)
            {
                double estIn = Math.Max(0, t.PowerWatts) + Math.Max(0, t.CpuPackageWatts);
                double ratio = Math.Max(0.04, Math.Min(1.0, estIn / t.PdContractWatts));
                _txtProtoRatio.Text = string.Format("实测约 {0:F0} W / 协议上限 {1} W", estIn, t.PdContractWatts);
                _colProtoFill.Width = new GridLength(ratio, GridUnitType.Star);
                _colProtoRest.Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star);
                _protoFillBar.Background = (t.IsCharging && pct < 80 && ratio < 0.70)
                    ? (Brush)_win.Resources["WarnBrush"]
                    : (Brush)_win.Resources["ChargeBrush"];
            }
            else
            {
                _txtProtoRatio.Text = t.OnAc ? "已接电源" : "未接电源";
                _colProtoFill.Width = new GridLength(0, GridUnitType.Star);
                _colProtoRest.Width = new GridLength(1, GridUnitType.Star);
            }

            _txtHealth.Text = (t.HealthPercent > 1.0) ? string.Format("{0:F1}%", t.HealthPercent) : "--";
            _txtCap.Text    = (t.FullCapMwh > 1000) ? string.Format("{0:F1} Wh", t.FullCapMwh / 1000.0) : "--";
            _txtCycles.Text = (t.CycleCount > 0) ? (t.CycleCount + " 次") : "--";
        }
    }
}
