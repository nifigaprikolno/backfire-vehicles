using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Driver / passenger support. A car with <see cref="CarSeat"/> children is driven by whoever sits in
/// its <see cref="CarSeatRole.Driver"/> seat, and only on that player's own machine: everywhere else
/// (empty seat, passenger's machine, a spectator) <see cref="IsPlayerControlled"/> is false, so the car
/// reads no input there and its camera rig stays off.
///
/// A car without seats behaves exactly as before - nothing here runs until a seat registers.
/// </summary>
public partial class Car
{
	readonly List<CarSeat> seats = new();

	/// <summary>Seats currently registered with this car (enabled <see cref="CarSeat"/> components).</summary>
	public IReadOnlyList<CarSeat> Seats => seats;

	/// <summary>True when the car is driven from a seat. The car's own camera rigs stand down in this mode.</summary>
	public bool UsesSeats => seats.Count > 0;

	/// <summary>The seat whose occupant drives. Null when the car has no driver seat.</summary>
	public CarSeat DriverSeat => seats.FirstOrDefault( s => s.Role == CarSeatRole.Driver );

	/// <summary>The player in the driver seat, on any machine. Null when the seat is empty.</summary>
	public PlayerController Driver => DriverSeat?.Occupant;

	/// <summary>Players in passenger seats.</summary>
	public IEnumerable<PlayerController> Passengers => seats
		.Where( s => s.Role == CarSeatRole.Passenger && s.Occupant.IsValid() )
		.Select( s => s.Occupant );

	/// <summary>True on the machine of the player sitting in the driver seat.</summary>
	public bool IsLocallyDriven => DriverSeat?.IsLocallyOccupied ?? false;

	/// <summary>
	/// When a driver sits down, the host hands network ownership of the car to the driver's connection,
	/// so the car is simulated where its input is read. Off = ownership is left to game code.
	/// </summary>
	[Property, Group( "Seats" )] public bool TransferOwnershipToDriver { get; set; } = true;

	internal void RegisterSeat( CarSeat seat )
	{
		if ( seat is null || seats.Contains( seat ) )
			return;

		seats.Add( seat );

		// Seats live inside the body, where the player's use-trace never reaches them.
		Components.GetOrCreate<CarSeatAccess>().Car = this;

		// The player's own camera replaces the car's: re-run the rigs so they stand down now,
		// not only at their next OnStart (a seat can be added to a car that is already live).
		foreach ( var rig in Components.GetAll<CarCameraRig>( FindMode.EverythingInSelfAndDescendants ) )
			rig.SetRigEnabled( false );
		foreach ( var switcher in Components.GetAll<CarCameraSwitcher>( FindMode.EverythingInSelfAndDescendants ) )
			switcher.SetRigEnabled( false );

		// A seated car starts parked: nobody drives until somebody sits in the driver seat.
		if ( seat.Role == CarSeatRole.Driver && !seat.Occupant.IsValid() )
			IsPlayerControlled = false;
	}

	internal void UnregisterSeat( CarSeat seat )
	{
		seats.Remove( seat );
	}

	internal void OnSeatOccupantChanged( CarSeat seat, PlayerController previous, PlayerController current )
	{
		if ( seat.Role == CarSeatRole.Driver )
		{
			if ( IsAiControlled || seat.SuppressLocalControls )
			{
				IsPlayerControlled = false;
			}
			else
			{
				IsPlayerControlled = current.IsValid() && !current.IsProxy;

				if ( current.IsValid() )
					TryHandOwnershipTo( current );

				if ( previous.IsValid() )
					Backfire.RaiseDriverExited( this );

				if ( current.IsValid() )
					Backfire.RaiseDriverEntered( this );
			}
		}

		Backfire.RaiseSeatOccupantChanged( this, seat, previous, current );
	}

	void TryHandOwnershipTo( PlayerController driver )
	{
		if ( !TransferOwnershipToDriver || !Networking.IsActive || !Networking.IsHost )
			return;

		if ( !GameObject.Network.Active )
			return;

		var owner = driver.Network.Owner;
		if ( owner is null || GameObject.Network.Owner == owner )
			return;

		GameObject.Network.AssignOwnership( owner );
	}
}
