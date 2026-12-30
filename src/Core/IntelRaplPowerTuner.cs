using System;
using System.Diagnostics;
using System.Text;

namespace HwCharge
{
    internal sealed class IntelRaplReader
    {
        public const uint MSR_RAPL_POWER_UNIT = 0x606;
        public const uint MSR_PKG_POWER_LIMIT = 0x610;
        public const uint MSR_PKG_ENERGY_STATUS = 0x611;
        public const uint MSR_PKG_POWER_INFO = 0x614;
        public const uint IA32_THERM_STATUS = 0x19C;
        public const uint IA32_PACKAGE_THERM_STATUS = 0x1B1;
        public const uint MSR_TEMPERATURE_TARGET = 0x1A2;

        private readonly IRing0Bus _bus;
        private readonly int _minPowerW;
        private readonly int _maxPowerW;
        private readonly object _sampleLock = new object();

        private bool _hasPrevEnergy;
        private uint _prevEnergyRaw;
        private long _prevTimestamp;
        private double _lastPkgWatts;

        public IntelRaplReader(IRing0Bus bus, DeviceProfile profile)
        {
            _bus = bus;
            if (profile != null && profile.MinPowerW > 0 && profile.MaxPowerW >= profile.MinPowerW)
            {
                _minPowerW = profile.MinPowerW;
                _maxPowerW = profile.MaxPowerW;
            }
            else
            {
                _minPowerW = 35;
                _maxPowerW = 253;
            }
        }

        public bool IsAvailable
        {
            get { return _bus != null && _bus.IsAvailable; }
        }

        internal static double DecodePowerUnit(uint eax606)
        {
            int shift = (int)(eax606 & 0x0Fu);
            return 1.0 / (double)(1u << shift);
        }

        internal static double DecodeEnergyUnit(uint eax606)
        {
            int shift = (int)((eax606 >> 8) & 0x1Fu);
            return 1.0 / (double)(1u << shift);
        }

        internal static void DecodePkgPowerLimit(uint eax610, uint edx610, double powerUnit, out double pl1W, out double pl2W, out bool locked)
        {
            pl1W = (eax610 & 0x7FFFu) * powerUnit;
            pl2W = (edx610 & 0x7FFFu) * powerUnit;
            locked = (edx610 & 0x80000000u) != 0;
        }

        internal static void EncodePkgPowerLimit(uint origEax, uint origEdx, double powerUnit, double pl1W, double pl2W, out uint newEax, out uint newEdx)
        {
            double unit = powerUnit > 0.0 ? powerUnit : 0.125;
            double scaled1 = Math.Round(pl1W / unit);
            double scaled2 = Math.Round(pl2W / unit);
            if (scaled1 < 1.0) scaled1 = 1.0;
            if (scaled1 > 32767.0) scaled1 = 32767.0;
            if (scaled2 < 1.0) scaled2 = 1.0;
            if (scaled2 > 32767.0) scaled2 = 32767.0;

            uint rawPl1 = (uint)scaled1;
            uint rawPl2 = (uint)scaled2;

            newEax = (origEax & ~0x7FFFu) | rawPl1 | 0x18000u;
            newEdx = (origEdx & ~0x7FFFu) | rawPl2 | 0x8000u;
        }

        private bool ReadPowerUnitAndLimits(out double powerUnit, out double energyUnit, out uint eax610, out uint edx610, out double pl1W, out double pl2W, out bool locked)
        {
            powerUnit = 0.125;
            energyUnit = 1.0 / 65536.0;
            eax610 = 0;
            edx610 = 0;
            pl1W = 0.0;
            pl2W = 0.0;
            locked = false;

            if (_bus == null || !_bus.IsAvailable) return false;

            uint eax606;
            uint edx606;
            if (!_bus.Rdmsr(MSR_RAPL_POWER_UNIT, out eax606, out edx606)) return false;
            powerUnit = DecodePowerUnit(eax606);
            energyUnit = DecodeEnergyUnit(eax606);

            if (!_bus.Rdmsr(MSR_PKG_POWER_LIMIT, out eax610, out edx610)) return false;
            DecodePkgPowerLimit(eax610, edx610, powerUnit, out pl1W, out pl2W, out locked);
            return true;
        }

