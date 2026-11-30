<p align="center">
  <img src=".github/readme/djx-logo.webp" width="480" alt="DJX logo with the name 邓杰祥 (Dèng Jié Xiáng)">
</p>

# SkyBattle 3D

Created by **J TUONG** · JIEXIANGTECH (杰祥科技)

SkyBattle 3D is an arcade aerial combat game for macOS and Windows with an iPhone playtest. Learn to fly over Archipelago Frontier, choose from the aircraft roster, command a flying carrier, and take the same controls into online battles run by a dedicated server.

## Download

**1.1.0-rc.8 online playtest** · [macOS ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.8/SkyBattle3D-1.1.0-rc.8-macOS.zip) · [Windows x64 ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.8/SkyBattle3D-1.1.0-rc.8-windows-x64.zip) · [Release notes and checksums](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/tag/v1.1.0-rc.8)

Extract the ZIP, then open **SkyBattle 3D.app** on macOS or **SkyBattle3D.exe** on Windows.

Starting with rc.4, the sign-in screen and lobby show a notice when a newer download is available for your platform.

Sign in with Google, choose an online mode, and select **Archipelago Frontier** or **Vành Đai Hắc Thạch** to join the Azure playtest server while it is running. Both maps support Domination, Endless Airspace, private Elimination rooms and Carrier Battle. If your device shows as pending, an administrator must approve it before you can play online.

![In-game SkyBattle Nexus lobby showing TITANCLAW-X Ω, mode selection, and the VÀO TRẬN button](.github/readme/nexus-lobby.webp)

*SkyBattle Nexus lobby with TITANCLAW-X Ω on display.*

## Play

- **Training and Free Flight.** Practice tailing a target, lining up a shot, and locking missiles. Free Flight lets you explore the archipelago at your own pace.
- **Offline battles.** Capture three zones in Domination 4v4, fight in Team Deathmatch or Free for All, or stay alive through waves in Survival.
- **Online battles.** Contest objectives in Domination, patrol and claim supply drops in Endless Airspace, or join a private Elimination room by code.
- **Carrier Battle 4v4.** Each team has one Colossus commander and three pilots. Fighters travel in the mother ship’s side bays and launch with Shift. Destroy the enemy carrier to win. Pilots respawn at their carrier, and a teammate can take over an uncrewed carrier with R.
- **Aircraft and weapons.** Fly aircraft with different handling and abilities, including Astra S-7, Ravager Midnight, VX-97 Lancer, and Xerathon H-9 Mk II. Supported models have charge-and-hold lasers in Training and online sessions. Five GLB rocket models provide missile bodies, exhaust, and smoke. Preview and select aircraft in the hangar, and manage unlocks through your pilot profile.
- **Pilot progression.** Sign in with Google on desktop or with an email code on iPhone. Domination results contribute to match history and coin rewards.

| Control | Action |
| --- | --- |
| Mouse | Steer |
| W / S | Increase or decrease throttle |
| A / D | Roll |
| Shift | Boost |
| Hold left mouse button | Fire the primary weapon or charge an equipped laser |
| Right mouse button / E | Launch a missile after target lock |
| Q | Use the aircraft’s primary ability |

## Carrier Battle 4v4

Choose **Chiến hạm 4v4 · Chỉ huy** to command Colossus or **Chiến hạm 4v4 · Phi công** to fly a fighter. Each team has one commander seat and three pilot seats.

The carrier is approximately 733 flight units long and can fly between 65 and 600 metres above sea level. W/S changes forward or reverse thrust, and mouse steering controls heading and altitude. Hold left mouse for laser fire. Right mouse or E launches an anti-ship torpedo after target lock. Fighters remain attached to their bays while the carrier moves and press Shift to launch. Press R as a pilot to take over the team’s carrier when its commander seat is empty.

![Colossus controlled by an authenticated player on the Azure Carrier Battle server](.github/readme/azure-carrier-captain.png)

*Captured during an online connection from macOS to Azure. The commander’s carrier climbed from 90 to 121 metres. A separate pilot connection verified Astra S-7 boarding and launch.*

Admin’s **Rocket Management** supports GLB uploads, model preview, scale, orientation, exhaust colour, glow, and smoke. **Weapon Configuration** assigns the default rocket and allowed models to each aircraft. Published rocket revisions are pinned per match.

## Gameplay screenshots

Three aircraft firing their lasers over Archipelago Frontier in offline Training.

**TITANCLAW-X Ω** at sunset over the volcanic islands.

![TITANCLAW-X Ω fires a laser over Archipelago Frontier at sunset](.github/readme/titanclaw-x-omega.webp)

