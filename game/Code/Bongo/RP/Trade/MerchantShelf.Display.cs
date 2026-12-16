/// <summary>
/// What a merchant shelf looks like on each client: one of the item on every stocked slot, centred in the slot, scaled
/// to fill it and slowly turning (2026-12-14: "I think maybe it should just display one of the guns, but like
/// maybe slowly rotating in the middle of the shelf space so that people can see what it is"), a label at the board's
/// front edge (name, price, how many; LOW STOCK in orange; nothing on an empty slot), and the owner's name over the
/// top ("Closed" while they're away). Local objects under the shelf, never networked; rebuilt when the stock or the
/// layout changes, and every peer turns its own items (<c>bongo.shelf.spin_speed</c>).
/// </summary>
public sealed partial class MerchantShelf
{
	static readonly Color LabelColor = Color.White;
	static readonly Color LowColor = new( 1f, 0.66f, 0.2f );

	/// <summary>How much of a slot the turning item may fill: of its width or depth (the circle it sweeps), and of its clear height.</summary>
	const float DisplayFillAcross = 0.9f;
	const float DisplayFillHeight = 0.62f;
	const float DisplayMaxScale = 3f;

	GameObject _displayRoot;
	readonly List<GameObject> _spinners = new();
	TextRenderer _header;
	int _displayHash;
	RealTimeSince _sinceHeader;
	string _headerText;

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;

		var geoms = Geometry;
		var hash = HashCode.Combine( StockText, geoms.Count, FrontYaw, TradeRules.LowStock );
		if ( hash != _displayHash || !_displayRoot.IsValid() )
		{
			_displayHash = hash;
			RebuildDisplay( geoms );
		}

		Spin();

		if ( _sinceHeader > 1f || !_header.IsValid() )
		{
			_sinceHeader = 0;
			RefreshHeader( geoms );
		}
	}

	protected override void OnDestroy()
	{
		_displayRoot?.Destroy();
		_spinners.Clear();
		base.OnDestroy();
	}

	GameObject LocalChild( GameObject parent, string name )
	{
		var go = new GameObject( parent, true, name );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		return go;
	}

	/// <summary>The turn every item on the shelf has now: side on (barrel along the shelf) at 0, then round about the vertical.</summary>
	Rotation DisplayTurn()
	{
		var speed = TradeRules.SpinSpeed;
		var angle = speed == 0f ? 0f : (Time.Now * speed) % 360f;
		return Rotation.FromYaw( FrontYaw + 90f + angle );
	}

	void Spin()
	{
		if ( _spinners.Count == 0 ) return;

		var turn = DisplayTurn();
		foreach ( var pivot in _spinners )
			if ( pivot.IsValid() ) pivot.LocalRotation = turn;
	}

	void RebuildDisplay( IReadOnlyList<SlotGeom> geoms )
	{
		_displayRoot?.Destroy();
		_spinners.Clear();
		_displayRoot = LocalChild( GameObject, "Shelf display" );
		_displayRoot.LocalTransform = global::Transform.Zero;

		var slots = Slots;
		var front = LocalFront;
		var turn = DisplayTurn();

		for ( var i = 0; i < geoms.Count && i < slots.Count; i++ )
		{
			var g = geoms[i];
			var slot = slots[i];
			if ( slot.IsEmpty ) continue;

			var low = IsLow( slot );
			var title = ItemCatalog.TitleOf( slot.Id );
			var text = $"{title}  {MoneyFormatter.Format( slot.Price )}\n{(low ? "LOW STOCK · " : "")}{slot.Count} left";
			AddLabel( _displayRoot, g, front, text, low ? LowColor : LabelColor );

			var model = TradeRules.DisplayModelFor( slot.Id );
			if ( model is null ) continue;

			// fit the circle it sweeps as it turns (its bounds' horizontal diagonal) into the slot's width and depth,
			// and its height into the slot's clear height; small things (a pistol) come out bigger than life
			var size = model.Bounds.Size;
			var sweep = MathF.Max( 0.1f, MathF.Sqrt( size.x * size.x + size.y * size.y ) );
			var scale = MathF.Min( MathF.Min( g.Width, g.Depth ) * DisplayFillAcross / sweep, g.Height * DisplayFillHeight / MathF.Max( 0.1f, size.z ) );
			scale = Math.Clamp( scale, 0.05f, DisplayMaxScale );

			// a pivot in the middle of the slot's space turns; the model hangs from it by its bounds' centre
			var pivot = LocalChild( _displayRoot, title );
			pivot.LocalPosition = g.Base + Vector3.Up * (g.Height * 0.5f + 0.5f);
			pivot.LocalRotation = turn;

			var item = LocalChild( pivot, title );
			item.LocalScale = Vector3.One * scale;
			item.LocalPosition = -model.Bounds.Center * scale;

			var renderer = item.Components.Create<ModelRenderer>();
			renderer.Model = model;

			_spinners.Add( pivot );
		}
	}

	void AddLabel( GameObject parent, SlotGeom g, Vector3 front, string text, Color color )
	{
		var go = LocalChild( parent, "Slot label" );
		go.LocalPosition = g.Base + front * (g.Depth / 2f + 1.5f) + Vector3.Up * 2.5f;

		var label = go.Components.Create<TextRenderer>();
		label.Billboard = TextRenderer.BillboardMode.YOnly;
		label.Scale = 0.045f;
		label.TextScope = new TextRendering.Scope( text, color, 32, "Poppins", 700 )
		{
			Outline = new TextRendering.Outline { Enabled = true, Size = 4, Color = Color.Black.WithAlpha( 0.9f ) }
		};
	}

	void RefreshHeader( IReadOnlyList<SlotGeom> geoms )
	{
		var text = OwnerOnline ? $"{OwnerName}'s shelf" : $"{OwnerName}'s shelf\nClosed: owner away";
		if ( _header.IsValid() && text == _headerText ) return;
		_headerText = text;

		if ( !_header.IsValid() )
		{
			var go = LocalChild( GameObject, "Shelf header" );
			_header = go.Components.Create<TextRenderer>();
			_header.Billboard = TextRenderer.BillboardMode.YOnly;
			_header.Scale = 0.06f;
		}

		var model = GameObject.GetComponent<ModelRenderer>()?.Model;
		var top = Assembled ? AssembledHeight( Rungs ) : model?.Bounds.Maxs.z ?? (geoms.Count > 0 ? geoms[^1].Base.z + geoms[^1].Height : 60f);
		_header.GameObject.LocalPosition = Vector3.Up * (top + 8f);

		_header.TextScope = new TextRendering.Scope( text, OwnerOnline ? Color.White : LowColor, 36, "Poppins", 700 )
		{
			Outline = new TextRendering.Outline { Enabled = true, Size = 4, Color = Color.Black.WithAlpha( 0.9f ) }
		};
	}
}
