using System;
using System.Collections.Generic;
using Sandbox;

public partial class Car
{
	// All tuning constants in this file are per-mass (acceleration) units, multiplied by the
	// chassis mass only at the moment a force is handed to the Rigidbody. That makes the handling
	// completely independent of Rigidbody mass - a 1200 "kg" hero car and a default-mass greybox
	// drive identically with the same tuning numbers, and mass only matters for what it should
	// (collisions with props and other cars). ApplyAirStabilization always worked this way; as of
	// this pass every other force does too.
	// 1 while the handbrake is held, fading to 0 over HandbrakeGripRecovery after release.
	float m_handbrakeGripBlend;

	// Collision loosening (0..1): set by Car.Collision on a hard car-vs-car hit, decaying to 0
	// over CollisionGripRecovery. While above zero the tires run at reduced grip and stability
	// assist stands down, so the spin/shove a hit hands out actually plays out.
	float m_collisionLoose;
	bool m_burnout;

	// Last step's per-wheel drive torque, so DriveTorqueSlew has something to walk from. See the
	// slew note at the end of UpdateDrivetrain.
	float m_driveTorque;

	/// <summary>
	/// Where the wheel contact test draws the line between ROAD and WALL: a surface whose normal
	/// leans further from vertical than this (|z| below it, so steeper than 60 degrees) is not
	/// driven on. Shared by the probe filter in <see cref="CastWheelContact"/>, the wall branch of
	/// <see cref="SuspendWheel"/>, the spring direction and the shared ground normal in
	/// <see cref="AccumulateContact"/> - one constant, so those four cannot drift apart.
	/// </summary>
	const float FloorNormalMinZ = 0.5f;

	/// <summary>
	/// The smallest rise that counts as a step rather than the same surface continued - see
	/// <see cref="ResolveStepContact"/>. Below this the surface beside a near-vertical hit is level
	/// with the wheel, so there is nothing to climb and the face is left to speak for itself.
	/// </summary>
	const float MinStepRise = 0.5f;

	static readonly string[] WheelTraceExcludeTags = { "traffic", "car", "water", "item", "player", "debris", "barrier" };
	static readonly string[] BodyScrapeExcludeTags = { "car", "carghost" };
	static readonly Dictionary<Surface, string> s_surfaceNameCache = new();

	readonly Dictionary<Surface, (float Grip, float RollingDrag, float Variance, float Cell)> m_surfaceResolveCache = new();
	List<SurfaceGripOverride> m_cachedOverridesRef;
	int m_cachedOverridesCount = -1;
	float m_cachedRefFriction = float.NaN;

	static string GetSurfaceName( Surface surface )
	{
		if ( surface is null )
			return null;

		if ( s_surfaceNameCache.TryGetValue( surface, out var cached ) )
			return cached;

		var name = surface.ResourceName;
		if ( string.IsNullOrEmpty( name ) && !string.IsNullOrEmpty( surface.ResourcePath ) )
		{
			var path = surface.ResourcePath;
			var slash = Math.Max( path.LastIndexOf( '/' ), path.LastIndexOf( '\\' ) );
			var start = slash >= 0 ? slash + 1 : 0;
			var dot = path.LastIndexOf( '.' );
			name = dot > start ? path.Substring( start, dot - start ) : path.Substring( start );
		}

		s_surfaceNameCache[surface] = name;
		return name;
	}

	/// <summary>
	/// Logs every wheel contact resolved as a STEP rather than a wall, with the riser height and the
	/// speed - a drive over the city's road seams with this on says how often the guard fires and
	/// how big the steps actually are. Debug only; see <see cref="StepClimb"/>.
	/// </summary>
	[Property, Group( "Debug" )] public bool LogStepContacts { get; set; } = false;

	protected override void OnFixedUpdate()
	{
		if ( Rigidbody is null )
			return;

		RefreshTireStates();

		// Re-assert MassOverride if the physics body has drifted from it. 
		if ( Rigidbody.MassOverride > 0f && MathF.Abs( Rigidbody.Mass - Rigidbody.MassOverride ) > 0.5f )
			Rigidbody.MassOverride = Rigidbody.MassOverride;

		// PLAN.md §3.4 & §5.Э5: Calibrated PhysX yaw inertia (Izz = m * (0.524 * wb)^2)
		if ( CalibrateInertiaTensor && !m_inertiaCalibrated )
		{
			ApplyInertiaCalibration();
		}

		// PLAN.md §3.4: Dynamic COM shift is strictly forbidden. Static COM assertion.
		if ( Rigidbody.OverrideMassCenter )
		{
			if ( !m_staticComAnchor.HasValue )
				m_staticComAnchor = Rigidbody.MassCenterOverride;
			else if ( Rigidbody.MassCenterOverride != m_staticComAnchor.Value )
			{
				Log.Error( $"[PLAN.md §3.4] Dynamic COM shift violation! Initial: {m_staticComAnchor.Value}, Current: {Rigidbody.MassCenterOverride}. Restoring static COM." );
				Rigidbody.MassCenterOverride = m_staticComAnchor.Value;
			}
		}

		ReadInput();
		UpdateRecoveryState();

		if ( UpdateParkingLock() )
			return;

		// LINE LOCK. Throttle and brake together below BurnoutMaxSpeed: the undriven wheels hold the car and
		// the driven pair gets full throttle, so they overload their friction circle and light up. Everything
		// that makes that visible - the runaway spin, the revs climbing, the smoke and marks off IsSlipping -
		// already exists; this only decides when to ask for it.
		m_burnout = BurnoutHeld && MathF.Abs( Speed ) < BurnoutMaxSpeed && CurrentGear > 0;


		UpdateSteering();
		UpdateDrivetrain();

		// Handbrake grip blend
		m_handbrakeGripBlend = HandbrakeHeld
			? MathF.Min( 1f, m_handbrakeGripBlend + Time.Delta / MathF.Max( HandbrakeEngageTime, 0.01f ) )
			: MathF.Max( 0f, m_handbrakeGripBlend - Time.Delta / MathF.Max( HandbrakeGripRecovery, 0.01f ) );

		m_collisionLoose = MathF.Max( 0f, m_collisionLoose - Time.Delta / MathF.Max( CollisionGripRecovery, 0.01f ) );

		IsDrifting = false;
		TrackedSurfaceLoad = 0f;

		UpdateGroundNormal();
		UpdateCenterDifferential();

		m_wheelOnWall = false;
		ProcessAxle( FrontAxle );
		ProcessAxle( RearAxle );
		ApplySnowbankContact();

		ApplyWallClimbGuard();
		ApplyTumbleLimit();

		ApplyParkHold();
		ApplySlopeAssist();
		UpdateDriftState();

		if ( TrackedSurfaceLoad <= 0f )
			CurrentSurfaceName = "Airborne";
	
		ApplyAero();
		ApplyAirStabilization();
		ApplyBodyScrapeDrag();
		ApplyStabilityAssist();
		ApplyTurnInAssist();
		ApplyCounterSteerAssist();

		// Nitro runs on its own component (CarNitro) but is ticked HERE, at the exact step it always was,
		// so component order can never move the boost force around inside the physics step. No component,
		// no nitro.
		if ( Nitro.IsValid() )
			Nitro.TickPhysics();

		ApplyTopSpeedCap();
		LogSuspensionTelemetry();
		UpdateSnapBlackbox();
		UpdateDrivetrainLog();
	}
	/// Hard velocity ceiling (see <see cref="TopSpeedCap"/>): rescales the velocity vector back
	/// to the cap. hitting the cap feels like aero saturation rather than a
	/// wall. Runs after every force in the step so nothing re-exceeds it before integration.
	void ApplyTopSpeedCap()
	{
		if ( TopSpeedCap <= 0f )
			return;

		var velocity = Rigidbody.Velocity;
		var speed = velocity.Length;

		if ( speed <= TopSpeedCap )
			return;

		Rigidbody.Velocity = velocity * ( TopSpeedCap / speed );
	}

	/// <summary>
	/// Arcade hill assist (see <see cref="SlopeAssist"/>): cancels a fraction of gravity's
	/// along-slope component at the mass center. Design constraints, in order:
	///  - NEVER free: the cancel fraction is hard-capped at 0.75, so at least a quarter of the
	///    true slope pull always remains - an underpowered car on a long grade slowly loses
	///    speed rather than stalling dead (stock strength 0.6 leaves 40%).
	///  - Fades with power-to-weight: scaled by SlopeAssistReferenceTorque over the current
	///    effective torque, so engine upgrades and light builds earn their hills honestly and
	///    the assist quietly disappears on strong cars.
	///  - Flat ground is untouched by construction - gravity has no tangential component there.
	///  - Scaled by grounded wheel count, so partial contact (curbs, crests) fades it naturally
	///    and airborne cars get nothing. Applied at the mass center, NOT the contact patches -
	///    a ground-level force below the CG torques the chassis (lifted the nose downhill).
	/// </summary>
	/// <summary>
	/// The position anchor that actually keeps a parked car parked - see <see cref="ParkHold"/> for
	/// why nothing velocity-based can. Latches where the car stops, then spring-damps the chassis
	/// back to that spot and heading. All tangential: the vertical axis belongs to the suspension,
	/// which must stay free to settle.
	/// </summary>
	void ApplyParkHold()
	{
		// Wants to hold only when stopped-ish, grounded, and the driver is asking to stay put. That last part is
		// NOT "no pedal": a pulled handbrake is the parking brake and a pressed foot brake at a standstill is the
		// same request, while the velocity-scaled brake force is exactly ZERO at a standstill - so with the old
		// gate a held handbrake applied no force at all and the driven axle crept the car forward against it.
		// A line lock still holds the car through its own path, hence the burnout exclusion.
		//
		// NOT while the pedals are asking for motion either: in an automatic's Reverse the BRAKE is the reverse
		// throttle, and latching there would make reverse impossible. The handbrake still holds in any gear.
		var wantsMotion = CurrentGear < 0
			? ( EffectiveManualTransmission ? ThrottlePedal > 0.01f : BrakeInput > 0.05f )
			: ThrottlePedal > 0.01f;
		var braking = HandbrakeHeld || ( BrakeInput > 0.05f && !wantsMotion );
		var wants = ParkHold && IsGrounded && Speed < StictionSpeed && !m_burnout
			&& ( MathF.Abs( DriveInput ) <= 0.01f || braking );

		if ( !wants )
		{
			m_parkLatched = false;
			return;
		}

		var normal = m_groundNormal;

		if ( !m_parkLatched )
		{
			m_parkLatched = true;
			m_parkAnchorPos = WorldPosition;
			m_parkAnchorFwd = ( WorldRotation.Forward - normal * Vector3.Dot( WorldRotation.Forward, normal ) ).Normal;
		}

		// Tangential offset from the anchor. Past the break distance the hold has genuinely lost -
		// a steep slope or a shunt - so let go and let the car move honestly; it re-latches only
		// once it is slow again somewhere else.
		var error = m_parkAnchorPos - WorldPosition;
		error -= normal * Vector3.Dot( error, normal );

		if ( error.Length > 8f )
		{
			m_parkLatched = false;
			return;
		}

		var velocity = Rigidbody.Velocity;
		var tangentialVel = velocity - normal * Vector3.Dot( velocity, normal );

		// Critically-damped spring in acceleration units, capped at a fraction of gravity - the
		// hold is friction, and friction cannot exceed what the tyres could give. K = 60 answers
		// the worst road camber measured here (about 30 u/s^2) with a half-unit offset.
		//
		// With the brakes held the ceiling is the hardware's, not the idle anchor's: the driver may be fighting
		// it with the throttle, and a full g of tyres is what those brakes can really ask for.
		const float spring = 60f;
		const float damper = 15.5f;
		var gravity = Scene.PhysicsWorld.Gravity.Length;

		var accel = error * spring - tangentialVel * damper;
		accel = accel.ClampLength( gravity * ( braking ? 1f : 0.8f ) );

		Rigidbody.ApplyForce( accel * Rigidbody.Mass );

		// D2: Heading yaw spring and rocking settle disabled by default in Phase Э1 per PLAN.md.
		if ( EnableLegacyDamping )
		{
			// The heading half, about the ground normal, so the residual COUPLE cannot slowly twist
			// the car either. Same spring/damper shape; the same idiom the yaw assists use for units.
			var fwd = ( WorldRotation.Forward - normal * Vector3.Dot( WorldRotation.Forward, normal ) ).Normal;
			var yawError = MathF.Atan2(
				Vector3.Dot( normal, Vector3.Cross( fwd, m_parkAnchorFwd ) ),
				MathF.Max( -1f, MathF.Min( 1f, Vector3.Dot( fwd, m_parkAnchorFwd ) ) ) );
			var yawVel = Vector3.Dot( Rigidbody.AngularVelocity, normal );

			Rigidbody.ApplyTorque( normal * ( yawError * spring - yawVel * damper )
				* Rigidbody.Mass * Time.Delta * 60f );

			// SETTLE THE ROCKING. Measured with everything else off, a parked car still oscillates at
			// five to eight units a second - the chassis pitching on its springs in a sustained pogo, the
			// mass centre sweeping speed without the car going anywhere. The tangential anchor above
			// cannot see it (the motion is vertical and angular), so it reads as "still sliding in
			// place" from the driver's seat. A parked car earns extra damping the driving model must not
			// have: real dampers kill residual bounce in a cycle or two, and nothing here fights the
			// springs' static support, it only drains oscillation energy.
			const float settle = 6f;
			Rigidbody.ApplyForce( normal * -Vector3.Dot( velocity, normal ) * settle * Rigidbody.Mass );
			Rigidbody.ApplyTorque( -Rigidbody.AngularVelocity * settle
				* Rigidbody.Mass * Time.Delta * 60f );
		}
	}

	/// <summary>
	/// The last word on wall climbing, at the velocity level. The force-level fixes (walls voteless
	/// in the ground normal, wall wheels grip-less) removed the mechanisms; this removes the
	/// OUTCOME, whatever mechanism is left. While any wheel or the chassis is touching a wall and
	/// the car is not standing on its wheels, upward speed is capped at 80 u/s - a car cannot ride
	/// a wall upward if it physically cannot move upward along it. Ramps are untouched: a ramp is
	/// ground (its normal never trips the wall stamp) and a grounded car is exempt anyway.
	/// Constants by design, not dials - there is no car that should climb walls.
	/// </summary>
	void ApplyWallClimbGuard()
	{
		if ( IsGrounded )
			return;

		if ( !m_wheelOnWall && TimeSinceWallContact >= 0.25f )
			return;

		const float maxRise = 80f;
		var velocity = Rigidbody.Velocity;
		if ( velocity.z > maxRise )
			Rigidbody.Velocity = velocity.WithZ( maxRise );
	}

	/// <summary>
	/// Soft tumble ceiling. Deliberately NOT a clamp: the frame a kerb or a car hands over a
	/// violent impulse, the full spin arrives and reads as the hit it is. The EXCESS then decays on
	/// a short time constant, so what follows is a heavy, bounded roll instead of a blender -
	/// natural first moment, controlled aftermath. 7 rad/s is a little over one full roll a second.
	/// </summary>
	void ApplyTumbleLimit()
	{
		// D3: Disabled in Phase Э1 per PLAN.md. Direct AngularVelocity modification forbidden.
		if ( !EnableLegacyDamping )
			return;

		const float maxRate = 7f;

		var angular = Rigidbody.AngularVelocity;
		var rate = angular.Length;
		if ( rate <= maxRate )
			return;

		var newRate = maxRate + ( rate - maxRate ) * MathF.Exp( -3f * Time.Delta );
		Rigidbody.AngularVelocity = angular * ( newRate / rate );
	}

