using System;
using Sandbox;

/// <summary>
/// Anti-snag wall assist. The track's collision is the raw imported mesh (concave, per-triangle), so a
/// protruding fence post or the lip of a height change can "grab" the chassis box and stop the car dead
/// or wedge it. This sweeps the chassis a short way along its travel each physics step and, on a GLANCING
/// hit against a near-vertical surface, removes the into-wall component of the velocity and lets the car
/// slide along the wall (with a tiny outward nudge to lift off a snagging edge) - the classic arcade
/// "wall ride". Head-on hits are left alone so a real crash still reads as a crash. Put this on the car
/// alongside <see cref="Car"/>; it helps the player and the AI alike.
/// </summary>
[Title( "Car Wall Smoothing" )]
[Category( "Physics" )]
[Icon( "safety_divider" )]
public sealed class CarWallSmoothing : Component
{
	[RequireComponent] public Car Car { get; set; }
	[RequireComponent] public Rigidbody Rigidbody { get; set; }

	/// <summary>Below this horizontal speed (units/s) the assist does nothing - no point deflecting a car that's barely moving.</summary>
	[Property] public float MinSpeed { get; set; } = 60f;

	/// <summary>Chassis half-extents used for the look-ahead sweep (a little smaller than the real box so it isn't always in contact).</summary>
	[Property] public Vector3 SweepHalfExtents { get; set; } = new( 60f, 28f, 10f );

	/// <summary>
	/// Constant look-ahead distance (units) for the sweep, on top of the per-step velocity distance.
	/// This is the "how early does the assist notice a wall" dial, and the geometry behind it: the sweep
	/// box reaches SweepHalfExtents.x (60) forward of the car's centre, the chassis half-length is 73,
	/// so the assist engages at 60 + speed*dt + MaxProbe from centre - i.e. (MaxProbe - 13) units BEYOND
	/// the front bumper, before the velocity term.
	///
	/// Was 40, which armed it a good 27 units clear of the bodywork at a standstill and ~60 at 180 km/h -
	/// the car started sliding along a barrier it had not reached yet. 12 puts the trigger essentially at
	/// contact while the velocity term still gives real anticipation where it matters (33 units at
	/// 180 km/h, so the sweep still sees the wall a frame before the collision solver does).
	/// </summary>
	[Property] public float MaxProbe { get; set; } = 12f;

	/// <summary>
	/// How head-on a hit may be and still get slide assist: |dot(travel, wallNormal)|. 0 is a pure
	/// glancing graze, 1 is dead head-on. Above this the hit is treated as a real frontal crash and left
	/// to the normal physics. ~0.72 ≈ within 44° of the wall.
	/// </summary>
	[Property, Range( 0.3f, 0.95f )] public float MaxGlanceDot { get; set; } = 0.72f;

	/// <summary>How strongly the velocity is redirected along the wall, 0..1. 1 fully removes the into-wall component in one step; lower is gentler.</summary>
	[Property, Range( 0f, 1f )] public float SlideStrength { get; set; } = 0.7f;

	/// <summary>
	/// Small outward speed (units/s) added along the wall normal so the chassis lifts off a snagging vertex
	/// instead of re-catching it. This is also the knob that decides whether the car can TOUCH a wall.
	///
	/// Was 25, which is a sustained push away from the surface: the car rode alongside a barrier without
	/// ever contacting it, so a scrape could only happen through an impact steep enough to fail the
	/// MaxGlanceDot filter - only at speed and at a big angle. CarSparks' scrape probe found nothing the
	/// rest of the time because there genuinely was nothing to find.
	///
	/// At 6 the redirection along the wall still happens, which is what stops the car catching, but it no
	/// longer holds the bodywork off the barrier.
	/// </summary>
	[Property] public float OutwardNudge { get; set; } = 6f;

	protected override void OnFixedUpdate()
	{
		if ( !Rigidbody.IsValid() || !Car.IsValid() )
			return;

		// Only while grounded - an airborne car has no business being "deflected" off a wall it's flying past.
		if ( !Car.IsGrounded )
			return;

		var velocity = Rigidbody.Velocity;
		var horizontal = velocity.WithZ( 0f );
		var speed = horizontal.Length;
		if ( speed < MinSpeed )
			return;

		var dir = horizontal / speed;
		var from = WorldPosition + Vector3.Up * 18f;   // roughly chassis mid-height
		var dist = speed * Time.Delta + MaxProbe;

		var tr = Scene.Trace
			.Box( SweepHalfExtents * 2f, from, from + dir * dist )
			.IgnoreGameObjectHierarchy( GameObject )
			// "item"/"player"/"carghost": loose things in and around the car (the navigator's tablet, the people) are not
			// walls; the sweep used to start inside them and "slide" the car off a wall that was in its own cabin
			// "flora" (F11): a tree or a rock is not a wall to slide along - the assist steered the car round a trunk it
			// hit off-centre (any off-centre hit on a round trunk reads as "glancing"), so the crash never happened
			.WithoutTags( "car", "carghost", "trigger", "item", "player", "flora", "heavyprop", "debris" )
			.Run();

		// a sweep that starts inside something has no wall to slide along (its normal is meaningless)
		if ( !tr.Hit || tr.StartedSolid )
			return;

		var n = tr.Normal;

		// Walls only: a near-vertical surface (small |z| normal). A floor/ramp has a mostly-up normal and
		// must be left to the suspension.
		if ( MathF.Abs( n.z ) > 0.55f )
			return;

		var into = Vector3.Dot( velocity, -n );   // closing speed into the wall
		if ( into <= 0f )
			return;

		// Glancing only: a head-on hit should still stop the car, not slingshot it along the wall.
		if ( MathF.Abs( Vector3.Dot( dir, n ) ) > MaxGlanceDot )
			return;

		// Slide: strip the into-wall component and keep the tangential motion, plus a small outward nudge.
		var tangential = velocity - n * Vector3.Dot( velocity, n );
		var target = tangential + n * OutwardNudge;
		Rigidbody.Velocity = Vector3.Lerp( velocity, target, SlideStrength );
	}
}
