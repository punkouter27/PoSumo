<#
.SYNOPSIS
    Goal-conditioned PlayerPilot training launcher for PoSumo 1P/2P human-controlled
    active-ragdoll fighters.

.DESCRIPTION
    Trains a shared 58-obs / 14-action LSTM policy (`PlayerPilot.onnx`) using the
    unified headless training env (`Builds/PoSumoTrainEnv/PoSumoTrainEnv.exe`) with
    `-posumoPlayerPilot`. Safe by default: NEVER overwrites shipped AI brains or
    `Assets/_Project/Data/Resources/PlayerPilot.onnx` unless `-Deploy` is passed.

.EXAMPLE
    # 15-minute smoke test (rebuilds PoSumoTrainEnv first):
    powershell -File Training/Run-PlayerPilot.ps1 -Minutes 15 -NumEnvs 4 -Rebuild

    # Full 10-hour run (resuming or fresh):
    powershell -File Training/Run-PlayerPilot.ps1 -Minutes 600 -NumEnvs 4 -RunId playerpilot_10h

    # Deploy finished model into Assets/_Project/Data/Resources/PlayerPilot.onnx:
    powershell -File Training/Run-PlayerPilot.ps1 -Minutes 600 -Resume -Deploy
#>
param(
    [ValidateRange(1, 1440)][int]$Minutes = 15,
    [ValidateRange(1, 8)][int]$NumEnvs = 4,
    [string]$RunId = 'playerpilot_smoke01',
    [string]$Config = 'Training/configs/nextgen/PlayerPilot.yaml',
    [int]$BasePort = 5260,
    [int]$TensorBoardPort = 6006,
    [switch]$Rebuild,
    [switch]$Resume,
    [switch]$Deploy
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

$learnExe = Join-Path $repoRoot 'Training/venv/Scripts/mlagents-learn.exe'
$venvPython = Join-Path $repoRoot 'Training/venv/Scripts/python.exe'
$versionFile = Join-Path $repoRoot 'ProjectSettings/ProjectVersion.txt'
$unityVersion = (Select-String -Path $versionFile -Pattern '^m_EditorVersion:\s*(\S+)' | Select-Object -First 1).Matches[0].Groups[1].Value
$unityExe = "C:/Program Files/Unity/Hub/Editor/$unityVersion/Editor/Unity.exe"
$envExe = Join-Path $repoRoot 'Builds/PoSumoTrainEnv/PoSumoTrainEnv.exe'
$envRel = 'Builds/PoSumoTrainEnv/PoSumoTrainEnv.exe'
$logDir = Join-Path $repoRoot 'Logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$statusFile = Join-Path $logDir "playerpilot_${RunId}_status.json"
$trainerLog = Join-Path $logDir "playerpilot_${RunId}.log"

if (-not (Test-Path $learnExe)) { throw "Missing mlagents-learn: $learnExe" }
if (-not (Test-Path $Config)) { throw "Missing config: $Config" }

# --- 1. Ensure Unity Editor is closed before building env -----------------------
if (-not (Test-Path $envExe) -or $Rebuild) {
    $editor = Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" |
        Where-Object { $_.CommandLine -match [regex]::Escape('PoSumo') -or -not $_.CommandLine }
    if ($editor) {
        throw "Unity is still running (PID $($editor.ProcessId -join ', ')). Close the Editor before building PoSumoTrainEnv."
    }
    $buildLog = Join-Path $logDir 'build_PoSumoTrainEnv.log'
    Write-Host "[PlayerPilot] Building unified training env: $envRel ..."
    $p = Start-Process -FilePath $unityExe -PassThru -Wait -NoNewWindow -ArgumentList @(
        '-batchmode', '-quit', '-buildTarget', 'Win64', '-projectPath', "`"$repoRoot`"",
        '-executeMethod', 'PoSumo.EditorTools.BuildTrainingEnv.BuildUnified',
        '-logFile', "`"$buildLog`"")
    $result = Select-String -Path $buildLog -Pattern 'BUILD RESULT:.*' | Select-Object -Last 1
    if (-not (Test-Path $envExe) -or ($result -and $result.Line -notmatch 'Succeeded')) {
        throw "PoSumoTrainEnv build failed (exit $($p.ExitCode)): $($result.Line) -- see $buildLog"
    }
    Write-Host "[PlayerPilot] Built $envRel -- $($result.Line)"
} else {
    Write-Host "[PlayerPilot] Using existing training env: $envRel"
}

# --- 2. Start TensorBoard if port is free ---------------------------------------
$tbOwner = Get-NetTCPConnection -State Listen -LocalPort $TensorBoardPort -ErrorAction SilentlyContinue |
    Select-Object -First 1
if (-not $tbOwner) {
    Start-Process -FilePath $venvPython -WindowStyle Minimized -WorkingDirectory $repoRoot -ArgumentList @(
        '-m', 'tensorboard.main', '--logdir', 'Training/results', '--port', "$TensorBoardPort", '--reload_interval', '15') | Out-Null
    Write-Host "[PlayerPilot] TensorBoard started at http://localhost:$TensorBoardPort"
} else {
    Write-Host "[PlayerPilot] TensorBoard port $TensorBoardPort already active."
}

# --- 3. Launch ML-Agents trainer ------------------------------------------------
function PilotEnvPlayers {
    @(Get-CimInstance Win32_Process -Filter "Name LIKE '%TrainEnv.exe'" |
        Where-Object { $_.CommandLine -match '-posumoPlayerPilot' })
}

$runDir = Join-Path $repoRoot "Training/results/$RunId"
$ckptFile = Join-Path $runDir 'PlayerPilot/checkpoint.pt'
$learnArgs = @(
    $Config,
    "--run-id=$RunId",
    '--results-dir=Training/results',
    "--env=$envRel",
    "--num-envs=$NumEnvs",
    "--base-port=$BasePort",
    '--no-graphics'
)
if ($Resume -and (Test-Path $ckptFile)) {
    $learnArgs += '--resume'
} elseif (Test-Path $runDir) {
    $learnArgs += '--force'
}
$learnArgs += @('--env-args', '-posumoPlayerPilot')

Write-Host "[PlayerPilot] Launching $RunId ($Minutes min, $NumEnvs envs, port $BasePort) ..."
Write-Host "[PlayerPilot] Log: $trainerLog"
$proc = Start-Process -FilePath $learnExe -PassThru -WorkingDirectory $repoRoot `
    -RedirectStandardOutput $trainerLog -RedirectStandardError "${trainerLog}.err" `
    -ArgumentList $learnArgs

$launched = Get-Date
$clock = $null
$stoppedBy = 'completed'

while (-not $proc.HasExited) {
    if (-not $clock) {
        if ((PilotEnvPlayers).Count -ge 1) {
            $clock = Get-Date
            Write-Host ("[{0:HH:mm:ss}] Envs live ({1} running); {2}-min timer started." -f $clock, (PilotEnvPlayers).Count, $Minutes)
        } elseif (((Get-Date) - $launched).TotalMinutes -gt 4) {
            Write-Warning "No env player detected after 4 min; starting timer anyway."
            $clock = Get-Date
        }
    } elseif (((Get-Date) - $clock).TotalMinutes -ge $Minutes) {
        Write-Host ("[{0:HH:mm:ss}] {1}-min budget reached -- stopping trainer cleanly." -f (Get-Date), $Minutes)
        $stoppedBy = "stopped at ${Minutes}-min budget"
        # Send CTRL_C / graceful close if possible, then wait before fallback Kill.
        try {
            $null = $proc.CloseMainWindow()
        } catch {}
        if (-not $proc.WaitForExit(12000)) {
            $proc.Kill()
            $stoppedBy = "stopped (forced) at ${Minutes}-min budget"
        }
        break
    }
    Start-Sleep -Seconds 10
}

if (-not $proc.HasExited) { $proc.WaitForExit(15000) | Out-Null }
PilotEnvPlayers | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }

# --- 4. Summarize checkpoints, metrics & optional deploy ------------------------
$finalOnnx = Join-Path $runDir 'PlayerPilot.onnx'
$numbered = @(Get-ChildItem (Join-Path $runDir 'PlayerPilot') -Filter 'PlayerPilot-*.onnx' -ErrorAction SilentlyContinue |
    Sort-Object { [int]($_.BaseName -replace '.*-', '') })
$bestOnnx = if (Test-Path $finalOnnx) { $finalOnnx } elseif ($numbered) { $numbered[-1].FullName } else { $null }
$lastSteps = if ($numbered) { [int]($numbered[-1].BaseName -replace '.*-', '') } else { 0 }

$summaryLines = @()
if (Test-Path $trainerLog) {
    $summaryLines = @(Select-String -Path $trainerLog -Pattern 'Step:|Mean Reward:' | Select-Object -Last 8 | ForEach-Object { $_.Line.Trim() })
}

if ($Deploy -and $bestOnnx -and (Test-Path $bestOnnx)) {
    $dstOnnx = Join-Path $repoRoot 'Assets/_Project/Data/Resources/PlayerPilot.onnx'
    Copy-Item -LiteralPath $bestOnnx -Destination $dstOnnx -Force
    Write-Host "[PlayerPilot] Deployed $bestOnnx -> $dstOnnx"
}

$elapsedMin = if ($clock) { [math]::Round(((Get-Date) - $clock).TotalMinutes, 2) } else { 0 }
$status = [ordered]@{
    runId = $RunId
    config = $Config
    minutesBudget = $Minutes
    elapsedMinutes = $elapsedMin
    numEnvs = $NumEnvs
    exitCode = $proc.ExitCode
    lastCheckpointSteps = $lastSteps
    bestOnnx = $bestOnnx
    deployed = ([bool]$Deploy -and $null -ne $bestOnnx)
    stoppedBy = $stoppedBy
    tailMetrics = $summaryLines
}
$status | ConvertTo-Json -Depth 5 | Set-Content -Path $statusFile -Encoding utf8

Write-Host "[PlayerPilot] Finished ($stoppedBy, elapsed=${elapsedMin}m, lastCkptSteps=$lastSteps, onnx=$bestOnnx)"
foreach ($l in $summaryLines) { Write-Host "  $l" }
