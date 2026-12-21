using System;
using System.Management;

namespace HwCharge
{
    internal static class CliProgram
    {
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length == 0 || string.Equals(args[0], "get", StringComparison.OrdinalIgnoreCase))
                {
                    return HandleGet();
                }

                if (string.Equals(args[0], "set", StringComparison.OrdinalIgnoreCase))
                {
                    return HandleSet(args);
                }

                if (string.Equals(args[0], "full", StringComparison.OrdinalIgnoreCase))
                {
                    return ApplyAndPrint(95, 100);
                }

                if (string.Equals(args[0], "probe", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(WmiBatteryClient.ProbeRaw());
                    return 0;
                }

                if (string.Equals(args[0], "probe-all", StringComparison.OrdinalIgnoreCase))
                {
                    Console.WriteLine(WmiBatteryClient.ProbeAllReadOnly());
                    return 0;
                }

                PrintUsage();
                return 2;
            }
            catch (ManagementException ex)
            {
                Console.Error.WriteLine("Error: " + WmiBatteryClient.FormatFriendlyError(ex));
                return ex.ErrorCode == ManagementStatus.AccessDenied ? 5 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Error: " + ex.Message);
                return 1;
            }
        }

        private static int HandleGet()
        {
            ChargeLimit limit = WmiBatteryClient.GetLimit();
            BatteryPowerStatus power = WmiBatteryClient.GetBatteryPowerStatus();

            if (power.Available && power.Percent >= 0)
            {
                string state = power.OnAc ? (power.IsCharging ? "AC, charging" : "AC, idle") : "Battery";
                Console.WriteLine(
                    "status={0}, mode={1}, lower={2}%, upper={3}% (battery={4}%, {5})",
                    limit.Status, limit.Mode, limit.Lower, limit.Upper, power.Percent, state);
            }
            else
            {
                Console.WriteLine(
                    "status={0}, mode={1}, lower={2}%, upper={3}%",
                    limit.Status, limit.Mode, limit.Lower, limit.Upper);
            }
            return 0;
        }

        private static int HandleSet(string[] args)
        {
            int lower;
            int upper;

            if (args.Length == 2)
            {
                if (!int.TryParse(args[1], out upper))
                {
                    Console.Error.WriteLine("Error: Invalid upper threshold '" + args[1] + "'.");
                    return 2;
                }
                lower = Math.Max(WmiBatteryClient.MinLower, upper - 5);
            }
            else if (args.Length == 3)
            {
                if (!int.TryParse(args[1], out lower) || !int.TryParse(args[2], out upper))
                {
                    Console.Error.WriteLine("Error: Invalid threshold arguments.");
                    return 2;
                }
            }
            else
            {
                PrintUsage();
                return 2;
            }

            string err;
            if (!WmiBatteryClient.ValidateThresholds(lower, upper, out err))
            {
                Console.Error.WriteLine("Error: " + err);
                return 2;
            }

            return ApplyAndPrint((byte)lower, (byte)upper);
        }

        private static int ApplyAndPrint(byte lower, byte upper)
        {
            ChargeLimit verified = WmiBatteryClient.SetLimit(lower, upper);
            Console.WriteLine(
                "Updated: mode={0}, lower={1}%, upper={2}%",
                verified.Mode, verified.Lower, verified.Upper);
            return 0;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("HwChargeCli - Minimal battery charge limiter for Huawei laptops");
            Console.WriteLine();
            Console.WriteLine("Usage (run as Administrator):");
            Console.WriteLine("  HwChargeCli.exe get                  Read current mode and thresholds");
            Console.WriteLine("  HwChargeCli.exe set <upper>          Set <upper-5>% .. <upper>% (upper 44..100; lower clamped to >= 40)");
            Console.WriteLine("  HwChargeCli.exe set <lower> <upper>  Set custom range (40 <= lower < upper <= 100)");
            Console.WriteLine("  HwChargeCli.exe full                 Set 95% .. 100%");
        }
    }
}
