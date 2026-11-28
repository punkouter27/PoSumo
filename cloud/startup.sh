#!/bin/bash
# Runs once, as root, when the cloud training VM boots (cloud-train.ps1 passes it as the VM's startup script).
# It fetches Training/ at the launcher's (pushed) commit and the Linux env build, builds the training venv with the
# same pins as Training/venv (Python 3.10.11, torch 2.5.1 CPU, Training/constraints.txt, the vendored ML-Agents),
# runs mlagents-learn with the launcher's arguments, copies Training/results/<run-id> and the log to the bucket every
# few minutes, and deletes the VM when the trainer ends, however it ends. Inputs come from the VM's metadata (po-*).
set -u
export HOME=/root
md() { curl -sf -H 'Metadata-Flavor: Google' "http://metadata.google.internal/computeMetadata/v1/instance/$1"; }

JOB=$(md attributes/po-job)
GS=$(md attributes/po-gs)             # gs://<bucket>/posumo/jobs/<job>: everything this job reads and writes
RUN=$(md attributes/po-run)           # mlagents run id
REPO=$(md attributes/po-repo)
COMMIT=$(md attributes/po-commit)
ENVTGZ=$(md attributes/po-env-tgz)    # gs:// path of the Linux env build (tar.gz of Builds/<Name>Env-linux)
MINUTES=$(md attributes/po-minutes)   # 0 = no time box
NAME=$(md name)
ZONE=$(md zone | awk -F/ '{print $NF}')
WORK=/opt/po
SRC=$WORK/src
LOG=$WORK/train.log
mkdir -p $WORK /var/po
cd $WORK

status() { # status <state> [exit code]: the launcher polls this file
    printf '{"state":"%s","exit":%s,"vm":"%s","zone":"%s","time":"%s"}\n' "$1" "${2:-null}" "$NAME" "$ZONE" \
        "$(date -u +%FT%TZ)" >$WORK/status.json
    gcloud storage cp -q $WORK/status.json "$GS/status.json" >/dev/null 2>&1
}
sync_out() { # the run folder (TensorBoard events with ELO, checkpoints, ONNX) and the log
    [ -d "$SRC/Training/results/$RUN" ] &&
        gcloud storage rsync -r -q "$SRC/Training/results/$RUN" "$GS/results/$RUN" >/dev/null 2>&1
    gcloud storage cp -q "$LOG" "$GS/train.log" >/dev/null 2>&1
}
finish() { # finish <state> <exit code>: last copy, then the VM deletes itself (so it stops costing money)
    sync_out
    status "$1" "$2"
    touch /var/po/done
    gcloud compute instances delete "$NAME" --zone "$ZONE" --quiet
    shutdown -h now # only reached if the delete was refused
}

exec >>"$LOG" 2>&1
echo "== $(date -u +%FT%TZ) job $JOB on $NAME ($ZONE), $(nproc) vCPUs"
status setup
(while sleep 120; do sync_out; done) &
SYNC_PID=$!

echo "== fetching Training/ at commit $COMMIT"
git init -q $SRC && cd $SRC &&
    git remote add origin "$REPO" &&
    git sparse-checkout set Training &&
    git fetch -q --depth 1 --filter=blob:none origin "$COMMIT" &&
    git checkout -q FETCH_HEAD || finish "failed: could not fetch commit $COMMIT from $REPO" 1
# Inputs the launcher uploaded (a run to --initialize-from or --resume, under Training/results/), same paths.
gcloud storage ls "$GS/inputs/" >/dev/null 2>&1 &&
    { gcloud storage rsync -r -q "$GS/inputs" "$SRC" || finish "failed: inputs did not download" 1; }

echo "== fetching the env build $ENVTGZ"
gcloud storage cp -q "$ENVTGZ" $WORK/env.tgz && mkdir -p $SRC/Builds && tar -xzf $WORK/env.tgz -C $SRC/Builds ||
    finish "failed: env build did not download" 1
find $SRC/Builds -name '*.x86_64' -exec chmod +x {} \;

echo "== building the training venv (Python 3.10.11, torch 2.5.1 CPU, Training/constraints.txt)"
curl -LsSf https://astral.sh/uv/install.sh | sh
export PATH="/root/.local/bin:$PATH"
uv venv -q -p 3.10.11 $WORK/venv || finish "failed: python 3.10.11" 1
export VIRTUAL_ENV=$WORK/venv PATH="$WORK/venv/bin:$PATH"
uv pip install -q torch==2.5.1 --index-url https://download.pytorch.org/whl/cpu || finish "failed: torch" 1
uv pip install -q -c Training/constraints.txt setuptools==69.5.1 \
    -e Training/ml-agents/ml-agents-envs -e Training/ml-agents/ml-agents || finish "failed: ml-agents install" 1
python -c "import torch, mlagents_envs; print('torch', torch.__version__, '| comms API', mlagents_envs.environment.UnityEnvironment.API_VERSION)"

mapfile -t ARGS < <(md attributes/po-args) # one mlagents-learn argument per line
echo "== mlagents-learn ${ARGS[*]} (time box: ${MINUTES} min)"
status training
kill $SYNC_PID 2>/dev/null
sync_out # the setup log now, not 5 min from now
(while sleep 300; do sync_out; done) &
if [ "${MINUTES%.*}" -gt 0 ] 2>/dev/null; then
    # SIGINT = Ctrl+C: mlagents saves a checkpoint and exports the ONNX before it exits
    timeout --signal=INT --kill-after=180 "${MINUTES}m" mlagents-learn "${ARGS[@]}"
else
    mlagents-learn "${ARGS[@]}"
fi
CODE=$?
echo "== $(date -u +%FT%TZ) mlagents-learn exited $CODE"
[ $CODE -eq 0 ] && finish finished 0
[ $CODE -eq 124 ] && finish "finished (time box reached)" 0
finish "failed: mlagents-learn exited $CODE" $CODE
