# MagicHub 跨设备架构与实施规范

> 本文档面向后续在 **魔方 M600（7735HS）** 与 **七彩虹战斧 B760M 超级黑刃 V20 + 14 代 KF + RTX 3080** 实机上实施 Phase 2 / Phase 3 的开发者与 AI Agent。  
> 当前仓库基线：`main` @ `8d5ce0d`（Phase 1 已完成，49/49 自动化回归通过；`v1.0.0` 标签锁定在 MagicBook 16 首个正式版 `d524250`）。

---

## 1. 目标设备矩阵

| 设备 | 平台与固件 | 供电与显示形态 | 核心硬件控制后端 |
| --- | --- | --- | --- |
| **荣耀 MagicBook 16（2021 锐龙版）** | `HYM-WXX` / Ryzen 7 5800H / BIOS 2.12 | 电池 + 内屏 eDP（支持外接） | HONOR ACPI-WMI (`HWMI_0`) + AMD SMU (`libryzenadj`) + Nahimic |
| **魔方 M600** | Morefine M600 / Ryzen 7 7735HS（6900HX 同平台 Rembrandt） | 无电池；常驻无头 ↔ 热插拔飞利浦 4K60（支持 DDC/CI） | AMD SMU (`libryzenadj`) + **`ITE EC-V14.6`（`0x62/0x66`）** |
| **七彩虹 B760M 主机** | `BATTLE-AX B760M-PLUS S WIFI7 V20` / BIOS `1011` / i7-14600KF / RTX 3080 | 无电池、无核显；主屏雷鸟鹤6U 85" 2025 款（HDMI 电视，通常无 DDC/CI，支持高刷切换） | Intel MSR RAPL (`0x610`) + **新唐 Nuvoton `NCT5567D/NCT5585D`（`0x0A20`）** + **NVIDIA `nvml.dll` / `nvapi64.dll`** |

---

## 2. 已完成的 Phase 1 基线（`src/Core/`）

Phase 1 已落地能力驱动（Capability-Driven / Ports & Adapters）分层，无需重做：

- `src/Core/DeviceCapabilities.cs`：`DeviceCapabilities` 枚举、`HardwareFingerprint` / `HardwareFingerprinter.Detect()`、`DeviceProfile` 及 `DeviceProfileRegistry.Match()`（已内置 `honor-magicbook16-5800h`、`morefine-m600-rembrandt`、`colorful-b760m-v20` 及三档通用兜底）。
- `src/Core/HardwareAbstractions.cs`：`IPowerTuner`、`IBatteryChargeController`、`IFanController`、`IAudioProfileController`、`IOemExtrasController` 及动态遥测样本（`ThermalZoneSample`、`FanChannelSample`、`GpuSample`）。
- `src/Core/Providers.cs`：`HardwareContext` 组合根与首批适配器（含 `WindowsPowerPlanTuner` 永不失败兜底及 `Null*` 空对象）。
- `src/Core/FanCurveEngine.cs`：纯逻辑闭环曲线引擎（`静谧 / 常规 / 性能 / 自定义`、EMA 滑动平滑、3 ℃ 非对称滞回、升降速斜率限制 `+8%/s` / `-3%/s`、95 ℃ 紧急拉满）。
- `src/Core/DdcDisplayController.cs`：纯 Win32 `dxva2.dll` 外接屏 DDC/CI 亮度探测与控制（自动过滤 RDP / 虚拟屏与不支持 DDC 的电视，句柄必释放）。
- `src/Core/SystemProbe.cs` + `HwChargeCli.exe probe-sys`：100% 只读跨机硬件探测报告（SMBIOS、Matched Profile、显示器与 DDC/CI、动态 `nvml.dll`、AMD SMU、ACPI 温区、HONOR WMI）。
- 宿主与 UI：`TrayHost`、`HomePage`、`SettingsPage`、`MonitorPage` 已接入 `EffectiveCapabilities` 动态裁剪；无电池设备不再出现托盘红圈误报，右键菜单按能力裁剪 `充电 / 音效 / 刷新率`，`SystemEvents.DisplaySettingsChanged` 支持热插拔重探测。

