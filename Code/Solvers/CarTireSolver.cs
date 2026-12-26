using System;
using Sandbox;

/// <summary>
/// The pure axle tire solver: grip capacity, longitudinal demand and brake accumulator, ABS, the three
/// lateral models, the combined-slip ellipse, the self-aligning moment and per-wheel telemetry. No
/// <see cref="Car"/>, no wheel objects, no scene query, no <c>Time.Delta</c> - inputs arrive in value
/// structs and results leave in one, so a two-axle step allocates nothing.
///
/// The axle frame, the contact points, the velocities, the differential call between the phases and every
/// write back into the car belong to <c>Car.Physics.cs</c> - <c>ApplyAxleTires</c> is the adapter and it
/// owns the phase order. Constants, operand order and branch structure are the shipped ones: this is a
/// bitwise extraction, and reordering any of them is a behavior change, not a cleanup.
/// </summary>
internal static class CarTireSolver
{
	/// <summary>Floor of the combined-slip ellipse: this share of lateral capacity survives full longitudinal use.</summary>
	private const float ArcadeEllipseFloor = 0.56f;

	/// <summary>Phase A tuning that does not change between the two wheels of an axle.</summary>
	internal readonly struct TireLongitudinalParams
	{
		public float EngineTorquePerWheel { get; init; }
		public float DriveWheelFactor { get; init; }
		public float AxleShare { get; init; }
		public float DriveRadius { get; init; }
		public float GravityCapabilityScale { get; init; }
		public float TirePressure { get; init; }
		public float IdealTirePressure { get; init; }
		public float PressureSensitivity { get; init; }
		public float AxleFriction { get; init; }
		public float CollisionLoose { get; init; }
		public float CollisionGripMultiplier { get; init; }
		public float BurnoutGripFactor { get; init; }
		public float HandbrakeGripFraction { get; init; }
		public float HandbrakeLockFraction { get; init; }
		public float HandbrakeGripBlend { get; init; }
		public float Gravity { get; init; }
		public float RollingResistance { get; init; }
		public float MassRatio { get; init; }
		public float SoftGroundDrag { get; init; }
		public float BrakeForce { get; init; }
		public float BrakeBias { get; init; }
		public float BurnoutHoldStrength { get; init; }
		public float DriveInput { get; init; }
		public float BrakeInput { get; init; }
		public float ThrottlePedal { get; init; }
		/// <summary>The car's forward speed along its own axis - the reverse-brake and brake-hold gates read it.</summary>
		public float ForwardSpeed { get; init; }
		public float VFwd { get; init; }
		public float VLat { get; init; }
		/// <summary>Selected gear - only its SIGN is read, by the reverse-brake gate and the handbrake zeroing.</summary>
		public int CurrentGear { get; init; }
		public int GroundedCount { get; init; }
		public float StictionSpeedThreshold { get; init; }
		/// <summary>The step's delta time - only the brake-hold and parking-brake terms divide by it.</summary>
		public float DeltaTime { get; init; }
		public float GripResponse { get; init; }
		public float LateralLonCoupling { get; init; }
		public float CurrentSlideFactor { get; init; }
		public float PeakSlipDeg { get; init; }
		public float SlipAngleLowSpeed { get; init; }
		public bool IsDriven { get; init; }
		public bool IsFrontAxle { get; init; }
		public bool Burnout { get; init; }
		public bool AutoBrakeHold { get; init; }
		public bool ManualTransmission { get; init; }
		public bool BurnoutHeld { get; init; }
		public bool IsTravellingBackwards { get; init; }
		public bool IsPlayerControlled { get; init; }
		public bool IsAiControlled { get; init; }
		public bool HandbrakeLocked { get; init; }
		public bool HandbrakeHeld { get; init; }
	}

	/// <summary>This step's per-wheel grip inputs for one axle.</summary>
	internal readonly struct TireLongitudinalInput
	{
		public float LeftLoad { get; init; }
		public float RightLoad { get; init; }
		public float LeftSurfaceGrip { get; init; }
		public float RightSurfaceGrip { get; init; }
		public float LeftSurfaceDrag { get; init; }
		public float RightSurfaceDrag { get; init; }
		public bool LeftGrounded { get; init; }
		public bool RightGrounded { get; init; }
	}

	/// <summary>Phase A's result: capacity, slip demand, brake accumulator and the drive accel the diff gets.</summary>
	internal readonly struct TireLongitudinalOutput
	{
		public float LeftCap { get; init; }
		public float RightCap { get; init; }
		public float CapAccel { get; init; }
		public float LatCap { get; init; }
		public float Load { get; init; }
		public float SlipSpeed { get; init; }
		public float DemandLat { get; init; }
		public float WantLat { get; init; }
		/// The brake accumulator: line lock, foot brake, reverse brake, automatic brake-hold, unpiloted
		/// parking brake and the handbrake's longitudinal bite, in that order. Capped by ABS in Phase B -
		public float BrakeDemand { get; init; }
		public float BaseLonAccel { get; init; }
		/// The drive accel as it leaves Phase A, zeroed when the handbrake owns the axle and the gear sign
		public float EffectiveDriveAccel { get; init; }
	}

