# Gameplay reference

Exact weapon numbers live in `sim/src/defs.zig`; if this file disagrees, the code wins.

## Biomes

Any biome can appear in any ring, and you can start in any of them. Bases and unox ship veins come in patches; the others
run from hot to cold across the world (magma, cavern, fungal, flooded, ice), so neighbours usually go together. No door joins
magma to a flooded or ice room. Security, vault, generator and core rooms are always bases. Gate and portal rooms keep a metal
floor but take on the look of their biome.

| Biome | Share of rooms | Terrain and hazards | Creatures, most common first | Main plant |
| --- | --- | --- | --- | --- |
| Base | 23% | Unbreakable conductive hull, ladders, glass tanks of water or lava, most lamps and crates | Sentry, skitter, stalker (more in deeper rings) | Shard bloom |
| Cavern | 18% | Rock and dirt hills, some crystal, dry or flooded pits | Skitter, burrower, mosshorn, shardback, bulwark | Glow cap |
| Unox ship vein | 14% | Veined flesh tunnels, small pools. Cut walls heal after 10 to 16 seconds and anger phages | Phage, burrower, skitter | Bladder |
| Fungal | 15% | Most surfaces covered in flammable moss, small pools | Mosshorn, skitter, volt jelly, burrower | Glow cap |
| Ice | 10% | Slippery, meltable ice, the most crystal, water pits | Rimewing, shardback, stalker, bulwark, mosshorn | Frost lily |
| Flooded | 11% | Deep water, some moss, ladders | Volt jelly, skitter, bulwark | Glow cap |
| Magma | 9% | Lava pits and pools, obsidian, ladders | Emberback, burrower, stalker | Fire bulb |

Shoal eels appear in any room with enough deep water. Cavern, fungal, ice and unox ship vein rooms are climbed
mostly by hills. Corridors vary from 4 to 10 tiles high, and some rooms outside bases and veins have a pinch only 3 tiles high.

Around a door to another biome, the walls are partly made of what lies behind it. Bottom doors are dry unless they join two
flooded rooms, and side doors unless both rooms have water on the floor. Lava never stands in a door.

### Dead ends and cliffs

Every way of more than 13 tiles that leads nowhere has something at its end: whatever ability, weapon, module or crate the room
holds, and past that a crate, a medkit, a module, a creature with a crate, or a nook hidden behind dirt in the wall.

At least one keycard piece in nearly every ring lies on top of an overhanging cliff, with a lamp. A leap cliff is 10 tiles high,
which takes a phase dash, a rocket jump or a jetpack. A flight cliff is 19 tiles high, which takes a jetpack, or a dash and a
rocket jump together. The outer ring has one, the others up to two. What it takes can always be found without that ring's
card. Players with explosives or energy walls may find other ways up.

### Lockdowns

About a third of the ordinary base rooms that have space for it are rigged. Once you are well
inside, blast doors shut every exit and 2 to 4 security terminals rise out of the floor in opposite corners. Destroy them all
to open the doors. It happens once per room.

### Creatures

| Creature | Players | Attacks other creatures | Eats |
| --- | --- | --- | --- |
| Skitter | Attacks on sight | Phages, and badly wounded skitters | Biomass, chitin |
| Bulwark | Fights back | Any bulwark that comes close | Biomass |
| Volt jelly | Fights back | - | Circuits |
| Burrower | Hunts | Skitters, mosshorns | Biomass, chitin |
| Emberback | Fights back | - | Volatiles |
| Rimewing | Attacks on sight | Skitters, mosshorns | Biomass, crystal |
| Stalker | Hunts | Skitters, mosshorns, emberbacks, burrowers, any stalker that comes close | Biomass |
| Sentry | Hunts | Everything but sentries | Nothing |
| Mosshorn | Fights back, as a herd | - | Biomass |
| Shoal eel | Attacks on sight in water | Skitters and mosshorns in water | Biomass, chitin |
| Phage | Attacks whoever cuts the walls | Skitters, burrowers | Biomass |
| Shardback | Attacks on sight | - | Crystal |

- Any creature fights back against whatever hurts it, creatures included.
- Creatures that would attack each other rarely share a room: only about 1 in 14 rooms has such a mix.
- Hunger is just as rare, and a property of the room. Only in a hungry room do predators go for other creatures, from 5 to 40
  seconds after you first see them. A kill keeps them full for 20 seconds, during which they leave you alone too. Sentries
  and rivals need no hunger.
