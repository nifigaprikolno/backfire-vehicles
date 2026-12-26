using System;
using Sandbox;

/// <summary>
/// The pure wheelspin / limited-slip differential solver: no <see cref="Car"/>, no wheel objects, no
/// <c>Time.Delta</c>, no scene state - every input arrives in a value struct and every result leaves in
/// one, so a full axle solve per physics tick allocates nothing and the maths can be reasoned about (and
/// tested) away from the component.
///
/// WHAT LIVES WHERE: this class is arithmetic on the numbers it is handed, and nothing else. Reading the
/// car's state and writing it back - including the one moment the gearbox is consulted and the one moment
/// wheel state changes - belongs to <c>Car.Differential.cs</c>.
///
/// BITWISE BASELINE FIDELITY: this is a pure extraction of <c>Car.Differential.cs</c>. The constants, the
/// order of the floating-point operations and - deliberately - the left-then-right solve order are the
/// ones the car shipped with. Any reordering is a behavior change, not a cleanup.
/// </summary>
internal static class CarDifferentialSolver
{
	/// <summary>Floor the handbrake applies to the spin decay rate - a locked wheel sheds tread speed at least this fast.</summary>
	private const float HandbrakeSpinDecay = 12000f;

	/// <summary>
	/// Tuning and per-step conditions every wheel-spin solve of one axle shares: gearing, the spin model's
	/// rates and filters, and the throttle/gear state that decides whether a wheel may spin at all.
	/// Built once per axle per tick by <see cref="Car"/>.
	/// </summary>
	internal readonly struct WheelSpinParams
	{
		/// <summary>
		/// Selected gear. Its sign sets the drive direction - only negative flips it, neutral runs at +1 -
		/// and zero is what drops the reflected crank inertia.
		/// </summary>
		public int Gear { get; init; }

		/// <summary>
		/// The selected gear's ratio, NOT multiplied by the final drive. This is the car's
		/// <c>CurrentGearRatio()</c> resolved defensively (a box with no ratios answers 0 instead of
		/// throwing); in neutral that call still answers with the reverse ratio, and the drivetrain ceiling
		/// uses it whenever it has to clamp. The inertia term is the one place neutral switches the ratio
		/// off entirely.
		/// </summary>
		public float GearRatio { get; init; }

		/// <summary>Final drive ratio; a ceiling's reduction is <see cref="GearRatio"/> times this, floored at 0.0001.</summary>
		public float FinalDrive { get; init; }

		/// <summary>Rev limit the free-spinning wheel's ceiling is derived from (plus its 120 rpm margin).</summary>
		public float RedlineRpm { get; init; }

		/// <summary>
		/// Axle lock ratio, clamped to 0..1 at use. It runs the ceiling factor from 2 (open: the rev limit
		/// reflected twice over, minus the partner's speed) down to 1 (locked: exactly the rev limit, after
		/// which the partner's speed drops out of the ceiling altogether).
		/// </summary>
		public float LsdLock { get; init; }

		/// <summary>Per-wheel rotational inertia, raw tuning value (the solver floors it at 0.2).</summary>
		public float WheelInertia { get; init; }

		/// <summary>Flywheel inertia, raw tuning value (used reflected through the gearing, floored at 0.2).</summary>
		public float FlywheelInertia { get; init; }

		/// <summary>Rate a driven wheel gains excess tread speed at - in the air as well as on the ground.</summary>
		public float SpinRate { get; init; }

		/// <summary>Rate excess tread speed bleeds off at with no throttle to sustain it; a launch window or a cutting limiter slows it further.</summary>
		public float SpinDecay { get; init; }

		/// <summary>Kinetic share of the grip capacity once a wheel spins - raw tuning value, clamped at use.</summary>
		public float KineticFraction { get; init; }

		/// <summary>
		/// The step's delta time, as given. Only the drive path floors it (1e-4, for its own integration and
		/// for the handbrake decay inside it); the stand-alone spin update and the kinetic blend use it raw.
		/// </summary>
		public float DeltaTime { get; init; }

		/// <summary>
		/// Seconds left of the post-shift launch window. While it is positive the spin sheds SLOWER than
		/// normal - the decay becomes <c>Min( SpinDecay * 0.35f, SpinRate )</c> - so a launch keeps the wheel
		/// speed it built.
		/// </summary>
		public float LaunchSpinTimer { get; init; }

		/// <summary>
		/// Throttle axis, -1..1 and signed: backing up is a negative pedal. Its sign against the gear's
		/// direction is what decides whether this axle is being driven or braked.
		/// </summary>
		public float DriveInput { get; init; }

		/// <summary>True for a driven axle - which is what arms the spin model at all; an undriven axle only ever carries over or sheds spin.</summary>
		public bool IsDriven { get; init; }

		/// <summary>True when the handbrake owns this axle's pair this step: the axle is the locked one AND the driver is holding it.</summary>
		public bool IsHandbrakeEngaged { get; init; }

		/// <summary>True while the car is staged for a launch: no wheelspin is armed, so the tires bite.</summary>
		public bool LaunchStaging { get; init; }

		/// <summary>True during a burnout / line lock - the pedal axes cancel out, so this stands in for them as throttle demand.</summary>
		public bool Burnout { get; init; }

		/// <summary>True while the rev limiter is cutting torque: no new spin is armed and existing spin sheds at the slowed rate.</summary>
		public bool RevLimiterCutting { get; init; }
	}

