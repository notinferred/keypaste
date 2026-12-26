#!/bin/bash
# Kernel measurements, then the claim's look beside the backend's tests.
set -u
uname -r; nproc; getconf PAGESIZE; echo "idle list: $(wc -lc < /proc/locks)"
gcc -O2 -pthread -o "$RUNNER_TEMP/locks" probe/locks.c
for args in "0 0 4096 20000 0" "0 3 4096 40000 0" "40 3 4096 40000 0" "150 0 4096 20000 0" "150 0 4096 20000 1" "150 1 4096 40000 0" "150 3 4096 40000 0" "150 3 1048576 40000 0" "400 3 4096 40000 0" "400 3 1048576 40000 0"; do "$RUNNER_TEMP/locks" $args; done
which strace || sudo apt-get install -y strace > /dev/null
dll=artifacts/bin/Keypaste.Core.Tests/release/Keypaste.Core.Tests.dll
echo "--- how the runtime reads the list"
KEYPASTE_PROBE=trace strace -f -qq -e trace=openat,flock,pread64,read,lseek,close -o "$RUNNER_TEMP/trace" dotnet $dll --filter-class Keypaste.Core.Tests.ClaimLookProbe > /dev/null
grep -A9 'openat.*"/proc/locks"' "$RUNNER_TEMP/trace" | cut -c1-170 | head -24
echo "--- beside the backend's tests"
export KEYPASTE_TEST_SCALE=0.25
dotnet test keypaste.slnx --no-build -c Release -- --filter-not-trait Needs=Alone --filter-not-class Keypaste.Core.Tests.ClaimLookProbe > "$RUNNER_TEMP/suite" 2>&1 &
suite=$!
KEYPASTE_PROBE=look dotnet $dll --filter-class Keypaste.Core.Tests.ClaimLookProbe | tail -4
cat "$RUNNER_TEMP/probe.txt"
wait $suite; tail -8 "$RUNNER_TEMP/suite"
