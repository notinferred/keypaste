#!/usr/bin/env bash
# Before the first stable musl archive, require the corresponding candidate's release run to have installed it.
# The stable tag still builds and checks its own bytes.
set -euo pipefail

die() { echo "::error::$*" >&2; exit 1; }

candidate_tag() {
  jq -er --arg v "$1" '
    "linux-musl-x64" as $rid
    | [.published[] | select(.component == "cli")] as $cli
    | [.components.cli.targets[] | select(.rid == $rid)] as $targets
    | if any($cli[]; .rids | index($rid)) or ($targets | length) == 0 or $targets[0].publish == "none" then "skip"
      elif $targets[0].publish != "release" then error("the first Alpine archive needs a release candidate")
      elif $v | contains("-") then "skip"
      else
        [$cli[] | select(.version | startswith($v + "-rc.") and (ltrimstr($v + "-rc.") | test("^[0-9]+$")))
                | select(.tag == ("v" + .version) and .provenance == true)]
        | max_by(.version | split(".") | last | tonumber)
        | .tag // error("no recorded release candidate for " + $v)
      end'
}

release_run() {
  jq -er --arg tag "$1" --arg sha "$2" '
    [.workflow_runs[] | select(.event == "push" and .head_branch == $tag and .head_sha == $sha
                                and .conclusion == "success" and (.id | type) == "number")]
    | if length == 1 then .[0].id else error("need one successful release run for " + $tag) end'
}

checked_archive() {
  jq -e '
    [.jobs[] | select(.name == "build linux-musl-x64" and .conclusion == "success")
     | .steps[] | select(.name == "Install the musl archive on Alpine 3.23 and check it with KeePassXC"
                         and .conclusion == "success")]
    | length == 1' >/dev/null
}

if [ "${1:-}" = --selftest ]; then
  fixture='{"components":{"cli":{"targets":[{"rid":"linux-musl-x64","publish":"release"}]}},
            "published":[{"component":"cli","version":"1.1.0-rc.1","tag":"v1.1.0-rc.1","provenance":true,"rids":["linux-x64"]}]}'
  [ "$(candidate_tag 1.1.0-rc.1 <<< "$fixture")" = skip ] || die "a candidate should check its own archive"
  [ "$(candidate_tag 1.1.0 <<< "$fixture")" = v1.1.0-rc.1 ] || die "lost the recorded candidate"
  if candidate_tag 1.1.1 <<< "$fixture" 2>/dev/null; then die "accepted another version's candidate"; fi
  run='{"workflow_runs":[{"id":42,"event":"push","head_sha":"abc","head_branch":"v1.1.0-rc.1","conclusion":"success"}]}'
  [ "$(release_run v1.1.0-rc.1 abc <<< "$run")" = 42 ] || die "lost the release run"
  candidates="$(jq '.published += [
    .published[0] + {version:"1.1.0-rc.10", tag:"v1.1.0-rc.10"},
    .published[0] + {version:"1.1.0-rc.2", tag:"v1.1.0-rc.2"}
  ]' <<< "$fixture")"
  latest="$(candidate_tag 1.1.0 <<< "$candidates")"
  [ "$latest" = v1.1.0-rc.10 ] || die "did not select the highest candidate number"
  if release_run "$latest" abc <<< "$run" 2>/dev/null; then die "accepted an older candidate's release run"; fi
  if release_run v1.1.0-rc.1 def <<< "$run" 2>/dev/null; then die "accepted another commit"; fi
  if release_run v1.1.0 abc <<< "$run" 2>/dev/null; then die "accepted another tag"; fi
  if release_run v1.1.0-rc.1 abc <<< "${run/push/workflow_dispatch}" 2>/dev/null; then die "accepted a dispatch"; fi
  if release_run v1.1.0-rc.1 abc <<< "${run/success/failure}" 2>/dev/null; then die "accepted a failed release"; fi
  jobs='{"jobs":[{"name":"build linux-musl-x64","conclusion":"success",
         "steps":[{"name":"Install the musl archive on Alpine 3.23 and check it with KeePassXC","conclusion":"success"}]}]}'
  checked_archive <<< "$jobs" || die "lost the successful Alpine archive check"
  if checked_archive <<< "${jobs/musl-/}"; then die "accepted a glibc job"; fi
  if checked_archive <<< "${jobs/success/skipped}"; then die "accepted a skipped job"; fi
  if jq '.jobs[0].steps[0].conclusion = "skipped"' <<< "$jobs" | checked_archive; then die "accepted a skipped check"; fi
  echo "Only the candidate tag's successful release and Alpine archive check count."
  exit 0
fi

tag="$(candidate_tag "$1" < release-targets.json)" || die "missing Alpine candidate evidence"
[ "$tag" != skip ] || exit 0
sha="$(git rev-parse --verify "refs/tags/$tag^{commit}")" || die "missing candidate tag $tag"
git merge-base --is-ancestor "$sha" "$GITHUB_SHA" || die "$tag is not an ancestor of this release"
actions="repos/$GITHUB_REPOSITORY/actions"
run="$(gh api "$actions/workflows/release.yml/runs?head_sha=$sha&event=push&per_page=100" | release_run "$tag" "$sha")" \
  || die "cannot verify the release run for $tag"
gh api "$actions/runs/$run/jobs?per_page=100" | checked_archive \
  || die "release run $run for $tag has no successful Alpine archive check"
echo "The Alpine check passed on $tag in release run $run."
