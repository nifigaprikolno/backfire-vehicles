using System.Linq;
using System;
using Sandbox;

public partial class Car
{
	/// <summary>
	/// Below this contact speed a collision doesn't count as a collision at all for scoring -
	/// filters out resting contacts (parked cars touching bumpers register a ~0-speed contact).
	/// Deliberately far below <see cref="MinCollisionDramaSpeed"/>: a wall scrape should void a
	/// clean-driving bonus without needing to be dramatic.
	/// </summary>
	const float CollisionCountSpeed = 80f;

	/// <summary>
	/// Seconds since this chassis last made solid contact with anything (any new contact past
	/// <see cref="CollisionCountSpeed"/>). Style scoring reads this to gate Near Miss and
	/// clean-section awards.
	/// </summary>
	public TimeSince TimeSinceCollision { get; private set; } = 999999f;

	/// <summary>
	/// Same as <see cref="TimeSinceCollision"/>, but only contacts with another <see cref="Car"/> -
	/// style scoring resets the near-miss multiplier on these specifically (clipping traffic breaks
	/// the streak; scraping a wall doesn't).
	/// </summary>
	public TimeSince TimeSinceCarCollision { get; private set; } = 999999f;

	/// <summary>
	/// Seconds since collision DRAMA was last applied - the scripted shove and spin of a hard hit
	/// (<see cref="ApplyCollisionDrama"/>). Distinct from <see cref="TimeSinceCollision"/>: a soft scrape
	/// bumps that one but is not drama. Style scoring (CarRallyStyle) reads it to stop paying for tricks
	/// while the car is being flung around by a crash, and to pay for SURVIVE / EVASION instead.
	/// </summary>
	public TimeSince TimeSinceDrama { get; private set; } = 999999f;

	/// <summary>How long one drama moment lasts, from the hit: while it runs, tricks don't pay. 3 s covers
	/// the shove, the spin and the landing on most cars - raise it if the car is still visibly tumbling
	/// when tricks start paying again.</summary>
	[Property, Group( "Collision" )] public float DramaWindowSeconds { get; set; } = 3f;

	/// <summary>True while a hard collision is still throwing the car around.</summary>
	public bool IsInDrama => TimeSinceDrama < DramaWindowSeconds;

	/// <summary>
	/// Master switch for every SCRIPTED addition to a collision: the drama shove and spin, the frontal
	/// nose-over, and the post-hit grip/assist loosening. Off (the default) leaves collisions entirely
	/// to the engine's rigid-body solver - the natural response.
	///
	/// Off by user verdict 2026-08-14: with the scripted layer on, brushing a traffic car or a guard
	/// rail at a shallow angle threw the car around, because even a tangential contact fed the shove,
	/// the spin, and the grip strip. The events, the impact bookkeeping and the parked-car wake-up all
	/// stay on regardless - sound, AI and recovery depend on them.
	/// </summary>
	[Property, Group( "Collision" )] public bool ScriptedCollisionDrama { get; set; } = false;

