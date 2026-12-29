# SmithingCalc

A command-line smithing calculator for [Mount & Blade II: Bannerlord](https://store.steampowered.com/app/261550/). Give it a crafted weapon, and it finds the closest build that can still roll Legendary (or another quality).

It gets its numbers by running the game's own stat code outside the game, using the smithing data from the modules enabled in your launcher. The results were checked against the in-game smithing screen for the Voulge in version 1.4.8.

This is an unofficial fan tool, not affiliated with TaleWorlds. It only reads game files. It doesn't change your game or saves.

## Example

```
> bin\SmithingCalc.exe replicate Voulge --top 1

Closest Legendary-eligible builds (60 piece combinations checked, sliders tuned on the best):

#1  difference score 2.2 (0 = identical stats)
  Blade   Voulge Head                            axe_craft_10_head              T4  slider  -7 (93%)
  Guard   Riveted Hooked Wings                   spear_guard_9                  T4  slider  -1 (99%)
  Handle  Decorated Long Pine Shaft              spear_handle_8                 T5  slider -10 (90%)
  Pommel  Thamaskene Steel Riveted Spear Pommel  spear_pommel_9                 T5  slider   0 (100%)
  Tier average 4.50 -> best possible quality: Legendary
  Weight 1.46 (-0.02)
    OneHandedPolearm             reach 141 (+1)  thrust spd 87  swing spd 32  thrust dmg 36  swing dmg 33  handling 65
    TwoHandedPolearm             reach 141 (+1)  thrust spd 94  swing spd 76  thrust dmg 42  swing dmg 184  handling 62
```

The original Voulge can't go above Fine. This build can roll Legendary with nearly the same stats. The output is shortened here: the tool prints the original weapon first.

## Requirements

- Windows
- Mount & Blade II: Bannerlord, installed (used with 1.4.8)

## Download

1. Get the zip from the [latest release](https://github.com/cRazyeye19/SmithingCalc/releases/latest) and unzip it anywhere. It is not a mod, so keep it out of your `Modules` folder.
2. Open PowerShell in the unzipped folder and tell the tool where your game is:

   ```powershell
   $env:BANNERLORD_GAME = "C:\path\to\Mount & Blade II Bannerlord"
   ```

3. Try it:

   ```powershell
   .\SmithingCalc.exe replicate Voulge
   ```

It runs in a terminal, so double-clicking it only flashes a window. The path lasts until you close PowerShell. You can also pass `--game <folder>` with any command.

The examples below use `bin\SmithingCalc.exe`, which is where a build puts it. With the download, type `.\SmithingCalc.exe` instead.

## Build

To build it yourself, you need the .NET SDK.

From the project folder, with your own game path:

```powershell
dotnet build src -c Release -p:GameFolder="C:\path\to\Mount & Blade II Bannerlord"
```

This creates `bin\SmithingCalc.exe`. You don't need to copy any game files next to it, because it loads the game's DLLs from the game folder when it runs. Rebuild after a game update.

Then tell the tool where the game is, using the same path:

```powershell
$env:BANNERLORD_GAME = "C:\path\to\Mount & Blade II Bannerlord"
```

You can also pass `--game <folder>` with any command. Without either one, it looks in `D:\GAMES\Mount & Blade 2 - Bannerlord`.

## Use

```powershell
bin\SmithingCalc.exe find voulge                 # look up an item id
bin\SmithingCalc.exe item vlandia_polearm_1_t5   # pieces, sliders, quality cap, stats
bin\SmithingCalc.exe replicate Voulge            # closest Legendary-eligible builds
bin\SmithingCalc.exe replicate Voulge --top 5 --vary guard,handle,pommel
bin\SmithingCalc.exe replicate northern_javelin_3_t4 --quality Masterwork --vary guard,handle,pommel
bin\SmithingCalc.exe templates                   # weapon types
bin\SmithingCalc.exe pieces TwoHandedPolearm guard   # pieces a weapon type can use
bin\SmithingCalc.exe design TwoHandedPolearm axe_craft_10_head spear_guard_9 spear_handle_8 spear_pommel_12 93 99 90 100
bin\SmithingCalc.exe info                        # modules loaded, data counts
```

`batch` reads `design` argument lines from standard input, one per line, for scripted sweeps.

Options:

- `--native-only` uses official data only, not mods.
- `replicate` also takes `--quality`, `--vary`, `--top`, and `--max-combos`.

Run `bin\SmithingCalc.exe help` for the full list.

### Finding a weapon for a job

```powershell
bin\SmithingCalc.exe rank --top 30               # every melee usage: swing damage standing and at a gallop
bin\SmithingCalc.exe rank --class TwoHandedSword --sort foot
bin\SmithingCalc.exe profile Voulge              # swing damage from the hands to the tip
bin\SmithingCalc.exe profile TwoHandedPolearm spear_blade_24 spear_guard_9 spear_handle_15 spear_pommel_9 97 90 99 100
bin\SmithingCalc.exe optimize TwoHandedPolearm --top 3   # strong Legendary-eligible swing builds of a type
```

- **Gallop damage** uses the mission code's rule: movement adds 0.7 x the relative speed along the blow to the weapon's linear speed (`MissionCombatMechanicsHelper.CalculateBaseMeleeBlowMagnitude`), so heavier weapons gain more. `--speed` sets the relative speed. The default is 10 m/s, a speed-45 horse at full gallop, since mount speed = 0.22 x (speed stat + 1). Values are scaled so speed 0 equals the smithing screen.
- **`profile`** shows how much of the weapon hits hard, and prints the "strong zone", where damage is at least 80% of its best. Polearm heads only deal full damage near the tip. Swords stay strong over most of the blade.
- **`optimize`** scores a build by its average swing damage over the outer half of the weapon at a gallop, plus 1.5 x the same standing, scaled by swing speed / 90. That score is a judgment call, not a game number. It searches single and pair piece swaps plus sliders, so it finds a strong build, not a proven best one. Options: `--quality`, `--min-reach` (default 100), `--usage`, `--speed`, `--top`.
- A polearm used with a shield, or in one-handed mode, uses its `OneHandedPolearm` stats, which swing far weaker (the Voulge: 33 vs. 184).

## Game rules it relies on (1.4.8)

- **Slider.** The size slider runs from -10 to +10 in whole steps, which means 90-110% scale (`SandBox/GUI/Prefabs/Crafting/CraftingPieceGrid.xml`). Choosing a piece resets its slider to 0.
- **Quality cap by piece tier** (`DefaultSmithingModel.AdjustQualityRegardingDesignTier`). The tier average covers every piece the weapon type uses, and a "None" guard or pommel counts as tier 1. An average of 4.5 or more allows Legendary, 3.5 or more allows Masterwork, and anything lower caps at Fine. Size does not affect this, or the difficulty used for the quality roll.
- **Legendary odds.** The Legendary Smith perk (Smithing 275) adds 5%, plus 1% for every 5 skill points above 275. The roll is still random.
- **Usages.** A design keeps a usage (for example one-handed and two-handed) only if every piece is in that weapon description's available pieces. `replicate` drops builds that lose a usage of the original.

## How `replicate` searches

1. Takes the original's pieces and sizes from its `<CraftedItem>` entry.
2. Tries every combination of pieces in the `--vary` slots (default: guard and pommel) whose tier total reaches the quality target. Kept pieces stay at their original size, and new ones start at 100%.
3. For the best 25 or so, tunes all the sliders by hill-climbing from several starting points.
4. Ranks by a difference score: the summed absolute differences of the stats the screen shows, over every usage, plus 10 points per kg of weight difference. A score of 0 means identical stats.

If the target can't be reached with the slots allowed, it says so and suggests varying more. `--vary all` on a big template can mean millions of combinations, so it refuses above `--max-combos`.

## Limits

- XSLT patches that mods apply to the smithing XML are not applied.
- Only crafted items (`<CraftedItem>`) can be replicated. Hand-made `<Item>` weapons are not smithing designs.
- It shows base stats only. Bonuses from Fine, Masterwork, or Legendary quality are not added.

## License

[MIT](LICENSE). Mount & Blade II: Bannerlord and its files belong to TaleWorlds Entertainment and are not included here.
