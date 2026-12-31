using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace HwCharge
{
    internal sealed class MonitorPageController
    {
        private static readonly string[] TabLabels = new string[] { "性能", "散热", "供电", "磁盘", "网络" };

        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly ScrollViewer _scroll;
        private readonly StackPanel _tabPerf, _tabThermal, _tabPower, _tabDisk, _tabNet, _viewDiskSmart;

        // 性能
        private readonly TextBlock _txtPerfHeroLbl, _txtPerfHeroVal, _txtPerfHeroSub;
        private readonly Canvas _perfSparkCanvas;
        private readonly StackPanel _perfKvHost;

        // 散热
        private readonly TextBlock _txtThermHeroVal;
        private readonly Canvas _thermSparkCanvas;
        private readonly StackPanel _thermTempHost, _thermFanHost;

        // 供电
        private readonly TextBlock _txtPowHeroLbl, _txtPowHeroVal, _txtPowHeroUnit, _txtPowHeroSub;
        private readonly StackPanel _powSplitWrap;
        private readonly TextBlock _txtPowSplitCpu, _txtPowSplitGpu;
        private readonly ColumnDefinition _colPowCpu, _colPowGpu;
        private readonly Canvas _powSparkCanvas;
        private readonly StackPanel _powKvHost;

        // 磁盘
        private readonly TextBlock _txtDiskHeroVal, _txtDiskHeroSub;
        private readonly Canvas _diskSparkCanvas;
        private readonly StackPanel _diskStatsHost, _diskPartsHost, _smartDetailHost, _diskPreviewHost;

        // 网络
        private readonly TextBlock _txtNetHeroVal, _txtNetHeroUnit;
        private readonly Canvas _netSparkCanvas;
        private readonly StackPanel _netKvHost;

        private int _activeTab;
        private bool _inSmartSubView;
        private double _diskPeakMBs;
        private double _netDownPeakKBs;
        private double _netUpPeakKBs;
        private HubState _lastState;

        private struct KvItem
        {
            public string Label;
            public string Value;
            public Brush ValueBrush;
            public KvItem(string l, string v, Brush b = null) { Label = l; Value = v; ValueBrush = b; }
        }

        public MonitorPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("MonitorPage.xaml");

            _scroll        = (ScrollViewer)Root.FindName("MonScroll");
            _tabPerf       = (StackPanel)Root.FindName("TabPerf");
            _tabThermal    = (StackPanel)Root.FindName("TabThermal");
            _tabPower      = (StackPanel)Root.FindName("TabPower");
            _tabDisk       = (StackPanel)Root.FindName("TabDisk");
            _tabNet        = (StackPanel)Root.FindName("TabNet");
            _viewDiskSmart = (StackPanel)Root.FindName("ViewDiskSmart");

            _txtPerfHeroLbl  = (TextBlock)Root.FindName("TxtPerfHeroLbl");
            _txtPerfHeroVal  = (TextBlock)Root.FindName("TxtPerfHeroVal");
            _txtPerfHeroSub  = (TextBlock)Root.FindName("TxtPerfHeroSub");
            _perfSparkCanvas = (Canvas)Root.FindName("PerfSparkCanvas");
            _perfKvHost      = (StackPanel)Root.FindName("PerfKvHost");

            _txtThermHeroVal  = (TextBlock)Root.FindName("TxtThermHeroVal");
            _thermSparkCanvas = (Canvas)Root.FindName("ThermSparkCanvas");
            _thermTempHost    = (StackPanel)Root.FindName("ThermTempHost");
            _thermFanHost     = (StackPanel)Root.FindName("ThermFanHost");

            _txtPowHeroLbl  = (TextBlock)Root.FindName("TxtPowHeroLbl");
            _txtPowHeroVal  = (TextBlock)Root.FindName("TxtPowHeroVal");
            _txtPowHeroUnit = (TextBlock)Root.FindName("TxtPowHeroUnit");
            _txtPowHeroSub  = (TextBlock)Root.FindName("TxtPowHeroSub");
            _powSplitWrap   = (StackPanel)Root.FindName("PowSplitWrap");
            _txtPowSplitCpu = (TextBlock)Root.FindName("TxtPowSplitCpu");
            _txtPowSplitGpu = (TextBlock)Root.FindName("TxtPowSplitGpu");
            _colPowCpu      = (ColumnDefinition)Root.FindName("ColPowCpu");
            _colPowGpu      = (ColumnDefinition)Root.FindName("ColPowGpu");
            _powSparkCanvas = (Canvas)Root.FindName("PowSparkCanvas");
            _powKvHost      = (StackPanel)Root.FindName("PowKvHost");

            _txtDiskHeroVal   = (TextBlock)Root.FindName("TxtDiskHeroVal");
            _txtDiskHeroSub   = (TextBlock)Root.FindName("TxtDiskHeroSub");
            _diskSparkCanvas  = (Canvas)Root.FindName("DiskSparkCanvas");
            _diskStatsHost    = (StackPanel)Root.FindName("DiskStatsHost");
            _diskPartsHost    = (StackPanel)Root.FindName("DiskPartsHost");
            _smartDetailHost  = (StackPanel)Root.FindName("SmartDetailHost");
            _diskPreviewHost  = (StackPanel)Root.FindName("DiskPreviewHost");

            _txtNetHeroVal  = (TextBlock)Root.FindName("TxtNetHeroVal");
            _txtNetHeroUnit = (TextBlock)Root.FindName("TxtNetHeroUnit");
            _netSparkCanvas = (Canvas)Root.FindName("NetSparkCanvas");
            _netKvHost      = (StackPanel)Root.FindName("NetKvHost");

            ((Button)Root.FindName("BtnCopyPerf")).Click  += delegate { CopyCurrentTab(); };
            ((Button)Root.FindName("BtnCopyTherm")).Click += delegate { CopyCurrentTab(); };
            ((Button)Root.FindName("BtnCopyPow")).Click   += delegate { CopyCurrentTab(); };
            ((Button)Root.FindName("BtnCopyDisk")).Click  += delegate { CopyCurrentTab(); };
            ((Button)Root.FindName("BtnCopyNet")).Click   += delegate { CopyCurrentTab(); };
            ((Button)Root.FindName("BtnCopySmart")).Click += delegate { CopyCurrentTab(); };
        }

        private void ExitSmartSubView()
        {
            _inSmartSubView = false;
            _win.ClearHeaderBackMode();
            UpdateTabVisibility();
            _scroll.ScrollToTop();
        }

        public void SyncHeaderTabs()
        {
            _win.SetHeaderTabs(TabLabels, _activeTab, SelectTab);
            if (_inSmartSubView)
                _win.SetHeaderBackMode("磁盘 · SMART", ExitSmartSubView);
        }

        public void OnNavigatedTo()
        {
            SyncHeaderTabs();
            UpdateTabVisibility();
            if (_activeTab == 3) _host.RefreshDiskSmartAsync(false);
        }

        public void SelectTab(int idx)
        {
            if (idx < 0 || idx >= TabLabels.Length) idx = 0;
            _activeTab = idx;
            _inSmartSubView = false;
            _win.ClearHeaderBackMode();
            _win.UpdateHeaderTabActive(_activeTab);
            UpdateTabVisibility();
            _scroll.ScrollToTop();
            if (_activeTab == 3) _host.RefreshDiskSmartAsync(false);
            if (_lastState != null) Render(_lastState);
        }

        public bool TryExitSubView()
        {
            if (_inSmartSubView)
            {
                ExitSmartSubView();
                return true;
            }
            return false;
        }

        private void UpdateTabVisibility()
        {
            _tabPerf.Visibility       = (!_inSmartSubView && _activeTab == 0) ? Visibility.Visible : Visibility.Collapsed;
            _tabThermal.Visibility    = (!_inSmartSubView && _activeTab == 1) ? Visibility.Visible : Visibility.Collapsed;
            _tabPower.Visibility      = (!_inSmartSubView && _activeTab == 2) ? Visibility.Visible : Visibility.Collapsed;
            _tabDisk.Visibility       = (!_inSmartSubView && _activeTab == 3) ? Visibility.Visible : Visibility.Collapsed;
            _tabNet.Visibility        = (!_inSmartSubView && _activeTab == 4) ? Visibility.Visible : Visibility.Collapsed;
            _viewDiskSmart.Visibility = _inSmartSubView ? Visibility.Visible : Visibility.Collapsed;
        }

        private Brush TempBrush(int tempC)
        {
            return TempBrush(tempC, 75, 85);
        }

        private Brush TempBrush(int tempC, int warnC, int dangerC)
        {
            if (tempC >= dangerC) return (Brush)_win.Resources["DangerBrush"];
            if (tempC >= warnC) return (Brush)_win.Resources["WarnBrush"];
            return (Brush)_win.Resources["TextPrimary"];
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODEW
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public uint dmFields;
            public int dmPositionX, dmPositionY;
            public uint dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
            public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettingsW(string lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

        private static bool TryGetPrimaryPhysicalMode(out int w, out int h, out int hz)
        {
            w = 0; h = 0; hz = 0;
            try
            {
                DEVMODEW dm = new DEVMODEW();
                dm.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODEW));
                if (EnumDisplaySettingsW(null, -1, ref dm) && dm.dmPelsWidth > 0 && dm.dmPelsHeight > 0)
                {
                    w = (int)dm.dmPelsWidth;
                    h = (int)dm.dmPelsHeight;
                    hz = (int)dm.dmDisplayFrequency;
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static string FormatLinkMbps(int mbps)
        {
            if (mbps <= 0) return "—";
            if (mbps % 1000 == 0) return (mbps / 1000) + " Gbps";
            if (mbps >= 1000) return string.Format("{0:F1} Gbps", mbps / 1000.0);
            return mbps + " Mbps";
        }

        private static string PerfTierLabel(PerfTier tier)
        {
            if (tier == PerfTier.QuietMeeting) return "省电";
            if (tier == PerfTier.FullBoost) return "高能";
            return "平衡";
        }

        private void AddSectionHeader(StackPanel host, string title, bool topDivider)
        {
            if (topDivider)
            {
                host.Children.Add(new Border
                {
                    Height = 1,
                    Background = (Brush)_win.Resources["DividerBrush"],
                    Margin = new Thickness(0, 5, 0, 5)
                });
            }
            host.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)_win.Resources["TextSecondary"],
                Margin = new Thickness(0, 0, 0, 3)
            });
        }

        /// <summary>带右侧状态文案的分节标题（节省一行纵向空间，用于风扇区展示档位/温源/接管状态）。</summary>
        private void AddSectionHeaderRight(StackPanel host, string title, string rightText, Brush rightBrush, bool topDivider)
        {
            if (topDivider)
            {
                host.Children.Add(new Border
                {
                    Height = 1,
                    Background = (Brush)_win.Resources["DividerBrush"],
                    Margin = new Thickness(0, 5, 0, 5)
                });
            }
            Grid g = new Grid { Margin = new Thickness(0, 0, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock t = new TextBlock
            {
                Text = title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)_win.Resources["TextSecondary"],
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = title
            };
            Grid.SetColumn(t, 0);
            g.Children.Add(t);
            TextBlock r = new TextBlock
            {
                Text = rightText ?? "",
                FontSize = 11,
                Foreground = rightBrush ?? (Brush)_win.Resources["TextSecondary"],
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            Grid.SetColumn(r, 1);
            g.Children.Add(r);
            host.Children.Add(g);
        }

        /// <summary>Quiet Fluent 统一双列 kv2（左标签右数值 + 中间 1px 竖线）。</summary>
        private void AddKv2Block(StackPanel host, List<KvItem> items)
        {
            if (items == null || items.Count == 0) return;
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];
            Brush div = (Brush)_win.Resources["DividerBrush"];

            int rows = (items.Count + 1) / 2;
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(17) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border vLine = new Border
            {
                Width = 1,
                Background = div,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 2, 0, 2)
            };
            Grid.SetColumn(vLine, 1);
            Grid.SetRowSpan(vLine, Math.Max(1, rows));
            g.Children.Add(vLine);

            for (int r = 0; r < rows; r++)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
                int idxL = r * 2;
                int idxR = r * 2 + 1;

                if (idxL < items.Count)
                {
                    Grid cellL = BuildKvCell(items[idxL], pri, sub);
                    Grid.SetRow(cellL, r);
                    Grid.SetColumn(cellL, 0);
                    g.Children.Add(cellL);
                }
                if (idxR < items.Count)
                {
                    Grid cellR = BuildKvCell(items[idxR], pri, sub);
                    Grid.SetRow(cellR, r);
                    Grid.SetColumn(cellR, 2);
                    g.Children.Add(cellR);
                }
            }
            host.Children.Add(g);
        }

        private static Grid BuildKvCell(KvItem it, Brush pri, Brush sub)
        {
            Grid cell = new Grid();
            // 标签列按内容自适应（不再被长数值挤成 "采..."）；数值列占满剩余宽度并允许省略号
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            TextBlock lbl = new TextBlock
            {
                Text = it.Label,
                FontSize = 12,
                Foreground = sub,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock val = new TextBlock
            {
                Text = it.Value,
                FontSize = 12,
                FontWeight = FontWeights.Medium,
                Foreground = it.ValueBrush ?? pri,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = it.Value,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Typography.SetNumeralAlignment(val, FontNumeralAlignment.Tabular);
            Grid.SetColumn(lbl, 0);
            Grid.SetColumn(val, 1);
            cell.Children.Add(lbl);
            cell.Children.Add(val);
            return cell;
        }

        private static string FormatDiskCapacity(double capacityGb)
        {
            if (capacityGb <= 0) return "—";
            if (capacityGb >= 1024.0) return string.Format("{0:F1} TB", capacityGb / 1024.0);
            return string.Format("{0:F0} GB", capacityGb);
        }

        private static string FanTempSourceLabel(FanTempSourceMode mode)
        {
            if (mode == FanTempSourceMode.Cpu) return "CPU";
            if (mode == FanTempSourceMode.Gpu) return "GPU";
            if (mode == FanTempSourceMode.SystemMax) return "整机最高";
            return "CPU/GPU";
        }

        public void Render(HubState s)
        {
            if (s == null) return;
            _lastState = s;

            double totDisk = s.Telemetry.DiskReadMBs + s.Telemetry.DiskWriteMBs;
            if (totDisk > _diskPeakMBs) _diskPeakMBs = totDisk;
            if (s.Telemetry.NetDownKBs > _netDownPeakKBs) _netDownPeakKBs = s.Telemetry.NetDownKBs;
            if (s.Telemetry.NetUpKBs > _netUpPeakKBs) _netUpPeakKBs = s.Telemetry.NetUpKBs;

            if (_inSmartSubView)
            {
                RenderSmartSubView(s);
                return;
            }

            switch (_activeTab)
            {
                case 0: RenderPerfTab(s); break;
                case 1: RenderThermalTab(s); break;
                case 2: RenderPowerTab(s); break;
                case 3: RenderDiskTab(s); break;
                case 4: RenderNetTab(s); break;
            }
        }

        private void RenderPerfTab(HubState s)
        {
            bool hasDgpu = s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu) && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
            Color accCol = (Color)_win.Resources["AccentColor"];
            Color gpuCol = (Color)_win.Resources["GpuColor"];

            // 原则：Hero 已表达的量不再在下方 kv 重复出现；区块按物理部件划分，4 的倍数成对排布。
            _txtPerfHeroLbl.Text = hasDgpu ? "CPU / GPU 占用" : "处理器占用";
            _txtPerfHeroVal.Text = s.Telemetry.CpuLoadPct.ToString();
            _txtPerfHeroSub.Text = hasDgpu ? string.Format("GPU {0}%", s.PrimaryGpu.Load3dPct) : (s.Telemetry.CpuFreqGhz > 0.1 ? string.Format("{0:F2} GHz", s.Telemetry.CpuFreqGhz) : "");

            if (hasDgpu)
                Charts.DrawDualSeries(_perfSparkCanvas, s.CpuLoadHist, accCol, s.GpuLoadHist, gpuCol, 0, 100, true, 320, 46, "%", (Brush)_win.Resources["TextMuted"], true);
            else
                Charts.DrawSparkline(_perfSparkCanvas, s.CpuLoadHist, accCol, 0, 100, true, 320, 46, "%", (Brush)_win.Resources["TextMuted"], 1.7);

            _perfKvHost.Children.Clear();
            AddSectionHeader(_perfKvHost, "处理器", false);
            List<KvItem> cpuItems = new List<KvItem>();
            if (s.Telemetry.CpuFreqGhz > 0.1) cpuItems.Add(new KvItem("主频", string.Format("{0:F2} GHz", s.Telemetry.CpuFreqGhz)));
            if (s.Telemetry.CpuPackageWatts > 0.1) cpuItems.Add(new KvItem("封装功耗", string.Format("{0:F1} W", s.Telemetry.CpuPackageWatts)));
            if (s.Telemetry.CpuTempC > 0) cpuItems.Add(new KvItem("封装温度", s.Telemetry.CpuTempC + " °C", TempBrush(s.Telemetry.CpuTempC)));
            cpuItems.Add(new KvItem("性能档位", PerfTierLabel(s.PerfTier)));
            AddKv2Block(_perfKvHost, cpuItems);

            if (hasDgpu)
            {
                GpuSample g = s.PrimaryGpu;
                string gpuTitle = string.IsNullOrEmpty(g.Name) ? "独立显卡" : g.Name.Replace("NVIDIA GeForce ", "").Trim();
                AddSectionHeader(_perfKvHost, gpuTitle, true);
                List<KvItem> gpuItems = new List<KvItem>();
                if (g.CoreClockMHz > 0) gpuItems.Add(new KvItem("核心频率", g.CoreClockMHz + " MHz"));
                if (g.MemoryClockMHz > 0) gpuItems.Add(new KvItem("显存频率", g.MemoryClockMHz + " MHz"));
                if (g.PowerWatts > 0.1)
                {
                    string pStr = (g.PowerLimitWatts > 1.0) ? string.Format("{0:F0} / {1:F0} W", g.PowerWatts, g.PowerLimitWatts) : string.Format("{0:F1} W", g.PowerWatts);
                    gpuItems.Add(new KvItem("功耗 / 上限", pStr));
                }
                if (g.TempC > 0) gpuItems.Add(new KvItem("核心温度", g.TempC + " °C", TempBrush(g.TempC)));
                if (g.VramTotalMb > 0)
                    gpuItems.Add(new KvItem("显存占用", string.Format("{0:F1} / {1:F0} GB", g.VramUsedMb / 1024.0, g.VramTotalMb / 1024.0)));
                if (g.FanDutyPct >= 0 || g.FanRpm >= 0)
                {
                    string fStr;
                    if (g.FanRpm > 0 && g.FanDutyPct > 0) fStr = string.Format("{0} RPM · {1}%", g.FanRpm, g.FanDutyPct);
                    else if (g.FanRpm > 0) fStr = g.FanRpm + " RPM";
                    else if (g.FanDutyPct == 0) fStr = "停转";
                    else fStr = g.FanDutyPct + "%";
                    gpuItems.Add(new KvItem("风扇", fStr));
                }
                if (g.CoreVoltageMv > 0) gpuItems.Add(new KvItem("核心电压", g.CoreVoltageMv + " mV"));
                if (g.HotspotTempC > 0) gpuItems.Add(new KvItem("热点温度", g.HotspotTempC + " °C", TempBrush(g.HotspotTempC)));
                AddKv2Block(_perfKvHost, gpuItems);
            }
            else if (s.Telemetry.GpuLoadPct >= 0 && (s.Telemetry.GpuTempC > 0 || s.Telemetry.GpuDedMemMb > 0))
            {
                AddSectionHeader(_perfKvHost, "核显", true);
                List<KvItem> igpuItems = new List<KvItem>();
                igpuItems.Add(new KvItem("占用", s.Telemetry.GpuLoadPct + "%"));
                if (s.Telemetry.GpuTempC > 0) igpuItems.Add(new KvItem("温度", s.Telemetry.GpuTempC + " °C", TempBrush(s.Telemetry.GpuTempC)));
                if (s.Telemetry.GpuDedMemMb > 0) igpuItems.Add(new KvItem("专用显存", string.Format("{0:F1} GB", s.Telemetry.GpuDedMemMb / 1024.0)));
                AddKv2Block(_perfKvHost, igpuItems);
            }

            AddSectionHeader(_perfKvHost, "内存", true);
            double freeGb = Math.Max(0, s.Telemetry.RamTotalGb - s.Telemetry.RamUsedGb);
            List<KvItem> ramItems = new List<KvItem>
            {
                new KvItem("已用", string.Format("{0:F1} GB", s.Telemetry.RamUsedGb)),
                new KvItem("可用", string.Format("{0:F1} GB", freeGb)),
                new KvItem("占用率", s.Telemetry.RamLoadPct + "%"),
                new KvItem("总容量", string.Format("{0:F0} GB", s.Telemetry.RamTotalGb))
            };
            AddKv2Block(_perfKvHost, ramItems);

            // 显示输出：通过 EnumDisplaySettingsW 读取真实物理分辨率与刷新率
            int cx, cy, physHz;
            if (TryGetPrimaryPhysicalMode(out cx, out cy, out physHz))
            {
                int hz = s.Display.CurrentHz > 0 ? s.Display.CurrentHz : (s.Display.PrimaryExternalHz > 0 ? s.Display.PrimaryExternalHz : physHz);
                AddSectionHeader(_perfKvHost, "显示输出", true);
                List<KvItem> dItems = new List<KvItem>();
                dItems.Add(new KvItem("分辨率", cx + " × " + cy));
                if (hz > 0) dItems.Add(new KvItem("刷新率", hz + " Hz"));
                AddKv2Block(_perfKvHost, dItems);
            }
        }

        private void RenderThermalTab(HubState s)
        {
            bool hasDgpu = s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu) && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
            bool hasBat = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            int maxT = s.Telemetry.CpuTempC;
            if (hasDgpu && s.PrimaryGpu.TempC > maxT) maxT = s.PrimaryGpu.TempC;

            _txtThermHeroVal.Text = (maxT > 0) ? maxT.ToString() : "—";
            _txtThermHeroVal.Foreground = (maxT > 0) ? TempBrush(maxT) : (Brush)_win.Resources["TextPrimary"];

            Color accCol = (Color)_win.Resources["AccentColor"];
            Color gpuCol = (Color)_win.Resources["GpuColor"];
            if (hasDgpu)
                Charts.DrawDualSeries(_thermSparkCanvas, s.TempHist, accCol, s.GpuTempHist, gpuCol, 20, 95, true, 320, 32, null, null, false);
            else
                Charts.DrawSparkline(_thermSparkCanvas, s.TempHist, accCol, 20, 95, true, 320, 32, null, null, 1.7);

            // 1. 核心与主板温度（CPU / GPU / 主板环境，笔记本另有 EC 温区）
            _thermTempHost.Children.Clear();
            AddSectionHeader(_thermTempHost, "核心与主板温度", false);
            List<KvItem> tItems = new List<KvItem>();
            if (s.Telemetry.CpuTempC > 0)
                tItems.Add(new KvItem("CPU 封装", s.Telemetry.CpuTempC + " °C", TempBrush(s.Telemetry.CpuTempC)));
            if (hasDgpu && s.PrimaryGpu.TempC > 0)
                tItems.Add(new KvItem("GPU 核心", s.PrimaryGpu.TempC + " °C", TempBrush(s.PrimaryGpu.TempC)));
            if (hasDgpu && s.PrimaryGpu.HotspotTempC > 0)
                tItems.Add(new KvItem("GPU 热点", s.PrimaryGpu.HotspotTempC + " °C", TempBrush(s.PrimaryGpu.HotspotTempC)));
            if (s.Telemetry.BoardTempC > 0)
                tItems.Add(new KvItem(hasDgpu ? "主板 SYSTIN" : "主板", s.Telemetry.BoardTempC + " °C", TempBrush(s.Telemetry.BoardTempC, 55, 65)));

            if (hasBat)
            {
                if (s.Telemetry.GpuTempC > 0) tItems.Add(new KvItem("核显", s.Telemetry.GpuTempC + " °C", TempBrush(s.Telemetry.GpuTempC)));
                if (s.Telemetry.SocTempC > 0) tItems.Add(new KvItem("供电模块", s.Telemetry.SocTempC + " °C", TempBrush(s.Telemetry.SocTempC, 70, 85)));
                if (s.Telemetry.ChargerTempC > 0) tItems.Add(new KvItem("充电芯片", s.Telemetry.ChargerTempC + " °C", TempBrush(s.Telemetry.ChargerTempC, 65, 80)));
                if (s.Telemetry.PalmTempC > 0) tItems.Add(new KvItem("掌托", s.Telemetry.PalmTempC + " °C", TempBrush(s.Telemetry.PalmTempC, 42, 48)));
                if (s.Telemetry.BatteryTempC > 0) tItems.Add(new KvItem("电芯", s.Telemetry.BatteryTempC + " °C", TempBrush(s.Telemetry.BatteryTempC, 45, 55)));
            }
            else if (!hasDgpu && s.Telemetry.SocTempC > 0)
            {
                tItems.Add(new KvItem("EC 副温区", s.Telemetry.SocTempC + " °C", TempBrush(s.Telemetry.SocTempC, 65, 80)));
            }
            if (hasDgpu && !string.IsNullOrEmpty(s.PrimaryGpu.ThrottleHint))
                tItems.Add(new KvItem("GPU 限速", s.PrimaryGpu.ThrottleHint, (Brush)_win.Resources["WarnBrush"]));
            AddKv2Block(_thermTempHost, tItems);

            // 2. 内存（SMBus JC-42.4 保留物理地址）与硬盘温度（按 NVMe / SATA 区分阈值）
            List<KvItem> mItems = new List<KvItem>();
            bool addedPerDimm = false;
            if (!string.IsNullOrEmpty(s.DimmTempDetail))
            {
                string[] parts = s.DimmTempDetail.Split(new char[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    string[] kv = parts[i].Trim().Split('=');
                    if (kv.Length == 2)
                    {
                        string addr = kv[0].Trim();
                        string tStr = kv[1].Trim().Replace("C", "").Trim();
                        double tv;
                        if (double.TryParse(tStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tv))
                        {
                            mItems.Add(new KvItem("内存 " + addr, Math.Round(tv) + " °C", TempBrush((int)Math.Round(tv), 55, 65)));
                            addedPerDimm = true;
                        }
                    }
                }
            }
            if (!addedPerDimm && s.Telemetry.MemTempC > 0)
                mItems.Add(new KvItem("内存", s.Telemetry.MemTempC + " °C", TempBrush(s.Telemetry.MemTempC, 55, 65)));

            // 硬盘温度：NVMe 系统盘在前，SATA 盘在后
            for (int pass = 0; pass < 2; pass++)
            {
                if (s.DiskSmarts == null) break;
                int idx = 0;
                for (int i = 0; i < s.DiskSmarts.Count; i++)
                {
                    PhysicalDiskSmartSample sm = s.DiskSmarts[i];
                    if (sm == null || sm.TempC <= 0) continue;
                    bool nvme = sm.IsNvme;
                    if ((pass == 0 && !nvme) || (pass == 1 && nvme)) continue;
                    idx++;
                    string lbl = nvme ? (idx == 1 ? "NVMe 固态" : "NVMe 固态 " + idx)
                                      : (idx == 1 ? "SATA 硬盘" : "SATA 硬盘 " + idx);
                    Brush tb = nvme ? TempBrush(sm.TempC, 65, 75) : TempBrush(sm.TempC, 50, 60);
                    mItems.Add(new KvItem(lbl, sm.TempC + " °C", tb));
                }
            }
            if (mItems.Count > 0)
            {
                AddSectionHeader(_thermTempHost, "内存与硬盘温度", true);
                AddKv2Block(_thermTempHost, mItems);
            }

            // 3. 风扇：颜色与徽章统一表达“可控 vs 只读”，标题右侧给出控制状态/档位/温源
            _thermFanHost.Children.Clear();
            List<FanChannelSample> visibleFans = new List<FanChannelSample>();
            if (s.Fans != null)
            {
                for (int i = 0; i < s.Fans.Count; i++)
                {
                    FanChannelSample f = s.Fans[i];
                    if (f == null) continue;
                    if (f.Rpm <= 0 && f.DutyPct < 0) continue;                       // 无转速无占空比（空口）
                    if (hasDgpu && f.Rpm == 0 && !f.IsPump && !f.IsGpu) continue;     // 主板空口
                    visibleFans.Add(f);
                }
            }
            if (visibleFans.Count > 0)
            {
                Brush accBr  = (Brush)_win.Resources["AccentBrush"];
                Brush trkBr  = (Brush)_win.Resources["TrackBg"];
                Brush pri    = (Brush)_win.Resources["TextPrimary"];
                Brush sub    = (Brush)_win.Resources["TextSecondary"];
                string fanRight = s.FanControlActive
                    ? string.Format("已接管 · {0} · 温源 {1}", FanCurveEngine.FormatFanPresetName(s.FanPreset), FanTempSourceLabel(s.FanTempSource))
                    : "BIOS 自动 · 未接管";
                AddSectionHeaderRight(_thermFanHost, "风扇转速", fanRight, s.FanControlActive ? accBr : sub, true);

                int roCount = 0;
                for (int i = 0; i < visibleFans.Count; i++)
                {
                    FanChannelSample f = visibleFans[i];
                    bool isRo = f.IsPump || f.IsGpu || !f.CanControl;
                    if (isRo) roCount++;
                    // 占空比与转速不一致时（如 NVML 报 0% 但 MAHM 转速 1200），条长按转速归一化，避免“1200 RPM 空条”
                    double ratio = (f.DutyPct > 0 || f.Rpm <= 0)
                        ? Math.Max(0.05, Math.Min(1.0, f.DutyPct / 100.0))
                        : Math.Max(0.05, Math.Min(1.0, f.Rpm / 3000.0));

                    string valText;
                    if (!hasBat && !hasDgpu)
                        valText = (f.DutyPct >= 0) ? (f.DutyPct + "%") : "—";
                    else if (f.Rpm > 0 && f.DutyPct > 0)
                        valText = string.Format("{0} RPM · {1}%", f.Rpm, f.DutyPct);
                    else if (f.Rpm > 0)
                        valText = f.Rpm + " RPM";
                    else
                        valText = (f.DutyPct >= 0) ? (f.DutyPct + "%") : "—";

                    StackPanel fanRow = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 2, 0, 0) };
                    Grid top = new Grid();
                    top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    StackPanel leftSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    leftSp.Children.Add(new TextBlock { Text = f.Name, FontSize = 12, Foreground = pri, VerticalAlignment = VerticalAlignment.Center });
                    if (isRo && hasDgpu)
                    {
                        leftSp.Children.Add(new Border
                        {
                            CornerRadius = new CornerRadius(3),
                            Background = (Brush)_win.Resources["CardBg"],
                            Padding = new Thickness(4, 1, 4, 1),
                            Margin = new Thickness(6, 0, 0, 0),
                            ToolTip = "由主板 BIOS / 显卡策略控制，MagicHub 只读不接管",
                            Child = new TextBlock { Text = "只读", FontSize = 11, Foreground = sub }
                        });
                    }
                    Grid.SetColumn(leftSp, 0);
                    top.Children.Add(leftSp);

                    TextBlock valTb = new TextBlock { Text = valText, FontSize = 12, Foreground = sub, VerticalAlignment = VerticalAlignment.Center };
                    Typography.SetNumeralAlignment(valTb, FontNumeralAlignment.Tabular);
                    Grid.SetColumn(valTb, 1);
                    top.Children.Add(valTb);
                    fanRow.Children.Add(top);

                    Grid barHost = new Grid { Height = 3, Margin = new Thickness(0, 3, 0, 0) };
                    barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = trkBr });
                    Grid fg = new Grid();
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                    fg.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = isRo ? sub : accBr });
                    barHost.Children.Add(fg);
                    fanRow.Children.Add(barHost);

                    _thermFanHost.Children.Add(fanRow);
                }
            }
        }

        private void RenderPowerTab(HubState s)
        {
            bool hasDgpu = s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu) && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
            bool hasBat = s.Capabilities.HasFlag(DeviceCapabilities.HasBattery);
            Color accCol = (Color)_win.Resources["AccentColor"];
            Color chgCol = (Color)_win.Resources["ChargeColor"];
            Color warnCol = (Color)_win.Resources["WarnColor"];

            _powKvHost.Children.Clear();

            if (hasDgpu)
            {
                double cpuW = Math.Max(0, s.Telemetry.CpuPackageWatts);
                double gpuW = Math.Max(0, s.PrimaryGpu.PowerWatts);
                double totW = cpuW + gpuW;

                _txtPowHeroLbl.Text = "CPU + GPU 功耗";
                _txtPowHeroVal.Text = (totW > 0.1) ? Math.Round(totW).ToString("F0") : "—";
                _txtPowHeroUnit.Text = "W";
                _txtPowHeroSub.Text = string.Format("CPU {0:F0} W · GPU {1:F0} W", cpuW, gpuW);

                _powSplitWrap.Visibility = Visibility.Visible;
                _powSparkCanvas.Visibility = Visibility.Visible;
                _colPowCpu.Width = new GridLength(Math.Max(1.0, cpuW), GridUnitType.Star);
                _colPowGpu.Width = new GridLength(Math.Max(1.0, gpuW), GridUnitType.Star);
                int cpuPct = (totW > 0.1) ? (int)Math.Round(cpuW * 100.0 / totW) : 0;
                int gpuPct = (totW > 0.1) ? (100 - cpuPct) : 0;
                _txtPowSplitCpu.Text = string.Format("CPU {0}%", cpuPct);
                _txtPowSplitGpu.Text = string.Format("GPU {0}%", gpuPct);
                Color gpuCol = (Color)_win.Resources["GpuColor"];
                Charts.DrawDualSeries(_powSparkCanvas, s.CpuPkgHist, accCol, s.GpuPowerHist, gpuCol, 0, 120, true, 320, 44, " W", (Brush)_win.Resources["TextMuted"], false);

                // 功耗墙：只放上限制约与触墙状态，实时功耗由上方 Hero 与占比条表达
                AddSectionHeader(_powKvHost, "功耗墙", false);
                List<KvItem> items = new List<KvItem>();
                bool pl1Hit = false;
                if (s.Smu != null && s.Smu.Ok)
                {
                    if (s.Smu.StapmLimit > 0)
                    {
                        items.Add(new KvItem("PL1 持续墙", string.Format("{0:F0} W", s.Smu.StapmLimit)));
                        pl1Hit = cpuW >= s.Smu.StapmLimit * 0.98;
                    }
                    if (s.Smu.FastLimit > 0) items.Add(new KvItem("PL2 峰值墙", string.Format("{0:F0} W", s.Smu.FastLimit)));
                }
                if (s.PrimaryGpu.PowerLimitWatts > 1.0)
                    items.Add(new KvItem("GPU 功耗墙", string.Format("{0:F0} W", s.PrimaryGpu.PowerLimitWatts)));
                items.Add(new KvItem("运行状态", pl1Hit ? "CPU 触及 PL1" : "未触功耗墙", pl1Hit ? (Brush)_win.Resources["WarnBrush"] : (Brush)_win.Resources["TextSecondary"]));
                AddKv2Block(_powKvHost, items);

                // 主板 Nuvoton HWM 只读电压（6 路白名单，排成 3 行双列）
                List<KvItem> vItems = new List<KvItem>();
                if (s.BoardVcoreMv > 0) vItems.Add(new KvItem("CPU 核心电压", string.Format("{0:F3} V", s.BoardVcoreMv / 1000.0)));
                if (s.BoardV33Mv > 0)   vItems.Add(new KvItem("+3.3V", string.Format("{0:F3} V", s.BoardV33Mv / 1000.0)));
                if (s.BoardV3sbMv > 0)  vItems.Add(new KvItem("待机 3.3V", string.Format("{0:F3} V", s.BoardV3sbMv / 1000.0)));
                if (s.BoardVbatMv > 0)  vItems.Add(new KvItem("纽扣电池", string.Format("{0:F3} V", s.BoardVbatMv / 1000.0)));
                if (s.BoardVttMv > 0)   vItems.Add(new KvItem("内存参考 VTT", string.Format("{0:F3} V", s.BoardVttMv / 1000.0)));
                if (s.BoardVasbMv > 0)  vItems.Add(new KvItem("AUX 电压", string.Format("{0:F3} V", s.BoardVasbMv / 1000.0)));
                if (vItems.Count > 0)
                {
                    AddSectionHeader(_powKvHost, "主板电压", true);
                    AddKv2Block(_powKvHost, vItems);
                }
            }
            else if (hasBat)
            {
                _powSplitWrap.Visibility = Visibility.Collapsed;
                _powSparkCanvas.Visibility = Visibility.Visible;

                bool onAc = s.Power.OnAc;
                _txtPowHeroLbl.Text = onAc ? (s.Telemetry.FlowKind == PowerFlowKind.AcCharging ? "电池输入" : "CPU 功耗") : "电池输出";
                double heroW = (onAc && s.Telemetry.FlowKind != PowerFlowKind.AcCharging) ? s.Telemetry.CpuPackageWatts : Math.Abs(s.Telemetry.PowerWatts);
                _txtPowHeroVal.Text = (heroW > 0.05) ? heroW.ToString("F1") : "0.0";
                _txtPowHeroUnit.Text = "W";
                _txtPowHeroSub.Text = (s.Power.Percent >= 0) ? string.Format("电量 {0}%", s.Power.Percent) : "";

                double pkP, pkN;
                Charts.DrawPowerDynamicsChart(_powSparkCanvas, s.NetBatPowerHist, s.CpuPkgHist, s.Telemetry.FlowKind,
                    chgCol, warnCol, accCol, (Brush)_win.Resources["DividerBrush"], (Brush)_win.Resources["TextMuted"], 320, 42, out pkP, out pkN);

                AddSectionHeader(_powKvHost, "电池", false);
                List<KvItem> batItems = new List<KvItem>();
                string flow = (s.Telemetry.FlowKind == PowerFlowKind.AcCharging) ? "充电中"
                            : (s.Telemetry.FlowKind == PowerFlowKind.DcDischarging) ? "放电中" : "已停充";
                batItems.Add(new KvItem("状态", flow));
                batItems.Add(new KvItem("净功率", string.Format("{0:+0.0;-0.0;0.0} W", s.Telemetry.PowerWatts)));
                if (s.Telemetry.BatteryVoltsOk) batItems.Add(new KvItem("电压", string.Format("{0:F2} V", s.Telemetry.BatteryVolts)));
                if (s.Telemetry.BatteryCurrentOk) batItems.Add(new KvItem("电流", string.Format("{0:+0;-0;0} mA", s.Telemetry.BatteryCurrentMa)));
                if (s.Telemetry.HealthPercent > 1.0) batItems.Add(new KvItem("健康度", string.Format("{0:F1}%", s.Telemetry.HealthPercent)));
                if (s.Telemetry.CycleCount > 0) batItems.Add(new KvItem("循环次数", s.Telemetry.CycleCount + " 次"));
                if (s.Telemetry.FullCapMwh > 0) batItems.Add(new KvItem("满充容量", string.Format("{0:F1} Wh", s.Telemetry.FullCapMwh / 1000.0)));
                if (s.HasChargeLimit) batItems.Add(new KvItem("护电上限", s.ChargeLimit.Upper + "%"));
                AddKv2Block(_powKvHost, batItems);

                AddSectionHeader(_powKvHost, "供电", true);
                List<KvItem> acItems = new List<KvItem>();
                if (onAc && s.Telemetry.PdContractWatts > 0)
                    acItems.Add(new KvItem("USB-C PD", string.Format("{0:F0} V / {1} W", s.Telemetry.PdVolts, s.Telemetry.PdContractWatts)));
                acItems.Add(new KvItem("CPU 功耗", string.Format("{0:F1} W", s.Telemetry.CpuPackageWatts)));
                if (s.Smu != null && s.Smu.Ok)
                {
                    acItems.Add(new KvItem("持续墙", string.Format("{0:F0} W", s.Smu.StapmLimit)));
                    acItems.Add(new KvItem("温度墙", string.Format("{0:F0} °C", s.Smu.TctlTemp)));
                }
                AddKv2Block(_powKvHost, acItems);
            }
            else
            {
                // M600
                _powSplitWrap.Visibility = Visibility.Collapsed;
                _powSparkCanvas.Visibility = Visibility.Visible;

                _txtPowHeroLbl.Text = "CPU 封装功耗";
                _txtPowHeroVal.Text = (s.Telemetry.CpuPackageWatts > 0.05) ? s.Telemetry.CpuPackageWatts.ToString("F1") : "—";
                _txtPowHeroUnit.Text = "W";
                _txtPowHeroSub.Text = (s.Smu != null && s.Smu.Ok) ? string.Format("上限 {0:F0} W", s.Smu.StapmLimit) : "";

                Charts.DrawSparkline(_powSparkCanvas, s.CpuPkgHist, accCol, 0, 55, true, 320, 42, null, null, 1.7);

                AddSectionHeader(_powKvHost, "SMU 功耗墙", false);
                List<KvItem> mItems = new List<KvItem>();
                if (s.Smu != null && s.Smu.Ok)
                {
                    mItems.Add(new KvItem("持续 STAPM", string.Format("{0:F0} W", s.Smu.StapmLimit)));
                    mItems.Add(new KvItem("瞬时 Fast", string.Format("{0:F0} W", s.Smu.FastLimit)));
                    mItems.Add(new KvItem("慢速 Slow", string.Format("{0:F0} W", s.Smu.SlowLimit)));
                    mItems.Add(new KvItem("温度墙", string.Format("{0:F0} °C", s.Smu.TctlTemp)));
                }
                mItems.Add(new KvItem("实际封装", string.Format("{0:F1} W", s.Telemetry.CpuPackageWatts)));
                mItems.Add(new KvItem("供电模式", "交流供电"));
                AddKv2Block(_powKvHost, mItems);
            }
        }

        private void RenderDiskTab(HubState s)
        {
            double tot = s.Telemetry.DiskReadMBs + s.Telemetry.DiskWriteMBs;
            _txtDiskHeroVal.Text = tot.ToString("F1");
            _txtDiskHeroSub.Text = string.Format("峰值 {0:F1} MB/s · 繁忙 {1}%", _diskPeakMBs, s.Telemetry.DiskActivePct);

            Color accCol = (Color)_win.Resources["AccentColor"];
            Color okCol  = (Color)_win.Resources["GpuColor"];
            Charts.DrawDualSeries(_diskSparkCanvas, s.DiskReadHist, accCol, s.DiskWriteHist, okCol, 0, 50, true, 320, 44, " MB/s", (Brush)_win.Resources["TextMuted"], false);

            // 1. 时间窗口流量（系统累计口径）
            _diskStatsHost.Children.Clear();
            AddSectionHeader(_diskStatsHost, "累计读写流量", false);
            UsageSummary u = s.Usage ?? new UsageSummary();
            List<KvItem> statItems = new List<KvItem>
            {
                new KvItem("今日读", DiskSmartProvider.FormatBytesFromLong(u.DiskR1d)),
                new KvItem("今日写", DiskSmartProvider.FormatBytesFromLong(u.DiskW1d)),
                new KvItem("7天读",  DiskSmartProvider.FormatBytesFromLong(u.DiskR7d)),
                new KvItem("7天写",  DiskSmartProvider.FormatBytesFromLong(u.DiskW7d)),
                new KvItem("30天读", DiskSmartProvider.FormatBytesFromLong(u.DiskR30d)),
                new KvItem("30天写", DiskSmartProvider.FormatBytesFromLong(u.DiskW30d))
            };
            AddKv2Block(_diskStatsHost, statItems);

            // 2. 逻辑分区（盘符视角）
            _diskPartsHost.Children.Clear();
            if (s.Drives != null && s.Drives.Count > 0)
            {
                AddSectionHeader(_diskPartsHost, "分区剩余空间", true);
                Brush accBr  = (Brush)_win.Resources["AccentBrush"];
                Brush warnBr = (Brush)_win.Resources["WarnBrush"];
                Brush trkBr  = (Brush)_win.Resources["TrackBg"];
                Brush pri    = (Brush)_win.Resources["TextPrimary"];
                Brush sub    = (Brush)_win.Resources["TextSecondary"];

                for (int i = 0; i < s.Drives.Count; i++)
                {
                    LogicalDriveSample d = s.Drives[i];
                    bool high = d.UsedPct > 85;
                    double ratio = Math.Max(0.03, Math.Min(1.0, d.UsedPct / 100.0));

                    StackPanel sp = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 5, 0, 0) };
                    Grid top = new Grid();
                    top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    TextBlock l = new TextBlock { Text = d.Letter + " 盘", FontSize = 12, Foreground = pri };
                    TextBlock r = new TextBlock
                    {
                        Text = string.Format("可用 {0:F0} / {1:F0} GB", d.FreeGb, d.TotalGb),
                        FontSize = 12,
                        Foreground = high ? warnBr : sub
                    };
                    Typography.SetNumeralAlignment(r, FontNumeralAlignment.Tabular);
                    Grid.SetColumn(l, 0); Grid.SetColumn(r, 1);
                    top.Children.Add(l); top.Children.Add(r);
                    sp.Children.Add(top);

                    Grid barHost = new Grid { Height = 4, Margin = new Thickness(0, 3, 0, 0) };
                    barHost.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = trkBr });
                    Grid fg = new Grid();
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                    fg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.001, 1.0 - ratio), GridUnitType.Star) });
                    fg.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = high ? warnBr : accBr });
                    barHost.Children.Add(fg);
                    sp.Children.Add(barHost);

                    _diskPartsHost.Children.Add(sp);
                }
            }

            // 3. 物理磁盘扁平行（无卡片嵌套，点击进入 SMART 详情）
            bool hasSmarts = (s.DiskSmarts != null && s.DiskSmarts.Count > 0);
            _diskPreviewHost.Children.Clear();
            if (hasSmarts)
            {
                AddSectionHeader(_diskPreviewHost, "物理磁盘", true);
                Brush pri   = (Brush)_win.Resources["TextPrimary"];
                Brush sub   = (Brush)_win.Resources["TextSecondary"];
                Brush div   = (Brush)_win.Resources["DividerBrush"];
                Brush okBr  = (Brush)_win.Resources["OkBrush"];
                Brush warnBr = (Brush)_win.Resources["WarnBrush"];
                int shown = 0;
                for (int i = 0; i < s.DiskSmarts.Count; i++)
                {
                    PhysicalDiskSmartSample sm = s.DiskSmarts[i];
                    if (sm == null) continue;
                    if (shown > 0)
                        _diskPreviewHost.Children.Add(new Border { Height = 1, Background = div, Margin = new Thickness(0, 2, 0, 2) });

                    StackPanel rowSp = new StackPanel();
                    Grid top = new Grid();
                    top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    TextBlock name = new TextBlock
                    {
                        Text = string.IsNullOrEmpty(sm.Model) ? ("磁盘 " + sm.DriveIndex) : sm.Model.Trim(),
                        FontSize = 12, FontWeight = FontWeights.Medium, Foreground = pri,
                        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    TextBlock meta = new TextBlock
                    {
                        Text = (sm.IsNvme ? "NVMe" : "SATA") + " · " + FormatDiskCapacity(sm.CapacityGb) + " ›",
                        FontSize = 11, Foreground = sub, VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(6, 0, 0, 0)
                    };
                    Typography.SetNumeralAlignment(meta, FontNumeralAlignment.Tabular);
                    Grid.SetColumn(name, 0); Grid.SetColumn(meta, 1);
                    top.Children.Add(name); top.Children.Add(meta);
                    rowSp.Children.Add(top);

                    StackPanel subSp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
                    if (sm.TempC > 0)
                    {
                        Brush tb = sm.IsNvme ? TempBrush(sm.TempC, 65, 75) : TempBrush(sm.TempC, 50, 60);
                        subSp.Children.Add(new TextBlock { Text = sm.TempC + " °C", FontSize = 11, Foreground = tb });
                    }
                    if (sm.HealthPct >= 0)
                    {
                        subSp.Children.Add(new TextBlock
                        {
                            Text = "健康 " + sm.HealthPct + "%",
                            FontSize = 11,
                            Foreground = (sm.HealthPct <= 30 ? warnBr : okBr),
                            Margin = new Thickness(subSp.Children.Count > 0 ? 10 : 0, 0, 0, 0)
                        });
                    }
                    if (sm.PowerOnHours > 0)
                    {
                        subSp.Children.Add(new TextBlock
                        {
                            Text = "通电 " + sm.PowerOnHours + "h", FontSize = 11, Foreground = sub,
                            Margin = new Thickness(subSp.Children.Count > 0 ? 10 : 0, 0, 0, 0)
                        });
                    }
                    if (subSp.Children.Count > 0) rowSp.Children.Add(subSp);

                    Button btn = new Button
                    {
                        Style = (Style)_win.Resources["FlatBtn"],
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(0, 4, 0, 4),
                        Content = rowSp
                    };
                    btn.Click += delegate { OpenSmartSubView(); };
                    _diskPreviewHost.Children.Add(btn);
                    shown++;
                }
            }
        }

        private void OpenSmartSubView()
        {
            _inSmartSubView = true;
            _win.SetHeaderBackMode("磁盘 · SMART", ExitSmartSubView);
            UpdateTabVisibility();
            _host.RefreshDiskSmartAsync(false);
            if (_lastState != null) RenderSmartSubView(_lastState);
            _scroll.ScrollToTop();
        }

        private void RenderSmartSubView(HubState s)
        {
            _smartDetailHost.Children.Clear();
            if (s.DiskSmarts == null || s.DiskSmarts.Count == 0) return;

            Brush okBr   = (Brush)_win.Resources["OkBrush"];
            Brush warnBr = (Brush)_win.Resources["WarnBrush"];
            Brush hotBr  = (Brush)_win.Resources["DangerBrush"];
            Brush sub    = (Brush)_win.Resources["TextSecondary"];

            for (int i = 0; i < s.DiskSmarts.Count; i++)
            {
                PhysicalDiskSmartSample sm = s.DiskSmarts[i];
                if (sm == null) continue;
                string title = string.IsNullOrEmpty(sm.Model) ? ("磁盘 " + sm.DriveIndex) : sm.Model.Trim();
                AddSectionHeaderRight(_smartDetailHost, title,
                    (sm.IsNvme ? "NVMe · " : "SATA · ") + FormatDiskCapacity(sm.CapacityGb), sub, i > 0);

                List<KvItem> items = new List<KvItem>();
                if (sm.HealthPct >= 0)
                {
                    Brush hb = (sm.HealthPct <= 10) ? hotBr : (sm.HealthPct <= 30 ? warnBr : okBr);
                    items.Add(new KvItem("健康度", sm.HealthPct + "%", hb));
                }
                if (sm.TempC > 0)
                {
                    Brush tb = sm.IsNvme ? TempBrush(sm.TempC, 65, 75) : TempBrush(sm.TempC, 50, 60);
                    items.Add(new KvItem("温度", sm.TempC + " °C", tb));
                }
                if (sm.PowerOnHours > 0)
                    items.Add(new KvItem("通电时间", sm.PowerOnHours + " 小时"));

                // 区分硬盘 SMART 累计与系统开机计数
                string rLabel = sm.DataFromHost ? "本次开机读" : "累计读取";
                string wLabel = sm.DataFromHost ? "本次开机写" : "累计写入";

                if (sm.WriteEstimatedFromTbw && sm.DataWrittenGb >= 0)
                {
                    items.Add(new KvItem("估算写入", string.Format("≈ {0:F1} TB", sm.DataWrittenGb / 1024.0)));
                    if (sm.RatedTbwTb > 0) items.Add(new KvItem("标称寿命", sm.RatedTbwTb + " TBW"));
                }
                else
                {
                    if (sm.DataReadGb > 0)
                        items.Add(new KvItem(rLabel, DiskSmartProvider.FormatBytesAuto(sm.DataReadGb)));
                    if (sm.DataWrittenGb > 0)
                        items.Add(new KvItem(wLabel, DiskSmartProvider.FormatBytesAuto(sm.DataWrittenGb)));
                    if (sm.TbwEstimatedGb > 0)
                        items.Add(new KvItem("估算写入", string.Format("≈ {0:F1} TB", sm.TbwEstimatedGb / 1024.0)));
                    if (sm.RatedTbwTb > 0)
                        items.Add(new KvItem("标称寿命", sm.RatedTbwTb + " TBW"));
                }
                if (sm.HasWarning)
                    items.Add(new KvItem("状态警告", "SMART 异常", hotBr));

                AddKv2Block(_smartDetailHost, items);
            }
        }

        private void RenderNetTab(HubState s)
        {
            double total = s.Telemetry.NetDownKBs + s.Telemetry.NetUpKBs;
            if (total >= 1024.0)
            {
                _txtNetHeroVal.Text = (total / 1024.0).ToString("F1");
                _txtNetHeroUnit.Text = "MB/s";
            }
            else
            {
                _txtNetHeroVal.Text = Math.Round(total).ToString("F0");
                _txtNetHeroUnit.Text = "KB/s";
            }

            Color accCol = (Color)_win.Resources["AccentColor"];
            Color okCol  = (Color)_win.Resources["GpuColor"];
            Charts.DrawDualSeries(_netSparkCanvas, s.NetDownHist, accCol, s.NetUpHist, okCol, 0, 512, true, 320, 46, " KB/s", (Brush)_win.Resources["TextMuted"], false);

            _netKvHost.Children.Clear();
            AddSectionHeader(_netKvHost, "网卡", false);
            List<KvItem> nicItems = new List<KvItem>();
            nicItems.Add(new KvItem("类型", string.IsNullOrEmpty(s.Telemetry.NetKind) ? "离线" : s.Telemetry.NetKind));
            if (s.Telemetry.NetConnected && s.Telemetry.NetLinkMbps > 0)
                nicItems.Add(new KvItem("协商速率", FormatLinkMbps(s.Telemetry.NetLinkMbps)));
            nicItems.Add(new KvItem("实时下行", FormatKBs(s.Telemetry.NetDownKBs)));
            nicItems.Add(new KvItem("实时上行", FormatKBs(s.Telemetry.NetUpKBs)));
            nicItems.Add(new KvItem("下行峰值", FormatKBs(_netDownPeakKBs)));
            nicItems.Add(new KvItem("上行峰值", FormatKBs(_netUpPeakKBs)));
            AddKv2Block(_netKvHost, nicItems);

            AddSectionHeader(_netKvHost, "累计流量统计", true);
            UsageSummary u = s.Usage ?? new UsageSummary();
            List<KvItem> uItems = new List<KvItem>
            {
                new KvItem("今日下行", DiskSmartProvider.FormatBytesFromLong(u.NetRx1d)),
                new KvItem("今日上行", DiskSmartProvider.FormatBytesFromLong(u.NetTx1d)),
                new KvItem("7天总计",  DiskSmartProvider.FormatBytesFromLong(u.NetRx7d + u.NetTx7d)),
                new KvItem("30天总计", DiskSmartProvider.FormatBytesFromLong(u.NetRx30d + u.NetTx30d))
            };
            AddKv2Block(_netKvHost, uItems);
        }

        private static string FormatKBs(double kbs)
        {
            if (kbs >= 1024.0) return string.Format("{0:F1} MB/s", kbs / 1024.0);
            return string.Format("{0:F0} KB/s", kbs);
        }

        private void CopyCurrentTab()
        {
            try
            {
                string txt = BuildCurrentTabText(_lastState);
                if (string.IsNullOrEmpty(txt)) txt = _host.BuildAllReadingsText();
                Clipboard.SetText(txt);
                _host.ShowNotice("已复制本页读数", false);
            }
            catch { _host.ShowNotice("复制失败", true); }
        }

        private string BuildCurrentTabText(HubState s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            bool hasDgpu = s.Capabilities.HasFlag(DeviceCapabilities.HasDiscreteGpu) && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
            if (_inSmartSubView)
            {
                sb.AppendLine("MagicHub · 磁盘 SMART");
                if (s.DiskSmarts != null)
                {
                    foreach (PhysicalDiskSmartSample sm in s.DiskSmarts)
                    {
                        if (sm == null) continue;
                        List<string> p = new List<string>(6);
                        if (sm.HealthPct >= 0) p.Add("健康 " + sm.HealthPct + "%");
                        if (sm.TempC > 0) p.Add("温度 " + sm.TempC + " °C");
                        if (sm.PowerOnHours > 0) p.Add("通电 " + sm.PowerOnHours + " 小时");
                        if (sm.WriteEstimatedFromTbw && sm.DataWrittenGb >= 0)
                        {
                            string tbw = sm.RatedTbwTb > 0 ? (" / 标称 " + sm.RatedTbwTb + " TBW") : "";
                            p.Add(string.Format("估算写入 ≈ {0:F1} TB{1}", sm.DataWrittenGb / 1024.0, tbw));
                        }
                        else
                        {
                            string rTag = sm.DataFromHost ? "本次开机读" : "累计读取";
                            string wTag = sm.DataFromHost ? "本次开机写" : "累计写入";
                            if (sm.DataReadGb > 0) p.Add(rTag + " " + DiskSmartProvider.FormatBytesAuto(sm.DataReadGb));
                            if (sm.DataWrittenGb > 0) p.Add(wTag + " " + DiskSmartProvider.FormatBytesAuto(sm.DataWrittenGb));
                            if (sm.TbwEstimatedGb > 0) p.Add(string.Format("估算写入 ≈ {0:F1} TB", sm.TbwEstimatedGb / 1024.0));
                            if (sm.RatedTbwTb > 0) p.Add("标称寿命 " + sm.RatedTbwTb + " TBW");
                        }
                        sb.AppendFormat("{0} [{1} {2}]: {3}\r\n",
                            sm.Model, sm.IsNvme ? "NVMe" : "SATA", FormatDiskCapacity(sm.CapacityGb),
                            string.Join(" | ", p.ToArray()));
                    }
                }
                return sb.ToString();
            }

            switch (_activeTab)
            {
                case 0:
                    sb.AppendLine("MagicHub · 性能");
                    sb.AppendFormat("CPU: {0}% | {1:F2} GHz | {2:F1} W | {3} °C\r\n",
                        s.Telemetry.CpuLoadPct, s.Telemetry.CpuFreqGhz, s.Telemetry.CpuPackageWatts, s.Telemetry.CpuTempC);
                    if (hasDgpu)
                    {
                        sb.AppendFormat("GPU ({0}): {1}% | {2} MHz / {3} MHz | {4:F0}/{5:F0} W | {6} °C\r\n",
                            s.PrimaryGpu.Name, s.PrimaryGpu.Load3dPct, s.PrimaryGpu.CoreClockMHz, s.PrimaryGpu.MemoryClockMHz,
                            s.PrimaryGpu.PowerWatts, s.PrimaryGpu.PowerLimitWatts, s.PrimaryGpu.TempC);
                        if (s.PrimaryGpu.CoreVoltageMv > 0) sb.AppendFormat("GPU 核心电压: {0} mV\r\n", s.PrimaryGpu.CoreVoltageMv);
                        if (s.PrimaryGpu.HotspotTempC > 0) sb.AppendFormat("GPU 热点: {0} °C\r\n", s.PrimaryGpu.HotspotTempC);
                    }
                    sb.AppendFormat("内存: {0:F1} / {1:F0} GB ({2}%)\r\n",
                        s.Telemetry.RamUsedGb, s.Telemetry.RamTotalGb, s.Telemetry.RamLoadPct);
                    break;
                case 1:
                    sb.AppendLine("MagicHub · 散热");
                    if (s.Telemetry.CpuTempC > 0) sb.AppendLine("CPU 封装: " + s.Telemetry.CpuTempC + " °C");
                    if (hasDgpu && s.PrimaryGpu.TempC > 0) sb.AppendLine("GPU 核心: " + s.PrimaryGpu.TempC + " °C");
                    if (s.Telemetry.BoardTempC > 0) sb.AppendLine("主板: " + s.Telemetry.BoardTempC + " °C");
                    if (!string.IsNullOrEmpty(s.DimmTempDetail)) sb.AppendLine("内存 DIMM: " + s.DimmTempDetail);
                    else if (s.Telemetry.MemTempC > 0) sb.AppendLine("内存: " + s.Telemetry.MemTempC + " °C");
                    if (s.Fans != null)
                    {
                        foreach (FanChannelSample f in s.Fans)
                        {
                            if (f == null || (f.Rpm <= 0 && f.DutyPct < 0)) continue;
                            string fv = (f.Rpm > 0 && f.DutyPct > 0) ? string.Format("{0} RPM / {1}%", f.Rpm, f.DutyPct)
                                      : (f.Rpm > 0) ? (f.Rpm + " RPM")
                                      : (f.DutyPct + "%");
                            sb.AppendFormat("风扇 {0}: {1}\r\n", f.Name, fv);
                        }
                    }
                    break;
                case 2:
                    sb.AppendLine("MagicHub · 供电");
                    sb.AppendFormat("CPU 功耗: {0:F1} W\r\n", s.Telemetry.CpuPackageWatts);
                    if (hasDgpu) sb.AppendFormat("GPU 功耗: {0:F1} W / 上限 {1:F0} W\r\n", s.PrimaryGpu.PowerWatts, s.PrimaryGpu.PowerLimitWatts);
                    if (s.Smu != null && s.Smu.Ok)
                        sb.AppendFormat("功耗墙: {0:F0} W / {1:F0} W | 温度墙 {2:F0} °C\r\n", s.Smu.StapmLimit, s.Smu.FastLimit, s.Smu.TctlTemp);
                    List<string> vp = new List<string>(6);
                    if (s.BoardVcoreMv > 0) vp.Add(string.Format("核心 {0:F3} V", s.BoardVcoreMv / 1000.0));
                    if (s.BoardV33Mv > 0)   vp.Add(string.Format("+3.3V {0:F3} V", s.BoardV33Mv / 1000.0));
                    if (s.BoardV3sbMv > 0)  vp.Add(string.Format("待机 {0:F3} V", s.BoardV3sbMv / 1000.0));
                    if (s.BoardVbatMv > 0)  vp.Add(string.Format("纽扣 {0:F3} V", s.BoardVbatMv / 1000.0));
                    if (s.BoardVttMv > 0)   vp.Add(string.Format("VTT {0:F3} V", s.BoardVttMv / 1000.0));
                    if (s.BoardVasbMv > 0)  vp.Add(string.Format("AUX {0:F3} V", s.BoardVasbMv / 1000.0));
                    if (vp.Count > 0) sb.AppendLine("主板电压: " + string.Join(" | ", vp.ToArray()));
                    if (s.Capabilities.HasFlag(DeviceCapabilities.HasBattery))
                        sb.AppendFormat("电池: {0}% | {1:+0.0;-0.0;0.0} W | 健康度 {2:F1}% | 循环 {3} 次\r\n",
                            s.Power.Percent, s.Telemetry.PowerWatts, s.Telemetry.HealthPercent, s.Telemetry.CycleCount);
                    break;
                case 3:
                    sb.AppendLine("MagicHub · 磁盘");
                    sb.AppendFormat("实时: 读 {0:F1} MB/s / 写 {1:F1} MB/s\r\n", s.Telemetry.DiskReadMBs, s.Telemetry.DiskWriteMBs);
                    if (s.Drives != null)
                        foreach (LogicalDriveSample d in s.Drives)
                            sb.AppendFormat("{0} 可用 {1:F0} / {2:F0} GB ({3}%)\r\n", d.Letter, d.FreeGb, d.TotalGb, d.UsedPct);
                    if (s.DiskSmarts != null)
                        foreach (PhysicalDiskSmartSample sm in s.DiskSmarts)
                        {
                            if (sm == null) continue;
                            List<string> p = new List<string>(4);
                            if (sm.TempC > 0) p.Add(sm.TempC + " °C");
                            if (sm.HealthPct >= 0) p.Add("健康 " + sm.HealthPct + "%");
                            if (sm.PowerOnHours > 0) p.Add("通电 " + sm.PowerOnHours + "h");
                            sb.AppendFormat("{0} [{1} {2}]: {3}\r\n",
                                sm.Model, sm.IsNvme ? "NVMe" : "SATA", FormatDiskCapacity(sm.CapacityGb),
                                string.Join(" | ", p.ToArray()));
                        }
                    break;
                case 4:
                    sb.AppendLine("MagicHub · 网络");
                    sb.AppendFormat("类型: {0} | 速率 {1} Mbps | 下行 {2} / 上行 {3}\r\n",
                        s.Telemetry.NetKind, s.Telemetry.NetLinkMbps, FormatKBs(s.Telemetry.NetDownKBs), FormatKBs(s.Telemetry.NetUpKBs));
                    break;
            }
            return sb.ToString();
        }
    }
}
