/// <summary>
/// Keys for the doors you own: attack locks the door you're looking at (or knocks on one you can't lock), alt attack unlocks it, reload
/// sells it. They lock and unlock your car the same way. Given to everyone with their loadout (RoleplaySystem.KeysPrefab). Ported from
/// sousou63/DarkRP (MIT).
/// </summary>
[Title( "Keys" )]
public sealed class KeysWeapon : MeleeWeapon
{
	const float TraceDistance = 220.0f;

	public KeysWeapon()
	{
		PrimaryAutomatic = false;
		SecondaryAutomatic = false;
		Damage = 0f;
		SwingForce = 0f;
	}

	public override bool CanSecondaryAttack() => NextSecondaryFire <= 0;

	public override void PrimaryAttack()
	{
		SetNextPrimaryFire( 0.3f );

		// a door you can't lock gets a knock instead (2026-12-14)
		var door = FindLookedDoor();
		if ( door.IsValid() && Owner.IsValid() && !door.CanControlLock( Owner ) )
		{
			SetNextPrimaryFire( RoleplayDoor.KnockCooldown );
			door.RequestKnock();
			return;
		}

		SetLookedLock( true );
	}

	public override void SecondaryAttack()
	{
		SetNextSecondaryFire( 0.3f );
		SetLookedLock( false );
	}

	/// <summary>The door in front of the holder, else their car (Vehicles/RpVehicle.cs).</summary>
	void SetLookedLock( bool locked )
	{
		var door = FindLookedDoor();
		if ( door.IsValid() )
		{
			door.RequestSetLocked( locked );
			return;
		}

		RpVehicle.FindLooked( this, TraceDistance )?.RequestSetLocked( locked );
	}

	protected override void Think()
	{
		base.Think();

		if ( !Input.Pressed( "reload" ) )
			return;

		var door = FindLookedDoor();
		if ( door.IsValid() && door.IsOwnedBy( Connection.Local ) )
			door.RequestSell();
	}

	/// <summary>The roleplay door in front of the holder, if any.</summary>
	public RoleplayDoor FindLookedDoor() => FindLookedDoor( this, TraceDistance );

	public static RoleplayDoor FindLookedDoor( BaseSandboxWeapon weapon, float distance )
	{
		var trace = weapon.Scene.Trace.Ray( weapon.AimRay, distance )
			.IgnoreGameObjectHierarchy( weapon.AimIgnoreRoot )
			.WithoutTags( "player" )
			.Run();

		if ( !trace.Hit )
			return null;

		for ( var current = trace.GameObject; current.IsValid(); current = current.Parent )
		{
			var door = current.GetComponent<RoleplayDoor>();
			if ( door.IsValid() )
				return door;
		}

		return null;
	}

	// keys don't swing at anything
	protected override void SwingEffects( ShotEffect shot ) { }
	protected override bool OnDrop() => false;
}
