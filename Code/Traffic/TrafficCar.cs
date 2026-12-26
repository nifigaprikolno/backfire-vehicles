using System;
using Sandbox;

public enum TrafficCarState
{
	Kinematic,
	Physical
}

/// <summary>
/// One AI traffic car: a body placed from an arc length every tick. No physics, no steering, no
/// controller - see <see cref="TrafficSystem"/> for why traffic is kinematic by decision
/// (TRAFFIC-V3-DESIGN.md 3.1), and for the units.
///
/// UNITS: engine units throughout. <see cref="TrafficSystem"/> keeps its own properties in metres
/// and converts once on the way in, and <see cref="TrafficNetwork"/> converts once on the way to the
/// file; nothing here converts anything.
///
/// The car owns no route of its own. It holds a path index and an arc length, asks the baked network
/// where that puts it and how fast it may go, and at the end of the path takes one of the ways on
/// that the bake already decided. A dead end (120 of the 152 paths have no way on) means "recycle
/// me", not "drive into the wall".
///
/// The junction is DRIVEN, not jumped: the way on stores how far the next path's entry point is from
/// this one's end (median 33 m, up to 99 m), and the car covers that straight distance at speed
/// before it carries on. Teleporting that far is visible, and the gap is real road.
/// </summary>
[Title( "Traffic Car" )]
[Category( "Traffic" )]
[Icon( "directions_car" )]
public sealed class TrafficCar : Component
{
	/// <summary>The system that spawned this car and owns the network it drives on.</summary>
	public TrafficSystem Owner { get; set; }

	/// <summary>State of this car: kinematic by default, physical when punted/hit.</summary>
	public TrafficCarState State { get; private set; } = TrafficCarState.Kinematic;

	public Rigidbody Rigidbody { get; set; }
	public BoxCollider Collider { get; set; }

	TimeSince timeSincePhysical;

	/// <summary>Index into the baked network's path list.</summary>
	public int Path { get; set; }

	/// <summary>Arc length along <see cref="Path"/>, engine units from its start.</summary>
	public float S { get; set; }

	/// <summary>Stable per-car number: picks the way on at a junction and spreads the fleet over
	/// several ways instead of queueing everyone down the best one (no per-car state, no random
	/// numbers on the hot path).</summary>
	public int Salt { get; set; }

	/// <summary>How much of the baked limit this car actually drives, 0.85 .. 1.15. A street where
	/// every car drives the same speed reads as a convoy; the bake gives a limit, the fleet gives it
	/// spread.</summary>
	public float SpeedScale { get; set; } = 1f;

	/// <summary>The source corridor this path was chained from, for the debug HUD.</summary>
	public string PathName { get; set; } = "";

	// A junction crossing in progress: the straight run from where the last path ended to the entry
	// point on the next one.
	bool bridging;
	Vector3 bridgeDir;
	float bridgeLeft;

	// Handovers are capped per tick: a way on may join its target at the target's very end, so one
	// tick can legitimately walk a chain of paths. A runaway chain is a data problem, and it must
	// not turn into a lock-up.
	const int MaxHandoversPerTick = 4;

	protected override void OnUpdate()
	{
		if ( State == TrafficCarState.Physical )
		{
			if ( timeSincePhysical > 2f && Rigidbody.IsValid() && Rigidbody.Velocity.Length < 20f )
			{
				Owner?.RetirePunted( this );
				return;
			}
			if ( timeSincePhysical > 7f )
			{
				Owner?.RetirePunted( this );
				return;
			}
			return;
		}

		var net = Owner?.Net;
		if ( net is null || Path < 0 || Path >= net.Count )
		{
			GameObject.Destroy();
			return;
		}

		var step = net.LimitAt( Path, S ) * SpeedScale * Time.Delta;
		if ( step <= 0.001f )
			return;

		if ( bridging )
		{
			CrossBridge( net, step );
			return;
		}

		Drive( net, step, 0 );
	}

	/// <summary>Move along the path by <paramref name="step"/> engine units, handing over to the way
	/// on when the path runs out.</summary>
	void Drive( TrafficNetwork net, float step, int handovers )
	{
		var length = net.LengthOf( Path );

		while ( step > 0f && S + step >= length )
		{
			step -= length - S;
			S = length;
			Pose( net );

			if ( !TakeWayOn( net ) )
				return;

			if ( bridging )
			{
				CrossBridge( net, step );
				return;
			}

			if ( ++handovers > MaxHandoversPerTick )
			{
				Pose( net );
				return;
			}

			length = net.LengthOf( Path );
		}

		S += step;
		Pose( net );
	}

