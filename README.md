# Bounty Hunters

2D pixel sci-fi metroidvania roguelike, multiplayer over direct IP. Every player opens their own world. The first to
reach the center of their own map and shut down the giant computer there (the Ledger) wins the round.

## Running

Needs Zig 0.17 on the path and the .NET build of Godot 4.4.1. The distro `godot` package has no C# support, so `./dev` uses the copy in
`tools/godot/` (gitignored), or whatever `GODOT_BIN` points at.

    ./dev run                      # main menu: host or join
    ./dev run --host               # host and play straight away
    ./dev zig-server               # dedicated server without Godot, Linux only: [address:port] [--seed N] [--cheats] [--players file.db], UDP 27015
    ./dev server --port 27015      # the same server inside headless Godot, for one match
    ./dev join 192.168.1.5:27015 --name MIKE
    ./dev edit                     # open the editor
    ./dev test                     # all suites in parallel
    ./dev load                     # play against the Zig server with up to 2000 simulated players (Linux)
    ./dev crowd                    # traffic of one room where up to 1000 players shoot without pause (Linux)
    ./dev shots                    # render staged screenshots to shots/ (needs xvfb)
    ./dev export                   # Windows and macOS zips in export/
    ./dev smoke                    # check those zips, and run the Windows one in Wine (needs wine, xvfb)

Exporting needs the Godot 4.4.1 .NET export templates. Exports are release builds, so they have no cheat console. The macOS
app is not notarized: after unzipping it, run `xattr -dr com.apple.quarantine "Bounty Hunters.app"` once. There is no web
export, because Godot 4.4 cannot export C# projects to the web and browsers cannot use the game's UDP networking.

## Controls

These are the defaults. Every key can be changed under Settings in the menu (Escape), where each action takes two.

A/D move, Space jump (hold to swim up), S+Space drop through platforms, W/S climb ladders (jump to let go), mouse aims, left/right click fire
the left/right hand. 1 to 5 pick a loadout and the mouse wheel steps through them, E use, H use a medkit, F detonate bombs, Shift dash (once found), Space again in mid-air for a rocket jump or a jetpack (once found), I (or Tab)
inventory and crafting, M map. Jumping while against a wall kicks you away from it, once per wall until you land, so
cliffs have to be climbed by their slopes.

You can hold your breath for 12 seconds. The bar only shows while it is not full and refills in about a second of air.

The menu has tabs for the inventory, logs, settings and exit. The world goes on while it is open, but the camera stands still.

In the inventory: drag to move, R rotates what you are dragging, right click uses or equips, drag outside to drop.

In debug builds (anything started through `./dev`), the backquote key opens a console at the bottom of the screen. `/debug`
toggles lists of every item, weapon, ability and enemy: scroll with the wheel and click to spawn. While it is open, the mouse
also shows what the tile under it is. The server has to be a debug build too.
`/meatballs` brings the unoxcyte to you, in a game you host.
`/opensesame` opens the portal in the room you are in at once, in a game you host. It leads to another player's world, however
new, or if there is none to a new world that nobody owns, which is gone once you leave it.

## Inventory

Every item has a shape and takes up room in one of three grids: two hand slots (two-handed weapons fill both), a
body-shaped grid for worn gear, and the pack of 10 by 7 cells, where up to 5 medkits share a cell. Ingredients, keycards and
their pieces take no room; you carry up to 99 of each ingredient. Armor, equipment and abilities only work while worn.
If something does not fit you cannot pick it up. The starting sidearm and abilities cannot be dropped.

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

There are five loadouts in a row, each a left and a right hand: room for one two-handed weapon or two one-handed ones. The
sidearm starts in the left hand of the first. A new weapon goes to the first loadout with room, or to the pack when all are
full. Drag weapons between loadouts in the inventory, for example to pair one-handed ones. Keys 1 to 5 pick any loadout,
the wheel skips empty ones.

All weapons but the sidearm and the scanner wear out as they are used and break for good at zero, large ones later. The bar on the weapon, in the HUD and the
inventory, runs from green to red. Hold the weapon and craft a repair (1 chitin, 1 circuit) to restore 60%.

## How a round works

- A world is 90 to 115 rooms in rings around the core. The core and the generator are each 12 to 15 rooms from where you
  start, in different directions, with side loops along the way. Rooms are built as you reach them.
- Caverns, fungal, ice and unox ship vein rooms are climbed over hills and shelves; bases and the rest use ladders.
- The map (M) shows only rooms you have been in, with their doors. Gold doors are untried, other colors are locked, and
  secret doors stay off the map until you break through the dirt that hides them. Survey terminals mark the ring's vault,
  its gate room and a keycard piece you still need, never the generator or the core.
- Doors only ever need keycards, and the core door also power. Each ring has one keycard in three pieces: one in its security
  room and two in ordinary rooms you can reach without it. The third piece you pick up makes the card.
