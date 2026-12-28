<#
.SYNOPSIS
    Next-gen training launcher for PoSumo: runs 1 or more fighters (plus optional
    adversarial exploiters) on the unified training env with -posumoNextGenAll,
    TensorBoard monitoring, time-boxed graceful stop, and status JSON logging.

.DESCRIPTION
    Safe by default: NEVER overwrites shipped Assets/_Project/RL_Models/*.onnx
    unless -Deploy is explicitly passed.

.EXAMPLE
    pwsh -File Training/Run-NextGen.ps1 -Fighters Grandma -Minutes 25
    pwsh -File Training/Run-NextGen.ps1 -IncludeExploiters -Minutes 45 -Concurrent 2
#>
param(
    [string[]]$Fighters = @('Matt', 'Grandma', 'Nick', 'Kim', 'Porto', 'Josh', 'Sokol', 'Dupee'),
    [switch]$IncludeExploiters,
    [switch]$IncludeSpecialists,
    [switch]$EnableWatchdog,
    [ValidateRange(1, 240)][int]$Minutes = 25,
    [ValidateRange(1, 4)][int]$Concurrent = 2,
    [ValidateRange(1, 4)][int]$NumEnvs = 2,
    [int]$BasePort = 5205,
    [int]$TensorBoardPort = 6006,
    [switch]$NoNextGenFlags,
    [switch]$RealismPhysics,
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
$statusFile = Join-Path $repoRoot 'Logs/nextgen_status.json'

if (-not (Test-Path $learnExe)) { throw "Missing mlagents-learn: $learnExe" }
if (-not (Test-Path $venvPython)) { throw "Missing venv python: $venvPython" }

# --- 0. Build target queue ------------------------------------------------------
$targets = @()
if ($Fighters) {
    foreach ($f in $Fighters) {
        if ([string]::IsNullOrWhiteSpace($f)) { continue }
        $cfg = "Training/configs/nextgen/${f}NextGen.yaml"
        if (-not (Test-Path $cfg)) { throw "Missing next-gen config: $cfg" }
        $targets += [pscustomobject]@{
            name = $f
            fighterArg = $f
            config = $cfg
            runId = "$($f.ToLowerInvariant())_nextgen01"
            isExploiter = $false
        }
    }
}
if ($IncludeExploiters) {
    $exploiters = @(
        @{ name = 'Exploiter_LungeSpammer'; fighterArg = 'Nick' },
        @{ name = 'Exploiter_AnkleDiver'; fighterArg = 'Kim' },
        @{ name = 'Exploiter_EdgeCamper'; fighterArg = 'Grandma' }
    )
    foreach ($e in $exploiters) {
        $cfg = "Training/configs/nextgen/$($e.name).yaml"
        if (Test-Path $cfg) {
            $targets += [pscustomobject]@{
                name = $e.name
                fighterArg = $e.fighterArg
                config = $cfg
                runId = "$($e.name.ToLowerInvariant())_nextgen01"
                isExploiter = $true
            }
        }
    }
}
if ($IncludeSpecialists) {
    $specialists = @(
        @{ name = 'SpecialistTachiai'; file = 'Specialist_Tachiai.yaml'; fighterArg = 'Matt' },
        @{ name = 'SpecialistEdgeDefense'; file = 'Specialist_EdgeDefense.yaml'; fighterArg = 'Kim' },
        @{ name = 'SpecialistRecovery'; file = 'Specialist_Recovery.yaml'; fighterArg = 'Grandma' }
    )
    foreach ($s in $specialists) {
        $cfg = "Training/configs/nextgen/$($s.file)"
        if (Test-Path $cfg) {
            $targets += [pscustomobject]@{
                name = $s.name
                fighterArg = $s.fighterArg
                config = $cfg
                runId = "$($s.name.ToLowerInvariant())_nextgen01"
                isExploiter = $true
            }
        }
    }
}
if ($targets.Count -eq 0) { throw 'No training targets selected.' }

# --- 1. Ensure Unity Editor is closed before building env -----------------------
if (-not (Test-Path $envExe) -or $Rebuild) {
    $editor = Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" |
        Where-Object { $_.CommandLine -match [regex]::Escape('PoSumo') -or -not $_.CommandLine }
    if ($editor) {
        throw "Unity is still running (PID $($editor.ProcessId -join ', ')). Close the Editor before building PoSumoTrainEnv."
    }
    $buildLog = Join-Path $repoRoot 'Logs/build_PoSumoTrainEnv.log'
    Write-Host "[NextGen] Building unified env: $envRel ..."
    $p = Start-Process -FilePath $unityExe -PassThru -Wait -NoNewWindow -ArgumentList @(
        '-batchmode', '-quit', '-buildTarget', 'Win64', '-projectPath', "`"$repoRoot`"",
        '-executeMethod', 'PoSumo.EditorTools.BuildTrainingEnv.BuildUnified',
        '-logFile', "`"$buildLog`"")
    $result = Select-String -Path $buildLog -Pattern 'BUILD RESULT:.*' | Select-Object -Last 1
    if (-not (Test-Path $envExe) -or ($result -and $result.Line -notmatch 'Succeeded')) {
        throw "PoSumoTrainEnv build failed (exit $($p.ExitCode)): $($result.Line) -- see $buildLog"
    }
    Write-Host "[NextGen] Built $envRel -- $($result.Line)"
} else {
    Write-Host "[NextGen] Using existing unified env: $envRel"
}

# --- 2. Start TensorBoard if not already serving Training/results ---------------
$tbOwner = Get-NetTCPConnection -State Listen -LocalPort $TensorBoardPort -ErrorAction SilentlyContinue |
    Select-Object -First 1 |
    ForEach-Object { (Get-CimInstance Win32_Process -Filter "ProcessId=$($_.OwningProcess)").CommandLine }
if ($tbOwner) {
    if ($tbOwner -notmatch 'Training[/\\]results') {
        Write-Warning "Port $TensorBoardPort is held by another process; skipping TensorBoard launch."
    } else {
        Write-Host "[NextGen] TensorBoard already serving Training/results on http://localhost:$TensorBoardPort"
    }
} else {
    Start-Process -FilePath $venvPython -WindowStyle Minimized -WorkingDirectory $repoRoot -ArgumentList @(
        '-m', 'tensorboard.main', '--logdir', 'Training/results', '--port', "$TensorBoardPort", '--reload_interval', '15') | Out-Null
    Write-Host "[NextGen] TensorBoard started at http://localhost:$TensorBoardPort"
}

# --- 3. Wave execution ----------------------------------------------------------
function EnvPlayers([string]$fighterArg) {
    @(Get-CimInstance Win32_Process -Filter "Name LIKE '%TrainEnv.exe'" |
        Where-Object { $_.CommandLine -match "posumoFighter\s+$fighterArg(\s|$)" })
}

$waves = [math]::Ceiling($targets.Count / $Concurrent)
$status = [ordered]@{
    campaign = 'nextgen01'
    startedLocal = (Get-Date).ToString('s')
    minutesEach = $Minutes
    nextGenFlags = (-not $NoNextGenFlags)
    realismPhysics = [bool]$RealismPhysics
    resume = [bool]$Resume
    deploy = [bool]$Deploy
    runs = @()
}
function Save-Status { $status | ConvertTo-Json -Depth 5 | Set-Content -Path $statusFile -Encoding utf8 }
Save-Status

Write-Host "[NextGen] Launching $($targets.Count) target(s) in $waves wave(s) ($Concurrent concurrent, $Minutes min each, $NumEnvs envs/fighter)."

for ($wave = 0; $wave -lt $waves; $wave++) {
    $batch = @($targets | Select-Object -Skip ($wave * $Concurrent) -First $Concurrent)
    $live = @()
    $port = $BasePort

    foreach ($t in $batch) {
        $runDir = Join-Path $repoRoot "Training/results/$($t.runId)"
        $ckptFile = Join-Path $runDir "$($t.name)/checkpoint.pt"
        $learnArgs = @(
            $t.config,
            "--run-id=$($t.runId)",
            '--results-dir=Training/results',
            "--env=$envRel",
            "--num-envs=$NumEnvs",
            "--base-port=$port",
            '--no-graphics'
        )
        if ($Resume -and (Test-Path $ckptFile)) {
            $learnArgs += '--resume'
        } elseif (Test-Path $runDir) {
            $learnArgs += '--force'
        }
        $learnArgs += @('--env-args', '-posumoFighter', $t.fighterArg)
        if ($t.isExploiter) {
            $learnArgs += @('-posumoBehaviorName', $t.name)
        }
        if (-not $NoNextGenFlags) {
            $learnArgs += '-posumoNextGenAll'
        }
        if ($RealismPhysics) {
            $learnArgs += '-posumoRealismPhysics'
        }

        $proc = Start-Process -FilePath $learnExe -PassThru -WorkingDirectory $repoRoot -ArgumentList $learnArgs
        Write-Host ("[{0:HH:mm:ss}] wave {1}/{2}: {3} ({4}) trainer PID {5} port {6}" -f (Get-Date), ($wave + 1), $waves, $t.name, $t.runId, $proc.Id, $port)
        $live += [pscustomobject]@{ target = $t; proc = $proc; clock = $null; launched = Get-Date; stoppedBy = $null }
        $port += 10
    }

    while ($true) {
        $pending = $false
        foreach ($r in $live) {
            if ($r.proc.HasExited) { continue }
            if (-not $r.clock) {
                if ((EnvPlayers $r.target.fighterArg).Count -ge 1) {
                    $r.clock = Get-Date
                    Write-Host ("[{0:HH:mm:ss}]   {1}: envs live, {2} min clock started" -f (Get-Date), $r.target.name, $Minutes)
                } elseif (((Get-Date) - $r.launched).TotalMinutes -gt 4) {
                    Write-Warning "$($r.target.name): no env player detected after 4 min; starting clock anyway"
                    $r.clock = Get-Date
                }
                $pending = $true
                continue
            }
            if (((Get-Date) - $r.clock).TotalMinutes -lt $Minutes) {
                $pending = $true
                continue
            }
            Write-Host ("[{0:HH:mm:ss}]   {1}: {2} min reached -- sending graceful stop" -f (Get-Date), $r.target.name, $Minutes)
            $r.stoppedBy = "stopped at ${Minutes}-min budget"
            if (-not $r.proc.CloseMainWindow()) {
                $r.proc.Kill()
                $r.stoppedBy = "killed at ${Minutes}-min budget"
            }
        }
        if (-not $pending) { break }
        Start-Sleep -Seconds 10
    }

    foreach ($r in $live) {
        if (-not $r.proc.HasExited) {
            if (-not $r.proc.WaitForExit(15000)) {
                $r.proc.Kill()
                $r.stoppedBy = "killed after wait timeout"
            }
        }
        EnvPlayers $r.target.fighterArg | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
        $finalOnnx = "Training/results/$($r.target.runId)/$($r.target.name).onnx"
        $hasFinal = Test-Path $finalOnnx
        $numbered = @(Get-ChildItem "Training/results/$($r.target.runId)/$($r.target.name)" -Filter "$($r.target.name)-*.onnx" -ErrorAction SilentlyContinue |
            Sort-Object { [int]($_.BaseName -replace '.*-', '') })
        $steps = if ($numbered) { [int]($numbered[-1].BaseName -replace '.*-', '') } else { 0 }

        if ($Deploy -and -not $r.target.isExploiter) {
            $bestOnnx = if ($hasFinal) { $finalOnnx } elseif ($numbered) { $numbered[-1].FullName } else { $null }
            if ($bestOnnx -and (Test-Path $bestOnnx)) {
                $dstOnnx = "Assets/_Project/RL_Models/$($r.target.name)_v01/$($r.target.name).onnx"
                Copy-Item -LiteralPath $bestOnnx -Destination $dstOnnx -Force
                Write-Host "[NextGen] Deployed $bestOnnx -> $dstOnnx"
            }
        }

        $status.runs += [ordered]@{
            name = $r.target.name
            runId = $r.target.runId
            exitCode = $r.proc.ExitCode
            finalOnnx = $hasFinal
            lastSteps = $steps
            minutes = if ($r.clock) { [math]::Round(((Get-Date) - $r.clock).TotalMinutes, 1) } else { 0 }
            stoppedBy = $r.stoppedBy
        }
        Save-Status
        Write-Host ("[{0:HH:mm:ss}]   {1}: finished (exit={2}, steps={3}, onnx={4})" -f (Get-Date), $r.target.name, $r.proc.ExitCode, $steps, $hasFinal)
    }
}

Write-Host "[NextGen] All waves complete. Status saved to $statusFile"
if ($EnableWatchdog) {
    $watchdogArgs = @('scripts/training_watchdog.py', '--results-dir', 'Training/results', '--suggest-pbt')
    foreach ($run in $status.runs) { $watchdogArgs += @('--run', $run.runId) }
    Write-Host "[NextGen] Running PBT Watchdog..."
    & $venvPython @watchdogArgs
}
