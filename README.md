English | [Tiếng Việt](#tiếng-việt)

[Releases](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases) · [iPhone builds](#iphone-builds) · [Operations](#operations)

# SkyBattle 3D

> **Aerial combat where the server decides who got hit.** Fly 15 aircraft in solo modes or online battles, on macOS, Windows and iPhone.

[![License: PolyForm Noncommercial](https://img.shields.io/badge/License-PolyForm%20NC%201.0.0-yellow.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/jtuongdang/jiexiang-skybattle-3d?include_prereleases)](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases)
![Godot 4.7 .NET](https://img.shields.io/badge/Godot-4.7%20.NET-478cbf)
![C#](https://img.shields.io/badge/C%23-.NET%208-512bd4)
![Aircraft: 15](https://img.shields.io/badge/Aircraft-15-orange)
![Online modes: 5](https://img.shields.io/badge/Online%20modes-5-green)

![VELYX Apex Chrome over Archipelago Frontier](.github/readme/velyx-apex-chrome.webp)

---

## Overview

SkyBattle 3D is an arcade flight combat game built with Godot and C#. You can train against bots offline, or join online matches run by a dedicated server.

In online matches, the server calculates beam hits and damage and sends the result to every client. Each match also keeps the weapon settings it started with, so a balance change never lands in the middle of a fight.

```
Pilot holds fire
  → Client sends input over ENet
  → Dedicated server charges the laser, checks the hit, applies damage
  → Every client receives the same beam and impact state
```

---

## Showcase

| Nexus lobby | Hangar |
| :---: | :---: |
| ![Online lobby with five battle modes](.github/readme/nexus-lobby.webp) | ![3D hangar and aircraft roster](.github/readme/nexus-hangar.webp) |
| **Carrier Battle 4v4** | **Azure Coast** |
| ![Commanding the Colossus carrier](.github/readme/azure-carrier-captain.png) | ![RAVAGER Midnight over Lighthouse Island](.github/readme/azure-coast-ravager.webp) |
| **TITANCLAW-X Ω** | **Pink Phantom** |
| ![TITANCLAW-X Ω locking on to a target](.github/readme/titanclaw-x-omega.webp) | ![Pink Phantom with magenta wingtip trails](.github/readme/pink-phantom.webp) |

---

## Features

- **Five online modes**: Domination, Endless Airspace, private Elimination rooms, Carrier Battle 4v4 and Survival
- **Six offline modes**: Training, Free Flight, Domination, Team Deathmatch, Free for All and Survival
- **Carrier Battle**: one commander flies the Colossus, three pilots launch from its side bays, and the team that destroys the enemy carrier wins
- **15 aircraft** with their own handling and abilities, plus charge-and-hold lasers and lock-on rockets
- **Two maps**: Archipelago Frontier, and the much larger Azure Coast for Free Flight and online Survival
- **Pilot profile** with match history, coins and unlocks, through Google sign-in on desktop or an email code on iPhone
- **Reconnect on iPhone**: the server holds your slot for 90 seconds after a dropped connection
- **Admin console** for rooms, accounts and versioned weapon tuning
- **Three languages**: Vietnamese, English and Simplified Chinese

---

## Installation

Download the current desktop playtest, **1.1.0-rc.21**:

| Platform | File |
|---|---|
| Windows x64 | [Installer (.exe)](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-windows-x64-Setup.exe) or [portable ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-windows-x64.zip) |
| macOS | [ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-macOS.zip), then drag `SkyBattle 3D.app` into Applications |
| iPhone | Build from source and sign with your own Apple team: [iPhone builds](#iphone-builds) |

Checksums are on the [release page](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/tag/v1.1.0-rc.21).

Online play needs the playtest server to be running. If the game shows your device as pending, an administrator has to approve it first. The offline modes work without either.

---

## Controls

| Control | Action |
| --- | --- |
| Mouse | Steer |
| W / S | Throttle up or down |
| A / D | Roll |
| Shift | Boost, or launch from the carrier |
| Hold left mouse | Fire the main weapon, or charge the laser |
| Right mouse / E | Launch a rocket after lock-on |
| Q | Aircraft ability |
| H | Hover |
| R | Take over an uncrewed carrier |
| Esc | Controls guide and flight settings |

---

## Run from source

You need **Godot 4.7.2 .NET** and a .NET SDK that supports `net8.0`. The API targets .NET 10, and the admin console uses Node.js.

```sh
git clone https://github.com/jtuongdang/jiexiang-skybattle-3d.git
cd jiexiang-skybattle-3d
dotnet build SkyBattle3D.csproj
```

Open `project.godot` in the Godot .NET editor, open `scenes/modes/TrainingScene.tscn` and press **F6** to fly straight away.

Run the training check without a backend:

```sh
godot --headless --path . res://scenes/flight/FlightTestScene.tscn -- \
  --autotest-training --aircraft velyx_apex --no-backend
```

---

## Architecture

```mermaid
flowchart LR
    desktop["Desktop client"] -->|HTTPS| proxy
    iphone["iPhone client"] -->|HTTPS| proxy
    admin["Admin console"] -->|HTTPS| proxy
    subgraph server["Linux server"]
        proxy["Caddy"] --> api["ASP.NET Core API"]
        matches["Match servers<br/>Domination · Endless<br/>Elimination · Carrier"] --> api
        survival["Survival server"] --> api
    end
    desktop -->|ENet / UDP| matches
    iphone -->|ENet / UDP| matches
    desktop -->|ENet / DTLS| survival
    api --> sql[("Azure SQL")]
```

## File structure

```
jiexiang-skybattle-3d/
├── assets/                    # Aircraft, world, audio and interface art
├── scenes/                    # Login, hangar, flight, modes, servers
├── scripts/                   # C# flight, combat, networking and UI
├── shaders/                   # Terrain, atmosphere, engines and weapons
├── backend/SkyBattle3D.Api/   # Accounts, economy, results, game settings
└── frontend/admin/            # React admin console
```

---

## Troubleshooting

| Symptom | Cause | Fix |
|---------|-------|-----|
| Online modes will not connect | The playtest server is offline | Play the offline modes, or try again later |
| Device shows as pending | New desktop devices may need approval | Ask an administrator to approve it |
| An old download lists Vành Đai Hắc Thạch | That map's online servers are retired | Install the latest release |

## Status

This is a playtest, not a finished release. Two-client tests cover laser hits in Domination, Endless Airspace and Elimination, and eight-client tests cover Carrier Battle. A full match from the updated iPhone build against the hosted server has not been verified yet. Details are in [Operations](#operations).

---

## iPhone builds

<details>
<summary><strong>Offline build, online playtest and how to install</strong></summary>

### iPhone offline milestone

**`v1.1.0-ios-offline`** marks the offline mobile build installed and tested on an iPhone XS running iOS 18.7.8. The user confirmed touch steering, the Nexus lobby, offline gameplay, master aircraft in the hangar and smooth master-aircraft flight. Device FPS, sustained memory use and temperature have not been measured. Desktop exports keep their existing entry point and controls.

The mobile Nexus lobby uses the desktop orbital-deck artwork, SKYBATTLE wordmark, gold menu and an interactive 3D showcase. It includes a paginated Hangar, an offline aircraft collection, local audio/camera/control settings and 15 pilot aircraft. Six offline modes—Training, Free Flight, Domination, Team Deathmatch, Free For All and Survival—take place on Archipelago Frontier. Aircraft selection is saved locally.

The lobby and Hangar load desktop master/showcase assets where available. The local pilot also displays its master in flight with a nearby chase camera, switching to the prepared Game hull at longer camera distances. Separate enter/exit distances prevent flicker, and switching changes hull visibility without reloading assets or changing physics and weapon hardpoints. Bots retain Game meshes. Seven aircraft have separate hangar files: Titanclaw, Ravager, Astra S-7, VX-97 Lancer, Xerathon, VELYX Apex and Pink Phantom; the last two share the Game mesh polygon counts. Viper R, Titan G and Phantom V retain procedural placeholder models. The carrier uses separate captain controls and is excluded from the mobile pilot selector.

Touch controls cover steering, throttle, roll, primary fire/laser, rockets, boost and each aircraft’s active skill. Left-stick and right-swipe steering combine to turn the aircraft, with the camera following it. Releasing either finger preserves the other input; weapon buttons keep independent touches. The combat HUD shows health/shield bars, team radar, lock progress, skill cooldowns, missile warnings, per-mode objectives, scores and results. The pause menu supports replay of the same mode, Free Flight and return to the lobby. Backgrounding releases held controls and pauses the session.

This mobile build runs offline and disables backend requests and desktop Google login. It targets 30 FPS with reduced 3D resolution, repaired aircraft lighting normals and disabled directional shadows; the hangar also limits particle and light effects. Online play, account purchases and carrier controls are outside this milestone.

Preview with the matching Godot .NET editor:

```sh
godot --path . res://scenes/mobile/MobilePlaytest.tscn -- --mobile-playtest
```

Build an unsigned iPhone app on a Mac with Xcode and the matching Godot .NET iOS templates:

```sh
GODOT_BIN=/path/to/Godot scripts/deployment/package-ios-playtest.sh
```

The script creates `builds/ios-playtest/xcode/SkyBattleMobile.xcodeproj` and an unsigned ARM64 app. Compiler parallelism and Xcode are limited to one job. Sign and install using your own Apple team and connected, trusted iPhone; the optional `--no-launch` leaves the app closed:

```sh
scripts/deployment/install-ios-playtest.sh APPLE_TEAM_ID IPHONE_UDID --no-launch
```

Build outputs, signing credentials, provisioning profiles and device installation logs stay local. This Git milestone contains source code; it does not distribute a universally installable iPhone package.

Validation covered all 12 mode/map routes, eight combat-result/replay routes, multi-touch flight controls, seven master-model selections and near/far switches, and Titanclaw/Ravager laser damage and rocket hits in a 4v4 scene with seven bots. Diagnostic scenes live under `scenes/mobile/` and run with `--mobile-playtest`; use an isolated `--settings-file` when running them. Automated diagnostics report ObjectDB instances at shutdown; sustained device memory behavior has not been profiled.

### iPhone online playtest

1. In the iPhone lobby, open **PHI CÔNG**, enter your email address, and request a code. Enter the six-digit code from your inbox and confirm sign-in.
2. Choose **CHƠI ONLINE** and select Domination 4v4, Endless Airspace, private Elimination, or Carrier Battle 4v4. For Carrier Battle, select the pilot or captain role.
3. For a private match, select **PHÒNG RIÊNG · SINH TỒN**, choose the map the host used, enter the eight-character invite code, and tap **VÀO TRẬN ONLINE**. The host starts the match once at least two pilots have joined.

The flight HUD shows a small arrow around the aiming reticle with the distance to the nearest detected enemy outside the camera view or whose target bracket cannot be drawn. Touch controls support steering from both sides, weapons, boost, abilities, carrier roles and spectator cycling. You can open the in-flight menu while the server keeps the match running.

If the iPhone loses the connection during a match, it tries to reconnect up to three times. With the updated dedicated server, authenticated iPhone players have a 90-second window after the server detects the disconnection. After reopening the app, choose **VÀO LẠI TRẬN ĐANG CHƠI** in the online menu. The server checks the account, original session and running match before restoring the slot. An elimination already recorded by the server still applies.

The **PHI CÔNG** panel lets signed-in iPhone players request permanent account deletion. The API removes the player's sessions, inventory, balance history and personal match rows after confirmation.

Email codes expire after five minutes and work once on the installation that requested them. Verified email addresses reuse the existing pilot account and inventory. The client uses a short-lived join ticket, and device access rules still apply. Outstanding codes are stored in the API process and expire if it restarts.

The online build with the updated HUD and reconnect behavior was installed and opened on an iPhone XS. A rendered HUD check confirmed the arrow and distance in both directions. Local tests with two ENet clients passed all eight mode/map routes, including dropping the connection during Elimination and rejoining the original room and slot. A full match from the updated iPhone build against Azure remains unverified.

Build and install the online playtest from a Mac with Xcode, the matching Godot .NET iOS templates, and a trusted iPhone:

```sh
SKYBATTLE_MOBILE_ONLINE=1 GODOT_BIN=/path/to/Godot scripts/deployment/package-ios-playtest.sh
scripts/deployment/install-ios-playtest.sh APPLE_TEAM_ID IPHONE_UDID
```

`SKYBATTLE_MOBILE_API_URL` and `SKYBATTLE_MOBILE_GAME_HOST` override the playtest endpoints when needed. The account API requires HTTPS. Email delivery requires a server-side SMTP configuration.

Run the local multiplayer check and the isolated email/account tests:

```sh
godot --headless --path . res://scenes/mobile/MobileOnlineFlowAutotest.tscn -- \
  --mobile-playtest --mobile-online --no-backend --port 17785
godot --headless --path . res://scenes/mobile/MobileOnlineFlowAutotest.tscn -- \
  --mobile-playtest --mobile-online --resume-qa --port 17785 --settings-file /tmp/skybattle-resume-qa.cfg
dotnet run --project backend/SkyBattle3D.Api.Tests/SkyBattle3D.Api.Tests.csproj
```

</details>

## Operations

<details>
<summary><strong>Admin tools, private rooms, weapon tuning and verification</strong></summary>

### Admin and private rooms

On a configured operator checkout, run `skybattle-ops admin` or `scripts/deployment/skybattle-ops admin` from the repository root. The command opens the loopback-only admin website through a local SSH tunnel. Use `skybattle-ops help` for VM status, service logs, room commands and admin tunnel controls.

In the admin UI, open **Vận hành & Phòng riêng**, apply a capacity of 2–8, then select **Tạo phòng nhanh**. Share the invite code with the pilots and select **Bắt đầu trận** once at least two have joined. Private Elimination runs on Archipelago Frontier.

In **Tài khoản & Kho**, the account list shows email, last activity and desktop access status. Under **Duyệt thiết bị chơi game**, admins can enable automatic approval for verified Google sign-ins on Windows, macOS and Linux. Devices previously registered to another account and accounts with a rejected or revoked desktop device require manual review. Existing eligible requests are checked when the client refreshes its profile. Each automatic approval shows its source in the device list.

### Laser tuning

Admin can tune charge time, maximum beam duration, damage per second, and range for each laser-equipped aircraft. Draft settings are applied after publication. The dedicated server loads the published version when it starts a match or session, calculates beam hits and damage, and sends beam and impact states to clients. Each running match keeps its starting configuration.

TITANCLAW-X Ω and Ravager Midnight have separate heavy-laser settings, enlarged engine effects and layered electric beams. Their default lock time is 0.1 seconds, with damage set to twice the aircraft's rocket damage and a cooldown between shots. Admin can publish different settings for each aircraft. W/S remains throttle control, left mouse fires the laser, and E or right mouse fires rockets.

### Verification

The project includes automated Godot checks for training, flight, hangar, and online flows. Run the training regression for Apex Chrome with the Godot .NET editor executable on your PATH:

```sh
godot --headless --path . res://scenes/flight/FlightTestScene.tscn -- \
  --autotest-training --aircraft velyx_apex --no-backend
```

Carrier Battle tests used eight authenticated ENet clients locally to verify role limits, moving bays, launches, fighter destruction and respawn, carrier lasers and torpedoes, commander takeover, and victory. An authenticated macOS client also verified both commander flight and fighter launch against Azure. Windows packages have archive and checksum verification, with runtime testing still pending.

Two-client local tests verified laser charging, impact replication, and server-calculated shield damage in Domination, Endless Airspace, and Elimination. The Domination test also checked that publishing changes during a match did not change the configuration already in use.

### Rocket and weapon configuration

Admin’s **Rocket Management** supports GLB uploads, model preview, scale, orientation, exhaust colour, glow, and smoke. **Weapon Configuration** assigns the default rocket and allowed models to each aircraft. Published rocket revisions are pinned per match.

</details>

## Tiếng Việt

<details>
<summary><strong>Xem bản tiếng Việt</strong></summary>

> **Không chiến mà máy chủ quyết định ai trúng đạn.** Lái 15 máy bay ở chế độ chơi đơn hoặc trực tuyến, trên macOS, Windows và iPhone.

### Tổng quan

SkyBattle 3D là game không chiến phong cách arcade, làm bằng Godot và C#. Bạn có thể luyện tập với bot khi không có mạng, hoặc vào trận trực tuyến do máy chủ riêng điều khiển.

Trong trận trực tuyến, máy chủ tính tia laser trúng đích và sát thương rồi gửi kết quả cho mọi người chơi. Mỗi trận giữ nguyên cấu hình vũ khí lúc bắt đầu, nên thay đổi cân bằng không chen vào giữa trận.

```
Phi công giữ nút bắn
  → Máy khách gửi thao tác qua ENet
  → Máy chủ nạp laser, kiểm tra trúng đích, trừ máu
  → Mọi máy khách nhận cùng một kết quả
```

### Tính năng

- **Năm chế độ trực tuyến**: Domination, Endless Airspace, phòng riêng Elimination, Chiến hạm 4v4 và Survival
- **Sáu chế độ ngoại tuyến**: Huấn luyện, Bay tự do, Domination, Team Deathmatch, Free for All và Survival
- **Chiến hạm 4v4**: một người chỉ huy tàu mẹ Colossus, ba phi công xuất kích từ khoang bên, đội phá được tàu mẹ đối phương sẽ thắng
- **15 máy bay** có cách điều khiển và kỹ năng riêng, kèm laser nạp giữ và rocket khóa mục tiêu
- **Hai bản đồ**: Archipelago Frontier, và Azure Coast rộng hơn nhiều cho Bay tự do và Survival trực tuyến
- **Hồ sơ phi công** lưu lịch sử trận, xu và máy bay đã mở, đăng nhập bằng Google trên máy tính hoặc mã email trên iPhone
- **Vào lại trận trên iPhone**: máy chủ giữ chỗ 90 giây sau khi mất kết nối
- **Trang quản trị** cho phòng chơi, tài khoản và cấu hình vũ khí theo phiên bản
- **Ba ngôn ngữ**: Việt, Anh và Trung giản thể

### Cài đặt

Tải bản chơi thử cho máy tính, **1.1.0-rc.21**:

| Nền tảng | Tệp |
|---|---|
| Windows x64 | [Bộ cài (.exe)](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-windows-x64-Setup.exe) hoặc [ZIP chạy ngay](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-windows-x64.zip) |
| macOS | [ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-macOS.zip), rồi kéo `SkyBattle 3D.app` vào Applications |
| iPhone | Dựng từ mã nguồn và ký bằng tài khoản Apple của bạn: [Bản iPhone](#iphone-builds) |

Mã kiểm tra nằm ở [trang phát hành](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/tag/v1.1.0-rc.21).

Chơi trực tuyến cần máy chủ thử nghiệm đang bật. Nếu game báo thiết bị đang chờ duyệt, quản trị viên phải duyệt trước. Các chế độ ngoại tuyến không cần hai điều này.

### Điều khiển

| Phím | Tác dụng |
| --- | --- |
| Chuột | Lái |
| W / S | Tăng hoặc giảm ga |
| A / D | Lộn nghiêng |
| Shift | Tăng tốc, hoặc xuất kích từ tàu mẹ |
| Giữ chuột trái | Bắn vũ khí chính hoặc nạp laser |
| Chuột phải / E | Phóng rocket sau khi khóa mục tiêu |
| Q | Kỹ năng máy bay |
| H | Bay đứng yên |
| R | Tiếp quản tàu mẹ không người lái |
| Esc | Hướng dẫn điều khiển và cài đặt bay |

### Chạy từ mã nguồn

Cần **Godot 4.7.2 .NET** và .NET SDK hỗ trợ `net8.0`. API dùng .NET 10, trang quản trị dùng Node.js.

```sh
git clone https://github.com/jtuongdang/jiexiang-skybattle-3d.git
cd jiexiang-skybattle-3d
dotnet build SkyBattle3D.csproj
```

Mở `project.godot` bằng Godot .NET, mở `scenes/modes/TrainingScene.tscn` rồi nhấn **F6** để bay ngay.

Chạy bài kiểm tra huấn luyện, không cần backend:

```sh
godot --headless --path . res://scenes/flight/FlightTestScene.tscn -- \
  --autotest-training --aircraft velyx_apex --no-backend
```

### Kiến trúc

```mermaid
flowchart LR
    desktop["Game trên máy tính"] -->|HTTPS| proxy
    iphone["Game trên iPhone"] -->|HTTPS| proxy
    admin["Trang quản trị"] -->|HTTPS| proxy
    subgraph server["Máy chủ Linux"]
        proxy["Caddy"] --> api["ASP.NET Core API"]
        matches["Máy chủ trận đấu<br/>Domination · Endless<br/>Elimination · Carrier"] --> api
        survival["Máy chủ Survival"] --> api
    end
    desktop -->|ENet / UDP| matches
    iphone -->|ENet / UDP| matches
    desktop -->|ENet / DTLS| survival
    api --> sql[("Azure SQL")]
```

### Cấu trúc thư mục

```
jiexiang-skybattle-3d/
├── assets/                    # Máy bay, thế giới, âm thanh, giao diện
├── scenes/                    # Đăng nhập, hangar, bay, chế độ, máy chủ
├── scripts/                   # C#: bay, chiến đấu, mạng, giao diện
├── shaders/                   # Địa hình, khí quyển, động cơ, vũ khí
├── backend/SkyBattle3D.Api/   # Tài khoản, kinh tế, kết quả, cấu hình
└── frontend/admin/            # Trang quản trị React
```

### Xử lý sự cố

| Hiện tượng | Nguyên nhân | Cách xử lý |
|---------|-------|-----|
| Không vào được chế độ trực tuyến | Máy chủ thử nghiệm đang tắt | Chơi ngoại tuyến hoặc thử lại sau |
| Thiết bị báo đang chờ duyệt | Máy tính mới có thể cần duyệt | Nhờ quản trị viên duyệt |
| Bản cũ còn hiện Vành Đai Hắc Thạch | Máy chủ của bản đồ này đã ngừng | Cài bản mới nhất |

### Trạng thái

Đây là bản chơi thử, chưa phải bản hoàn chỉnh. Laser đã được thử với hai máy khách ở Domination, Endless Airspace và Elimination. Chiến hạm 4v4 đã được thử với tám máy khách. Chưa xác minh trọn một trận từ bản iPhone mới với máy chủ thật. Xem thêm ở [Vận hành](#operations).

### Giấy phép

[PolyForm Noncommercial 1.0.0](LICENSE) © 2026 J Tuong. Thành phần bên thứ ba giữ giấy phép riêng, liệt kê trong [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).

</details>

## License

[PolyForm Noncommercial 1.0.0](LICENSE) © 2026 J Tuong. Third-party components keep their own licenses, listed in [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt).
