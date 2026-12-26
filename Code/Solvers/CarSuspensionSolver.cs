using System;
using Sandbox;

/// <summary>
/// The pure suspension solver: one wheel's spring / damper / bump-stop / contact arithmetic, the
/// anti-roll bar's couple and the wall shove. No <see cref="Car"/>, no wheel objects, no scene query,
/// no <c>Time.Delta</c> - everything it reads arrives in a value struct and everything it produces
/// leaves in one, so a four-wheel step allocates nothing and the maths can be reasoned about (and
/// tested) away from the component.
///
/// WHAT LIVES WHERE: tracing the wheel, naming the surface it hit, feeding the result to the rigidbody
/// and writing the wheel state back belong to <c>Car.Physics.cs</c> - <c>SuspendWheel</c> and
/// <c>ProcessAxle</c> are the adapters. This class never touches the world.
///
/// BITWISE BASELINE FIDELITY: this is a pure extraction of that code. The constants, the order of the
/// floating-point operations and the branch structure are the ones the car shipped with - the
/// mid-step compression prediction, the collocated damping axis, the release-band hysteresis, the
/// landing caps and the clamping order are all preserved. Reordering any of them is a behavior
/// change, not a cleanup.
/// </summary>
internal static class CarSuspensionSolver
{
	/// <summary>
	/// World-space cell size of the soft-ground bump field, in units. The field is the same value
	/// noise <see cref="SurfacePatchNoise"/> builds for the grip patches, sampled at this cell size.
	/// </summary>
	private const float BumpNoiseCell = 26f;

	/// <summary>
	/// Extension speed (units/s) at which the stop's rebound multiplier has fully reached
	/// <c>MathX.Clamp( BumpStopRebound, 0f, 1f )</c>. Below that speed the multiplier is blended from
	/// 1 down to it, which is the release hysteresis: it scales the stop's force, it does not switch
	/// the stop off.
	/// </summary>
	private const float BumpStopReleaseBand = 20f;

	/// <summary>
	/// Suspension tuning one wheel solve needs, in per-mass (acceleration) units: the gravity-scaled
	/// spring, damper and stop rates, the damping and travel scales and the caps.
	/// Built once per wheel per tick by <see cref="Car"/>.
	/// </summary>
	internal readonly struct GroundedWheelParams
	{
		/// <summary>Full travel in units. A wheel at <c>Compression == SpringLength</c> is all the way onto the stop.</summary>
		public float SpringLength { get; init; }

		/// <summary>Spring rate per unit of compression, already scaled by the car's suspension gravity scale.</summary>
		public float SpringStrength { get; init; }

		/// <summary>Damper rate, already scaled by the car's suspension damping scale.</summary>
		public float SpringDamper { get; init; }

		/// <summary>Multiplier on the damper while the wheel is being compressed.</summary>
		public float DamperBumpScale { get; init; }

		/// <summary>Multiplier on the damper while the wheel is extending.</summary>
		public float DamperReboundScale { get; init; }

		/// <summary>Share of the travel, measured from the bottom, over which the progressive stop ramps in; clamped to 0.02..0.9 at use.</summary>
		public float BumpStopZone { get; init; }

		/// <summary>
		/// Coefficient of the stop's added acceleration at full travel, already gravity-scaled and
		/// quadratic in how deep into the zone the wheel is - not a stiffness per unit of travel. The
		/// solve keeps no energy or state for the stop between steps; it is a force term.
		/// </summary>
		public float BumpStopStrength { get; init; }

		/// <summary>
		/// Share of the stop's force the stop still carries while the wheel extends: 1 hands back
		/// everything a pure spring would, 0 keeps it all. Clamped to 0..1 at use, blended in by the
		/// extension speed against <see cref="BumpStopReleaseBand"/>.
		/// </summary>
		public float BumpStopRebound { get; init; }

		/// <summary>Absolute cap on the total spring output (spring + damper + stop), as a multiple of the quarter-g static share (<c>gravity * 0.25</c>).</summary>
		public float MaxLandingForceFactor { get; init; }

		/// <summary>Cap on the grip load as a multiple of the quarter-g static share.</summary>
		public float MaxGripLoadFactor { get; init; }

		/// <summary>
		/// Exponent the grip load is reshaped with. Below 1 the swing of grip with weight transfer
		/// shrinks while the anchors hold (zero load stays zero grip, static load still earns the tuned
		/// budget). The reshape runs only when this is below 1 AND the capped load is above 0.001; at 1
		/// it is skipped entirely.
		/// </summary>
		public float GripLoadSensitivity { get; init; }

		/// <summary>
		/// Share of the car's shared ground normal in the spring direction, 0..1. At 0.999 or above the
		/// shared normal is used outright instead of being blended, so the per-wheel facet is dropped
		/// entirely rather than nearly.
		/// </summary>
		public float SpringNormalSmoothing { get; init; }

		/// <summary>Amplitude of the world-space bump noise added to the measured compression on soft ground; 0 disables it.</summary>
		public float SoftGroundBumpiness { get; init; }
	}

