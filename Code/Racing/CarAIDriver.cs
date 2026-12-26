using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Navigation;

/// <summary>
/// Simple traffic-car AI. Two path sources, tried in this order:
///
/// 1. <see cref="StartWaypoint"/> set - follows a hand-authored <see cref="CarWaypoint"/> chain
///    (a traffic lane). This is the primary mode: place markers along the lane you want the car
///    driving, in order, and it just walks the chain.
/// 2. <see cref="StartWaypoint"/> unset, <see cref="Destination"/> set - routes there via the
///    scene's NavMesh (<c>Scene.NavMesh.CalculatePath</c>), re-querying every
///    <see cref="RepathInterval"/> seconds. Useful for point-to-point traffic across a whole map
///    without hand-placing a waypoint chain everywhere - see the README's Traffic AI section for
///    how to enable/size the scene's NavMesh for a car-sized agent first.
///
/// Either way, driving itself is identical: steer toward the current target point, slow for a
/// sharp upcoming turn and for traffic ahead, and feed the result into the sibling <see cref="Car"/>
/// through <see cref="Car.SetAiInput"/> exactly like a player's keyboard would - no separate
/// "AI car" physics, just a different input source.
/// </summary>
[Title( "Car AI Driver" )]
[Category( "Physics" )]
[Icon( "smart_toy" )]
public class CarAIDriver : Component, ITrafficDriver
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>The lane to follow - drop this on any <see cref="CarWaypoint"/> along the chain and the car walks Next from there, looping forever if the chain loops back on itself. Takes priority over NavMesh routing below.</summary>
	[Property, Group( "Lane" )] public CarWaypoint StartWaypoint { get; set; }

	/// <summary>Only used when <see cref="StartWaypoint"/> is unset. Routes to this point via the scene's NavMesh instead of a hand-placed lane.</summary>
	[Property, Group( "NavMesh" )] public GameObject Destination { get; set; }

	/// <summary>How often to re-query the NavMesh route to <see cref="Destination"/>, in seconds.</summary>
	[Property, Group( "NavMesh" )] public float RepathInterval { get; set; } = 5f;

	[Property, Group( "Driving" )] public float ArrivalRadius { get; set; } = 150f;
	[Property, Group( "Driving" )] public float CruiseSpeedKmh { get; set; } = 50f;
	[Property, Group( "Driving" )] public float SteerAggressiveness { get; set; } = 1.5f;

	/// <summary>Pure-pursuit steering aim: how many seconds AHEAD along the route the car
	/// aims, scaled by its speed (clamped to Min/MaxLookahead). Aiming at a sliding point on
	/// the route instead of the next discrete vertex is what removes the drunken point-to-point
	/// sawtooth weaving. Only active for point-list routes; waypoint chains steer classically.</summary>
	[Property, Group( "Driving" )] public float LookaheadSeconds { get; set; } = 1.1f;
	[Property, Group( "Driving" )] public float MinLookahead { get; set; } = 280f;
	[Property, Group( "Driving" )] public float MaxLookahead { get; set; } = 1000f;

	/// <summary>An upcoming turn this sharp (degrees) or sharper slows the car to <see cref="MinCorneringSpeedFraction"/> of its cruise/limit speed.</summary>
	[Property, Group( "Cornering" )] public float SharpTurnAngle { get; set; } = 90f;

	/// <summary>Fraction of speed to carry through the sharpest turns.</summary>
	[Property, Group( "Cornering" ), Range( 0.1f, 1f )] public float MinCorneringSpeedFraction { get; set; } = 0.35f;

	/// <summary>Fraction of the tire's lateral grip budget the AI is allowed to spend in
	/// corners. The physics-based speed governor computes each upcoming bend's radius and
	/// caps speed at v=sqrt(thisFraction * grip * g * R) - angle heuristics kept sending
	/// cars into curves faster than the tires could turn, and they plowed off the outside.</summary>
	[Property, Group( "Cornering" ), Range( 0.2f, 0.9f )] public float LateralGripFraction { get; set; } = 0.45f;

	/// <summary>Comfortable braking rate the governor plans with, units/s^2 - determines how
	/// EARLY the car starts slowing for a bend it has seen down the route.</summary>
	[Property, Group( "Cornering" )] public float PlannedBrakeDecel { get; set; } = 380f;

	/// <summary>Probes ahead for another car and slows/stops to avoid rear-ending it.</summary>
	[Property, Group( "Traffic" )] public bool AvoidTraffic { get; set; } = true;

	/// <summary>Following distance the AI tries to maintain behind a car ahead.</summary>
	[Property, Group( "Traffic" )] public float FollowDistance { get; set; } = 400f;

	/// <summary>Width of the forward probe used to detect a car ahead - roughly a lane's worth.</summary>
	[Property, Group( "Traffic" )] public float ProbeRadius { get; set; } = 50f;

	/// <summary>If true, a hard enough hit (<see cref="DisableImpactSpeed"/>) permanently takes this car out of traffic duty - see <see cref="UpdateDisabled"/>.</summary>
	[Property, Group( "Collision" )] public bool DisableOnHardHit { get; set; } = true;

	/// <summary>
	/// Impact speed (units/sec along the contact normal) required to disable this car. Deliberately
	/// higher than <see cref="Car.MinCollisionDramaSpeed"/> - every hit past that already gets the
	/// dramatic shove, but only a genuinely serious hit should take a car out of service.
	/// </summary>
	[Property, Group( "Collision" )] public float DisableImpactSpeed { get; set; } = 300f;

	/// <summary>Steer input held while disabled, simulating a driver losing control - 1 is full right, per the brief; negative would veer left instead.</summary>
	[Property, Group( "Collision" )] public float DyingSteerInput { get; set; } = 1f;

	/// <summary>Throttle/brake input held while disabled - light braking (negative), not a slam to an instant stop, so the car coasts and turns before settling.</summary>
	[Property, Group( "Collision" )] public float DyingDriveInput { get; set; } = -0.3f;

	/// <summary>Farther than this from the route (units) counts as OFF ROUTE: the driver
	/// jumps its route pointer to the nearest spot and drives straight back to it slowly.</summary>
	[Property, Group( "Driving" )] public float OffRouteDistance { get; set; } = 400f;

	CarWaypoint currentWaypoint;
	List<Vector3> navPath;
	int navPathIndex;
	float repathTimer;
	bool isDisabled;
	bool hasExternalRoute;
	bool recovering;

	/// <summary>How many route points are still ahead of the car - an external route owner
	/// (the traffic system) watches this and appends more before the car runs dry.</summary>
	public int RouteRemaining => navPath is null ? 0 : navPath.Count - navPathIndex;

	/// <summary>True once a hard hit has permanently taken this car out of service.</summary>
	public bool IsDisabledByImpact => isDisabled;

	// live introspection for the traffic debug overlay
	public Vector3 DebugAim { get; private set; }
	public float DebugGovernedLimit { get; private set; }
	public float DebugAimStep { get; private set; }
	public int DebugNavIndex => navPathIndex;
	public bool DebugRecovering => recovering;
	Vector3 lastAim;

	/// <summary>Externally take this car out of service (same flow as a disabling hit) -
	/// the traffic system parks cars that fell off the road and can't reach their route.</summary>
	public void Disable() => isDisabled = true;

	/// <summary>Back into service: the pool reuses rigs rather than rebuilding them, so the
	/// parked-after-a-crash state has to be undone along with the AI handover.</summary>
	public void Revive()
	{
		isDisabled = false;
		if ( Car is not null )
			Car.IsAiControlled = true;
	}

	/// <summary>
	/// Third path source: a route computed by an external system (the road-network traffic
	/// spawner). Takes the same driving pipeline as waypoints/NavMesh; while set, NavMesh
	/// re-pathing is suppressed. Call again with a fresh list to extend/replace the route.
	/// </summary>
	public void SetExternalRoute( List<Vector3> points )
	{
		navPath = points;
		navPathIndex = 0;
		hasExternalRoute = true;
	}

	protected override void OnStart()
	{
		if ( Car is not null )
		{
			Car.IsAiControlled = true;
			Car.OnHardCollision += HandleHardCollision;
		}

		currentWaypoint = StartWaypoint;
	}

	protected override void OnDestroy()
	{
		if ( Car is not null )
			Car.OnHardCollision -= HandleHardCollision;
	}

	void HandleHardCollision( float impactSpeed, Car otherCar )
	{
		if ( !DisableOnHardHit || isDisabled || impactSpeed < DisableImpactSpeed )
			return;

		isDisabled = true;
	}

	protected override void OnFixedUpdate()
	{
		if ( Car is null )
			return;

		if ( isDisabled )
		{
			UpdateDisabled();
			return;
		}

		// point-list routes: consume passed segments by PROJECTION, not by arrival radius.
		// The radius version left a point missed wider than the radius "current" forever -
		// the car chased a stale target behind itself in full-lock circles until it spun.
		if ( navPath is not null && navPathIndex < navPath.Count )
		{
			AdvanceByProjection();
			UpdateRouteRecovery();
		}

		if ( !TryGetTarget( out var targetPosition, out var nextPosition, out var speedLimitKmh ) )
		{
			// Ran out of path entirely (dead-end lane with nothing after it, or no NavMesh route
			// available) - brake to a natural stop instead of coasting forever on stale input.
			Car.SetAiInput( 0f, 0f );
			return;
		}

		var toTarget = targetPosition - WorldPosition;

		// advance on arrival, AND on having sailed PAST a point wider than the arrival radius
		// (behind us but still near). Without the second check a missed point stayed "current"
		// forever and the car looped back through the roadside to touch it. A point that is
		// behind AND far stays a legit target - that's a deliberate turn-around route.
		var guard = 0;
		while ( guard++ < 8 &&
			( toTarget.Length < ArrivalRadius
			|| ( Vector3.Dot( toTarget, WorldRotation.Forward ) < 0f && toTarget.Length < ArrivalRadius * 4f ) ) )
		{
			Advance();

			if ( !TryGetTarget( out targetPosition, out nextPosition, out speedLimitKmh ) )
			{
				Car.SetAiInput( 0f, 0f );
				return;
			}

			toTarget = targetPosition - WorldPosition;
		}

		// steer toward the pure-pursuit lookahead point when a point-list route is active -
		// the discrete next-vertex target stays for waypoint chains and as the fallback.
		// The lookahead CONTRACTS with upcoming curvature: a fixed one put the aim point on
		// a chord through the inside of every corner and the car dutifully cut across the
		// roadside toward it. Far aim on straights (smooth), near aim in corners (accurate).
		var corner = WindowedCorneringFraction();
		var aimPoint = LookaheadTarget( targetPosition, corner );
		// how far the aim JUMPED in the world this step - a smooth slide tracks the car's own
		// travel (a few units per step); a big jump means the route pointer/lookahead teleported
		// the target (bad join, recovery pointer jump, reversed segment), which reads as a phantom
		// "spin" in the car-relative fwd/lat numbers even though the car is driving straight.
		DebugAimStep = ( lastAim == Vector3.Zero ) ? 0f : aimPoint.Distance( lastAim );
		lastAim = aimPoint;
		DebugAim = aimPoint;
		var steerAim = aimPoint - WorldPosition;

		// Signed angle from the car's own forward to the target, via dot products against the
		// car's own forward/right basis rather than a rotation-inverse transform - same pattern
		// ProcessWheel already uses to resolve a world vector into the car's frame.
		var forwardComponent = Vector3.Dot( steerAim, WorldRotation.Forward );
		var rightComponent = Vector3.Dot( steerAim, WorldRotation.Right );
		var steerAngleDegrees = MathF.Atan2( rightComponent, forwardComponent ) * ( 180f / MathF.PI );
		// NEGATED: Car.SetAiInput's steer sign is opposite to this geometric "aim-to-the-right =
		// positive" convention (see TrafficPathDriver for the full note - this sign inversion was
		// the real cause of AI cars steering off the outside of every bend).
		var steer = -MathX.Clamp( steerAngleDegrees / 45f * SteerAggressiveness, -1f, 1f );

		var desiredSpeedKmh = speedLimitKmh > 0f ? speedLimitKmh : CruiseSpeedKmh;
		// two corner estimates: the single target->next kink (sparse hand waypoints) and the
		// summed curvature over the next few route points (dense generated routes, where a
		// sweeping ramp bends only a few degrees per segment and the single check never fired -
		// cars carried full highway speed into curved ramps and sailed off the road)
		desiredSpeedKmh *= MathF.Min( CorneringSpeedFraction( targetPosition, nextPosition ), corner );

		if ( AvoidTraffic && TryGetGapAhead( out var gap ) && gap < FollowDistance )
			desiredSpeedKmh *= MathX.Clamp( gap / FollowDistance, 0f, 1f );

		var desiredSpeed = desiredSpeedKmh / 3.6f / Car.MetersPerUnit;
		DebugGovernedLimit = GovernedSpeedLimit();
		desiredSpeed = MathF.Min( desiredSpeed, DebugGovernedLimit );
		if ( recovering )
			desiredSpeed = MathF.Min( desiredSpeed, 300f ); // crawl back to the route
		var speedError = desiredSpeed - Car.Speed;

		// Reversing out of a stuck-behind-traffic jam isn't handled here - keeping this "simple"
		// per the brief. A car stopped dead behind another just holds the brake until it clears.
		var drive = MathX.Clamp( speedError / 200f, -1f, 1f );

		// The traffic car is FRONT-wheel drive with the front axle BOTH driven and steered, and
		// hard acceleration also transfers weight OFF the front. Flooring - even on a straight
		// approaching a gentle bend - saturates AND unloads the front tires, so they lose the
		// lateral grip that both turns the car and holds it straight, and it plows off the outside
		// (telemetry: drv=1.0, then the car washed wide off a 7-12 deg bend it read as "straight").
		// Cap the launch well under full, and bleed it further with steering, so the front always
		// keeps grip in reserve. Traffic never needs a drag-strip start; 0.5 still reaches cruise.
		if ( drive > 0f )
		{
			var steerLoad = MathX.Clamp( MathF.Abs( steer ) / 0.6f, 0f, 1f );
			drive = MathF.Min( drive, MathX.Lerp( 0.5f, 0.08f, steerLoad ) );
		}

		Car.SetAiInput( drive, steer );
	}

	/// <summary>
	/// "Dying" behaviour after a disabling hit: holds a hard turn with light braking - simulating a
	/// driver losing control - until the car has slowed almost to a stop, then permanently hands
	/// off to <see cref="Car"/>'s own auto-parking-lock by dropping <see cref="Car.IsAiControlled"/>,
	/// which freezes it there for good. Deliberately simple: no recovery, no rejoining traffic - a
	/// disabled car stays disabled, and other traffic already treats it as an obstacle to queue
	/// behind via the same forward probe used for normal following distance.
	/// </summary>
	void UpdateDisabled()
	{
		if ( Car.Speed < Car.ParkingLockSpeed )
		{
			Car.IsAiControlled = false;
			return;
		}

		Car.SetAiInput( DyingDriveInput, DyingSteerInput );
	}

	/// <summary>Resolves the current aim point (and, if known, the one after it for cornering) from whichever path source is active.</summary>
	bool TryGetTarget( out Vector3 target, out Vector3? next, out float speedLimitKmh )
	{
		target = default;
		next = null;
		speedLimitKmh = 0f;

		if ( currentWaypoint is not null && currentWaypoint.IsValid() )
		{
			target = currentWaypoint.GameObject.WorldPosition;
			speedLimitKmh = currentWaypoint.SpeedLimitKmh;

			if ( currentWaypoint.Next is not null && currentWaypoint.Next.IsValid() )
				next = currentWaypoint.Next.GameObject.WorldPosition;

			return true;
		}

		UpdateNavPath();

		if ( navPath is null || navPathIndex >= navPath.Count )
			return false;

		target = navPath[navPathIndex];

		if ( navPathIndex + 1 < navPath.Count )
			next = navPath[navPathIndex + 1];

		return true;
	}

	void Advance()
	{
		if ( currentWaypoint is not null )
		{
			currentWaypoint = currentWaypoint.Next;
			return;
		}

		navPathIndex++;
	}

	/// <summary>Only reached once the waypoint chain has run out (or was never set) - queries/refreshes a route to <see cref="Destination"/> via the scene's NavMesh.</summary>
	void UpdateNavPath()
	{
		if ( hasExternalRoute )
			return; // the external owner feeds the route; never overwrite it with NavMesh

		repathTimer -= Time.Delta;

		var needsPath = navPath is null || navPathIndex >= navPath.Count || repathTimer <= 0f;

		if ( !needsPath )
			return;

		repathTimer = RepathInterval;

		if ( Destination is null || !Scene.NavMesh.IsEnabled )
			return;

		var result = Scene.NavMesh.CalculatePath( new CalculatePathRequest
		{
			Start = WorldPosition,
			Target = Destination.WorldPosition,
		} );

		if ( !result.IsValid || result.Points.Count == 0 )
			return;

		navPath = new List<Vector3>( result.Points.Count );

		foreach ( var point in result.Points )
			navPath.Add( point.Position );

		navPathIndex = 0;
	}

	/// <summary>A point sliding along the route, <see cref="LookaheadSeconds"/> of travel ahead
	/// of the car - the pure-pursuit steering aim. <paramref name="cornerFraction"/> (1 straight,
	/// down to MinCorneringSpeedFraction in a hard corner) contracts the aim distance so corners
	/// are tracked tightly instead of cut. Falls back to the discrete target when no point-list
	/// route is active (waypoint chains).</summary>
	Vector3 LookaheadTarget( Vector3 fallback, float cornerFraction )
	{
		if ( navPath is null || navPathIndex >= navPath.Count )
			return fallback;

		var look = MathX.Clamp( Car.Speed * LookaheadSeconds, MinLookahead, MaxLookahead ) * cornerFraction;
		look = MathF.Max( look, 120f ); // never aim inside the car's own hood
		var prev = WorldPosition;
		for ( var i = navPathIndex; i < navPath.Count; i++ )
		{
			var seg = navPath[i] - prev;
			var len = seg.Length;
			if ( look <= len )
				return prev + seg * ( look / MathF.Max( 1f, len ) );
			look -= len;
			prev = navPath[i];
		}
		return navPath[^1];
	}

	/// <summary>Advance the route pointer to the FURTHEST segment the car has projected past,
	/// scanning a forward window rather than stopping at the first not-yet-cleared segment.
	/// The old first-break version deadlocked the slow spiral: once the car stopped progressing
	/// ALONG the route (full lock, scrubbing, rotating in place) its projection onto the current
	/// segment stalled at t&lt;1, the pointer froze, the lookahead kept measuring from that frozen
	/// point, and as the car turned the aim swept behind it - so it chased its own tail in a slow
	/// circle off the road. Scanning ahead keeps the pointer synced to where the car actually is
	/// on the road even when it is off-heading, so the aim stays IN FRONT and it drives out.</summary>
	void AdvanceByProjection()
	{
		var best = navPathIndex;
		var window = Math.Min( navPathIndex + 12, navPath.Count - 1 );
		for ( var i = navPathIndex; i < window; i++ )
		{
			var a = navPath[i];
			var ab = ( navPath[i + 1] - a ).WithZ( 0 );
			var t = Vector3.Dot( ( WorldPosition - a ).WithZ( 0 ), ab ) / MathF.Max( 1f, ab.LengthSquared );
			if ( t >= 0.98f )
				best = i + 1;   // car has reached/passed this segment's end - never rewinds
		}
		navPathIndex = best;
	}

	/// <summary>Off-route recovery: if the car is farther than <see cref="OffRouteDistance"/>
	/// from its route, find the NEAREST spot on the whole remaining route, jump the pointer
	/// there and drive straight back to it (the shortest way) at crawl speed.</summary>
	void UpdateRouteRecovery()
	{
		// Nearest point on the route, scanned over a window that also looks a couple points
		// BEHIND the pointer. A car sitting just before its next point - one segment short of
		// navPath[navPathIndex], e.g. right after spawn - is ON the route, not off it. The old
		// scan started AT the pointer and, with the next segment entirely ahead, measured the
		// distance to that segment's START (~15 m), read a whole segment as "off route", and
		// LATCHED recovery on for the car's entire life. Recovery then re-snapped the pointer to
		// the "nearest" point every frame; on a curve that snap froze/whipped the aim (astep=0 in
		// telemetry) and pure pursuit slammed full lock at the stalled target, driving the car off.
		var bestDist = float.MaxValue;
		var bestIdx = navPathIndex;
		var from = Math.Max( 0, navPathIndex - 2 );
		var to = Math.Min( navPathIndex + ( recovering ? navPath.Count : 12 ), navPath.Count - 1 );
		for ( var i = from; i < to; i++ )
		{
			var a = navPath[i];
			var ab = ( navPath[i + 1] - a ).WithZ( 0 );
			var t = MathX.Clamp( Vector3.Dot( ( WorldPosition - a ).WithZ( 0 ), ab ) / MathF.Max( 1f, ab.LengthSquared ), 0f, 1f );
			var d = ( WorldPosition - ( a + ab * t ) ).WithZ( 0 ).Length;
			if ( d < bestDist )
			{
				bestDist = d;
				bestIdx = i;
			}
		}

		if ( bestDist > OffRouteDistance )
		{
			// DEBOUNCE: only a SUSTAINED excursion is a genuine off-road event. A single-frame
			// spike (nearest segment momentarily behind on a tight bend, a lane-offset kink) must
			// not trip recovery and jerk the pointer - that was the very thing throwing cars off.
			offRouteTime += Time.Delta;
			if ( offRouteTime > 0.4f )
			{
				recovering = true;
				navPathIndex = Math.Max( navPathIndex, bestIdx ); // never rewind past progress
			}
		}
		else
		{
			offRouteTime = 0f;
			if ( bestDist < 150f )
				recovering = false;
		}
	}

	float offRouteTime;

	/// <summary>Physics-based cornering speed governor: walks the route ahead, computes each
	/// bend's radius from consecutive point triples (circumscribed circle), converts it to a
	/// max cornering speed from the tire grip budget, then backs that off along the braking
	/// curve so the car starts slowing EARLY enough to arrive at the bend at its limit.
	/// Returns the speed cap for right now, units/s.</summary>
	float GovernedSpeedLimit()
	{
		if ( navPath is null || navPathIndex >= navPath.Count - 1 )
			return float.MaxValue;

		// Car.GripGravity, not the scene's - see Car.GripReferenceGravity.
		var aLat = LateralGripFraction * Car.TireFriction * Car.GripGravity;
		var limit = float.MaxValue;
		var dist = 0f;
		var prev = WorldPosition;

		for ( var i = navPathIndex; i < navPath.Count - 1 && dist < 5000f; i++ )
		{
			var cur = navPath[i];
			var next = navPath[i + 1];
			dist += prev.Distance( cur );

			var ab = ( cur - prev ).WithZ( 0 );
			var bc = ( next - cur ).WithZ( 0 );
			var la = ab.Length;
			var lb = bc.Length;
			if ( la > 1f && lb > 1f )
			{
				float radius;
				var dot = ( ab.x * bc.x + ab.y * bc.y ) / ( la * lb );
				if ( dot < -0.5f )
				{
					// near-reversal: the three points are almost COLLINEAR, so the
					// circumcircle math sees a straight and assigned no slowdown at all -
					// cars hit route hairpins/dead-end turnbacks at full cruise. Treat it
					// as a 3 m hairpin instead.
					radius = 120f;
				}
				else
				{
					var cross = MathF.Abs( ab.x * bc.y - ab.y * bc.x );
					if ( cross <= 0.01f )
					{
						prev = cur;
						continue;
					}
					var lc = ( next - prev ).WithZ( 0 ).Length;
					radius = la * lb * lc / ( 2f * cross );
				}
				var vCorner = MathF.Sqrt( aLat * radius );
				// how fast may we be HERE and still brake down to vCorner in time
				var vHere = MathF.Sqrt( vCorner * vCorner + 2f * PlannedBrakeDecel * MathF.Max( 0f, dist ) );
				limit = MathF.Min( limit, vHere );
			}

			prev = cur;
		}

		return limit;
	}

	/// <summary>Total bend over the next few route points, mapped like <see cref="CorneringSpeedFraction"/>.
	/// Only meaningful for point-list routes (NavMesh/external) - waypoint chains use the single check.</summary>
	float WindowedCorneringFraction()
	{
		if ( navPath is null || navPathIndex >= navPath.Count )
			return 1f;

		var totalDegrees = 0f;
		var prev = WorldPosition;
		var last = Math.Min( navPathIndex + 4, navPath.Count - 1 );
		for ( var i = navPathIndex; i < last; i++ )
		{
			var d1 = ( navPath[i] - prev ).WithZ( 0 ).Normal;
			var d2 = ( navPath[i + 1] - navPath[i] ).WithZ( 0 ).Normal;
			var cos = MathX.Clamp( Vector3.Dot( d1, d2 ), -1f, 1f );
			totalDegrees += MathF.Acos( cos ) * ( 180f / MathF.PI );
			prev = navPath[i];
		}

		var fraction = MathX.Clamp( totalDegrees / SharpTurnAngle, 0f, 1f );
		return 1f - fraction * ( 1f - MinCorneringSpeedFraction );
	}

	/// <summary>1 on a straight, down to <see cref="MinCorneringSpeedFraction"/> for a turn at/past <see cref="SharpTurnAngle"/>.</summary>
	float CorneringSpeedFraction( Vector3 target, Vector3? next )
	{
		if ( next is not Vector3 nextPosition )
			return 1f;

		var dirToTarget = ( target - WorldPosition ).Normal;
		var dirToNext = ( nextPosition - target ).Normal;

		var cosAngle = MathX.Clamp( Vector3.Dot( dirToTarget, dirToNext ), -1f, 1f );
		var turnAngleDegrees = MathF.Acos( cosAngle ) * ( 180f / MathF.PI );
		var turnFraction = MathX.Clamp( turnAngleDegrees / SharpTurnAngle, 0f, 1f );

		return 1f - turnFraction * ( 1f - MinCorneringSpeedFraction );
	}

	/// <summary>Forward sphere-cast for another car - same trace pattern the wheel raycasts already use.</summary>
	bool TryGetGapAhead( out float gap )
	{
		gap = float.MaxValue;

		var trace = Scene.Trace.Ray( WorldPosition, WorldPosition + WorldRotation.Forward * FollowDistance )
			.Radius( ProbeRadius )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( !trace.Hit || trace.GameObject?.GetComponent<Car>( true ) is null )
			return false;

		gap = trace.Distance;
		return true;
	}
}




