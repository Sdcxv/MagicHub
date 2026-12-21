# MagicHub

轻量级 Windows 11 原生 Fluent 2 硬件控制中心与实时监测托盘工具（面向 HONOR MagicBook 16 2021 Ryzen 7 5800H / BIOS 2.12 `HYM-WXX`，替代荣耀电脑管家）。

- 单文件原生 .NET Framework 4.x + WPF Acrylic 编译（~200 KB），零第三方运行库依赖
- 后台 EcoQoS 低能耗驻留，收起后自动回收内存，20 轮高频遥测句柄零泄漏

## 界面分层（Fluent 2 渐进式披露）
- **主面板（1 秒扫完）**：聚焦电量与充放电状态、三档性能模式（`省电 / 平衡 / 高能`）、三档充电保护（`智能 / 满充 / 护电`），以及贴近托盘点击热区的 **2×2 高频快捷开关**（麦克风、防休眠、刷新率、Nahimic）
- **监控与传感器（二级视图）**：`处理器 / 散热 / 存储 / 网络` 四域切换、60s 平滑曲线、2×2 核心指标卡与主板 BIOS 2.12 EC 9 宫格实时传感器
- **设置与外设（二级视图）**：低频外设（键盘背光三档滑块、Fn 键锁、背光自动熄灭）、开机自启、离电省电联动与 EC 自定义起停阈值

## 核心能力

### 1. 实时硬件监测与图形化面板
- **任务栏数字 + 进度条动态图标**：实时反映 CPU 占用率，低/中/高负载语义变色
- **四通道 Win11 网格波形**：`CPU` / `功耗` / `网络` / `温度` 60 秒平滑曲线（后台 2s 纯内核采样，点开即满帧）
- **3×2 全量监测矩阵**：
  - `CPU`：真实主频（`~MHz × % Processor Performance`）+ 实时占用率
  - `内存`：`GlobalMemoryStatusEx` 实时占用与容量
  - `磁盘`：`PhysicalDisk` 实时读写 MB/s + C 盘余量
  - `网络`：自动剔除虚拟隧道网卡，展示真实物理链路速率（Wi-Fi / 以太网）与实时下行/上行速度
  - `温度`：BIOS EC `GTMP (02 02)` CPU/电芯温感 + ACPI `\_TZ.TZ01` 回退
  - `双风扇`：BIOS EC `GFNS (02 08 00/01)` 左右双风扇独立 RPM
- **真实功耗与充放电反馈**：AMD 5800H 内核 `Energy Meter (RAPL_Package0_PKG)` 实时封装功耗 + BIOS `GPCI (02 05 00)` 适配器输入 + `CallNtPowerInformation` 实时充/放电功率流（`充电 +W` / `耗电 -W` / `直供 0.0W`）

### 2. 原生硬件控制（基于官方 BIOS 2.12 DSDT/SSD4 反编译实锤）
- **三档功耗模式（带氛围光带与实体滑块动效）**：`省电`（2.4GHz 静音）/ `智能 35W`（BIOS `STUB 04 0F 00`）/ `高能 50W`（BIOS `STUB 04 0F 01`）
- **EC 电池护电（`SBTT/GBTT 03 10/11`）**：工作日 `07:30–18:00` 守 `78–85%`，非工作时段自适应 `40–70%` / `60–80%`，支持临时满充 100%（6h 自动回归）与自定义区间
- **内屏独立刷新率**：`QueryDisplayConfig` 精准隔离内屏 eDP（72Hz / 144Hz），绝不污染外接显示器配置
- **Fn 键锁 (`04 06/07`) · 键盘背光亮度 (`SLIV 02 07`) · 背光超时 (`SKBT 06 11`)**
- **全麦硬静音 + F7 指示灯 (`04 0B`)**
- **Nahimic 音效 4 档免面板直切**：直调 `NahimicAPO4API.dll` COM `INSApplication`（智能 / 人声 / 音乐 / 直通）
- **演示防休眠 + S0ix 待机掉电审计**

## 构建与安装

```powershell
# 编译 bin\HwCharge.exe 与 bin\HwChargeCli.exe
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 以管理员身份部署到 C:\Tools\HwCharge 并注册免 UAC 开机自启任务
powershell -ExecutionPolicy Bypass -File .\install_tray.ps1

# 管理员下探测全部 BIOS WMI 只读寄存器
& ".\bin\HwChargeCli.exe" probe-all
```

## 致谢
初始 EC 限充 WMI 封装参考自 MIT 许可项目 [Castaman/HwCharge](https://github.com/Castaman/HwCharge)。