	/// <summary>
	/// One wheel's contact and state for this step: the trace result, the surface sample, the wheel's
	/// own angles and the step's gravity and delta time. Nothing here is written back - the result
	/// struct carries everything the car stores.
	///
	/// PRECONDITION: this describes a GROUND contact. The adapter has already classified the trace -
	/// a normal below <c>FloorNormalMinZ</c> is a wall (shoved in <c>Car.Physics.cs</c>, never solved
	/// here), and a wall riser with road on top of it has already been replaced by that road's trace.
	/// <see cref="HitNormal"/> is therefore <c>z &gt;= FloorNormalMinZ</c>.
	/// </summary>
	internal readonly struct GroundedWheelInput
	{
		/// <summary>Contact point the ground trace returned - the point the noise field and the velocity are sampled at.</summary>
		public Vector3 HitPosition { get; init; }

		/// <summary>That contact's normal, already accepted as ground by the adapter.</summary>
		public Vector3 HitNormal { get; init; }

		/// <summary>
		/// Distance the swept sphere's centre travelled down the probe. The ground surface itself is one
		/// contact-sphere radius further along the sweep, which the compression formula adds back.
		/// </summary>
		public float TraceDistance { get; init; }

		/// <summary>Rolling radius, already resolved for a detached tire.</summary>
		public float WheelRadius { get; init; }

		/// <summary>The surface's grip as the car resolved it, before patchiness and before <see cref="ExternalGrip"/>.</summary>
		public float NominalGrip { get; init; }

		/// <summary>The surface's rolling drag. Above 1 it also reads as softness for the bump noise.</summary>
		public float SurfaceRollingDrag { get; init; }

		/// <summary>How far the surface's grip wanders across patches; 0.0001 or less means the surface is uniform.</summary>
		public float GripVariance { get; init; }

		/// <summary>Patch size for <see cref="GripVariance"/> in units; below 1 falls back to the 160-unit default.</summary>
		public float VarianceCell { get; init; }

		/// <summary>The game's own multiplier on top of the surface grip (a wheel in a stream, and so on).</summary>
		public float ExternalGrip { get; init; }

		/// <summary>The game's own addition to the surface's rolling drag.</summary>
		public float ExternalDrag { get; init; }

		/// <summary>
		/// Rigidbody velocity at <see cref="HitPosition"/>. The damper projects it onto
		/// <see cref="HitNormal"/> and the spin reads it along the steered forward axis, while the force
		/// that finally reaches the rigidbody may run along a shared or blended normal - measuring where
		/// the force lands is what keeps the damper damping. The baseline sampled this point twice in one
		/// step (damper, then forward speed) with only a force accumulation in between, and
		/// <c>ApplyForceAt</c> only accumulates, so one read serves both.
		/// </summary>
		public Vector3 VelocityAtHit { get; init; }

		/// <summary>Chassis rotation; the steered wheel axes are built from its up vector.</summary>
		public Rotation WorldRotation { get; init; }

		/// <summary>
		/// The car's shared ground normal for this step: the normalised sum of last step's contacts that
		/// the adapter accepted as ground. When there were none, the previous value is kept.
		/// </summary>
		public Vector3 GroundNormal { get; init; }

		/// <summary>This wheel's steer angle in degrees.</summary>
		public float SteerAngle { get; init; }

		/// <summary>The wheel's spin angle at the start of the step, in degrees.</summary>
		public float CurrentSpinAngle { get; init; }

		/// <summary>Tread speed the wheel carries over road speed, in the selected gear's direction.</summary>
		public float CurrentFreeSpin { get; init; }

		/// <summary>Selected gear; only a negative gear flips the tread speed, so neutral runs at +1.</summary>
		public int CurrentGear { get; init; }

		/// <summary>Magnitude of the scene's gravity this step (<c>Scene.PhysicsWorld.Gravity.Length</c>), not the car's gravity preset.</summary>
		public float Gravity { get; init; }

		/// <summary>The step's delta time.</summary>
		public float DeltaTime { get; init; }
	}