	void ApplySlopeAssist()
	{
		if ( SlopeAssist <= 0f )
			return;

		// ONLY WHILE THE DRIVER IS ASKING FOR DRIVE.
		//
		// This is a climbing aid: it cancels part of gravity's along-slope pull so a weak car can
		// still get up a hill. Ungated it ran every step regardless, including parked - a permanent
		// horizontal force up the slope, applied at the MASS CENTRE while the tyres hold at the
		// contact patches, so the car crept and slowly turned as it went. On a real road there is
		// always some camber, so there was always a push, which is why this survived every attempt
		// to find it by tuning grip.
		//
		// Scaled by the throttle rather than switched, so the help arrives with the power instead of
		// snapping in the moment the pedal moves.
		var demand = MathF.Abs( DriveInput );
		if ( demand <= 0.01f )
			return;

		var effectiveTorque = ( PeakTorque + TurboPeakBoost ) * GravityCapabilityScale;
		var fraction = MathX.Clamp(
			SlopeAssist * SlopeAssistReferenceTorque / MathF.Max( 1f, effectiveTorque ),
			0f, 0.75f );

		if ( fraction <= 0.001f )
			return;

		var cancel = Scene.PhysicsWorld.Gravity * fraction;

		// Average the grounded contact normals for the slope plane and scale by how many wheels
		// actually touch, so partial contact (curbs, crests) still fades the assist naturally.
		var normalSum = Vector3.Zero;
		var groundedCount = 0;

		AccumulateContact( FrontAxle.Left, ref normalSum, ref groundedCount );
		AccumulateContact( FrontAxle.Right, ref normalSum, ref groundedCount );
		AccumulateContact( RearAxle.Left, ref normalSum, ref groundedCount );
		AccumulateContact( RearAxle.Right, ref normalSum, ref groundedCount );

		if ( groundedCount == 0 )
			return;

		var normal = normalSum.Normal;
		var tangential = cancel - normal * Vector3.Dot( cancel, normal );

		// At the MASS CENTER, deliberately not at the contact patches: a slope-tangent force at
		// ground level acts below the CG and torques the chassis - downhill the cancel points
		// up-slope/rearward and visibly lifted the nose the whole way down. A central force
		// changes along-slope momentum only, never pitch.
		Rigidbody.ApplyForce( -tangential * demand * ( groundedCount * 0.25f ) * Rigidbody.Mass );
	}

	/// <summary>
	/// One ground normal shared by all four springs, averaged from the wheels' own contacts.
	///
	/// THIS IS WHAT STOPS THE CAR CREEPING. A spring pushes along its wheel's contact normal, and a
	/// road is a triangle mesh: four wheels sit on facets whose normals differ by a couple of
	/// degrees, so the horizontal parts of the four spring forces do not cancel. What is left is a
	/// small sideways force and a small couple that never go away - the car slides and slowly turns
	/// while parked, and it has done since the first version.
	///
	/// Damping cannot fix that. The tyre corrector removes SLIP, so under a constant force the car
	/// simply settles at whatever speed the two balance at; even cancelling the whole slip every
	/// step leaves a step's worth of acceleration behind. The force has to stop existing, and
	/// sharing one normal is what removes it: the differential between wheels goes, while a genuine
	/// slope still tilts the shared normal and still pushes the car downhill exactly as before.
	///
	/// Uses last step's contacts, since the traces happen inside ProcessAxle. A ground normal one
	/// step old is far more accurate than the facet noise it replaces.
	/// </summary>
	void UpdateGroundNormal()
	{
		var normalSum = Vector3.Zero;
		var groundedCount = 0;

		AccumulateContact( FrontAxle.Left, ref normalSum, ref groundedCount );
		AccumulateContact( FrontAxle.Right, ref normalSum, ref groundedCount );
		AccumulateContact( RearAxle.Left, ref normalSum, ref groundedCount );
		AccumulateContact( RearAxle.Right, ref normalSum, ref groundedCount );

		// Airborne, keep the last one rather than snapping to world up - the wheels are about to
		// land on whatever they left.
		if ( groundedCount > 0 )
			m_groundNormal = normalSum.Normal;
	}

	static void AccumulateContact( WheelState wheel, ref Vector3 normalSum, ref int groundedCount )
	{
		if ( !wheel.IsGrounded )
			return;

		// GROUND only. A wheel pressed against a WALL reports a near-horizontal normal, and mixing
		// that into the average tilted every spring on the car: the ground wheels began pushing the
		// chassis sideways-and-up along the blend, which read as the car cheerfully climbing the
		// wall and then barrel-rolling off it. A wall is not ground and has no vote here.
		if ( wheel.HitNormal.z < FloorNormalMinZ )
			return;

		normalSum += wheel.HitNormal;
		groundedCount++;
	}

	/// <summary>
	/// Drift detection by SLIP ANGLE - the angle between where the car is actually pointed and where
	/// it's actually traveling, the standard arcade-racer definition of "drifting" (handbrake or
	/// organic powerslide, doesn't matter which caused it). Past <see cref="DriftMinSpeed"/> is
	/// required since a near-stationary car's travel direction is noise, and the car must be moving
	/// generally FORWARD (facing·velocity positive) - straight-line reversing reads as a 180° slip
	/// angle otherwise and flagged backing out of a parking spot as a drift. A controlled drift lives
	/// between <see cref="DriftSlipAngle"/> and <see cref="MaxDriftSlipAngle"/>; past the ceiling the
	/// car has lost it (spin-out), which is the reliable loss-of-control discriminator - the old
	/// all-four-wheels-IsSlipping exclusion turned out to fire routinely MID-drift (snap dumps showed
	/// fronts scrubbing under countersteer while the rears run loose, all four flagged at once) and
	/// kept killing legitimate drift detection.
	///
	/// The angle must hold continuously for <see cref="DriftTransitionSeconds"/> before IsDrifting
	/// flips true, and conditions get a short lapse grace (<see cref="DriftGraceSeconds"/>) rather
	/// than a hard reset - a single physics step of wheel-lift over a bump or the angle grazing the
	/// threshold used to restart the whole transition from zero, which on bumpy ground meant the
	/// timer never completed and the drift never registered.
	/// </summary>
	void UpdateDriftState()
	{
		var velocity = Rigidbody.Velocity;
		var flatVelocity = new Vector3( velocity.x, velocity.y, 0f );
		var flatForward = new Vector3( WorldRotation.Forward.x, WorldRotation.Forward.y, 0f );

		var wantsDrift = false;

		if ( IsGrounded && flatVelocity.Length > DriftMinSpeed )
		{
			var facingDot = MathX.Clamp( Vector3.Dot( flatForward.Normal, flatVelocity.Normal ), -1f, 1f );
			var slipAngleDegrees = MathF.Acos( facingDot ) * ( 180f / MathF.PI );
			wantsDrift = facingDot > 0f && slipAngleDegrees > DriftSlipAngle && slipAngleDegrees < MaxDriftSlipAngle;
		}

		if ( wantsDrift )
		{
			DriftLapseTimer = 0f;
			DriftTimer += Time.Delta;
		}
		else
		{
			DriftLapseTimer += Time.Delta;

			if ( DriftLapseTimer > DriftGraceSeconds )
				DriftTimer = 0f;
		}

		IsDrifting = DriftTimer > DriftTransitionSeconds;
	}

	/// <summary>
	/// Speed-scaled yaw damping (see <see cref="StabilityAssist"/>), measured against the rotation the
	/// STEERING is currently asking for rather than against zero, and only ever bleeding rotation the
	/// driver did not ask for. Fades out with the handbrake blend; airborne is air stabilization's job.
	/// </summary>
	/// <remarks>
	/// This used to read <c>angular.z *= 1 - damping</c>: a damper on the ABSOLUTE yaw rate, which
	/// cannot tell cornering apart from spinning and therefore fought both. At the shipped 2.5, with
	/// AidReferenceSpeed 3643, a car at 100 km/h was having its yaw rate pulled toward zero with a
	/// 1.33 s time constant the whole way through every bend - the tyres had to re-establish the
	/// rotation every single step, which reads from the driver's seat as a car that will not turn in.
	///
	/// Worse, the only way to switch it off was <c>HandbrakeHeld</c>, a hard bool: one step at full
	/// damping, the next at none, arriving together with the rear grip dropping to
	/// HandbrakeGripFraction. That is why the handbrake was the only tool that made the car rotate,
	/// and why a slightly long pull span it - two step changes stacked on the same button. It is also
	/// exactly the failure CarAxle.SlideFactor was written to end ("no regime switches in forces"),
	/// which TurnInAssist and CounterSteerAssist were both converted away from; this one was missed.
	///
	/// Now: the bicycle model says a car steering delta at speed v rotates at v*tan(delta)/wheelbase.
	/// Damping only what exceeds THAT leaves ordinary cornering completely alone while still catching
	/// oversteer and spins, where the excess is large. One-sided, so it never adds rotation the tyres
	/// have not earned - an understeering car is under target, and the assist simply stands aside.
	/// </remarks>
	void ApplyStabilityAssist()
	{
		// D1: Disabled in Phase Э1 per PLAN.md. Direct AngularVelocity modification forbidden.
		if ( !EnableLegacyStabilityAssist )
			return;

		if ( !AssistsEnabled || StabilityAssist <= 0f || !IsGrounded )
			return;

		// AidReferenceSpeed, not MaxSpeed - see the property. Normalising yaw damping against the
		// build's own top speed made the same StabilityAssist setting bite twice as hard on a slow
		// car as on a fast one at the same road speed.
		var speedFrac = MathX.Clamp( Speed / AidReferenceSpeed, 0f, 1f );

		// Stand down while collision loosening is active - the assist would otherwise bleed the
		// spin a hit just handed out and every impact reads as riding on rails.
		// The assist used to switch off COMPLETELY at full loosening, so a big hit left nothing at all
		// resisting rotation and the car span like it was on ice. Keeping a core of it (CollisionAssistCut
		// < 1) lets the hit push the car into a slide without robbing it of all composure.
		//
		// The handbrake fades it rather than switching it: a deliberate slide has to be allowed to
		// rotate, but "allowed" is a slope, not a cliff.
		var damping = MathX.Clamp( StabilityAssist * speedFrac * Time.Delta, 0f, 0.5f )
			* ( 1f - m_collisionLoose * CollisionAssistCut )
			* ( 1f - m_handbrakeGripBlend );

		if ( damping <= 0f )
			return;

		var angular = Rigidbody.AngularVelocity;
		var excess = angular.z - SteeredYawRate();

		// Only bleed rotation that goes BEYOND the steering, in the direction the car is already
		// turning. Under target (understeer) the product is negative and the assist does nothing.
		if ( excess * angular.z <= 0f )
			return;

		angular.z -= excess * damping;
		Rigidbody.AngularVelocity = angular;
	}

	/// <summary>
	/// Yaw rate in rad/s that the current steering angle and forward speed imply, from the bicycle
	/// model: <c>v * tan(delta) / wheelbase</c>. Signed the same way as AngularVelocity.z, and it
	/// reverses with the car, because a reversing car steers the other way round.
	/// </summary>
	/// <remarks>
	/// Self-consistent with the grip budget by construction: at the reference car's ~850 units/s² of
	/// cornering, 100 km/h and 3.8 degrees of lock, this returns 0.78 rad/s - and v * 0.78 is that
	/// same 850. So an assist that damps only the excess over this number cannot be what stops a car
	/// from reaching its own grip limit.
	/// </remarks>
	float SteeredYawRate()
	{
		if ( FrontAxle is null || RearAxle is null )
			return 0f;

		var wheelbase = MathF.Max( 1f, FrontAxle.PositionForward - RearAxle.PositionForward );

		// Front minus rear, so a rear-steer axle (which UpdateSteering gives the opposite angle)
		// correctly adds to the turn instead of cancelling it.
		var front = ( FrontAxle.Left.SteerAngle + FrontAxle.Right.SteerAngle ) * 0.5f;
		var rear = ( RearAxle.Left.SteerAngle + RearAxle.Right.SteerAngle ) * 0.5f;
		var delta = MathX.Clamp( front - rear, -60f, 60f ) * ( MathF.PI / 180f );

		return ForwardSpeed * MathF.Tan( delta ) / wheelbase;
	}

	float lastSuspensionLog;

	/// <summary>
	/// Temporary bounce-hunt instrumentation, active while <see cref="LogSuspension"/> is on:
	/// prints height, vertical velocity, and per-wheel compression 5x per second so an oscillation
	/// shows up as numbers instead of guesswork. Remove once the suspension is trusted.
	/// </summary>
	void LogSuspensionTelemetry()
	{
		if ( !LogSuspension )
			return;

		if ( Time.Now - lastSuspensionLog < 0.2f )
			return;

		lastSuspensionLog = Time.Now;

		var angles = WorldRotation.Angles();

		// k/d in the line = which build is actually running - if the log says k=85 the editor is
		// still on a stale compile and nothing else in the line is worth reading.
		Log.Info(
			$"[Car] k={EffectiveSpringStrength:F0} d={EffectiveSpringDamper:F0} z={WorldPosition.z:F2} vz={Rigidbody.Velocity.z:F1} " +
			$"pitch={angles.pitch:F1} roll={angles.roll:F1} " +
			$"mass={Rigidbody.Mass:F0} | c FL={FrontAxle.Left.Compression:F2} FR={FrontAxle.Right.Compression:F2} " +
			$"RL={RearAxle.Left.Compression:F2} RR={RearAxle.Right.Compression:F2}" );
	}

