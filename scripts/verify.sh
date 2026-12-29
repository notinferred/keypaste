#!/usr/bin/env bash
# Runs the checks hosted CI runs, by profile, or before a push only those a change touches.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
invocation="verify.sh${*:+ $*}"

usage() {
  cat <<'USAGE'
Usage: bash scripts/verify.sh [--from <profile>] [--list]
       bash scripts/verify.sh <profile> [--list] [--prepare-only|--test-only]
       bash scripts/verify.sh test <class or project>... [--list]
       bash scripts/verify.sh plan [--base <rev>] [--paths <file>]

With no profile, runs every profile but compat, tools, aot, extension and extension-browsers: workflows and scripts beside the dotnet
profiles, which run in sequence. A failed run names every failed profile, prints their held
output and the command that resumes; --from <profile> resumes at that profile, in the order
workflows, scripts, format, backend, integration, desktop, desktop-gates. Each profile's
output is held in artifacts/verify/<profile>.log. Hosted CI runs the same profiles as jobs.
Every run ends with a table of each step's seconds and result, also appended to $GITHUB_STEP_SUMMARY when set,
and each test run writes a TRX report under artifacts/test-results/<profile>/, whose slowest tests and
classes scripts/slowest-tests.sh lists.

workflows      Workflow syntax, expressions and embedded shell checks (pinned actionlint via Docker).
scripts        Offline release/diagnostic fixtures and shell syntax, run in parallel; no build or
               credentials. On Windows they run in a Linux container, where they take a tenth of
               the time; VERIFY_SCRIPTS_NATIVE=1 keeps them in Git Bash.
format         dotnet format over both solutions and the consistency project; nothing builds.
backend        Locked restore, Release build and backend tests, and Core's again under Turkish, German and Arabic with ICU.
integration    Prepare the backend and exercise real CLI/MCP processes and the demo pages.
desktop        Prepare the desktop solution and the consistency project, and run their tests: desktop-app's
               and desktop-screens' together.
desktop-app    Desktop's tests but those that draw the screens.
desktop-screens  Desktop's tests that draw the screens, which hosted CI runs in a job of their own on Linux and Windows.
desktop-gates  Prepare as desktop does, and drive the app, the CLI and an agent as real processes: Processes.Tests, and
               the gates that need the app's own authority to answer, held by the app driver: approval and policy.
               On Linux and macOS, on a GitHub runner or with KEYPASTE_CLIPBOARD_MARKERS=1, also read the markers the platform clipboard
               offers after the app copies a secret: on Linux in an Xvfb of its own with xclip, which a runner installs
               here, and on macOS on the person's own pasteboard.
compat         Prepare the backend and the app driver, and verify what the built CLI and app write against installed
               KeePassXC: the fixture vault, write-back, keyfiles and XML attachments, and Core.Tests' KeePassXC
               namespace. Never run without being named.
compile        Locked restore and Release build of both solutions and the consistency project, and dotnet format;
               no tests, and the build servers stop when it ends. prepush replaces it before a push to a release branch. Never run without
               being named.
prepush        What a development machine runs before each push to a release branch or a branch bound for one: only what the change since the merge-base with origin/main,
               or with the origin/release/* branch it came from, touches, the working tree included. bash -n, and shellcheck where installed or Docker runs, on changed
               scripts; actionlint on changed workflows the same way; the selftests of changed scripts, and
               verify-release-matrix.sh when release-targets.json changed; dotnet format of
               the changed C# files; a build of each solution plan says the change affects; third-party-notices.sh check
               for the CLI and the app when Directory.Packages.props, a lock file, a project or global.json changed and
               both solutions built; and the test classes the
               changed files declare or name (FooTests for Foo.cs), with WorkflowRulesTests and ScriptRulesTests when a
               workflow, script, solution or project changed, ScriptRulesTests when a document did, and TestLabelRulesTests
               when a test file did; and, unless the change is documents alone, the Level=Unit and Level=Rules tests of each test project compiled against a
               changed project; a project none of whose selected tests runs on this machine counts as built. It prints
               each check it skipped and why, never runs a whole suite, stops the build servers,
               and on a clean tree records the commit it passed at for dev.sh. It checks the branch's final state
               only, since a task branch's pull request is squash-merged and its earlier commits never land.
               A tree that passed once, by its tree hash, is not checked again. Never run without being named.
test           Build the projects of the fully qualified test classes named, a class's project being its namespace up
               to .Tests, or of each tests/<project> named, run those classes or the whole project, and stop the build
               servers. A development machine runs it for the classes a change touches.
tools          Prepare the backend, and connect keypaste to the real AI tools installed on this machine, read each
               registration back with the tool's own command where it has one, else at the file level, and remove
               it again. It writes those tools' own configuration, so it runs only on a GitHub runner, after
               scripts/install-real-tools.sh. Then install the programs that read a .env and have each read files
               keypaste wrote. Never run without being named.
aot            Publish the CLI with NativeAOT for this machine, after the libargon2 and libsodium it carries and links,
               hold the publish to the trim baseline, prove the binary is native, and run the shipped binary's own
               gates: MCP over stdio, the log chain, the demo pages, what KeePassXC reads of
               what it writes, and, with the app driver it builds holding the vault, approval and policy;
               on musl, which has no app, neither the demo pages nor the app driver's gates.
               KEYPASTE_RELEASE_VERSION, which release.yml sets, publishes that version and requires the binary to report it; KEYPASTE_RID, when set, must name this
               machine. --prepare-only publishes and runs every gate but KeePassXC's; --test-only runs KeePassXC's
               on the binary a prepare left in artifacts/release/<rid>, so Linux builds on Ubuntu 22.04 and is read
               by Ubuntu 24.04's KeePassXC 2.7. Needs a C toolchain to publish and keepassxc-cli (or KPXC_CLI) to
               test. Never run without being named.
extension      Build the browser extension, lint it and run its own tests, then load both builds in real browsers and fill
               logins with them. Linux only, with Node; Playwright installs its browsers' system packages. Never run
               without being named.
extension-browsers  Build, lint, load, pair and fill as extension does. CI runs the extension's own Playwright tests
               separately in parts. Linux only, with the same prerequisites as extension.
plan           Print which areas the change can affect, one key=true|false line each, as scripts/plan.sh decides from
               scripts/plan-areas.txt: by default against the merge-base with origin/main, or with the origin/release/*
               branch the branch came from. CI's jobs run by it. Never run without being named.
cultures-full  Build Core.Tests and run all of it, but KeePassXC's namespace, under Turkish, German and Arabic with ICU,
               the culture-free classes backend's cultures leave out among them. Linux only; ci's weekly run. Never run
               without being named.
scaled         Run the test classes labelled Needs=Stress at the KEYPASTE_TEST_SCALE the environment sets: ci's weekly run
               sets 4, where per-push runs set 0.25. Never run without being named.

--list prints the selection and commands without executing them. Backend, desktop, desktop-gates,
integration and aot accept --prepare-only and --test-only for CI or a build already prepared by this
command; compat --test-only takes a backend this job built and tested with KEYPASTE_KEEPASSXC=required, so it runs
only the scripts and the app driver. test, compile and prepush take the SDK global.json pins from ~/.dotnet when the dotnet on PATH lacks it.
Use Git Bash on Windows. A full run needs dotnet, git, jq, GNU timeout and running Docker.
On Windows and macOS each profile that builds, but compile, first builds the libargon2 the app and the
CLI carry with scripts/build-argon2.sh, which needs curl and Visual Studio's C compiler or Xcode's clang.
backend, and test for a Browser.Tests or Processes.Tests.BrowserHostTests class, first build the libsodium those tests load with
scripts/build-libsodium.sh, which needs curl, OpenSSL 3, and make with a C compiler or Visual Studio's.
macOS can supply GNU timeout as gtimeout from coreutils. compat also needs keepassxc-cli (or KPXC_CLI).
Packaging is scripts/package-desktop.sh; other operating systems and live install checks stay in CI.
USAGE
}

bad_usage() { echo "$1" >&2; usage >&2; exit 2; }
# shellcheck source=scripts/lib/rid.sh
. scripts/lib/rid.sh

sequence=(workflows scripts format backend integration desktop desktop-gates)
docker_lane=(workflows scripts)
# Both solutions build Keypaste.Core into one artifacts/ tree, so dotnet work never overlaps.
dotnet_lane=(format backend integration desktop desktop-gates)

profile=''
phase=all
list=false
from=''
targets=()
timeout_command='timeout'
if command -v gtimeout >/dev/null 2>&1; then timeout_command=gtimeout; fi
while [ "$#" -gt 0 ]; do
  case "$1" in
    --help|-h) usage; exit 0 ;;
    --list) list=true ;;
    --from)
      [ -z "$from" ] || bad_usage 'choose one --from profile'
      [ "$#" -ge 2 ] || bad_usage '--from needs a profile'
      from="$2"; shift
      ;;
    --prepare-only|--test-only)
      [ "$phase" = all ] || bad_usage 'choose only one phase'
      phase="${1#--}"
      ;;
    # plan's options are its own, so they are not read here.
    plan)
      [ -z "$profile" ] || bad_usage 'choose one profile'
      shift
      exec bash scripts/plan.sh "$@"
      ;;
    format|backend|desktop|desktop-app|desktop-screens|desktop-gates|scripts|workflows|integration|compat|tools|compile|prepush|cultures-full|scaled|test|aot|extension|extension-browsers)
      [ -z "$profile" ] || bad_usage 'choose one profile'
      profile="$1"
      ;;
    *)
      [ "$profile" = test ] || bad_usage "unknown argument: $1"
      targets+=("$1")
      ;;
  esac
  shift
done
case "$phase:$profile" in
  all:*|*:backend|*:desktop|*:desktop-app|*:desktop-screens|*:desktop-gates|*:integration|*:aot|test-only:compat) ;;
  *) bad_usage 'phase selection is only supported for backend, desktop, desktop-app, desktop-screens, desktop-gates, integration, aot and compat --test-only' ;;
esac
if [ -n "$profile" ] && [ -n "$from" ]; then bad_usage '--from resumes a full run; it cannot accompany a named profile'; fi
project_file() {
  case "$1" in *.csproj) echo "$1" ;; *) echo "$1/${1##*/}.csproj" ;; esac
}

