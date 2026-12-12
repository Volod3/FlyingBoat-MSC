# FlyingBoat — My Summer Car mod

[English](#english) · [Українська](#українська)

---

## English

Turns the boat in **My Summer Car** into an aircraft. Works with **MSCLoader 1.4.x**.

### Features
- Arcade flight mode and **ACRO** mode (barrel rolls, loops)
- Flight only in **drive mode** — passengers can't take off
- Safe **auto-landing** when you leave the boat or drive mode mid-flight
- Post-landing protection against physics launches
- Optimized: cached ground checks, cached HUD, no per-frame allocations from GUI, quaternion normalization
- Multiplayer groundwork: compact 33-byte state packet and `ISyncTransport` interface
  (**SummerSync integration is not done yet**)

### Controls
| Key | Action |
|---|---|
| **F** | Take off / start landing (drive mode required) |
| Arrow keys | Pitch / turn (ACRO: pitch / roll) |
| **Shift** / **Ctrl** | Throttle / brake |
| **Space** | Climb |
| **R** | Toggle Arcade / ACRO |
| **Q** / **E** | Yaw (ACRO only) |
| **Ctrl+F** (on the ground) | Toggle the drive-mode requirement (fallback, see below) |

### Installation
1. Install [MSCLoader](https://github.com/piotrulos/MSCModLoader) 1.4.x.
2. Download `FlyingBoat.dll` from [Releases](../../releases).
3. Put it into `My Summer Car/Mods/` (replace the old `FlyingBoat.dll` if present).

### Build from source
Requires `mono-mcs` and the game's `Managed` folder. Build against the game's own .NET 2.0 profile,
otherwise the mod fails with *"Could not load type System.Action"*.

```bash
GAME="$HOME/.steam/steam/steamapps/common/My Summer Car" ./build.sh
```

### Known limitations
- Drive-mode detection reads the game's `PlayerInCar` PlayMaker variable. It has not been verified that the
  game sets it for the boat. If it doesn't, flight is refused — press **Ctrl+F** on the ground to disable the check.
- Multiplayer: transport is a stub, nothing is sent over the network yet.
- Tested only in singleplayer, MSCLoader 1.4.2.

### Repository layout
```
src/FlyingBoat.cs                          mod source (optimized + sync-ready)
docs/FlyingBoat.original-decompiled.cs     reconstruction of the original mod (reference)
build.sh                                   build script
```

### Credits
Original mod: author unknown (`Author` field was a placeholder). This repository contains a source
reconstruction from IL and further changes. If you are the original author, please open an issue.

---

## Українська

Перетворює човен у **My Summer Car** на літак. Працює з **MSCLoader 1.4.x**.

### Можливості
- Аркадний режим польоту та **ACRO** (бочки, петлі)
- Політ лише в **режимі водіння** — пасажири злетіти не можуть
- Безпечна **авто-посадка**, якщо ви покинули човен чи режим водіння під час польоту
- Захист від викидання фізикою після посадки
- Оптимізація: кеш перевірки землі, кеш HUD, без алокацій GUI щокадру, нормалізація кватерніона
- Заготовка під мультиплеєр: 33-байтний пакет стану та інтерфейс `ISyncTransport`
  (**інтеграція з SummerSync ще не готова**)

### Керування
| Клавіша | Дія |
|---|---|
| **F** | Злетіти / почати посадку (потрібен режим водіння) |
| Стрілки | Тангаж / поворот (ACRO: тангаж / крен) |
| **Shift** / **Ctrl** | Газ / гальмо |
| **Space** | Набір висоти |
| **R** | Аркада / ACRO |
| **Q** / **E** | Рисканя (лише ACRO) |
| **Ctrl+F** (на землі) | Вимкнути/ввімкнути вимогу режиму водіння (запасний варіант) |

### Встановлення
1. Встановіть [MSCLoader](https://github.com/piotrulos/MSCModLoader) 1.4.x.
2. Завантажте `FlyingBoat.dll` зі сторінки [Releases](../../releases).
3. Покладіть у `My Summer Car/Mods/` (замінивши старий `FlyingBoat.dll`).

### Збірка з вихідників
Потрібні `mono-mcs` і папка `Managed` гри. Збирати треба проти власного .NET 2.0 гри, інакше мод
не завантажиться з помилкою *"Could not load type System.Action"*.

```bash
GAME="$HOME/.steam/steam/steamapps/common/My Summer Car" ./build.sh
```

### Відомі обмеження
- Режим водіння визначається за змінною гри `PlayerInCar` (PlayMaker). Не перевірено, що гра виставляє її для
  човна. Якщо ні — F не спрацює; натисніть **Ctrl+F** на землі, щоб вимкнути перевірку.
- Мультиплеєр: транспорт — заглушка, по мережі поки нічого не передається.
- Тестувалось лише в одиночній грі на MSCLoader 1.4.2.

### Подяки
Оригінальний мод: автор невідомий (поле `Author` було заглушкою). Цей репозиторій містить реконструкцію
вихідного коду з IL та подальші зміни. Якщо ви автор оригіналу — створіть issue.
