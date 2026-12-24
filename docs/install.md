# Install keypaste

`v1.0.2` is the `keypaste` command-line tool, which is also the bridge that connects AI tools, as `keypaste mcp`. On each system below, one command installs it with a package manager, and that package manager updates it, as each section says; the block after it downloads it by hand from `https://dl.keypaste.com/v1.0.2/`, checks the checksum and extracts the binary. It needs no .NET runtime. From 1.0.3, on x64 it needs a processor with the x86-64-v2 instruction set, as .NET 11 does, which every x64 processor Windows 10 supports has ([Microsoft's notice](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements)); on Arm nothing changes. The desktop app includes the command: [download it](https://keypaste.com/download/), or install it with the same package manager.

<!-- defects:1.0.2 -->
**Known defect in 1.0.1 and 1.0.2.** A custom field whose type is One-time code, under a name such as `GITHUB_2FA`, gives its setup key rather than its current code to whatever reads it: an agent you approved, any agent you set to Allow for custom fields, `keypaste run`, a share link, `keypaste get --field` or `keypaste show --reveal`. Whoever has that key can make every later code. If you shared the item, used the field in a run or let an agent read it, set the code up again at its site. Until 1.1.0, which fixes this, keep the new key on a login item of its own, with **Add one-time code…** in the item's menu in the app: agents and share links never get that key, but `keypaste show --reveal` and `keypaste get --field otp` still print it. [SECURITY](../SECURITY.md#supported-versions) lists the defect.

## macOS

Apple Silicon, and from 1.1.0 Intel Macs. **macOS 15 or later.** The floor follows [.NET 11 support](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md); no run backs this floor. Before 1.1.0, Intel Macs need a [source build](#building-from-source).

```sh
brew install notinferred/keypaste/keypaste
```

[Homebrew](https://brew.sh) installs `keypaste` on your `PATH`, and `brew upgrade keypaste` updates it. For the desktop app, which includes the command, run `brew install --cask notinferred/keypaste/keypaste` instead.

To remove the command, follow [Uninstall keypaste](help/uninstall-keypaste.md#the-command-alone), which ends with `brew uninstall keypaste`; for the app, [its steps](help/uninstall-keypaste.md#on-a-mac-with-homebrew) end with `brew uninstall --cask keypaste`.

Without Homebrew, on Apple Silicon; from 1.1.0, an Intel Mac substitutes `osx-x64` for `osx-arm64` in all three filenames:

<!-- install:macos -->
```sh
curl -fLO https://dl.keypaste.com/v1.0.2/keypaste-1.0.2-osx-arm64.tar.gz
curl -fLO https://dl.keypaste.com/v1.0.2/keypaste-1.0.2-osx-arm64.tar.gz.sha256
shasum -a 256 -c keypaste-1.0.2-osx-arm64.tar.gz.sha256 &&
  tar -xzf keypaste-1.0.2-osx-arm64.tar.gz &&
  mkdir -p ~/.local/bin && mv keypaste libargon2.1.dylib ~/.local/bin/
```
<!-- /install:macos -->

`libargon2.1.dylib` goes beside `keypaste` because it derives your vault's key faster; without it the key is the same and takes longer.

A Mac's `PATH` leaves out `~/.local/bin`, so a terminal can't find `keypaste` until you add it once and open a new terminal:

```sh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.zprofile
```

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#the-command-alone), which ends with deleting `keypaste` and `libargon2.1.dylib` from `~/.local/bin`.

## Linux

The desktop app needs glibc 2.39 or later. The AppImage, `.deb` and `.rpm` support x64, with arm64 added in 1.1.0. The AppImage is not signed. Check its SHA-256 and [build attestation](../SECURITY.md#verifying-a-release) before running it. The command installed on its own has a lower glibc requirement.

```sh
brew install notinferred/keypaste/keypaste
```

[Homebrew](https://brew.sh) installs `keypaste` alone, on x64 and arm64, and `brew upgrade keypaste` updates it. To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#the-command-alone), which ends with `brew uninstall keypaste`.

### Ubuntu and Debian

On x64 Ubuntu 24.04 or later and Debian 13 or later, and from 1.1.0 on arm64, keypaste's apt repository installs the desktop app with the `keypaste` command, and your system's updates keep both up to date. The repository is signed with keypaste's repository key. Download the key and show its fingerprint. If `gpg` is missing, run `sudo apt install gpg` first.

```sh
curl -fsSLO https://dl.keypaste.com/keypaste.gpg
gpg --show-keys keypaste.gpg
```

Go on only if the fingerprint it shows is `B7B828BFC6A72D4E39CB8B8672C6AE44B93394E3`. Then install the key, keypaste's apt source and keypaste:

```sh
sudo install -d -m 0755 /etc/apt/keyrings
sudo install -m 0644 keypaste.gpg /etc/apt/keyrings/keypaste.gpg && rm keypaste.gpg
sudo curl -fsSLo /etc/apt/sources.list.d/keypaste.sources https://dl.keypaste.com/keypaste.sources
sudo apt update && sudo apt install keypaste
```

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#on-ubuntu-or-debian) to remove the package, its source and key.

### Fedora

On x64 Fedora releases that Fedora still supports, and from 1.1.0 on arm64, keypaste's dnf repository installs the desktop app with the `keypaste` command, and your system's updates keep both up to date:

```sh
sudo curl -fsSLo /etc/yum.repos.d/keypaste.repo https://dl.keypaste.com/keypaste.repo
sudo dnf install keypaste
```

dnf asks once whether to import keypaste's repository key: accept it only if the fingerprint it shows is `B7B828BFC6A72D4E39CB8B8672C6AE44B93394E3`.

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#on-fedora) to remove the package, its source and key.

### Without a package manager

<!-- install:linux -->
```sh
curl -fLO https://dl.keypaste.com/v1.0.2/keypaste-1.0.2-linux-x64.tar.gz
curl -fLO https://dl.keypaste.com/v1.0.2/keypaste-1.0.2-linux-x64.tar.gz.sha256
sha256sum -c keypaste-1.0.2-linux-x64.tar.gz.sha256 &&
  tar -xzf keypaste-1.0.2-linux-x64.tar.gz &&
  mkdir -p ~/.local/bin && mv keypaste ~/.local/bin/
```
<!-- /install:linux -->

For arm64, substitute `linux-arm64` in all three filenames. Both are built against glibc 2.35. The x64 binary is checked on a clean Debian 12 container; the equivalent container check is not implemented for arm64. On x64 Alpine, the advertised version needs a [source build](#building-from-source). The separate x64 musl CLI archive planned for 1.1.0 stable is tested in a clean Alpine 3.23 container. For a version that publishes it, substitute `linux-musl-x64` for `linux-x64` in all three filenames. The 1.1.0 release candidate omits this archive.

Many distributions put `~/.local/bin` on `PATH` at your next login once the folder exists. If a terminal still can't find `keypaste`, add it and log in again:

```sh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.profile
```

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#the-command-alone), which ends with deleting `~/.local/bin/keypaste`.

## Windows

x64, and from 1.1.0 Arm64. x64 needs Windows 10 1809 or later, and Arm64 Windows 11 or later. Each floor follows [.NET 11 support](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md); no run backs this floor. On Windows 10 Home and Pro, which Microsoft no longer supports, keypaste works but runs on a system [.NET 11 does not list or test](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md).

```powershell
scoop bucket add keypaste https://github.com/notinferred/scoop-keypaste
scoop install keypaste/keypaste
```

[Scoop](https://scoop.sh) installs `keypaste` on your `PATH`, and `scoop update keypaste` updates it. For the desktop app, which includes the command, run `scoop install keypaste/keypaste-app` instead. Scoop's copy of the app shows no notifications, since Windows shows them only for the Start menu entry the installer from [keypaste.com](https://keypaste.com/download/) adds.

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#on-windows-with-scoop), which ends with `scoop uninstall keypaste`, or `scoop uninstall keypaste-app` for the app.

Without Scoop, on x64; from 1.1.0, Windows on Arm substitutes `win-arm64` for `win-x64` in the filename:

<!-- install:windows -->
```powershell
$a = "keypaste-1.0.2-win-x64.zip"
Invoke-WebRequest -OutFile $a "https://dl.keypaste.com/v1.0.2/$a"
Invoke-WebRequest -OutFile "$a.sha256" "https://dl.keypaste.com/v1.0.2/$a.sha256"
$want = (Get-Content "$a.sha256" -Raw).Split()[0]
if ((Get-FileHash $a -Algorithm SHA256).Hash -eq $want) { Expand-Archive $a -DestinationPath . } else { Write-Error "checksum mismatch: delete $a and download it again" }
```
<!-- /install:windows -->

Put the extracted files in a directory on your `PATH`, keeping `argon2.dll` beside `keypaste.exe`. To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#the-command-alone), which ends with deleting both files.

## Loading a folder's variables into your terminal

keypaste has a shell hook for zsh, bash, fish and PowerShell. `keypaste hook zsh` (or `bash`, `fish`, `pwsh`) prints the one line to add to your shell's startup file; keypaste never edits it. [The hook's page](cli/hook.md) has the lines and what they do.

## Checking the download

On Windows, `keypaste.exe` is signed with keypaste's Authenticode identity. On macOS, `keypaste` is signed with keypaste's Developer ID and notarized, and Gatekeeper looks its ticket up online. The Linux binaries are unsigned. The checksum catches a damaged download; it cannot prove who published it. Homebrew and Scoop check each download against the SHA-256 their entry names, which each release writes from the checksums it publishes, so the same limit applies. apt and dnf check the repository's signature, and through it each package's SHA-256, so they refuse a package keypaste's repository key did not vouch for. Each asset carries a build attestation: [SECURITY](../SECURITY.md#verifying-a-release) shows how to check it, and [THREATS](../THREATS.md) T-21 explains the trust boundary. If you run `v0.1.0` or `v0.2.0`, replace it; [SECURITY](../SECURITY.md) lists their defects.

## Building from source

Build from source to inspect the code you run, or, before 1.1.0, on Intel Macs, Windows on ARM and musl distributions such as Alpine. With the .NET SDK pinned in [`global.json`](../global.json):

```sh
git clone --recurse-submodules https://github.com/notinferred/keypaste
cd keypaste
dotnet build keypaste.slnx -c Release
```

`keypaste` lands in `artifacts/bin/Keypaste.Cli/release/` (`.exe` on Windows). Built this way, it is also the bridge, as `keypaste mcp`. The vault is KDBX 4 with AES-256 and Argon2d, written through [KeePassLib](../third_party/KeePassLib/UPSTREAM.md) vendored from KeePass 2.61.
