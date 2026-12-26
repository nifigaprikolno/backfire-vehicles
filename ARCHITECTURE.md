# Архитектура Backfire Vehicles

**Backfire Vehicles** — модульный автономный автомобильный фреймворк для **s&box (`26.12+`)** с нулевыми зависимостями от конкретной игры. Все C#-типы компонентов и решателей находятся в **глобальном пространстве имён** (Razor HUD — в `@namespace Sandbox`), что сохраняет 100 % совместимость с существующими `.prefab` и `.scene` без переименования `__type`.

---

## 1. Карта модулей и направление зависимостей

```text
                          ┌────────────────────────────────────────┐
                          │             Editor/ (2)                │
                          │  CarAxleTool, TrafficNetworkSave       │
                          └───────────────────┬────────────────────┘
                                              │ (editor-only ref)
┌─────────────────────────────────────────────▼──────────────────────────────────────────────┐
│                                      Code/ (Runtime)                                       │
│                                                                                            │
│   ┌──────────────┐   ┌──────────────┐   ┌──────────────┐   ┌──────────────┐               │
│   │   Damage/    │   │   Cockpit/   │   │    Rally/    │   │  Networking/ │               │
│   │ (Contracts/) │   │              │   │              │   │  CarNetSync  │               │
│   └──────┬───────┘   └──────┬───────┘   └──────┬───────┘   └──────┬───────┘               │
│          │                  │                  │                  │                        │
│   ┌──────▼──────────────────▼──────────────────▼──────────────────▼───────┐               │
│   │  Tuning/  │  Camera/  │  Lighting/  │  Fx/  │  Seats/  │  UI/  │ ...  │               │
│   └──────────────────────────────┬────────────────────────────────────────┘               │
│                                  │                                                         │
│         ┌────────────────────────▼────────────────────────┐    ┌──────────────────┐       │
│         │   Physics/ (Car.* partial hub)   +   Audio/     │◄───┤ Traffic/ Racing/ │       │
│         └────────────────────────┬────────────────────────┘    └──────────────────┘       │
│                                  │                                                         │
│         ┌────────────────────────▼────────────────────────┐    ┌──────────────────┐       │
│         │  Solvers/ (5 pure zero-alloc math solvers)      │    │  Integration/    │       │
│         │  Differential, Suspension, Tire, Drivetrain,    │    │  Backfire seams  │       │
│         │  ConfigResolver                                 │    │  PhysicsEventBus │       │
│         └─────────────────────────────────────────────────┘    └──────────────────┘       │
└────────────────────────────────────────────────────────────────────────────────────────────┘
```

### Принцип модульности

- **Ядро (`Physics/`, `Solvers/`, `Audio/`, `Integration/`):** минимально достаточный набор для физичного управляемого автомобиля с синтезом двигателя.
- **Симметричные опциональные модули (`Damage/`, `Cockpit/`, `Seats/`, `Camera/`, `Lighting/`, `Fx/`, `Networking/`, `Rally/`, `Gameplay/`, `Diagnostics/`, `Traffic/`, `Racing/`, `UI/`, `World/`):** изолированы по папкам; при вендоринге ненужные ветки (например, `Traffic/`, `Racing/`, `Damage/`, `Rally/`) можно удалить целиком, если ваша игра их не использует.
- **Чистые решатели (`Solvers/`):** не хранят состояния сцены и не аллоцируют объекты в `FixedUpdate`; все вычисления принимают и возвращают `readonly struct` / `struct` и пригодны для автономного модульного и побитового тестирования.
- **Инструменты редактора (`Editor/`):** компилируются исключительно в s&box Editor (`Application.IsEditor`) в отдельную сборку и никогда не попадают в релизный билд.

---

## 2. Физический конвейер (`Car.OnFixedUpdate`)

