# Which of a component's targets a release builds and which it publishes, from each target's "publish" (docs/RELEASE.md).
# Without one, every release, candidate or not, builds and publishes the target. "release": every release builds and
# checks it, and only one without a prerelease suffix publishes it, so a candidate's check comes before its first
# publication. "none": no release builds or publishes it.
def built: (.publish // "") != "none";
# jq 1.8.2 aborts when a library's include calls another function of its own file, so this one reads "publish" itself.
def published_by($version):
  (.publish // "") as $publish
  | $publish != "none" and ($publish != "release" or ($version | contains("-") | not));
