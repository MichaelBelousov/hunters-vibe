# Bounty Hunters

2D pixel sci-fi metroidvania roguelike, multiplayer over direct IP. Every player opens their own world. The first to
reach the center of their own map and shut down the giant computer there (the Ledger) wins the round.

## Running

Needs the .NET build of Godot 4.4.1. The distro `godot` package has no C# support, so `./dev` uses the copy in
`tools/godot/` (gitignored), or whatever `GODOT_BIN` points at.

    ./dev run                      # main menu: host or join
    ./dev run --host               # host and play straight away
    ./dev server --port 27015      # dedicated headless server (UDP)
    ./dev join 192.168.1.5:27015 --name MIKE
    ./dev edit                     # open the editor
    ./dev test                     # all suites in parallel
    ./dev shots                    # render staged screenshots to shots/ (needs xvfb)

## Controls

A/D move, Space jump (also off walls, hold to swim up), S+Space drop through platforms, mouse aims, left/right click fire
the left/right hand. 1/2 cycle each hand, E use, F detonate bombs, Shift dash (once found), Tab gear and crafting, M map.

## How a round works

- The map is a set of rings around the core. Rooms are generated as you reach them.
- Each ring has a vault holding an ability and a portal room whose inward gate needs that ability, so you always go back
  through a portal room to get deeper. Gated caches in earlier rings reward returning later.
- Portals link the portal rooms you have found and other players' worlds. The counter above one shows how often it has
  been used: if yours moved and it was not you, someone is in your world.
- Dying ends the run: you restart with a sidearm in a brand new world, with no abilities or map. What you carried drops
  where you fell, and killing a player also pays out their bounty. Your old world lasts until any visitors leave it.
- The Ledger only wakes for the world's owner. Break its three banks to open the shutter over the core.

## Things that interact

| Cause | Effect |
| --- | --- |
| Lightning, volt jellies | Electrify whole pools and nearby metal, harder on wet targets, overcharge bombs |
| Laser | Heats up over time, melts ice, lights moss, boils water, reflects off crystal and stalkers |
| Napalm, fire | Spreads over moss, melts ice, turns explosions into fireballs, put out by water |
| Explosions | Dig rock, chain bombs, crack fluid tanks |
| Melee | Deflects shots and missiles, bats your own bombs |
| Seekers | Go for the hottest target, so set it on fire first |
| Water on lava, frost | Makes obsidian; frost also turns water to ice |

## Layout

- `core/` plain C# with no Godot reference: world generation, simulation, protocol, server, client prediction, art baking
- `src/` Godot side: ENet transport, input, rendering, UI
- `tests/core/` rules and networking over a simulated lossy link; `tests/engine/` real server and clients over ENet,
  played with emulated key and mouse events through gdUnit4

Art is geometry baked to pixels on first use (`core/Art/Voxel.cs`); every sprite is a method in `core/Art/Models.cs`.
Weapon numbers and creature stats are tables in `core/Sim/Defs.cs`.
