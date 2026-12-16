using Sandbox.UI;

namespace Bongo.RP.UI;

/// <summary>
/// bongo: the cook panel's kitchen (docs/jobs-cook-and-shops.md, "Built: kitchen mini-game"). The game itself is
/// <see cref="CookKitchen"/>; this starts a ticket (one dish from the menu, or a city order's dishes), sends each
/// finished dish to the host, plays the cues and the sizzle, and shows the grades at the end. Since 2026-12-14 it also
/// does the hands-on part (2026-12-13: "make it more Papa's Pizzeria (grab a mustard bottle and squeeze it
/// over)"): press a bottle, shaker or spoon and drag it across the food; drag the grilled sausage into its bun; drag
/// the top bun (or the wrap) on to finish. A plain click does the same for the sausage and the finishing touch.
/// </summary>
public partial class CookPanel
{
	CookKitchen _kitchen;
	bool _resultsShown;
	RealTimeSince _sinceResults;

	/// <summary>The grades stay up this long, then the menu comes back.</summary>
	const float ResultsSeconds = 8f;

	// ---- starting ----

	void StartCook( DishRecipe recipe ) => StartTicket( [recipe], 0 );

	/// <summary>A city order's dishes, all on one ticket.</summary>
	void StartOrder( CookStation.OrderView order )
	{
		var recipes = order.Dishes.Select( FoodCatalog.Recipe ).Where( x => x is not null ).Take( CookStation.MaxTicketDishes ).ToList();
		if ( recipes.Count > 0 ) StartTicket( recipes, order.Number );
	}

	void StartTicket( IReadOnlyList<DishRecipe> recipes, int orderNumber )
	{
		if ( !_station.IsValid() ) return;

		var why = WhyCantCookTicket( recipes );
		if ( why is not null )
		{
			Notices.AddNotice( "block", Color.Orange, why, 3 );
			Sound.Play( "sounds/ui/ui.undo.sound" );
			return;
		}

		ResetHand();
		_kitchen = CookKitchen.Create( recipes, orderNumber );
		_kitchen.OnCue = PlayCue;
		_kitchen.OnDishDone = DishDone;
		_resultsShown = false;

		// a ticket left on the host by a lost cancel would block this one. When we are the host the calls run at
		// once, and a refusal (OnCookRefused) drops the kitchen mid-loop: stop sending then.
		var kitchen = _kitchen;
		_station.RequestCancelCook();
		foreach ( var recipe in recipes )
		{
			if ( _kitchen != kitchen ) break;
			_station.RequestStartCook( recipe.Dish );
		}

		Sound.Play( "sounds/ui/ui.select.sound" );
	}

	/// <summary>Every dish cookable, room in the warmer for all of them, and supplies for all of them together.</summary>
	string WhyCantCookTicket( IReadOnlyList<DishRecipe> recipes )
	{
		foreach ( var recipe in recipes )
		{
			var why = _station.WhyCantCook( recipe );
			if ( why is not null ) return recipes.Count > 1 ? $"{recipe.Title}: {why}" : why;
		}

		var room = CookStation.WarmerSize - _station.WarmerCount();
		if ( recipes.Count > room )
			return $"The warmer has room for {room} more dish{(room == 1 ? "" : "es")}.";

		var have = SupplyCrate.CountInReach( _station.WorldPosition, CookStation.SupplyReach );
		var short_ = FoodCatalog.Supplies
			.Where( s => recipes.Sum( r => r.Supplies.Count( x => x == s.Kind ) ) > have[s.Kind] )
			.Select( s => s.Title )
			.ToList();

		return short_.Count > 0 ? $"Not enough {CookStation.JoinAnd( short_ )} in reach for the whole ticket: order a crate (Supplies, above)." : null;
	}

	// ---- finishing ----

	void DishDone( KitchenDish dish )
	{
		if ( _station.IsValid() )
			_station.RequestFinishCook( dish.Recipe.Dish, dish.Perfects, dish.Misses );
	}

