# Интеграция `ProjectSettings/` и `.sbproj` в host-игру (s&box 26.12+)

В s&box `26.12+` движок монтирует `ProjectSettings/` **только из активного игрового проекта** (`Type: "game"`). Файлы в [`ProjectSettings/`](../ProjectSettings/) этого репозитория работают напрямую, когда вы открываете `backfire.sbproj` в редакторе, и служат эталоном для переноса в вашу игру при вендоринге `Code/`, `Editor/` и `Assets/`.

> **Важно перед правкой `.sbproj` и `ProjectSettings/*.config` вручную:** закройте окно **Project Settings** (или редактор s&box), иначе сохранение в UI перезапишет правки на диске своим состоянием в памяти.

---

## 1. `.sbproj` — `Resources` для `PublishUsedAssetsOnly: true`

Новые проекты s&box публикуются с `"PublishUsedAssetsOnly": true`. Ресурсы, загружаемые из C# по строковому пути (`Material.FromShader`, `new ComputeShader`) или через `ResourceLibrary.GetAll<EngineAudioProfile>()`, **не попадают в билд автоматически**, если на них нет прямой ссылки в сцене/префабе.

Добавьте в поле `"Resources"` вашего `*.sbproj` (пути относительно `Assets/`, без префикса `assets/`):

```json
"Resources": "/shaders/*\n/sounds/engines/*.engaud",
"PublishUsedAssetsOnly": true
```

Если в вашем `.sbproj` уже есть правила `Resources`, допишите в конец через `\n`:

- `/shaders/*` — включает все Borealis Slang-шейдеры (`light_trails`, `wheel_spin_blur`, `car_rain_map_cs`, `frame_copy`, `camera_motion_blur`, `smaa`, `car_paint`, `car_glass`, `lamp_lens`, `smoke_puff`) и общие `.hlsl`-заголовки (`wet_common.hlsl`, `car_water.hlsl`).
- `/sounds/engines/*.engaud` — включает все профили синтезатора двигателя (расширение `.engaud`, 6 символов — соблюдает ограничение s&box ≤ 7 символов для `[AssetType]`).

---

## 2. `ProjectSettings/Collision.config`

Скопируйте пары тегов из [`ProjectSettings/Collision.config`](../ProjectSettings/Collision.config) в ваш `Collision.config` (раздел `Pairs`).

### Зачем нужна каждая группа тегов

| Группа тегов | Пары и правило | Назначение |
|---|---|---|
| **Восстановление (`carghost`)** | `carghost` × `{car, carghost, solid}` → `Ignore` | Неуязвимость/прозрачность машины на время респавна (`Car.Reset.cs`), чтобы не взрываться внутри трафика или стен. |
| **Двойной коллайдер кузова (`car_chassis` / `car_body`)** | `car_chassis` × `{solid, world}` → `Collide`; `car_chassis` × `{prop, car_chassis, car_body, carghost}` → `Ignore`<br>`car_body` × `{prop, car_body}` → `Collide`; `car_body` × `{solid, world, carghost}` → `Ignore` | Нижнее шасси (`car_chassis`) контактирует с дорогой/стенами, а внешний контур кузова (`car_body`) отрабатывает удары о другие машины и пропы без зацепов о неровности дороги (`CarBodyColliders.cs`). |
| **Игрок и посадка (`player`)** | `car_body` × `player` → `Collide`<br>`car_chassis` × `player` → `Ignore` | Позволяет `PlayerController` ходить вокруг машины и садиться в `CarSeat` через `CarSeatAccess` без застревания в коллайдере шасси. |
| **Предметы в салоне (`item`)** | `item` × `{car_body, carghost, solid, world, item}` → `Collide`<br>`item` × `{car_chassis, player, trigger}` → `Ignore` | Опционально для физических предметов в салоне (`CabinZone.cs`); без тега `item` в сцене пары полностью инертны. |

---

## 3. `ProjectSettings/Input.config`

Добавьте в массив `Actions` вашего `ProjectSettings/Input.config` блок группы `Car` (полный эталон — [`ProjectSettings/Input.config`](../ProjectSettings/Input.config)).

