#!/usr/bin/env bash
# Runs the IDE's own script reader, without starting the IDE.
set -u
ide=$1; work=$(mktemp -d); mkdir "$work/tmp"
javac -d "$work" "$(dirname "$0")/Probe.java" --release 17
printf 'export FAKE_SETTING=FAKE_VALUE_123\n' > "$work/plain.sh"
printf 'export FAKE_SETTING=FAKE_VALUE_123\ntrap "sleep 1" EXIT\n' > "$work/slow-exit.sh"
printf 'echo locked >&2\nexit 3\n' > "$work/refuse.sh"
printf 'sleep 25\nexport FAKE_SETTING=FAKE_VALUE_123\n' > "$work/waits-25s.sh"
export SHELL=/bin/bash
for s in plain slow-exit refuse waits-25s; do
  echo "== $s"
  "$ide/jbr/bin/java" -Djava.io.tmpdir="$work/tmp" -Didea.home.path="$ide" -cp "$work:$ide/lib/*" Probe "$work/$s.sh" 2>&1 | grep -v '^WARNING' | cut -c1-400 | head -25
done
