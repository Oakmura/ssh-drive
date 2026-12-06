# SSH Drive

English | [한국어](README.ko.md)

Mount SSH servers as Windows drive letters — and keep them mounted.

SSH Drive is a small tray app on top of [SSHFS-Win](https://github.com/winfsp/sshfs-win).
It watches each server and mounts it when it comes up, unmounts it when it goes away,
and remounts it if the connection drops. No more remounting by hand after a reboot.

![Demo: add a server, browse it in Explorer, search it with Everything, open an SSH terminal and the log](docs/screenshots/demo.gif)

![Main window](docs/screenshots/main.png)

## Use a remote server like a local folder

Once connected, the server is just another drive in Explorer. Open, edit, copy and drag files
with any Windows app — no separate SFTP client, no download/upload step.

![Remote server as drive S: in Explorer](docs/screenshots/explorer.png)

## Search remote files instantly with Everything

Because the server is a drive letter, [Everything](https://www.voidtools.com/) can index it.
Add the drive once and every file on the server shows up in Everything's instant search,
right next to your local files.

![Everything searching files on the SSH server](docs/screenshots/everything.png)

How to set it up in Everything:

1. **Tools → Options → Indexes → Folders → Add...** and pick the SSH Drive letter (for example `S:\`)
2. Choose a rescan schedule (for example every day, or every hour for busy servers)

> Tip: if you mounted the remote root `/`, add only the folders you need (for example `S:\home`, `S:\var\www`)
> instead of the whole drive, so Everything does not crawl `/proc` or `/sys`.

## Features

- **Stays connected**: checks each server every few seconds, mounts when reachable, unmounts when not, remounts if sshfs exits
- **Light**: single exe, about 35 MB RAM, near 0% CPU while idle
- **Manager window**: add, edit, duplicate, delete connections; open the drive in Explorer
- **One-click SSH terminal** that reuses the saved password
- **Passwords encrypted** with Windows DPAPI (current user only); key file auth also available
- **Built-in log viewer** with search and "problems only" filter
- **Start with Windows** option
- **Offline installer**: installs WinFsp and SSHFS-Win if they are missing

| Tray icon | Meaning |
|---|---|
| ![](assets/tray-ok.png) | All drives connected |
| ![](assets/tray-part.png) | Some drives connected |
| ![](assets/tray-none.png) | No drive connected |

## Usage

1. Run `SshDriveSetup.exe`. The manager window opens.
2. Click **추가 (Add)** and fill in host, user, password, remote folder and drive letter.

   ![Edit connection](docs/screenshots/edit.png)

3. Save. The drive appears in Explorer as soon as the server answers.
4. Close the window — SSH Drive keeps running in the tray. Right-click the tray icon to open a drive, the manager or the log.

When something goes wrong, open **로그 (Log)**:

![Log viewer](docs/screenshots/log.png)

## Install

Download `SshDriveSetup.exe` from [Releases](../../releases) and run it.

> The installer is not code-signed, so Windows SmartScreen may warn.
> Click **More info → Run anyway**, or build it yourself (below).

Requirements: Windows 10 or 11 (tested on a clean Windows 11 VM: install, mount, Explorer, Everything). .NET Framework 4.8 is built into Windows.

Uninstall from **Settings → Apps → SSH Drive**. WinFsp and SSHFS-Win stay installed; remove them there too if you no longer need them.

## Build

    build.bat

Uses the C# compiler built into Windows (no Visual Studio or SDK needed).
It downloads the official WinFsp and SSHFS-Win installers into `redist\` and produces
`build\SshDrive.exe` and `build\SshDriveSetup.exe`.

`screenshots.bat` regenerates the images in `docs/screenshots` from demo data in `docs/demo`
(no real servers are contacted).

Release files are built by GitHub Actions on a GitHub-hosted Windows runner
(`.github/workflows/build.yml`), from the source in this repository.

## Privacy

SSH Drive talks only to the servers you add. It sends no telemetry, has no update check
and does not transfer any information to other networked systems unless you ask it to.
Connection settings stay on your PC, next to `SshDrive.exe` (or in `%APPDATA%\SshDrive`
when that folder is not writable), with passwords encrypted by Windows DPAPI
for your Windows account.

## Support

If SSH Drive saves you time, you can support it on Ko-fi. Completely optional — SSH Drive stays free.

[![Support on Ko-fi](https://img.shields.io/badge/Ko--fi-Support%20SSH%20Drive-FF5E5B?logo=kofi&logoColor=white)](https://ko-fi.com/oakmura)

## License

SSH Drive is licensed under the [GNU GPL v3](LICENSE).

It uses and its installer redistributes, unmodified:

- **WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos** — https://github.com/winfsp/winfsp
- **SSHFS-Win** — https://github.com/winfsp/sshfs-win

See [THIRD_PARTY.md](THIRD_PARTY.md).