	void Component.ICollisionListener.OnCollisionStart( Collision collision )
	{
		// ExternalFreeze owns the body (loading or replay); collision wake-up must not turn it dynamic.
		if ( ExternalFreeze ) return;

		// The player's capsule is solid, but walking or jumping into the car is not a vehicle crash.
		// The collider can be on a child and scene-authored players do not necessarily have a player tag.
		var other = collision.Other.GameObject;
		if ( other.IsValid() && (other.Tags.Has( "player" ) || other.Components.GetInAncestorsOrSelf<PlayerController>() is not null) )
			return;

		// Fires exactly once per new contact, not once per physics step a resting contact persists
		// (that's OnCollisionUpdate, which the engine doesn't even enable by default) - confirmed
		// from the engine's own collision-event dispatch, so no extra debouncing is needed here to
		// stop two stopped, touching bumpers from re-triggering every step.
		var impactSpeed = collision.Contact.NormalSpeed;
		NoteSnowbankCollision( collision );
		var otherCar = collision.Other.GameObject?.GetComponent<Car>( true );
		var trafficCar = collision.Other.GameObject?.GetComponent<TrafficCar>( true );

		LogWorldContact( collision, impactSpeed, otherCar, trafficCar );

		if ( impactSpeed > CollisionCountSpeed )
		{
			TimeSinceCollision = 0f;

			if ( otherCar is not null || trafficCar is not null )
				TimeSinceCarCollision = 0f;

			// WAKE a parking-locked car (kinematic, nobody driving - roadside parked traffic):
			// without this it stands like a rock and a hit reads as slamming a wall. Re-enable
			// motion and hand it the same drama shove; once it stops again the parking lock
			// re-engages on its own through the normal path.
			if ( Rigidbody is not null && !Rigidbody.MotionEnabled && !IsPlayerControlled && !IsAiControlled )
			{
				Rigidbody.MotionEnabled = true;

				// With the scripted layer off the engine's own solver moves the woken car - the wake
				// itself is the part that matters, a kinematic body reads as a wall either way.
				if ( ScriptedCollisionDrama && otherCar is not null )
					ApplyCollisionDrama( collision, impactSpeed );
			}
		}

		// Traffic v3: arcade punt or bumper shove for TrafficCar
		if ( trafficCar is not null )
		{
			if ( impactSpeed >= PuntMinSpeed )
				TryArcadePuntTraffic( collision, impactSpeed, trafficCar );
			else
				trafficCar.WakePhysical();
			return;
		}

		if ( impactSpeed < MinCollisionDramaSpeed )
			return;

		// THE ARCADE PUNT runs before the older drama layer and is independent of it: it is the one
		// that reproduces the reference's racer-vs-traffic hit, and it is scoped to exactly that pair
		// (see Car.Punt.cs). It deliberately suppresses nothing below - the sound, the sparks and the
		// impact bookkeeping all still want this contact.
		TryArcadePunt( collision, impactSpeed, otherCar );

		if ( ScriptedCollisionDrama && otherCar is not null )
		{
			ApplyCollisionDrama( collision, impactSpeed, otherCar );

			// LOOSEN THE CAR: the drama spin/shove above is pointless if stability assist and full
			// tire grip erase it within a couple of physics steps. Severity-scaled so a firm clip
			// loosens partially and a big hit fully; Max() so overlapping hits keep the deepest
			// loosening. Decay and the actual grip/assist effects live in Car.Physics.
			// SEVERITY STARTS AT ZERO, not at 0.4. The old floor meant the lightest qualifying tap
			// already stripped 40% of the stability assist and cut tire grip, so door-to-door contact
			// sent cars skating - they had no weight to them. Now a brush barely registers and only a
			// genuine slam loosens the car, which is what makes a hit feel like it carries mass.
			var over = MathF.Max( 0f, impactSpeed - MinCollisionDramaSpeed );
			var severity = MathX.Clamp( over / MathF.Max( 1f, CollisionSeverityRange ), 0f, 1f );
			m_collisionLoose = MathF.Max( m_collisionLoose, severity );

			// Arms the airborne-tumbling auto-recovery condition (see AutoRecoverWhenStuck): for
			// this window, being launched and spinning through the air counts as unrecoverable.
			RecentCollisionTimer = RecentCollisionWindow;
		}

		// frontal hits get the nose-over treatment against ANYTHING solid - a wall counts
		if ( ScriptedCollisionDrama )
			ApplyFrontalTumble( collision, impactSpeed );

		// TRACK SNAG PROBE: a hit against the WORLD (not another car) spills the flight recorder - the
		// frames leading in and the frames coming out - so a protruding bit of track can be found from
		// the data instead of by eye. Off by default; it is a survey tool.
		if ( LogWorldHits && otherCar is null && impactSpeed >= WorldHitLogSpeed )
			DumpSnagWindow( impactSpeed, collision.Other.GameObject?.Name ?? "?" );

		// Where the hit actually happened, published for listeners that need to put something AT the
		// contact rather than at the car. OnHardCollision carries only speed and the other car, and
		// widening that signature would break every existing subscriber (CarSound, CarAIDriver) for the
		// sake of one of them - so the detail rides alongside the event instead of inside it. Written
		// immediately before the invoke, so a handler always reads the impact it was called for.
		LastImpactPosition = collision.Contact.Point;
		LastImpactNormal = collision.Contact.Normal;
		LastImpactSpeed = impactSpeed;

		StampWallContact( collision.Contact.Normal );

		OnHardCollision?.Invoke( impactSpeed, otherCar );
	}

