using System;
using Sandbox;

/// <summary>
/// The pure configuration resolver behind <see cref="CarTuning.Apply"/>: parts and slider positions in,
/// the numbers the car actually runs on out. No <see cref="Car"/>, no scene, no curves, no models - the
/// adapter owns every read of the car, every write back into it, and every array or object it has to
/// touch.
///
/// BITWISE BASELINE FIDELITY: the constants, the operand order and the left-to-right associativity of
/// every product in here are the ones <see cref="CarTuning"/> shipped with. Reordering a multiplication
/// or hoisting one operand out of a chain changes the last bit, which is a behaviour change, not a
/// cleanup.
///
/// WHAT DELIBERATELY STAYS IN THE ADAPTER: gear-set building, ECU/turbo curve shaping, wheel-model
/// measurements, the model tilt and the drag/thrust top-speed solve all read or allocate something that
/// is not a plain number (arrays, GameObjects, Models, the car's own curves). They are config-time work -
/// <see cref="CarTuning.Apply"/> never runs on a fixed tick - and are kept there rather than fed through
/// delegates, so this class stays allocation-free and free of scene knowledge. The numeric parts those
/// helpers depend on - the overdrive step, the width quantiser, the stripped mass - live here.
/// </summary>
internal static class CarConfigResolver
{
	/// <summary>
	/// Everything the drivetrain numbers are solved from: the installed part bands, the slider positions
	/// and the wear multipliers, exactly as authored. Nothing pre-multiplied goes in - <see cref="CarTuning"/>
	/// hands over raw values and this struct's reader owns the product.
	/// </summary>
	internal readonly struct DriveConfigInput
	{
		public float BasePeakTorque { get; init; }
		public float WearTorque { get; init; }

		/// <summary>The three enhance parts' torque multipliers - they stack multiplicatively.</summary>
		public float AirIntakeMultiplier { get; init; }
		public float ExhaustMultiplier { get; init; }
		public float CamshaftMultiplier { get; init; }

		/// <summary>The ECU's tune band and the position within it. The mean is the magnitude the engine is built to.</summary>
		public PartRange EcuTuneRange { get; init; }
		public float EcuTune { get; init; }

		public float BaseRedlineRpm { get; init; }
		public float CamshaftRedlineBonus { get; init; }
		public float SpeedLimiter { get; init; }

		public PartRange TurboPeakBoost { get; init; }
		public float BoostPercent { get; init; }
		public PartRange TurboSpoolTime { get; init; }
		public float SpoolPercent { get; init; }

		public float BaseBrakeForce { get; init; }
		public float BrakePadMultiplier { get; init; }
		public float BrakeRotorMultiplier { get; init; }
		public float BrakePressurePercent { get; init; }
		public float WearBrake { get; init; }

		public PartRange BrakeBiasRange { get; init; }
		public float BrakeBiasPercent { get; init; }

		public float ShiftTime { get; init; }
		public float BaseNeutralRevRate { get; init; }
		public float RevRateMultiplier { get; init; }
		public float BaseEngineBraking { get; init; }
		public float EngineBrakingMultiplier { get; init; }

		/// <summary>The differential's two lock bands and the sliders inside them.</summary>
		public PartRange AccelLock { get; init; }
		public float AccelLockPercent { get; init; }
		public PartRange DecelLock { get; init; }
		public float DecelLockPercent { get; init; }

		public float ReverseGearRatio { get; init; }
		public float FinalDriveRatio { get; init; }
		public PartRange FinalDriveScale { get; init; }
		public float FinalDrivePercent { get; init; }
		public float GearboxEfficiency { get; init; }

		/// <summary>TC is coded into the ECU from the first tier up; the car's own system runs when it is absent.</summary>
		public bool EcuTractionControl { get; init; }
		public float EcuTractionSlipTarget { get; init; }
		public float EcuTractionResponse { get; init; }

		/// <summary>The car's current value, read BEFORE the write - the fallback when the ECU ships no response of its own.</summary>
		public float ExistingTractionResponse { get; init; }
	}

