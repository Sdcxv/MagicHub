using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HwCharge
{
    internal sealed class MonitorPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly Grid _monTabTrack;
        private readonly TranslateTransform _monTabPillTx;
        private readonly TextBlock[] _tabLabels;
        private readonly FrameworkElement[] _tabPanels;
        private readonly Border _sharedHeroCard;
        private readonly TextBlock _txtHero, _txtUnit, _txtSub;
        private readonly Canvas _chartCanvas;

        // Tab 0: 性能
        private readonly TextBlock _mCpuFreq, _mCpuPkg, _mCpuStapm, _mGpu3d, _mGpuDed, _mGpuShr, _mRamUsed, _mRamTotal, _mRamPct;
        // Tab 1: 散热
        private readonly TextBlock _mFanL, _mFanR;
        private readonly StackPanel _heatBarsHost;
        // Tab 2: 供电
        private readonly TextBlock _txtPwrHeroKind, _txtPwrHero, _txtPwrState, _txtPwrSub, _lblPwrPri, _lblPwrSec;
        private readonly Ellipse _dotPwrPri, _dotPwrSec;
        private readonly Canvas _pwrChartCanvas;
        private readonly TextBlock _mPdPort, _mPdSpec, _mPdCap, _mBatElec;
        private readonly TextBlock _txtBatPctInfo, _txtBatHealth, _txtBatCap, _txtBatCycles;
        // Tab 3: 磁盘
        private readonly TextBlock _txtDiskHero, _lblDiskR, _lblDiskW, _mDiskFree, _mDiskAct, _mDiskR, _mDiskW;
        private readonly ColumnDefinition _colDiskUsed, _colDiskFree;
        private readonly Canvas _diskChartCanvas;
        // Tab 4: 网络
        private readonly TextBlock _txtNetHero, _txtNetUnit, _lblNetDown, _lblNetUp, _mNetKind, _mNetLink, _mNetDown, _mNetUp;
        private readonly Canvas _netChartCanvas;

        private int _activeTab = 0;
        private int _lastTab = -1;

        public MonitorPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("MonitorPage.xaml");

            _monTabTrack  = (Grid)Root.FindName("MonTabTrack");
            _monTabPillTx = (TranslateTransform)Root.FindName("MonTabPillTx");
            _monTabTrack.SizeChanged += delegate
            {
                PanelWindow.MoveSegmentedPill(_monTabTrack, _monTabPillTx, 5, _activeTab, false, 324.0);
            };
            _tabLabels = new[]
            {
                (TextBlock)Root.FindName("LblTabPerf"),
                (TextBlock)Root.FindName("LblTabTherm"),
                (TextBlock)Root.FindName("LblTabPwr"),
                (TextBlock)Root.FindName("LblTabDisk"),
                (TextBlock)Root.FindName("LblTabNet")
            };
            _tabPanels = new FrameworkElement[]
            {
                (FrameworkElement)Root.FindName("PanelPerf"),
                (FrameworkElement)Root.FindName("PanelTherm"),
                (FrameworkElement)Root.FindName("PanelPwr"),
                (FrameworkElement)Root.FindName("PanelDisk"),
                (FrameworkElement)Root.FindName("PanelNet")
            };

            ((Button)Root.FindName("TabPerf")).Click  += delegate { SelectTab(0); };
            ((Button)Root.FindName("TabTherm")).Click += delegate { SelectTab(1); };
            ((Button)Root.FindName("TabPwr")).Click   += delegate { SelectTab(2); };
            ((Button)Root.FindName("TabDisk")).Click  += delegate { SelectTab(3); };
            ((Button)Root.FindName("TabNet")).Click   += delegate { SelectTab(4); };

            _sharedHeroCard = (Border)Root.FindName("SharedHeroCard");
            _txtHero        = (TextBlock)Root.FindName("TxtMonHero");
            _txtUnit        = (TextBlock)Root.FindName("TxtMonUnit");
            _txtSub         = (TextBlock)Root.FindName("TxtMonSub");
            _chartCanvas    = (Canvas)Root.FindName("MonChartCanvas");

            _mCpuFreq  = (TextBlock)Root.FindName("MCpuFreq");
            _mCpuPkg   = (TextBlock)Root.FindName("MCpuPkg");
            _mCpuStapm = (TextBlock)Root.FindName("MCpuStapm");
            _mGpu3d    = (TextBlock)Root.FindName("MGpu3d");
            _mGpuDed   = (TextBlock)Root.FindName("MGpuDed");
            _mGpuShr   = (TextBlock)Root.FindName("MGpuShr");
            _mRamUsed  = (TextBlock)Root.FindName("MRamUsed");
            _mRamTotal = (TextBlock)Root.FindName("MRamTotal");
            _mRamPct   = (TextBlock)Root.FindName("MRamPct");

            _mFanL        = (TextBlock)Root.FindName("MFanL");
            _mFanR        = (TextBlock)Root.FindName("MFanR");
            _heatBarsHost = (StackPanel)Root.FindName("HeatBarsHost");

            _txtPwrHeroKind = (TextBlock)Root.FindName("TxtPwrHeroKind");
            _txtPwrHero     = (TextBlock)Root.FindName("TxtPwrHero");
            _txtPwrState    = (TextBlock)Root.FindName("TxtPwrState");
            _txtPwrSub      = (TextBlock)Root.FindName("TxtPwrSub");
            _dotPwrPri      = (Ellipse)Root.FindName("DotPwrPri");
            _lblPwrPri      = (TextBlock)Root.FindName("LblPwrPri");
            _dotPwrSec      = (Ellipse)Root.FindName("DotPwrSec");
            _lblPwrSec      = (TextBlock)Root.FindName("LblPwrSec");
            _pwrChartCanvas = (Canvas)Root.FindName("PwrChartCanvas");
            _mPdPort        = (TextBlock)Root.FindName("MPdPort");
            _mPdSpec        = (TextBlock)Root.FindName("MPdSpec");
            _mPdCap         = (TextBlock)Root.FindName("MPdCap");
            _mBatElec       = (TextBlock)Root.FindName("MBatElec");
            _txtBatPctInfo  = (TextBlock)Root.FindName("TxtBatPctInfo");
            _txtBatHealth   = (TextBlock)Root.FindName("TxtBatHealth");
            _txtBatCap      = (TextBlock)Root.FindName("TxtBatCap");
            _txtBatCycles   = (TextBlock)Root.FindName("TxtBatCycles");

            _txtDiskHero     = (TextBlock)Root.FindName("TxtDiskHero");
            _lblDiskR        = (TextBlock)Root.FindName("LblDiskR");
            _lblDiskW        = (TextBlock)Root.FindName("LblDiskW");
            _diskChartCanvas = (Canvas)Root.FindName("DiskChartCanvas");
            _colDiskUsed     = (ColumnDefinition)Root.FindName("ColDiskUsed");
            _colDiskFree     = (ColumnDefinition)Root.FindName("ColDiskFree");
            _mDiskFree       = (TextBlock)Root.FindName("MDiskFree");
            _mDiskAct        = (TextBlock)Root.FindName("MDiskAct");
            _mDiskR          = (TextBlock)Root.FindName("MDiskR");
            _mDiskW          = (TextBlock)Root.FindName("MDiskW");

            _txtNetHero     = (TextBlock)Root.FindName("TxtNetHero");
            _txtNetUnit     = (TextBlock)Root.FindName("TxtNetUnit");
            _lblNetDown     = (TextBlock)Root.FindName("LblNetDown");
            _lblNetUp       = (TextBlock)Root.FindName("LblNetUp");
            _netChartCanvas = (Canvas)Root.FindName("NetChartCanvas");
            _mNetKind       = (TextBlock)Root.FindName("MNetKind");
            _mNetLink       = (TextBlock)Root.FindName("MNetLink");
            _mNetDown       = (TextBlock)Root.FindName("MNetDown");
            _mNetUp         = (TextBlock)Root.FindName("MNetUp");
        }

        public void SelectTab(int idx)
        {
            _activeTab = Math.Max(0, Math.Min(4, idx));
            _win.RenderFromHostSnapshot();
        }

        public void Render(HubState s)
        {
            for (int i = 0; i < 5; i++)
            {
                _tabPanels[i].Visibility = (i == _activeTab) ? Visibility.Visible : Visibility.Collapsed;
                _tabLabels[i].Foreground = (Brush)_win.Resources[(i == _activeTab) ? "TextPrimary" : "TextSecondary"];
                _tabLabels[i].FontWeight = (i == _activeTab) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            _sharedHeroCard.Visibility = (_activeTab == 0 || _activeTab == 1) ? Visibility.Visible : Visibility.Collapsed;

            bool animateTab = (_lastTab >= 0 && _lastTab != _activeTab && _win.IsVisible && PanelWindow.AnimationsAllowed);
            PanelWindow.MoveSegmentedPill(_monTabTrack, _monTabPillTx, 5, _activeTab, animateTab, 324.0);
            _lastTab = _activeTab;

            HardwareTelemetry t = s.Telemetry;
            Color accent = (Color)_win.Resources["AccentColor"];
            Color turbo  = (Color)_win.Resources["TurboColor"];
            Color warn   = (Color)_win.Resources["WarnColor"];
            Color chg    = (Color)_win.Resources["ChargeColor"];
            Color eco    = (Color)_win.Resources["EcoColor"];
            Brush mutedBrush = (Brush)_win.Resources["TextMuted"];

            if (_activeTab == 0) // 性能
            {
                _txtHero.Text = t.CpuLoadPct.ToString();
                _txtUnit.Text = "%";
                _txtSub.Text  = "处理器占用";
                Color c = (s.PerfTier == PerfTier.FullBoost) ? turbo : accent;
                Charts.DrawSparkline(_chartCanvas, s.CpuLoadHist, c, 0, 100, false, 304, 54, "%", mutedBrush);

                _mCpuFreq.Text  = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
                _mCpuPkg.Text   = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
                int limW = (s.Smu != null && s.Smu.Ok) ? (int)Math.Round(s.Smu.StapmLimit) : t.StapmLimitW;
                _mCpuStapm.Text = (limW > 0) ? (limW + " W") : "--";

                _mGpu3d.Text  = t.GpuLoadPct + "%";
                _mGpuDed.Text = (t.GpuDedMemMb > 0) ? (t.GpuDedMemMb + " MB") : "--";
                _mGpuShr.Text = (t.GpuSharedMemMb > 0) ? (t.GpuSharedMemMb + " MB") : "--";

                _mRamUsed.Text  = (t.RamUsedGb > 0.1) ? string.Format("{0:F1} GB", t.RamUsedGb) : "--";
                _mRamTotal.Text = (t.RamTotalGb > 0.1) ? string.Format("{0:F1} GB", t.RamTotalGb) : "--";
                _mRamPct.Text   = (t.RamTotalGb > 0.1) ? (t.RamLoadPct + "%") : "--";
            }
            else if (_activeTab == 1) // 散热
            {
                var items = new List<ThermalSensorItem>();
                if (t.CpuTempC > 0)     items.Add(new ThermalSensorItem { Label = "处理器", TempC = t.CpuTempC });
                if (t.GpuTempC > 0)     items.Add(new ThermalSensorItem { Label = "核显", TempC = t.GpuTempC });
                if (t.BoardTempC > 0)   items.Add(new ThermalSensorItem { Label = "主板", TempC = t.BoardTempC });
                if (t.SocTempC > 0)     items.Add(new ThermalSensorItem { Label = "供电模块", TempC = t.SocTempC });
                if (t.MemTempC > 0)     items.Add(new ThermalSensorItem { Label = "内存", TempC = t.MemTempC });
                if (t.ChargerTempC > 0) items.Add(new ThermalSensorItem { Label = "充电芯片", TempC = t.ChargerTempC });
                if (t.PalmTempC > 0)    items.Add(new ThermalSensorItem { Label = "掌托", TempC = t.PalmTempC });
                if (t.BatteryTempC > 0) items.Add(new ThermalSensorItem { Label = "电芯", TempC = t.BatteryTempC });

                int heroT = t.CpuTempC;
                if (heroT <= 0)
                    for (int i = 0; i < items.Count; i++) if (items[i].TempC > heroT) heroT = items[i].TempC;

                _txtHero.Text = (heroT > 0) ? heroT.ToString() : "--";
                _txtUnit.Text = "℃";
                _txtSub.Text  = "处理器温度";
                Charts.DrawSparkline(_chartCanvas, s.TempHist, (heroT >= 85) ? turbo : warn, 30, 100, false, 304, 54, "℃", mutedBrush);

                _mFanL.Text = (t.Fan0Rpm < 0) ? "--" : (t.Fan0Rpm == 0 ? "停转" : (t.Fan0Rpm + " RPM"));
                _mFanR.Text = (t.Fan1Rpm < 0) ? "--" : (t.Fan1Rpm == 0 ? "停转" : (t.Fan1Rpm + " RPM"));

                Charts.RenderHeatBars(
                    _heatBarsHost, items,
                    (Brush)_win.Resources["CoolBarBrush"],
                    (Brush)_win.Resources["WarnBrush"],
                    (Brush)_win.Resources["TurboBrush"],
                    (Brush)_win.Resources["TrackBg"],
                    (Brush)_win.Resources["TextPrimary"],
                    (Brush)_win.Resources["TextSecondary"]);
            }
            else if (_activeTab == 2) // 供电（实时输入/输出功率动态图 + USB-C 供电 + 电池信息）
            {
                int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
                string cpuWStr = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";

                double peakPosW, peakNegW;
                bool isBidir = Charts.DrawPowerDynamicsChart(
                    _pwrChartCanvas,
                    s.NetBatPowerHist,
                    s.CpuPkgHist,
                    t.FlowKind,
                    chg,
                    warn,
                    accent,
                    (Brush)_win.Resources["DividerBrush"],
                    mutedBrush,
                    306, 70,
                    out peakPosW,
                    out peakNegW);

                if (t.FlowKind == PowerFlowKind.AcCharging)
                {
                    double chgW = Math.Abs(t.PowerWatts);
                    _txtPwrHeroKind.Text    = "电池输入";
                    _txtPwrHero.Text        = string.Format("+{0:F1}", chgW);
                    _txtPwrHero.Foreground  = (Brush)_win.Resources["ChargeBrush"];
                    _txtPwrState.Text       = "充电中";
                    _txtPwrState.Foreground = (Brush)_win.Resources["ChargeBrush"];
                    _txtPwrSub.Text         = string.Format("电量 {0}% · 温度 {1}", pct >= 0 ? pct.ToString() : "--", t.BatteryTempC > 0 ? (t.BatteryTempC + " ℃") : "--");
                }
                else if (t.FlowKind == PowerFlowKind.DcDischarging && !t.OnAc)
                {
                    double disW = Math.Abs(t.PowerWatts);
                    _txtPwrHeroKind.Text    = "整机功耗";
                    _txtPwrHero.Text        = string.Format("{0:F1}", disW);
                    _txtPwrHero.Foreground  = (Brush)_win.Resources["WarnBrush"];
                    _txtPwrState.Text       = "电池输出";
                    _txtPwrState.Foreground = (Brush)_win.Resources["WarnBrush"];
                    _txtPwrSub.Text         = string.Format("使用电池 · 电量 {0}%", pct >= 0 ? pct.ToString() : "--");
                }
                else if (t.FlowKind == PowerFlowKind.DcDischarging)
                {
                    double disW = Math.Abs(t.PowerWatts);
                    _txtPwrHeroKind.Text    = "电池输出";
                    _txtPwrHero.Text        = string.Format("-{0:F1}", disW);
                    _txtPwrHero.Foreground  = (Brush)_win.Resources["WarnBrush"];
                    _txtPwrState.Text       = "供电辅助";
                    _txtPwrState.Foreground = (Brush)_win.Resources["WarnBrush"];
                    _txtPwrSub.Text         = string.Format("已接电源 · 电量 {0}%", pct >= 0 ? pct.ToString() : "--");
                }
                else
                {
                    _txtPwrHeroKind.Text    = "CPU 功耗";
                    _txtPwrHero.Text        = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1}", t.CpuPackageWatts) : "--";
                    _txtPwrHero.Foreground  = (Brush)_win.Resources["TextPrimary"];
                    _txtPwrState.Text       = HomePageController.FormatAcIdleChargeStatus(s, pct);
                    _txtPwrState.Foreground = (Brush)_win.Resources["TextSecondary"];
                    _txtPwrSub.Text         = string.Format("电量 {0}% · 电池 0 W", pct >= 0 ? pct.ToString() : "--");
                }

                if (isBidir)
                {
                    _dotPwrPri.Fill = (Brush)_win.Resources["ChargeBrush"];
                    _lblPwrPri.Text = (t.FlowKind == PowerFlowKind.AcCharging)
                        ? string.Format("电池输入 +{0:F1} W", Math.Abs(t.PowerWatts))
                        : string.Format("输入峰值 +{0:F1} W", peakPosW);
                    _dotPwrSec.Fill = (Brush)_win.Resources["WarnBrush"];
                    _lblPwrSec.Text = (t.FlowKind == PowerFlowKind.DcDischarging)
                        ? string.Format("电池输出 -{0:F1} W", Math.Abs(t.PowerWatts))
                        : string.Format("输出峰值 -{0:F1} W", peakNegW);
                }
                else if (t.FlowKind == PowerFlowKind.AcCharging)
                {
                    _dotPwrPri.Fill = (Brush)_win.Resources["ChargeBrush"];
                    _lblPwrPri.Text = string.Format("电池输入 +{0:F1} W", Math.Abs(t.PowerWatts));
                    _dotPwrSec.Fill = (Brush)_win.Resources["AccentBrush"];
                    _lblPwrSec.Text = "CPU 功耗 " + cpuWStr;
                }
                else if (t.OnAc)
                {
                    _dotPwrPri.Fill = (Brush)_win.Resources["AccentBrush"];
                    _lblPwrPri.Text = "CPU 功耗 " + cpuWStr;
                    _dotPwrSec.Fill = (Brush)_win.Resources["TextMuted"];
                    _lblPwrSec.Text = "未充放电";
                }
                else
                {
                    _dotPwrPri.Fill = (Brush)_win.Resources["WarnBrush"];
                    _lblPwrPri.Text = string.Format("电池输出 -{0:F1} W", Math.Abs(t.PowerWatts));
                    _dotPwrSec.Fill = (Brush)_win.Resources["AccentBrush"];
                    _lblPwrSec.Text = "CPU 功耗 " + cpuWStr;
                }

                _mPdPort.Text = t.OnAc ? (t.PdPort > 0 ? ("USB-C " + t.PdPort) : "已接电源") : "未接电源";
                _mPdSpec.Text = (t.OnAc && t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1)
                    ? string.Format("{0:F0} V / {1:F2} A", t.PdVolts, t.PdCurrentAmps)
                    : (t.OnAc && t.PdVolts > 1.0 ? string.Format("{0:F0} V", t.PdVolts) : "--");
                _mPdCap.Text  = (t.OnAc && t.PdContractWatts > 0) ? (t.PdContractWatts + " W") : "--";

                string vStr = t.BatteryVoltsOk ? string.Format("{0:F2} V", t.BatteryVolts) : "-- V";
                string aStr = t.BatteryCurrentOk ? string.Format("{0:+0.0;-0.0;0.0} A", t.BatteryCurrentMa / 1000.0) : "-- A";
                _mBatElec.Text = vStr + " · " + aStr;

                _txtBatPctInfo.Text = (pct >= 0) ? (pct + "%") : "--";
                _txtBatHealth.Text  = (t.HealthPercent > 1.0) ? string.Format("{0:F1}%", t.HealthPercent) : "--";
                _txtBatCap.Text     = (t.FullCapMwh > 1000) ? string.Format("{0:F1} Wh", t.FullCapMwh / 1000.0) : "--";
                _txtBatCycles.Text  = (t.CycleCount > 0) ? (t.CycleCount + " 次") : "--";
            }
            else if (_activeTab == 3) // 磁盘
            {
                double totalMB = t.DiskReadMBs + t.DiskWriteMBs;
                _txtDiskHero.Text = string.Format("{0:F1}", totalMB);
                _lblDiskR.Text    = string.Format("读取 {0:F1} MB/s", t.DiskReadMBs);
                _lblDiskW.Text    = string.Format("写入 {0:F1} MB/s", t.DiskWriteMBs);
                Charts.DrawDualSparkline(_diskChartCanvas, s.DiskReadHist, accent, s.DiskWriteHist, chg, 15.0, 304, 86, " MB/s", mutedBrush, false);

                if (t.DiskCTotalGb > 1)
                {
                    double used = Math.Max(0, t.DiskCTotalGb - t.DiskCFreeGb);
                    double ratio = Math.Max(0.02, Math.Min(1.0, used / t.DiskCTotalGb));
                    _mDiskFree.Text = string.Format("可用 {0:F0} GB / {1:F0} GB", t.DiskCFreeGb, t.DiskCTotalGb);
                    _colDiskUsed.Width = new GridLength(ratio, GridUnitType.Star);
                    _colDiskFree.Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star);
                }
                else
                {
                    _mDiskFree.Text = "--";
                }
                _mDiskAct.Text = t.DiskActivePct + "%";
                _mDiskR.Text   = string.Format("{0:F1} MB/s", Math.Max(t.DiskReadMBs, GetPeak(s.DiskReadHist)));
                _mDiskW.Text   = string.Format("{0:F1} MB/s", Math.Max(t.DiskWriteMBs, GetPeak(s.DiskWriteHist)));
            }
            else // 网络
            {
                double totalKB = t.NetDownKBs + t.NetUpKBs;
                if (totalKB >= 1024)
                {
                    _txtNetHero.Text = string.Format("{0:F1}", totalKB / 1024.0);
                    _txtNetUnit.Text = "MB/s";
                }
                else
                {
                    _txtNetHero.Text = string.Format("{0:F0}", totalKB);
                    _txtNetUnit.Text = "KB/s";
                }
                _lblNetDown.Text = "下行 " + FormatRate(t.NetDownKBs);
                _lblNetUp.Text   = "上行 " + FormatRate(t.NetUpKBs);
                Charts.DrawDualSparkline(_netChartCanvas, s.NetDownHist, accent, s.NetUpHist, eco, 200.0, 304, 86, " KB/s", mutedBrush, false);

                _mNetKind.Text = string.IsNullOrEmpty(t.NetKind) ? "离线" : t.NetKind;
                _mNetLink.Text = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "--";
                _mNetDown.Text = FormatRate(Math.Max(t.NetDownKBs, GetPeak(s.NetDownHist)));
                _mNetUp.Text   = FormatRate(Math.Max(t.NetUpKBs, GetPeak(s.NetUpHist)));
            }
        }

        private static double GetPeak(double[] arr)
        {
            if (arr == null) return 0;
            double max = 0;
            for (int i = 0; i < arr.Length; i++)
                if (!double.IsNaN(arr[i]) && arr[i] > max) max = arr[i];
            return max;
        }

        private static string FormatRate(double kbs)
        {
            if (kbs >= 1024.0) return string.Format("{0:F1} MB/s", kbs / 1024.0);
            return string.Format("{0:F0} KB/s", kbs);
        }
    }
}
