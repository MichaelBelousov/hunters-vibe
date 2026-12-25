# Gameplay reference

Exact weapon numbers live in `sim/src/defs.zig`; if this file disagrees, the code wins.

## Biomes

Any biome can appear in any ring, and you can start in any of them. Bases and living tunnels come in patches; the others are
mixed room by room. Security, vault, generator and core rooms are always bases. Portal halls keep a metal floor but take
on the look of their biome.

| Biome | Share of rooms | Terrain and hazards | Creatures, most common first | Main plant |
| --- | --- | --- | --- | --- |
| Base | 20% | Unbreakable conductive hull, ladders, glass tanks of water or lava, most lamps and crates | Sentry, skitter, stalker (more in deeper rings) | Shard bloom |
| Cavern | 18% | Rock and dirt hills, some crystal, dry or flooded pits | Skitter, burrower, mosshorn, bulwark | Glow cap |
| Living | 16% | Veined flesh tunnels, small pools. Cut walls heal after 10 to 16 seconds and anger phages | Phage, burrower, skitter | Bladder |
| Fungal | 14% | Most surfaces covered in flammable moss, small pools | Mosshorn, skitter, volt jelly, burrower | Glow cap |
| Ice | 12% | Slippery, meltable ice, the most crystal, water pits | Rimewing, stalker, bulwark, mosshorn | Frost lily |
| Flooded | 11% | Deep water, some moss, ladders | Volt jelly, skitter, bulwark | Glow cap |
| Magma | 9% | Lava pits and pools, obsidian, ladders | Emberback, burrower, stalker | Fire bulb |

Shoal eels appear in any room with enough deep water. Cavern, fungal, ice and living rooms are climbed mostly by hills.

### Plants

Destroying a plant triggers its effect and drops an ingredient. About a quarter of plants are a random kind.

| Plant | Effect |
| --- | --- |
| Glow cap | Heals players close by for 6 |
| Fire bulb | Fiery explosion |
| Frost lily | Cold burst: chills, freezes water, puts out fire |
| Shard bloom | Sprays shards upward |
| Bladder | Launches everything nearby |

## Effects

### On bodies

| Effect | Cause | What it does |
| --- | --- | --- |
| Burning | Fire, lava, napalm, flames, a focused laser | 7 damage per second for a few seconds. Water puts it out. Seekers prefer burning targets |
| Wet | Touching water, lasts 3 seconds after | Shock x1.6, fire x0.3, freezes twice as fast |
| Chilled | Cold damage | Builds up to frozen, fades over time. Elites and bulwarks build up half as fast |
| Frozen | Full chill | Cannot act: 1.3 seconds for players, 3 for creatures. Cannot be frozen again for 2.5 seconds after |
| Stunned | Being swapped, nunchuks (creatures), lightning (sentries), a bulwark hitting a wall | Cannot act for a moment |
| Out of breath | 12 seconds with your head under water | 14 damage per second until you surface. Refills in about a second |

Health comes back at 1 per second once you have gone 5 seconds without losing any.

Lava also deals 45 damage per second. The thermal shell makes you immune to all fire and lava damage. Dashing avoids all
damage. Your own explosions deal 35% to you.

### Combos

The first six show their name on screen.

| Combo | How | Result |
| --- | --- | --- |
| Shatter | Blade or blast on a frozen target | x2.5 damage, breaks the ice |
| Thermal shock | Fire on a frozen target | x3 damage, breaks the ice |
| Cook-off | Flames or laser on a bomb, mine or grenade; any fire on a grenade | Explodes as a larger fireball |
| Overcharge | Lightning on a bomb, mine or grenade | 40% wider, 30% stronger, and arcs to nearby targets |
| Carom | A disc hits after 3 or more bounces | +20% damage per bounce, +50% off an energy wall, up to 10 bounces |
| Live wall | Lightning into an energy wall | Double damage to anyone touching it |
| Swap | Swap gun on a rival, creature, crate or explosive | You trade places. Swapped explosives become yours |
| Deflect | Melee swing at a shot | Sends it back 50% stronger |

### On the world

| Cause | Result |
| --- | --- |
| Fire | Spreads over moss and burns it away, melts ice, makes explosions 30% wider. Water puts it out |
| Cold | Water becomes ice, lava becomes obsidian |
| Water on lava | Obsidian |
| Lightning | Runs through whole pools, hull, metal platforms and energy walls |
| Laser | Reflects off crystal, energy walls and stalkers. Melts ice, lights moss, boils water |
| Explosions | Dig through soft ground, set off other explosives, crack tanks |

