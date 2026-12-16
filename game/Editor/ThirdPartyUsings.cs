// Grass Tool's editor brush (Editor/ThirdParty/GrassTool, vendored by
// ops/vendor-libs since s&box 26.12.11 dropped library projects) now compiles in
// the game's editor assembly, whose Assembly.cs has `global using Sandbox.UI;`.
// That makes its bare `ControlSheet` and `Button` ambiguous with Sandbox.UI's.
// Facepunch's editor code writes `Editor.Button` / `Editor.ControlSheet` in full
// and nothing here uses Sandbox.UI's, so these aliases settle it without editing
// the vendored copy.
global using ControlSheet = global::Editor.ControlSheet;
global using Button = global::Editor.Button;
