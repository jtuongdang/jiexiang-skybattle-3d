<p align="center">
  <img src=".github/readme/djx-logo.webp" width="480" alt="DJX logo with the name 邓杰祥 (Dèng Jié Xiáng)">
</p>

# SkyBattle 3D

Created by **J TUONG** · JIEXIANGTECH (杰祥科技)

SkyBattle 3D is an arcade aerial combat game with online builds for macOS, Windows and iPhone. Fly 15 aircraft over Archipelago Frontier, explore Azure Coast in desktop Free Flight, or join online battles run by a dedicated server.

## Download

**1.1.0-rc.21 desktop playtest** · [Windows x64 Installer (.exe)](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-windows-x64-Setup.exe) · [macOS ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-macOS.zip) · [Windows x64 Portable ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.21/SkyBattle3D-1.1.0-rc.21-windows-x64.zip) · [Release notes and checksums](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/tag/v1.1.0-rc.21)

RC21 adds the 178 × 178 km Azure Coast Survival map, Nexus energy stations, convoy routes, and Vietnamese, English, and Simplified Chinese interface options. Survival uses DTLS, with a longer connection timeout for its encrypted handshake.

- **Windows:** Run **`SkyBattle3D-1.1.0-rc.21-windows-x64-Setup.exe`** to install and launch directly from your Desktop or Start Menu *(or extract the Portable ZIP and open `SkyBattle3D.exe`)*.
- **macOS:** Extract the ZIP, drag **`SkyBattle 3D.app`** into Applications, and open it.

Starting with rc.4, the sign-in screen and lobby show a notice when a newer download is available for your platform.

On desktop, sign in with Google and choose an online mode directly from the main Nexus lobby (or open **Chế độ Offline** for solo bot matches, Training, and Free Flight). The Azure playtest server must be running for online sessions. If the desktop client shows your device as pending, ask an administrator to approve it. iPhone Online uses email sign-in and is available as a development install from source. The ZIP downloads above are for desktop.

![SkyBattle Nexus Online-First Lobby showing VELYX Apex Chrome and the 5 online battle modes](.github/readme/nexus-lobby.webp)

*SkyBattle Nexus Online-first lobby with VELYX Apex Chrome on the orbital pad, direct online mode cards, and expandable Offline drawer.*

### Nexus UI Showcase (1.1.0-rc.15)

| **Offline Modes Drawer** | **Free Flight Map Showcase** |
| :---: | :---: |
| ![Offline Modes Drawer](.github/readme/nexus-offline-drawer.webp) | ![Free Flight Map Showcase](.github/readme/nexus-map-select.webp) |
| **3D Cyber Hangar & Fleet Roster** | **Aircraft Shop Showroom** |
| ![3D Cyber Hangar](.github/readme/nexus-hangar.webp) | ![Aircraft Shop Showroom](.github/readme/nexus-shop.webp) |

## Play

- **Training and Free Flight.** Practice tailing a target, lining up a shot, and locking missiles. Free Flight lets you explore the archipelago at your own pace.
- **Offline battles.** Capture three zones in Domination 4v4, fight in Team Deathmatch or Free for All, or stay alive through waves in Survival.
- **Online battles.** Contest objectives in Domination, patrol and claim supply drops in Endless Airspace, or join a private Elimination room by code.
- **Carrier Battle 4v4.** Each team has one Colossus commander and three pilots. Fighters travel in the mother ship’s side bays and launch with Shift. Destroy the enemy carrier to win. Pilots respawn at their carrier, and a teammate can take over an uncrewed carrier with R.
- **Aircraft and weapons.** Fly 15 aircraft with different handling and abilities, including Astra S-7, Ravager Midnight, VX-97 Lancer, and Xerathon H-9 Mk II. Supported models have charge-and-hold lasers in Training and online sessions. Five GLB rocket models provide missile bodies, exhaust, and smoke. Preview and select aircraft in the hangar, and manage unlocks through your pilot profile.
- **Pilot progression.** Use your online profile by signing in with Google on desktop or an email code on iPhone. Domination results contribute to match history and coin rewards.

