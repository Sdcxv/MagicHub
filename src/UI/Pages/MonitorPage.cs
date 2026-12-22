using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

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

        // Tab 0: 核心
        private readonly TextBlock _mCpuFreq, _mCpuPkg, _mCpuStapm, _mGpu3d, _mGpuDed, _mGpuShr, _mRamUsed, _mRamTotal, _mRamPct;
        // Tab 1: 散热
        private readonly TextBlock _mFanL, _mFanR;
        private readonly StackPanel _heatBarsHost;
        // Tab 2: 供电
        private readonly TextBlock _mPdPort, _mPdSpec, _mPdCap, _mAcRead, _mBatFlow, _mBatV, _mBatA, _mBatT;
        // Tab 3: 盘网
        private readonly TextBlock _txtDiskHero, _mDiskFree, _mDiskAct, _mDiskR, _mDiskW;
        private readonly TextBlock _txtNetHero, _txtNetUnit, _mNetKind, _mNetLink, _mNetDown, _mNetUp;
        private readonly Canvas _diskChartCanvas, _netChartCanvas;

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
                PanelWindow.MoveSegmentedPill(_monTabTrack, _monTabPillTx, 4, _activeTab, false, 324.0);
            };
            _tabLabels = new[]
            {
                (TextBlock)Root.FindName("LblTabCore"),
                (TextBlock)Root.FindName("LblTabTherm"),
                (TextBlock)Root.FindName("LblTabPwr"),
                (TextBlock)Root.FindName("LblTabIo")
            };
            _tabPanels = new FrameworkElement[]
            {
                (FrameworkElement)Root.FindName("PanelCore"),
                (FrameworkElement)Root.FindName("PanelTherm"),
                (FrameworkElement)Root.FindName("PanelPwr"),
                (FrameworkElement)Root.FindName("PanelIo")
            };

            ((Button)Root.FindName("TabCore")).Click  += delegate { SelectTab(0); };
            ((Button)Root.FindName("TabTherm")).Click += delegate { SelectTab(1); };
            ((Button)Root.FindName("TabPwr")).Click   += delegate { SelectTab(2); };
            ((Button)Root.FindName("TabIo")).Click    += delegate { SelectTab(3); };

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

            _mPdPort  = (TextBlock)Root.FindName("MPdPort");
            _mPdSpec  = (TextBlock)Root.FindName("MPdSpec");
            _mPdCap   = (TextBlock)Root.FindName("MPdCap");
            _mAcRead  = (TextBlock)Root.FindName("MAcRead");
            _mBatFlow = (TextBlock)Root.FindName("MBatFlow");
            _mBatV    = (TextBlock)Root.FindName("MBatV");
            _mBatA    = (TextBlock)Root.FindName("MBatA");
            _mBatT    = (TextBlock)Root.FindName("MBatT");

            _txtDiskHero     = (TextBlock)Root.FindName("TxtDiskHero");
            _diskChartCanvas = (Canvas)Root.FindName("DiskChartCanvas");
            _mDiskFree       = (TextBlock)Root.FindName("MDiskFree");
            _mDiskAct        = (TextBlock)Root.FindName("MDiskAct");
            _mDiskR          = (TextBlock)Root.FindName("MDiskR");
            _mDiskW          = (TextBlock)Root.FindName("MDiskW");

            _txtNetHero     = (TextBlock)Root.FindName("TxtNetHero");
            _txtNetUnit     = (TextBlock)Root.FindName("TxtNetUnit");
            _netChartCanvas = (Canvas)Root.FindName("NetChartCanvas");
            _mNetKind       = (TextBlock)Root.FindName("MNetKind");
            _mNetLink       = (TextBlock)Root.FindName("MNetLink");
            _mNetDown       = (TextBlock)Root.FindName("MNetDown");
            _mNetUp         = (TextBlock)Root.FindName("MNetUp");
        }

        public void SelectTab(int idx)
        {
            _activeTab = Math.Max(0, Math.Min(3, idx));
            _win.RenderFromHostSnapshot();
        }

        public void Render(HubState s)
        {
            for (int i = 0; i < 4; i++)
            {
                _tabPanels[i].Visibility = (i == _activeTab) ? Visibility.Visible : Visibility.Collapsed;
                _tabLabels[i].Foreground = (Brush)_win.Resources[(i == _activeTab) ? "TextPrimary" : "TextSecondary"];
                _tabLabels[i].FontWeight = (i == _activeTab) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            _sharedHeroCard.Visibility = (_activeTab == 3) ? Visibility.Collapsed : Visibility.Visible;

            bool animateTab = (_lastTab >= 0 && _lastTab != _activeTab && _win.IsVisible && PanelWindow.AnimationsAllowed);
            PanelWindow.MoveSegmentedPill(_monTabTrack, _monTabPillTx, 4, _activeTab, animateTab, 324.0);
            _lastTab = _activeTab;

            HardwareTelemetry t = s.Telemetry;
            Color accent = (Color)_win.Resources["AccentColor"];
            Color turbo  = (Color)_win.Resources["TurboColor"];
            Color warn   = (Color)_win.Resources["WarnColor"];
            Brush mutedBrush = (Brush)_win.Resources["TextMuted"];

            if (_activeTab == 0) // 核心
            {
                _txtHero.Text = t.CpuLoadPct.ToString();
                _txtUnit.Text = "%";
                _txtSub.Text  = "处理器占用";
                Color c = (s.PerfTier == PerfTier.FullBoost) ? turbo : accent;
                Charts.DrawSparkline(_chartCanvas, s.CpuLoadHist, c, 0, 100, false, 304, 58, "%", mutedBrush);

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
                {
                    for (int i = 0; i < items.Count; i++) if (items[i].TempC > heroT) heroT = items[i].TempC;
                }

                _txtHero.Text = (heroT > 0) ? heroT.ToString() : "--";
                _txtUnit.Text = "℃";
                _txtSub.Text  = "处理器温度";
                Charts.DrawSparkline(_chartCanvas, s.TempHist, (heroT >= 75) ? turbo : warn, 30, 100, false, 304, 58, "℃", mutedBrush);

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
            else if (_activeTab == 2) // 供电
            {
                bool showSys = !t.OnAc && t.SystemWatts > 0.2;
                double w = showSys ? t.SystemWatts : t.CpuPackageWatts;
                _txtHero.Text = (w > 0.05) ? string.Format("{0:F1}", w) : "--";
                _txtUnit.Text = "W";
                _txtSub.Text  = showSys ? "整机功耗" : "CPU 功耗";
                Charts.DrawSparkline(_chartCanvas, s.PowerHist, showSys ? warn : accent, 0, 50, true, 304, 58, " W", mutedBrush);

                _mPdPort.Text = t.OnAc ? (t.PdPort > 0 ? ("USB-C " + t.PdPort) : "已接电源") : "未接电源";
                _mPdSpec.Text = (t.OnAc && t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1)
                    ? string.Format("{0:F0} V / {1:F2} A", t.PdVolts, t.PdCurrentAmps)
                    : (t.OnAc && t.PdVolts > 1.0 ? string.Format("{0:F0} V", t.PdVolts) : "--");
                _mPdCap.Text  = (t.OnAc && t.PdContractWatts > 0) ? (t.PdContractWatts + " W") : "--";
                _mAcRead.Text = (t.OnAc && t.AcInputWatts > 0) ? string.Format("{0:F0} W", t.AcInputWatts) : "--";

                int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
                _mBatFlow.Text = (t.FlowKind == PowerFlowKind.AcCharging) ? string.Format("充电 {0:F1} W", Math.Abs(t.PowerWatts))
                               : t.OnAc                                   ? HomePageController.FormatAcIdleChargeStatus(s, pct)
                                                                          : string.Format("放电 {0:F1} W", Math.Abs(t.PowerWatts));
                _mBatV.Text = t.BatteryVoltsOk ? string.Format("{0:F2} V", t.BatteryVolts) : "--";
                _mBatA.Text = t.BatteryCurrentOk ? string.Format("{0:+0.00;-0.00;0.00} A", t.BatteryCurrentMa / 1000.0) : "--";
                _mBatT.Text = (t.BatteryTempC > 0) ? (t.BatteryTempC + " ℃") : "--";
            }
            else // 盘网
            {
                double totalMB = t.DiskReadMBs + t.DiskWriteMBs;
                _txtDiskHero.Text = string.Format("{0:F1}", totalMB);
                Charts.DrawSparkline(_diskChartCanvas, s.DiskHist, accent, 0, 20, true, 304, 44, " MB/s", mutedBrush);

                _mDiskFree.Text = (t.DiskCTotalGb > 1) ? string.Format("{0:F0} GB", t.DiskCFreeGb) : "--";
                _mDiskAct.Text  = t.DiskActivePct + "%";
                _mDiskR.Text    = string.Format("{0:F1} MB/s", t.DiskReadMBs);
                _mDiskW.Text    = string.Format("{0:F1} MB/s", t.DiskWriteMBs);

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
                Charts.DrawSparkline(_netChartCanvas, s.NetHist, accent, 0, 500, true, 304, 44, " KB/s", mutedBrush);

                _mNetKind.Text = string.IsNullOrEmpty(t.NetKind) ? "离线" : t.NetKind;
                _mNetLink.Text = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "--";
                _mNetDown.Text = FormatRate(t.NetDownKBs);
                _mNetUp.Text   = FormatRate(t.NetUpKBs);
            }
        }

        private static string FormatRate(double kbs)
        {
            if (kbs >= 1024.0) return string.Format("{0:F1} MB/s", kbs / 1024.0);
            return string.Format("{0:F0} KB/s", kbs);
        }
    }
}
