using System;
using System.Linq;
using Sandbox;

public partial class Car
{
	/// <summary>
	/// Tags used by the reset-invincibility window (rules live in ProjectSettings/Collision.config):
	/// every car is tagged "car" at startup, and a recovering car additionally wears "carghost",
	/// whose rules ignore "car"/"carghost"/"solid" - so it can't be shoved by another car or a
	/// physics prop it respawned into - while the map's static geometry (built-in "world" tag) is
	/// deliberately NOT ignored: a recovering car still collides with the environment normally.
	/// This replaced the old approach of disabling the chassis colliders outright, which ghosted
	/// the car through the map too.
	/// </summary>
	const string CarTag = "car";
	const string GhostTag = "carghost";

	/// <summary>Clearance (units) above the traced road surface a checkpoint respawn is dropped from, on top of RespawnHeightOffset. Enough that the body never starts inside the geometry - a car spawned intersecting the map gets pushed straight through it by the solver.</summary>
	[Property, Group( "Reset" )] public float CheckpointRespawnClearance { get; set; } = 30f;

	/// <summary>How far above a checkpoint the ground probe starts (units) - high enough to clear a car sitting on the marker.</summary>
	[Property, Group( "Reset" )] public float GroundProbeUp { get; set; } = 400f;

	/// <summary>How far below a checkpoint the ground probe reaches (units).</summary>
	[Property, Group( "Reset" )] public float GroundProbeDown { get; set; } = 800f;

	/// <summary>
	/// Watchdog for the one failure the stuck timer cannot see: the chassis ending up INSIDE the
	/// map. <see cref="UpdateStuckTimer"/> only knows about rolled-over and tumbling, both of which
	/// need the car to be resting on something. A car that has been pushed into the geometry is
	/// neither - it is either wedged in solid with no wheel loaded, or already accelerating into the
	/// void below the world, and in both cases it stays that way forever.
	/// </summary>
	[Property, Group( "Reset" )] public bool RecoverWhenInsideGeometry { get; set; } = true;

	/// <summary>Radius (units) of the probe sunk at the chassis centre to test for being buried. Small enough to sit well inside the body shell, so it only reports solid when the body really is intersecting something.</summary>
	[Property, Group( "Reset" )] public float InsideGeometryProbeRadius { get; set; } = 8f;

	/// <summary>Seconds the chassis centre must stay inside solid geometry before recovering. A hard landing can bury the body for a frame or two and the solver pushes it out on its own; only a state that persists is a real trap.</summary>
	[Property, Group( "Reset" )] public float InsideGeometryGrace { get; set; } = 0.4f;

	/// <summary>How far (units) below the last known-good position counts as having fallen out of the world. Recovered immediately, with no grace period - there is nothing to wait for once the car is in freefall under the map.</summary>
	[Property, Group( "Reset" )] public float FallThroughDepth { get; set; } = 3000f;

	/// <summary>
	/// How steep a surface may be and still be landed on, as the upward part of its normal. 0.86 is
	/// about thirty degrees - a street camber or a ramp, but not a wall or a roof pitch.
	/// </summary>
	[Property, Group( "Reset" ), Range( 0.5f, 1f )] public float MinLandingNormalZ { get; set; } = 0.86f;

	/// <summary>How far around the requested spot to look for level ground before giving up and using whatever is directly below, in units.</summary>
	[Property, Group( "Reset" )] public float LandingSearchRadius { get; set; } = 400f;

	/// <summary>
	/// Radius of the footprint the landing spot must have CLEAR, in units. A little over the car's
	/// half-diagonal, so all four corners land on the same floor.
	/// </summary>
	/// <remarks>
	/// Flatness alone accepts two spots that wreck a reset: the TOP of a wall (dead flat, a car
	/// width wide, the car perches, tips over the side and falls out of the world) and the ground
	/// RIGHT AT a wall's base (flat too, but half the car materialises inside the wall). Both are
	/// caught the same way - probe the footprint's edges and demand they all reach ground within
	/// <see cref="LandingClearanceTolerance"/> of the centre: on a wall top the edge probes fall to
	/// the street far below, at a wall base one of them lands on top of the wall far above.
	/// </remarks>
	[Property, Group( "Reset" )] public float LandingClearanceRadius { get; set; } = 85f;