	void BackToMenu()
	{
		if ( _kitchen is not null && !_kitchen.AllDone && _station.IsValid() )
			_station.RequestCancelCook();

		_kitchen?.StopPour();
		ResetHand();
		_kitchen = null;
		_resultsShown = false;
		StopLoops();
		StateHasChanged();
	}

	void ServeOrder( int number )
	{
		if ( !_station.IsValid() ) return;
		_station.RequestServeOrder( number );
		BackToMenu();
	}

	/// <summary>Every frame while the kitchen is up: the clock, the sizzle, and the results' timeout.</summary>
	void UpdateKitchen()
	{
		if ( _kitchen is null ) return;

		_kitchen.Tick( Time.Delta );
		UpdateHand();
		UpdateLoops();

		if ( !_resultsShown && _kitchen.AllDone )
		{
			_resultsShown = true;
			_sinceResults = 0;
		}
		else if ( _resultsShown && _sinceResults > ResultsSeconds )
		{
			BackToMenu();
		}
	}

	// ---- sound ----

	void PlayCue( KitchenCue cue )
	{
		var sound = cue switch
		{
			KitchenCue.Place => "sounds/ui/ui.select.sound",
			KitchenCue.Flip => "sounds/ui/ui.weapon.switch.sound",
			KitchenCue.Plate or KitchenCue.Layer or KitchenCue.Poured => "sounds/ui/ui.spawn.sound",
			KitchenCue.Ready => "sounds/ui/ui.hover.sound",
			KitchenCue.Burning or KitchenCue.Wrong or KitchenCue.Deny => "sounds/ui/ui.undo.sound",
			KitchenCue.DishDone => "sounds/ui/ui.weapon.select.sound",
			KitchenCue.Squeeze => "bongo/sounds/cook_squeeze.sound",
			KitchenCue.Shake => "bongo/sounds/cook_shake.sound",
			_ => null,
		};

		if ( sound is not null ) Sound.Play( sound );
	}

	/// <summary>The engine's fire loop, quiet, from the stove while anything is on the heat: the sizzle.</summary>
	const string SizzleSound = "sounds/effects/fire/fire_burn_loop01.sound";

	/// <summary>The engine's water loop while pouring (it has no sound event: made here, as a UI sound).</summary>
	const string PourFile = "sounds/water/water-movement-loop.vsnd";

	SoundHandle _sizzle;
	SoundHandle _pour;
	static SoundEvent _pourEvent;
	static bool _pourFailed;

	void UpdateLoops()
	{
		if ( _kitchen is { Sizzling: true } && _station.IsValid() )
		{
			if ( _sizzle is null || _sizzle.IsStopped )
			{
				_sizzle = Sound.Play( SizzleSound, _station.WorldPosition + Vector3.Up * 40f );
				if ( _sizzle is not null ) _sizzle.Volume = 0.35f;
			}
		}
		else if ( _sizzle is not null )
		{
			_sizzle.Stop( 0.3f );
			_sizzle = null;
		}

		if ( _kitchen is { Pouring: true } )
		{
			if ( (_pour is null || _pour.IsStopped) && PourEvent() is { } pour )
			{
				_pour = Sound.Play( pour, _station.IsValid() ? _station.WorldPosition : Vector3.Zero );
				if ( _pour is not null ) _pour.Volume = 0.5f;
			}
		}
		else if ( _pour is not null )
		{
			_pour.Stop( 0.15f );
			_pour = null;
		}
	}

	void StopLoops()
	{
		_sizzle?.Stop( 0.3f );
		_sizzle = null;
		_pour?.Stop( 0.15f );
		_pour = null;
	}

	static SoundEvent PourEvent()
	{
		if ( _pourEvent is not null || _pourFailed ) return _pourEvent;

		var file = SoundFile.Load( PourFile );
		if ( file is null )
		{
			_pourFailed = true;
			return null;
		}

		_pourEvent = new SoundEvent { Sounds = new List<SoundFile> { file }, UI = true };
		return _pourEvent;
	}

	// ---- hands: condiments by drag, the sausage into its bun, the finishing touch ----