	/// <summary>
	/// One wheel as the spin model sees it: the excess tread speed it carries, how fast it travels, and
	/// whether it is on the ground. Nothing about the drive request - that belongs to <see cref="DriveWheelInput"/>.
	/// </summary>
	internal readonly struct WheelSpinState
	{
		/// <summary>Current excess tread speed (units/s) - an excess along the selected gear's direction, never negative.</summary>
		public float FreeSpin { get; init; }

		/// <summary>The wheel's forward speed along its own axis, without the excess tread speed.</summary>
		public float ForwardSpeed { get; init; }

		public bool IsGrounded { get; init; }
	}

	/// <summary>One wheel's state plus the drive request aimed at it for this step.</summary>
	internal readonly struct DriveWheelInput
	{
		public WheelSpinState State { get; init; }

		/// <summary>This wheel's grip capacity, in the same acceleration units as the demand split onto it.</summary>
		public float Cap { get; init; }

		/// <summary>Rolling radius, already resolved for a detached tire - the spin ceiling is reflected through it.</summary>
		public float WheelRadius { get; init; }
	}

	/// <summary>
	/// Car-wide tuning an axle solve needs on top of <see cref="WheelSpinParams"/>: the differential's
	/// coast-side lock and the rate the axle's kinetic blend is allowed to follow the spin with.
	/// </summary>
	internal readonly struct AxleDifferentialParams
	{
		/// <summary>The wheel-spin solve's shared tuning, reused for both wheels of the axle.</summary>
		public WheelSpinParams Wheel { get; init; }

		/// <summary>Lock ratio used while coasting - no drive demand in the travel direction.</summary>
		public float LsdDecelLock { get; init; }

		/// <summary>Static clutch preload on the differential, 0..1.</summary>
		public float LsdPreload { get; init; }

		/// <summary>Seconds the axle takes to reach a new kinetic-grip blend; 0.001 or less snaps straight to it.</summary>
		public float KineticBlendSeconds { get; init; }
	}

	/// <summary>Both wheels of one axle and the step's brake/drive state.</summary>
	internal readonly struct AxleDifferentialInput
	{
		public DriveWheelInput Left { get; init; }
		public DriveWheelInput Right { get; init; }

		/// <summary>
		/// Brake accel demanded of the axle this step (foot brake, brake-hold, parking brake, handbrake bite).
		/// Past 1 the brake claims the whole pair: neither wheel is then allowed to give its stored excess
		/// tread speed back as forward drive. A line lock has no brake path of its own here - it arrives as
		/// <see cref="WheelSpinParams.Burnout"/> on the throttle side.
		/// </summary>
		public float BrakeDemand { get; init; }

		/// <summary>The axle's drive accel as the engine delivers it - the solve splits it left/right.</summary>
		public float DriveAccel { get; init; }

		/// <summary>The axle's current kinetic-grip blend, the value the easing starts from.</summary>
		public float KineticBlend { get; init; }
	}

