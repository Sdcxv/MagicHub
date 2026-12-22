using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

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
        private readonly StackPanel[] _tabPanels;
        private readonly TextBlock _txtHero, _txtUnit, _txtSub;
        private readonly Canvas _chartCanvas;

        // Tab 0
        private readonly TextBlock _mCpuFreq, _mCpuPkg, _mCpuStapm, _mGpu3d, _mGpuDed, _mGpuShr, _mRamUsed, _mRamTotal, _mRamPct;
        // Tab 1
        private readonly TextBlock _mFanL, _mFanR;
        private readonly StackPanel _heatBarsHost;
        // Tab 2
        private readonly TextBlock _mPdPort, _mPdSpec, _mPdCap, _mAcRead, _mBatFlow, _mBatV, _mBatA, _mBatT;
        // Tab 3
        private readonly TextBlock _mDiskFree, _mDiskAct, _mDiskR, _mDiskW;
        // Tab 4
        private readonly TextBlock _mNetKind, _mNetLink, _mNetDown, _mNetUp;

        private int _activeTab = 0;
        private int _lastTab = -1;

        public MonitorPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("MonitorPage.xaml");

            ((Button)Root.FindName("BtnBack")).Click += delegate { _win.NavigateTo(PanelPage.Home); };
            ((Button)Root.FindName("BtnCopyAll")).Click += delegate
            {
                try
                {
                    Clipboard.SetText(_host.BuildAllReadingsText());
                    _host.ShowNotice("已复制全部硬件读数", false);
                }
                catch { _host.ShowNotice("复制失败", true); }
            };

            _monTabTrack  = (Grid)Root.FindName("MonTabTrack");
            _monTabPillTx = (TranslateTransform)Root.FindName("MonTabPillTx");
            _tabLabels = new[]
            {
                (TextBlock)Root.FindName("LblTabPerf"),
                (TextBlock)Root.FindName("LblTabTherm"),
                (TextBlock)Root.FindName("LblTabPwr"),
                (TextBlock)Root.FindName("LblTabDisk"),
                (TextBlock)Root.FindName("LblTabNet")
            };
            _tabPanels = new[]
            {
                (StackPanel)Root.FindName("PanelPerf"),
                (StackPanel)Root.FindName("PanelTherm"),
                (StackPanel)Root.FindName("PanelPwr"),
                (StackPanel)Root.FindName("PanelDisk"),
                (StackPanel)Root.FindName("PanelNet")
            };

            ((Button)Root.FindName("TabPerf")).Click  += delegate { SelectTab(0); };
            ((Button)Root.FindName("TabTherm")).Click += delegate { SelectTab(1); };
            ((Button)Root.FindName("TabPwr")).Click   += delegate { SelectTab(2); };
            ((Button)Root.FindName("TabDisk")).Click  += delegate { SelectTab(3); };
            ((Button)Root.FindName("TabNet")).Click   += delegate { SelectTab(4); };

            _txtHero     = (TextBlock)Root.FindName("TxtMonHero");
            _txtUnit     = (TextBlock)Root.FindName("TxtMonUnit");
            _txtSub      = (TextBlock)Root.FindName("TxtMonSub");
            _chartCanvas = (Canvas)Root.FindName("MonChartCanvas");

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

            _mDiskFree = (TextBlock)Root.FindName("MDiskFree");
            _mDiskAct  = (TextBlock)Root.FindName("MDiskAct");
            _mDiskR    = (TextBlock)Root.FindName("MDiskR");
            _mDiskW    = (TextBlock)Root.FindName("MDiskW");

            _mNetKind = (TextBlock)Root.FindName("MNetKind");
            _mNetLink = (TextBlock)Root.FindName("MNetLink");
            _mNetDown = (TextBlock)Root.FindName("MNetDown");
            _mNetUp   = (TextBlock)Root.FindName("MNetUp");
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

            double trackW = _monTabTrack.ActualWidth > 40 ? _monTabTrack.ActualWidth : 322.0;
            double targetX = (trackW / 5.0) * _activeTab;
            if (_lastTab >= 0 && _lastTab != _activeTab && _win.IsVisible && PanelWindow.AnimationsAllowed)
            {
                CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                _monTabPillTx.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(165)) { EasingFunction = ease });
            }
            else
            {
                _monTabPillTx.BeginAnimation(TranslateTransform.XProperty, null);
                _monTabPillTx.X = targetX;
            }
            _lastTab = _activeTab;

            HardwareTelemetry t = s.Telemetry;
            Color accent = (Color)_win.Resources["AccentColor"];
            Color turbo  = (Color)_win.Resources["TurboColor"];
            Color warn   = (Color)_win.Resources["WarnColor"];
            Color chg    = (Color)_win.Resources["ChargeColor"];

            if (_activeTab == 0) // 性能
            {
                _txtHero.Text = t.CpuLoadPct.ToString();
                _txtUnit.Text = "%";
                _txtSub.Text  = "处理器 60 秒占用";
                Color c = (s.PerfTier == PerfTier.FullBoost) ? turbo : accent;
                Charts.DrawSparkline(_chartCanvas, s.CpuLoadHist, c, 0, 100, false, 300, 68);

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

                int maxT = t.CpuTempC;
                for (int i = 0; i < items.Count; i++) if (items[i].TempC > maxT) maxT = items[i].TempC;

                _txtHero.Text = (maxT > 0) ? maxT.ToString() : "--";
                _txtUnit.Text = "℃";
                _txtSub.Text  = "最高温区 60 秒趋势";
                Charts.DrawSparkline(_chartCanvas, s.TempHist, (maxT >= 75) ? turbo : warn, 30, 100, false, 300, 68);

                _mFanL.Text = (t.Fan0Rpm >= 0) ? (t.Fan0Rpm + " 转") : "--";
                _mFanR.Text = (t.Fan1Rpm >= 0) ? (t.Fan1Rpm + " 转") : "--";

                Charts.RenderHeatBars(
                    _heatBarsHost, items,
                    (Brush)_win.Resources["AccentBrush"],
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
                _txtSub.Text  = showSys ? "整机功耗 60 秒趋势" : "封装功耗 60 秒趋势";
                Charts.DrawSparkline(_chartCanvas, s.PowerHist, (t.FlowKind == PowerFlowKind.AcCharging) ? chg : accent, 0, 50, true, 300, 68);

                _mPdPort.Text = t.OnAc ? (t.PdPort > 0 ? ("USB-C " + t.PdPort) : "已接电源") : "未接电源";
                _mPdSpec.Text = (t.OnAc && t.PdVolts > 1.0 && t.PdCurrentAmps > 0.1)
                    ? string.Format("{0:F0} V / {1:F2} A", t.PdVolts, t.PdCurrentAmps)
                    : (t.OnAc && t.PdVolts > 1.0 ? string.Format("{0:F0} V", t.PdVolts) : "--");
                _mPdCap.Text  = (t.OnAc && t.PdContractWatts > 0) ? (t.PdContractWatts + " W") : "--";
                _mAcRead.Text = (t.OnAc && t.AcInputWatts > 0) ? string.Format("{0:F0} W", t.AcInputWatts) : "--";

                _mBatFlow.Text = (t.FlowKind == PowerFlowKind.AcCharging) ? string.Format("充电 +{0:F1} W", Math.Abs(t.PowerWatts))
                               : (t.FlowKind == PowerFlowKind.AcBypass)   ? "插电直供"
                                                                          : string.Format("放电 -{0:F1} W", Math.Abs(t.PowerWatts));
                _mBatV.Text = (t.BatteryVolts > 1.0) ? string.Format("{0:F2} V", t.BatteryVolts) : "--";
                _mBatA.Text = (t.BatteryVolts > 1.0) ? string.Format("{0:+0.00;-0.00;0.00} A", t.BatteryCurrentMa / 1000.0) : "--";
                _mBatT.Text = (t.BatteryTempC > 0) ? (t.BatteryTempC + " ℃") : "--";
            }
            else if (_activeTab == 3) // 存储
            {
                double totalMB = t.DiskReadMBs + t.DiskWriteMBs;
                _txtHero.Text = string.Format("{0:F1}", totalMB);
                _txtUnit.Text = "MB/s";
                _txtSub.Text  = "系统盘读写 60 秒趋势";
                Charts.DrawSparkline(_chartCanvas, s.DiskHist, accent, 0, 20, true, 300, 68);

                _mDiskFree.Text = (t.DiskCTotalGb > 1) ? string.Format("{0:F0} / {1:F0} GB", t.DiskCFreeGb, t.DiskCTotalGb) : "--";
                _mDiskAct.Text  = t.DiskActivePct + "%";
                _mDiskR.Text    = string.Format("{0:F1} MB/s", t.DiskReadMBs);
                _mDiskW.Text    = string.Format("{0:F1} MB/s", t.DiskWriteMBs);
            }
            else // 网络
            {
                double totalKB = t.NetDownKBs + t.NetUpKBs;
                if (totalKB >= 1024)
                {
                    _txtHero.Text = string.Format("{0:F1}", totalKB / 1024.0);
                    _txtUnit.Text = "MB/s";
                }
                else
                {
                    _txtHero.Text = string.Format("{0:F0}", totalKB);
                    _txtUnit.Text = "KB/s";
                }
                _txtSub.Text = "网络吞吐 60 秒趋势";
                Charts.DrawSparkline(_chartCanvas, s.NetHist, accent, 0, 500, true, 300, 68);

                _mNetKind.Text = string.IsNullOrEmpty(t.NetKind) ? "离线" : t.NetKind;
                _mNetLink.Text = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "--";
                _mNetDown.Text = FormatRate(t.NetDownKBs);
                _mNetUp.Text   = FormatRate(t.NetUpKBs);
            }
        }

        private static string FormatRate(double kbs)
        {
            if (kbs >= 1024.0) return string.Format("{0:F2} MB/s", kbs / 1024.0);
            return string.Format("{0:F0} KB/s", kbs);
        }
    }
}
