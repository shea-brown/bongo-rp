using Sandbox;
using SboxSuperuser.Components;

/// <summary>
/// Adds Superuser (Code/ThirdParty/Superuser, vendored from vendor/sbox-superuser) to Sandbox from code instead of from
/// scenes/sandbox.scene. The scene ships pre-compiled (.scene_c) and the headless
/// dedicated server can't be relied on to recompile an edited scene, so code
/// keeps Facepunch's scene files untouched.
///
/// One Superuser Bootstrap is created on every peer as a local (NetworkMode.Never)
/// object: on the dedicated host through OnHostInitialize, and on each client
/// through OnClientInitialize, which the engine doesn't call on a dedicated
/// server. This works because all of Superuser's networking is static RPCs on
/// the Superuser facade, so no component needs a matching id across peers.
/// The library's arena sample uses a Snapshot scene object instead and ships no
/// menu; here each player's client also gets a Superuser Admin Menu (press P).
///
/// Superuser stops on any hotload (SuperuserSession.Hotload.cs: RestartRequired)
/// and then refuses new connections until a restart. That's why
/// `ops/sbox deploy` restarts by default.
/// </summary>
public sealed class SuperuserSetup : GameObjectSystem<SuperuserSetup>, ISceneStartup
{
	public SuperuserSetup( Scene scene ) : base( scene )
	{
	}

	void ISceneStartup.OnHostInitialize()
	{
		// god, hp and armor: the library leaves them to the game (BongoPlayerActions.cs)
		SboxSuperuser.Superuser.ConfigurePlayerActions( new BongoPlayerActions() );
		CreateBootstrap();
	}

	void ISceneStartup.OnClientInitialize()
	{
		// The host already made its bootstrap in OnHostInitialize.
		if ( !Networking.IsHost )
			CreateBootstrap();

		if ( Application.IsDedicatedServer )
			return;

		// Superuser draws its own prefixed chat box (PrefixedChat, on by default) and hides the
		// platform chat UI while it shows (its ChatBoxSystem sets ProjectSettings.Platform.ChatShowUI).
		// Sandbox's own ChatBox, which we used to disable here, is gone since 26.12.08a: chat is the
		// platform's now.

		var menu = Scene.CreateObject();
		menu.Name = "Superuser Admin Menu";
		menu.NetworkMode = NetworkMode.Never;
		menu.Components.Create<SuperuserAdminMenu>();
	}

	void CreateBootstrap()
	{
		var host = Scene.CreateObject();
		host.Name = "Superuser Bootstrap";
		host.NetworkMode = NetworkMode.Never;
		// Superuser only runs on a dedicated server unless AllowEditorTesting is on,
		// so turn it on in the editor only. It is read when the component enables,
		// hence create disabled, set, then enable. Editor owners come from
		// superuser/editor-owners.json in the game's data folder (see RUNBOOK).
		var bootstrap = host.Components.Create<SuperuserBootstrap>( false );
		bootstrap.AllowEditorTesting = Game.IsEditor;
		bootstrap.Enabled = true;
	}
}
