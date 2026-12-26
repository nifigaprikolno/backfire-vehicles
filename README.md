# Backfire Vehicles

Автономный модульный автомобильный фреймворк с открытым исходным кодом (MIT) для движка **s&box (`26.12+`)** — физика, 5 чистых zero-alloc решателей, процедурный синтезатор двигателя (19 профилей `.engaud`), 12 шейдеров **Borealis.Slang**, повреждения, кокпит, кресла, сеть, трафик, гоночный ИИ, тюнинг, Razor HUD и инструменты редактора.

Репозиторий намеренно **code-only**: содержит только C#, Razor/SCSS, Slang-шейдеры, текстовые профили двигателей `.engaud` и `.config`-настройки. Бинарные ассеты, модели, текстуры, скомпилированные `*_c`, `*.meta`, `*.csproj`, `*.slnx`, `obj/` и `bin/` исключены.

---

## Ключевые возможности

- **Физика и управление (`Code/Physics/`, `Code/Solvers/`):**
  - 5 чистых zero-alloc решателей (`CarDifferentialSolver`, `CarSuspensionSolver`, `CarTireSolver`, `CarDrivetrainSolver`, `CarConfigResolver`).
  - **3 модели шин**: аркадно-симуляторная Grip v2, Legacy Pacejka и раллийная `SlipAngleTires` с длиной релаксации и рейкой `PadSteering` (Раллийная физика используется в [S&Pace]([https://steamcommunity.com/sharedfiles/filedetails/?id=3828553536)).
  - **2 пресета гравитации**: земная `Earth386` (`386.1 u/s²` + opt-in `WorldGravitySystem`) и нативная s&box `Sbox850` (`850 u/s²`).
  - Переписанная КПП (`Car.Gearbox.cs`): единое сцепление `SolveClutchRPM`, гистерезисная отсечка, governor-апшифт при буксе, буфер переключений на геймпаде, раздельные аналоговые триггеры, выделенная `UpdateAiGearbox` для ИИ и отдельный компонент `CarNitro`.
- **Процедурный звук двигателя (`Code/Audio/`, `Assets/sounds/engines/`):**
  - Синтез в реальном времени без сэмплов: 60 параметров (`EngineAudioProfile`, `.engaud`), впуск, блок двигателя, двухветвевой выхлоп (H/X-pipe, неравные коллекторы), overrun, afterfire, турбина/компрессор, раздельный голос выхлопной трубы, салонная фильтрация, звук шин по влажности и дерево микшера `CarAudioMixers`.
  - **19 готовых `.engaud` профилей** — от кей-кара I3 и атмосферного VTEC до Group B I5, WRC Boxer, VR6, кроссплейн/флэтплейн V8 и V12.
- **Шейдеры Borealis.Slang (`Assets/shaders/`):**
  - **12 современных Slang-файлов** (0 устаревших VFX/HLSL-блоков): двухслойная краска с лаком, блёстками, хамелеоном, грязью и 16 процедурными царапинами (`car_paint`), премультиплицированное стекло с преломлением дождя, 30 Гц compute-картой капель, дворниками, конденсатом и трещинами (`car_glass`, `car_rain_map_cs`, `frame_copy`), параллаксная оптика (`lamp_lens`), объёмный дым с рассеянием Ми (`smoke_puff`), шлейфы фар (`light_trails`), тангенциальное размытие колёс (`wheel_spin_blur`), камерный motion blur (`camera_motion_blur`) и SMAA 1x (`smaa`).
- **Опциональные подсистемы:** повреждения кузова/краски/стёкол (`Code/Damage/`), кокпит и стеклоочистители (`Code/Cockpit/`), кресла `BaseChair` + `SitMoveMode` (`Code/Seats/`), сетевая синхронизация (`Code/Networking/`), трафик и светофоры (`Code/Traffic/`), гоночный ИИ и чекпоинты (`Code/Racing/`), система запчастей/ECU/пресетов (`Code/Tuning/`), 3 автономных Razor HUD (`Code/UI/`) и gizmo-инструменты редактора (`Editor/`).
- **Нулевые host-зависимости:** все игровые интеграции (влажность дороги, материалы удара, лужи, пауза, локализация, экономика, ливреи) вынесены в чистые контракты и делегаты (`Code/Integration/Backfire.cs`, `Code/Damage/Contracts/`).

---

## Структура репозитория

```text
backfire-vehicles/
├── backfire.sbproj                  # Корневой проект s&box 26.12+ ("Type": "game")
├── README.md                        # Обзор, быстрый старт и таблица модулей
├── ARCHITECTURE.md                  # Архитектура, конвейер физики, аудио, шейдеры и seams
├── CHANGELOG.md                     # История релизов (Keep a Changelog / SemVer)
├── LICENSE                          # Лицензия MIT
├── .gitignore                       # Исключения s&box / code-only
├── .editorconfig                    # Стиль кода C# / Razor / Slang
│
├── Code/                            # 147 автономных файлов (19 модулей, глобальный namespace)
│   ├── Physics/         (21)        # Ядро Car.* partial, CarAxle, CarNitro, WallSmoothing, prefs
│   ├── Solvers/         (5)         # 5 чистых zero-alloc решателей (Differential, Suspension, Tire, Drivetrain, Config)
│   ├── Audio/           (9)         # Синтезатор, EngineAudioProfile (.engaud), микшер, шины и удары
│   ├── Integration/     (6)         # Backfire seams, CarConfig, CarCustomParts, CarQuickTune, PhysicsEventBus
│   ├── Tuning/          (15)        # CarTuning, CarPartsCatalog, EcuTuning, пресеты, каталоги, графики, ливреи
│   ├── Damage/          (14)        # Повреждения, грязь, царапины, стёкла, состояние + Contracts/ (3)
│   ├── Cockpit/         (9)         # Кокпит, дворники, карта дождя, преломление стекла, NeckFx, CabinZone
│   ├── Seats/           (4)         # Opt-in кресла BaseChair + SitMoveMode, CarSeatAccess, CarEntryTrigger
│   ├── Camera/          (6)         # CarCamera, CameraRig, Switcher, FOV, CameraMotionBlur, SMAA
│   ├── Lighting/        (6)         # Фары, LightEnergy, Flares, Trails, бюджеты теней
│   ├── Fx/              (14)        # Дым, следы шин, искры, брызги WheelSpray, пыль, тени, размытие колёс, NitroFX
│   ├── Networking/      (1)         # CarNetSync (синхронизация удалённых машин с Car.Remote)
│   ├── Rally/           (3)         # CarRallyStyle, CarTireCompound, CarEnvmapLocal
│   ├── Gameplay/        (4)         # Очки стиля, чекпоинты стиля, ChallengeSignal, Waypoint
│   ├── Diagnostics/     (2)         # CarDynoStand, CarBenchmarkStand
│   ├── Traffic/         (10)        # TrafficSystem v3, TrafficCar, TrafficNetwork, светофоры, RoadPath
│   ├── Racing/          (9)         # RaceManager, RaceCheckpoint, GuidanceMarker, CarAIDriver, RaceAIDriver
│   ├── UI/              (8)         # CarDebugHud, CarDynoHud, CarGaugeHud (.razor + .scss), HudCorner, HudVeil
│   └── World/           (1)         # Opt-in WorldGravitySystem (386.22 u/s² / 9.81 м/с²)
│
├── Editor/                          # 2 инструмента редактора (только Editor, не попадают в релиз)
│   ├── CarAxleTool.cs               # Интерактивные ручки положения осей в сцене
│   └── TrafficNetworkSave.cs        # Сохранение и пересборка .trafnet из редактора
│
├── Assets/                          # 31 текстовый ассет
│   ├── shaders/         (12)        # 10 Borealis.Slang .shader + 2 общих .hlsl (wet_common, car_water)
│   └── sounds/engines/  (19)        # 19 профилей синтезатора двигателя *.engaud
│
├── ProjectSettings/                 # 4 эталонных конфига (Collision, Input, Physics, Mixer)
└── docs/                            # 2 справочных документа
    ├── PROJECT-SETTINGS.md          # Пошаговый перенос ProjectSettings и .sbproj Resources
    └── FORK-HISTORY.md              # Инженерный журнал эволюции ядра F1–F49
```

---

## Быстрый старт (s&box `26.12+`)

> **Важно о s&box `26.12+`:** начиная с Iteration 17 (декабрь 2026), движок s&box удалил старый Library Manager и поддержку `"Type": "library"` / автообнаружения `Libraries/`. Актуальный способ переиспользования кода — прямое подключение исходников в `Code/` (например, `Code/Vendor/Backfire/`), `Editor/` и `Assets/` вашего проекта.

### Вариант 1 — Открыть напрямую в s&box Editor

1. Клонируйте репозиторий:
   ```bash
   git clone https://github.com/nifigaprikolno/backfire-vehicles.git
   ```
2. Откройте `backfire.sbproj` в **s&box Editor (`26.12+`)**.
3. Редактор автоматически соберёт `Code/` и `Editor/`, скомпилирует Slang-шейдеры в `Assets/shaders/`, зарегистрирует профили `Assets/sounds/engines/*.engaud` и применит `ProjectSettings/`.

### Вариант 2 — Вендоринг в существующую игру на s&box

1. Скопируйте `Code/` в папку вашего проекта, например `<YourGame>/Code/Vendor/Backfire/` (ненужные опциональные подпапки можно удалить по таблице ниже).
2. Скопируйте `Editor/` в корневую папку редактора вашей игры: `<YourGame>/Editor/Vendor/Backfire/` *(не кладите файлы редактора внутрь `Code/`, иначе компилятор игры проигнорирует их, а `EditorCompiler` их не увидит)*.
3. Скопируйте `Assets/shaders/` и `Assets/sounds/engines/` в `<YourGame>/Assets/`.
4. Перенесите настройки из `ProjectSettings/` и добавьте в ваш `*.sbproj` правила `"Resources"` для `PublishUsedAssetsOnly: true` — подробная пошаговая инструкция в [`docs/PROJECT-SETTINGS.md`](docs/PROJECT-SETTINGS.md).

---

## Опциональные модули (таблица удаляемости)

| Модуль | Файлы | Зависимости | Можно удалить? |
|---|---:|---|---|
| `Physics/`, `Solvers/`, `Audio/`, `Integration/` | 41 | Базовое ядро (`Car`, решатели, звук, seams) | **Ядро** (обязательно) |
| `Tuning/` | 15 | Ядро (`CarTuning`, запчасти, ECU, каталоги, пресеты) | Частично (`CarTuning`/`CarParts*` нужны ядру; `Ecu*`/`PaintShop`/`CarCatalogResource`/`CarSaveManager` — опциональны) |
| `Camera/`, `Lighting/`, `Seats/` | 16 | Ядро | Опционально (`CarCamera`, `CarLights`, `CarSeat` независимы) |
| `Fx/` | 14 | Ядро (`shaders/smoke_puff`, `shaders/wheel_spin_blur`) | Опционально |
| `Damage/` | 14 | Ядро + `Contracts/` | **Да**, удаляется папкой целиком |
| `Cockpit/` | 9 | Ядро + `Damage/Contracts/` + `frame_copy`/`car_rain_map_cs` | **Да**, удаляется папкой целиком |
| `Networking/` | 1 | Ядро (`Car.Remote`) | **Да**, если игра однопользовательская |
| `Rally/` | 3 | Ядро + `Gameplay/` | **Да**, удаляется папкой целиком |
| `Gameplay/`, `Diagnostics/` | 6 | Ядро | **Да** (очки стиля, диностенд, бенчмарк) |
| `Traffic/`, `Racing/` | 19 | Ядро (небольшие хуки в `Car.Collision`/`Car.Reset`) | Опционально (при удалении убрать ссылки на `TrafficCar`/`RaceCheckpoint`/`RaceManager`) |
| `UI/` | 8 | Ядро (3 автономных Razor HUD) | **Да**, удаляется папкой целиком |
| `World/` | 1 | Нет (`WorldGravitySystem`, выключен по умолчанию) | **Да**, если используется `Sbox850` |
| `Editor/` | 2 | `Code/Physics`, `Code/Traffic` | **Да** (инструменты редактора) |

---

## Шейдеры и профили двигателей

### Borealis.Slang шейдеры (`Assets/shaders/`, 12 файлов)

- **Кузов и оптика:** `car_paint.shader`, `car_glass.shader`, `lamp_lens.shader`
- **Эффекты и рендер-проходы:** `smoke_puff.shader`, `light_trails.shader`, `wheel_spin_blur.shader`, `camera_motion_blur.shader`, `smaa.shader`, `frame_copy.shader`, `car_rain_map_cs.shader`
- **Общие заголовки:** `wet_common.hlsl`, `car_water.hlsl`

### Профили синтезатора двигателя (`Assets/sounds/engines/*.engaud`, 19 файлов)

| Конфигурация | Профили |
|---|---|
| **3 цилиндра** | `inline3.engaud`, `inline3_kei_turbo.engaud` |
| **4 цилиндра (рядные)** | `inline4.engaud`, `inline4_turbo.engaud`, `inline4_vtec.engaud`, `golf_gti_mk1.engaud`, `golf_gti_mk1_stage2.engaud` |
| **4 цилиндра (оппозитные)** | `flat4_turbo.engaud`, `flat4_boxer_wrc.engaud` |
| **5 цилиндров** | `inline5_groupb.engaud` |
| **6 цилиндров** | `inline6.engaud`, `inline6_turbo.engaud`, `vr6.engaud` |
| **8 цилиндров (V8)** | `v8_muscle.engaud`, `v8_supercharged.engaud`, `v8_turbo.engaud`, `v8_flatplane.engaud`, `v8_highrev.engaud` |
| **12 цилиндров** | `v12.engaud` |

---

## Документация

- [`ARCHITECTURE.md`](ARCHITECTURE.md) — карта модулей, конвейер `FixedUpdate`, 5 решателей, аудио DSP, шейдерные контракты и все host-seams.
- [`docs/PROJECT-SETTINGS.md`](docs/PROJECT-SETTINGS.md) — перенос `Collision`, `Input`, `Physics`, `Mixer` и настройка `.sbproj` `Resources`.
- [`docs/FORK-HISTORY.md`](docs/FORK-HISTORY.md) — подробный инженерный журнал эволюции ядра (F1–F49).
- [`CHANGELOG.md`](CHANGELOG.md) — история версий.

---

## Лицензия

Распространяется под лицензией [MIT](LICENSE).