**VELYX Apex Chrome** on a daylight training run.

![VELYX Apex Chrome fires a laser at a training target over the archipelago](.github/readme/velyx-apex-chrome.webp)

**Pink Phantom** with its magenta engine trails.

![Pink Phantom fires a laser while flying above the island chain](.github/readme/pink-phantom.webp)

## Run from source

Use **Godot 4.7.2 .NET** and a .NET SDK that supports **net8.0** for the game. The ASP.NET Core API targets **.NET 10**. The React Admin app uses **Node.js**.

Open [project.godot](project.godot) in the Godot .NET editor. Open [TrainingScene.tscn](scenes/modes/TrainingScene.tscn) and press **F6** to start Training directly. To build the game assembly from the repository root:

```sh
dotnet build SkyBattle3D.csproj
```

The export presets target the game client on **macOS Universal** and **Windows x64**, and the dedicated server on **Linux x64**.

## iPhone offline milestone

**`v1.1.0-ios-offline`** marks the offline mobile build installed and tested on an iPhone XS running iOS 18.7.8. The user confirmed touch steering, the Nexus lobby, offline gameplay, master aircraft in the hangar and smooth master-aircraft flight. Device FPS, sustained memory use and temperature have not been measured. Desktop exports keep their existing entry point and controls.

The mobile Nexus lobby uses the desktop orbital-deck artwork, SKYBATTLE wordmark, gold menu and an interactive 3D showcase. It includes a paginated Hangar, an offline aircraft collection, local audio/camera/control settings and 15 pilot aircraft. Six offline modes—Training, Free Flight, Domination, Team Deathmatch, Free For All and Survival—each support Archipelago Frontier and Vành Đai Hắc Thạch. Aircraft selection and the map for each mode are saved locally.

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
2. Choose **CHƠI ONLINE** and select Domination 4v4, Endless Airspace, private Elimination, or Carrier Battle 4v4. Choose **Archipelago Frontier** or **Vành Đai Hắc Thạch**. For Carrier Battle, select the pilot or captain role.
3. For a private match, select **PHÒNG RIÊNG · SINH TỒN**, choose the map the host used, enter the eight-character invite code, and tap **VÀO TRẬN ONLINE**. An administrator starts the match once at least two pilots have joined.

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

In the admin UI, open **Vận hành & Phòng riêng**, apply a capacity of 2–8, then select **Tạo phòng nhanh**. Share the invite code with the pilots and select **Bắt đầu trận** once at least two have joined. This panel manages the Archipelago private room; the operator CLI also accepts `--map orbital` on a configured Orbital server.

In **Tài khoản & Kho**, the account list shows email, last activity and desktop access status. Under **Duyệt thiết bị chơi game**, admins can enable automatic approval for verified Google sign-ins on Windows, macOS and Linux. Devices previously registered to another account and accounts with a rejected or revoked desktop device require manual review. Existing eligible requests are checked when the client refreshes its profile. Each automatic approval shows its source in the device list.

## Technology and architecture

Godot .NET and C# provide the 3D client and flight simulation. Online matches use ENet over UDP. The client predicts local movement for responsive controls and reconciles it with snapshots from the server. ASP.NET Core provides the profile, economy, and configuration API. The React and Vite Admin interface uses the same API. SQLite supports local testing, and SQL Server supports hosted data storage.

### Azure deployment

```mermaid
flowchart LR
    Client["Windows, macOS and iPhone game clients"]
    Admin["Admin web console"]

    subgraph Azure["Azure VM"]
        API["ASP.NET Core API"]
        Workers["8 Godot .NET workers<br/>4 modes across 2 maps"]
        Database[("SQL Server")]
    end

    Client <-->|HTTPS · Google or email sign-in, join tickets, hangar| API
    Client <-->|ENet over UDP · input, snapshots, events| Workers
    Admin <-->|SSH tunnel · room control and tuning| API
    Workers <-->|Join verification, published settings, results| API
    API <--> Database
```

Each map runs Domination, Endless Airspace, Elimination and Carrier Battle in separate worker processes. Admins create and start private Elimination rooms. Players join with an invitation code.

### Dedicated server worker

