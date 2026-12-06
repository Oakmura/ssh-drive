# SSH Drive

[English](README.md) | 한국어

SSH 서버를 Windows 드라이브로 붙여 두고, 끊기면 스스로 다시 붙이는 트레이 프로그램입니다.

[SSHFS-Win](https://github.com/winfsp/sshfs-win) 위에서 동작합니다. 서버마다 몇 초 간격으로 상태를 확인해서,
켜지면 드라이브로 연결하고 꺼지면 해제하고, 연결이 끊기면 다시 붙입니다.
서버를 재부팅할 때마다 손으로 다시 연결하던 일을 없애려고 만들었습니다.

![시연: 서버 추가, 탐색기로 둘러보기, Everything 으로 검색, SSH 터미널과 로그 열기](docs/screenshots/demo.gif)

![연결 관리 창](docs/screenshots/main.png)

화면 문구는 영어입니다.

## 원격 서버를 내 PC 폴더처럼

연결되면 서버가 탐색기의 드라이브 하나가 됩니다. 별도의 SFTP 프로그램 없이, 내려받고 올리는 과정 없이
어떤 Windows 프로그램으로든 파일을 열고, 고치고, 복사하고, 끌어다 놓을 수 있습니다.

![탐색기에서 S: 드라이브로 보이는 원격 서버](docs/screenshots/explorer.png)

## Everything 으로 원격 파일까지 바로 검색

드라이브 문자로 붙어 있으니 [Everything](https://www.voidtools.com/) 이 색인할 수 있습니다.
한 번 등록해 두면 서버의 파일이 내 PC 파일과 함께 Everything 즉시 검색에 나옵니다.

![SSH 서버의 파일을 검색하는 Everything](docs/screenshots/everything.png)

Everything 설정 방법:

1. **Tools → Options → Indexes → Folders → Add...** 에서 SSH Drive 드라이브 문자(예: `S:\`)를 고릅니다
2. 다시 읽는 주기를 고릅니다 (예: 매일, 자주 바뀌는 서버면 매시간)

> 원격 `/` 전체를 붙였다면 드라이브 전체 대신 필요한 폴더만(예: `S:\home`, `S:\var\www`) 추가하세요.
> `/proc`, `/sys` 까지 훑지 않게 하기 위해서입니다.

## 기능

- **연결 유지**: 서버가 응답하면 연결, 응답이 없으면 해제, sshfs 가 끝나면 다시 연결
- **가벼움**: exe 하나, 메모리 약 35MB, 대기 중 CPU 거의 0
- **연결 관리 창**: 추가, 편집, 복제, 삭제, 탐색기로 열기
- **SSH 터미널 바로 열기**: 저장된 비밀번호를 다시 입력하지 않음
- **비밀번호 암호화**: Windows DPAPI (현재 Windows 계정만 풀 수 있음), 키 파일 인증도 지원
- **로그 보기**: 검색, 문제만 보기
- **Windows 시작 시 자동 실행**
- **오프라인 설치**: WinFsp, SSHFS-Win 이 없으면 함께 설치

| 트레이 아이콘 | 뜻 |
|---|---|
| ![](assets/tray-ok.png) | 모든 드라이브 연결됨 |
| ![](assets/tray-part.png) | 일부만 연결됨 |
| ![](assets/tray-none.png) | 연결된 드라이브 없음 |

## 사용법

1. `SshDriveSetup.exe` 를 실행하면 연결 관리 창이 뜹니다.
2. **추가** 를 눌러 호스트, 사용자, 비밀번호, 원격 폴더, 드라이브 문자를 입력합니다.

   ![연결 편집](docs/screenshots/edit.png)

3. 저장하면 서버가 응답하는 즉시 탐색기에 드라이브가 생깁니다.
4. 창을 닫아도 트레이에서 계속 동작합니다. 트레이 아이콘을 오른쪽 클릭하면 드라이브, 연결 관리, 로그를 열 수 있습니다.

연결이 안 될 때는 **로그** 를 열어 보세요.

![로그](docs/screenshots/log.png)

## 설치

[Releases](../../releases) 에서 `SshDriveSetup.exe` 를 받아 실행합니다.

> 설치 파일에 코드 서명이 없어 SmartScreen 경고가 뜰 수 있습니다.
> **추가 정보 → 실행** 을 누르거나, 아래 방법으로 직접 빌드하세요.

Windows 10, 11 (깨끗한 Windows 11 VM 에서 설치, 연결, 탐색기, Everything 까지 확인). .NET Framework 4.8 은 Windows 에 기본으로 들어 있습니다.

제거는 **설정 → 앱 → SSH Drive**. WinFsp 와 SSHFS-Win 은 남으니 필요 없으면 같은 곳에서 따로 제거하세요.

## 빌드

    build.bat

Windows 에 들어 있는 C# 컴파일러를 쓰므로 Visual Studio 나 SDK 가 필요 없습니다.
WinFsp, SSHFS-Win 공식 설치 파일을 `redist\` 에 내려받고 `build\SshDrive.exe`, `build\SshDriveSetup.exe` 를 만듭니다.

배포 파일은 GitHub Actions 가 GitHub 호스팅 Windows 러너에서 이 저장소 소스로 빌드합니다
(`.github/workflows/build.yml`).

## 개인정보

SSH Drive 는 사용자가 추가한 서버하고만 통신합니다. 사용 통계를 보내지 않고, 업데이트 확인도 하지 않으며,
사용자가 요청하지 않는 한 다른 네트워크 시스템으로 어떤 정보도 보내지 않습니다.
연결 설정은 PC 안, `SshDrive.exe` 와 같은 폴더(쓸 수 없으면 `%APPDATA%\SshDrive`)에 저장하고, 비밀번호는 Windows DPAPI 로 현재 Windows 계정에 묶어 암호화합니다.

## 후원

SSH Drive 가 시간을 아껴 드렸다면 Ko-fi 로 응원해 주세요. 후원은 선택이고, SSH Drive 는 계속 무료입니다.

[![Ko-fi 로 후원하기](https://img.shields.io/badge/Ko--fi-Support%20SSH%20Drive-FF5E5B?logo=kofi&logoColor=white)](https://ko-fi.com/oakmura)

## 라이선스

[GNU GPL v3](LICENSE). 다음 오픈소스를 사용하며, 설치 파일에 수정 없이 함께 넣어 배포합니다.

- **WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos** — https://github.com/winfsp/winfsp
- **SSHFS-Win** — https://github.com/winfsp/sshfs-win

자세한 내용은 [THIRD_PARTY.md](THIRD_PARTY.md).
