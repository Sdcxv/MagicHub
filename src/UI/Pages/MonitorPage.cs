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

        // 统一顶部 Hero 卡片（5 个子页完全同尺寸、同基线）
        private readonly Grid _heroContent;
        private readonly Grid _detailContent;
        private readonly TextBlock _txtHeroKind, _txtHeroVal, _txtHeroUnit, _txtHeroRightTop, _txtHeroRightSub;
        private readonly Ellipse _dotLegendPri, _dotLegendSec;
        private readonly TextBlock _lblLegendPri, _lblLegendSec;
        private readonly Canvas _chartCanvas;

        // Tab 0: 性能
        private readonly TextBlock _mCpuFreq, _mCpuPkg, _mCpuStapm, _mGpu3d, _mGpuDed, _mGpuShr, _mRamUsed, _mRamTotal, _mRamPct;
        private readonly TextBlock _lblMonGpuTitle, _txtMonGpuMeta, _lblMonGpuDed, _lblMonGpuShr;
        // Tab 1: 散热
        private readonly TextBlock _lblFanL, _lblFanR, _mFanL, _mFanR, _txtThermEmpty;
        private readonly StackPanel _heatBarsHost;
        // Tab 2: 供电
        private readonly Grid _panelLaptopPowerDetail, _panelDesktopPowerDetail;
        private readonly TextBlock _mPdPort, _mPdSpec, _mPdCap, _mBatElec;
        private readonly TextBlock _txtBatPctInfo, _txtBatHealth, _txtBatCap, _txtBatCycles;
        private readonly TextBlock _mDeskCpuPkg, _mDeskCpuLimit, _mDeskGpuPwr, _mDeskTotalPwr;
        private readonly StackPanel _colDeskGpuPwr;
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

            _mCpuFreq  = (TextBlock)Root.FindName("MCpuFreq");
            _mCpuPkg   = (TextBlock)Root.FindName("MCpuPkg");
            _mCpuStapm = (TextBlock)Root.FindName("MCpuStapm");
            _lblMonGpuTitle = (TextBlock)Root.FindName("LblMonGpuTitle");
            _txtMonGpuMeta  = (TextBlock)Root.FindName("TxtMonGpuMeta");
            _lblMonGpuDed   = (TextBlock)Root.FindName("LblMonGpuDed");
            _lblMonGpuShr   = (TextBlock)Root.FindName("LblMonGpuShr");
            _mGpu3d    = (TextBlock)Root.FindName("MGpu3d");
            _mGpuDed   = (TextBlock)Root.FindName("MGpuDed");
            _mGpuShr   = (TextBlock)Root.FindName("MGpuShr");
            _mRamUsed  = (TextBlock)Root.FindName("MRamUsed");
            _mRamTotal = (TextBlock)Root.FindName("MRamTotal");
            _mRamPct   = (TextBlock)Root.FindName("MRamPct");

            _lblFanL       = (TextBlock)Root.FindName("LblFanL");
            _lblFanR       = (TextBlock)Root.FindName("LblFanR");
            _mFanL         = (TextBlock)Root.FindName("MFanL");
            _mFanR         = (TextBlock)Root.FindName("MFanR");
            _heatBarsHost  = (StackPanel)Root.FindName("HeatBarsHost");
            _txtThermEmpty = (TextBlock)Root.FindName("TxtThermEmpty");

            _panelLaptopPowerDetail  = (Grid)Root.FindName("PanelLaptopPowerDetail");
            _panelDesktopPowerDetail = (Grid)Root.FindName("PanelDesktopPowerDetail");
            _mPdPort       = (TextBlock)Root.FindName("MPdPort");
            _mPdSpec       = (TextBlock)Root.FindName("MPdSpec");
            _mPdCap        = (TextBlock)Root.FindName("MPdCap");
            _mBatElec      = (TextBlock)Root.FindName("MBatElec");
            _txtBatPctInfo = (TextBlock)Root.FindName("TxtBatPctInfo");
            _txtBatHealth  = (TextBlock)Root.FindName("TxtBatHealth");
            _txtBatCap     = (TextBlock)Root.FindName("TxtBatCap");
            _txtBatCycles  = (TextBlock)Root.FindName("TxtBatCycles");
            _mDeskCpuPkg   = (TextBlock)Root.FindName("MDeskCpuPkg");
            _mDeskCpuLimit = (TextBlock)Root.FindName("MDeskCpuLimit");
            _mDeskGpuPwr   = (TextBlock)Root.FindName("MDeskGpuPwr");
            _mDeskTotalPwr = (TextBlock)Root.FindName("MDeskTotalPwr");
            _colDeskGpuPwr = (StackPanel)Root.FindName("ColDeskGpuPwr");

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
            Color accent = (Color)_win.Resources["AccentColor"];
            Color turbo  = (Color)_win.Resources["TurboColor"];
            Color warn   = (Color)_win.Resources["WarnColor"];
            Color chg    = (Color)_win.Resources["ChargeColor"];
            Color eco    = (Color)_win.Resources["EcoColor"];

            Brush accentBrush = (Brush)_win.Resources["AccentBrush"];
            Brush turboBrush  = (Brush)_win.Resources["TurboBrush"];
            Brush warnBrush   = (Brush)_win.Resources["WarnBrush"];
            Brush chgBrush    = (Brush)_win.Resources["ChargeBrush"];
            Brush ecoBrush    = (Brush)_win.Resources["EcoBrush"];

            if (_activeTab == 0) // 性能
            {
                Color c = (s.PerfTier == PerfTier.FullBoost) ? turbo : accent;
                Brush cb = (s.PerfTier == PerfTier.FullBoost) ? turboBrush : accentBrush;

                _txtHeroKind.Text = "处理器占用";
                _txtHeroVal.Text = t.CpuLoadPct.ToString();
                _txtHeroVal.Foreground = priBrush;
                _txtHeroUnit.Text = "%";
                _txtHeroRightTop.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
                _txtHeroRightTop.Foreground = priBrush;
                _txtHeroRightSub.Text = (t.CpuPackageWatts > 0.05) ? string.Format("CPU 功耗 {0:F1} W", t.CpuPackageWatts) : "实时负载";

                _dotLegendPri.Fill = cb;
                _lblLegendPri.Text = string.Format("处理器 {0}%", t.CpuLoadPct);
                _dotLegendSec.Fill = mutedBrush;
                _lblLegendSec.Text = string.Format("核显 {0}% · 内存 {1}%", t.GpuLoadPct, t.RamLoadPct);

                Charts.DrawSparkline(_chartCanvas, s.CpuLoadHist, c, 0, 100, false, 304, 60, "%", mutedBrush);

                _mCpuFreq.Text  = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
                _mCpuPkg.Text   = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
                int limW = (s.Smu != null && s.Smu.Ok) ? (int)Math.Round(s.Smu.StapmLimit) : t.StapmLimitW;
                _mCpuStapm.Text = (limW > 0) ? (limW + " W") : "--";

                GpuSample dg = (s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete) ? s.PrimaryGpu : null;
                if (dg != null)
                {
                    string shortName = HomePageController.FormatShortGpuName(dg.Name);
                    _lblMonGpuTitle.Text = shortName;
                    string meta = "";
                    if (dg.TempC > 0) meta = dg.TempC + " ℃";
                    if (dg.PowerWatts >= 0.5)
                        meta = string.IsNullOrEmpty(meta) ? string.Format("{0:F0} W", dg.PowerWatts) : string.Format("{0} · {1:F0} W", meta, dg.PowerWatts);
                    _txtMonGpuMeta.Text = meta;
                    _txtMonGpuMeta.Visibility = string.IsNullOrEmpty(meta) ? Visibility.Collapsed : Visibility.Visible;

                    _mGpu3d.Text = dg.Load3dPct + "%";
                    _lblMonGpuDed.Text = "显存占用";
                    if (dg.VramTotalMb > 0)
                        _mGpuDed.Text = string.Format("{0:F1}/{1:F0} GB", dg.VramUsedMb / 1024.0, dg.VramTotalMb / 1024.0);
                    else if (dg.VramUsedMb > 0)
                        _mGpuDed.Text = string.Format("{0:F1} GB", dg.VramUsedMb / 1024.0);
                    else
                        _mGpuDed.Text = "--";

                    _lblMonGpuShr.Text = "显卡功耗";
                    _mGpuShr.Text = (dg.PowerWatts >= 0.5) ? string.Format("{0:F0} W", dg.PowerWatts) : "--";

                    _lblLegendSec.Text = string.Format("{0} {1}% · 内存 {2}%", shortName, dg.Load3dPct, t.RamLoadPct);
                }
                else
                {
                    _lblMonGpuTitle.Text = "核显";
                    _txtMonGpuMeta.Text = "";
                    _txtMonGpuMeta.Visibility = Visibility.Collapsed;
                    _lblMonGpuDed.Text = "专用显存";
                    _lblMonGpuShr.Text = "共享内存";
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
                if (s.Fans != null && s.Fans.Count > 0)
                {
                    int listMax = -1;
                    for (int i = 0; i < s.Fans.Count; i++)
                        if (s.Fans[i] != null && s.Fans[i].Rpm > listMax) listMax = s.Fans[i].Rpm;
                    if (listMax >= 0) fanMax = listMax;
                }
                _txtHeroRightTop.Text = (fanMax < 0) ? "--" : (fanMax == 0 ? "风扇停转" : (fanMax + " RPM"));
                _txtHeroRightTop.Foreground = priBrush;
                _txtHeroRightSub.Text = (items.Count > 0) ? string.Format("{0} 个温区在线", items.Count) : "无温区数据";

                _dotLegendPri.Fill = isHot ? turboBrush : warnBrush;
                _lblLegendPri.Text = (heroT > 0) ? string.Format("当前 {0} ℃", heroT) : "当前 --";
                _dotLegendSec.Fill = mutedBrush;
                _lblLegendSec.Text = (t.BatteryTempC > 0) ? string.Format("电芯 {0} ℃", t.BatteryTempC) : "60 秒曲线";

                Charts.DrawSparkline(_chartCanvas, s.TempHist, isHot ? turbo : warn, 30, 100, false, 304, 60, "℃", mutedBrush);

                bool hasExtraFans = (s.Fans != null && s.Fans.Count > 2);
                if (s.Fans != null && s.Fans.Count > 0 && !s.Capabilities.HasFlag(DeviceCapabilities.HasBattery))
                {
                    FanChannelSample f0 = s.Fans[0];
                    _lblFanL.Text = (f0 != null && !string.IsNullOrEmpty(f0.Name)) ? f0.Name : "风扇 1";
                    _mFanL.Text = FormatFanReading(f0, true);
                    if (s.Fans.Count > 1)
                    {
                        FanChannelSample f1 = s.Fans[1];
                        _lblFanR.Text = (f1 != null && !string.IsNullOrEmpty(f1.Name)) ? f1.Name : "风扇 2";
                        _mFanR.Text = FormatFanReading(f1, true);
                    }
                    else
                    {
                        _lblFanR.Text = "";
                        _mFanR.Text = "";
                    }
                }
                else
                {
                    _lblFanL.Text = "左风扇";
                    _lblFanR.Text = "右风扇";
                    _mFanL.Text = (t.Fan0Rpm < 0) ? "--" : (t.Fan0Rpm == 0 ? "停转" : (t.Fan0Rpm + " RPM"));
                    _mFanR.Text = (t.Fan1Rpm < 0) ? "--" : (t.Fan1Rpm == 0 ? "停转" : (t.Fan1Rpm + " RPM"));
                }

                bool hasAnyTherm = (items.Count > 0 || hasExtraFans);
                _txtThermEmpty.Visibility = hasAnyTherm ? Visibility.Collapsed : Visibility.Visible;
                _heatBarsHost.Visibility  = hasAnyTherm ? Visibility.Visible : Visibility.Collapsed;

                if (hasExtraFans)
                {
                    int extraCount = Math.Min(3, s.Fans.Count - 2);
                    int maxThermRows = Math.Max(3, 8 - extraCount);
                    List<ThermalSensorItem> capped = items;
                    if (items.Count > maxThermRows)
                    {
                        items.Sort(delegate(ThermalSensorItem a, ThermalSensorItem b) { return b.TempC.CompareTo(a.TempC); });
                        capped = items.GetRange(0, maxThermRows);
                    }
                    Charts.RenderHeatBars(
                        _heatBarsHost, capped,
                        (Brush)_win.Resources["CoolBarBrush"],
                        warnBrush,
                        turboBrush,
                        (Brush)_win.Resources["TrackBg"],
                        priBrush,
                        secBrush,
                        playIntro);

                    for (int i = 2; i < s.Fans.Count && (i - 2) < extraCount; i++)
                    {
                        FanChannelSample ef = s.Fans[i];
                        if (ef == null) continue;
                        Grid frow = new Grid { Height = 16, Margin = new Thickness(0, 1, 0, 0) };
                        frow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
                        frow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        frow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        TextBlock flbl = new TextBlock
                        {
                            Text = string.IsNullOrEmpty(ef.Name) ? ("风扇 " + (i + 1)) : ef.Name,
                            FontSize = 11,
                            Foreground = mutedBrush,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };
                        Grid.SetColumn(flbl, 0);
                        frow.Children.Add(flbl);

                        double dutyRatio = (ef.DutyPct >= 0) ? Math.Max(0.05, Math.Min(1.0, ef.DutyPct / 100.0)) : 0.0;
                        Grid fbarHost = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
                        fbarHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = (Brush)_win.Resources["TrackBg"] });
                        if (dutyRatio > 0)
                        {
                            Grid fg = new Grid();
                            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(dutyRatio, GridUnitType.Star) });
                            fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - dutyRatio), GridUnitType.Star) });
                            Border ff = new Border { CornerRadius = new CornerRadius(2), Background = accentBrush };
                            Grid.SetColumn(ff, 0);
                            fg.Children.Add(ff);
                            fbarHost.Children.Add(fg);
                        }
                        Grid.SetColumn(fbarHost, 1);
                        frow.Children.Add(fbarHost);

                        TextBlock fval = new TextBlock
                        {
                            Text = FormatFanReading(ef),
                            FontSize = 11,
                            Foreground = priBrush,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        Typography.SetNumeralAlignment(fval, FontNumeralAlignment.Tabular);
                        Grid.SetColumn(fval, 2);
                        frow.Children.Add(fval);
                        _heatBarsHost.Children.Add(frow);
                    }
                }
                else
                {
                    Charts.RenderHeatBars(
                        _heatBarsHost, items,
                        (Brush)_win.Resources["CoolBarBrush"],
                        warnBrush,
                        turboBrush,
                        (Brush)_win.Resources["TrackBg"],
                        priBrush,
                        secBrush,
                        playIntro);
                }
            }
            else if (_activeTab == 2) // 供电
            {
                bool hasBat = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
                _panelLaptopPowerDetail.Visibility  = hasBat ? Visibility.Visible : Visibility.Collapsed;
                _panelDesktopPowerDetail.Visibility = hasBat ? Visibility.Collapsed : Visibility.Visible;
                if (!hasBat)
                {
                    string cpuWStrNoBat = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
                    _txtHeroKind.Text = "CPU 功耗";
                    _txtHeroVal.Text = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1}", t.CpuPackageWatts) : "--";
                    _txtHeroVal.Foreground = priBrush;
                    _txtHeroUnit.Text = "W";
                    _txtHeroRightTop.Text = "交流供电";
                    _txtHeroRightTop.Foreground = secBrush;
                    _txtHeroRightSub.Text = "无电池设备";

                    _dotLegendPri.Fill = accentBrush;
                    _lblLegendPri.Text = "CPU 功耗 " + cpuWStrNoBat;
                    _dotLegendSec.Fill = mutedBrush;
                    _lblLegendSec.Text = "交流直供";

                    Charts.DrawSparkline(_chartCanvas, s.CpuPkgHist, accent, 0, 10.0, true, 304, 60, " W", mutedBrush);

                    _mDeskCpuPkg.Text = cpuWStrNoBat;
                    if (s.Smu != null && s.Smu.Ok)
                    {
                        if (s.Smu.FastLimit > 0.5 && Math.Abs(s.Smu.FastLimit - s.Smu.StapmLimit) > 1.0)
                            _mDeskCpuLimit.Text = string.Format("{0:F0} / {1:F0} W", s.Smu.StapmLimit, s.Smu.FastLimit);
                        else
                            _mDeskCpuLimit.Text = string.Format("{0:F0} W", s.Smu.StapmLimit);
                    }
                    else
                    {
                        _mDeskCpuLimit.Text = (t.StapmLimitW > 0) ? (t.StapmLimitW + " W") : "--";
                    }

                    bool hasDeskGpu = s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
                    double gpuW = (hasDeskGpu && s.PrimaryGpu.PowerWatts >= 0.5) ? s.PrimaryGpu.PowerWatts : -1.0;
                    _colDeskGpuPwr.Visibility = hasDeskGpu ? Visibility.Visible : Visibility.Collapsed;
                    _mDeskGpuPwr.Text = (gpuW >= 0.5) ? string.Format("{0:F1} W", gpuW) : "--";

                    double totalW = (t.CpuPackageWatts > 0.05 ? t.CpuPackageWatts : 0.0) + (gpuW >= 0.5 ? gpuW : 0.0);
                    _mDeskTotalPwr.Text = (totalW > 0.05) ? string.Format("{0:F1} W", totalW) : "--";
                    return;
                }

                int pct = s.Power.Percent >= 0 ? s.Power.Percent : t.BatteryPercent;
                string cpuWStr = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";

                double peakPosW, peakNegW;
                bool isBidir = Charts.DrawPowerDynamicsChart(
                    _chartCanvas,
                    s.NetBatPowerHist,
                    s.CpuPkgHist,
                    t.FlowKind,
                    chg,
                    warn,
                    accent,
                    (Brush)_win.Resources["DividerBrush"],
                    mutedBrush,
                    304, 60,
                    out peakPosW,
                    out peakNegW);

                _txtHeroUnit.Text = "W";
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

                _dotLegendPri.Fill = accentBrush;
                _lblLegendPri.Text = string.Format("读取 {0:F1} MB/s", t.DiskReadMBs);
                _dotLegendSec.Fill = chgBrush;
                _lblLegendSec.Text = string.Format("写入 {0:F1} MB/s", t.DiskWriteMBs);

                Charts.DrawDualSparkline(_chartCanvas, s.DiskReadHist, accent, s.DiskWriteHist, chg, 15.0, 304, 60, " MB/s", mutedBrush, false);

                if (t.DiskCTotalGb > 1)
                {
                    double used = Math.Max(0, t.DiskCTotalGb - t.DiskCFreeGb);
                    double ratio = Math.Max(0.02, Math.Min(1.0, used / t.DiskCTotalGb));
                    int usedPct = (int)Math.Round(ratio * 100.0);
                    _mDiskPct.Text   = string.Format("已用 {0}%", usedPct);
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
            if (f.Rpm == 0 && f.DutyPct >= 0) return string.Format("停转 · {0}%", f.DutyPct);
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