	/// <summary>
	/// Everything one grounded wheel solve produces. The car applies the force and writes the wheel
	/// state from these, in one place.
	/// </summary>
	internal readonly struct GroundedWheelOutput
	{
		/// <summary>Grip the tire model uses: the surface (with its patch noise) times the game's own multiplier.</summary>
		public float SurfaceGrip { get; init; }

		/// <summary>Rolling drag the tire model uses: the surface's own drag plus the game's addition.</summary>
		public float SurfaceDrag { get; init; }

		/// <summary>Spring compression after the soft-ground bump, clamped to 0..SpringLength.</summary>
		public float Compression { get; init; }

		/// <summary>How far past the end of travel the ground asked for, 0 when the wheel fitted.</summary>
		public float Overtravel { get; init; }

		/// <summary>
		/// What the spring, damper and stop deliver along <see cref="SpringDirection"/>, in per-mass
		/// units. Three stages, in this order: the first landing cap (<c>maxSpringAccel</c>, half a
		/// gravity plus a share of the closing speed) bounds spring + damper BEFORE the bump stop is
		/// added; the bump stop is then added; the absolute landing cap (<c>maxLandingForce</c>, a
		/// multiple of the quarter-g static share) bounds the total after it.
		/// </summary>
		public float SpringForce { get; init; }

		/// <summary>
		/// Direction the support is applied along: the car's shared ground normal, or that normal
		/// blended with this wheel's own contact normal by
		/// <see cref="GroundedWheelParams.SpringNormalSmoothing"/>. There is no wall case here - a wall
		/// contact was diverted to the shove before the solve.
		/// </summary>
		public Vector3 SpringDirection { get; init; }

		/// <summary>The steered wheel's right axis at the contact.</summary>
		public Vector3 ContactRight { get; init; }

		/// <summary>The wheel's forward speed at the contact, along its own steered forward axis.</summary>
		public float ForwardSpeed { get; init; }

		/// <summary>
		/// Spin angle after this step's rotation, as a signed remainder of <c>% 360f</c> - not wrapped
		/// into 0..360, so it can come back negative.
		/// </summary>
		public float SpinAngle { get; init; }

		/// <summary>Compression-derived load for the grip budget, capped and reshaped - see <see cref="GroundedWheelParams.GripLoadSensitivity"/>.</summary>
		public float GripLoad { get; init; }
	}

	/// <summary>
	/// Signed patch field (-1..1) for a surface's grip variation at a world position - smooth value
	/// noise over <paramref name="cell"/>-sized patches, 160 units (~4 m) when unset. Only the hash
	/// mixing is integer arithmetic; the normalisation and the interpolation are ordinary floating
	/// point. A bad patch is a property of the place, which is what lets a driver learn a road.
	/// </summary>
	private static float SurfacePatchNoise( Vector3 pos, float cell )
	{
		if ( cell < 1f )
			cell = 160f;

		var fx = pos.x / cell;
		var fy = pos.y / cell;
		var x0 = (int)MathF.Floor( fx );
		var y0 = (int)MathF.Floor( fy );
		var tx = fx - x0;
		var ty = fy - y0;
		// smoothstep the blend so patch borders don't read as a visible grid in the handling
		tx = tx * tx * ( 3f - 2f * tx );
		ty = ty * ty * ( 3f - 2f * ty );
		var v = MathX.Lerp(
			MathX.Lerp( Hash01( x0, y0 ), Hash01( x0 + 1, y0 ), tx ),
			MathX.Lerp( Hash01( x0, y0 + 1 ), Hash01( x0 + 1, y0 + 1 ), tx ), ty );
		return v * 2f - 1f;
	}

