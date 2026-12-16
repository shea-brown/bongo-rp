/// <summary>A station's grade for one thing: a grill side, a basket, a build, a drink.</summary>
public enum CookGrade
{
	None,
	Perfect,
	Good,
	Miss
}

/// <summary>Something the kitchen wants a sound for; <see cref="Bongo.RP.UI.CookPanel"/> plays them.</summary>
public enum KitchenCue
{
	Place,
	Flip,
	Plate,
	Ready,
	Burning,
	Layer,
	Wrong,
	Deny,
	Poured,
	DishDone,
	Squeeze,
	Shake
}

/// <summary>A thing on the grill or in a fryer basket, waiting in the tray until it's put on.</summary>
public sealed class KitchenItem
{
	public KitchenDish Dish { get; init; }
	public CookStep Step { get; init; }
	public CookStepKind Kind => Step.Kind;
	public string Label => Step.Label;

	/// <summary>Grill items cook on each side; a basket has one.</summary>
	public int Sides => Kind == CookStepKind.Grill ? Math.Max( 1, Step.Count ) : 1;

	/// <summary>The grill slot or fryer basket it's in, or -1 (in the tray, or plated).</summary>
	public int Slot { get; set; } = -1;

	/// <summary>The side face down now (grill), 0-based.</summary>
	public int Side { get; set; }

	/// <summary>How done each side is: 1 is just right, 0.88 to 1.12 Perfect, past 1.25 burning.</summary>
	public float[] Done { get; init; }

	public CookGrade[] Grades { get; init; }

	/// <summary>Off the heat and graded; a layer waits for the board.</summary>
	public bool Plated { get; set; }

	/// <summary>A plated layer that went onto the board.</summary>
	public bool Used { get; set; }

	public bool OnHeat => Slot >= 0 && !Plated;
	public bool Waiting => Slot < 0 && !Plated;

	/// <summary>How done the side on the heat is (or the last side, once plated).</summary>
	public float Doneness => Done[Math.Min( Side, Sides - 1 )];

	/// <summary>The last grade it got (a flip or plating) and when, for the word over it.</summary>
	public CookGrade LastGrade { get; set; }

	public RealTimeSince SinceGrade { get; set; }

	internal bool CuedReady;
	internal bool CuedBurning;
}

/// <summary>
/// A condiment put on by hand (the counter, or a sauce layer on the board): how much of the food's width each of
/// <see cref="Segments"/> strips has had (1 is covered), and the dots it left, to draw.
/// </summary>
public sealed class SauceMark
{
	public const int Segments = 16;
	const int MaxDots = 140;

	public string Label { get; init; }
	public float[] Amount { get; } = new float[Segments];

	/// <summary>Where it landed, as fractions of the food's box (x across, y down), and each dot's size in px.</summary>
	public List<(float X, float Y, int Size)> Dots { get; } = new();

	float _lastX = -1f, _lastY = -1f;

	/// <summary>The share of the strips covered.</summary>
	public float Coverage
	{
		get
		{
			var covered = 0;
			foreach ( var a in Amount ) if ( a >= 1f ) covered++;
			return covered / (float)Segments;
		}
	}

	/// <summary>How thick it went on where it went on: 1 is one pass, more is lingering.</summary>
	public float Heaviness
	{
		get
		{
			var sum = 0f;
			var count = 0;
			foreach ( var a in Amount ) if ( a >= 1f ) { sum += a; count++; }
			return count == 0 ? 0f : sum / count;
		}
	}

	/// <summary>The nozzle at (x, y) for <paramref name="delta"/> seconds. Returns true when there's something new to draw.</summary>
	public bool Add( float x, float y, float delta, string tool )
	{
		var centre = (int)MathF.Floor( Math.Clamp( x, 0f, 0.999f ) * Segments );
		var brush = Math.Max( 0, CookKitchen.SauceBrush );
		var rate = delta / MathF.Max( 0.01f, CookKitchen.SauceSeconds );
		var crossed = false;
		for ( var i = centre - brush; i <= centre + brush; i++ )
		{
			if ( i < 0 || i >= Segments ) continue;
			var before = Amount[i];
			Amount[i] += i == centre ? rate : rate * 0.6f;
			if ( before < 1f && Amount[i] >= 1f ) crossed = true;
		}

		// a dot every little way along the stroke: a drizzle for a bottle, grains for a shaker, bits for a spoon
		var moved = MathF.Abs( x - _lastX ) + MathF.Abs( y - _lastY );
		var step = tool == "bottle" ? 0.02f : 0.035f;
		if ( Dots.Count < MaxDots && (_lastX < 0f || moved >= step) )
		{
			_lastX = x;
			_lastY = y;
			switch ( tool )
			{
				case "shaker":
					for ( var k = 0; k < 3; k++ )
						Dots.Add( (Math.Clamp( x + Game.Random.Float( -0.04f, 0.04f ), 0f, 1f ), Math.Clamp( y + Game.Random.Float( -0.18f, 0.18f ), 0f, 1f ), 3) );
					break;
				case "spoon":
					Dots.Add( (Math.Clamp( x + Game.Random.Float( -0.02f, 0.02f ), 0f, 1f ), Math.Clamp( y + Game.Random.Float( -0.12f, 0.12f ), 0f, 1f ), 7) );
					break;
				default:
					Dots.Add( (x, Math.Clamp( y, 0f, 1f ), 7) );
					break;
			}

			return true;
		}

		return crossed;
	}

