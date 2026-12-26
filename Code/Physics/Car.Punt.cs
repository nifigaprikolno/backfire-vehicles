using System;
using Sandbox;

public partial class Car
{
	// ---------------------------------------------------------------- the arcade traffic punt
	//
	// WHY THIS EXISTS AT ALL, given the engine already resolves the contact.
	//
	// In the reference (Underground 2) a struck traffic car is thrown several metres up, tumbles
	// about one and a half turns a second, and stays in the air well over a second - while the car
	// that hit it keeps its heading and most of its speed and simply drives on. That asymmetry is
	// the whole feel, and NO collision shape can produce it: momentum is conserved, so whatever the
	// victim gains the hitter must lose. A better hull (a sloped nose and tail instead of our flat
	// boxes) buys the CHARACTER of the hit - an angled contact normal that lifts and rotates instead
	// of a pure horizontal shove - but never the magnitude and never the one-sidedness. Those are
	// scripted here, on top of whatever the solver already did.
	//
	// SCOPED DELIBERATELY NARROW, because the last scripted collision layer was switched off by
	// user verdict on 2026-08-14 for exactly one reason: it fired on everything, so brushing a guard
	// rail threw the car around. This one cannot do that. It only runs when a RACER hits AMBIENT
	// TRAFFIC, it never runs against the world, and each side of that pair gets its own half:
	//
	//   victim (traffic)  -> launched and tumbled          (PuntVictim)
	//   hitter (racer)    -> heading and speed handed back (PuntHitter)
	//
	// Both halves run from the car's OWN collision handler, so the pair needs no cross-talk.

	/// <summary>
	/// Master switch for the punt. Off leaves a racer-vs-traffic hit entirely to the solver, which
	/// reads as billiards: two flat boxes meeting face-on exchange a horizontal shove with almost no
	/// torque and no lift at all.
	/// </summary>
	[Property, Group( "Collision" )] public bool ArcadeTrafficPunt { get; set; } = true;

	/// <summary>Closing speed (units/s) a hit needs before the punt does anything. ~27 km/h: below
	/// this a racer nosing through queued traffic just pushes it, as it should.
	///
	/// Matched to TrafficPathDriver.DisableImpactSpeed on purpose. That is the speed at which a
	/// struck traffic car stops being steered, and a launched car that is still being steered would
	/// have its AI sawing at the wheel through the whole flight.</summary>
	[Property, Group( "Collision" )] public float PuntMinSpeed { get; set; } = 300f;

	/// <summary>Closing speed at which the punt is at full strength, units/s (~100 km/h). Between
	/// this and <see cref="PuntMinSpeed"/> everything below scales linearly.</summary>
	[Property, Group( "Collision" )] public float PuntFullSpeed { get; set; } = 1100f;

	/// <summary>Upward speed handed to the struck car at full severity, units/s. 580 is not a taste
	/// number: at this project's ~850 u/s^2 gravity it apexes at about five metres and stays up for
	/// ~1.4 s, which is what the reference footage measures.</summary>
	[Property, Group( "Collision" )] public float PuntLift { get; set; } = 580f;

	/// <summary>Speed along the hit direction handed to the struck car at full severity, units/s -
	/// what carries it down the road ahead of the car that hit it rather than straight sideways.</summary>
	[Property, Group( "Collision" )] public float PuntShove { get; set; } = 450f;

	/// <summary>Tumble handed to the struck car at full severity, rad/s. ~1.5 turns a second, matching
	/// the reference; for scale, the old MaxDramaSpin ceiling of 1.8 rad/s is a fifth of this.</summary>
	[Property, Group( "Collision" )] public float PuntSpin { get; set; } = 9f;

	/// <summary>Seconds a punted car flies as a pure ballistic body, with the in-air helpers
	/// (takeoff pitch kill, upright torque, angular damping, roll bleed) suspended. Those exist to
	/// make a JUMP land on its wheels, and they flatten a crash tumble in about a quarter second.</summary>
	[Property, Group( "Collision" )] public float PuntFlightTime { get; set; } = 2.5f;

	/// <summary>Share of the speed a traffic hit scrubbed off the RACER that is handed straight back,
	/// 0..1. The reference player barely slows for a traffic car; 1 would make traffic frictionless.</summary>
	[Property, Group( "Collision" ), Range( 0f, 1f )] public float PuntPlowSpeedKeep { get; set; } = 0.75f;

