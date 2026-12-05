# SSH Drive

Mount SSH servers as Windows drive letters — and keep them mounted.

SSH Drive is a small tray app on top of [SSHFS-Win](https://github.com/winfsp/sshfs-win).
It watches each server and mounts it when it comes up, unmounts it when it goes away,
and remounts it if the connection drops. No more remounting by hand after a reboot.

![Main window](docs/screenshots/main.png)

> The UI is currently in Korean. English UI is planned.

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

Requirements: Windows 10 or 11 (tested on Windows 11). .NET Framework 4.8 is built into Windows.

Uninstall from **Settings → Apps → SSH Drive**. WinFsp and SSHFS-Win stay installed; remove them there too if you no longer need them.

## Build

    build.bat

Uses the C# compiler built into Windows (no Visual Studio or SDK needed).
It downloads the official WinFsp and SSHFS-Win installers into `redist\` and produces
`build\SshDrive.exe` and `build\SshDriveSetup.exe`.

`screenshots.bat` regenerates the images in `docs/screenshots` from demo data in `docs/demo`
(no real servers are contacted).

## Support

If SSH Drive saves you time, a coffee is appreciated. *(donation link coming soon)*

## License

SSH Drive is licensed under the [GNU GPL v3](LICENSE).

It uses and its installer redistributes, unmodified:

- **WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos** — https://github.com/winfsp/winfsp
- **SSHFS-Win** — https://github.com/winfsp/sshfs-win

See [THIRD_PARTY.md](THIRD_PARTY.md).
