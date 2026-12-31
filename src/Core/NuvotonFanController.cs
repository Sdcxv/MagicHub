using System;
using System.Collections.Generic;
using System.Text;

namespace HwCharge
{
    internal sealed class NuvotonFanController : IFanController
    {
        private const byte SIO_UNLOCK_KEY = 0x87;
        private const byte SIO_EXIT_KEY = 0xAA;
        private const byte SIO_LDN_REG = 0x07;
        private const byte SIO_CHIP_ID_MSB = 0x20;
        private const byte SIO_CHIP_ID_LSB = 0x21;
        private const byte SIO_BASE_MSB = 0x60;
        private const byte SIO_BASE_LSB = 0x61;
        private const byte SIO_HWM_LDN = 0x0B;
        private const byte HWM_BANK_SELECT_REG = 0x4E;
        private const byte HWM_INDEX_OFFSET = 5;
        private const byte HWM_DATA_OFFSET = 6;
        private const int CHANNEL_COUNT = 6;

        private static readonly ushort[] ConfigPortPairs = new ushort[] { 0x2E, 0x4E };

        internal static readonly ushort[] RpmRegs = new ushort[]
        {
            0x4C0, 0x4C2, 0x4C4, 0x4C6, 0x4C8, 0x4CA
        };

        internal static readonly ushort[] PwmCmdRegs = new ushort[]
        {
            0x109, 0x209, 0x309, 0x809, 0x909, 0xA09
        };

        internal static readonly ushort[] PwmReadRegs = new ushort[]
        {
            0x001, 0x003, 0x011, 0x013, 0x015, 0x017
        };

        internal static readonly ushort[] ModeRegs = new ushort[]
        {
            0x102, 0x202, 0x302, 0x802, 0x902, 0xA02
        };

        private static readonly string[] FallbackLabels = new string[]
        {
            "AIO_PUMP", "CPU_FAN", "CHA_FAN1", "CHA_FAN2/3", "SYSFAN1", "SYSFAN3"
        };

        private readonly IRing0Bus _bus;
        private readonly ushort _configPort;
        private readonly ushort _chipId;
        private readonly string _chipName;
        private readonly ushort _hwmBase;
        private readonly ushort _hwmIndex;
        private readonly ushort _hwmData;
        private readonly string[] _labels;
        private readonly byte[] _origModeBytes = new byte[CHANNEL_COUNT];
        private readonly bool[] _modeSaved = new bool[CHANNEL_COUNT];
        private int _lastSysTempC = -1;
        private int _lastVcoreMv = -1;
        private int _lastV33Mv = -1;
        private int _lastV3sbMv = -1;
        private int _lastVbatMv = -1;
        private int _lastVttMv = -1;
        private int _lastVasbMv = -1;

        public int LastVasbMv { get { return _lastVasbMv; } }
        public int LastSysTempC { get { return _lastSysTempC; } }
        public int LastVcoreMv { get { return _lastVcoreMv; } }
        public int LastV33Mv { get { return _lastV33Mv; } }
        public int LastV3sbMv { get { return _lastV3sbMv; } }
        public int LastVbatMv { get { return _lastVbatMv; } }
        public int LastVttMv { get { return _lastVttMv; } }
        public volatile bool ReadVoltagesEnabled = true;

        private NuvotonFanController(
            IRing0Bus bus,
            ushort configPort,
            ushort chipId,
            string chipName,
            ushort hwmBase,
            string[] labels)
        {
            _bus = bus;
            _configPort = configPort;
            _chipId = chipId;
            _chipName = chipName;
            _hwmBase = hwmBase;
            _hwmIndex = (ushort)(hwmBase + HWM_INDEX_OFFSET);
            _hwmData = (ushort)(hwmBase + HWM_DATA_OFFSET);
            _labels = labels;
        }

        public string Name { get { return "NuvotonFanController"; } }
        public int Priority { get { return 80; } }
        public bool CanRead { get { return _bus != null && _bus.IsAvailable; } }
        public bool CanControl { get { return _bus != null && _bus.IsAvailable; } }
        public ushort ChipId { get { return _chipId; } }
        public string ChipName { get { return _chipName; } }
        public ushort ConfigPort { get { return _configPort; } }
        public ushort HwmBase { get { return _hwmBase; } }

        internal static byte ComputeManualModeByte(byte origModeByte)
        {
            return (byte)(origModeByte & 0x0F);
        }

