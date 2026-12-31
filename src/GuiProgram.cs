using System;
using System.Management;
using System.Reflection;
using System.Threading;
using System.Windows;

[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace HwCharge
{
    internal static class GuiProgram
    {
        private const string MutexName = @"Local\HwCharge_SingleInstance_Mutex";
        private const string ShowEventName = @"Local\HwCharge_ShowWindow_Event";
        private const string ExitEventName = @"Local\HwCharge_Exit_Event";

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0)
            {
                if (string.Equals(args[0], "--exit", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using (EventWaitHandle exitEv = EventWaitHandle.OpenExisting(ExitEventName))
                        {
                            exitEv.Set();
                        }
                    }
                    catch { }
                    return 0;
                }
                if (string.Equals(args[0], "--get", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(args[0], "--set", StringComparison.OrdinalIgnoreCase))
                {
                    return RunHeadlessCommand(args);
                }
            }

            bool startHidden = false;
            bool waitInstance = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--tray", StringComparison.OrdinalIgnoreCase))
                {
                    startHidden = true;
                }
                else if (string.Equals(args[i], "--wait-instance", StringComparison.OrdinalIgnoreCase))
                {
                    waitInstance = true;
                }
            }

            bool createdNew = false;
            Mutex mutex = null;
            int maxAttempts = waitInstance ? 50 : 1;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                mutex = new Mutex(true, MutexName, out createdNew);
                if (createdNew || attempt == maxAttempts - 1) break;
                mutex.Dispose();
                mutex = null;
                Thread.Sleep(100);
            }

            using (mutex)
            using (EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
            using (EventWaitHandle exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName))
            {
                if (!createdNew)
                {
                    if (!startHidden) showEvent.Set();
                    return 0;
                }

                try
                {
                    Application app = new Application();
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                    // 纯轻量后台宿主：--tray 启动时不创建 WPF 窗口，0 帧闪窗、0 焦点抢占！
                    using (TrayHost host = new TrayHost(startHidden, showEvent, exitEvent))
                    {
                        app.Run();
                    }
                    return 0;
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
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
