# Bongo RP

An open-source DarkRP-style roleplay gamemode for [s&box](https://sbox.game) (sbox), Facepunch's successor to
Garry's Mod. MIT licensed.

## Why this exists

The biggest DarkRP-style game on s&box right now is closed source. You can play it and host it, but you can't fork
it or see how it works. The open one, [sousou63/DarkRP](https://github.com/sousou63/DarkRP), is MIT and is where
this project started, but it stopped getting updates in May 2026 and its author has said they won't keep it going
forever.

So here's another open one. Bongo RP started as a server for me and my friends: Facepunch's Sandbox with a roleplay
layer on top. Now I'm putting all of it out there.

## No promises

I'm not promising to maintain this. I might keep working on it or I might not, and issues and pull requests might
sit there unanswered. Don't build something that needs me to show up.

It's yours now. Fork it, rename it, strip it for parts, run your own server on it, build your own game out of it.
The licence is MIT; see [Licence](#licence) for the few things in here that aren't mine to give away.

This repository is the original, and I'm happy to look at pull requests. If you build something good on top of it,
send it back; [CONTRIBUTING.md](CONTRIBUTING.md) says what makes one easy to merge.

## What's in it

Players who wander in get the roleplay game with a DarkRP-style spawn menu: props, building blocks, lights and chairs,
and the building tools, under per-player limits (how many, how big, how fast), and they can only touch what's theirs.
Staff get the full Sandbox toolset (physgun, spawn menu, every tool) on the same server.

- Roleplay: 15 jobs (Citizen, Civil Protection, Police Chief, Mayor, Medic, Cook, Gun Dealer, Thief, two gangs,
  Mob Boss, Meth Cook, Weed Grower, Hobo, Terrorist), job votes, money and a bank, ownable doors, shops and trading,
  gangs, city laws, lockdowns and a lottery, 911 calls, arrests and jail, store robberies, money printers, drugs, and
  a downed state that medics can revive you from.
- Cars: a dealer and owned cars, fuel and pumps, locks and passengers, damage with smoke, fire and wrecks,
  headlights, light bars and sirens, burnouts, drifting and tyre marks. There are eleven cars, rigged from Daniel
  Zhabotinsky's CC BY models.
- Inventory and phone: I opens the inventory, and the up arrow brings out the phone.
- Building: prop protection, fading doors, keypads, text screens, and a snap grid with centre lines.
- TVs and radios: put a video or a link on a TV, or tune a radio to an internet station.
- The world reacts: windows break, cars knock over signs and burst hydrants, elevators work, and day turns to night.
- Admin: [Superuser](https://github.com/zeljkovranjes/sbox-superuser) for commands, ranks and an admin menu.

It's built around the [Rockford](https://sbox.game/emrald/rockford) city map. Some of it is still rough; it's a work
in progress that a few friends and I play on.

## Running it yourself

You need s&box from Steam, with the editor.

1. Clone this repository. Superuser, Grass Tool and BIMP are already copied into `game/`, so there's nothing else to
   fetch.
2. Copy Sandbox's compiled assets in. Facepunch ships Sandbox's models and textures compiled only (`*_c` files), and
   this repository doesn't commit them. Without them the editor shows missing textures and the physgun is gone. Copy
   them from your s&box install:

   ```powershell
   robocopy "C:\Program Files (x86)\Steam\steamapps\common\sbox\addons\sandbox" game *_c /S
   ```

   (Change the path if s&box is installed somewhere else. On Linux or macOS,
   `rsync -a --include='*/' --include='*_c' --exclude='*' <sbox>/addons/sandbox/ game/` does the same.)
3. Add `game/sandbox.sbproj` in the s&box launcher, open it in the editor and press Play. For the real thing, switch
   the map to `emrald.rockford`.

To run a server other people can join, change `Org` and `Ident` in `game/sandbox.sbproj` to your own sbox.game
organisation, delete its `WorkshopId` line (it points at my Workshop item, and uploading to someone else's fails)
and publish it from the editor. Players' clients download the game from sbox.game, so nobody can join a game that
was never published. Then start a dedicated server with your package and the map, for example
`+game yourorg.yourgame emrald.rockford`, and make yourself a Superuser owner so you have admin.
[HOSTING.md](HOSTING.md) walks through all of that, plus where the server keeps its data and how to change the radio
stations.

## Where things are

- `game/`: the s&box project.
  - `game/Code/Bongo/`: almost all of our own code. The roleplay layer is in `game/Code/Bongo/RP/`.
  - The rest of `game/Code/` is Facepunch's Sandbox. Where we had to change one of its files, the edit is marked
    with a `// bongo:` comment, so `git grep "// bongo:"` lists them all.
  - `game/Code/ThirdParty/`: copies of Superuser, Grass Tool and BIMP. Don't edit them there; change the library
    itself and copy it in again.
- `DEVELOPING.md`: how the project fits together and the s&box gotchas we ran into. Read it before changing
  anything big, or point your coding assistant at it.
- `tools/`: Blender scripts for rigging cars, and the scripts that synthesise some of the sounds.
- `CREDITS.md`: everything third-party, who made it and its licence.

## Licence

My code is MIT ([LICENSE](LICENSE)). The parts that came from elsewhere keep their own terms:

- Facepunch's Sandbox, the base game, is MIT ([game/LICENSE](game/LICENSE)). Some of Sandbox's sounds come from
  Envato Elements and are licensed to Facepunch only, so you can't reuse them outside Sandbox
  ([game/THIRD_PARTY_NOTICES](game/THIRD_PARTY_NOTICES)). None of them are in this repository; they come from your
  s&box install.
- DarkRP for s&box (sousou63 and contributors), Superuser (Zeljko Vranjes), Grass Tool (K3rhos) and BIMP (Claw256)
  are all MIT.
- The car models are by Daniel Zhabotinsky under CC BY 4.0. You can use them, but you have to credit him.
- Models, sounds and the map loaded from sbox.game at runtime belong to their authors, and most of their pages don't
  state a licence. They aren't stored in this repository; [CREDITS.md](CREDITS.md) lists each one.

Bongo RP isn't made by or affiliated with Facepunch.