	enum Carry { None, IntoBun, Finish }

	Panel BoardTarget { get; set; }
	Panel CounterTarget { get; set; }
	Panel Hand { get; set; }

	/// <summary>The condiment in your hand (pressed on its bin, held while you drag), or null.</summary>
	string _tool;
	bool _toolOnBoard;
	SauceMark _stroke;
	RealTimeSince _sinceSquish;

	Carry _carry;
	int _carryDish = -1;
	Vector2 _pressAt;

	/// <summary>The board's central strip a sauce is squeezed across, of the board's 220 px.</summary>
	const float BoardSauceWidth = 150f / 220f;

	/// <summary>What the hand draws: the tool's kind, "sausage", "finish", or null.</summary>
	string HandKind => _tool is not null ? KitchenArt.ToolOf( _tool ) ?? "bottle" : _carry switch { Carry.IntoBun => "sausage", Carry.Finish => "finish", _ => null };

	KitchenDish CarryDish => _kitchen is not null && _carryDish >= 0 && _carryDish < _kitchen.Dishes.Count ? _kitchen.Dishes[_carryDish] : null;

	void ResetHand()
	{
		_tool = null;
		_stroke = null;
		_carry = Carry.None;
		_carryDish = -1;
	}

	/// <summary>Pressed a condiment's bin: it's in your hand until you let go.</summary>
	void BeginTool( string label, bool onBoard )
	{
		var dish = _kitchen?.BoardDish;
		if ( dish is null ) return;

		var why = onBoard ? (BinOff( dish, label ) ? "off" : null) : _kitchen.WhyNoCondiment( dish );
		if ( why is not null )
		{
			PlayCue( KitchenCue.Deny );
			return;
		}

		_tool = label;
		_toolOnBoard = onBoard;
		_stroke = null;
		_sinceSquish = 1f;
		PlayCue( KitchenCue.Place );
	}

	/// <summary>Pressed the sausage in the tray, or the finishing touch: carried until you let go (a click does it too).</summary>
	void BeginCarry( Carry what, KitchenDish dish )
	{
		if ( _kitchen is null || dish is null ) return;

		var ok = what switch
		{
			Carry.IntoBun => _kitchen.WhyNotInBun( dish ) is null,
			Carry.Finish => dish.NeedsBoard ? !dish.BoardDone && _kitchen.WhyNotDone( dish ) is null : dish.InBun && !dish.CounterDone,
			_ => false,
		};

		if ( !ok )
		{
			PlayCue( KitchenCue.Deny );
			return;
		}

		_kitchen.BoardIndex = dish.Index;
		_carry = what;
		_carryDish = dish.Index;
		_pressAt = Mouse.Position;
	}

	/// <summary>The bun on the counter was clicked: the sausage goes in if it's ready.</summary>
	void ClickCounterFood( KitchenDish dish )
	{
		if ( _kitchen is null || dish is null || dish.InBun || _carry != Carry.None ) return;
		if ( _kitchen.WhyNotInBun( dish ) is null ) _kitchen.PutInBun( dish );
	}

	// Letting go can reach us twice (the panel's handler, then the root): the first one does it.
	protected override void OnMouseUp( MousePanelEvent e )
	{
		base.OnMouseUp( e );
		OnRelease();
	}

	void OnRelease()
	{
		_kitchen?.StopPour();

		if ( _tool is not null )
		{
			_stroke?.Lift();
			_tool = null;
			_stroke = null;
		}

		if ( _carry == Carry.None ) return;

		var what = _carry;
		var dish = CarryDish;
		_carry = Carry.None;
		_carryDish = -1;
		if ( _kitchen is null || dish is null ) return;

		// dropped on the food, or just clicked
		var mouse = Mouse.Position;
		var target = dish.NeedsBoard ? BoardTarget : CounterTarget;
		var onIt = _kitchen.BoardDish == dish && target.IsValid() && target.IsInside( mouse );
		var click = mouse.Distance( _pressAt ) < 8f;
		if ( !onIt && !click ) return;

		if ( what == Carry.IntoBun )
		{
			_kitchen.PutInBun( dish );
		}
		else if ( dish.NeedsBoard )
		{
			_kitchen.BoardIndex = dish.Index;
			_kitchen.FinishBoard();
		}
		else
		{
			_kitchen.FinishCounter( dish );
		}
	}