Все физические вычисления выполняются в `FixedUpdate` (рекомендуется `60 Гц × 8 SubSteps = 480 Гц` в `Physics.config`). Единицы движка s&box — дюймы (`1 м = 39.37 u`); перевод в метрические величины выполняется на границе расчётов и телеметрии.

1. **Гравитация и пресет (`Car.GravityPreset.cs`, `World/WorldGravitySystem.cs`):**
   - Поддерживаются два режима: реальная земная гравитация **`Earth386`** (`386.1 u/s²`) и нативная s&box **`Sbox850`** (`850 u/s²`).
   - Жёсткость пружин/ARB и демпфирование масштабируются согласованно с `CarGravityPreset` без искажения тяги и торможения.
   - `WorldGravitySystem` — opt-in (`Enabled = false` по умолчанию), чтобы библиотека не перехватывала гравитацию у игр на `Sbox850`.
2. **Ввод и кресла (`Car.Input.cs`, `Seats/Car.Seats.cs`):**
   - Раздельные аналоговые педали (`RightTrigger` / `LeftTrigger` + клавиатура `Forward`/`Backward`), буфер ручного переключения передач с клавиатуры и геймпада, удержание `ResetHoldTime` для сброса машины (короткий тап `Y` остаётся выходу из `CarSeat`).
   - `Car.Seats` полностью opt-in: при отсутствии `CarSeat` работают классические `CarEntryTrigger`, `CarCameraRig` и `CarCameraSwitcher`.
3. **Стояночный замок и внешняя заморозка (`Car.Physics.cs`):**
   - `Car.ExternalFreeze` переводит машину в кинематическое удержание на время загрузки сцены/старта.
   - Без водителя на малой скорости включается парковочный сон с проверкой принятия веса пружинами (`>= 70 %` веса).
4. **Подвеска и контакт с землёй (`CarSuspensionSolver` + `Car.Physics.cs`):**
   - Трассировка колёс, анти-ролл бар (`SolveAntiRollBarAccel`), сжатие/отбой (`DamperBumpScale` / `DamperReboundScale`), буферы хода (`BumpStopStrength`, телеметрия `WheelState.Overtravel`), учёт `SurfaceGripOverride`, `WheelState.ExternalGrip` / `ExternalDrag` и мягкого снежного бруствера (`Car.Snowbank.cs`).
5. **КПП, сцепление и трансмиссия (`CarDrivetrainSolver` + `Car.Gearbox.cs`):**
   - Единая модель сцепления (`SolveClutchRpm`: burnout → ре-ингейдж → переключение → стартовое проскальзывание → замок), гистерезисная отсечка (~11–12 Гц), защита автомата от зависания в буксе (governor F29) и выделенная `UpdateAiGearbox` для ИИ.
6. **Дифференциал и шины (`CarDifferentialSolver` + `CarTireSolver` + `Car.Rally.cs`):**
   - Сосуществуют **3 модели шин**: аркадно-симуляторная Grip v2 (по умолчанию), Legacy Pacejka (`EnableLegacyTirePacejka`) и раллийная модель угла увода с релаксацией (`SlipAngleTires` + `PadSteering`).
   - Фаза A (`PrepareLongitudinal`) → `ApplyDifferentialDrive` / `UpdateWheelSpin` → Фаза B (`SolveAxleForces`: ABS, эллипс трения, самовыравнивающийся момент `Mz`, телеметрия).
7. **Аэродинамика, нитро, коллизии и страховка (`CarNitro.cs`, `Car.Collision.cs`, `CarWallSmoothing.cs`, `Car.Reset.cs`):**
   - `CarNitro` выделен в отдельный опциональный компонент (без компонента нет ни тяги, ни FX).
   - `CarWallSmoothing` сглаживает скользящие касания стен, игнорируя `flora`, `heavyprop`, `item`, `player`, `carghost`.
   - `Car.Reset` отслеживает застревание/провал (с `RecoverOverride` для внешних систем трассы) и временно переводит машину в тег `carghost`.
