using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// bongo.game: hides the feet of anyone seated in a car, on every client (2026-12-13: "I say just hide them.
/// I mean, you're never gonna see them."). The Saba's pedals sit near the car's centre line while the driver sits
/// on the left, so the legs reach across and a pressed pedal can push a foot through the floor (docs/backlog.md).
///
/// For each seated player: the citizen body's "Feet" body group goes to its empty choice, and footwear clothing
/// (shoes, boots, socks...) has its renderer switched off. Both come back as soon as the player isn't in a car seat.
/// Only what this system changed is restored. Sound and gameplay don't care; this is looks only.
/// </summary>
public sealed class CarSeatFeet : GameObjectSystem<CarSeatFeet>
{
	static readonly HashSet<Clothing.ClothingCategory> FootwearCategories =
	[
		Clothing.ClothingCategory.Footwear, Clothing.ClothingCategory.Socks, Clothing.ClothingCategory.Heels,
		Clothing.ClothingCategory.Sandals, Clothing.ClothingCategory.Shoes, Clothing.ClothingCategory.Trainers,
		Clothing.ClothingCategory.Boots, Clothing.ClothingCategory.Slippers,
	];

	const string FeetGroup = "Feet";
	const string ClothingPrefix = "Clothing - ";

	/// <summary>Bodies whose feet we hid, with the choice they had.</summary>
	readonly Dictionary<SkinnedModelRenderer, int> _bodies = new();

	/// <summary>Footwear renderers we switched off.</summary>
	readonly HashSet<SkinnedModelRenderer> _footwear = new();

	/// <summary>Clothing resource name to "is footwear", looked up once each.</summary>
	readonly Dictionary<string, bool> _isFootwear = new();

	public CarSeatFeet( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 10, Tick, "CarSeatFeet.Tick" );
	}

	void Tick()
	{
		if ( Application.IsDedicatedServer || Scene != Game.ActiveScene ) return;

		var seated = new HashSet<SkinnedModelRenderer>();
		var seatedFootwear = new HashSet<SkinnedModelRenderer>();

		foreach ( var seat in Scene.GetAllComponents<CarSeat>() )
		{
			if ( !seat.IsValid() ) continue;
			var player = seat.GetOccupant()?.GetComponent<Player>();
			if ( !player.IsValid() ) continue;

			foreach ( var renderer in player.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
			{
				if ( !renderer.IsValid() ) continue;

				if ( renderer.BoneMergeTarget is null && HasFeetGroup( renderer ) )
				{
					seated.Add( renderer );
					HideFeet( renderer );
				}
				else if ( renderer.BoneMergeTarget is not null && IsFootwear( renderer ) )
				{
					seatedFootwear.Add( renderer );
					if ( renderer.Enabled )
					{
						renderer.Enabled = false;
						_footwear.Add( renderer );
					}
				}
			}
		}

		// restore anyone who got out (or whose seat went away)
		foreach ( var (body, choice) in _bodies.ToList() )
		{
			if ( seated.Contains( body ) ) continue;
			if ( body.IsValid() ) body.SetBodyGroup( FeetGroup, choice );
			_bodies.Remove( body );
		}

		foreach ( var shoe in _footwear.ToList() )
		{
			if ( seatedFootwear.Contains( shoe ) ) continue;
			if ( shoe.IsValid() ) shoe.Enabled = true;
			_footwear.Remove( shoe );
		}
	}

	static bool HasFeetGroup( SkinnedModelRenderer renderer )
		=> renderer.Model?.Parts?.All?.Any( x => x.Name == FeetGroup ) == true;

	void HideFeet( SkinnedModelRenderer body )
	{
		var part = body.Model.Parts.All.First( x => x.Name == FeetGroup );
		var empty = part.Choices.ToList().FindIndex( x => string.IsNullOrEmpty( x.Name ) );
		if ( empty < 0 ) return;

		var current = body.GetBodyGroup( FeetGroup );
		if ( current == empty ) return;

		// the Dresser can set it back while seated (a job change): remember the first real choice only
		if ( !_bodies.ContainsKey( body ) ) _bodies[body] = current;
		body.SetBodyGroup( FeetGroup, empty );
	}

	bool IsFootwear( SkinnedModelRenderer renderer )
	{
		var name = renderer.GameObject.Name;
		if ( !name.StartsWith( ClothingPrefix ) ) return false;
		name = name[ClothingPrefix.Length..];

		if ( _isFootwear.TryGetValue( name, out var known ) ) return known;

		var clothing = ResourceLibrary.GetAll<Clothing>().FirstOrDefault( x => x.ResourceName == name );
		var footwear = clothing is not null && FootwearCategories.Contains( clothing.Category );
		_isFootwear[name] = footwear;
		return footwear;
	}
}
