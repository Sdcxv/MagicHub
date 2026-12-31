#Requires -RunAsAdministrator
<#
  一键部署 HwCharge 托盘控制伴侣到 C:\Tools\HwCharge\
  - 自动清理旧版 HwChargeAdaptive 任务（避免双套程序冲突）
  - 配置拔电自动节能且不二次压暗 50% 亮度
  - 注册免 UAC 弹窗的开机自启动任务，并立即启动右下角托盘图标
  - 自动化部署可附加 -NoPause 跳过末尾等待按键
#>
param(
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'

$SrcBin     = Join-Path $PSScriptRoot 'bin'
$InstallDir = 'C:\Tools\HwCharge'
$ExePath    = Join-Path $InstallDir 'HwCharge.exe'

Write-Host "`n=== [1/4] 停止旧实例并清理冲突任务 ===" -ForegroundColor Cyan
$oldProcs = Get-Process -Name 'HwCharge' -ErrorAction SilentlyContinue
if ($oldProcs) {
    $signaled = $false
    try {
        $exitEv = [System.Threading.EventWaitHandle]::OpenExisting('Local\HwCharge_Exit_Event')
        $null = $exitEv.Set()
        $exitEv.Dispose()
        $signaled = $true
    } catch { }
    if (-not $signaled) {
        $signalExe = if (Test-Path $ExePath) { $ExePath } else { Join-Path $SrcBin 'HwCharge.exe' }
        if (Test-Path $signalExe) {
            try { Start-Process -FilePath $signalExe -ArgumentList '--exit' -Wait -WindowStyle Hidden -ErrorAction SilentlyContinue } catch { }
        }
    }
    $deadline = (Get-Date).AddSeconds(5)
    while ((Get-Date) -lt $deadline -and (Get-Process -Name 'HwCharge' -ErrorAction SilentlyContinue)) {
        Start-Sleep -Milliseconds 150
    }
    $stillRunning = Get-Process -Name 'HwCharge' -ErrorAction SilentlyContinue
    if ($stillRunning) {
        Write-Host "旧实例未在 5 秒内响应退出信号，执行强制结束" -ForegroundColor Yellow
        $stillRunning | Stop-Process -Force -ErrorAction SilentlyContinue
    } else {
        Write-Host "已优雅退出旧实例" -ForegroundColor Green
    }
}
Start-Sleep -Milliseconds 300
if (Get-ScheduledTask -TaskName 'HwChargeAdaptive' -ErrorAction SilentlyContinue) {
    Unregister-ScheduledTask -TaskName 'HwChargeAdaptive' -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "已清理旧任务: HwChargeAdaptive"
}

Write-Host "`n=== [2/4] 部署 HwCharge.exe 与 HwChargeCli.exe 到 $InstallDir ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
function Copy-WithRetry([string]$src, [string]$dst) {
    for ($r = 0; $r -lt 6; $r++) {
        try { Copy-Item $src $dst -Force -ErrorAction Stop; return }
        catch {
            if ($r -eq 5) { throw }
            Start-Sleep -Milliseconds 300
        }
    }
}
Copy-WithRetry (Join-Path $SrcBin 'HwCharge.exe')    (Join-Path $InstallDir 'HwCharge.exe')
Copy-WithRetry (Join-Path $SrcBin 'HwChargeCli.exe') (Join-Path $InstallDir 'HwChargeCli.exe')
$guiCfg = Join-Path $SrcBin 'HwCharge.exe.config'
if (Test-Path $guiCfg) { Copy-WithRetry $guiCfg (Join-Path $InstallDir 'HwCharge.exe.config') }
else { Write-Warning "未找到 bin\HwCharge.exe.config，Per-Monitor DPI 将回退默认行为" }
foreach ($nat in @('libryzenadj.dll','inpoutx64.dll','WinRing0x64.dll','WinRing0x64.sys','IntelMSR.bin','LpcIO.bin','SmbusI801.bin')) {
    $p = Join-Path $SrcBin $nat
    $dst = Join-Path $InstallDir $nat
    if (-not (Test-Path $p)) { continue }
    if ((Test-Path $dst) -and ((Get-FileHash $p -Algorithm SHA256).Hash -eq (Get-FileHash $dst -Algorithm SHA256).Hash)) {
        continue
    }
    if ($nat -eq 'WinRing0x64.sys') {
        & sc.exe stop WinRing0_1_2_0 2>$null | Out-Null
        Start-Sleep -Milliseconds 300
    }
    Copy-WithRetry $p $dst
}

Write-Host "`n=== [3/4] 恢复正常系统低电量节能阈值 (20%)，避免与性能切换互掐闪烁 ===" -ForegroundColor Cyan
if (Get-CimInstance Win32_Battery -ErrorAction SilentlyContinue) {
    powercfg /s 381b4222-f694-41f0-9685-ff5bb260df2e
    # 恢复正常的 20% 低电量节能阈值（绝不设 100%，彻底根治闪省电模式与亮度被偷压！）
    powercfg /setdcvalueindex SCHEME_CURRENT de830923-a562-41af-a086-e3a2c6bad2da e69653ca-cf7f-4f05-aa73-cb833fa90ad4 20
    powercfg /setdcvalueindex SCHEME_CURRENT de830923-a562-41af-a086-e3a2c6bad2da 13d09884-f74e-474a-a852-b6bde8ad03a8 100
    powercfg /setactive SCHEME_CURRENT
} else {
    Write-Host "无电池设备，跳过低电量节能阈值设置"
}

Write-Host "`n=== [4/4] 注册免 UAC 开机自启任务并启动托盘 ===" -ForegroundColor Cyan
$userName = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$taskXml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>HwCharge 自适应电池护电与开会省电托盘伴侣</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>$userName</UserId>
      <Delay>PT5S</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>$userName</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>false</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>$ExePath</Command>
      <Arguments>--tray</Arguments>
    </Exec>
  </Actions>
</Task>
"@
$xmlFile = Join-Path $InstallDir 'hwcharge_task.xml'
$taskXml | Set-Content -LiteralPath $xmlFile -Encoding Unicode
schtasks.exe /Create /TN 'HwCharge' /XML $xmlFile /F | Out-Null
Remove-Item -LiteralPath $xmlFile -Force -ErrorAction SilentlyContinue

Start-Process -FilePath $ExePath -ArgumentList '--tray --wait-instance'
Write-Host "`n部署完成！右下角托盘图标已启动，且已加入免 UAC 开机自启。" -ForegroundColor Green
if (-not $NoPause) { pause }
