using System.Linq;
using Sandbox;
using static Sandbox.Component;

/// <summary>
/// Makes a seated car usable from outside. The player's "use" trace stops at the first solid collider
/// it hits and only looks for <see cref="IPressable"/> on that collider's GameObject and its parents,
/// so a <see cref="CarSeat"/> inside the body is unreachable: the trace hits the body first. This
/// component sits on the car root - a parent of every body collider - and forwards the press to the
/// free seat nearest the player (walk to the driver's door, get the driver's seat).
///
/// Added automatically by <see cref="Car.RegisterSeat"/>; nothing to set up.
/// </summary>
[Title( "Car Seat Access" )]
[Category( "Physics" )]
[Icon( "door_front" )]
public sealed class CarSeatAccess : Component, IPressable
{
	[Property] public Car Car { get; set; }

	protected override void OnAwake()
	{
		Car ??= GetComponent<Car>();
	}

	/// <summary>The seat a press from <paramref name="player"/> would take, or null.</summary>
	public CarSeat PickSeat( PlayerController player )
	{
		if ( !player.IsValid() || !Car.IsValid() )
			return null;

		// Already inside this car: "use" must fall through to leaving, not swap seats.
		var current = player.GetComponentInParent<CarSeat>();
		if ( current.IsValid() && current.Car == Car )
			return null;

		var from = player.WorldPosition;
		return Car.Seats
			.Where( s => s.IsValid() && s.CanEnter( player ) )
			.OrderBy( s => s.WorldPosition.Distance( from ) )
			.FirstOrDefault();
	}

	bool IPressable.CanPress( IPressable.Event e ) => PickSeat( e.Source as PlayerController ).IsValid();

	bool IPressable.Press( IPressable.Event e )
	{
		var player = e.Source as PlayerController;
		var seat = PickSeat( player );
		return seat.IsValid() && seat.TryEnter( player );
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var seat = PickSeat( e.Source as PlayerController );
		if ( !seat.IsValid() )
			return null;

		return new IPressable.Tooltip( seat.TooltipTitle, seat.TooltipIcon, seat.TooltipDescription );
	}
}