	/// <summary>Max height difference (units) between the landing centre and its footprint-edge probes before the spot counts as broken ground.</summary>
	[Property, Group( "Reset" )] public float LandingClearanceTolerance { get; set; } = 40f;

	/// <summary>
	/// Where the suspension sits at rest, as a fraction of <see cref="SpringLength"/> already used
	/// up by the car's own weight. Half travel is the usual static stance; it only decides the height
	/// the car is placed at, and the springs settle the rest within a step or two either way.
	/// </summary>
	[Property, Group( "Reset" ), Range( 0f, 0.95f )] public float RestCompressionFraction { get; set; } = 0.5f;

	/// <summary>
	/// Comma-separated tags the "buried in geometry" probe does not count: things that move around inside or beside the car
	/// and are not map geometry (a carried or dropped item, the people). Without this a tablet lying in the cabin read as
	/// "the chassis is inside the map" and reset the car at speed.
	/// </summary>
	[Property, Group( "Reset" )] public string BuriedIgnoreTags { get; set; } = "item,player";

	float InsideGeometryTimer;

	/// <summary>
	/// Height of the car's ORIGIN above the ground when it is standing on its wheels.
	///
	/// Worked from the same numbers the suspension uses rather than guessed: a wheel hangs from
	/// <see cref="CarAxle.MountHeight"/>, the spring gives it <see cref="SpringLength"/> of travel,
	/// and the tyre adds its radius underneath. So the origin sits at
	/// <c>SpringLength - compression + WheelRadius - MountHeight</c> above the contact patch. The
	/// taller of the two axles wins, or the lower one starts underground.
	/// </summary>
	float RestStance()
	{
		var travel = SpringLength * ( 1f - RestCompressionFraction );

		// Plain null checks: CarAxle is not an IValid, so the usual .IsValid() extension does not
		// apply to it.
		var front = FrontAxle is not null ? travel + FrontAxle.WheelRadius - FrontAxle.MountHeight : 0f;
		var rear = RearAxle is not null ? travel + RearAxle.WheelRadius - RearAxle.MountHeight : 0f;

		return MathF.Max( MathF.Max( front, rear ), 1f );
	}

	/// <summary>
	/// The nearest patch of ground flat enough to stand a car on, at or around <paramref name="around"/>.
	///
	/// Straight down first, because that is what the caller asked for. Only if the surface there is
	/// too steep does it widen out - a ring of probes at growing radius, keeping the flattest hit
	/// rather than the first, so a car reset against a kerb, a bank or a ramp ends up on the road
	/// beside it instead of balanced on the slope.
	///
	/// Returns false only when there is nothing solid anywhere near, which leaves the caller to fall
	/// back to a different recovery spot entirely.
	/// </summary>
	bool FindLanding( Vector3 around, out Vector3 point, out Vector3 normal )
	{
		// Locals, not the out parameters - C# refuses out params inside local functions (CS1628).
		var bestPoint = around;
		var bestNormal = Vector3.Up;
		var best = float.MinValue;
		var found = false;

		bool Probe( Vector3 at, out Vector3 hitPoint, out Vector3 hitNormal )
		{
			// OTHER CARS ARE NOT GROUND. The probes only skipped this car and the ghost tag, so a
			// recovery could pick the roof of a neighbouring traffic car as its landing: flat enough,
			// clear enough, and about to drive away. The car perched on it reads as upright to the
			// wedge watchdog until the pile shifts, at which point it recovers again - one of the
			// feeders of the repeat-recovery loop.
			var tr = Scene.Trace.Ray( at + Vector3.Up * GroundProbeUp, at - Vector3.Up * GroundProbeDown )
				.IgnoreGameObjectHierarchy( GameObject )
				.WithoutTags( GhostTag, "traffic", "car" )
				.Run();

			hitPoint = tr.HitPosition;
			hitNormal = tr.Normal;
			return tr.Hit;
		}

		// A candidate is only a LANDING if the whole footprint agrees on the floor - see
		// LandingClearanceRadius for the two wall failures this exists to reject.
		bool Clear( Vector3 at )
		{
			for ( var i = 0; i < 4; i++ )
			{
				var angle = i * MathF.PI * 0.5f;
				var edge = at + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ) * LandingClearanceRadius;

				if ( !Probe( edge, out var p, out var n ) )
					return false;

				if ( MathF.Abs( p.z - at.z ) > LandingClearanceTolerance )
					return false;

				if ( n.z < MinLandingNormalZ * 0.9f )
					return false;
			}

			return true;
		}