	/// <summary>The drivetrain numbers, one field per write <see cref="CarTuning.Apply"/> makes.</summary>
	internal readonly struct ResolvedDriveConfig
	{
		public float PeakTorque { get; init; }
		public float RedlineRPM { get; init; }
		public float SpeedLimiter { get; init; }
		public float TurboPeakBoost { get; init; }
		public float TurboSpoolTime { get; init; }
		public float BrakeForce { get; init; }
		public float BrakeBias { get; init; }
		public float ShiftDuration { get; init; }
		public float NeutralRevRate { get; init; }
		public float EngineBraking { get; init; }
		public float PowerSteerBleed { get; init; }
		public float LsdLockRatio { get; init; }
		public float LsdDecelLockRatio { get; init; }
		public float DecelSteerBleed { get; init; }
		public float ReverseGearRatio { get; init; }
		public float FinalDriveRatio { get; init; }
		public float DrivetrainEfficiency { get; init; }
		public float TractionSlipTarget { get; init; }
		public float TractionResponse { get; init; }
	}

	/// <summary>
	/// Resolves the drivetrain. Two things are computed once and then reused, in the shipped order: the
	/// engine multiplier - the four-multiplier product (intake x exhaust x cams x the ECU band's value at
	/// the tune mean), which peak torque and peak boost both scale by - and the two lock ratios, each its
	/// part's band at its slider, clamped, from which both the lock value and the grip bleed are read. Every
	/// other figure is written straight from one raw input, and every product keeps the shipped operand
	/// order - re-associating one changes the last bit, which is a behaviour change.
	/// </summary>
	internal static ResolvedDriveConfig ResolveDrive( in DriveConfigInput input )
	{
		var engineMultiplier = input.AirIntakeMultiplier
			* input.ExhaustMultiplier
			* input.CamshaftMultiplier
			* input.EcuTuneRange.Lerp( input.EcuTune );

		// Power-on lock: the band's value, clamped, then mapped onto the corner-exit grip bleed. Forces
		// stay centred on the axle, so the old discontinuous left/right yaw couple does not return.
		var accelLock = MathX.Clamp( input.AccelLock.Lerp( input.AccelLockPercent ), 0f, 1f );

		// Off-throttle lock: the same halved-band mapping, on the side that has no steered-axle guard.
		var decelLock = MathX.Clamp( input.DecelLock.Lerp( input.DecelLockPercent ), 0f, 1f );

		return new ResolvedDriveConfig
		{
			PeakTorque = input.BasePeakTorque * engineMultiplier * input.WearTorque,
			RedlineRPM = input.BaseRedlineRpm + input.CamshaftRedlineBonus,
			SpeedLimiter = input.SpeedLimiter,

			TurboPeakBoost = input.TurboPeakBoost.Lerp( input.BoostPercent ) * engineMultiplier,
			TurboSpoolTime = input.TurboSpoolTime.Lerp( input.SpoolPercent ),

			BrakeForce = input.BaseBrakeForce * input.BrakePadMultiplier * input.BrakeRotorMultiplier * MathX.Lerp( 0.75f, 1.25f, input.BrakePressurePercent ) * input.WearBrake,
			BrakeBias = input.BrakeBiasRange.Lerp( input.BrakeBiasPercent ),

			ShiftDuration = input.ShiftTime,
			NeutralRevRate = input.BaseNeutralRevRate * input.RevRateMultiplier,
			EngineBraking = input.BaseEngineBraking * input.EngineBrakingMultiplier,

			PowerSteerBleed = MathX.Lerp( 0.10f, 0.02f, accelLock ),
			LsdLockRatio = accelLock,

			LsdDecelLockRatio = decelLock,
			DecelSteerBleed = MathX.Lerp( 0.10f, 0.02f, decelLock ),

			ReverseGearRatio = input.ReverseGearRatio,
			FinalDriveRatio = input.FinalDriveRatio * input.FinalDriveScale.Lerp( input.FinalDrivePercent ),
			DrivetrainEfficiency = input.GearboxEfficiency,

			TractionSlipTarget = input.EcuTractionControl ? input.EcuTractionSlipTarget : 0f,
			TractionResponse = input.EcuTractionResponse > 0.5f ? input.EcuTractionResponse : input.ExistingTractionResponse,
		};
	}