        internal static string IdentifyChip(ushort chipId)
        {
            if (chipId >= 0xC560 && chipId <= 0xC56F) return "NCT5567D";
            if (chipId >= 0xD420 && chipId <= 0xD42F) return "NCT5585D/NCT6796D";
            if (chipId >= 0xD450 && chipId <= 0xD45F) return "NCT6798D";
            if (chipId >= 0xD800 && chipId <= 0xD80F) return "NCT6799D";
            return null;
        }

        public static NuvotonFanController Probe(IRing0Bus bus, DeviceProfile profile, bool allowProbe)
        {
            if (!allowProbe || bus == null || !bus.IsAvailable) return null;

            lock (bus.SyncRoot)
            {
                for (int i = 0; i < ConfigPortPairs.Length; i++)
                {
                    ushort cfgPort = ConfigPortPairs[i];
                    ushort valPort = (ushort)(cfgPort + 1);
                    try
                    {
                        if (!EnterConfigMode(bus, cfgPort)) continue;

                        byte idHi = 0;
                        byte idLo = 0;
                        bool readOk = ReadConfigReg(bus, cfgPort, valPort, SIO_CHIP_ID_MSB, out idHi) &&
                                      ReadConfigReg(bus, cfgPort, valPort, SIO_CHIP_ID_LSB, out idLo);
                        if (!readOk)
                        {
                            ExitConfigMode(bus, cfgPort);
                            continue;
                        }

                        ushort chipId = (ushort)((idHi << 8) | idLo);
                        string chipName = IdentifyChip(chipId);
                        if (chipName == null)
                        {
                            ExitConfigMode(bus, cfgPort);
                            continue;
                        }

                        bool ldnOk = WriteConfigReg(bus, cfgPort, valPort, SIO_LDN_REG, SIO_HWM_LDN);
                        byte baseHi = 0;
                        byte baseLo = 0;
                        bool baseOk = ldnOk &&
                                      ReadConfigReg(bus, cfgPort, valPort, SIO_BASE_MSB, out baseHi) &&
                                      ReadConfigReg(bus, cfgPort, valPort, SIO_BASE_LSB, out baseLo);
                        ExitConfigMode(bus, cfgPort);

                        if (!baseOk) continue;

                        ushort hwmBase = (ushort)((baseHi << 8) | baseLo);
                        if (hwmBase < 0x0100 || hwmBase > 0xFF00) continue;

                        string[] labels = BuildChannelLabels(profile);
                        NuvotonFanController ctrl = new NuvotonFanController(bus, cfgPort, chipId, chipName, hwmBase, labels);
                        WinRing0Bus wrBus = bus as WinRing0Bus;
                        if (wrBus != null)
                        {
                            wrBus.RegisterBeforeShutdown(delegate { ctrl.RestoreAllAuto(); });
                        }
                        return ctrl;
                    }
                    catch
                    {
                        try { ExitConfigMode(bus, cfgPort); } catch { }
                    }
                }
            }

            return null;
        }

