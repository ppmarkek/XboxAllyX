<#
.SYNOPSIS
    Builds Ally Flow end to end in Release x64: native ADLX DLL, PresentMon download, .NET solution, tests.

.DESCRIPTION
    1. native\build.ps1            -> native\out\bin\AllyFlow.Native.dll, allyflow-diag.exe (needs VS C++ x64 tools)
    2. fetch-presentmon.ps1        -> src\AllyFlow.Metrics\tools\presentmon\PresentMon-2.6.1-x64.exe (SHA256 checked)
    3. dotnet build AllyFlow.slnx  -c Release (the app project is x64)
    4. dotnet test  AllyFlow.slnx  -c Release (skip with -SkipTests)
    App output: src\AllyFlow.App\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\AllyFlow.App.exe
#>
[CmdletBinding()]
param(
    [switch]$SkipNative,
    [switch]$SkipPresentMon,
    [switch]$SkipTests,
    [string]$VsPath = ''
)

$ErrorActionPreference = 'Stop'
$root = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }

# Prefer a per-user .NET install if present (matches global.json SDK).
$userDotnet = Join-Path $env:USERPROFILE '.dotnet'
if (Test-Path (Join-Path $userDotnet 'dotnet.exe')) {
    $env:PATH = "$userDotnet;$env:PATH"
    $env:DOTNET_ROOT = $userDotnet
}

function Step([string]$name) { Write-Host "`n=== $name ===" -ForegroundColor Cyan }

if (-not $SkipNative) {
    Step 'Native (AllyFlow.Native.dll, allyflow-diag.exe)'
    # Child process: native\build.ps1 imports the vcvars64 environment (it sets Platform=x64, which would
    # break 'dotnet build' of the solution in this process).
    $nativeArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'native\build.ps1'), '-Config', 'Release')
    if ($VsPath) { $nativeArgs += @('-VsPath', $VsPath) }
    & powershell.exe @nativeArgs
    if ($LASTEXITCODE -ne 0) { throw "native build failed ($LASTEXITCODE)" }
}

if (-not $SkipPresentMon) {
    Step 'PresentMon'
    & (Join-Path $root 'src\AllyFlow.Metrics\tools\fetch-presentmon.ps1') | Out-Null
}

Step 'dotnet build (Release x64)'
# The solution maps AllyFlow.App to x64 (see AllyFlow.slnx); libraries and tests are AnyCPU and run as x64.
& dotnet build (Join-Path $root 'AllyFlow.slnx') -c Release
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

if (-not $SkipTests) {
    Step 'dotnet test (Release)'
    & dotnet test (Join-Path $root 'AllyFlow.slnx') -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed ($LASTEXITCODE)" }
}

$app = Join-Path $root 'src\AllyFlow.App\bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\AllyFlow.App.exe'
Step 'Done'
Write-Host "App: $app"
