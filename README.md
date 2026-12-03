# FSD Supercruise

**FSD Supercruise** is a Space Engineers mod that adds a custom fast-travel system inspired by Elite Dangerous. It introduces new Frameshift Drive (FSD) upgrade modules and warp mechanics to make large-scale travel smoother, more immersive, and configurable.

## What this project does

- Adds new FSD upgrade modules:
  - `FSDriveSmall`, `FSDriveLarge`, `FSDriveLargeReskin` (supercruise)
  - `FSDriveSmall_A`, `FSDriveLarge_A`, `FSDriveLargeReskin_A` (supercruise and hyperspace)
  - `PrototechFSDriveSmall`, `PrototechFSDriveSmall_S`, `PrototechFSDriveLarge`, `PrototechFSDriveLarge_S` (supercruise and hyperspace)
  - `PrototechFSDriveCapital` (capital FSD)
  
- Adds heat sinks and heat sink vents (`HeatSinkSmall`, `HeatSinkLarge`, `HeatSinkVentSmall`, `HeatSinkVentLarge`) that add heat capacity and cooling to every drive on the ship.

- Adds the Frame Shift Hyperdictor (`HyperdictorLarge`), which pulls hostile ships out of hyperspace near it.
- Provides a new warp/jump system with charging, heat, and power management.

- Adds hyperspace jumps to a set distance or a GPS target, with a capacitor that charges from ship power.

- Includes custom audio, particle, and model assets for a polished supercruise experience.

- Supports configurable behavior via `FSDriveConfig.cfg` in world storage.

## Why this project is useful

This mod is useful for players and builders who want:

- a more dynamic travel system beyond standard Space Engineers thrusters and jump drives
- large/small FSD blocks with different power, speed, and performance profiles
- Prototech variants for faster jumps and alternate tuning
- audio cues for charge, jump entry/exit, and supercruise gravity effects
- customizable restrictions for gravity, enemy detection, heat, and jump delay

## FSD HUD

All drive feedback (supercruise, hyperspace jump, Capital FSD, fleet jump, Hyperdictor) is shown on a custom HUD instead of notifications:

- a status strip at the bottom centre: phase, target, progress bar with time, capacitor, heat, range or speed, power
- an alignment indicator around the crosshair: a ring that fills with the charge or countdown, a marker for where the target is relative to the nose, an arrow showing which way to turn, and a ping (`HudBleep`) that speeds up as you get closer
- an event feed above the strip and a short banner for critical events (hyperdiction, emergency drop, overheat, power failure)
- lock brackets on the selected GPS target (an arrow at the screen edge when it is off screen), and an aiming reticle for blind jumps
- a fleet lobby panel: every ship with its readiness; the leader presses **Fleet Jump** again to engage
- a **Jump Target** toolbar action: press it to open the target list (blind jump + your GPS points, nearest first, marked in range / too close / out of range), scroll to choose, press it again to lock

**Requires the Rich HUD Master mod** (Steam Workshop id 1965654081). Add it as a required item when publishing this mod.

Chat commands (per player, saved locally):

- `/fsd hud on|off`
- `/fsd hud scale 0.6-1.5`
- `/fsd hud opacity 0.2-1`
- `/fsd hud ping on|off`
- `/fsd hud fx on|off` - the soft screen-edge glow during charging, cruise, hyperspace, hyperdiction and drops
- `/fsd hud reset`
- `/fsd perf` - how many milliseconds per tick each part of the mod takes (supercruise, hyperspace, capital FSD, hyperdiction, HUD)
- `/FSD debugdraw true|false` - host only: draws the obstacle check box of the ship you sit in
- `/FSD debugprox true|false` - admins only: turns the obstacle check off (false) for testing

## Quick start

### Install locally

1. Clone or extract this repository.
2. Copy the mod folder into your Space Engineers mods directory:
   - `%appdata%\SpaceEngineers\Mods\Elite Dangerous FSD Supercruise`
   - or the corresponding game mods folder for your installation.
3. Start Space Engineers.
4. Enable the mod in world settings or in the world workshop/mod list.
5. Launch a world and place one of the new FSD blocks from the upgrade module category.

### Use the mod

1. Build one of the FSD blocks.
2. Provide sufficient power and enable the block.
3. Sit in a seat or cockpit on the ship. The seat you start from steers the flight.
4. Allow the drive to charge and monitor the HUD.
5. Use the drive's toolbar actions to enter supercruise, or (A-class and Prototech drives) to make a hyperspace jump or start a fleet jump.

## Configuration

- `FSDriveConfig.cfg` is stored in world storage and is created/loaded automatically.
- You can tune:
  - max speed and start speed
  - heat limits and dissipation
  - power requirements and scaling
  - gravity activation settings
  - enemy proximity jump delay
  - Prototech jump timing
  - gravity glide speed and drop-out percentage
  - whether drives work in safe zones

> Note: configuration values are validated on load and will be corrected automatically if out of range.

## Project structure

- `Data/` - Space Engineers configuration files and game data definitions
- `Data/Scripts/WarpDrive/` - main mod logic written in C#
- `Data/Scripts/WarpDrive/Hud/` - the Rich HUD interface
- `Audio/SC/` - custom sound effects for charging, jump, glide, and gravity
- `Models/` - drive, heat sink, Hyperdictor and construction models
- `Textures/` - GUI icons used by the blocks
- `metadata.mod` - mod metadata and version information
- `modinfo.sbmi` - Steam Workshop metadata and workshop ID

## Support

- If you installed the mod from Steam Workshop, use the workshop page comments to report issues.
- For repository-based support, use the GitHub issue tracker on the repository where this mod is hosted.
- Refer to `LICENSE` for licensing details.

## Maintainers and contributions

- Maintained by the mod author and contributors working on this repository.
- Contributions are welcome via pull requests and issue reports.
- For major changes, open an issue first so the maintainer can review the proposed direction.

## Metadata

- Mod version: `1.0`
- Steam Workshop ID: `2640137506`
- License: see [`LICENSE`](LICENSE)