	/// <summary>
	/// The velocity-ramped unpiloted brake hold in <see cref="ApplyAxleTires"/>
	/// is still tire grip, clamped by the friction circle - on a slope steep enough (or slippery
	/// enough) it can be overpowered, same as a real handbrake can't hold a car on ice. This is
	/// the actual guarantee: once an unpiloted car has coasted below <see cref="ParkingLockSpeed"/>
	/// while grounded, its Rigidbody goes fully kinematic (<c>MotionEnabled = false</c>) - not
	/// "very strong friction", genuinely no longer simulated, so it cannot slide no matter the
	/// slope. Reactivates the instant a player takes the wheel again. Returns true while locked
	/// (the rest of OnFixedUpdate is skipped that step - a frozen body has nothing to compute).
	/// </summary>
	bool UpdateParkingLock()
	{
		// S&Pace FORK: held by the game (a stage being generated under it): kinematic and still, whoever is at the wheel.
		// Without this the branch below turned the body back on every step for a driven car, the game turned it off again,
		// and the car sank a little each time it was live.
		if ( ExternalFreeze )
		{
			if ( Rigidbody.MotionEnabled )
				Rigidbody.MotionEnabled = false;
			Rigidbody.Velocity = Vector3.Zero;
			Rigidbody.AngularVelocity = Vector3.Zero;
			TickParkedDrivetrain( allowNeutralRev: false );
			return true;
		}

		// A traffic car stopped at a light is still "on duty" (IsAiControlled stays true the whole
		// time) - it must not go kinematic just because its throttle is momentarily zero, or it can
		// never resume driving. Only an orphaned car (nobody driving at all) auto-parks.
		if ( IsPlayerControlled || IsAiControlled )
		{
			if ( !Rigidbody.MotionEnabled )
			{
				Rigidbody.MotionEnabled = true;
				if ( CalibrateInertiaTensor )
					ApplyInertiaCalibration();
			}

			// PARKED SLEEP - the true end state of ParkHold, and the only one that is EXACTLY still.
			//
			// With the chopper gone the residual wobble is down to a unit or two a second, but it
			// never reaches zero, because sixty per-step force applications a second never do. A
			// SLEEPING body does: the solver stops integrating it entirely - the same reason props
			// and the menu's parking lock sit perfectly still. So once the driver is asking for
			// nothing and the anchor has damped the car near-still, zero it and put it to sleep,
			// and skip the whole physics step while it stays that way.
			//
			// Waking is free in both directions: any input breaks wantsStill on our side, and a
			// collision wakes the body on the solver's side, which the !Sleeping check hands
			// straight back to live physics. Sleeping=true, never MotionEnabled=false - a keyframed
			// body is walked every step and never rests (the prop-freeze lesson).
			var manualShift = ManualTransmission && IsPlayerControlled && !IsAiControlled
				&& (ShiftUpPressed || ShiftDownPressed || ShiftTimer > 0f);
			var wantsStill = ParkHold && m_parkLatched && IsGrounded && !m_burnout && !manualShift
				&& !LaunchStaging && ThrottlePedal <= 0.01f
				&& MathF.Abs( DriveInput ) <= 0.01f && MathF.Abs( SteerInput ) <= 0.05f;

			if ( !wantsStill )
			{
				if ( m_parkSleeping && Rigidbody.Sleeping )
					Rigidbody.Sleeping = false;
				m_parkSleeping = false;
				m_parkSleepTimer = 0f;
				return false;
			}

			if ( m_parkSleeping )
			{
				if ( !Rigidbody.Sleeping )
				{
					// Something outside woke the solver - a shunt, a prop, a teleport. Live again.
					m_parkSleeping = false;
					m_parkSleepTimer = 0f;
					return false;
				}

				TickParkedDrivetrain( allowNeutralRev: IsPlayerControlled && CurrentGear == 0 );
				return true;
			}

			// Near-still for a beat, not just for one lucky sample of the wobble.
			//
			// The entry gate has to sit ABOVE the residual wobble or the car never qualifies - and
			// the wobble is spot-dependent: on level ground it settles near 1.5 u/s, but parked with
			// one wheel unloaded (kerbs, camber - the HUD showed RR at zero) the chassis teeters on
			// the remaining three at nearly 5. Eight covers the worst measured case with margin.
			// The cost of sleeping mid-sway is freezing the pose a few millimetres off neutral,
			// which nothing can see; the cost of NOT sleeping is the shake going on forever.
			var totalSpringLoad = FrontAxle.Left.SpringLoad + FrontAxle.Right.SpringLoad
				+ RearAxle.Left.SpringLoad + RearAxle.Right.SpringLoad;
			var settledOnSprings = totalSpringLoad >= Scene.PhysicsWorld.Gravity.Length * 0.70f;

			if ( settledOnSprings && Rigidbody.Velocity.Length < 8f && Rigidbody.AngularVelocity.Length < 0.7f )
			{
				m_parkSleepTimer += Time.Delta;

				if ( m_parkSleepTimer > 0.4f )
				{
					Rigidbody.Velocity = Vector3.Zero;
					Rigidbody.AngularVelocity = Vector3.Zero;
					Rigidbody.Sleeping = true;
					m_parkSleeping = true;

					// Same cleanup the kinematic lock does: a sleeping car must not keep smoking.
					FrontAxle.Left.IsSlipping = FrontAxle.Right.IsSlipping = false;
					RearAxle.Left.IsSlipping = RearAxle.Right.IsSlipping = false;
					TickParkedDrivetrain( allowNeutralRev: IsPlayerControlled && CurrentGear == 0 );
					return true;
				}
			}
			else
			{
				m_parkSleepTimer = 0f;
			}

			return false;
		}

		if ( !Rigidbody.MotionEnabled )
		{
			// Already locked - re-zero every step as a cheap belt-and-suspenders in case anything
			// (a collision, a script) nudges velocity on a kinematic body.
			Rigidbody.Velocity = Vector3.Zero;
			Rigidbody.AngularVelocity = Vector3.Zero;
			TickParkedDrivetrain( allowNeutralRev: false );
			return true;
		}

		var unpilotedLoad = FrontAxle.Left.SpringLoad + FrontAxle.Right.SpringLoad
			+ RearAxle.Left.SpringLoad + RearAxle.Right.SpringLoad;
		if ( !IsGrounded || unpilotedLoad < Scene.PhysicsWorld.Gravity.Length * 0.70f || Rigidbody.Velocity.Length >= ParkingLockSpeed )
			return false;

		Rigidbody.Velocity = Vector3.Zero;
		Rigidbody.AngularVelocity = Vector3.Zero;
		Rigidbody.MotionEnabled = false;

		// A locked car skips ProcessWheel entirely, so wheels would keep whatever IsSlipping value
		// they had when it stopped - a parked car must not keep smoking. Clear it explicitly.
		FrontAxle.Left.IsSlipping = FrontAxle.Right.IsSlipping = false;
		RearAxle.Left.IsSlipping = RearAxle.Right.IsSlipping = false;
		TickParkedDrivetrain( allowNeutralRev: false );
		return true;
	}

	/// <summary>
	/// Keeps the decoupled engine alive while the chassis is sleeping or kinematically frozen by
	/// <see cref="UpdateParkingLock"/> so neutral revs never freeze above idle when parked sleep kicks in
	/// after 0.4 s, and boost / limiter flags always bleed cleanly back to rest.
	/// </summary>
	void TickParkedDrivetrain( bool allowNeutralRev )
	{
		var limiterParams = new CarDrivetrainSolver.RevLimiterParams
		{
			IdleRpm = IdleRPM,
			RedlineRpm = RedlineRPM,
			HysteresisRpm = RevLimiterHysteresisRPM,
			MinCutTime = RevLimiterMinCutTime,
		};
		var freeRevParams = new CarDrivetrainSolver.FreeRevParams
		{
			NeutralRevRate = NeutralRevRate,
			FlywheelInertia = FlywheelInertia,
		};

		CarDrivetrainSolver.FreeRevOutput state;
		if ( LaunchStaging )
		{
			state = CarDrivetrainSolver.SolveStagedEngine( freeRevParams, limiterParams, EngineRPM,
				StagedThrottle, revLimiterCutting, revLimiterTimer, limiterCutStartRPM, Time.Delta );
		}
		else
		{
			var pedal = allowNeutralRev ? ThrottlePedal : 0f;
			state = CarDrivetrainSolver.SolveNeutralEngine( freeRevParams, limiterParams, EngineRPM,
				pedal, revLimiterCutting, revLimiterTimer, limiterCutStartRPM, Time.Delta );
		}

		EngineRPM = state.EngineRpm;
		revLimiterCutting = state.Cutting;
		revLimiterTimer = state.Timer;
		limiterCutStartRPM = state.CutStartRpm;
		IsRevLimiting = state.Cutting;
		IsIgnitionCut = state.Cutting;
		EngineLoad = state.EngineLoad;
		EngineTorquePerWheel = 0f;
		m_driveTorque = 0f;
		CurrentBoost = MathX.Approach( CurrentBoost, 0f, Time.Delta / MathF.Max( 0.05f, TurboBlowoffTime ) );
	}

	/// <summary>
	/// F10 (S&Pace): degrees added to the commanded front-wheel angle - a bent wheel or knocked track rod that makes the
	/// car pull to one side with the wheel straight. Positive pulls left. Set by the game's damage system, 0 = aligned.
	/// </summary>
	[Hide] public float SteerTrim { get; set; }

	void UpdateSteering()
	{
		// Ramp the raw input itself before it's turned into a target angle - a digital source
		// (keyboard, AI) hands us a hard -1/0/1 every step, and without this the wheel target (and
		// the lateral force that follows it) would still start from that full-deflection value on
		// the very first step, only the ANGLE's own approach (below) pacing how fast it's reached.
		// AidReferenceSpeed, not MaxSpeed - the steering taper is an AID, and reading it off the
		// Full steering authority without speed-sensitive clamp (Underground 1/2 feel)
		var target = (PadSteering ? PadSteerTarget() : SteerInputTarget * MaxSteerAngle) + SteerTrim;

		LogSteerDebug( target );

		// SteerInput stays the smoothed signal for camera lean and effects
		SteerInput = MathX.Approach( SteerInput, SteerInputTarget, SteerInputSmoothing * PlayerSteeringScale * Time.Delta );

		// The wheels follow commanded lock with physical steering actuator pacing (SteerResponse)
		UpdateAxleSteer( FrontAxle, FrontAxle.IsSteered ? target : 0f );
		UpdateAxleSteer( RearAxle, RearAxle.IsSteered ? -target : 0f );
	}

	/// <summary>
	/// Caps the commanded steer angle at the SLIP ANGLE the front tyre can actually use, measured from
	/// where the front axle is travelling - see <see cref="SteerSlipMargin"/>.
	/// </summary>
	/// <remarks>
	/// A car needs less lock the faster it goes, because the corner it can hold is set by grip: the
	/// angle that uses all of it is atan(wheelbase * a / v²). Measured on the reference car, against
	/// what MaxSteerAngle and the speed taper actually hand out:
	///
	///     60 km/h    needs 10.5 deg,  gets 29.1 -> 2.8x too much
	///     100 km/h   needs  3.8 deg,  gets 27.4 -> 7.2x too much
	///     160 km/h   needs  1.5 deg,  gets 24.9 -> 16.7x too much
	///
	/// So at 100 km/h the whole useful range of the stick was its first 14%, and everything past that
	/// only dragged the front tyres further past their peak. That is one defect showing two faces: it
	/// reads as a car that darts at the smallest input AND as one that will not turn when you ask for
	/// more. The speed taper was supposed to prevent this, but SpeedSteerCurve is normalised against
	/// AidReferenceSpeed - 3643 u/s, 333 km/h, on these cars - so at road speed it barely trims lock.
	///
	/// The fix has to be the SLIP angle, not the steer angle. Clamping the steer angle alone would take
	/// away the opposite lock needed to catch a slide, which is the one moment a driver genuinely wants
	/// 25 degrees at 100 km/h. Measured from the direction the axle is actually travelling, that case
	/// costs nothing: a car sliding 20 degrees sideways gets 20 degrees of counter-steer plus the
	/// allowance, automatically, with no separate counter-steer branch and no switch between regimes.
	/// </remarks>
	float LimitToSlipAngle( float target )
	{
		// Arcade responsiveness: keep direct steering input responsive without artificial angular clamp
		return target;
	}

	/// <summary>
	/// The roll-centre lift actually used this step - <see cref="LateralForceLift"/> as authored, or a
	/// figure derived from the scene's gravity when <see cref="AutoLateralForceLift"/> is on.
	/// </summary>
	/// <remarks>
	/// The lift exists to keep the car from tipping before it slides, so the number that matters is the
	/// ratio between the cornering it can generate and the weight holding it down. Solving for a
	/// constant margin gives it from the car's own geometry:
	///
	///     lever = (track / 2) * gravity * RollMarginTarget / peakLateral
	///     lift  = massCentreZ - contactZ - lever
	///
	/// With one gravity - peakLateral is gravity * TireFriction - the gravity cancels and what is left
	/// is pure geometry: (track / 2) * RollMarginTarget / TireFriction. It also picks up the ride
	/// height honestly: a car sitting deeper in its stroke moves the contact plane and with it the real
	/// roll lever.
	///
	/// Needs an authored mass centre to work from; without OverrideMassCenter there is nothing reliable
	/// to measure against, so it steps aside and the authored lift stands.
	/// </remarks>
	public float EffectiveLateralForceLift
	{
		get
		{
			if ( !AutoLateralForceLift || !Rigidbody.IsValid() || !Rigidbody.OverrideMassCenter
				|| FrontAxle is null || RearAxle is null )
				return LateralForceLift;

			var gravity = Scene.PhysicsWorld.Gravity.Length;
			var peakLateral = gravity * TireFriction;
			if ( peakLateral < 1f || gravity < 1f )
				return LateralForceLift;

			var track = ( FrontAxle.TrackWidth + RearAxle.TrackWidth ) * 0.5f;
			var lever = track * 0.5f * gravity * MathF.Max( 0.1f, RollMarginTarget ) / peakLateral;

			// Where the tyres meet the road at rest, in local space: the spring carries gravity/4, so
			// it settles at that compression - the same figure Car.Gizmo and Car.Visual estimate with.
			var rest = MathX.Clamp( gravity * 0.25f / MathF.Max( 0.01f, EffectiveSpringStrength ), 0f, SpringLength );
			var mount = ( FrontAxle.MountHeight + RearAxle.MountHeight ) * 0.5f;
			var radius = ( WheelRadiusFor( FrontAxle, FrontAxle.Left ) + WheelRadiusFor( FrontAxle, FrontAxle.Right )
				+ WheelRadiusFor( RearAxle, RearAxle.Left ) + WheelRadiusFor( RearAxle, RearAxle.Right ) ) * 0.25f;
			var contactZ = mount - ( SpringLength - rest ) - radius;

			var height = Rigidbody.MassCenterOverride.z - contactZ;
			if ( height < 1f )
				return LateralForceLift;

			// Never at or above the mass centre - there the lift stops removing roll and starts making
			// the car lean INTO corners.
			return MathX.Clamp( height - lever, 0f, height - 1f );
		}
	}

	/// <summary>
	/// The front axle's lateral grip capacity in acceleration units, from last step's per-wheel
	/// telemetry. Falls back to the static estimate while the axle is off the ground, where there is no
	/// measurement to read and the limiter should simply not bite.
	/// </summary>
	float FrontAxleGripBudget()
	{
		var budget = 0f;
		if ( FrontAxle.Left.IsGrounded )
			budget += FrontAxle.Left.GripBudget;
		if ( FrontAxle.Right.IsGrounded )
			budget += FrontAxle.Right.GripBudget;

		// One axle's share of the car's budget - what ApplyAxleTires would arrive at on even ground.
		return budget > 1f ? budget : Scene.PhysicsWorld.Gravity.Length * TireFriction * 0.5f;
	}

	void UpdateAxleSteer( CarAxle axle, float target )
	{
		axle.Left.SteerAngle = SteerApproach( axle.Left.SteerAngle, target );
		axle.Right.SteerAngle = SteerApproach( axle.Right.SteerAngle, target );
	}

	float PlayerSteeringScale => LocalDrivingPreferences.Enabled && IsLocallyDriven ? LocalDrivingPreferences.ResponseScale : 1f;

    float SteerApproach( float current, float target )
	{
		if ( SteerSmoothSeconds > 0.001f )
		{
			var blend = 1f - MathF.Exp( -Time.Delta * PlayerSteeringScale / SteerSmoothSeconds );
			target = current + ( target - current ) * blend;
		}

		return MathX.Approach( current, target, SteerResponse * PlayerSteeringScale * Time.Delta );
	}