	/// <summary>Everything one axle solve produces. The car writes all of it in one place.</summary>
	internal readonly struct AxleDifferentialOutput
	{
		/// <summary>Left wheel's excess tread speed after the solve, ceiling included.</summary>
		public float LeftFreeSpin { get; init; }

		/// <summary>Right wheel's excess tread speed after the solve, ceiling included.</summary>
		public float RightFreeSpin { get; init; }

		/// <summary>Drive accel for the chassis: the two wheels' delivered accels added.</summary>
		public float AppliedTotal { get; init; }

		/// <summary>Drive accel delivered by the left wheel.</summary>
		public float LeftApplied { get; init; }

		/// <summary>Drive accel delivered by the right wheel.</summary>
		public float RightApplied { get; init; }

		/// <summary>Effective differential lock ratio used for this step, 0..1.</summary>
		public float EffectiveLock { get; init; }

		/// <summary>Signed demand transferred across the axle (positive transfers toward the right wheel).</summary>
		public float TransferAccel { get; init; }

		/// <summary>
		/// How hard the axle is being asked to pull against its grip: the larger of the two
		/// <c>Demand / Max( 1, Cap )</c> ratios. It is a ratio, not a force: below 1 whenever each wheel's
		/// share is under its own cap and that cap is at least 1, and above 1 for a cap under 1 even while
		/// the wheel grips (the denominator is floored at 1, the numerator is not). The spin model compares
		/// it against a threshold - 1, or the kinetic fraction once the wheel is already spinning.
		/// </summary>
		public float Overload { get; init; }

		/// <summary>The axle's new kinetic-grip blend, 0 = full grip, 1 = all the way onto kinetic grip.</summary>
		public float KineticBlend { get; init; }
	}

	/// <summary>Inputs for the pure center differential torque-split solve.</summary>
	internal readonly struct CenterDifferentialInput
	{
		public float BaseRearSplit { get; init; }
		public float AccelLock { get; init; }
		public float DecelLock { get; init; }
		public float Preload { get; init; }
		public float FrontAvgSpeed { get; init; }
		public float RearAvgSpeed { get; init; }
		public bool FrontGrounded { get; init; }
		public bool RearGrounded { get; init; }
		public bool Powering { get; init; }
		public bool HandbrakeHeld { get; init; }
		public bool HandbrakeDisengagesCenterDiff { get; init; }
	}

	/// <summary>Resolved front/rear torque split and lock state for the center differential.</summary>
	internal readonly struct CenterDifferentialOutput
	{
		public float FrontShare { get; init; }
		public float RearShare { get; init; }
		public float EffectiveLock { get; init; }
		public bool Disengaged { get; init; }
	}

	/// <summary>Signed tread speed of a wheel: the excess speed follows the gear's direction.</summary>
	private static float SurfaceSpeed( int gear, float forwardSpeed, float freeSpin )
		=> forwardSpeed + ( gear < 0 ? -freeSpin : freeSpin );

	/// <summary>
	/// Dimensionless effective rotational mass per wheel as a fraction of chassis mass:
	/// ~0.04 wheel/hub share + reflected crank/flywheel inertia (G^2 * I_flywheel). Neutral drops the
	/// reflected term, leaving the wheel/hub share alone.
	/// </summary>
	private static float EffectiveWheelInertiaRatio( in WheelSpinParams p )
	{
		var baseInertia = MathF.Max( 0.2f, p.WheelInertia );
		var flyInertia = MathF.Max( 0.2f, p.FlywheelInertia );
		var totalG = p.Gear == 0 ? 0f : MathF.Abs( p.GearRatio * p.FinalDrive );
		return MathF.Max( 0.035f, baseInertia * ( 0.04f + 0.0010f * flyInertia * totalG * totalG ) );
	}