---

## 3. 已拍板的控制页中段「场景槽位」与兜底方案

Phase 1 中，无头无音效无独显的桌面端直接折叠了中段「亮度 + 音效」卡片，导致固定 `360 × 520` 窗口中间出现约 125 px 黑洞。**已确认采用「中段场景槽位 + 方案 A 自适应收紧窗口高度」**：

| 设备形态 | 中段场景卡（高度约 115–125 px） | 快捷磁贴行 | 窗口高度 |
| --- | --- | --- | --- |
| **MagicBook 16（笔记本）** | 内屏亮度 + Nahimic 音效（保持现状） | 麦克风 · 保持亮屏 · 刷新率 | `360 × 520` |
| **魔方 M600（无头 / 远程）** | **风扇控制卡**：顶部实时 RPM + 微缩温度→PWM 曲线图，底部 `静谧 / 常规 / 性能` 三档直切（含跟随性能模式联动/独立开关） | 麦克风 · 保持亮屏（2 等分） | `360 × 520` |
| **魔方 M600（接入飞利浦 4K60）** | **外接屏 DDC/CI 亮度 + 风扇档位**（上半区滑出亮度滑块，下半区保留风扇三档直切，与笔记本同构） | 麦克风 · 保持亮屏（2 等分；若支持多刷新率则 3 等分） | `360 × 520` |
| **B760M + RTX 3080 + 雷鸟鹤6U** | **独显 + 风扇合一卡**：上半区 RTX 3080 实时状态条（温度 · 功耗 W · 占用 % · 显存，点击直达监控页），下半区 `静谧 / 常规 / 性能` 风扇三档直切（右侧显示 CPU / 机箱 / 显卡转速摘要） | 麦克风 · 保持亮屏 · `144 Hz`（亮度不支持 DDC 时自动隐藏） | `360 × 520` |
| **纯通用 PC（无亮度/音效/独显/风扇控制）** | 无中段卡 | 麦克风 · 保持亮屏 | **方案 A：控制页自动收紧至约 `360 × 390`**，切到监控/设置再平滑回到 `360 × 520` |

### Phase 1 遗留的两处小文案收口（实施时一并处理）
1. `SettingsPage → 系统`：无电池（`!HasBattery`）时，将 `"高温或慢充时提醒"` 动态显示为 `"高温时提醒"`。
2. `MonitorPage → 供电`：无电池（`!HasBattery`）时，替换详情卡中空的 `"USB-C 供电"` 与 `"电池信息"` 标题，改为真实可用指标（如 CPU 封装功耗 / 功耗墙 STAPM 或 PL1/PL2 / 独显功耗）。

---

## 4. 魔方 M600 官方固件逆向参考（`rmb18hdf722005`）

> 样本固件为 6900HX 同平台 ROM，内嵌 64 KB **8051 架构 `ITE EC-V14.6` 固件**（版本 `V6.5.0.0.15`，`AMD FP7`，位于 ROM `0x81000`）。

### 4.1 ACPI EC 直通寄存器映射（标准端口 `0x62 / 0x66`）
反汇编 `0xD639`（读指令 `0x80`）与 `0xD657`（写指令 `0x81`），确认 ACPI EC 偏移直接映射至内部 `XRAM 0x0400 + offset`：

| EC 偏移 | 内部 XRAM | 说明 |
| --- | --- | --- |
| **`0x4A`** | `0x044A` | **手动风扇接管开关**：`0x00` = EC 原厂自动曲线；`0x01` = 软件手动 PWM（同时作用于 Fan 1 `DCR7=0x1809` 与 Fan 2 `DCR6=0x1808`） |
| **`0x4B`** | `0x044B` | **手动占空比**：`0x00–0xFF`（线性对应 `0–100%` PWM） |
| **`0x49`** | `0x0449` | 固定测试档：`0x01` 时强锁 Fan 1 = `0x99`（60%）、Fan 2 = `0x4D`（30%） |
| **`0x62`** | `0x0462` | APU 核心温度（℃，8 位无符号） |
| **`0x72`** | `0x0472` | 次级 / 主板温区温度（℃） |
| **`0x76` / `0x77`** | `0x0476..0x0477` | **实时 Fan 1 转速（RPM）**：16 位小端整数（EC 按 `2156250 / TachCount` 写入） |

