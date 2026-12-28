#!/bin/sh
# Runs every comparison. Needs a Python with openseespy, numpy and scipy (PY=/path/to/python, default python3) and the engine
# program (KONSTRUI_ENGINE=/path/to/konstrui-engine, default the repo's release build). About eight minutes on four cores.
# Names given as arguments run only those: sh run_all.sh run_shells findings
cd "$(dirname "$0")" || exit 1; PY="${PY:-python3}"; ONLY=" $* "; mkdir -p results
for s in "run_linear" "run_random 1 1500" "run_second" "run_random2 1 700 nodal" "run_dynamic 400" "run_shells" "run_slabs" "run_large" "run_plastic 200" "run_other" "run_free_joints 240" "findings" "deliberate_errors"; do
  set -- $s; n=$1; shift
  case "$ONLY" in "  ") ;; *" $n "*) ;; *) continue ;; esac
  echo "== $n"; "$PY" -B -W ignore "$n.py" "$@" > "results/$n.raw" 2>&1 || echo "   $n stopped with an error, see results/$n.txt"
  grep -v "^Process 0 Terminating$" "results/$n.raw" > "results/$n.txt"; rm "results/$n.raw"   # OpenSees' farewell
done
