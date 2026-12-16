# Developing Bongo RP

Notes for anyone changing the code: the layout, our conventions, how we test in the editor, and the s&box gotchas
we ran into. Read the gotchas before you lose an afternoon to one of them.

Some notes point at design docs under `docs/`. Those are working notes that aren't part of the public copy.

## Layout

- `game/` is the s&box game project (`game/sandbox.sbproj`, package ident `bongo.game`). It started as an unmodified
  copy of Facepunch's Sandbox (build 26.11.24a) and was re-synced to Sandbox 26.12.08a.
- `game/Code/Bongo/` holds almost all of our own code, with the roleplay layer in `game/Code/Bongo/RP/`. Our
  Superuser modules are in `game/Code/Superuser/Modules/`.
- The rest of `game/Code/` is Facepunch's Sandbox. Every edit we made to one of its files carries a `// bongo:`
  comment, and the list is at the end of this file.
- `game/Code/ThirdParty/` has copies of Superuser, Grass Tool and BIMP (Grass Tool's assets sit in `game/Assets/` at
  the same paths). s&box 26.12.11 dropped library projects, so libraries now have to be copied into the game. Don't
  edit the copies: change the library in its own repository and copy it in again (`ops/vendor-libs` does this where
  the `vendor/` submodules are checked out). Superuser's `global using System.IO;` covers the whole game assembly, so
  `game/Code/Bongo/ThirdPartyUsings.cs` aliases `Directory` to keep Facepunch's `MountedPrefabs.cs` and
  `MountSpawner.cs` compiling.
- `tools/` has Blender scripts for rigging cars (`tools/blender/rig_car.py`) and scripts that synthesise sounds
  (`tools/audio/`).

## Conventions

- Change Sandbox's own files when you need to. Mark each edit with a `// bongo:` comment and add it to the list at
  the end of this file, because every Facepunch file we edit has to be merged by hand when a new Sandbox build comes
  out; a file we never touched just takes their new version. If you can get the same result from a file of our own
  (a GameObjectSystem, a component, a Superuser module, a partial class beside theirs), that's easier to keep.
- Compiled assets (`*_c`) stay in `game/` but never go in git. Sandbox's models and textures ship compiled only, with
  no source, and deleting them breaks the editor (missing textures, no physgun). Copy them from your s&box install's
  `addons/sandbox` (the README has the command), and copy them again after re-syncing to a new Sandbox build, since
  new upstream models, clothing and textures also ship compiled only.
- A dedicated server can't compile assets. A code-only change ships with a server restart; a new model, map or
  material has to be compiled in the editor and published with the package. Editing Facepunch's source assets
  (scenes, prefabs, materials) changes nothing on a server, so wire things up from code instead (`SuperuserSetup.cs`
  is the example).
- Credit every third-party thing in the same commit it comes in. Any asset, sbox.game cloud package (`Cloud.Load`,
  `Cloud.SoundEvent`, `CloudModels`), library, font, radio station or service goes in `CREDITS.md` (author, link,
  licence, what it's for; "licence unconfirmed" if nobody checked) and in the in-game table
  `game/Code/Bongo/RP/UI/Credits.cs` (the M menu's Credits tab). If its licence needs attribution (CC BY and the
  like), it goes in the Workshop description too.
- Build for players' machines. Budget for GTX 970-class cards (about 3.5 GB of video memory): heavy effects scale down
  or switch off, and new graphics settings default low.
- One faulted Superuser module stops every module after it (in module id order) from starting, and they stay
  "Installed; disabled". Superuser validates commands at startup and offline compile checks can't see it, so read
  `Engine/Commands/CommandMetadata.cs` in the library before adding a command. The rule that bit us: a `string`
  argument can't have `Audit = CommandArgumentAudit.SafeValue` (free text must stay redacted).
- Restart the server after every publish. Clients always fetch the newest revision of the package and the server
  keeps the one it started with, so until it restarts every join fails with "its version of bongo.game is different
  from yours".
- To re-sync from a new Sandbox build, merge three-way with the last stock build we synced to as the base. A file we
  never touched simply takes upstream; only files we edited need hands. `game/.gitattributes` normalises line endings,
  so diff against stock with `--strip-trailing-cr`, and compare `git hash-object` of the upstream file with the blobs
  in both trees.

## Testing in the editor

Most work happens in the editor's play mode on the real map. Publishing is slow (Steam's content check can hold an
upload for hours), so save it for testing with other players.