	/// <summary>
	/// Everything the chassis numbers are solved from: the suspension/tire/aero bands, the slider
	/// positions, the two tiers that are read as a category rather than as a range, and the wear and
	/// weather multipliers.
	/// </summary>
	internal readonly struct ChassisConfigInput
	{
		public PartRange SpringStiffness { get; init; }
		public float SpringStiffnessPercent { get; init; }
		public float WearSpring { get; init; }

		public PartRange DamperDamping { get; init; }
		public float DamperPercent { get; init; }
		public float WearDamper { get; init; }

		public PartRange AntiRoll { get; init; }
		public float AntiRollPercent { get; init; }

		/// <summary>The three tiers, read as a category: they set the lock ceiling and the chassis tightness.</summary>
		public SpringsTier Springs { get; init; }
		public DampersTier Dampers { get; init; }
		public SwayBarTier SwayBars { get; init; }

		public float BaseMaxSteerAngle { get; init; }
		public float SteerAnglePercent { get; init; }
		public float TireWidthSteerLockMultiplier { get; init; }
		public float SteerSmoothPercent { get; init; }

		public float NitroFlowPercent { get; init; }

		public float TirePeakGrip { get; init; }
		public float TireWidthGripMultiplier { get; init; }
		public float WearGrip { get; init; }
		public float WeatherGrip { get; init; }
		public float GripScale { get; init; }

		public float TireResponse { get; init; }
		public float TireWidthResponseMultiplier { get; init; }
		public float TireKineticGrip { get; init; }

		public float IdealTirePressure { get; init; }
		public float PressureSensitivity { get; init; }
		public PartRange TirePressureRange { get; init; }
		public float TirePressureSetting { get; init; }

		public float BaseRollingResistance { get; init; }
		public float TireWidthRollingResistanceMultiplier { get; init; }

		public PartRange FrontDownforce { get; init; }
		public float FrontAeroAngle { get; init; }
		public PartRange RearDownforce { get; init; }
		public float RearAeroAngle { get; init; }
		public float DownforceScale { get; init; }

		public float BaseDragCoefficient { get; init; }
		public PartRange FrontDrag { get; init; }
		public PartRange RearDrag { get; init; }
		public float WearDrag { get; init; }

		/// <summary>How far each visual model tilts at full angle - degrees for the front, and its negative for the rear.</summary>
		public float FrontMaxVisualTiltDegrees { get; init; }
		public float RearMaxVisualTiltDegrees { get; init; }
	}

	/// <summary>
	/// The chassis numbers, one field per write <see cref="CarTuning.Apply"/> makes. The two drag bands are
	/// folded into <see cref="DragCoefficient"/> here and never leave as separate figures; the aero pitches
	/// are the model rotations, in degrees.
	/// </summary>
	internal readonly struct ResolvedChassisConfig
	{
		public float SpringStrength { get; init; }
		public float SpringDamper { get; init; }
		public float AntiRollStiffness { get; init; }
		public float MaxSteerAngle { get; init; }
		public float SteerSmoothSeconds { get; init; }
		public float NitroForce { get; init; }
		public float NitroDrainRate { get; init; }
		public float TireFriction { get; init; }
		public float GripResponse { get; init; }
		public float KineticGripFraction { get; init; }
		public float IdealTirePressure { get; init; }
		public float PressureSensitivity { get; init; }
		public float TirePressure { get; init; }
		public float RollingResistance { get; init; }
		public float FrontDownforceStrength { get; init; }
		public float RearDownforceStrength { get; init; }
		public float DragCoefficient { get; init; }
		public float FrontAeroPitch { get; init; }
		public float RearAeroPitch { get; init; }
	}