	/// <summary>The slide-factor step all three lateral models share.</summary>
	internal readonly struct SlideStepParams
	{
		public float DeltaTime { get; init; }
		/// <summary>Seconds the slide factor takes to fall toward the target; 0 or less snaps to it.</summary>
		public float GripRecoverySeconds { get; init; }
		/// <summary>Handbrake grip blend, 0..1 - past 0.1 it floors the slide factor on the locked axle.</summary>
		public float HandbrakeGripBlend { get; init; }
		public bool HandbrakeLocked { get; init; }
	}

	/// <summary>Tuning and per-step conditions of the rally slip-angle model for one axle.</summary>
	internal readonly struct SlipAngleParams
	{
		public SlideStepParams Slide { get; init; }
		/// <summary>Slip angle of peak cornering force on THIS axle, degrees - the car resolves front or rear.</summary>
		public float PeakSlipDeg { get; init; }
		/// <summary>How far past the peak, in multiples of it, the force takes to fall to the sliding plateau.</summary>
		public float SlipFalloffPeaks { get; init; }
		/// <summary>Relaxation length, units; 0.01 or less drops the filter.</summary>
		public float TyreRelaxationLength { get; init; }
		public float SlipAngleLowSpeed { get; init; }
		/// <summary>Grip share the sliding plateau holds; clamped to 0.3..1 at use, also the ellipse's kinetic end.</summary>
		public float KineticGripFraction { get; init; }
		public float GripResponse { get; init; }
	}

	/// <summary>This step's axle state as the slip-angle model reads it.</summary>
	internal readonly struct SlipAngleInput
	{
		public float VLat { get; init; }
		public float VFwd { get; init; }
		public float LatCap { get; init; }
		public float DemandLat { get; init; }
		public float WantLat { get; init; }
		public float CurrentSlideFactor { get; init; }
		public float CurrentRelaxedLat { get; init; }
	}

	/// <summary>What one slip-angle solve produces: the force and the slide state it moves to.</summary>
	internal readonly struct SlipAngleOutput
	{
		public float LatAccel { get; init; }
		public float SlideFactor { get; init; }
		public float RelaxedLat { get; init; }
		public bool IsSliding { get; init; }
	}

	/// <summary>One wheel as the force solve and its telemetry read it.</summary>
	internal readonly struct TireWheelState
	{
		public bool IsGrounded { get; init; }
		public float GripLoad { get; init; }
		public float FreeSpin { get; init; }
		public bool IsSlipping { get; init; }
	}

	/// <summary>Phase B tuning: steer bleeds, slip and assist shape, aligning-torque geometry, telemetry gates.</summary>
	internal readonly struct AxleTireParams
	{
		public SlipAngleParams SlipAngle { get; init; }
		public float PowerSteerBleed { get; init; }
		public float SteeredAxleBleedShare { get; init; }
		public float DecelSteerBleed { get; init; }
		/// <summary>Throttle width over which the lift-off bleed fades in; 0 reproduces the old binary gate.</summary>
		public float LiftBleedBand { get; init; }
		public float DriveInput { get; init; }
		public float SteerInput { get; init; }
		public float ThrottlePedal { get; init; }
		public float BrakeInput { get; init; }
		public float ForwardSpeed { get; init; }
		public int CurrentGear { get; init; }
		public float EngineRpm { get; init; }
		public float IdleRpm { get; init; }
		public float RedlineRpm { get; init; }
		public float SlipReleaseFraction { get; init; }
		public float YawSlipResponse { get; init; }
		public float GripFalloffBand { get; init; }
		/// <summary>Overall scale of the self-aligning moment; 0.001 or less disables it.</summary>
		public float AligningTorqueFactor { get; init; }
		public float CasterTrail { get; init; }
		public float PneumaticTrail { get; init; }
		public float SlipSpeedThreshold { get; init; }
		/// <summary>Gravity magnitude the grip load is expressed in - the telemetry's load gate is a fraction of it.</summary>
		public float Gravity { get; init; }
		public bool SlipAngleTires { get; init; }
		public bool LegacyPacejka { get; init; }
		public bool IsDriven { get; init; }
		public bool IsSteered { get; init; }
		public bool FrontAxleDriven { get; init; }
		/// True while the driver is holding the handbrake: it blocks the decel bleed and the FWD/AWD lift-off
		public bool HandbrakeHeld { get; init; }
		public bool AssistsEnabled { get; init; }
		public DrivingAssistLevel AssistLevel { get; init; }
	}