## Weapons

Almost every weapon has a small one-handed and a large two-handed version. Large ones are stronger and reload less often,
but wear out. A repair restores 60%. Each upgrade adds 25% damage, up to three times.

Numbers are small / large. Uses are how many shots (or seconds of beam) a new large weapon lasts.

| One hand | Two hands | Type | Damage | Shots per second | Magazine | Reload (s) | Uses |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Sidearm | - | Kinetic | 10 | 5 | 12 | 0.9 | - |
| SMG | Machine gun | Kinetic | 6 / 8 | 12 / 13 | 22 / 40 | 1.8 / 1.6 | 700 |
| Sawn-off | Shotgun | Kinetic | 5x9 / 7x10 | 2 / 1.5 | 2 / 5 | 2.0 / 1.7 | 120 |
| Hand cannon | Sniper | Kinetic | 42 / 90 | 2.2 / - | 2 / 1 | 2.6 / 2.2 | 70 |
| Ricochet | Disc cannon | Kinetic | 11 / 3x13 | 3.3 / 2.4 | 9 / 14 | 1.4 / 1.2 | 150 |
| Energy saber | Energy halberd | Blade | 24 / 44 | 2.8 / 1.6 | - | - | 200 |
| Arc nunchuks | - | Shock | 9 | up to 9 | - | - | - |
| Shock pistol | Lightning gun | Shock | 12 / 17 | 3.1 / 4.2 | 7 / 14 | 1.7 / 1.4 | 300 |
| Laser pistol | Laser | Energy | 11 / 19 per s | beam | heat | - | 80 s |
| Frost pistol | Freeze ray | Cold | 6 / 9 per s | beam | heat | - | 80 s |
| Hand torch | Flamethrower | Fire | 3 / 4 | 17 / 20 | 34 / 70 | 2.4 / 2.1 | 1100 |
| Flare pistol | Napalm launcher | Fire | 9 / 14 | 1.4 | 1 / 3 | 2.3 / 2.0 | 70 |
| Micro seekers | Seekers | Blast | 24 / 40 | 2.2 / 2.5 | 2 / 4 | 2.8 / 2.4 | 80 |
| Grenade pistol | Grenade lobber | Blast | 42 / 58 | 1.7 / 1.8 | 2 / 4 | 2.5 / 2.1 | 90 |
| Remote bombs | Bomb launcher | Blast | 70 / 92 | 2.9 / 2.5 | 4 / 7 | 2.6 / 2.0 | 100 |
| Mine layer | Mine launcher | Blast | 62 / 3x66 | 2.2 / 1.4 | 3 / 5 | 2.6 / 2.0 | 60 |
| Swap gun | Swap cannon | Energy | 8 / 24 | 1.4 / 1.7 | 3 / 6 | 2.2 / 1.6 | 110 |
| Wall projector | Rampart | Energy | 4 on touch | 2 / 1.7 | 2 / 4 | 4.0 / 2.8 | 60 |

### How they behave

- **Sidearm:** always yours. Cannot be dropped or lost.
- **Shotguns:** recoil pushes you back, more so with the large one.
- **Hand cannon, sniper:** pierce targets and thin cover. Right click scopes the sniper.
- **Ricochet, disc cannon:** discs bounce and lean toward targets they can see.
- **Saber, halberd, nunchuks:** deflect shots and bat your own explosives. Right click lunges with the halberd. Nunchuks
  speed up as you keep swinging, and shock everyone but you through water or metal they touch.
- **Shock pistol, lightning gun:** lock onto what you aim near and chain to 2 / 4 targets. Fired
  into water or metal that you touch, they shock you for half.
- **Lasers:** up to 4x damage while held on one target. Overheat after about 1.4 / 3 seconds.
- **Frost pistol, freeze ray:** chill the target and put out fire along the beam. Overheat like the lasers.
- **Hand torch, flamethrower:** short range, set ground and bodies alight. Useless under water.
- **Flare pistol, napalm launcher:** splash fire over an area. Right click makes the napalm launcher burst in mid-air.
- **Seekers:** home in on targets, burning ones first.
- **Grenades:** bounce, then explode half a second after first touching the ground.
- **Bombs:** stick where they land. Tap to throw, hold or press F to detonate.
- **Mines:** stick anywhere and explode when anyone but you comes near, or on F. Up to 5 / 10 at once.
- **Swap gun, swap cannon:** the cannon shoots further and leaves the target stunned for a second.
- **Walls:** 7 / 12 tiles tall, last 7 / 11 seconds, block shots and people, and hurt anyone but you on touch.
