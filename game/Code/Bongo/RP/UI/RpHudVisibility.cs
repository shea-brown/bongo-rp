namespace Bongo.RP.UI;

/// <summary>
/// Hides Sandbox's painted health and armour box, ammo, weapon selector and use prompt, because our Civic
/// panels draw them instead (RpHud, RpWeaponHud, RpUseHint), plus the scoreboard (RpScoreboard) in the Civic design
/// (docs/ui-design.md, docs/mockups/civic-v2.html). Uses Sandbox's own hide hook, so no Facepunch
/// file changes. Our panels check the player's own HUD settings for those flags themselves, since
/// Hud.IsVisible now always says no for them. Sandbox's Inventory still handles the slot keys and wheel.
/// </summary>
public sealed class RpHudVisibility : Component, IHudEvents
{
	void IHudEvents.OnHudVisibility( ref HudElement hidden )
	{
		hidden |= HudElement.Vitals | HudElement.Ammo | HudElement.Inventory | HudElement.InteractionHints | HudElement.Scoreboard;
	}
}