	/// <summary>A new stroke: the next dot lands where the nozzle is, not joined to the last stroke.</summary>
	public void Lift() => _lastX = _lastY = -1f;
}

/// <summary>A drink at the fountain: the ticket's cup size, filled to the line.</summary>
public sealed class KitchenDrink
{
	public const float Line = 0.8f;
	public const float Foam = 0.03f;

	/// <summary>0 small, 1 medium, 2 large: what the ticket asks for.</summary>
	public int Size { get; init; }

	/// <summary>The cup under the nozzle, -1 for none yet.</summary>
	public int Cup { get; set; } = -1;

	public float Fill { get; set; }
	public bool Pouring { get; set; }
	public bool Done { get; set; }
	public bool Spilled { get; set; }
	public CookGrade Grade { get; set; }
	public RealTimeSince SinceGrade { get; set; }

	/// <summary>Bigger cups fill slower: a share of the cup a second.</summary>
	public float PourRate => 0.5f / (1f + 0.25f * Math.Max( 0, Cup ));

	public static string SizeName( int size ) => size switch { 0 => "Small", 1 => "Medium", _ => "Large" };
}

/// <summary>One dish on the ticket: its station items, its build, its drink.</summary>
public sealed class KitchenDish
{
	public DishRecipe Recipe { get; init; }
	public int Index { get; init; }

	/// <summary>What the build starts on: a station item (the toasted bun, the shell) or the recipe's plate.</summary>
	public KitchenItem BaseItem { get; set; }

	public string PlateLabel { get; set; }

	/// <summary>The build in the ticket's order (the grilled or fried layer and the toppings), bottom first.</summary>
	public List<string> Order { get; } = new();

	/// <summary>What's on the board so far, bottom first (wrong layers stay: they cost points).</summary>
	public List<string> Stack { get; } = new();

	/// <summary>The colour each stacked layer was drawn with (a charred patty stays dark).</summary>
	public List<string> StackColors { get; } = new();

	public List<KitchenItem> Items { get; } = new();
	public KitchenDrink Drink { get; set; }

	public bool NeedsBoard { get; init; }
	public bool BoardDone { get; set; }
	public CookGrade BoardGrade { get; set; }
	public int BoardErrors { get; set; }

	/// <summary>A sauce squeezed on as a board layer, by stack index (null for every other layer).</summary>
	public List<SauceMark> StackSauce { get; } = new();

	/// <summary>The counter (hot dog, fries): <see cref="Order"/> is the condiments the ticket asks for.</summary>
	public bool NeedsCounter { get; init; }

	/// <summary>The sausage is in its bun (the fries in their box).</summary>
	public bool InBun { get; set; }

	public bool CounterDone { get; set; }
	public CookGrade CounterGrade { get; set; }

	/// <summary>Every condiment put on at the counter, wanted or not.</summary>
	public Dictionary<string, SauceMark> Sauces { get; } = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The board or the counter: the lower half of the kitchen.</summary>
	public bool NeedsBuild => NeedsBoard || NeedsCounter;
	public bool BuildDone => NeedsBoard ? BoardDone : NeedsCounter ? CounterDone : true;

	/// <summary>The grilled or fried thing that goes into the bun or box at the counter.</summary>
	public KitchenItem CounterItem => NeedsCounter ? Items.FirstOrDefault( x => !x.Step.Base ) : null;

	public float CoverageOf( string label ) => Sauces.TryGetValue( label, out var mark ) ? mark.Coverage : 0f;

	/// <summary>Every station graded; sent to the host.</summary>
	public bool Finished { get; set; }

	public int Perfects { get; set; }
	public int Misses { get; set; }
	public FoodQuality Quality { get; set; }

	public bool BaseReady => BaseItem is null || BaseItem.Plated;

	/// <summary>The layer from a station with this label, if any.</summary>
	public KitchenItem LayerItem( string label )
	{
		foreach ( var item in Items )
			if ( !item.Step.Base && string.Equals( item.Label, label, StringComparison.OrdinalIgnoreCase ) ) return item;
		return null;
	}

	/// <summary>Each grade with what it was for, in ticket order, for the ticket and the results.</summary>
	public List<(string Label, CookGrade Grade)> Results()
	{
		var list = new List<(string, CookGrade)>();
		foreach ( var item in Items )
		{
			if ( item.Sides == 1 )
				list.Add( (item.Step.Base && item.Kind == CookStepKind.Grill ? $"{item.Label}, toasted" : item.Label, item.Grades[0]) );
			else
				for ( var i = 0; i < item.Sides; i++ )
					list.Add( ($"{item.Label}, side {i + 1}", item.Grades[i]) );
		}

		if ( NeedsBoard ) list.Add( ("Build", BoardGrade) );
		if ( NeedsCounter ) list.Add( (Order.Count > 0 ? string.Join( ", ", Order ) : "Toppings", CounterGrade) );
		if ( Drink is not null ) list.Add( ($"{KitchenDrink.SizeName( Drink.Size )} pour", Drink.Grade) );
		return list;
	}
}