	/// <summary>Logs non-vehicle chassis contacts (&gt;40 u/s) with object path, tags, renderer presence and collider type.</summary>
	[Property, Group( "Debug" )] public bool LogWorldContacts { get; set; } = false;

	TimeSince sinceContactLog = 999f;
	GameObject lastContactLogged;

	/// <summary>
	/// Diagnostic: logs a new contact with something that is not a car, by name, parents, tags and whether anything in
	/// it is drawn. Player-driven car only, a few lines a second at most, nothing for the ground the wheels roll on.
	/// </summary>
	void LogWorldContact( Collision collision, float impactSpeed, Car otherCar, TrafficCar trafficCar )
	{
		if ( !LogWorldContacts || !IsPlayerControlled || otherCar is not null || trafficCar is not null || impactSpeed < 40f )
			return;

		var other = collision.Other.GameObject;
		if ( !other.IsValid() || (other == lastContactLogged && sinceContactLog < 2f) || sinceContactLog < 0.2f )
			return;

		lastContactLogged = other;
		sinceContactLog = 0f;

		var path = other.Name;
		for ( var p = other.Parent; p.IsValid() && p != Scene; p = p.Parent )
			path = $"{p.Name}/{path}";

		// drawn: a renderer on the object, under it, or on the object it is a collision child of; flora instances are drawn
		// by the flora renderer itself (instanced), so those count as drawn too
		var drawn = other.Components.GetAll<ModelRenderer>( FindMode.EnabledInSelfAndDescendants ).Any()
			|| path.Contains( "Flora" ) || path.Contains( "Grass" );
		for ( var p = other.Parent; !drawn && p.IsValid() && p != Scene; p = p.Parent )
			drawn = p.Components.Get<ModelRenderer>() is not null;
		Log.Info( $"[Backfire] hit: '{path}' at {collision.Contact.Point}, {impactSpeed * 0.0254f * 3.6f:F0} km/h normal, " +
			$"tags [{string.Join( ",", other.Tags.TryGetAll() )}], {(drawn ? "drawn" : "NOT DRAWN (no renderer)")}, " +
			$"collider {collision.Other.Collider?.GetType().Name ?? "?"}" );
	}

	/// <summary>World position of the contact that raised the most recent <see cref="OnHardCollision"/>.</summary>
	public Vector3 LastImpactPosition { get; private set; }

	/// <summary>Contact normal of that same impact.</summary>
	public Vector3 LastImpactNormal { get; private set; }

	/// <summary>Closing speed along the normal for that same impact, in units/s.</summary>
	public float LastImpactSpeed { get; private set; }

	/// <summary>
	/// Seconds since the car last touched something WALL-like: a contact whose normal is close to
	/// horizontal, i.e. a face the car is being pushed along rather than one it is resting on.
	///
	/// The launch pop reads this. Scraping the outside wall of a corner rolls the car onto its outer
	/// wheels and unloads the inner pair as fast as a ramp lip does, so the pop's unload test alone
	/// mistook every scrape for a jump - and re-armed the moment the body settled, which is what made
	/// each successive touch throw the car higher.
	/// </summary>
	public TimeSince TimeSinceWallContact { get; private set; } = 999f;

	/// <summary>Above this much horizontal-ness (1 = perfectly vertical face) a contact counts as a wall.</summary>
	[Property, Group( "Collision" )] public float WallNormalThreshold { get; set; } = 0.6f;

	void Component.ICollisionListener.OnCollisionUpdate( Collision collision )
	{
		// Runs while a contact persists, which is exactly what a scrape is. The engine does not
		// enable this callback in every build - the start callback below stamps the same clock, so
		// the guard still works if this one never fires.
		StampWallContact( collision.Contact.Normal );
		NoteSnowbankCollision( collision );
	}