	/// <summary>
	/// The handbrake's one effect on the spin model, shared by both entry points: a locked wheel sheds
	/// excess tread speed at <see cref="HandbrakeSpinDecay"/> or faster. The caller owns the delta time -
	/// the drive path floors it at 1e-4, the airborne/undriven path uses the raw step, exactly as the
	/// baseline did.
	/// </summary>
	private static float HandbrakeDecay( in WheelSpinParams p, float freeSpin, float deltaTime )
		=> MathF.Max( 0f, freeSpin - MathF.Max( p.SpinDecay, HandbrakeSpinDecay ) * deltaTime );

	/// <summary>
	/// Caps a wheel's excess tread speed at what the drivetrain can still turn: the rev limit (plus its
	/// 120 rpm margin) reflected through the gearing and this wheel's rolling radius, reduced by the axle
	/// lock. <paramref name="otherSurfaceSpeed"/> is the partner wheel's signed tread speed.
	///
	/// The lock runs the factor from 2 to 1: fully open the ceiling sits twice the rev limit out from the
	/// partner's speed; fully locked it is exactly the rev limit and the partner's speed contributes
	/// nothing. The reduction is floored at 0.0001, so a missing ratio cannot divide by zero.
	/// </summary>
	private static float ClampWheelSpin( in WheelSpinParams p, float wheelRadius, float forwardSpeed, float otherSurfaceSpeed, float freeSpin )
	{
		var direction = p.Gear < 0 ? -1f : 1f;
		var reduction = MathF.Max( 0.0001f, p.GearRatio * p.FinalDrive );
		var ringSpeed = ( p.RedlineRpm + 120f ) * ( MathF.PI * 2f / 60f ) / reduction * wheelRadius;
		var effectiveLock = MathX.Clamp( p.LsdLock, 0f, 1f );
		var ceilingFactor = MathX.Lerp( 2f, 1f, effectiveLock );
		var ceiling = ringSpeed * ceilingFactor - ( ceilingFactor - 1f ) * direction * otherSurfaceSpeed;
		return MathF.Min( freeSpin, MathF.Max( 0f, ceiling - direction * forwardSpeed ) );
	}

	/// <summary>
	/// Excess tread speed after one stand-alone step: breakaway/recovery hysteresis plus the drivetrain
	/// ceiling, and no drive force at all - this is the airborne and undriven-axle path, and the coasting
	/// branch of the drive path. <paramref name="overload"/> is the axle's drive overload (0 for an axle
	/// nobody is driving); it only matters for a driven, grounded wheel.
	/// </summary>
	internal static float SolveWheelSpin( in WheelSpinParams p, in WheelSpinState wheel, float wheelRadius, float otherSurfaceSpeed, float overload )
	{
		if ( p.IsHandbrakeEngaged )
			return HandbrakeDecay( p, wheel.FreeSpin, p.DeltaTime );

		var direction = p.Gear < 0 ? -1f : 1f;
		var hasThrottle = p.Gear != 0 && !p.LaunchStaging
			&& ( p.DriveInput * direction > 0.1f || p.Burnout );
		var threshold = wheel.FreeSpin > 50f ? MathX.Clamp( p.KineticFraction, 0.3f, 1f ) : 1f;
		var wantsSpin = p.IsDriven && hasThrottle && !p.RevLimiterCutting
			&& ( !wheel.IsGrounded || overload > threshold );
		var inertia = MathF.Max( 0.2f, p.WheelInertia );

		if ( wantsSpin )
		{
			var excess = wheel.IsGrounded ? MathX.Clamp( overload - threshold, 0f, 2.5f ) : 1f;
			return ClampWheelSpin( p, wheelRadius, wheel.ForwardSpeed, otherSurfaceSpeed,
				wheel.FreeSpin + p.SpinRate / inertia * excess * p.DeltaTime );
		}

		var decay = p.LaunchSpinTimer > 0f || p.RevLimiterCutting
			? MathF.Min( p.SpinDecay * 0.35f, p.SpinRate )
			: p.SpinDecay;
		return MathF.Max( 0f, wheel.FreeSpin - decay / inertia * p.DeltaTime );
	}