### 4.2 原厂 17 阶风扇曲线（`0x0A6FE..0x0AAB6`）
`<30℃` 停转、`30℃→25%`、`40℃→28%`、`45℃→30%`、`48℃→33%`、`50℃→35%`、`55℃→40%`、`60℃→50%`、`65℃→55%`、`70℃→60%`、`75℃→64%`、`79℃→67%`、`82℃→70%`、`85℃→75%`、`87℃→80%`、`89℃→85%`、`91℃→90%`、`93℃→95%`、`95℃→100%`。  
原厂在 60 ℃ 即拉到 50% PWM，导致轻载噪感明显。

### 4.3 7735HS 实机强制安全约束
1. **写前指纹校验**：必须先只读校验以下全部条件才允许解锁 `EC[0x4A] = 0x01` 写入；任一失败则保持 `CanControl = false`（只读 + 走 SMU 温控降噪）：
   - `EC[0x62]` 与 AMD SMU `Tctl` 误差 `≤ 15 ℃`；
   - `EC[0x76..0x77]` 落在合理转速区间（`0` 或 `500–7000 RPM`）；
   - 初始读回 `EC[0x4A]` 为 `0x00` 或 `0x01`（非 `0xFF`）。
2. **退出/异常/高温必还原**：在 `Dispose`、`AppDomain.ProcessExit`、`SystemEvents.PowerModeChanged(Suspend)` 以及温度 `≥ 92 ℃` 急停时，**必须写回 `EC[0x4A] = 0x00`** 交还 EC 硬件自动控制。
3. **休眠唤醒重接管**：`Resume` 后延迟 3 秒重新确认 `EC[0x4A]` 并恢复曲线状态。
4. **SMU 功耗预设（Rembrandt）**：bounds `15–65 W` / `60–98 ℃`；`静谧 20/25/20 W, 75℃, 3600 MHz`、`常规 35/45/38 W, 85℃, 无限制`、`性能 54/65/54 W, 95℃, 无限制`。

---

## 5. 七彩虹 B760M 超级黑刃 V20 官方固件逆向参考（BIOS `1011`）

### 5.1 硬件与总线信息
- **SMBIOS**：`Colorful Technology And Development Co.,LTD` / `BATTLE-AX B760M-PLUS S WIFI7 V20`。
- **SuperIO（确认新唐 Nuvoton，非 ITE）**：
  - `SioDxeInit.efi` 初始化 **`NCT5567D_SMF`**（Setup HII 同时兼容 `NCT5585D` / `NCT6796D_SMF` 寄存器族）。
  - 配置口 `0x2E / 0x2F`，硬件监控（HWM）基址 **`0x0A20`**（Index `0x0A25` / Data `0x0A26`，Bank 选择寄存器 `0x4E`）。
  - Bank `0x0C` Reg `0x08 = 0x3F`、`0x26..0x2B = 0x02`：启用全部 **6 路 SMART FAN IV 通道**，对应 Setup 顺序：`AIO_PUMP (SYSFANOUT)`、`CHA_FAN1`、`CPU_FAN`、`CHA_FAN2/3`、`SYSFAN1`、`SYSFAN3 (SYSFANOUT6)`。
  - 同时支持软件手动 PWM 占空比覆盖与芯片原生 4 点硬件曲线（`T1..T4` / `PWM1..PWM4` / `T5` 临界温度 / `StepUp & StepDown`）。
