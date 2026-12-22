using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class SettingsPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly Button _btnKbdTimeout;
        private readonly CheckBox _chkFnLock;
        private readonly Grid _audTrack;
        private readonly Border _audPill;
        private readonly TranslateTransform _audPillTx;
        private readonly Button _btnAudSmart, _btnAudComm, _btnAudMusic, _btnAudPure;
        private readonly TextBlock _lblAudSmart, _lblAudComm, _lblAudMusic, _lblAudPure;

        private readonly CheckBox _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkAutoStart;
        private readonly Grid _meetBrightRow;
        private readonly TextBlock _txtMeetBright, _txtPrivStatus, _txtVersion;
        private readonly Slider _sldMeetBright;
        private readonly Button _btnElevate;
        private readonly DispatcherTimer _sliderSaveTimer;

        private bool _suppress;
        private bool _meetDragging;
        private int _lastAudIdx = -1;

        public SettingsPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("SettingsPage.xaml");

            ((Button)Root.FindName("BtnExit")).Click += delegate { _host.ExitApplication(); };

            // 外设卡
            ((Button)Root.FindName("BtnKbd0")).Click += delegate { _host.SetKeyboardBacklightLevelAsync(0); };
            ((Button)Root.FindName("BtnKbd1")).Click += delegate { _host.SetKeyboardBacklightLevelAsync(1); };
            ((Button)Root.FindName("BtnKbd2")).Click += delegate { _host.SetKeyboardBacklightLevelAsync(2); };

            _btnKbdTimeout = (Button)Root.FindName("BtnKbdTimeout");
            _btnKbdTimeout.Click += delegate { _host.CycleKeyboardTimeoutAsync(); };

            _chkFnLock = (CheckBox)Root.FindName("ChkFnLock");
            _chkFnLock.Checked   += delegate { if (!_suppress) _host.SetFnLockAsync(true); };
            _chkFnLock.Unchecked += delegate { if (!_suppress) _host.SetFnLockAsync(false); };

            _audTrack    = (Grid)Root.FindName("AudTrack");
            _audPill     = (Border)Root.FindName("AudPill");
            _audPillTx   = (TranslateTransform)Root.FindName("AudPillTx");
            _btnAudSmart = (Button)Root.FindName("BtnAudSmart");
            _btnAudComm  = (Button)Root.FindName("BtnAudComm");
            _btnAudMusic = (Button)Root.FindName("BtnAudMusic");
            _btnAudPure  = (Button)Root.FindName("BtnAudPure");
            _lblAudSmart = (TextBlock)Root.FindName("LblAudSmart");
            _lblAudComm  = (TextBlock)Root.FindName("LblAudComm");
            _lblAudMusic = (TextBlock)Root.FindName("LblAudMusic");
            _lblAudPure  = (TextBlock)Root.FindName("LblAudPure");

            _audTrack.SizeChanged += delegate
            {
                if (_lastAudIdx >= 0) PanelWindow.MoveSegmentedPill(_audTrack, _audPillTx, 4, _lastAudIdx, false, 182.0);
            };
            _btnAudSmart.Click += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Smart); };
            _btnAudComm.Click  += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Communication); };
            _btnAudMusic.Click += delegate { _host.SetAudioModeAsync(NahimicAudioMode.Music); };
            _btnAudPure.Click  += delegate { _host.SetAudioModeAsync(NahimicAudioMode.PureOff); };

            // 自动保护卡
            _chkMeetingAuto = (CheckBox)Root.FindName("ChkMeetingAuto");
            _meetBrightRow  = (Grid)Root.FindName("MeetBrightRow");
            _sldMeetBright  = (Slider)Root.FindName("SldMeetBright");
            _txtMeetBright  = (TextBlock)Root.FindName("TxtMeetBright");
            _chkLowBatLock  = (CheckBox)Root.FindName("ChkLowBatLock");
            _chkSmartAlerts = (CheckBox)Root.FindName("ChkSmartAlerts");
            _chkAutoStart   = (CheckBox)Root.FindName("ChkAutoStart");
            _txtPrivStatus  = (TextBlock)Root.FindName("TxtPrivStatus");
            _btnElevate     = (Button)Root.FindName("BtnElevate");
            _txtVersion     = (TextBlock)Root.FindName("TxtVersion");

            _txtVersion.Text = SettingsStore.GetAppVersionText();

            _chkMeetingAuto.Checked += delegate
            {
                if (!_suppress)
                {
                    _host.SetMeetingAutoEnabledAsync(true);
                    _meetBrightRow.Visibility = Visibility.Visible;
                }
            };
            _chkMeetingAuto.Unchecked += delegate
            {
                if (!_suppress)
                {
                    _host.SetMeetingAutoEnabledAsync(false);
                    _meetBrightRow.Visibility = Visibility.Collapsed;
                }
            };

            _sliderSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _sliderSaveTimer.Tick += delegate
            {
                _sliderSaveTimer.Stop();
                SettingsStore.SetMeetingBrightness((int)_sldMeetBright.Value);
            };
            _sldMeetBright.PreviewMouseLeftButtonDown += delegate { _meetDragging = true; };
            _sldMeetBright.PreviewMouseLeftButtonUp   += delegate { _meetDragging = false; };
            _sldMeetBright.LostMouseCapture           += delegate { _meetDragging = false; };
            _sldMeetBright.ValueChanged += delegate
            {
                _txtMeetBright.Text = ((int)_sldMeetBright.Value) + "%";
                if (!_suppress) { _sliderSaveTimer.Stop(); _sliderSaveTimer.Start(); }
            };

            _chkLowBatLock.Checked += delegate
            {
                if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(true); _host.ReevaluateRulesNow(); }
            };
            _chkLowBatLock.Unchecked += delegate
            {
                if (!_suppress) { SettingsStore.SetLowBatteryLockEnabled(false); _host.ReevaluateRulesNow(); }
            };
            _chkSmartAlerts.Checked += delegate
            {
                if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(true); _host.ReevaluateRulesNow(); }
            };
            _chkSmartAlerts.Unchecked += delegate
            {
                if (!_suppress) { SettingsStore.SetSmartAlertsEnabled(false); _host.ReevaluateRulesNow(); }
            };

            _chkAutoStart.Checked   += delegate { if (!_suppress) ApplyAutoStartAsync(true); };
            _chkAutoStart.Unchecked += delegate { if (!_suppress) ApplyAutoStartAsync(false); };

            _btnElevate.Click += delegate { RestartAsAdministrator(); };

            bool elevated = WmiBatteryClient.IsElevated();
            _txtPrivStatus.Text    = elevated ? "已开启" : "未开启";
            _btnElevate.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;
        }

        public bool IsMeetBrightBusy
        {
            get { return _meetDragging || _sldMeetBright.IsMouseCaptureWithin || _sliderSaveTimer.IsEnabled; }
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

        private void ApplyAutoStartAsync(bool enable)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            Task.Run(delegate
            {
                try
                {
                    TaskSchedulerHelper.SetAutoStart(enable, exe);
                    _host.ShowNotice(enable ? "已开启开机自启动" : "已关闭开机自启动", false);
                }
                catch (Exception ex)
                {
                    _host.ShowNotice(ex.Message, true);
                    OnNavigatedTo();
                }
            });
        }

        public void OnNavigatedTo()
        {
            Task.Run(delegate
            {
                bool enabled = false;
                try { enabled = TaskSchedulerHelper.IsAutoStartEnabled(); } catch { }
                _win.Dispatcher.BeginInvoke((Action)delegate
                {
                    _suppress = true;
                    _chkAutoStart.IsChecked = enabled;
                    _suppress = false;
                });
            });
        }

        public void Render(HubState s)
        {
            // 背光熄灭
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

            // 音效 4 段
            bool audOk = s.AudioMode != NahimicAudioMode.Unavailable;
            _btnAudSmart.IsEnabled = audOk;
            _btnAudComm.IsEnabled  = audOk;
            _btnAudMusic.IsEnabled = audOk;
            _btnAudPure.IsEnabled  = audOk;
            _audPill.Visibility    = audOk ? Visibility.Visible : Visibility.Collapsed;

            int audIdx = (s.AudioMode == NahimicAudioMode.Communication) ? 1
                       : (s.AudioMode == NahimicAudioMode.Music)         ? 2
                       : (s.AudioMode == NahimicAudioMode.PureOff)       ? 3 : 0;
            if (audOk)
            {
                bool anim = (_lastAudIdx >= 0 && _lastAudIdx != audIdx && _win.IsVisible && PanelWindow.AnimationsAllowed);
                PanelWindow.MoveSegmentedPill(_audTrack, _audPillTx, 4, audIdx, anim, 182.0);
                _lastAudIdx = audIdx;
            }
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            SetSegText(_lblAudSmart, audOk && audIdx == 0, pri, sec);
            SetSegText(_lblAudComm,  audOk && audIdx == 1, pri, sec);
            SetSegText(_lblAudMusic, audOk && audIdx == 2, pri, sec);
            SetSegText(_lblAudPure,  audOk && audIdx == 3, pri, sec);

            // 开关与滑块
            bool meetOn = SettingsStore.GetMeetingAutoEnabled();
            _suppress = true;
            _chkFnLock.IsEnabled = s.FnLockOn.HasValue;
            _chkFnLock.IsChecked = s.FnLockOn.HasValue && s.FnLockOn.Value;

            _chkMeetingAuto.IsChecked = meetOn;
            if (!IsMeetBrightBusy)
            {
                _sldMeetBright.Value = SettingsStore.GetMeetingBrightness();
                _txtMeetBright.Text  = ((int)_sldMeetBright.Value) + "%";
            }
            _chkLowBatLock.IsChecked  = SettingsStore.GetLowBatteryLockEnabled();
            _chkSmartAlerts.IsChecked = SettingsStore.GetSmartAlertsEnabled();
            _suppress = false;

            _meetBrightRow.Visibility = meetOn ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void SetSegText(TextBlock tb, bool active, Brush activeBrush, Brush idleBrush)
        {
            tb.Foreground = active ? activeBrush : idleBrush;
            tb.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
