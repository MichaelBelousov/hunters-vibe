# Notes for agents

## The game is mysterious to the player

Do not explain things to the player. They find out how the world works by playing in it. This holds for every text the player
can see: prompts, notices, item descriptions, HUD, map, menus.

- No exposition. Say what something is or what just happened, never what it means, how it works or what to do about it.
  "LOCKDOWN", not "LOCKDOWN: DESTROY 4 SECURITY TERMINALS".
- Do not give away recipes, assembly, combinations of weapons, weaknesses, what creatures eat, where to go, or how many of
  something are left or needed.
- Names are fine: players need words for what is around them. Name a creature once it is there to be seen, as on the health bar
  of the unoxcyte, but do not announce or introduce it. The radar shows a blip without saying whose.
- Show it instead. If the player needs a hint, give it through light, motion, sound or the room itself: security terminals
  rise out of the floor and glow red.
- When in doubt, leave the text out.

The exception is what a scanner writes in the logs: the entry of a creature may hint at how best to fight it. Hint at it with an
observation ("Cools badly."), without damage types, numbers or advice.

What may be explained: controls and key bindings, how to use what you are holding, the state of the player's own gear (ammo,
wear, "NO ROOM IN YOUR PACK"), and connection errors.

Debug tools are exempt. So are `README.md` and `GAMEPLAY.md`, which are for developers: document mechanics there in full. When
you add a mechanic, tell the user which player-facing text you left out or kept.