	/// <summary>Every frame: the hand follows the mouse; a condiment over the food goes on.</summary>
	void UpdateHand()
	{
		var kind = HandKind;
		if ( kind is null ) return;

		var mouse = Mouse.Position;
		var scale = Panel.ScaleFromScreen;

		if ( Hand.IsValid() )
		{
			// the nozzle (or the middle of what's carried) at the cursor
			var (w, h, bottom) = kind switch
			{
				"bottle" => (24f, 70f, true),
				"shaker" => (24f, 44f, true),
				"spoon" => (30f, 46f, true),
				"sausage" => (96f, 20f, false),
				_ => (120f, 30f, false),
			};

			Hand.Style.Left = Length.Pixels( mouse.x * scale - w / 2f );
			Hand.Style.Top = Length.Pixels( mouse.y * scale - (bottom ? h : h / 2f) );
		}

		if ( _tool is null || _kitchen is null ) return;

		var target = _toolOnBoard ? BoardTarget : CounterTarget;
		if ( !target.IsValid() ) return;

		var rect = target.Box.Rect;
		if ( rect.Width <= 1f || rect.Height <= 1f ) return;

		float x, y;
		var pad = 16f / scale;
		if ( _toolOnBoard )
		{
			x = (mouse.x - (rect.Left + rect.Width / 2f)) / (rect.Width * BoardSauceWidth) + 0.5f;
			y = (mouse.y - rect.Top) / rect.Height;
		}
		else
		{
			x = (mouse.x - rect.Left) / rect.Width;
			y = (mouse.y - rect.Top) / rect.Height;
		}

		var inside = x >= 0f && x <= 1f && mouse.y >= rect.Top - pad && mouse.y <= rect.Bottom + pad;
		if ( !inside )
		{
			_stroke?.Lift();
			return;
		}

		if ( _stroke is null )
		{
			var dish = _kitchen.BoardDish;
			_stroke = _toolOnBoard ? _kitchen.BeginBoardSauce( _tool, KitchenArt.Layer( _tool ) ) : _kitchen.CounterSauce( dish, _tool );
			if ( _stroke is null )
			{
				_tool = null;
				PlayCue( KitchenCue.Deny );
				return;
			}
		}

		_kitchen.Paint( _stroke, x, Math.Clamp( y, 0f, 1f ), Time.Delta, kind );

		var every = kind == "bottle" ? 0.36f : 0.48f;
		if ( _sinceSquish > every )
		{
			_sinceSquish = 0;
			PlayCue( kind == "bottle" ? KitchenCue.Squeeze : KitchenCue.Shake );
		}
	}

	/// <summary>A squeezed strip: solid once covered, faint before.</summary>
	static float SegmentOpacity( float amount ) => amount >= 1f ? 1f : amount <= 0f ? 0f : 0.15f + 0.55f * amount;

	/// <summary>The finishing touch's colour: the top bun matches the toasted bottom one, a wrap is paper, the fries' box red.</summary>
	static string FinishColor( KitchenDish dish ) => dish.Recipe.Finish switch
	{
		"Top bun" => BaseColor( dish ),
		"Serve" => KitchenArt.Layer( "Fry box" ),
		_ => "rgb(239,230,210)",
	};

	string CarryColor()
	{
		var dish = CarryDish;
		if ( dish is null ) return "white";
		return _carry == Carry.IntoBun && dish.CounterItem is { } item ? KitchenArt.DoneColor( item.Label, item.Doneness ) : FinishColor( dish );
	}

	string CarryLabel() => CarryDish?.Recipe.Finish ?? "";

