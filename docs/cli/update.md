# keypaste update

`keypaste update` says how to update this copy of keypaste. It asks dl.keypaste.com for the latest version, sending only the version you run, and prints both, how this copy was installed and what updates it. It installs nothing, and no other command checks for updates ([What keypaste sends](../network.md)).

```sh
keypaste update
```

| Installed | What updates it |
| --- | --- |
| Inside the keypaste app | The app: Update to … in Settings › General updates the app and its `keypaste` together |
| From the disk image, or from another disk such as a USB drive, on a Mac | Move keypaste to Applications and open it there; from then on it updates itself |
| From an archive | The new archive from [keypaste.com/download](https://keypaste.com/download/), in place of this copy |
| By Homebrew's formula | `brew upgrade keypaste`; Homebrew's app updates itself, as inside the keypaste app |
| By Scoop | `scoop update keypaste`, or `scoop update keypaste-app` for the app |
| By apt | `sudo apt update && sudo apt install --only-upgrade keypaste` |
| By dnf | `sudo dnf upgrade keypaste` |

keypaste tells a package manager's copy by where that manager puts it and by keypaste's own record in that manager: Homebrew's receipt, Scoop's `install.json`, apt's `keypaste.list`, or rpm naming `keypaste` as the owner. A copy you unpacked into a similar folder is still called an archive. The line starting `›` says what to do next, or that this copy is up to date, naming the command that updates it when a package manager installed it. On a Mac, when your account can't change the app where it's installed, it says that updating needs an administrator instead.

`--json` prints one object: `installed` (null when keypaste can't read its own version), `latest` (null when dl.keypaste.com did not answer), `update_available`, `installed_by` (`app`, `disk_image`, `other_volume`, `archive`, `homebrew`, `scoop`, `apt`, `dnf` or `unknown`) and `update_command` (null unless a package manager installed this copy).

A copy whose own version keypaste can't read, such as some source builds, says `version unknown` and is never called up to date. It exits 0, or 2 when dl.keypaste.com did not answer, after still saying how this copy was installed and what updates it.
