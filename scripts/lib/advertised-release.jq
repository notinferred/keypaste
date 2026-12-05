# The release the download pages name and install.yml installs: the highest version marked advertised,
# which RELEASE's procedure calls the last known good. Versions order as SemVer, a release above its own
# prereleases and numeric identifiers below text ones; among entries of one version the last listed wins.
def semver: (.version | split("+")[0] | capture("^(?<core>[0-9.]+)(-(?<pre>.*))?$")) as $v
  | ($v.core | split(".") | map(tonumber))
    + (if $v.pre == null then [1] else [0] + ($v.pre | split(".") | map(tonumber? // .)) end);
[.published[] | select(.advertised == true)] | sort_by(semver) | last
