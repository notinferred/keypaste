#!/usr/bin/env bash
# Has the programs people's apps read a .env with read files that keypaste's own writer made, each at a pinned version:
# dotenv, dotenv-expand, Vite, Next.js, node --env-file, python-dotenv, Ruby's dotenv, godotenv, compose-go, which
# Docker Compose reads it with, and bash sourcing it. Node, Python, Ruby and Go are the runner's own, and Homebrew's Go on macOS.
#
# EnvReadersTests writes the files, runs the readers and compares; it is skipped wherever this script didn't start it.
# The versions are scripts/env-readers's, and docs/env-file.md lists them.
#
# Usage: verify-env-readers.sh
set -euo pipefail

# shellcheck source=scripts/lib/common.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/common.sh"

[ "${GITHUB_ACTIONS:-}" = true ] || die 'verify-env-readers.sh installs packages, so it runs only on a GitHub runner'

windows=false
case "$(uname -s)" in MINGW* | MSYS* | CYGWIN*) windows=true ;; esac
native() { if [ "$windows" = true ]; then cygpath -m "$1"; else printf '%s\n' "$1"; fi; }

dest="$(mktemp -d)"
here="$(cd "$(dirname "${BASH_SOURCE[0]}")/env-readers" && pwd)"

{
  # The runner's macOS image has no Go.
  command -v go > /dev/null || HOMEBREW_NO_AUTO_UPDATE=1 HOMEBREW_NO_INSTALL_CLEANUP=1 brew install go
  cp "$here"/* "$dest/"
  npm ci --ignore-scripts --no-audit --no-fund --prefix "$(native "$dest")"
  python="$(command -v python3 || command -v python)"
  "$python" -m pip install --require-hashes --no-deps --only-binary :all: --target "$(native "$dest/python")" -r "$(native "$dest/requirements.txt")"
  gem install dotenv --version 3.2.0 --install-dir "$(native "$dest/ruby")" --no-document
  (cd "$dest" && go build -mod=readonly -o "$(native "$dest/env-readers.exe")" .)

  cat > "$dest/read.sh" <<READ
#!/usr/bin/env bash
# Runs every reader over the cases. Usage: read.sh <cases> <out-dir>
set -euo pipefail
node "$(native "$dest")/read.mjs" "$(native "$dest")" "\$1" "\$2/js.json"
PYTHONUTF8=1 PYTHONPATH="$(native "$dest/python")" "$python" "$(native "$dest")/read.py" "$(native "$(command -v bash)")" "\$1" "\$2/py.json"
GEM_PATH="$(native "$dest/ruby")" ruby -Eutf-8 "$(native "$dest")/read.rb" "\$1" "\$2/rb.json"
"$(native "$dest")/env-readers.exe" "\$1" "\$2/go.json"
READ
  echo "node $(node --version), $("$python" --version), $(ruby --version), $(go version), $(bash --version | head -1)"
} >&2

# Windows has a bash of its own, which starts WSL.
KEYPASTE_ENV_READERS="$(native "$dest")" KEYPASTE_ENV_BASH="$(native "$(command -v bash)")" dotnet test tests/Keypaste.Core.Tests/Keypaste.Core.Tests.csproj --no-build -c Release -- \
  --filter-class Keypaste.Core.Tests.EnvReadersTests --zero-tests-policy strict
