# Contributing to Bongo RP

You don't need permission to build on this. It's MIT: fork it, change it, run your own server, make your own game
out of it.

If you make something you think belongs here, send a pull request. I review them when I can and merge what fits.
There's no schedule and no promise, so a pull request might wait a while.

## Before you start

- Read [DEVELOPING.md](DEVELOPING.md). It covers how the code is laid out, how we test in the editor, and the
  s&box gotchas we already ran into.
- For anything big, open an issue first and say what you have in mind, so neither of us wastes an evening.

## What makes a pull request easy to merge

- It does one thing. Two features are two pull requests.
- New code goes in `game/Code/Bongo/` (or a Superuser module in `game/Code/Superuser/Modules/`).
- Change Sandbox's own files when you need to. Mark each edit with a `// bongo:` comment and add it to the list at
  the end of DEVELOPING.md, because every Facepunch file we edit has to be merged by hand when a new Sandbox build
  comes out. If you can get the same result from a file of our own, that's easier to keep.
- Don't edit the copies under `game/Code/ThirdParty/`. Changes to Superuser, Grass Tool or BIMP belong in their own
  repositories.
- Anything third-party you bring in (a model, sound, cloud package, font, library) is credited in the same pull
  request, in `CREDITS.md` and in `game/Code/Bongo/RP/UI/Credits.cs`, with its author, link and licence. If you
  don't know the licence, say so.
- No compiled assets (`*_c` files) and no editor `.meta` files.
- It compiles. Say in the description what you tested and how (editor play mode on Rockford, a dedicated server,
  with other players).
- It keeps to the player spec: GTX 970-class machines. Heavy effects need a way to scale down or switch off.

## Licence

By sending a pull request you agree that your contribution is released under the same MIT licence as the rest of
the project.
