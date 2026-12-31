using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class HomePageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        // 无权限提示
        private readonly Border _warnNoAdmin;
        private readonly Button _btnElevateHome;

        // Hero（B760M 支持点击循环：0=整机, 1=CPU, 2=GPU）
        private readonly Grid _heroArea;
        private readonly TextBlock _txtHeroLabel, _txtHeroVal, _txtHeroUnit, _txtHeroSub;
        private readonly StackPanel _heroDots, _heroDualLegend;
        private readonly Ellipse _heroDot0, _heroDot1, _heroDot2;
        private readonly Canvas _heroSparkCanvas;
        private readonly Grid _heroLegendRow;
        private readonly Border _badgeThrottle;
        private readonly TextBlock _txtThrottle;
        private int _heroFocusMode; // 0=Total, 1=CPU, 2=GPU

        // 核心读数列（3-4 列，点击跳监控对应 Tab）
        private readonly Border _coreReadsWrap;
        private readonly ColumnDefinition _colRead3;
        private readonly Button _btnRead0, _btnRead1, _btnRead2, _btnRead3;
        private readonly TextBlock _lblRead0, _valRead0, _lblRead1, _valRead1;
        private readonly TextBlock _lblRead2, _valRead2, _lblRead3, _valRead3;
        private readonly int[] _readTabTargets = new int[] { 1, 1, 0, 1 };

        // 设备控制行
        private readonly Grid _rowChassisFan, _rowAbProfile, _rowBrightness, _rowChargeMode, _rowAudioMode;
        private readonly Grid _chassisFanTrack, _m600FanTrack;
        private readonly Border _chassisFanPill, _m600FanPill, _btnMiniCurveHost;
        private readonly TranslateTransform _chassisFanPillTx, _m600FanPillTx;
        private readonly TextBlock _lblFanSilent, _lblFanNormal, _lblFanPerf;
        private readonly TextBlock _lblM600Silent, _lblM600Normal, _lblM600Perf;
        private readonly StackPanel _blockM600MiniCurve;
        private readonly Canvas _miniFanCurveCanvas;

        private readonly ComboBox _cmbAbProfile, _cmbChargeMode, _cmbAudioMode;
        private readonly TextBlock _lblBright, _txtBrightVal;
        private readonly Slider _sldBright;
        private readonly DispatcherTimer _brightDebounce;
        private bool _brightSuppress;
        private bool _brightDragging;
        private DateTime _brightHoldUntilUtc = DateTime.MinValue;
        private bool _comboSuppress;

        // 快捷开关区
        private readonly Grid _quickTilesMulti;
        private readonly ColumnDefinition _colTileMic, _colTileGap1, _colTileGap2, _colTileHz;
        private readonly Button _btnTileMic, _btnTileAwake, _btnTileHz;
        private readonly TextBlock _icoTileMic, _lblTileMic, _icoTileAwake, _lblTileAwake, _icoTileHz, _lblTileHz;
        private readonly CheckBox _chkAwakeSolo;

        // 底部性能档位
        private readonly Border _perfTierBlock, _perfPill;
        private readonly TranslateTransform _perfPillTx;
        private readonly Grid _perfTrackGrid;
        private readonly Button _btnPerfEco, _btnPerfBal, _btnPerfTurbo;
        private readonly TextBlock _lblPerfEco, _lblPerfBal, _lblPerfTurbo, _txtPerfMeta;

        private int _lastPerfIdx = -1;
        private int _lastFanIdx = -1;
        private bool _isDgpuMode;

        // 传感器临时失败兜底：0-3s 保留上次值并变暗，超过 3s 显示 "—"
        private sealed class StaleEntry
        {
            public string Value;
            public DateTime LastOkUtc;
        }
        private readonly Dictionary<string, StaleEntry> _staleCache = new Dictionary<string, StaleEntry>();

        private void ApplyStaleText(TextBlock tb, string key, string validValue, Brush normalBrush, bool isValid)
        {
            DateTime now = DateTime.UtcNow;
            if (isValid && !string.IsNullOrEmpty(validValue))
            {
                StaleEntry e;
                if (!_staleCache.TryGetValue(key, out e)) { e = new StaleEntry(); _staleCache[key] = e; }
                e.Value = validValue;
                e.LastOkUtc = now;
                tb.Text = validValue;
                tb.Foreground = normalBrush;
                tb.Opacity = 1.0;
                return;
            }

            StaleEntry cached;
            if (_staleCache.TryGetValue(key, out cached) && !string.IsNullOrEmpty(cached.Value) && (now - cached.LastOkUtc).TotalSeconds <= 3.0)
            {
                tb.Text = cached.Value;
                tb.Foreground = normalBrush;
                tb.Opacity = 0.45;
            }
            else
            {
                tb.Text = "—";
                tb.Foreground = normalBrush;
                tb.Opacity = 1.0;
            }
        }

        public HomePageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("HomePage.xaml");

            _warnNoAdmin    = (Border)Root.FindName("WarnNoAdmin");
            _btnElevateHome = (Button)Root.FindName("BtnElevateHome");

            _heroArea        = (Grid)Root.FindName("HeroArea");
            _txtHeroLabel    = (TextBlock)Root.FindName("TxtHeroLabel");
            _txtHeroVal      = (TextBlock)Root.FindName("TxtHeroVal");
            _txtHeroUnit     = (TextBlock)Root.FindName("TxtHeroUnit");
            _txtHeroSub      = (TextBlock)Root.FindName("TxtHeroSub");
            _heroDots        = (StackPanel)Root.FindName("HeroDots");
            _heroDot0        = (Ellipse)Root.FindName("HeroDot0");
            _heroDot1        = (Ellipse)Root.FindName("HeroDot1");
            _heroDot2        = (Ellipse)Root.FindName("HeroDot2");
            _heroSparkCanvas = (Canvas)Root.FindName("HeroSparkCanvas");
            _heroLegendRow   = (Grid)Root.FindName("HeroLegendRow");
            _heroDualLegend  = (StackPanel)Root.FindName("HeroDualLegend");
            _badgeThrottle   = (Border)Root.FindName("BadgeThrottle");
            _txtThrottle     = (TextBlock)Root.FindName("TxtThrottle");

            _coreReadsWrap = (Border)Root.FindName("CoreReadsWrap");
            _colRead3 = (ColumnDefinition)Root.FindName("ColRead3");
            _btnRead0 = (Button)Root.FindName("BtnRead0");
            _btnRead1 = (Button)Root.FindName("BtnRead1");
            _btnRead2 = (Button)Root.FindName("BtnRead2");
            _btnRead3 = (Button)Root.FindName("BtnRead3");
            _lblRead0 = (TextBlock)Root.FindName("LblRead0");
            _valRead0 = (TextBlock)Root.FindName("ValRead0");
            _lblRead1 = (TextBlock)Root.FindName("LblRead1");
            _valRead1 = (TextBlock)Root.FindName("ValRead1");
            _lblRead2 = (TextBlock)Root.FindName("LblRead2");
            _valRead2 = (TextBlock)Root.FindName("ValRead2");
            _lblRead3 = (TextBlock)Root.FindName("LblRead3");
            _valRead3 = (TextBlock)Root.FindName("ValRead3");

            _rowChassisFan      = (Grid)Root.FindName("RowChassisFan");
            _chassisFanTrack    = (Grid)Root.FindName("ChassisFanTrack");
            _chassisFanPill     = (Border)Root.FindName("ChassisFanPill");
            _chassisFanPillTx   = (TranslateTransform)Root.FindName("ChassisFanPillTx");
            _lblFanSilent       = (TextBlock)Root.FindName("LblFanSilent");
            _lblFanNormal       = (TextBlock)Root.FindName("LblFanNormal");
            _lblFanPerf         = (TextBlock)Root.FindName("LblFanPerf");

            _rowAbProfile       = (Grid)Root.FindName("RowAbProfile");
            _cmbAbProfile       = (ComboBox)Root.FindName("CmbAbProfile");
            _rowBrightness      = (Grid)Root.FindName("RowBrightness");
            _lblBright          = (TextBlock)Root.FindName("LblBright");
            _sldBright          = (Slider)Root.FindName("SldBright");
            _txtBrightVal       = (TextBlock)Root.FindName("TxtBrightVal");
            _rowChargeMode      = (Grid)Root.FindName("RowChargeMode");
            _cmbChargeMode      = (ComboBox)Root.FindName("CmbChargeMode");
            _rowAudioMode       = (Grid)Root.FindName("RowAudioMode");
            _cmbAudioMode       = (ComboBox)Root.FindName("CmbAudioMode");

            _blockM600MiniCurve = (StackPanel)Root.FindName("BlockM600MiniCurve");
            _m600FanTrack       = (Grid)Root.FindName("M600FanTrack");
            _m600FanPill        = (Border)Root.FindName("M600FanPill");
            _m600FanPillTx      = (TranslateTransform)Root.FindName("M600FanPillTx");
            _lblM600Silent      = (TextBlock)Root.FindName("LblM600Silent");
            _lblM600Normal      = (TextBlock)Root.FindName("LblM600Normal");
            _lblM600Perf        = (TextBlock)Root.FindName("LblM600Perf");
            _btnMiniCurveHost   = (Border)Root.FindName("BtnMiniCurveHost");
            _miniFanCurveCanvas = (Canvas)Root.FindName("MiniFanCurveCanvas");

            _quickTilesMulti = (Grid)Root.FindName("QuickTilesMulti");
            _colTileMic      = (ColumnDefinition)Root.FindName("ColTileMic");
            _colTileGap1     = (ColumnDefinition)Root.FindName("ColTileGap1");
            _colTileGap2     = (ColumnDefinition)Root.FindName("ColTileGap2");
            _colTileHz       = (ColumnDefinition)Root.FindName("ColTileHz");
            _btnTileMic      = (Button)Root.FindName("BtnTileMic");
            _icoTileMic      = (TextBlock)Root.FindName("IcoTileMic");
            _lblTileMic      = (TextBlock)Root.FindName("LblTileMic");
            _btnTileAwake    = (Button)Root.FindName("BtnTileAwake");
            _icoTileAwake    = (TextBlock)Root.FindName("IcoTileAwake");
            _lblTileAwake    = (TextBlock)Root.FindName("LblTileAwake");
            _btnTileHz       = (Button)Root.FindName("BtnTileHz");
            _icoTileHz       = (TextBlock)Root.FindName("IcoTileHz");
            _lblTileHz       = (TextBlock)Root.FindName("LblTileHz");
            _chkAwakeSolo    = (CheckBox)Root.FindName("ChkAwakeSolo");

            _perfTierBlock = (Border)Root.FindName("PerfTierBlock");
            _perfTrackGrid = (Grid)Root.FindName("PerfTrackGrid");
            _perfPill      = (Border)Root.FindName("PerfPill");
            _perfPillTx    = (TranslateTransform)Root.FindName("PerfPillTx");
            _btnPerfEco    = (Button)Root.FindName("BtnPerfEco");
            _btnPerfBal    = (Button)Root.FindName("BtnPerfBal");
            _btnPerfTurbo  = (Button)Root.FindName("BtnPerfTurbo");
            _lblPerfEco    = (TextBlock)Root.FindName("LblPerfEco");
            _lblPerfBal    = (TextBlock)Root.FindName("LblPerfBal");
            _lblPerfTurbo  = (TextBlock)Root.FindName("LblPerfTurbo");
            _txtPerfMeta   = (TextBlock)Root.FindName("TxtPerfMeta");

            // 静态下拉项
            _cmbChargeMode.ItemsSource = new string[] { "自适应", "保护", "满电", "自定义" };
            _cmbAudioMode.ItemsSource  = new string[] { "智能", "通信", "音乐", "纯净" };

            // 亮度防抖 + 滚轮 ±5%
            _brightDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
            _brightDebounce.Tick += delegate
            {
                _brightDebounce.Stop();
                _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
                _host.SetBrightnessAsync((int)Math.Round(_sldBright.Value));
            };

            WireEvents();
        }

        private void WireEvents()
        {
            _btnElevateHome.Click += delegate { _host.RestartElevated(); };

            _heroArea.MouseLeftButtonUp += delegate
            {
                if (_isDgpuMode)
                {
                    _heroFocusMode = (_heroFocusMode + 1) % 3;
                    _win.RenderFromHostSnapshot();
                }
            };

            _btnRead0.Click += delegate { JumpMonitor(_readTabTargets[0]); };
            _btnRead1.Click += delegate { JumpMonitor(_readTabTargets[1]); };
            _btnRead2.Click += delegate { JumpMonitor(_readTabTargets[2]); };
            _btnRead3.Click += delegate { JumpMonitor(_readTabTargets[3]); };

            ((Button)Root.FindName("BtnFanSilent")).Click += delegate { _host.SetFanPresetAsync(FanPreset.Silent); };
            ((Button)Root.FindName("BtnFanNormal")).Click += delegate { _host.SetFanPresetAsync(FanPreset.Normal); };
            ((Button)Root.FindName("BtnFanPerf")).Click   += delegate { _host.SetFanPresetAsync(FanPreset.Performance); };

            ((Button)Root.FindName("BtnM600Silent")).Click += delegate { _host.SetFanPresetAsync(FanPreset.Silent); };
            ((Button)Root.FindName("BtnM600Normal")).Click += delegate { _host.SetFanPresetAsync(FanPreset.Normal); };
            ((Button)Root.FindName("BtnM600Perf")).Click   += delegate { _host.SetFanPresetAsync(FanPreset.Performance); };

            _btnMiniCurveHost.MouseLeftButtonUp += delegate
            {
                _win.SelectSettingsTab(1);
                _win.NavigateTo(PanelPage.Settings);
            };

            _cmbAbProfile.SelectionChanged += delegate
            {
                if (_comboSuppress) return;
                ComboBoxItem item = _cmbAbProfile.SelectedItem as ComboBoxItem;
                if (item != null && item.Tag is int)
                    _host.ApplyAfterburnerProfileAsync((int)item.Tag);
            };

            _cmbChargeMode.SelectionChanged += delegate
            {
                if (_comboSuppress) return;
                int idx = _cmbChargeMode.SelectedIndex;
                if (idx == 0) _host.SwitchChargeModeAsync(ChargeControlMode.Adaptive);
                else if (idx == 1) _host.SwitchChargeModeAsync(ChargeControlMode.Protect70);
                else if (idx == 2) _host.SwitchChargeModeAsync(ChargeControlMode.FullOnce);
                else if (idx == 3)
                {
                    _host.SwitchChargeModeAsync(ChargeControlMode.Custom);
                    _win.SelectSettingsTab(0);
                    _win.NavigateTo(PanelPage.Settings);
                }
            };

            _cmbAudioMode.SelectionChanged += delegate
            {
                if (_comboSuppress) return;
                int idx = _cmbAudioMode.SelectedIndex;
                if (idx == 0) _host.SetAudioModeAsync(NahimicAudioMode.Smart);
                else if (idx == 1) _host.SetAudioModeAsync(NahimicAudioMode.Communication);
                else if (idx == 2) _host.SetAudioModeAsync(NahimicAudioMode.Music);
                else if (idx == 3) _host.SetAudioModeAsync(NahimicAudioMode.PureOff);
            };

            _sldBright.PreviewMouseLeftButtonDown += delegate { _brightDragging = true; };
            _sldBright.PreviewMouseLeftButtonUp   += delegate { _brightDragging = false; _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(900); };
            _sldBright.ValueChanged += delegate
            {
                if (_brightSuppress) return;
                int val = (int)Math.Round(_sldBright.Value);
                _txtBrightVal.Text = val + "%";
                _brightDebounce.Stop();
                _brightDebounce.Start();
            };
            _rowBrightness.PreviewMouseWheel += delegate(object s, MouseWheelEventArgs e)
            {
                int cur = (int)Math.Round(_sldBright.Value);
                int next = Math.Max(0, Math.Min(100, cur + (e.Delta > 0 ? 5 : -5)));
                _sldBright.Value = next;
                e.Handled = true;
            };

            _btnTileMic.Click   += delegate { _host.ToggleMicMuteAsync(); };
            _btnTileAwake.Click += delegate { _host.ToggleKeepAwake(); };
            _btnTileHz.Click    += delegate { _host.ToggleRefreshRateAsync(); };
            _chkAwakeSolo.Click += delegate { _host.ToggleKeepAwake(); };
            FluentAnim.AttachSwitchSpring(_chkAwakeSolo);

            _btnPerfEco.Click   += delegate { _host.SetPerfTierAsync(PerfTier.QuietMeeting); };
            _btnPerfBal.Click   += delegate { _host.SetPerfTierAsync(PerfTier.BalancedOffice); };
            _btnPerfTurbo.Click += delegate { _host.SetPerfTierAsync(PerfTier.FullBoost); };

            _perfTrackGrid.SizeChanged += delegate
            {
                if (_lastPerfIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_perfTrackGrid, _perfPillTx, 3, _lastPerfIdx, false, 316);
            };
            _chassisFanTrack.SizeChanged += delegate
            {
                if (_lastFanIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_chassisFanTrack, _chassisFanPillTx, 3, _lastFanIdx, false, 164);
            };
            _m600FanTrack.SizeChanged += delegate
            {
                if (_lastFanIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_m600FanTrack, _m600FanPillTx, 3, _lastFanIdx, false, 164);
            };
        }

        private void JumpMonitor(int tabIdx)
        {
            _win.SelectMonitorTab(tabIdx);
            _win.NavigateTo(PanelPage.Monitor);
        }

        public void ResetHeroFocus()
        {
            _heroFocusMode = 0;
        }

        public void RefreshThemeBrushes() { }
        public void StopAnimations()
        {
            if (_brightDebounce != null) _brightDebounce.Stop();
        }

        private Brush TempBrush(int tempC)
        {
            if (tempC >= 85) return (Brush)_win.Resources["DangerBrush"];
            if (tempC >= 75) return (Brush)_win.Resources["WarnBrush"];
            return (Brush)_win.Resources["TextPrimary"];
        }

        public void Render(HubState s)
        {
            if (s == null) return;
            DeviceCapabilities caps = s.Capabilities;
            bool hasBat = caps.HasFlag(DeviceCapabilities.HasBattery);
            bool hasDgpu = caps.HasFlag(DeviceCapabilities.HasDiscreteGpu) && s.PrimaryGpu != null && s.PrimaryGpu.IsDiscrete;
            bool hasChgLim = caps.HasFlag(DeviceCapabilities.HasChargeLimit);
            bool hasAudio = caps.HasFlag(DeviceCapabilities.HasAudioProfiles) && s.AudioMode != NahimicAudioMode.Unavailable;
            bool hasFanCtrl = caps.HasFlag(DeviceCapabilities.HasFanControl);
            bool isM600 = (!hasBat && !hasDgpu);
            _isDgpuMode = hasDgpu;

            // 0. 无权限提示条 + 动态垂直预算压缩
            bool noAdmin = !s.IsElevated;
            _warnNoAdmin.Visibility = noAdmin ? Visibility.Visible : Visibility.Collapsed;
            _heroSparkCanvas.Height = noAdmin ? 20 : 24;
            _coreReadsWrap.Margin   = noAdmin ? new Thickness(0, 3, 0, 3) : new Thickness(0, 8, 0, 8);
            _rowChassisFan.Margin   = new Thickness(0, 0, 0, noAdmin ? 5 : 8);
            _rowAbProfile.Margin    = new Thickness(0, 0, 0, noAdmin ? 5 : 8);
            _rowBrightness.Margin   = new Thickness(0, 0, 0, noAdmin ? 4 : 6);
            _rowChargeMode.Margin   = new Thickness(0, 0, 0, noAdmin ? 4 : 6);
            _rowAudioMode.Margin    = new Thickness(0, 0, 0, noAdmin ? 4 : 6);

            // 1. Hero
            RenderHero(s, hasBat, hasDgpu);

            // 2. 核心读数列
            RenderCoreReads(s, hasBat, hasDgpu);

            // 3. 设备控制行
            RenderDeviceControls(s, hasBat, hasDgpu, hasChgLim, hasAudio, hasFanCtrl, isM600);

            // 4. 快捷开关区
            RenderQuickSwitches(s);

            // 5. 底部性能档位
            RenderPerfTier(s, hasDgpu);
        }

        private void RenderHero(HubState s, bool hasBat, bool hasDgpu)
        {
            Color accCol = (Color)_win.Resources["AccentColor"];
            Color gpuCol = (Color)_win.Resources["GpuColor"];
            Brush accBr = (Brush)_win.Resources["AccentBrush"];
            Brush mutedBr = (Brush)_win.Resources["TextMuted"];

            if (hasDgpu)
            {
                _heroArea.Cursor = Cursors.Hand;
                _heroDots.Visibility = Visibility.Visible;
                _heroDot0.Fill = (_heroFocusMode == 0) ? accBr : mutedBr;
                _heroDot1.Fill = (_heroFocusMode == 1) ? accBr : mutedBr;
                _heroDot2.Fill = (_heroFocusMode == 2) ? accBr : mutedBr;

                double cpuW = s.Telemetry.CpuPackageWatts;
                double gpuW = s.PrimaryGpu.PowerWatts;
                double totW = Math.Max(0, cpuW) + Math.Max(0, gpuW);

                if (_heroFocusMode == 0)
                {
                    _txtHeroLabel.Text = "整机功耗";
                    ApplyStaleText(_txtHeroVal, "hero_tot", Math.Round(totW).ToString("F0"), (Brush)_win.Resources["TextPrimary"], totW > 0.1);
                    _txtHeroSub.Text = string.Format("CPU {0:F0} W · GPU {1:F0} W", Math.Max(0, cpuW), Math.Max(0, gpuW));
                    Charts.DrawDualSeries(_heroSparkCanvas, s.CpuPkgHist, accCol, s.GpuPowerHist, gpuCol, 0, 80, true, 320, _heroSparkCanvas.Height, null, null, false);
                }
                else if (_heroFocusMode == 1)
                {
                    _txtHeroLabel.Text = "CPU 功耗";
                    ApplyStaleText(_txtHeroVal, "hero_cpu", cpuW.ToString("F1"), (Brush)_win.Resources["TextPrimary"], cpuW > 0.1);
                    _txtHeroSub.Text = (s.Telemetry.CpuTempC > 0) ? string.Format("{0}% · {1} °C", s.Telemetry.CpuLoadPct, s.Telemetry.CpuTempC) : (s.Telemetry.CpuLoadPct + "%");
                    Charts.DrawSparkline(_heroSparkCanvas, s.CpuPkgHist, accCol, 0, 65, true, 320, _heroSparkCanvas.Height, null, null, 1.8);
                }
                else
                {
                    _txtHeroLabel.Text = "GPU 功耗";
                    ApplyStaleText(_txtHeroVal, "hero_gpu", gpuW.ToString("F0"), (Brush)_win.Resources["TextPrimary"], gpuW > 0.1);
                    _txtHeroSub.Text = (s.PrimaryGpu.TempC > 0) ? string.Format("{0}% · {1} °C", s.PrimaryGpu.Load3dPct, s.PrimaryGpu.TempC) : (s.PrimaryGpu.Load3dPct + "%");
                    Charts.DrawSparkline(_heroSparkCanvas, s.GpuPowerHist, gpuCol, 0, 120, true, 320, _heroSparkCanvas.Height, null, null, 1.8);
                }

                string throttle = (s.PrimaryGpu != null) ? (s.PrimaryGpu.ThrottleHint ?? "") : "";
                bool hasThrottle = !string.IsNullOrEmpty(throttle);
                _heroLegendRow.Visibility = Visibility.Visible;
                _heroDualLegend.Visibility = (_heroFocusMode == 0) ? Visibility.Visible : Visibility.Collapsed;
                _badgeThrottle.Visibility = hasThrottle ? Visibility.Visible : Visibility.Collapsed;
                if (hasThrottle) _txtThrottle.Text = throttle;
            }
            else
            {
                _heroArea.Cursor = Cursors.Arrow;
                _heroDots.Visibility = Visibility.Collapsed;
                _heroLegendRow.Visibility = Visibility.Collapsed;

                bool onBat = hasBat && !s.Power.OnAc;
                double shownW = (onBat && s.Telemetry.SystemWatts > 0.2) ? s.Telemetry.SystemWatts : s.Telemetry.CpuPackageWatts;
                _txtHeroLabel.Text = onBat ? "整机功耗" : "CPU 功耗";
                ApplyStaleText(_txtHeroVal, "hero_single", shownW.ToString("F1"), (Brush)_win.Resources["TextPrimary"], shownW > 0.1);

                if (hasBat && s.Power.Percent >= 0)
                {
                    string limTxt = s.HasChargeLimit ? string.Format("上限 {0}%", s.ChargeLimit.Upper) : "";
                    _txtHeroSub.Text = string.IsNullOrEmpty(limTxt)
                        ? string.Format("电量 {0}%", s.Power.Percent)
                        : string.Format("电量 {0}% · {1}", s.Power.Percent, limTxt);
                }
                else
                {
                    _txtHeroSub.Text = (s.Telemetry.CpuTempC > 0)
                        ? string.Format("负载 {0}% · {1} °C", s.Telemetry.CpuLoadPct, s.Telemetry.CpuTempC)
                        : string.Format("负载 {0}%", s.Telemetry.CpuLoadPct);
                }

                double[] hist = onBat ? s.PowerHist : s.CpuPkgHist;
                Charts.DrawSparkline(_heroSparkCanvas, hist, accCol, 0, 35, true, 320, _heroSparkCanvas.Height, null, null, 1.8);
            }
        }

        private void RenderCoreReads(HubState s, bool hasBat, bool hasDgpu)
        {
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            if (hasDgpu)
            {
                _colRead3.Width = new GridLength(1, GridUnitType.Star);
                _btnRead3.Visibility = Visibility.Visible;

                _lblRead0.Text = "CPU";
                _valRead0.Text = (s.Telemetry.CpuTempC > 0) ? (s.Telemetry.CpuTempC + " °C") : "—";
                _valRead0.Foreground = (s.Telemetry.CpuTempC > 0) ? TempBrush(s.Telemetry.CpuTempC) : pri;
                _readTabTargets[0] = 1;

                _lblRead1.Text = "GPU";
                _valRead1.Text = (s.PrimaryGpu.TempC > 0) ? (s.PrimaryGpu.TempC + " °C") : "—";
                _valRead1.Foreground = (s.PrimaryGpu.TempC > 0) ? TempBrush(s.PrimaryGpu.TempC) : pri;
                _readTabTargets[1] = 1;

                _lblRead2.Text = "内存";
                if (s.Telemetry.MemTempC > 0)
                {
                    _valRead2.Text = s.Telemetry.MemTempC + " °C";
                    _valRead2.Foreground = TempBrush(s.Telemetry.MemTempC);
                    _readTabTargets[2] = 1;
                }
                else
                {
                    _valRead2.Text = s.Telemetry.RamLoadPct + "%";
                    _valRead2.Foreground = pri;
                    _readTabTargets[2] = 0;
                }

                int mainRpm = 0;
                if (s.Fans != null)
                {
                    for (int i = 0; i < s.Fans.Count; i++)
                    {
                        FanChannelSample f = s.Fans[i];
                        if (f != null && !f.IsPump && !f.IsGpu && f.Rpm > 0) { mainRpm = f.Rpm; break; }
                    }
                }
                _lblRead3.Text = "风扇";
                _valRead3.Text = (mainRpm > 0) ? (mainRpm + " RPM") : "—";
                _valRead3.Foreground = pri;
                _readTabTargets[3] = 1;
            }
            else if (hasBat)
            {
                _colRead3.Width = new GridLength(1, GridUnitType.Star);
                _btnRead3.Visibility = Visibility.Visible;

                _lblRead0.Text = "CPU";
                _valRead0.Text = (s.Telemetry.CpuTempC > 0) ? (s.Telemetry.CpuTempC + " °C") : "—";
                _valRead0.Foreground = (s.Telemetry.CpuTempC > 0) ? TempBrush(s.Telemetry.CpuTempC) : pri;
                _readTabTargets[0] = 1;

                _lblRead1.Text = "电池";
                _valRead1.Text = (s.Power.Percent >= 0) ? (s.Power.Percent + "%") : "—";
                _valRead1.Foreground = pri;
                _readTabTargets[1] = 2;

                _lblRead2.Text = "频率";
                _valRead2.Text = (s.Telemetry.CpuFreqGhz > 0.1) ? string.Format("{0:F1} GHz", s.Telemetry.CpuFreqGhz) : "—";
                _valRead2.Foreground = pri;
                _readTabTargets[2] = 0;

                _lblRead3.Text = "内存";
                _valRead3.Text = s.Telemetry.RamLoadPct + "%";
                _valRead3.Foreground = pri;
                _readTabTargets[3] = 0;
            }
            else
            {
                // M600：3 列（CPU / 风扇 / 内存）
                _colRead3.Width = new GridLength(0);
                _btnRead3.Visibility = Visibility.Collapsed;

                _lblRead0.Text = "CPU";
                _valRead0.Text = (s.Telemetry.CpuTempC > 0) ? (s.Telemetry.CpuTempC + " °C") : "—";
                _valRead0.Foreground = (s.Telemetry.CpuTempC > 0) ? TempBrush(s.Telemetry.CpuTempC) : pri;
                _readTabTargets[0] = 1;

                int duty = -1;
                if (s.Fans != null && s.Fans.Count > 0 && s.Fans[0] != null) duty = s.Fans[0].DutyPct;
                _lblRead1.Text = "风扇";
                _valRead1.Text = (duty >= 0) ? (duty + "%") : "—";
                _valRead1.Foreground = pri;
                _readTabTargets[1] = 1;

                _lblRead2.Text = "内存";
                _valRead2.Text = s.Telemetry.RamLoadPct + "%";
                _valRead2.Foreground = pri;
                _readTabTargets[2] = 0;
            }
        }

        private void RenderDeviceControls(HubState s, bool hasBat, bool hasDgpu, bool hasChgLim, bool hasAudio, bool hasFanCtrl, bool isM600)
        {
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];

            // 3A. B760M 机箱风扇分段
            bool showChassisFan = hasDgpu && hasFanCtrl;
            _rowChassisFan.Visibility = showChassisFan ? Visibility.Visible : Visibility.Collapsed;
            if (showChassisFan)
            {
                int fanIdx = !s.FanControlActive ? -1
                           : (s.FanPreset == FanPreset.Silent ? 0 : (s.FanPreset == FanPreset.Performance ? 2 : 1));
                _chassisFanPill.Visibility = (fanIdx >= 0) ? Visibility.Visible : Visibility.Collapsed;
                if (fanIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_chassisFanTrack, _chassisFanPillTx, 3, fanIdx, _win.IsVisible && _lastFanIdx >= 0 && _lastFanIdx != fanIdx, 164);
                _lblFanSilent.Foreground = (fanIdx == 0) ? pri : sub;
                _lblFanNormal.Foreground = (fanIdx == 1) ? pri : sub;
                _lblFanPerf.Foreground   = (fanIdx == 2) ? pri : sub;
                _lblFanSilent.FontWeight = (fanIdx == 0) ? FontWeights.SemiBold : FontWeights.Normal;
                _lblFanNormal.FontWeight = (fanIdx == 1) ? FontWeights.SemiBold : FontWeights.Normal;
                _lblFanPerf.FontWeight   = (fanIdx == 2) ? FontWeights.SemiBold : FontWeights.Normal;
                _lastFanIdx = fanIdx;
            }

            // 3B. B760M 显卡档案 ComboBox
            bool showAb = hasDgpu && s.AfterburnerAvailable;
            _rowAbProfile.Visibility = showAb ? Visibility.Visible : Visibility.Collapsed;
            if (showAb)
            {
                _comboSuppress = true;
                try
                {
                    if (_cmbAbProfile.Items.Count == 0)
                    {
                        _cmbAbProfile.Items.Add(new ComboBoxItem { Content = "不切", Tag = 0 });
                        for (int p = 1; p <= 5; p++)
                        {
                            bool en = (s.AfterburnerSlots != null && p - 1 < s.AfterburnerSlots.Length && s.AfterburnerSlots[p - 1]);
                            _cmbAbProfile.Items.Add(new ComboBoxItem { Content = "档案 " + p, Tag = p, IsEnabled = en });
                        }
                    }
                    else
                    {
                        for (int p = 1; p <= 5 && p < _cmbAbProfile.Items.Count; p++)
                        {
                            ComboBoxItem ci = _cmbAbProfile.Items[p] as ComboBoxItem;
                            if (ci != null)
                                ci.IsEnabled = (s.AfterburnerSlots != null && p - 1 < s.AfterburnerSlots.Length && s.AfterburnerSlots[p - 1]);
                        }
                    }
                    int selIdx = (s.ActiveAfterburnerProfile >= 0 && s.ActiveAfterburnerProfile <= 5) ? s.ActiveAfterburnerProfile : 0;
                    _cmbAbProfile.SelectedIndex = selIdx;
                }
                finally { _comboSuppress = false; }
            }

            // 3C. 屏幕亮度滑块（笔记本内屏 或 M600 外接 DDC）
            bool showIntBright = s.Capabilities.HasFlag(DeviceCapabilities.HasInternalPanel) && s.BrightnessPct >= 0;
            bool showDdcBright = !showIntBright && s.Capabilities.HasFlag(DeviceCapabilities.HasDdcBrightness) && s.BrightnessPct >= 0;
            bool showBright = showIntBright || showDdcBright;
            _rowBrightness.Visibility = showBright ? Visibility.Visible : Visibility.Collapsed;
            if (showBright)
            {
                _lblBright.Text = showDdcBright ? "外接屏亮度" : "亮度";
                if (!_brightDragging && DateTime.UtcNow >= _brightHoldUntilUtc)
                {
                    _brightSuppress = true;
                    _sldBright.Value = Math.Max(0, Math.Min(100, s.BrightnessPct));
                    _txtBrightVal.Text = s.BrightnessPct + "%";
                    _brightSuppress = false;
                }
            }

            // 3D. 电池护电 ComboBox（MagicBook）
            _rowChargeMode.Visibility = hasChgLim ? Visibility.Visible : Visibility.Collapsed;
            if (hasChgLim)
            {
                _comboSuppress = true;
                try
                {
                    int idx = (s.ChargeMode == ChargeControlMode.Protect70) ? 1
                            : (s.ChargeMode == ChargeControlMode.FullOnce)  ? 2
                            : (s.ChargeMode == ChargeControlMode.Custom)    ? 3 : 0;
                    _cmbChargeMode.SelectedIndex = idx;
                }
                finally { _comboSuppress = false; }
            }

            // 3E. 音效 ComboBox（MagicBook）
            _rowAudioMode.Visibility = hasAudio ? Visibility.Visible : Visibility.Collapsed;
            if (hasAudio)
            {
                _comboSuppress = true;
                try
                {
                    int idx = (s.AudioMode == NahimicAudioMode.Communication) ? 1
                            : (s.AudioMode == NahimicAudioMode.Music)         ? 2
                            : (s.AudioMode == NahimicAudioMode.PureOff)       ? 3 : 0;
                    _cmbAudioMode.SelectedIndex = idx;
                }
                finally { _comboSuppress = false; }
            }

            // 3F. M600 迷你风扇曲线 + 分段（外接 DDC 亮度或无管理员条时动态压缩曲线高度确保 480px 零裁切）
            bool showM600Curve = isM600 && hasFanCtrl;
            _blockM600MiniCurve.Visibility = showM600Curve ? Visibility.Visible : Visibility.Collapsed;
            if (showM600Curve)
            {
                bool tightM600 = showBright || !s.IsElevated;
                double curveH = tightM600 ? 24.0 : 44.0;
                _miniFanCurveCanvas.Height = curveH;
                _blockM600MiniCurve.Margin = new Thickness(0, 0, 0, tightM600 ? 4 : 8);

                int fanIdx = !s.FanControlActive ? -1
                           : (s.FanPreset == FanPreset.Silent ? 0 : (s.FanPreset == FanPreset.Performance ? 2 : 1));
                _m600FanPill.Visibility = (fanIdx >= 0) ? Visibility.Visible : Visibility.Collapsed;
                if (fanIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_m600FanTrack, _m600FanPillTx, 3, fanIdx, _win.IsVisible && _lastFanIdx >= 0 && _lastFanIdx != fanIdx, 164);
                _lblM600Silent.Foreground = (fanIdx == 0) ? pri : sub;
                _lblM600Normal.Foreground = (fanIdx == 1) ? pri : sub;
                _lblM600Perf.Foreground   = (fanIdx == 2) ? pri : sub;
                _lblM600Silent.FontWeight = (fanIdx == 0) ? FontWeights.SemiBold : FontWeights.Normal;
                _lblM600Normal.FontWeight = (fanIdx == 1) ? FontWeights.SemiBold : FontWeights.Normal;
                _lblM600Perf.FontWeight   = (fanIdx == 2) ? FontWeights.SemiBold : FontWeights.Normal;
                _lastFanIdx = fanIdx;

                List<FanCurvePoint> pts = FanCurveEngine.GetDefaultCurve(s.FanPreset, "cpu");
                if (_host.Hw != null && _host.Hw.FanService != null)
                {
                    foreach (FanCurveConfig cfg in _host.Hw.FanService.ChannelConfigs.Values)
                    {
                        if (cfg != null && cfg.Points != null && cfg.Points.Count >= 2) { pts = cfg.Points; break; }
                    }
                }
                Color curveCol = s.FanControlActive ? (Color)_win.Resources["AccentColor"] : Color.FromRgb(0x7A, 0x82, 0x8C);
                Color liveCol = (Color)_win.Resources["WarnColor"];
                Charts.DrawMiniFanCurve(_miniFanCurveCanvas, pts, s.Telemetry.CpuTempC, curveCol, liveCol,
                    (Brush)_win.Resources["DividerBrush"], 304, curveH);
                _miniFanCurveCanvas.Opacity = s.FanControlActive ? 1.0 : 0.45;
            }
        }

        private void RenderQuickSwitches(HubState s)
        {
            bool hasMic = s.MicAvailable;
            bool canHz = (s.Display.HasInternalPanel && !s.Display.IsCloned && s.Display.MaxHz > s.Display.MinHz)
                      || (!s.Display.HasInternalPanel && s.Display.HasPrimaryExternalSwitchableHz);
            int tileCount = 1 + (hasMic ? 1 : 0) + (canHz ? 1 : 0);

            if (tileCount == 1)
            {
                // 仅剩 1 项（保持亮屏）：退化为标准 Toggle 行
                _quickTilesMulti.Visibility = Visibility.Collapsed;
                _chkAwakeSolo.Visibility = Visibility.Visible;
                _chkAwakeSolo.IsChecked = s.KeepAwakeOn;
                return;
            }

            _chkAwakeSolo.Visibility = Visibility.Collapsed;
            _quickTilesMulti.Visibility = Visibility.Visible;

            _colTileMic.Width  = hasMic ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            _colTileGap1.Width = hasMic ? new GridLength(8) : new GridLength(0);
            _btnTileMic.Visibility = hasMic ? Visibility.Visible : Visibility.Collapsed;

            _colTileGap2.Width = canHz ? new GridLength(8) : new GridLength(0);
            _colTileHz.Width   = canHz ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            _btnTileHz.Visibility = canHz ? Visibility.Visible : Visibility.Collapsed;

            Brush accSoftBg  = (Brush)_win.Resources["AccentSoftBg"];
            Brush accSoftRim = (Brush)_win.Resources["AccentSoftRim"];
            Brush accBr      = (Brush)_win.Resources["AccentBrush"];
            Brush cardBg     = (Brush)_win.Resources["CardBg"];
            Brush cardRim    = (Brush)_win.Resources["CardRim"];
            Brush pri        = (Brush)_win.Resources["TextPrimary"];
            Brush sub        = (Brush)_win.Resources["TextSecondary"];

            // 静音激活态用 Accent 淡底，严禁琥珀色
            if (hasMic)
            {
                _btnTileMic.Background  = s.MicMuted ? accSoftBg : cardBg;
                _btnTileMic.BorderBrush = s.MicMuted ? accSoftRim : cardRim;
                _icoTileMic.Text        = s.MicMuted ? "\uEC54" : "\uE720";
                _icoTileMic.Foreground  = s.MicMuted ? accBr : pri;
                _lblTileMic.Text        = s.MicMuted ? "已静音" : "麦克风";
                _lblTileMic.Foreground  = s.MicMuted ? accBr : sub;
            }

            // 保持亮屏激活态用 Accent 淡底，严禁琥珀色
            _btnTileAwake.Background  = s.KeepAwakeOn ? accSoftBg : cardBg;
            _btnTileAwake.BorderBrush = s.KeepAwakeOn ? accSoftRim : cardRim;
            _icoTileAwake.Foreground  = s.KeepAwakeOn ? accBr : pri;
            _lblTileAwake.Foreground  = s.KeepAwakeOn ? accBr : sub;

            if (canHz)
            {
                int curHz = s.Display.HasInternalPanel ? s.Display.CurrentHz : s.Display.PrimaryExternalHz;
                int maxHz = s.Display.HasInternalPanel ? s.Display.MaxHz : s.Display.PrimaryExternalMaxHz;
                bool isHigh = curHz >= maxHz && maxHz > 60;
                _btnTileHz.Background  = isHigh ? accSoftBg : cardBg;
                _btnTileHz.BorderBrush = isHigh ? accSoftRim : cardRim;
                _icoTileHz.Foreground  = isHigh ? accBr : pri;
                _lblTileHz.Text        = curHz + " Hz";
                _lblTileHz.Foreground  = isHigh ? accBr : sub;
            }
        }

        private void RenderPerfTier(HubState s, bool hasDgpu)
        {
            bool canWrite = s.IsElevated && !s.LowBatteryLocked;
            _perfTierBlock.Opacity = s.IsElevated ? 1.0 : 0.4;
            _btnPerfEco.IsEnabled   = s.IsElevated;
            _btnPerfBal.IsEnabled   = canWrite;
            _btnPerfTurbo.IsEnabled = canWrite;

            bool isCustom = (s.TuningPreset == TuningPreset.Custom);
            int idx = isCustom ? -1
                    : (s.PerfTier == PerfTier.QuietMeeting ? 0 : (s.PerfTier == PerfTier.FullBoost ? 2 : 1));

            _perfPill.Visibility = (idx >= 0) ? Visibility.Visible : Visibility.Collapsed;
            if (idx >= 0)
                PanelWindow.MoveSegmentedPill(_perfTrackGrid, _perfPillTx, 3, idx, _win.IsVisible && _lastPerfIdx >= 0 && _lastPerfIdx != idx, 316);
            _lastPerfIdx = idx;

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sub = (Brush)_win.Resources["TextSecondary"];
            _lblPerfEco.Foreground   = (idx == 0) ? pri : sub;
            _lblPerfBal.Foreground   = (idx == 1) ? pri : sub;
            _lblPerfTurbo.Foreground = (idx == 2) ? pri : sub;
            _lblPerfEco.FontWeight   = (idx == 0) ? FontWeights.SemiBold : FontWeights.Normal;
            _lblPerfBal.FontWeight   = (idx == 1) ? FontWeights.SemiBold : FontWeights.Normal;
            _lblPerfTurbo.FontWeight = (idx == 2) ? FontWeights.SemiBold : FontWeights.Normal;

            string meta = "";
            if (s.Smu != null && s.Smu.Ok)
            {
                if (hasDgpu)
                    meta = string.Format("{0:F0} / {1:F0} W", s.Smu.StapmLimit, s.Smu.FastLimit);
                else
                    meta = string.Format("{0:F0} W · {1:F0} °C", s.Smu.StapmLimit, s.Smu.TctlTemp);
            }
            if (isCustom && !string.IsNullOrEmpty(meta))
                meta = "自定义 · " + meta;
            else if (isCustom)
                meta = "自定义";

            if (!hasDgpu && s.Capabilities.HasFlag(DeviceCapabilities.HasFanControl) && !s.FanControlActive)
                meta = string.IsNullOrEmpty(meta) ? "自动" : (meta + " · 自动");

            _txtPerfMeta.Text = meta;
        }
    }
}
