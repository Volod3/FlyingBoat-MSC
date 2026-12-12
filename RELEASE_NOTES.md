## FlyingBoat 1.1

Fly the boat in **My Summer Car** · Літаючий човен для **My Summer Car** (MSCLoader 1.4.x).

### Install / Встановлення
Download `FlyingBoat.dll` → put into `My Summer Car/Mods/`. / Завантажте `FlyingBoat.dll` → у `My Summer Car/Mods/`.

### Controls / Керування
**F** take off / land (drive mode only) · arrows pitch/turn · **Shift/Ctrl** throttle/brake · **Space** climb · **R** Arcade/ACRO
**Ctrl+F** (on ground) toggles the drive-mode requirement.

### Changes / Зміни
- ⚡ **Optimization:** cached ground raycasts, cached HUD/GUIStyle, quaternion normalization, one boat transform write per frame
- 🐛 **Fixed:** launches out of the map after exiting, shaking when leaving drive mode, "Get in the boat first!" popping up far from the boat
- ✨ **New:** auto-landing if the player leaves the boat/drive mode; flight and ACRO require drive mode (no passenger flight)
- 🧩 **Multiplayer groundwork:** 33-byte state packet + `ISyncTransport` (SummerSync integration not done yet)

### Known issues / Відомі проблеми
- Drive-mode check relies on the game's `PlayerInCar` variable; not verified for the boat. Use **Ctrl+F** if flight is refused.
- Singleplayer only for now. / Поки лише одиночна гра.

Built against the game's .NET 2.0 profile. Full docs: see README. / Збірка під .NET 2.0 гри. Докладніше — у README.