| Control | Action |
| --- | --- |
| Mouse | Steer |
| W / S | Increase or decrease throttle |
| A / D | Roll |
| Shift | Boost |
| Hold left mouse button | Fire the primary weapon or charge an equipped laser |
| Right mouse button / E | Launch a missile after target lock |
| Q | Use the aircraft’s primary ability |
| H | Toggle mid-air Hover across all fighter aircraft (offline & online) |
| Gear button (⚙) / Esc | Open the Controls Guide & Flight Settings modal |

## Carrier Battle 4v4

Choose **Chiến hạm 4v4 · Chỉ huy** to command Colossus or **Chiến hạm 4v4 · Phi công** to fly a fighter. Each team has one commander seat and three pilot seats.

The carrier is approximately 733 flight units long and can fly between 65 and 600 metres above sea level. W/S changes forward or reverse thrust, and mouse steering controls heading and altitude. Hold left mouse for laser fire. Right mouse or E launches an anti-ship torpedo after target lock. Fighters remain attached to their bays while the carrier moves and press Shift to launch. Press R as a pilot to take over the team’s carrier when its commander seat is empty.

![Colossus controlled by an authenticated player on the Azure Carrier Battle server](.github/readme/azure-carrier-captain.png)

*Captured during an online connection from macOS to Azure. The commander’s carrier climbed from 90 to 121 metres. A separate pilot connection verified Astra S-7 boarding and launch.*

Admin’s **Rocket Management** supports GLB uploads, model preview, scale, orientation, exhaust colour, glow, and smoke. **Weapon Configuration** assigns the default rocket and allowed models to each aircraft. Published rocket revisions are pinned per match.

## Gameplay screenshots

### Azure Coast Open World (128 × 128 km) & Live HUD v1.1.0-rc.18

**RAVAGER Midnight** soaring above Lighthouse Island on the 128 × 128 km Azure Coast map with the redesigned tactical HUD (Minimap, live XP/Level meter above Shield/HP, `[ALT]` cursor toggle, and Rank chip).

![RAVAGER Midnight flying over Lighthouse Island on Azure Coast 128x128 km](.github/readme/azure-coast-ravager.webp)

**TITANCLAW-X Ω** over Azure Coast with `[ALT]` Free-Cursor Mode active and the Top-10 XP leaderboard expanded downward.

![TITANCLAW-X Ω on Azure Coast with expanded Top-10 XP leaderboard and ALT cursor toggle](.github/readme/azure-coast-titanclaw-top10.webp)

### Archipelago Frontier

**TITANCLAW-X Ω** locking onto Crimson-01 above the volcanic islands.

![TITANCLAW-X Ω locking onto Crimson-01 over Archipelago Frontier](.github/readme/titanclaw-x-omega.webp)

**VELYX Apex Chrome** banking over the turquoise island chain in daylight.

![VELYX Apex Chrome flying over Archipelago Frontier in daylight](.github/readme/velyx-apex-chrome.webp)

**Pink Phantom** with its glowing magenta wingtip trails locked on target.

![Pink Phantom locking onto target above the island chain](.github/readme/pink-phantom.webp)

## Run from source

Use **Godot 4.7.2 .NET** and a .NET SDK that supports **net8.0** for the game. The ASP.NET Core API targets **.NET 10**. The React Admin app uses **Node.js**.

Open [project.godot](project.godot) in the Godot .NET editor. Open [TrainingScene.tscn](scenes/modes/TrainingScene.tscn) and press **F6** to start Training directly. To build the game assembly from the repository root:

```sh
dotnet build SkyBattle3D.csproj
```

The export presets target the game client on **macOS Universal** and **Windows x64**, and the dedicated server on **Linux x64**.

## iPhone offline milestone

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

## iPhone online playtest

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

## Admin and private rooms

On a configured operator checkout, run `skybattle-ops admin` or `scripts/deployment/skybattle-ops admin` from the repository root. The command opens the loopback-only admin website through a local SSH tunnel. Use `skybattle-ops help` for VM status, service logs, room commands and admin tunnel controls.

In the admin UI, open **Vận hành & Phòng riêng**, apply a capacity of 2–8, then select **Tạo phòng nhanh**. Share the invite code with the pilots and select **Bắt đầu trận** once at least two have joined. Private Elimination runs on Archipelago Frontier.

