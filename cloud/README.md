# Cloud training (Google Cloud, Spot CPU VM)

`cloud-train.ps1` (repo root) runs `mlagents-learn` on a Google Cloud CPU VM instead of this laptop. Each run gets
its own Spot `c2d-highcpu-8` (8 vCPUs, 16 GB, about **$0.08 an hour**). The VM runs the Linux headless build of the
training env, deletes itself when the trainer ends, and the run comes back to `Training/results/<run-id>`.

```powershell
.\cloud-train.ps1 start -Config Training/configs/MattUnique01.yaml -RunId matt_unique01c -EnvName MattEnv `
    -NumEnvs 4 -Minutes 60 -EnvArgs '-posumoFighter','Matt'
.\cloud-train.ps1 status              # jobs, state, hours, approximate cost
.\cloud-train.ps1 logs <job>          # end of the VM's log (refreshed every 5 min)
.\cloud-train.ps1 pull [<job>]        # copy ended runs home (a named running job: a snapshot)
.\cloud-train.ps1 stop <job>          # stop now: Ctrl+C to the trainer, save, delete the VM, pull
```

The knobs are those of `Training/Start-Training.ps1` (`-Config -RunId -EnvName -NumEnvs -InitializeFrom -Resume`),
plus `-EnvArgs` (passed to the players), `-Minutes` (a time box that ends with Ctrl+C, so mlagents saves and exports
first), `-Hours` (a hard cap, after which Google deletes the VM), `-NoWait` and `-Rebuild` (rebuild the Linux env).

## What happens

1. On the laptop: the Linux env `Builds/<EnvName>-linux/<EnvName>.x86_64` is built in batch mode when it is missing
   (`BuildTrainingEnv.BuildLinuxFromCommandLine`). This needs the editor closed, a Unity Hub sign-in (exit 198
   otherwise) and the "Linux Build Support (Mono)" module. `scripts/preflight.py` then checks the config against it
   and writes `Training/stamps/<run-id>.json`, as for a local run.
2. `Training/` must be committed and pushed. The VM clones that commit (sparse: `Training/` only), builds the venv
   with the same pins as `Training/venv` (Python 3.10.11, torch 2.5.1 CPU, `Training/constraints.txt`, and the
   vendored ML-Agents installed editable), and unpacks the env build. The env build is cached in the bucket by
   content hash, so an unchanged build is uploaded only once. A `-Resume` or `-InitializeFrom` run folder is
   uploaded too.
3. `cloud/startup.sh` runs `mlagents-learn ... --no-graphics --base-port 5005` and copies the run folder to the
   bucket every 5 minutes. When the trainer ends, it copies it once more and deletes the VM.
4. While it waits, the launcher copies the run folder into `Training/results/<run-id>` every 5 minutes and keeps
   TensorBoard on 6006 serving `Training/results`, so the **ELO curve** can be watched with a few minutes' lag.
   Judge the run on that curve (`.claude/rules/training.md`). At the end it writes `STAMP.json` and the runs-grid row.
5. The ONNX is not promoted into `Assets/_Project/RL_Models`. Promote it as usual once the run passes on ELO.

Spot VMs can be taken back by Google at any time. If that happens, `cloud/shutdown.sh` sends the trainer Ctrl+C,
saves the run folder and marks the job **interrupted**. `pull` then prints the `-Resume` command that continues it.

## Limits

- The Google Cloud project `po-rl-training-7106` (free-trial credit until 2027-01-29, $290 budget alert) is shared
  with the other Po repos. PoSumo's jobs and env builds live under `gs://po-rl-training-7106-jobs/posumo/`.
- New projects get **12 vCPUs in total**, so one 8-vCPU job runs at a time. Per environment, a cloud vCPU is slower
  than this laptop's Core Ultra 9. The point is to free the laptop, not to go faster.
- The Linux build is a separate player. Rebuild it (`-Rebuild`) whenever the game scripts change: preflight refuses
  a stale build.

## One-off setup

The shared steps are in PoHillKing `cloud/README.md`: install the Google Cloud CLI, run `gcloud auth login`, and the
project, bucket and budget already exist. For PoSumo, also install "Linux Build Support (Mono)" for 6000.6.9f1
(Unity Hub → Installs → Add modules) and sign in to Unity Hub.