# The test profile's projects and, for each, the classes it runs, none for the whole project.
projects=()
project_classes=()
add_target() {
  local project class='' i=0
  case "$1" in
    tests/*) project="${1%/}" ;;
    *.Tests.*[!A-Za-z0-9_.+]*) bad_usage "not a fully qualified test class: $1" ;;
    *.Tests.*) project="tests/${1%%.Tests.*}.Tests" class="$1" ;;
    *) bad_usage "not a fully qualified test class or a tests/ project: $1" ;;
  esac
  [ -f "$(project_file "$project")" ] || bad_usage "no project at $(project_file "$project") for $1"
  while [ "$i" -lt "${#projects[@]}" ] && [ "${projects[$i]}" != "$project" ]; do i=$((i + 1)); done
  projects[i]="$project"
  project_classes[i]="${project_classes[$i]:+${project_classes[$i]} }$class"
}
if [ "$profile" = test ]; then
  [ "${#targets[@]}" -gt 0 ] || bad_usage 'test needs a fully qualified test class or a tests/ project'
  for target in "${targets[@]}"; do add_target "$target"; done
fi
if [ -n "$from" ]; then
  case " ${sequence[*]} " in
    *" $from "*) ;;
    *) bad_usage "--from takes one of: ${sequence[*]}" ;;
  esac
fi

log_dir=''
current_profile=''

# Each timed step appends "start<TAB>seconds<TAB>result<TAB>label" here; profiles running in parallel lanes share it.
# Measurement never decides a verdict, so a failure to record or report is ignored.
timings_file=''
record_timing() {
  local start="$1" code="$2" label="$3" result
  [ -n "$timings_file" ] || return 0
  case "$code" in
    0) result=ok ;;
    *[!0-9]*) result="$code" ;;
    *) result="exit $code" ;;
  esac
  printf '%s\t%s\t%s\t%s\n' "$start" "$((SECONDS - start))" "$result" "$label" >> "$timings_file" 2>/dev/null || true
}
# Errexit does not apply inside a command whose status is tested, so each timed command is one whose status is its last.
timed() {
  local label="$1" start=$SECONDS code=0
  shift
  "$@" || code=$?
  record_timing "$start" "$code" "$label"
  return "$code"
}

begin_profile() {
  current_profile="$1"
  if [ "$list" = false ] && [ -d "artifacts/test-results/$1" ]; then rm -rf "artifacts/test-results/$1" || true; fi
}
# One results directory per test run, so the projects of a solution run keep the report names they choose.
# The directory goes to dotnet test itself, before --: from SDK 11 it passes its own to the test program, so a second one after -- is refused.
results=()
# What each dotnet test run passes its test program: the TRX report, and a run whose tests all skip ending 8, as zero_tests_pass expects;
# the testing platform's version 2 passes such a run unless told strict.
test_options=(--report-xunit-trx --zero-tests-policy strict)
trx_options() {
  results=(--results-directory "$PWD/artifacts/test-results/$current_profile/$1")
}

run() {
  printf '+ '; printf '%q ' "$@"; printf '\n'
  if [ "$list" = false ]; then "$@"; fi
}

prepare() {
  local name
  name="$(basename "${1%.*}")"
  timed "restore $name" run dotnet restore "$1" --locked-mode
  timed "build $name" run dotnet build "$1" --no-restore -c Release -warnaserror
}

# The libargon2 the app and the CLI carry on Windows and macOS, built before them so every build that runs or tests them
# derives with the shipped file. The compile check runs nothing, so it builds without it.
argon2=true
build_argon2() {
  if [ "$argon2" = true ]; then timed libargon2 run bash scripts/build-argon2.sh; fi
}

# Test runner lines a failed run prints, repeated as annotations so the run's summary names them.
annotate_failures() {
  local escape
  escape="$(printf '\033')"
  sed -e "s/$escape\[[0-9;]*[A-Za-z]//g" "$1" | grep -E '^[[:space:]]*failed[[:space:]]' | head -n 10 \
    | sed -E 's/^[[:space:]]*failed[[:space:]]+/::error::failed /; s/[[:space:]]+\([^()]*\)[[:space:]]*$//' || true
}

run_tests() {
  local label="$1" held code=0 start=$SECONDS
  shift
  printf '+ '; printf '%q ' "$@"; printf '\n'
  [ "$list" = false ] || return 0
  if [ "${GITHUB_ACTIONS:-}" != true ]; then
    "$@" || code=$?
  else
    held="$(mktemp)"
    "$@" 2>&1 | tee "$held" || code=$?
    if [ "$code" != 0 ]; then annotate_failures "$held"; fi
    rm -f "$held"
  fi
  record_timing "$start" "$code" "$label"
  return "$code"
}

# The shared libsodium Keypaste.Browser's tests load, built only where they run.
build_libsodium() {
  timed libsodium run bash scripts/build-libsodium.sh
}

# Each test project builds the programs its tests start through its own references, but Processes.Tests, which
# references none and starts what its Built.cs names.
processes_programs=(src/Keypaste.Cli src/Keypaste.Desktop tests/Keypaste.AppDriver tests/Keypaste.FakeBrowser tests/Keypaste.FakeMcpClient)
prepare_projects() {
  local i programs=()
  for i in "${!projects[@]}"; do
    case "${projects[$i]}" in
      tests/Keypaste.Browser.Tests) build_libsodium ;;
      tests/Keypaste.Processes.Tests)
        programs=("${processes_programs[@]}")
        # The CLI's relay loads the shared libsodium only in the browser host tests.
        case " ${project_classes[$i]} " in
          "  "|*" Keypaste.Processes.Tests.BrowserHostTests "*) build_libsodium ;;
        esac
        ;;
    esac
  done
  build_argon2
  for dir in ${programs[@]+"${programs[@]}"} "${projects[@]}"; do prepare "$(project_file "$dir")"; done
}
# Options every project's run takes, and the levels the projects in level_projects run beside the classes named for them.
project_filter=()
project_levels=()
level_projects=()
# Whether a project whose selected tests all skip passes; Microsoft Testing Platform exits 8 for that and for a filter
# that matched no test, which still fails.
zero_tests_pass=false
test_projects() {
  local i=0 options name class level queries code
  # xunit refuses a run that mixes the levels' query filter with a simple filter such as project_filter's.
  if [ "${#project_levels[@]}" -gt 0 ] && [ "${#project_filter[@]}" -gt 0 ]; then
    echo "verify: project_levels and project_filter cannot be combined: ${project_filter[*]}" >&2
    return 1
  fi
  while [ "$i" -lt "${#projects[@]}" ]; do
    name="$(basename "${projects[$i]%.csproj}")"
    trx_options "$name"
    options=("${test_options[@]}" ${project_filter[@]+"${project_filter[@]}"})
    if [ "${projects[$i]}" = tests/Keypaste.Desktop.Tests ]; then options+=(--long-running 120); fi
    # A query filter is the only one whose values OR across classes and traits.
    # shellcheck disable=SC2206 # class names hold no spaces or glob characters
    if [ "${#project_levels[@]}" -gt 0 ] && case " ${level_projects[*]:-} " in *" ${projects[$i]} "*) true ;; *) false ;; esac; then
      queries=()
      for level in "${project_levels[@]}"; do queries+=("/[Level=$level]"); done
      for class in ${project_classes[$i]}; do queries+=("/*/${class%.*}/${class##*.}/*"); done
      options+=(--filter-query "${queries[@]}")
    elif [ -n "${project_classes[$i]}" ]; then options+=(--filter-class ${project_classes[$i]}); fi
    code=0
    run_tests "test $name" dotnet test "$(project_file "${projects[$i]}")" --no-build -c Release "${results[@]}" -- "${options[@]}" || code=$?
    # The TRX report lists a skipped test as NotExecuted and lists nothing when the filter matched no test.
    if [ "$code" = 8 ] && [ "$zero_tests_pass" = true ] \
      && grep -qs '<UnitTestResult' "artifacts/test-results/$current_profile/$name"/*.trx; then
      prepush_skip "$name's tests: it built, but no test selected for it runs on this machine"
    elif [ "$code" != 0 ]; then
      return "$code"
    fi
    i=$((i + 1))
  done
}

prepare_backend() {
  build_argon2
  if [ "${1:-}" = with-libsodium ]; then build_libsodium; fi
  prepare keypaste.slnx
}
# The consistency project builds the CLI the desktop gates start beside the app.
prepare_desktop() {
  build_argon2
  prepare keypaste.app.slnx
  if [ "${1:-}" != screens ]; then prepare tests/Keypaste.Consistency.Tests/Keypaste.Consistency.Tests.csproj; fi
}
# Core and Infrastructure also run in the desktop's process, which has ICU and a person's culture, so their tests answer under cultures that differ in casing, numbers and calendar.
# .NET reads culture data from ICU on every platform, so Linux's answers stand for Windows' and macOS'.
test_cultures() {
  local culture
  # Classes labelled Needs=CultureFree read no culture, so only the invariant pass spends their minutes.
  [ "$(uname -s)" = Linux ] || return 0
  for culture in tr-TR de-DE ar-SA; do
    trx_options "core-$culture"
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0 KEYPASTE_TEST_CULTURE="$culture" \
      run_tests "test Core.Tests $culture" dotnet test tests/Keypaste.Core.Tests/Keypaste.Core.Tests.csproj --no-build -c Release "${results[@]}" -- --filter-not-namespace Keypaste.Core.Tests.KeePassXC --filter-not-trait Needs=CultureFree "${test_options[@]}"
  done
}
# A Core.Tests class labelled Needs=Alone, as SaveTimingTests is for holding the process's one save gate for a second at a
# time, runs in a process of its own beside the rest rather than after them in the same one.
test_backend() {
  local code=0 timing_code=0 timing_pid='' held=''
  trx_options alone
  if [ "$list" = true ]; then
    run_tests 'test Core.Tests Needs=Alone' dotnet test tests/Keypaste.Core.Tests/Keypaste.Core.Tests.csproj --no-build -c Release "${results[@]}" -- --filter-trait Needs=Alone "${test_options[@]}"
  else
    held="$(mktemp)"
    run_tests 'test Core.Tests Needs=Alone' dotnet test tests/Keypaste.Core.Tests/Keypaste.Core.Tests.csproj --no-build -c Release "${results[@]}" -- --filter-trait Needs=Alone "${test_options[@]}" > "$held" 2>&1 &
    timing_pid=$!
  fi
  trx_options solution
  run_tests 'test keypaste.slnx' dotnet test keypaste.slnx --no-build -c Release "${results[@]}" -- --filter-not-trait Needs=Alone "${test_options[@]}" || code=$?
  if [ -n "$timing_pid" ]; then
    wait "$timing_pid" || timing_code=$?
    cat "$held"
    rm -f "$held"
  fi
  [ "$code" = 0 ] || return "$code"
  [ "$timing_code" = 0 ] || return "$timing_code"
  test_cultures
}
# One process drives one headless UI thread, so Desktop.Tests runs as processes split by the times its test reports measure
# (scripts/slowest-tests.sh): the screen renderer, the rest of rendering, the item views, the other views, everything else and,
# on Linux alone, the state checks. The rendering ones are the desktop-screens profile's and the others desktop-app's.
# A trailing * takes the folders under a namespace too, whose tests would otherwise all fall to everything else.
# No shard runs ScreenExport, which only writes files for export-screenshots.py and skips without its folder.
item_views='Keypaste.Desktop.Tests.Views.Items*'
app_test_shards=(
  "--filter-class Keypaste.Desktop.Tests.Rendering.ScreenRenderer"
  "--filter-namespace Keypaste.Desktop.Tests.Rendering* --filter-not-class Keypaste.Desktop.Tests.Rendering.ScreenRenderer Keypaste.Desktop.Tests.Rendering.StateChecks Keypaste.Desktop.Tests.Rendering.ScreenExport"
  "--filter-namespace Keypaste.Desktop.Tests.Views* --filter-not-namespace $item_views"
  "--filter-not-namespace Keypaste.Desktop.Tests.Rendering* Keypaste.Desktop.Tests.Views*"
)
app_test_shard_names=(ScreenRenderer 'other rendering' 'other views' 'everything else')
app_test_shard_parts=(screens screens app app)
# StateChecks is marked Needs=LinuxOnly, so elsewhere its process would find no test to run.
if [ "$(uname -s)" = Linux ]; then
  app_test_shards+=("--filter-class Keypaste.Desktop.Tests.Rendering.StateChecks")
  app_test_shard_names+=(StateChecks)
  app_test_shard_parts+=(screens)
fi
# How many tests of Desktop.Tests are labelled Needs=Alone, the timed ones; one that is missing or skipped fails the run.
app_tests_alone=2
# Runs one part, app or screens, or both with none named.
test_desktop() {
  local part="${1:-}" shard i code=0 pids=() report
  if [ "$part" != screens ]; then
    trx_options app-windows
    run_tests 'test Desktop.Windows.Tests' dotnet test tests/Keypaste.Desktop.Windows.Tests/Keypaste.Desktop.Windows.Tests.csproj --no-build -c Release "${results[@]}" -- "${test_options[@]}"
    # Before the shards, so nothing runs beside them.
    trx_options app-alone
    run_tests 'test Desktop.Tests Needs=Alone' dotnet test tests/Keypaste.Desktop.Tests/Keypaste.Desktop.Tests.csproj --no-build -c Release "${results[@]}" -- \
      --filter-trait Needs=Alone --minimum-expected-tests "$app_tests_alone" --fail-skips on "${test_options[@]}" || code=$?
  fi
  mkdir -p artifacts/test-logs
  # Four processes are the most the 3-core macOS runner takes before they slow each other more than they gain, so its one
  # run of every shard keeps the views in one process.
  local shards=("${app_test_shards[@]}") names=("${app_test_shard_names[@]}") parts=("${app_test_shard_parts[@]}")
  if [ -z "$part" ] && [ "$(uname -s)" = Darwin ]; then
    shards[2]="--filter-namespace Keypaste.Desktop.Tests.Views*"
    names[2]=views
  else
    shards+=("--filter-namespace $item_views")
    names+=('item views')
    parts+=(app)
  fi
  # Needs=LinuxOnly marks tests that draw the same on every system, which only Linux runs.
  local elsewhere=(--filter-not-trait Needs=Alone)
  if [ "$(uname -s)" != Linux ]; then elsewhere+=(Needs=LinuxOnly); fi
  for i in "${!shards[@]}"; do
    [ -z "$part" ] || [ "${parts[$i]}" = "$part" ] || continue
    read -r -a shard <<<"${shards[$i]}"
    # Run directly: under dotnet test the test program starts no hang-dump controller, so --hangdump never fires.
    run_tests "test Desktop.Tests shard $i (${names[$i]})" dotnet artifacts/bin/Keypaste.Desktop.Tests/release/Keypaste.Desktop.Tests.dll \
      "${shard[@]}" "${elsewhere[@]}" --hangdump --hangdump-timeout 20m --hangdump-type mini --results-directory "$PWD/artifacts/test-logs/app-$i" \
      --report-xunit-trx --report-xunit-trx-filename "app-$i.trx" \
      >"artifacts/test-logs/app-$i.log" 2>&1 &
    pids[i]=$!
  done
  for i in "${!pids[@]}"; do
    wait "${pids[$i]}" || code=$?
    cat "artifacts/test-logs/app-$i.log"
    # Keep dumps on the runner because they can contain test data. Move the report alongside the other test results.
    report="artifacts/test-logs/app-$i/app-$i.trx"
    if [ -f "$report" ]; then
      mkdir -p "artifacts/test-results/$current_profile/app-shard-$i" && mv "$report" "artifacts/test-results/$current_profile/app-shard-$i/" || true
    fi
  done
  [ "$code" = 0 ] || return "$code"
  [ "$part" != screens ] || return 0
  trx_options consistency
  run_tests 'test Consistency.Tests' dotnet test tests/Keypaste.Consistency.Tests/Keypaste.Consistency.Tests.csproj --no-build -c Release "${results[@]}" -- "${test_options[@]}"
}
# The macOS install and upgrade legs run under the stock bash 3.2. Their selftests read only fixtures, so they run beside
# Processes.Tests rather than after it.
bash32_selftests=(scripts/exercise-desktop-install.sh scripts/exercise-desktop-upgrade.sh)
check_desktop_gates() {
  local work='' i code=0 selftest_code pids=()
  if [ "$(uname -s)" = Darwin ]; then
    if [ "$list" = true ]; then
      for i in "${bash32_selftests[@]}"; do run /bin/bash "$i" --selftest; done
    else
      work="$(mktemp -d)"
      for i in "${!bash32_selftests[@]}"; do
        (
          start=$SECONDS selftest_code=0
          /bin/bash "${bash32_selftests[$i]}" --selftest > "$work/$i.log" 2>&1 || selftest_code=$?
          record_timing "$start" "$selftest_code" "selftest $(basename "${bash32_selftests[$i]}" .sh) (bash 3.2)"
          exit "$selftest_code"
        ) &
        pids+=("$!")
      done
    fi
  fi
  if [ "$(uname -s)" = Linux ] && [ "${GITHUB_ACTIONS:-}" = true ]; then
    timed 'clipboard programs' run bash scripts/apt-install.sh "${clipboard_packages[@]}"
    export KEYPASTE_CLIPBOARD_TOOLS=required
  fi
  trx_options processes
  run_tests 'test Processes.Tests' dotnet test tests/Keypaste.Processes.Tests/Keypaste.Processes.Tests.csproj --no-build -c Release "${results[@]}" -- "${test_options[@]}" || code=$?
  for i in "${!pids[@]}"; do
    selftest_code=0
    wait "${pids[$i]}" || selftest_code=$?
    printf '+ /bin/bash %s --selftest\n' "${bash32_selftests[$i]}"
    cat "$work/$i.log"
    if [ "$code" = 0 ]; then code="$selftest_code"; fi
  done
  if [ -n "$work" ]; then rm -rf "$work"; fi
  [ "$code" = 0 ] || return "$code"
  # A machine with no ICU is a Linux machine; .NET on Windows and macOS uses the system's own.
  if [ "$(uname -s)" = Linux ]; then integration_script scripts/verify-no-icu.sh --unlock-and-save; fi
  check_app_gates
  check_clipboard_markers
}

# The gates that need the app to answer agents, run against the Release CLI in desktop-gates and the shipped binary in aot,
# with the app driver holding the vault as the app does.
check_app_gates() {
  limited_script 300 scripts/verify-approval-e2e.sh
  limited_script 600 scripts/verify-policy-e2e.sh
}

# What the platform clipboard offers after the app copies a secret, after its clear and after a plain copy: the
# nspasteboard.org types on macOS, Klipper's hint on X11. Windows has no reader. The readings go to the log.
# On macOS the readings use the person's own pasteboard, so a development machine reads them only when asked.
clipboard_observer=artifacts/bin/Keypaste.ClipboardObserver/release/Keypaste.ClipboardObserver
# The clipboard readings' programs and the app's libraries, and the desktops Processes.Tests runs keypaste get on.
clipboard_packages=(xvfb xclip xsel sway wl-clipboard libx11-6 libice6 libsm6 libfontconfig1)
clipboard_markers_wanted() {
  [ "${GITHUB_ACTIONS:-}" = true ] || [ "${KEYPASTE_CLIPBOARD_MARKERS:-}" = 1 ]
}
check_clipboard_markers() {
  if ! clipboard_markers_wanted; then
    echo 'verify: skip clipboard markers; a runner reads them, or set KEYPASTE_CLIPBOARD_MARKERS=1'
    return 0
  fi
  case "$(uname -s)" in
    Darwin)
      timed 'clipboard markers' run bash scripts/verify-clipboard-markers.sh "$PWD/$clipboard_observer" artifacts/clipboard-markers
      ;;
    Linux)
      timed 'clipboard markers' run on_own_display bash scripts/verify-clipboard-markers.sh "$PWD/$clipboard_observer" artifacts/clipboard-markers
      ;;
  esac
}
# An X server of its own, so the readings never touch a desktop's clipboard, stopped once the command ends.
on_own_display() {
  local server code=0 _
  if [ -e /tmp/.X99-lock ] || [ -e /tmp/.X11-unix/X99 ]; then
    echo "::error::display :99 is already taken, so the readings would not be this gate's own"
    return 1
  fi
  mkdir -p artifacts/gates
  Xvfb :99 -screen 0 1280x800x24 >artifacts/gates/xvfb.log 2>&1 &
  server=$!
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    if [ -e /tmp/.X11-unix/X99 ] || ! kill -0 "$server" 2>/dev/null; then break; fi
    sleep 0.5
  done
  if ! kill -0 "$server" 2>/dev/null || [ ! -e /tmp/.X11-unix/X99 ]; then
    echo "::error::Xvfb did not start on :99:"
    cat artifacts/gates/xvfb.log
    kill "$server" 2>/dev/null || true
    return 1
  fi
  DISPLAY=:99 "$@" || code=$?
  kill "$server" 2>/dev/null || true
  wait "$server" 2>/dev/null || true
  return "$code"
}

# Every shell script in the repository, found rather than listed so a new one cannot miss shellcheck or its selftest.
shell_scripts=(scripts/*.sh scripts/*/*.sh packaging/linux/AppRun)
# Each test of a release script that is a whole script, run with no arguments, so it has no flag to find it by.
selftests=(
  scripts/verify-release-destination.sh scripts/verify-release-preflight.sh scripts/verify-green-gates.sh
  scripts/verify-release-matrix.sh scripts/verify-release-completion.sh
)
# Then each script that answers --selftest itself, in a case arm or a test of its first argument.
for script in "${shell_scripts[@]}"; do
  if grep -qE '^[[:space:]]*--selftest\)|"\$\{1:-\}" = "?--selftest"?' "$script"; then selftests+=("$script --selftest"); fi
done
unset script

check_scripts() {
  local script work i code first_code=0 failed=()
  for script in "${shell_scripts[@]}"; do run bash -n "$script"; done
  if [ "$list" = true ]; then
    # shellcheck disable=SC2086
    for script in "${selftests[@]}"; do run bash $script; done
    return
  fi
  work="$(mktemp -d)"
  for i in "${!selftests[@]}"; do
    (
      code=0 start=$SECONDS
      # shellcheck disable=SC2086
      bash ${selftests[$i]} > "$work/$i.log" 2>&1 || code=$?
      echo "$code" > "$work/$i.code"
      record_timing "$start" "$code" "selftest $(basename "${selftests[$i]%% *}" .sh)"
    ) &
  done
  wait
  for i in "${!selftests[@]}"; do
    printf '+ bash %s\n' "${selftests[$i]}"
    cat "$work/$i.log"
    code="$(cat "$work/$i.code")"
    if [ "$code" != 0 ]; then
      failed+=("${selftests[$i]} (exit $code)")
      if [ "$first_code" = 0 ]; then first_code="$code"; fi
    fi
  done
  rm -rf "$work"
  if [ "${#failed[@]}" -gt 0 ]; then
    printf 'failed selftest: %s\n' "${failed[@]}" >&2
    return "$first_code"
  fi
}

host_root() {
  case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*) pwd -W 2>/dev/null || pwd ;;
    *) pwd ;;
  esac
}

