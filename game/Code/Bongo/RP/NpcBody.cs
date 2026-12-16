/// <summary>
/// bongo.game: the body of a citizen we build in code (<see cref="ShopNpc"/>, <see cref="CarDealerNpc"/>), with the
/// player's animation graph so <c>renderer.Animation.Parameters</c> reach a running graph.
///
/// Why it's needed (2026-12-10): the human model's own default graph is the legacy one
/// (<c>anim_graph_name = "models/citizen_human/animgraphs/human.vanmgrph"</c> in the citizen addon's
/// <c>human.vmdl</c>), and <see cref="SkinnedModelRenderer.Animation"/> only runs the new <c>.ag</c> graphs
/// (<see cref="Sandbox.Animation.Graph"/>). A renderer given just the model has <c>Animation.Graph</c> null and
/// <c>Animation.IsValid</c> false, so every <c>TrySet</c> returns false. The player prefab names its graph in the
/// renderer's <c>Animation.Graph</c> (<c>"animations/sandbox_player.ag"</c>, Assets/prefabs/engine/player.prefab), and
/// so do Sandbox's own NPC prefabs. The legacy <see cref="SkinnedModelRenderer.AnimationGraph"/> property is a
/// different (old) resource type, so assigning to it changes nothing.
/// </summary>
public static class NpcBody
{
	/// <summary>The player's model, which the player graph was authored for.</summary>
	public const string ModelPath = "models/citizen_human/human.vmdl";

	/// <summary>The player's graph: Facepunch's human graph plus Sandbox's held-pose layer.</summary>
	public const string GraphPath = "animations/sandbox_player.ag";

	/// <summary>A skinned renderer on <paramref name="body"/> with the human model and the player graph.</summary>
	public static SkinnedModelRenderer Create( GameObject body )
	{
		var renderer = body.Components.Create<SkinnedModelRenderer>();
		renderer.Model = Model.Load( ModelPath );
		renderer.UseAnimGraph = true;
		EnsureGraph( renderer );
		return renderer;
	}

	/// <summary>Gives the renderer the player graph if it has none. True when a graph is running.</summary>
	public static bool EnsureGraph( SkinnedModelRenderer renderer )
	{
		if ( !renderer.IsValid() ) return false;
		if ( renderer.Animation.Graph is not null ) return true;

		var graph = Sandbox.Animation.Graph.Load( GraphPath );
		if ( graph is null || graph.IsError ) return false;

		renderer.Animation.Graph = graph;
		return renderer.Animation.Graph is not null;
	}

	/// <summary>
	/// Standing still on the ground, empty hands: the graph's defaults, set every frame anyway so nothing left over
	/// (a falling or walking state) can stick.
	/// </summary>
	public static void Idle( Sandbox.Animation.GraphParameters parameters )
	{
		parameters.TrySet( "b_grounded", true );
		parameters.TrySet( "b_swim", false );
		parameters.TrySet( "b_climb", false );
		parameters.TrySet( "b_noclip", false );
		parameters.TrySet( "duck", 0f );
		parameters.TrySet( "move_x", 0f );
		parameters.TrySet( "move_y", 0f );
		parameters.TrySet( "move_z", 0f );
		parameters.TrySet( "wish_x", 0f );
		parameters.TrySet( "wish_y", 0f );
		parameters.TrySet( "wish_z", 0f );
		parameters.TrySet( "wish_groundspeed", 0f );
		parameters.TrySet( "move_rotationspeed", 0f );
		parameters.TrySet( "holdtype", "none" );
	}
}