- **无主板 WMI 接口**：DSDT 内仅有的两个 `PNP0C14`（`WFDE` / `WFTE`）均为 Intel Wi-Fi Dynamic SAR。
- **CPU 功耗墙**：Intel MSR `0x610`（Package RAPL PL1/PL2）；BIOS 内置档位参考：`Air Cooler (95/95 W)`、`Tower Air Cooler (253/253 W)`、`Water Cooler (400/450 W)`、`Split Water Cooler (Unlimited)`。
- **显卡（KF 无核显，RTX 3080 为唯一 GPU）**：
  - 直接通过 NVIDIA 官方驱动自带 **`nvml.dll`** 读取温度、热点、功耗、显存、频率与转速（免额外驱动、过 HVCI）。
  - 通过 **`nvapi64.dll`** 写入 RTX 3080 多风扇曲线（支持 0-RPM 启停，退出/异常自动还原 `Auto`）。
- **机箱混温联动**：机箱风扇通道绑定 `Max(CPU, RTX 3080)` 温度源，防止显卡满载 320 W 时因 CPU 偏凉导致风道不足。
- **冲突提示**：不要与七彩虹 `iGame Center` 的风扇/监控模块同时运行，避免抢占 SuperIO LPC 端口 `0x0A25/0x0A26`。

---

## 6. 推荐复用开源库

| 用途 | 项目 | 说明 |
| --- | --- | --- |
| SuperIO / Intel MSR / 多卡底层 | [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (`LibreHardwareMonitorLib.dll`) | 封装在 `src/Core/` 适配器内部，不向域层/UI 泄露类型；覆盖 `NCT5567D/NCT5585D/NCT6796D`、14 代 Intel MSR、NVIDIA NVML/NVAPI |
| 免 Defender 拦截、兼容 HVCI 驱动 | [namazso/PawnIO](https://github.com/namazso/PawnIO) | 替代旧版 `WinRing0x64.sys`，LHM 新版原生支持 |
| AMD SMU 调优 | [FlyGoat/RyzenAdj](https://github.com/FlyGoat/RyzenAdj) | 现有 `libryzenadj.dll` 已覆盖 Cezanne（5800H）与 Rembrandt（7735HS） |
| 曲线算法参考 | [Rem0o/FanControl.Releases](https://github.com/Rem0o/FanControl.Releases) | EMA 平滑、滞回、混温源、退出交还 BIOS Auto |
| 外接屏 DDC/CI 参考 | [emoacht/Monitorian](https://github.com/emoacht/Monitorian) | 对应 `src/Core/DdcDisplayController.cs` |

---

## 7. 严格工程约束

1. **C# 5.0 语法限定**：`build.ps1` 使用系统自带 `.NET Framework 4.x csc.exe` 编译，**禁止**使用 `?.`、`$"..."`、`nameof()`、表达式属性 `=>`、内联 `out int x`、`System.Text.Json`。
2. **界面文案规范**：`src/UI/*`、`TrayHost.cs`、`SmuTuner.cs`、`RulesEngine.cs` 的字符串字面量中禁止中文括号 `（...）`、`X与X` 及禁用旧词（`盘网`、`限充`、`起充`、`停充`、`已停充`、`离电屏幕亮度`、`电池档案`、`主频`、`不限频`、`不限`、`低电量省电`、`自动保护`）。
3. **零回归约束**：不得破坏 MagicBook 16（`HasBattery == true`）上的任何既有行为与 `verify_v2.ps1` 断言（特别是 `ExtOnly` 禁用提示、`148 × 60 × 222` 监控五页等高骨架、360 × 520 布局与 `PASS=49 FAIL=0`）。
4. **安全底线**：任何 EC / SuperIO / NVAPI 风扇接管必须在进程退出、崩溃、系统休眠时恢复自动控制；不得盲写未经只读校验的寄存器。
5. **CLI 独立性**：`HwChargeCli.exe` 保持仅依赖 `System.dll`、`System.Core.dll`、`System.Management.dll`（不引入 WPF / WinForms）。