```mermaid
flowchart LR
    Scene["DedicatedServerNode"]
    Host["GameServerHost<br/>Starts and stops the worker"]
    Gateway["NetworkGateway<br/>ENet and peer-to-slot routing"]
    Manager["SessionManager<br/>Owns one active session"]
    Session["MatchSession<br/>Players, combat and match state"]
    Cache["SharedResourceCache<br/>Published aircraft and rocket settings"]
    Control["RoomControl<br/>Private room commands"]

    Scene --> Host
    Host --> Gateway
    Host --> Manager
    Host --> Cache
    Host --> Control
    Manager --> Session
    Gateway <-->|Input and snapshots| Session
    Cache -->|Configuration at match start| Session
    Control -->|Commands applied during the tick| Session
```

Each worker runs one session at a time. Configuration requests and room file reads and writes run outside the simulation tick. The game thread applies room commands and updates aircraft, projectiles and match state.

```text
.
├── assets/                     Aircraft models, world assets and interface art
├── scenes/                     Login, hangar, flight, game modes and dedicated server
├── scripts/                    C# flight, combat, networking, UI and diagnostics
├── shaders/                    Terrain, atmosphere, aircraft and weapon effects
├── backend/SkyBattle3D.Api/      Pilot accounts, economy, match results and game settings
└── frontend/admin/             Web console for aircraft and versioned tuning
```

The [system overview](SkyBattle-3D-Kien-truc-he-thong.docx) includes two diagrams covering the components and the path from local play to online matches.

## Laser tuning

Admin can tune charge time, maximum beam duration, damage per second, and range for each laser-equipped aircraft. Draft settings are applied after publication. The dedicated server loads the published version when it starts a match or session, calculates beam hits and damage, and sends beam and impact states to clients. Each running match keeps its starting configuration.

TITANCLAW-X Ω and Ravager Midnight have separate heavy-laser settings, enlarged engine effects and layered electric beams. Their default lock time is 0.1 seconds, with damage set to twice the aircraft's rocket damage and a cooldown between shots. Admin can publish different settings for each aircraft. W/S remains throttle control, left mouse fires the laser, and E or right mouse fires rockets.

## Two battlefields

Choose a mode, select a map above the mode cards, then press **VÀO TRẬN**. Each mode remembers its own map selection. Training, Free Flight and all existing offline and online rules work on both maps. The game opens in fullscreen by default.

![Falcon X flying into Vành Đai Hắc Thạch past the broken orbital station, basalt spires, and amber arch](.github/readme/orbital-battlefield.webp)

<p align="center">
  <img src=".github/readme/orbital-broken-station.webp" width="48%" alt="Close-up of the broken orbital station and its open flight path at capture point A">
  <img src=".github/readme/orbital-amber-arch.webp" width="48%" alt="Close-up of the amber-lit asteroid arch and the pass beneath it at capture point C">
</p>

## Verification

Choose a game mode in the Hangar, then select **Archipelago Frontier** or **Vành Đai Hắc Thạch** in the map picker. The game remembers the map separately for each mode. Both maps support Training, Free Flight, Domination, Free for All, Team Deathmatch and Survival, plus the existing online Domination, Endless, private Elimination and Carrier Battle modes. Online clients connect to a server running the selected map. Start an orbital server with `-- --server --map orbital --mode domination --enable-titanclaw`. Orbital UDP ports are 7783 for Domination, 7784 for Endless, 7785 for private rooms and 7786 for Carrier Battle. The `skybattle-orbital@.service` template runs these modes on Linux. Private room commands accept `--map orbital`, including `sudo skybattle room create --map orbital --max-players 8`.

The dedicated server was updated on Azure on 29 November 2026. An authenticated ENet test from macOS verified all eight online map and mode combinations, including snapshots, spawn positions and aircraft settings. Reconnect testing restored the original room and slot on both maps. The admin API passed room creation, status and closure checks. Local automated checks passed all twelve offline combinations of six modes and two maps. The packaged macOS client has startup and signature verification. Windows runtime testing remains pending.

The project includes automated Godot checks for training, flight, hangar, and online flows. Run the training regression for Apex Chrome with the Godot .NET editor executable on your PATH:

```sh
godot --headless --path . res://scenes/flight/FlightTestScene.tscn -- \
  --autotest-training --aircraft velyx_apex --no-backend
```

Carrier Battle tests used eight authenticated ENet clients locally to verify role limits, moving bays, launches, fighter destruction and respawn, carrier lasers and torpedoes, commander takeover, and victory. An authenticated macOS client also verified both commander flight and fighter launch against Azure. Windows packages have archive and checksum verification, with runtime testing still pending.

Two-client local tests verified laser charging, impact replication, and server-calculated shield damage in Domination, Endless Airspace, and Elimination. The Domination test also checked that publishing changes during a match did not change the configuration already in use.

## Developer

**JIEXIANGTECH (杰祥科技)**
