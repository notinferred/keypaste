# Install keypaste

The desktop app includes the `keypaste` command. It also connects AI tools through `keypaste mcp`. You can [download the app](https://keypaste.com/download/) or install the command alone. Neither needs a separate .NET runtime.

The installed app turns on [Open at login](help/install-keypaste.md#open-at-login) once per user, including on upgrade. When you log in, keypaste opens locked. Installing the command alone adds no login item.

On x64, 1.1.0 requires a processor with the [x86-64-v2 instruction set](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements). The processor requirements on Arm are unchanged.

**Update keypaste on every computer that uses a vault before you upgrade that vault.** The app asks before upgrading a vault used by an earlier keypaste. [What's changed in 1.1.0](../CHANGELOG.md#110) lists the changes to commands and agent settings.

If you shared a custom One-time code field or let a tool read it in 1.0.1 or 1.0.2, set the code up again at its site. [Security](../SECURITY.md#supported-versions) explains why.

## macOS

Apple silicon and Intel Macs. **macOS 15 or later.** The floor follows [.NET 11 support](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md); no run backs this floor.

```sh
brew install notinferred/keypaste/keypaste
```

[Homebrew](https://brew.sh) installs `keypaste` on your `PATH`, and `brew upgrade keypaste` updates it. For the desktop app, which includes the command, run `brew install --cask notinferred/keypaste/keypaste` instead.

To remove the command, or the app, follow [Uninstall keypaste](help/uninstall-keypaste.md), which removes Homebrew's record of it too.

Without Homebrew, use these commands on Apple silicon. On Intel, replace `osx-arm64` with `osx-x64` throughout.

<!-- install:macos -->
```sh
curl -fLO https://dl.keypaste.com/v1.1.0/keypaste-1.1.0-osx-arm64.tar.gz
curl -fLO https://dl.keypaste.com/v1.1.0/keypaste-1.1.0-osx-arm64.tar.gz.sha256
shasum -a 256 -c keypaste-1.1.0-osx-arm64.tar.gz.sha256 &&
  tar -xzf keypaste-1.1.0-osx-arm64.tar.gz &&
  mkdir -p ~/.local/bin && mv keypaste libargon2.1.dylib ~/.local/bin/
```
<!-- /install:macos -->

`libargon2.1.dylib` goes beside `keypaste` because it derives your vault's key faster; without it the key is the same and takes longer.

A Mac's `PATH` leaves out `~/.local/bin`, so a terminal can't find `keypaste` until you add it once and open a new terminal:

```sh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.zprofile
```

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#by-hand), which ends with deleting `keypaste` and `libargon2.1.dylib` from `~/.local/bin`.

## Linux

The desktop app needs glibc 2.39 or later. The AppImage, `.deb` and `.rpm` support x64 and arm64. The AppImage is not signed. Check its SHA-256 and [build attestation](../SECURITY.md#verifying-a-release) before running it. The command installed on its own has a lower glibc requirement.

```sh
brew install notinferred/keypaste/keypaste
```

[Homebrew](https://brew.sh) installs `keypaste` alone, on x64 and arm64, and `brew upgrade keypaste` updates it. To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md), which removes Homebrew's record of it too.

### Ubuntu and Debian

On Ubuntu 24.04 or later and Debian 13 or later, use keypaste's apt repository for x64 or arm64. It installs the desktop app and the `keypaste` command. Your system updates both. The repository is signed with keypaste's repository key. Download the key and show its fingerprint. If `gpg` is missing, run `sudo apt install gpg` first.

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

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md) to remove the package, its source and key.

### Fedora

On a supported Fedora release, use keypaste's dnf repository for x64 or arm64. It installs the desktop app and the `keypaste` command. Your system updates both.

```sh
sudo curl -fsSLo /etc/yum.repos.d/keypaste.repo https://dl.keypaste.com/keypaste.repo
sudo dnf install keypaste
```

dnf asks once whether to import keypaste's repository key: accept it only if the fingerprint it shows is `B7B828BFC6A72D4E39CB8B8672C6AE44B93394E3`.

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md) to remove the package, its source and key.

### Without a package manager

<!-- install:linux -->
```sh
curl -fLO https://dl.keypaste.com/v1.1.0/keypaste-1.1.0-linux-x64.tar.gz
curl -fLO https://dl.keypaste.com/v1.1.0/keypaste-1.1.0-linux-x64.tar.gz.sha256
sha256sum -c keypaste-1.1.0-linux-x64.tar.gz.sha256 &&
  tar -xzf keypaste-1.1.0-linux-x64.tar.gz &&
  mkdir -p ~/.local/bin && mv keypaste ~/.local/bin/
```
<!-- /install:linux -->

For arm64, substitute `linux-arm64` for `linux-x64` throughout. Both builds need glibc 2.35 or later. The x64 check runs in a clean Debian 12 container. On Linux, the equivalent container check is not implemented for arm64.

On x64 Alpine, substitute `linux-musl-x64` for `linux-x64` throughout. This archive is for the command alone. The installation check runs on Alpine 3.23.

Many distributions put `~/.local/bin` on `PATH` at your next login once the folder exists. If a terminal still can't find `keypaste`, add it and log in again:

```sh
echo 'export PATH="$HOME/.local/bin:$PATH"' >> ~/.profile
```

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#by-hand), which ends with deleting `~/.local/bin/keypaste`.

## Windows

x64 needs Windows 10 1809 or later. Arm64 needs Windows 11 or later. Each floor follows [.NET 11 support](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md); no run backs this floor. On Windows 10 Home and Pro, which Microsoft no longer supports, keypaste works but runs on a system [.NET 11 does not list or test](https://github.com/dotnet/core/blob/main/release-notes/11.0/supported-os.md).

```powershell
scoop bucket add keypaste https://github.com/notinferred/scoop-keypaste
scoop install keypaste/keypaste
```

[Scoop](https://scoop.sh) installs `keypaste` on your `PATH`, and `scoop update keypaste` updates it. For the desktop app, which includes the command, run `scoop install keypaste/keypaste-app` instead. Scoop's copy of the app shows no notifications, since Windows shows them only for the Start menu entry the installer from [keypaste.com](https://keypaste.com/download/) adds.

To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md), which removes Scoop's record of it too.

Without Scoop, use these commands on x64. On Windows on Arm, replace `win-x64` with `win-arm64` in the filename.

<!-- install:windows -->
```powershell
$a = "keypaste-1.1.0-win-x64.zip"
Invoke-WebRequest -OutFile $a "https://dl.keypaste.com/v1.1.0/$a"
Invoke-WebRequest -OutFile "$a.sha256" "https://dl.keypaste.com/v1.1.0/$a.sha256"
$want = (Get-Content "$a.sha256" -Raw).Split()[0]
if ((Get-FileHash $a -Algorithm SHA256).Hash -eq $want) { Expand-Archive $a -DestinationPath . } else { Write-Error "checksum mismatch: delete $a and download it again" }
```
<!-- /install:windows -->

Put the extracted files in a directory on your `PATH`, keeping `argon2.dll` beside `keypaste.exe`. To remove it, follow [Uninstall keypaste](help/uninstall-keypaste.md#by-hand), which ends with deleting both files.

## Checking the download

On Windows, `keypaste.exe` is signed with keypaste's Authenticode identity. On macOS, `keypaste` is signed with keypaste's Developer ID and notarized, and Gatekeeper looks its ticket up online. The Linux binaries are unsigned. The checksum catches a damaged download; it cannot prove who published it. Homebrew and Scoop check each download against the SHA-256 their entry names, which each release writes from the checksums it publishes, so the same limit applies. apt and dnf check the repository's signature, and through it each package's SHA-256, so they refuse a package keypaste's repository key did not vouch for. Each asset carries a build attestation: [SECURITY](../SECURITY.md#verifying-a-release) shows how to check it, and [THREATS](../THREATS.md) T-21 explains the trust boundary.

## Building from source

To build from source, use the .NET SDK pinned in [`global.json`](../global.json).

```sh
git clone --recurse-submodules https://github.com/notinferred/keypaste
cd keypaste
dotnet build keypaste.slnx -c Release
```

`keypaste` lands in `artifacts/bin/Keypaste.Cli/release/` (`.exe` on Windows). Built this way, it is also the bridge, as `keypaste mcp`. The vault is KDBX 4 with AES-256 and Argon2d, written through [KeePassLib](../third_party/KeePassLib/UPSTREAM.md) vendored from KeePass 2.61.
