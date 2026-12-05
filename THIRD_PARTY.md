# Third-party software

The SSH Drive installer (`SshDriveSetup.exe`) contains the following installers, unmodified,
exactly as published by their projects. They are installed only when missing.

| Component | Version | License | Source |
|---|---|---|---|
| WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos | 2.1.25156 | GPLv3 with FLOSS exception | https://github.com/winfsp/winfsp/tree/v2.1 · [installer](https://github.com/winfsp/winfsp/releases/tag/v2.1) |
| SSHFS-Win | 3.5.20357 | GPLv2 or later (bundles Cygwin LGPLv3, GLib2 LGPLv2, SSH components under BSD-type licenses) | https://github.com/winfsp/sshfs-win/tree/v3.5.20357 · [installer](https://github.com/winfsp/sshfs-win/releases/tag/v3.5.20357) |

SSH Drive itself does not link to either project. It starts `sshfs.exe` from SSHFS-Win as a separate process.

SSH Drive is distributed under the GNU GPL v3 (see [LICENSE](LICENSE)), which satisfies the
WinFsp FLOSS exception. The WinFsp copyright notice and repository link are shown in the
app (tray menu → 정보 / About) and in this documentation.