| Action | Group | Keyboard | Gamepad | Потребители в коде |
|---|---|---|---|---|
| `ShiftUp` | `Car` | `x` | `X` | `Car.Input.cs`, `Car.Gearbox.cs` |
| `ShiftDown` | `Car` | `z` | `A` | `Car.Input.cs`, `Car.Gearbox.cs` |
| `Handbrake` | `Car` | `space` | `B` | `Car.Input.cs` (отделён от пешего `Jump`) |
| `Reset` | `Car` | `r` | `Y` (удержание `ResetHoldTime = 0.5s`) | `Car.Input.cs`, `CarSeat.cs` (короткий тап `Y` — выход из кресла) |
| `LookAround` | `Car` | `mouse2` | `None` | `CarCamera.cs` (свободный обзор) |
| `Headlights` | `Car` | `tab` | `None` | `CarLights.cs`, `CarChallengeSignal.cs` |
| `Nitro` | `Car` | `shift` | `LeftJoystickButton` | `CarNitro.cs` (`Action = "Nitro"`) |
| `ToggleDebugHud` | `Car` | `h` | `None` | `CarDebugHud.razor`, `CarDynoHud.razor` |
| `OpenMenu` | `Car` | `m` | `None` | Опциональное меню настроек |
| `ToggleTuning` | `Car` | `t` | `None` | Опциональное окно тюнинга |
| `ToggleHud` | `Car` | `u` | `None` | `CarGaugeHud.razor` (`ToggleAction = "ToggleHud"`) |

> **Газ и тормоз на геймпаде:** `Car.Input.cs` читает аналоговые педали напрямую через `InputAnalog.RightTrigger` / `InputAnalog.LeftTrigger` (плюс дискретный fallback на штатные `Forward` / `Backward` с клавиатуры). Переназначать триггеры в `Input.config` не нужно.
>
> **Режим без удержания Reset:** если ваша игра не использует `CarSeat` (и кнопка `Y` не делится между выходом и сбросом), задайте `Car.ResetHoldTime = 0f` — сброс сработает мгновенно по нажатию `Reset`.

---

## 4. `ProjectSettings/Physics.config`

Эталонные настройки из [`ProjectSettings/Physics.config`](../ProjectSettings/Physics.config):

```json
{
  "UseFixedUpdate": true,
  "SubSteps": 8,
  "FixedUpdateFrequency": 60,
  "MaxFixedUpdates": 3,
  "__guid": "c20de080-f2ed-4bb5-8064-f008254ea26a",
  "__schema": "configdata",
  "__type": "PhysicsSettings",
  "__version": 1
}
```

- **`SubSteps: 8`** (480 Гц внутренних подшагов при `FixedUpdateFrequency: 60`) обеспечивает стабильную работу жёстких пружин подвески и контактов кузова на высокой скорости.
- **`MaxFixedUpdates: 3`** защищает от spiral-of-death при фризах, сохраняя реальное время вплоть до 20 FPS.
- **Гравитация мира:** `Physics.config` в s&box не хранит гравитацию (движок по умолчанию выставляет `-850 u/s²`).
  - Для **нативной гравитации s&box (`850 u/s²`)** используйте `Car.GravityPreset = CarGravityPreset.Sbox850` (ничего в мире менять не нужно).
  - Для **реальной земной гравитации (`9.81 м/с² = 386.22 u/s²`)** включите opt-in систему `WorldGravitySystem.Enabled = true` (и при необходимости `AdjustPlayerJumpForRealGravity = true`) и `Car.GravityPreset = CarGravityPreset.Earth386`.

---

## 5. `ProjectSettings/Mixer.config`

Эталонная иерархия шин в [`ProjectSettings/Mixer.config`](../ProjectSettings/Mixer.config):

```text
Master  (IgnoredTags: "passaudio,passbullets,sky,playerclip,trigger,player,carghost")
├── Music
├── Game  (IsDefault: true)
│   ├── Vehicle          ← шины, скрежет, ветер, удары, нитро
│   │   └── Engine       ← LowPassProcessor (4800 Hz, Q = 0.707) — мотор, выхлоп, турбина
│   └── World            ← LowPassProcessor (18000 Hz, Q = 0.707) — приглушается в салоне
├── UI
└── Voice
```

- `CarAudioMixers` на старте сцены подхватывает существующую шину `Game` (`Mixer.FindMixerByName("Game") ?? Mixer.Default`) и гарантирует наличие дочерних шин `Vehicle`, `Engine` и `World`, не разрушая дефолтную шину проекта.
- Тег `carghost` в `Master.IgnoredTags` не даёт коллайдеру машины в режиме респавна окклюдировать звук.