/// <summary>
/// bongo.game: the cook panel's little kitchen (docs/jobs-cook-and-shops.md, "Built: kitchen mini-game").
/// 2026-12-10: "I was kind of hoping that the cooking mini game would be a bit more ... a little bit of a UI kind of
/// mini game for you to play". A ticket of one to three dishes (a city order's at once); each dish needs some of a
/// grill (flip each side when it's browned, then plate), a fryer (drop a basket, lift it golden), a drinks fountain
/// (the ticket's cup, hold to pour to the line) and the build board (stack the ticket's layers in order). Everything
/// on the heat keeps cooking while you work elsewhere, which is the game. Every grade is Perfect, Good or Miss; a dish
/// ends Perfect, Good or Burnt as before (<see cref="CookStation.QualityFor"/>), and the host gets the same counts.
/// Plain C#: the panel draws it and plays its cues. Ticks allocate nothing.
/// </summary>
public sealed class CookKitchen
{
	public const int GrillSlots = 4;
	public const int FryerBaskets = 2;

	/// <summary>A side or basket this far from done (1) is Perfect; <see cref="GoodBand"/> Good; past that a Miss.</summary>
	public const float PerfectBand = 0.12f;
	public const float GoodBand = 0.25f;

	/// <summary>Doneness stops here (charcoal).</summary>
	const float MaxDone = 1.6f;

	// ---- condiments by hand (the counter, and sauces on the board); graded on the cook's machine, set by the server ----