scripts_in_container() {
  [ "${VERIFY_SCRIPTS_NATIVE:-}" != 1 ] || return 1
  case "$(uname -s)" in MINGW*|MSYS*|CYGWIN*) ;; *) return 1 ;; esac
  command -v docker >/dev/null 2>&1 || return 1
  # A linked worktree keeps its history outside the mount, and the release matrix reads history.
  [ -d .git ]
}

scripts_image=keypaste-verify-scripts

profile_scripts() {
  if ! scripts_in_container; then check_scripts; return; fi
  timed 'scripts image' run docker build -q -t "$scripts_image" scripts/container
  timed 'scripts in container' run env MSYS_NO_PATHCONV=1 docker run --rm --user 1000:1000 -e HOME=/tmp -e VERIFY_SCRIPTS_NATIVE=1 \
    -e GIT_CONFIG_COUNT=1 -e GIT_CONFIG_KEY_0=safe.directory -e GIT_CONFIG_VALUE_0=/repo \
    -v "$(host_root):/repo:ro" -w /repo "$scripts_image" bash scripts/verify.sh scripts
  if [ "$list" = true ]; then check_scripts; fi
}

# The pinned image that carries shellcheck and actionlint.
lint_image=rhysd/actionlint@sha256:b1934ee5f1c509618f2508e6eb47ee0d3520686341fec936f3b79331f9315667
profile_workflows() {
  local root
  root="$(host_root)"
  timed actionlint run env MSYS_NO_PATHCONV=1 docker run --rm -v "$root:/repo:ro" -w /repo "$lint_image" -color
  timed shellcheck run env MSYS_NO_PATHCONV=1 docker run --rm -v "$root:/repo:ro" -w /repo --entrypoint shellcheck \
    "$lint_image" "${shell_scripts[@]}"
}

