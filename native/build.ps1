# Configures and builds AllyFlow.Native (Release x64) with MSVC + Ninja.
# Output: native\out\bin\AllyFlow.Native.dll, native\out\bin\allyflow-diag.exe
param(
    [ValidateSet('Release', 'Debug', 'RelWithDebInfo')][string]$Config = 'Release',
    [string]$VsPath = '',
    [switch]$Clean
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$buildDir = Join-Path $root "build\$Config"

& (Join-Path $root 'fetch-adlx.ps1')

# Locate Visual Studio (prerelease/Insiders included) with the x64 C++ toolset.
if (-not $VsPath) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $VsPath = & $vswhere -latest -prerelease -products * `
            -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    }
    if (-not $VsPath) { $VsPath = 'C:\Program Files\Microsoft Visual Studio\18\Insiders' }
}
$vcvars = Join-Path $VsPath 'VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path $vcvars)) { throw "vcvars64.bat not found under $VsPath (pass -VsPath)" }
$cmakeDir = Join-Path $VsPath 'Common7\IDE\CommonExtensions\Microsoft\CMake'
$cmake = Join-Path $cmakeDir 'CMake\bin\cmake.exe'
$ninja = Join-Path $cmakeDir 'Ninja\ninja.exe'
if (-not (Test-Path $cmake)) { $cmake = 'cmake' }
if (-not (Test-Path $ninja)) { $ninja = 'ninja' }

if ($Clean -and (Test-Path $buildDir)) { Remove-Item -Recurse -Force $buildDir }

Write-Host "VS: $VsPath"
# Import the vcvars64 environment into this PowerShell process.
$envDump = cmd /d /c "`"$vcvars`" >nul 2>nul && set"
if ($LASTEXITCODE -ne 0) { throw "vcvars64.bat failed ($LASTEXITCODE)" }
foreach ($line in $envDump) {
    $i = $line.IndexOf('=')
    if ($i -gt 0) { [Environment]::SetEnvironmentVariable($line.Substring(0, $i), $line.Substring($i + 1), 'Process') }
}

& $cmake -S $root -B $buildDir -G Ninja "-DCMAKE_BUILD_TYPE=$Config" "-DCMAKE_MAKE_PROGRAM=$ninja"
if ($LASTEXITCODE -ne 0) { throw "CMake configure failed ($LASTEXITCODE)" }
& $cmake --build $buildDir
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }

Write-Host "Built to $(Join-Path $root 'out\bin')"
