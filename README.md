# Bounty Hunters

2D pixel sci-fi metroidvania roguelike, multiplayer over direct IP. Every player opens their own world. The first to
reach the center of their own map and shut down the giant computer there (the Ledger) wins the round.

## Running

Needs Zig 0.17 on the path and the .NET build of Godot 4.4.1. The distro `godot` package has no C# support, so `./dev` uses the copy in
`tools/godot/` (gitignored), or whatever `GODOT_BIN` points at.

    ./dev run                      # main menu: host or join
    ./dev run --host               # host and play straight away
    ./dev server --port 27015      # dedicated headless server (UDP)
    ./dev join 192.168.1.5:27015 --name MIKE
    ./dev edit                     # open the editor
    ./dev test                     # all suites in parallel
    ./dev shots                    # render staged screenshots to shots/ (needs xvfb)
    ./dev export                   # Windows and macOS zips in export/
    ./dev smoke                    # check those zips, and run the Windows one in Wine (needs wine, xvfb)

Exporting needs the Godot 4.4.1 .NET export templates. Exports are release builds, so they have no cheat console. The macOS
app is not notarized: after unzipping it, run `xattr -dr com.apple.quarantine "Bounty Hunters.app"` once. There is no web
export, because Godot 4.4 cannot export C# projects to the web and browsers cannot use the game's UDP networking.

## Controls

A/D move, Space jump (hold to swim up), S+Space drop through platforms, W/S climb ladders (jump to let go), mouse aims, left/right click fire
the left/right hand. mouse wheel switches weapon layout, 1/2 cycle each hand, E use, H use a medkit, F detonate bombs, Shift dash (once found), I (or Tab)
inventory and crafting, M map. Jumping while against a wall kicks you away from it, once per wall until you land, so
cliffs have to be climbed by their slopes.

You can hold your breath for 12 seconds. The bar only shows while it is not full and refills in about a second of air.

In the inventory: drag to move, R rotates what you are dragging, right click uses or equips, drag outside to drop.

In debug builds (anything started through `./dev`), the backquote key opens a console at the bottom of the screen. `/debug`
toggles a list of every item: scroll it with the wheel and click to spawn. The server has to be a debug build too.

## Inventory

Every item has a shape and takes up room in one of three grids: two hand slots (two-handed weapons fill both), a
body-shaped grid for worn gear, and the pack. Armor, equipment and abilities only work while worn. Keycards work from
the pack. If something does not fit you cannot pick it up. The starting sidearm and abilities cannot be dropped.

Every gun comes in two sizes. One-handed ones are weaker with small magazines and long reloads, but pair with anything in
the other hand. Two-handed ones hit harder, reload less and do more (a rampart is taller, a disc cannon fires three).

| One hand | Two hands | | One hand | Two hands |
| --- | --- | --- | --- | --- |
| SMG | Machine gun | | Hand torch | Flamethrower |
| Sawn-off | Shotgun | | Grenade pistol | Grenade lobber |
| Hand cannon | Sniper | | Remote bombs | Bomb launcher |
| Laser pistol | Laser | | Swap gun | Swap cannon |
| Shock pistol | Lightning gun | | Ricochet | Disc cannon |
| Micro seekers | Seekers | | Wall projector | Rampart |
| Flare pistol | Napalm launcher | | Mine layer | Mine launcher |
| Frost pistol | Freeze ray | | Energy saber | Energy halberd |

There are four weapon layouts, the numbered tabs above the hands. Pick one with the wheel or a click, then put weapons in
the hands to fill it; the same weapon can be in several. While playing, the wheel flips through the ones that are not empty.

Two-handed weapons wear out as they are used and break for good at zero. The bar on the weapon, in the HUD and the
inventory, runs from green to red. Hold the weapon and craft a repair (1 chitin, 1 circuit) to restore 60%.

## How a round works

- A world is 90 to 115 rooms in rings around the core. The core and the generator are each 12 to 15 rooms from where you
  start, in different directions, with side loops along the way. Rooms are built as you reach them.
