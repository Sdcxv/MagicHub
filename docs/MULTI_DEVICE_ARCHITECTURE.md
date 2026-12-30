# MagicHub 跨设备架构与实施规范

> 本文档面向后续在 **魔方 M600（7735HS）** 与 **七彩虹战斧 B760M 超级黑刃 V20 + 14 代 KF + RTX 3080** 实机上实施 Phase 2 / Phase 3 的开发者与 AI Agent。  
> 当前仓库基线：`main` @ UI V6 + MSI Afterburner（56/56 自动化回归通过；`v1.0.0` 标签锁定在 MagicBook 16 首个正式版 `d524250`）。

---

## 1. 目标设备矩阵

| 设备 | 平台与固件 | 供电与显示形态 | 核心硬件控制后端 |
| --- | --- | --- | --- |
| **荣耀 MagicBook 16（2021 锐龙版）** | `HYM-WXX` / Ryzen 7 5800H / BIOS 2.12 | 电池 + 内屏 eDP（支持外接） | HONOR ACPI-WMI (`HWMI_0`) + AMD SMU (`libryzenadj`) + Nahimic |
| **魔方 M600** | Morefine M600 / Ryzen 7 7735HS（6900HX 同平台 Rembrandt） | 无电池；常驻无头 ↔ 热插拔飞利浦 4K60（支持 DDC/CI） | AMD SMU (`libryzenadj`) + **`ITE EC-V14.6`（`0x62/0x66`）** |
| **七彩虹 B760M 主机** | `BATTLE-AX B760M-PLUS S WIFI7 V20` / BIOS `1011` / i5-14600KF / RTX 3080 | 无电池、无核显；主屏雷鸟鹤6U 85" 2025 款（HDMI 电视，通常无 DDC/CI，支持高刷切换） | Intel MSR RAPL (`0x610`) + **新唐 Nuvoton `NCT5567D/NCT5585D`（`0x0A20`）** + **MSI Afterburner 双接口 / NVIDIA `nvml.dll`（风扇默认只读）** |

---

## 2. 已完成的 Phase 1 基线（`src/Core/`）

Phase 1 已落地能力驱动（Capability-Driven / Ports & Adapters）分层，无需重做：

- `src/Core/DeviceCapabilities.cs`：`DeviceCapabilities` 枚举、`HardwareFingerprint` / `HardwareFingerprinter.Detect()`、`DeviceProfile` 及 `DeviceProfileRegistry.Match()`（已内置 `honor-magicbook16-5800h`、`morefine-m600-rembrandt`、`colorful-b760m-v20` 及三档通用兜底）。
- `src/Core/HardwareAbstractions.cs`：`IPowerTuner`、`IBatteryChargeController`、`IFanController`、`IAudioProfileController`、`IOemExtrasController` 及动态遥测样本（`ThermalZoneSample`、`FanChannelSample`、`GpuSample`）。
- `src/Core/Providers.cs`：`HardwareContext` 组合根与首批适配器（含 `WindowsPowerPlanTuner` 永不失败兜底及 `Null*` 空对象）。
- `src/Core/FanCurveEngine.cs`：纯逻辑闭环曲线引擎（`静谧 / 常规 / 性能 / 自定义`、EMA 滑动平滑、3 ℃ 非对称滞回、升降速斜率限制 `+8%/s` / `-3%/s`、95 ℃ 紧急拉满）。
- `src/Core/DdcDisplayController.cs`：纯 Win32 `dxva2.dll` 外接屏 DDC/CI 亮度探测与控制（自动过滤 RDP / 虚拟屏与不支持 DDC 的电视，句柄必释放）。
- `src/Core/MsiAfterburnerClient.cs`：**MSI Afterburner 原生双接口**（只读解析 `MAHMSharedMemory` / `Global\MAHMSharedMemory` 遥测，扫描 `Profiles\*.cfg` 检测 `[Profile1..5]` 槽位，调用 `MSIAfterburner.exe -Profile1..5` 静默切换档案及打开主面板）。
- `src/Core/SystemProbe.cs` + `HwChargeCli.exe probe-sys`：100% 只读跨机硬件探测报告（SMBIOS、Matched Profile、显示器与 DDC/CI、动态 `nvml.dll`、AMD SMU、ACPI 温区、HONOR WMI）。
- 宿主与 UI：`TrayHost`、`HomePage`、`SettingsPage`、`MonitorPage` 已接入 `EffectiveCapabilities` 动态裁剪；无电池设备不再出现托盘红圈误报，右键菜单按能力裁剪 `充电 / 音效 / 刷新率`，`SystemEvents.DisplaySettingsChanged` 支持热插拔重探测。

