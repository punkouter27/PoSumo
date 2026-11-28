# Trains PoSumo on a Google Cloud CPU VM instead of this laptop: one Spot c2d-highcpu-8 per run, running a Linux build
# of the training env headless. The VM deletes itself when mlagents-learn ends.
#   .\cloud-train.ps1 start -Config Training/configs/MattUnique01.yaml -RunId matt_unique01c -EnvName MattEnv `
#       [-NumEnvs 4] [-InitializeFrom <run>] [-Resume] [-Minutes 60] [-EnvArgs '-posumoFighter','Matt'] [-Hours 24] [-NoWait]
#       Same knobs as Training/Start-Training.ps1. Trains the PUSHED commit of Training/ (commit and push it first),
#       with the Linux env build Builds/<EnvName>-linux (built here in batch mode when missing or -Rebuild; needs the
#       editor closed, a Unity sign-in and the Linux Build Support module). Preflight runs here and stamps the run.
#       Then waits: every 5 min the run folder is copied into Training/results/<RunId> and TensorBoard serves it on
#       6006 (ELO is the judge, .claude/rules/training.md). Ctrl+C stops only the waiting; the VM carries on.
#   .\cloud-train.ps1 status | logs <job> | pull [<job>] | stop <job>
# The ONNX is NOT promoted into Assets/_Project/RL_Models: judge the run on its ELO curve first, then promote it as usual.
# Settings: cloud/cloud.json (project and bucket shared with the other Po repos, jobs under <bucket>/posumo/). Setup and
# costs: cloud/README.md.
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Position = 0)][ValidateSet('start', 'status', 'logs', 'pull', 'stop')][string]$Command = 'status',
    [Parameter(Position = 1)][string]$Job,
    [string]$Config,
    [string]$RunId,
    [string]$EnvName,
    [ValidateRange(1, 16)][int]$NumEnvs = 4,
    [string]$InitializeFrom,
    [switch]$Resume,
    [string[]]$EnvArgs = @(),
    [double]$Minutes = 0,
    [double]$Hours = 24,
    [switch]$NoWait,
    [switch]$Keep,
    [switch]$Rebuild,
    [switch]$AllowSuperseded,
    [int]$TensorBoardPort = 6006
)
$ErrorActionPreference = 'Stop'
$Root = $PSScriptRoot
$Results = Join-Path $Root 'Training/results'
$Python = Join-Path $Root 'Training/venv/Scripts/python.exe'
$UnityExe = 'C:/Program Files/Unity/Hub/Editor/6000.6.9f1/Editor/Unity.exe'
$Cfg = Get-Content (Join-Path $Root 'cloud/cloud.json') -Raw | ConvertFrom-Json
$Base = "gs://$($Cfg.bucket)/$($Cfg.prefix)"
$Jobs = "$Base/jobs"
$Gcloud = (Get-Command gcloud -ErrorAction SilentlyContinue)?.Source
if (-not $Gcloud) { $Gcloud = Join-Path $env:LOCALAPPDATA 'Google/Cloud SDK/google-cloud-sdk/bin/gcloud.cmd' }
if (-not (Test-Path $Gcloud)) { throw 'Google Cloud CLI not found: winget install Google.CloudSDK, then gcloud auth login (cloud/README.md)' }