- To switch the play scene to Rockford, set `UseMapFromLaunch = false; MapName = "emrald.rockford"` on the scene's
  `MapInstance`, wait for `IsLoaded`, then respawn the local player on a lobby spawn point. Respawn rather than
  setting `WorldPosition`: after several Play restarts with Rockford reloaded each time, moving the player from code
  left the game view frozen on one frame while the game kept running, until a full editor restart.
- The editor player is the host, so host-only systems (doors, elevators, law) all run, and Superuser works in a
  fresh play session.
- A code hotload stops Superuser, and it refuses new joins until the next restart. Batch code changes and restart
  Play; data files and docs can change live.
- The local player is you. A test that moves or teleports `Player.FindLocalPlayer()` moves you, and your own movement
  spoils the test.
- Check UI changes by looking at them. Facepunch's `sbox-cli` can drive an open editor: `ui_screenshot` with a panel
  path from `ui_panel_dump` returns the rendered panel, while `camera_screenshot` has no UI.
- The UI test switches (`RpScoreboard.ForceOpenForTesting`, `RpContextWheel.ForceOpenForTesting`) are static, so they
  survive Play restarts. Turn them off in the same `run_csharp` call that takes the screenshot.
- `run_csharp` scripts have no implicit `System.Collections.Generic` (write `System.Collections.Generic.List<T>`);
  wait with `await System.Threading.Tasks.Task.Delay( ms )`.
- To see the world without moving your camera, make a temporary `CameraComponent` (`IsMainCamera` false),
  `RenderToTexture` into `Texture.CreateRenderTarget().WithSize(1280,720).Create()`, then
  `File.WriteAllBytes(path, tex.GetBitmap(0).ToPng())`.
