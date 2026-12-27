#!/usr/bin/env bash
# Decides which areas a change can affect, so CI runs only the jobs whose verdict it can change.
#
# Usage:
#   plan.sh [--base <rev>] [--paths <file>]
#   plan.sh --areas <file>
#   plan.sh --branch-base
#   plan.sh --selftest
#
# --areas prints each path the file lists, a tab, and the areas of the first rule that matches it, empty when none does,
# so a test reads the table through this one reader. --branch-base prints the commit a branch compares with, a tab, and
# the branch it came from, so verify.sh prepush compares as a branch's plan does.
#
# Prints one key=true|false line per area to stdout and appends them to $GITHUB_OUTPUT when it is set; the reasons go to
# stderr. scripts/plan-areas.txt maps paths to areas, and a path it does not map plans everything. docs_only is true when
# the change touches no area but documents. setup is true only when a changed path names it: no job runs for it, full
# never implies it, and a run that plans everything without comparing never sets it. every_runner is false only for a
# branch push or --base, which tests the backend on Linux alone, as a local plan before a push does; every ci event
# runs on every runner. packaging is true for a desktop change too, since the package jobs build the desktop, except in
# a branch's plan, local, dispatched or its pull request's, which packages only when what the package jobs read beyond it changed.
#
# What a run compares with follows GITHUB_EVENT_NAME and GITHUB_REF, and a run outside Actions counts as a branch push:
#   - a branch push: the merge-base with origin/main, so a push whose run a later push cancelled is still covered, or
#     with the origin/release/* branch it came from, so a branch into a release does not count that release as its own;
#   - a dispatch on any other branch than main or a release branch, the check of a branch's final commit: the same
#     merge-base, but on every runner; PLAN_EVERYTHING=true, set by a tag-tier or signing dispatch, plans everything;
#   - a task branch's pull request into main, which PLAN_TASK_PULL_REQUEST=true names: the merge-base with origin/main,
#     planned as that check is;
#   - a release branch's push: the merge-base with origin/main too, but on every runner, so each run tests the
#     whole release;
#   - a tag, any other pull request, the schedule and a dispatch on main or a release branch: everything, since a release
#     counts only a run that skipped none, so what the table misses shows within a week and before any release.
# --base names the commit to compare with instead; --paths reads the changed paths from a file instead of git.
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SELF="$HERE/$(basename "${BASH_SOURCE[0]}")"
TABLE="$HERE/plan-areas.txt"
readonly HERE SELF TABLE
readonly OUTPUTS='docs_only backend desktop extension packaging workflows scripts tools full setup every_runner'
readonly TABLE_AREAS='docs backend desktop extension packaging workflows scripts tools full setup'

die() { echo "plan: $*" >&2; exit 1; }
bad_usage() { echo "plan: $1" >&2; sed -n '4,9p' "$SELF" | sed 's/^# //' >&2; exit 2; }