	/// <summary>One driven wheel's outcome: its new excess tread speed and the accel it puts down.</summary>
	private readonly struct WheelDriveResult
	{
		public float FreeSpin { get; init; }
		public float Applied { get; init; }
	}

	/// <summary>
	/// Resolves one driven wheel against its own grip: how much of <paramref name="demand"/> it delivers,
	/// and what that leaves as excess tread speed. FreeSpin is tread slip speed (u/s);
	/// effInertia * d(FreeSpin)/dt maps to chassis accel (u/s²). <paramref name="otherSurfaceSpeed"/> is the
	/// partner's signed tread speed at whichever moment the caller's order contract dictates.
	/// </summary>
	private static WheelDriveResult SolveWheelDrive(
		in WheelSpinParams p, in DriveWheelInput wheel, float demand, float effCap, float otherSurfaceSpeed,
		float driveAccel, bool powering, bool braked )
	{
		var effInertia = EffectiveWheelInertiaRatio( p );
		var dt = MathF.Max( p.DeltaTime, 1e-4f );
		var direction = p.Gear < 0 ? -1f : 1f;

		if ( p.IsHandbrakeEngaged )
		{
			// Locked wheel: it cannot spin up, and it delivers nothing while the engine pushes the same way.
			var locked = HandbrakeDecay( p, wheel.State.FreeSpin, dt );
			return new WheelDriveResult
			{
				FreeSpin = locked,
				Applied = driveAccel * direction > 0f
					? 0f
					: MathF.Sign( driveAccel ) * MathF.Min( demand, effCap )
			};
		}

		var kineticFrac = MathX.Clamp( p.KineticFraction, 0.3f, 1f );
		var kineticCap = MathF.Min( effCap, wheel.Cap * ( demand > wheel.Cap || wheel.State.FreeSpin > 5f ? kineticFrac : 1f ) );
		var applied = MathF.Min( demand, kineticCap );

		if ( wheel.State.IsGrounded && wheel.State.FreeSpin > 0.5f && !braked && driveAccel * direction >= 0f )
		{
			// The wheel is already spinning: it keeps the kinetic share of its grip and hands the rest back
			// as tread speed, whether or not the engine is still pushing it.
			var activeDemand = powering ? MathF.Min( demand, effCap ) : 0f;
			var kinetic = MathF.Min( effCap, MathF.Min( wheel.Cap * kineticFrac, activeDemand + wheel.State.FreeSpin * effInertia / dt ) );
			var spinAccel = activeDemand - kinetic;
			var spun = MathF.Max( 0f, wheel.State.FreeSpin + spinAccel / effInertia * dt );
			return new WheelDriveResult
			{
				FreeSpin = ClampWheelSpin( p, wheel.WheelRadius, wheel.State.ForwardSpeed, otherSurfaceSpeed, spun ),
				Applied = direction * kinetic
			};
		}

		if ( powering && wheel.State.IsGrounded )
		{
			// Only torque that actually reaches the tire (capped by effCap on the stronger side of an open/partial LSD)
			// can break road traction and spin up this wheel.
			var wheelTorque = effCap >= wheel.Cap ? demand : MathF.Min( demand, effCap );
			var spun = wheel.State.FreeSpin + MathF.Max( 0f, wheelTorque - applied ) / effInertia * dt;
			return new WheelDriveResult
			{
				FreeSpin = ClampWheelSpin( p, wheel.WheelRadius, wheel.State.ForwardSpeed, otherSurfaceSpeed, spun ),
				Applied = MathF.Sign( driveAccel ) * applied
			};
		}

		// Nothing drives this wheel this step: it only carries over or sheds the spin it already has.
		return new WheelDriveResult
		{
			FreeSpin = SolveWheelSpin( p, wheel.State, wheel.WheelRadius, otherSurfaceSpeed, 0f ),
			Applied = MathF.Sign( driveAccel ) * applied
		};
	}