	/// <summary>
	/// Resolves the chassis. Steering lock is the one place where the tier is read as a category: stock
	/// suspension is pinned to the authored figure (there is nothing to adjust), every other tier opens a
	/// range whose ceiling the tier decides, and the width part's foul-the-arch multiplier scales the lot.
	/// </summary>
	internal static ResolvedChassisConfig ResolveChassis( in ChassisConfigInput input )
	{
		var lockCeiling = input.Springs switch
		{
			SpringsTier.Sport => 1.15f,
			SpringsTier.Race => 1.22f,
			SpringsTier.Drift => 1.5f,
			_ => 1f,
		};

		var maxSteerAngle = ( input.Springs == SpringsTier.Stock
			? input.BaseMaxSteerAngle
			: input.BaseMaxSteerAngle * MathX.Lerp( 0.95f, lockCeiling, MathX.Clamp( input.SteerAnglePercent, 0f, 1f ) ) )
			* input.TireWidthSteerLockMultiplier;

		// Nitrous delivery: a car without the bolt-on simply never sees these two written, so they are
		// resolved unconditionally and the adapter decides whether they land.
		var flowMult = MathX.Lerp( 0.75f, 1.35f, MathX.Clamp( input.NitroFlowPercent, 0f, 1f ) );

		// How tightly the chassis is tied down - stiffer springs/dampers/bars take a set sooner. +5%, not
		// +40%: Response also sets where the tire lets go, so a big multiplier narrows the slip window of
		// every compound underneath it.
		var chassisTightness = ( TierTightness( input.Springs ) + TierTightness( input.Dampers )
			+ TierTightness( input.SwayBars ) ) / 3f;

		return new ResolvedChassisConfig
		{
			SpringStrength = input.SpringStiffness.Lerp( input.SpringStiffnessPercent ) * input.WearSpring,
			SpringDamper = input.DamperDamping.Lerp( input.DamperPercent ) * input.WearDamper,
			AntiRollStiffness = input.AntiRoll.Lerp( input.AntiRollPercent ),

			MaxSteerAngle = maxSteerAngle,
			SteerSmoothSeconds = MathX.Lerp( 0.02f, 0.25f, MathX.Clamp( input.SteerSmoothPercent, 0f, 1f ) ),

			NitroForce = 100f * flowMult,
			NitroDrainRate = 0.5f * ( flowMult * 1.15f ),

			TireFriction = input.TirePeakGrip * input.TireWidthGripMultiplier * input.WearGrip * input.WeatherGrip * input.GripScale,
			GripResponse = input.TireResponse * input.TireWidthResponseMultiplier * MathX.Lerp( 1f, 1.05f, chassisTightness ),
			KineticGripFraction = input.TireKineticGrip,

			IdealTirePressure = input.IdealTirePressure,
			PressureSensitivity = input.PressureSensitivity,
			TirePressure = input.TirePressureRange.Clamp( input.TirePressureSetting ),

			// The cost of the width, and the reason the widest fitment is not simply the best one.
			RollingResistance = input.BaseRollingResistance * input.TireWidthRollingResistanceMultiplier,

			FrontDownforceStrength = input.FrontDownforce.Lerp( input.FrontAeroAngle ) * input.DownforceScale,
			RearDownforceStrength = input.RearDownforce.Lerp( input.RearAeroAngle ) * input.DownforceScale,
			DragCoefficient = ( input.BaseDragCoefficient + input.FrontDrag.Lerp( input.FrontAeroAngle ) + input.RearDrag.Lerp( input.RearAeroAngle ) ) * input.WearDrag,

			FrontAeroPitch = input.FrontMaxVisualTiltDegrees * input.FrontAeroAngle,
			RearAeroPitch = -input.RearMaxVisualTiltDegrees * input.RearAeroAngle,
		};
	}

