using System;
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

        private readonly TextBlock _txtPkg, _txtTemp, _txtFreq, _txtWall;
        private readonly Button _cardQuiet, _cardBal, _cardPerf;
        private readonly TextBlock _lblQuiet, _lblBal, _lblPerf;
        private readonly Border _smuWarnBanner;
        private readonly TextBlock _txtSmuWarn, _icoExpand;
        private readonly StackPanel _customPanel;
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
            ((Button)Root.FindName("BtnResetFactory")).Click += delegate { _host.ResetTuningFactoryAsync(); };

            _txtPkg  = (TextBlock)Root.FindName("TxtTunePkg");
            _txtTemp = (TextBlock)Root.FindName("TxtTuneTemp");
            _txtFreq = (TextBlock)Root.FindName("TxtTuneFreq");
            _txtWall = (TextBlock)Root.FindName("TxtTuneWall");

            _cardQuiet = (Button)Root.FindName("CardQuiet");
            _cardBal   = (Button)Root.FindName("CardBal");
            _cardPerf  = (Button)Root.FindName("CardPerf");
            _lblQuiet  = (TextBlock)Root.FindName("LblQuiet");
            _lblBal    = (TextBlock)Root.FindName("LblBal");
            _lblPerf   = (TextBlock)Root.FindName("LblPerf");

            _cardQuiet.Click += delegate { _host.ApplyTuningPresetAsync(TuningPreset.Quiet); };
            _cardBal.Click   += delegate { _host.ApplyTuningPresetAsync(TuningPreset.Balanced); };
            _cardPerf.Click  += delegate { _host.ApplyTuningPresetAsync(TuningPreset.Performance); };

            _smuWarnBanner = (Border)Root.FindName("SmuWarnBanner");
            _txtSmuWarn    = (TextBlock)Root.FindName("TxtSmuWarn");
            _icoExpand     = (TextBlock)Root.FindName("IcoExpand");
            _customPanel   = (StackPanel)Root.FindName("CustomPanel");

            ((Button)Root.FindName("BtnToggleCustom")).Click += delegate
            {
                _expanded = !_expanded;
                _customPanel.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
                _icoExpand.Text = _expanded ? "\uE70E" : "\uE70D";
            };

            _sldStapm    = (Slider)Root.FindName("SldStapm");
            _sldFast     = (Slider)Root.FindName("SldFast");
            _sldTemp     = (Slider)Root.FindName("SldTemp");
            _sldFreq     = (Slider)Root.FindName("SldFreq");
            _txtValStapm = (TextBlock)Root.FindName("TxtValStapm");
            _txtValFast  = (TextBlock)Root.FindName("TxtValFast");
            _txtValTemp  = (TextBlock)Root.FindName("TxtValTemp");
            _txtValFreq  = (TextBlock)Root.FindName("TxtValFreq");
            _chkBootApply = (CheckBox)Root.FindName("ChkBootApply");

            _sldStapm.ValueChanged += delegate { _txtValStapm.Text = ((int)_sldStapm.Value) + " W"; };
            _sldFast.ValueChanged  += delegate { _txtValFast.Text  = ((int)_sldFast.Value) + " W"; };
            _sldTemp.ValueChanged  += delegate { _txtValTemp.Text  = ((int)_sldTemp.Value) + " ℃"; };
            _sldFreq.ValueChanged  += delegate
            {
                int v = (int)_sldFreq.Value;
                _txtValFreq.Text = (v >= 4500) ? "不限" : string.Format("{0:F1} GHz", v / 1000.0);
            };

            ((Button)Root.FindName("BtnApplyCustom")).Click += delegate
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

            LoadSlidersFromStore();
        }

        public void OnNavigatedTo()
        {
            LoadSlidersFromStore();
            _host.RefreshSmuOnlyAsync();
        }

        private void LoadSlidersFromStore()
        {
            _suppress = true;
            _sldStapm.Value = SettingsStore.GetTuneStapmW();
            _sldFast.Value  = SettingsStore.GetTuneFastW();
            _sldTemp.Value  = SettingsStore.GetTuneTctlC();
            int fm = SettingsStore.GetTuneMaxFreqMhz();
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
            _txtPkg.Text  = (t.CpuPackageWatts > 0.05) ? string.Format("{0:F1} W", t.CpuPackageWatts) : "--";
            _txtTemp.Text = (t.CpuTempC > 0) ? (t.CpuTempC + " ℃") : "--";
            _txtFreq.Text = (t.CpuFreqGhz > 0.1) ? string.Format("{0:F2} GHz", t.CpuFreqGhz) : "--";

            bool smuOk = s.Smu != null && s.Smu.Ok;
            if (smuOk)
            {
                _txtWall.Text = string.Format("{0:F0} W", s.Smu.StapmLimit);
                _smuWarnBanner.Visibility = Visibility.Collapsed;
            }
            else
            {
                _txtWall.Text = (t.StapmLimitW > 0) ? (t.StapmLimitW + " W") : "--";
                _smuWarnBanner.Visibility = Visibility.Visible;
                _txtSmuWarn.Text = "功耗墙调优需要管理员权限；频率上限仍可直接使用";
            }

            StylePresetCard(_cardQuiet, _lblQuiet, s.TuningPreset == TuningPreset.Quiet, "EcoBrush");
            StylePresetCard(_cardBal,   _lblBal,   s.TuningPreset == TuningPreset.Balanced, "AccentBrush");
            StylePresetCard(_cardPerf,  _lblPerf,  s.TuningPreset == TuningPreset.Performance, "TurboBrush");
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