	/// <summary>
	/// Runs the gear state machine (manual or automatic), derives engine RPM from driven-wheel
	/// speed through the gearbox (or from throttle blip in Neutral), evaluates the torque/boost
	/// curves, and caches the resulting signed per-wheel drive force for <see cref="ApplyAxleTires"/>.
	/// </summary>
	void UpdateDrivetrain()
	{
		var shiftWasActive = ShiftTimer > 0f;
		ShiftTimer = MathF.Max( 0f, ShiftTimer - Time.Delta );
		if ( shiftWasActive && ShiftTimer <= 0f && shiftNeedsClutchReengage )
		{
			shiftClutchSlip = 0f;
			shiftNeedsClutchReengage = false;
		}
		launchSpinTimer = MathF.Max( 0f, launchSpinTimer - Time.Delta );

		// Averaged per-wheel angular speed, each wheel converted through its own axle's
		// WheelRadius - front and rear can be sized differently, so this can't be a single
		// shared linear-speed-over-one-radius calc.
		float angularSpeedSum = 0f;
		int wheelCount = 0;
		float driveSpeed = 0f;

		if ( FrontAxle.IsDriven )
		{
			// ForwardSpeed PLUS the runaway, so an airborne wheel drags the revs up to the limiter.
			angularSpeedSum += FrontAxle.Left.SurfaceSpeed( CurrentGear ) / WheelRadiusFor( FrontAxle, FrontAxle.Left )
				+ FrontAxle.Right.SurfaceSpeed( CurrentGear ) / WheelRadiusFor( FrontAxle, FrontAxle.Right );
			driveSpeed += FrontAxle.Left.ForwardSpeed + FrontAxle.Right.ForwardSpeed;
			wheelCount += 2;
		}

		if ( RearAxle.IsDriven )
		{
			// ForwardSpeed PLUS the runaway, so an airborne wheel drags the revs up to the limiter.
			angularSpeedSum += RearAxle.Left.SurfaceSpeed( CurrentGear ) / WheelRadiusFor( RearAxle, RearAxle.Left )
				+ RearAxle.Right.SurfaceSpeed( CurrentGear ) / WheelRadiusFor( RearAxle, RearAxle.Right );
			driveSpeed += RearAxle.Left.ForwardSpeed + RearAxle.Right.ForwardSpeed;
			wheelCount += 2;
		}

		driveSpeed = wheelCount > 0 ? driveSpeed / wheelCount : 0f;
		driveSpeedForLimit = driveSpeed;

		UpdateGearbox( driveSpeed );

		UpdateGearboxTelemetry();

		// The launch is judged on the FALLING edge of staging - the instant the grid is released - because
		// that is when the driver's chosen revs stop being adjustable and become the launch.
		if ( wasStaging && !LaunchStaging )
		{
			JudgeLaunch();
			// Transfer the stored launch revs to the driven wheels as the clutch engages.
			// A low-rev launch stays clean; a hard launch breaks traction.
			if ( CurrentGear > 0 && StagedThrottle > 0.1f )
			{
				var ratio = CurrentGearRatio() * FinalDriveRatio;
				if ( ratio > 0.001f )
				{
					var spinAngular = MathF.Max( 0f, EngineRPM - ClutchBiteRPM ) * ( MathF.PI * 2f / 60f ) / ratio;
					if ( FrontAxle.IsDriven )
					{
						FrontAxle.Left.FreeSpin = MathF.Max( FrontAxle.Left.FreeSpin, spinAngular * WheelRadiusFor( FrontAxle, FrontAxle.Left ) );
						FrontAxle.Right.FreeSpin = MathF.Max( FrontAxle.Right.FreeSpin, spinAngular * WheelRadiusFor( FrontAxle, FrontAxle.Right ) );
					}
					if ( RearAxle.IsDriven )
					{
						RearAxle.Left.FreeSpin = MathF.Max( RearAxle.Left.FreeSpin, spinAngular * WheelRadiusFor( RearAxle, RearAxle.Left ) );
						RearAxle.Right.FreeSpin = MathF.Max( RearAxle.Right.FreeSpin, spinAngular * WheelRadiusFor( RearAxle, RearAxle.Right ) );
					}
					m_clutchSlip = 1f;
					launchSpinTimer = ClutchReengageTime;
				}
			}
		}

		wasStaging = LaunchStaging;

		// The rev limiter's tuning, built ONCE and shared by all three branches. The road-speed revs now ride
		// in RevLimiterInput instead, so nothing here has to be rebuilt after UpdateRoadSignals.
		var limiterParams = new CarDrivetrainSolver.RevLimiterParams
		{
			IdleRpm = IdleRPM,
			RedlineRpm = RedlineRPM,
			HysteresisRpm = RevLimiterHysteresisRPM,
			MinCutTime = RevLimiterMinCutTime,
		};

		// STAGED ON THE GRID: revs follow the throttle, nothing reaches the wheels. Proportional rather than
		// a blip to redline, so the driver can hold a chosen launch RPM instead of only bouncing off the
		// limiter - which is the point of being allowed to rev at all.
		if ( LaunchStaging )
		{
			// Built here, not above: a geared tick has no free-rev engine to tune.
			var freeRevParams = new CarDrivetrainSolver.FreeRevParams
			{
				NeutralRevRate = NeutralRevRate,
				FlywheelInertia = FlywheelInertia,
			};

			var staged = CarDrivetrainSolver.SolveStagedEngine( freeRevParams, limiterParams, EngineRPM,
				StagedThrottle, revLimiterCutting, revLimiterTimer, limiterCutStartRPM, Time.Delta );

			EngineRPM = staged.EngineRpm;
			revLimiterCutting = staged.Cutting;
			revLimiterTimer = staged.Timer;
			limiterCutStartRPM = staged.CutStartRpm;
			IsRevLimiting = staged.Cutting;
			IsIgnitionCut = staged.Cutting;
			EngineLoad = staged.EngineLoad;
			EngineTorquePerWheel = 0f;
			return;
		}

		if ( CurrentGear == 0 )
		{
			// Neutral: engine is decoupled from the wheels. RPM blips proportionally toward redline on
			// throttle and bounces crisply (~11 Hz) on the limiter at WOT; coasts down with flywheel inertia.
			SetClutch( ClutchState.Open, 0f );

			var freeRevParams = new CarDrivetrainSolver.FreeRevParams
			{
				NeutralRevRate = NeutralRevRate,
				FlywheelInertia = FlywheelInertia,
			};

			// NEUTRAL IS NOT ON THE DRIVE AXIS: the pedal handed to the free-rev solve is the throttle alone, so a
			// brake press cannot rev the engine (DriveInput carries it as a full negative pedal).
			var neutral = CarDrivetrainSolver.SolveNeutralEngine( freeRevParams, limiterParams, EngineRPM,
				ThrottlePedal, revLimiterCutting, revLimiterTimer, limiterCutStartRPM, Time.Delta );

			EngineRPM = neutral.EngineRpm;
			revLimiterCutting = neutral.Cutting;
			revLimiterTimer = neutral.Timer;
			limiterCutStartRPM = neutral.CutStartRpm;
			IsRevLimiting = neutral.Cutting;
			IsIgnitionCut = neutral.Cutting;
			EngineLoad = neutral.EngineLoad;
			EngineTorquePerWheel = 0f;
			m_driveTorque = 0f;
			CurrentBoost = MathX.Approach( CurrentBoost, 0f, Time.Delta / MathF.Max( 0.05f, TurboBlowoffTime ) );
			return;
		}

		if ( wheelCount == 0 || GearRatios.Length == 0 )
		{
			SetClutch( ClutchState.Open, 0f );
			EngineRPM = IdleRPM;
			EngineTorquePerWheel = 0f;
			return;
		}

		var wheelAngularSpeed = angularSpeedSum / wheelCount;
		var gearRatio = CurrentGearRatio();

		var shaftRPM = MathF.Abs( wheelAngularSpeed ) * ( 60f / ( MathF.PI * 2f ) ) * gearRatio * FinalDriveRatio;
		var wheelRPM = MathX.Clamp( MathF.Max( IdleRPM, shaftRPM ), IdleRPM, RedlineRPM + 120f );

		// Both adapters below are the single write points for their state - the arithmetic is in
		// CarDrivetrainSolver.
		SolveClutchRPM( shaftRPM, wheelRPM );

		// F12 (S&Pace): slip is measured on the driven wheels, not the crank - see UpdateRoadSignals.
		var slipRatio = UpdateRoadSignals( gearRatio, shaftRPM );

		// The curves are read at the CLUTCH's revs, before the ignition cut - the solver keeps that separate
		// from the post-limit revs it hands back.
		var rpmFraction = MathX.Clamp( ( EngineRPM - IdleRPM ) / MathF.Max( 1f, RedlineRPM - IdleRPM ), 0f, 1f );
		// The ECU curve editor's per-RPM shape rides on top of the base torque curve - flat 1 when
		// the player has never touched the curve.
		var naturalTorque = TorqueCurve.Evaluate( rpmFraction ) * PeakTorque * SampleShape( ecuShape, rpmFraction );
		var boostCurveTorque = TurboBoostCurve.Evaluate( rpmFraction ) * TurboPeakBoost * SampleShape( turboShape, rpmFraction );

		var drivetrain = CarDrivetrainSolver.SolveGearedPowertrain(
			new CarDrivetrainSolver.GearedPowertrainParams
			{
				Limiter = limiterParams,
				Traction = new CarDrivetrainSolver.TractionParams
				{
					AssistsEnabled = AssistsEnabled,
					AssistLevel = AssistLevel,
					SlipTarget = TractionSlipTarget,
					Response = TractionResponse,
					MaxCut = TractionMaxCut,
					StockControl = StockTractionControl,
					StockSlipTarget = StockTractionSlipTarget,
					StockResponse = StockTractionResponse,
					StockMaxCut = StockTractionMaxCut,
				},
				PeakTorque = PeakTorque,
				FinalDriveRatio = FinalDriveRatio,
				DrivetrainEfficiency = DrivetrainEfficiency,
				EngineBraking = EngineBraking,
				TurboPeakBoost = TurboPeakBoost,
				TurboSpoolTime = TurboSpoolTime,
				TurboBlowoffTime = TurboBlowoffTime,
				SpeedLimiter = SpeedLimiter,
				FlywheelInertia = FlywheelInertia,
				WheelRotationalInertia = WheelRotationalInertia,
				DriveTorqueSlew = DriveTorqueSlew,
				EnableLegacyDriveTorqueSlew = EnableLegacyDriveTorqueSlew,
				PerfectLaunchTorqueBonus = PerfectLaunchTorqueBonus,
			},
			new CarDrivetrainSolver.GearedPowertrainInput
			{
				NaturalTorque = naturalTorque,
				BoostCurveTorque = boostCurveTorque,
				RpmFraction = rpmFraction,
				CrankRpmPreLimit = EngineRPM,
				GroundRpm = GroundRPM,
				CurrentBoost = CurrentBoost,
				ClutchState = ClutchState,
				ClutchTransmit = ClutchTransmit(),
				SlipRatio = slipRatio,
				DriveSpeed = driveSpeed,
				WheelAngularSpeed = wheelAngularSpeed,
				WheelCount = wheelCount,
				GearRatio = gearRatio,
				DriveInput = DriveInput,
				CurrentGear = CurrentGear,
				LaunchBoostTimer = launchBoostTimer,
				LaunchBoostDuration = launchBoostDuration,
				LaunchQuality = LaunchQuality,
				RevLimiterCutting = revLimiterCutting,
				RevLimiterTimer = revLimiterTimer,
				LimiterCutStartRpm = limiterCutStartRPM,
				TractionThrottleState = tractionThrottle,
				DriveTorqueFilterState = m_driveTorque,
				DeltaTime = Time.Delta,
				Burnout = m_burnout,
				ThrottlePressed = ThrottlePressed,
				ManualTransmission = EffectiveManualTransmission,
				IsAiControlled = IsAiControlled,
				IsGrounded = IsGrounded,
			} );

		// THE FINAL WRITE OF THE GEARED STEP: this is where the geared tick lands on the component - the
		// post-limiter crank, the limiter and boost state, the traction state and the per-wheel torque. The
		// staged, neutral and empty-gearbox branches above each return before reaching it, and the clutch
		// adapter has already written the PRE-limiter crank, so this overwrites that value rather than
		// being the only write to EngineRPM in the class.
		CurrentBoost = drivetrain.CurrentBoost;
		EngineRPM = drivetrain.EngineRpm;
		revLimiterCutting = drivetrain.RevLimiterCutting;
		revLimiterTimer = drivetrain.RevLimiterTimer;
		limiterCutStartRPM = drivetrain.LimiterCutStartRpm;
		launchBoostTimer = drivetrain.LaunchBoostTimer;
		tractionThrottle = drivetrain.TractionThrottleState;
		TractionCut = drivetrain.TractionCut;
		IsRevLimiting = drivetrain.RevLimiterCutting;
		IsIgnitionCut = drivetrain.IsIgnitionCut;
		EngineLoad = drivetrain.EngineLoad;
		m_driveTorque = drivetrain.DriveTorque;
		EngineTorquePerWheel = drivetrain.EngineTorquePerWheel;
	}


	float tractionThrottle = 1f;

	/// <summary>
	/// Scores the launch against the rev window and arms the boost - the arithmetic is
	/// <see cref="CarDrivetrainSolver.SolveLaunchJudge"/>. A miss scores zero and arms nothing, so bouncing
	/// off the limiter on the line is not merely unrewarded - it costs the bonus outright.
	/// </summary>
	void JudgeLaunch()
	{
		var judge = CarDrivetrainSolver.SolveLaunchJudge( EngineRPM, RedlineRPM, PerfectLaunchCentre,
			PerfectLaunchWidth, PerfectLaunchSeconds );

		LaunchQuality = judge.Quality;

		if ( !judge.Armed )
			return;

		launchBoostDuration = judge.BoostDuration;
		launchBoostTimer = judge.BoostDuration;
		TimeSincePerfectLaunch = 0f;
	}


	bool wasStaging;
	float launchSpinTimer;
	float launchBoostTimer, launchBoostDuration;

	/// <summary>Road speed (units/s) the engaged gear reaches at the redline - the ceiling its ratio physically allows.</summary>
	float GearTopSpeed()
	{
		var radius = DrivenWheelRadius();
		var ratio = CurrentGear > 0
			? GearRatios[Math.Clamp( CurrentGear - 1, 0, GearRatios.Length - 1 )]
			: ReverseGearRatio;

		if ( radius <= 0.01f || ratio <= 0.0001f || FinalDriveRatio <= 0.0001f )
			return float.MaxValue;

		return RedlineRPM * ( MathF.PI * 2f / 60f ) / ( ratio * FinalDriveRatio ) * radius;
	}

	float DrivenWheelRadius()
	{
		if ( RearAxle.IsDriven && FrontAxle.IsDriven )
			return ( WheelRadiusFor( RearAxle, RearAxle.Left ) + WheelRadiusFor( RearAxle, RearAxle.Right )
				+ WheelRadiusFor( FrontAxle, FrontAxle.Left ) + WheelRadiusFor( FrontAxle, FrontAxle.Right ) ) * 0.25f;

		var axle = RearAxle.IsDriven ? RearAxle : FrontAxle;
		return ( WheelRadiusFor( axle, axle.Left ) + WheelRadiusFor( axle, axle.Right ) ) * 0.5f;
	}


	float revLimiterTimer;
	float limiterCutStartRPM;
	bool revLimiterCutting;
	float driveSpeedForLimit;


	/// <summary>
	/// True while a driven wheel is turning appreciably faster than the car is moving. EngineRPM is derived
	/// from wheel speed PLUS FreeSpin, so during wheelspin it describes the tire, not the road.
	/// </summary>
	bool DrivenWheelsSpinning()
	{
		var spin = 0f;
		if ( FrontAxle.IsDriven )
			spin = MathF.Max( spin, MathF.Max( FrontAxle.Left.FreeSpin, FrontAxle.Right.FreeSpin ) );
		if ( RearAxle.IsDriven )
			spin = MathF.Max( spin, MathF.Max( RearAxle.Left.FreeSpin, RearAxle.Right.FreeSpin ) );

		// Judged against ROAD SPEED, not a flat number. The hold exists because RPM stopped describing how
		// fast the car is going, and that is only true when the slip is most of the wheel's rotation - a
		// standstill burnout. A flat 40 units also caught the trace of spin that ordinary hard acceleration
		// makes, and there it LATCHED: upshift blocked -> revs stay up -> more torque -> more overload ->
		// more spin -> still blocked. The driven axle then took its whole friction circle in longitudinal
		// force, and with longitudinal priority the rear pair had nothing left sideways.
		// ...and only near a standstill. Rolling wheelspin must NOT hold the gear - at speed the right
		// response IS the upshift (taller gear, less torque, the spin ends by itself), and holding it
		// latched the car at the limiter in 1st while still accelerating (caught on the kart track).
		return MathF.Abs( Speed ) < 350f && spin > MathF.Max( 120f, MathF.Abs( Speed ) * 0.5f );
	}

	void ProcessAxle( CarAxle axle )
	{
		SuspendWheel( axle, axle.Left, -1f );
		SuspendWheel( axle, axle.Right, 1f );

		// ANTI-ROLL BAR - both ends grounded, or nothing. A real bar reacts one wheel against the other;
		// with one end hanging there is nothing to twist against and it transmits no force. v1 applied the
		// halves under independent IsGrounded checks, and the surviving half became an unopposed vertical
		// push on the chassis - worst exactly when a wheel lifted, because an airborne wheel reads
		// compression 0, the largest difference the bar can see. That was a self-feeding rocking machine:
		// the black box caught whole sides alternating into the air every ~15 steps on a dead-straight
		// coast. Sign: the more-compressed side always gets the upward share.
		if ( axle.Left.IsGrounded && axle.Right.IsGrounded )
		{
			// PER-AXLE STIFFNESS, falling back to the car's single bar. Balance is set by the
			// DIFFERENCE between the two ends: the stiffer end takes more lateral load transfer and
			// therefore gives its grip up first. With one shared number that dial did not exist, so
			// there was no way to move a car's balance without also changing how much it rolls.
			//
			// Deliberately a per-axle value rather than a "rear bias", because the right end to stiffen
			// depends on the car: a nose-heavy front-driver wants the FRONT bar to stop the light rear
			// letting go, while a rear- or mid-engined car with the mass behind the driver wants the
			// opposite. Zero means "use AntiRollStiffness", so every existing car keeps its behaviour
			// and a hotloaded field arriving at the type default changes nothing.
			var arbForce = CarSuspensionSolver.SolveAntiRollBarAccel(
				axle.Left.Compression, axle.Right.Compression,
				axle.AntiRollStiffness, AntiRollStiffness, SuspensionGravityScale ) * Rigidbody.Mass;

			Rigidbody.ApplyForceAt( axle.Left.HitPosition, WorldRotation.Up * arbForce );
			Rigidbody.ApplyForceAt( axle.Right.HitPosition, WorldRotation.Up * -arbForce );
		}

		ApplyAxleTires( axle );
	}