- To compile-check without the editor, copy `game\sandbox.sbproj`, `Code\` and `ProjectSettings\` to a scratch folder
  and run `<s&box>\bin\managed\ProjectBuild.exe --project <scratch>\sandbox.sbproj`. Errors print as `Error |` lines,
  and "package.bongo.game compiled" means it built. It runs the API whitelist too (`Task.WhenAll` is a "Prohibited
  API"; use `GameTask.WhenAll`). It can't check `Editor\`, which only the editor can. Run bare, it rebuilds the
  engine's own menu addon instead.

## s&box gotchas

- A new `GameResource` type needs an editor restart after its code has compiled once. On the first start the
  resource compiler doesn't know the extension ("Unknown resource type" in `sbox-dev.log`), and every asset of that
  type fails to compile without an error.
- A compile error at startup closes an editor opened by `sbox-cli --project`: the project fails to load and sbox-cli
  times out waiting for it. Read `<s&box>\logs\sbox-dev.log` for `Error |` lines. After an engine update the first
  start recompiles every shader and can take many minutes, so launch with `--startup-timeout 1200`.
- Static data survives code reloads in the editor, and Play restarts too. A merged `static readonly` table keeps its
  old contents, so new chat commands answer "not handled" until a full editor restart. A real server starts fresh.
- A `PanelComponent`'s root panel always exists, even when its razor returns early and draws nothing, so styles on
  the root selector always paint. Keep the root transparent and style an inner element.
- `GameManager.Respawn` silently fails on a living player. It destroys the old body and calls `SpawnPlayer` in the
  same frame, but `Destroy` lands next frame and `SpawnPlayer` refuses while the old body exists. Destroy, then retry
  `SpawnPlayer( data, force: true )` across frames (`Law/LawSystem.cs`, `RespawnFreeAsync`).
- Recompiling a prefab while an instance of it is in play resets every instance: a car drops through the world with
  its driver, who is left with no body. Writing the prefab file is enough to trigger it, because the editor's asset
  watcher recompiles a prefab as soon as it changes on disk.
- You can edit a map's building mesh at runtime. `MeshComponent.Mesh` is a live `PolygonMesh` (`FaceHandles`,
  `GetFaceCenter`, `GetFaceMaterial`, `RemoveFaces`), and `RebuildMesh()` updates the render mesh. Collision only
  follows after toggling the component's `Enabled` off and on.
- Runtime mesh cuts survive Play restarts in the editor. `BuildingGlass` remembers the meshes it cut and rebuilds
  their panes, but a code hotload wipes that memory and glass then needs a full editor restart. A real server loads
  once per process.
- Objects created at runtime on every peer need the same id everywhere if clients can shoot them. A client's shot
  reaches the host as a hit claim naming the GameObject by id, and a random id resolves to nothing on the host. Set
  one with `go.Deserialize( new JsonObject { ["__guid"] = ..., ["Enabled"] = true } )` (`BuildingGlass.PaneId`). For
  per-pellet damage use `IDamageable.OnTraceAttack` (host, each trace) instead of `OnDamage` (one summed hit).
- Cloud entities from the spawn menu arrive without their code. s&box loads code only from games, libraries and
  tools, so a community `.sent` spawns as a bare model with `Missing Component` in the log. Anything we want from a
  community package has to be our own code.
- A test renderer with a door model becomes a real door. MapDoors scans every 2 s, on the host, for enabled renderers
  with a door model that aren't under a SwingDoor and spawns a roleplay door in their place. In experiments, draw door
  models as a bare `SceneModel`.
- `Decal.Size` multiplies the `DecalDefinition`'s Width and Height (Size defaults to 1,1). Give a runtime definition
  Width = Height = 1 and set Size in inches. Place decals once; moving, resizing or re-tinting them every frame lags.
  `Decal.Rotation` defaults to a random spin, so set it to 0 for anything that must line up.
- Car rigs come from Blender with `tools/blender/rig_car.py`. In the vmdl, a `PhysicsHullFile` ignored
  `import_rotation` (the hull came out 90° off while the render mesh was right), so the cars use a `BoxCollider` in
  their prefabs.
- "Steam didn't accept the upload ... Only its owner and contributors can publish" comes from Steam's automated
  content check; ownership has nothing to do with it. After an upload Steam may hold the Workshop item for analysis.
  It's hidden meanwhile, and every further upload ends `Access Denied` in Steam's `logs\workshop_log.txt`. Wait for
  the check to clear.

## Our changes to Facepunch's files

Each edit is marked with a `// bongo:` comment so a re-sync is a grep away.
Game features of our own go in `game/Code/Bongo/`.

- Hold-C context menu with any weapon: no edit since the 26.12.08a re-sync.
  Facepunch's pip overlay (`Code/Pips/ui/PipOverlay.cs`) hovers and
  right-clicks any object while the context menu is open, whatever weapon is
  out, so our `InspectAnywhere.cs` and its five hooks (Inspector.razor,
  ContextMenuHost.razor, SelectTool.cs, the right-click in
  `ToolMode.OnControl`) were retired.
- Prop protection (2026-12-03, `docs/prop-protection.md`): `Code/Components/Ownable.cs`
  (`HasAccess` asks `PropProtection`), `Code/Weapons/PhysGun/Physgun.cs`
  (`AllowsGrab`) and `Code/Weapons/ToolGun/Modes/Duplicator/DuplicatorTool.cs`
  (`Copy`). Upstream's pip property edits go through `HasAccess` too.
- Snap grid centre lines and magnet aim (2026-11-30): `game/Code/Bongo/ToolMode.SnapAim.cs`
  plus hooks in `Code/Weapons/ToolGun/Toolgun.cs` (camera hook) and
  `Code/Weapons/ToolGun/ToolMode.SnapGrid.cs` (the grid follows the hidden aim);
  `Code/Weapons/ToolGun/SnapGrid.cs` fits an even number of cells so the face
  centre is on the lattice, and `Assets/shaders/snap_grid.shader` draws the
  centre lines through the face centre, on collision-mesh surfaces too (the
  shader is in the `import sbox.pass.v1` format since 26.12.08a: attributes
  are plain globals, `FaceCenter` among them).