	/// <summary>How tightly a suspension tier ties the chassis down, 0..1 - the "response" axis of a part, as opposed to the spring rate it also sets.</summary>
	private static float TierTightness( SpringsTier t ) => t switch
	{
		SpringsTier.Sport => 0.5f, SpringsTier.Race => 1f, SpringsTier.Drift => 0.7f, _ => 0f,
	};

	private static float TierTightness( DampersTier t ) => t switch
	{
		DampersTier.Sport => 0.5f, DampersTier.Race => 1f, DampersTier.Drift => 0.7f, _ => 0f,
	};

	private static float TierTightness( SwayBarTier t ) => t switch
	{
		SwayBarTier.Sport => 0.5f, SwayBarTier.Race => 1f, SwayBarTier.Drift => 0.7f, _ => 0f,
	};

	/// <summary>The mass after a weight strip, and the fraction that came out (clamped to the half a production car can lose).</summary>
	internal readonly struct ResolvedWeight
	{
		public float RemovedFraction { get; init; }
		public float StrippedMass { get; init; }
	}

	/// <summary>
	/// Kerb mass in, stripped mass out. Every re-apply works from the kerb figure the adapter captured once,
	/// never from the current mass, so repeated applies cannot strip another slice off an already stripped car.
	/// </summary>
	internal static ResolvedWeight ResolveWeight( float rawRemovedFraction, float kerbMass )
	{
		var removed = MathX.Clamp( rawRemovedFraction, 0f, 0.5f );

		return new ResolvedWeight
		{
			RemovedFraction = removed,
			StrippedMass = MathF.Max( 1f, kerbMass * ( 1f - removed ) ),
		};
	}

	/// <summary>
	/// The mass centre's X after a strip: the authored centre walks toward the middle of the wheelbase in
	/// proportion to the weight removed, and no further than it. Layout-agnostic - a front-heavy car moves
	/// back, a rear- or mid-engined one moves forward, and neither is assumed anywhere.
	///
	/// Only the X is resolved: Y and Z are the author's, and the adapter leaves them untouched. The guards
	/// (disabled centring, a car that wants the computed centre, missing axles) belong to the caller, which
	/// captures the authored centre once before calling in here.
	/// </summary>
	internal static float ResolveMassCentreX( float kerbCentreX, float frontForward, float rearForward, float removedFraction, float centringPerMassFraction )
	{
		var middle = ( frontForward + rearForward ) * 0.5f;
		var t = MathX.Clamp( removedFraction * centringPerMassFraction, 0f, 1f );

		return MathX.Lerp( kerbCentreX, middle, t );
	}

	/// <summary>
	/// Average of the sampled wheel widths, snapped to a millimetre grid. 1 unit = 1 inch, so the grid is a
	/// *25.4 round trip; the raw bounding-box measurement jitters a few mm between models and a stable figure
	/// matters more than precision the models cannot support. The caller owns the samples - the Models are
	/// scene assets and never come in here - and answers 0 when there is nothing to measure.
	/// </summary>
	internal static float QuantizeStockWidth( float sum, int count, float quantizeMm )
	{
		var mm = sum / count * 25.4f;
		var step = MathF.Max( 1f, quantizeMm );

		return MathF.Round( mm / step ) * step / 25.4f;
	}

	/// <summary>
	/// The per-gear drop of the overdrives an upgraded gearbox ADDS: 0 lerps to a close 0.85 step, 1 to a
	/// tall 0.60 one. The array that consumes it is built by the adapter, which is where the factory ratios
	/// live.
	/// </summary>
	internal static float OverdriveStep( float spacingPercent )
		=> MathX.Lerp( 0.85f, 0.6f, MathX.Clamp( spacingPercent, 0f, 1f ) );
}