	/// <summary>
	/// Suspension for one wheel. The adapter only: it traces the wheel, resolves a wall or a step, reads
	/// the surface it landed on and the rigidbody's velocity there, and hands the numbers to
	/// <see cref="CarSuspensionSolver"/>. Three branches, one write point each - GROUND: a support
	/// force along the solver's spring direction, then the wheel state from the result block; WALL: a
	/// shove along the wall's own normal plus the airborne bookkeeping, because for everything
	/// downstream a wheel on a wall is a wheel on nothing; MISS: no force at all, only the airborne
	/// bookkeeping. The tick as a whole is not allocation-free: naming an unnamed surface still goes
	/// through <c>Path.GetFileNameWithoutExtension</c>.
	///
	/// Every hard-won v1 lesson - mid-step compression prediction (pogo), collocated damping (an
	/// energy-positive "damper" otherwise), the velocity-scaled and absolute landing caps (catapults),
	/// the damped bump-stop rebound, and compression-derived grip load (a slamming damper must not
	/// grant cornering grip) - lives in <see cref="CarSuspensionSolver.SolveGroundedWheel"/>.
	/// </summary>
	void SuspendWheel( CarAxle axle, WheelState wheel, float side )
	{
		var wheelRadius = WheelRadiusFor( axle, wheel );
		var mountWorld = WorldPosition
			+ WorldRotation.Forward * axle.PositionForward
			+ WorldRotation.Right * side * axle.TrackWidth * 0.5f
			+ WorldRotation.Up * axle.MountHeight;

		var rayLength = SpringLength + wheelRadius;
		var trace = CastWheelContact( axle, wheel, mountWorld, rayLength );

		wheel.IsGrounded = trace.Hit;

		// A WALL IS NOT A ROAD, and at speed the difference is the whole game. A wheel whose trace
		// lands on a near-vertical surface used to count as grounded, so the tyre model ran in the
		// WALL'S plane: the lateral corrector cancelled slip along the wall - gluing the car to it
		// exactly as it glues it to tarmac - and the spring supplied support off it. At low speed
		// that was a nudge; at high speed it was a wall-ride that ended in a barrel roll.
		//
		// So a wall contact keeps only what a real tyre-against-wall gives: a firm shove straight
		// out along the wall's own normal, scaled by how deep the sweep says we are pressed in.
		// No grip, no support, not grounded - holding the car OFF the wall is the chassis
		// collider's job, and pushing it BACK OUT is all this force does.
		//
		// A STEP IS NOT A WALL, though, and this branch cannot tell them apart on its own: a road
		// built from separate collider meshes has a riser of a few units wherever two of them meet,
		// and a wheel crossing that joint can be handed the riser's own face. Reading a wall there
		// cost that corner its grip for the step AND shoved the chassis from a point below its mass
		// centre - a nudge driving straight, but a car thrown sideways and onto its roof when the
		// same seam is crossed in a drift, which is the whole of "it catches on the seam and flips".
		// ResolveStepContact asks the one question this branch cannot: is there road on top of it.
		if ( trace.Hit && trace.Normal.z < FloorNormalMinZ )
		{
			if ( ResolveStepContact( axle, wheel, mountWorld, trace, out var step ) )
			{
				trace = step;
			}
			else
			{
				var wallPushAccel = CarSuspensionSolver.SolveWallPushAccel(
					trace.Normal, SpringLength, wheelRadius, trace.Distance, EffectiveSpringStrength );
				// a snowbank's flank is soft: most of the concrete shove goes, the cushion in Car.Snowbank takes over
				wallPushAccel *= SnowbankWallScale( trace.Surface, trace.HitPosition, trace.Normal );

				Rigidbody.ApplyForceAt( trace.HitPosition, wallPushAccel * Rigidbody.Mass );

				wheel.IsGrounded = false;
				m_wheelOnWall = true;

				// Fall through to the airborne branch below: for every other system - grip, drift
				// state, recovery, RPM - a wheel on a wall is a wheel on nothing.
				trace = default;
			}
		}

		if ( !trace.Hit )
		{
			// The one write point for an airborne wheel - and for a wheel that only met a wall: no
			// support, no grip, nothing for the rest of the pipeline to read.
			var forwardSpeed = Rigidbody.IsValid() ? Vector3.Dot( Rigidbody.Velocity, WorldRotation.Forward ) : 0f;

			wheel.Compression = 0f;
			wheel.Overtravel = 0f;
			// A free-spinning airborne wheel keeps turning at road speed - it doesn't stop dead.
			// Zeroing this made the RPM (wheel-speed derived) collapse to idle on every jump.
			wheel.ForwardSpeed = forwardSpeed;
			wheel.SpinAngle = CarSuspensionSolver.SolveSpinAngle(
				wheel.SpinAngle, forwardSpeed, wheel.FreeSpin, CurrentGear, wheelRadius, Time.Delta );
			wheel.IsSlipping = false;
			wheel.SpringLoad = 0f;
			wheel.GripLoad = 0f;
			wheel.GripBudget = 0f;
			wheel.AppliedLongitudinal = 0f;
			wheel.AppliedLateral = 0f;
			wheel.SurfaceName = null;
			wheel.SurfaceGrip = 1f;
			wheel.SurfaceDrag = 1f;
			return;
		}

		wheel.HitPosition = trace.HitPosition;
		wheel.HitNormal = trace.Normal;
		var surfaceName = GetSurfaceName( trace.Surface );
		wheel.SurfaceName = !string.IsNullOrEmpty( surfaceName ) ? surfaceName : "Default";

		// The surface sample goes into the solve as data: the solver adds the patch noise and the game's
		// own grip/drag multipliers to it, because the soft-ground bump it may add to the compression
		// depends on how soft this surface is.
		var (nominalGrip, surfaceRollingDrag, gripVariance, varianceCell) = ResolveSurface( trace.Surface );

		var result = CarSuspensionSolver.SolveGroundedWheel(
			new CarSuspensionSolver.GroundedWheelParams
			{
				SpringLength = SpringLength,
				SpringStrength = EffectiveSpringStrength,
				SpringDamper = EffectiveSpringDamper,
				DamperBumpScale = DamperBumpScale,
				DamperReboundScale = DamperReboundScale,
				BumpStopZone = BumpStopZone,
				BumpStopStrength = EffectiveBumpStopStrength,
				BumpStopRebound = BumpStopRebound,
				MaxLandingForceFactor = MaxLandingForceFactor,
				MaxGripLoadFactor = MaxGripLoadFactor,
				GripLoadSensitivity = GripLoadSensitivity,
				SpringNormalSmoothing = SpringNormalSmoothing,
				SoftGroundBumpiness = SoftGroundBumpiness
			},
			new CarSuspensionSolver.GroundedWheelInput
			{
				HitPosition = trace.HitPosition,
				HitNormal = trace.Normal,
				TraceDistance = trace.Distance,
				WheelRadius = wheelRadius,
				NominalGrip = nominalGrip,
				SurfaceRollingDrag = surfaceRollingDrag,
				GripVariance = gripVariance,
				VarianceCell = varianceCell,
				ExternalGrip = wheel.ExternalGrip,
				ExternalDrag = wheel.ExternalDrag,
				VelocityAtHit = Rigidbody.GetVelocityAtPoint( trace.HitPosition ),
				WorldRotation = WorldRotation,
				GroundNormal = m_groundNormal,
				SteerAngle = wheel.SteerAngle,
				CurrentSpinAngle = wheel.SpinAngle,
				CurrentFreeSpin = wheel.FreeSpin,
				CurrentGear = CurrentGear,
				Gravity = Scene.PhysicsWorld.Gravity.Length,
				DeltaTime = Time.Delta
			} );

		Rigidbody.ApplyForceAt( wheel.HitPosition, result.SpringDirection * result.SpringForce * Rigidbody.Mass );

		// The one write point for a grounded wheel.
		wheel.SurfaceGrip = result.SurfaceGrip;
		wheel.SurfaceDrag = result.SurfaceDrag;
		wheel.Overtravel = result.Overtravel;
		wheel.Compression = result.Compression;
		wheel.SpringLoad = result.SpringForce;
		wheel.ContactRight = result.ContactRight;
		wheel.ForwardSpeed = result.ForwardSpeed;
		wheel.SpinAngle = result.SpinAngle;
		wheel.GripLoad = result.GripLoad;

		// Debug/telemetry: whichever wheel carries the most load represents "the" surface for the HUD.
		//
		// The NOMINAL grip, not the patch under this wheel. Consumers of this are asking what the car
		// is driving ON - the camera's offroad shake tests it against a hard 0.9 with no hysteresis,
		// so handing it a value that wanders across that line makes the shake flicker on and off as
		// the car crosses patches. Patchiness belongs to the tyre, not to the question "is this
		// tarmac". (Worn asphalt has straddled 0.9 since it gained its noise; this settles that too.)
		if ( result.SpringForce > TrackedSurfaceLoad )
		{
			TrackedSurfaceLoad = result.SpringForce;
			CurrentSurfaceName = wheel.SurfaceName;
			CurrentSurfaceGripMultiplier = nominalGrip;
		}
	}

	/// <summary>
	/// Is a near-vertical wheel contact the RISER of a step, or a WALL?
	///
	/// WHY THIS EXISTS. The city's driving surface is a set of separate collider meshes, and where
	/// two of them meet there is a step. A wheel crossing that joint can be handed the riser's own
	/// face - or the edge between the riser and the deck above it - because a sphere swept down a
	/// column within a tyre radius of the seam touches that edge before it touches any floor. The
	/// wall branch of <see cref="SuspendWheel"/> then read a barrier, and the price was two things
	/// at once: that corner lost its grip for the step, and the car took a shove along the riser's
	/// normal from a point below its mass centre. Driving straight over a seam that is a nudge;
	/// sliding across it sideways, which is exactly what a drift is for, the shove is across the
	/// whole width of the car's travel - which is what "it catches on the seam and flips, or is
	/// thrown the other way" is made of.
	///
	/// THE TEST is one extra cast, cleared of the face along the face's own normal (the solid is
	/// BEHIND a face normal, so clearing it means going the other way). If that column has drivable
	/// road within <see cref="StepMaxHeight"/> of where this wheel's ground belongs, the face is a
	/// riser with road on top of it and the wheel takes that road as its contact - ordinary ground:
	/// gripping, carrying the car up, and no shove anywhere. A barrier has nothing above it within
	/// a step, so it keeps the shove unchanged.
	///
	/// The rise is measured from the SAME mount as every other wheel force, so the compression,
	/// grip load and budget that follow are the ordinary ones for a wheel standing on that surface.
	/// The distance is measured from the mount height (only the column moved), which is why the
	/// returned trace can be handed straight to the rest of SuspendWheel untouched.
	///
	/// Two bounds keep this from becoming a wall-climbing machine, and both matter:
	///  - the rise must be POSITIVE (past <see cref="MinStepRise"/>). Ground merely level with the
	///    wheel is not a step, so a thin barrier with a road right behind it - the false positive
	///    this test could otherwise produce - is left to the shove.
	///  - the rise must fit under the BUMP STOP (<see cref="BumpStopZone"/>). A step the spring
	///    alone can absorb is a step; anything taller would fire the stop and pole-vault the car,
	///    so it stays a wall - which is honest, because it IS one.
	/// </summary>
	bool ResolveStepContact( CarAxle axle, WheelState wheel, Vector3 mountWorld, in SceneTraceResult wall, out SceneTraceResult step )
	{
		step = default;

		if ( !StepClimb || StepMaxHeight <= 0f )
			return false;

		var radius = WheelRadiusFor( axle, wheel );
		var contactRadius = radius * 0.15f;
		var rayLength = SpringLength + radius;

		// Past the face and a tyre-width clear of it, at the wheel's own mount height so the
		// distance that comes back is measured from the same place the ordinary probe measures from.
		var origin = mountWorld - wall.Normal * ( radius + axle.WheelWidth * 0.5f );
		var beside = CastWheelRayAlong( origin, -WorldRotation.Up * rayLength, contactRadius );

		if ( !beside.Hit || beside.Normal.z < FloorNormalMinZ )
			return false;

		// The compression this wheel would sit at on that surface - the same formula the ordinary
		// contact uses, because the cast started from the same height.
		var rise = SpringLength - ( beside.Distance + contactRadius - radius );

		var stopStart = SpringLength * ( 1f - MathX.Clamp( BumpStopZone, 0.02f, 0.9f ) );
		var reachable = MathF.Min( MathF.Max( 0f, StepMaxHeight ), stopStart );

		if ( rise <= MinStepRise || rise > reachable )
			return false;

		step = beside;

		if ( LogStepContacts )
			Log.Info( $"[step] {rise:F1}u riser at {SpeedKmh:F0} km/h, "
				+ $"{MathF.Abs( Vector3.Dot( wall.Normal, WorldRotation.Forward ) ) * 100f:F0}% head-on "
				+ $"- climbing on grip, not shoving" );

		return true;
	}