	/// <summary>Share of the racer's pre-hit HEADING restored after punting traffic, 0..1. Separate
	/// from the speed keep because being spun off line is what actually ends a run - the reference
	/// car does not visibly yaw at all when it clears a traffic car.</summary>
	[Property, Group( "Collision" ), Range( 0f, 1f )] public float PuntPlowHeadingKeep { get; set; } = 0.7f;

	/// <summary>Seconds left of the current punt's free flight. Read by ApplyAirStabilization.</summary>
	public float PuntFlightTimer { get; private set; }

	/// <summary>This body's velocity as of the start of the current fixed step - i.e. BEFORE the
	/// solver resolved any contact in it. The plow half needs to know what the hit cost, and there
	/// is no other way to ask: the collision callback already sees the resolved velocity.</summary>
	Vector3 m_preStepVelocity;

	/// <summary>When this car was last punted or last plowed through something, for the debounce
	/// below.</summary>
	TimeSince m_lastPunt = 999f;

	/// <summary>
	/// One crash is not one contact. A race-grade car carries TWO box colliders (body and cabin
	/// greenhouse), so a single collision raises OnCollisionStart once per collider pair that newly
	/// touches - and the punt would be applied once per callback. Two callbacks is 1160 u/s of lift
	/// instead of 580, which is a twenty-metre launch, and the sparks code next door already had to
	/// learn the same lesson. So a hit is one punt, and anything inside this window is the same hit.
	/// </summary>
	const float PuntDebounce = 0.35f;

	/// <summary>True while this car is being driven for a race - by a human or by the race AI. The
	/// punt's two halves are chosen by this: a racer plows, anything else flies.
	///
	/// TODO(traffic-v3): the predicate used to also look for the old RaceAIDriver component. That class
	/// went with the traffic system, so for now only a human-driven car counts as a racer - the new
	/// racer layer has to mark its cars again (a tag or its own agent component), otherwise an AI
	/// racer is treated as traffic and flies on contact.</summary>
	bool IsRacer => IsPlayerControlled;

	/// <summary>Per-fixed-step upkeep: remember the pre-contact velocity and run down the flight
	/// window. Called from UpdateRecoveryState, which already ticks once per fixed step.</summary>
	void TickPunt()
	{
		PuntFlightTimer = MathF.Max( 0f, PuntFlightTimer - Time.Delta );

		if ( Rigidbody.IsValid() )
			m_preStepVelocity = Rigidbody.Velocity;
	}

	/// <summary>
	/// Sorts a car-vs-car contact into hitter and victim and runs the matching half. Returns true if
	/// the pair was a racer-vs-traffic one, whichever side this car was on.
	/// </summary>
	bool TryArcadePunt( Collision collision, float impactSpeed, Car otherCar )
	{
		if ( !ArcadeTrafficPunt || otherCar is null || !Rigidbody.IsValid() )
			return false;

		if ( impactSpeed < PuntMinSpeed || m_lastPunt < PuntDebounce )
			return false;

		var span = MathF.Max( 1f, PuntFullSpeed - PuntMinSpeed );
		var severity = MathX.Clamp( ( impactSpeed - PuntMinSpeed ) / span, 0f, 1f );

		// The pair only counts if exactly one side is a racer. Traffic bumping traffic stays with
		// the solver (a queue nudging itself must not launch anything), and racer-vs-racer stays
		// with the solver too - wheel-to-wheel contact has to be symmetric and fair.
		if ( IsRacer && !otherCar.IsRacer )
		{
			m_lastPunt = 0f;
			PuntHitter( severity );
			return true;
		}

		if ( !IsRacer && otherCar.IsRacer )
		{
			m_lastPunt = 0f;
			PuntVictim( collision, severity, otherCar );
			return true;
		}

		return false;
	}

	/// <summary>
	/// Struck a kinematic TrafficCar (v3 traffic): triggers the arcade punt on the traffic car,
	/// and applies the plow effect (heading and speed conservation) to this racer.
	/// </summary>
	public bool TryArcadePuntTraffic( Collision collision, float impactSpeed, TrafficCar trafficCar )
	{
		if ( !ArcadeTrafficPunt || trafficCar is null || !Rigidbody.IsValid() )
			return false;

		if ( impactSpeed < PuntMinSpeed || m_lastPunt < PuntDebounce )
			return false;

		var span = MathF.Max( 1f, PuntFullSpeed - PuntMinSpeed );
		var severity = MathX.Clamp( ( impactSpeed - PuntMinSpeed ) / span, 0f, 1f );

		m_lastPunt = 0f;
		trafficCar.Punt( collision, severity, this, PuntShove, PuntLift, PuntSpin, PuntFlightTime );
		PuntHitter( severity );
		return true;
	}

