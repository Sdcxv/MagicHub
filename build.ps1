<#
.SYNOPSIS
  Build HwCharge CLI and MagicHub v3 GUI executables using built-in .NET Framework csc.exe.
  No Visual Studio, MSBuild, or SDK installation required.
#>
$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    Write-Error "csc.exe not found at $csc. .NET Framework 4.x (built into Windows 10/11) is required."
    exit 1
}

$srcDir   = Join-Path $PSScriptRoot 'src'
$binDir   = Join-Path $PSScriptRoot 'bin'
$toolsDir = Join-Path $PSScriptRoot 'tools'
$manifest = Join-Path $srcDir 'app.manifest'

if (-not (Test-Path $binDir)) { New-Item -ItemType Directory -Path $binDir | Out-Null }

$shared = @(
    (Join-Path $srcDir 'WmiBattery.cs'),
    (Join-Path $srcDir 'SmuTuner.cs'),
    (Join-Path $srcDir 'SystemIntegration.cs'),
    (Join-Path $srcDir 'Core\DeviceCapabilities.cs'),
    (Join-Path $srcDir 'Core\HardwareAbstractions.cs'),
    (Join-Path $srcDir 'Core\FanCurveEngine.cs'),
    (Join-Path $srcDir 'Core\DdcDisplayController.cs'),
    (Join-Path $srcDir 'Core\Ring0Bus.cs'),
    (Join-Path $srcDir 'Core\MorefineEcFanController.cs'),
    (Join-Path $srcDir 'Core\NuvotonFanController.cs'),
    (Join-Path $srcDir 'Core\IntelRaplPowerTuner.cs'),
    (Join-Path $srcDir 'Core\NvidiaGpuProvider.cs'),
    (Join-Path $srcDir 'Core\MsiAfterburnerClient.cs'),
    (Join-Path $srcDir 'Core\DiskSmartProvider.cs'),
    (Join-Path $srcDir 'Core\UsageTracker.cs'),
    (Join-Path $srcDir 'Core\SystemProbe.cs')
)

$appIcon    = Join-Path $srcDir 'app.ico'
$iconGen    = Join-Path $binDir 'IconGen.exe'
$iconGenSrc = Join-Path $toolsDir 'IconGen.cs'

