# True when every release is withdrawn, as docs/RELEASE.md's Withdrawing a bad release leaves the last one: nothing
# advertised, and each component's highest release records the defects its withdrawal added. An older release
# unadvertised without defects was superseded, not withdrawn, so only the highest is read. The download pages then
# offer a source build alone. verify-release-matrix.sh, install.yml and keypaste.com's disclosure check read this file.
([.published[] | select(.advertised == true)] | length == 0)
and ([.published[] | select(.version | test("^[0-9]+\\.[0-9]+\\.[0-9]+$"))] | group_by(.component)
  | length > 0 and all(sort_by(.version | split(".") | map(tonumber)) | last | (.known_defects // []) | length > 0))
