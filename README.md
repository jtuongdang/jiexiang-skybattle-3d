English | [Tiếng Việt](README.vi.md)

[Releases](https://github.com/jtuongdang/jiexiang-skybattle-3d/releases) · [iPhone builds](docs/IPHONE.md) · [Operations](docs/OPERATIONS.md)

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
| iPhone | Build from source and sign with your own Apple team: [iPhone builds](docs/IPHONE.md) |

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
├── frontend/admin/            # React admin console
└── docs/                      # iPhone builds and server operations
```

---

## Troubleshooting

| Symptom | Cause | Fix |
|---------|-------|-----|
| Online modes will not connect | The playtest server is offline | Play the offline modes, or try again later |
| Device shows as pending | New desktop devices may need approval | Ask an administrator to approve it |
| An old download lists Vành Đai Hắc Thạch | That map's online servers are retired | Install the latest release |

## Status

This is a playtest, not a finished release. Two-client tests cover laser hits in Domination, Endless Airspace and Elimination, and eight-client tests cover Carrier Battle. A full match from the updated iPhone build against the hosted server has not been verified yet. Details are in [Operations](docs/OPERATIONS.md#verification).

## License

[PolyForm Noncommercial 1.0.0](LICENSE) © 2026 J Tuong
