# Check a keypaste download

Before opening a download, check that the file arrived intact and that keypaste's release workflow published it. If either check fails, **don't run the file**. Download it again from [keypaste.com](https://keypaste.com/download/). If it still fails, [tell us](../SECURITY.md#report-a-problem).

## Check the file

Find your filename in [SHA256SUMS](https://dl.keypaste.com/v1.1.0/SHA256SUMS). In your downloads folder, run the command for your system with the name of the file you saved.

| System | Example |
|---|---|
| macOS | `shasum -a 256 keypaste-app-1.1.0-osx-arm64.dmg` |
| Windows PowerShell | `Get-FileHash .\keypaste-app-1.1.0-win-x64.msi -Algorithm SHA256` |
| Linux | `sha256sum keypaste-1.1.0-linux-x64.tar.gz` |

Compare all 64 characters with the number beside your file. Uppercase and lowercase letters mean the same thing. A mismatch can mean a damaged download. Someone who replaces both files can hide a change.

## Check who published it

Save the signed release record beside your download. Choose by filename.

- Files starting with `keypaste-app-` use the [desktop record](https://dl.keypaste.com/v1.1.0/keypaste-app-1.1.0-provenance.sigstore.jsonl).
- The command, source archive and `.mcpb` file use the [command record](https://dl.keypaste.com/v1.1.0/keypaste-1.1.0-provenance.sigstore.jsonl).

With [GitHub CLI](https://cli.github.com/) installed, run this in the same folder. Replace the first filename with yours and the second with the record you chose.

```sh
gh attestation verify keypaste-1.1.0-linux-x64.tar.gz --bundle keypaste-1.1.0-provenance.sigstore.jsonl --repo notinferred/keypaste --signer-workflow notinferred/keypaste/.github/workflows/release.yml --source-ref refs/tags/v1.1.0 --deny-self-hosted-runners
```

Wait for GitHub CLI to report successful verification. It gets public signing information online. You don't need a GitHub account.

Success ties those exact bytes to this repository's release workflow and the `v1.1.0` tag. You still trust the [code and build process](../THREATS.md#t-21). The check doesn't prove the code is safe or that rebuilding it will give identical bytes.

Windows programs and installers are signed. macOS downloads are signed and notarized. Linux binaries are unsigned. If you use [apt or dnf](install.md#linux), your package manager checks the packages against signed repository information.

## Offline checks and full releases

To check a file offline, run `gh attestation trusted-root > trusted_root.jsonl` on a trusted computer with internet access. Bring that file along with the download and signed record. Add `--custom-trusted-root trusted_root.jsonl` to the verification command.

From a [source checkout](development.md#setup), run `bash scripts/verify-provenance.sh 1.1.0` to download and check the command release, including its manifest. Run `bash scripts/verify-provenance.sh --component app 1.1.0` for the desktop packages.