- RP names on nameplates (2026-12-03): `Code/UI/Nameplate.razor` shows
  `PlayerData.DisplayName` (the RP name, falling back to the Steam name).
- Weapon selector state for our Civic selector (2026-12-03): no edit to
  `Code/UI/Inventory/Inventory.razor`; `game/Code/Bongo/UI/Inventory.Bongo.cs`
  is a partial class beside it exposing the highlighted weapon.
- Throttle wheelspin for burnouts and donuts (2026-12-03): the logic is
  `game/Code/Bongo/Vehicles/FourWheelVehicle.Wheelspin.cs` (a partial of
  `FourWheelVehicle`); one-line hooks in `Code/Vehicles/FourWheelVehicle.Drivetrain.cs`
  (`UpdateWheelspin` call, no wrong-way wheel lock while spinning),
  `FourWheelVehicle.Wheels.cs` (grip scale, slide speed for the skid sound),
  `FourWheelVehicle.cs` (engine sound rpm), `FourWheelVehicle.Rig.cs` (wheel roll
  plus the synced slip) and `FourWheelVehicle.Driver.cs` (the pedal keeps driving,
  not braking, while the wheels spin its way). New tuning in `Code/Vehicles/VehicleParams.cs`:
  `VehicleEngineParams.WheelspinThreshold/MaxSpeed/SlipSpeed` and
  `VehicleAxleParams.WheelspinGripLoss` (0 by default: off, so the buggy is unchanged).
  Since 2026-12-03 (car-feel-2) the same partial also does brake-stand burnouts
  and donuts, hooked by one line at the end of `UpdateDriverControls` in
  `FourWheelVehicle.Driver.cs`, plus opt-in traction control and stability assist
  (`VehicleEngineParams.BrakeStandMaxSpeed/DonutMaxSpeed/DonutMaxYawRate/TractionControl/StabilityAssist`,
  all inert unless the rear axle spins or the assist is above 0).
  GTA-style drifting (car-feel-3) is `game/Code/Bongo/Vehicles/FourWheelVehicle.Drift.cs`,
  called from the wheelspin partial, so no new hook: rear-only handbrake at
  speed, a drift state with a rear grip cut and a catch, tuned by
  `VehicleEngineParams.DriftAssist` (off by default) and the `Drift*` values.
  Handling pass 4 (car-feel-4, 2026-12-09): Space at speed is a straight ABS
  stop, or a caught drift while steering (`Drift.cs`, one hook in
  `UpdateDrivetrain`, `HandbrakeBrake`/`HandbrakeDriftBrake`); a boost tank
  (`game/Code/Bongo/Vehicles/FourWheelVehicle.Boost.cs`, `BoostTank` etc.;
  hooks in `UpdateDrivetrain`, `UpdateEngine`, `CalcEngine`, `IsBoostActive`
  and `Driver.cs`'s `IsBoosting`/`IsBoostRecovering`/boost check); the foot
  brake's ramp (`BrakeRate`, `Driver.cs`) and a kick-down in `UpdateGearbox`
  (`KickdownRpm`). All off by default.
  Since 26.12.08a Facepunch's car spins its wheels for real (a rim speed per
  wheel, slip that carries over, synced `WheelAngularVelocity`), the handbrake
  locks only the rears, and `UpdateHandbrake` sets every lock each tick, just
  before our wheelspin code; our wheelspin is layered on top of that model.
  How the two feel together is in the re-sync doc's play-test list.
- Tyre marks (2026-12-03): `game/Code/Bongo/Vehicles/CarTyreMarks.cs`, a
  GameObjectSystem; no Facepunch edit. Engine `Decal`s with a texture made in
  code, laid in stretched pieces per wheel, faded after 45 s, at most 240.
- Tyre smoke (2026-12-03): `game/Code/Bongo/Vehicles/CarTyreSmoke.cs`, a
  GameObjectSystem; no Facepunch edit. It clones the engine's
  `templates/gameobject/particles - smoke.prefab` per car and emits by hand.