function Invoke-GCloud {
    # gcloud with the project; returns stdout lines, leaves stderr in $script:GErr and the exit code in $script:GExit
    $out = & $Gcloud @args "--project=$($Cfg.project)" 2>&1
    $script:GExit = $LASTEXITCODE
    $script:GErr = ($out | Where-Object { $_ -is [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" }) -join "`n"
    $out | Where-Object { $_ -isnot [System.Management.Automation.ErrorRecord] } | ForEach-Object { "$_" }
}
function Assert-GCloud([string]$what) { if ($script:GExit) { throw "$what failed:`n$script:GErr" } }
function Read-Json([string]$url) {
    $t = Invoke-GCloud storage cat $url
    if ($script:GExit -or -not $t) { return $null }
    ($t -join "`n") | ConvertFrom-Json
}
function Get-Vms {
    $t = Invoke-GCloud compute instances list '--filter=labels.po-repo=posumo' '--format=json'
    if ($script:GExit) { return @() }
    @(($t -join "`n") | ConvertFrom-Json)
}
function Get-JobState($name, $vms) {
    # job.json (what was started) + status.json (what the VM last reported) + whether its VM still exists
    $j = Read-Json "$Jobs/$name/job.json"
    if (-not $j) { return $null }
    $s = Read-Json "$Jobs/$name/status.json"
    $state = $s ? $s.state : 'starting'
    $alive = [bool]($vms | Where-Object { $_.name -eq $j.vm })
    $ended = $state -match '^(finished|failed|interrupted|stopped)'
    $start = [datetimeoffset]$j.started # offsets, not [datetime]: "...Z" parses to local time and skews the hours
    if (-not $ended -and -not $alive -and ([datetimeoffset]::UtcNow - $start).TotalMinutes -gt 10) {
        $state = 'lost (VM gone without a final report)'; $ended = $true
    }
    $endTime = ($ended -and $s) ? [datetimeoffset]$s.time : [datetimeoffset]::UtcNow
    $h = [math]::Max(0.0, ($endTime - $start).TotalHours) # 0.0, not 0: Max(0, x) picks the int overload and truncates
    [pscustomobject]@{ Job = $name; State = $state; Ended = $ended; Run = $j.run; Vm = $j.vm; Zone = $j.zone
        Hours = [math]::Round($h, 2); ApproxUsd = [math]::Round($h * $Cfg.approxUsdPerHour, 2); Info = $j }
}
function Get-JobNames {
    $t = Invoke-GCloud storage ls "$Jobs/"
    if ($script:GExit) { return @() }
    @($t | Where-Object { $_ -match '/jobs/([^/]+)/$' } | ForEach-Object { $Matches[1] })
}
function Start-TensorBoardIfNeeded {
    # Same rule as the local launchers: graphs for Training/results on the port, never a blind second bind.
    $owner = Get-NetTCPConnection -State Listen -LocalPort $TensorBoardPort -ErrorAction SilentlyContinue | Select-Object -First 1 |
        ForEach-Object { (Get-CimInstance Win32_Process -Filter "ProcessId=$($_.OwningProcess)").CommandLine }
    if ($owner) {
        if ($owner -notmatch 'Training[/\\]results') { Write-Warning "port $TensorBoardPort serves another logdir ($owner): this run has no graphs there" }
        return
    }
    Start-Process -FilePath $Python -WindowStyle Minimized -WorkingDirectory $Root -ArgumentList @(
        '-m', 'tensorboard.main', '--logdir', 'Training/results', '--port', "$TensorBoardPort", '--reload_interval', '15') | Out-Null
    Write-Host "TensorBoard  http://localhost:$TensorBoardPort  (the cloud run's folder is copied in every 5 min)"
}
function Copy-RunHome($st) {
    # Training/results/<run> <- bucket. TensorBoard may hold the newest events file open; a refused copy is retried
    # on the next round rather than failing the wait.
    $dest = Join-Path $Results $st.Run
    $has = Invoke-GCloud storage ls "$Jobs/$($st.Job)/results/$($st.Run)/"
    if (-not $has) { return $false }
    New-Item -ItemType Directory -Force $dest | Out-Null
    Invoke-GCloud storage rsync -r "$Jobs/$($st.Job)/results/$($st.Run)" $dest | Out-Null
    if ($script:GExit) { Write-Warning "copying $($st.Run) home was refused (TensorBoard holding a file?); retrying later:`n$script:GErr"; return $false }
    $true
}
function Invoke-Pull($st, [bool]$final) {
    $ok = Copy-RunHome $st
    $dest = Join-Path $Results $st.Run
    if ($ok) {
        Invoke-GCloud storage cp "$Jobs/$($st.Job)/train.log" (Join-Path $dest 'cloud_train.log') | Out-Null
        $stamp = Join-Path $Root "Training/stamps/$($st.Run).json"
        if (Test-Path $stamp) { Copy-Item -LiteralPath $stamp -Destination (Join-Path $dest 'STAMP.json') -Force }
        Write-Host "pulled $($st.Job) -> Training/results/$($st.Run)"
    } else {
        $log = Join-Path $Results "cloud_$($st.Job).log"
        Invoke-GCloud storage cp "$Jobs/$($st.Job)/train.log" $log | Out-Null
        Write-Host "$($st.Job): no run folder home (it ended before training, or the copy was refused); log: Training/results/cloud_$($st.Job).log"
    }
    if ($final -and $ok) {
        & (Join-Path $Root 'Training/Update-RunsGrid.ps1') -RunId $st.Run -Launcher 'cloud-train.ps1' -Ended "cloud: $($st.State)"
        if (-not $Keep) { Invoke-GCloud storage rm -r "$Jobs/$($st.Job)" | Out-Null; Assert-GCloud "clearing $($st.Job) from the bucket" }
    }
    if ($st.State -match '^(interrupted|lost)' -and $ok) {
        $i = $st.Info
        $ea = $i.envArgs ? " -EnvArgs '$($i.envArgs -join "','")'" : ''
        Write-Host "Continue it: .\cloud-train.ps1 start -Config $($i.config) -RunId $($st.Run) -EnvName $($i.envName) -NumEnvs $($i.numEnvs) -Resume$ea"
    }
}
function Invoke-LinuxBuild([string]$envName) {
    $name = $envName -replace 'Env$', ''
    $editor = Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" | Where-Object { $_.CommandLine -match 'PoSumo' -or -not $_.CommandLine }
    if ($editor) { throw "Unity is running (PID $($editor.ProcessId -join ', ')): close the editor so the Linux env can be built." }
    $log = Join-Path $Root "Logs/build_${envName}_linux.log"
    Write-Host "building $envName for Linux (batch mode; the first build reimports for the Linux target, ~10+ min) ..."
    $p = Start-Process -FilePath $UnityExe -PassThru -Wait -NoNewWindow -ArgumentList @('-batchmode', '-quit', '-projectPath', "`"$Root`"",
        '-executeMethod', 'PoSumo.EditorTools.BuildTrainingEnv.BuildLinuxFromCommandLine', '-posumoEnv', $name, '-logFile', "`"$log`"")
    if ($p.ExitCode -eq 198) { throw 'Unity has no license here (exit 198): open Unity Hub and sign in, then run this again.' }
    $result = Select-String -Path $log -Pattern 'BUILD RESULT:.*' | Select-Object -Last 1
    if ($p.ExitCode -ne 0 -or $result.Line -notmatch 'Succeeded') { throw "Linux $envName build failed (exit $($p.ExitCode)): $($result.Line) -- see $log" }
    Write-Host "  $($result.Line)"
}

switch ($Command) {
    'status' {
        $vms = Get-Vms
        $rows = Get-JobNames | ForEach-Object { Get-JobState $_ $vms } | Where-Object { $_ }
        if (-not $rows) { Write-Host 'No cloud jobs.' } else { $rows | Format-Table Job, State, Run, Zone, Hours, ApproxUsd -AutoSize }
        foreach ($v in ($vms | Where-Object { $_.name -notin $rows.Vm })) {
            Write-Warning "VM $($v.name) has no job in the bucket and still costs money: gcloud compute instances delete $($v.name) --zone $(($v.zone -split '/')[-1])"
        }
        Write-Host "Real spend: https://console.cloud.google.com/billing/reports?project=$($Cfg.project) (credits show as negative)"
    }
    'logs' {
        if (-not $Job) { throw 'usage: .\cloud-train.ps1 logs <job>' }
        $t = Invoke-GCloud storage cat "$Jobs/$Job/train.log"; Assert-GCloud 'reading the log'
        $t | Select-Object -Last 40
    }
    'pull' {
        $vms = Get-Vms
        $any = $false
        foreach ($n in ($Job ? @($Job) : (Get-JobNames))) {
            $st = Get-JobState $n $vms
            if (-not $st) { Write-Warning "no job $n"; continue }
            if (-not $st.Ended -and -not $Job) { continue } # pull without a name: ended jobs only
            Invoke-Pull $st $st.Ended; $any = $true
        }
        if (-not $any) { Write-Host 'Nothing to pull (no ended jobs).' }
    }
    'stop' {
        if (-not $Job) { throw 'usage: .\cloud-train.ps1 stop <job>' }
        $st = Get-JobState $Job (Get-Vms)
        if (-not $st) { throw "no job $Job" }
        if (-not $st.Ended) {
            Write-Host "deleting $($st.Vm) (its shutdown script stops mlagents with Ctrl+C and saves the run first)..."
            Invoke-GCloud compute instances delete $st.Vm "--zone=$($st.Zone)" --quiet | Out-Null; Assert-GCloud 'deleting the VM'
            $st = Get-JobState $Job @()
        }
        Invoke-Pull $st $true
    }
    'start' {
        foreach ($p in 'Config', 'RunId', 'EnvName') { if (-not (Get-Variable $p -ValueOnly)) { throw "start needs -$p (as Training/Start-Training.ps1)" } }
        if ($Resume -and $InitializeFrom) { throw '-Resume continues the run; -InitializeFrom starts a new one from another: pick one.' }
        $configRel = [IO.Path]::GetRelativePath($Root, (Resolve-Path $Config).Path) -replace '\\', '/'
        $head = (Get-Content -LiteralPath (Join-Path $Root $configRel) -TotalCount 40) -join "`n"
        if ($head -match 'DO NOT LAUNCH THIS FILE' -and -not $AllowSuperseded) { throw "$configRel declares itself superseded (pass -AllowSuperseded only on purpose)." }
        $local = Join-Path $Results $RunId
        if ($Resume -and -not (Test-Path $local)) { throw "-Resume needs Training/results/$RunId here" }
        if (-not $Resume -and (Test-Path $local)) { throw "Training/results/$RunId already exists: use a new -RunId, or -Resume" }
        if ($InitializeFrom -and -not (Test-Path (Join-Path $Results $InitializeFrom))) { throw "-InitializeFrom: no Training/results/$InitializeFrom" }

        # The VM trains the pushed commit of Training/ (configs, constraints, the vendored ML-Agents).
        git -C $Root fetch -q origin
        $dirty = git -C $Root status --porcelain -- Training
        if ($dirty) { throw "Commit and push Training/ first; the VM trains the pushed commit:`n$($dirty -join "`n")" }
        if ([int](git -C $Root rev-list --count '@{u}..HEAD')) { throw 'Push first: the VM fetches this commit from GitHub.' }
        $commit = git -C $Root rev-parse HEAD
        $repo = git -C $Root remote get-url origin

        # Linux env build + preflight here (it checks the build against the game scripts, which the VM does not have).
        $exeRel = "Builds/$EnvName-linux/$EnvName.x86_64"
        if ($Rebuild -or -not (Test-Path (Join-Path $Root $exeRel))) { Invoke-LinuxBuild $EnvName }
        $pre = @((Join-Path $Root 'scripts/preflight.py'), $configRel, "--run-id=$RunId", "--env=$exeRel")
        if ($InitializeFrom) { $pre += "--initialize-from=$InitializeFrom" }
        Push-Location $Root; try { & $Python @pre } finally { Pop-Location }
        if ($LASTEXITCODE -ne 0) { throw "preflight refused $RunId - see the PREFLIGHT lines above (a stale env: -Rebuild)." }

        $stamp = [datetime]::UtcNow.ToString('yyMMdd-HHmm')
        $name = ("$RunId-$stamp".ToLower() -replace '[^a-z0-9-]', '-' -replace '-+', '-').Trim('-')
        $vm = "po-sumo-$name"; if ($vm.Length -gt 63) { $vm = $vm.Substring(0, 63).TrimEnd('-') }
        $gs = "$Jobs/$name"

        # The env build, cached in the bucket by content hash (the same build is uploaded once).
        $tgz = Join-Path ([IO.Path]::GetTempPath()) "$EnvName-linux.tgz"
        tar -czf $tgz --exclude='*_BackUpThisFolder_ButDontShipItWithYourGame' --exclude='*.debug' -C (Join-Path $Root 'Builds') "$EnvName-linux"
        if ($LASTEXITCODE) { throw "packing $exeRel failed" }
        $hash = (Get-FileHash $tgz -Algorithm SHA256).Hash.Substring(0, 12).ToLower()
        $envUrl = "$Base/envs/$EnvName-linux-$hash.tgz"
        Invoke-GCloud storage ls $envUrl | Out-Null
        if ($script:GExit) {
            Write-Host ("uploading the env build ({0:N0} MB)" -f ((Get-Item $tgz).Length / 1MB))
            Invoke-GCloud storage cp $tgz $envUrl | Out-Null; Assert-GCloud 'uploading the env build'
        }
        Remove-Item $tgz

        # Runs the trainer reads: the one it continues (-Resume) or starts from (-InitializeFrom).
        foreach ($r in @($(if ($Resume) { $RunId }), $InitializeFrom) | Where-Object { $_ }) {
            Write-Host "uploading Training/results/$r"
            Invoke-GCloud storage rsync -r (Join-Path $Results $r) "$gs/inputs/Training/results/$r" | Out-Null; Assert-GCloud "uploading $r"
        }

        $learn = @($configRel, "--run-id=$RunId", '--results-dir=Training/results', "--env=$exeRel", "--num-envs=$NumEnvs",
            '--base-port=5005', '--no-graphics')
        if ($Resume) { $learn += '--resume' }
        if ($InitializeFrom) { $learn += "--initialize-from=$InitializeFrom" }
        if ($EnvArgs) { $learn += @('--env-args') + $EnvArgs } # must stay last: mlagents takes the rest of the line
        $argFile = Join-Path ([IO.Path]::GetTempPath()) "po-args-$name.txt"
        [IO.File]::WriteAllText($argFile, ($learn -join "`n"))
        $cap = $Minutes -gt 0 ? [math]::Min($Hours * 3600, ($Minutes + 45) * 60) : $Hours * 3600
        $meta = "po-job=$name,po-gs=$gs,po-run=$RunId,po-repo=$repo,po-commit=$commit,po-env-tgz=$envUrl,po-minutes=$([int]$Minutes)"
        $files = "startup-script=$(Join-Path $Root 'cloud/startup.sh'),shutdown-script=$(Join-Path $Root 'cloud/shutdown.sh'),po-args=$argFile"
        $made = $null
        foreach ($z in $Cfg.zones) {
            Write-Host "creating Spot $($Cfg.machineType) $vm in $z ..."
            Invoke-GCloud compute instances create $vm "--zone=$z" "--machine-type=$($Cfg.machineType)" `
                --provisioning-model=SPOT --instance-termination-action=DELETE "--max-run-duration=$([int]$cap)s" `
                "--image-family=$($Cfg.imageFamily)" "--image-project=$($Cfg.imageProject)" `
                "--boot-disk-size=$($Cfg.diskGb)GB" --boot-disk-type=pd-balanced --scopes=cloud-platform `
                "--labels=po-repo=posumo,po-job=$name" "--metadata=$meta" "--metadata-from-file=$files" | Out-Null
            if (-not $script:GExit) { $made = $z; break }
            if ($script:GErr -match '[Qq]uota') { Remove-Item $argFile -ErrorAction SilentlyContinue; throw "Not enough CPU quota (12 vCPUs in all; is another job running?). Google said:`n$script:GErr" }
            if ($script:GErr -notmatch 'RESOURCE_POOL_EXHAUSTED|STOCKOUT|does not have enough resources|unavailable') {
                Remove-Item $argFile -ErrorAction SilentlyContinue; throw "creating the VM failed:`n$script:GErr"
            }
            Write-Host "  no Spot capacity in $z right now"
        }
        Remove-Item $argFile -ErrorAction SilentlyContinue
        if (-not $made) { throw 'No Spot capacity in any zone of cloud/cloud.json right now; try again later.' }
        $info = [ordered]@{ job = $name; vm = $vm; zone = $made; run = $RunId; config = $configRel; envName = $EnvName
            numEnvs = $NumEnvs; envArgs = @($EnvArgs); minutes = $Minutes; args = @($learn); commit = $commit
            envBuild = $envUrl; started = [datetime]::UtcNow.ToString('o'); machine = $Cfg.machineType }
        $jf = Join-Path ([IO.Path]::GetTempPath()) "po-job-$name.json"
        $info | ConvertTo-Json -Depth 4 | Set-Content $jf
        Invoke-GCloud storage cp $jf "$gs/job.json" | Out-Null; Assert-GCloud 'writing job.json'
        Remove-Item $jf
        Write-Host "job $name started on $vm ($made); it deletes itself when mlagents-learn ends$($Minutes -gt 0 ? " (time box $Minutes min)" : '')."
        if ($NoWait) { Write-Host "Later: .\cloud-train.ps1 status / logs $name / pull"; break }

        Write-Host 'Waiting (Ctrl+C stops only the waiting; the VM carries on). Setup takes ~5 min before training starts.'
        Start-TensorBoardIfNeeded
        $last = ''; $tick = 0
        while ($true) {
            Start-Sleep 60; $tick++
            $st = Get-JobState $name (Get-Vms)
            $tail = (Invoke-GCloud storage cat "$gs/train.log" | Select-Object -Last 1)
            $line = "{0}  {1}  {2:N2} h  ~`${3}  {4}" -f (Get-Date -Format 'HH:mm'), $st.State, $st.Hours, $st.ApproxUsd, $tail
            if ($line.Substring(6) -ne $last) { Write-Host $line; $last = $line.Substring(6) }
            if ($st.Ended) { break }
            if ($tick % 5 -eq 0 -and $st.State -eq 'training') { [void](Copy-RunHome $st) }
        }
        Invoke-Pull $st $true
    }
}
