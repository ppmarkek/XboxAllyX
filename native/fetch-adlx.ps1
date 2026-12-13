# Fetches the pinned AMD ADLX SDK into native\third_party\ADLX (shallow clone).
param([string]$Tag = 'v2.0')
$ErrorActionPreference = 'Stop'

$dest = Join-Path $PSScriptRoot 'third_party\ADLX'
$marker = Join-Path $dest '.allyflow-tag'

if ((Test-Path $marker) -and ((Get-Content $marker -Raw).Trim() -eq $Tag)) {
    Write-Host "ADLX $Tag already present at $dest"
    return
}
if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null

git -c advice.detachedHead=false clone --quiet --depth 1 --branch $Tag https://github.com/GPUOpen-LibrariesAndSDKs/ADLX.git $dest
if ($LASTEXITCODE -ne 0) { throw "git clone failed ($LASTEXITCODE)" }
Set-Content -Path $marker -Value $Tag -NoNewline
Write-Host "ADLX $Tag fetched to $dest"
