#!/bin/sh
# Sequential chapter I integration run from a clean isolated server.
set -e
cd "$(dirname "$0")"
node Run-Integration.mjs cleanup > bin/run-cleanup-before.log 2>&1 || true
node -e "import('./lib.mjs').then(l=>console.log(JSON.stringify(l.server('Start'))))"
for phase in ${PHASES:-admin errors concurrency metadata faults cleanup}; do
  node Run-Integration.mjs $phase > bin/run-$phase.log 2>&1 || { echo "phase $phase failed"; tail -5 bin/run-$phase.log; exit 1; }
  tail -1 bin/run-$phase.log
done
