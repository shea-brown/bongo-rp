using System.Text.Json;
using Sandbox.Movement;

/// <summary>What the driver picked in the car radio picker (<see cref="Bongo.Vehicles.CarRadioPicker"/>).</summary>
public enum CarRadioPick
{
	/// <summary>Turn the radio off.</summary>
	Off,

	/// <summary>One of the server's stations, by its index in <see cref="MediaStations.All"/>.</summary>
	Station,

	/// <summary>A link with a title: a recent station or one from the directory's Popular list.</summary>
	Link
}

/// <summary>
/// bongo.game media, first slice: the car radio (docs/media-radios-tvs.md, "Car radio"). Every car has one, no
/// purchase: a <see cref="MediaSpeaker"/> of kind <see cref="MediaSpeakerKind.Car"/> that the host puts on the live car
/// the first time its driver uses it, the way PersonalVehicleSystem.GiveTanks adds fuel tanks (a component on the
/// network-spawned car, then a network refresh), so no prefab is touched and cars nobody plays music in stay as they are.
///
/// The driver controls it (and staff); passengers hear it and see it in /music. Inside the car it plays 2D at full
/// volume, outside 3D at the car to <see cref="MediaSpeaker.CarOutsideRange"/>, quieter (<see cref="MediaAudioSystem"/>).
/// It keeps playing when everyone gets out and goes off after <see cref="MediaSpeaker.CarIdleOffSeconds"/> with the car
/// empty. Stations and links only: YouTube audio without its picture is against YouTube's policy (design, "YouTube").
///
/// The key (2026-12-10): middle mouse while driving opens the picker (<see cref="Bongo.Vehicles.CarRadioPicker"/>),
/// the wheel scrolls it, middle mouse again tunes in. Its requests come here through the driver's own player
/// (<see cref="Player.RequestCarRadioPick"/>), since the car may not have a radio yet. A bare /music while seated still
/// opens the full radio panel (volume, search, links).
/// </summary>
public static class CarRadio
{
	/// <summary>Host: the car's radio; with <paramref name="create"/>, put on the car first if it has none.</summary>
	public static MediaSpeaker For( FourWheelVehicle vehicle, bool create )
	{
		if ( !vehicle.IsValid() ) return null;

		var speaker = vehicle.GetComponent<MediaSpeaker>();
		if ( speaker.IsValid() || !create || !Networking.IsHost ) return speaker;

		speaker = vehicle.Components.Create<MediaSpeaker>();
		speaker.Kind = MediaSpeakerKind.Car;
		if ( vehicle.GameObject.Network.Active ) vehicle.GameObject.Network.Refresh();
		return speaker;
	}

	/// <summary>
	/// The car <paramref name="player"/> sits in, on any machine; null when they aren't seated in one. Not
	/// <see cref="Player.IsSeated"/>: that is only kept up for the local player, so on a dedicated host it's always
	/// false for everyone (the same test as PlayerStats.InSeat).
	/// </summary>
	public static FourWheelVehicle CarOf( Player player ) =>
		player.IsValid() && player.GetComponentInParent<ISitTarget>( false ) is not null ? player.GetComponentInParent<FourWheelVehicle>( true ) : null;

	/// <summary>Whether <paramref name="player"/> sits in <paramref name="car"/>'s driver's seat, on any machine.</summary>
	public static bool IsDriver( FourWheelVehicle car, Player player ) =>
		car.IsValid() && player.IsValid() && car.Seat?.GetOccupant()?.GetComponent<Player>() == player;

	/// <summary>Host: the picker opened; tell its driver whether they may change it, and the server's stations.</summary>
	public static void SendPickerInfo( Player player, Connection caller )
	{
		if ( !Networking.IsHost || !player.IsValid() ) return;

		var car = CarOf( player );
		var canControl = car.IsValid() && (IsDriver( car, player ) || Staff.IsStaff( caller ));
		var info = new MediaPanelInfo( canControl, MediaPolicy.AllowLinks || Staff.IsStaff( caller ), MediaSpeaker.StationViews() );
		player.CarRadioPickerInfo( JsonSerializer.Serialize( info ) );
	}

