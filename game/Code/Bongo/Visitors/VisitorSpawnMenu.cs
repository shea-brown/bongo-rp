using System.Collections.Generic;
using Sandbox;
using Sandbox.UI;

/// <summary>
/// bongo.game: the visitor's spawn menu (docs/visitor-tier.md). Hides the NPCs, Weapons and Dupes tabs
/// from visitors, and rebuilds a spawn menu page's option tree when the local player's tier changes
/// (staff turning "play as visitor" on or off), so the Entities categories and lists follow. What each
/// list holds is filtered by <see cref="VisitorRules"/>'s Shows* checks, hooked into the lists themselves.
/// Called from two one-line "bongo:" hooks: SpawnMenu.razor (Tick) and BaseSpawnMenu.razor.cs (Tick).
/// </summary>
public static class VisitorSpawnMenu
{
	static readonly Dictionary<Panel, bool> _pages = new();

	/// <summary>Spawn menu tabs a visitor has nothing to spawn from.</summary>
	static bool IsStaffTab( object page ) => page is NpcsPage or WeaponsPage or DupesPage;

	/// <summary>Shows or hides the staff-only tabs for the local player, moving off one that just went away.</summary>
	public static void UpdateTabs( TabPanel tabs )
	{
		if ( !tabs.IsValid() || tabs.TabBar is not { } bar )
			return;

		var visitor = !Staff.LocalIsStaff;
		var selectedHidden = false;

		foreach ( var tab in bar.Tabs )
		{
			if ( !IsStaffTab( tab.UserData ) )
				continue;

			var display = visitor ? DisplayMode.None : DisplayMode.Flex;
			if ( tab.Style.Display != display )
				tab.Style.Display = display;

			if ( visitor && bar.SelectedTab == tab )
				selectedHidden = true;
		}

		if ( !selectedHidden )
			return;

		foreach ( var tab in bar.Tabs )
		{
			if ( IsStaffTab( tab.UserData ) || tab.Style.Display == DisplayMode.None )
				continue;

			bar.SelectTab( tab );
			return;
		}
	}

	/// <summary>
	/// True once each time the local player's tier changed since this page last asked. The first ask only
	/// records the tier: the page was just built with it.
	/// </summary>
	public static bool ShouldRebuild( Panel page )
	{
		if ( !page.IsValid() )
			return false;

		var staff = Staff.LocalIsStaff;
		if ( !_pages.TryGetValue( page, out var was ) )
		{
			if ( _pages.Count > 64 ) Prune();
			_pages[page] = staff;
			return false;
		}

		if ( was == staff )
			return false;

		_pages[page] = staff;
		return true;
	}

	static void Prune()
	{
		var gone = new List<Panel>();
		foreach ( var page in _pages.Keys )
		{
			if ( !page.IsValid() ) gone.Add( page );
		}

		foreach ( var page in gone )
			_pages.Remove( page );
	}
}