	/// <summary>
	/// Resolves a driven axle: splits the engine's demand across the two wheels through an open/LSD
	/// differential (weakest-wheel traction limit interpolated toward individual wheel grip by effective lock,
	/// excess demand transfer, plus speed-sensing transfer), resolves each wheel against its grip, and eases
	/// the axle's kinetic-grip blend toward how far into wheelspin the axle is.
	///
	/// ORDER - LEFT, THEN RIGHT, and what that fixes is checkable in this method rather than a claim about
	/// the car:
	///   - the split reads BOTH wheels' tread speeds as they were handed in, before either is solved;
	///   - the left wheel's ceiling is handed the RIGHT wheel's tread speed from that same pre-solve state;
	///   - the right wheel's ceiling is handed the LEFT wheel's excess tread speed as the left solve left
	///     it, ceiling included.
	///
	/// The 0.01 on <c>powering</c> is a deadzone, not a threshold to tune: idle creep and brake torque are
	/// not drive. At or under it the split falls back to <see cref="AxleDifferentialParams.LsdDecelLock"/>.
	/// </summary>
	internal static AxleDifferentialOutput SolveAxleDrive( in AxleDifferentialParams p, in AxleDifferentialInput input )
	{
		var direction = p.Wheel.Gear < 0 ? -1f : 1f;
		var powering = input.DriveAccel * direction > 0.01f;
		var lockRatio = MathX.Clamp( powering ? p.Wheel.LsdLock : p.LsdDecelLock, 0f, 1f );
		var preload = MathX.Clamp( p.LsdPreload, 0f, 1f );
		var halfDemand = MathF.Abs( input.DriveAccel ) * 0.5f;
		var speedDifference = direction
			* ( SurfaceSpeed( p.Wheel.Gear, input.Left.State.ForwardSpeed, input.Left.State.FreeSpin )
				- SurfaceSpeed( p.Wheel.Gear, input.Right.State.ForwardSpeed, input.Right.State.FreeSpin ) );
		var speedFactor = MathX.Clamp( MathF.Abs( speedDifference ) / 120f, 0f, 1f );
		var effectiveLock = MathX.Clamp( MathF.Max( preload, lockRatio * ( 0.35f + 0.65f * speedFactor ) ), 0f, 1f );

		var leftRawCap = input.Left.State.IsGrounded ? MathF.Max( 0f, input.Left.Cap ) : 0f;
		var rightRawCap = input.Right.State.IsGrounded ? MathF.Max( 0f, input.Right.Cap ) : 0f;
		var minCap = MathF.Min( leftRawCap, rightRawCap );
		var leftEffCap = MathX.Lerp( minCap, leftRawCap, effectiveLock );
		var rightEffCap = MathX.Lerp( minCap, rightRawCap, effectiveLock );

		// Speed-sensing transfer (active even when caps are equal) plus grip-limited excess transfer.
		var speedTransfer = halfDemand * effectiveLock * MathX.Clamp( speedDifference / 120f, -1f, 1f ) * ( powering ? 1f : -1f );
		var leftDemand = halfDemand - speedTransfer;
		var rightDemand = halfDemand + speedTransfer;

		var leftExcess = MathF.Max( 0f, leftDemand - leftEffCap );
		var rightExcess = MathF.Max( 0f, rightDemand - rightEffCap );
		var toRight = MathF.Min( leftExcess * effectiveLock, MathF.Max( 0f, rightEffCap - rightDemand ) );
		var toLeft = MathF.Min( rightExcess * effectiveLock, MathF.Max( 0f, leftEffCap - leftDemand ) );
		var capTransfer = toRight - toLeft;
		leftDemand -= capTransfer;
		rightDemand += capTransfer;
		var totalTransfer = speedTransfer + capTransfer;

		var overload = MathF.Max( leftDemand / MathF.Max( 1f, leftRawCap ), rightDemand / MathF.Max( 1f, rightRawCap ) );
		var braked = p.Wheel.IsHandbrakeEngaged || input.BrakeDemand > 1f;

		var left = SolveWheelDrive( p.Wheel, input.Left, leftDemand, leftEffCap,
			SurfaceSpeed( p.Wheel.Gear, input.Right.State.ForwardSpeed, input.Right.State.FreeSpin ),
			input.DriveAccel, powering, braked );

		// The right wheel's ceiling reads the left's post-solve spin - see the order note above.
		var right = SolveWheelDrive( p.Wheel, input.Right, rightDemand, rightEffCap,
			SurfaceSpeed( p.Wheel.Gear, input.Left.State.ForwardSpeed, left.FreeSpin ),
			input.DriveAccel, powering, braked );

		var spinTarget = MathX.Clamp( MathF.Max( left.FreeSpin, right.FreeSpin ) / 350f, 0f, 1f );
		var kineticBlend = p.KineticBlendSeconds > 0.001f
			? MathX.Approach( input.KineticBlend, spinTarget, p.Wheel.DeltaTime / p.KineticBlendSeconds )
			: spinTarget;

		return new AxleDifferentialOutput
		{
			LeftFreeSpin = left.FreeSpin,
			RightFreeSpin = right.FreeSpin,
			AppliedTotal = left.Applied + right.Applied,
			LeftApplied = left.Applied,
			RightApplied = right.Applied,
			EffectiveLock = effectiveLock,
			TransferAccel = totalTransfer,
			Overload = overload,
			KineticBlend = kineticBlend
		};
	}