# GNU timeout's work for a macOS runner without coreutils, with the perl macOS ships: TERM to the command's process
# group past $1 seconds, KILL 10 seconds later, and exit 124.
# shellcheck disable=SC2016 # Perl expands its own variables, not bash.
perl_limit='
  use POSIX ":sys_wait_h";
  my ($seconds, @command) = @ARGV;
  my $pid = fork() // die "fork: $!\n";
  if ($pid == 0) { setpgrp(0, 0); exec { $command[0] } @command or exit 127; }
  $SIG{ALRM} = sub {
    print STDERR "limit: sending signal TERM to command after ${seconds}s\n";
    kill "TERM", -$pid;
    for (1 .. 10) { last if waitpid($pid, WNOHANG) > 0; sleep 1; }
    kill "KILL", -$pid;
    waitpid($pid, 0);
    exit 124;
  };
  alarm $seconds;
  waitpid($pid, 0);
  exit($? & 127 ? 128 + ($? & 127) : $? >> 8);
'
gnu_timeout() {
  "$timeout_command" --version 2>/dev/null | grep -F 'GNU coreutils' >/dev/null
}
# Runs $2... and ends it past $1 seconds.
within() {
  local seconds="$1"
  shift
  if gnu_timeout; then
    "$timeout_command" --verbose --kill-after=10s "${seconds}s" "$@"
  else
    perl -e "$perl_limit" "$seconds" "$@"
  fi
}

