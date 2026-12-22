using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace HwCharge
{
    internal sealed class SettingsPageController
    {
        private readonly TrayHost _host;
        private readonly PanelWindow _win;
        public readonly Grid Root;

        private readonly CheckBox _chkMeetingAuto, _chkLowBatLock, _chkSmartAlerts, _chkAutoStart;
        private readonly Grid _meetBrightRow;
        private readonly TextBlock _txtMeetBright, _txtPrivStatus, _txtVersion;
        private readonly Slider _sldMeetBright;
        private readonly Button _btnElevate;
        private readonly DispatcherTimer _sliderSaveTimer;
        private bool _suppress;
        private bool _meetDragging;

        public SettingsPageController(TrayHost host, PanelWindow win)
        {
            _host = host;
            _win = win;
            Root = XamlLoader.LoadResource<Grid>("SettingsPage.xaml");

            ((Button)Root.FindName("BtnBack")).Click += delegate { _win.NavigateTo(PanelPage.Home); };
            ((Button)Root.FindName("BtnExit")).Click += delegate { _host.ExitApplication(); };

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
                    UpdateMeetingBrightEnabled(true);
                }
            };
            _chkMeetingAuto.Unchecked += delegate
            {
                if (!_suppress)
                {
                    _host.SetMeetingAutoEnabledAsync(false);
                    UpdateMeetingBrightEnabled(false);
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
            _txtPrivStatus.Text = elevated ? "已以管理员身份运行" : "标准权限，部分硬件控制受限";
            _btnElevate.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;
        }

        public bool IsMeetBrightBusy
        {
            get { return _meetDragging || _sldMeetBright.IsMouseCaptureWithin || _sliderSaveTimer.IsEnabled; }
        }

        private void UpdateMeetingBrightEnabled(bool enabled)
        {
            _sldMeetBright.IsEnabled = enabled;
            _meetBrightRow.Opacity = enabled ? 1.0 : 0.45;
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
                _host.ShowNotice("已取消管理员提权重启", false);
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
            bool meetOn = SettingsStore.GetMeetingAutoEnabled();
            _suppress = true;
            _chkMeetingAuto.IsChecked = meetOn;
            if (!IsMeetBrightBusy)
            {
                _sldMeetBright.Value = SettingsStore.GetMeetingBrightness();
                _txtMeetBright.Text  = ((int)_sldMeetBright.Value) + "%";
            }
            _chkLowBatLock.IsChecked  = SettingsStore.GetLowBatteryLockEnabled();
            _chkSmartAlerts.IsChecked = SettingsStore.GetSmartAlertsEnabled();
            _suppress = false;

            UpdateMeetingBrightEnabled(meetOn);
        }
    }
}