	/// <summary>A counter bin's small line before it's used.</summary>
	static string ToolHint( string label ) => KitchenArt.ToolOf( label ) switch
	{
		// short enough for one line of the tile (the "Hold, ..." versions wrapped out of it, 2026-12-14)
		"shaker" => "Shake across",
		"spoon" => "Spoon across",
		_ => "Squeeze across",
	};

	/// <summary>A wanted condiment on the ticket: covered enough (struck through), on but thin, or not yet.</summary>
	static string CondimentLineClass( KitchenDish dish, string label )
	{
		var coverage = dish.CoverageOf( label );
		return coverage >= CookKitchen.SauceGood ? "ok" : coverage > 0f ? "next" : "";
	}

	// ---- drawing helpers ----

	static string GradeWord( CookGrade grade ) => grade == CookGrade.None ? "" : grade.ToString();

	static string GradeClass( CookGrade grade ) => grade == CookGrade.None ? "" : grade.ToString().ToLowerInvariant();

	/// <summary>The grade word over a slot: shown briefly after a flip.</summary>
	static CookGrade Flash( KitchenItem item ) => item.LastGrade != CookGrade.None && item.SinceGrade < 0.9f ? item.LastGrade : CookGrade.None;

	/// <summary>The worst of an item's grades so far, for the ticket.</summary>
	static CookGrade Worst( KitchenItem item )
	{
		var worst = CookGrade.None;
		foreach ( var grade in item.Grades )
			if ( grade > worst ) worst = grade;
		return item.Plated ? worst : CookGrade.None;
	}

	static string ShapeClass( KitchenItem item ) => item.Label.ToLowerInvariant();

	/// <summary>
	/// The flip, seen from above (2026-12-14: "it could like actually flip ... roll"): for <see cref="FlipSeconds"/>
	/// after a flip the food squashes flat across its width and back, as if it rolled over. Empty otherwise.
	/// </summary>
	static string FlipStyle( KitchenItem item )
	{
		if ( item.Kind != CookStepKind.Grill || !item.OnHeat || item.Side == 0 || item.SinceGrade >= FlipSeconds ) return "";
		var t = (float)item.SinceGrade / FlipSeconds;
		var y = MathF.Max( 0.04f, MathF.Abs( MathF.Cos( t * MathF.PI ) ) );
		return $" transform: scale( 1, {y.ToString( "0.###", System.Globalization.CultureInfo.InvariantCulture )} );";
	}

	const float FlipSeconds = 0.32f;

	/// <summary>
	/// How dark the grill marks are on the side facing up, 0 to 1: a grilled meat (patty, sausage, beef, not a bun)
	/// shows the marks of the side it was last cooked on, once that side is flipped up. Before the first flip the up
	/// side is raw, so none.
	/// </summary>
	static float GrillMarks( KitchenItem item )
	{
		if ( item.Kind != CookStepKind.Grill || item.Step.Base || item.Sides < 2 ) return 0f;
		var up = item.Side - 1;
		if ( up < 0 ) up = item.Sides - 1;
		up = Math.Min( up, item.Sides - 1 );
		if ( item.Side == 0 && item.Done[up] <= 0f ) return 0f;
		return Math.Clamp( (item.Done[up] - 0.25f) / 0.6f, 0f, 1f );
	}

	/// <summary>Where 0 to 1.5 doneness sits on a slot's meter, in %.</summary>
	static string MeterLeft( float done ) => Css( Math.Clamp( done / 1.5f, 0f, 1f ) * 100f );

	/// <summary>"Patty, side 1 of 2", "In the oil", "Ready".</summary>
	static string ItemState( KitchenItem item )
	{
		if ( item.Plated ) return item.Used ? "On the board" : "Ready";
		if ( item.OnHeat ) return item.Sides > 1 ? $"Side {item.Side + 1} of {item.Sides}" : item.Kind == CookStepKind.Fryer ? "In the oil" : "Toasting";
		return item.Kind == CookStepKind.Fryer ? "Waiting" : "In the tray";
	}

	/// <summary>Which of the ticket's dishes an item is for, when there's more than one.</summary>
	string ForWhich( KitchenDish dish ) => _kitchen.Dishes.Count > 1 ? $"{dish.Index + 1}. {dish.Recipe.Title}" : dish.Recipe.Title;

