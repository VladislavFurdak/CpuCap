<#
.SYNOPSIS
    Builds CPU Cap: a self-contained app (.NET 10, win-x64) and its installer (Inno Setup).

.EXAMPLE
    .\build.ps1                  # app + self-test + installer in dist\
.EXAMPLE
    .\build.ps1 -SkipInstaller   # only the app in build\app\
#>
[CmdletBinding()]
param(
    [switch]$SkipInstaller,
    [switch]$SkipTests,
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\CpuCap\CpuCap.csproj'
$appOut = Join-Path $root 'build\app'
$assets = Join-Path $root 'assets'

function Find-Iscc {
    $candidates = @()
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) { $candidates += $command.Source }
    foreach ($key in @(
            'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
            'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
            'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1')) {
        $location = (Get-ItemProperty $key -ErrorAction SilentlyContinue).InstallLocation
        if ($location) { $candidates += (Join-Path $location 'ISCC.exe') }
    }
    $candidates += "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    $candidates += "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    $candidates += "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) { return $candidate }
    }
    throw 'Inno Setup 6 (ISCC.exe) not found. Install it: winget install JRSoftware.InnoSetup'
}

$version = (Select-Xml -Path $project -XPath '//Version' | Select-Object -First 1).Node.InnerText
Write-Host "CPU Cap $version" -ForegroundColor Cyan

# 1. The icon and the installer images are drawn by the app itself (--export-assets).
if (-not (Test-Path (Join-Path $assets 'cpucap.ico'))) {
    Write-Host '==> Generating icons' -ForegroundColor Cyan
    dotnet build $project -c Debug -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'The build for generating icons failed' }
    & (Join-Path $root 'src\CpuCap\bin\Debug\net10.0-windows\CpuCap.exe') --export-assets $assets | Out-Host
}

# 2. Publish: self-contained, so .NET doesn't have to be installed on the target machine.
Write-Host '==> dotnet publish' -ForegroundColor Cyan
if (Test-Path $appOut) { Remove-Item $appOut -Recurse -Force }
dotnet publish $project -c Release -r $Runtime --self-contained true -o $appOut -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# 3. Self-test of the cap detection logic.
if (-not $SkipTests) {
    Write-Host '==> Self-test' -ForegroundColor Cyan
    & (Join-Path $appOut 'CpuCap.exe') --selftest | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'The self-test failed' }
}

# 4. Installer.
if (-not $SkipInstaller) {
    Write-Host '==> Inno Setup' -ForegroundColor Cyan
    $iscc = Find-Iscc
    # An antivirus scanning the fresh setup file can make Inno Setup fail with
    # "EndUpdateResource failed (110)"; a retry a few seconds later usually works.
    foreach ($attempt in 1..3) {
        & $iscc /Qp "/DAppVersion=$version" "/DAppSource=$appOut" (Join-Path $root 'installer\CpuCap.iss')
        if ($LASTEXITCODE -eq 0) { break }
        if ($attempt -lt 3) { Write-Host "Inno Setup failed, retrying ($attempt of 3)" -ForegroundColor Yellow; Start-Sleep -Seconds 5 }
    }
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed' }
    $setup = Join-Path $root "dist\CpuCap-Setup-$version.exe"
    $sizeMb = [math]::Round((Get-Item $setup).Length / 1MB, 1)
    Write-Host "Done: $setup ($sizeMb MB)" -ForegroundColor Green
}