- Knock-over signs and bursting hydrants (2026-12-09): no Facepunch edit.
  `game/Code/Bongo/MapFixes/WorldReact.cs` (finds the map's pole signs and
  hydrants by model name, the host knocks them over before a car's physics
  step), `WorldReactState.cs` (networked state), `HydrantFountain.cs` (client
  water, `bongo.water_fx`). Uses Sandbox's `nocollide_props` tag for the
  loose copies. `docs/world-react.md`.
- Cars through ordinary glass (2026-12-10, `docs/glass.md`, "Cars through glass"): one line in
  `Code/Vehicles/FourWheelVehicle.Wheels.cs` (`GroundExcludedTags` gains `debris`, so wheel traces
  skip glass shards and knocked-over sign copies); the rest is `game/Code/Bongo/MapFixes/`
  (`BreakableWindows`, `GlassPane`, `GlassShards`).
- Car camera scroll zoom (2026-12-03): `game/Code/Bongo/Vehicles/CarCameraZoom.cs`
  (takes the wheel before the weapon selector sees it) plus a two-line hook in
  `Code/Vehicles/VehicleCamera.cs` scaling the distance and height.
- Roleplay menu key (2026-11-30): `ProjectSettings/Input.config` gained an `RpMenu`
  action, bound to M since 2026-12-01 (JSON, so no `// bongo:` marker; grep for `RpMenu`). Read by
  `game/Code/Bongo/RP/UI/RpMenu.razor`. `VoteYes` ([) and `VoteNo` (]) sit
  beside it. `sandbox.sbproj` is ours too: title, org/ident, Workshop id and
  tags, plus Resources we added (`/ui/weapons/*.png`, `/ui/hud/*.png`,
  `*.jobdef`, `*.pdef`, `*.rpdoors`, `bongo/rp/...`); keep upstream's
  `WorkshopId` and `DefaultMap` out of it.
- Inventory key (2026-12-10): `ProjectSettings/Input.config` gained an `Inventory` action on I
  (grep for `"Inventory"`), read by `game/Code/Bongo/RP/Inventory/UI/RpInventoryScreen.razor`.
  The inventory itself touches no Facepunch file (`docs/inventory-and-phone.md`, "Built: core slice").