# A gate writes to a file, so a process it leaves running on Windows cannot hold the step open past its time limit.
limited_script() {
  local seconds="$1" log code=0 name start=$SECONDS
  shift
  name="$(basename "$1" .sh)"
  log="artifacts/gates/$name.log"
  mkdir -p artifacts/gates
  run within "$seconds" bash "$@" >"$log" 2>&1 || code=$?
  cat "$log"
  record_timing "$start" "$code" "$name"
  return "$code"
}
integration_script() {
  limited_script 480 "$@"
}

# dotnet format runs no build and reads only the projects it is given; Core is in both solutions.
profile_format() {
  local target name
  for target in keypaste.slnx keypaste.app.slnx tests/Keypaste.Consistency.Tests/Keypaste.Consistency.Tests.csproj; do
    name="$(basename "${target%.*}")"
    timed "restore $name" run dotnet restore "$target" --locked-mode
    timed "format $name" run dotnet format "$target" --no-restore --verify-no-changes --exclude third_party/
  done
}

# The build servers would otherwise stay resident after a development machine's check, even a failed one.
stop_build_servers=false
stop_build_servers_on_exit() {
  stop_build_servers=true
}
profile_compile() {
  stop_build_servers_on_exit
  argon2=false
  prepare_backend
  prepare_desktop
  profile_format
}

# The fully qualified test classes file $1 declares, when it holds a test: its file-scoped namespace and each top-level
# class.
test_classes_of() {
  local namespace
  grep -qE '^[[:space:]]*\[(Fact|Theory)' "$1" || return 0
  namespace="$(sed -nE 's/^namespace ([A-Za-z0-9_.]+);.*/\1/p' "$1" | head -n 1)"
  [ -n "$namespace" ] || return 0
  sed -nE 's/^(public |internal )?((sealed|static|abstract|partial) )*class ([A-Za-z0-9_]+).*/\4/p' "$1" | sed "s/^/$namespace./"
}

# The solution that holds C# file $1's project, else that project, else nothing.
format_target_of() {
  local project
  project="$(cut -d / -f 1-2 <<<"$1")"
  project="$project/${project##*/}.csproj"
  if grep -qF "\"$project\"" keypaste.slnx; then echo keypaste.slnx
  elif grep -qF "\"$project\"" keypaste.app.slnx; then echo keypaste.app.slnx
  elif [ -f "$project" ]; then echo "$project"
  fi
}

prepush_skip() { printf 'verify: skip %s\n' "$*"; }

prepush_shellcheck() {
  [ "$#" -gt 0 ] || return 0
  # The pinned image first, so a local verdict is CI's; an installed copy is a fallback whose version may differ.
  if docker info >/dev/null 2>&1; then
    timed shellcheck run env MSYS_NO_PATHCONV=1 docker run --rm -v "$(host_root):/repo:ro" -w /repo --entrypoint shellcheck "$lint_image" -x "$@"
  elif command -v shellcheck >/dev/null 2>&1; then
    printf 'verify: Docker is not running, so shellcheck %s installed here stands in for the pinned %s\n' \
      "$(shellcheck --version | sed -n 's/^version: //p')" "$lint_image"
    timed shellcheck run shellcheck -x "$@"
  else
    prepush_skip "shellcheck $*: no shellcheck installed and Docker is not running; ci's checks job runs it"
  fi
}
prepush_actionlint() {
  [ "$#" -gt 0 ] || return 0
  if docker info >/dev/null 2>&1; then
    timed actionlint run env MSYS_NO_PATHCONV=1 docker run --rm -v "$(host_root):/repo:ro" -w /repo "$lint_image" -color "$@"
  elif command -v actionlint >/dev/null 2>&1; then
    printf 'verify: Docker is not running, so actionlint %s installed here stands in for the pinned %s\n' \
      "$(actionlint -version | head -n 1)" "$lint_image"
    timed actionlint run actionlint "$@"
  else
    prepush_skip "actionlint $*: no actionlint installed and Docker is not running; ci's checks job runs it"
  fi
}