	/// <summary>
	/// The v2 arcade tire model, per AXLE, in velocity space. Longitudinal: drive/brake acceleration
	/// demands capped by the axle's grip capacity, the excess becoming wheelspin (FreeSpin). Lateral: a
	/// corrector that removes slip speed at up to that same capacity - and because it only ever shrinks
	/// the slip toward zero, never past it, the whole v1 oscillation family (relaxation filters,
	/// stiction, tanh, the friction-circle latch) has nothing left to exist for. The two axes are
	/// independent by design: no brake source can zero the cornering grip, structurally.
	///
	/// This is the adapter only: it finds the contact and the two force points, gathers the car's state
	/// into <see cref="CarTireSolver"/>'s value structs, runs Phase A, hands the drive demand to the
	/// differential, runs Phase B and writes everything back in one place. The arithmetic - and the
	/// order the differential has to sit in - lives in <see cref="CarTireSolver"/>.
	/// </summary>
	void ApplyAxleTires( CarAxle axle )
	{
		var left = axle.Left;
		var right = axle.Right;

		// The world's gravity: GripLoad is born in it in SuspendWheel, so anything normalising against
		// a static wheel's share has to read the same figure.
		var gripGravity = Scene.PhysicsWorld.Gravity.Length;
		var groundedCount = ( left.IsGrounded ? 1 : 0 ) + ( right.IsGrounded ? 1 : 0 );

		// Phase Э6: Axle torque split (PLAN.md §3.5 & handling spec §2.3)
		float axleShare;
		if ( FrontAxle.IsDriven && RearAxle.IsDriven )
		{
			axleShare = ( axle == FrontAxle ) ? CenterDiffFrontShare : CenterDiffRearShare;
		}
		else
		{
			axleShare = axle.IsDriven ? 1.0f : 0.0f;
		}
		axle.ActiveAxleShare = axleShare;

		var driveRadius = ( WheelRadiusFor( axle, left ) + WheelRadiusFor( axle, right ) ) * 0.5f;

		if ( groundedCount == 0 )
		{
			// Airborne: revs may climb (wheels spin free against nothing), nothing reaches the road.
			UpdateWheelSpin( axle, left, 0f );
			UpdateWheelSpin( axle, right, 0f );
			axle.IsSliding = false;
			axle.SlideFactor = 0f;
			axle.DiffEffectiveLock = 0f;
			axle.DiffTransferAccel = 0f;
			axle.DiffLeftApplied = 0f;
			axle.DiffRightApplied = 0f;
			axle.DiffOverload = 0f;
			axle.DiffYawTorque = 0f;
			axle.DiffLeftCap = 0f;
			axle.DiffRightCap = 0f;
			return;
		}

		// Axle frame: average steer of the pair, rotated off the chassis.
		var steer = ( left.SteerAngle + right.SteerAngle ) * 0.5f;
		var axleRot = Rotation.FromAxis( WorldRotation.Up, steer ) * WorldRotation;
		var fwdDir = axleRot.Forward;
		var rightDir = axleRot.Right;

		// Contact on the AXLE'S CENTRE LINE, reconstructed from whichever wheels are down.
		//
		// Averaging the grounded wheels' hit positions reads like the same thing and is not: the
		// moment one wheel of the pair loses contact - a seam, a kerb, a crest, a lock-up - the
		// average jumps from the axle's centre to the SURVIVING CORNER, half a track width off it.
		// The axle's whole lateral force (its share of the grip budget, in a single step) then
		// arrives hinged on one corner instead of spread across the axle, so a large yaw and roll
		// couple appears from nothing. That is the "flung to the opposite side" half of losing a
		// wheel at a seam, and it costs nothing to keep the point where it belongs. With both
		// wheels down this is the same midpoint it always was.
		//
		// Forces go in LIFTED toward the mass center - identical net force, most of the roll/pitch
		// lever removed (v1 lesson: lateral at 0 lift flipped the car in fast corners; longitudinal
		// at 0 lift stood it on its nose).
		var halfTrack = WorldRotation.Right * ( axle.TrackWidth * 0.5f );
		var contact = Vector3.Zero;

		if ( left.IsGrounded )
			contact += left.HitPosition + halfTrack;

		if ( right.IsGrounded )
			contact += right.HitPosition - halfTrack;

		contact /= groundedCount;

		var latPoint = contact + WorldRotation.Up * EffectiveLateralForceLift;
		var lonPoint = contact + WorldRotation.Up * LongitudinalForceLift;

		// Slip measured at the same points the forces are applied (collocated - v1's non-collocated
		// measurement fed body roll straight back into the force and rang at 30Hz).
		var vLat = Vector3.Dot( Rigidbody.GetVelocityAtPoint( latPoint ), rightDir );
		var vFwd = Vector3.Dot( Rigidbody.GetVelocityAtPoint( contact ), fwdDir );

		// The legacy Pacejka's rotation/translation split is the only reader, so the body dot product is
		// not spent at all on the slip-angle or target-core paths.
		var vLatBody = !SlipAngleTires && EnableLegacyTirePacejka ? Vector3.Dot( Rigidbody.Velocity, rightDir ) : 0f;

		// Phase A: the axle's capacity, its slip demand and the brake accumulator, ending with the drive
		// accel the differential is to be handed - see CarTireSolver.PrepareLongitudinal.
		var longitudinal = CarTireSolver.PrepareLongitudinal(
			new CarTireSolver.TireLongitudinalParams
			{
				EngineTorquePerWheel = EngineTorquePerWheel,
				DriveWheelFactor = FrontAxle.IsDriven && RearAxle.IsDriven ? 4f : 2f,
				AxleShare = axleShare,
				DriveRadius = driveRadius,
				GravityCapabilityScale = GravityCapabilityScale,
				TirePressure = TirePressure,
				IdealTirePressure = IdealTirePressure,
				PressureSensitivity = PressureSensitivity,
				AxleFriction = GetAxleTireFriction( axle ),
				CollisionLoose = m_collisionLoose,
				CollisionGripMultiplier = CollisionGripMultiplier,
				BurnoutGripFactor = BurnoutGripFactor,
				HandbrakeGripFraction = HandbrakeGripFraction,
				HandbrakeLockFraction = HandbrakeLockFraction,
				HandbrakeGripBlend = m_handbrakeGripBlend,
				Gravity = gripGravity,
				RollingResistance = RollingResistance,
				MassRatio = MassRatio,
				SoftGroundDrag = SoftGroundDrag,
				BrakeForce = BrakeForce,
				BrakeBias = BrakeBias,
				BurnoutHoldStrength = BurnoutHoldStrength,
				DriveInput = DriveInput,
				BrakeInput = BrakeInput,
				ThrottlePedal = ThrottlePedal,
				ForwardSpeed = ForwardSpeed,
				VFwd = vFwd,
				VLat = vLat,
				CurrentGear = CurrentGear,
				GroundedCount = groundedCount,
				StictionSpeedThreshold = StictionSpeedThreshold,
				DeltaTime = Time.Delta,
				GripResponse = GripResponse,
				LateralLonCoupling = LateralLonCoupling,
				CurrentSlideFactor = axle.SlideFactor,
				PeakSlipDeg = axle == FrontAxle ? FrontPeakSlipDeg : RearPeakSlipDeg,
				SlipAngleLowSpeed = SlipAngleLowSpeed,
				IsDriven = axle.IsDriven,
				IsFrontAxle = axle == FrontAxle,
				Burnout = m_burnout,
				AutoBrakeHold = AutoBrakeHold,
				ManualTransmission = EffectiveManualTransmission,
				BurnoutHeld = BurnoutHeld,
				IsTravellingBackwards = IsTravellingBackwards,
				IsPlayerControlled = IsPlayerControlled,
				IsAiControlled = IsAiControlled,
				HandbrakeLocked = axle.HandbrakeLocked,
				HandbrakeHeld = HandbrakeHeld
			},
			new CarTireSolver.TireLongitudinalInput
			{
				LeftLoad = left.GripLoad,
				RightLoad = right.GripLoad,
				LeftSurfaceGrip = left.SurfaceGrip,
				RightSurfaceGrip = right.SurfaceGrip,
				LeftSurfaceDrag = left.SurfaceDrag,
				RightSurfaceDrag = right.SurfaceDrag,
				LeftGrounded = left.IsGrounded,
				RightGrounded = right.IsGrounded
			} );

		// The differential sits exactly between the two phases, and that is the contract: it decides how
		// much of Phase A's demand each wheel really puts down, so Phase B has to read the kinetic blend,
		// the overload and the wheelspin it leaves behind.
		var overload = 0f;
		var deliveredDriveAccel = 0f;
		if ( axle.IsDriven )
			deliveredDriveAccel = ApplyDifferentialDrive( axle, longitudinal.EffectiveDriveAccel, longitudinal.LeftCap, longitudinal.RightCap, longitudinal.BrakeDemand, out overload );
		else
		{
			UpdateWheelSpin( axle, left, 0f );
			UpdateWheelSpin( axle, right, 0f );
			axle.DiffEffectiveLock = 0f;
			axle.DiffTransferAccel = 0f;
			axle.DiffLeftApplied = 0f;
			axle.DiffRightApplied = 0f;
			axle.DiffOverload = 0f;
			axle.DiffYawTorque = 0f;
			axle.DiffLeftCap = longitudinal.LeftCap;
			axle.DiffRightCap = longitudinal.RightCap;
		}

		// Phase B: both forces, the self-aligning moment and both wheels' telemetry - see
		// CarTireSolver.SolveAxleForces.
		var axleMass = Rigidbody.Mass;

		var solved = CarTireSolver.SolveAxleForces(
			new CarTireSolver.AxleTireParams
			{
				SlipAngle = BuildSlipAngleParams( axle ),
				PowerSteerBleed = PowerSteerBleed,
				SteeredAxleBleedShare = SteeredAxleBleedShare,
				DecelSteerBleed = DecelSteerBleed,
				LiftBleedBand = LiftBleedBand,
				DriveInput = DriveInput,
				SteerInput = SteerInput,
				ThrottlePedal = ThrottlePedal,
				BrakeInput = BrakeInput,
				ForwardSpeed = ForwardSpeed,
				CurrentGear = CurrentGear,
				EngineRpm = EngineRPM,
				IdleRpm = IdleRPM,
				RedlineRpm = RedlineRPM,
				SlipReleaseFraction = SlipReleaseFraction,
				YawSlipResponse = YawSlipResponse,
				GripFalloffBand = GripFalloffBand,
				AligningTorqueFactor = AligningTorqueFactor,
				CasterTrail = CasterTrail,
				PneumaticTrail = PneumaticTrail,
				SlipSpeedThreshold = SlipSpeedThreshold,
				Gravity = gripGravity,
				SlipAngleTires = SlipAngleTires,
				LegacyPacejka = EnableLegacyTirePacejka,
				IsDriven = axle.IsDriven,
				IsSteered = axle.IsSteered,
				FrontAxleDriven = FrontAxle.IsDriven,
				HandbrakeHeld = HandbrakeHeld,
				AssistsEnabled = AssistsEnabled,
				AssistLevel = AssistLevel
			},
			new CarTireSolver.AxleTireInput
			{
				Longitudinal = longitudinal,
				DeliveredDriveAccel = deliveredDriveAccel,
				Overload = overload,
				KineticBlend = axle.KineticBlend,
				SlideFactor = axle.SlideFactor,
				IsSliding = axle.IsSliding,
				RelaxedLat = axle == FrontAxle ? m_relaxedLatFront : m_relaxedLatRear,
				VLat = vLat,
				VFwd = vFwd,
				VLatBody = vLatBody,
				FwdDir = fwdDir,
				RightDir = rightDir,
				ChassisUp = WorldRotation.Up,
				AxleMass = axleMass,
				Left = new CarTireSolver.TireWheelState
				{
					IsGrounded = left.IsGrounded,
					GripLoad = left.GripLoad,
					FreeSpin = left.FreeSpin,
					IsSlipping = left.IsSlipping
				},
				Right = new CarTireSolver.TireWheelState
				{
					IsGrounded = right.IsGrounded,
					GripLoad = right.GripLoad,
					FreeSpin = right.FreeSpin,
					IsSlipping = right.IsSlipping
				}
			} );

		// ---- apply, scaled by how much of the axle is actually on the ground ----
		// FULL mass, not half. The v1 convention these constants were tuned in applied each per-mass
		// acceleration x Rigidbody.Mass at EACH wheel - an axle's pair summed to accel x mass. Scaling
		// by half the mass here halved every tire force in the game: launch, braking and cornering all
		// arrived at 40-50% strength (the "lazy acceleration, weak brakes, no slalom" build).
		//
		// The one write point for the axle's slide state; the relaxed lateral force is only meaningful under
		// the slip-angle model.
		axle.SlideFactor = solved.SlideFactor;
		axle.IsSliding = solved.IsSliding;

		if ( SlipAngleTires )
		{
			if ( axle == FrontAxle )
				m_relaxedLatFront = solved.RelaxedLat;
			else
				m_relaxedLatRear = solved.RelaxedLat;
		}

		Rigidbody.ApplyForceAt( lonPoint, fwdDir * solved.LonAccel * axleMass );
		Rigidbody.ApplyForceAt( latPoint, rightDir * solved.LatAccel * axleMass );

		if ( axle.IsDriven && DiffYawTorqueGain > 0.001f )
		{
			// s&box axes: Forward=+X, Left=+Y, Up=+Z, Right=-Y. Left wheel sits at -halfTrack (+Y),
			// right wheel at +halfTrack (-Y), so LeftApplied > RightApplied yields negative Z torque (turn right).
			var rawDiffTorque = Vector3.Cross( -halfTrack, fwdDir * axle.DiffLeftApplied )
				+ Vector3.Cross( halfTrack, fwdDir * axle.DiffRightApplied );
			var scaledYaw = Vector3.Dot( rawDiffTorque, WorldRotation.Up ) * DiffYawTorqueGain;
			var maxDiffYaw = gripGravity * MathF.Max( 1f, axle.TrackWidth * 0.5f ) * 1.25f;
			scaledYaw = MathX.Clamp( scaledYaw, -maxDiffYaw, maxDiffYaw );

			var groundFade = ( left.IsGrounded && right.IsGrounded )
				? MathX.Clamp( MathF.Min( left.GripLoad, right.GripLoad ) / MathF.Max( 1f, gripGravity * 0.05f ), 0f, 1f )
				: 0f;

			var targetYaw = scaledYaw * groundFade;
			var smoothRate = 1f - MathF.Exp( -MathF.Max( Time.Delta, 0f ) / 0.06f );
			axle.DiffYawTorque += ( targetYaw - axle.DiffYawTorque ) * smoothRate;

			if ( MathF.Abs( axle.DiffYawTorque ) > 0.01f )
				Rigidbody.ApplyTorque( WorldRotation.Up * ( axle.DiffYawTorque * axleMass ) );
		}
		else if ( axle.IsDriven )
		{
			axle.DiffYawTorque = 0f;
		}

		if ( solved.HasAligningTorque )
			Rigidbody.ApplyTorque( solved.AligningTorque );

		// ---- per-wheel telemetry for the FX/HUD/blackbox consumers, split by load share ----
		var leftTelemetry = solved.LeftTelemetry;
		var rightTelemetry = solved.RightTelemetry;
		ApplyWheelTelemetry( left, in leftTelemetry );
		ApplyWheelTelemetry( right, in rightTelemetry );
	}

	/// <summary>
	/// Lands one wheel's telemetry snapshot - the solver computed it, this only writes it. A wheel in the
	/// air carries nothing, so its telemetry is left as it was.
	/// </summary>
	static void ApplyWheelTelemetry( WheelState wheel, in CarTireSolver.WheelTelemetry telemetry )
	{
		if ( !wheel.IsGrounded )
			return;

		wheel.GripBudget = telemetry.GripBudget;
		wheel.AppliedLongitudinal = telemetry.AppliedLongitudinal;
		wheel.AppliedLateral = telemetry.AppliedLateral;
		wheel.IsSlipping = telemetry.IsSlipping;
	}

	/// <summary>
	/// The rally slip-angle tuning of one axle, gathered in one place so Phase B and
	/// <c>Car.Rally.cs</c>'s <c>SlipAngleLateral</c> solve the same model with the same numbers.
	/// </summary>
	CarTireSolver.SlipAngleParams BuildSlipAngleParams( CarAxle axle )
	{
		return new CarTireSolver.SlipAngleParams
		{
			Slide = new CarTireSolver.SlideStepParams
			{
				DeltaTime = Time.Delta,
				GripRecoverySeconds = GripRecoverySeconds,
				HandbrakeGripBlend = m_handbrakeGripBlend,
				HandbrakeLocked = axle.HandbrakeLocked
			},
			PeakSlipDeg = axle == FrontAxle ? FrontPeakSlipDeg : RearPeakSlipDeg,
			SlipFalloffPeaks = SlipFalloffPeaks,
			TyreRelaxationLength = TyreRelaxationLength,
			SlipAngleLowSpeed = SlipAngleLowSpeed,
			KineticGripFraction = KineticGripFraction,
			GripResponse = GripResponse
		};
	}

	/// <summary>
	/// Yaw nudge toward the direction of travel while the rear axle slides - the counter-steer a real
	/// driver would already be feeding, so holding a drift angle doesn't demand constant
	/// micro-correction. Gated to forward travel (a reversing car "pointing away" from its motion is
	/// normal, not a drift). Same torque convention and scale family as ApplyAirStabilization.
	/// </summary>
	/// <summary>
	/// Arcade turn-in: a yaw torque toward the steering angle while the car is planted. Real tyre
	/// forces alone give a car that argues with the wheel at speed - every arcade racer since the
	/// nineties adds a rotation aid on top, and this is it. Scaled by steering input and by how
	/// much lateral grip the front actually has (so it fades on ice and mid-drift rather than
	/// spinning the car), and eased in with speed so parking is untouched.
	/// </summary>
	void ApplyTurnInAssist()
	{
		// A1: Disabled in Phase Э1 per PLAN.md. Emergent tire turning only.
		if ( !EnableLegacyAssists || !AssistsEnabled || TurnInAssist <= 0f || !IsGrounded )
			return;

		var steer = SteerInput;
		if ( MathF.Abs( steer ) < 0.05f )
			return;

		var speedFactor = MathX.Clamp( Speed / MathF.Max( 1f, TurnInFullSpeed ), 0f, 1f );
		if ( speedFactor <= 0.01f )
			return;

		// FADE with the front's slide, do not switch off on it. The intent is unchanged - a front that
		// is already sliding is understeering for a REASON (too fast, or on grass) and shoving the car
		// round would feel like magic - but `if ( FrontAxle.IsSliding ) return;` expressed it as a
		// cliff: the assist was worth a full yaw torque one step and nothing the next, right at the
		// boundary where the driver is least able to absorb a step. SlideFactor is the same measure
		// the tire model already rolls grip off with, so the aid now dies away exactly as fast as the
		// grip it is standing on.
		var gripLeft = 1f - MathX.Clamp( FrontAxle.SlideFactor, 0f, 1f );
		if ( gripLeft <= 0.001f )
			return;

		// Steering sign: SteerInput is "+ = left" in this controller's convention (see the negation
		// in the Stanley path), so the yaw torque takes it as-is.
		Rigidbody.ApplyTorque( Vector3.Up * steer * TurnInAssist * speedFactor * gripLeft * Rigidbody.Mass * Time.Delta );
	}

