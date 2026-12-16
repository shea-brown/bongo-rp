using Sandbox;

/// <summary>
/// Dev-loop helpers (ops/sbox). The host logs DevBuild.Id once per start, and
/// `ops/sbox deploy` waits for that line, so a deploy only reports success once
/// this exact build is running.
/// </summary>
public sealed class DevBuildLog : GameObjectSystem<DevBuildLog>, ISceneStartup
{
	public DevBuildLog( Scene scene ) : base( scene )
	{
	}

	void ISceneStartup.OnHostInitialize() => DevCommands.Version();
}

/// <summary>
/// The build id. Defaults to "unstamped", so a fresh clone compiles (in the
/// editor, for instance). `ops/sbox deploy` writes the gitignored
/// Code/Dev/Build.generated.cs, which implements Stamp with the real id.
/// </summary>
public static partial class DevBuild
{
	static partial void Stamp( ref string id );

	public static string Id
	{
		get
		{
			var id = "unstamped";
			Stamp( ref id );
			return id;
		}
	}
}

public static class DevCommands
{
	[ConCmd( "dev_version" )]
	public static void Version()
	{
		Log.Info( $"[dev] bongo.game build {DevBuild.Id}" );
	}
}