- Caverns, fungal, ice and living rooms are climbed over hills and shelves; bases and the rest use ladders.
- The map (M) shows only rooms you have been in, with their doors. Gold doors are untried, other colors are locked, and
  secret doors stay off the map until you break through the dirt that hides them. Survey terminals mark the ring's vault
  and portal, never the security room, the generator or the core.
- Each ring's vault is behind doors that need that ring's keycard, found in its security room.
- Each ring has a vault holding an ability and a portal room whose inward gate needs that ability, so you always go back
  through a portal room to get deeper. Gated caches in earlier rings reward returning later.
- Every portal is a join between two worlds: it leads to one portal in one other player's world, and back.
- Your portals start dead. Starting the generator, in a room of the outer ring, brings them all to life. Each then joins
  a portal of the same ring in another powered world and stays joined until one of the worlds is gone. Until you start
  it nobody can get in, but the door to the core stays locked too.
- The counter at the foot of a portal shows how often it has been used: if yours moved and it was not you, someone came through.
- Dying ends the run: you restart with a sidearm in a brand new world, with no abilities or map. What you carried drops
  where you fell, and killing a player also pays out their bounty. Your old world lasts until any visitors leave it.
- The Ledger only wakes for the world's owner. Break its three banks to open the shutter over the core.

## Things that interact

| Cause | Effect |
| --- | --- |
| Freeze ray | Freezes bodies (twice as fast when wet), turns water to ice and lava to obsidian, puts out fire |
| Blade or blast on something frozen | SHATTER: 2.5x damage and the ice breaks |
| Flame on something frozen | THERMAL SHOCK: 3x damage |
| Flamethrower, laser | COOK-OFF: bombs, mines and grenades go up as fireballs |
| Any fire on a grenade | Burning ground, napalm, flames or a burning body set it off instantly |
| Swap gun | Trade places with a rival, a beast, a crate, or a live grenade, which becomes yours |
| Ricochet | +20% damage per bounce, leans toward targets it can see; +50% and faster off an energy wall |
| Energy wall | Blocks shots and people for 7 seconds, burns what touches it, reflects lasers, doubles lightning run through it |
| Mines | Stick to anything, go off near anyone but you. Shots, fire, lightning or F set them off too |
| Lightning, volt jellies | Electrify whole pools and nearby metal, harder on wet targets, OVERCHARGE bombs, mines and grenades |
| Laser | Heats up over time, melts ice, lights moss, boils water, reflects off crystal and stalkers |
| Napalm, fire | Spreads over moss, melts ice, turns explosions into fireballs, put out by water |
| Explosions | Dig rock, chain bombs, crack fluid tanks |
| Melee | Deflects shots and missiles, bats your own bombs |
| Seekers | Go for the hottest target, so set it on fire first |
| Cutting living walls | They heal after a while, and phages come for whoever did it |
| Popping a bladder | Launches everything near it |
| Water on lava, frost | Makes obsidian; frost also turns water to ice |

## Layout

- `sim/` Zig rules: tiles, movement, fluids and fire, inventory, weapons, creatures and the boss. `core/Core.csproj` builds
  it into a native library that `core/Native/` calls. A recorded movement hash is checked from both languages, so if
  movement is changed on purpose, update it in `sim/src/golden_test.zig` and `tests/core/SimLibTest.cs`
- `server/` Zig server that imports `sim/` directly and decides everything that happens in a room. Early: every room is the
  same arena, since world generation is still C# only, and the game client cannot connect to it yet.
  `./dev zig-server [address:port]` runs it, `zig build bench` measures it
- `core/` plain C# with no Godot reference: world generation, simulation, protocol, server, client prediction, art baking
- `src/` Godot side: ENet transport, input, rendering, UI
- `tests/core/` rules and networking over a simulated lossy link; `tests/engine/` real server and clients over ENet,
  played with emulated key and mouse events through gdUnit4

Art is geometry baked to pixels on first use (`core/Art/Voxel.cs`); every sprite is a method in `core/Art/Models.cs`.
Weapon numbers and creature stats are tables in `core/Sim/Defs.cs`.

The game still runs the C# rooms in `core/Sim`, so until its server is replaced the room rules exist twice. Change both:
`tests/core/RoomParityTest.cs` plays them side by side and fails on the first bit that differs, naming the tick and field.