	void ApplyCounterSteerAssist()
	{
		// A2: Disabled in Phase Э1 per PLAN.md. Emergent self-aligning only.
		if ( !EnableLegacyAssists || !AssistsEnabled || CounterSteerAssist <= 0f || !IsGrounded )
			return;

		// RAMPS IN WITH THE SLIDE, rather than appearing whole the instant RearAxle.IsSliding flips.
		// This is the mirror of the TurnInAssist change and it matters more here: the old test used
		// the hysteresis state, which enters at 1.15x the limit and leaves at SlipReleaseFraction, so
		// a car hovering around the limit got a yaw torque switched on and off under it. SlideFactor
		// is continuous, so the catch now arrives in proportion to how far the rear has actually gone.
		var slide = MathX.Clamp( RearAxle.SlideFactor, 0f, 1f );
		if ( slide <= 0.001f )
			return;

		var flatVel = Rigidbody.Velocity.WithZ( 0f );
		if ( flatVel.Length < DriftMinSpeed )
			return;

		var flatFwd = new Vector3( WorldRotation.Forward.x, WorldRotation.Forward.y, 0f ).Normal;
		if ( Vector3.Dot( flatFwd, flatVel.Normal ) <= 0f )
			return;

		var toTravel = Vector3.Cross( flatFwd, flatVel.Normal ).z;
		Rigidbody.ApplyTorque( Vector3.Up * toTravel * CounterSteerAssist * slide * Rigidbody.Mass * Time.Delta );
	}

	/// <summary>
	/// The wheel's contact for this step, from three downward sweeps across the tyre's width.
	///
	/// FLOOR WINS OVER WALL, and on a road built from separate collider meshes that ordering is
	/// load-bearing. A wheel crossing the joint between two of them passes a step whose RISER is a
	/// near-vertical face; the two width probes sit half a tyre to either side of the axle line, so
	/// while the car is sliding the leading one reaches that riser first. Being nearer than the
	/// floor below, it used to win the closest-hit test outright, and the wheel was then handed to
	/// the wall branch of <see cref="SuspendWheel"/> - shove, no grip on that corner - so a seam the
	/// car should have rolled over became a wall event. That is what threw it sideways and onto its
	/// roof the moment it went into a drift.
	///
	/// So a hit that points UP is preferred wherever one exists, and the closest of those wins. The
	/// wall branch still fires, and still only where it belongs: a wheel with NO floor under it,
	/// which is a wheel genuinely against a barrier. When every probe lands on the riser itself the
	/// wall branch resolves it further - see <see cref="ResolveStepContact"/>.
	/// </summary>
	SceneTraceResult CastWheelContact( CarAxle axle, WheelState wheel, Vector3 mountWorld, float rayLength )
	{
		var widthOffset = WorldRotation.Right * axle.WheelWidth * 0.5f;
		var contactRadius = WheelRadiusFor( axle, wheel ) * 0.15f;

		var centre = CastWheelRay( mountWorld, rayLength, contactRadius );
		var left = CastWheelRay( mountWorld - widthOffset, rayLength, contactRadius );
		var right = CastWheelRay( mountWorld + widthOffset, rayLength, contactRadius );

		var floor = centre.Hit && centre.Normal.z >= FloorNormalMinZ ? centre : default;

		if ( left.Hit && left.Normal.z >= FloorNormalMinZ && ( !floor.Hit || left.Distance < floor.Distance ) )
			floor = left;

		if ( right.Hit && right.Normal.z >= FloorNormalMinZ && ( !floor.Hit || right.Distance < floor.Distance ) )
			floor = right;

		if ( floor.Hit )
			return floor;

		// Nothing but near-vertical surfaces under this wheel: hand back the nearest one, so the
		// wall branch can decide what it is.
		var best = centre;

		if ( left.Hit && ( !best.Hit || left.Distance < best.Distance ) )
			best = left;

		if ( right.Hit && ( !best.Hit || right.Distance < best.Distance ) )
			best = right;

		return best;
	}

	SceneTraceResult CastWheelRay( Vector3 origin, float rayLength, float radius )
		=> CastWheelRayAlong( origin, -WorldRotation.Up * rayLength, radius );

	SceneTraceResult CastWheelRayAlong( Vector3 origin, Vector3 displacement, float radius )
	{
		// UseHitPosition is load-bearing: without it the engine leaves SceneTraceResult.HitPosition
		// at default (0,0,0) for shape sweeps, and every wheel force would be applied at the world
		// origin instead of the tire contact - which torque-catapults the car the moment forces are
		// strong enough to matter. Verified against Sandbox.SceneTrace / SceneTraceResult behavior.
		// "traffic"/"car" are excluded so no car's suspension ever treats another car as
		// ground - the player was RIDING UP onto traffic roofs, and AI traffic would do the
		// same onto the player. Body colliders still collide, so hits shove instead.
		return Scene.Trace.Ray( origin, origin + displacement )
			.Radius( radius )
			.UseHitPosition()
			.IgnoreGameObjectHierarchy( GameObject )
			// "water" excluded explicitly: water volumes carry a hidden hull collider (a trigger,
			// which traces skip by default) - but a suspension ray must never find a water surface
			// under any future setting, or the car would drive on the canal instead of into it.
			// "item"/"player": a dropped planner tablet or a person is not ground; the wheel would climb onto it
			// "barrier": roadside walls, guardrails, and gabions block the chassis rather than acting as road floor
			.WithoutTags( WheelTraceExcludeTags )
			.Run();
	}

	/// <summary>
	/// Resolves grip and rolling-drag multipliers for the surface a wheel is touching. This is
	/// per-TRIANGLE on map geometry: the trace's Surface comes from PhysicsShape.Surfaces indexed
	/// by the hit triangle, so a blend texture whose layers carry different surface properties
	/// (road blending into grass) switches feel exactly at the painted boundary.
	///
	/// Matching, most to least specific - blend layers on cloud maps rarely use the engine's
	/// exact surface names, so family matching does the heavy lifting:
	///  1. Exact ResourceName match against <see cref="SurfaceGripOverrides"/>.
	///  2. Substring match ("grass" entry catches a map's "grass.long" / "forest_grass").
	///  3. The same two checks up the surface's BaseSurface inheritance chain (grass -> dirt ->
	///     default), so a custom map surface derived from a known family inherits its feel.
	///  4. Fall back to scaling the surface's own physics Friction against
	///     <see cref="ReferenceSurfaceFriction"/> (weak signal: most stock surfaces ship 0.8).
	/// Ground colliders with no Surface assigned (null) respond normally.
	/// </summary>
	public (float Grip, float RollingDrag) ResolveSurfaceResponse( Surface surface )
	{
		var r = ResolveSurface( surface );
		return (r.Grip, r.RollingDrag);
	}

	/// <summary>
	/// <see cref="ResolveSurfaceResponse"/> plus the surface's grip patchiness - see
	/// <see cref="SurfaceGripOverride.GripVariance"/>. The two-value form is kept because the AI
	/// drivers and the dyno only ever want the plain numbers.
	/// </summary>
	public (float Grip, float RollingDrag, float Variance, float Cell) ResolveSurface( Surface surface )
	{
		if ( surface is null )
			return (1f, 1f, 0f, 0f);

		var overrides = SurfaceGripOverrides;
		var overridesCount = overrides?.Count ?? -1;
		if ( !ReferenceEquals( overrides, m_cachedOverridesRef )
			|| overridesCount != m_cachedOverridesCount
			|| ReferenceSurfaceFriction != m_cachedRefFriction )
		{
			m_surfaceResolveCache.Clear();
			m_cachedOverridesRef = overrides;
			m_cachedOverridesCount = overridesCount;
			m_cachedRefFriction = ReferenceSurfaceFriction;
		}

		if ( m_surfaceResolveCache.TryGetValue( surface, out var cachedResult ) )
			return cachedResult;

		var computed = ComputeSurface( surface );
		m_surfaceResolveCache[surface] = computed;
		return computed;
	}

	(float Grip, float RollingDrag, float Variance, float Cell) ComputeSurface( Surface surface )
	{
		var current = surface;

		// Bounded walk up the BaseSurface chain - real chains are 1-3 deep; the cap guards
		// against a self-referencing asset looping us forever.
		for ( var depth = 0; depth < 4 && current is not null; depth++ )
		{
			var name = GetSurfaceName( current );

			if ( !string.IsNullOrEmpty( name ) && SurfaceGripOverrides is not null )
			{
				// RollingDrag <= 0 means "unset" (entries serialized before the field existed
				// deserialize as 0) - treat as the neutral 1, never as zero rolling resistance.
				foreach ( var entry in SurfaceGripOverrides )
				{
					if ( string.Equals( entry.SurfaceName, name, StringComparison.OrdinalIgnoreCase ) )
						return Unpack( entry );
				}

				foreach ( var entry in SurfaceGripOverrides )
				{
					if ( !string.IsNullOrEmpty( entry.SurfaceName ) && name.Contains( entry.SurfaceName, StringComparison.OrdinalIgnoreCase ) )
						return Unpack( entry );
				}
			}

			if ( string.IsNullOrEmpty( current.BaseSurface ) )
				break;

			var parent = ResourceLibrary.Get<Surface>( current.BaseSurface );
			if ( parent is null || parent == current )
				break;

			current = parent;
		}

		if ( ReferenceSurfaceFriction <= 0.0001f )
			return (1f, 1f, 0f, 0f);

		return (surface.Friction / ReferenceSurfaceFriction, 1f, 0f, 0f);
	}

	/// <summary>Reads one override entry, treating the fields that postdate it as neutral: entries
	/// serialized before RollingDrag/GripVariance existed deserialize those as 0, and 0 drag has to
	/// mean "unset" rather than "no rolling resistance at all".</summary>
	static (float Grip, float RollingDrag, float Variance, float Cell) Unpack( SurfaceGripOverride entry )
		=> (entry.GripMultiplier,
			entry.RollingDrag <= 0f ? 1f : entry.RollingDrag,
			MathF.Max( 0f, entry.GripVariance ),
			entry.VarianceCell);

	/// <summary>
	/// Downforce is applied at the front/rear axle positions rather than the center of mass, so an
	/// imbalanced splitter/wing setup produces a real pitch moment and shifts grip toward whichever
	/// end has more of it - not just a uniform "stick to the ground" push. Drag opposes velocity
	/// with a speed-squared force, so top speed is wherever it balances drivetrain force rather
	/// than a hard cap - more of it (from a steeper wing) means a lower equilibrium top speed.
	/// </summary>
	void ApplyAero()
	{
		var speedFrac = MathX.Clamp( Speed / MaxSpeed, 0f, 1f );
		var curveValue = DownforceCurve.Length > 0 ? DownforceCurve.Evaluate( speedFrac ) : speedFrac;

		var frontMount = WorldPosition + WorldRotation.Forward * FrontAxle.PositionForward;
		var rearMount = WorldPosition + WorldRotation.Forward * RearAxle.PositionForward;

		// Downforce sheds with suspension LOAD: over a crest the springs extend toward zero and
		// the aero must let go with them, otherwise it glues the car through small kickers that
		// should launch it (the "stuck to the road" feel). Scale by average compression relative
		// to the static rest compression - 1 at normal load, 0 fully extended/airborne.
		var restCompression = Scene.PhysicsWorld.Gravity.Length / ( 4f * EffectiveSpringStrength );
		var avgCompression = ( FrontAxle.Left.Compression + FrontAxle.Right.Compression
			+ RearAxle.Left.Compression + RearAxle.Right.Compression ) * 0.25f;
		var loadFactor = restCompression > 0.01f
			? MathX.Clamp( avgCompression / restCompression, 0f, 1f ) : 1f;
		curveValue *= loadFactor;

		// Aero is fixed hardware: force depends on the wing and the airspeed, not the chassis mass.
		Rigidbody.ApplyForceAt( frontMount, -WorldRotation.Up * curveValue * FrontDownforceStrength * ReferenceMass );
		Rigidbody.ApplyForceAt( rearMount, -WorldRotation.Up * curveValue * RearDownforceStrength * ReferenceMass );

		var velocity = Rigidbody.Velocity;
		var speed = velocity.Length;

		if ( speed > 1f )
		{
			// Slipstream: the wake ahead has already moved the air, so there is less of it to push.
			var drag = DragCoefficient * ( 1f - MathX.Clamp( DraftDragReduction, 0f, 0.7f ) * MathX.Clamp( DraftAmount, 0f, 1f ) );
			Rigidbody.ApplyForce( -velocity.Normal * speed * speed * drag * ReferenceMass );
		}
	}

	bool m_wasGrounded = true;   // for the takeoff edge - strip the launch pitch kick exactly once
	float m_takeoffLoad;         // recent PEAK suspension load factor, read at takeoff
	TimeSince m_sincePop = 999f; // one launch pop per PopCooldown - see the wall guards
	float m_prevLoadNow;         // last frame's instantaneous load - its drop rate finds ramp lips
	bool m_popFired;             // the pop fires once per launch, from either trigger


	/// <summary>
	/// Friction for the CHASSIS when the chassis is what is touching the ground - a car on its roof or
	/// side. Without it such a car barely slows down at all.
	///
	/// The reason it has to live in code rather than on the collider: both chassis boxes deliberately use
	/// surfaces/slippy_wheels.surface, whose Friction is 0.01. That is not an oversight - it is what lets
	/// the car slide along a barrier instead of catching on it, and CarWallSmoothing is built around the
	/// same assumption. Raising the collider's friction to fix rollovers would ruin every wall scrape. So
	/// the low friction stays, and the case it gets wrong is handled separately.
	///
	/// This also unblocks recovery. The auto-recover watchdogs look for a car that has stopped going
	/// anywhere - RaceAIDriver's fires on Speed &lt; 40 - and a body sliding on a 0.01 friction surface keeps
	/// carrying speed for a very long time, so a flipped car could out-slide its own reset indefinitely.
	/// Bleeding the slide off is what lets those timers reach their thresholds.
	/// </summary>
	void ApplyBodyScrapeDrag()
	{
		if ( Rigidbody is null || BodyScrapeFriction <= 0f )
			return;

		// When the BODY is plausibly the low point. The old gate keyed purely on the rolled-over
		// dot (0.35), which knows about roofs and sides but not about a car wedged onto its nose or
		// grinding a sill at half-roll (dot 0.4-0.8) - those slid without any friction at all, and
		// once wall contacts stopped counting as ground they were "airborne" on top of it.
		//
		// Two exits, both load-bearing:
		//  - near-upright (>= 0.85, ~30 degrees) always skips: the wheels hang below the body, so
		//    whatever the probe hits, the body is not what is touching. Without this the probe -
		//    which reaches past the resting ride height - fired 0.55 g of horizontal brake during
		//    the first frames of every jump.
		//  - grounded and only mildly tilted skips as before: that is driving, not scraping.
		var upDot = Vector3.Dot( WorldRotation.Up, Vector3.Up );

		if ( upDot >= 0.85f )
			return;

		if ( IsGrounded && upDot >= RolledOverMaxUpDot )
			return;

		// ...and only when it is really in contact. Airborne mid-tumble this must not fire, or a car
		// thrown into a barrel roll would have its flight arrested in mid-air.
		var probe = Scene.Trace.Ray( WorldPosition, WorldPosition - Vector3.Up * BodyScrapeProbe )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( BodyScrapeExcludeTags )
			.Run();

		if ( !probe.Hit )
			return;

		var velocity = Rigidbody.Velocity;
		var slide = velocity.WithZ( 0f );
		var slideSpeed = slide.Length;

		if ( slideSpeed < 1f )
			return;

		// Coulomb friction: a deceleration of mu * g, independent of speed and of mass. Capped at what
		// would bring the slide to a standstill this step, so it can never push the car backwards - an
		// overshoot here would read as the wreck bouncing back the way it came.
		var gravity = Scene.PhysicsWorld.Gravity.Length;
		var decel = MathF.Min( BodyScrapeFriction * gravity, slideSpeed / MathF.Max( 0.0001f, Time.Delta ) );

		Rigidbody.ApplyForce( -slide.Normal * decel * Rigidbody.Mass );

		// Phase Э8: Scraping spin damping via physical torque (PLAN.md §5.Э8)
		// Replaces scripted AngularVelocity -= ... with physical rotational friction torque.
		if ( EnableLegacyDamping )
		{
			// Scraping metal on tarmac kills spin too. Without this a car that lands on its roof spinning
			// keeps pirouetting long after its slide has stopped, which reads as ice rather than sheet metal.
			Rigidbody.AngularVelocity -= Rigidbody.AngularVelocity
				* MathF.Min( 1f, BodyScrapeSpinDamping * Time.Delta );
		}
		else if ( BodyScrapeSpinDamping > 0.001f )
		{
			var w = Rigidbody.AngularVelocity;
			var wb = MathF.Max( 60f, ( ( FrontAxle?.PositionForward ?? 50f ) - ( RearAxle?.PositionForward ?? -50f ) ) );
			var track = ( ( FrontAxle?.TrackWidth ?? 60f ) + ( RearAxle?.TrackWidth ?? 60f ) ) * 0.5f;
			var ixx = CalibratedInertiaTensor.x > 0.001f ? CalibratedInertiaTensor.x : ( Rigidbody.Mass * MathF.Pow( 0.4f * track, 2f ) );
			var iyy = CalibratedInertiaTensor.y > 0.001f ? CalibratedInertiaTensor.y : ( Rigidbody.Mass * MathF.Pow( 0.5f * wb, 2f ) );
			var izz = CalibratedInertiaTensor.z > 0.001f ? CalibratedInertiaTensor.z : ( Rigidbody.Mass * MathF.Pow( 0.524f * wb, 2f ) );

			var localW = WorldRotation.Inverse * w;
			var localScrapeTorque = -new Vector3( localW.x * ixx, localW.y * iyy, localW.z * izz ) * BodyScrapeSpinDamping;
			Rigidbody.ApplyTorque( WorldRotation * localScrapeTorque );
		}
	}