        private static string[] BuildChannelLabels(DeviceProfile profile)
        {
            string[] labels = new string[CHANNEL_COUNT];
            List<string> profileLabels = new List<string>();
            if (profile != null && profile.FanChannels != null)
            {
                for (int i = 0; i < profile.FanChannels.Count; i++)
                {
                    FanChannelSpec spec = profile.FanChannels[i];
                    if (spec == null) continue;
                    string id = spec.HwId ?? "";
                    string grp = spec.Group ?? "";
                    if (id.StartsWith("nv", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(grp, "Gpu", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (!string.IsNullOrEmpty(spec.Label))
                    {
                        profileLabels.Add(spec.Label);
                    }
                }
            }

            for (int i = 0; i < CHANNEL_COUNT; i++)
            {
                if (i < profileLabels.Count) labels[i] = profileLabels[i];
                else labels[i] = FallbackLabels[i];
            }
            return labels;
        }

        private static bool EnterConfigMode(IRing0Bus bus, ushort cfgPort)
        {
            return bus.WriteIoPortByte(cfgPort, SIO_UNLOCK_KEY) &&
                   bus.WriteIoPortByte(cfgPort, SIO_UNLOCK_KEY);
        }

        private static void ExitConfigMode(IRing0Bus bus, ushort cfgPort)
        {
            bus.WriteIoPortByte(cfgPort, SIO_EXIT_KEY);
        }

        private static bool ReadConfigReg(IRing0Bus bus, ushort cfgPort, ushort valPort, byte reg, out byte value)
        {
            value = 0;
            if (!bus.WriteIoPortByte(cfgPort, reg)) return false;
            return bus.ReadIoPortByte(valPort, out value);
        }

        private static bool WriteConfigReg(IRing0Bus bus, ushort cfgPort, ushort valPort, byte reg, byte value)
        {
            return bus.WriteIoPortByte(cfgPort, reg) &&
                   bus.WriteIoPortByte(valPort, value);
        }

        private bool SelectBank(byte bank)
        {
            return _bus.WriteIoPortByte(_hwmIndex, HWM_BANK_SELECT_REG) &&
                   _bus.WriteIoPortByte(_hwmData, bank);
        }

        private bool ReadHwmReg(ushort reg, out byte value)
        {
            value = 0;
            byte bank = (byte)((reg >> 8) & 0x0F);
            byte addr = (byte)(reg & 0xFF);
            if (!SelectBank(bank)) return false;
            if (!_bus.WriteIoPortByte(_hwmIndex, addr)) return false;
            return _bus.ReadIoPortByte(_hwmData, out value);
        }

        private bool WriteHwmReg(ushort reg, byte value)
        {
            byte bank = (byte)((reg >> 8) & 0x0F);
            byte addr = (byte)(reg & 0xFF);
            if (!SelectBank(bank)) return false;
            if (!_bus.WriteIoPortByte(_hwmIndex, addr)) return false;
            return _bus.WriteIoPortByte(_hwmData, value);
        }

        private int ReadRpm(ushort reg)
        {
            byte bank = (byte)((reg >> 8) & 0x0F);
            byte addr = (byte)(reg & 0xFF);
            byte hi;
            byte lo;
            if (!SelectBank(bank)) return -1;
            if (!_bus.WriteIoPortByte(_hwmIndex, addr)) return -1;
            if (!_bus.ReadIoPortByte(_hwmData, out hi)) return -1;
            if (!_bus.WriteIoPortByte(_hwmIndex, (byte)(addr + 1))) return -1;
            if (!_bus.ReadIoPortByte(_hwmData, out lo)) return -1;
            int raw = (hi << 8) | lo;
            if (raw == 0xFFFF || raw < 50) return 0;
            return raw;
        }

        private static int ParseChannelIndex(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            const string prefix = "lpc/nct/fan/";
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return -1;
            int idx;
            if (!int.TryParse(id.Substring(prefix.Length), out idx)) return -1;
            if (idx < 0 || idx >= CHANNEL_COUNT) return -1;
            return idx;
        }

        internal static bool IsPumpLabel(string label)
        {
            if (string.IsNullOrEmpty(label)) return false;
            return label.IndexOf("PUMP", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public List<FanChannelSample> ReadFans()
        {
            return ReadFans(ReadVoltagesEnabled);
        }

        public List<FanChannelSample> ReadFans(bool readBoardVoltages)
        {
            List<FanChannelSample> list = new List<FanChannelSample>(CHANNEL_COUNT);
            if (_bus == null || !_bus.IsAvailable) return list;

            _bus.ExecuteIsaTransaction(delegate
            {
                for (int i = 0; i < CHANNEL_COUNT; i++)
                {
                    int rpm = ReadRpm(RpmRegs[i]);
                    int dutyPct = -1;
                    byte rawPwm;
                    if (ReadHwmReg(PwmReadRegs[i], out rawPwm))
                    {
                        dutyPct = (int)Math.Round(rawPwm * 100.0 / 255.0);
                    }
                    string id = "lpc/nct/fan/" + i.ToString();
                    bool isPump = IsPumpLabel(_labels[i]);
                    FanChannelSample s = new FanChannelSample(id, _labels[i], rpm, dutyPct, !isPump);
                    s.IsPump = isPump;
                    list.Add(s);
                }
                // 白名单只读主板 SYSTIN（bank 0x00, reg 0x27，忽略悬空 AUXTIN0..4 与 115C MON2..4）
                byte rawSysT;
                if (ReadHwmReg(0x0027, out rawSysT))
                {
                    int tc = (sbyte)rawSysT;
                    if (tc >= 10 && tc <= 105) _lastSysTempC = tc;
                }
                if (readBoardVoltages)
                {
                    // 白名单只读主板电压（bank 0x04，mV = raw * scale / 100；忽略悬空 VIN0..10）
                    byte rawV;
                    if (ReadHwmReg(0x0480, out rawV)) { int mv = rawV * 8; if (mv >= 300 && mv <= 2000) _lastVcoreMv = mv; }   // CPUVC 1.216 V
                    if (ReadHwmReg(0x0483, out rawV)) { int mv = rawV * 16; if (mv >= 2500 && mv <= 4000) _lastV33Mv = mv; }   // 3VCC
                    if (ReadHwmReg(0x0487, out rawV)) { int mv = rawV * 16; if (mv >= 2500 && mv <= 4000) _lastV3sbMv = mv; }   // 3VSB
                    if (ReadHwmReg(0x0488, out rawV)) { int mv = rawV * 16; if (mv >= 2500 && mv <= 3500) _lastVbatMv = mv; }   // VBAT
                    if (ReadHwmReg(0x0489, out rawV)) { int mv = rawV * 8; if (mv >= 250 && mv <= 1000) _lastVttMv = mv; }      // VTT (HWiNFO 实测 0.496V: raw*8)
                    if (ReadHwmReg(0x0482, out rawV)) { int mv = rawV * 16; if (mv >= 2500 && mv <= 4000) _lastVasbMv = mv; }   // AVSB
                }
                return true;
            }, 150);
            return list;
        }

        public bool SetDuty(string id, int pct)
        {
            int idx = ParseChannelIndex(id);
            if (idx < 0 || _bus == null || !_bus.IsAvailable) return false;
            if (IsPumpLabel(_labels[idx])) return false;

            if (pct < 0) pct = 0;
            else if (pct > 100) pct = 100;
            byte pwm = (byte)Math.Round(pct * 255.0 / 100.0);

            return _bus.ExecuteIsaTransaction(delegate
            {
                if (!_modeSaved[idx])
                {
                    byte origMode;
                    if (!ReadHwmReg(ModeRegs[idx], out origMode)) return false;
                    // 若上次被强杀遗留了手动模式 (高 4 位为 0)，不要把手动模式存为恢复目标，回退 SmartFan IV (0x5x)
                    if ((origMode & 0xF0) == 0)
                        origMode = (byte)(0x50 | (origMode & 0x0F));
                    _origModeBytes[idx] = origMode;
                    _modeSaved[idx] = true;
                }

                byte manualMode = ComputeManualModeByte(_origModeBytes[idx]);
                if (!WriteHwmReg(ModeRegs[idx], manualMode)) return false;
                if (!WriteHwmReg(PwmCmdRegs[idx], pwm)) return false;
                return true;
            }, 200);
        }

        public bool RestoreAllAuto()
        {
            if (_bus == null || !_bus.IsAvailable) return false;

            bool allOk = true;
            bool txOk = _bus.ExecuteIsaTransaction(delegate
            {
                for (int i = 0; i < CHANNEL_COUNT; i++)
                {
                    if (!_modeSaved[i]) continue;
                    if (WriteHwmReg(ModeRegs[i], _origModeBytes[i]))
                    {
                        _modeSaved[i] = false;
                    }
                    else
                    {
                        allOk = false;
                    }
                }
                return true;
            }, 250);
            return txOk && allOk;
        }

        public string ReadChipSummary()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Format("Chip: {0} (ID=0x{1:X4}, Port=0x{2:X2}/0x{3:X2}, HWM=0x{4:X4})",
                _chipName, _chipId, _configPort, (ushort)(_configPort + 1), _hwmBase));
            if (_bus == null || !_bus.IsAvailable)
            {
                sb.AppendLine("Ring0 bus unavailable");
                return sb.ToString();
            }

            _bus.ExecuteIsaTransaction(delegate
            {
                for (int i = 0; i < CHANNEL_COUNT; i++)
                {
                    int rpm = ReadRpm(RpmRegs[i]);
                    byte pwm = 0;
                    bool pwmOk = ReadHwmReg(PwmReadRegs[i], out pwm);
                    byte mode = 0;
                    bool modeOk = ReadHwmReg(ModeRegs[i], out mode);
                    int duty = pwmOk ? (int)Math.Round(pwm * 100.0 / 255.0) : -1;
                    string modeText = modeOk ? string.Format("0x{0:X2}", mode) : "N/A";
                    sb.AppendLine(string.Format("  [{0}] {1,-10} RPM={2,4}  Duty={3,3}%  Mode={4}",
                        i, _labels[i], rpm, duty, modeText));
                }
                return true;
            }, 200);
            return sb.ToString();
        }
    }
}