	/// <summary>
	/// Host: the driver picked an entry in the picker. The same checks as the radio panel (MediaSpeaker.Panel.cs):
	/// driver (or staff), links allowed, <see cref="MediaPolicy.CheckLink"/> with the blocklist, then
	/// <see cref="MediaSpeaker.TryPlay"/> (control, the cooldown and the log). The radio goes on the car only once
	/// the pick has passed those checks.
	/// </summary>
	/// <summary>Host: the picker's volume knob (<see cref="Player.RequestCarRadioVolume"/>), driver or staff.</summary>
	public static void HandleVolume( Player player, Connection caller, int percent )
	{
		if ( !Networking.IsHost || !player.IsValid() || caller is null ) return;

		var car = CarOf( player );
		if ( !car.IsValid() )
		{
			player.CarRadioPickerReply( false, "Sit in a car first." );
			return;
		}

		if ( !IsDriver( car, player ) && !Staff.IsStaff( caller ) )
		{
			player.CarRadioPickerReply( false, "Only the driver can change the car radio." );
			return;
		}

		var speaker = For( car, false );
		if ( !speaker.IsValid() )
		{
			player.CarRadioPickerReply( false, "Turn the radio on first." );
			return;
		}

		var ok = speaker.TrySetVolume( caller, percent / 100f, out var reason );
		player.CarRadioPickerReply( ok, ok ? $"Volume {percent}%" : reason );
	}

	public static void HandlePick( Player player, Connection caller, CarRadioPick pick, int index, string url, string title )
	{
		if ( !Networking.IsHost || !player.IsValid() || caller is null ) return;

		var car = CarOf( player );
		if ( !car.IsValid() )
		{
			player.CarRadioPickerReply( false, "Sit in a car first." );
			return;
		}

		if ( !IsDriver( car, player ) && !Staff.IsStaff( caller ) )
		{
			player.CarRadioPickerReply( false, "Only the driver can change the car radio." );
			return;
		}

		string reason;
		bool ok;
		MediaSpeaker speaker;

		switch ( pick )
		{
			case CarRadioPick.Off:
				speaker = For( car, false );
				if ( !speaker.IsValid() || !speaker.On )
				{
					player.CarRadioPickerReply( true, "Radio off." );
					return;
				}

				ok = speaker.TryStop( caller, out reason );
				player.CarRadioPickerReply( ok, ok ? "Radio off." : reason );
				return;

			case CarRadioPick.Station:
			{
				var all = MediaStations.All;
				if ( index < 0 || index >= all.Count || !all[index].HasUrl )
				{
					player.CarRadioPickerReply( false, "That station isn't set up any more." );
					return;
				}

				speaker = For( car, true );
				if ( !speaker.IsValid() ) return;

				var station = all[index];
				ok = speaker.TryPlay( caller, station.Url, station.Title, out reason );
				player.CarRadioPickerReply( ok, ok ? speaker.NowPlaying : reason );
				return;
			}

			case CarRadioPick.Link:
			{
				if ( !MediaPolicy.AllowLinks && !Staff.IsStaff( caller ) )
				{
					player.CarRadioPickerReply( false, "Links are turned off on this server; pick one of its stations." );
					return;
				}

				if ( !MediaPolicy.CheckLink( url, out var clean, out reason ) )
				{
					player.CarRadioPickerReply( false, reason );
					return;
				}

				speaker = For( car, true );
				if ( !speaker.IsValid() ) return;

				ok = speaker.TryPlay( caller, clean, MediaPolicy.CleanTitle( title ), out reason );
				player.CarRadioPickerReply( ok, ok ? speaker.NowPlaying : reason );
				return;
			}
		}
	}
}