- Feeding: drop an ingredient near a creature that eats it (dragging a stack out drops up to 5). It comes over, eats one, heals a little and stays peaceful for 45
  seconds, shown by a green heart. Hurting it ends that. Loot that nobody dropped on purpose does not count.
- Hunters find you anywhere in a room, 3 seconds after you enter, around walls and up ladders. Up to two that are close behind
  follow you through a door. Only sentries follow through a door in the ceiling. If you turn back or move on
  before they arrive, they stay in their own room. Once nobody is left in the room they followed you to, they go home.

- Shardback: a caterpillar that crawls over the ground and up walls of up to 9 tiles. Within 140 pixels its crystals light up
  for 0.7 seconds and then fly off its back in six arcs, 11 damage each. For the next 4 seconds it is bare, crawls away, does
  not hurt to touch and takes 60% more damage. Bullets do less to it and lasers much less, explosions more.

### Boss: unoxcyte

Nicknamed "meatballs", but the player only ever sees "unoxcyte". A corridor-sized blob of living tissue, one per world, that
starts in an unox ship vein (every world has one). Not to be confused with the Ledger, which guards the core.

- **Body:** 1600 health and slow, about half your running speed. It lies on the floor and squeezes flatter or taller to fit.
  Fire and blades hurt it more, bullets less, and it cannot be swapped.
- **Crawl:** in unox ship veins it can also crawl up, down and across the back wall, at three quarters of its speed. It swaps
  between floor and wall every 30 to 120 seconds, or at once if the floor does not lead to you.
- **Hunt:** it follows you around the room and through doors. Outside the veins it goes no further than the first room, and
  turns back after about 12 seconds. Keycard doors and 3-tile pinches stop it. The blast
  doors of a lockdown do not: it oozes past them.
- **Suck:** within 10 pixels a toothless mouth forms on the side facing you, then pulls you in from up to 18 pixels away.
- **Grip:** once it has you, you cannot move and lose 5 health every half second. About 10 attacks or 150 damage make it let
  go. Freezing it works too.
- **Afterwards:** it keeps its wounds between rooms. Killing it drops food, two modules, two medkits and a weapon, and it stays
  dead in that world.

### Plants

Destroying a plant triggers its effect and drops an ingredient. About a quarter of plants are a random kind.

| Plant | Effect |
| --- | --- |
| Glow cap | Heals players close by for 6 |
| Fire bulb | Fiery explosion |
| Frost lily | Cold burst: chills, freezes water, puts out fire |
| Shard bloom | Sprays shards upward |
| Bladder | Launches everything nearby |

## Portals and hunting

| Portal | Looks | Means |
| --- | --- | --- |
| Off | Dark, no number | Nobody switched it on |
| Searching | Violet static and flicker | Opens after 6 seconds, or as soon as there is a world to join |
| Open | Violet swirl | Leads to another world |
| Used | Ember swirl, smoke and sparks | Someone went through in the last 2.5 minutes. Still open |
| Spent | Dark with an ember rim | Like used, but the world on the other side is gone. Can be switched on again |

- A portal looks for the world with the fewest hunters in it, then one this world is not joined to yet, then one whose owner is
  at home. It arrives at the free portal closest to 5 doors from the owner, at least 2, from which the hunter can get to them
  without cards they lack. Worlds younger than 60 seconds are left alone.
- Opening a portal gives you a tracker until you die. In another player's world it is a dial under the map that shows the
  direction and distance of the owner, and ticks faster the closer you are. If they are in another world, it leads to the
  portal they left by.
- The prey gets no tracker. They hear an alarm when a hunter arrives, the counter flashes, and the portal they came by glows.
- One room in six has a portal, as far as a ring has enough small ones that can be reached without its card.
- In a simple simulation with 2 to 16 players, everyone spends 20 to 45% of the time hunting or hunted, depending on whether they
  use a third or most of the portals they come across.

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

Lava also deals 45 damage per second. Dashing avoids all damage. Your own explosions deal 35% to you.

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

## Abilities

Worn in the body grid, kept until you die, and never needed to open a door. Finding one again upgrades it, twice at most.
A world has 13 to find, one in each vault and the rest spread as evenly as weapons.

| Ability | Use | Level 1 / 2 / 3 |
| --- | --- | --- |
| Phase dash | Shift. Nothing can hurt you during a dash | 0.55 / 0.42 / 0.3 seconds between dashes |
| Rocket jump | Jump again in mid-air | 1 / 2 / 3 extra jumps |
| Power jump | Every jump, also off walls and in mid-air, sends out a shockwave. Blast damage, at most every 0.3 seconds | 18 / 28 / 38 damage within 42 / 50 / 58 pixels |
| Jetpack | Press jump again in mid-air and hold. Refills when you land. With a rocket jump, those come first | 0.7 / 1.1 / 1.5 seconds of thrust |
| Thermal shell | Immune to fire and lava | Cannot be upgraded |

