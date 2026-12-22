using System;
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

        private readonly CheckBox _chkWorkday, _chkWeekend, _chkFnLock, _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkAutoStart;
        private readonly TextBlock _txtWdStart, _txtWdEnd, _txtWeStart, _txtWeEnd, _txtMeetBright;
        private readonly TextBlock _lblKbd0, _lblKbd1, _lblKbd2;
        private readonly TranslateTransform _kbdPillTx;
        private readonly Button _btnKbdTimeout;
        private readonly Slider _sldMeetBright;
        private readonly DispatcherTimer _sliderSaveTimer;
        private bool _suppress;

        public SettingsPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("SettingsPage.xaml");

            ((Button)Root.FindName("BtnBack")).Click += delegate { _win.NavigateTo(PanelPage.Home); };
            ((Button)Root.FindName("BtnExit")).Click += delegate { _host.ExitApplication(); };

            _chkWorkday     = (CheckBox)Root.FindName("ChkWorkday");
            _chkWeekend     = (CheckBox)Root.FindName("ChkWeekend");
            _txtWdStart     = (TextBlock)Root.FindName("TxtWdStart");
            _txtWdEnd       = (TextBlock)Root.FindName("TxtWdEnd");
            _txtWeStart     = (TextBlock)Root.FindName("TxtWeStart");
            _txtWeEnd       = (TextBlock)Root.FindName("TxtWeEnd");
            _kbdPillTx      = (TranslateTransform)Root.FindName("KbdPillTx");
            _lblKbd0        = (TextBlock)Root.FindName("LblKbd0");
            _lblKbd1        = (TextBlock)Root.FindName("LblKbd1");
            _lblKbd2        = (TextBlock)Root.FindName("LblKbd2");
            _btnKbdTimeout  = (Button)Root.FindName("BtnKbdTimeout");
            _chkFnLock      = (CheckBox)Root.FindName("ChkFnLock");
            _chkMeetingAuto = (CheckBox)Root.FindName("ChkMeetingAuto");
            _sldMeetBright  = (Slider)Root.FindName("SldMeetBright");
            _txtMeetBright  = (TextBlock)Root.FindName("TxtMeetBright");
            _chkLowBatLock  = (CheckBox)Root.FindName("ChkLowBatLock");
            _chkSmartAlerts = (CheckBox)Root.FindName("ChkSmartAlerts");
            _chkAutoStart   = (CheckBox)Root.FindName("ChkAutoStart");

            _chkWorkday.Checked   += delegate { if (!_suppress) { SettingsStore.SetWorkdayEnabled(true);  _host.RefreshAllAsync(false); } };
            _chkWorkday.Unchecked += delegate { if (!_suppress) { SettingsStore.SetWorkdayEnabled(false); _host.RefreshAllAsync(false); } };
            _chkWeekend.Checked   += delegate { if (!_suppress) { SettingsStore.SetWeekendEnabled(true);  _host.RefreshAllAsync(false); } };
            _chkWeekend.Unchecked += delegate { if (!_suppress) { SettingsStore.SetWeekendEnabled(false); _host.RefreshAllAsync(false); } };

            ((Button)Root.FindName("BtnWdStartMinus")).Click += delegate { AdjustHour(true,  true,  -1); };
            ((Button)Root.FindName("BtnWdStartPlus")).Click  += delegate { AdjustHour(true,  true,   1); };
            ((Button)Root.FindName("BtnWdEndMinus")).Click   += delegate { AdjustHour(true,  false, -1); };
            ((Button)Root.FindName("BtnWdEndPlus")).Click    += delegate { AdjustHour(true,  false,  1); };
            ((Button)Root.FindName("BtnWeStartMinus")).Click += delegate { AdjustHour(false, true,  -1); };
            ((Button)Root.FindName("BtnWeStartPlus")).Click  += delegate { AdjustHour(false, true,   1); };
            ((Button)Root.FindName("BtnWeEndMinus")).Click   += delegate { AdjustHour(false, false, -1); };
            ((Button)Root.FindName("BtnWeEndPlus")).Click    += delegate { AdjustHour(false, false,  1); };

            ((Button)Root.FindName("BtnKbd0")).Click += delegate { _host.SetKeyboardBacklightLevelAsync(0); };
            ((Button)Root.FindName("BtnKbd1")).Click += delegate { _host.SetKeyboardBacklightLevelAsync(1); };
            ((Button)Root.FindName("BtnKbd2")).Click += delegate { _host.SetKeyboardBacklightLevelAsync(2); };
            _btnKbdTimeout.Click += delegate { _host.CycleKeyboardTimeoutAsync(); };

            _chkFnLock.Checked   += delegate { if (!_suppress) _host.ToggleFnLockAsync(); };
            _chkFnLock.Unchecked += delegate { if (!_suppress) _host.ToggleFnLockAsync(); };

            _chkMeetingAuto.Checked   += delegate { if (!_suppress) _host.SetMeetingAutoEnabledAsync(true); };
            _chkMeetingAuto.Unchecked += delegate { if (!_suppress) _host.SetMeetingAutoEnabledAsync(false); };

            _sliderSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            _sliderSaveTimer.Tick += delegate
            {
                _sliderSaveTimer.Stop();
                SettingsStore.SetMeetingBrightness((int)_sldMeetBright.Value);
            };
            _sldMeetBright.ValueChanged += delegate
            {
                _txtMeetBright.Text = ((int)_sldMeetBright.Value) + "%";
                if (!_suppress) { _sliderSaveTimer.Stop(); _sliderSaveTimer.Start(); }
            };

            _chkLowBatLock.Checked    += delegate { if (!_suppress) SettingsStore.SetLowBatteryLockEnabled(true); };
            _chkLowBatLock.Unchecked  += delegate { if (!_suppress) SettingsStore.SetLowBatteryLockEnabled(false); };
            _chkSmartAlerts.Checked   += delegate { if (!_suppress) SettingsStore.SetSmartAlertsEnabled(true); };
            _chkSmartAlerts.Unchecked += delegate { if (!_suppress) SettingsStore.SetSmartAlertsEnabled(false); };

            _chkAutoStart.Checked   += delegate { if (!_suppress) ApplyAutoStartAsync(true); };
            _chkAutoStart.Unchecked += delegate { if (!_suppress) ApplyAutoStartAsync(false); };
        }

        private void AdjustHour(bool isWorkday, bool isStart, int delta)
        {
            int s = isWorkday ? SettingsStore.GetWorkdayStartHour() : SettingsStore.GetWeekendStartHour();
            int e = isWorkday ? SettingsStore.GetWorkdayEndHour()   : SettingsStore.GetWeekendEndHour();
            if (isStart)
            {
                s = Math.Max(0, Math.Min(e - 1, s + delta));
                if (isWorkday) SettingsStore.SetWorkdayStartHour(s);
                else           SettingsStore.SetWeekendStartHour(s);
            }
            else
            {
                e = Math.Max(s + 1, Math.Min(23, e + delta));
                if (isWorkday) SettingsStore.SetWorkdayEndHour(e);
                else           SettingsStore.SetWeekendEndHour(e);
            }
            UpdateScheduleTexts();
            _host.RefreshAllAsync(false);
        }

        private void UpdateScheduleTexts()
        {
            _txtWdStart.Text = string.Format("{0:D2}:00", SettingsStore.GetWorkdayStartHour());
            _txtWdEnd.Text   = string.Format("{0:D2}:00", SettingsStore.GetWorkdayEndHour());
            _txtWeStart.Text = string.Format("{0:D2}:00", SettingsStore.GetWeekendStartHour());
            _txtWeEnd.Text   = string.Format("{0:D2}:00", SettingsStore.GetWeekendEndHour());
        }

        private void ApplyAutoStartAsync(bool enable)
        {
            string exe = System.Reflection.Assembly.GetExecutingAssembly().Location;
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
            _suppress = true;
            _chkWorkday.IsChecked     = SettingsStore.GetWorkdayEnabled();
            _chkWeekend.IsChecked     = SettingsStore.GetWeekendEnabled();
            _chkFnLock.IsChecked      = s.FnLockOn;
            _chkMeetingAuto.IsChecked = SettingsStore.GetMeetingAutoEnabled();
            _sldMeetBright.Value      = SettingsStore.GetMeetingBrightness();
            _txtMeetBright.Text       = ((int)_sldMeetBright.Value) + "%";
            _chkLowBatLock.IsChecked  = SettingsStore.GetLowBatteryLockEnabled();
            _chkSmartAlerts.IsChecked = SettingsStore.GetSmartAlertsEnabled();
            _suppress = false;

            UpdateScheduleTexts();

            int lv = Math.Max(0, Math.Min(2, s.KbdBacklightLevel));
            _kbdPillTx.X = (148.0 / 3.0) * lv;
            Brush pri = (Brush)_win.Resources["TextPrimary"];
            Brush sec = (Brush)_win.Resources["TextSecondary"];
            _lblKbd0.Foreground = (lv == 0) ? pri : sec;
            _lblKbd1.Foreground = (lv == 1) ? pri : sec;
            _lblKbd2.Foreground = (lv == 2) ? pri : sec;

            int secT = s.KbdTimeoutSec;
            _btnKbdTimeout.Content = (secT <= 0) ? "常亮" : ((secT >= 60 && secT % 60 == 0) ? ((secT / 60) + " 分钟") : (secT + " 秒"));
        }
    }
}