		// Flat AND clear returns at once; a merely flat spot is remembered only as a fallback, so a
		// wall top can never beat the road beside it. Score: clear flat > flat > anything.
		bool Consider( Vector3 p, Vector3 n, out bool done )
		{
			done = false;

			var score = n.z + ( n.z >= MinLandingNormalZ && Clear( p ) ? 2f : 0f );
			if ( score <= best )
				return false;

			bestPoint = p;
			bestNormal = n;
			best = score;
			found = true;
			done = score >= MinLandingNormalZ + 2f;
			return true;
		}

		if ( Probe( around, out var centrePoint, out var centreNormal ) )
		{
			Consider( centrePoint, centreNormal, out var done );
			if ( done )
			{
				point = bestPoint;
				normal = bestNormal;
				return true;
			}
		}

		// Two rings of eight. Enough to find the road next to whatever the car is wedged against,
		// without turning a reset into a search.
		for ( var ring = 1; ring <= 2; ring++ )
		{
			var radius = LandingSearchRadius * ring * 0.5f;

			for ( var i = 0; i < 8; i++ )
			{
				var angle = i * MathF.PI * 0.25f;
				var at = around + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f ) * radius;

				if ( !Probe( at, out var p, out var n ) )
					continue;

				Consider( p, n, out var done );
				if ( done )
				{
					point = bestPoint;
					normal = bestNormal;
					return true;
				}
			}
		}

		point = bestPoint;
		normal = bestNormal;
		return found;
	}

	/// <summary>
	/// Called every fixed step from <see cref="UpdateRecoveryState"/>. Skipped during the
	/// post-reset window, when the car is deliberately being dropped in from a height and may well
	/// clip something on the way down.
	/// </summary>
	void TickGeometryFailsafe()
	{
		if ( !RecoverWhenInsideGeometry || ResetInvincibilityTimer > 0f )
		{
			InsideGeometryTimer = 0f;
			return;
		}

		if ( LastValidPosition.z - WorldPosition.z > FallThroughDepth )
		{
			InsideGeometryTimer = 0f;
			Log.Warning( $"[Backfire] auto-recover: FELL {LastValidPosition.z - WorldPosition.z:F0} u below the last valid position at {WorldPosition}, {SpeedKmh:F0} km/h" );
			AutoRecover();
			return;
		}

		// The CHASSIS CENTRE, not WorldPosition: a car's origin generally sits at the bottom of the
		// body, where a probe of any radius is legitimately touching the road every single frame.
		var shell = GameObject.GetComponent<Collider>( true );
		if ( !shell.IsValid() )
			return;

		var centre = shell.GetWorldBounds().Center;

		// one WithoutTags call with every tag, so it does not matter whether repeated calls add or replace
		var skip = new System.Collections.Generic.List<string> { GhostTag };
		if ( !string.IsNullOrWhiteSpace( BuriedIgnoreTags ) )
			skip.AddRange( BuriedIgnoreTags.Split( ',', System.StringSplitOptions.RemoveEmptyEntries | System.StringSplitOptions.TrimEntries ) );

		var probe = Scene.Trace.Sphere( InsideGeometryProbeRadius, centre, centre )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( skip.ToArray() )
			.Run();
		var buried = probe.StartedSolid;

		if ( !buried )
		{
			InsideGeometryTimer = 0f;
			return;
		}

		InsideGeometryTimer += Time.Delta;

		if ( InsideGeometryTimer >= InsideGeometryGrace )
		{
			InsideGeometryTimer = 0f;

			// say WHAT the chassis centre is inside: a recovery out of nowhere is otherwise impossible to explain
			var other = probe.GameObject;
			var path = other.IsValid() ? other.Name : "?";
			for ( var p = other?.Parent; p.IsValid() && p != Scene; p = p.Parent )
				path = $"{p.Name}/{path}";
			Log.Warning( $"[Backfire] auto-recover: BURIED at {centre} ({SpeedKmh:F0} km/h) in '{path}', tags [{(other.IsValid() ? string.Join( ",", other.Tags.TryGetAll() ) : "")}], collider {probe.Collider?.GetType().Name ?? "?"}, hit at {probe.HitPosition}" );
			AutoRecover();
		}
	}

	void SetRecoveryGhost( bool ghosted )
	{
		if ( ghosted )
			GameObject.Tags.Add( GhostTag );
		else
			GameObject.Tags.Remove( GhostTag );
	}

	/// <summary>
	/// Tell the recovery system the car has been MOVED by something other than driving - a traffic
	/// respot, a spawn, an editor drop, the end of a far-LOD glide - so that everything it remembers
	/// about "where this car was safely standing" is thrown away and re-anchored here.
	///
	/// WHY THIS HAS TO EXIST. <see cref="LastValidPosition"/> is only written while the car is
	/// grounded and upright, and <see cref="TickGeometryFailsafe"/> reads it as the definition of
	/// "the car has fallen out of the world": a drop of more than FallThroughDepth below it triggers
	/// a recovery. Teleport a car across the map without touching that reference and the two numbers
	/// describe different places. Bayview's districts span some 23,500 units of relief, so moving a
	/// pooled traffic car from a high district to a low street clears the 3,000-unit threshold on the
	/// spot: the failsafe recovers it, the recovery does not update the reference either, and the car
	/// enters a recover-every-2.4-seconds loop that reads on screen as a car flickering in place and
	/// never going anywhere. That is the "перманентный ресет" the user reported, and it is not a
	/// traffic bug - traffic simply teleports more often than anything else does.
	/// </summary>
	public void NotifyTeleported()
	{
		LastValidPosition = WorldPosition;
		LastValidRotation = WorldRotation;
		InsideGeometryTimer = 0f;
		StuckTimer = 0f;

		// Give the car the same settling window a real recovery gets, so a respot that lands a wheel
		// briefly inside a kerb is not immediately "buried in geometry" again.
		ResetInvincibilityTimer = ResetInvincibilityDuration;
	}
	/// <summary>
	/// Continuously remembers the last grounded, upright position as a safe recovery point, ticks
	/// down the post-reset invincibility window, watches for a stuck player car to auto-recover,
	/// and reacts to <see cref="ResetAction"/>. Called once per fixed step from <see cref="OnFixedUpdate"/>.
	/// </summary>
	void UpdateRecoveryState()
	{
		RecentCollisionTimer = System.MathF.Max( 0f, RecentCollisionTimer - Time.Delta );

		TickPunt();
		TickSnagRecorder();
		TickGeometryFailsafe();

		if ( ResetInvincibilityTimer > 0f )
		{
			ResetInvincibilityTimer -= Time.Delta;
			StuckTimer = 0f; // settling from a just-happened reset isn't "stuck" - don't count it.

			if ( ResetInvincibilityTimer <= 0f )
				SetRecoveryGhost( false );
		}
		else if ( IsGrounded && Vector3.Dot( WorldRotation.Up, Vector3.Up ) > MinUprightDotForValidPosition )
		{
			LastValidPosition = WorldPosition;
			LastValidRotation = WorldRotation;
			StuckTimer = 0f;
		}
		else if ( IsPlayerControlled && AutoRecoverWhenStuck )
		{
			UpdateStuckTimer();
		}

		if ( ResetPressed )
			Recover();
	}

	/// <summary>
	/// Two unrecoverable states count toward the stuck timer, everything else resets it:
	///
	/// ROLLED OVER: tipped past <see cref="RolledOverMaxUpDot"/> with essentially no weight on any
	/// wheel's suspension. Both halves matter - the orientation check alone would false-positive a
	/// car briefly up on two wheels mid-corner, and the load check alone would false-positive every
	/// clean jump (airborne = zero load too, but the car is upright, so it doesn't count here).
	///
	/// TUMBLING AFTER A CRASH: airborne and spinning past <see cref="TumbleSpinThreshold"/> within
	/// <see cref="RecentCollisionWindow"/> seconds of a hard car-vs-car hit - a car punted into a
	/// violent end-over-end never settles into the rolled-over-on-ground state above until it
	/// lands, and the whole tumble should count toward recovery, not just the part after landing.
	/// Gated on the recent-hit window so a deliberate jump with some rotation never trips it.
	/// </summary>
	void UpdateStuckTimer()
	{
		// ORIENTATION ALONE, held for the full delay. This test used to also demand near-zero
		// suspension load, as insurance against flagging a car briefly up on two wheels - but that
		// manoeuvre lives at 20-40 degrees of roll and this branch already requires 69+ (upDot
		// under 0.35), where nobody is cornering. Meanwhile the load HALF was what kept a genuinely
		// side-lying car stuck forever: a car on its side never lies at exactly 90, the lower
		// wheels' rays angle a few degrees into the floor, the floor's normal is vertical (which
		// the old normal-filter trusted), and one partially compressed spring out-weighed the
		// threshold every frame. The 3.5-second delay already filters every transient this could
		// ever false-positive on.
		var rolledOver = Vector3.Dot( WorldRotation.Up, Vector3.Up ) < RolledOverMaxUpDot;

		var tumblingAfterCrash = RecentCollisionTimer > 0f
			&& !IsGrounded
			&& Rigidbody is not null
			&& Rigidbody.AngularVelocity.Length > TumbleSpinThreshold;

		if ( !rolledOver && !tumblingAfterCrash )
		{
			StuckTimer = 0f;
			return;
		}

		StuckTimer += Time.Delta;

		if ( StuckTimer >= StuckRecoveryDelay )
		{
			Log.Warning( $"[Backfire] auto-recover: STUCK {StuckTimer:F1} s ({(rolledOver ? "rolled over" : "tumbling after a crash")}, up.z {WorldRotation.Up.z:F2}, {SpeedKmh:F0} km/h) at {WorldPosition}" );
			AutoRecover();
			StuckTimer = 0f;
		}
	}

	/// <summary>
	/// Recovers onto the closest walkable NavMesh point within <see cref="AutoRecoveryNavMeshSearchRadius"/>
	/// if one exists (facing whichever way the car was already generally pointed, leveled out),
	/// otherwise falls back to the last remembered safe position exactly like <see cref="Recover"/>.
	/// </summary>
	void AutoRecover()
	{
		if ( AutoRecoverGuard is not null && AutoRecoverGuard( this ) )
		{
			Log.Info( $"[Backfire] auto-recover: held over deep water at {WorldPosition}" );
			return;
		}

		if ( RecoverOverride is not null && RecoverOverride( this ) )
			return;

		if ( TryLaneRecover() )
			return;

		if ( Scene.NavMesh.IsEnabled && Scene.NavMesh.GetClosestPoint( WorldPosition, AutoRecoveryNavMeshSearchRadius ) is Vector3 navPoint )
		{
			var angles = WorldRotation.Angles();
			TeleportTo( navPoint, new Angles( 0f, angles.yaw, 0f ).ToRotation() );
			return;
		}

		TeleportTo( LastValidPosition, LastValidRotation );
	}

	/// <summary>Drop the car back onto the nearest FOLLOWING LANE of the road network, facing the
	/// lane's travel direction (matched to where the car was already heading, so no 180 spin). This
	/// is the preferred safe reset spot - on the road, in a lane, pointed the right way - rather than
	/// a random last-valid position or the raw navmesh point. Returns false if there's no road network
	/// (then the caller falls back to navmesh / last valid position).
	///
	/// TODO(traffic-v3): this asked TrafficSystem.TryGetNearestLane for the lane under the car. That
	/// system is gone; the new traffic layer owns the lane splines and will expose the same query, so
	/// until it does, the caller always falls through to navmesh / last valid position.</summary>
	bool TryLaneRecover()
	{
		return false;
	}

	/// <summary>
	/// Optional hook (F3): called before every recovery - the player's reset key and the stuck/fall watchdogs.
	/// Return true when it has handled the recovery (usually by calling <see cref="RecoverTo"/>); false falls back
	/// to the library's checkpoint / lane / last-position logic.
	/// </summary>
	public System.Func<Car, bool> RecoverOverride { get; set; }

	/// <summary>Optional guard for physics-triggered recoveries. Manual driver resets remain available.</summary>
	public System.Func<Car, bool> AutoRecoverGuard { get; set; }

	/// <summary>
	/// Stands the car on the ground near <paramref name="position"/> facing <paramref name="rotation"/>, with the same
	/// settling (zero velocity, neutral gear, ghosting for <see cref="ResetInvincibilityDuration"/>) a real recovery gets.
	/// </summary>
	public void RecoverTo( Vector3 position, Rotation rotation )
	{
		TeleportTo( position, rotation );
		NotifyTeleported();
	}

	/// <summary>
	/// Teleports the car back to its last remembered grounded/upright position - use this to
	/// recover a rolled-over or stuck car. See <see cref="TeleportTo"/> for what else this resets.
	///
	/// Named "Recover" rather than "Reset" because <c>Component.Reset()</c> already exists on the
	/// base class (it's the inspector's reset-to-defaults action) - overriding it would make that
	/// editor button teleport the car, and hiding it with <c>new</c> would leave two same-named
	/// methods doing wildly different things depending on the reference type.
	/// </summary>
	public void Recover()
	{
		// F3 (S&Pace): a game that owns the route (a rally stage) supplies its own recovery point and takes over.
		if ( RecoverOverride is not null && RecoverOverride( this ) )
			return;

		// On a circuit the checkpoints ARE the road, so they beat both the traffic lane and the last
		// remembered position: a car recovered onto a lane can end up facing the wrong way round the lap,
		// and LastValidPosition can be halfway through the incident that caused the reset.
		if ( TryCheckpointRecover() )
			return;

		if ( TryLaneRecover() )
			return;

		TeleportTo( LastValidPosition, LastValidRotation );
	}

	/// <summary>
	/// Finds the drivable surface under (or just above) <paramref name="around"/> by tracing down from
	/// well overhead. Cars already ghosted by a reset are skipped so two cars recovering at the same
	/// checkpoint don't stack on each other.
	/// </summary>
	bool TryGroundAt( Vector3 around, out Vector3 ground )
	{
		var from = around + Vector3.Up * GroundProbeUp;
		var to = around - Vector3.Up * GroundProbeDown;

		var tr = Scene.Trace.Ray( from, to )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( GhostTag )
			.Run();

		ground = tr.Hit ? tr.HitPosition : around;
		return tr.Hit;
	}

	/// <summary>
	/// Puts the car back on the race route at the nearest checkpoint, facing the next one so it is
	/// pointed along the lap. Used for the player's reset and for the AI's stuck watchdog alike - both
	/// go through <see cref="Recover"/> - so a spun bot rejoins on the racing line instead of being
	/// dropped onto a traffic lane that may run the other way.
	///
	/// Returns false when there is no checkpoint loop (free roam), leaving the lane/last-position paths
	/// to handle it.
	/// </summary>
	bool TryCheckpointRecover()
	{
		var marker = Scene.GetAllComponents<RaceCheckpoint>().FirstOrDefault();
		if ( !marker.IsValid() )
			return false;

		var cps = marker.OrderedSiblings().ToList();
		if ( cps.Count < 2 )
			return false;

		// Nearest checkpoint to where the car ended up.
		var best = 0;
		var bestDist = float.MaxValue;
		for ( var i = 0; i < cps.Count; i++ )
		{
			var d = WorldPosition.DistanceSquared( cps[i].WorldPosition );
			if ( d < bestDist )
			{
				bestDist = d;
				best = i;
			}
		}

		var here = cps[best].WorldPosition;
		var next = cps[( best + 1 ) % cps.Count].WorldPosition;

		var forward = ( next - here ).WithZ( 0f );
		if ( forward.Length < 1f )
			forward = WorldRotation.Forward.WithZ( 0f );

		// A checkpoint sits wherever it was authored, which is not necessarily the road SURFACE, so
		// this used to trace down and then add CheckpointRespawnClearance on top. Both jobs now
		// belong to TeleportTo, which finds the ground AND stands the car on its wheels - all this
		// has to do is refuse the checkpoint when there is nothing under it at all.
		if ( !TryGroundAt( here, out _ ) )
			return false;   // nothing solid under this checkpoint - let the other recovery paths try

		TeleportTo( here, Rotation.LookAt( forward.Normal, Vector3.Up ) );
		return true;
	}

	/// <summary>
	/// Shared by <see cref="Recover"/> and <see cref="AutoRecover"/>: zeroes velocity, returns the
	/// gearbox to Neutral, and ghosts the chassis against DYNAMIC objects (other cars, physics
	/// props - see <see cref="GhostTag"/>) for <see cref="ResetInvincibilityDuration"/> seconds so
	/// the car can't be dropped violently into one and shoved. Collision with the map's static
	/// geometry stays fully active the whole time - a recovering car never falls through or clips
	/// past the environment.
	/// </summary>
	void TeleportTo( Vector3 position, Rotation rotation )
	{
		// STAND IT ON THE GROUND, don't drop it in.
		//
		// Every path in here used to hand TeleportTo a point and a blind lift on top - 20 units from
		// RespawnHeightOffset, another 30 from CheckpointRespawnClearance - so a reset always began
		// with a fall. The height was guesswork covering for not knowing where the ground was; now
		// that FindLanding does know, the car is placed at its own resting stance instead, and the
		// only clearance left is a hair so the wheels are not born touching.
		//
		// The surface normal becomes the car's up as well. Reset on a hill and it sits along the
		// slope rather than level with one pair of wheels in the air.
		if ( FindLanding( position, out var ground, out var normal ) )
		{
			var forward = rotation.Forward;
			forward = ( forward - normal * Vector3.Dot( forward, normal ) ).Normal;

			if ( forward.Length > 0.01f )
				rotation = Rotation.LookAt( forward, normal );

			position = ground + normal * ( RestStance() + 1f );
		}
		else
		{
			// Nothing solid under the requested spot. Keep the old blind lift rather than dropping
			// the car into whatever is there.
			position += Vector3.Up * RespawnHeightOffset;
		}

		WorldPosition = position;
		WorldRotation = rotation;

		if ( Rigidbody is not null )
		{
			Rigidbody.Velocity = Vector3.Zero;
			Rigidbody.AngularVelocity = Vector3.Zero;
		}

		CurrentGear = 0;
		ShiftTimer = 0f;
		shiftClutchSlip = 0f;
		shiftNeedsClutchReengage = false;
		EngineRPM = IdleRPM;
		CurrentBoost = 0f;

		SetRecoveryGhost( true );
		ResetInvincibilityTimer = ResetInvincibilityDuration;
	}
}