	/// <summary>The colour of a station layer as it was plated, or of a topping.</summary>
	static string LayerColor( KitchenDish dish, string label )
	{
		var item = dish.LayerItem( label );
		return item is not null ? KitchenArt.DoneColor( item.Label, item.Doneness ) : KitchenArt.Layer( label );
	}

	static string BaseColor( KitchenDish dish ) => dish.BaseItem is not null ? KitchenArt.DoneColor( dish.BaseItem.Label, dish.BaseItem.Doneness ) : KitchenArt.Layer( dish.PlateLabel );

	/// <summary>A ticket build line: done right, done wrong, next, or to come.</summary>
	static string OrderLineClass( KitchenDish dish, int i )
	{
		if ( i < dish.Stack.Count ) return string.Equals( dish.Stack[i], dish.Order[i], StringComparison.OrdinalIgnoreCase ) ? "ok" : "bad";
		return i == dish.Stack.Count && !dish.BoardDone ? "next" : "";
	}

	static string QualityClass( FoodQuality quality ) => quality switch { FoodQuality.Perfect => "perfect", FoodQuality.Burnt => "burnt", _ => "" };

	static string QualityNote( KitchenDish dish ) => dish.Quality switch
	{
		FoodQuality.Perfect => "Every grade Perfect: heals 20% more, pays 20% more on orders.",
		FoodQuality.Burnt => "Two misses or more: burnt. Heals half; orders won't take it.",
		_ => "Into the warmer.",
	};

	/// <summary>Bins on the board: the dish's station layers first, then every topping it can have.</summary>
	static IEnumerable<string> Bins( KitchenDish dish )
	{
		foreach ( var item in dish.Items )
			if ( !item.Step.Base ) yield return item.Label;

		foreach ( var topping in dish.Recipe.Toppings )
			yield return topping;
	}

	/// <summary>A bin's small line: where a station layer is, or nothing for a topping.</summary>
	static string BinState( KitchenDish dish, string label )
	{
		var item = dish.LayerItem( label );
		if ( item is null ) return "";
		if ( item.Used ) return "Used";
		if ( item.Plated ) return $"Ready, {Worst( item ).ToString().ToLowerInvariant()}";
		return item.OnHeat ? (item.Kind == CookStepKind.Fryer ? "Frying" : "Cooking") : "Not on yet";
	}

	static bool BinOff( KitchenDish dish, string label )
	{
		if ( dish.BoardDone || !dish.BaseReady ) return true;
		var item = dish.LayerItem( label );
		return item is not null && (!item.Plated || item.Used);
	}

	/// <summary>The station's one-line hint.</summary>
	string StationHint( CookStepKind kind )
	{
		switch ( kind )
		{
			case CookStepKind.Grill:
				if ( _kitchen.Dishes.Any( x => x.NeedsCounter && _kitchen.WhyNotInBun( x ) is null ) ) return "Drag the sausage into its bun.";
				return _kitchen.NextWaiting( kind ) is not null ? "Click a slot to put the next one on." : "Click to flip when browned, again to plate.";
			case CookStepKind.Fryer:
				return _kitchen.NextWaiting( kind ) is not null ? "Click a basket to drop it." : "Lift it when it's golden.";
			case CookStepKind.Drink:
				var drink = _kitchen.DrinkDish?.Drink;
				if ( drink is null ) return "Poured.";
				return drink.Cup < 0 ? $"A {KitchenDrink.SizeName( drink.Size ).ToLowerInvariant()} cup." : "Let go at the line.";
			default:
				return "";
		}
	}

	/// <summary>Cup sizes in px at 1080p: width, height.</summary>
	static (int W, int H) CupSize( int size ) => size switch { 0 => (36, 56), 1 => (44, 68), _ => (52, 80) };

	/// <summary>The fountain's box in px (the .fountain size in the scss): the cup stands at the bottom, centred.</summary>
	const int FountainWidth = 100;
	const int FountainHeight = 116;
}
