using Sandbox.UI;

/// <summary>
/// bongo.game: the roleplay side of the player. The state lives on PlayerData (it outlives this
/// object); this is the client's door to it (host RPCs) plus what a live body needs when a job
/// changes: weapons and clothes. Ported from sousou63/DarkRP (MIT).
/// </summary>
public sealed partial class Player
{
	public int Money => PlayerData?.Money ?? 0;
	public string JobTitle => PlayerData?.JobTitle ?? PlayerData.DefaultJobTitle;
	public JobDefinition CurrentJob => PlayerData?.CurrentJob ?? JobDefinition.GetDefault();

	/// <summary>The RP name, or the Steam name without one.</summary>
	public string RpName => PlayerData?.DisplayName ?? Network.Owner?.DisplayName ?? "Unknown";

	public bool IsGovernment => CurrentJob?.IsGovernment == true;
	public bool CanLockpick => CurrentJob?.CanLockpick == true;

	[Rpc.Host]
	public void RequestSetJob( string resourcePath )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		var definition = JobDefinition.Get( resourcePath );
		if ( definition is null ) return;

		if ( !RoleplaySystem.TryChangeJob( PlayerData, definition, false, out var reason ) && !string.IsNullOrEmpty( reason ) )
			Notices.SendNotice( Network.Owner, "block", Color.Red, reason, 3 );
	}

	[Rpc.Host]
	public void RequestDropMoney( int amount )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		TryDropMoney( amount );
	}

	/// <summary>Host: takes the money and drops it as a stack in front of the player.</summary>
	public bool TryDropMoney( int amount )
	{
		if ( !Networking.IsHost || Network.Owner is null || !PlayerData.IsValid() ) return false;

		if ( amount <= 0 )
		{
			Notices.SendNotice( Network.Owner, "block", Color.Red, "Enter a valid amount to drop.", 3 );
			return false;
		}

		if ( !PlayerData.TryTakeMoney( amount ) )
		{
			Notices.SendNotice( Network.Owner, "block", Color.Red, "You don't have enough money.", 3 );
			return false;
		}

		if ( MoneyStack.TrySpawn( this, amount ) )
			return true;

		PlayerData.GiveMoney( amount );
		Notices.SendNotice( Network.Owner, "block", Color.Red, "Unable to drop money right now.", 3 );
		return false;
	}

	[Rpc.Host]
	public void RequestSetRpName( string roleplayName )
	{
		if ( Rpc.Caller != Network.Owner || !PlayerData.IsValid() ) return;

		if ( PlayerData.TrySetRoleplayName( roleplayName, out var error ) )
			Notices.SendNotice( Network.Owner, "person", Color.Green, $"RP name updated to {PlayerData.RoleplayName}.", 3 );
		else
			Notices.SendNotice( Network.Owner, "block", Color.Red, error, 3 );
	}

	[Rpc.Host]
	public void RequestBuyWeapon( string prefabPath )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		ShopCatalog.TryBuyWeapon( this, prefabPath );
	}

	[Rpc.Host]
	public void RequestBuyAmmo( string prefabPath )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		ShopCatalog.TryBuyAmmo( this, prefabPath );
	}

	[Rpc.Host]
	public void RequestBuyPrinter( string definitionPath )
	{
		if ( Rpc.Caller != Network.Owner ) return;
		ShopCatalog.TryBuyPrinter( this, definitionPath );
	}

	/// <summary>
	/// Host: swaps the weapons one job hands out for another's. The Sandbox defaults and anything bought stay.
	/// </summary>
	internal void ApplyJobItems( JobDefinition previous, JobDefinition next )
	{
		if ( !Networking.IsHost ) return;

		var inventory = GetComponent<PlayerInventory>();
		if ( !inventory.IsValid() ) return;

		var keep = next?.StartingItems ?? [];
		foreach ( var path in previous?.StartingItems ?? [] )
		{
			if ( keep.Contains( path, StringComparer.OrdinalIgnoreCase ) )
				continue;

			foreach ( var weapon in inventory.Weapons.Where( x => string.Equals( x.GameObject.PrefabInstanceSource, path, StringComparison.OrdinalIgnoreCase ) ).ToList() )
				inventory.Remove( weapon );
		}

		foreach ( var path in keep )
		{
			if ( string.IsNullOrWhiteSpace( path ) )
				continue;

			if ( inventory.Weapons.Any( x => string.Equals( x.GameObject.PrefabInstanceSource, path, StringComparison.OrdinalIgnoreCase ) ) )
				continue;

			inventory.Pickup( path, false );
		}
	}

	/// <summary>
	/// Host: dresses the body for the current job, or puts the owner's own avatar back when the job
	/// has no clothing (or none of it resolves on this build). Clothing paths that don't exist are skipped.
	/// </summary>
	internal async Task ApplyJobClothingAsync()
	{
		if ( !Networking.IsHost || !Body.IsValid() ) return;

		var dresser = Body.GetComponentInChildren<Dresser>( true );
		if ( !dresser.IsValid() ) return;

		var job = CurrentJob;
		var jobClothing = (job?.UseOwnerAvatarAppearance == true ? [] : job?.Clothing ?? [])
			.Where( x => !string.IsNullOrWhiteSpace( x ) )
			.Select( ResourceLibrary.Get<Clothing> )
			.Where( x => x is not null )
			.Distinct()
			.ToList();

		if ( jobClothing.Count == 0 )
		{
			if ( dresser.Source == Dresser.ClothingSource.OwnerConnection )
				return;

			dresser.Source = Dresser.ClothingSource.OwnerConnection;
			await dresser.Apply();
			if ( !IsValid ) return;
			Body.Network?.Refresh();
			return;
		}

		var entries = new List<ClothingContainer.ClothingEntry>();

		if ( job.PreserveOwnerAvatarAppearance && Network.Owner is not null )
		{
			var owner = ClothingContainer.CreateFromConnection( Network.Owner, dresser.RemoveUnownedItems );
			foreach ( var entry in owner.Clothing )
			{
				var worn = entry.Clothing;
				if ( worn is null ) continue;
				if ( jobClothing.All( x => x.CanBeWornWith( worn ) && worn.CanBeWornWith( x ) ) )
					entries.Add( entry );
			}
		}

		foreach ( var clothing in jobClothing )
		{
			if ( entries.Any( x => x.Clothing == clothing ) ) continue;
			entries.Add( new ClothingContainer.ClothingEntry( clothing ) );
		}

		dresser.Clothing = entries;
		dresser.Source = Dresser.ClothingSource.Manual;
		await dresser.Apply();
		if ( !IsValid ) return;
		Body.Network?.Refresh();
	}
}
