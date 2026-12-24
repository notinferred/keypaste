#!/usr/bin/env bash
# Puts the keypaste command and the headless app driver of one version in ./tools.
set -euo pipefail
version=$1; root=$PWD; mkdir -p tools/cli tools/driver
case "$RUNNER_OS-$RUNNER_ARCH" in
  Linux-X64) rid=linux-x64 ;; macOS-ARM64) rid=osx-arm64 ;; Windows-X64) rid=win-x64 ;;
esac
cd kp
bash scripts/build-libsodium.sh "$rid" >/dev/null
[ "$rid" = linux-x64 ] || bash scripts/build-argon2.sh "$rid" >/dev/null
dotnet build tests/Keypaste.AppDriver/Keypaste.AppDriver.csproj -c Release -v q
cp -R artifacts/bin/Keypaste.AppDriver/release/. "$root/tools/driver/"
if [ "$version" = today ]; then
  dotnet restore keypaste.slnx --locked-mode -v q
  dotnet publish src/Keypaste.Cli/Keypaste.Cli.csproj -c Release -r "$rid" --no-restore -o "$root/tools/cli" -v q
else
  cd "$root/tools/cli"
  if [ "$rid" = win-x64 ]; then f=keypaste-1.0.2-win-x64.zip; else f=keypaste-1.0.2-$rid.tar.gz; fi
  curl -fsSLO "https://dl.keypaste.com/v1.0.2/$f"; curl -fsSLO "https://dl.keypaste.com/v1.0.2/$f.sha256"
  if command -v sha256sum >/dev/null; then sha256sum -c "$f.sha256"; else shasum -a 256 -c "$f.sha256"; fi
  if [ "$rid" = win-x64 ]; then 7z x -y "$f" >/dev/null; else tar -xzf "$f"; fi
fi
ls "$root/tools/cli"