	/// <summary>
	/// One patch's hash, 0..1: the mixing is integer arithmetic, and only the final scaling to 0..1 is
	/// floating point.
	/// </summary>
	private static float Hash01( int x, int y )
	{
		unchecked
		{
			var h = (uint)( x * 374761393 + y * 668265263 );
			h = ( h ^ ( h >> 13 ) ) * 1274126177u;
			return ( ( h ^ ( h >> 16 ) ) & 0xFFFF ) / 65535f;
		}
	}

	/// <summary>
	/// The anti-roll bar's vertical couple for one axle, as an acceleration: the more-compressed side is
	/// pushed up and the other down by the same amount, so the bar moves load across the axle without
	/// adding any to it. The force runs along the chassis <c>Up</c> axis, and with a positive effective
	/// stiffness a positive difference lifts the more-compressed wheel. The caller multiplies by the
	/// chassis mass, which is where it becomes a force.
	///
	/// <paramref name="axleAntiRollStiffness"/> is the axle's own bar and is chosen whenever it is above
	/// 0; 0 means "use the car's", which is what every car did before per-axle bars existed.
	/// </summary>
	internal static float SolveAntiRollBarAccel( float leftCompression, float rightCompression,
		float axleAntiRollStiffness, float carAntiRollStiffness, float suspensionGravityScale )
	{
		var stiffness = axleAntiRollStiffness > 0f ? axleAntiRollStiffness : carAntiRollStiffness;
		return ( leftCompression - rightCompression ) * stiffness * suspensionGravityScale;
	}

	/// <summary>
	/// The shove a wheel pressed against a WALL gets, as an acceleration along the wall's own normal:
	/// how deep the sweep says it is pressed in, 0..1 of a tyre radius (the denominator is
	/// <c>MathF.Max( 1f, wheelRadius )</c>, so a tiny or detached tyre cannot run the ratio away),
	/// times the spring strength. A wall carries no grip and no support - this only pushes the car
	/// back out, and the caller scales it by the chassis mass.
	///
	/// The multiplication order is the shipped one: <c>normal * pressIn</c> first, then the strength,
	/// then the mass in the caller. Grouping the mass in here instead changes the last bits.
	/// </summary>
	internal static Vector3 SolveWallPushAccel( Vector3 hitNormal, float springLength, float wheelRadius,
		float traceDistance, float effectiveSpringStrength )
	{
		var pressIn = MathX.Clamp( ( springLength + wheelRadius - traceDistance )
			/ MathF.Max( 1f, wheelRadius ), 0f, 1f );
		return hitNormal * pressIn * effectiveSpringStrength;
	}

	/// <summary>
	/// A wheel's spin angle after one step: the angle it already carried plus its signed tread speed
	/// over the rolling radius, in degrees, taken as a signed remainder of <c>% 360f</c> - not wrapped
	/// into 0..360, so it can come back negative. Both branches compute
	/// <c>ForwardSpeed + signed FreeSpin</c>; they differ only in where <c>ForwardSpeed</c> comes from
	/// (contact velocity when grounded, chassis velocity when airborne), and only a negative gear
	/// flips <c>FreeSpin</c>.
	/// </summary>
	internal static float SolveSpinAngle( float currentSpinAngle, float forwardSpeed, float freeSpin,
		int gear, float wheelRadius, float deltaTime )
	{
		var surfaceSpeed = forwardSpeed + ( gear < 0 ? -freeSpin : freeSpin );
		return ( currentSpinAngle + surfaceSpeed / wheelRadius * ( 180f / MathF.PI ) * deltaTime ) % 360f;
	}

