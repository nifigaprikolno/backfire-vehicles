# Changelog

Все заметные изменения в **Backfire Vehicles** фиксируются в этом файле. Формат основан на [Keep a Changelog](https://keepachangelog.com/ru/1.1.0/), версионирование следует [Semantic Versioning](https://semver.org/).

## [1.0.1] - 2026-12-26

### Removed

- Неавтомобильные шейдеры постобработки (`Assets/shaders/smaa.shader`, `Assets/shaders/camera_motion_blur.shader`) и их C#-компоненты (`Code/Camera/SmaaAntiAliasing.cs`, `Code/Camera/CameraMotionBlur.cs`).

### Changed

- `Code/Fx/NitroFX.cs`: убрана зависимость от `CameraMotionBlur` (`MotionBlurBoost`); сохранено усиление `Sandbox.Bloom` и `LightTrails` при нитро.
- Актуализированы счётчики файлов и списки шейдеров в `README.md`, `ARCHITECTURE.md` и `docs/PROJECT-SETTINGS.md` (`10` шейдеров, `145` файлов в `Code/`).

## [1.0.0] - 2026-12-26

Первый единый автономный open-source релиз под лицензией MIT, объединяющий продвинутое ядро форка `S_Pace` (F1–F49) и наработки `NFS Car Physics` в чистый компилируемый проект для **s&box `26.12+`**.

### Added

- **Модульная архитектура `Code/`** с 19 чётко разделёнными доменами (`Physics`, `Solvers`, `Tuning`, `Audio`, `Damage`, `Cockpit`, `Seats`, `Camera`, `Lighting`, `Fx`, `Networking`, `Rally`, `Gameplay`, `Diagnostics`, `Traffic`, `Racing`, `Integration`, `UI`, `World`) при сохранении глобального пространства имён для совместимости с префабами и сценами.
- **5 чистых zero-alloc математических решателей (`Code/Solvers/`):** `CarDifferentialSolver`, `CarSuspensionSolver`, `CarTireSolver`, `CarDrivetrainSolver`, `CarConfigResolver` (F40–F44).
- **Единая КПП и сцепление (`Car.Gearbox.cs`):** переписанное сцепление `SolveClutchRPM`, гистерезисная отсечка, governor-апшифт при буксе (F29), буфер ручного переключения на геймпаде (F39) и выделенный автомат `UpdateAiGearbox` для ИИ (F48–F49).
- **Двойная физика и 3 модели шин:** пресеты гравитации `Earth386` / `Sbox850`, opt-in `WorldGravitySystem`, модели шин Grip v2, Legacy Pacejka и раллийная `SlipAngleTires` + `PadSteering`, раздельные аналоговые педали, вынесенный компонент `CarNitro`, мягкие снежные брустверы (`Car.Snowbank.cs`) и поштучный возврат шин `RefitTire`.
- **Кресла, кокпит, повреждения и сеть:** opt-in система кресел `CarSeat` / `CarSeatAccess` на базе `BaseChair` + `SitMoveMode`, синхронизация `CarNetSync` + `Car.Remote`, подсистемы повреждений/грязи/царапин/трещин (`Code/Damage/`), кокпит с дворниками и 30 Гц картой дождя (`Code/Cockpit/`), и раллийные компаунды/стиль (`Code/Rally/`).
- **Аудио-движок и 19 готовых профилей (`Assets/sounds/engines/*.engaud`):** 60-параметровый процедурный синтезатор (впуск, блок, двухветвевой выхлоп с H/X-pipe, overrun, afterfire, турбина, салонный фильтр, раздельный голос трубы), микшер `CarAudioMixers` и 19 нормализованных `.engaud`-профилей (расширение ≤ 7 символов, F31).
- **12 унифицированных Borealis.Slang шейдеров (`Assets/shaders/`):** `car_paint`, `car_glass`, `car_rain_map_cs`, `frame_copy`, `lamp_lens`, `smoke_puff`, `light_trails`, `wheel_spin_blur`, портированные на Slang `camera_motion_blur` и `smaa`, плюс общие заголовки `wet_common.hlsl` и `car_water.hlsl`.
- **Возрождённый AI/Racing стек (`Code/Racing/`):** `CarAIDriver`, `RaceAIDriver`, `RaceLineRoute`, `RaceAltRoute`, `RaceTurnBarrier`, `ITrafficDriver`, адаптированные к `TrafficSystem` v3, плюс 10-файловый модуль трафика (`Code/Traffic/`).
- **Автономные инструменты редактора (`Editor/`):** интерактивные ручки колёсных осей `CarAxleTool` и сохранение трассировки сети трафика `TrafficNetworkSave`.
- **Слой тюнинга, пресетов и HUD (`Code/Tuning/`, `Code/UI/`):** `EcuTuning`, `CarTuningCharts` (обновлён под `CarNitro`), `CarCatalogResource` (`.cardex`), `EcuPartLimitsResource` (`.partlim`), `TuningPresetResource` (`.presets`), `CarSaveManager`, и 3 автономных Razor HUD (`CarDebugHud`, `CarDynoHud`, `CarGaugeHud`).
- **Объединённый `WheelSpray.cs`:** совмещает per-wheel кредиты и двуслойный распыл с дрифтовым шлейфом (`DriftRoosterTail`) и усилением от пробуксовки.
- **Явные host-seams (`Backfire.cs` и `Contracts/`):** `IRoadWetnessSource`, `ICarImpactSurface`, `ICarWaterState`, `IDoorGlassHost`, `ICarHullProvider`, `IWindscreenHazardSource`, `IRallyRunProgress`, а также делегаты паузы, локализации, влажности, материалов удара и экономики.
- **Конфигурация и документация под s&box `26.12+`:** корневой `backfire.sbproj` (`"Type": "game"` — учтено удаление Library Manager в Iteration 17), эталонные `ProjectSettings/{Collision,Input,Physics,Mixer}.config`, `ARCHITECTURE.md`, `docs/PROJECT-SETTINGS.md`, `docs/FORK-HISTORY.md`.

### Changed

- Все отладочные ConVar'ы и префиксы логов унифицированы под нейминг `backfire_*` / `[Backfire]`.
- `CarAudioMixers` усыновляет существующую шину `Game` из `Mixer.config` вместо пересоздания с удалением `Mixer.Default`.
- `CarNitro.Action` по умолчанию привязан к `"Nitro"` в соответствии с единым `Input.config`; `Car.ResetHoldTime <= 0` разрешает мгновенный сброс по нажатию; логирование контактов `LogWorldContacts` выключено по умолчанию.
- `CarSkidmarks.GetGradient` корректно применяет цвет следа поверхности (`SurfaceMarkColor`).
- `EngineSynthSettings` согласованы по дефолтам с `EngineAudioProfile.cs`.

### Removed

- Устаревшие legacy VFX/HLSL шейдеры (`common/*.hlsl`, `postprocess/*.hlsl`), дубликаты и осиротевшие шейдеры (`wheel_smoke.shader`, `city_lamp_flare.shader`, `car_light_glass.shader`).
- Жёсткие зависимости от типов и ассетов конкретных host-игр, внешние Goo UI панели, привязки планшета/экипажа и захардкоженные таблицы геометрии конкретных авто.
- Дублирование двух параллельных веток исходников в пользу единого чистого дерева `main`.
