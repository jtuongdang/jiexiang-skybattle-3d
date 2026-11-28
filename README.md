<p align="center">
  <img src=".github/readme/djx-logo.webp" width="480" alt="DJX logo with the name 邓杰祥 (Dèng Jié Xiáng)">
</p>

# SkyBattle 3D

Created by **J TUONG** · JIEXIANGTECH (杰祥科技)

SkyBattle 3D is an arcade aerial combat game for macOS and Windows. Learn to fly over Archipelago Frontier, choose from 15 aircraft, command a flying carrier, and take the same controls into online battles run by a dedicated server.

## Download

**1.1.0-rc.8 online playtest** · [macOS ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.8/SkyBattle3D-1.1.0-rc.8-macOS.zip) · [Windows x64 ZIP](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/download/v1.1.0-rc.8/SkyBattle3D-1.1.0-rc.8-windows-x64.zip) · [Release notes and checksums](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases/tag/v1.1.0-rc.8)

Extract the ZIP, then open **SkyBattle 3D.app** on macOS or **SkyBattle3D.exe** on Windows.

Starting with rc.4, the sign-in screen and lobby show a notice when a newer download is available for your platform.

Sign in with Google, choose an online mode, and select **Archipelago Frontier** or **Vành Đai Hắc Thạch** to join the Azure playtest server while it is running. Both maps support Domination, Endless Airspace, private Elimination rooms and Carrier Battle. If your device shows as pending, an administrator must approve it before you can play online.

![SkyBattle Nexus lobby showing Falcon X, the map picker, and the VÀO TRẬN button](.github/readme/nexus-lobby.webp)

*SkyBattle Nexus lobby with Falcon X and the battlefield selector.*

## Play

- **Training and Free Flight.** Practice tailing a target, lining up a shot, and locking missiles. Free Flight lets you explore the archipelago at your own pace.
- **Offline battles.** Capture three zones in Domination 4v4, fight in Team Deathmatch or Free for All, or stay alive through waves in Survival.
- **Online battles.** Contest objectives in Domination, patrol and claim supply drops in Endless Airspace, or join a private Elimination room by code.
- **Carrier Battle 4v4.** Each team has one Colossus commander and three pilots. Fighters travel in the mother ship’s side bays and launch with Shift. Destroy the enemy carrier to win. Pilots respawn at their carrier, and a teammate can take over an uncrewed carrier with R.
- **Aircraft and weapons.** Fly 15 aircraft with different handling and abilities, including Astra S-7, Ravager Midnight, VX-97 Lancer, and Xerathon H-9 Mk II. Supported models have charge-and-hold lasers in Training and online sessions. Five GLB rocket models provide missile bodies, exhaust, and smoke. Preview and select aircraft in the hangar, and manage unlocks through your pilot profile.
- **Pilot progression.** Sign in with Google to use your online profile. Domination results contribute to match history and coin rewards.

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

## Technology and architecture

Godot .NET and C# provide the 3D client and flight simulation. Online matches use ENet over UDP. The client predicts local movement for responsive controls and reconciles it with snapshots from the server. ASP.NET Core provides the profile, economy, and configuration API. The React and Vite Admin interface uses the same API. SQLite supports local testing, and SQL Server supports hosted data storage.

```mermaid
flowchart LR
    Client["Game client · Godot .NET"] <-->|ENet over UDP| Dedicated["Dedicated server · Match simulation"]
    Client <-->|Profiles and hangar| API["ASP.NET Core API"]
    Admin["Admin · React and Vite"] <-->|Aircraft and published settings| API
    Dedicated <-->|Join checks, settings and results| API
    API <-->|Read and write| DB[(SQLite or SQL Server)]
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

The Azure playtest deployment was updated on 28 November 2026. Authenticated connections from macOS verified all eight online combinations of map and mode, including server snapshots, spawn positions and synchronized aircraft settings. Download rc.8 above for the matching two-map client. Local automated checks also passed all twelve offline combinations of six modes and two maps. The packaged macOS client has startup and signature verification; Windows runtime testing remains pending.

The project includes automated Godot checks for training, flight, hangar, and online flows. Run the training regression for Apex Chrome with the Godot .NET editor executable on your PATH:

```sh
godot --headless --path . res://scenes/flight/FlightTestScene.tscn -- \
  --autotest-training --aircraft velyx_apex --no-backend
```

Carrier Battle tests used eight authenticated ENet clients locally to verify role limits, moving bays, launches, fighter destruction and respawn, carrier lasers and torpedoes, commander takeover, and victory. An authenticated macOS client also verified both commander flight and fighter launch against Azure. Windows packages have archive and checksum verification, with runtime testing still pending.

Two-client local tests verified laser charging, impact replication, and server-calculated shield damage in Domination, Endless Airspace, and Elimination. The Domination test also checked that publishing changes during a match did not change the configuration already in use.

## Developer

**JIEXIANGTECH (杰祥科技)**