8. **Конфигурация тюнинга (`CarConfigResolver` + `Tuning/CarTuning.cs`):**
   - Собирает базовые кривые, пакеты запчастей (`CarPartsCatalog`), ECU-таблицы (`EcuTuning`), весовую развесовку, множители износа/погоды (`Wear*`, `WeatherGrip`, `GripScale`) и кастомные детали (`CarCustomParts`) в едином порядке применения.

---

## 3. Процедурный синтез звука и аудио-микшер (`Code/Audio/`)

Двигатель синтезируется в реальном времени без сэмплов (при этом сохранена совместимость со сэмпловыми режимами `PitchShift` / `Sweep` / `Crossfade`):

- **Профиль (`EngineAudioProfile.cs`, расширение `.engaud` ≤ 7 символов):** 60 настраиваемых параметров — цилиндры, углы вспышек (`FiringAngles`), две ветви коллектора (`CylinderBanks`, `BankLengthRatio`, `BankCoupling`), волновод глушителя, впуск, механический шум ГРМ, блок двигателя (`BodyGain`/`BodyHarmonics`), overrun, турбокомпрессор и салонная фильтрация (`CabinExhaustHz`/`CabinFirewallHz`/`CabinBoomHz`).
- **Раздельные голоса и бюджет (`CarEngineSynth.cs`, `EngineVoice.cs`, `EngineVoiceBudget.cs`):** у машины игрока выхлоп может выделяться во второй пространственный голос (`SplitExhaustVoice`, `ExhaustSourceOffset`) относительно моторного отсека (`EngineSourceOffset`); для остальных машин используется один голос под контролем общего бюджета голосов.
- **Шинный и контактный звук (`CarSound.Tires.cs`, `CarSound.cs`):** сцепление, пробуксовка, мокрая дорога (через `IRoadWetnessSource` / `Backfire.RoadWetnessProvider`), удары по материалам (`CarImpactMaterial`, `ICarImpactSurface`, `CarSound.ReportImpact`).
- **Дерево микшера (`CarAudioMixers.cs` + `ProjectSettings/Mixer.config`):** `Master > Game > { Vehicle > Engine (LPF 4800 Hz), World (LPF 18000 Hz) }`. `CarAudioMixers` при старте сцены усыновляет существующую шину `Game` и динамически модулирует `World` по `CabinAmount()`.

---

## 4. Шейдерный конвейер Borealis.Slang (`Assets/shaders/`)

Все 12 файлов в `Assets/shaders/` используют актуальный стек **Borealis.Slang** (`#include "sbox/pass.slangh"`, `sbox/*.slangh`, `ShaderFileKind.Slang`) без устаревших VFX-блоков и legacy-заголовков `common/*.hlsl`:

- **Общие модули:** `wet_common.hlsl` (SPIR-V-безопасные функции влажности, квинтичный градиент, защита от NaN), `car_water.hlsl` (капли, распыл, потоки на скорости и стеклоочистители в пространстве модели в дюймах).
- **Поверхности кузова и оптики:**
  - `car_paint.shader` — двухслойная покраска (база + аналитический лак GGX/EnvMap), трипланарные блёстки в пространстве объекта, перламутр/хамелеон, капли на лаке, до 16 процедурных царапин/потёртостей (`PaintMark0..15`), процедурная дорожная грязь (`DirtZonesA/B`).
  - `car_glass.shader` — двустороннее стекло с премультиплицированной альфой, преломлением капель через `CarGlassBehindTexture` (`frame_copy.shader`), сэмплированием запечённой 30 Гц карты дождя (`car_rain_map_cs.shader`), прорезами разбитых стёкол (`BrokenPane0..5`), процедурными трещинами (`GlassCrack0..7`), дугами дворников, конденсатом и грязью.
  - `lamp_lens.shader` — параллаксный отражатель фары/фонаря в тангенциальном пространстве (`LampBSwitch`, `BrakeAmount`).