- Some pieces lie on a cliff that only a dash, a rocket jump or a jetpack gets you up. One of those is always to be found
  without that ring's card.
- A ring's keycard opens its vault and the way inward from its gate room, which in the outer ring is where you start.
  Locked caches in earlier rings reward returning later.
- Abilities and weapons are spread evenly over the rooms. Abilities open no doors. See `GAMEPLAY.md` for what they do.
- About 16 small rooms have a portal, the first of them 3 doors from the start. Portals are dead until someone switches them
  on. After 6 seconds such a portal opens to the world of another player, about 5 doors from them, and joins the two worlds
  both ways for as long as both exist.
- Whoever opens a portal gets a tracker for the rest of that life. In the world of another player it shows where they are.
- The HUD counts the hunters in your world: players who came from another. A portal glows like embers for 2.5 minutes after
  someone went through, and counts at its foot how often that happened.
- Nobody new gets into a world during its first minute.
- The generator, in a room of the outer ring, powers the door to the core.
- Dying ends the run: you restart with a sidearm in a brand new world, with no abilities or map. What you carried drops
  where you fell, and killing a player also pays out their bounty. Your old world lasts until any visitors leave it.
- One unoxcyte hunts you in each world, starting from an unox ship vein. A radar in hand shows it on the map.
- Some base rooms lock down until you destroy their security terminals.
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
| Cutting vein walls | They heal after a while, and phages come for whoever did it |
| Dropping food | Creatures that eat it stop fighting for 45 seconds, unless someone hurts them |
| Hungry predators | In a few rooms, hunt other creatures and rest after a kill. Rivals fight their own kind |
| Power jump | Its shockwave hits everything around your feet and shatters what is frozen |
| Popping a bladder | Launches everything near it |
| Water on lava, frost | Makes obsidian; frost also turns water to ice |

## Player records

The PLAYERS tab of the menu (P) lists everyone in the game with their kills and deaths.

Servers keep the kills and deaths of every player, over all their lives, in an SQLite file: `players.db` in the folder the
dedicated server runs in, or in the game's user folder when hosting from the game. A kill is another player killed, a death is
any death. Players are told apart by a secret that the game makes on first start (`player.id` in the user folder). Each server
only gets a hash of it, different for each server. Look at the records with

    sqlite3 players.db "SELECT name, kills, deaths FROM players ORDER BY kills DESC"

## Layout

- `sim/` Zig rules: world generation, tiles, movement, fluids and fire, inventory, weapons, creatures and the boss. Recorded
  hashes of movement, of a riot and of whole worlds fail when any of that changes. If it was on purpose, update them; the one
  for movement is in both `sim/src/golden_test.zig` and `tests/core/SimLibTest.cs`
- `server/` Zig server: worlds, portals, rounds and the network protocol, which `server/src/protocol.zig` describes. It runs
  on its own, on io_uring (`server/src/Udp.zig`), or on any system inside the game for whoever hosts. `zig build bench` measures the cost of a tick, also with crowded rooms
- `server/test/load/` plays against the real server over real sockets with more and more players, each in their own
  world, and fails if it falls behind: `./dev load --players 500,4000 --seconds 10`, or `--connect address:port` for one
  that is already running
- `server/test/load/crowd.zig` runs the real rules for one crowded room, and measures the traffic of a trial format
  (`Swarm.zig`) that the game does not use yet: `./dev crowd --players 500 --weapons smg,sidearm --hz 10 --max-shots 200`.
  With `--replay yes --loss 2` it also checks how well a client that loses 2% of packets works out hits, health and deaths
- `core/` plain C# with no Godot reference: client state, client half of the protocol, art baking. `core/Core.csproj`
  builds `server/` into the native library that `core/Native/` and `core/Net/LocalServer.cs` call
- `src/` Godot side: input, rendering, UI
- `tests/core/` the client against the real server over a simulated lossy link; `tests/engine/` the whole game over UDP,
  played with emulated key and mouse events through gdUnit4. Rules and server have their own tests in `sim/` and `server/`

Sounds are in `sounds/`, and `src/Sounds.cs` works out when to play them from what the client sees. The volume is in the main
menu and under Settings in the game menu. Every sound and its license is listed in `ATTRIBUTION.md`; a test fails if one is missing there.

Art is geometry baked to pixels on first use (`core/Art/Voxel.cs`); every sprite is a method in `core/Art/Models.cs`.
Weapon numbers and creature stats are tables in `sim/src/defs.zig`. `core/Sim/Defs.cs` only adds names and descriptions.
Rules are never written in C#: when the interface needs one, export it from `server/src/c_api.zig`.

A dedicated server takes any number of players up to 4096, 16 to a match. The server decides everything: clients send
only their keys and aim, and inventory requests.
