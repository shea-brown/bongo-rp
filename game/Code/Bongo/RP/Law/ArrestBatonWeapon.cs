/// <summary>
/// The arrest baton, carried by Civil Protection and the Police Chief (their .jobdef StartingItems).
/// A swing that lands on a wanted player arrests them (LawSystem.TryArrest): jail, and a bounty for
/// the officer. It never does damage, so hitting anyone else only gets a message. The same shape as
/// KeysWeapon and LockpickWeapon; prefab bongo/rp/weapons/arrest_baton.prefab.
///
/// Its model is a police baton from sbox.game (<see cref="ArrestBatonModel"/>), shown in place of the crowbar once
/// the package loads. Held and loose, the prefabs do it (<see cref="ArrestBatonCloudModel"/>). In first person there is
/// no baton view model with arms and animations, so this keeps the crowbar's (its swing, its arms), hides the crowbar
/// mesh and puts the baton in the view model's right hand (<see cref="DressViewModel"/>).
/// </summary>
[Title( "Arrest Baton" )]
public sealed class ArrestBatonWeapon : MeleeWeapon
{
	/// <summary>Host check on the reported hit: the swing reaches Range (128), plus lag and body size.</summary>
	const float MaxArrestDistance = 220f;

	public ArrestBatonWeapon()
	{
		PrimaryAutomatic = false;
		SecondaryAutomatic = false;
		Damage = 0f;
		SwingForce = 0f;
	}

	/// <summary>Owning client: MeleeWeapon's swing trace, without the bullet; a player hit goes to the host.</summary>
	public override void PrimaryAttack()
	{
		var trace = Scene.Trace.Ray( AimRay, Range )
			.IgnoreGameObjectHierarchy( AimIgnoreRoot )
			.WithoutTags( "playercontroller" )
			.UseHitboxes();

		var tr = trace.Run();
		if ( !tr.Hit )
			tr = trace.Radius( SwingRadius ).Run();

		SetNextPrimaryFire( tr.GameObject.IsValid() ? SwingDelay : MissSwingDelay );
		SwingEffects( new ShotEffect( tr.HitPosition, tr.Hit, tr.Normal, tr.GameObject, tr.Surface ) );
		KickView();

		var target = tr.GameObject.IsValid() ? tr.GameObject.GetComponentInParent<Player>( true ) : null;
		if ( target.IsValid() && target != Owner )
			RequestArrest( target.GameObject );
	}

	[Rpc.Host]
	void RequestArrest( GameObject targetObject )
	{
		var officer = Owner;
		if ( !officer.IsValid() || Rpc.Caller != officer.Network.Owner || !targetObject.IsValid() )
			return;

		var target = targetObject.GetComponent<Player>();
		if ( !target.IsValid() || officer.WorldPosition.Distance( target.WorldPosition ) > MaxArrestDistance )
			return;

		LawSystem.TryArrest( officer, target );
	}

	// police keep their baton
	protected override bool OnDrop() => false;

	/// <summary>Show the baton in first person, on the crowbar's arms and swing. Off: the crowbar view model as it is.</summary>
	[Property, Group( "Baton model" )] public bool BatonInViewModel { get; set; } = true;

	/// <summary>The view model bone the baton hangs from (falls back to hand_R).</summary>
	[Property, Group( "Baton model" )] public string ViewModelHoldBone { get; set; } = "hold_R";

	/// <summary>
	/// Where the baton sits on that bone. A first guess, not yet seen (2026-12-13): the grip (the short end, just past
	/// the side handle, z about +4.5 in the model, +9 at scale 2) on the bone, the long end along the bone's -Z.
	/// Applied every frame, so it can be tuned from the inspector in play.
	/// </summary>
	[Property, Group( "Baton model" )] public Vector3 ViewBatonOffset { get; set; } = new( 0f, 0f, -9f );

	[Property, Group( "Baton model" )] public Angles ViewBatonAngles { get; set; }

	GameObject _dressedViewModel;
	GameObject _viewBaton;

	protected override void OnStart()
	{
		base.OnStart();
		ArrestBatonModel.Preload();
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		var viewModel = ViewModel;
		if ( !viewModel.IsValid() ) return;

		if ( viewModel != _dressedViewModel )
			DressViewModel( viewModel );

		if ( _viewBaton.IsValid() )
			_viewBaton.LocalTransform = new Transform( ViewBatonOffset, ViewBatonAngles.ToRotation(), ArrestBatonModel.Scale );
	}

	/// <summary>
	/// Owner: hides the crowbar in the view model and hangs the baton on its hold bone. The crowbar's renderer keeps
	/// animating with no layer to draw on (the arms bone-merge to it, so it can't be switched off), and the baton draws
	/// on the overlay layer as view models do. Waits (tried again each frame) until the model has loaded.
	/// </summary>
	void DressViewModel( GameObject viewModel )
	{
		if ( !BatonInViewModel ) return;

		var model = ArrestBatonModel.Loaded;
		if ( model is null )
		{
			ArrestBatonModel.Preload();
			return;
		}

		var crowbar = viewModel.GetComponentInChildren<ViewModel>( true )?.Renderer;
		if ( !crowbar.IsValid() ) return;

		var bone = crowbar.GetBoneObject( ViewModelHoldBone ) ?? crowbar.GetBoneObject( "hand_R" );
		if ( !bone.IsValid() ) return;

		_dressedViewModel = viewModel;

		crowbar.RenderOptions.Game = false;
		crowbar.RenderOptions.Overlay = false;

		_viewBaton = new GameObject( bone, true, "arrest_baton_view" );
		_viewBaton.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		_viewBaton.LocalTransform = new Transform( ViewBatonOffset, ViewBatonAngles.ToRotation(), ArrestBatonModel.Scale );

		var renderer = _viewBaton.Components.Create<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
	}
}
