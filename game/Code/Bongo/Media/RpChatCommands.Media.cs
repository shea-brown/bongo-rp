using System.Globalization;

/// <summary>
/// bongo.game media, first slice (docs/media-radios-tvs.md, "Built: first slice"): /music for radios and the car radio,
/// and the admin test command /mediatest. Since radio-ui the radio panel (E on a radio, or a bare /music) does the
/// same without chat; the subcommands stay as the fallback.
/// Chat commands rather than a Superuser module (a faulted Superuser module stops every module after it).
/// </summary>
public static partial class RpChatCommands
{
	/// <summary>Kept apart from the main list so other branches adding commands merge cleanly.</summary>
	static readonly Command[] MediaCommands =
	[
		new( "music", "/music [info|list|<station>|next|on|off|link <url>|volume <0-100>|mute|block [on|off]|myvolume <0-100>|ambient <0-100>]",
			"Radios and the car radio (the one you look at, your car, or your own radio nearby). Bare /music opens its panel.", MusicCommand, "stereo", "carradio" ),
		new( "ambientradio", "/ambientradio <list|add [name]|remove|next|reload>", "Staff: the shops' built-in background radios. add places one where you look (facing you) and remove takes the nearest; both save to the host's data file for this map.", AmbientRadioCommand, "ambientradios" ),
		new( "mediatest", "/mediatest <spawn|tv [flat|wall|retro|projector]|projector|tvplay <url>|car|play <url>|info|stopall|reload>", "Admin: test radios, TVs and the car radio alone.", MediaTestCommand ),
	];