patterns=()
pattern_areas=()
load_table() {
  local pattern areas extra area
  [ -f "$TABLE" ] || die "no table at $TABLE"
  while read -r pattern areas extra || [ -n "$pattern" ]; do
    case "$pattern" in ''|'#'*) continue ;; esac
    if [ -z "$areas" ] || [ -n "$extra" ]; then die "$TABLE: '$pattern' needs one list of areas"; fi
    case "$pattern" in *[!A-Za-z0-9._/*-]*) die "$TABLE: '$pattern' holds a character other than letters, digits, . _ - / and *" ;; esac
    for area in ${areas//,/ }; do
      case " $TABLE_AREAS " in *" $area "*) ;; *) die "$TABLE: '$pattern' names an unknown area '$area'" ;; esac
    done
    patterns+=("$pattern")
    pattern_areas+=("${areas//,/ }")
  done < "$TABLE"
  [ "${#patterns[@]}" -gt 0 ] || die "$TABLE holds no rules"
}

# Sets matched to the areas of the first rule that matches $1, or to nothing.
matched=''
match_path() {
  local i=0
  matched=''
  while [ "$i" -lt "${#patterns[@]}" ]; do
    # shellcheck disable=SC2254
    case "$1" in ${patterns[$i]}) matched="${pattern_areas[$i]}"; return ;; esac
    i=$((i + 1))
  done
}

print_areas() {
  local path
  [ -f "$1" ] || bad_usage "no paths file at $1"
  while IFS= read -r path || [ -n "$path" ]; do
    [ -n "$path" ] || continue
    match_path "$path"
    printf '%s\t%s\n' "$path" "${matched// /,}"
  done < "$1"
}

hit=' '
every_runner=true
desktop_packages=true
add_areas() {
  local area
  for area in "$@"; do
    case "$hit" in *" $area "*) ;; *) hit="$hit$area " ;; esac
  done
}
has_area() { case "$hit" in *" $1 "*) return 0 ;; *) return 1 ;; esac; }
only_docs() {
  local area
  for area in $TABLE_AREAS; do
    if [ "$area" != docs ] && has_area "$area"; then return 1; fi
  done
}

emit() {
  local key value lines=''
  for key in $OUTPUTS; do
    if [ "$key" = docs_only ]; then
      if only_docs; then value=true; else value=false; fi
    elif [ "$key" = setup ]; then
      if has_area setup; then value=true; else value=false; fi
    elif [ "$key" = every_runner ]; then
      value="$every_runner"
    elif [ "$key" = packaging ] && [ "$desktop_packages" = true ] && has_area desktop; then
      value=true
    elif has_area full || has_area "$key"; then
      value=true
    else
      value=false
    fi
    lines="$lines$key=$value"$'\n'
  done
  printf '%s' "$lines"
  if [ -n "${GITHUB_OUTPUT:-}" ]; then printf '%s' "$lines" >> "$GITHUB_OUTPUT"; fi
}

plan_everything() {
  echo "plan: everything: $1" >&2
  add_areas full
  emit
  exit 0
}

# Sets branch_base to the merge-base of HEAD with origin/main, or with the origin/release/* branch whose merge-base fewer
# commits of HEAD follow, and branch_from to that branch; origin/main wins a tie, so a branch off main compares as before.
branch_base='' branch_from=''
find_branch_base() {
  local ref base distance nearest
  branch_base="$(git merge-base origin/main HEAD 2>/dev/null)" || return 1
  branch_from=origin/main
  nearest="$(git rev-list --count "$branch_base..HEAD")"
  for ref in $(git for-each-ref --format='%(refname:short)' 'refs/remotes/origin/release/*'); do
    base="$(git merge-base "$ref" HEAD 2>/dev/null)" || continue
    distance="$(git rev-list --count "$base..HEAD")"
    if [ "$distance" -lt "$nearest" ]; then branch_base="$base" branch_from="$ref" nearest="$distance"; fi
  done
}

# Whether release-targets.json differs from $1's only in its published list, which only the release scripts read: the
# checks job, which runs on every push, and the install workflows, which are dispatched (no backend test reads it).
only_published_changed() {
  local before after
  command -v jq >/dev/null 2>&1 || return 1
  before="$(git show "$1:release-targets.json" 2>/dev/null | jq -S 'del(.published)' 2>/dev/null)" || return 1
  after="$(jq -S 'del(.published)' release-targets.json 2>/dev/null)" || return 1
  [ -n "$before" ] && [ "$before" = "$after" ]
}

run_plan() {
  local base='' paths_file='' mode compare='' why path
  while [ "$#" -gt 0 ]; do
    case "$1" in
      --base|--paths)
        [ "$#" -ge 2 ] || bad_usage "$1 needs a value"
        case "$1" in
          --base) base="$2" ;; --paths) paths_file="$2" ;;
        esac
        shift
        ;;
      *) bad_usage "unknown argument: $1" ;;
    esac
    shift
  done
  load_table

  if [ -n "$base" ]; then
    mode=branch why="the commit --base names"
  else
    case "${GITHUB_EVENT_NAME:-push}:${GITHUB_REF:-}" in
      push:refs/tags/*) plan_everything "a tag's run is its release's evidence" ;;
      push:refs/heads/release/*) mode=release why="the merge-base with origin/main, so each push tests the whole release" ;;
      push:*) mode=branch ;;
      workflow_dispatch:refs/heads/main|workflow_dispatch:refs/heads/release/*)
        plan_everything "a dispatch on main or a release branch checks the whole branch" ;;
      workflow_dispatch:refs/heads/*)
        if [ "${PLAN_EVERYTHING:-}" = true ]; then plan_everything "this dispatch asks for what a tag's run does"; fi
        mode=check ;;
      pull_request:*)
        if [ "${PLAN_TASK_PULL_REQUEST:-}" != true ]; then
          plan_everything "a fork's or Dependabot's pull request has no other run"
        fi
        mode=pull why="the merge-base with origin/main" ;;
      *) plan_everything "only a push, a pull request or a branch's check compares with an earlier commit, and this is a ${GITHUB_EVENT_NAME} run" ;;
    esac
  fi
  if [ "$mode" = branch ]; then every_runner=false; fi
  case "$mode" in branch|check|pull) desktop_packages=false ;; esac

  if [ -n "$paths_file" ]; then
    [ -f "$paths_file" ] || bad_usage "no paths file at $paths_file"
    echo "plan: reading the changed paths from $paths_file" >&2
  else
    if [ -n "$base" ]; then
      compare="$(git rev-parse --verify --quiet "$base^{commit}")" || bad_usage "--base $base names no commit here"
    elif [ "$mode" = release ] || [ "$mode" = pull ]; then
      compare="$(git merge-base origin/main HEAD 2>/dev/null)" || plan_everything "this clone has no merge-base with origin/main"
    else
      find_branch_base || plan_everything "this clone has no merge-base with origin/main"
      compare="$branch_base" why="the merge-base with $branch_from"
    fi
    echo "plan: comparing with $compare, $why" >&2
    paths_file="$(mktemp)"
    # Renames are listed as their two paths, so a file moved out of an area still plans that area.
    git diff --name-only --no-renames "$compare" HEAD > "$paths_file" || { rm -f "$paths_file"; die "git diff against $compare failed"; }
  fi

  while IFS= read -r path || [ -n "$path" ]; do
    [ -n "$path" ] || continue
    match_path "$path"
    if [ "$path" = release-targets.json ] && [ -n "$compare" ] && only_published_changed "$compare"; then
      echo "plan:   $path: only its published list changed, which only the checks job reads, so documents" >&2
      add_areas docs
      continue
    fi
    if [ -z "$matched" ]; then
      echo "plan:   $path: no rule names it, so everything" >&2
      add_areas full
    else
      echo "plan:   $path: ${matched// /, }" >&2
      # shellcheck disable=SC2086
      add_areas $matched
    fi
  done < "$paths_file"
  if [ -n "$compare" ]; then rm -f "$paths_file"; fi

  emit
}

# ---------------------------------------------------------------------------------------------------------------------

selftest() {
  local work repo code_commit cases=0 failures=0 page pages
  work="$(mktemp -d)"
  # shellcheck disable=SC2064
  trap "rm -rf '$work'" EXIT
  unset GITHUB_OUTPUT

  # The output when exactly the areas named are true; full makes every area true but docs_only, setup and every_runner.
  expected() {
    local key value
    for key in $OUTPUTS; do
      value=false
      case " $1 " in
        *" full "*) case "$key" in docs_only|setup|every_runner) ;; *) value=true ;; esac; case " $1 " in *" $key "*) value=true ;; esac ;;
        *" $key "*) value=true ;;
      esac
      echo "$key=$value"
    done
  }
  check() {
    local name="$1" want got code=0
    want="$(expected "$2")"
    shift 2
    cases=$((cases + 1))
    got="$("$@" 2>"$work/stderr")" || code=$?
    if [ "$code" = 0 ] && [ "$got" = "$want" ]; then
      echo "ok: $name"
    else
      failures=$((failures + 1))
      echo "FAIL: $name (exit $code)"
      echo "  want: $(echo "$want" | grep '=true' | tr '\n' ' ')"
      echo "  got:  $(echo "$got" | grep '=true' | tr '\n' ' ')"
      sed 's/^/  /' "$work/stderr"
    fi
  }
  # plan_paths <event> <ref> <path>...: plans the paths named as that event's run would.
  plan_paths() {
    local event="$1" ref="$2"
    shift 2
    : > "$work/paths"
    if [ "$#" -gt 0 ]; then printf '%s\n' "$@" > "$work/paths"; fi
    GITHUB_EVENT_NAME="$event" GITHUB_REF="$ref" bash "$SELF" --paths "$work/paths"
  }
  branch() { plan_paths push refs/heads/task/example "$@"; }

  check 'documents alone plan nothing' docs_only \
    branch README.md docs/FEATURES.md docs/RELEASE.md docs/install.md PRIVACY.md docs/help/start.md docs/screenshots/agents.png
  check 'an empty change plans nothing' docs_only branch
  # verify-demo.sh checks these pages against the built binaries, so none of them may plan as a document.
  pages="$(sed -nE "s/^readonly (DOC|TRANSCRIPT_PAGES)='(.*)'\$/\2/p" "$HERE/verify-demo.sh" | tr ' ' '\n' | sort -u | tr '\n' ' ')"
  [ -n "${pages// /}" ] || { echo "FAIL: verify-demo.sh names no pages"; failures=$((failures + 1)); }
  for page in $pages; do
    check "verify-demo.sh's $page plans the backend" backend branch "$page"
  done
  check "an App test plans the desktop alone" desktop \
    branch tests/Keypaste.Desktop.Tests/Views/Vaults/UnlockFormTests.cs README.md
  # The backend's source rules read all of src/, and the extension's scripts build AppDriver, which references the App.
  check 'an App change plans the backend, the desktop and the extension' 'backend desktop extension' \
    branch src/Keypaste.Desktop/Views/Shell/MainWindow.axaml
  check 'a Core change plans the backend, the desktop and the extension' 'backend desktop extension' \
    branch src/Keypaste.Core/Vault.cs
  check 'a CLI change plans the extension too' 'backend desktop extension' branch src/Keypaste.Cli/Program.cs
  check 'a Core.Tests file only the desktop also compiles plans both' 'backend desktop' \
    branch tests/Keypaste.Core.Tests/DemoKeys.cs
  check 'AppDriver, which the compat gate and the extension build, plans all three' 'backend desktop extension' \
    branch tests/Keypaste.AppDriver/Program.cs tests/Keypaste.Core.Tests/ClaimedVault.cs tests/Keypaste.Core.Tests/ManualClock.cs
  check 'the fake browser, which the desktop gates start, plans the desktop too' 'backend desktop' \
    branch tests/Keypaste.FakeBrowser/Program.cs
  # WorkflowRulesTests reads these, and ci's rules job runs it for a change beyond documents that plans no backend.
  check 'a desktop project file plans the desktop, not documents' desktop \
    branch tests/Keypaste.Desktop.Tests/Keypaste.Desktop.Tests.csproj keypaste.app.slnx
  check 'a shared build input plans the extension too' 'backend desktop extension' branch Directory.Packages.props
  check 'a workflow change plans everything, and setup' 'full setup' branch .github/workflows/ci.yml
  check 'an install script plans setup beside its areas' 'backend scripts setup' branch scripts/install-keepassxc.sh
  check "a tag's run compares with nothing, so never plans setup" 'full every_runner' plan_paths push refs/tags/v1.0.0 .github/actions/setup/action.yml
  check 'a change to the plan plans everything' full branch scripts/plan-areas.txt
  check "an extension pin plans the browser checks and Core's checks of the pin" 'backend extension' branch extension
  check 'a package definition plans packaging' packaging branch packaging/linux/AppRun
  check 'a release script plans the scripts' scripts branch scripts/publish-release.sh docs/RELEASE.md
  check 'a path no rule names plans everything' full branch README.md notes/new-file.txt

  echo src/Keypaste.Desktop/App.axaml.cs > "$work/pull-paths"
  check "a tag's run plans everything on every runner" 'full every_runner' plan_paths push refs/tags/v1.0.0 README.md
  check "a fork's or Dependabot's pull request plans everything on every runner" 'full every_runner' plan_paths pull_request refs/pull/1/merge README.md
  check "a task branch's pull request plans its change on every runner, and packages nothing for the desktop" \
    'backend desktop extension every_runner' \
    env PLAN_TASK_PULL_REQUEST=true GITHUB_EVENT_NAME=pull_request GITHUB_REF=refs/pull/1/merge bash "$SELF" --paths "$work/pull-paths"
  check 'the schedule plans everything on every runner' 'full every_runner' plan_paths schedule refs/heads/main README.md
  check 'a dispatch on main plans everything on every runner' 'full every_runner' plan_paths workflow_dispatch refs/heads/main README.md
  check 'a dispatch on a release branch plans everything on every runner' 'full every_runner' \
    plan_paths workflow_dispatch refs/heads/release/1.0.2 README.md
  check "a branch's check plans its change on every runner, and packages nothing for the desktop" \
    'backend desktop extension every_runner' plan_paths workflow_dispatch refs/heads/task/example src/Keypaste.Desktop/App.axaml.cs
  check "a branch's check of documents alone plans nothing" 'docs_only every_runner' \
    plan_paths workflow_dispatch refs/heads/task/example README.md
  check "a branch's check packages when a package input changed" 'packaging every_runner' \
    plan_paths workflow_dispatch refs/heads/task/example packaging/linux/AppRun
  check 'a tag-tier dispatch plans everything on every runner' 'full every_runner' \
    env PLAN_EVERYTHING=true GITHUB_EVENT_NAME=workflow_dispatch GITHUB_REF=refs/heads/task/example bash "$SELF" --paths "$work/paths"
  check 'a release branch tests what the whole release affects, on every runner, and packages the desktop' \
    'backend desktop extension packaging every_runner' plan_paths push refs/heads/release/1.0.2 src/Keypaste.Desktop/App.axaml.cs

  : > "$work/output"
  echo tests/Keypaste.Desktop.Tests/Views/Vaults/UnlockFormTests.cs > "$work/app-paths"
  check 'the outputs reach GITHUB_OUTPUT too' desktop env GITHUB_OUTPUT="$work/output" GITHUB_EVENT_NAME=push \
    GITHUB_REF=refs/heads/task/example bash "$SELF" --paths "$work/app-paths"
  if [ "$(cat "$work/output")" != "$(expected desktop)" ]; then
    failures=$((failures + 1))
    echo "FAIL: GITHUB_OUTPUT holds:"
    sed 's/^/  /' "$work/output"
  fi

  # The first matching rule wins, a * matches across folders, and a path no rule names has no areas. A copy of this script
  # beside a fixture table reads that table, so the case holds whatever the real table says.
  mkdir "$work/fixture"
  cp "$SELF" "$work/fixture/plan.sh"
  printf '%s\n' '# a comment' 'src/App/Shared.cs   backend,desktop' 'src/App/*           desktop' 'docs/*.md           docs' \
    > "$work/fixture/plan-areas.txt"
  printf '%s\n' src/App/Shared.cs src/App/Views/Deep.cs docs/help/page.md docs/pagexmd src/AppTwo/A.cs > "$work/area-paths"
  cases=$((cases + 1))
  if [ "$(bash "$work/fixture/plan.sh" --areas "$work/area-paths")" = "$(printf '%s\t%s\n' src/App/Shared.cs backend,desktop \
    src/App/Views/Deep.cs desktop docs/help/page.md docs docs/pagexmd '' src/AppTwo/A.cs '')" ]; then
    echo 'ok: --areas prints the first matching rule'"'"'s areas for each path'
  else
    failures=$((failures + 1))
    echo 'FAIL: --areas printed:'
    bash "$work/fixture/plan.sh" --areas "$work/area-paths" | sed 's/^/  /'
  fi

  # A code push whose run a later documents push cancelled: the branch's newest run must still plan the code.
  repo="$work/repo"
  git init -q "$repo"
  g() { git -C "$repo" -c user.name=plan -c user.email=plan@example.invalid -c commit.gpgsign=false "$@"; }
  mkdir -p "$repo/src/Keypaste.Core" "$repo/docs"
  echo main > "$repo/README.md"
  g add -A && g commit -qm main
  g update-ref refs/remotes/origin/main HEAD
  echo code > "$repo/src/Keypaste.Core/Vault.cs"
  g add -A && g commit -qm code
  code_commit="$(g rev-parse HEAD)"
  echo more >> "$repo/README.md"
  g commit -qam documents
  in_repo() { (cd "$repo" && GITHUB_EVENT_NAME=push GITHUB_REF="$1" bash "$SELF" "${@:2}"); }
  check 'a code push cancelled by a later documents push is still planned' 'backend desktop extension' \
    in_repo refs/heads/task/example
  check 'comparing with the previous push alone, as before, sees only documents' docs_only \
    in_repo refs/heads/task/example --base "$code_commit"
  printf '%s\n' '{"components":{"app":{"targets":[1]}},"published":[]}' > "$repo/release-targets.json"
  g add -A && g commit -qm targets
  g update-ref refs/remotes/origin/main HEAD
  printf '%s\n' '{"components":{"app":{"targets":[1]}},"published":[{"version":"9.9.9","advertised":true}]}' > "$repo/release-targets.json"
  g commit -qam advertise
  check 'a release record that changes only published plans nothing on a branch' docs_only in_repo refs/heads/task/example
  check 'a release record that changes only published plans nothing on a release branch' 'docs_only every_runner' \
    in_repo refs/heads/release/9.9.9
  printf '%s\n' '{"components":{"app":{"targets":[2]}},"published":[{"version":"9.9.9","advertised":true}]}' > "$repo/release-targets.json"
  g commit -qam targets
  check 'a release definition change beyond published still plans its areas' 'backend packaging setup' \
    in_repo refs/heads/task/example --base HEAD~1
  g mv src/Keypaste.Core/Vault.cs docs/FEATURES.md
  g commit -qm move
  check 'a file moved out of Core still plans Core' 'backend desktop extension' in_repo refs/heads/task/example --base HEAD~1
  # A branch off a release branch compares with that release, and one off main still with main, though a release is ahead.
  g checkout -q -b release/9.9.9
  echo release > "$repo/src/Keypaste.Core/Release.cs"
  g add -A && g commit -qm release
  g update-ref refs/remotes/origin/release/9.9.9 HEAD
  g checkout -q -b task/off-release
  echo more >> "$repo/README.md"
  g commit -qam 'off the release'
  check 'a branch off a release branch counts only its own change' docs_only in_repo refs/heads/task/off-release
  base_case() {
    cases=$((cases + 1))
    if [ "$(cd "$repo" && bash "$SELF" --branch-base)" = "$(printf '%s\t%s' "$(g rev-parse "$2")" "$3")" ]; then
      echo "ok: $1"
    else
      failures=$((failures + 1))
      echo "FAIL: $1: --branch-base printed $(cd "$repo" && bash "$SELF" --branch-base 2>&1)"
    fi
  }
  base_case 'a branch off a release branch compares with that release' origin/release/9.9.9 origin/release/9.9.9
  g checkout -q -b task/off-main origin/main
  echo main-change >> "$repo/README.md"
  g commit -qam 'off main'
  base_case 'a branch off main compares with main, though a release is ahead' origin/main origin/main
  g checkout -q --detach origin/main
  g merge -q --no-ff -m merge task/off-main
  in_pull() { (cd "$repo" && PLAN_TASK_PULL_REQUEST=true GITHUB_EVENT_NAME=pull_request GITHUB_REF=refs/pull/1/merge bash "$SELF"); }
  check "a pull request's merge commit counts only the branch's change" 'docs_only every_runner' in_pull
  g checkout -q task/off-main
  g update-ref refs/remotes/origin/release/9.9.9 origin/main
  base_case 'a release branch level with main leaves main the base' origin/main origin/main
  g update-ref -d refs/remotes/origin/main
  check 'a branch with no origin/main plans everything, on Linux alone' full in_repo refs/heads/task/example

  echo "plan selftest: $((cases - failures)) of $cases cases passed"
  [ "$failures" = 0 ]
}

if [ "${1:-}" = --selftest ]; then
  [ "$#" = 1 ] || bad_usage '--selftest takes no other argument'
  load_table
  selftest
elif [ "${1:-}" = --branch-base ]; then
  [ "$#" = 1 ] || bad_usage '--branch-base takes no other argument'
  find_branch_base || die 'no merge-base with origin/main; run git fetch origin'
  printf '%s\t%s\n' "$branch_base" "$branch_from"
elif [ "${1:-}" = --areas ]; then
  [ "$#" = 2 ] || bad_usage '--areas takes one paths file'
  load_table
  print_areas "$2"
else
  run_plan "$@"
fi
