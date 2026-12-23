using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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

        private readonly Grid _heroContent, _detailContent;
        private readonly StackPanel _heroSinglePanel, _heroDualPair, _monLegendRow;
        private readonly Ellipse _dotDualA, _dotDualB, _dotLegendPri, _dotLegendSec;
        private readonly TextBlock _lblDualA, _txtDualAVal, _txtDualAUnit, _lblDualB, _txtDualBVal, _txtDualBUnit;
        private readonly TextBlock _txtHeroKind, _txtHeroVal, _txtHeroUnit, _txtHeroRightTop, _txtHeroRightSub;
        private readonly TextBlock _lblLegendPri, _lblLegendSec;
        private readonly Canvas _chartCanvas;

        // Tab 0: 性能
        private readonly TextBlock _lblMCpuMid, _lblMCpuRight, _mCpuFreq, _mCpuPkg, _mCpuStapm;
        private readonly TextBlock _lblMonGpuTitle, _lblMonGpuCol0, _lblMonGpuDed, _lblMonGpuShr, _mGpu3d, _mGpuDed, _mGpuShr;
        private readonly TextBlock _mRamUsed, _mRamTotal, _mRamPct;

        // Tab 1: 散热
        private readonly Grid _panelLaptopTherm, _panelDesktopTherm;
        private readonly TextBlock _mFanL, _mFanR, _txtThermEmpty, _txtDeskThermEmpty;
        private readonly StackPanel _heatBarsHost, _deskTempBarsHost, _deskFanBarsHost;

        // Tab 2: 供电
        private readonly Grid _panelLaptopPowerDetail, _panelDesktopPowerDetail;
        private readonly TextBlock _mPdPort, _mPdSpec, _mPdCap, _mBatElec;
        private readonly TextBlock _txtBatPctInfo, _txtBatHealth, _txtBatCap, _txtBatCycles;
        private readonly TextBlock _mDeskCpuPkg, _lblDeskPl1, _mDeskPl1, _lblDeskPl2, _mDeskPl2;
        private readonly StackPanel _blockDeskGpuPower;
        private readonly Border _divDeskPower;
        private readonly RowDefinition _rowDeskGpuPower;
        private readonly TextBlock _lblDeskGpuTitle, _mDeskGpuPwr, _lblDeskGpuMid, _mDeskGpuMid, _mDeskGpuShare;
        private readonly ColumnDefinition _colPwrCpuShare, _colPwrGpuShare;
        private readonly TextBlock _txtShareLeft, _txtShareRight;

        // Tab 3: 磁盘
        private readonly TextBlock _mDiskPct, _mDiskUsed, _mDiskFree, _mDiskTotal, _mDiskAct, _mDiskR, _mDiskW;
        private readonly ColumnDefinition _colDiskUsed, _colDiskFree;
        private readonly Border _barDiskUsed;

        // Tab 4: 网络
        private readonly TextBlock _mNetShare, _mNetKind, _mNetLink, _mNetDown, _mNetUp;
        private readonly ColumnDefinition _colNetDown, _colNetUp;
        private readonly Grid _barNetRatioGrid;

        private int _activeTab = 0;
        private int _lastTab = -1;
        private bool _pendingTabIntro = false;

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

            _heroContent     = (Grid)Root.FindName("MonHeroContent");
            _detailContent   = (Grid)Root.FindName("MonDetailContent");
            _heroSinglePanel = (StackPanel)Root.FindName("HeroSinglePanel");
            _heroDualPair    = (StackPanel)Root.FindName("HeroDualPair");
            _monLegendRow    = (StackPanel)Root.FindName("MonLegendRow");
            _dotDualA        = (Ellipse)Root.FindName("DotDualA");
            _dotDualB        = (Ellipse)Root.FindName("DotDualB");
            _lblDualA        = (TextBlock)Root.FindName("LblDualA");
            _txtDualAVal     = (TextBlock)Root.FindName("TxtDualAVal");
            _txtDualAUnit    = (TextBlock)Root.FindName("TxtDualAUnit");
            _lblDualB        = (TextBlock)Root.FindName("LblDualB");
            _txtDualBVal     = (TextBlock)Root.FindName("TxtDualBVal");
            _txtDualBUnit    = (TextBlock)Root.FindName("TxtDualBUnit");
            _txtHeroKind     = (TextBlock)Root.FindName("TxtHeroKind");
            _txtHeroVal      = (TextBlock)Root.FindName("TxtHeroVal");
            _txtHeroUnit     = (TextBlock)Root.FindName("TxtHeroUnit");
            _txtHeroRightTop = (TextBlock)Root.FindName("TxtHeroRightTop");
            _txtHeroRightSub = (TextBlock)Root.FindName("TxtHeroRightSub");
            _dotLegendPri    = (Ellipse)Root.FindName("DotLegendPri");
            _lblLegendPri    = (TextBlock)Root.FindName("LblLegendPri");
            _dotLegendSec    = (Ellipse)Root.FindName("DotLegendSec");
            _lblLegendSec    = (TextBlock)Root.FindName("LblLegendSec");
            _chartCanvas     = (Canvas)Root.FindName("MonChartCanvas");

            _lblMCpuMid     = (TextBlock)Root.FindName("LblMCpuMid");
            _lblMCpuRight   = (TextBlock)Root.FindName("LblMCpuRight");
            _mCpuFreq       = (TextBlock)Root.FindName("MCpuFreq");
            _mCpuPkg        = (TextBlock)Root.FindName("MCpuPkg");
            _mCpuStapm      = (TextBlock)Root.FindName("MCpuStapm");
            _lblMonGpuTitle = (TextBlock)Root.FindName("LblMonGpuTitle");
            _lblMonGpuCol0  = (TextBlock)Root.FindName("LblMonGpuCol0");
            _lblMonGpuDed   = (TextBlock)Root.FindName("LblMonGpuDed");
            _lblMonGpuShr   = (TextBlock)Root.FindName("LblMonGpuShr");
            _mGpu3d         = (TextBlock)Root.FindName("MGpu3d");
            _mGpuDed        = (TextBlock)Root.FindName("MGpuDed");
            _mGpuShr        = (TextBlock)Root.FindName("MGpuShr");
            _mRamUsed       = (TextBlock)Root.FindName("MRamUsed");
            _mRamTotal      = (TextBlock)Root.FindName("MRamTotal");
            _mRamPct        = (TextBlock)Root.FindName("MRamPct");

            _panelLaptopTherm  = (Grid)Root.FindName("PanelLaptopTherm");
            _panelDesktopTherm = (Grid)Root.FindName("PanelDesktopTherm");
            _mFanL             = (TextBlock)Root.FindName("MFanL");
            _mFanR             = (TextBlock)Root.FindName("MFanR");
            _heatBarsHost      = (StackPanel)Root.FindName("HeatBarsHost");
            _txtThermEmpty     = (TextBlock)Root.FindName("TxtThermEmpty");
            _deskTempBarsHost  = (StackPanel)Root.FindName("DeskTempBarsHost");
            _deskFanBarsHost   = (StackPanel)Root.FindName("DeskFanBarsHost");
            _txtDeskThermEmpty = (TextBlock)Root.FindName("TxtDeskThermEmpty");

            _panelLaptopPowerDetail  = (Grid)Root.FindName("PanelLaptopPowerDetail");
            _panelDesktopPowerDetail = (Grid)Root.FindName("PanelDesktopPowerDetail");
            _mPdPort        = (TextBlock)Root.FindName("MPdPort");
            _mPdSpec        = (TextBlock)Root.FindName("MPdSpec");
            _mPdCap         = (TextBlock)Root.FindName("MPdCap");
            _mBatElec       = (TextBlock)Root.FindName("MBatElec");
            _txtBatPctInfo  = (TextBlock)Root.FindName("TxtBatPctInfo");
            _txtBatHealth   = (TextBlock)Root.FindName("TxtBatHealth");
            _txtBatCap      = (TextBlock)Root.FindName("TxtBatCap");
            _txtBatCycles   = (TextBlock)Root.FindName("TxtBatCycles");
            _mDeskCpuPkg    = (TextBlock)Root.FindName("MDeskCpuPkg");
            _lblDeskPl1     = (TextBlock)Root.FindName("LblDeskPl1");
            _mDeskPl1       = (TextBlock)Root.FindName("MDeskPl1");
            _lblDeskPl2     = (TextBlock)Root.FindName("LblDeskPl2");
            _mDeskPl2       = (TextBlock)Root.FindName("MDeskPl2");
            _blockDeskGpuPower = (StackPanel)Root.FindName("BlockDeskGpuPower");
            _divDeskPower      = (Border)Root.FindName("DivDeskPower");
            _rowDeskGpuPower   = (RowDefinition)Root.FindName("RowDeskGpuPower");
            _lblDeskGpuTitle = (TextBlock)Root.FindName("LblDeskGpuTitle");
            _mDeskGpuPwr    = (TextBlock)Root.FindName("MDeskGpuPwr");
            _lblDeskGpuMid  = (TextBlock)Root.FindName("LblDeskGpuMid");
            _mDeskGpuMid    = (TextBlock)Root.FindName("MDeskGpuMid");
            _mDeskGpuShare  = (TextBlock)Root.FindName("MDeskGpuShare");
            _colPwrCpuShare = (ColumnDefinition)Root.FindName("ColPwrCpuShare");
            _colPwrGpuShare = (ColumnDefinition)Root.FindName("ColPwrGpuShare");
            _txtShareLeft   = (TextBlock)Root.FindName("TxtShareLeft");
            _txtShareRight  = (TextBlock)Root.FindName("TxtShareRight");

            _mDiskPct    = (TextBlock)Root.FindName("MDiskPct");
            _mDiskUsed   = (TextBlock)Root.FindName("MDiskUsed");
            _mDiskFree   = (TextBlock)Root.FindName("MDiskFree");
            _mDiskTotal  = (TextBlock)Root.FindName("MDiskTotal");
            _mDiskAct    = (TextBlock)Root.FindName("MDiskAct");
            _mDiskR      = (TextBlock)Root.FindName("MDiskR");
            _mDiskW      = (TextBlock)Root.FindName("MDiskW");
            _colDiskUsed = (ColumnDefinition)Root.FindName("ColDiskUsed");
            _colDiskFree = (ColumnDefinition)Root.FindName("ColDiskFree");
            _barDiskUsed = (Border)Root.FindName("BarDiskUsed");

            _mNetShare       = (TextBlock)Root.FindName("MNetShare");
            _mNetKind        = (TextBlock)Root.FindName("MNetKind");
            _mNetLink        = (TextBlock)Root.FindName("MNetLink");
            _mNetDown        = (TextBlock)Root.FindName("MNetDown");
            _mNetUp          = (TextBlock)Root.FindName("MNetUp");
            _colNetDown      = (ColumnDefinition)Root.FindName("ColNetDown");
            _colNetUp        = (ColumnDefinition)Root.FindName("ColNetUp");
            _barNetRatioGrid = (Grid)Root.FindName("BarNetRatioGrid");
        }

        public void SelectTab(int idx)
        {
            int next = Math.Max(0, Math.Min(4, idx));
            if (next != _activeTab)
            {
                _pendingTabIntro = true;
                _activeTab = next;
            }
            _win.RenderFromHostSnapshot();
        }

        public void OnNavigatedTo()
        {
            _pendingTabIntro = true;
        }

        public void Render(HubState s)
        {
            Brush priBrush   = (Brush)_win.Resources["TextPrimary"];
            Brush secBrush   = (Brush)_win.Resources["TextSecondary"];
            Brush mutedBrush = (Brush)_win.Resources["TextMuted"];

            for (int i = 0; i < 5; i++)
            {
                _tabPanels[i].Visibility = (i == _activeTab) ? Visibility.Visible : Visibility.Collapsed;
                _tabLabels[i].Foreground = (i == _activeTab) ? priBrush : secBrush;
                _tabLabels[i].FontWeight = (i == _activeTab) ? FontWeights.SemiBold : FontWeights.Normal;
            }

            bool tabChanged = (_lastTab >= 0 && _lastTab != _activeTab);
            bool animateTab = (tabChanged && _win.IsVisible && PanelWindow.AnimationsAllowed);
            double slideDx = (_lastTab >= 0 && _activeTab > _lastTab) ? 12 : -12;
            PanelWindow.MoveSegmentedPill(_monTabTrack, _monTabPillTx, 5, _activeTab, animateTab, 324.0);
            _lastTab = _activeTab;

            bool playIntro = (_pendingTabIntro && _win.IsVisible && PanelWindow.AnimationsAllowed);
            _pendingTabIntro = false;

            if (playIntro)
            {
                FluentAnim.SlideFadeIn(_heroContent, tabChanged ? slideDx * 0.6 : 0, tabChanged ? 0 : 6, 200, true);
                FluentAnim.SlideFadeIn(_detailContent, tabChanged ? slideDx : 0, tabChanged ? 0 : 8, 220, true);
            }

            HardwareTelemetry t = s.Telemetry;
            Color accent   = (Color)_win.Resources["AccentColor"];
            Color turbo    = (Color)_win.Resources["TurboColor"];
            Color warn     = (Color)_win.Resources["WarnColor"];
            Color chg      = (Color)_win.Resources["ChargeColor"];
            Color eco      = (Color)_win.Resources["EcoColor"];
            Color gpuCol   = (Color)_win.Resources["GpuColor"];
            Color gpuTempC = (Color)_win.Resources["GpuTempColor"];

            Brush accentBrush  = (Brush)_win.Resources["AccentBrush"];
            Brush turboBrush   = (Brush)_win.Resources["TurboBrush"];
            Brush warnBrush    = (Brush)_win.Resources["WarnBrush"];
            Brush chgBrush     = (Brush)_win.Resources["ChargeBrush"];
            Brush ecoBrush     = (Brush)_win.Resources["EcoBrush"];
            Brush gpuBrush     = (Brush)_win.Resources["GpuBrush"];
            Brush gpuTempBrush = (Brush)_win.Resources["GpuTempBrush"];
            Brush hotspotBrush = (Brush)_win.Resources["HotspotBrush"];
            Brush pumpBrush    = (Brush)_win.Resources["PumpBarBrush"];
            Brush trackBg      = (Brush)_win.Resources["TrackBg"];

            bool hasBat = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            GpuSample dg = (!hasBat && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete) ? s.PrimaryGpu : null;

            _heroSinglePanel.Visibility = Visibility.Visible;
            _heroDualPair.Visibility    = Visibility.Collapsed;
            _monLegendRow.Visibility    = Visibility.Visible;

            if (_activeTab == 0) // 性能
            {
                if (dg != null)
                {
                    string shortName = HomePageController.FormatShortGpuName(dg.Name);
                    _heroSinglePanel.Visibility = Visibility.Collapsed;
                    _heroDualPair.Visibility    = Visibility.Visible;
                    _monLegendRow.Visibility    = Visibility.Hidden;

                    _dotDualA.Fill     = accentBrush;
                    _lblDualA.Text     = "CPU";
                    _txtDualAVal.Text  = t.CpuLoadPct.ToString();
                    _txtDualAUnit.Text = "%";

                    _dotDualB.Fill     = gpuBrush;
                    _lblDualB.Text     = shortName;
                    _txtDualBVal.Text  = dg.Load3dPct.ToString();
                    _txtDualBUnit.Text = "%";

                    _txtHeroRightTop.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
                    _txtHeroRightTop.Foreground = priBrush;
                    _txtHeroRightSub.Text = (dg.CoreClockMHz > 0) ? (dg.CoreClockMHz + " MHz") : (dg.PowerWatts >= 0.5 ? string.Format("{0:F1} W", dg.PowerWatts) : "");
                    _txtHeroRightSub.Foreground = priBrush;

                    Charts.DrawDualSeries(_chartCanvas, s.GpuLoadHist, gpuCol, s.CpuLoadHist, accent, 0, 100, false, 304, 60, "%", mutedBrush, true);

                    _lblMCpuMid.Text   = "功耗";
                    _lblMCpuRight.Text = "温度";
                    _mCpuFreq.Text     = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
                    _mCpuPkg.Text      = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
                    _mCpuStapm.Text    = (t.CpuTempC > 0) ? (t.CpuTempC + " °C") : "--";

                    _lblMonGpuTitle.Text = shortName;
                    _lblMonGpuCol0.Text  = "频率";
                    _mGpu3d.Text         = (dg.CoreClockMHz > 0) ? (dg.CoreClockMHz + " MHz") : (dg.Load3dPct + "%");
                    if (dg.CoreVoltageMv > 0)
                    {
                        _lblMonGpuDed.Text = "电压";
                        _mGpuDed.Text      = dg.CoreVoltageMv + " mV";
                    }
                    else
                    {
                        _lblMonGpuDed.Text = "功耗";
                        _mGpuDed.Text      = (dg.PowerWatts >= 0.5) ? string.Format("{0:F1} W", dg.PowerWatts) : "--";
                    }
                    _lblMonGpuShr.Text = "显存";
                    if (dg.VramTotalMb > 0)
                        _mGpuShr.Text = string.Format("{0:F1}/{1:F0} GB", dg.VramUsedMb / 1024.0, dg.VramTotalMb / 1024.0);
                    else if (dg.VramUsedMb > 0)
                        _mGpuShr.Text = string.Format("{0:F1} GB", dg.VramUsedMb / 1024.0);
                    else
                        _mGpuShr.Text = "--";
                }
                else
                {
                    Color c = (s.PerfTier == PerfTier.FullBoost) ? turbo : accent;
                    Brush cb = (s.PerfTier == PerfTier.FullBoost) ? turboBrush : accentBrush;

                    _txtHeroKind.Text = "处理器占用";
                    _txtHeroVal.Text = t.CpuLoadPct.ToString();
                    _txtHeroVal.Foreground = priBrush;
                    _txtHeroUnit.Text = "%";
                    _txtHeroRightTop.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
                    _txtHeroRightTop.Foreground = priBrush;
                    _txtHeroRightSub.Text = (t.CpuPackageWatts > 0.05) ? string.Format("CPU 功耗 {0:F1} W", t.CpuPackageWatts) : "";
                    _txtHeroRightSub.Foreground = mutedBrush;

                    _dotLegendPri.Fill = cb;
                    _lblLegendPri.Text = string.Format("处理器 {0}%", t.CpuLoadPct);
                    _dotLegendSec.Fill = mutedBrush;
                    _lblLegendSec.Text = string.Format("核显 {0}% · 内存 {1}%", t.GpuLoadPct, t.RamLoadPct);

                    Charts.DrawSparkline(_chartCanvas, s.CpuLoadHist, c, 0, 100, false, 304, 60, "%", mutedBrush);

                    _lblMCpuMid.Text   = "CPU 功耗";
                    _lblMCpuRight.Text = "功率上限";
                    _mCpuFreq.Text     = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
                    _mCpuPkg.Text      = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
                    int limW = 0;
                    if (s.Smu != null && s.Smu.Ok && s.Smu.EffectiveSustainedLimitW > 0.5)
                        limW = (int)Math.Round(s.Smu.EffectiveSustainedLimitW);
                    else if (s.Capabilities.HasFlag(DeviceCapabilities.HasChargeLimit) && s.PerfTier != PerfTier.QuietMeeting)
                        limW = t.StapmLimitW;
                    _mCpuStapm.Text    = (limW > 0) ? (limW + " W") : "--";

                    _lblMonGpuTitle.Text = "核显";
                    _lblMonGpuCol0.Text  = "图形占用";
                    _lblMonGpuDed.Text   = "专用显存";
                    _lblMonGpuShr.Text   = "共享内存";
                    _mGpu3d.Text  = t.GpuLoadPct + "%";
                    _mGpuDed.Text = (t.GpuDedMemMb > 0) ? (t.GpuDedMemMb + " MB") : "--";
                    _mGpuShr.Text = (t.GpuSharedMemMb > 0) ? (t.GpuSharedMemMb + " MB") : "--";
                }

                _mRamUsed.Text  = (t.RamUsedGb > 0.1) ? string.Format("{0:F1} GB", t.RamUsedGb) : "--";
                _mRamTotal.Text = (t.RamTotalGb > 0.1) ? string.Format("{0:F1} GB", t.RamTotalGb) : "--";
                _mRamPct.Text   = (t.RamTotalGb > 0.1) ? (t.RamLoadPct + "%") : "--";
            }
            else if (_activeTab == 1) // 散热
            {
                _panelLaptopTherm.Visibility  = hasBat ? Visibility.Visible : Visibility.Collapsed;
                _panelDesktopTherm.Visibility = hasBat ? Visibility.Collapsed : Visibility.Visible;

                if (!hasBat)
                {
                    RenderDesktopThermal(s, t, dg, warn, gpuTempC, priBrush, secBrush, mutedBrush, warnBrush, gpuTempBrush, hotspotBrush, accentBrush, gpuBrush, pumpBrush, trackBg, playIntro);
                    return;
                }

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

                bool isHot = heroT >= 85;
                _txtHeroKind.Text = "处理器温度";
                _txtHeroVal.Text = (heroT > 0) ? heroT.ToString() : "--";
                _txtHeroVal.Foreground = isHot ? turboBrush : priBrush;
                _txtHeroUnit.Text = "℃";
                int fanMax = Math.Max(t.Fan0Rpm, t.Fan1Rpm);
                _txtHeroRightTop.Text = (fanMax < 0) ? "--" : (fanMax == 0 ? "风扇停转" : (fanMax + " RPM"));
                _txtHeroRightTop.Foreground = priBrush;
                _txtHeroRightSub.Text = (items.Count > 0) ? string.Format("{0} 个温区在线", items.Count) : "";
                _txtHeroRightSub.Foreground = mutedBrush;

                _dotLegendPri.Fill = isHot ? turboBrush : warnBrush;
                _lblLegendPri.Text = (heroT > 0) ? string.Format("当前 {0} ℃", heroT) : "当前 --";
                _dotLegendSec.Fill = mutedBrush;
                _lblLegendSec.Text = (t.BatteryTempC > 0) ? string.Format("电芯 {0} ℃", t.BatteryTempC) : "60 秒曲线";

                Charts.DrawSparkline(_chartCanvas, s.TempHist, isHot ? turbo : warn, 30, 100, false, 304, 60, "℃", mutedBrush);

                _mFanL.Text = (t.Fan0Rpm < 0) ? "--" : (t.Fan0Rpm == 0 ? "停转" : (t.Fan0Rpm + " RPM"));
                _mFanR.Text = (t.Fan1Rpm < 0) ? "--" : (t.Fan1Rpm == 0 ? "停转" : (t.Fan1Rpm + " RPM"));

                bool hasAny = items.Count > 0;
                _txtThermEmpty.Visibility = hasAny ? Visibility.Collapsed : Visibility.Visible;
                _heatBarsHost.Visibility  = hasAny ? Visibility.Visible : Visibility.Collapsed;
                Charts.RenderHeatBars(
                    _heatBarsHost, items,
                    (Brush)_win.Resources["CoolBarBrush"],
                    warnBrush,
                    turboBrush,
                    trackBg, priBrush, secBrush, playIntro);
            }
            else if (_activeTab == 2) // 供电
            {
                _panelLaptopPowerDetail.Visibility  = hasBat ? Visibility.Visible : Visibility.Collapsed;
                _panelDesktopPowerDetail.Visibility = hasBat ? Visibility.Collapsed : Visibility.Visible;
                if (!hasBat)
                {
                    RenderDesktopPower(s, t, dg, accent, gpuCol, priBrush, secBrush, mutedBrush, accentBrush, gpuBrush);
                    return;
                }

                int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
                string cpuWStr = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";

                double peakPosW, peakNegW;
                bool isBidir = Charts.DrawPowerDynamicsChart(
                    _chartCanvas, s.NetBatPowerHist, s.CpuPkgHist, t.FlowKind,
                    chg, warn, accent, (Brush)_win.Resources["DividerBrush"], mutedBrush,
                    304, 60, out peakPosW, out peakNegW);

                _txtHeroUnit.Text = "W";
                _txtHeroRightSub.Foreground = mutedBrush;
                if (t.FlowKind == PowerFlowKind.AcCharging)
                {
                    double chgW = Math.Abs(t.PowerWatts);
                    _txtHeroKind.Text = "电池输入";
                    _txtHeroVal.Text = string.Format("+{0:F1}", chgW);
                    _txtHeroVal.Foreground = chgBrush;
                    _txtHeroRightTop.Text = "充电中";
                    _txtHeroRightTop.Foreground = chgBrush;
                    _txtHeroRightSub.Text = string.Format("电量 {0}% · 温度 {1}", pct >= 0 ? pct.ToString() : "--", t.BatteryTempC > 0 ? (t.BatteryTempC + " ℃") : "--");
                }
                else if (t.FlowKind == PowerFlowKind.DcDischarging && !t.OnAc)
                {
                    double disW = Math.Abs(t.PowerWatts);
                    _txtHeroKind.Text = "整机功耗";
                    _txtHeroVal.Text = string.Format("{0:F1}", disW);
                    _txtHeroVal.Foreground = warnBrush;
                    _txtHeroRightTop.Text = "电池输出";
                    _txtHeroRightTop.Foreground = warnBrush;
                    _txtHeroRightSub.Text = string.Format("使用电池 · 电量 {0}%", pct >= 0 ? pct.ToString() : "--");
                }
                else if (t.FlowKind == PowerFlowKind.DcDischarging)
                {
                    double disW = Math.Abs(t.PowerWatts);
                    _txtHeroKind.Text = "电池输出";
                    _txtHeroVal.Text = string.Format("-{0:F1}", disW);
                    _txtHeroVal.Foreground = warnBrush;
                    _txtHeroRightTop.Text = "供电辅助";
                    _txtHeroRightTop.Foreground = warnBrush;
                    _txtHeroRightSub.Text = string.Format("已接电源 · 电量 {0}%", pct >= 0 ? pct.ToString() : "--");
                }
                else
                {
                    _txtHeroKind.Text = "CPU 功耗";
                    _txtHeroVal.Text = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1}", t.CpuPackageWatts) : "--";
                    _txtHeroVal.Foreground = priBrush;
                    _txtHeroRightTop.Text = HomePageController.FormatAcIdleChargeStatus(s, pct);
                    _txtHeroRightTop.Foreground = secBrush;
                    _txtHeroRightSub.Text = string.Format("电量 {0}% · 电池 0 W", pct >= 0 ? pct.ToString() : "--");
                }

                if (isBidir)
                {
                    _dotLegendPri.Fill = chgBrush;
                    _lblLegendPri.Text = (t.FlowKind == PowerFlowKind.AcCharging)
                        ? string.Format("输入 +{0:F1} W", Math.Abs(t.PowerWatts))
                        : string.Format("输入峰值 +{0:F1} W", peakPosW);
                    _dotLegendSec.Fill = warnBrush;
                    _lblLegendSec.Text = (t.FlowKind == PowerFlowKind.DcDischarging)
                        ? string.Format("输出 -{0:F1} W", Math.Abs(t.PowerWatts))
                        : string.Format("输出峰值 -{0:F1} W", peakNegW);
                }
                else if (t.FlowKind == PowerFlowKind.AcCharging)
                {
                    _dotLegendPri.Fill = chgBrush;
                    _lblLegendPri.Text = string.Format("电池输入 +{0:F1} W", Math.Abs(t.PowerWatts));
                    _dotLegendSec.Fill = accentBrush;
                    _lblLegendSec.Text = "CPU 功耗 " + cpuWStr;
                }
                else if (t.FlowKind == PowerFlowKind.DcDischarging)
                {
                    _dotLegendPri.Fill = warnBrush;
                    _lblLegendPri.Text = string.Format("电池输出 -{0:F1} W", Math.Abs(t.PowerWatts));
                    _dotLegendSec.Fill = accentBrush;
                    _lblLegendSec.Text = "CPU 功耗 " + cpuWStr;
                }
                else
                {
                    _dotLegendPri.Fill = accentBrush;
                    _lblLegendPri.Text = "CPU 功耗 " + cpuWStr;
                    _dotLegendSec.Fill = mutedBrush;
                    _lblLegendSec.Text = "未充放电";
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
                _txtHeroKind.Text = "系统盘读写";
                _txtHeroVal.Text = string.Format("{0:F1}", totalMB);
                _txtHeroVal.Foreground = priBrush;
                _txtHeroUnit.Text = "MB/s";
                _txtHeroRightTop.Text = string.Format("活动 {0}%", t.DiskActivePct);
                _txtHeroRightTop.Foreground = priBrush;
                _txtHeroRightSub.Text = (t.DiskCTotalGb > 1) ? string.Format("C 盘可用 {0:F0} GB", t.DiskCFreeGb) : "--";
                _txtHeroRightSub.Foreground = mutedBrush;

                _dotLegendPri.Fill = accentBrush;
                _lblLegendPri.Text = string.Format("读取 {0:F1} MB/s", t.DiskReadMBs);
                _dotLegendSec.Fill = chgBrush;
                _lblLegendSec.Text = string.Format("写入 {0:F1} MB/s", t.DiskWriteMBs);

                Charts.DrawDualSparkline(_chartCanvas, s.DiskReadHist, accent, s.DiskWriteHist, chg, 15.0, 304, 60, " MB/s", mutedBrush, false);

                if (t.DiskCTotalGb > 1)
                {
                    double used = Math.Max(0, t.DiskCTotalGb - t.DiskCFreeGb);
                    double ratio = Math.Max(0.02, Math.Min(1.0, used / t.DiskCTotalGb));
                    _mDiskPct.Text   = string.Format("已用 {0}%", (int)Math.Round(ratio * 100.0));
                    _mDiskUsed.Text  = string.Format("{0:F0} GB", used);
                    _mDiskFree.Text  = string.Format("{0:F0} GB", t.DiskCFreeGb);
                    _mDiskTotal.Text = string.Format("{0:F0} GB", t.DiskCTotalGb);
                    _colDiskUsed.Width = new GridLength(ratio, GridUnitType.Star);
                    _colDiskFree.Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star);
                    if (playIntro) FluentAnim.ScaleBarX(_barDiskUsed, true, 340, 40);
                }
                else
                {
                    _mDiskPct.Text = _mDiskUsed.Text = _mDiskFree.Text = _mDiskTotal.Text = "--";
                }
                _mDiskAct.Text = t.DiskActivePct + "%";
                _mDiskR.Text   = string.Format("{0:F1} MB/s", Math.Max(t.DiskReadMBs, GetPeak(s.DiskReadHist)));
                _mDiskW.Text   = string.Format("{0:F1} MB/s", Math.Max(t.DiskWriteMBs, GetPeak(s.DiskWriteHist)));
            }
            else // 网络
            {
                double totalKB = t.NetDownKBs + t.NetUpKBs;
                _txtHeroKind.Text = "网络速率";
                _txtHeroVal.Foreground = priBrush;
                if (totalKB >= 1024)
                {
                    _txtHeroVal.Text = string.Format("{0:F1}", totalKB / 1024.0);
                    _txtHeroUnit.Text = "MB/s";
                }
                else
                {
                    _txtHeroVal.Text = string.Format("{0:F0}", totalKB);
                    _txtHeroUnit.Text = "KB/s";
                }
                _txtHeroRightTop.Text = string.IsNullOrEmpty(t.NetKind) ? "离线" : t.NetKind;
                _txtHeroRightTop.Foreground = priBrush;
                _txtHeroRightSub.Text = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "未连接";
                _txtHeroRightSub.Foreground = mutedBrush;

                _dotLegendPri.Fill = accentBrush;
                _lblLegendPri.Text = "下行 " + FormatRate(t.NetDownKBs);
                _dotLegendSec.Fill = ecoBrush;
                _lblLegendSec.Text = "上行 " + FormatRate(t.NetUpKBs);

                Charts.DrawDualSparkline(_chartCanvas, s.NetDownHist, accent, s.NetUpHist, eco, 200.0, 304, 60, " KB/s", mutedBrush, false);

                double sumDn = SumPositive(s.NetDownHist);
                double sumUp = SumPositive(s.NetUpHist);
                double sumAll = sumDn + sumUp;
                if (sumAll > 1.0)
                {
                    double dnRatio = Math.Max(0.05, Math.Min(0.95, sumDn / sumAll));
                    int dnPct = (int)Math.Round(sumDn * 100.0 / sumAll);
                    _mNetShare.Text = string.Format("下行 {0}% · 上行 {1}%", dnPct, 100 - dnPct);
                    _colNetDown.Width = new GridLength(dnRatio, GridUnitType.Star);
                    _colNetUp.Width   = new GridLength(Math.Max(0.001, 1.0 - dnRatio), GridUnitType.Star);
                }
                else
                {
                    _mNetShare.Text = "等待流量";
                    _colNetDown.Width = new GridLength(0.5, GridUnitType.Star);
                    _colNetUp.Width   = new GridLength(0.5, GridUnitType.Star);
                }
                if (playIntro) FluentAnim.ScaleBarX(_barNetRatioGrid, true, 340, 40);

                _mNetKind.Text = string.IsNullOrEmpty(t.NetKind) ? "离线" : t.NetKind;
                _mNetLink.Text = (t.NetConnected && t.NetLinkMbps > 0) ? (t.NetLinkMbps + " Mbps") : "--";
                _mNetDown.Text = FormatRate(Math.Max(t.NetDownKBs, GetPeak(s.NetDownHist)));
                _mNetUp.Text   = FormatRate(Math.Max(t.NetUpKBs, GetPeak(s.NetUpHist)));
            }
        }

        private void RenderDesktopThermal(
            HubState s, HardwareTelemetry t, GpuSample dg,
            Color cpuTempCol, Color gpuTempCol,
            Brush pri, Brush sec, Brush muted,
            Brush warnBrush, Brush gpuTempBrush, Brush hotspotBrush,
            Brush accentBrush, Brush gpuBrush, Brush pumpBrush,
            Brush trackBg, bool animate)
        {
            if (dg != null)
            {
                _heroSinglePanel.Visibility = Visibility.Collapsed;
                _heroDualPair.Visibility    = Visibility.Visible;
                _monLegendRow.Visibility    = Visibility.Hidden;

                _dotDualA.Fill     = warnBrush;
                _lblDualA.Text     = "CPU";
                _txtDualAVal.Text  = (t.CpuTempC > 0) ? t.CpuTempC.ToString() : "--";
                _txtDualAUnit.Text = "°C";

                _dotDualB.Fill     = gpuTempBrush;
                _lblDualB.Text     = "GPU";
                _txtDualBVal.Text  = (dg.TempC > 0) ? dg.TempC.ToString() : "--";
                _txtDualBUnit.Text = "°C";

                _txtHeroRightTop.Text = (dg.HotspotTempC > 0) ? ("热点 " + dg.HotspotTempC + " °C") : "";
                _txtHeroRightTop.Foreground = pri;
                _txtHeroRightSub.Text = "";

                Charts.DrawDualSeries(_chartCanvas, s.GpuTempHist, gpuTempCol, s.TempHist, cpuTempCol, 30, 100, false, 304, 60, "°C", muted, true);
            }
            else
            {
                _txtHeroKind.Text = "处理器温度";
                _txtHeroVal.Text = (t.CpuTempC > 0) ? t.CpuTempC.ToString() : "--";
                _txtHeroVal.Foreground = pri;
                _txtHeroUnit.Text = "°C";
                _txtHeroRightTop.Text = "";
                _txtHeroRightSub.Text = "";
                _dotLegendPri.Fill = warnBrush;
                _lblLegendPri.Text = (t.CpuTempC > 0) ? ("CPU " + t.CpuTempC + " °C") : "CPU --";
                _dotLegendSec.Fill = Brushes.Transparent;
                _lblLegendSec.Text = "";
                Charts.DrawSparkline(_chartCanvas, s.TempHist, cpuTempCol, 30, 100, false, 304, 60, "°C", muted);
            }

            // 上区：仅温度（绝不混入电芯 / 充电芯片 / 掌托 / 核显）
            _deskTempBarsHost.Children.Clear();
            List<KeyValuePair<string, int>> temps = new List<KeyValuePair<string, int>>();
            if (dg != null && dg.HotspotTempC > 0) temps.Add(new KeyValuePair<string, int>("显卡热点", dg.HotspotTempC));
            if (dg != null && dg.TempC > 0)        temps.Add(new KeyValuePair<string, int>(HomePageController.FormatShortGpuName(dg.Name), dg.TempC));
            if (t.CpuTempC > 0)                    temps.Add(new KeyValuePair<string, int>("处理器", t.CpuTempC));
            if (t.SocTempC > 0)                    temps.Add(new KeyValuePair<string, int>("供电模块", t.SocTempC));
            if (t.BoardTempC > 0)                  temps.Add(new KeyValuePair<string, int>("主板", t.BoardTempC));
            temps.Sort(delegate(KeyValuePair<string, int> a, KeyValuePair<string, int> b) { return b.Value.CompareTo(a.Value); });

            int tCount = Math.Min(temps.Count, 5);
            for (int i = 0; i < tCount; i++)
            {
                string lbl = temps[i].Key;
                int v = temps[i].Value;
                Brush fillB = (lbl == "显卡热点") ? hotspotBrush
                            : (dg != null && lbl == HomePageController.FormatShortGpuName(dg.Name)) ? gpuTempBrush
                            : (lbl == "处理器") ? warnBrush
                                                : (Brush)_win.Resources["CoolBarBrush"];
                Brush valB = (lbl == "显卡热点" || lbl == "处理器" || (dg != null && lbl == HomePageController.FormatShortGpuName(dg.Name))) ? fillB : pri;
                double ratio = Math.Max(0.06, Math.Min(1.0, v / 100.0));
                _deskTempBarsHost.Children.Add(BuildMeterRow(lbl, null, ratio, v + " °C", fillB, valB, trackBg, sec, false, animate, i * 20));
            }

            // 下区：仅转速
            _deskFanBarsHost.Children.Clear();
            int fCount = 0;
            if (s.Fans != null && s.Fans.Count > 0)
            {
                List<FanChannelSample> ordered = new List<FanChannelSample>();
                for (int i = 0; i < s.Fans.Count; i++)
                    if (s.Fans[i] != null && !s.Fans[i].IsPump && !s.Fans[i].IsGpu) ordered.Add(s.Fans[i]);
                for (int i = 0; i < s.Fans.Count; i++)
                    if (s.Fans[i] != null && s.Fans[i].IsGpu) ordered.Add(s.Fans[i]);
                for (int i = 0; i < s.Fans.Count; i++)
                    if (s.Fans[i] != null && s.Fans[i].IsPump) ordered.Add(s.Fans[i]);

                int maxFans = Math.Min(ordered.Count, 4);
                for (int i = 0; i < maxFans; i++)
                {
                    FanChannelSample f = ordered[i];
                    string tag = f.IsPump ? "水泵" : null;
                    Brush fillB = f.IsPump ? pumpBrush : (f.IsGpu ? gpuBrush : accentBrush);
                    Brush valB  = f.IsPump ? sec : pri;
                    double ratio = (f.DutyPct >= 0) ? Math.Max(0.05, Math.Min(1.0, f.DutyPct / 100.0))
                                 : (f.Rpm > 0 ? Math.Max(0.05, Math.Min(1.0, f.Rpm / 3000.0)) : 0.0);
                    _deskFanBarsHost.Children.Add(BuildMeterRow(f.Name, tag, ratio, FormatFanReading(f, true), fillB, valB, trackBg, f.IsPump ? muted : sec, f.IsPump, animate, i * 24));
                    fCount++;
                }
            }
            _txtDeskThermEmpty.Visibility = (tCount == 0 && fCount == 0) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RenderDesktopPower(
            HubState s, HardwareTelemetry t, GpuSample dg,
            Color cpuCol, Color gpuCol,
            Brush pri, Brush sec, Brush muted,
            Brush cpuBrush, Brush gpuBrush)
        {
            double cpuW = (t.CpuPackageWatts > 0.05) ? t.CpuPackageWatts : 0.0;
            double gpuW = (dg != null && dg.PowerWatts >= 0.0) ? dg.PowerWatts : 0.0;
            double totalW = cpuW + gpuW;

            if (dg != null)
            {
                string shortName = HomePageController.FormatShortGpuName(dg.Name);
                _txtHeroKind.Text = "核心功耗";
                _txtHeroVal.Text = (totalW > 0.05) ? string.Format("{0:F1}", totalW) : "--";
                _txtHeroVal.Foreground = pri;
                _txtHeroUnit.Text = "W";
                _txtHeroRightTop.Text = "交流供电";
                _txtHeroRightTop.Foreground = pri;
                _txtHeroRightSub.Text = "";

                _dotLegendPri.Fill = cpuBrush;
                _lblLegendPri.Text = (cpuW > 0.05) ? string.Format("CPU {0:F1} W", cpuW) : "CPU --";
                _dotLegendSec.Fill = gpuBrush;
                _lblLegendSec.Text = (gpuW >= 0.5) ? string.Format("GPU {0:F1} W", gpuW) : "GPU --";

                Charts.DrawDualSeries(_chartCanvas, s.GpuPowerHist, gpuCol, s.CpuPkgHist, cpuCol, 0, 320.0, true, 304, 60, " W", muted, false);

                _mDeskCpuPkg.Text = (cpuW > 0.05) ? string.Format("{0:F1} W", cpuW) : "--";
                _lblDeskPl1.Text = (s.Smu != null && s.Smu.Ok) ? "PL1" : "持续";
                _lblDeskPl2.Text = (s.Smu != null && s.Smu.Ok) ? "PL2" : "瞬时";
                _mDeskPl1.Text = (s.Smu != null && s.Smu.Ok && s.Smu.EffectiveSustainedLimitW > 0.5) ? string.Format("{0:F0} W", s.Smu.EffectiveSustainedLimitW) : "--";
                _mDeskPl2.Text = (s.Smu != null && s.Smu.Ok && s.Smu.FastLimit > 0.5)  ? string.Format("{0:F0} W", s.Smu.FastLimit) : "--";

                _divDeskPower.Visibility      = Visibility.Visible;
                _rowDeskGpuPower.Height       = new GridLength(1.15, GridUnitType.Star);
                _blockDeskGpuPower.Visibility = Visibility.Visible;
                _lblDeskGpuTitle.Text = shortName;
                _mDeskGpuPwr.Text = (gpuW >= 0.5) ? string.Format("{0:F1} W", gpuW) : "--";
                if (dg.CoreVoltageMv > 0)
                {
                    _lblDeskGpuMid.Text = "电压";
                    _mDeskGpuMid.Text   = dg.CoreVoltageMv + " mV";
                }
                else
                {
                    _lblDeskGpuMid.Text = "频率";
                    _mDeskGpuMid.Text   = (dg.CoreClockMHz > 0) ? (dg.CoreClockMHz + " MHz") : "--";
                }

                if (totalW > 0.5)
                {
                    double gpuRatio = Math.Max(0.02, Math.Min(0.98, gpuW / totalW));
                    double cpuPct = (cpuW * 100.0) / totalW;
                    double gpuPct = 100.0 - cpuPct;
                    _mDeskGpuShare.Text = string.Format("{0:F1}%", gpuPct);
                    _colPwrCpuShare.Width = new GridLength(1.0 - gpuRatio, GridUnitType.Star);
                    _colPwrGpuShare.Width = new GridLength(gpuRatio, GridUnitType.Star);
                    _txtShareLeft.Text  = string.Format("CPU {0:F1}%", cpuPct);
                    _txtShareRight.Text = string.Format("{0} {1:F1}%", shortName, gpuPct);
                }
                else
                {
                    _mDeskGpuShare.Text = "--";
                    _txtShareLeft.Text  = "CPU --";
                    _txtShareRight.Text = shortName + " --";
                }
            }
            else
            {
                _txtHeroKind.Text = "CPU 功耗";
                _txtHeroVal.Text = (cpuW > 0.05) ? string.Format("{0:F1}", cpuW) : "--";
                _txtHeroVal.Foreground = pri;
                _txtHeroUnit.Text = "W";
                _txtHeroRightTop.Text = "交流供电";
                _txtHeroRightTop.Foreground = sec;
                _txtHeroRightSub.Text = "";

                _dotLegendPri.Fill = cpuBrush;
                _lblLegendPri.Text = (cpuW > 0.05) ? string.Format("CPU {0:F1} W", cpuW) : "CPU --";
                _dotLegendSec.Fill = Brushes.Transparent;
                _lblLegendSec.Text = "";

                Charts.DrawSparkline(_chartCanvas, s.CpuPkgHist, cpuCol, 0, 10.0, true, 304, 60, " W", muted);

                _mDeskCpuPkg.Text = (cpuW > 0.05) ? string.Format("{0:F1} W", cpuW) : "--";
                _lblDeskPl1.Text = "持续";
                _lblDeskPl2.Text = "瞬时";
                _mDeskPl1.Text = (s.Smu != null && s.Smu.Ok && s.Smu.EffectiveSustainedLimitW > 0.5) ? string.Format("{0:F0} W", s.Smu.EffectiveSustainedLimitW) : "--";
                _mDeskPl2.Text = (s.Smu != null && s.Smu.Ok && s.Smu.FastLimit > 0.5) ? string.Format("{0:F0} W", s.Smu.FastLimit) : "--";
                _divDeskPower.Visibility      = Visibility.Collapsed;
                _rowDeskGpuPower.Height       = new GridLength(0);
                _blockDeskGpuPower.Visibility = Visibility.Collapsed;
            }
        }

        private Grid BuildMeterRow(string label, string tag, double ratio, string valText, Brush fillBrush, Brush valBrush, Brush trackBg, Brush lblBrush, bool isMuted, bool animate, int delayMs)
        {
            Grid row = new Grid { Height = 14.5, Margin = new Thickness(0, 0.8, 0, 0.8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(tag != null ? 92 : 76) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(tag != null || valText.Contains("·") ? 72 : 48) });

            Grid left = new Grid { VerticalAlignment = VerticalAlignment.Center };
            left.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            left.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock lblTb = new TextBlock
            {
                Text = string.IsNullOrEmpty(label) ? "--" : label,
                FontSize = 11,
                Foreground = lblBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(lblTb, 0);
            left.Children.Add(lblTb);
            if (!string.IsNullOrEmpty(tag))
            {
                Border badge = new Border
                {
                    CornerRadius = new CornerRadius(3),
                    Background = trackBg,
                    Padding = new Thickness(4, 0, 4, 0),
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = tag, FontSize = 9.5, Foreground = lblBrush }
                };
                Grid.SetColumn(badge, 1);
                left.Children.Add(badge);
            }
            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            Grid barHost = new Grid { Height = 4.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
            barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2.25), Background = trackBg });
            if (ratio > 0.005)
            {
                Grid fg = new Grid();
                fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                Border fill = new Border { CornerRadius = new CornerRadius(2.25), Background = fillBrush };
                Grid.SetColumn(fill, 0);
                fg.Children.Add(fill);
                barHost.Children.Add(fg);
                if (animate) FluentAnim.ScaleBarX(fill, true, 280, delayMs);
            }
            Grid.SetColumn(barHost, 1);
            row.Children.Add(barHost);

            TextBlock val = new TextBlock
            {
                Text = valText,
                FontSize = 11,
                FontWeight = isMuted ? FontWeights.Normal : FontWeights.SemiBold,
                Foreground = valBrush,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
            Grid.SetColumn(val, 2);
            row.Children.Add(val);

            return row;
        }

        private static double GetPeak(double[] arr)
        {
            if (arr == null) return 0;
            double max = 0;
            for (int i = 0; i < arr.Length; i++)
                if (!double.IsNaN(arr[i]) && arr[i] > max) max = arr[i];
            return max;
        }

        private static double SumPositive(double[] arr)
        {
            if (arr == null) return 0;
            double sum = 0;
            for (int i = 0; i < arr.Length; i++)
                if (!double.IsNaN(arr[i]) && arr[i] > 0) sum += arr[i];
            return sum;
        }

        private static string FormatFanReading(FanChannelSample f, bool compact = false)
        {
            if (f == null) return "--";
            if (f.Rpm > 0 && f.DutyPct >= 0)
                return compact ? string.Format("{0} · {1}%", f.Rpm, f.DutyPct) : string.Format("{0} RPM · {1}%", f.Rpm, f.DutyPct);
            if (f.Rpm > 0) return f.Rpm + " RPM";
            if (f.Rpm == 0 && f.DutyPct > 0) return f.DutyPct + "%";
            if (f.Rpm == 0) return "停转";
            if (f.DutyPct >= 0) return f.DutyPct + "%";
            return "--";
        }

        private static string FormatRate(double kbs)
        {
            if (kbs >= 1024.0) return string.Format("{0:F1} MB/s", kbs / 1024.0);
            return string.Format("{0:F0} KB/s", kbs);
        }
    }
}