In **Tài khoản & Kho**, the account list shows email, last activity and desktop access status. Under **Duyệt thiết bị chơi game**, admins can enable automatic approval for verified Google sign-ins on Windows, macOS and Linux. Devices previously registered to another account and accounts with a rejected or revoked desktop device require manual review. Existing eligible requests are checked when the client refreshes its profile. Each automatic approval shows its source in the device list.

## Technology and architecture

### Deployment diagram

```mermaid
flowchart TB
    desktop["Godot .NET client<br/>Windows / macOS"]
    iphone["iPhone client<br/>Online playtest"]
    browser["Admin browser"]
    releases["GitHub Releases<br/>Desktop packages<br/>Signed update manifest"]

    subgraph vm["Azure East Asia · Ubuntu VM"]
        proxy["Caddy<br/>HTTPS 443"]
        api["ASP.NET Core API<br/>127.0.0.1:5180<br/>Serves React Admin"]
        sessions["Godot .NET servers<br/>Domination · 7777<br/>Endless · 7780<br/>Elimination · 7781<br/>Carrier · 7782"]
        survival["Survival · Godot .NET<br/>Azure Coast<br/>178 × 178 km<br/>UDP 7783"]
    end
    sql[("Azure SQL")]

    desktop -->|HTTPS| releases
    desktop -->|HTTPS game API| proxy
    iphone -->|HTTPS game API| proxy
    browser -->|HTTPS /admin| proxy
    proxy -->|HTTP loopback| api
    desktop -->|ENet / UDP| sessions
    iphone -->|ENet / UDP| sessions
    desktop -->|ENet / DTLS| survival
    sessions -->|Server API| api
    survival -->|Server API| api
    api -->|Persistent game data| sql
```

```text
.
├── assets/                     Aircraft models, world assets and interface art
├── scenes/                     Login, hangar, flight, game modes and dedicated server
├── scripts/                    C# flight, combat, networking, UI and diagnostics
├── shaders/                    Terrain, atmosphere, aircraft and weapon effects
├── backend/SkyBattle3D.Api/      Pilot accounts, economy, match results and game settings
└── frontend/admin/             Web console for aircraft and versioned tuning
```

See [Deployment](DEPLOYMENT.md) for service configuration and [System overview](SkyBattle-3D-Kien-truc-he-thong.docx) for background on the project.

## Laser tuning

Admin can tune charge time, maximum beam duration, damage per second, and range for each laser-equipped aircraft. Draft settings are applied after publication. The dedicated server loads the published version when it starts a match or session, calculates beam hits and damage, and sends beam and impact states to clients. Each running match keeps its starting configuration.

TITANCLAW-X Ω and Ravager Midnight have separate heavy-laser settings, enlarged engine effects and layered electric beams. Their default lock time is 0.1 seconds, with damage set to twice the aircraft's rocket damage and a cooldown between shots. Admin can publish different settings for each aircraft. W/S remains throttle control, left mouse fires the laser, and E or right mouse fires rockets.

## Battlefields

- **Archipelago Frontier** hosts the offline combat modes and the online Domination, Endless Airspace, private Elimination and Carrier Battle modes.
- **Azure Coast** is available in desktop Free Flight. Choose the lighthouse or the snowy canyon as your starting point.

Older desktop downloads may still display Vành Đai Hắc Thạch in their menus. Its online endpoints have been retired.

## Verification

The project includes automated Godot checks for training, flight, hangar, and online flows. Run the training regression for Apex Chrome with the Godot .NET editor executable on your PATH:

```sh
godot --headless --path . res://scenes/flight/FlightTestScene.tscn -- \
  --autotest-training --aircraft velyx_apex --no-backend
```

Carrier Battle tests used eight authenticated ENet clients locally to verify role limits, moving bays, launches, fighter destruction and respawn, carrier lasers and torpedoes, commander takeover, and victory. An authenticated macOS client also verified both commander flight and fighter launch against Azure. Windows packages have archive and checksum verification, with runtime testing still pending.

Two-client local tests verified laser charging, impact replication, and server-calculated shield damage in Domination, Endless Airspace, and Elimination. The Domination test also checked that publishing changes during a match did not change the configuration already in use.

## Developer

**JIEXIANGTECH (杰祥科技)**