- **Эффекты и постобработка:** `smoke_puff.shader` (объёмный дым шин с рассеянием Ми), `light_trails.shader` (темпоральное накопление шлейфов фар), `wheel_spin_blur.shader` (тангенциальное размытие вращающихся дисков), `camera_motion_blur.shader` (репроекция скорости с защитой ближней зоны), `smaa.shader` (3-проходный пространственный SMAA 1x без темпорального шлейфа), `frame_copy.shader` (захват и Гауссово размытие фона для стекла), `car_rain_map_cs.shader` (compute-запекание дождя 1024×512 RGBA16F).

---

## 5. Точки расширения для host-игры (Seams)

Чтобы ядро и модули оставались 100 % автономными и не зависели от типов конкретной игры, все внешние интеграции вынесены в явные контракты.

### Глобальные хуки (`Code/Integration/Backfire.cs`)

| Контракт | Тип / Сигнатура | Поведение по умолчанию |
|---|---|---|
| `Backfire.RoadWetnessProvider` | `Func<Scene, Vector3, float>` | `null` → fallback на компонент `IRoadWetnessSource` в сцене, иначе `0f` |
| `Backfire.ImpactMaterialLookup` | `ImpactMaterialResolver(GameObject, out CarImpactMaterial, out bool)` | `null` → проверка `ICarImpactSurface` на объекте/родителях, иначе `Concrete` |
| `Backfire.IsReplayPlayback` | `bool` | `false` (подавляет повторные эффекты повреждений во время реплея) |
| `Backfire.IsScenePaused` | `Func<Scene, bool>` | `null` → не на паузе (паузит пыль/брызги/envmap-обновления) |
| `Backfire.Localize` / `Translate(key, fallback)` | `Func<string, string, string>` | Возвращает `fallback` без внешней системы локализации |
| `Backfire.EnableGlassCracks` | `bool` | `true` (переключатель процедурных трещин стекла) |
| `PhysicsEventBus` | События столкновений / телеметрии | Безопасен при отсутствии подписчиков |

### Интерфейсы и опциональные провайдеры модулей

- `IRoadWetnessSource` (`Code/Integration/Backfire.cs`) — источник влажности полотна для звука шин (`CarSound.Tires.cs`) и эффектов влаги.
- `ICarImpactSurface` (`Code/Integration/Backfire.cs`) + `CarSound.ReportImpact(...)` — классификация материала удара (`CarImpactMaterial`) и программный триггер звука столкновения.
- `ICarWaterState` (`Code/Damage/Contracts/ICarWaterState.cs`) — опциональный поставщик глубины лужи и всплесков для `CarWipers` и `CarGlassBehind`.
- `IDoorGlassHost` (`Code/Damage/Contracts/IDoorGlassHost.cs`) — опциональная привязка дверного стекла и угла открытия двери для `CarDamage.Glass.cs`.
- `ICarHullProvider` (`Code/Damage/Contracts/ICarHullProvider.cs`) — опциональный реестр предрасчитанных выпуклых оболочек кузова/деталей для `CarBodyColliders` и `CarBodyPart` с автоматическим fallback на геометрию модели.
- `IWindscreenHazardSource` (`Code/Cockpit/IWindscreenHazardSource.cs`) — опциональный источник омывателя, запотевания и грязи лобового стекла для `CarWipers` и `CarGlassBehind`.
- `IRallyRunProgress` (`Code/Rally/CarRallyStyle.cs`) — опциональный прогресс заезда для бонуса «Чистый старт».
- `WheelSpray.PuddleSampler`, `PaintShop.ChargeHandler`, `CarLivery.ResolveLiveryMaterial`, `CarEnvmapLocal.ExternalProbesActive`, `Car.RecoverOverride` — статические/экземплярные делегаты для подключения экономики, ливрей, луж и пользовательского восстановления на трассу.
