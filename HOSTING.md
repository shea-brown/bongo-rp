# Hosting a Bongo RP server

What it takes to run your own server once the game opens in your editor (the README's "Running it yourself" gets
you that far).

## 1. Publish your own copy

Players' clients download the game from sbox.game, and a server can only run a package that's been published. So
the first step is publishing your copy under your own name:

1. In `game/sandbox.sbproj`, set `Org` to your sbox.game organisation and `Ident` to your game's name.
2. Delete the `"WorkshopId"` line under `Metadata`. That number is the original game's Steam Workshop item, and the
   upload fails if it points at an item you don't own. The publish wizard makes you a new one.
3. Publish from the editor with its publish wizard. Unlisted is fine for a private server.

Each publish needs a server restart afterwards. Clients always fetch the newest revision and the server keeps the
one it started with, so until you restart, every join fails with "its version of ... is different from yours".

## 2. Start the dedicated server

The dedicated server is a free Steam app, 1892930. Install it with SteamCMD
(`+login anonymous +app_update 1892930 +quit`), then start it with your package and the map:

```
sbox-server +game yourorg.yourgame emrald.rockford +hostname "My RP server"
```

Players join through Steam's relay, so you don't need to forward any ports. In the s&box console, `connect <id>`
joins a server by its Steam ID, which the server logs at start (`Server started! (SteamID: ...)`). That ID changes
on every restart unless the server has a game server login token. Get one at
https://steamcommunity.com/dev/managegameservers, add `+net_game_server_token <token>` to the command line, and keep
the token out of git.

On Linux:

- Install `libfontconfig1`; the bundled SkiaSharp needs it.
- Link `~/.steam/sdk64/steamclient.so` to SteamCMD's `linux64/steamclient.so`.
- The server only reads console commands when its output goes to a terminal, so run it inside `tmux` or `screen`
  rather than piping it to a log.
- About 460 "missing model" errors from Sandbox's spawn lists show up on every start. They're harmless.

## 3. Make yourself an owner

Nobody is staff on a fresh server. Admin is [Superuser](https://github.com/zeljkovranjes/sbox-superuser), and it
grants nothing until it has an owner. Either:

- type `superuser_owner_add <your SteamID64>` into the dedicated server's own console (not the in-game console), or
- before starting, create `superuser/owners.json` in the server's data folder:

  ```json
  {"schemaVersion":1,"owners":["76561198000000000"]}
  ```

  with your SteamID64 in place of the example, then restart.

Owners can hand out ranks from the admin menu (P) or with `/admin help` in chat. Superuser owners and anyone at
level 50 or above count as staff (change the level with `bongo.staff.level`). Everyone else plays as a visitor,
with a cut-down spawn menu, toolgun and context menu. `superuser_status` on the server
console shows whether Superuser is ready.

To test admin features in the editor's play mode, Superuser reads a separate file instead:
`superuser/editor-owners.json` in the editor's data folder for the project, in the same format.

## The data folder

Everything the server saves lives in its data folder, `<server install>/data/<org>/<ident>/` (for the editor,
`<s&box install>/data/<org>/<ident>/`). Rename the package and you get a fresh folder, so copy the old one across if
you want to keep players' progress.

Apart from the owners file, the game writes all of these itself, and the optional ones only exist once you or
your staff change a default:

| File | What it is |
|---|---|
| `superuser/owners.json` | Superuser's owners. The one file you write by hand (see above). Superuser keeps its ranks, bans and audit log in `superuser/store/`. |
| `bongo/rp/players/<steamid>.json` | Each player's money, bank, inventory, phone number and the rest, with a `.bak.json` copy. |
| `bongo/rp/city.json` | The city treasury. |
| `bongo/rp/phone_numbers.json` | Every phone number handed out, so numbers stay unique. |
| `bongo/keypad-secret.txt` | A random key that seals keypad codes. Made on first use. If you delete it, every keypad code stops working. |
| `bongo/media/stations.json` | Optional. Replaces the built-in radio stations (below). |
| `bongo/media/ambient-radios.json` | Optional. Moves, adds or hides the background radios in shops. Written by `/ambientradio add` and `remove`. |
| `bongo/rp/turf-points.json` | Optional. Moves, adds or hides the gang turf points. Written by `/turf add` and `remove`. |

Back up `bongo/rp/` and `superuser/` regularly.

## Radio stations

Radios, car radios and the background radios in shops play five internet stations out of the box (SomaFM Groove
Salad, Secret Agent and Lush, REYFM Lofi, Smooth Chill; they're credited in CREDITS.md). Nothing is bundled; the
music streams live from each station.

For your own list, write `bongo/media/stations.json` in the data folder:

```json
[
  { "Title": "SomaFM Groove Salad", "Genre": "Chill", "Url": "https://ice4.somafm.com/groovesalad-128-mp3" },
  { "Title": "My station", "Genre": "Jazz", "Url": "https://example.com/stream.mp3" }
]
```

It replaces the built-in list, and an empty list (`[]`) turns the presets off. Run `/mediatest reload` in chat as
an admin, or restart. s&box plays MP3, Opus and FLAC streams. It won't play HLS (`.m3u8`), AAC, or playlist files
(`.pls`, `.m3u`; open one and use the stream link inside). Players can still paste their own links unless you set
`bongo.media.allow_links 0`.

## Other maps

The game is built around Rockford (`emrald.rockford`), and the map-specific parts are set up for it alone. On
another map the roleplay still runs and every door the map has can be bought, but there are no turf points, shop
radios, jail cells, police-only doors, elevators or motor pools until you add them. `/turf add` and
`/ambientradio add` work on any map. The rest comes from a `.rpdoors` file per map (see
`game/Assets/bongo/rp/doors/rockford.rpdoors`), which you make in the editor and publish with the game.

## Settings

Most gameplay settings are `bongo.*` console variables: prices, limits, timers, the media rules. Set them in the
server console. To see them all with what each one does, search the code for `ConVar( "bongo.`.