	/// <summary>
	/// One grounded wheel: the surface sample, the compression, the spring / damper / progressive stop
	/// stack and the per-step bookkeeping that follows the contact. Carries every hard-won v1 lesson -
	/// mid-step compression prediction (pogo), collocated damping (an energy-positive "damper"
	/// otherwise), the velocity-scaled and absolute landing caps (catapults), the damped bump-stop
	/// rebound, and compression-derived grip load (a slamming damper must not grant cornering grip).
	///
	/// PRECONDITION: <see cref="GroundedWheelInput.HitNormal"/> has already been classified as ground by
	/// the adapter (<c>z &gt;= FloorNormalMinZ</c> in <c>Car.Physics.cs</c>). A wall, and a riser that
	/// turned out to have road on top of it, are resolved there before this is called, so there is no
	/// wall case left to special-case here.
	/// </summary>
	internal static GroundedWheelOutput SolveGroundedWheel( in GroundedWheelParams p, in GroundedWheelInput input )
	{
		// Surface FIRST - the bump noise below has to know how soft the ground is before the spring is
		// evaluated.
		//
		// PATCHY SURFACES: deterministic value noise in world space, so a bad patch is part of the
		// track and not a die roll - the same spot always grips the same, for a given build.
		var surfaceFactor = input.NominalGrip;
		if ( input.GripVariance > 0.0001f )
			surfaceFactor += input.GripVariance * SurfacePatchNoise( input.HitPosition, input.VarianceCell );

		var surfaceGrip = surfaceFactor * input.ExternalGrip;
		var surfaceDrag = input.SurfaceRollingDrag + input.ExternalDrag;

		// TraceDistance is how far the swept sphere's CENTRE travelled - the ground surface is one
		// contact-sphere radius further along the sweep, so add it back or the wheel reads permanently
		// more compressed than it is.
		var contactRadius = input.WheelRadius * 0.15f;
		var requiredCompression = p.SpringLength - ( input.TraceDistance + contactRadius - input.WheelRadius );
		var overtravel = MathF.Max( 0f, requiredCompression - p.SpringLength );
		var compression = MathX.Clamp( requiredCompression, 0f, p.SpringLength );

		// SOFT GROUND BUMPS: perturb the measured compression with world-space noise, scaled by the
		// surface's softness (RollingDrag above 1). The spring then genuinely works the bumps - the body
		// shakes, the wheels move, and it costs a little ride energy, all through the one honest channel.
		var softness = MathX.Clamp( input.SurfaceRollingDrag - 1f, 0f, 1f );
		if ( softness > 0.01f && p.SoftGroundBumpiness > 0f )
			compression = MathX.Clamp(
				compression + SurfacePatchNoise( input.HitPosition, BumpNoiseCell ) * p.SoftGroundBumpiness * softness,
				0f, p.SpringLength );

		// Damping measured at the same point (and axis) the force is applied, or it stops being damping -
		// measured at the mount but applied at the contact, a fast roll made the "damper" do positive
		// work. Relative wheel travel is opposite chassis contact velocity, so compression is negative
		// and the contact normal stays the damping axis: the pair remains collocated on banks and walls.
		var springVelocity = Vector3.Dot( -input.VelocityAtHit, -input.HitNormal );
		var damper = p.SpringDamper * ( springVelocity < 0f ? p.DamperBumpScale : p.DamperReboundScale );

		// Spring evaluated at the predicted MID-STEP compression - sampling at the step start over-pushes
		// on the step the wheel leaves the ground and under-pushes on entry, a per-hop energy bonus that
		// sustained a visible pogo at rest no matter the damping ratio.
		var predictedCompression = MathX.Clamp( compression - springVelocity * input.DeltaTime * 0.5f, 0f, p.SpringLength );
		var springForce = MathF.Max( 0f, predictedCompression * p.SpringStrength - springVelocity * damper );

		// Landing cap: at landing speeds the whole contact lasts one or two steps and the spring math
		// degenerates into an impulsive kick. One step may cancel this wheel's share of the closing
		// velocity plus carry half the car's weight - the cap grows with impact speed, so big falls take
		// 2-3 steps to arrest instead of bouncing off a single unlucky sample.
		var maxSpringAccel = input.Gravity * 0.5f
			+ MathF.Max( 0f, -springVelocity ) / MathF.Max( input.DeltaTime, 1e-4f ) * 0.25f;
		springForce = MathF.Min( springForce, maxSpringAccel );

		// PROGRESSIVE BUMP STOP - the linear spring's travel simply clamps at SpringLength, and without
		// an end-stop the body carried on down until the floor met the road. Quadratic: soft on entry,
		// hard late.
		var stopStart = p.SpringLength * ( 1f - MathX.Clamp( p.BumpStopZone, 0.02f, 0.9f ) );
		if ( predictedCompression > stopStart )
		{
			var into = ( predictedCompression - stopStart ) / MathF.Max( 0.01f, p.SpringLength - stopStart );
			var stopForce = into * into * p.BumpStopStrength;

			// HYSTERESIS - a rubber stop is heavily damped and must not hand back what it took; as a
			// pure spring this term stored several g into a compression and catapulted the car out.
			var extending = MathX.Clamp( springVelocity / BumpStopReleaseBand, 0f, 1f );
			springForce += stopForce * MathX.Lerp( 1f, MathX.Clamp( p.BumpStopRebound, 0f, 1f ), extending );
		}

		var maxLandingForce = input.Gravity * 0.25f * p.MaxLandingForceFactor;
		springForce = MathF.Min( springForce, maxLandingForce );

		// Along the SHARED ground normal, not this wheel's own facet - the difference between the four
		// is what made a parked car wander off. A horizontal contact never reaches this line: the
		// adapter has already turned a wall into a shove, so the support direction has one case.
		var springDirection = p.SpringNormalSmoothing >= 0.999f
			? input.GroundNormal
			: Vector3.Lerp( input.HitNormal, input.GroundNormal, MathX.Clamp( p.SpringNormalSmoothing, 0f, 1f ) ).Normal;

		// Per-step bookkeeping the rest of the pipeline and the FX consumers read.
		var wheelRotation = Rotation.FromAxis( input.WorldRotation.Up, input.SteerAngle ) * input.WorldRotation;
		var contactRight = wheelRotation.Right;
		var forwardSpeed = Vector3.Dot( input.VelocityAtHit, wheelRotation.Forward );
		var spinAngle = SolveSpinAngle( input.CurrentSpinAngle, forwardSpeed, input.CurrentFreeSpin,
			input.CurrentGear, input.WheelRadius, input.DeltaTime );

		// Grip load from COMPRESSION only, capped - the damper must arrest a fall vertically without
		// granting cornering grip, or the first corner to touch down after a jump fires a one-sided yaw
		// kick. Born in the world's own gravity, because that is the only gravity there is: the spring
		// carries gravity/4 at rest, so a statically loaded wheel offers gravity * 0.25 of load and the
		// grip budget is sized against it.
		var gripLoad = MathF.Min( compression * p.SpringStrength,
			input.Gravity * 0.25f * p.MaxGripLoadFactor );

		// Load sensitivity (kept from v1, the launch saver): load^s x static^(1-s) keeps the anchors -
		// zero load is zero grip, static load earns exactly the tuned budget - while shrinking the
		// swing. Without it the accelerating FWD car's unloaded nose lost traction LINEARLY with the
		// weight transfer and every launch turned into wheelspin.
		var staticShare = input.Gravity * 0.25f;
		if ( p.GripLoadSensitivity < 1f && gripLoad > 0.001f )
			gripLoad = staticShare * MathF.Pow( gripLoad / staticShare, p.GripLoadSensitivity );

		return new GroundedWheelOutput
		{
			SurfaceGrip = surfaceGrip,
			SurfaceDrag = surfaceDrag,
			Compression = compression,
			Overtravel = overtravel,
			SpringForce = springForce,
			SpringDirection = springDirection,
			ContactRight = contactRight,
			ForwardSpeed = forwardSpeed,
			SpinAngle = spinAngle,
			GripLoad = gripLoad
		};
	}
}
