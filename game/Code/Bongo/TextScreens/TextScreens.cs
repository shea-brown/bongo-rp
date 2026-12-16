using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.UI;

/// <summary>
/// bongo.game: text screen settings and host-side checks (docs/text-screens.md). The sign limit itself is
/// <see cref="PropLimits"/>' (<c>bongo.visitor.limit.textscreens</c>); this holds the rest: draw distance, whether
/// visitors get the tool, the word filter and the edit rate limit.
/// </summary>
public static class TextScreens
{
	/// <summary>Sandbox's dot-matrix font (Assets/fonts/at01), one pixel per dot at <see cref="PixelFontSize"/>.</summary>
	public const string PixelFont = "at01";

	/// <summary>at01 is drawn on whole pixels at 16 px: caps are 7 px tall, starting 4.375 px below the text's top (ToolMode.DrawScreen).</summary>
	public const float PixelFontSize = 16f;
	public const float PixelCapHeight = 7f;
	public const float PixelCapTop = 4.375f;

	[Title( "Text Screen Draw Distance" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 60 ), Range( 250, 8000 ), Step( 50 )]
	[ConVar( "bongo.textscreen.distance", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Text screens further than this many units from the camera aren't drawn." )]
	public static float DrawDistance { get; set; } = 2000f;

	[Title( "Visitors Make Text Screens" ), Group( "Gameplay" ), ServerSettings.Section( "Visitors" ), Order( 61 )]
	[ConVar( "bongo.textscreen.visitors", ConVarFlags.Replicated | ConVarFlags.Server | ConVarFlags.GameSetting | ConVarFlags.Saved, Help = "Visitors (everyone but staff) may use the Text Screen tool, up to bongo.visitor.limit.textscreens signs each." )]
	public static bool VisitorsMayUse { get; set; } = true;

	/// <summary>
	/// Words no sign may show, comma separated, matched case-insensitively anywhere in a line (so "ass" also
	/// catches "class": list whole offensive words, not fragments). Host only, never sent to clients.
	/// </summary>
	[ConVar( "bongo.textscreen.blocked_words", ConVarFlags.Server | ConVarFlags.Saved, Help = "Comma-separated words text screens may not show (case-insensitive substring match). A line containing one is left blank." )]
	public static string BlockedWords { get; set; } = "";

	/// <summary>Edits a player can make in a burst, then one per <see cref="EditInterval"/> seconds. Staff aren't limited.</summary>
	const int EditBurst = 4;
	const float EditInterval = 2f;

	sealed class Bucket
	{
		public float Tokens;
		public RealTimeSince Since;
	}

	static readonly Dictionary<long, Bucket> _buckets = new();
	static readonly Dictionary<Guid, RealTimeSince> _lastNotice = new();

	static string _wordsSource;
	static string[] _words = [];

	/// <summary>
	/// Host: whether a line of sign text must not be shown. The one place sign text is filtered: a shared chat or
	/// name filter, when there is one, should be called from here.
	/// </summary>
	public static bool IsBlocked( string text )
	{
		if ( string.IsNullOrWhiteSpace( text ) )
			return false;

		if ( !ReferenceEquals( _wordsSource, BlockedWords ) )
		{
			_wordsSource = BlockedWords;
			_words = (BlockedWords ?? "").Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries )
				.Select( x => x.ToLowerInvariant() )
				.Where( x => x.Length > 0 )
				.ToArray();
		}

		if ( _words.Length == 0 )
			return false;

		// Spaces, dots and dashes between letters ("b.a.d") shouldn't get a word past
		var squashed = new string( text.ToLowerInvariant().Where( char.IsLetterOrDigit ).ToArray() );
		var lower = text.ToLowerInvariant();
		return _words.Any( w => lower.Contains( w, StringComparison.Ordinal ) || squashed.Contains( w, StringComparison.Ordinal ) );
	}

	/// <summary>Host: take one edit from the player's bucket; false, with a notice, when they're editing too fast.</summary>
	public static bool TakeEdit( Connection player )
	{
		if ( player is null || Staff.IsStaff( player ) )
			return true;

		var id = (long)player.SteamId;
		if ( !_buckets.TryGetValue( id, out var bucket ) )
		{
			if ( _buckets.Count > 512 ) _buckets.Clear();
			_buckets[id] = bucket = new Bucket { Tokens = EditBurst, Since = 0 };
		}

		bucket.Tokens = MathF.Min( EditBurst, bucket.Tokens + bucket.Since / EditInterval );
		bucket.Since = 0;

		if ( bucket.Tokens >= 1f )
		{
			bucket.Tokens -= 1f;
			return true;
		}

		Notify( player, "block", Color.Red, "Slow down: you're changing signs too fast." );
		return false;
	}

	/// <summary>Host: a notice to the player, at most every so often (held inputs repeat).</summary>
	public static void Notify( Connection player, string icon, Color color, string message )
	{
		if ( !Networking.IsHost || player is null )
			return;

		if ( _lastNotice.TryGetValue( player.Id, out var since ) && since < 1.5f )
			return;

		if ( _lastNotice.Count > 256 ) _lastNotice.Clear();
		_lastNotice[player.Id] = 0;

		Notices.SendNotice( player, icon, color, message, 3 );
	}

	/// <summary>Host: one log line per placed or changed sign, so staff can see who wrote what.</summary>
	public static void LogChange( Connection player, string verb, TextScreenSpec spec )
	{
		var text = string.Join( " | ", spec.VisibleLines.Select( x => x.Text ) );
		Log.Info( $"[TextScreen] {player?.DisplayName ?? "the game"} ({player?.SteamId}) {verb}: {spec.Style} \"{text}\"" );
	}
}