	static void MusicCommand( Context context )
	{
		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var rest = args.Length > 1 ? string.Join( ' ', args.Skip( 1 ) ) : "";

		// settings for this player's own machine: no radio needed
		switch ( sub )
		{
			case "list" or "stations":
				ListStations( context );
				return;

			case "block":
			{
				var on = rest.ToLowerInvariant() switch { "on" or "1" or "yes" => true, "off" or "0" or "no" => false, _ => !MediaClientBlockGuess( context ) };
				SetClientSetting( context.Sender, "bongo.media.block", on ? "1" : "0" );
				_blockGuess[(long)context.Sender.SteamId] = on;
				context.Reply( on
					? "Other players' media is blocked for you: you hear only your own radios and the car you're in. /music block off undoes it."
					: "You hear other players' radios again." );
				return;
			}

			case "ambient" or "ambientmusic":
				if ( !TryPercent( rest, out var ambient ) ) { context.Reply( "Usage: /music ambient <0-100>. How loud the shops' built-in radios are for you; 0 turns them off." ); return; }
				SetClientSetting( context.Sender, "bongo.media.ambient_music", (ambient / 100f).ToString( CultureInfo.InvariantCulture ) );
				context.Reply( ambient == 0 ? "Ambient music is off for you." : $"Ambient music plays at {ambient}% for you." );
				return;

			case "myvolume" or "mediavolume":
				if ( !TryPercent( rest, out var mine ) ) { context.Reply( "Usage: /music myvolume <0-100>. How loud every radio is for you." ); return; }
				SetClientSetting( context.Sender, "bongo.media.volume", (mine / 100f).ToString( CultureInfo.InvariantCulture ) );
				context.Reply( $"Radios play at {mine}% for you." );
				return;
		}

		var speaker = MediaSpeaker.FindTarget( context.Player, sub is not ("mute" or "info"), out var reason );
		if ( speaker is null )
		{
			context.Reply( reason );
			if ( sub == "" ) context.Reply( UsageLine );
			return;
		}

		string error;
		switch ( sub )
		{
			// bare /music: the radio panel (radio-ui), the car radio's only way in until it has a key
			case "":
				MediaSpeaker.OpenPanelFor( context.Sender, speaker );
				return;

			case "info" or "help":
				var by = string.IsNullOrWhiteSpace( speaker.ChangedBy ) ? "" : $", set by {speaker.ChangedBy}";
				context.Reply( $"{Capitalise( speaker.Describe() )}: {speaker.NowPlaying}{by}. Volume {speaker.Volume * 100:0}%." );
				if ( speaker.Kind == MediaSpeakerKind.Radio )
					context.Reply( MediaAccessRules.Describe( speaker.Access, speaker.OwnerName, (long)context.Sender.SteamId == speaker.OwnerSteamId, "radio" ) );
				context.Reply( UsageLine );
				return;

			case "mute":
				ToggleLocalMute( context.Sender, speaker.GameObject );
				return;

			case "next" or "n":
				if ( !speaker.TryNext( context.Sender, out error ) ) context.Reply( error );
				else context.Reply( speaker.IsPlaying ? $"Now playing: {speaker.NowPlaying}" : "Off." );
				return;

			case "off" or "stop":
				if ( !speaker.TryStop( context.Sender, out error ) ) context.Reply( error );
				else context.Reply( $"{Capitalise( speaker.Describe() )} is off." );
				return;

			case "on" or "resume":
				if ( !speaker.TryResume( context.Sender, out error ) ) context.Reply( error );
				else context.Reply( $"Now playing: {speaker.NowPlaying}" );
				return;

			case "volume" or "vol":
				if ( !TryPercent( rest, out var percent ) ) { context.Reply( "Usage: /music volume <0-100>. Its volume for everyone; /music myvolume is yours alone." ); return; }
				if ( !speaker.TrySetVolume( context.Sender, percent / 100f, out error ) ) context.Reply( error );
				else context.Reply( $"Volume {percent}%." );
				return;

			case "link" or "url" or "play":
			{
				if ( !MediaPolicy.AllowLinks && !Staff.IsStaff( context.Sender ) )
				{
					context.Reply( "Links are turned off on this server; pick a station (/music list)." );
					return;
				}

				// "/music link <url> [title words]"
				var linkArgs = args.Skip( 1 ).ToArray();
				if ( linkArgs.Length == 0 ) { context.Reply( "Usage: /music link <url> [title]. A direct MP3/FLAC/Opus/WAV link or an MP3 radio stream." ); return; }
				if ( !MediaPolicy.CheckLink( linkArgs[0], out var url, out error ) ) { context.Reply( error ); return; }

				var title = linkArgs.Length > 1 ? string.Join( ' ', linkArgs.Skip( 1 ) ) : null;
				if ( title is { Length: > 48 } ) title = title[..48];
				if ( !speaker.TryPlay( context.Sender, url, title, out error ) ) context.Reply( error );
				else context.Reply( $"Now playing: {speaker.NowPlaying}. If nothing plays after a few seconds, the link isn't a format s&box plays (MP3, FLAC, WAV, Opus)." );
				return;
			}

			default:
			{
				// "/music 3", "/music jazz"
				var query = string.Join( ' ', args );
				var station = MediaStations.Find( query );
				if ( station is null ) { context.Reply( $"No station \"{query}\". /music list shows them." ); return; }
				if ( !station.HasUrl ) { context.Reply( $"{station.Title} has no stream set up yet. {MediaSpeaker.NoStationsText}" ); return; }
				if ( !speaker.TryPlay( context.Sender, station.Url, station.Title, out error ) ) context.Reply( error );
				else context.Reply( $"Now playing: {speaker.NowPlaying}" );
				return;
			}
		}
	}

	const string UsageLine = "/music (panel) | info | list | <station> | next | on | off | link <url> | volume <0-100> | mute (just you) | block (others' media, just you) | myvolume <0-100> | ambient <0-100> (shop radios, just you)";

	// ---- staff: ambient radios (AmbientRadioSystem) ----