	/// <summary>Phase B's input: Phase A's result, the differential's outcome, the axle frame, both wheels.</summary>
	internal readonly struct AxleTireInput
	{
		public TireLongitudinalOutput Longitudinal { get; init; }
		/// The differential's delivered drive accel. Added only on a driven axle - an undriven one adds
		public float DeliveredDriveAccel { get; init; }
		public float Overload { get; init; }
		public float KineticBlend { get; init; }
		public float SlideFactor { get; init; }
		public bool IsSliding { get; init; }
		public float RelaxedLat { get; init; }
		public float VLat { get; init; }
		public float VFwd { get; init; }
		public float VLatBody { get; init; }
		public Vector3 FwdDir { get; init; }
		public Vector3 RightDir { get; init; }
		public Vector3 ChassisUp { get; init; }
		public float AxleMass { get; init; }
		public TireWheelState Left { get; init; }
		public TireWheelState Right { get; init; }
	}

	/// <summary>One wheel's telemetry snapshot for the FX, HUD and black-box consumers.</summary>
	internal readonly struct WheelTelemetry
	{
		public float GripBudget { get; init; }
		public float AppliedLongitudinal { get; init; }
		public float AppliedLateral { get; init; }
		public bool IsSlipping { get; init; }
	}

	/// <summary>Everything one axle solve produces. The car writes all of it in one place.</summary>
	internal readonly struct AxleTireOutput
	{
		public float LonAccel { get; init; }
		public float LatAccel { get; init; }
		public float SlideFactor { get; init; }
		public float RelaxedLat { get; init; }
		public bool IsSliding { get; init; }
		public bool HasAligningTorque { get; init; }
		public Vector3 AligningTorque { get; init; }
		public WheelTelemetry LeftTelemetry { get; init; }
		public WheelTelemetry RightTelemetry { get; init; }
	}

/// <summary>
/// The one slide step all three models share: the handbrake floors it on the locked axle, and above the
/// target it recovers at <see cref="SlideStepParams.GripRecoverySeconds"/> - the 0.05f below is the floor
/// of that denominator, not a minimum step.
/// </summary>
	private static float StepSlideFactor( float targetSlide, float currentSlide, in SlideStepParams p )
	{
		if ( p.HandbrakeLocked && p.HandbrakeGripBlend > 0.1f )
			targetSlide = MathF.Max( targetSlide, p.HandbrakeGripBlend );
		return targetSlide >= currentSlide || p.GripRecoverySeconds <= 0f
			? targetSlide
			: MathF.Max( targetSlide, currentSlide - p.DeltaTime / MathF.Max( 0.05f, p.GripRecoverySeconds ) );
	}

/// <summary>
/// Phase A: grip capacity, lateral slip demand, the rolling/plough longitudinal base and the brake
/// accumulator, ending with the drive accel the differential must see. The differential changes the
/// delivered drive, the kinetic blend and both wheels' excess tread speed in between, so the forces are
/// solved on its output and not on the demand.
/// </summary>
	internal static TireLongitudinalOutput PrepareLongitudinal( in TireLongitudinalParams p, in TireLongitudinalInput input )
	{
		// Drive torque for this axle, in acceleration units.
		var driveAccel = p.AxleShare > 0f
			? ( p.EngineTorquePerWheel * p.DriveWheelFactor * p.AxleShare ) / p.DriveRadius * p.GravityCapabilityScale
			: 0f;
		// ---- grip capacity of this axle, acceleration units ----
		var load = input.LeftLoad + input.RightLoad;
		var pressureFactor = MathX.Clamp( 1f - MathF.Abs( p.TirePressure - p.IdealTirePressure ) * p.PressureSensitivity, 0.4f, 1f );
		var looseFactor = p.CollisionLoose > 0f ? MathX.Lerp( 1f, p.CollisionGripMultiplier, p.CollisionLoose ) : 1f;
		var burnoutFactor = p.Burnout && p.IsDriven ? MathX.Clamp( p.BurnoutGripFactor, 0.1f, 1f ) : 1f;
		var gripFactor = p.AxleFriction * pressureFactor * looseFactor * burnoutFactor;
		var rawLeftCap = input.LeftGrounded ? input.LeftLoad * input.LeftSurfaceGrip * gripFactor : 0f;
		var rawRightCap = input.RightGrounded ? input.RightLoad * input.RightSurfaceGrip * gripFactor : 0f;
		var capAccel = rawLeftCap + rawRightCap;
		var latCap = capAccel;
		// Two-way friction circle (Lateral -> Longitudinal coupling): lateral slip reduces longitudinal drive
		// capacity while keeping raw CapAccel (for ABS/braking and Phase B combined-slip ellipse) and latCap unpenalized.
		var latAngle = MathF.Atan2( MathF.Abs( p.VLat ), MathF.Max( MathF.Abs( p.VFwd ), MathF.Max( 60f, p.SlipAngleLowSpeed ) ) );
		var latUsage = MathX.Clamp( MathF.Max( p.CurrentSlideFactor, latAngle / MathF.Max( 0.05f, p.PeakSlipDeg * ( MathF.PI / 180f ) ) ), 0f, 1f );
		var lonFromLat = MathF.Sqrt( MathF.Max( 0.22f, 1f - MathF.Pow( latUsage * MathX.Clamp( p.LateralLonCoupling, 0f, 1f ), 2f ) ) );
		var leftCap = rawLeftCap * lonFromLat;
		var rightCap = rawRightCap * lonFromLat;
		// Handbrake loosens the locked axle sideways so the car CAN swing into a slide - blend-ramped
		// both ways so the engage doesn't snap and the release fades over HandbrakeGripRecovery.
		if ( p.HandbrakeLocked && p.HandbrakeGripBlend > 0f )
			latCap *= MathX.Lerp( 1f, MathX.Clamp( p.HandbrakeGripFraction, 0f, 1f ), p.HandbrakeGripBlend );
		// Lateral demand: the acceleration that removes slip at GripResponse, never more than would kill
		// it this very step, so it cannot cross zero. No per-step full slip cancel: "stiction" here was
		// an impulsive controller that re-excited the springs and rang at rest.
		var slipSpeed = MathF.Abs( p.VLat );
		var demandLat = slipSpeed / p.DeltaTime;
		var wantLat = MathF.Min( slipSpeed * p.GripResponse, demandLat );
		// ---- longitudinal ----
		// The tire model's gravity, not the world's: GripLoad lives in the model's reference units, so
		// dividing by the real static share would read 1.68 at rest and inflate rolling drag to match.
		var loadFraction = MathX.Clamp( load / ( p.Gravity * 0.5f ), 0f, 2f );
		var surfaceDrag = ( input.LeftSurfaceDrag + input.RightSurfaceDrag ) * 0.5f;
		var lonAccel = -MathX.Clamp( p.VFwd, -1f, 1f ) * p.RollingResistance * p.MassRatio * surfaceDrag * loadFraction;
		// Soft ground: the tires sink and push material, resisting in proportion to speed.
		var ploughness = MathX.Clamp( surfaceDrag - 1f, 0f, 1f );
		if ( ploughness > 0.01f && p.SoftGroundDrag > 0f )
			lonAccel -= p.VFwd * p.SoftGroundDrag * ploughness;
		// Brakes: a demand accumulator, capped by ABS in Phase B and applied OPPOSING the axle's travel
		// with a ramp through zero so it can never flip sign at a standstill. Independent of the lateral
		// axis by construction.
		// Two wheels' worth: v1's per-wheel force was BrakeForce x2 x bias, so the axle total is x4.
		var axleBrake = p.BrakeForce * 4f * ( p.IsFrontAxle ? p.BrakeBias : 1f - p.BrakeBias ) * p.GravityCapabilityScale * ( p.GroundedCount * 0.5f );
		var brakeDemand = 0f;
		if ( p.Burnout )
		{
			// Line lock: undriven wheels hold the car; driven wheels are left entirely to the drive
			// force, so the overload - and therefore the spin-up - is theirs alone.
			if ( !p.IsDriven )
				brakeDemand += p.BrakeForce * 2f * p.GravityCapabilityScale * p.BurnoutHoldStrength;
		}
		// Tested against the CAR's travel, not this axle's - wheels inside a spinning car genuinely
		// travel backwards along their own axis while the car still moves forward.
		//
		// SCALED BY THE PEDAL, not switched, and read from BrakeInput rather than DriveInput so a
		// two-pedal input cancelling to zero still asks for brake force.
		//
		// In manual, the brake pedal is ALWAYS a brake in every gear down to 0 u/s (reverse uses ThrottlePedal).
		// In automatic, the brake pedal brakes down to ReverseStillWheelSpeed (8 u/s) and while not in Reverse,
		// closing the old 8..50 u/s (~0.7..4.6 km/h) dead zone where foot braking cut out before ParkHold/Reverse.
		// Capped by |VFwd| / (2 * dt) per axle near standstill so both axles arrest to 0 without sign overshoot.
		else if ( p.BrakeInput > 0.01f && ( p.ManualTransmission || p.CurrentGear >= 0 || p.ForwardSpeed > Car.ReverseStillWheelSpeed ) )
		{
			var pedalBrake = axleBrake * MathX.Clamp( p.BrakeInput, 0f, 1f );
			var stopCap = MathF.Abs( p.VFwd ) / MathF.Max( p.DeltaTime, 0.001f ) * 0.5f;
			brakeDemand += MathF.Min( pedalBrake, stopCap );
		}
		else if ( p.ThrottlePedal > 0.01f && p.IsTravellingBackwards && !( p.ManualTransmission && p.CurrentGear < 0 ) )
		{
			var pedalBrake = axleBrake * MathX.Clamp( p.ThrottlePedal, 0f, 1f );
			var stopCap = MathF.Abs( p.VFwd ) / MathF.Max( p.DeltaTime, 0.001f ) * 0.5f;
			brakeDemand += MathF.Min( pedalBrake, stopCap );
		}
		// Brake-hold: an automatic holds itself when stopped with no input, capped at the hardware's
		// force. NOT during a line lock, whose gas+brake cancels to DriveInput == 0.
		if ( p.AutoBrakeHold && !p.ManualTransmission && !p.BurnoutHeld
			&& MathF.Abs( p.DriveInput ) < 0.01f && MathF.Abs( p.VFwd ) < p.StictionSpeedThreshold )
			brakeDemand += MathF.Min( MathF.Abs( p.VFwd ) / p.DeltaTime * 0.5f, axleBrake );
		// Parking brake while nobody is driving - same hardware as the foot brake, same cap.
		if ( !p.IsPlayerControlled && !p.IsAiControlled )
			brakeDemand += MathF.Min( MathF.Abs( p.VFwd ) / p.DeltaTime * 0.5f, p.BrakeForce * 2f * p.GravityCapabilityScale );
		// Handbrake's longitudinal bite: a share of this axle's capacity, so the slice left for
		// cornering stays predictable at any speed.
		if ( p.HandbrakeLocked && p.HandbrakeHeld )
			brakeDemand += capAccel * MathX.Clamp( p.HandbrakeLockFraction, 0f, 1f ) * p.HandbrakeGripBlend;
		// A locked wheel cannot be driven: the handbrake zeroes the demand before the differential sees
		// it, so the axle coasts on the brake alone. The gate reads the GEAR's sign (neutral counts as
		// forward), not the car's actual direction of travel.
		if ( p.HandbrakeLocked && p.HandbrakeHeld && driveAccel * ( p.CurrentGear < 0 ? -1f : 1f ) > 0f )
			driveAccel = 0f;
		return new TireLongitudinalOutput
		{
			LeftCap = leftCap,
			RightCap = rightCap,
			CapAccel = capAccel,
			LatCap = latCap,
			Load = load,
			SlipSpeed = slipSpeed,
			DemandLat = demandLat,
			WantLat = wantLat,
			BrakeDemand = brakeDemand,
			BaseLonAccel = lonAccel,
			EffectiveDriveAccel = driveAccel
		};
	}

/// <summary>
/// The slip-angle lateral force of one axle, signed along the axle's right. The target
/// reaches <see cref="SlipAngleInput.LatCap"/> at the EFFECTIVE peak and falls to the sliding plateau past
/// it; what is returned is that target after relaxation, clipped to what would remove the slip this step.
/// <see cref="SolveAxleForces"/> calls it for the <c>SlipAngleTires</c> branch and
/// <c>Car.Rally.cs</c>'s <c>SlipAngleLateral</c> forwards to it.
/// </summary>
	internal static SlipAngleOutput SolveSlipAngleLateral( in SlipAngleParams p, in SlipAngleInput input )
	{
		var fwdSpeed = MathF.Abs( input.VFwd );
		var alpha = MathF.Atan2( MathF.Abs( input.VLat ), MathF.Max( fwdSpeed, p.SlipAngleLowSpeed ) );
		var peak = MathF.Max( 0.03f, p.PeakSlipDeg * ( MathF.PI / 180f ) );
		var responseScale = MathX.Clamp( p.GripResponse / 12f, 0.6f, 1.5f );
		var effectivePeak = peak / MathX.Lerp( 1f, responseScale, 0.35f );
		var x = alpha / effectivePeak;
		float mu;
		if ( x <= 1f )
			mu = MathF.Sin( x * MathF.PI * 0.5f );
		else
		{
			var t = MathX.Clamp( ( x - 1f ) / MathF.Max( 0.05f, p.SlipFalloffPeaks ), 0f, 1f );
			mu = MathX.Lerp( 1f, MathX.Clamp( p.KineticGripFraction, 0.3f, 1f ), t * t * ( 3f - 2f * t ) );
		}
		// past the peak: the axle is sliding (paced back down like the velocity model, so FX and assists
		// read alike)
		var targetSlide = x > 1f ? MathX.Clamp( ( x - 1f ) / MathF.Max( 0.05f, p.SlipFalloffPeaks ), 0f, 1f ) : 0f;
		var slideFactor = StepSlideFactor( targetSlide, input.CurrentSlideFactor, p.Slide );
		var isSliding = x > 1.15f || slideFactor > 0.25f;
		var target = -MathF.Sign( input.VLat ) * input.LatCap * mu;
		// relaxation: the force follows the slip over a rolling distance, not instantly
		var relaxed = input.CurrentRelaxedLat;
		var effRelaxLength = p.TyreRelaxationLength / responseScale;
		if ( p.TyreRelaxationLength > 0.01f )
		{
			var blend = 1f - MathF.Exp( -p.Slide.DeltaTime * MathF.Max( fwdSpeed, 120f ) / effRelaxLength );
			relaxed = MathX.Lerp( relaxed, target, blend );
			// Clear force memory faster after a flick, without helping the new lateral slip.
			if ( relaxed * input.VLat > 0f )
				relaxed = MathX.Lerp( relaxed, target, MathF.Min( 1f, blend * 2.5f ) );
		}
		else
			relaxed = target;
		// at a crawl the angle means nothing: hand over to the plain slip damper
		var lowSpeed = MathX.Clamp( fwdSpeed / 120f, 0f, 1f );
		var alignedRelaxed = relaxed * input.VLat > 0f ? 0f : MathF.Abs( relaxed );
		var magnitude = MathX.Lerp( MathF.Min( input.WantLat, input.LatCap ), alignedRelaxed, lowSpeed );
		// only ever against the slip, and never past it in one step
		return new SlipAngleOutput
		{
			LatAccel = -MathF.Sign( input.VLat ) * MathF.Min( magnitude, input.DemandLat ),
			SlideFactor = slideFactor,
			RelaxedLat = relaxed,
			IsSliding = isSliding
		};
	}

/// <summary>
/// Phase B: the axle's two forces, the self-aligning moment and both wheels' telemetry, in the baseline's
/// order - delivered drive first, then the ABS-capped brake (so the ellipse sees the total the car gets),
/// then the model's own slide factor, the ellipse and finally the aligning torque.
/// </summary>
	internal static AxleTireOutput SolveAxleForces( in AxleTireParams p, in AxleTireInput input )
	{
		var lon = input.Longitudinal;
		var lonAccel = lon.BaseLonAccel;
		if ( p.IsDriven )
			lonAccel += input.DeliveredDriveAccel;
		// Phase Э7: ABS modulated by AssistsEnabled and AssistLevel. Casual: 90% straight, yielding to 45%
		// in a corner; Sport: 95% / 60%; Sim or assists off: raw brakes, still capped at CapAccel.
		float absCap;
		if ( !p.AssistsEnabled || p.AssistLevel == DrivingAssistLevel.Sim )
		{
			absCap = lon.CapAccel;
		}
		else
		{
			var latUsage = MathX.Clamp( lon.WantLat / MathF.Max( 1f, lon.LatCap ), 0f, 1f );
			if ( p.AssistLevel == DrivingAssistLevel.Sport )
			{
				absCap = lon.CapAccel * MathX.Lerp( 0.95f, 0.60f, latUsage );
			}
			else
			{
				absCap = lon.CapAccel * MathX.Lerp( 0.90f, 0.45f, latUsage );
			}
		}
		lonAccel += -MathX.Clamp( input.VFwd / 2f, -1f, 1f ) * MathF.Min( lon.BrakeDemand, absCap );
		// ---- lateral ----
		var latCap = lon.LatCap;
		// Arcade power-understeer: full throttle against the traction limit bleeds a fraction of the
		// driven axle's cornering grip, so the car pushes wide.
		if ( p.IsDriven && p.DriveInput > 0.01f && p.PowerSteerBleed > 0f )
		{
			// THE STEERED AXLE KEEPS ITS GRIP: on an all-wheel-drive car the front is driven too, and
			// bleeding it as well took cornering grip away from the axle that has to point the car.
			var bleed = p.PowerSteerBleed;
			if ( p.IsSteered )
				bleed *= MathX.Clamp( p.SteeredAxleBleedShare, 0f, 1f );
			latCap *= 1f - bleed * MathX.Clamp( input.Overload, 0f, 1f );
		}
		// The off-throttle mirror: with the throttle lifted and the engine braking the axle, an open diff
		// lets the axle rotate the car into the corner. Engine braking only reaches a fraction of the
		// accel case's overload, so it is normalized against 0.35. Skipped under the handbrake and near
		// standstill, where "engine braking" is just the idle catch.
		// FADED, NOT SWITCHED: at LiftBleedBand 0 the old binary gates are reproduced exactly.
		if ( p.IsDriven && p.DecelSteerBleed > 0f && lon.EffectiveDriveAccel < -0.01f && !p.HandbrakeHeld )
		{
			var band = MathX.Clamp( p.LiftBleedBand, 0f, 1f );
			// How far off the throttle we are. Braking (negative DriveInput) clamps to fully lifted.
			var lift = band > 0.001f
				? 1f - MathX.Clamp( p.DriveInput / band, 0f, 1f )
				: ( p.DriveInput <= 0.01f ? 1f : 0f );
			// Same treatment for the standstill guard: 200 u/s is not a cliff the car should feel.
			var speedFade = band > 0.001f
				? MathX.Clamp( ( MathF.Abs( p.ForwardSpeed ) - 150f ) / 150f, 0f, 1f )
				: ( MathF.Abs( p.ForwardSpeed ) > 200f ? 1f : 0f );
			var fade = lift * speedFade;
			var bleed = p.DecelSteerBleed;
			if ( p.IsSteered )
				bleed *= MathX.Clamp( p.SteeredAxleBleedShare, 0f, 1f );
			if ( fade > 0f )
				latCap *= 1f - bleed * fade * MathX.Clamp( input.Overload / 0.35f, 0f, 1f );
		}
		// FWD/AWD lift-off rotation: preserve front turn-in and progressively free the rear only when turning in.
		if ( !p.IsSteered && p.FrontAxleDriven && p.DecelSteerBleed > 0f && !p.HandbrakeHeld && p.CurrentGear > 0 )
		{
			var steerGate = MathX.Clamp( ( MathF.Abs( p.SteerInput ) - 0.15f ) / 0.35f, 0f, 1f );
			var band = MathF.Max( 0.25f, MathX.Clamp( p.LiftBleedBand, 0f, 1f ) );
			var lift = 1f - MathX.Clamp( p.ThrottlePedal / band, 0f, 1f );
			var brakeFade = 1f - MathX.Clamp( ( p.BrakeInput - 0.35f ) / 0.40f, 0f, 1f );
			var speedFade = MathX.Clamp( ( MathF.Abs( p.ForwardSpeed ) - 150f ) / 150f, 0f, 1f );
			var fade = lift * brakeFade * speedFade * steerGate;
			if ( fade > 0f )
			{
				var rpmFrac = MathX.Clamp( ( p.EngineRpm - p.IdleRpm ) / MathF.Max( 1f, p.RedlineRpm - p.IdleRpm ), 0f, 1f );
				latCap *= 1f - MathX.Clamp( p.DecelSteerBleed * 0.85f * fade * rpmFrac, 0f, 0.08f );
			}
		}
		// Combined slip uses the current kinetic capacity, so wheelspin cannot restore lateral grip.
		var kineticFrac = MathX.Clamp( p.SlipAngle.KineticGripFraction, 0.3f, 1f );
		var effectiveLonCap = MathF.Max( 1f, lon.CapAccel * MathX.Lerp( 1f, kineticFrac, input.KineticBlend ) );
		var lonUsedFraction = MathX.Clamp( MathF.Abs( lonAccel ) / effectiveLonCap, 0f, 1f );
		var latEllipseFraction = MathF.Sqrt( MathF.Max( 0.04f, 1f - lonUsedFraction * lonUsedFraction ) );
		latCap *= MathF.Max( ArcadeEllipseFloor, MathX.Lerp( 1f, latEllipseFraction, 0.70f ) );
		float appliedLat;
		float latAccel;
		var slideFactor = input.SlideFactor;
		var isSliding = input.IsSliding;
		var relaxedLat = input.RelaxedLat;
		if ( p.SlipAngleTires )
		{
			// F13: slip-angle tyre - already signed and relaxed
			var slip = SolveSlipAngleLateral( p.SlipAngle, new SlipAngleInput
			{
				VLat = input.VLat,
				VFwd = input.VFwd,
				LatCap = latCap,
				DemandLat = lon.DemandLat,
				WantLat = lon.WantLat,
				CurrentSlideFactor = input.SlideFactor,
				CurrentRelaxedLat = input.RelaxedLat
			} );
			slideFactor = slip.SlideFactor;
			isSliding = slip.IsSliding;
			relaxedLat = slip.RelaxedLat;
			latAccel = slip.LatAccel;
			appliedLat = MathF.Abs( latAccel );
		}
		else if ( p.LegacyPacejka )
		{
			// Kinematic slip angle alpha (radians)
			var fwdSpeed = MathF.Abs( input.VFwd );
			var slipAngle = MathF.Atan2( input.VLat, MathF.Max( fwdSpeed, 60f ) );
			var absSlipAngle = MathF.Abs( slipAngle );
			// PACEJKA MAGIC FORMULA (Underground 1/2 "iron on rails" grip)
			const float B = 10.0f;
			const float C = 1.35f;
			const float E = 0.15f;
			var B_alpha = B * absSlipAngle;
			var pacejka = MathF.Sin( C * MathF.Atan( B_alpha - E * ( B_alpha - MathF.Atan( B_alpha ) ) ) );
			// Slide determination: past peak slip angle (~0.16 rad / 9 degrees), progress into slide plateau
			var targetSlide = MathX.Clamp( ( absSlipAngle - 0.16f ) / MathF.Max( 0.1f, p.GripFalloffBand * 0.25f ), 0f, 1f );
			slideFactor = StepSlideFactor( targetSlide, input.SlideFactor, p.SlipAngle.Slide );
			// Effective lateral force: blends between peak rail grip and stable kinetic drift plateau
			var effectiveGripCoeff = MathX.Lerp( MathF.Max( 0f, pacejka ), MathX.Clamp( p.SlipAngle.KineticGripFraction, 0.3f, 1f ), slideFactor );
			var pacejkaLat = latCap * effectiveGripCoeff;
			// Low-speed blend: under 120 units/s crossfade into velocity damper to prevent angle singularity at parking speeds
			var lowSpeedBlend = MathX.Clamp( fwdSpeed / 120f, 0f, 1f );
			appliedLat = MathX.Lerp( lon.WantLat, pacejkaLat, lowSpeedBlend );
			// Split rotation vs translation for yaw settling
			var vCorrect = input.VLatBody + ( input.VLat - input.VLatBody ) * MathX.Clamp( p.YawSlipResponse, 0.1f, 1f );
			if ( MathF.Abs( vCorrect ) < MathF.Abs( input.VLat ) && appliedLat > 0f )
			{
				appliedLat *= MathX.Clamp( MathF.Abs( vCorrect ) / MathF.Max( 0.01f, MathF.Abs( input.VLat ) ), 0.6f, 1f );
			}
			appliedLat = MathF.Min( appliedLat, lon.DemandLat );
			// Slide state for FX (tire smoke, skidmarks) and assists
			var enterCap = input.IsSliding ? latCap * MathX.Clamp( p.SlipReleaseFraction, 0.1f, 1f ) : latCap * 1.10f;
			isSliding = appliedLat > enterCap || slideFactor > 0.35f;
			latAccel = -MathF.Sign( input.VLat ) * appliedLat;
		}
		else
		{
			// TARGET TIRE CORE: constant mu, emergent breakaway, zero Pacejka cliff.
			// Friction circle ceiling: capAccel is the physical limit of tire adhesion.
			appliedLat = MathF.Min( lon.WantLat, latCap );
			// Emergent slide factor and sliding state for telemetry, FX and audio
			var slipOverload = lon.WantLat / MathF.Max( 1f, latCap );
			var targetSlide = slipOverload > 1.0f ? MathX.Clamp( ( slipOverload - 1.0f ) / 0.5f, 0f, 1f ) : 0f;
			slideFactor = StepSlideFactor( targetSlide, input.SlideFactor, p.SlipAngle.Slide );
			isSliding = slipOverload > 1.05f || slideFactor > 0.2f;
			latAccel = -MathF.Sign( input.VLat ) * appliedLat;
		}
		// SELF-ALIGNING TORQUE (Mz = -F_lat * trail): mechanical trail (CasterTrail) on the steered
		// axle plus pneumatic trail (PneumaticTrail) on every axle, projected onto the chassis's up axis.
		var hasAligningTorque = false;
		var aligningTorque = Vector3.Zero;
		if ( p.AligningTorqueFactor > 0.001f )
		{
			float assistScale = 1.0f;
			if ( p.AssistsEnabled )
			{
				assistScale = p.AssistLevel switch
				{
					DrivingAssistLevel.Casual => 1.25f,
					DrivingAssistLevel.Sport => 1.00f,
					_ => 0.85f
				};
			}
			else
			{
				assistScale = 0.85f;
			}
			var mechTrail = p.IsSteered ? p.CasterTrail : 0f;
			var pneuTrail = p.PneumaticTrail * MathX.Clamp( 1f - slideFactor, 0f, 1f );
			var totalTrail = ( mechTrail + pneuTrail ) * p.AligningTorqueFactor * assistScale;
			if ( totalTrail > 0.001f && appliedLat > 0.001f )
			{
				var trailOffset = -input.FwdDir * totalTrail;
				var latForce = input.RightDir * ( latAccel * input.AxleMass );
				var alignTorque = Vector3.Cross( trailOffset, latForce );
				alignTorque = input.ChassisUp * Vector3.Dot( alignTorque, input.ChassisUp );
				aligningTorque = alignTorque;
				hasAligningTorque = true;
			}
		}
		return new AxleTireOutput
		{
			LonAccel = lonAccel,
			LatAccel = latAccel,
			SlideFactor = slideFactor,
			RelaxedLat = relaxedLat,
			IsSliding = isSliding,
			HasAligningTorque = hasAligningTorque,
			AligningTorque = aligningTorque,
			LeftTelemetry = TelemetryFor( input.Left, lon, p, lonAccel, latAccel, isSliding ),
			RightTelemetry = TelemetryFor( input.Right, lon, p, lonAccel, latAccel, isSliding )
		};
	}

/// <summary>
/// One wheel's telemetry: its share of the axle's budget and of the accels applied, plus the visual slip
/// flag (a sideways slide past the threshold OR genuine wheelspin, load-gated and de-bounced by
/// <see cref="AxleTireParams.SlipReleaseFraction"/>). An airborne wheel answers a default, and the car does
/// NOT write it back - a hanging wheel's telemetry stays what it was.
/// </summary>
	private static WheelTelemetry TelemetryFor(
		in TireWheelState wheel, in TireLongitudinalOutput lon, in AxleTireParams p,
		float lonAccel, float latAccel, bool isSliding )
	{
		if ( !wheel.IsGrounded )
			return default;
		var share = wheel.GripLoad / MathF.Max( 1f, lon.Load );
		var release = wheel.IsSlipping ? p.SlipReleaseFraction : 1f;
		// Against the tire model's gravity - GripLoad is expressed in it, so this gate is a fixed
		// fraction of a statically loaded wheel.
		var loaded = wheel.GripLoad > p.Gravity * 0.25f * 0.25f;
		var latSlide = isSliding && lon.SlipSpeed > p.SlipSpeedThreshold * release;
		var wheelspin = wheel.FreeSpin > 150f * release;
		return new WheelTelemetry
		{
			GripBudget = lon.CapAccel * share,
			AppliedLongitudinal = lonAccel * share,
			AppliedLateral = latAccel * share,
			IsSlipping = loaded && ( latSlide || wheelspin )
		};
	}
}
