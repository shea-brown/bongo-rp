using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// bongo.game: real models for the cooked dishes that had a cardboard box (2026-12-14: "the burgers and stuff
/// just show up as like a box icon right now ... We have one for the hot dog, but not for the burger. Or the taco or
/// the fries."). sbox.game Model packages, loaded at runtime through <see cref="CloudModels"/> (the host's load also
/// makes joining clients install them); until one answers, the dish keeps its stock <see cref="FoodItem.Model"/>.
/// Picked by us from candidates rendered side by side: gex's cheeseburger, giosassets' taco, smallboxstudio's
/// fries in a paper bag.
/// </summary>
public static class FoodModels
{
	static readonly Dictionary<string, string> Idents = new( StringComparer.OrdinalIgnoreCase )
	{
		[FoodCatalog.Burger] = "gex.burger",
		[FoodCatalog.Taco] = "giosassets.taco",
		[FoodCatalog.Fries] = "smallboxstudio.frenchfries02",
	};

	static string IdentFor( FoodItem item ) => item is null ? null : Idents.GetValueOrDefault( item.Dish ?? item.Id );

	/// <summary>The model path to draw a food with: the cloud model once it's loaded, else its stock one.</summary>
	public static string PathFor( FoodItem item )
	{
		if ( item is null ) return null;
		var ident = IdentFor( item );
		return ident is not null && CloudModels.Get( ident ) is { } model ? model.ResourcePath : item.Model;
	}

	/// <summary>Starts every load (and retries failed ones); true once all have answered.</summary>
	public static bool Preload()
	{
		var all = true;
		foreach ( var ident in Idents.Values )
			all &= CloudModels.Get( ident ) is not null;
		return all;
	}

	/// <summary>Points each loaded dish's inventory picture (and its Perfect and Burnt copies) at the real model.</summary>
	public static void RefreshThumbs()
	{
		foreach ( var food in FoodCatalog.All )
		{
			if ( IdentFor( food ) is null ) continue;
			var path = PathFor( food );
			if ( path == food.Model ) continue;

			var thumb = $"thumb:{path}";
			var old = ItemCatalog.Get( food.Id );
			if ( old is null || old.Thumb == thumb ) continue;

			ItemCatalog.Register( new ItemDefinition
			{
				Id = old.Id,
				Title = old.Title,
				Description = old.Description,
				Kind = old.Kind,
				StackSize = old.StackSize,
				Thumb = thumb,
				Illegal = old.Illegal,
				AmmoType = old.AmmoType,
				SecondaryAmmoType = old.SecondaryAmmoType,
				UsesClips = old.UsesClips,
				ClipMaxSize = old.ClipMaxSize,
			} );
		}
	}
}

/// <summary>Loads the dish models at scene start on every peer and fixes up the pictures when they arrive.</summary>
public sealed class FoodModelSystem : GameObjectSystem<FoodModelSystem>
{
	RealTimeSince _sinceCheck;
	bool _done;

	public FoodModelSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 0, Tick, "FoodModels" );
	}

	void Tick()
	{
		if ( _done || _sinceCheck < 1f ) return;
		_sinceCheck = 0;

		if ( !FoodModels.Preload() ) return;
		FoodModels.RefreshThumbs();
		_done = true;
	}
}
