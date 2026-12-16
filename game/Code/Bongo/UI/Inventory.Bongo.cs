namespace Sandbox;

/// <summary>
/// bongo: read-only access to Sandbox's weapon selector state for our Civic selector (RpWeaponHud), next to
/// Facepunch's Inventory.razor as a partial class so their file stays unmodified (docs/ui-design.md, "Ways to
/// hide a Facepunch panel", option 3). Their component still handles the slot keys and the wheel; we only draw.
/// </summary>
public partial class Inventory
{
	/// <summary>The weapon highlighted while picking, or null when the selector is closed.</summary>
	public BaseCombatWeapon BongoSelected => selected.IsValid() ? selected : null;

	/// <summary>The local player's inventory the selector works on.</summary>
	public PlayerInventory BongoInventory => inventory;
}