        private double ReadTjMax()
        {
            uint eax;
            uint edx;
            if (_bus != null && _bus.Rdmsr(MSR_TEMPERATURE_TARGET, out eax, out edx))
            {
                uint tj = (eax >> 16) & 0xFFu;
                if (tj >= 50 && tj <= 130) return (double)tj;
            }
            return 100.0;
        }

        private double ReadPkgTempC(double tjMax)
        {
            uint eax;
            uint edx;
            if (_bus != null && _bus.Rdmsr(IA32_PACKAGE_THERM_STATUS, out eax, out edx))
            {
                uint delta = (eax >> 16) & 0x7Fu;
                double pkgT = tjMax - (double)delta;
                if (pkgT > 0.0 && pkgT <= 130.0) return pkgT;
            }
            if (_bus != null && _bus.Rdmsr(IA32_THERM_STATUS, out eax, out edx))
            {
                if ((eax & 0x80000000u) != 0)
                {
                    uint delta = (eax >> 16) & 0x7Fu;
                    double coreT = tjMax - (double)delta;
                    if (coreT > 0.0 && coreT <= 130.0) return coreT;
                }
            }
            return 0.0;
        }

        private double UpdatePkgWatts(double energyUnit)
        {
            uint eax;
            uint edx;
            if (_bus == null || !_bus.Rdmsr(MSR_PKG_ENERGY_STATUS, out eax, out edx))
            {
                return _lastPkgWatts;
            }

            long now = Stopwatch.GetTimestamp();
            lock (_sampleLock)
            {
                if (_hasPrevEnergy)
                {
                    double dt = (double)(now - _prevTimestamp) / (double)Stopwatch.Frequency;
                    if (dt > 0.05)
                    {
                        uint deltaRaw = unchecked(eax - _prevEnergyRaw);
                        double watts = (deltaRaw * energyUnit) / dt;
                        if (watts >= 0.0 && watts < 1000.0)
                        {
                            _lastPkgWatts = watts;
                        }
                        _prevEnergyRaw = eax;
                        _prevTimestamp = now;
                    }
                }
                else
                {
                    _hasPrevEnergy = true;
                    _prevEnergyRaw = eax;
                    _prevTimestamp = now;
                }
                return _lastPkgWatts;
            }
        }

        public SmuLimits ReadLimits()
        {
            SmuLimits r = new SmuLimits();
            if (_bus == null || !_bus.IsAvailable)
            {
                r.Ok = false;
                r.Error = "WinRing0 驱动未就绪";
                return r;
            }

            double powerUnit;
            double energyUnit;
            uint eax610;
            uint edx610;
            double pl1W;
            double pl2W;
            bool locked;
            if (!ReadPowerUnitAndLimits(out powerUnit, out energyUnit, out eax610, out edx610, out pl1W, out pl2W, out locked))
            {
                r.Ok = false;
                r.Error = "读取 Intel RAPL MSR 失败";
                return r;
            }

            double tjMax = ReadTjMax();
            double pkgTemp = ReadPkgTempC(tjMax);
            double pkgWatts = UpdatePkgWatts(energyUnit);

            r.StapmLimit = pl1W;
            r.FastLimit = pl2W;
            r.SlowLimit = pl1W;
            r.ApuSlowLimit = pl1W;
            r.TctlTemp = tjMax;
            r.StapmValue = pkgWatts;
            r.FastValue = pkgWatts;
            r.SlowValue = pkgWatts;
            r.TctlValue = pkgTemp;
            r.Ok = true;
            if (locked)
            {
                r.Error = "BIOS 已锁定功耗墙";
            }
            return r;
        }