	/// <summary>
	/// The struck traffic car: thrown up and down the road, and set tumbling.
	/// </summary>
	void PuntVictim( Collision collision, float severity, Car hitter )
	{
		// The contact normal on this side points away from the body that hit us - the direction we
		// are being shoved. Flattened, because its vertical part is whatever the two boxes happened
		// to overlap by and is noise; the lift below is a deliberate number instead.
		var normal = collision.Contact.Normal.Normal;
		var away = normal.WithZ( 0f );
		away = away.Length > 0.01f ? away.Normal : hitter.WorldRotation.Forward.WithZ( 0f ).Normal;

		// Bias the throw toward where the HITTER was going. Straight along the contact normal sends
		// a rear-ended car sideways off the road; the reference throws it down the road, ahead of
		// the car that hit it, which is also what keeps it on screen long enough to be worth doing.
		var heading = hitter.WorldRotation.Forward.WithZ( 0f );
		if ( heading.Length > 0.01f )
			away = ( away * 0.45f + heading.Normal * 0.55f ).Normal;

		Rigidbody.Velocity += away * ( PuntShove * severity ) + Vector3.Up * ( PuntLift * severity );

		// SPIN. The lever arm gives the honest part - a corner clip barrel-rolls, a square hit
		// barely rotates - but a square rear-ender is exactly the case the reference flips hardest,
		// and there the lever arm is nearly parallel to the shove so the cross product collapses to
		// nothing. So a deliberate pitch is mixed in, signed by which end was struck: hit from
		// behind the mass centre the nose comes up, hit ahead of it the tail does.
		var leverArm = collision.Contact.Point - WorldPosition;
		var cross = Vector3.Cross( leverArm, away );
		var lever = cross.Length > 0.01f ? cross.Normal : Vector3.Zero;

		var struckAhead = Vector3.Dot( leverArm, WorldRotation.Forward ) > 0f;
		var pitch = struckAhead ? -WorldRotation.Right : WorldRotation.Right;

		var axis = ( lever * 0.6f + pitch * 0.4f );
		if ( axis.Length > 0.01f )
			Rigidbody.AngularVelocity += axis.Normal * ( PuntSpin * severity );

		// Let it actually fly: the in-air helpers below would otherwise strip the pitch on the frame
		// the wheels leave the ground and then damp the rest of the tumble flat.
		PuntFlightTimer = PuntFlightTime;

		// A punted car is airborne and spinning, which is the state AutoRecoverWhenStuck is told to
		// treat as unrecoverable rather than as a stunt.
		RecentCollisionTimer = RecentCollisionWindow;
	}

	/// <summary>
	/// The racer that did the hitting: give back most of what the contact cost it.
	///
	/// Hands back a share of the speed the solver scrubbed and re-aims the velocity at the heading
	/// the car had going in. Both are shares of what was ACTUALLY lost, never additions, so the car
	/// can never leave a contact faster or straighter than it arrived - scraping along a line of
	/// traffic cannot be used to gain anything.
	/// </summary>
	void PuntHitter( float severity )
	{
		var before = m_preStepVelocity;
		var after = Rigidbody.Velocity;

		var speedBefore = before.Length;
		var speedAfter = after.Length;

		if ( speedBefore < 1f || speedAfter < 1f )
			return;

		// HEADING FIRST, then speed - restoring the direction of a vector whose length is about to
		// change is the same operation either way round, but doing it in this order means the speed
		// step below measures the length it is actually going to keep.
		var dir = after.Normal;
		var wanted = before.Normal;
		var keep = MathX.Clamp( PuntPlowHeadingKeep, 0f, 1f ) * severity;
		dir = Vector3.Lerp( dir, wanted, keep );

		if ( dir.Length < 0.01f )
			return;

		dir = dir.Normal;

		var lost = speedBefore - speedAfter;
		var speed = lost > 0f
			? speedAfter + lost * MathX.Clamp( PuntPlowSpeedKeep, 0f, 1f ) * severity
			: speedAfter;

		Rigidbody.Velocity = dir * speed;
	}
}