	static void AmbientRadioCommand( Context context )
	{
		if ( !Staff.IsStaff( context.Sender ) )
		{
			context.Reply( "Only staff can place or remove the built-in radios. /music ambient <0-100> sets how loud they are for you." );
			return;
		}

		var system = AmbientRadioSystem.Current;
		if ( system is null ) { context.Reply( "Ambient radios aren't running in this scene." ); return; }

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
		var rest = args.Length > 1 ? string.Join( ' ', args.Skip( 1 ) ) : "";

		switch ( sub )
		{
			case "list" or "info":
			{
				var lines = system.Describe( context.Player );
				context.Reply( $"{lines.Count} ambient radios on {system.MapKey ?? "(no map yet)"}; {MediaStations.Playable.Count()} stations with a URL; on={(AmbientRadios.Enabled ? 1 : 0)} volume {AmbientRadios.DefaultVolume * 100:0}% range {AmbientRadios.EffectiveRange:0} rotation {AmbientRadios.RotateMinutes:0} min. File: {AmbientRadios.DataPath}." );
				foreach ( var line in lines ) context.Reply( line );
				if ( !MediaStations.Playable.Any() ) context.Reply( AmbientRadios.NoStationsLog.Replace( "[Media] ", "" ) );
				return;
			}

			case "add" or "place":
				context.Reply( system.AddHere( context.Player, rest ) );
				return;

			case "remove" or "delete":
				context.Reply( system.RemoveNearest( context.Player ) );
				return;

			case "next" or "skip":
				context.Reply( system.Next( context.Player ) );
				return;

			case "reload":
				context.Reply( system.Reload() );
				return;

			default:
				context.Reply( "Usage: /ambientradio <list|add [name]|remove|next|reload>" );
				return;
		}
	}

	static void ListStations( Context context )
	{
		var all = MediaStations.All;
		for ( var i = 0; i < all.Count; i++ )
			context.Reply( $"{i + 1}. {all[i].Title} ({all[i].Genre}){(all[i].HasUrl ? "" : ": not set up yet")}" );

		if ( !MediaStations.Playable.Any() )
			context.Reply( MediaSpeaker.NoStationsText );
	}

	static bool TryPercent( string text, out int percent )
	{
		percent = 0;
		if ( !int.TryParse( text?.Trim().TrimEnd( '%' ), out percent ) ) return false;
		percent = Math.Clamp( percent, 0, 100 );
		return true;
	}

	static string Capitalise( string text ) => string.IsNullOrEmpty( text ) ? text : char.ToUpperInvariant( text[0] ) + text[1..];

	/// <summary>The host's guess at each player's block setting, so a bare /music block toggles. Clients own the real value.</summary>
	static readonly Dictionary<long, bool> _blockGuess = new();

	static bool MediaClientBlockGuess( Context context ) => _blockGuess.TryGetValue( (long)context.Sender.SteamId, out var on ) && on;

	// ---- the player's own machine ----

