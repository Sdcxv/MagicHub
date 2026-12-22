using System;
using System.Management;
using System.Reflection;
using System.Threading;
using System.Windows;

[assembly: AssemblyVersion("2.2.0.0")]
[assembly: AssemblyFileVersion("2.2.0.0")]

namespace HwCharge
{
    internal static class GuiProgram
    {
        private const string MutexName = @"Local\HwCharge_SingleInstance_Mutex";
        private const string ShowEventName = @"Local\HwCharge_ShowWindow_Event";

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                if (string.Equals(args[0], "--get", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(args[0], "--set", StringComparison.OrdinalIgnoreCase))
                {
                    return RunHeadlessCommand(args);
                }
            }

            bool startHidden = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--tray", StringComparison.OrdinalIgnoreCase))
                {
                    startHidden = true;
                }
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            {
                if (!createdNew)
                {
                    if (!startHidden) showEvent.Set();
                    return 0;
                }

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                // 纯轻量后台宿主：--tray 启动时不创建 WPF 窗口，0 帧闪窗、0 焦点抢占！
                using (TrayHost host = new TrayHost(startHidden, showEvent))
                {
                    app.Run();
                }
                return 0;
            }
        }

        private static int RunHeadlessCommand(string[] args)
        {
            try
            {
                if (string.Equals(args[0], "--get", StringComparison.OrdinalIgnoreCase))
                {
                    WmiBatteryClient.GetLimit();
                    return 0;
                }

                int lower, upper;
                if (args.Length == 2 && int.TryParse(args[1], out upper))
                {
                    lower = Math.Max(WmiBatteryClient.MinLower, upper - 5);
                }
                else if (args.Length == 3 && int.TryParse(args[1], out lower) && int.TryParse(args[2], out upper))
                {
                }
                else
                {
                    return 2;
                }

                string err;
                if (!WmiBatteryClient.ValidateThresholds(lower, upper, out err)) return 2;

                WmiBatteryClient.SetLimit((byte)lower, (byte)upper);
                SettingsStore.SaveLastLimit((byte)lower, (byte)upper);
                return 0;
            }
            catch (ManagementException ex)
            {
                return ex.ErrorCode == ManagementStatus.AccessDenied ? 5 : 1;
            }
            catch
            {
                return 1;
            }
        }
    }
}