	/// <summary>Marks the clock when a contact normal reads as a wall rather than as ground.</summary>
	void StampWallContact( Vector3 normal )
	{
		// A ground/ramp contact pushes the car UP (normal.z near 1); a wall pushes it sideways
		// (normal.z near 0). Anything flatter than the threshold is a wall.
		if ( MathF.Abs( normal.z ) < WallNormalThreshold )
			TimeSinceWallContact = 0f;
	}

	void Component.ICollisionListener.OnCollisionStop( CollisionStop collision )
	{
	}

	/// <summary>How strongly a head-on impact converts into a FORWARD tumble (rear kicks up over
	/// the nose). The spin added is impactSpeed * this / 100, rad/s.</summary>
	[Property, Group( "Collision" )] public float FrontalTumbleScale { get; set; } = 0.35f;

	/// <summary>
	/// Closing speed (units/s) a head-on hit needs before it tumbles the car at all; the spin grows from nothing above it.
	/// 0 keeps the old behaviour (every hard hit tumbles, scaled by its whole speed). S&Pace sets about 700 (~64 km/h):
	/// a rally car nudging a bank or a bale must not vault, a car driven into a wall at speed should go over.
	/// </summary>
	[Property, Group( "Collision" )] public float FrontalTumbleMinSpeed { get; set; } = 0f;

	/// <summary>Hard cap on the frontal-tumble spin, rad/s.</summary>
	[Property, Group( "Collision" )] public float MaxFrontalTumbleSpin { get; set; } = 3.5f;

	/// <summary>Fraction of the closing speed KEPT as forward/upward motion through a frontal
	/// crash - inertia carrying the car up and over the obstacle instead of stopping it dead.</summary>
	[Property, Group( "Collision" ), Range( 0f, 1f )] public float FrontalInertiaKeep { get; set; } = 0.2f;

	/// <summary>How much of the kept frontal momentum goes UP rather than forward. Was effectively 0.43 and turned every wall into a launch ramp; 0.08 keeps a hint of the nose lifting without the flight.</summary>
	[Property, Group( "Collision" ), Range( 0f, 0.5f )] public float FrontalInertiaUpShare { get; set; } = 0.08f;

	/// <summary>Share of the closing speed a head-on impact scrubs out of the car. 0.55 = a hard bite that reads as a crash while still letting an arcade recovery happen within a beat.</summary>
	[Property, Group( "Collision" ), Range( 0f, 1f )] public float FrontalSpeedKill { get; set; } = 0.55f;

	/// <summary>Ceiling on upward velocity immediately after a frontal impact, units/s. ~1.5 m/s of lift, no flight.</summary>
	[Property, Group( "Collision" )] public float MaxFrontalLift { get; set; } = 60f;

	/// <summary>Mass-centre HEIGHT (units above body origin) at which the tumble factor is 1 -
	/// the stock Golf's ~14. A taller CG than this flips proportionally harder (SUVs, loaded
	/// cars), a lower one (slammed/tuned) visibly resists the nose-over.</summary>
	[Property, Group( "Collision" )] public float TumbleReferenceCgHeight { get; set; } = 14f;

