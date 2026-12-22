using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HwCharge
{
    internal sealed class TuningPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtPkg, _txtTemp, _txtFreq, _txtFreqCap;
        private readonly Button _btnResetFactory, _cardQuiet, _cardBal, _cardPerf, _btnApplyCustom;
        private readonly TextBlock _lblQuiet, _lblBal, _lblPerf, _lblCustomTitle;
        private readonly Border _smuWarnBanner, _customCardBorder;
        private readonly TextBlock _txtSmuWarn, _icoExpand;
        private readonly StackPanel _customPanel, _smuSlidersBlock;
        private readonly Slider _sldStapm, _sldFast, _sldTemp, _sldFreq;
        private readonly TextBlock _txtValStapm, _txtValFast, _txtValTemp, _txtValFreq;
        private readonly CheckBox _chkBootApply;

        private bool _suppress;
        private bool _expanded = true;

        public TuningPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("TuningPage.xaml");

            ((Button)Root.FindName("BtnBack")).Click += delegate { _win.NavigateTo(PanelPage.Home); };
            _btnResetFactory = (Button)Root.FindName("BtnResetFactory");
            _btnResetFactory.Click += delegate
            {
                _host.ResetTuningFactoryAsync();
                SyncSlidersToPreset(TuningPreset.Balanced);
            };

            _txtPkg     = (TextBlock)Root.FindName("TxtTunePkg");
            _txtTemp    = (TextBlock)Root.FindName("TxtTuneTemp");
            _txtFreq    = (TextBlock)Root.FindName("TxtTuneFreq");
            _txtFreqCap = (TextBlock)Root.FindName("TxtTuneFreqCap");

            _cardQuiet = (Button)Root.FindName("CardQuiet");
            _cardBal   = (Button)Root.FindName("CardBal");
            _cardPerf  = (Button)Root.FindName("CardPerf");
            _lblQuiet  = (TextBlock)Root.FindName("LblQuiet");
            _lblBal    = (TextBlock)Root.FindName("LblBal");
            _lblPerf   = (TextBlock)Root.FindName("LblPerf");

            _cardQuiet.Click += delegate { SyncSlidersToPreset(TuningPreset.Quiet); _host.ApplyTuningPresetAsync(TuningPreset.Quiet); };
            _cardBal.Click   += delegate { SyncSlidersToPreset(TuningPreset.Balanced); _host.ApplyTuningPresetAsync(TuningPreset.Balanced); };
            _cardPerf.Click  += delegate { SyncSlidersToPreset(TuningPreset.Performance); _host.ApplyTuningPresetAsync(TuningPreset.Performance); };

            _smuWarnBanner    = (Border)Root.FindName("SmuWarnBanner");
            _txtSmuWarn       = (TextBlock)Root.FindName("TxtSmuWarn");
            _customCardBorder = (Border)Root.FindName("CustomCardBorder");
            _lblCustomTitle   = (TextBlock)Root.FindName("LblCustomTitle");
            _icoExpand        = (TextBlock)Root.FindName("IcoExpand");
            _customPanel      = (StackPanel)Root.FindName("CustomPanel");
            _smuSlidersBlock  = (StackPanel)Root.FindName("SmuSlidersBlock");

            ((Button)Root.FindName("BtnRunAsAdmin")).Click += delegate { RestartAsAdministrator(); };

            ((Button)Root.FindName("BtnToggleCustom")).Click += delegate
            {
                _expanded = !_expanded;
                _customPanel.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
                _icoExpand.Text = _expanded ? "\uE70E" : "\uE70D";
            };

            _sldStapm       = (Slider)Root.FindName("SldStapm");
            _sldFast        = (Slider)Root.FindName("SldFast");
            _sldTemp        = (Slider)Root.FindName("SldTemp");
            _sldFreq        = (Slider)Root.FindName("SldFreq");
            _txtValStapm    = (TextBlock)Root.FindName("TxtValStapm");
            _txtValFast     = (TextBlock)Root.FindName("TxtValFast");
            _txtValTemp     = (TextBlock)Root.FindName("TxtValTemp");
            _txtValFreq     = (TextBlock)Root.FindName("TxtValFreq");
            _btnApplyCustom = (Button)Root.FindName("BtnApplyCustom");
            _chkBootApply   = (CheckBox)Root.FindName("ChkBootApply");

            _sldStapm.ValueChanged += delegate
            {
                int st = (int)_sldStapm.Value;
                _txtValStapm.Text = st + " W";
                // 拖动持续功率超过瞬时功率时自动顺推瞬时功率
                if (!_suppress && _sldFast.Value < st)
                {
                    _sldFast.Value = st;
                }
            };
            _sldFast.ValueChanged += delegate { _txtValFast.Text = ((int)_sldFast.Value) + " W"; };
            _sldTemp.ValueChanged += delegate { _txtValTemp.Text = ((int)_sldTemp.Value) + " ℃"; };
            _sldFreq.ValueChanged += delegate
            {
                int v = (int)_sldFreq.Value;
                _txtValFreq.Text = (v >= 4500) ? "不限" : string.Format("{0:F1} GHz", v / 1000.0);
            };

            _btnApplyCustom.Click += delegate
            {
                int st = (int)_sldStapm.Value;
                int fa = Math.Max(st, (int)_sldFast.Value);
                int sl = Math.Max(st, Math.Min(fa, (st + fa) / 2));
                int tc = (int)_sldTemp.Value;
                int fr = ((int)_sldFreq.Value >= 4500) ? 0 : (int)_sldFreq.Value;
                _host.ApplyCustomTuningAsync(st, fa, sl, tc, fr);
            };

            _chkBootApply.Checked   += delegate { if (!_suppress) SettingsStore.SetTuneAutoApplyBoot(true); };
            _chkBootApply.Unchecked += delegate { if (!_suppress) SettingsStore.SetTuneAutoApplyBoot(false); };

            SyncSlidersToPreset((TuningPreset)SettingsStore.GetTuningPreset());
        }

        private void RestartAsAdministrator()
        {
            try
            {
                string exe = Assembly.GetExecutingAssembly().Location;
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
                _host.ExitApplication();
            }
            catch
            {
                _host.ShowNotice("已取消管理员提权重启", false);
            }
        }

        public void OnNavigatedTo()
        {
            SyncSlidersToPreset(_host.CurrentTuningPreset);
            _host.RefreshSmuOnlyAsync();
        }

        private void SyncSlidersToPreset(TuningPreset preset)
        {
            int st, fa, sl, tc, fm;
            SmuTuner.GetPresetParams(preset, out st, out fa, out sl, out tc, out fm);
            _suppress = true;
            _sldStapm.Value = Math.Max(15, Math.Min(65, st));
            _sldFast.Value  = Math.Max(15, Math.Min(65, fa));
            _sldTemp.Value  = Math.Max(70, Math.Min(100, tc));
            _sldFreq.Value  = (fm <= 0 || fm >= 4500) ? 4500 : Math.Max(2400, fm);
            _chkBootApply.IsChecked = SettingsStore.GetTuneAutoApplyBoot();

            _txtValStapm.Text = ((int)_sldStapm.Value) + " W";
            _txtValFast.Text  = ((int)_sldFast.Value) + " W";
            _txtValTemp.Text  = ((int)_sldTemp.Value) + " ℃";
            _txtValFreq.Text  = ((int)_sldFreq.Value >= 4500) ? "不限" : string.Format("{0:F1} GHz", ((int)_sldFreq.Value) / 1000.0);
            _suppress = false;
        }

        public void Render(HubState s)
        {
            HardwareTelemetry t = s.Telemetry;
            _txtPkg.Text     = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
            _txtTemp.Text    = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtFreq.Text    = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";
            _txtFreqCap.Text = (s.MaxFreqMhz > 0) ? string.Format("{0:F1} GHz", s.MaxFreqMhz / 1000.0) : "不限";

            bool smuOk = s.Smu != null && s.Smu.Ok;
            bool locked = s.LowBatteryLocked;

            _btnResetFactory.IsEnabled = !locked;
            _cardQuiet.IsEnabled       = !locked;
            _cardBal.IsEnabled         = !locked;
            _cardPerf.IsEnabled        = !locked;
            _btnApplyCustom.IsEnabled  = !locked;

            // 无 SMU 时诚实禁用功耗/温度墙滑块及行标题，保留频率上限滑块可用
            _sldStapm.IsEnabled = smuOk && !locked;
            _sldFast.IsEnabled  = smuOk && !locked;
            _sldTemp.IsEnabled  = smuOk && !locked;
            _smuSlidersBlock.Opacity = (smuOk && !locked) ? 1.0 : 0.45;
            _sldFreq.IsEnabled  = !locked;

            if (smuOk)
            {
                _smuWarnBanner.Visibility = Visibility.Collapsed;
            }
            else
            {
                _smuWarnBanner.Visibility = Visibility.Visible;
                _txtSmuWarn.Text = "功耗墙调优需要管理员权限，频率上限仍可用";
            }

            StylePresetCard(_cardQuiet, _lblQuiet, s.TuningPreset == TuningPreset.Quiet, "EcoBrush");
            StylePresetCard(_cardBal,   _lblBal,   s.TuningPreset == TuningPreset.Balanced, "AccentBrush");
            StylePresetCard(_cardPerf,  _lblPerf,  s.TuningPreset == TuningPreset.Performance, "TurboBrush");

            bool isCustom = (s.TuningPreset == TuningPreset.Custom);
            _customCardBorder.BorderBrush = (Brush)_win.Resources[isCustom ? "AccentBrush" : "CardRim"];
            _lblCustomTitle.Foreground    = (Brush)_win.Resources[isCustom ? "AccentBrush" : "TextPrimary"];
        }

        private void StylePresetCard(Button btn, TextBlock lbl, bool selected, string accentKey)
        {
            if (selected)
            {
                btn.BorderBrush = (Brush)_win.Resources[accentKey];
                btn.Background  = (Brush)_win.Resources["CardHoverBg"];
                lbl.Foreground  = (Brush)_win.Resources[accentKey];
            }
            else
            {
                btn.BorderBrush = (Brush)_win.Resources["CardRim"];
                btn.Background  = (Brush)_win.Resources["CardBg"];
                lbl.Foreground  = (Brush)_win.Resources["TextPrimary"];
            }
        }
    }
}