## Weapons

Almost every weapon has a small one-handed and a large two-handed version. Large ones are stronger and reload less often,
and last longer. All but the sidearm and the scanner wear out. A repair restores 60%. Each upgrade adds 25% damage, up to three times.

Numbers are small / large. Uses are how many shots (or seconds of beam) a new weapon lasts.

| One hand | Two hands | Type | Damage | Shots per second | Magazine | Reload (s) | Uses |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Sidearm | - | Kinetic | 10 | 2.9 | 12 | 0.9 | - |
| SMG | Machine gun | Kinetic | 6 / 8 | 12 / 13 | 22 / 40 | 1.8 / 1.6 | 450 / 700 |
| Sawn-off | Shotgun | Kinetic | 5x9 / 7x10 | 2 / 1.5 | 2 / 5 | 2.0 / 1.7 | 75 / 120 |
| Hand cannon | Sniper | Kinetic | 42 / 90 | 2.2 / - | 2 / 1 | 2.6 / 2.2 | 45 / 70 |
| Ricochet | Disc cannon | Kinetic | 11 / 3x13 | 3.3 / 2.4 | 9 / 14 | 1.4 / 1.2 | 110 / 150 |
| Energy saber | Energy halberd | Blade | 24 / 44 | 2.8 / 1.6 | - | - | 160 / 200 |
| Arc nunchuks | - | Shock | 9 | up to 9 | - | - | 500 |
| Shock pistol | Lightning gun | Shock | 12 / 17 | 3.1 / 4.2 | 7 / 14 | 1.7 / 1.4 | 190 / 300 |
| Laser pistol | Laser | Energy | 11 / 19 per s | beam | heat | - | 50 / 80 s |
| Frost pistol | Freeze ray | Cold | 6 / 9 per s | beam | heat | - | 50 / 80 s |
| Hand torch | Flamethrower | Fire | 3 / 4 | 17 / 20 | 34 / 70 | 2.4 / 2.1 | 700 / 1100 |
| Flare pistol | Napalm launcher | Fire | 9 / 14 | 1.4 | 1 / 3 | 2.3 / 2.0 | 40 / 70 |
| Micro seekers | Seekers | Blast | 24 / 40 | 2.2 / 2.5 | 2 / 4 | 2.8 / 2.4 | 45 / 80 |
| Grenade pistol | Grenade lobber | Blast | 42 / 58 | 1.7 / 1.8 | 2 / 4 | 2.5 / 2.1 | 55 / 90 |
| Remote bombs | Bomb launcher | Blast | 70 / 92 | 2.9 / 2.5 | 4 / 7 | 2.6 / 2.0 | 55 / 100 |
| Mine layer | Mine launcher | Blast | 62 / 3x66 | 2.2 / 1.4 | 3 / 5 | 2.6 / 2.0 | 40 / 60 |
| Swap gun | Swap cannon | Energy | 8 / 24 | 1.4 / 1.7 | 3 / 6 | 2.2 / 1.6 | 60 / 110 |
| Wall projector | Rampart | Energy | 4 on touch | 2 / 1.7 | 2 / 4 | 4.0 / 2.8 | 35 / 60 |
| Radar | - | Tool | - | - | - | - | - |
| Scanner | - | Tool | - | - | - | - | - |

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
- **Radar:** does nothing but show the unoxcyte and other hunters up to two rooms away on the map while you hold it, all as the
  same red blip. Lasts 300 seconds in hand. Every security room has one.
- **Scanner:** hold it on anything that is not terrain, bombs and mines lying about included (creatures come before plants and crates in the way), within 130 pixels and in sight, for 2 seconds, or 0.2 if you
  scanned another of its kind in this life. The name of the
  target and a bar show on the HUD while it runs. Letting go or switching targets starts over, looking away drains it four times as fast as it fills. What you scan for the first time becomes an entry under Logs in the menu, until you die. The
  entries of creatures hint at how to fight them (`core/Net/LogEntry.cs`). The unoxcyte has no name there, only "no match". It harms and angers nothing.
  One lies in the first room of every run.
- **Walls:** 7 / 12 tiles tall, last 7 / 11 seconds, block shots and people, and hurt anyone but you on touch.
