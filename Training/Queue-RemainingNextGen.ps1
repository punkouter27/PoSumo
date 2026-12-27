# Queues remaining next-gen LSTM training runs (6 fighters + optional 3 exploiters)
# offline using Builds/PoSumoTrainEnv/PoSumoTrainEnv.exe.
#
# IMPORTANT: Close the Unity Editor before running.
# Usage:
#   pwsh -File Training/Queue-RemainingNextGen.ps1 -MinutesPerWave 60
#   pwsh -File Training/Queue-RemainingNextGen.ps1 -MinutesPerWave 60 -IncludeExploiters -Resume

param(
    [int]$MinutesPerWave = 60,
    [switch]$IncludeExploiters,
    [switch]$Resume
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

if (Get-Process -Name Unity -ErrorAction SilentlyContinue) {
    throw "Close the Unity Editor before running next-gen training."
}

$waves = @(
    @('Nick', 'Kim'),
    @('Porto', 'Josh'),
    @('Sokol', 'Dupee')
)

foreach ($pair in $waves) {
    Write-Host "=== Next-Gen Wave: $($pair -join ', ') ($MinutesPerWave min) ===" -ForegroundColor Cyan
    $cmd = "& ./Training/Run-NextGen.ps1 -Fighters '$($pair[0])','$($pair[1])' -Minutes $MinutesPerWave"
    if ($Resume) { $cmd += " -Resume" }
    pwsh -NoProfile -Command $cmd
    if ($LASTEXITCODE -ne 0) {
        throw "Wave $($pair -join ', ') failed with exit code $LASTEXITCODE"
    }
}

if ($IncludeExploiters) {
    Write-Host "=== Next-Gen Exploiter Wave ($MinutesPerWave min) ===" -ForegroundColor Cyan
    $cmd = "& ./Training/Run-NextGen.ps1 -IncludeExploiters -Minutes $MinutesPerWave"
    if ($Resume) { $cmd += " -Resume" }
    pwsh -NoProfile -Command $cmd
}

Write-Host "All queued next-gen waves completed." -ForegroundColor Green