---

## 3. UI V6 跨设备控制页布局与窗口高度

UI V6 移除了无意义的固定大黑洞与多余说明小字，按设备能力动态裁剪并在控制页采用自适应紧凑高度（切到监控/设置页时平滑恢复 `360 × 520`）：

| 设备形态 | 控制页核心视图与功能区 | 快捷磁贴行 | 窗口高度 |
| --- | --- | --- | --- |
| **MagicBook 16（笔记本）** | 单核功耗 + 内屏亮度 + Nahimic 音效（保持 `v1.0.0` 基线） | 麦克风 · 保持亮屏 · 刷新率 | `360 × 520` |
| **魔方 M600（无头 / 远程）** | 单核功耗 + 轻量 **EC 风扇卡**（档位胶囊 + 微缩温度曲线与实时点位） | 麦克风 · 保持亮屏（2 等分） | `360 × 468` |
| **魔方 M600（接入飞利浦 4K60）** | 单核功耗 + **36 px 外接屏 DDC/CI 亮度滑块** + 轻量 EC 风扇卡 | 麦克风 · 保持亮屏（支持多刷新率则 3 等分） | `360 × 512` |
| **B760M + RTX 3080 + 雷鸟鹤6U** | **双核英雄卡**（`核心功耗` 双色曲线 + 对称 `CPU` / `RTX 3080` 频率电压 + 底部 `显存 / 内存 / 主板`）+ **并排双覆盖磁贴**（`机箱风扇` / `显卡档案`） | 麦克风 · 保持亮屏 · 刷新率（无 DDC 时不显示亮度） | `360 × 520` |
| **纯通用 PC（无亮度/音效/独显/风扇控制）** | 单核负载视图（`负载 41%` 兜底，无多余占位卡） | 麦克风 · 保持亮屏 | `360 × 384` |

