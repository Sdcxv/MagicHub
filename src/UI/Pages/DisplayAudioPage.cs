using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class DisplayAudioPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtHz, _txtBrightHero, _txtDispHint, _txtBrightVal, _txtAudioCur;
        private readonly TextBlock _lblHzLow, _lblHzHigh;
        private readonly Button _btnHzLow, _btnHzHigh;
        private readonly Grid _hzTrack;
        private readonly Border _hzPill;
        private readonly TranslateTransform _hzPillTx;
        private readonly Slider _sldBright;
        private readonly Button _btnAudSmart, _btnAudComm, _btnAudMusic, _btnAudPure;
        private readonly TextBlock _lblAudSmart, _lblAudComm, _lblAudMusic, _lblAudPure;
        private readonly CheckBox _chkMicMute;

        private readonly DispatcherTimer _brightDebounce;
        private bool _suppress;

        public DisplayAudioPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("DisplayAudioPage.xaml");

            ((Button)Root.FindName("BtnBack")).Click += delegate { _win.NavigateTo(PanelPage.Home); };

            _txtHz         = (TextBlock)Root.FindName("TxtDaHz");
            _txtBrightHero = (TextBlock)Root.FindName("TxtDaBrightHero");
            _txtDispHint   = (TextBlock)Root.FindName("TxtDaDispHint");
            _txtBrightVal  = (TextBlock)Root.FindName("TxtDaBrightVal");
            _txtAudioCur   = (TextBlock)Root.FindName("TxtAudioCur");

            _hzTrack   = (Grid)Root.FindName("HzTrack");
            _hzPill    = (Border)Root.FindName("HzPill");
            _hzPillTx  = (TranslateTransform)Root.FindName("HzPillTx");
            _btnHzLow  = (Button)Root.FindName("BtnHzLow");
            _btnHzHigh = (Button)Root.FindName("BtnHzHigh");
            _lblHzLow  = (TextBlock)Root.FindName("LblHzLow");
            _lblHzHigh = (TextBlock)Root.FindName("LblHzHigh");

            _btnHzLow.Click  += delegate { _host.SetRefreshRateTargetAsync(false); };
            _btnHzHigh.Click += delegate { _host.SetRefreshRateTargetAsync(true); };

            _sldBright = (Slider)Root.FindName("SldBright");
            _brightDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _brightDebounce.Tick += delegate
            {
                _brightDebounce.Stop();
                _host.SetBrightnessAsync((int)_sldBright.Value);
            };
            _sldBright.ValueChanged += delegate
            {
                int v = (int)_sldBright.Value;
                _txtBrightVal.Text  = v + "%";
                _txtBrightHero.Text = v + "%";
                if (!_suppress) { _brightDebounce.Stop(); _brightDebounce.Start(); }
            };

            _btnAudSmart = (Button)Root.FindName("BtnAudSmart");
            _btnAudComm  = (Button)Root.FindName("BtnAudComm");
            _btnAudMusic = (Button)Root.FindName("BtnAudMusic");
            _btnAudPure  = (Button)Root.FindName("BtnAudPure");
            _lblAudSmart = (TextBlock)Root.FindName("LblAudSmart");
            _lblAudComm  = (TextBlock)Root.FindName("LblAudComm");
            _lblAudMusic = (TextBlock)Root.FindName("LblAudMusic");
            _lblAudPure  = (TextBlock)Root.FindName("LblAudPure");

            _btnAudSmart.Click += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Smart); };
            _btnAudComm.Click  += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Communication); };
            _btnAudMusic.Click += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Music); };
            _btnAudPure.Click  += delegate { _host.SetAudioModeAsync(NahimicAudioMode.PureOff); };

            _chkMicMute = (CheckBox)Root.FindName("ChkDaMicMute");
            _chkMicMute.Checked   += delegate { if (!_suppress) _host.ToggleMicMuteAsync(); };
            _chkMicMute.Unchecked += delegate { if (!_suppress) _host.ToggleMicMuteAsync(); };
        }

        public void Render(HubState s)
        {
            DisplayTopologyInfo d = s.Display;
            bool canHz = d.HasInternalPanel && !d.IsCloned && d.MaxHz > d.MinHz;

            _txtHz.Text = d.HasInternalPanel ? d.CurrentHz.ToString() : "--";
            _lblHzLow.Text  = d.MinHz + " Hz";
            _lblHzHigh.Text = d.MaxHz + " Hz";
            _btnHzLow.IsEnabled  = canHz;
            _btnHzHigh.IsEnabled = canHz;
            _txtDispHint.Text = !d.HasInternalPanel ? "仅外接屏" : (d.IsCloned ? "复制模式不可切" : "");

            bool isHigh = canHz && d.CurrentHz > d.MinHz;
            _hzPill.Visibility = canHz ? Visibility.Visible : Visibility.Collapsed;
            double tw = _hzTrack.ActualWidth > 40 ? _hzTrack.ActualWidth : 298.0;
            _hzPillTx.X = isHigh ? (tw / 2.0) : 0;

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            _lblHzLow.Foreground  = (!isHigh && canHz) ? pri : sec;
            _lblHzHigh.Foreground = (isHigh && canHz)  ? pri : sec;

            _suppress = true;
            if (s.BrightnessPct >= 10 && s.BrightnessPct <= 100)
            {
                _sldBright.IsEnabled = true;
                _sldBright.Value     = s.BrightnessPct;
                _txtBrightVal.Text   = s.BrightnessPct + "%";
                _txtBrightHero.Text  = s.BrightnessPct + "%";
            }
            else
            {
                _sldBright.IsEnabled = false;
                _txtBrightVal.Text   = "--";
                _txtBrightHero.Text  = "--";
            }

            _chkMicMute.IsChecked = s.MicMuted;
            _suppress = false;

            bool audOk = s.AudioMode != NahimicAudioMode.Unavailable;
            _txtAudioCur.Text = TrayHost.FormatAudioMode(s.AudioMode);
            StyleAudBtn(_btnAudSmart, _lblAudSmart, audOk, s.AudioMode == NahimicAudioMode.Smart);
            StyleAudBtn(_btnAudComm,  _lblAudComm,  audOk, s.AudioMode == NahimicAudioMode.Communication);
            StyleAudBtn(_btnAudMusic, _lblAudMusic, audOk, s.AudioMode == NahimicAudioMode.Music);
            StyleAudBtn(_btnAudPure,  _lblAudPure,  audOk, s.AudioMode == NahimicAudioMode.PureOff);
        }

        private void StyleAudBtn(Button btn, TextBlock lbl, bool enabled, bool active)
        {
            btn.IsEnabled = enabled;
            if (active && enabled)
            {
                btn.Background  = (Brush)_win.Resources["TileActiveBg"];
                btn.BorderBrush = (Brush)_win.Resources["TileActiveRim"];
                lbl.Foreground  = (Brush)_win.Resources["AccentBrush"];
                lbl.FontWeight  = FontWeights.SemiBold;
            }
            else
            {
                btn.Background  = (Brush)_win.Resources["CardBg"];
                btn.BorderBrush = (Brush)_win.Resources["CardRim"];
                lbl.Foreground  = (Brush)_win.Resources["TextPrimary"];
                lbl.FontWeight  = FontWeights.Normal;
            }
        }
    }
}