        public string ApplyCustom(int pl1W, int pl2W, int slowW, int tctlC, out bool ok)
        {
            ok = false;
            if (_bus == null || !_bus.IsAvailable)
            {
                return "WinRing0 驱动未就绪";
            }

            double powerUnit;
            double energyUnit;
            uint origEax;
            uint origEdx;
            double curPl1;
            double curPl2;
            bool locked;
            if (!ReadPowerUnitAndLimits(out powerUnit, out energyUnit, out origEax, out origEdx, out curPl1, out curPl2, out locked))
            {
                return "读取 Intel RAPL MSR 失败";
            }

            if (locked)
            {
                return "BIOS 已锁定功耗墙";
            }

            int clampedPl1 = pl1W;
            if (clampedPl1 < _minPowerW) clampedPl1 = _minPowerW;
            if (clampedPl1 > _maxPowerW) clampedPl1 = _maxPowerW;

            int clampedPl2 = pl2W;
            if (clampedPl2 < clampedPl1) clampedPl2 = clampedPl1;
            if (clampedPl2 < _minPowerW) clampedPl2 = _minPowerW;
            if (clampedPl2 > _maxPowerW) clampedPl2 = _maxPowerW;

            uint newEax;
            uint newEdx;
            EncodePkgPowerLimit(origEax, origEdx, powerUnit, (double)clampedPl1, (double)clampedPl2, out newEax, out newEdx);

            if (!_bus.Wrmsr(MSR_PKG_POWER_LIMIT, newEax, newEdx))
            {
                return "写入 MSR 0x610 失败";
            }

            uint rbEax;
            uint rbEdx;
            if (_bus.Rdmsr(MSR_PKG_POWER_LIMIT, out rbEax, out rbEdx))
            {
                double rbPl1;
                double rbPl2;
                bool rbLocked;
                DecodePkgPowerLimit(rbEax, rbEdx, powerUnit, out rbPl1, out rbPl2, out rbLocked);
                if (Math.Abs(rbPl1 - clampedPl1) > 2.0 || Math.Abs(rbPl2 - clampedPl2) > 2.0)
                {
                    ok = false;
                    return string.Format("固件钳制写入：回读 PL1={0:F0}W PL2={1:F0}W", rbPl1, rbPl2);
                }
                ok = true;
                return string.Format("已写入 PL1={0:F0}W PL2={1:F0}W", rbPl1, rbPl2);
            }

            ok = true;
            return string.Format("已写入 PL1={0}W PL2={1}W", clampedPl1, clampedPl2);
        }

        public string ReadSummary()
        {
            StringBuilder sb = new StringBuilder();
            if (_bus == null || !_bus.IsAvailable)
            {
                sb.AppendLine("Ring0 bus unavailable");
                return sb.ToString();
            }

            double powerUnit;
            double energyUnit;
            uint eax610;
            uint edx610;
            double pl1W;
            double pl2W;
            bool locked;
            if (!ReadPowerUnitAndLimits(out powerUnit, out energyUnit, out eax610, out edx610, out pl1W, out pl2W, out locked))
            {
                sb.AppendLine("Failed to read MSR 0x606/0x610");
                return sb.ToString();
            }

            double tjMax = ReadTjMax();
            double pkgTemp = ReadPkgTempC(tjMax);
            sb.AppendLine(string.Format("PowerUnit: {0:F4} W | EnergyUnit: {1:E2} J", powerUnit, energyUnit));
            sb.AppendLine(string.Format("PL1: {0:F1} W | PL2: {1:F1} W | Locked: {2}", pl1W, pl2W, locked));
            sb.AppendLine(string.Format("TjMax: {0:F0} C | PkgTemp: {1:F0} C", tjMax, pkgTemp));

            uint eax614;
            uint edx614;
            if (_bus.Rdmsr(MSR_PKG_POWER_INFO, out eax614, out edx614))
            {
                double tdp = (eax614 & 0x7FFFu) * powerUnit;
                double minPwr = ((eax614 >> 16) & 0x7FFFu) * powerUnit;
                double maxPwr = (edx614 & 0x7FFFu) * powerUnit;
                sb.AppendLine(string.Format("Info: TDP={0:F1} W | Min={1:F1} W | Max={2:F1} W", tdp, minPwr, maxPwr));
            }

            return sb.ToString();
        }
    }
}
