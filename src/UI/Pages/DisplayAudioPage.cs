using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class DisplayAudioPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly TextBlock _txtDispHint, _txtBrightVal, _txtAudioCur, _txtKbdHint;
        private readonly TextBlock _lblHzLow, _lblHzHigh;
        private readonly Button _btnHzLow, _btnHzHigh;
        private readonly Grid _hzTrack;
        private readonly Border _hzPill;
        private readonly TranslateTransform _hzPillTx;
        private readonly Slider _sldBright;
        private readonly Button _btnAudSmart, _btnAudComm, _btnAudMusic, _btnAudPure;
        private readonly TextBlock _lblAudSmart, _lblAudComm, _lblAudMusic, _lblAudPure;
        private readonly CheckBox _chkMicMute, _chkFnLock;
        private readonly Button _btnKbd0, _btnKbd1, _btnKbd2, _btnKbdTimeout;

        private readonly DispatcherTimer _brightDebounce;
        private bool _suppress;
        private bool _brightDragging;
        private DateTime _brightHoldUntilUtc = DateTime.MinValue;
        private int _lastHzIdx = -1;
        private bool _hzCanSwitch;

        public DisplayAudioPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("DisplayAudioPage.xaml");

            ((Button)Root.FindName("BtnBack")).Click += delegate { _win.NavigateTo(PanelPage.Home); };

            _txtDispHint  = (TextBlock)Root.FindName("TxtDaDispHint");
            _txtBrightVal = (TextBlock)Root.FindName("TxtDaBrightVal");
            _txtAudioCur  = (TextBlock)Root.FindName("TxtAudioCur");
            _txtKbdHint   = (TextBlock)Root.FindName("TxtKbdHint");

            _hzTrack   = (Grid)Root.FindName("HzTrack");
            _hzPill    = (Border)Root.FindName("HzPill");
            _hzPillTx  = (TranslateTransform)Root.FindName("HzPillTx");
            _btnHzLow  = (Button)Root.FindName("BtnHzLow");
            _btnHzHigh = (Button)Root.FindName("BtnHzHigh");
            _lblHzLow  = (TextBlock)Root.FindName("LblHzLow");
            _lblHzHigh = (TextBlock)Root.FindName("LblHzHigh");

            _hzTrack.SizeChanged += delegate
            {
                if (_hzCanSwitch && _lastHzIdx >= 0)
                    PanelWindow.MoveSegmentedPill(_hzTrack, _hzPillTx, 2, _lastHzIdx, false, 298.0);
            };

            _btnHzLow.Click  += delegate { _host.SetRefreshRateTargetAsync(false); };
            _btnHzHigh.Click += delegate { _host.SetRefreshRateTargetAsync(true); };

            _sldBright = (Slider)Root.FindName("SldBright");
            _brightDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            _brightDebounce.Tick += delegate
            {
                _brightDebounce.Stop();
                _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
                _host.SetBrightnessAsync((int)_sldBright.Value);
            };
            _sldBright.PreviewMouseLeftButtonDown += delegate { _brightDragging = true; };
            _sldBright.PreviewMouseLeftButtonUp   += delegate { _brightDragging = false; };
            _sldBright.LostMouseCapture           += delegate { _brightDragging = false; };
            _sldBright.ValueChanged += delegate
            {
                int v = (int)_sldBright.Value;
                _txtBrightVal.Text = v + "%";
                if (!_suppress)
                {
                    _brightHoldUntilUtc = DateTime.UtcNow.AddMilliseconds(1500);
                    _brightDebounce.Stop();
                    _brightDebounce.Start();
                }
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
            _chkMicMute.Checked   += delegate { if (!_suppress) _host.SetMicMuteAsync(true); };
            _chkMicMute.Unchecked += delegate { if (!_suppress) _host.SetMicMuteAsync(false); };

            _btnKbd0       = (Button)Root.FindName("BtnKbd0");
            _btnKbd1       = (Button)Root.FindName("BtnKbd1");
            _btnKbd2       = (Button)Root.FindName("BtnKbd2");
            _btnKbdTimeout = (Button)Root.FindName("BtnKbdTimeout");
            _chkFnLock     = (CheckBox)Root.FindName("ChkFnLock");

            _btnKbd0.Click += delegate { _host.SetKeyboardBacklightLevelAsync(0); };
            _btnKbd1.Click += delegate { _host.SetKeyboardBacklightLevelAsync(1); };
            _btnKbd2.Click += delegate { _host.SetKeyboardBacklightLevelAsync(2); };
            _btnKbdTimeout.Click += delegate { _host.CycleKeyboardTimeoutAsync(); };

            _chkFnLock.Checked   += delegate { if (!_suppress) _host.SetFnLockAsync(true); };
            _chkFnLock.Unchecked += delegate { if (!_suppress) _host.SetFnLockAsync(false); };
        }

        public bool IsBrightnessBusy
        {
            get
            {
                return _brightDragging
                    || _sldBright.IsMouseCaptureWithin
                    || _brightDebounce.IsEnabled
                    || DateTime.UtcNow < _brightHoldUntilUtc;
            }
        }

        public void Render(HubState s)
        {
            DisplayTopologyInfo d = s.Display;
            bool hasInternal = d.HasInternalPanel;
            _hzCanSwitch = hasInternal && !d.IsCloned && d.MaxHz > d.MinHz;

            if (!hasInternal)
            {
                _txtDispHint.Text = "当前仅使用外接屏";
                _txtDispHint.Foreground = (Brush)_win.Resources["WarnBrush"];
                _lblHzLow.Text  = "--";
                _lblHzHigh.Text = "--";
            }
            else if (d.IsCloned)
            {
                _txtDispHint.Text = "复制模式不可切";
                _txtDispHint.Foreground = (Brush)_win.Resources["WarnBrush"];
                _lblHzLow.Text  = d.MinHz > 0 ? (d.MinHz + " Hz") : "--";
                _lblHzHigh.Text = d.MaxHz > 0 ? (d.MaxHz + " Hz") : "--";
            }
            else
            {
                _txtDispHint.Text = d.CurrentHz > 0 ? (d.CurrentHz + " Hz") : "--";
                _txtDispHint.Foreground = (Brush)_win.Resources["AccentBrush"];
                _lblHzLow.Text  = d.MinHz > 0 ? (d.MinHz + " Hz") : "--";
                _lblHzHigh.Text = d.MaxHz > 0 ? (d.MaxHz + " Hz") : "--";
            }

            _btnHzLow.IsEnabled  = _hzCanSwitch;
            _btnHzHigh.IsEnabled = _hzCanSwitch;

            bool isHigh = _hzCanSwitch && d.CurrentHz > d.MinHz;
            int hzIdx = isHigh ? 1 : 0;
            _hzPill.Visibility = _hzCanSwitch ? Visibility.Visible : Visibility.Collapsed;
            if (_hzCanSwitch)
            {
                bool animate = (_lastHzIdx >= 0 && _lastHzIdx != hzIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_hzTrack, _hzPillTx, 2, hzIdx, animate, 298.0);
                _lastHzIdx = hzIdx;
            }

            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            SetSegText(_lblHzLow,  _hzCanSwitch && !isHigh, pri, sec);
            SetSegText(_lblHzHigh, _hzCanSwitch && isHigh,  pri, sec);

            // 亮度：仅内屏可用，支持 0–100%；拖动或防抖期间绝不覆盖 Slider.Value
            bool canBright = hasInternal && s.BrightnessPct >= 0 && s.BrightnessPct <= 100;
            _sldBright.IsEnabled = canBright;
            if (!canBright)
            {
                _txtBrightVal.Text = "--";
            }
            else if (!IsBrightnessBusy)
            {
                _suppress = true;
                _sldBright.Value   = s.BrightnessPct;
                _txtBrightVal.Text = s.BrightnessPct + "%";
                _suppress = false;
            }

            _suppress = true;
            _chkMicMute.IsChecked = s.MicMuted;
            if (s.FnLockOn.HasValue)
            {
                _chkFnLock.IsEnabled = true;
                _chkFnLock.Content   = "Fn 键锁：F1–F12 优先";
                _chkFnLock.IsChecked = s.FnLockOn.Value;
            }
            else
            {
                _chkFnLock.IsEnabled = false;
                _chkFnLock.Content   = "Fn 键锁 · 需管理员";
                _chkFnLock.IsChecked = false;
            }
            _suppress = false;

            bool audOk = s.AudioMode != NahimicAudioMode.Unavailable;
            _txtAudioCur.Text = TrayHost.FormatAudioMode(s.AudioMode);
            StyleAudBtn(_btnAudSmart, _lblAudSmart, audOk, s.AudioMode == NahimicAudioMode.Smart);
            StyleAudBtn(_btnAudComm,  _lblAudComm,  audOk, s.AudioMode == NahimicAudioMode.Communication);
            StyleAudBtn(_btnAudMusic, _lblAudMusic, audOk, s.AudioMode == NahimicAudioMode.Music);
            StyleAudBtn(_btnAudPure,  _lblAudPure,  audOk, s.AudioMode == NahimicAudioMode.PureOff);

            // 键盘背光诚实展示：独立触发按钮，不伪造 EC 读回状态
            _txtKbdHint.Text = (s.KbdBacklightLevel < 0) ? "点击发送"
                             : (s.KbdBacklightLevel == 0 ? "上次：关" : (s.KbdBacklightLevel == 1 ? "上次：低" : "上次：高"));

            int secT = s.KbdTimeoutSec;
            if (secT < 0)
            {
                _btnKbdTimeout.IsEnabled = false;
                _btnKbdTimeout.Content   = "--";
            }
            else
            {
                _btnKbdTimeout.IsEnabled = true;
                _btnKbdTimeout.Content   = (secT == 0) ? "常亮" : ((secT >= 60 && secT % 60 == 0) ? ((secT / 60) + " 分钟") : (secT + " 秒"));
            }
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

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
