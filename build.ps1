<#
.SYNOPSIS
  Build HwCharge CLI and GUI executables using the built-in .NET Framework csc.exe.
  No Visual Studio, MSBuild, or SDK installation required.
.NOTES
  Run from the project root: .\build.ps1
  Output goes to .\bin\
#>
$ErrorActionPreference = 'Stop'

$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    Write-Error "csc.exe not found at $csc. .NET Framework 4.x (built into Windows 10/11) is required."
    exit 1
}

$srcDir  = Join-Path $PSScriptRoot 'src'
$binDir  = Join-Path $PSScriptRoot 'bin'
$toolsDir = Join-Path $PSScriptRoot 'tools'
$manifest = Join-Path $srcDir 'app.manifest'

if (-not (Test-Path $binDir)) { New-Item -ItemType Directory -Path $binDir | Out-Null }

$shared = @(
    (Join-Path $srcDir 'WmiBattery.cs'),
    (Join-Path $srcDir 'SystemIntegration.cs')
)

# --- App icon ---
# Generate a static .ico (green "70" badge, same look as the tray icon) so the
# taskbar/Alt-Tab/Explorer shows the app icon. Skipped if already present.
$appIcon = Join-Path $srcDir 'app.ico'
$iconGen = Join-Path $binDir 'IconGen.exe'
$iconGenSrc = Join-Path $toolsDir 'IconGen.cs'

if (-not (Test-Path $appIcon) -and (Test-Path $iconGenSrc)) {
    Write-Host "Generating app icon ..." -ForegroundColor Cyan
    if (-not (Test-Path $iconGen)) {
        & $csc /nologo /codepage:65001 /utf8output /optimize+ /target:exe /platform:anycpu `
            /r:System.Drawing.dll `
            /out:$iconGen `
            $iconGenSrc
        if ($LASTEXITCODE -ne 0) { Write-Error "IconGen build failed."; exit 1 }
    }
    & $iconGen $appIcon
    if ($LASTEXITCODE -ne 0) { Write-Error "Icon generation failed."; exit 1 }
    Write-Host "  -> $appIcon" -ForegroundColor Green
} elseif (-not (Test-Path $appIcon)) {
    Write-Warning "No app.ico and no IconGen.cs - building without an icon."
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

# --- GUI build (WPF + Win11 Fluent 2 Native Acrylic) ---
$wpfDir = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\WPF'
$guiSources = $shared + @(
    (Join-Path $srcDir 'HardwareControls.cs'),
    (Join-Path $srcDir 'NahimicController.cs'),
    (Join-Path $srcDir 'TrayIconRenderer.cs'),
    (Join-Path $srcDir 'FluentContextMenuWindow.cs'),
    (Join-Path $srcDir 'FluentFlyoutWindow.cs'),
    (Join-Path $srcDir 'TrayHost.cs'),
    (Join-Path $srcDir 'GuiProgram.cs')
)
$guiOut = Join-Path $binDir 'HwCharge.exe'

Write-Host "Building HwCharge.exe (WPF Fluent 2) ..." -ForegroundColor Cyan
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
    /out:$guiOut `
    @guiSources

if ($LASTEXITCODE -ne 0) { Write-Error "GUI build failed."; exit 1 }
Write-Host ("  -> {0} ({1:N0} bytes)" -f $guiOut, (Get-Item $guiOut).Length) -ForegroundColor Green

Write-Host "`nBuild complete. Run bin\HwCharge.exe as Administrator." -ForegroundColor Yellow
