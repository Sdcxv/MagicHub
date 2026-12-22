using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace HwCharge
{
    internal sealed class TuningPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtPkg, _txtTemp, _txtFreq, _txtFreqCap;
        private readonly Button _cardQuiet, _cardBal, _cardPerf, _btnApplyCustom;
        private readonly Ellipse _dotQuiet, _dotBal, _dotPerf;
        private readonly Border _smuWarnBanner;
        private readonly StackPanel _smuSlidersBlock;
        private readonly Slider _sldStapm, _sldFast, _sldTemp, _sldFreq;
        private readonly TextBlock _txtValStapm, _txtValFast, _txtValTemp, _txtValFreq;
        private readonly CheckBox _chkBootApply;

        private bool _suppress;

        public TuningPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("TuningPage.xaml");

            _txtPkg     = (TextBlock)Root.FindName("TxtTunePkg");
            _txtTemp    = (TextBlock)Root.FindName("TxtTuneTemp");
            _txtFreq    = (TextBlock)Root.FindName("TxtTuneFreq");
            _txtFreqCap = (TextBlock)Root.FindName("TxtTuneFreqCap");

            _cardQuiet = (Button)Root.FindName("CardQuiet");
            _cardBal   = (Button)Root.FindName("CardBal");
            _cardPerf  = (Button)Root.FindName("CardPerf");
            _dotQuiet  = (Ellipse)Root.FindName("DotQuiet");
            _dotBal    = (Ellipse)Root.FindName("DotBal");
            _dotPerf   = (Ellipse)Root.FindName("DotPerf");

            _cardQuiet.Click += delegate { SyncSlidersToPreset(TuningPreset.Quiet); _host.ApplyTuningPresetAsync(TuningPreset.Quiet); };
            _cardBal.Click   += delegate { SyncSlidersToPreset(TuningPreset.Balanced); _host.ApplyTuningPresetAsync(TuningPreset.Balanced); };
            _cardPerf.Click  += delegate { SyncSlidersToPreset(TuningPreset.Performance); _host.ApplyTuningPresetAsync(TuningPreset.Performance); };

            _smuWarnBanner   = (Border)Root.FindName("SmuWarnBanner");
            _smuSlidersBlock = (StackPanel)Root.FindName("SmuSlidersBlock");

            ((Button)Root.FindName("BtnRunAsAdmin")).Click += delegate { RestartAsAdministrator(); };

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

        public void ResetToDefault()
        {
            _host.ResetTuningFactoryAsync();
            SyncSlidersToPreset(TuningPreset.Balanced);
        }

        private void RestartAsAdministrator()
        {
            try
            {
                string exe = Assembly.GetExecutingAssembly().Location;
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    UseShellExecute = true,
                    Verb = "runas"
                });
                _host.ExitApplication();
            }
            catch
            {
                // 取消 UAC 静默不弹通知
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

            _cardQuiet.IsEnabled      = !locked;
            _cardBal.IsEnabled        = !locked;
            _cardPerf.IsEnabled       = !locked;
            _btnApplyCustom.IsEnabled = !locked;

            _sldStapm.IsEnabled = smuOk && !locked;
            _sldFast.IsEnabled  = smuOk && !locked;
            _sldTemp.IsEnabled  = smuOk && !locked;
            _smuSlidersBlock.Opacity = (smuOk && !locked) ? 1.0 : 0.42;
            _sldFreq.IsEnabled  = !locked;

            _smuWarnBanner.Visibility = smuOk ? Visibility.Collapsed : Visibility.Visible;

            StylePresetCard(_cardQuiet, _dotQuiet, s.TuningPreset == TuningPreset.Quiet);
            StylePresetCard(_cardBal,   _dotBal,   s.TuningPreset == TuningPreset.Balanced);
            StylePresetCard(_cardPerf,  _dotPerf,  s.TuningPreset == TuningPreset.Performance);
        }

        private void StylePresetCard(Button btn, Ellipse dot, bool selected)
        {
            btn.BorderBrush = (Brush)_win.Resources[selected ? "HoverRim" : "CardRim"];
            btn.Background  = (Brush)_win.Resources[selected ? "CardHoverBg" : "CardBg"];
            dot.Visibility  = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