- Phone key (2026-12-10): `ProjectSettings/Input.config` gained a `Phone` action on the up arrow
  (`UPARROW`, the engine's key name; grep for `"Phone"`), read by `game/Code/Bongo/RP/Phone/UI/RpPhone.razor`,
  and a `PhoneAway` action on the down arrow (`DOWNARROW`, 2026-12-10) that puts it away.
  No Facepunch file (`docs/inventory-and-phone.md`, "Built: phone, first slice").
- Car lamps and emergency lights (2026-12-03): no edit to Facepunch's vehicle
  code. `game/Code/Bongo/Vehicles/CarLamps.cs` (tail, brake, reverse, lamp
  glows, the H key) reads what `FourWheelVehicle` and `VehicleLights` already
  sync and sets `VehicleLights.Mode` from its own host RPC;
  `game/Code/Bongo/Vehicles/EmergencyLights.cs` (light bar patterns, siren),
  `EmergencyLightMenu.razor` (hold H) and `LampFlare.cs` (runtime additive
  sprites from the engine's `textures/particles/flares`). `ProjectSettings/Input.config`
  gained a `Headlights` action on H (grep for `"Headlights"`): tap for the
  headlights, hold for the emergency light menu in an emergency vehicle. The
  menu is created in `RoleplaySystem` with the RP UI. Wired into
  `Assets/vehicles/saba95/saba95.prefab` only.
- Car health, smoke, fire, wrecks and the driving panel (2026-12-03): no edit to
  Facepunch's vehicle code. `game/Code/Bongo/Vehicles/CarHealth.cs` (host:
  health, damage, explosion, `Repair()`) and `CarHealth.Effects.cs` (every
  client: smoke, fire, charred paint, bullet holes from engine assets) read
  `FourWheelVehicle.Impacted` and set the live `Engine.Horsepower`,
  `VehicleLights.Mode` and `EmergencyLights.LightsOn/SirenOn` on the host.
  `CarHealth` must be the first `IDamageable` on the car (bullets go to the
  first one, and the `Prop` with no health swallows them): it's first in
  `saba95.prefab` and moves itself up at start on other cars.
  `VehicleHud.razor` (bottom right while driving) is created in
  `RoleplaySystem`; `RpWeaponHud` hides its ammo box while it shows.
- Fuel and owned cars (2026-12-10, branch `cars-dealer`,
  `docs/cars-dealer-and-ownership.md`, "Built: first slice"): one line in
  `Code/Vehicles/FourWheelVehicle.Drivetrain.cs` (`CalcEngine`, `FuelThrottle`),
  the rest in `game/Code/Bongo/Vehicles/` (`VehicleFuel`, `FourWheelVehicle.Fuel.cs`,
  `RpVehicle`, `FuelPumps`, `ParkingSpots`) and `game/Code/Bongo/RP/Cars/`. Owned
  cars get their components at spawn, other cars a tank at runtime; no prefab edit.
- Car locks and passengers (2026-12-10, branch `car-passengers`, `docs/cars-dealer-and-ownership.md`,
  "Built: locks and passengers"): no Facepunch edit, no prefab edit. `ProjectSettings/Input.config`
  gained a `CarLock` action on L (grep for `"CarLock"`), read by `game/Code/Bongo/Vehicles/CarKeys.cs`.
  `CarSeats.Prepare` rebuilds every car's seats at runtime (`CarSeat.cs`, `CarSeatsSystem.cs`):
  a `BaseChair` on a car's root counts anyone seated anywhere in the car as its occupant
  (`GetOccupant` is `GetComponentInChildren<PlayerController>`, engine IL), so the driver's chair
  moves to `driver_seat` and `FourWheelVehicle.Seat` follows it. Passengers are taken off Sandbox's
  `ControlSystem` (first seated player drives) before its tick.
- Fading doors and keypads (2026-12-10, `docs/base-building.md`): no Facepunch edit.
  `game/Code/Bongo/Building/` (tool modes, `FadingDoor`, `Keypad`, sealed codes with the host's
  secret in `bongo/keypad-secret.txt`), wired with Sandbox's own signals.
- Text screens (2026-12-10, `docs/text-screens.md`): no Facepunch edit.
  `game/Code/Bongo/TextScreens/`, a `Piece.TextScreen` limit in `PropLimits`,
  `VisitorRules.AllowsTool`.
- Visitor tier (2026-12-09, `docs/visitor-tier.md`): `game/Code/Bongo/Visitors/`.
  `Staff.IsStaff` is the one staff check (Superuser owner or level >=
  `bongo.staff.level`, 50; Sandbox's admin permission when Superuser can't answer;
  not while "play as visitor" is on, `/visitor` or the M menu switch). Hooks: fire,
  break and delete in `GameManager.ContextMenu.cs` (menu builders and host RPCs),
  `GameManager.ChangeProperty`, `GameObjectInspector.razor`, `CanDriveProps`,
  `CanNoclip`, `CanUseGodMode`, `CanPhysgunPlayers` (an `&&` clause each),
  `Ownable.HasAccess` (the host playing as a visitor), and the spawn menu UI:
  `SpawnMenu.razor`, `BaseSpawnMenu.razor.cs`, `EntityListLocal.razor`, `EntityPage.cs`,
  `MountedEntityList.razor`, `SpawnlistView.razor`, `ToolsTab.razor`. Spawns and tool
  actions are refused through Sandbox's own events, no hook. `Player.ToggleNoclip`
  (`Code/Player/Player.cs`, 1 line, 2026-12-10): no "noclip is disabled" notice when
  our rule is what denies it. The workshop size cap (`bongo.cloud.max_size`, everyone)
  and the ragdoll limit (`bongo.limit.ragdolls`, which sets Sandbox's
  `sandbox.limit.ragdolls`) live in `PropLimits.cs`, no hook.
