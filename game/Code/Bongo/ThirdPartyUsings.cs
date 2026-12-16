// Superuser (Code/ThirdParty/Superuser, vendored by ops/vendor-libs) declares
// `global using System.IO;` for the whole game assembly since s&box 26.12.11 put
// it in the game. That makes a bare `Directory` ambiguous between
// System.IO.Directory and Sandbox.Mounting.Directory in Facepunch's
// Spawner/MountedPrefabs.cs and MountSpawner.cs. An alias wins over namespace
// imports, so this settles it without editing their files. Nothing of ours or
// Superuser's uses System.IO.Directory unqualified (`Scene.Directory` is a
// property and isn't affected).
global using Directory = Sandbox.Mounting.Directory;
