<#
.SYNOPSIS
    Full ~10-hour (595 min) next-gen LSTM training campaign for PoSumo:
      Wave 1 (65 min, -Rebuild -Resume): Grandma, Matt (1.15M -> 2.5M steps)
      Wave 2 (105 min, -Resume):         Nick, Kim (0 -> 2.5M steps)
      Wave 3 (105 min, -Resume):         Porto, Josh (0 -> 2.5M steps)
      Wave 4 (105 min, -Resume):         Sokol, Dupee (0 -> 2.5M steps)
      Wave 5 (60 min x 2, -Resume):      SpecialistTachiai, SpecialistEdgeDefense, SpecialistRecovery
      Wave 6 (45 min x 2, -Resume):      Exploiter_LungeSpammer, Exploiter_AnkleDiver, Exploiter_EdgeCamper

    Safe by default: -Deploy is OFF unless explicitly passed, so shipped
    Assets/_Project/RL_Models/*.onnx are never overwritten automatically.
#>
param(
    [switch]$Deploy,
    [switch]$SkipRebuild
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

if (Get-Process -Name Unity -ErrorAction SilentlyContinue) {
    throw "Close the Unity Editor before starting the 10-hour training campaign."
}

$campaignStart = Get-Date
Write-Host ("[{0:yyyy-MM-dd HH:mm:ss}] Starting 10-hour PoSumo next-gen training campaign (Deploy={1})" -f $campaignStart, [bool]$Deploy)

$stages = @(
    @{ Label = 'Wave 1/6: Grandma, Matt (65 min, resume + rebuild)'; Fighters = @('Grandma', 'Matt'); Minutes = 65; Rebuild = (-not $SkipRebuild); IncludeSpecialists = $false; IncludeExploiters = $false },
    @{ Label = 'Wave 2/6: Nick, Kim (105 min)'; Fighters = @('Nick', 'Kim'); Minutes = 105; Rebuild = $false; IncludeSpecialists = $false; IncludeExploiters = $false },
    @{ Label = 'Wave 3/6: Porto, Josh (105 min)'; Fighters = @('Porto', 'Josh'); Minutes = 105; Rebuild = $false; IncludeSpecialists = $false; IncludeExploiters = $false },
    @{ Label = 'Wave 4/6: Sokol, Dupee (105 min)'; Fighters = @('Sokol', 'Dupee'); Minutes = 105; Rebuild = $false; IncludeSpecialists = $false; IncludeExploiters = $false },
    @{ Label = 'Wave 5/6: Specialists x3 (60 min x 2 batches)'; Fighters = @(); Minutes = 60; Rebuild = $false; IncludeSpecialists = $true; IncludeExploiters = $false },
    @{ Label = 'Wave 6/6: Exploiters x3 (45 min x 2 batches)'; Fighters = @(); Minutes = 45; Rebuild = $false; IncludeSpecialists = $false; IncludeExploiters = $true }
)

foreach ($s in $stages) {
    Write-Host ("[{0:HH:mm:ss}] === {1} ===" -f (Get-Date), $s.Label)
    $params = @{
        Fighters       = $s.Fighters
        Minutes        = $s.Minutes
        Concurrent     = 2
        NumEnvs        = 2
        RealismPhysics = $true
        EnableWatchdog = $true
        Resume         = $true
    }
    if ($s.Rebuild) { $params.Rebuild = $true }
    if ($s.IncludeSpecialists) { $params.IncludeSpecialists = $true }
    if ($s.IncludeExploiters) { $params.IncludeExploiters = $true }
    if ($Deploy -and -not $s.IncludeSpecialists -and -not $s.IncludeExploiters) { $params.Deploy = $true }

    & (Join-Path $repoRoot 'Training/Run-NextGen.ps1') @params
    if ($LASTEXITCODE -ne 0) {
        throw "Stage failed ($($s.Label)) with exit code $LASTEXITCODE"
    }
}

$elapsed = [math]::Round(((Get-Date) - $campaignStart).TotalHours, 2)
Write-Host ("[{0:yyyy-MM-dd HH:mm:ss}] All 6 waves completed in {1} hours." -f (Get-Date), $elapsed)
