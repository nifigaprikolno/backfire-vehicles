using System;
using Sandbox;

/// <summary>
/// Defines the interior cabin box where loose rigidbody props are contained, and an optional reach
/// sphere around a passenger seat so loose interior objects always remain reachable. All values are
/// in the vehicle's local space (x forward, y left, z up).
/// </summary>
[Title( "Cabin Zone" )]
[Category( "Vehicles" )]
[Icon( "crop_free" )]
public sealed class CabinZone : Component
{
	/// <summary>Centre of the cabin box, car space.</summary>
	[Property] public Vector3 Center { get; set; } = new( -2f, 0f, 4f );

	/// <summary>Half sizes of the cabin box: loose items are clamped inside.</summary>
	[Property] public Vector3 Extents { get; set; } = new( 40f, 26f, 24f );

	/// <summary>Centre of the passenger's reach (roughly the lap), car space.</summary>
	[Property] public Vector3 ReachCenter { get; set; } = new( 2f, -12f, -4f );

	/// <summary>An item farther than this from <see cref="ReachCenter"/> is pulled back toward it.</summary>
	[Property] public float ReachRadius { get; set; } = 40f;

	/// <summary>Fraction of the speed into a wall that comes back (0 = dead stop, 1 = perfect bounce).</summary>
	[Property, Range( 0f, 1f )] public float Bounce { get; set; } = 0.25f;

	/// <summary>Acceleration (units/s²) pulling a loose item back into reach.</summary>
	[Property] public float ReachPull { get; set; } = 900f;

	/// <summary>The box is kept this far inside the cabin walls (units), so a loose item does not push into the car's own colliders.</summary>
	[Property] public float WallMargin { get; set; } = 3f;

	/// <summary>Fraction of the sliding speed and of the spin lost each step an item touches a wall (stops it spinning along the wall).</summary>
	[Property, Range( 0f, 1f )] public float WallFriction { get; set; } = 0.25f;

	/// <summary>Fastest spin a loose item may have, radians per second.</summary>
	[Property] public float MaxSpin { get; set; } = 8f;

	/// <summary>Keeps <paramref name="body"/> inside the box and inside reach. Call once per fixed step.</summary>
	public void Constrain( Rigidbody body, Vector3 carVelocity )
	{
		if ( !body.IsValid() )
			return;

		var tx = WorldTransform;
		var local = tx.PointToLocal( body.WorldPosition );
		var margin = Vector3.One * MathF.Max( 0f, WallMargin );
		var min = Center - Extents + margin;
		var max = Center + Extents - margin;

		// Velocity relative to the car, in car space.
		var vel = tx.Rotation.Inverse * (body.Velocity - carVelocity);
		var moved = false;
		var touched = false;

		for ( int axis = 0; axis < 3; axis++ )
		{
			var p = local[axis];
			if ( p < min[axis] )
			{
				local[axis] = min[axis];
				if ( vel[axis] < 0f ) vel[axis] = -vel[axis] * Bounce;
				moved = touched = true;
			}
			else if ( p > max[axis] )
			{
				local[axis] = max[axis];
				if ( vel[axis] > 0f ) vel[axis] = -vel[axis] * Bounce;
				moved = touched = true;
			}
		}

		// Soft pull back into reach.
		var toReach = ReachCenter - local;
		var dist = toReach.Length;
		if ( dist > ReachRadius && dist > 0.001f )
		{
			var excess = MathF.Min( 1f, (dist - ReachRadius) / ReachRadius );
			vel += toReach / dist * (ReachPull * excess * Time.Delta);
			moved = true;
		}

		// At a wall the item loses sliding speed and spin: clamping the position alone leaves the physics
		// pushing it into the wall again each step, which showed as an item spinning on the boundary.
		var spin = body.AngularVelocity;
		if ( touched )
		{
			var keep = 1f - WallFriction;
			vel *= keep;
			spin *= keep * keep;
		}

		var spinSpeed = spin.Length;
		if ( spinSpeed > MaxSpin )
			spin *= MaxSpin / spinSpeed;

		if ( moved )
		{
			body.WorldPosition = tx.PointToWorld( local );
			body.Velocity = carVelocity + tx.Rotation * vel;
		}

		if ( touched || spinSpeed > MaxSpin )
			body.AngularVelocity = spin;
	}

	protected override void DrawGizmos()
	{
		if ( !GameObject.IsValid() )
			return;

		Gizmo.Draw.Color = Color.Cyan.WithAlpha( 0.6f );
		Gizmo.Draw.LineBBox( new BBox( Center - Extents, Center + Extents ) );
		Gizmo.Draw.Color = Color.Green.WithAlpha( 0.6f );
		Gizmo.Draw.LineSphere( ReachCenter, ReachRadius );
	}
}