if (-not (Test-Path $appIcon) -and (Test-Path $iconGenSrc)) {
    Write-Host "Generating app icon ..." -ForegroundColor Cyan
    if (-not (Test-Path $iconGen)) {
        & $csc /nologo /codepage:65001 /utf8output /optimize+ /target:exe /platform:anycpu `
            /r:System.Drawing.dll /out:$iconGen $iconGenSrc
        if ($LASTEXITCODE -ne 0) { Write-Error "IconGen build failed."; exit 1 }
    }
    & $iconGen $appIcon
    if ($LASTEXITCODE -ne 0) { Write-Error "Icon generation failed."; exit 1 }
}

$iconArgs = @()
if (Test-Path $appIcon) { $iconArgs = @('/win32icon:' + $appIcon) }

# --- CLI build ---
$cliSources = $shared + @((Join-Path $srcDir 'CliProgram.cs'))
$cliOut = Join-Path $binDir 'HwChargeCli.exe'

Write-Host "Building HwChargeCli.exe ..." -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /utf8output /optimize+ /target:exe /platform:anycpu `
    /r:System.Management.dll `
    /win32manifest:$manifest `
    @iconArgs `
    /out:$cliOut `
    @cliSources

if ($LASTEXITCODE -ne 0) { Write-Error "CLI build failed."; exit 1 }
Write-Host ("  -> {0} ({1:N0} bytes)" -f $cliOut, (Get-Item $cliOut).Length) -ForegroundColor Green

# --- GUI build (MagicHub v4 — 三页正交架构，独立 XAML 资源嵌入) ---
$wpfDir = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\WPF'
$guiSources = $shared + @(
    (Join-Path $srcDir 'HardwareControls.cs'),
    (Join-Path $srcDir 'NahimicController.cs'),
    (Join-Path $srcDir 'Core\FanCurveService.cs'),
    (Join-Path $srcDir 'Core\Providers.cs'),
    (Join-Path $srcDir 'TrayIconRenderer.cs'),
    (Join-Path $srcDir 'FluentContextMenuWindow.cs'),
    (Join-Path $srcDir 'Model\HubState.cs'),
    (Join-Path $srcDir 'Model\RulesEngine.cs'),
    (Join-Path $srcDir 'Model\AdaptiveChargeEngine.cs'),
    (Join-Path $srcDir 'UI\FluentAnim.cs'),
    (Join-Path $srcDir 'UI\Controls\Charts.cs'),
    (Join-Path $srcDir 'UI\Shell\TaskbarAnchorHelper.cs'),
    (Join-Path $srcDir 'UI\Shell\PanelWindow.cs'),
    (Join-Path $srcDir 'UI\Pages\HomePage.cs'),
    (Join-Path $srcDir 'UI\Pages\MonitorPage.cs'),
    (Join-Path $srcDir 'UI\Pages\SettingsPage.cs'),
    (Join-Path $srcDir 'TrayHost.cs'),
    (Join-Path $srcDir 'GuiProgram.cs')
)

$xamlResources = @(
    ("/resource:" + (Join-Path $srcDir 'UI\Theme\Tokens.xaml') + ",Tokens.xaml"),
    ("/resource:" + (Join-Path $srcDir 'UI\Shell\PanelWindow.xaml') + ",PanelWindow.xaml"),
    ("/resource:" + (Join-Path $srcDir 'UI\Pages\HomePage.xaml') + ",HomePage.xaml"),
    ("/resource:" + (Join-Path $srcDir 'UI\Pages\MonitorPage.xaml') + ",MonitorPage.xaml"),
    ("/resource:" + (Join-Path $srcDir 'UI\Pages\SettingsPage.xaml') + ",SettingsPage.xaml")
)

$guiOut = Join-Path $binDir 'HwCharge.exe'

Write-Host "Building HwCharge.exe (MagicHub v2.2 WPF Fluent 2) ..." -ForegroundColor Cyan
& $csc /nologo /codepage:65001 /utf8output /optimize+ /target:winexe /platform:anycpu `
    /r:System.Management.dll `
    /r:System.Windows.Forms.dll `
    /r:System.Drawing.dll `
    /r:System.Xaml.dll `
    ("/r:" + (Join-Path $wpfDir 'PresentationCore.dll')) `
    ("/r:" + (Join-Path $wpfDir 'PresentationFramework.dll')) `
    ("/r:" + (Join-Path $wpfDir 'WindowsBase.dll')) `
    /win32manifest:$manifest `
    @iconArgs `
    @xamlResources `
    /out:$guiOut `
    @guiSources

if ($LASTEXITCODE -ne 0) { Write-Error "GUI build failed."; exit 1 }
Write-Host ("  -> {0} ({1:N0} bytes)" -f $guiOut, (Get-Item $guiOut).Length) -ForegroundColor Green

# WPF per-monitor DPI opt-in config (must sit next to HwCharge.exe as HwCharge.exe.config)
$guiCfg = Join-Path $srcDir 'HwCharge.exe.config'
if (Test-Path $guiCfg) {
    Copy-Item $guiCfg (Join-Path $binDir 'HwCharge.exe.config') -Force
    Write-Host "  -> HwCharge.exe.config" -ForegroundColor Green
} else {
    Write-Warning "Missing src/HwCharge.exe.config (WPF Per-Monitor DPI support will be disabled)."
}

# Copy optional native helper modules from native/ into bin/ if present
$nativeDir = Join-Path $PSScriptRoot 'native'
if (Test-Path $nativeDir) {
    Copy-Item (Join-Path $nativeDir '*') $binDir -Force
}
if (-not (Test-Path (Join-Path $binDir 'WinRing0x64.dll')) -and -not (Test-Path (Join-Path $binDir 'IntelMSR.bin'))) {
    Write-Host "  [Note] Neither WinRing0x64 nor native/IntelMSR.bin found. Intel desktop RAPL requires PawnIO + IntelMSR.bin in native/." -ForegroundColor Yellow
}
if (-not (Test-Path (Join-Path $binDir 'WinRing0x64.dll')) -and -not (Test-Path (Join-Path $binDir 'LpcIO.bin'))) {
    Write-Host "  [Note] native/LpcIO.bin not found (optional for B760M pure-PawnIO SuperIO fans)." -ForegroundColor Yellow
}
Write-Host "`nBuild complete. Run bin\HwCharge.exe as Administrator." -ForegroundColor Yellow