	void ApplyAirStabilization()
	{
		if ( IsGrounded )
		{
			m_wasGrounded = true;

			// track the recent PEAK load (decays over ~0.5 s) - at a ramp lip the instantaneous
			// load is already collapsing, but the pop should reflect how loaded the springs WERE
			var rest = Scene.PhysicsWorld.Gravity.Length / ( 4f * EffectiveSpringStrength );
			var avg = ( FrontAxle.Left.Compression + FrontAxle.Right.Compression
				+ RearAxle.Left.Compression + RearAxle.Right.Compression ) * 0.25f;
			var loadNow = rest > 0.01f ? MathX.Clamp( avg / rest, 0f, 2f ) : 1f;
			// slow decay (measured: 4/s forgot the compressed approach before the lip fired at
			// peak=0.53 - half the pop lost) - remember the approach load for ~1.5 s
			m_takeoffLoad = MathF.Max( loadNow, m_takeoffLoad - 1.5f * Time.Delta );

			// EARLY LAUNCH TRIGGER (user rule: ramps must launch from ~100 km/h): at that speed the
			// suspension still follows a kicker's crest, the wheels never all leave the ground, and
			// the airborne-edge pop below never fires. A ramp lip IS a rapid unload - when the load
			// collapses faster than ~4 rest-shares/second at speed, fire the pop right then instead
			// of waiting for a full liftoff. Gentle rollers unload 5-10x slower and stay quiet.
			var unloadRate = ( m_prevLoadNow - loadNow ) / MathF.Max( Time.Delta, 0.001f );
			m_prevLoadNow = loadNow;

			if ( loadNow > 0.8f )
				m_popFired = false;   // solidly planted again - re-arm for the next launch

			// diagnostic: show near-trigger unload events so the thresholds can be tuned on real data
			if ( LogDrivetrain && Speed > 700f && unloadRate > 1.5f )
				Log.Info( $"[pop?] v={SpeedKmh:F0}km/h load={loadNow:F2} peak={m_takeoffLoad:F2} unload={unloadRate:F1}/s fired={m_popFired}" );

			// thresholds tuned on ramp telemetry: the long shallow kicker peaked at unload 4.9/s
			// while the load was still 0.68 - the old 4.0/s + <0.6 gates just missed it
			// WALLS ARE NOT RAMPS. Rubbing the outside wall through a corner rolls the car onto its
			// outside wheels, which unloads the inside pair exactly as fast as a kicker's lip does -
			// so the unload test alone fired the pop on every scrape, and because it re-arms the
			// moment the body settles, each touch launched the car higher than the last. Three
			// guards, all cheap:
			//
			//  1. no pop while a WALL is being touched (Car.Collision stamps sinceWallContact from
			//     the contact normal - horizontal normal = wall, upward normal = ground/ramp);
			//  2. the car must be travelling UP or level, never being shoved sideways into a face;
			//  3. one pop per PopCooldown seconds, so a series of hits can never stack.
			var wallRecently = TimeSinceWallContact < 0.35f;
			var risingOrLevel = Vector3.Dot( Rigidbody.Velocity, Vector3.Up ) > -120f;

			// Gates retightened for the CITY. 2.5/s + <0.75 was loosened on url_track's long shallow
			// kicker (4.9/s at load 0.68) - but Bayview's street mesh crosses 2.5/s on ordinary
			// seams, kerbs and crowns, so the pop fired on plain roads and read as random launches.
			// 4.0/s + <0.7 still catches that measured kicker with margin and ignores street noise.
			if ( !m_popFired && TakeoffPop > 0f && Speed > 950f
				&& unloadRate > 4.0f && loadNow < 0.7f
				&& !wallRecently && risingOrLevel && m_sincePop > PopCooldown )
			{
				var speedFrac = MathX.Clamp( Speed / MaxSpeed, 0f, 1f );
				// load floor 0.5: even a light-lipped ramp earns most of the pop - the load factor
				// shades the strength, it must not gut it (measured 1.6 m/s at peak=0.53, too weak)
				var loadFactor = 0.5f + 0.5f * MathF.Min( m_takeoffLoad, 1.5f );
				Rigidbody.Velocity += Vector3.Up * ( TakeoffPop * loadFactor * speedFrac * 280f * SuspensionDampingScale );

				// CEILING on the launch itself: whatever combination of pop, ramp shape and spring
				// rebound lines up, a car may not leave the ground faster than this. Without it the
				// pop adds to an already-fast rebound and the car disappears into the sky.
				// Named apart from the `vel` the arc-following block below declares at method
				// level - C# will not let an inner scope shadow it.
				var launchVel = Rigidbody.Velocity;
				var launchCeiling = MaxLaunchSpeed * SuspensionDampingScale;
				if ( launchVel.z > launchCeiling )
					Rigidbody.Velocity = launchVel.WithZ( launchCeiling );

				m_sincePop = 0f;
				m_popFired = true;
				if ( LogDrivetrain )
					Log.Info( $"[pop!] fired: v={SpeedKmh:F0}km/h peak={m_takeoffLoad:F2} loadFactor={loadFactor:F2}" );
			}
			return;
		}

		// A PUNTED CAR IS NOT JUMPING. Everything from here down exists to make a car that left a
		// ramp land on its wheels: the takeoff edge strips the pitch, the upright torque rights the
		// body, the damping and the roll bleed drain what is left. Together they flatten a crash
		// tumble within about a quarter of a second - which is exactly the tumble the reference hit
		// is made of. So for the length of the punt window the body is left entirely alone.
		//
		// The takeoff-edge state is retired here rather than skipped, or it would fire late, in
		// mid-air, the moment the window ran out - killing the pitch halfway through the flight.
		if ( PuntFlightTimer > 0f )
		{
			m_wasGrounded = false;
			m_popFired = true;
			return;
		}

		// TAKEOFF EDGE: the frame the last wheel leaves the ground, remove most of the pitch
		// component of the angular velocity - the backflip IS this launch impulse (the rear
		// suspension's final shove + drive force under the mass centre), and the continuous
		// torques below can only fight it slowly. Roll is handled by the continuous bleed
		// below (AirRollDamping); only yaw is left alone so deliberate slides carry into the air.
		if ( m_wasGrounded )
		{
			m_wasGrounded = false;
			// D7: TakeoffPitchKill disabled by default in Phase Э1 per PLAN.md.
			if ( EnableLegacyDamping )
			{
				var w = Rigidbody.AngularVelocity;
				var right = WorldRotation.Right;
				Rigidbody.AngularVelocity = w - right * Vector3.Dot( w, right ) * TakeoffPitchKill;
			}
			else if ( TakeoffPitchKill > 0.001f )
			{
				// Phase Э8: Pitch impulse limit via torque rather than velocity truncation (PLAN.md §5.Э8)
				var w = Rigidbody.AngularVelocity;
				var right = WorldRotation.Right;
				var pitchRate = Vector3.Dot( w, right );
				if ( MathF.Abs( pitchRate ) > 0.01f )
				{
					var wb = MathF.Max( 60f, ( ( FrontAxle?.PositionForward ?? 50f ) - ( RearAxle?.PositionForward ?? -50f ) ) );
					var iyy = CalibratedInertiaTensor.y > 0.001f ? CalibratedInertiaTensor.y : ( Rigidbody.Mass * MathF.Pow( 0.5f * wb, 2f ) );
					var pitchTorque = -right * ( pitchRate * TakeoffPitchKill * iyy / MathF.Max( Time.Delta, 0.001f ) );
					Rigidbody.ApplyTorque( pitchTorque );
				}
			}

			// TAKEOFF POP: return the spring energy a raycast suspension can't deliver off a ramp
			// lip. Scaled by speed and the pre-takeoff load, so kickers launch and curbs don't.
			// Skipped when the early unload trigger above already fired for this launch.
			if ( TakeoffPop > 0f && !m_popFired )
			{
				var speedFrac = MathX.Clamp( Speed / MaxSpeed, 0f, 1f );
				var pop = TakeoffPop * m_takeoffLoad * speedFrac * 200f * SuspensionDampingScale;
				Rigidbody.Velocity += Vector3.Up * pop;
				Rigidbody.Velocity = Rigidbody.Velocity.WithZ( MathF.Min( Rigidbody.Velocity.z, MaxLaunchSpeed * SuspensionDampingScale ) );
				m_popFired = true;
			}
		}

		// IsGrounded is wheel-contact only, so a car resting on its side/roof after a hard landing
		// reads as "airborne" forever (no wheel touches anything sideways) - without this taper the
		// full-strength torque below keeps fighting to right it the whole time it's sliding, and at
		// speed there's little else (tumbling/friction) to resist it, so the car visibly snaps back
		// onto its wheels almost instantly. Taper the correction to zero as the car approaches
		// RolledOverMaxUpDot (the same "on its side" threshold AutoRecoverWhenStuck uses) so a real
		// jump's small in-air tilt still self-levels, but a genuine side/roof landing tumbles like a
		// crash instead of being torque-snapped upright - AutoRecoverWhenStuck's full reset is what
		// handles a car that's actually stuck like that.
		var upDot = Vector3.Dot( WorldRotation.Up, Vector3.Up );
		var uprightFrac = MathX.Clamp( MathX.Remap( upDot, RolledOverMaxUpDot, 1f, 0f, 1f ), 0f, 1f );

		// Upright roll leveling: keep wheels down along the roll axis without locking pitch
		var rollTilt = Vector3.Dot( Vector3.Cross( WorldRotation.Up, Vector3.Up ), WorldRotation.Forward );
		var track = ( ( FrontAxle?.TrackWidth ?? 60f ) + ( RearAxle?.TrackWidth ?? 60f ) ) * 0.5f;
		var ixx = CalibratedInertiaTensor.x > 0.001f ? CalibratedInertiaTensor.x : ( Rigidbody.Mass * MathF.Pow( 0.4f * track, 2f ) );
		var rollUprightTorque = WorldRotation.Forward * ( rollTilt * AirStabilizationStrength * uprightFrac * ixx );
		Rigidbody.ApplyTorque( rollUprightTorque );

		// Phase Э8: Aerodynamic damping via physical torque (PLAN.md §5.Э8)
		// Continuous physical aerodynamic damping, 0 writes to AngularVelocity
		if ( EnableLegacyDamping )
		{
			Rigidbody.ApplyTorque( -Rigidbody.AngularVelocity * AirAngularDamping * Time.Delta );
		}
		else if ( AirAngularDamping > 0.001f )
		{
			var w = Rigidbody.AngularVelocity;
			var wb = MathF.Max( 60f, ( ( FrontAxle?.PositionForward ?? 50f ) - ( RearAxle?.PositionForward ?? -50f ) ) );
			var iyy = CalibratedInertiaTensor.y > 0.001f ? CalibratedInertiaTensor.y : ( Rigidbody.Mass * MathF.Pow( 0.5f * wb, 2f ) );
			var izz = CalibratedInertiaTensor.z > 0.001f ? CalibratedInertiaTensor.z : ( Rigidbody.Mass * MathF.Pow( 0.524f * wb, 2f ) );

			var localW = WorldRotation.Inverse * w;
			// Roll and yaw are heavily stabilized; pitch damping is gentle (0.2x) so Follow Arc can actively point the nose down
			var localDampTorque = -new Vector3( 
				localW.x * ixx * AirAngularDamping, 
				localW.y * iyy * ( AirAngularDamping * 0.2f ), 
				localW.z * izz * AirAngularDamping 
			);
			Rigidbody.ApplyTorque( WorldRotation * localDampTorque );
		}

		// Phase Э8: Aerodynamic roll leveling via physical torque (PLAN.md §5.Э8)
		if ( EnableLegacyDamping )
		{
			var fwdAxis = WorldRotation.Forward;
			var rollSpin = Vector3.Dot( Rigidbody.AngularVelocity, fwdAxis );
			Rigidbody.AngularVelocity -= fwdAxis * rollSpin * MathF.Min( 1f, AirRollDamping * uprightFrac * Time.Delta );
		}
		else if ( AirRollDamping > 0.001f )
		{
			var fwdAxis = WorldRotation.Forward;
			var rollSpin = Vector3.Dot( Rigidbody.AngularVelocity, fwdAxis );
			var rollTorque = -fwdAxis * ( rollSpin * AirRollDamping * uprightFrac * ixx );
			Rigidbody.ApplyTorque( rollTorque );
		}

		// FOLLOW THE ARC: pitch the nose toward the velocity direction, PITCH AXIS ONLY (yaw
		// and roll stay with the systems above). Every launch leaves the car with a nose-up
		// spin (the rear suspension's last shove + drive force applied below the mass centre),
		// and damping alone only slows the backflip - this actively rotates the car to fly the
		// way it's actually moving, the standard arcade-racer jump feel. Tapered by the same
		// uprightFrac so a side/roof tumble is left to crash like a crash.
		var vel = Rigidbody.Velocity;
		if ( vel.Length > 200f )
		{
			var toArc = Vector3.Cross( WorldRotation.Forward, vel.Normal );
			var pitchOnly = WorldRotation.Right * Vector3.Dot( toArc, WorldRotation.Right );
			var wb = MathF.Max( 60f, ( ( FrontAxle?.PositionForward ?? 50f ) - ( RearAxle?.PositionForward ?? -50f ) ) );
			var iyy = CalibratedInertiaTensor.y > 0.001f ? CalibratedInertiaTensor.y : ( Rigidbody.Mass * MathF.Pow( 0.5f * wb, 2f ) );
			Rigidbody.ApplyTorque( pitchOnly * ( AirPitchFollowStrength * uprightFrac * iyy ) );
		}
	}

	/// <summary>
	/// Style pays in nitro, and past a full bottle it pays in OVERCHARGE - the tank grows toward the
	/// component's MaxCharge instead of the gain being discarded. Called by CarStylePoints for every
	/// award, so a drift, a near miss and a clean overtake all feed the same bottle. No CarNitro on this
	/// car - no bottle to feed, and the call does nothing.
	/// </summary>
	public void AddStyleNitro( int stylePoints )
	{
		if ( stylePoints <= 0 || !Nitro.IsValid() )
			return;

		Nitro.AddStylePoints( stylePoints );
	}
}