	/// <summary>
	/// The NFS crash flip: a hard HEAD-ON hit (contact ahead of the mass centre, impact mostly
	/// along the car's forward axis - another car or a wall alike) pitches the car nose-down /
	/// rear-up and carries part of its momentum forward and UP, so instead of stopping dead it
	/// vaults over what it hit. Axis note: spinning around -Right takes the rear up over the nose
	/// (verified against the engine's Forward/Left/Up basis by hand).
	/// </summary>
	void ApplyFrontalTumble( Collision collision, float impactSpeed )
	{
		if ( Rigidbody is null )
			return;

		var forward = WorldRotation.Forward;
		var normal = collision.Contact.Normal.Normal;
		var contactAhead = Vector3.Dot( collision.Contact.Point - WorldPosition, forward );
		var alongNose = MathF.Abs( Vector3.Dot( normal, forward ) );

		// frontal = the contact sits ahead of the mass centre AND the impact axis is mostly
		// longitudinal - side scrapes and rear-endings (received) don't flip
		if ( contactAhead < 25f || alongNose < 0.7f || impactSpeed < FrontalTumbleMinSpeed )
			return;

		// WEIGHT: the same angular impulse rotates a heavy car less (MassRatio = reference mass
		// over actual - an 810 kg hatch flips at 1x, a two-ton brick at ~0.4x, a kei car harder).
		var massFactor = MathX.Clamp( MassRatio, 0.4f, 2f );

		// CENTRE OF GRAVITY: the flip torque comes from momentum acting at the CG's HEIGHT above
		// the contact - a tall CG pole-vaults, a slammed one resists. Normalized to the stock
		// height so an untouched car is exactly 1x.
		var cgHeight = Rigidbody.OverrideMassCenter ? Rigidbody.MassCenterOverride.z : TumbleReferenceCgHeight;
		var cgFactor = MathX.Clamp( cgHeight / MathF.Max( 1f, TumbleReferenceCgHeight ), 0.5f, 2f );

		var tumble = MathF.Min( (impactSpeed - FrontalTumbleMinSpeed) * FrontalTumbleScale / 100f * massFactor * cgFactor, MaxFrontalTumbleSpin );
		Rigidbody.AngularVelocity += -WorldRotation.Right * tumble;

		// INERTIA: a head-on hit must EAT speed, not convert it into altitude. The old split sent
		// 0.45 of the kept momentum straight up, so hitting a wall at speed launched the car
		// instead of stopping it - the opposite of what a crash reads as, and it stacked with the
		// launch pop. Now the survivor is almost entirely forward (the car keeps sliding into what
		// it hit) with only a token lift, and the whole thing is capped: the closing speed is
		// removed from the body first, then a fraction handed back.
		var upShare = MathX.Clamp( FrontalInertiaUpShare, 0f, 0.5f );
		Rigidbody.Velocity += ( forward * ( 1f - upShare ) + WorldRotation.Up * upShare )
			* ( impactSpeed * FrontalInertiaKeep );

		// SPEED KILL: scrub a share of the closing speed out of the body along the impact normal.
		// Arcade racers recover fast, so this is deliberately a single hard bite rather than a long
		// grind - control comes back within a beat, but the speed does not.
		var into = Vector3.Dot( Rigidbody.Velocity, -normal );
		if ( into > 0f )
			Rigidbody.Velocity += normal * ( into * MathX.Clamp( FrontalSpeedKill, 0f, 1f ) );

		// ...and never let a frontal hit end with the car climbing.
		var v = Rigidbody.Velocity;
		if ( v.z > MaxFrontalLift )
			Rigidbody.Velocity = v.WithZ( MaxFrontalLift );
	}

	/// <summary>
	/// An extra scripted shove on a car-vs-car hit, on top of whatever the engine's own rigid-body
	/// solver already resolved - the native response alone tends to read as a flat, undramatic
	/// clip. Manipulates <see cref="Sandbox.Rigidbody.Velocity"/>/<see cref="Sandbox.Rigidbody.AngularVelocity"/>
	/// DIRECTLY rather than ApplyImpulseAt/ApplyForceAt - the engine's own impulse API left genuine
	/// ambiguity (across two separate research passes this session) over whether it expects a raw
	/// impulse or a target velocity delta, and a direct velocity change has no such ambiguity: it's
	/// exactly what it looks like.
	/// </summary>
	void ApplyCollisionDrama( Collision collision, float impactSpeed, Car otherCar = null )
	{
		if ( Rigidbody is null )
			return;

		// Marked before the impulse: from this instant the car is IN drama, which is what stops style
		// scoring from paying for a trick performed by a car that is being hurled through the air.
		TimeSinceDrama = 0f;

		var pushDirection = collision.Contact.Normal.Normal;
		var speedBoost = MathF.Min( impactSpeed * DramaImpulseScale, MaxDramaSpeedBoost );

		// MOMENTUM BIAS: hand a little more of the drama to the SLOWER car of the pair - the
		// faster car reads as plowing through, the slower one as getting knocked aside, which
		// is what momentum intuitively should do. This runs on each car's own handler with its
		// own bias, so the pair splits the drama asymmetrically without any cross-talk.
		if ( otherCar?.Rigidbody is not null )
		{
			var mySpeed = Rigidbody.Velocity.Length;
			var otherSpeed = otherCar.Rigidbody.Velocity.Length;
			var slowShare = mySpeed + otherSpeed > 1f ? otherSpeed / ( mySpeed + otherSpeed ) : 0.5f;
			speedBoost *= MathX.Lerp( 0.8f, 1.25f, slowShare ); // I'm the slow one -> up to 1.25x
		}

		Rigidbody.Velocity += pushDirection * speedBoost;

		// Spin proportional to how off-center the hit landed - a corner clip visibly rocks/spins
		// the car, a dead-center shove barely does, the same lever-arm idea as real torque.
		var leverArm = collision.Contact.Point - WorldPosition;
		var spinAxis = Vector3.Cross( leverArm, pushDirection );

		if ( spinAxis.Length > 0.01f )
			Rigidbody.AngularVelocity += spinAxis.Normal * MathF.Min( speedBoost * DramaSpinScale, MaxDramaSpin );
	}

