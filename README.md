# EnhancedTraining Reloaded

A rewrite of the original [Enhanced Training](https://www.nexusmods.com/madgamestycoon2/mods/13?tab=description) mod by **Aerin_the_Lion** for **Mad Games Tycoon 2**.

This version is a complete rewrite that adds 40 custom training courses (5 tiers per skill), configurable training speed, and full integration with [CustomSkillCapReloaded](https://github.com/blumenkohlbinary/CustomSkillCapReloaded).

## Features

- 40 custom training courses: 5 tiers for each of the 8 skill disciplines
- Configurable maximum skill level (should match your CustomSkillCapReloaded major cap)
- Configurable training speed multiplier (0.25x to 4x)
- Tier-based progression with increasing cost, effectiveness, and skill ceiling
- Localized course names (English, German, French, Spanish)
- Color-coded effectiveness labels in the training menu
- Courses appear in the vanilla training UI alongside existing courses
- Training pop-up icons work correctly for custom courses
- Automatic injection on new game, sandbox, and save load
- Enable/disable toggle without uninstalling

## Training Tiers

| Tier | Name | Cost | Max Skill | Effectiveness | Work Points |
|---|---|---|---|---|---|
| I | for Legends I | 150,000 | 40% of cap | Low (2x) | 800 |
| II | for Legends II | 400,000 | 55% of cap | Medium (4x) | 1,750 |
| III | for Legends III | 900,000 | 70% of cap | High (8x) | 2,800 |
| IV | for Legends IV | 2,500,000 | 85% of cap | Very High (16x) | 5,200 |
| V | for Legends V | 6,500,000 | 100% of cap | Legendary (32x) | 8,400 |

## Requirements

| Dependency | Version |
|---|---|
| Mad Games Tycoon 2 | tested on current Steam build |
| BepInEx | 5.4.x (Mono) |
| BepInEx.ConfigurationManager | any recent version (optional, for in-game UI) |

## Installation

> **Note:** If you have the original `EnhancedTraining.dll` installed, remove it first. Both plugins target the same game systems and should not run simultaneously.

1. Install [BepInEx 5.x (Mono)](https://github.com/BepInEx/BepInEx/releases) into your Mad Games Tycoon 2 game folder.
2. Remove `BepInEx/plugins/EnhancedTraining.dll` if present.
3. Download `EnhancedTrainingReloaded.dll` from the [Releases](../../releases) page.
4. Place the DLL into `BepInEx/plugins/EnhancedTrainingReloaded/`.
5. Launch the game. Settings appear in the ConfigurationManager (`F1` by default).

## Configuration

All options are available in `BepInEx/config/tobi.Mad_Games_Tycoon_2.plugins.EnhancedTrainingReloaded.cfg` or via the in-game ConfigurationManager.

| Section | Key | Default | Description |
|---|---|---|---|
| General | `Enabled` | true | Enable or disable the mod entirely |
| Training | `Max Skill Level` | 500 | Maximum skill level the training courses can train to. Should match Major Skill Cap in CustomSkillCapReloaded. |
| Training | `Training Speed` | 1.0 | Multiplier for training iterations per tick. Higher = faster leveling. |

## Building from Source

### Prerequisites

- .NET SDK (any version supporting `net46` target)
- The following DLLs copied into the `lib/` folder:
  - `Assembly-CSharp.dll` — from `Mad Games Tycoon 2_Data/Managed/`
  - `netstandard.dll` — from `Mad Games Tycoon 2_Data/Managed/`
  - `UnityEngine.UI.dll` — from `Mad Games Tycoon 2_Data/Managed/`

```
lib/
  Assembly-CSharp.dll
  netstandard.dll
  UnityEngine.UI.dll
```

### Build

```bash
dotnet build -c Release
```

The compiled DLL is automatically copied to `BepInEx/plugins/EnhancedTrainingReloaded/` after a successful build.

## How It Works

The mod patches several key methods in the game:

1. **Course injection** (`savegameScript.Start`, `savegameScript.LoadTasks`, `Menu_NewGame.OnEnable`, `Menu_NewGame_Sandbox.OnEnable`): Injects 40 custom training slots into the vanilla `Menu_Training_Select` arrays (costs, max learn level, effectiveness, work points, sprites). UI elements are cloned from existing vanilla course entries.

2. **Training eligibility** (`characterScript.TrainingState`): Overrides the vanilla eligibility check for custom slots, allowing training as long as the employee's skill is below both the course cap and their personal skill cap.

3. **Skill XP per tick** (`characterScript.WORK_Training`): Grants skill XP each game tick by calling the game's internal `Learn()` method. The number of iterations scales with furniture quality, course effectiveness, and the configurable training speed multiplier.

4. **UI display** (`Item_Training_Kurs.SetData`, `roomScript.UpdateWindowTraining`): Sets localized course names and effectiveness labels for custom courses in the training selection menu and active training window.

All internal field/method access uses cached `FieldInfo`/`MethodInfo` resolved once at startup.

## Credits

- **Aerin_the_Lion** — original [Enhanced Training](https://www.nexusmods.com/madgamestycoon2/mods/13?tab=description) mod concept and implementation
- **Tobias Feddersen** — rewrite, new tier system, skill cap integration

## License

This project is released under the [MIT License](LICENSE).