	static void SetClientSetting( Connection to, string name, string value )
	{
		using ( Rpc.FilterInclude( to ) )
		{
			RpcSetMediaSetting( name, value );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcSetMediaSetting( string name, string value )
	{
		if ( name is not ("bongo.media.block" or "bongo.media.volume" or "bongo.media.ambient_music") ) return;
		ConsoleSystem.SetValue( name, value );
	}

	static void ToggleLocalMute( Connection to, GameObject speakerObject )
	{
		using ( Rpc.FilterInclude( to ) )
		{
			RpcToggleMediaMute( speakerObject );
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	static void RpcToggleMediaMute( GameObject speakerObject )
	{
		if ( !speakerObject.IsValid() ) return;

		var speaker = speakerObject.GetComponent<MediaSpeaker>();
		var what = speaker.IsValid() ? speaker.Describe() : "that radio";
		if ( MediaSpeaker.LocallyMuted.Remove( speakerObject.Id ) )
		{
			Sandbox.Platform.Chat.AddText( $"Unmuted {what} for you." );
		}
		else
		{
			MediaSpeaker.LocallyMuted.Add( speakerObject.Id );
			Sandbox.Platform.Chat.AddText( $"Muted {what} for you, until you leave. /music mute again undoes it." );
		}
	}

	// ---- admin test ----

	static string SpawnReply( MediaSpeaker speaker )
	{
		if ( speaker is null ) return "Couldn't place a radio (alive? looking at the ground?).";

		var model = speaker.GameObject.GetComponentInChildren<ModelRenderer>()?.Model;
		return $"Radio placed ({speaker.GameObject.Id}), model {model?.ResourcePath ?? "none"}. E on it opens its panel.";
	}

	static async void SpawnTestRadioAsync( Context context, Player player )
	{
		var speaker = await MediaRadio.SpawnAsync( player );
		context.Reply( SpawnReply( speaker ) );
	}

	static void MediaTestCommand( Context context )
	{
		if ( !Permissions.Has( context.Sender, Permissions.Admin ) )
		{
			context.Reply( "Only admins can use /mediatest." );
			return;
		}

		var args = context.Arguments;
		var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "";
		var player = context.Player;
		string error;

		switch ( sub )
		{
			// a radio in front of you, no price or limit
			// placed at once when the cloud model is loaded (it's preloaded at start), else after it loads or fails
			case "spawn":
			{
				if ( MediaRadioModel.Loaded is null && !MediaRadioModel.Failed )
				{
					context.Reply( $"Loading the radio model ({MediaRadioModel.CloudIdent}) first..." );
					SpawnTestRadioAsync( context, player );
					return;
				}

				var speaker = MediaRadio.TrySpawn( player );
				context.Reply( SpawnReply( speaker ) );
				return;
			}

			// a flat screen where you look (on the wall you aim at, else on its stand), or the CRT or a projector; no
			// price or limit (MediaTv.Placing.cs)
			case "tv":
			case "projector":
			{
				var kind = sub == "projector" ? "projector" : args.Length > 1 ? args[1].ToLowerInvariant() : "flat";
				var display = kind switch
				{
					"retro" or "crt" => TvDisplay.Retro,
					"projector" => TvDisplay.Projector,
					_ => TvDisplay.FlatScreen,
				};
				SpawnTestTvAsync( context, player, display );
				return;
			}

			// a link on the nearest TV, skipping the TV link checks (BIMP's resolver and the engine still check it)
			case "tvplay":
			{
				var url = args.Length > 1 ? args[1] : null;
				if ( string.IsNullOrWhiteSpace( url ) ) { context.Reply( "Usage: /mediatest tvplay <url>" ); return; }
				var tv = Game.ActiveScene.GetAll<MediaTv>().Where( x => x.IsValid() )
					.OrderBy( x => x.WorldPosition.Distance( player.WorldPosition ) ).FirstOrDefault();
				if ( tv is null ) { context.Reply( "No TV in the scene. /mediatest tv places one." ); return; }
				context.Reply( $"Resolving <{url}> on {tv.Describe()}..." );
				PlayTestTvAsync( context, tv, url );
				return;
			}

			// the radio of the car you sit in, made now
			case "car":
			{
				var car = CarRadio.CarOf( player );
				if ( !car.IsValid() ) { context.Reply( "Sit in a car first." ); return; }
				var speaker = CarRadio.For( car, true );
				context.Reply( speaker.IsValid() ? $"{car.GameObject.Name} has a radio ({speaker.NowPlaying}). /music link <url> to play." : "Couldn't add a radio to this car." );
				return;
			}

			// any link on the target, skipping the link checks (the engine still checks it)
			case "play":
			{
				var target = MediaSpeaker.FindTarget( player, true, out error );
				if ( target is null ) { context.Reply( error ); return; }
				var url = args.Length > 1 ? args[1] : null;
				if ( string.IsNullOrWhiteSpace( url ) ) { context.Reply( "Usage: /mediatest play <url>" ); return; }
				if ( !target.TryPlay( null, url, null, out error ) ) context.Reply( error );
				else context.Reply( $"{Capitalise( target.Describe() )}: {target.NowPlaying} <{target.Url}>" );
				return;
			}

			case "stopall":
			{
				var count = 0;
				foreach ( var speaker in Game.ActiveScene.GetAll<MediaSpeaker>().Where( x => x.IsValid() && x.On ).ToList() )
				{
					speaker.ForceOff( $"stopall by {context.Sender?.DisplayName}" );
					count++;
				}

				var tvs = 0;
				foreach ( var tv in Game.ActiveScene.GetAll<MediaTv>().Where( x => x.IsValid() && x.HasMedia ).ToList() )
				{
					tv.ForceOff( $"stopall by {context.Sender?.DisplayName}" );
					tvs++;
				}

				context.Reply( $"Turned off {count} radio{(count == 1 ? "" : "s")} and {tvs} TV{(tvs == 1 ? "" : "s")}." );
				return;
			}

			case "reload":
				context.Reply( $"{MediaStations.Reload()} stations with a URL (from {MediaStations.DataPath} in the host's data folder, or the built-in list)." );
				return;

			case "info":
			{
				var speakers = Game.ActiveScene.GetAll<MediaSpeaker>().Where( x => x.IsValid() ).ToList();
				context.Reply( $"{speakers.Count} speakers; {MediaStations.Playable.Count()} playable stations; links {(MediaPolicy.AllowLinks ? "on" : "off")}; max radios {MediaPolicy.MaxRadios}." );
				foreach ( var speaker in speakers.Take( 12 ) )
					context.Reply( $"- {speaker.Describe()} [{speaker.Kind}] {speaker.NowPlaying} on={speaker.On} vol={speaker.Volume:0.00} play#{speaker.PlayId} at {speaker.SoundPosition}" );

				// the host's own playback, when the host is also a player (editor play mode)
				if ( !Application.IsDedicatedServer && MediaAudioSystem.Current is { } audio )
					foreach ( var line in audio.Describe().Split( '\n' ).Take( 12 ) )
						context.Reply( $"host hears: {line}" );

				var tvList = Game.ActiveScene.GetAll<MediaTv>().Where( x => x.IsValid() ).ToList();
				context.Reply( $"{tvList.Count} TVs; max TVs {MediaPolicy.MaxTvs}; extra TV sites \"{MediaPolicy.TvSites}\"; bimp_max_height {Bimp.MediaSettings.MaxVideoHeight}." );
				foreach ( var tv in tvList.Take( 8 ) )
					context.Reply( $"- {tv.Describe()} {tv.NowShowing} <{tv.SourceUrl}> live={tv.IsLive} {tv.CurrentTime:0}/{tv.MediaDuration:0}s paused={tv.Paused} play#{tv.PlayId} status={tv.Status}" );

				if ( !Application.IsDedicatedServer && MediaTvSystem.Current is { } viewing )
					foreach ( var line in viewing.Describe().Split( '\n' ).Take( 8 ) )
						context.Reply( $"host sees: {line}" );
				return;
			}

			default:
				context.Reply( "Usage: /mediatest <spawn|tv [flat|wall|retro|projector]|projector|tvplay <url>|car|play <url>|info|stopall|reload>" );
				return;
		}
	}

	static async void SpawnTestTvAsync( Context context, Player player, TvDisplay display )
	{
		try
		{
			var tv = await MediaTv.SpawnAsync( player, display );
			var model = tv?.GameObject.Components.Get<ModelRenderer>()?.Model?.ResourcePath ?? "built from boxes";
			context.Reply( tv is null ? $"Couldn't place a {display} here." : $"Placed a {display} ({tv.GameObject.Id}, {model}). E on it opens its panel." );
		}
		catch ( Exception ex )
		{
			context.Reply( $"Failed: {ex.Message}" );
		}
	}

	static async void PlayTestTvAsync( Context context, MediaTv tv, string url )
	{
		try
		{
			var (ok, message) = await tv.TryPlayAsync( null, url );
			if ( message is not null ) context.Reply( ok ? $"{message} <{tv.PlayUrl}>" : $"Refused: {message}" );
		}
		catch ( Exception ex )
		{
			context.Reply( $"Failed: {ex.Message}" );
		}
	}
}
