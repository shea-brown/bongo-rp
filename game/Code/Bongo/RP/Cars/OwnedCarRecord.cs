/// <summary>Where an owned car is. Saved as a number: append new states, never renumber.</summary>
public enum OwnedCarState
{
	/// <summary>In storage, ready to take out or call in.</summary>
	Stored = 0,

	/// <summary>In the world. A file saved with a car out loads as <see cref="Stored"/>.</summary>
	Out = 1,

	/// <summary>Wrecked; waiting for an insurance claim (or for a paid claim's timer).</summary>
	Destroyed = 2,

	/// <summary>Taken by the police or the tow yard (not built yet; reserved so saves stay stable).</summary>
	Impounded = 3,
}

/// <summary>
/// bongo.game: one car a player owns, saved in their player file (<see cref="RpSaveData.Cars"/>,
/// docs/cars-dealer-and-ownership.md section 4). Host only; the owner's machine gets <see cref="OwnedCarView"/>s.
/// </summary>
public sealed class OwnedCarRecord
{
	/// <summary>A GUID string, unique per purchase.</summary>
	public string Id { get; set; }

	/// <summary>The <see cref="CarCatalog"/> id.</summary>
	public string CarId { get; set; }

	/// <summary>Six characters, made at purchase.</summary>
	public string Plate { get; set; }

	/// <summary>Paint tint (not used yet: one livery for now).</summary>
	public string Tint { get; set; }

	/// <summary>Health as a fraction, 0 to 1, written when the car is stored or saved while out.</summary>
	public float Health { get; set; } = 1f;

	/// <summary>Fuel in units, written when the car is stored or saved while out. Negative means a full tank.</summary>
	public float Fuel { get; set; } = -1f;

	public OwnedCarState State { get; set; }

	/// <summary>Set when a claim is paid: the car is back in storage at this time.</summary>
	public DateTime? ClaimReadyAtUtc { get; set; }

	/// <summary>Steam ID of the player who wrecked it (they pay the claim if they can), 0 for nobody.</summary>
	public long DestroyedBy { get; set; }

	public DateTime PurchasedUtc { get; set; }
	public int PricePaid { get; set; }

	public OwnedCarRecord Copy() => new()
	{
		Id = Id,
		CarId = CarId,
		Plate = Plate,
		Tint = Tint,
		Health = Health,
		Fuel = Fuel,
		State = State,
		ClaimReadyAtUtc = ClaimReadyAtUtc,
		DestroyedBy = DestroyedBy,
		PurchasedUtc = PurchasedUtc,
		PricePaid = PricePaid,
	};
}

/// <summary>What the owner's menus see of one of their cars, sent from the host (<see cref="PlayerData.OwnCars"/>).</summary>
public sealed class OwnedCarView
{
	public string Id { get; set; }
	public string CarId { get; set; }
	public string Title { get; set; }
	public string Plate { get; set; }
	public OwnedCarState State { get; set; }

	/// <summary>0 to 1.</summary>
	public float Health { get; set; }

	/// <summary>0 to 1.</summary>
	public float Fuel { get; set; }

	/// <summary>Out with someone sitting in it.</summary>
	public bool Occupied { get; set; }

	/// <summary>Destroyed and not claimed yet: the fee.</summary>
	public int ClaimCost { get; set; }

	/// <summary>A paid claim: seconds until it's back in storage.</summary>
	public int ClaimSecondsLeft { get; set; }

	/// <summary>Out and damaged: what the dealer charges for a full repair.</summary>
	public int RepairCost { get; set; }

	/// <summary>What the dealer pays to buy it back while stored.</summary>
	public int SellPrice { get; set; }

	public string StateText => State switch
	{
		OwnedCarState.Stored => "Stored",
		OwnedCarState.Out => Occupied ? "Out, occupied" : "Out",
		OwnedCarState.Destroyed when ClaimSecondsLeft > 0 => $"Claim ready in {ClaimSecondsLeft} s",
		OwnedCarState.Destroyed => "Destroyed",
		OwnedCarState.Impounded => "Impounded",
		_ => State.ToString(),
	};
}

/// <summary>The owner's snapshot of their cars, as JSON over an owner RPC.</summary>
public sealed class OwnedCarsSnapshot
{
	public List<OwnedCarView> Cars { get; set; } = new();
	public int MaxOwned { get; set; }

	/// <summary>Seconds until the next call-in is allowed, 0 when ready.</summary>
	public int CallCooldown { get; set; }
}
