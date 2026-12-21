# Changelog

所有开发迭代记录均在此归档；待打磨定型并经确认后发布 `v1.0.0` 初始正式版。

## [Unreleased] - 2026-12-21

### v0.6-rc1 — 动效升级、全量硬件监测与功耗修正
- **新增 3×2 全量监测矩阵**：补齐磁盘实时读写/C盘余量（`PhysicalDisk` + `DriveInfo`）与真实物理网络速率/上下行（自动过滤 `FlClash`、`Tailscale`、`Wintun`、`vEthernet` 等虚拟网卡）。
- **彻底修正功耗监测逻辑**：接入 AMD 5800H 内核 `Energy Meter (RAPL_Package0_PKG)` 实时封装功耗、BIOS `GPCI (02 05 00)` 实时适配器功耗及 `CallNtPowerInformation` 电池净流，清晰区分 `充电 +W`、`耗电 -W`、`直供 0.0W` 与 CPU 封装功耗；后台 2s 同步采集 CPU / 功耗 / 网络 / 温度四通道历史。
- **顶部模式氛围与实体滑块动效**：省电（翠绿）/ 智能 35W（强调蓝）/ 高能 50W（暖橙）顶部 2px 光带 + 氛围渐变 + 实体滑动胶囊 + 进度条平滑动画 + 充电呼吸脉冲 + 按压微缩反馈。
- **数字 + 图形化实时 CPU 托盘图标**：上半区锐利两位 CPU%，下半区连续比例语义色进度条。
- **新增 BIOS 键盘背光亮度控制**：接入反编译 DSDT 发现的 `SLIV (02 07)` 三档背光亮度（关/低/高）。
- **清理所有冗余提示文案**，全面对齐 Win11 原生极简硬件术语。

### v0.5 — Win11 Fluent 2 原生风格重构
- 回归 100% Windows 11 原生设计语言（任务管理器网格波形 + `Win+A` 快速设置 3×2 磁贴布局），按视线扫描 → 供电护电 → 人体工学落点分层。
- 修复高频 WMI 无权限重试句柄泄漏（20 轮采样句柄增量降至 `0`）。

### v0.4 — BIOS 2.12 ACPI 官方表反编译与原生接口接入
- 导出并反编译本机官方 BIOS 2.12 `DSDT` / `SSD4`，确认 `UMAF==1` 官方 STAPM 35W/50W 功耗表。
- 接入 BIOS 原生高能模式 `GTUB/STUB (04 0E/04 0F)`、双风扇转速 `GFNS (02 08 00/01)` 与多点 EC 温度 `GTMP (02 02)`。

### v0.3 — 省电闪烁与 Nahimic 直切修复
- 修复 `ESBATTTHRESHOLD=100` 与 `PowerSetActiveOverlayScheme` 导致的系统省电模式高频闪烁（`UserModePowerService Event 51` 归零）。
- 修复 Nahimic COM 调用（改用 `OpenDefaultApplication` → `INSApplication.SetProfile` + `kSet_RenderState`），实现 4 档免面板直切。

### v0.2 — Fluent 2 WPF 架构与内核级硬件控制
- 从 WinForms 迁移至懒加载 WPF Acrylic 窗口 + `powrprof.dll` / `QueryDisplayConfig` / Core Audio 原生 API，工作集内存降至 ~0.6 MB。

### v0.1 — HYM-WXX EC 电池护电适配
- 适配荣耀 MagicBook 16 Legacy BIOS `03 10/11`（`SBTT`/`GBTT`）与 `(0,0)→(0,100)` 满充复位，实现工作日/非工作时段自适应护电。
