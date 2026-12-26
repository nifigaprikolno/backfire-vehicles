# Backfire Vehicles

![s&box 26.12+](https://img.shields.io/badge/s%26box-26.12%2B-3273dc?style=flat-square)
[![License: MIT](https://img.shields.io/badge/license-MIT-2ea043?style=flat-square)](LICENSE)
![Code-Only](https://img.shields.io/badge/repo-code--only-6e7681?style=flat-square)
[![Wiki EN](https://img.shields.io/badge/wiki-English-1f6feb?style=flat-square)](https://github.com/nifigaprikolno/backfire-vehicles/wiki)
[![Wiki RU](https://img.shields.io/badge/wiki-RU-8957e5?style=flat-square)](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Home-RU)

> **Documentation Wiki:** [English Wiki](https://github.com/nifigaprikolno/backfire-vehicles/wiki) | [Русский (Russian Wiki)](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Home-RU)

A standalone, modular, open-source (MIT) vehicle framework for **s&box (`26.12+`)** — bringing together vehicle physics, 5 pure zero-allocation solvers, a real-time procedural engine synthesizer (19 `.engaud` profiles), 10 **Borealis.Slang** vehicle shaders, damage, cockpit systems, opt-in seats, multiplayer sync, ambient traffic, racing AI, tuning, standalone Razor HUDs, and scene editor tools.

This repository is intentionally **code-only**: it ships solely C#, Razor/SCSS, Slang shaders, text `.engaud` engine profiles, and `.config` project settings. Binary assets, models, textures, compiled `*_c` files, `*.meta`, `*.csproj`, `*.slnx`, `obj/`, and `bin/` are excluded.

---

## Key Features

- **Physics & 5 Zero-Allocation Solvers (`Code/Physics/`, `Code/Solvers/`):**
  - 5 pure, allocation-free math solvers (`CarDifferentialSolver`, `CarSuspensionSolver`, `CarTireSolver`, `CarDrivetrainSolver`, `CarConfigResolver`) designed for deterministic `FixedUpdate` execution and isolated testing.
  - **3 Tire Models:** sim-cade **Grip v2** (default), **Legacy Pacejka** (`EnableLegacyTirePacejka`), and rally **`SlipAngleTires`** with relaxation length and speed-sensitive **`PadSteering`** rack — the rally physics powering [S&Pace](https://steamcommunity.com/sharedfiles/filedetails/?id=3828553536).
  - **2 Gravity Presets:** real-world Earth **`Earth386`** (`386.22 u/s²` / `9.81 m/s²`, paired with opt-in `WorldGravitySystem`) and s&box-native **`Sbox850`** (`850 u/s²`), with consistent spring, ARB, and damper scaling.
  - **Unified Gearbox & Drivetrain (`Car.Gearbox.cs`):** unified clutch solver (`SolveClutchRpm`), hysteresis rev limiter, wheelspin governor upshift protection, gamepad manual shift buffer, split analog triggers, dedicated `UpdateAiGearbox` for AI drivers, and standalone opt-in `CarNitro`.
- **Procedural Engine Synthesizer (`Code/Audio/`, `Assets/sounds/engines/`):**
  - Real-time sample-free synthesis driven by 60 parameters (`EngineAudioProfile`, `.engaud`): intake tract, engine block resonance, dual-bank exhaust headers (H/X-pipe, unequal-length runners), muffler waveguide, overrun, afterfire, turbo/supercharger, split spatial exhaust voice, cabin low-pass filtering, wetness-aware tire audio, and the `CarAudioMixers` bus tree.
  - **19 ready-to-use `.engaud` engine profiles** — spanning kei-car I3 and high-revving VTEC I4 through Group B I5, WRC Boxer, VR6, cross-plane/flat-plane V8, and V12.
- **10 Borealis.Slang Vehicle Shaders (`Assets/shaders/`):**
  - **10 modern Slang files** (`8` `.shader` + `2` `.hlsl`, zero legacy VFX/HLSL shader blocks): dual-layer clearcoat paint with triplanar flakes, chameleon shift, road dirt, and 16 procedural scratch marks (`car_paint`); premultiplied double-sided glass with background refraction, 30 Hz compute rain map, wiper arcs, condensation, and procedural cracks (`car_glass`, `car_rain_map_cs`, `frame_copy`); parallax lamp lenses (`lamp_lens`); Mie-scattering volumetric tire smoke (`smoke_puff`); headlight trails (`light_trails`); tangential wheel spin blur (`wheel_spin_blur`); plus shared headers `wet_common.hlsl` and `car_water.hlsl`.
- **Optional Subsystems:** body/paint/glass damage and wear (`Code/Damage/`), cockpit gauges and wipers (`Code/Cockpit/`), opt-in `BaseChair` + `SitMoveMode` seats (`Code/Seats/`), multiplayer replication (`Code/Networking/`), ambient traffic and signals (`Code/Traffic/`), circuit racing AI and checkpoints (`Code/Racing/`), upgrade tiers/ECU/presets (`Code/Tuning/`), 3 standalone Razor HUDs (`Code/UI/`), and scene gizmo editor tools (`Editor/`).
- **Zero Host Dependencies:** all game-specific hooks (road wetness, acoustic impact materials, puddle sampling, scene pause, localization, tuning economy, liveries, custom track recovery) are isolated behind explicit contracts and delegates in `Code/Integration/Backfire.cs` and `Code/Damage/Contracts/`.

---

## Repository Structure

**189 files total** (`145` runtime files across `19` modules in `Code/`, `2` editor tools in `Editor/`, `29` text assets in `Assets/`, `4` configs in `ProjectSettings/`, `2` reference docs in `docs/`, and `7` root files):

```text
backfire-vehicles/
├── backfire.sbproj                  # Root s&box 26.12+ project ("Type": "game")
├── README.md                        # Overview, quick start, module map & Wiki links
├── ARCHITECTURE.md                  # Module graph, physics pipeline, audio DSP, shaders & seams
├── CHANGELOG.md                     # Release history (Keep a Changelog / SemVer)
├── LICENSE                          # MIT License
├── .gitignore                       # s&box / code-only exclusions
├── .editorconfig                    # C# / Razor / Slang code style
│
├── Code/                            # 145 standalone files (19 modules, global namespace)
│   ├── Physics/         (21)        # Core Car.* partials, CarAxle, CarNitro, WallSmoothing, prefs
│   ├── Solvers/         (5)         # 5 pure zero-alloc solvers (Differential, Suspension, Tire, Drivetrain, Config)
│   ├── Audio/           (9)         # Procedural synth, EngineAudioProfile (.engaud), mixer, tires & impacts
│   ├── Integration/     (6)         # Backfire seams, CarConfig, CarCustomParts, CarQuickTune, PhysicsEventBus
│   ├── Tuning/          (15)        # CarTuning, CarPartsCatalog, EcuTuning, presets, catalogs, charts, liveries
│   ├── Damage/          (14)        # Body damage, dirt, scratches, glass, condition wear + Contracts/ (3)
│   ├── Cockpit/         (9)         # Cockpit gauges, wipers, 30 Hz rain map, glass refraction, NeckFx, CabinZone
│   ├── Seats/           (4)         # Opt-in BaseChair + SitMoveMode seats, CarSeatAccess, CarEntryTrigger
│   ├── Camera/          (4)         # CarCamera, CarCameraRig, CarCameraSwitcher, CameraFov
│   ├── Lighting/        (6)         # Headlights, LightEnergy, LightFlares, LightTrails, shadow budgets
│   ├── Fx/              (14)        # Smoke, skidmarks, sparks, WheelSpray, dust, shadows, wheel blur, NitroFX
│   ├── Networking/      (1)         # CarNetSync (remote vehicle replication with Car.Remote)
│   ├── Rally/           (3)         # CarRallyStyle, CarTireCompound, CarEnvmapLocal
│   ├── Gameplay/        (4)         # CarStylePoints, CarStyleCheckpoint, CarChallengeSignal, CarWaypoint
│   ├── Diagnostics/     (2)         # CarDynoStand, CarBenchmarkStand
│   ├── Traffic/         (10)        # TrafficSystem v3, TrafficCar, TrafficNetwork, traffic signals, RoadPath
│   ├── Racing/          (9)         # RaceManager, RaceCheckpoint, GuidanceMarker, CarAIDriver, RaceAIDriver
│   ├── UI/              (8)         # CarDebugHud, CarDynoHud, CarGaugeHud (.razor + .scss), HudCorner, HudVeil
│   └── World/           (1)         # Opt-in WorldGravitySystem (386.22 u/s² / 9.81 m/s²)
│
├── Editor/                          # 2 editor-only tools (excluded from game runtime builds)
│   ├── CarAxleTool.cs               # Interactive scene gizmo handles for axle positioning
│   └── TrafficNetworkSave.cs        # Save and rebuild .trafnet traffic networks from the editor
│
├── Assets/                          # 29 text assets
│   ├── shaders/         (10)        # 8 Borealis.Slang .shader + 2 shared .hlsl (wet_common, car_water)
│   └── sounds/engines/  (19)        # 19 procedural engine synth profiles (*.engaud)
│
├── ProjectSettings/                 # 4 reference configs (Collision, Input, Physics, Mixer)
└── docs/                            # 2 in-repo reference guides
    ├── PROJECT-SETTINGS.md          # Step-by-step ProjectSettings & .sbproj Resources merge guide
    └── FORK-HISTORY.md              # Engineering log of core evolution (F1–F49)
```

---

## Quick Start (s&box `26.12+`)

> **s&box `26.12+` (Iteration 17) Note:** Starting with Iteration 17, s&box removed the legacy Library Manager, `"Type": "library"`, and automatic `Libraries/` discovery. This repository ships as `"Type": "game"` so you can open it directly, and the supported way to reuse it in another game is direct vendoring into your project's `Code/`, `Editor/`, and `Assets/` folders.

### Option 1 — Open Directly in s&box Editor

1. Clone the repository:
   ```bash
   git clone https://github.com/nifigaprikolno/backfire-vehicles.git
   ```
2. Open `backfire.sbproj` in **s&box Editor (`26.12+`)**.
3. The editor automatically compiles `Code/` and `Editor/`, builds all Borealis.Slang shaders in `Assets/shaders/`, registers all `Assets/sounds/engines/*.engaud` profiles, and applies `ProjectSettings/`.

### Option 2 — Vendor Into an Existing s&box Game

1. Copy `Code/` into your game's code folder — for example `<YourGame>/Code/Vendor/Backfire/` (you may delete any optional module folders you do not need using the table below).
2. Copy `Editor/` into your game's **root** `Editor/` folder — for example `<YourGame>/Editor/Vendor/Backfire/` *(do not place editor files inside `Code/`, or the game compiler will skip them and `EditorCompiler` will not discover them)*.
3. Copy `Assets/shaders/` and `Assets/sounds/engines/` into `<YourGame>/Assets/`.
4. Merge the 4 reference configs from `ProjectSettings/` (`Collision`, `Input`, `Physics`, `Mixer`) and add the `"Resources"` rules to your `*.sbproj` for `PublishUsedAssetsOnly: true`:
   ```json
   "Resources": "/shaders/*\n/sounds/engines/*.engaud",
   "PublishUsedAssetsOnly": true
   ```
   See the [Getting Started Wiki](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Getting-Started) or [`docs/PROJECT-SETTINGS.md`](docs/PROJECT-SETTINGS.md) for the full step-by-step merge checklist and first-prefab walkthrough.

---

## Optional Modules (Deletability Table)

| Module | Files | Dependencies | Removable? |
|---|---:|---|---|
| `Physics/`, `Solvers/`, `Audio/`, `Integration/` | 41 | Core runtime (`Car`, 5 solvers, synth audio, seams) | **Core** (required) |
| `Tuning/` | 15 | Core (`CarTuning`, parts, ECU, catalogs, presets) | Partial (`CarTuning`/`CarParts*` are required by core; `Ecu*`/`PaintShop`/`CarCatalogResource`/`CarSaveManager` are optional) |
| `Camera/`, `Lighting/`, `Seats/` | 14 | Core | Optional (`CarCamera`, `CarLights`, `CarSeat` are independent) |
| `Fx/` | 14 | Core (`shaders/smoke_puff`, `shaders/wheel_spin_blur`) | Optional |
| `Damage/` | 14 | Core + `Contracts/` | **Yes**, delete folder as a whole |
| `Cockpit/` | 9 | Core + `Damage/Contracts/` + `frame_copy`/`car_rain_map_cs` | **Yes**, delete folder as a whole |
| `Networking/` | 1 | Core (`Car.Remote`) | **Yes**, for single-player games |
| `Rally/` | 3 | Core + `Gameplay/` | **Yes**, delete folder as a whole |
| `Gameplay/`, `Diagnostics/` | 6 | Core | **Yes** (style scoring, dyno stand, benchmark) |
| `Traffic/`, `Racing/` | 19 | Core (light hooks in `Car.Collision`/`Car.Reset`) | Optional (remove `TrafficCar`/`RaceCheckpoint`/`RaceManager` references if deleted) |
| `UI/` | 8 | Core (3 standalone Razor HUDs) | **Yes**, delete folder as a whole |
| `World/` | 1 | None (`WorldGravitySystem`, disabled by default) | **Yes**, if using `Sbox850` |
| `Editor/` | 2 | `Code/Physics`, `Code/Traffic` | **Yes** (editor-only scene tools) |

---

## Shaders & Engine Profiles

### Borealis.Slang Shaders (`Assets/shaders/`, 10 files)

- **Body & Lamps (`3` `.shader`):** `car_paint.shader`, `car_glass.shader`, `lamp_lens.shader`
- **FX & Render Passes (`5` `.shader`):** `smoke_puff.shader`, `light_trails.shader`, `wheel_spin_blur.shader`, `frame_copy.shader`, `car_rain_map_cs.shader`
- **Shared Headers (`2` `.hlsl`):** `wet_common.hlsl`, `car_water.hlsl`

### Procedural Engine Synth Profiles (`Assets/sounds/engines/*.engaud`, 19 files)

| Engine Layout | Profiles |
|---|---|
| **Inline-3** | `inline3.engaud`, `inline3_kei_turbo.engaud` |
| **Inline-4** | `inline4.engaud`, `inline4_turbo.engaud`, `inline4_vtec.engaud`, `golf_gti_mk1.engaud`, `golf_gti_mk1_stage2.engaud` |
| **Flat-4 (Boxer)** | `flat4_turbo.engaud`, `flat4_boxer_wrc.engaud` |
| **Inline-5** | `inline5_groupb.engaud` |
| **Inline-6 / VR6** | `inline6.engaud`, `inline6_turbo.engaud`, `vr6.engaud` |
| **V8** | `v8_muscle.engaud`, `v8_supercharged.engaud`, `v8_turbo.engaud`, `v8_flatplane.engaud`, `v8_highrev.engaud` |
| **V12** | `v12.engaud` |

---

## Documentation & Wiki

Full bilingual documentation (**English** & **Русский**) is hosted on the GitHub Wiki:

- **[English Wiki Home](https://github.com/nifigaprikolno/backfire-vehicles/wiki)** · **[Русский (Russian Wiki)](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Home-RU)**

| Wiki Topic | Coverage |
|---|---|
| [Getting Started](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Getting-Started) | s&box `26.12+` setup, vendoring, `ProjectSettings/` merge, `.sbproj` `Resources`, first vehicle prefab |
| [Architecture and Modules](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Architecture-and-Modules) | 19-module breakdown, dependency graph, global namespace & `[AssetType]` invariants, deletability matrix |
| [Physics and Solvers](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Physics-and-Solvers) | `FixedUpdate` pipeline, gravity presets, 5 zero-alloc solvers, 3 tire models, suspension, snowbanks & wall smoothing |
| [Drivetrain, Gearbox, and Tuning](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Drivetrain-Gearbox-and-Tuning) | `SolveClutchRpm`, gearbox & AI shifting, differentials, `CarNitro`, upgrades, ECU, presets & dyno diagnostics |
| [Procedural Engine Audio](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Procedural-Engine-Audio) | 60-parameter DSP chain, all 19 `.engaud` profiles, split exhaust voices, wet tires, impacts & `CarAudioMixers` |
| [Damage, Cockpit, and Seats](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Damage-Cockpit-and-Seats) | Body/paint/glass damage, wear, wipers & 30 Hz rain map, `BaseChair` seats, `CarNetSync` & rally extensions |
| [Shaders, Lighting, and FX](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Shaders-Lighting-and-FX) | All 10 Borealis.Slang files, uniform/attribute contracts, lighting & shadow budgets, smoke, spray & skidmarks |
| [Traffic, Racing AI, and UI](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Traffic-Racing-AI-and-UI) | `TrafficSystem` v3, `RaceManager` & `RaceAIDriver`, style points, cameras, 3 Razor HUDs & editor gizmo tools |
| [Host Integration and API](https://github.com/nifigaprikolno/backfire-vehicles/wiki/Host-Integration-and-API) | `Backfire` facade, contracts & delegates, `CarConfig` snapshots, ConVars/ConCmds & troubleshooting FAQ |

### In-Repository Docs

- [`ARCHITECTURE.md`](ARCHITECTURE.md) — module map, `FixedUpdate` pipeline, 5 solvers, audio DSP, shader contracts, and host seams.
- [`docs/PROJECT-SETTINGS.md`](docs/PROJECT-SETTINGS.md) — migrating `Collision`, `Input`, `Physics`, `Mixer`, and `.sbproj` `Resources`.
- [`docs/FORK-HISTORY.md`](docs/FORK-HISTORY.md) — engineering log of core physics and audio milestones (`F1`–`F49`).
- [`CHANGELOG.md`](CHANGELOG.md) — version history.

---

## License

Released under the [MIT License](LICENSE).