	[Title( "Cook: Sauce Perfect Coverage" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 350 ), Range( 0.1f, 1f ), Step( 0.05f )]
	[ConVar( "bongo.cook.sauce_perfect", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Share of the food a squeezed condiment must cover for a Perfect grade in the cook mini-game." )]
	public static float SaucePerfect { get; set; } = 0.85f;

	[Title( "Cook: Sauce Good Coverage" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 351 ), Range( 0.1f, 1f ), Step( 0.05f )]
	[ConVar( "bongo.cook.sauce_good", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Share of the food a squeezed condiment must cover for a Good grade (less is a Miss)." )]
	public static float SauceGood { get; set; } = 0.55f;

	[Title( "Cook: Sauce Seconds Per Strip" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 352 ), Range( 0.01f, 1f ), Step( 0.01f )]
	[ConVar( "bongo.cook.sauce_seconds", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Seconds the bottle must be over one of the food's 16 strips to cover it: higher means a slower, more careful squeeze." )]
	public static float SauceSeconds { get; set; } = 0.06f;

	[Title( "Cook: Sauce Brush Width" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 353 ), Range( 0, 4 ), Step( 1 )]
	[ConVar( "bongo.cook.sauce_brush", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Strips either side of the bottle that a squeeze also covers (of 16 across the food)." )]
	public static int SauceBrush { get; set; } = 1;

	[Title( "Cook: Sauce Drowned At" ), Group( "Gameplay" ), ServerSettings.Section( "Roleplay" ), Order( 354 ), Range( 0, 20 ), Step( 0.5f )]
	[ConVar( "bongo.cook.sauce_heavy", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "A condiment laid on this many times thicker than one pass is drowned and loses a grade. 0 turns it off." )]
	public static float SauceHeavy { get; set; } = 8f;

	/// <summary>A condiment's grade from how much it covers and how thick it went on.</summary>
	public static CookGrade GradeSauce( SauceMark mark )
	{
		var coverage = mark?.Coverage ?? 0f;
		var grade = coverage >= SaucePerfect ? CookGrade.Perfect : coverage >= SauceGood ? CookGrade.Good : CookGrade.Miss;
		if ( SauceHeavy > 0f && mark is not null && mark.Heaviness > SauceHeavy ) grade = Worse( grade );
		return grade;
	}

	static CookGrade Worse( CookGrade grade ) => grade == CookGrade.Perfect ? CookGrade.Good : CookGrade.Miss;

	public List<KitchenDish> Dishes { get; } = new();

	/// <summary>The city order this ticket is for, or 0.</summary>
	public int OrderNumber { get; init; }

	/// <summary>Bumped on every change the panel shows; with <see cref="Live"/> it drives the redraw.</summary>
	public int Version { get; private set; }

	/// <summary>Something is changing on its own (cooking, pouring, a grade word showing): redraw on a clock.</summary>
	public bool Live { get; private set; }

	public bool Pouring { get; private set; }

	/// <summary>Anything on the grill or in the oil: the sizzle plays.</summary>
	public bool Sizzling { get; private set; }

	/// <summary>The dish whose build is on the board.</summary>
	public int BoardIndex { get; set; } = -1;

	public Action<KitchenCue> OnCue;
	public Action<KitchenDish> OnDishDone;

	public bool AllDone
	{
		get
		{
			foreach ( var dish in Dishes )
				if ( !dish.Finished ) return false;
			return true;
		}
	}

	public bool Needs( CookStepKind kind )
	{
		foreach ( var dish in Dishes )
			if ( dish.Recipe.Has( kind ) ) return true;
		return false;
	}

	// ---- making a ticket ----

	public static CookKitchen Create( IReadOnlyList<DishRecipe> recipes, int orderNumber = 0 )
	{
		var kitchen = new CookKitchen { OrderNumber = orderNumber };
		for ( var i = 0; i < recipes.Count; i++ )
			kitchen.Dishes.Add( MakeDish( recipes[i], i ) );

		kitchen.BoardIndex = kitchen.Dishes.FindIndex( x => x.NeedsBuild );
		return kitchen;
	}

	static KitchenDish MakeDish( DishRecipe recipe, int index )
	{
		var board = recipe.Steps.FirstOrDefault( x => x.Kind == CookStepKind.Board );
		var counter = recipe.Steps.FirstOrDefault( x => x.Kind == CookStepKind.Counter );
		var dish = new KitchenDish { Recipe = recipe, Index = index, NeedsBoard = board is not null, NeedsCounter = board is null && counter is not null, PlateLabel = recipe.Plate };

		foreach ( var step in recipe.Steps )
		{
			if ( step.Kind is CookStepKind.Grill or CookStepKind.Fryer )
			{
				var sides = step.Kind == CookStepKind.Grill ? Math.Max( 1, step.Count ) : 1;
				var item = new KitchenItem { Dish = dish, Step = step, Done = new float[sides], Grades = new CookGrade[sides] };
				dish.Items.Add( item );
				if ( step.Base )
				{
					dish.BaseItem = item;
					dish.PlateLabel = step.Label;
				}
			}
			else if ( step.Kind == CookStepKind.Drink )
			{
				dish.Drink = new KitchenDrink { Size = Game.Random.Int( 0, 2 ) };
			}
		}

		if ( board is null )
		{
			// the counter: just the condiments the ticket asks for; the sausage or the fries isn't a layer
			if ( counter is not null )
				dish.Order.AddRange( recipe.Toppings.OrderBy( _ => Game.Random.Float() ).Take( Math.Clamp( counter.Count, 1, Math.Max( 1, recipe.Toppings.Length ) ) ) );

			return dish;
		}

		// the build: the toppings the ticket picks, and the station's layer (first, or on a bun anywhere low down)
		var toppings = recipe.Toppings.OrderBy( _ => Game.Random.Float() ).Take( Math.Min( board.Count, recipe.Toppings.Length ) ).ToList();
		dish.Order.AddRange( toppings );

		foreach ( var item in dish.Items )
		{
			if ( item.Step.Base ) continue;
			var at = dish.BaseItem is not null ? Game.Random.Int( 0, Math.Min( 2, dish.Order.Count ) ) : 0;
			dish.Order.Insert( at, item.Label );
		}

		return dish;
	}

	// ---- the clock ----

	/// <summary>Cooks what's on the heat and pours what's pouring. Call every frame; allocates nothing.</summary>
	public void Tick( float delta )
	{
		var live = false;
		var sizzling = false;

		foreach ( var dish in Dishes )
		{
			foreach ( var item in dish.Items )
			{
				if ( item.LastGrade != CookGrade.None && item.SinceGrade < 0.9f ) live = true;
				if ( !item.OnHeat ) continue;

				live = true;
				sizzling = true;

				var side = item.Side;
				item.Done[side] = MathF.Min( MaxDone, item.Done[side] + delta / MathF.Max( 0.5f, item.Step.Seconds ) );

				var done = item.Done[side];
				if ( !item.CuedReady && done >= 1f - PerfectBand )
				{
					item.CuedReady = true;
					Cue( KitchenCue.Ready );
				}

				// past Perfect: still a Good if you're quick
				if ( !item.CuedBurning && done >= 1f + PerfectBand )
				{
					item.CuedBurning = true;
					Cue( KitchenCue.Burning );
				}
			}

			var drink = dish.Drink;
			if ( drink is null ) continue;

			if ( drink.Done && drink.SinceGrade < 0.9f ) live = true;
			if ( !drink.Pouring ) continue;

			live = true;
			drink.Fill += delta * drink.PourRate;
			if ( drink.Fill >= 1.02f )
			{
				// over the rim: a mess, and a Miss
				drink.Fill = 1.02f;
				drink.Spilled = true;
				EndPour( dish, drink );
			}
		}

		Live = live;
		Sizzling = sizzling;
		Pouring = ActivePour() is not null;
	}

	KitchenDrink ActivePour()
	{
		foreach ( var dish in Dishes )
			if ( dish.Drink is { Pouring: true } drink ) return drink;
		return null;
	}

	// ---- grill and fryer ----

	/// <summary>The item in this grill slot or fryer basket, or null.</summary>
	public KitchenItem At( CookStepKind kind, int slot )
	{
		foreach ( var dish in Dishes )
			foreach ( var item in dish.Items )
				if ( item.Kind == kind && item.OnHeat && item.Slot == slot ) return item;
		return null;
	}

	/// <summary>The next item in this station's tray, or null.</summary>
	public KitchenItem NextWaiting( CookStepKind kind )
	{
		foreach ( var dish in Dishes )
			foreach ( var item in dish.Items )
				if ( item.Kind == kind && item.Waiting ) return item;
		return null;
	}

	public int SlotCount( CookStepKind kind ) => kind == CookStepKind.Fryer ? FryerBaskets : GrillSlots;

	/// <summary>An empty slot or basket was clicked: put the next waiting item there.</summary>
	public void ClickSlot( CookStepKind kind, int slot )
	{
		var item = At( kind, slot );
		if ( item is not null )
		{
			Tap( item );
			return;
		}

		var next = NextWaiting( kind );
		if ( next is null )
		{
			Cue( KitchenCue.Deny );
			return;
		}

		PutOn( next, slot );
	}

	/// <summary>A tray item was clicked: onto the first free slot.</summary>
	public void Place( KitchenItem item )
	{
		if ( item is null || !item.Waiting ) return;

		for ( var slot = 0; slot < SlotCount( item.Kind ); slot++ )
		{
			if ( At( item.Kind, slot ) is not null ) continue;
			PutOn( item, slot );
			return;
		}

		Cue( KitchenCue.Deny );
	}

	void PutOn( KitchenItem item, int slot )
	{
		item.Slot = slot;
		item.CuedReady = false;
		item.CuedBurning = false;
		Cue( KitchenCue.Place );
		Changed();
	}

	/// <summary>Clicking what's on the heat: flip to the next side, or plate it (lift the basket) after the last.</summary>
	public void Tap( KitchenItem item )
	{
		if ( item is null || !item.OnHeat ) return;

		var grade = GradeDone( item.Done[item.Side] );
		item.Grades[item.Side] = grade;
		item.LastGrade = grade;
		item.SinceGrade = 0;

		if ( item.Side < item.Sides - 1 )
		{
			item.Side++;
			item.CuedReady = false;
			item.CuedBurning = false;
			Cue( KitchenCue.Flip );
		}
		else
		{
			item.Plated = true;
			item.Slot = -1;
			Cue( grade == CookGrade.Miss ? KitchenCue.Wrong : KitchenCue.Plate );

			// out of the oil and straight into the box (the fries); a sausage waits to be put in its bun by hand
			if ( item.Dish.NeedsCounter && item.Kind == CookStepKind.Fryer && item == item.Dish.CounterItem )
			{
				item.Used = true;
				item.Dish.InBun = true;
			}
		}

		Changed();
		CheckDish( item.Dish );
	}

	public static CookGrade GradeDone( float done )
	{
		var off = MathF.Abs( done - 1f );
		return off <= PerfectBand ? CookGrade.Perfect : off <= GoodBand ? CookGrade.Good : CookGrade.Miss;
	}

	// ---- the board ----

	public KitchenDish BoardDish => BoardIndex >= 0 && BoardIndex < Dishes.Count ? Dishes[BoardIndex] : null;

	/// <summary>Why a layer can't go on now, or null.</summary>
	public string WhyNoLayer( KitchenDish dish )
	{
		if ( dish is null || dish.BoardDone ) return "Built.";
		if ( !dish.BaseReady ) return dish.BaseItem.Kind == CookStepKind.Fryer ? $"Fry the {dish.BaseItem.Label.ToLowerInvariant()} first." : $"Toast the {dish.BaseItem.Label.ToLowerInvariant()} first.";
		return null;
	}

	/// <summary>A bin was clicked: that layer goes on top, right or wrong.</summary>
	public void AddLayer( string label, string color )
	{
		var dish = BoardDish;
		if ( WhyNoLayer( dish ) is not null || dish.Stack.Count >= dish.Order.Count + 2 )
		{
			Cue( KitchenCue.Deny );
			return;
		}

		var layer = dish.LayerItem( label );
		if ( layer is not null && (!layer.Plated || layer.Used) )
		{
			// still on the heat, or already on the bun
			Cue( KitchenCue.Deny );
			return;
		}

		if ( layer is not null ) layer.Used = true;

		var at = dish.Stack.Count;
		dish.Stack.Add( label );
		dish.StackColors.Add( color );
		dish.StackSauce.Add( null );

		var right = at < dish.Order.Count && string.Equals( dish.Order[at], label, StringComparison.OrdinalIgnoreCase );
		Cue( right ? KitchenCue.Layer : KitchenCue.Wrong );
		Changed();
	}

	/// <summary>
	/// Lift the top layer back off the board (2026-12-14: "is there no way to like take the ingredients back
	/// off?"). A cooked layer (the patty) goes back to the tray to put on again; its sauce, if it was a squeeze, is gone.
	/// The grade is worked out from the finished stack, so a corrected build grades as if it had been right.
	/// A squeezed sauce can't be scraped back off ("the patty and the lettuce and stuff like that, but the
	/// condiments probably not"), so nothing under one comes off either.
	/// </summary>
	public void TakeOffLayer() => TakeOffLayerAt( BoardDish is { } d ? d.Stack.Count - 1 : -1 );

	/// <summary>
	/// Lift one layer out of the stack, wherever it is: the ones above drop down (2026-12-14: "my first instinct
	/// was to click on the red patty to remove it. So I think that's how I want it to work"). Not a sauce.
	/// </summary>
	public void TakeOffLayerAt( int at )
	{
		var dish = BoardDish;
		if ( !CanTakeOffLayerAt( dish, at ) )
		{
			Cue( KitchenCue.Deny );
			return;
		}

		var label = dish.Stack[at];
		dish.Stack.RemoveAt( at );
		if ( at < dish.StackColors.Count ) dish.StackColors.RemoveAt( at );
		if ( at < dish.StackSauce.Count ) dish.StackSauce.RemoveAt( at );

		// a cooked layer goes back to the tray (only if no copy of it is still on the stack)
		var layer = dish.LayerItem( label );
		if ( layer is not null && layer.Used && !dish.Stack.Contains( label, StringComparer.OrdinalIgnoreCase ) )
			layer.Used = false;

		Cue( KitchenCue.Place );
		Changed();
	}

	/// <summary>The board's top layer can come back off: something's on it, not finished, and the top isn't a sauce.</summary>
	public static bool CanTakeOffLayer( KitchenDish dish ) => dish is not null && CanTakeOffLayerAt( dish, dish.Stack.Count - 1 );

	/// <summary>That layer can come out: the board isn't finished and it's a solid layer, not a squeezed sauce.</summary>
	public static bool CanTakeOffLayerAt( KitchenDish dish, int at )
	{
		if ( dish is null || dish.BoardDone || at < 0 || at >= dish.Stack.Count ) return false;
		return !(at < dish.StackSauce.Count && dish.StackSauce[at] is not null) && !KitchenArt.IsSqueezed( dish.Stack[at] );
	}

	/// <summary>Why the build can't be finished yet, or null.</summary>
	public string WhyNotDone( KitchenDish dish )
	{
		var why = WhyNoLayer( dish );
		if ( why is not null ) return why;

		foreach ( var item in dish.Items )
			if ( !item.Step.Base && item.Kind is CookStepKind.Grill or CookStepKind.Fryer && !item.Used )
				return $"Put the {item.Label.ToLowerInvariant()} on first ({(item.Plated ? "ready" : item.OnHeat ? "cooking" : "not on the heat yet")}).";

		return dish.Stack.Count == 0 ? "Nothing on it yet." : null;
	}

	/// <summary>The build is done: graded on wrong, missing and extra layers.</summary>
	public void FinishBoard()
	{
		var dish = BoardDish;
		if ( WhyNotDone( dish ) is not null )
		{
			Cue( KitchenCue.Deny );
			return;
		}

		var errors = 0;
		var count = Math.Max( dish.Stack.Count, dish.Order.Count );
		for ( var i = 0; i < count; i++ )
		{
			if ( i >= dish.Stack.Count || i >= dish.Order.Count || !string.Equals( dish.Stack[i], dish.Order[i], StringComparison.OrdinalIgnoreCase ) )
				errors++;
		}

		// a sauce in the right place but squeezed on sloppily (too little of the bun covered, or drowned) is a mistake too
		for ( var i = 0; i < dish.StackSauce.Count && i < dish.Order.Count; i++ )
		{
			if ( dish.StackSauce[i] is { } sauce && string.Equals( dish.Stack[i], dish.Order[i], StringComparison.OrdinalIgnoreCase ) && GradeSauce( sauce ) == CookGrade.Miss )
				errors++;
		}

		dish.BoardErrors = errors;
		dish.BoardGrade = errors == 0 ? CookGrade.Perfect : errors == 1 ? CookGrade.Good : CookGrade.Miss;
		dish.BoardDone = true;
		Cue( dish.BoardGrade == CookGrade.Miss ? KitchenCue.Wrong : KitchenCue.Plate );

		NextBuild();
		Changed();
		CheckDish( dish );
	}

	/// <summary>The next board or counter waiting, if any.</summary>
	void NextBuild()
	{
		var next = Dishes.FindIndex( x => x.NeedsBuild && !x.BuildDone );
		if ( next >= 0 ) BoardIndex = next;
	}

	/// <summary>
	/// A sauce bottle touched the board's stack: the sauce goes on as the next layer (right or wrong, like a bin click)
	/// and returns its mark, which the rest of the stroke paints. Null when nothing can go on now.
	/// </summary>
	public SauceMark BeginBoardSauce( string label, string color )
	{
		var dish = BoardDish;
		if ( dish is null || !dish.NeedsBoard ) return null;

		var before = dish.Stack.Count;
		AddLayer( label, color );
		if ( dish.Stack.Count == before ) return null;

		var mark = new SauceMark { Label = label };
		dish.StackSauce[^1] = mark;
		return mark;
	}

	/// <summary>The nozzle over a sauce mark at (x, y) of the food, for <paramref name="delta"/> seconds.</summary>
	public void Paint( SauceMark mark, float x, float y, float delta, string tool )
	{
		if ( mark is not null && mark.Add( x, y, delta, tool ) )
			Changed();
	}

	// ---- the counter (hot dog, fries) ----

	/// <summary>Why the sausage can't go in its bun now, or null.</summary>
	public string WhyNotInBun( KitchenDish dish )
	{
		var item = dish?.CounterItem;
		if ( dish is null || item is null || dish.CounterDone ) return "Done.";
		if ( dish.InBun ) return "It's in already.";
		if ( !item.Plated ) return item.OnHeat ? $"The {item.Label.ToLowerInvariant()} is still cooking." : $"Grill the {item.Label.ToLowerInvariant()} first.";
		return null;
	}

	/// <summary>The grilled sausage into its bun.</summary>
	public void PutInBun( KitchenDish dish )
	{
		if ( WhyNotInBun( dish ) is not null )
		{
			Cue( KitchenCue.Deny );
			return;
		}

		dish.CounterItem.Used = true;
		dish.InBun = true;
		Cue( KitchenCue.Layer );
		Changed();
	}

	/// <summary>Why condiments can't go on at the counter now, or null.</summary>
	public string WhyNoCondiment( KitchenDish dish )
	{
		if ( dish is null || !dish.NeedsCounter || dish.CounterDone ) return "Done.";
		if ( dish.InBun ) return null;

		var item = dish.CounterItem;
		return item?.Kind == CookStepKind.Fryer ? "Fry the fries first." : $"Put the {item?.Label.ToLowerInvariant() ?? "food"} in the {dish.PlateLabel?.ToLowerInvariant() ?? "bun"} first.";
	}

	/// <summary>The condiment's mark at the counter, made the first time it touches the food. Null when it can't go on now.</summary>
	public SauceMark CounterSauce( KitchenDish dish, string label )
	{
		if ( WhyNoCondiment( dish ) is not null ) return null;

		if ( !dish.Sauces.TryGetValue( label, out var mark ) )
		{
			mark = new SauceMark { Label = label };
			dish.Sauces[label] = mark;
			Changed();
		}

		return mark;
	}

	/// <summary>The counter's finishing touch (the hot dog's wrap, the fries served): graded on the condiments.</summary>
	public void FinishCounter( KitchenDish dish )
	{
		if ( dish is null || !dish.NeedsCounter || dish.CounterDone || !dish.InBun )
		{
			Cue( KitchenCue.Deny );
			return;
		}

		// the worst of the wanted ones; a condiment the ticket didn't ask for costs a grade
		var grade = CookGrade.Perfect;
		foreach ( var wanted in dish.Order )
		{
			dish.Sauces.TryGetValue( wanted, out var mark );
			var g = GradeSauce( mark );
			if ( g > grade ) grade = g;
		}

		foreach ( var (label, mark) in dish.Sauces )
		{
			if ( !dish.Order.Contains( label, StringComparer.OrdinalIgnoreCase ) && mark.Coverage >= 0.15f )
				grade = Worse( grade );
		}

		dish.CounterGrade = grade;
		dish.CounterDone = true;
		Cue( grade == CookGrade.Miss ? KitchenCue.Wrong : KitchenCue.Plate );

		NextBuild();
		Changed();
		CheckDish( dish );
	}

	// ---- drinks ----

	/// <summary>The drink at the fountain: the first not poured.</summary>
	public KitchenDish DrinkDish
	{
		get
		{
			foreach ( var dish in Dishes )
				if ( dish.Drink is { Done: false } ) return dish;
			return null;
		}
	}

	/// <summary>The last drink poured, to keep showing its cup while its grade shows.</summary>
	public KitchenDish LastDrinkDish
	{
		get
		{
			KitchenDish last = null;
			foreach ( var dish in Dishes )
				if ( dish.Drink is { Done: true } ) last = dish;
			return last;
		}
	}

	public void ChooseCup( int size )
	{
		var drink = DrinkDish?.Drink;
		if ( drink is null || drink.Pouring || drink.Fill > 0f ) { Cue( KitchenCue.Deny ); return; }

		drink.Cup = Math.Clamp( size, 0, 2 );
		Cue( KitchenCue.Place );
		Changed();
	}

	public void StartPour()
	{
		var drink = DrinkDish?.Drink;
		if ( drink is null || drink.Cup < 0 || drink.Pouring ) { Cue( KitchenCue.Deny ); return; }

		drink.Pouring = true;
		Pouring = true;
		Live = true;
		Changed();
	}

	public void StopPour()
	{
		foreach ( var dish in Dishes )
			if ( dish.Drink is { Pouring: true } drink )
				EndPour( dish, drink );
	}

	void EndPour( KitchenDish dish, KitchenDrink drink )
	{
		drink.Pouring = false;
		Pouring = false;

		// the foam rises a little after you let go
		if ( !drink.Spilled ) drink.Fill = MathF.Min( 1.02f, drink.Fill + KitchenDrink.Foam );

		var off = MathF.Abs( drink.Fill - KitchenDrink.Line );
		var grade = drink.Spilled || drink.Fill > 1f ? CookGrade.Miss : off <= 0.04f ? CookGrade.Perfect : off <= 0.09f ? CookGrade.Good : CookGrade.Miss;

		// the wrong cup size costs a grade
		if ( drink.Cup != drink.Size && grade != CookGrade.Miss )
			grade = grade == CookGrade.Perfect ? CookGrade.Good : CookGrade.Miss;

		drink.Grade = grade;
		drink.Done = true;
		drink.SinceGrade = 0;
		Cue( KitchenCue.Poured );
		Changed();
		CheckDish( dish );
	}

	// ---- finishing ----

	void CheckDish( KitchenDish dish )
	{
		if ( dish is null || dish.Finished ) return;

		foreach ( var item in dish.Items )
			if ( !item.Plated ) return;

		if ( dish.NeedsBoard && !dish.BoardDone ) return;
		if ( dish.NeedsCounter && !dish.CounterDone ) return;
		if ( dish.Drink is { Done: false } ) return;

		var perfects = 0;
		var misses = 0;
		foreach ( var (_, grade) in dish.Results() )
		{
			if ( grade == CookGrade.Perfect ) perfects++;
			else if ( grade == CookGrade.Miss ) misses++;
		}

		dish.Perfects = perfects;
		dish.Misses = misses;
		dish.Quality = CookStation.QualityFor( dish.Recipe, perfects, misses );
		dish.Finished = true;

		Cue( KitchenCue.DishDone );
		OnDishDone?.Invoke( dish );
		Changed();
	}

	void Changed() => Version++;

	void Cue( KitchenCue cue ) => OnCue?.Invoke( cue );
}

/// <summary>The kitchen's flat colours, as CSS. The mockup (scratchpad cook-minigame/mockup.html) uses the same.</summary>
public static class KitchenArt
{
	/// <summary>Raw, done and charred colours of what goes on the heat.</summary>
	static (Color Raw, Color Done, Color Charred) Heat( string label ) => label switch
	{
		"Patty" => (Rgb( 214, 110, 118 ), Rgb( 122, 74, 44 ), Rgb( 38, 28, 24 )),
		"Sausage" => (Rgb( 226, 140, 128 ), Rgb( 168, 78, 46 ), Rgb( 40, 26, 22 )),
		"Beef" => (Rgb( 196, 96, 96 ), Rgb( 118, 70, 42 ), Rgb( 36, 26, 22 )),
		"Bun" => (Rgb( 240, 220, 170 ), Rgb( 214, 150, 70 ), Rgb( 60, 40, 28 )),
		"Shell" => (Rgb( 245, 226, 170 ), Rgb( 226, 168, 72 ), Rgb( 90, 58, 30 )),
		"Fries" => (Rgb( 243, 232, 170 ), Rgb( 230, 170, 60 ), Rgb( 92, 56, 26 )),
		_ => (Rgb( 220, 200, 180 ), Rgb( 160, 110, 70 ), Rgb( 40, 30, 24 )),
	};

	/// <summary>The colour of something on the heat this done: raw to browned at 1, then to charred by 1.4.</summary>
	public static string DoneColor( string label, float done )
	{
		var (raw, cooked, charred) = Heat( label );
		var c = done <= 1f ? Color.Lerp( raw, cooked, Math.Clamp( done, 0f, 1f ) ) : Color.Lerp( cooked, charred, Math.Clamp( (done - 1f) / 0.4f, 0f, 1f ) );
		return Css( c );
	}

	/// <summary>A topping's colour, or a plate's.</summary>
	public static string Layer( string label ) => Css( label switch
	{
		"Cheese" => Rgb( 244, 196, 48 ),
		"Lettuce" => Rgb( 122, 190, 84 ),
		"Tomato" => Rgb( 222, 70, 58 ),
		"Onion" => Rgb( 236, 220, 240 ),
		"Pickles" => Rgb( 110, 142, 58 ),
		"Ketchup" => Rgb( 200, 36, 28 ),
		"Mustard" => Rgb( 234, 194, 28 ),
		"Relish" => Rgb( 92, 156, 58 ),
		"Salsa" => Rgb( 210, 82, 44 ),
		"Sour cream" => Rgb( 246, 242, 230 ),
		"Salt" => Rgb( 230, 233, 238 ),
		"Cheese sauce" => Rgb( 240, 180, 40 ),
		"Chili" => Rgb( 142, 58, 30 ),
		"Hot dog bun" => Rgb( 222, 170, 98 ),
		"Fry box" => Rgb( 200, 55, 44 ),
		_ => Rgb( 200, 190, 180 ),
	} );

	/// <summary>How a condiment goes on by hand: "bottle" (squeezed, a drizzle), "shaker" (grains), "spoon" (bits), or null for a slice you place.</summary>
	public static string ToolOf( string label ) => label switch
	{
		"Ketchup" or "Mustard" or "Cheese sauce" or "Sour cream" => "bottle",
		"Salt" => "shaker",
		"Relish" or "Onion" or "Chili" or "Salsa" => "spoon",
		_ => null,
	};

	/// <summary>A board bin that's squeezed across the stack rather than clicked: the bottle sauces.</summary>
	public static bool IsSqueezed( string label ) => ToolOf( label ) == "bottle";

	/// <summary>How thick a layer is drawn, in px at 1080p: sauces thin, meat thick.</summary>
	public static int Thickness( string label ) => label switch
	{
		"Patty" => 18,
		"Sausage" => 16,
		"Beef" => 14,
		"Fries" => 18,
		"Ketchup" or "Mustard" or "Salt" or "Cheese sauce" or "Sour cream" => 6,
		"Cheese" => 7,
		_ => 10,
	};

	/// <summary>How wide a layer is drawn: the plate 140, meat a little narrower, leaves a little wider.</summary>
	public static int Width( string label ) => label switch
	{
		"Patty" or "Beef" => 124,
		"Sausage" => 150,
		"Fries" => 112,
		"Lettuce" => 138,
		"Cheese" => 130,
		"Ketchup" or "Mustard" or "Salt" or "Cheese sauce" or "Sour cream" or "Chili" => 110,
		_ => 126,
	};

	static Color Rgb( int r, int g, int b ) => new( r / 255f, g / 255f, b / 255f );

	static string Css( Color c ) => $"rgb({(int)(c.r * 255f)},{(int)(c.g * 255f)},{(int)(c.b * 255f)})";
}