	/// <summary>
	/// Resolves front/rear torque split across an AWD center differential.
	/// Disengages rear drive during handbrake when configured; otherwise shifts torque from the base split
	/// toward the slower/gripping axle proportional to effective lock, and gates airborne-to-grounded transfer
	/// by effective lock so an open center diff loses torque to an airborne axle.
	/// </summary>
	internal static CenterDifferentialOutput SolveCenterDifferential( in CenterDifferentialInput input )
	{
		if ( input.HandbrakeHeld && input.HandbrakeDisengagesCenterDiff )
		{
			return new CenterDifferentialOutput
			{
				FrontShare = MathF.Min( 0.85f, 1f - input.BaseRearSplit + 0.25f ),
				RearShare = 0f,
				EffectiveLock = 0f,
				Disengaged = true
			};
		}

		var baseRear = MathX.Clamp( input.BaseRearSplit, 0.15f, 0.85f );
		var baseFront = 1f - baseRear;
		var lockRatio = MathX.Clamp( input.Powering ? input.AccelLock : input.DecelLock, 0f, 1f );
		var preload = MathX.Clamp( input.Preload, 0f, 1f );
		var speedDiff = MathF.Abs( input.FrontAvgSpeed ) - MathF.Abs( input.RearAvgSpeed );
		var speedFactor = MathX.Clamp( MathF.Abs( speedDiff ) / 120f, 0f, 1f );
		var effectiveLock = MathX.Clamp( MathF.Max( preload, lockRatio * ( 0.35f + 0.65f * speedFactor ) ), 0f, 1f );

		if ( input.FrontGrounded && !input.RearGrounded )
		{
			var transferred = baseRear * effectiveLock;
			return new CenterDifferentialOutput
			{
				FrontShare = baseFront + transferred,
				RearShare = baseRear - transferred,
				EffectiveLock = effectiveLock,
				Disengaged = false
			};
		}

		if ( !input.FrontGrounded && input.RearGrounded )
		{
			var transferred = baseFront * effectiveLock;
			return new CenterDifferentialOutput
			{
				FrontShare = baseFront - transferred,
				RearShare = baseRear + transferred,
				EffectiveLock = effectiveLock,
				Disengaged = false
			};
		}

		if ( !input.FrontGrounded && !input.RearGrounded )
		{
			return new CenterDifferentialOutput
			{
				FrontShare = baseFront,
				RearShare = baseRear,
				EffectiveLock = effectiveLock,
				Disengaged = false
			};
		}

		var normDiff = MathX.Clamp( speedDiff / 120f, -1f, 1f );
		var rearShare = MathX.Clamp(
			MathX.Lerp( baseRear, normDiff > 0f ? 0.85f : 0.15f, effectiveLock * MathF.Abs( normDiff ) ),
			0.15f, 0.85f );

		return new CenterDifferentialOutput
		{
			FrontShare = 1f - rearShare,
			RearShare = rearShare,
			EffectiveLock = effectiveLock,
			Disengaged = false
		};
	}
}
