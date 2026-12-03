#!/usr/bin/env bash
# Prints the slowest tests and test classes in the TRX reports verify.sh writes.
set -euo pipefail

usage() {
  cat <<'USAGE'
Usage: bash scripts/slowest-tests.sh <directory or .trx file>...

Prints, as markdown, the 15 slowest tests and the 10 slowest test classes in the TRX reports found under the paths
given, as verify.sh writes them under artifacts/test-results/<profile>/. Each row names its run, the directory its
report is in, since a test can run more than once in a profile, as Core's tests do under each culture. A class's
seconds are the sum of its tests' durations. Prints nothing when no report is found.
USAGE
}

case "${1:-}" in
  --help|-h) usage; exit 0 ;;
  '') usage >&2; exit 2 ;;
esac

# Numbers are written and sorted with a decimal point whatever the runner's locale.
export LC_ALL=C
tests=15
classes=10
tab="$(printf '\t')"
rows="$(mktemp)"
trap 'rm -f "$rows"' EXIT

# One row per test: seconds, run, class and name. Splitting records at '<' gives one record per XML tag, whatever the
# report's line breaks; a report's classes are resolved within it, so find may split the files across several awks.
find "$@" -type f -name '*.trx' -exec awk '
  function attribute(name) {
    if (!match($0, "[ \t\r\n]" name "=\"[^\"]*\"")) return ""
    return substr($0, RSTART + length(name) + 3, RLENGTH - length(name) - 4)
  }
  function seconds(duration,   part) {
    split(duration, part, ":")
    return part[1] * 3600 + part[2] * 60 + part[3]
  }
  function emit(   key) {
    for (key in name) printf "%.2f\t%s\t%s\t%s\n", duration[key], runs[key], (key in class ? class[key] : "(unknown)"), name[key]
    split("", name); split("", duration); split("", runs); split("", class)
  }
  BEGIN { RS = "<" }
  FNR == 1 { emit(); run = FILENAME; sub(/\/[^\/]*$/, "", run); sub(/.*\//, "", run) }
  /^UnitTestResult[ \t\r\n]/ {
    key = attribute("testId")
    name[key] = attribute("testName"); duration[key] = seconds(attribute("duration")); runs[key] = run
  }
  /^UnitTest[ \t\r\n]/ { definition = attribute("id") }
  /^TestMethod[ \t\r\n]/ { class[definition] = attribute("className") }
  END { emit() }
' {} + > "$rows"

[ -s "$rows" ] || exit 0

# Names keep the report's &lt; &gt; &amp;, which markdown renders as the characters; quotes are decoded, numeric
# entities such as line breaks become spaces, and a pipe is escaped so it cannot end a table cell.
markdown='
  function replace(text, from, to,   at, out) {
    out = ""
    while ((at = index(text, from)) > 0) { out = out substr(text, 1, at - 1) to; text = substr(text, at + length(from)) }
    return out text
  }
  function cell(text) {
    gsub(/&#x?[0-9A-Fa-f]+;/, " ", text)
    text = replace(replace(text, "&quot;", "\""), "&apos;", "\047")
    if (length(text) > 160) { text = substr(text, 1, 157); sub(/&[#A-Za-z0-9]*$/, "", text); text = text "..." }
    return replace(text, "|", "\\|")
  }'

printf '### Slowest tests\n\n%s tests in %s reports under %s.\n\n' \
  "$(wc -l < "$rows" | tr -d ' ')" "$(find "$@" -type f -name '*.trx' | wc -l | tr -d ' ')" "$*"
printf '| Seconds | Test | Run |\n|--:|---|---|\n'
sort -t "$tab" -k1,1nr "$rows" \
  | awk -F '\t' -v limit="$tests" "$markdown"' NR <= limit { printf "| %s | %s | %s |\n", $1, cell($4), cell($2) }'
printf '\n| Seconds | Tests | Class | Run |\n|--:|--:|---|---|\n'
awk -F '\t' '{ group = $2 "\t" $3; total[group] += $1; count[group]++ }
  END { for (group in total) printf "%.2f\t%d\t%s\n", total[group], count[group], group }' "$rows" \
  | sort -t "$tab" -k1,1nr \
  | awk -F '\t' -v limit="$classes" "$markdown"' NR <= limit { printf "| %s | %s | %s | %s |\n", $1, $2, cell($4), cell($3) }'
