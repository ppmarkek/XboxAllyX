<#
.SYNOPSIS
    Downloads the pinned PresentMon console application and verifies its SHA256.

.DESCRIPTION
    The exe is placed in tools\presentmon\ next to this script. That folder is gitignored.
    The build copies it to the output folder (tools\presentmon\) when it exists.
    Source: https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.1
    The hash is the GitHub release asset digest for PresentMon-2.6.1-x64.exe.
#>
[CmdletBinding()]
param(
    [string]$Destination,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
if (-not $Destination) {
    # $PSScriptRoot is not available in param defaults on Windows PowerShell 5.1.
    $scriptDir = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
    $Destination = Join-Path $scriptDir 'presentmon'
}

$Version  = '2.6.1'
$FileName = "PresentMon-$Version-x64.exe"
$Url      = "https://github.com/GameTechDev/PresentMon/releases/download/v$Version/$FileName"
$Sha256   = '809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a'

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$target = Join-Path $Destination $FileName

function Test-Hash([string]$Path) {
    (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant() -eq $Sha256
}

if ((Test-Path -LiteralPath $target) -and -not $Force) {
    if (Test-Hash $target) {
        Write-Host "PresentMon $Version already present: $target"
        return $target
    }
    Write-Warning "Existing $FileName has a wrong hash; downloading again."
}

$tmp = "$target.download"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Write-Host "Downloading $Url"
Invoke-WebRequest -Uri $Url -OutFile $tmp -UseBasicParsing

if (-not (Test-Hash $tmp)) {
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $tmp).Hash.ToLowerInvariant()
    Remove-Item -LiteralPath $tmp -Force
    throw "SHA256 mismatch for $FileName. Expected $Sha256, got $actual."
}

Move-Item -LiteralPath $tmp -Destination $target -Force
Write-Host "PresentMon $Version saved to $target (SHA256 OK)"
return $target