	// ------------------------------------------------------------------ snag flight recorder
	//
	// A hit tells you WHERE a car touched the world but not how it got there, and the interesting part
	// of a snag is the approach: was it already sliding, was a wheel off the ground, did it climb a lip.
	// So the car keeps a short rolling history and, when it hits something solid, prints the frames
	// leading IN and keeps printing the frames coming OUT.

	struct SnagSample
	{
		public float T;
		public Vector3 Pos;
		public float Kmh;
		public bool Grounded;
		public float UpDot;
		public float Slip;      // angle between where it points and where it moves, degrees
	}

	SnagSample[] snagRing;
	int snagWrite;
	int snagFilled;
	int snagAfterLeft;
	int snagEventId;

	/// <summary>Called once per fixed step to keep the rolling history, and to spill the frames after a hit.</summary>
	void TickSnagRecorder()
	{
		if ( !LogWorldHits )
			return;

		snagRing ??= new SnagSample[SnagWindowFrames];

		var vel = Rigidbody is not null ? Rigidbody.Velocity : Vector3.Zero;
		var flat = vel.WithZ( 0 );
		var slip = flat.Length > 40f
			? MathF.Abs( Vector3.GetAngle( WorldRotation.Forward.WithZ( 0 ).Normal, flat.Normal ) )
			: 0f;

		var sample = new SnagSample
		{
			T = Time.Now,
			Pos = WorldPosition,
			Kmh = SpeedKmh,
			Grounded = IsGrounded,
			UpDot = Vector3.Dot( WorldRotation.Up, Vector3.Up ),
			Slip = slip,
		};

		snagRing[snagWrite] = sample;
		snagWrite = ( snagWrite + 1 ) % snagRing.Length;
		if ( snagFilled < snagRing.Length ) snagFilled++;

		if ( snagAfterLeft > 0 )
		{
			snagAfterLeft--;
			LogSnagSample( "after ", sample );
		}
	}

	void LogSnagSample( string tag, SnagSample s )
	{
		Log.Info( $"[snag {GameObject.Name} #{snagEventId} {tag}] t={s.T:F2} pos={s.Pos.x:F0},{s.Pos.y:F0},{s.Pos.z:F0} " +
			$"v={s.Kmh:F0} grounded={( s.Grounded ? 1 : 0 )} up={s.UpDot:F2} slip={s.Slip:F0}" );
	}

	/// <summary>Spills the recorded approach and arms the outbound frames.</summary>
	void DumpSnagWindow( float impactSpeed, string what )
	{
		snagEventId++;
		Log.Info( $"[snag {GameObject.Name} #{snagEventId} HIT   ] pos={WorldPosition.x:F0},{WorldPosition.y:F0},{WorldPosition.z:F0} " +
			$"v={SpeedKmh:F0} impact={impactSpeed:F0} hit={what}" );

		if ( snagRing is not null )
		{
			// oldest first, so the log reads forward in time into the hit
			var start = ( snagWrite - snagFilled + snagRing.Length ) % snagRing.Length;
			for ( var i = 0; i < snagFilled; i++ )
				LogSnagSample( "before", snagRing[( start + i ) % snagRing.Length] );
		}

		snagAfterLeft = SnagWindowFrames;
	}
}
