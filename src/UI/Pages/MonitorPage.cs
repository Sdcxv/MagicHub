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
        private readonly TextBlock _lblDeskPl1, _mDeskPl1, _lblDeskPl2, _mDeskPl2, _mDeskPl3, _mDeskPl4;
        private readonly StackPanel _blockDeskGpuPower;
        private readonly Border _divDeskPower;
        private readonly RowDefinition _rowDeskGpuPower;
        private readonly TextBlock _lblDeskGpuTitle, _mDeskGpuPwr, _lblDeskGpuMid, _mDeskGpuMid, _mDeskGpuShare;
        private readonly ColumnDefinition _colPwrCpuShare, _colPwrGpuShare;
        private readonly TextBlock _txtShareLeft, _txtShareRight;

        // Tab 3: 磁盘（多盘 + 1/7/30天/SMART）
        private readonly StackPanel _diskDrivesHost;
        private readonly Grid _diskPeriodTrack;
        private readonly TranslateTransform _diskPeriodPillTx;
        private readonly TextBlock[] _diskPeriodLabels;
        private readonly Button _btnSmartDriveCycle;
        private readonly TextBlock _lblDiskStatTitle, _txtSmartDriveBadge;
        private readonly TextBlock _lblDiskStat0, _lblDiskStat1, _lblDiskStat2;
        private readonly TextBlock _mDiskStat0, _mDiskStat1, _mDiskStat2;
        private readonly TextBlock _mDiskAct, _mDiskR, _mDiskW;
        private int _diskPeriodIdx = 0; // 0=1天, 1=7天, 2=30天, 3=SMART
        private int _smartDriveIdx = 0;

        // Tab 4: 网络（1/7/30天累计）
        private readonly Grid _netPeriodTrack;
        private readonly TranslateTransform _netPeriodPillTx;
        private readonly TextBlock[] _netPeriodLabels;
        private readonly TextBlock _mNetShare, _mNetRxTotal, _mNetTxTotal, _mNetSumTotal, _mNetConn, _mNetDown, _mNetUp;
        private readonly ColumnDefinition _colNetDown, _colNetUp;
        private readonly Grid _barNetRatioGrid;
        private int _netPeriodIdx = 0; // 0=1天, 1=7天, 2=30天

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
            _lblDeskPl1     = (TextBlock)Root.FindName("LblDeskPl1");
            _mDeskPl1       = (TextBlock)Root.FindName("MDeskPl1");
            _lblDeskPl2     = (TextBlock)Root.FindName("LblDeskPl2");
            _mDeskPl2       = (TextBlock)Root.FindName("MDeskPl2");
            _mDeskPl3       = (TextBlock)Root.FindName("MDeskPl3");
            _mDeskPl4       = (TextBlock)Root.FindName("MDeskPl4");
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

            _diskDrivesHost     = (StackPanel)Root.FindName("DiskDrivesHost");
            _diskPeriodTrack    = (Grid)Root.FindName("DiskPeriodTrack");
            _diskPeriodPillTx   = (TranslateTransform)Root.FindName("DiskPeriodPillTx");
            _diskPeriodLabels   = new[]
            {
                (TextBlock)Root.FindName("LblDiskP1"),
                (TextBlock)Root.FindName("LblDiskP7"),
                (TextBlock)Root.FindName("LblDiskP30"),
                (TextBlock)Root.FindName("LblDiskSmart")
            };
            _btnSmartDriveCycle = (Button)Root.FindName("BtnSmartDriveCycle");
            _lblDiskStatTitle   = (TextBlock)Root.FindName("LblDiskStatTitle");
            _txtSmartDriveBadge = (TextBlock)Root.FindName("TxtSmartDriveBadge");
            _lblDiskStat0       = (TextBlock)Root.FindName("LblDiskStat0");
            _lblDiskStat1       = (TextBlock)Root.FindName("LblDiskStat1");
            _lblDiskStat2       = (TextBlock)Root.FindName("LblDiskStat2");
            _mDiskStat0         = (TextBlock)Root.FindName("MDiskStat0");
            _mDiskStat1         = (TextBlock)Root.FindName("MDiskStat1");
            _mDiskStat2         = (TextBlock)Root.FindName("MDiskStat2");
            _mDiskAct           = (TextBlock)Root.FindName("MDiskAct");
            _mDiskR             = (TextBlock)Root.FindName("MDiskR");
            _mDiskW             = (TextBlock)Root.FindName("MDiskW");

            _diskPeriodTrack.SizeChanged += delegate { PositionDiskPeriodPill(false); };
            ((Button)Root.FindName("BtnDiskP1")).Click    += delegate { SelectDiskPeriod(0); };
            ((Button)Root.FindName("BtnDiskP7")).Click    += delegate { SelectDiskPeriod(1); };
            ((Button)Root.FindName("BtnDiskP30")).Click   += delegate { SelectDiskPeriod(2); };
            ((Button)Root.FindName("BtnDiskSmart")).Click += delegate { SelectDiskPeriod(3); };
            _btnSmartDriveCycle.Click += delegate { _smartDriveIdx++; _win.RenderFromHostSnapshot(); };

            _netPeriodTrack  = (Grid)Root.FindName("NetPeriodTrack");
            _netPeriodPillTx = (TranslateTransform)Root.FindName("NetPeriodPillTx");
            _netPeriodLabels = new[]
            {
                (TextBlock)Root.FindName("LblNetP1"),
                (TextBlock)Root.FindName("LblNetP7"),
                (TextBlock)Root.FindName("LblNetP30")
            };
            _mNetShare       = (TextBlock)Root.FindName("MNetShare");
            _mNetRxTotal     = (TextBlock)Root.FindName("MNetRxTotal");
            _mNetTxTotal     = (TextBlock)Root.FindName("MNetTxTotal");
            _mNetSumTotal    = (TextBlock)Root.FindName("MNetSumTotal");
            _mNetConn        = (TextBlock)Root.FindName("MNetConn");
            _mNetDown        = (TextBlock)Root.FindName("MNetDown");
            _mNetUp          = (TextBlock)Root.FindName("MNetUp");
            _colNetDown      = (ColumnDefinition)Root.FindName("ColNetDown");
            _colNetUp        = (ColumnDefinition)Root.FindName("ColNetUp");
            _barNetRatioGrid = (Grid)Root.FindName("BarNetRatioGrid");

            _netPeriodTrack.SizeChanged += delegate
            {
                PanelWindow.MoveSegmentedPill(_netPeriodTrack, _netPeriodPillTx, 3, _netPeriodIdx, false, 116.0);
            };
            ((Button)Root.FindName("BtnNetP1")).Click  += delegate { SelectNetPeriod(0); };
            ((Button)Root.FindName("BtnNetP7")).Click  += delegate { SelectNetPeriod(1); };
            ((Button)Root.FindName("BtnNetP30")).Click += delegate { SelectNetPeriod(2); };
        }

        private void PositionDiskPeriodPill(bool animate)
        {
            double totalW = _diskPeriodTrack.ActualWidth > 10 ? _diskPeriodTrack.ActualWidth : 160.0;
            // 列宽权重：1, 1, 1, 1.25（总计 4.25）
            double[] weights = new[] { 1.0, 1.0, 1.0, 1.25 };
            double sumW = 4.25;
            double x = 0.0;
            for (int i = 0; i < _diskPeriodIdx && i < weights.Length; i++) x += totalW * (weights[i] / sumW);
            double pillW = totalW * (weights[_diskPeriodIdx] / sumW);
            Border pill = (Border)Root.FindName("DiskPeriodPill");
            if (pill != null) { pill.Width = pillW; pill.HorizontalAlignment = HorizontalAlignment.Left; }
            if (animate && _win.IsVisible && PanelWindow.AnimationsAllowed)
                _diskPeriodPillTx.BeginAnimation(TranslateTransform.XProperty, new System.Windows.Media.Animation.DoubleAnimation(x, TimeSpan.FromMilliseconds(200)) { EasingFunction = FluentAnim.SoftOut });
            else
            {
                _diskPeriodPillTx.BeginAnimation(TranslateTransform.XProperty, null);
                _diskPeriodPillTx.X = x;
            }
        }

        private void SelectDiskPeriod(int idx)
        {
            if (idx == _diskPeriodIdx) return;
            _diskPeriodIdx = idx;
            PositionDiskPeriodPill(true);
            if (idx == 3) _host.RefreshDiskSmartAsync(false);
            _win.RenderFromHostSnapshot();
        }

        private void SelectNetPeriod(int idx)
        {
            if (idx == _netPeriodIdx) return;
            _netPeriodIdx = idx;
            PanelWindow.MoveSegmentedPill(_netPeriodTrack, _netPeriodPillTx, 3, _netPeriodIdx, _win.IsVisible && PanelWindow.AnimationsAllowed, 116.0);
            _win.RenderFromHostSnapshot();
        }

        public void SelectTab(int idx)
        {
            int next = Math.Max(0, Math.Min(4, idx));
            if (next != _activeTab)
            {
                _pendingTabIntro = true;
                _activeTab = next;
                if (next == 3) _host.RefreshDiskSmartAsync(false);
                if (next == 3 || next == 4) _host.AcknowledgeMonitorTabFocus(next);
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
                _txtHeroKind.Text = "磁盘读写";
                _txtHeroVal.Text = string.Format("{0:F1}", totalMB);
                _txtHeroVal.Foreground = priBrush;
                _txtHeroUnit.Text = "MB/s";
                _txtHeroRightTop.Text = string.Format("活动 {0}%", t.DiskActivePct);
                _txtHeroRightTop.Foreground = priBrush;
                int drvCnt = (s.Drives != null) ? s.Drives.Count : 0;
                _txtHeroRightSub.Text = (drvCnt > 1)
                    ? string.Format("共 {0} 个分区", drvCnt)
                    : ((t.DiskCTotalGb > 1) ? string.Format("可用 {0:F0} GB", t.DiskCFreeGb) : "--");
                _txtHeroRightSub.Foreground = mutedBrush;

                _dotLegendPri.Fill = accentBrush;
                _lblLegendPri.Text = string.Format("读取 {0:F1} MB/s", t.DiskReadMBs);
                _dotLegendSec.Fill = chgBrush;
                _lblLegendSec.Text = string.Format("写入 {0:F1} MB/s", t.DiskWriteMBs);

                Charts.DrawDualSparkline(_chartCanvas, s.DiskReadHist, accent, s.DiskWriteHist, chg, 15.0, 304, 60, " MB/s", mutedBrush, false);

                // 1. 多盘空间渲染
                _diskDrivesHost.Children.Clear();
                List<LogicalDriveSample> drives = s.Drives;
                if (drives != null && drives.Count > 0)
                {
                    bool compact = drives.Count >= 2;
                    for (int i = 0; i < drives.Count; i++)
                    {
                        LogicalDriveSample d = drives[i];
                        if (d == null) continue;
                        Brush barBrush = d.IsLowSpace ? turboBrush : (d.UsedPct >= 85 ? warnBrush : accentBrush);
                        Brush valBrush = d.IsLowSpace ? turboBrush : priBrush;
                        string rightTxt = string.Format("余 {0:F0}/{1:F0} GB · {2}%", d.FreeGb, d.TotalGb, d.UsedPct);
                        double ratio = Math.Max(0.02, Math.Min(1.0, d.UsedPct / 100.0));

                        StackPanel row = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : (compact ? 4 : 6), 0, 0) };
                        Grid hdr = new Grid { Margin = new Thickness(0, 0, 0, compact ? 2.5 : 5) };
                        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        TextBlock lbl = new TextBlock
                        {
                            Text = string.IsNullOrEmpty(d.Label) ? (d.Letter + " 盘") : (d.Letter + " " + d.Label),
                            FontSize = compact ? 11 : 12,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = priBrush,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        Grid.SetColumn(lbl, 0);
                        hdr.Children.Add(lbl);
                        TextBlock val = new TextBlock
                        {
                            Text = rightTxt,
                            FontSize = compact ? 10.5 : 11.5,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = valBrush,
                            Margin = new Thickness(8, 0, 0, 0)
                        };
                        Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
                        Grid.SetColumn(val, 1);
                        hdr.Children.Add(val);
                        row.Children.Add(hdr);

                        Grid bar = new Grid { Height = compact ? 4.5 : 6.0 };
                        bar.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = trackBg });
                        Grid fg = new Grid();
                        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                        fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                        Border fill = new Border { CornerRadius = new CornerRadius(2.5), Background = barBrush };
                        Grid.SetColumn(fill, 0);
                        fg.Children.Add(fill);
                        bar.Children.Add(fg);
                        row.Children.Add(bar);
                        if (playIntro) FluentAnim.ScaleBarX(fill, true, 300, i * 30);
                        _diskDrivesHost.Children.Add(row);
                    }
                }
                else if (t.DiskCTotalGb > 1)
                {
                    double used = Math.Max(0, t.DiskCTotalGb - t.DiskCFreeGb);
                    int pct = Math.Max(0, Math.Min(100, (int)Math.Round(used * 100.0 / t.DiskCTotalGb)));
                    double ratio = Math.Max(0.02, Math.Min(1.0, pct / 100.0));
                    StackPanel row = new StackPanel();
                    Grid hdr = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                    hdr.Children.Add(new TextBlock { Text = "C 盘", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = priBrush });
                    hdr.Children.Add(new TextBlock { Text = string.Format("余 {0:F0}/{1:F0} GB · {2}%", t.DiskCFreeGb, t.DiskCTotalGb, pct), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = priBrush, HorizontalAlignment = HorizontalAlignment.Right });
                    row.Children.Add(hdr);
                    Grid bar = new Grid { Height = 6 };
                    bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = trackBg });
                    Grid fg = new Grid();
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                    Border fill = new Border { CornerRadius = new CornerRadius(3), Background = accentBrush };
                    Grid.SetColumn(fill, 0);
                    fg.Children.Add(fill);
                    bar.Children.Add(fg);
                    row.Children.Add(bar);
                    _diskDrivesHost.Children.Add(row);
                }

                // 2. 1天 / 7天 / 30天 / SMART 统计区
                PositionDiskPeriodPill(false);
                for (int i = 0; i < _diskPeriodLabels.Length; i++)
                {
                    _diskPeriodLabels[i].Foreground = (i == _diskPeriodIdx) ? priBrush : secBrush;
                    _diskPeriodLabels[i].FontWeight = (i == _diskPeriodIdx) ? FontWeights.SemiBold : FontWeights.Normal;
                }

                if (_diskPeriodIdx == 3)
                {
                    _lblDiskStatTitle.Text = "SMART";
                    _lblDiskStat0.Text = "硬件累计读";
                    _lblDiskStat1.Text = "硬件累计写";
                    _lblDiskStat2.Text = "健康 · 盘温";
                    List<PhysicalDiskSmartSample> smarts = s.DiskSmarts;
                    if (smarts != null && smarts.Count > 0)
                    {
                        int sel = _smartDriveIdx % smarts.Count;
                        PhysicalDiskSmartSample sm = smarts[sel];
                        _btnSmartDriveCycle.Visibility = (smarts.Count > 1) ? Visibility.Visible : Visibility.Collapsed;
                        _txtSmartDriveBadge.Text = string.Format("盘 {0}/{1}", sel + 1, smarts.Count);
                        if (sm.WriteEstimatedFromTbw)
                        {
                            // 固件无 0xF1（如东芝 TR200）：展示官方标称 TBW + 健康度推算写入，不拿开机计数器冒充生涯写入
                            _lblDiskStat0.Text = "标称寿命";
                            _lblDiskStat1.Text = "估算写入";
                            _mDiskStat0.Text = (sm.RatedTbwTb > 0) ? (sm.RatedTbwTb + " TBW") : "--";
                            if (sm.DataWrittenGb <= 0.1 && sm.RatedTbwTb > 0)
                                _mDiskStat1.Text = "< " + DiskSmartProvider.FormatBytesAuto(sm.RatedTbwTb * 1024.0 / 100.0);
                            else
                                _mDiskStat1.Text = "~" + DiskSmartProvider.FormatBytesAuto(sm.DataWrittenGb);
                        }
                        else
                        {
                            _lblDiskStat0.Text = sm.DataFromHost ? "系统累计读" : "硬件累计读";
                            _lblDiskStat1.Text = sm.DataFromHost ? "系统累计写" : "硬件累计写";
                            _mDiskStat0.Text = DiskSmartProvider.FormatBytesAuto(sm.DataReadGb);
                            _mDiskStat1.Text = DiskSmartProvider.FormatBytesAuto(sm.DataWrittenGb);
                        }
                        string hStr = (sm.HealthPct >= 0) ? (sm.HealthPct + "%") : "--";
                        string tStr = (sm.TempC > 0) ? (sm.TempC + "℃") : "--";
                        _mDiskStat2.Text = hStr + " · " + tStr;
                        _mDiskStat0.Foreground = priBrush;
                        _mDiskStat1.Foreground = priBrush;
                        _mDiskStat2.Foreground = sm.HasWarning ? turboBrush : priBrush;
                    }
                    else
                    {
                        _btnSmartDriveCycle.Visibility = Visibility.Collapsed;
                        _mDiskStat0.Text = _mDiskStat1.Text = _mDiskStat2.Text = "--";
                        _mDiskStat0.Foreground = _mDiskStat1.Foreground = _mDiskStat2.Foreground = mutedBrush;
                    }
                }
                else
                {
                    _btnSmartDriveCycle.Visibility = Visibility.Collapsed;
                    _lblDiskStatTitle.Text = "读写统计";
                    _lblDiskStat0.Text = "累计读取";
                    _lblDiskStat1.Text = "累计写入";
                    _lblDiskStat2.Text = "合计";
                    UsageSummary u = s.Usage ?? new UsageSummary();
                    long rb = (_diskPeriodIdx == 0) ? u.DiskR1d : ((_diskPeriodIdx == 1) ? u.DiskR7d : u.DiskR30d);
                    long wb = (_diskPeriodIdx == 0) ? u.DiskW1d : ((_diskPeriodIdx == 1) ? u.DiskW7d : u.DiskW30d);
                    _mDiskStat0.Text = DiskSmartProvider.FormatBytesFromLong(rb);
                    _mDiskStat1.Text = DiskSmartProvider.FormatBytesFromLong(wb);
                    _mDiskStat2.Text = DiskSmartProvider.FormatBytesFromLong(rb + wb);
                    _mDiskStat0.Foreground = priBrush;
                    bool hiWrite = (_diskPeriodIdx == 0 && wb >= 200L * 1024 * 1024 * 1024);
                    _mDiskStat1.Foreground = hiWrite ? warnBrush : priBrush;
                    _mDiskStat2.Foreground = priBrush;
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

                PanelWindow.MoveSegmentedPill(_netPeriodTrack, _netPeriodPillTx, 3, _netPeriodIdx, false, 116.0);
                for (int i = 0; i < _netPeriodLabels.Length; i++)
                {
                    _netPeriodLabels[i].Foreground = (i == _netPeriodIdx) ? priBrush : secBrush;
                    _netPeriodLabels[i].FontWeight = (i == _netPeriodIdx) ? FontWeights.SemiBold : FontWeights.Normal;
                }

                UsageSummary nu = s.Usage ?? new UsageSummary();
                long rxB = (_netPeriodIdx == 0) ? nu.NetRx1d : ((_netPeriodIdx == 1) ? nu.NetRx7d : nu.NetRx30d);
                long txB = (_netPeriodIdx == 0) ? nu.NetTx1d : ((_netPeriodIdx == 1) ? nu.NetTx7d : nu.NetTx30d);
                long sumB = rxB + txB;

                if (sumB > 1024)
                {
                    double dnRatio = Math.Max(0.05, Math.Min(0.95, (double)rxB / sumB));
                    int dnPct = (int)Math.Round(rxB * 100.0 / sumB);
                    _mNetShare.Text = string.Format("下行 {0}% · 上行 {1}%", dnPct, 100 - dnPct);
                    _colNetDown.Width = new GridLength(dnRatio, GridUnitType.Star);
                    _colNetUp.Width   = new GridLength(Math.Max(0.001, 1.0 - dnRatio), GridUnitType.Star);
                }
                else
                {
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
                        _mNetShare.Text = "流量占比";
                        _colNetDown.Width = new GridLength(0.5, GridUnitType.Star);
                        _colNetUp.Width   = new GridLength(0.5, GridUnitType.Star);
                    }
                }
                if (playIntro) FluentAnim.ScaleBarX(_barNetRatioGrid, true, 340, 40);

                _mNetRxTotal.Text  = DiskSmartProvider.FormatBytesFromLong(rxB);
                _mNetTxTotal.Text  = DiskSmartProvider.FormatBytesFromLong(txB);
                _mNetSumTotal.Text = DiskSmartProvider.FormatBytesFromLong(sumB);
                bool hiNet = (_netPeriodIdx == 0 && sumB >= 50L * 1024 * 1024 * 1024);
                _mNetSumTotal.Foreground = hiNet ? warnBrush : priBrush;

                string kindTxt = string.IsNullOrEmpty(t.NetKind) ? "离线" : t.NetKind;
                _mNetConn.Text = (t.NetConnected && t.NetLinkMbps > 0) ? string.Format("{0} · {1}M", kindTxt, t.NetLinkMbps) : kindTxt;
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
            if (s.DiskSmarts != null)
            {
                for (int i = 0; i < s.DiskSmarts.Count; i++)
                {
                    PhysicalDiskSmartSample ds = s.DiskSmarts[i];
                    if (ds != null && ds.TempC > 0) temps.Add(new KeyValuePair<string, int>(ShortDiskName(ds.Model), ds.TempC));
                }
            }
            if (t.SocTempC > 0)                    temps.Add(new KeyValuePair<string, int>("供电模块", t.SocTempC));
            if (t.MemTempC > 0)                    temps.Add(new KeyValuePair<string, int>("内存", t.MemTempC));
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

                _lblDeskPl1.Text = "持续";
                _lblDeskPl2.Text = "瞬时";
                _mDeskPl1.Text = (s.Smu != null && s.Smu.Ok && s.Smu.EffectiveSustainedLimitW > 0.5) ? string.Format("{0:F0} W", s.Smu.EffectiveSustainedLimitW) : "--";
                _mDeskPl2.Text = (s.Smu != null && s.Smu.Ok && s.Smu.FastLimit > 0.5)  ? string.Format("{0:F0} W", s.Smu.FastLimit) : "--";
                _mDeskPl3.Text = (s.Smu != null && s.Smu.Ok && s.Smu.SlowLimit > 0.5) ? string.Format("{0:F0} W", s.Smu.SlowLimit) : "--";
                _mDeskPl4.Text = (s.Smu != null && s.Smu.Ok && s.Smu.TctlTemp > 0.5) ? string.Format("{0:F0} ℃", s.Smu.TctlTemp) : "--";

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

                _lblDeskPl1.Text = "持续";
                _lblDeskPl2.Text = "瞬时";
                _mDeskPl1.Text = (s.Smu != null && s.Smu.Ok && s.Smu.EffectiveSustainedLimitW > 0.5) ? string.Format("{0:F0} W", s.Smu.EffectiveSustainedLimitW) : "--";
                _mDeskPl2.Text = (s.Smu != null && s.Smu.Ok && s.Smu.FastLimit > 0.5) ? string.Format("{0:F0} W", s.Smu.FastLimit) : "--";
                _mDeskPl3.Text = (s.Smu != null && s.Smu.Ok && s.Smu.SlowLimit > 0.5) ? string.Format("{0:F0} W", s.Smu.SlowLimit) : "--";
                _mDeskPl4.Text = (s.Smu != null && s.Smu.Ok && s.Smu.TctlTemp > 0.5) ? string.Format("{0:F0} ℃", s.Smu.TctlTemp) : "--";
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

        private static string ShortDiskName(string model)
        {
            if (string.IsNullOrEmpty(model)) return "磁盘";
            string s = model.Trim();
            string[] prefixes = new string[] { "TOSHIBA-", "TOSHIBA ", "KIOXIA-", "KIOXIA ", "Samsung SSD ", "SAMSUNG ", "Crucial_", "CRUCIAL ", "WDC ", "WD ", "KINGSTON " };
            for (int i = 0; i < prefixes.Length; i++)
            {
                if (s.StartsWith(prefixes[i], StringComparison.OrdinalIgnoreCase) && s.Length > prefixes[i].Length + 2)
                {
                    s = s.Substring(prefixes[i].Length).Trim();
                    break;
                }
            }
            return s.Length > 16 ? s.Substring(0, 16) : s;
        }

        private static string FormatRate(double kbs)
        {
            if (kbs >= 1024.0) return string.Format("{0:F1} MB/s", kbs / 1024.0);
            return string.Format("{0:F0} KB/s", kbs);
        }
    }
}