# Each project directory a project file references for its assembly, not as a program it builds to start, as
# "<project> <referenced>" lines.
project_references() {
  local file directory include root
  root="$(pwd -P)"
  for file in $(git ls-files 'src/*.csproj' 'tests/*.csproj' 'third_party/*.csproj'); do
    directory="${file%/*}"
    sed -n '/ReferenceOutputAssembly="false"/!s/.*<ProjectReference Include="\([^"]*\)".*/\1/p' "$file" | while IFS= read -r include; do
      include="$(cd "$directory/${include%/*}" && pwd -P)"
      echo "$directory ${include#"$root"/}"
    done
  done
}
# The test projects compiled against any of the directories read, one a line: each one that is a test project, and each test
# project that references one, directly or through other projects.
test_projects_using() {
  local references found project referenced grew=true
  found=" $(tr '\n' ' ')"
  references="$(project_references)"
  while [ "$grew" = true ]; do
    grew=false
    while read -r project referenced; do
      case "$found" in *" $project "*) continue ;; *" $referenced "*) found="$found$project "; grew=true ;; esac
    done <<<"$references"
  done
  for project in $found; do
    case "$project" in tests/*.Tests) echo "$project" ;; esac
  done
}

# Where prepush records the commit it last passed at, which dev.sh compares with the commit it pushes.
prepush_record=artifacts/prepush/passed-at
# The trees that passed, by hash, so a rebase onto the same code or a reworded message checks nothing again.
prepush_trees=artifacts/prepush/passed-trees
tree_passed() { grep -qx "$1" "$prepush_trees" 2>/dev/null; }
record_tree() { mkdir -p "${prepush_trees%/*}"; tree_passed "$1" || echo "$1" >> "$prepush_trees"; }
prepush_areas=''
planned_area() { grep -qx "$1=true" <<<"$prepush_areas"; }

# The build of each solution the plan says the change affects.
prepush_build() {
  if planned_area backend; then prepare keypaste.slnx; else prepush_skip 'backend build: the change plans no backend'; fi
  if planned_area desktop; then
    prepare keypaste.app.slnx
    prepare tests/Keypaste.Consistency.Tests/Keypaste.Consistency.Tests.csproj
  else
    prepush_skip 'desktop build: the change plans no desktop'
  fi
}

# Only what the change since the merge-base with origin/main, or with the release branch it came from, touches, the
# working tree included; ci runs the rest.
profile_prepush() {
  local base from paths path class target name script selftest words product notices=false
  local changed=() shells=() workflows=() classes=() own_selftests=() format_files=() format_targets=() included=()
  stop_build_servers_on_exit
  base="$(bash scripts/plan.sh --branch-base)" || return 1
  from="${base#*$'\t'}" base="${base%%$'\t'*}"
  if [ "$list" != true ] && [ -z "$(git status --porcelain)" ] && tree_passed "$(git rev-parse 'HEAD^{tree}')"; then
    prepush_skip "$(git rev-parse --short HEAD): its tree passed before"
    mkdir -p "${prepush_record%/*}"
    git rev-parse HEAD > "$prepush_record"
    return 0
  fi
  paths="$(mktemp)"
  { git diff --name-only --no-renames "$base"; git ls-files --others --exclude-standard; } | sort -u > "$paths"
  while IFS= read -r path; do changed+=("$path"); done < "$paths"
  echo "prepush: ${#changed[@]} paths changed since $(git rev-parse --short "$base"), the merge-base with $from"
  prepush_areas="$(bash scripts/plan.sh --paths "$paths")" || { rm -f "$paths"; return 1; }
  rm -f "$paths"

  for path in ${changed[@]+"${changed[@]}"}; do
    [ -f "$path" ] || continue
    case "$path" in
      *.sh|*.command|packaging/linux/AppRun) shells+=("$path") ;;
      .github/workflows/*.yml) workflows+=("$path") ;;
      third_party/*) ;;
      *.cs) format_files+=("$path") ;;
    esac
    case "$path" in
      tests/*.cs) for class in $(test_classes_of "$path"); do classes+=("$class"); done ;;
      # The test classes named after a changed source file.
      src/*.cs)
        name="$(basename "$path" .cs)"
        for target in $(git ls-files "tests/*/${name}Tests.cs"); do
          for class in $(test_classes_of "$target"); do classes+=("$class"); done
        done
        ;;
    esac
    # What ci's rules job checks: how the workflows, the solutions and the projects run and build what they name.
    case "$path" in .github/*|scripts/*|*.slnx|*.csproj) classes+=(Keypaste.Core.Tests.WorkflowRulesTests Keypaste.Core.Tests.ScriptRulesTests) ;; esac
    # A document may hold a script's last mention.
    case "$path" in *.md) classes+=(Keypaste.Core.Tests.ScriptRulesTests) ;; esac
    case "$path" in tests/*.cs) classes+=(Keypaste.Core.Tests.TestLabelRulesTests) ;; esac
    # What restore resolves, and so what THIRD_PARTY_NOTICES.md must list, which only packaging checks otherwise.
    case "$path" in Directory.Packages.props|*packages.lock.json|*.csproj|global.json) notices=true ;; esac
    script="$path"
    if [ "$path" = scripts/plan-areas.txt ]; then script=scripts/plan.sh; fi
    # A release record changes only the definition, which verify-release-matrix.sh holds to the pages and workflows.
    if [ "$path" = release-targets.json ]; then script=scripts/verify-release-matrix.sh; fi
    for selftest in "${selftests[@]}"; do
      if [ "${selftest%% *}" = "$script" ]; then own_selftests+=("$selftest"); fi
    done
  done

  for script in ${shells[@]+"${shells[@]}"}; do timed "bash -n $script" run bash -n "$script"; done
  prepush_shellcheck ${shells[@]+"${shells[@]}"}
  prepush_actionlint ${workflows[@]+"${workflows[@]}"}
  for selftest in ${own_selftests[@]+"${own_selftests[@]}"}; do
    read -r -a words <<<"$selftest"
    timed "selftest $(basename "${words[0]}" .sh)" run bash "${words[@]}"
  done
  if [ "${#own_selftests[@]}" -eq 0 ]; then prepush_skip 'selftests: no changed script has one'; fi

  for path in ${format_files[@]+"${format_files[@]}"}; do
    target="$(format_target_of "$path")"
    if [ -z "$target" ]; then prepush_skip "format $path: no project holds it"; continue; fi
    case " ${format_targets[*]:-} " in *" $target "*) ;; *) format_targets+=("$target") ;; esac
  done
  for target in ${format_targets[@]+"${format_targets[@]}"}; do
    included=()
    for path in "${format_files[@]}"; do
      if [ "$(format_target_of "$path")" = "$target" ]; then included+=("$path"); fi
    done
    name="$(basename "${target%.*}")"
    timed "restore $name" run dotnet restore "$target" --locked-mode
    timed "format $name" run dotnet format "$target" --no-restore --verify-no-changes --include "${included[@]}"
  done
  if [ "${#format_files[@]}" -eq 0 ]; then prepush_skip 'format: no C# file changed'; fi

  for class in $(printf '%s\n' ${classes[@]+"${classes[@]}"} | sort -u); do
    case "$class:$(uname -s)" in
      Keypaste.Desktop.Windows.Tests.*:MINGW*|Keypaste.Desktop.Windows.Tests.*:MSYS*) ;;
      Keypaste.Desktop.Windows.Tests.*) prepush_skip "$class: it runs on Windows"; continue ;;
    esac
    add_target "$class"
  done
  # The Unit and Rules tests of every test project compiled against a changed project run too, since they are quick and
  # catch what a change breaks beyond the classes it names.
  project_levels=(Unit Rules)
  if planned_area docs_only; then
    prepush_skip 'Unit and Rules tests: the change is documents alone'
  else
    for path in $(printf '%s\n' ${changed[@]+"${changed[@]}"} | cut -d / -f 1-2 | sort -u | test_projects_using); do
      git grep -qE '\[Trait\("Level", "(Unit|Rules)"\)\]' -- "$path/*.cs" || continue
      # Browser's tests need the libsodium build, so they sweep only for Browser's own change; ci runs them for the rest.
      if [ "$path" = tests/Keypaste.Browser.Tests ] && ! grep -qE '^(src/Keypaste\.Browser|tests/Keypaste\.Browser\.Tests)/' <<< "$(printf '%s\n' "${changed[@]}")"; then prepush_skip "$path's Unit and Rules tests: the change leaves Browser alone, and ci runs them"; continue; fi
      case "$path:$(uname -s)" in
        tests/Keypaste.Desktop.Windows.Tests:MINGW*|tests/Keypaste.Desktop.Windows.Tests:MSYS*) ;;
        tests/Keypaste.Desktop.Windows.Tests:*) prepush_skip "$path's Unit and Rules tests: they run on Windows"; continue ;;
      esac
      add_target "$path"
      level_projects+=("$path")
    done
  fi
  # The App and the CLI derive with the libargon2 they carry only when it is built before them, and only a test runs them.
  if [ "${#projects[@]}" -gt 0 ]; then build_argon2; fi
  argon2=false
  prepush_build
  if [ "$notices" = true ] && planned_area backend && planned_area desktop; then
    for product in cli desktop; do timed "notices $product" run bash scripts/third-party-notices.sh check "$product" THIRD_PARTY_NOTICES.md; done
  elif [ "$notices" = true ]; then
    prepush_skip 'notices: the change does not build both solutions; packaging checks them'
  fi
  if planned_area extension; then prepush_skip 'extension: ci builds and tests it with Node and real browsers'; fi
  if planned_area packaging; then prepush_skip 'packaging: ci packages every target'; fi
  if [ "${#projects[@]}" -gt 0 ]; then
    prepare_projects
    # A changed class may hold only tests that skip on this system, as a Windows-only one does elsewhere.
    zero_tests_pass=true
    test_projects
  else
    prepush_skip 'tests: no changed file names a test class or compiles into a test project'
  fi
  prepush_skip 'whole suites, the cultures, integration, the gates and the other operating systems: ci runs them'

  if [ "$list" = true ]; then return; fi
  if [ -n "$(git status --porcelain)" ]; then
    echo 'prepush: passed with uncommitted changes, so it records no commit; commit, then run it again'
  else
    mkdir -p "${prepush_record%/*}"
    git rev-parse HEAD > "$prepush_record"
    record_tree "$(git rev-parse 'HEAD^{tree}')"
  fi
}

# Every Core test under each culture, the culture-free classes the per-push cultures leave out among them.
profile_cultures_full() {
  local culture
  [ "$(uname -s)" = Linux ] || { echo 'cultures-full runs on Linux, whose ICU answers for every platform' >&2; return 1; }
  add_target tests/Keypaste.Core.Tests
  prepare_projects
  for culture in tr-TR de-DE ar-SA; do
    trx_options "core-$culture"
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=0 KEYPASTE_TEST_CULTURE="$culture" \
      run_tests "test Core.Tests $culture" dotnet test tests/Keypaste.Core.Tests/Keypaste.Core.Tests.csproj --no-build -c Release "${results[@]}" -- --filter-not-namespace Keypaste.Core.Tests.KeePassXC "${test_options[@]}"
  done
}

# The test classes labelled Needs=Stress, whose repetition counts KEYPASTE_TEST_SCALE scales, run at the scale the
# environment sets.
profile_scaled() {
  local file
  for file in $(git grep -l '\[Trait("Needs", "Stress")\]' -- 'tests/*.cs'); do add_target "$(cut -d / -f 1-2 <<<"$file")"; done
  [ "${#projects[@]}" -gt 0 ] || { echo 'scaled: no test class is labelled Needs=Stress' >&2; return 1; }
  project_filter=(--filter-trait Needs=Stress)
  echo "scaled: KEYPASTE_TEST_SCALE=${KEYPASTE_TEST_SCALE:-} (unset is 1)"
  profile_test
}

# The shipped binaries' own checks (run injection and signals, MCP over stdio, approval, policy, the log chain) run against
# the AOT build in ci's aot job and against each published binary in release.yml.
check_integration() {
  integration_script scripts/verify-demo.sh
}

backend_prepared=false
profile_backend() {
  if [ "$phase" = all ]; then
    prepare_backend with-libsodium
  elif [ "$phase" = prepare-only ]; then
    prepare_backend
  fi
  backend_prepared=true
  if [ -n "$log_dir" ]; then : > "$log_dir/backend.prepared"; fi
  if [ "$phase" != prepare-only ]; then test_backend; fi
}
desktop_prepared=false
profile_desktop() {
  if [ "$phase" != test-only ]; then
    prepare_desktop
    desktop_prepared=true
    if [ -n "$log_dir" ]; then : > "$log_dir/desktop.prepared"; fi
  fi
  if [ "$phase" != prepare-only ]; then test_desktop; fi
}
profile_desktop_app() {
  if [ "$phase" != test-only ]; then prepare_desktop; fi
  if [ "$phase" != prepare-only ]; then test_desktop app; fi
}
profile_desktop_screens() {
  if [ "$phase" != test-only ]; then prepare_desktop screens; fi
  if [ "$phase" != prepare-only ]; then test_desktop screens; fi
}

profile_test() {
  export MSBUILDDISABLENODEREUSE=1
  stop_build_servers_on_exit
  prepare_projects
  test_projects
}
# The browser host gate starts the CLI's relay, which loads the shared libsodium from beside it, and the fake browser.
prepare_browser_host() {
  build_libsodium
  prepare src/Keypaste.Cli/Keypaste.Cli.csproj
  prepare tests/Keypaste.FakeBrowser/Keypaste.FakeBrowser.csproj
}
profile_desktop_gates() {
  if [ "$phase" != test-only ] && [ "$desktop_prepared" = false ] \
    && { [ -z "$log_dir" ] || [ ! -e "$log_dir/desktop.prepared" ]; }; then
    prepare_desktop
  fi
  if [ "$phase" != test-only ]; then prepare_browser_host; fi
  if [ "$phase" != prepare-only ]; then check_desktop_gates; fi
}
profile_integration() {
  if [ "$phase" != test-only ] && [ "$backend_prepared" = false ] \
    && { [ -z "$log_dir" ] || [ ! -e "$log_dir/backend.prepared" ]; }; then
    prepare_backend
  fi
  if [ "$phase" != prepare-only ]; then check_integration; fi
}
profile_compat() {
  if [ "$phase" != test-only ]; then prepare_backend; fi
  export KP_COMPAT_PASSWORD=keypaste-local-compat-fixture
  timed make-compat-fixture run bash scripts/make-compat-fixture.sh artifacts/compat/local.kdbx
  timed verify-keepassxc-compat run bash scripts/verify-keepassxc-compat.sh artifacts/compat/local.kdbx
  timed verify-keepassxc-writeback run bash scripts/verify-keepassxc-writeback.sh artifacts/compat/local-writeback.kdbx
  if [ "$phase" != test-only ]; then
    trx_options core-keepassxc
    KEYPASTE_KEEPASSXC=required run_tests 'test Core.Tests KeePassXC' dotnet test tests/Keypaste.Core.Tests/Keypaste.Core.Tests.csproj --no-build -c Release "${results[@]}" -- --filter-namespace Keypaste.Core.Tests.KeePassXC "${test_options[@]}"
  fi
  prepare tests/Keypaste.AppDriver/Keypaste.AppDriver.csproj
  timed verify-keepassxc-keyfile run bash scripts/verify-keepassxc-keyfile.sh artifacts/compat/local-keyfile.kdbx
  timed verify-keepassxc-xml-attach run bash scripts/verify-keepassxc-xml-attach.sh artifacts/compat/local-xml-attach
}

profile_tools() {
  prepare_backend
  integration_script scripts/verify-real-tools.sh
  integration_script scripts/verify-env-readers.sh
}

# The AOT binary, which Windows names keypaste.exe.
aot_binary() {
  if [ -f "$KEYPASTE_BIN.exe" ]; then echo "$KEYPASTE_BIN.exe"; else echo "$KEYPASTE_BIN"; fi
}

publish_aot() {
  local log="$1"
  shift
  mkdir -p "$(dirname "$log")"
  dotnet publish src/Keypaste.Cli/Keypaste.Cli.csproj "$@" 2>&1 | tee "$log"
}

# Each check returns at its first failure, since errexit does not reach inside a timed command.
prove_aot() {
  local out="$1" version="$2" bin stray printed
  # Verification scripts otherwise fall back to the JIT build when an override is missing.
  rm -rf artifacts/bin
  [ -x "$KEYPASTE_BIN" ] || [ -x "$KEYPASTE_BIN.exe" ] || { echo "::error::no AOT keypaste at $KEYPASTE_BIN"; return 1; }
  bin="$(aot_binary)"
  for stray in "$out"/*.dll "$out"/*.runtimeconfig.json; do
    # The libargon2 Windows carries beside keypaste is native.
    if [ "$(basename "$stray")" = argon2.dll ]; then continue; fi
    if [ -e "$stray" ]; then echo "::error::$stray exists, so this is a JIT apphost, not AOT"; return 1; fi
  done
  for stray in "$out"/libsodium*; do
    if [ -e "$stray" ]; then echo "::error::$stray exists beside keypaste, which links libsodium"; return 1; fi
  done
  printed="$("$bin" --version)" || return 1
  echo "$printed"
  if [ -n "$version" ] && [ "$printed" != "$version" ]; then
    echo "::error::the binary reports '$printed', and the release is '$version'"
    return 1
  fi
  if command -v file >/dev/null 2>&1; then file "$bin" || return 1; fi
}

# keypaste derives with the libargon2 beside it on Windows and macOS and the system's on Linux, which its doctor names.
require_doctor_argon2() {
  local rid="$1" bin code=0 report argon2 carried where
  bin="$(aot_binary)"
  report="artifacts/gates/aot-doctor.json"
  mkdir -p artifacts/gates
  "$bin" doctor --json >"$report" || code=$?
  if [ "$code" -ne 0 ] && [ "$code" -ne 7 ]; then echo "::error::keypaste doctor exited $code"; return 1; fi
  argon2="$(jq -c '.[] | select(.area == "argon2")' "$report" | tr -d '\r')" || return 1
  echo "$argon2"
  if [ "$(jq -r .status <<<"$argon2")" != ok ]; then
    echo "::error::keypaste derived Argon2 in managed code: $(jq -r .says <<<"$argon2")"
    return 1
  fi
  carried="$(bash scripts/build-argon2.sh --name "$rid")" || return 1
  where="$(jq -r '.where // ""' <<<"$argon2")" || return 1
  if [ -n "$carried" ]; then
    case "$where" in
      *"$carried") ;;
      *) echo "::error::keypaste derived Argon2 with ${where:-a system library}, not the $carried beside it"; return 1 ;;
    esac
  fi
}

# Without KEYPASTE_RELEASE_VERSION, ci's aot job's checks; with it, release.yml's on each target it builds.
# KEYPASTE_RID, the RID a workflow's matrix names, must be this machine's. --prepare-only publishes and runs every gate but
# KeePassXC's, and --test-only runs KeePassXC's on the binary already in artifacts/release/<rid>, so a Linux binary built
# on Ubuntu 22.04 for its glibc floor is read by the KeePassXC 2.7 only Ubuntu 24.04 packages (docs/security-model.md law 14).
profile_aot() {
  local rid out version="${KEYPASTE_RELEASE_VERSION:-}"
  if [ "${KEYPASTE_RELEASE_VERSION+set}" = set ] && [ -z "$version" ]; then
    echo '::error::KEYPASTE_RELEASE_VERSION is set and empty, so this would build no release version' >&2
    return 1
  fi
  rid="${KEYPASTE_RID:-$(host_rid)}"
  require_host_rid "$rid"
  out="artifacts/release/$rid"
  export KEYPASTE_BIN="$out/keypaste"
  # The Alpine floor installs the archive into an empty home. Test that copy even if the build tree is mounted.
  if [ "$rid" = linux-musl-x64 ] && [ "$phase" = test-only ]; then
    export KEYPASTE_BIN="$HOME/.local/bin/keypaste"
    [ -x "$KEYPASTE_BIN" ] || { echo "::error::no installed CLI at $KEYPASTE_BIN"; return 1; }
  fi
  if [ "$phase" != test-only ]; then publish_and_check_aot "$rid" "$out" "$version"; fi
  if [ "$phase" != prepare-only ]; then check_aot_keepassxc "$version"; fi
}

publish_and_check_aot() {
  local rid="$1" out="$2" version="$3" log publish_options=()
  log="artifacts/aot/publish-cli-$rid.log"
  # Windows and macOS carry it beside keypaste; Linux finds the system's.
  timed libargon2 run bash scripts/build-argon2.sh "$rid"
  # Linked into keypaste, which a publish without it refuses.
  timed libsodium run bash scripts/build-libsodium.sh "$rid"
  # Adding -r here narrows the RID set and invalidates the multi-RID lock file.
  timed 'restore keypaste' run dotnet restore keypaste.slnx --locked-mode
  case "$version" in *-*) publish_options+=("-p:VersionSuffix=${version#*-}") ;; esac
  timed 'publish keypaste (NativeAOT)' run publish_aot "$log" -c Release -r "$rid" --no-restore -o "$out" ${publish_options[@]+"${publish_options[@]}"}
  timed verify-aot-trim run bash scripts/verify-aot-trim.sh "$log"
  timed 'prove AOT' run prove_aot "$out" "$version"
  if [ -n "$version" ]; then timed 'doctor names libargon2' run require_doctor_argon2 "$rid"; fi
  # The NaCl box gives its known answers with the libsodium linked into it.
  timed 'keypaste --selftest' run "$(aot_binary)" --selftest

  timed verify-mcp-stdio run bash scripts/verify-mcp-stdio.sh
  timed verify-log-chain run bash scripts/verify-log-chain.sh
  # musl has no desktop app, and the demo pages and the app gates need the app driver to hold the vault as the app does.
  case "$rid" in linux-musl-*) return 0 ;; esac
  limited_script 480 scripts/verify-demo.sh
  # Built after prove_aot empties artifacts/bin; it builds the App and Core, never a JIT keypaste a gate could fall back to.
  prepare tests/Keypaste.AppDriver/Keypaste.AppDriver.csproj
  KEYPASTE_APP_DRIVER=artifacts/bin/Keypaste.AppDriver/release/Keypaste.AppDriver check_app_gates
}

# Every built target must pass the real KeePassXC compatibility gate (docs/security-model.md law 14).
check_aot_keepassxc() {
  local version="$1"
  export KP_COMPAT_PASSWORD=ci-master-pw
  timed make-compat-fixture run bash scripts/make-compat-fixture.sh artifacts/compat/aot.kdbx
  timed verify-keepassxc-compat run bash scripts/verify-keepassxc-compat.sh artifacts/compat/aot.kdbx
  timed verify-keepassxc-writeback run bash scripts/verify-keepassxc-writeback.sh artifacts/compat/aot-writeback.kdbx
  # Keyfiles reach XmlSerializer, which trimming can remove; only the AOT binary shows it. ci's aot jobs run these
  # gates for linux-x64, and a release build runs the ones above for every target it packages.
  if [ -z "$version" ]; then
    timed verify-keepassxc-xml-attach run bash scripts/verify-keepassxc-xml-attach.sh artifacts/compat/aot-xml-attach
    timed verify-keepassxc-keyfile run bash scripts/verify-keepassxc-keyfile.sh artifacts/compat/aot-keyfile.kdbx --cli-only
  fi
}

# The extension's own commands run in its folder.
in_extension() {
  (cd extension && "$@")
}
# The zips' bytes depend on Node's zlib, so the workflow pins Node exactly; their hashes go to the log.
build_extension() {
  in_extension npm ci --no-audit --no-fund && in_extension node build.js && sha256sum artifacts/extension/*.zip
}
prepare_extension() {
  timed 'extension build' run build_extension
  timed 'extension lint' run in_extension npm run lint
  timed 'playwright browsers' run in_extension npx playwright install --with-deps "$@"
}
check_extension_browsers() {
  timed verify-extension-load run bash scripts/verify-extension-load.sh
  timed verify-browser-fill run bash scripts/verify-browser-fill.sh
}
profile_extension() {
  prepare_extension chromium firefox
  timed 'extension tests' run in_extension npx playwright test --retries=0
  check_extension_browsers
}
profile_extension_browsers() {
  # Both scripts fetch their own pinned Firefox ESR.
  prepare_extension chromium
  check_extension_browsers
}

planned=()
is_planned() {
  case " ${planned[*]:-} " in *" $1 "*) return 0 ;; *) return 1 ;; esac
}

plan_profiles() {
  local p reached=false
  [ -n "$from" ] || reached=true
  for p in "${sequence[@]}"; do
    if [ "$p" = "$from" ]; then reached=true; fi
    if [ "$reached" = false ]; then
      printf 'verify: skip %-13s before --from %s\n' "$p" "$from"
    else
      planned+=("$p")
    fi
  done
  printf 'verify: skip %-13s needs an installed KeePassXC; run it by name\n' compat
  printf 'verify: skip %-13s needs the real AI tools installed; run it by name\n' tools
}

# A development machine may keep global.json's SDK in ~/.dotnet beside a newer one on PATH, which global.json refuses.
use_pinned_sdk() {
  local version
  version="$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' global.json | head -n 1)"
  if command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -F "$version [" >/dev/null; then return; fi
  [ -d "$HOME/.dotnet/sdk/$version" ] || return 0
  export DOTNET_ROOT="$HOME/.dotnet" PATH="$HOME/.dotnet:$PATH"
  echo "verify: using SDK $version from ~/.dotnet"
}

require_tools() {
  local tool
  for tool in "$@"; do
    command -v "$tool" >/dev/null || { echo "missing $tool; use Git Bash on Windows" >&2; exit 1; }
  done
}
require_gnu_timeout() {
  require_tools "$timeout_command"
  if ! gnu_timeout; then
    echo 'GNU timeout is required: use Git Bash on Windows or coreutils on macOS.' >&2
    exit 1
  fi
}
require_for() {
  case "$1" in
    workflows) require_tools docker ;;
    scripts) if scripts_in_container; then require_tools docker; else require_tools git jq; fi ;;
    integration) require_tools dotnet git jq; require_gnu_timeout ;;
    desktop-gates)
      require_tools dotnet git jq
      require_gnu_timeout
      if [ "$(uname -s)" = Linux ] && [ "${GITHUB_ACTIONS:-}" != true ] && clipboard_markers_wanted; then require_tools Xvfb xclip; fi
      ;;
    aot)
      if [ "$phase" = test-only ]; then require_tools git jq; else require_tools dotnet git jq; fi
      # release.yml's macOS build installs nothing to time its gates.
      gnu_timeout || require_tools perl
      if [ "$phase" != prepare-only ]; then
        command -v "${KPXC_CLI:-keepassxc-cli}" >/dev/null || { echo 'set KPXC_CLI to an installed keepassxc-cli' >&2; exit 1; }
      fi
      ;;
    extension|extension-browsers) require_tools dotnet git jq node npm npx sha256sum ;;
    tools)
      require_tools dotnet git jq
      require_gnu_timeout
      for tool in claude codex gemini devin; do
        command -v "$tool" >/dev/null || { echo "missing $tool; put the real AI tools on PATH with scripts/install-real-tools.sh" >&2; exit 1; }
      done
      ;;
    compat)
      require_tools dotnet git
      command -v "${KPXC_CLI:-keepassxc-cli}" >/dev/null || { echo 'set KPXC_CLI to an installed keepassxc-cli' >&2; exit 1; }
      ;;
    *) require_tools dotnet git ;;
  esac
}

execute_profile() {
  local p="$1" start=$SECONDS code built=''
  case "$p" in
    integration) built=backend ;;
    desktop-gates) built=desktop ;;
  esac
  if [ -n "$built" ] && [ -e "$log_dir/$built.status" ] && [ ! -e "$log_dir/$built.prepared" ]; then
    echo blocked > "$log_dir/$p.status"
    record_timing "$SECONDS" 'not run' "profile $p"
    echo "verify: not run $p: $built did not build"
    return
  fi
  echo "verify: start $p"
  set +e
  ( set -e; begin_profile "$p"; "profile_${p//-/_}" ) > "$log_dir/$p.log" 2>&1
  code=$?
  set -e
  echo "$code" > "$log_dir/$p.status"
  record_timing "$start" "$code" "profile $p"
  if [ "$code" = 0 ]; then
    echo "verify: ok    $p $((SECONDS - start))s"
  else
    echo "verify: FAIL  $p $((SECONDS - start))s (exit $code)"
  fi
}

run_lane() {
  local p
  for p in "$@"; do
    if is_planned "$p"; then execute_profile "$p"; fi
  done
}

run_selection() {
  local p status failed=() blocked=() first_code=0 start=$SECONDS
  plan_profiles
  if [ "$list" = true ]; then
    for p in "${planned[@]}"; do begin_profile "$p"; "profile_${p//-/_}"; done
    return
  fi
  for p in "${planned[@]}"; do require_for "$p"; done
  log_dir="${VERIFY_LOG_DIR:-artifacts/verify}"
  mkdir -p "$log_dir"
  rm -f "$log_dir"/*.log "$log_dir"/*.status "$log_dir"/*.prepared

  run_lane "${docker_lane[@]}" &
  run_lane "${dotnet_lane[@]}" &
  wait

  for p in "${planned[@]}"; do
    status="$(cat "$log_dir/$p.status" 2>/dev/null || echo 1)"
    case "$status" in
      0) ;;
      blocked) blocked+=("$p") ;;
      *)
        failed+=("$p")
        if [ "$first_code" = 0 ]; then first_code="$status"; fi
        printf '\n==== %s (exit %s), held in %s ====\n' "$p" "$status" "$log_dir/$p.log"
        cat "$log_dir/$p.log" 2>/dev/null || true
        ;;
    esac
  done
  if [ "${#failed[@]}" -eq 0 ]; then
    printf 'Verification passed: %s (%ss); output held in %s\n' "${planned[*]}" "$((SECONDS - start))" "$log_dir"
    return
  fi
  printf '\nVerification failed: %s\n' "${failed[*]}"
  if [ "${#blocked[@]}" -gt 0 ]; then printf 'Not run: %s\n' "${blocked[*]}"; fi
  printf 'Fix, then resume with: bash scripts/verify.sh --from %s\n' "${failed[0]}"
  exit "$first_code"
}

# The steps in order of start, longest first so a profile precedes its own steps, then the whole run.
timings_table() {
  printf '### %s\n\n| Step | Seconds | Result |\n|---|--:|---|\n' "$invocation"
  sort -t "$(printf '\t')" -k1,1n -k2,2nr "$timings_file" | awk -F '\t' '{ printf "| %s | %s | %s |\n", $4, $2, $3 }'
  record_timing 0 "$1" total
  tail -n 1 "$timings_file" | awk -F '\t' '{ printf "| **%s** | %s | %s |\n", $4, $2, $3 }'
}
# The job summary also lists the slowest tests of the profiles run; a local run names the command that does.
report_timings() {
  local table p dirs=()
  [ -n "$timings_file" ] || return 0
  table="$(timings_table "$1")"
  rm -f "$timings_file"
  printf '\n%s\n' "$table"
  for p in ${planned[@]+"${planned[@]}"} ${profile:+"$profile"}; do
    if [ -d "artifacts/test-results/$p" ]; then dirs+=("artifacts/test-results/$p"); fi
  done
  if [ -n "${GITHUB_STEP_SUMMARY:-}" ]; then
    {
      printf '%s\n\n' "$table"
      if [ "${#dirs[@]}" -gt 0 ]; then bash scripts/slowest-tests.sh "${dirs[@]}" || true; fi
    } >> "$GITHUB_STEP_SUMMARY"
  elif [ "${#dirs[@]}" -gt 0 ]; then
    printf 'Slowest tests: bash scripts/slowest-tests.sh %s\n' "${dirs[*]}"
  fi
}
finish() {
  local code=$?
  if [ "$stop_build_servers" = true ]; then dotnet build-server shutdown >/dev/null 2>&1 || true; fi
  report_timings "$code" || true
  exit "$code"
}
if [ "$list" = false ]; then
  timings_file="$(mktemp 2>/dev/null)" || timings_file=''
  trap finish EXIT
fi

if [ -z "$profile" ]; then
  run_selection
  exit 0
fi
case "$profile" in test|compile|prepush) use_pinned_sdk ;; esac
if [ "$list" = false ]; then require_for "$profile"; fi
begin_profile "$profile"
"profile_${profile//-/_}"
if [ "$list" = false ]; then printf 'Verification passed: %s (%s)\n' "$profile" "$phase"; fi
