# Credits

Everything third-party that bongo.game uses or loads, and who to thank for it. The same list shows in game
(the M menu's Credits tab, `game/Code/Bongo/RP/UI/Credits.cs`) and, short, on the Steam Workshop page
(`docs/steam-credits.txt`). **When you add a third-party asset, cloud package, library or service, add it here and
to `Credits.cs` in the same commit** (DEVELOPING.md, Conventions).

"Licence unconfirmed" means nobody has checked the terms yet: the package page gives none, or only the uploader's
claim. sbox.game packages are published for use in s&box games, but their pages mostly carry no licence field
(docs/research-2026-12-03-car-models.md). Check each one before relying on more than that.

Inventory taken 2026-12-14 from the code (`Cloud.Load`, `Cloud.SoundEvent`, `CloudModels`, `CloudPropModel`), the
vendored code under `game/Code/ThirdParty/`, `game/THIRD_PARTY_NOTICES`, `game/Assets/vehicles/saba95/CREDITS.md`,
`game/Assets/bongo/sounds/SOURCES.md` and the default radio stations (`game/Code/Bongo/Media/MediaStations.cs`).

## Base game and libraries

| What | Author | Licence | Used for | Link |
|---|---|---|---|---|
| s&box | Facepunch Studios | s&box platform terms | The engine | https://sbox.game |
| Sandbox | Facepunch Studios | MIT (`game/LICENSE`). Its Envato Elements audio is licensed to Facepunch only and may not be reused outside it (`game/THIRD_PARTY_NOTICES`) | The base game this is a fork of: building, tools, weapons, cars, UI, and its stock models, sounds and fonts | https://sbox.game/facepunch/sandbox |
| DarkRP for s&box | sousou63 and the DarkRP contributors | MIT (`game/THIRD_PARTY_NOTICES`) | The roleplay layer's design and logic (rewritten), the money stack and money printer models and materials, the printer sound (`game/Assets/bongo/rp/`) | https://github.com/sousou63/DarkRP |
| Superuser | Zeljko Vranjes | MIT (`game/Code/ThirdParty/Superuser/LICENSE`) | Admin commands, ranks, admin menu. Vendored from our fork `shea-brown/sbox-superuser` | https://github.com/zeljkovranjes/sbox-superuser |
| sbox-imgui (inside Superuser) | ducc and chrisspieler, forked by Zeljko Vranjes; after Dear ImGui by Omar Cornut and contributors | MIT (`.../Engine/Vendor/ImGui/LICENSE`, copyright 2024 ducc) | Superuser's admin menu widgets | https://github.com/zeljkovranjes/sbox-imgui |
| Grass Tool | K3rhos ("Red Snail" on sbox.game) | MIT (`game/Code/ThirdParty/GrassTool/LICENSE.md`) | Grass on the map. Vendored from our fork `shea-brown/GrassTool` | https://github.com/K3rhos/GrassTool |
| BIMP (Bimp Media Player) | Claw256 / Rexami Gameworks | MIT (`game/Code/ThirdParty/Bimp/LICENSE`) | TV and radio playback and link resolving | https://github.com/Claw256/sbox-bimp |

## Map

| What | Author | Licence | Used for | Link |
|---|---|---|---|---|
| Rockford (`emrald.rockford`) | Emrald | sbox.game package, **licence unconfirmed** | The server's map. A reimport of the Garry's Mod RP map rp_rockford_v2b, made by Statua (Steam Workshop: https://steamcommunity.com/sharedfiles/filedetails/?id=622810630) | https://sbox.game/emrald/rockford |

## Models

| What | Author | Licence | Used for | Link |
|---|---|---|---|---|
| Saba V12 '95 Interceptor | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/saba95/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | The Saba police car | https://sketchfab.com/3d-models/none-63aa215521334cef9c4d8c4c391252ad |
| Murphy '97 SP Cruiser | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/murphy97sp/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | The flagship police car | https://sketchfab.com/3d-models/none-27ac1eed14824ed29eb8c22812a05351 |
| Lolita '91 | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/lolita91/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-128691a403ec4dd5af28c2e7c9037a3a |
| Tozzo '98 | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/tozzo98/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-d43bb748da364af2b3f0a9348365f0fb |
| Shvan '92 Custom | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/shvan92custom/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-46ebb084bed64843b8311d87fb0459d4 |
| Lightbody '90 Pickup | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/lightbody90pickup/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-3b3ac59245c44872b06ad85673be9643 |
| Lightbody '90 Tow Truck | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/lightbody90tow/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-5cba208001c64e8ea164f89e4dde91e7 |
| Slater MK1 '93 | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/slater93/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-8b0db2a59de243dab175090e3c9c98a7 |
| Duke '69 | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/duke69/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-46fed79f600c4fc69e060991f9e3e4f9 |
| Kiri '94 Racemod | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/kiri94rm/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-64d5d6f074a84717ac6d764f35c95285 |
| JDM Sport '99 | Daniel Zhabotinsky | CC BY 4.0 (attribution required; `game/Assets/vehicles/jdm99/CREDITS.md`). Changed by us: rigged, re-materialled, lights added | A car at the dealer | https://sketchfab.com/3d-models/none-6dd4ae19c454414d9eed2bc524515d78 |
| Radio (`frogpond.radio`) | frogpond | sbox.game package, **licence unconfirmed** | Radios (`MediaRadioModel.cs`) | https://sbox.game/frogpond/radio |
| Flat screen TV (`baik.flatscreen_tv_stand`, `baik.flatscreen_tv`) | Baik | sbox.game package, **licence unconfirmed** (description is a placeholder, no terms) | Flat screen TVs (`MediaTvModels.cs`) | https://sbox.game/baik/flatscreen_tv |
| Weed pots (`keepitdev.weedsmallempty`, `.weedsmall`, `.weedmedium`, `.weedbig`) | KeepItDev | sbox.game package, **licence unconfirmed** (licence field "None") | Weed growing (`WeedPot.cs`, `GrowBed.cs`) | https://sbox.game/keepitdev/weedsmall |
| Beaker (`polyrats.untitled_6`) | polyrats | sbox.game package, **licence unconfirmed** (no licence field) | The meth lab's beaker (`MethLabVisual.cs`) | https://sbox.game/polyrats/untitled_6 |
| Burger (`gex.burger`) | gex | sbox.game package, **licence unconfirmed** | Burgers (`FoodModels.cs`) | https://sbox.game/gex/burger |
| Taco (`giosassets.taco`) | giosassets | sbox.game package, **licence unconfirmed** | Tacos (`FoodModels.cs`) | https://sbox.game/giosassets/taco |
| French fries (`smallboxstudio.frenchfries02`) | Small Box Studio | sbox.game package, **licence unconfirmed** | Fries (`FoodModels.cs`) | https://sbox.game/smallboxstudio/frenchfries02 |
| Police Baton (`titanovsky.policebaton`) | 3dmodelscc0 ("Free CC0 Melee Weapons Pack", itch.io), uploaded by titanovsky | CC0 (per the uploader; docs/backlog.md) | The arrest baton (`ArrestBatonModel.cs`) | https://sbox.game/titanovsky/policebaton |

## Sounds and music

| What | Author | Licence | Used for | Link |
|---|---|---|---|---|
| Elevator button, door open, door close (`exorealms.66d09d44dcbf5e0c`, `.6d9dc87be3716cc2`, `.1c4e365b78f25368`) | exorealms | sbox.game package, **licence unconfirmed** | Elevators (`ElevatorController.cs`) | https://sbox.game/exorealms |
| Ribbon chime (`minibox.mw_sound_ribbon`) | minibox | sbox.game package, **licence unconfirmed** | Elevator arrival chime | https://sbox.game/minibox/mw_sound_ribbon |
| Garage door open and close (Freesound 202666, 202667) | freesoundjon01 | CC0 | `garage_door_open/close.ogg` | https://freesound.org/s/202666/ |
| "Elevator; ambience" (Freesound 389661) | TylerAM | CC0 | `elevator_hum.ogg` | https://freesound.org/s/389661/ |
| "Car Lock" (Freesound 396448) | hz37 | CC0 | `car_unlock_chirp.ogg`, `car_lock_chirp.ogg` | https://freesound.org/s/396448/ |
| "Metal barrier: Opening #1" (2355), "Power window raised" (3511) | BigSoundBank | CC0 | `gate_slide.ogg`, `barrier_motor.ogg` | https://bigsoundbank.com |
| Door lock and unlock (`hotel_room_door_locking.mp3`) | From the DarkRP for s&box repo; the recording's origin isn't stated | **licence unconfirmed** (the repo is MIT; docs/darkrp-port.md) | Locking and unlocking doors | https://github.com/sousou63/DarkRP |
| Radio: SomaFM Groove Salad, Secret Agent, Lush | SomaFM | Streamed live from the station, not bundled | The default radio stations (`MediaStations.cs`; a host can replace them) | https://somafm.com |
| Radio: REYFM Lofi | REYFM | Streamed live, not bundled | The default radio stations | https://reyfm.de |
| Radio: Smooth Chill | Global | Streamed live, not bundled | The default radio stations | https://www.smoothradio.com |
| Sirens, store alarm, door knock, food, Hobo, cigarette, medkit, meth lab and turf drum sounds | bongo.game (synthesised by `tools/audio/`) | Our own | Throughout the game (`game/Assets/bongo/sounds/SOURCES.md`, `game/Assets/sounds/siren/`) | |

## Fonts

| What | Author | Licence | Used for | Link |
|---|---|---|---|---|
| Poppins | Indian Type Foundry | SIL Open Font License 1.1 | Our menus and HUD (the Civic look). Ships with the s&box engine (`core/fonts`) | https://fonts.google.com/specimen/Poppins |
| Inter | Rasmus Andersson | SIL Open Font License 1.1 | Sandbox's menus. Ships with s&box | https://rsms.me/inter/ |
| Material Symbols | Google | Apache 2.0 | Icons. Ships with s&box | https://fonts.google.com/icons |
| Inconsolata | Raph Levien | SIL Open Font License 1.1 | HUD numbers, text screens. Ships with Sandbox (`game/Assets/fonts/inconsolata`) | https://levien.com/type/myfonts/inconsolata.html |
| AT01 | GrapeSoda (**author unconfirmed**) | **licence unconfirmed** | The pixel font on the toolgun screen and text screens. Ships with Sandbox (`game/Assets/fonts/at01`) | https://grapesoda.itch.io |
| SandboxID | Facepunch Studios | MIT (part of Sandbox) | Inventory slot digits | https://sbox.game/facepunch/sandbox |

## Services

| What | Author | Licence | Used for | Link |
|---|---|---|---|---|
| Radio Browser | The Radio Browser community | Free public directory and API, **data licence unconfirmed** | The radio's station search (`RadioDirectory.cs`, `MediaBrowserLinks.cs`) | https://www.radio-browser.info |
| sbox.game | Facepunch Studios | s&box platform terms | Hosts the game package and the cloud models and sounds above | https://sbox.game |
| YouTube, Twitch, Kick, SoundCloud, Vimeo and other media sites | Their owners | Played from the site, nothing bundled | Links players put on TVs and radios | |
| Half-Life 2 content | Valve | Only for players who own Half-Life 2 | Sandbox's `hl2` mount in the spawn menu; nothing is shipped | https://store.steampowered.com/app/220 |

## Not listed

- Spawned by players from the spawn menu: any sbox.game package a player picks is that author's, loaded by Sandbox's
  spawner; we don't ship it.
- `rexi.bimp_screen` appears in `StaffOnlySpawns.cs` only to restrict who may spawn it; we don't load it.
- The screen-share relay (MediaMTX, `ops/screenshare/`) is a spike on our PC, not live. Credit it if it ships.

## Hobo coughs: Open Sound (Nox Sound Design)

- Thirteen male cough recordings, `opensound.voicemale{v1,v2}cough...` on sbox.game, e.g.
  https://sbox.game/opensound/voicemalev1coughmultiplemono04
- By Nox Sound Design, published by Facepunch's Open Sound. Licence: CC0 (listed on each package page).
- Used for: the Hobo's cigarette coughing fit (`game/Code/Bongo/RP/Hobo/HoboFx.cs`), loaded with `Cloud.SoundEvent`.