### UI V6 监控与设置要点
1. **监控五页等高骨架**：全设备保持 `148 × 60 × 222` 统一结构；桌面端 `散热` 将温度（含 `显卡热点`）与转速（`CPU_FAN` / `CHA_FAN1` / `RTX 3080` / `AIO_PUMP`）分栏展示，去掉无效的电池与核显占位。
2. **设置页视觉曲线与 MSI AB 档案联动**：`风扇` 页支持 `CPU | GPU | 高值` 曲线温源切换与实时坐标图；`功耗` 页支持 `PL1/PL2` 调整及按性能档位绑定 MSI Afterburner `不切 | 1..5` 档案槽位（`W · 档 N` 动态呈现）。
3. **无电池文案收口**：`SettingsPage → 系统` 显示 `"高温时提醒"`；`MonitorPage → 供电` 展示 `核心功耗` 双线、`PL1/PL2` 与 `RTX 3080` 功耗占比。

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
- **Ring0 后端回退**：`WinRing0Bus` 在缺少 `WinRing0x64.dll/.sys` 时自动组合 `InpOut64`（`\\.\inpoutx64` 端口 IO，SuperIO 风扇与温度）与 `PawnIO`（`PawnIOLib.dll` + 官方签名 `IntelMSR.bin`，RAPL/MSR 读写与封装温度）；`probe-sys` 第 8/9 节会打印当前 `Ring0` 后端，`HwChargeCli.exe probe-sys <file>` 可同时写入 UTF-8 报告文件。
- **CPU 温度来源**：无 EC 的 Intel 桌面平台优先取 MSR `0x1A2/0x1B1` 封装温度，失效时才回退 ACPI 热区；功耗仍由 Windows `Energy Meter` 与 RAPL MSR 交叉提供。
- **无主板 WMI 接口**：DSDT 内仅有的两个 `PNP0C14`（`WFDE` / `WFTE`）均为 Intel Wi-Fi Dynamic SAR。
- **CPU 功耗墙**：Intel MSR `0x610`（Package RAPL PL1/PL2）；BIOS 内置档位参考：`Air Cooler (95/95 W)`、`Tower Air Cooler (253/253 W)`、`Water Cooler (400/450 W)`、`Split Water Cooler (Unlimited)`；MagicHub 内置 `性能` 预设已对齐 `253/253/253 W`（`TuneStapmW/FastW/SlowW` 上限提升至 `400 W`）。
- **显卡（KF 无核显，RTX 3080 为唯一 GPU）与 MSI Afterburner 双接口集成**：
  - **遥测读取（`MAHMSharedMemory` 优先，`nvml.dll` 兜底）**：读取温度、热点温度、功耗、显存、核心频率、核心电压与风扇转速；无 AB 运行时自动回退到 NVIDIA 官方 `nvml.dll`。
  - **档案切换（`Profiles\*.cfg` + `-Profile1..5`）**：自动识别 MSI Afterburner 目录中实际配置的 `[Profile1..5]` 槽位，支持在控制页磁贴循环切换、在 `设置 → 功耗` 页为每个性能档位绑定 `不切 | 1..5`，并通过 `MSIAfterburner.exe -Profile{slot}` 静默应用，以及一键打开 MSI AB 主面板。
  - **权属安全边界（禁止抢写）**：**默认关闭显卡风扇写入（`AllowGpuFanWrite = false`）**，MagicHub 不直接修改 RTX 3080 电压、频率、功耗墙或风扇转速，所有显卡调优与启停曲线均交由 MSI Afterburner 管理。
- **水泵保护**：检测到 `AIO_PUMP`（`IsPumpLabel` 匹配 `PUMP`）时标记 `IsPump = true, CanControl = false`，拒绝任何占空比写入并排除出曲线引擎。
- **机箱混温联动**：机箱与 CPU 风扇曲线默认支持 `CPU | GPU | 高值`（`Max(CPU, RTX 3080)`）三种温源，防止显卡满载时因 CPU 偏凉导致风道不足。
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
2. **界面文案规范**：`src/UI/*`、`TrayHost.cs`、`SmuTuner.cs`、`RulesEngine.cs` 的字符串字面量中禁止中文括号 `（...）`、`X与X` 及禁用旧词/AI 碎碎念词（如 `盘网`、`限充`、`起充`、`停充`、`已停充`、`离电屏幕亮度`、`电池档案`、`主频`、`不限频`、`不限`、`低电量省电`、`自动保护`、`只读`、`驱动托管`、`MagicHub 控速`、`已接管通道`、`未接管通道`、`持续上限`、`台式供电`、`低温低噪`、`均衡温控`、`强力散热` 等）。
3. **零回归约束**：不得破坏 MagicBook 16（`HasBattery == true`）上的任何既有行为与 `verify_v2.ps1` 断言（特别是 `ExtOnly` 禁用提示、`148 × 60 × 222` 监控五页等高骨架、360 × 520 布局、MSI AB `MAHMSharedMemory` / `cfg` 解析、安全边界与 `PASS=56 FAIL=0`）。
4. **安全底线**：任何 EC / SuperIO / NVAPI 风扇接管必须在进程退出、崩溃、系统休眠时恢复自动控制；不得盲写未经只读校验的寄存器。
5. **CLI 独立性**：`HwChargeCli.exe` 保持仅依赖 `System.dll`、`System.Core.dll`、`System.Management.dll`（不引入 WPF / WinForms）。