	/// <summary>Take the way on from the end of the current path, or ask to be recycled at a dead
	/// end. Returns false when the car has been recycled.</summary>
	bool TakeWayOn( TrafficNetwork net )
	{
		var next = net.NextPath( Path, Salt );
		if ( next < 0 )
		{
			Owner.OnDeadEnd( this );
			return false;
		}

		var at = net.EntryAt( Path, Salt );
		var target = net.PointAt( next, at );
		var delta = target - WorldPosition;
		var distance = delta.Length;

		Path = next;
		S = at;

		// Most ways on are a real gap across a junction; when the two paths do touch, there is
		// nothing to drive and the car simply carries on.
		if ( distance < 1f )
		{
			Pose( net );
			return true;
		}

		bridging = true;
		bridgeDir = delta / distance;
		bridgeLeft = distance;
		return true;
	}

	/// <summary>Drive the straight run across a junction, then carry on along the new path with
	/// whatever distance is left in this tick.</summary>
	void CrossBridge( TrafficNetwork net, float step )
	{
		var travel = MathF.Min( step, bridgeLeft );
		WorldPosition += bridgeDir * travel;
		WorldRotation = Rotation.LookAt( bridgeDir, Vector3.Up ) * Owner.ModelYawRotation;
		bridgeLeft -= travel;

		if ( bridgeLeft > 1e-3f )
			return;

		bridging = false;
		Pose( net );

		var leftover = step - travel;
		if ( leftover > 0f )
			Drive( net, leftover, 1 );
	}

	/// <summary>Put the body where the arc length says it is, pointing the way the path runs.</summary>
	void Pose( TrafficNetwork net )
	{
		WorldPosition = net.PointAt( Path, S ) + Vector3.Up * Owner.RideHeightUnits;
		WorldRotation = Rotation.LookAt( net.ForwardAt( Path, S ), Vector3.Up ) * Owner.ModelYawRotation;
	}

	/// <summary>Plan-view distance to another car, engine units - used by the spawner to keep two
	/// cars from materialising inside each other.</summary>
	public float PlanDistanceTo( Vector3 position )
	{
		var d = WorldPosition - position;
		return MathF.Sqrt( d.x * d.x + d.y * d.y );
	}

	/// <summary>
	/// Struck at speed: converts to a dynamic physical body with vertical lift, directional shove
	/// and tumble torque matching the arcade punt feel.
	/// </summary>
	public void Punt( Collision collision, float severity, Car hitter, float shove, float lift, float spin, float flightTime )
	{
		if ( State == TrafficCarState.Physical )
			return;

		State = TrafficCarState.Physical;
		timeSincePhysical = 0f;

		if ( Rigidbody.IsValid() )
		{
			Rigidbody.MotionEnabled = true;

			var normal = collision.Contact.Normal.Normal;
			var away = normal.WithZ( 0f );
			away = away.Length > 0.01f ? away.Normal : hitter.WorldRotation.Forward.WithZ( 0f ).Normal;

			var heading = hitter.WorldRotation.Forward.WithZ( 0f );
			if ( heading.Length > 0.01f )
				away = ( away * 0.45f + heading.Normal * 0.55f ).Normal;

			Rigidbody.Velocity += away * ( shove * severity ) + Vector3.Up * ( lift * severity );

			var leverArm = collision.Contact.Point - WorldPosition;
			var cross = Vector3.Cross( leverArm, away );
			var lever = cross.Length > 0.01f ? cross.Normal : Vector3.Zero;

			var struckAhead = Vector3.Dot( leverArm, WorldRotation.Forward ) > 0f;
			var pitch = struckAhead ? -WorldRotation.Right : WorldRotation.Right;

			var axis = lever * 0.6f + pitch * 0.4f;
			if ( axis.Length > 0.01f )
				Rigidbody.AngularVelocity += axis.Normal * ( spin * severity );
		}

		Owner?.OnCarPunted( this );
	}

	/// <summary>
	/// Struck at low speed: wakes the Rigidbody without ballistic impulse so the player can push it.
	/// </summary>
	public void WakePhysical()
	{
		if ( State == TrafficCarState.Physical )
			return;

		State = TrafficCarState.Physical;
		timeSincePhysical = 0f;

		if ( Rigidbody.IsValid() )
			Rigidbody.MotionEnabled = true;

		Owner?.OnCarPunted( this );
	}
}
