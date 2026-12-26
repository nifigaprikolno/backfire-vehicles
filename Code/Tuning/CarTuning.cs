using System;
using System.Linq;
using Sandbox;

/// <summary>
/// Fine-tuning sliders for whatever's installed on <see cref="CarParts"/>. Every slider is
/// clamped to the range its installed part allows, then the composed result is pushed into
/// the sibling <see cref="Car"/>'s live fields. The Base* values are the untouched factory
/// figures parts multiply/offset from, so repeated applies never compound. Car keeps working
/// with its own inspector values if this component is removed/disabled - it's a
/// non-destructive overlay, not the source of truth.
/// </summary>
[Title( "Car Tuning" )]
[Category( "Physics" )]
[Icon( "tune" )]
public class CarTuning : Component
{
	[RequireComponent] public Car Car { get; set; }
	[RequireComponent] public CarParts Parts { get; set; }

	// ---- Factory base figures the installed parts modify ----
	[Property, Group( "Base Figures" )] public float BasePeakTorque { get; set; } = 120f;
	[Property, Group( "Base Figures" )] public float BaseRedlineRPM { get; set; } = 6900f;
	[Property, Group( "Base Figures" )] public float BaseBrakeForce { get; set; } = 200f;

	/// <summary>Steering lock the car is built with, degrees. Stock suspension is pinned here; aftermarket geometry is what buys the right to move off it.</summary>
	[Property, Group( "Base Figures" )] public float BaseMaxSteerAngle { get; set; } = 31.5f;
	[Property, Group( "Base Figures" )] public float BaseEngineBraking { get; set; } = 135f;

	/// <summary>
	/// Fallback stock tread width of ONE wheel, in units (inches), used ONLY when an axle has no
	/// tire/rim models to measure - traffic cars and model-less test rigs. Every real car gets its
	/// stock width measured off its own tire models instead (see <see cref="MeasureStockWheelWidth"/>),
	/// so this constant no longer defines the physics for authored cars.
	/// </summary>
	[Property, Group( "Base Figures" )] public float BaseWheelWidth { get; set; } = 8f;

	/// <summary>
	/// Quantization grid, in millimetres, for the stock width measured off the tire models. The raw
	/// bounding-box measurement jitters a few mm between models; averaging the samples onto a 5-10 mm
	/// grid keeps the figure stable and readable instead of chasing model noise the eye can't see.
	/// </summary>
	[Property, Group( "Base Figures" ), Range( 1f, 10f )] public float StockWidthQuantizeMm { get; set; } = 5f;

	/// <summary>
	/// F8 (S&amp;Pace): scales the tyre grip the parts compose (1 = as the catalog says).
	/// The 0.80 calibration was for legacy 850 gravity; approximately 1.30 gives arcade rally grip
	/// under real Earth gravity of 386.22 u/s² (9.81 m/s²), without editing the part tables.
	/// </summary>
	[Property, Group( "Base Figures" ), Range( 0.3f, 2.5f )] public float GripScale { get; set; } = 1f;

	/// <summary>
	/// Multiplier on front and rear downforce composed from aero parts, without raising drag or lowering top speed.
	/// </summary>
	[Property, Group( "Base Figures" ), Range( 0.5f, 3.0f )] public float DownforceScale { get; set; } = 1f;

	/// <summary>Rolling resistance on stock rubber, before the width part's drag multiplier.</summary>
	[Property, Group( "Base Figures" )] public float BaseRollingResistance { get; set; } = 2f;
	[Property, Group( "Base Figures" )] public float BaseNeutralRevRate { get; set; } = 6000f;

	/// <summary>Drag every panel gap/underbody/mirrors etc. contribute before any aero parts are added.</summary>
	[Property, Group( "Base Figures" )] public float BaseDragCoefficient { get; set; } = 0.0000076f;

	// ---- Engine ----

	/// <summary>ECU map position, 0-1 across the installed ECU's tune band. With the stock
	/// locked ECU this does nothing; a Race ECU spans detune (smooth) to overtune (peaky).</summary>
	[Property, Group( "Engine" ), Range( 0f, 1f )] public float EngineTunePercent { get; set; } = 0.5f;

	/// <summary>How much of the installed turbo's peak boost to run, 0-1.</summary>
	[Property, Group( "Engine" ), Range( 0f, 1f )] public float BoostPercent { get; set; } = 0.5f;

	/// <summary>Spool character within the installed turbo's range - 0 quickest, 1 laggiest.</summary>
	[Property, Group( "Engine" ), Range( 0f, 1f )] public float SpoolPercent { get; set; } = 0.5f;

	/// <summary>
	/// F12 (S&Pace): whether the fitted ECU's traction control is coded in. Off, a derestricted map keeps its tune and
	/// drops the TC (a chip flashed in a garage); the car's own <see cref="Car.StockTractionControl"/> still applies.
	/// </summary>
	[Property, Group( "Engine" )] public bool EcuTractionControl { get; set; } = true;

	// ---- Brakes ----

	/// <summary>Brake bias position, 0-1 across the installed bias controller's range
	/// (0 = most rearward it allows, 1 = most forward). Fixed-bias cars ignore this.</summary>
	[Property, Group( "Brakes" ), Range( 0f, 1f )] public float BrakeBiasPercent { get; set; } = 0.5f;

	/// <summary>Hydraulic line brake pressure slider, 0-1 (low pressure to high pressure/instant bite).</summary>
	[Property, Group( "Brakes" ), Range( 0f, 1f )] public float BrakePressurePercent { get; set; } = 0.5f;

	// ---- Suspension ----
	[Property, Group( "Suspension" ), Range( 0f, 1f )] public float SpringStiffnessPercent { get; set; } = 0.5f;
	[Property, Group( "Suspension" ), Range( 0f, 1f )] public float SteerSmoothPercent { get; set; } = 0.5f;

	/// <summary>
	/// Steering lock, as a position within whatever range the fitted suspension allows. Inert on stock
	/// springs - the ceiling there is the factory geometry, and there is nothing to move.
	///
	/// A real lock increase is a suspension part, not a setting: it comes from knuckles, arms and clearance
	/// for the tire to swing into. Tying the available range to the spring tier keeps that honest, and is
	/// why drift hardware reaches far past the rest.
	/// </summary>
	[Property, Group( "Suspension" ), Range( 0f, 1f )] public float SteerAnglePercent { get; set; } = 0.5f;
	[Property, Group( "Suspension" ), Range( 0f, 1f )] public float DamperPercent { get; set; } = 0.5f;
	[Property, Group( "Suspension" ), Range( 0f, 1f )] public float AntiRollPercent { get; set; } = 0.5f;

	// ---- Transmission ----

	/// <summary>Power-on differential lock, 0-1 within the installed diff's range.</summary>
	[Property, Group( "Transmission" ), Range( 0f, 1f )] public float AccelLockPercent { get; set; } = 0.5f;

	/// <summary>Off-throttle/engine-braking differential lock, 0-1 within the installed diff's range.</summary>
	[Property, Group( "Transmission" ), Range( 0f, 1f )] public float DecelLockPercent { get; set; } = 0.5f;

	/// <summary>Final drive position, 0-1 across the installed gearbox's regear band around
	/// <see cref="FinalDriveRatio"/> - low = taller (top speed), high = shorter (acceleration).</summary>
	[Property, Group( "Transmission" ), Range( 0f, 1f )] public float FinalDrivePercent { get; set; } = 0.5f;

	/// <summary>
	/// Spacing of the gears an upgraded gearbox ADDS beyond the factory set (the Street box's
	/// 5th, the Race box's 5th+6th) - factory gears are never touched. 0 = close-ratio: each
	/// added gear drops only ~15%, keeping the engine in its power band for acceleration but
	/// giving up ultimate top speed. 1 = tall overdrives: ~40% drops that stretch the car's
	/// legs on long straights at the cost of a hole in the power band after each shift.
	/// 0.5 approximates a factory-style progression. No effect with the stock gearbox.
	/// </summary>
	[Property, Group( "Transmission" ), Range( 0f, 1f )] public float OverdriveSpacingPercent { get; set; } = 0.5f;

	[Property, Group( "Transmission" )] public float[] GearRatios { get; set; } =
	{
		3.45f, 1.94f, 1.29f, 0.97f,
	};

	[Property, Group( "Transmission" )] public float ReverseGearRatio { get; set; } = 3.17f;

	/// <summary>Base final drive the installed gearbox's regear band multiplies around.</summary>
	[Property, Group( "Transmission" )] public float FinalDriveRatio { get; set; } = 3.9f;

	// ---- Tires ----
	[Property, Group( "Tires" )] public float TirePressure { get; set; } = 30f;

	// ---- Aero ----

	/// <summary>
	/// Autosculpt-style angle for the installed front splitter, 0-1: shallow trades downforce for
	/// top speed, steep trades top speed for front-end grip. No effect with <see cref="FrontAeroTier.None"/> installed.
	/// </summary>
	/// <summary>
	/// How far a weight strip drags the mass centre toward the middle of the wheelbase, expressed per
	/// unit of mass removed. 0 disables the effect entirely and leaves the authored centre alone.
	///
	/// At the default 2, the Full Strip tier - which takes out 20% of the car - moves the centre 40%
	/// of the way to neutral; Interior Strip's 6% moves it 12%. That reads correctly as a reward
	/// ladder: the cheap tier is mostly about weight, the expensive one genuinely changes how the car
	/// turns. Raise it to make the strip a handling part first and a diet second.
	/// </summary>
	[Property, Group( "Chassis" ), Range( 0f, 4f )] public float CgCentringPerMassFraction { get; set; } = 2f;

	[Property, Group( "Aero" ), Range( 0f, 1f )] public float FrontAeroAngle { get; set; } = 0.5f;

	/// <summary>Same trade-off as <see cref="FrontAeroAngle"/>, for the installed rear wing/spoiler.</summary>
	[Property, Group( "Aero" ), Range( 0f, 1f )] public float RearAeroAngle { get; set; } = 0.5f;

	/// <summary>Optional splitter GameObject, tilted live to match <see cref="FrontAeroAngle"/> - the visual half of the Autosculpt feel.</summary>
	[Property, Group( "Aero" )] public GameObject FrontAeroModel { get; set; }

	/// <summary>Optional wing/spoiler GameObject, tilted live to match <see cref="RearAeroAngle"/>.</summary>
	[Property, Group( "Aero" )] public GameObject RearAeroModel { get; set; }

	[Property, Group( "ECU" )] public float[] EcuMapNodes { get; set; } = new float[8];
	[Property, Group( "Turbo" )] public float[] TurboMapNodes { get; set; } = new float[8];

	/// <summary>Nitrous delivery jet flow rate: 0 = endurance/long duration shot, 1 = high-thrust instant burst.</summary>
	[Property, Group( "Nitrous" ), Range( 0f, 1f )] public float NitroFlowPercent { get; set; } = 0.5f;

	protected override void OnAwake() => Apply();

	// OnStart runs after EVERY component's OnAwake - by then Car has initialized its torque and
	// boost curves (its own OnAwake), so the top-speed estimate is computed from real data. The
	// OnAwake apply above may run before Car's and see empty curves; it skips the estimate then.
	protected override void OnStart() => Apply();

	protected override void OnValidate() => Apply();

	// Last-applied part tiers: when a slot CHANGES, its sliders snap to the new tier's
	// recommended defaults (solid, deliberately not maxed - headroom stays for hand-tuning).
	// SERIALIZED (hidden) on purpose: plain fields reset to null on every hot-reload, and the
	// first Apply after a recompile is usually the very one the user's part swap triggered -
	// the "adopt current state" pass was swallowing exactly that swap. Persisted, adoption
	// happens once in the component's lifetime and every later swap is detected reliably.
	[Property, Hide] public bool TierTrackingInitialized { get; set; }
	[Property, Hide] public TurboTier LastTurbo { get; set; }
	[Property, Hide] public EcuTier LastEcu { get; set; }
	[Property, Hide] public GearboxTier LastGearbox { get; set; }
	[Property, Hide] public DifferentialTier LastDifferential { get; set; }
	[Property, Hide] public SpringsTier LastSprings { get; set; }
	[Property, Hide] public DampersTier LastDampers { get; set; }
	[Property, Hide] public SwayBarTier LastSwayBars { get; set; }
	[Property, Hide] public TireCompound LastTires { get; set; }
	[Property, Hide] public BrakeBiasTier LastBrakeBias { get; set; }
	[Property, Hide] public FrontAeroTier LastFrontAero { get; set; }
	[Property, Hide] public RearAeroTier LastRearAero { get; set; }

	/// <summary>
	/// F7 (S&Pace): wear multipliers (1 = like new) a game's condition system sets; <see cref="Apply"/> folds them in.
	/// They never touch the authored base figures, so repairing is just setting them back to 1.
	/// </summary>
	[Hide] public float WearTorque { get; set; } = 1f;
	[Hide] public float WearBrake { get; set; } = 1f;
	[Hide] public float WearGrip { get; set; } = 1f;

	/// <summary>F9 (S&Pace): grip multiplier from the weather (1 = dry). Set by the stage atmosphere; not authored.</summary>
	[Hide] public float WeatherGrip { get; set; } = 1f;
	[Hide] public float WearDamper { get; set; } = 1f;

	/// <summary>F10 (S&Pace): drag multiplier from body damage (torn-off and flapping panels, 1 = intact). Set by the game.</summary>
	[Hide] public float WearDrag { get; set; } = 1f;

	/// <summary>F23 (S&Pace): spring rate multiplier from wear (1 = like new): sagging springs. Set by the game.</summary>
	[Hide] public float WearSpring { get; set; } = 1f;

	/// <summary>Recomputes every effective value from the current parts + sliders and writes them into <see cref="Car"/>.</summary>
	public void Apply()
	{
		if ( Car is null || Parts is null )
			return;

		ApplyTierDefaults();

		// ---- RESOLVE FIRST, WRITE SECOND. The tier defaults above have already snapped the sliders, so
		// the resolver below sees the values this Apply will actually use; it reads parts, sliders and
		// wear multipliers only - no field this method is about to write - so the two calls are a single
		// pass over the configuration and everything after them is one readable list of what lands on
		// the car, in the order the car expects it. ----
		var ecuNodes = CurveNodes( EcuMapNodes );
		var ecuTune = ecuNodes is null ? EngineTunePercent : ecuNodes.Average();

		var drive = CarConfigResolver.ResolveDrive( BuildDriveConfigInput( ecuTune ) );
		var chassis = CarConfigResolver.ResolveChassis( BuildChassisConfigInput() );

		// ---- Engine. The ECU map is the curve editor's nodes shaped around their own mean; the
		// magnitude the engine was built to is already inside drive.PeakTorque. ----
		Car.SetEcuMap( ShapeAround( ecuNodes, Parts.EcuData.TuneRange, ecuTune ) );

		Car.PeakTorque = drive.PeakTorque;
		Car.RedlineRPM = drive.RedlineRPM;
		Car.SpeedLimiter = drive.SpeedLimiter;

		Car.TurboPeakBoost = drive.TurboPeakBoost;
		Car.TurboSpoolTime = drive.TurboSpoolTime;

		// The turbo curve is a pure SHAPE: BoostPercent already owns the magnitude, so the nodes
		// are normalised to their own mean before Car sees them.
		Car.SetTurboMap( NormalisedShape( CurveNodes( TurboMapNodes ) ) );

		// ---- Brakes: pad and rotor multipliers stack; bias comes from the controller's band ----
		Car.BrakeForce = drive.BrakeForce;
		Car.BrakeBias = drive.BrakeBias;

		// ---- Transmission. Lock drives the per-wheel torque split in Car.Differential as well as the
		// corner-exit grip bleed; forces stay centred on the axle, so the old discontinuous left/right
		// yaw couple does not return. Apply owns both values and overrides component defaults.
		//
		// The off-throttle side has no steered-axle guard - it takes its full cut out of the very axle
		// doing the steering every time the driver lifts - which is why the decel band matters more. ----
		Car.ShiftDuration = drive.ShiftDuration;
		Car.NeutralRevRate = drive.NeutralRevRate;
		Car.EngineBraking = drive.EngineBraking;

		Car.PowerSteerBleed = drive.PowerSteerBleed;
		Car.LsdLockRatio = drive.LsdLockRatio;
		Car.LsdDecelLockRatio = drive.LsdDecelLockRatio;
		Car.DecelSteerBleed = drive.DecelSteerBleed;

		// The gear SET is built here: it copies and extends an array, which is config-time work and has
		// no business in the numeric resolver. The added gears' step is resolved there.
		Car.GearRatios = BuildGearSet( GearRatios, Parts.GearboxData.MinGearCount, OverdriveSpacingPercent );
		Car.ReverseGearRatio = drive.ReverseGearRatio;
		Car.FinalDriveRatio = drive.FinalDriveRatio;
		Car.DrivetrainEfficiency = drive.DrivetrainEfficiency;

		// TRACTION CONTROL comes with the ECU, from the first tier up. The stock map supplies none,
		// which leaves whatever the car itself came with (Car.StockTractionControl) in charge.
		Car.TractionSlipTarget = drive.TractionSlipTarget;
		Car.TractionResponse = drive.TractionResponse;

		// ---- Suspension: springs/dampers/sway bars are independent parts now. Steering lock is stock-
		// pinned on stock springs and tier-ceilinged on everything else - see CarConfigResolver. ----
		Car.SpringStrength = chassis.SpringStrength;
		Car.SpringDamper = chassis.SpringDamper;
		Car.AntiRollStiffness = chassis.AntiRollStiffness;

		Car.MaxSteerAngle = chassis.MaxSteerAngle;

		// Steering filter / rack smoothing: 0 = 0.02s direct keyboard/wheel, 1 = 0.25s progressive
		Car.SteerSmoothSeconds = chassis.SteerSmoothSeconds;

		// ---- Nitrous ---- (a bolt-on component now; a car without one simply has no nitro)
		if ( Car.Nitro.IsValid() )
		{
			Car.Nitro.Force = chassis.NitroForce;
			Car.Nitro.DrainRate = chassis.NitroDrainRate;
		}

		// ---- Tires ----
		Car.TireFriction = chassis.TireFriction;
		Car.GripResponse = chassis.GripResponse;
		Car.KineticGripFraction = chassis.KineticGripFraction;

		Car.IdealTirePressure = chassis.IdealTirePressure;
		Car.PressureSensitivity = chassis.PressureSensitivity;
		Car.TirePressure = chassis.TirePressure;

		Car.RollingResistance = chassis.RollingResistance;

		// Physical width: the axles carry it (skidmarks read CarAxle.WheelWidth) and the wheel
		// models are scaled across their axle so the fitment is visible from outside the car.
		var widthScale = Parts.TireWidthData.WidthScale;
		ApplyTireWidth( Car.FrontAxle, widthScale );
		ApplyTireWidth( Car.RearAxle, widthScale );

		// ---- Aero ----
		Car.FrontDownforceStrength = chassis.FrontDownforceStrength;
		Car.RearDownforceStrength = chassis.RearDownforceStrength;
		Car.DragCoefficient = chassis.DragCoefficient;

		TiltAeroModel( FrontAeroModel, chassis.FrontAeroPitch );
		TiltAeroModel( RearAeroModel, chassis.RearAeroPitch );

		// MaxSpeed is the BUILD's actual top speed, recomputed from the same math the drivetrain
		// runs - not a hardcoded constant. Everything that reads Speed/MaxSpeed (steering taper,
		// downforce curve, FOV kick) then scales to this car's real ceiling: a limiter-bound
		// stock car reaches full steering taper exactly at its 160 km/h wall, and a 340 km/h
		// build keeps tapering all the way up instead of saturating halfway.
		//
		// This one stays here rather than in the resolver: it bisects the car's live curves and
		// gearing, and it MUST run after every write above.
		var estimated = EstimateTopSpeed();
		if ( estimated > 0f )
			Car.MaxSpeed = estimated;

		ApplyWeightReduction();

		// Game-authored custom parts ride on top of everything above - applied HERE, at the end of
		// the one method that overwrites the Car, so their modifiers survive every re-apply.
		Components.Get<CarCustomParts>()?.ApplyModifiers( Car );
	}

	/// <summary>
	/// The drivetrain half of the configuration boundary: part bands, slider positions and wear
	/// multipliers, read straight off <see cref="Parts"/>. It performs no arithmetic - every product belongs
	/// to <see cref="CarConfigResolver"/> - and writes nothing: the one car value read is the current
	/// traction response, which the resolver needs as the fallback when the ECU ships none of its own.
	/// </summary>
	CarConfigResolver.DriveConfigInput BuildDriveConfigInput( float ecuTune )
	{
		return new CarConfigResolver.DriveConfigInput
		{
			BasePeakTorque = BasePeakTorque,
			WearTorque = WearTorque,
			AirIntakeMultiplier = Parts.AirIntakeData.TorqueMultiplier,
			ExhaustMultiplier = Parts.ExhaustData.TorqueMultiplier,
			CamshaftMultiplier = Parts.CamshaftData.TorqueMultiplier,
			EcuTuneRange = Parts.EcuData.TuneRange,
			EcuTune = ecuTune,
			BaseRedlineRpm = BaseRedlineRPM,
			CamshaftRedlineBonus = Parts.CamshaftData.RedlineBonus,
			SpeedLimiter = Parts.EcuData.SpeedLimiter,
			TurboPeakBoost = Parts.TurboData.PeakBoost,
			BoostPercent = BoostPercent,
			TurboSpoolTime = Parts.TurboData.SpoolTime,
			SpoolPercent = SpoolPercent,
			BaseBrakeForce = BaseBrakeForce,
			BrakePadMultiplier = Parts.BrakePadData.ForceMultiplier,
			BrakeRotorMultiplier = Parts.BrakeRotorData.ForceMultiplier,
			BrakePressurePercent = BrakePressurePercent,
			WearBrake = WearBrake,
			BrakeBiasRange = Parts.BrakeBiasData.BiasRange,
			BrakeBiasPercent = BrakeBiasPercent,
			ShiftTime = Parts.ClutchData.ShiftTime,
			BaseNeutralRevRate = BaseNeutralRevRate,
			RevRateMultiplier = Parts.FlywheelData.RevRateMultiplier,
			BaseEngineBraking = BaseEngineBraking,
			EngineBrakingMultiplier = Parts.FlywheelData.EngineBrakingMultiplier,
			AccelLock = Parts.DifferentialData.AccelLock,
			AccelLockPercent = AccelLockPercent,
			DecelLock = Parts.DifferentialData.DecelLock,
			DecelLockPercent = DecelLockPercent,
			ReverseGearRatio = ReverseGearRatio,
			FinalDriveRatio = FinalDriveRatio,
			FinalDriveScale = Parts.GearboxData.FinalDriveScale,
			FinalDrivePercent = FinalDrivePercent,
			GearboxEfficiency = Parts.GearboxData.Efficiency,
			EcuTractionControl = EcuTractionControl,
			EcuTractionSlipTarget = Parts.EcuData.TractionSlipTarget,
			EcuTractionResponse = Parts.EcuData.TractionResponse,
			ExistingTractionResponse = Car.TractionResponse,
		};
	}

	/// <summary>
	/// The chassis half of the configuration boundary: suspension, tire and aero bands, their slider
	/// positions, the three tiers that are read as categories, and the wear/weather multipliers. Same rules
	/// as the drive builder - reads only, no arithmetic, no writes.
	/// </summary>
	CarConfigResolver.ChassisConfigInput BuildChassisConfigInput()
	{
		var tire = Parts.TireData;
		var width = Parts.TireWidthData;

		return new CarConfigResolver.ChassisConfigInput
		{
			SpringStiffness = Parts.SpringsData.Stiffness,
			SpringStiffnessPercent = SpringStiffnessPercent,
			WearSpring = WearSpring,
			DamperDamping = Parts.DampersData.Damping,
			DamperPercent = DamperPercent,
			WearDamper = WearDamper,
			AntiRoll = Parts.SwayBarData.AntiRoll,
			AntiRollPercent = AntiRollPercent,
			Springs = Parts.Springs,
			Dampers = Parts.Dampers,
			SwayBars = Parts.SwayBars,
			BaseMaxSteerAngle = BaseMaxSteerAngle,
			SteerAnglePercent = SteerAnglePercent,
			TireWidthSteerLockMultiplier = width.SteerLockMultiplier,
			SteerSmoothPercent = SteerSmoothPercent,
			NitroFlowPercent = NitroFlowPercent,
			TirePeakGrip = tire.PeakGrip,
			TireWidthGripMultiplier = width.GripMultiplier,
			WearGrip = WearGrip,
			WeatherGrip = WeatherGrip,
			GripScale = GripScale,
			TireResponse = tire.Response,
			TireWidthResponseMultiplier = width.ResponseMultiplier,
			TireKineticGrip = tire.KineticGrip,
			IdealTirePressure = tire.IdealTirePressure,
			PressureSensitivity = tire.PressureSensitivity,
			TirePressureRange = tire.TirePressure,
			TirePressureSetting = TirePressure,
			BaseRollingResistance = BaseRollingResistance,
			TireWidthRollingResistanceMultiplier = width.RollingResistanceMultiplier,
			FrontDownforce = Parts.FrontAeroData.Downforce,
			FrontAeroAngle = FrontAeroAngle,
			RearDownforce = Parts.RearAeroData.Downforce,
			RearAeroAngle = RearAeroAngle,
			DownforceScale = DownforceScale,
			BaseDragCoefficient = BaseDragCoefficient,
			FrontDrag = Parts.FrontAeroData.Drag,
			RearDrag = Parts.RearAeroData.Drag,
			WearDrag = WearDrag,
			FrontMaxVisualTiltDegrees = Parts.FrontAeroData.MaxVisualTiltDegrees,
			RearMaxVisualTiltDegrees = Parts.RearAeroData.MaxVisualTiltDegrees,
		};
	}

	/// <summary>
	/// The car's weight as it left the factory, captured once. Every re-apply works from THIS rather
	/// than from the current mass - otherwise each Apply would strip another slice off an already
	/// stripped car and the Golf would end up lighter than its own wheels within a few slider drags.
	/// The same trap CarCustomParts documents for its mass deltas.
	/// </summary>
	float kerbMass;

	// The AUTHORED mass centre, captured once so the strip's centring is computed from a fixed base
	// rather than from wherever the last Apply left it - see CentreMassWithStrip.
	Vector3 kerbCentre;
	bool kerbCentreCaptured;

	/// <summary>
	/// Take the removed weight out of the Rigidbody.
	///
	/// Mass is the one value that does not need a matching tweak anywhere else: HOLDING forces
	/// (suspension, tires) scale with real weight by construction, and CAPABILITY forces (engine,
	/// brakes, nitro, drag) are written against <see cref="Car.ReferenceMass"/> and divided by the
	/// live mass through <see cref="Car.MassRatio"/>. So a lighter car accelerates, stops and turns
	/// better from this single number, exactly as it should - and nothing has to be re-tuned to
	/// make that true.
	/// </summary>
	void ApplyWeightReduction()
	{
		if ( Car?.Rigidbody is null || !Car.Rigidbody.IsValid() )
			return;

		if ( kerbMass <= 0f )
		{
			kerbMass = Car.Rigidbody.MassOverride > 0f
				? Car.Rigidbody.MassOverride
				: Car.Rigidbody.Mass;
		}

		if ( kerbMass <= 0f )
			return;

		var weight = CarConfigResolver.ResolveWeight( Parts.WeightData?.MassRemovedFraction ?? 0f, kerbMass );
		StrippedMass = weight.StrippedMass;
		Car.Rigidbody.MassOverride = StrippedMass;

		CentreMassWithStrip( weight.RemovedFraction );
	}

	/// <summary>
	/// A strip does not just make the car lighter, it makes it more BALANCED - so the mass centre
	/// walks toward the middle of the wheelbase in proportion to the weight removed.
	///
	/// WHY THIS IS THE HONEST BEHAVIOUR. Weight comes out of a car where the weight IS: the interior,
	/// the dash, the sound deadening, the glass - and on any road car that mass is concentrated toward
	/// the heavy end, which is the same end the engine sits over. Removing it therefore does two
	/// things, and the tier used to model only the first. The second is the one a driver feels: a
	/// nose-heavy front-driver stops asking its front axle to carry 62% of the car through every
	/// corner, and the light end finally gets some load to grip with.
	///
	/// LAYOUT-AGNOSTIC BY CONSTRUCTION. The target is the midpoint between the axles, so a front-heavy
	/// car's centre moves BACK and a rear- or mid-engined car's moves FORWARD - both toward neutral,
	/// with no assumption anywhere about which end is heavy. Nothing else has to know: the tyre model
	/// reads load per wheel, and load per wheel is what moving the centre changes.
	///
	/// Idempotent, because Apply() runs on every Awake and OnValidate: the AUTHORED centre is captured
	/// once and every result is computed from that, so repeated calls cannot walk the car's balance
	/// away one Apply at a time. And it stays out of the way of a car that deliberately uses the
	/// solver's own computed centre - those keep it.
	/// </summary>
	void CentreMassWithStrip( float removed )
	{
		if ( CgCentringPerMassFraction <= 0f )
			return;
		if ( !Car.Rigidbody.OverrideMassCenter )
			return;   // this car wants the computed centre - do not start overriding it
		if ( Car.FrontAxle is null || Car.RearAxle is null )
			return;

		if ( !kerbCentreCaptured )
		{
			kerbCentre = Car.Rigidbody.MassCenterOverride;
			kerbCentreCaptured = true;
		}

		// Only the X moves - Y and Z are the author's. The arithmetic lives in the resolver; the
		// guards above and the once-captured authored centre stay here, where the car is read.
		var centre = kerbCentre;
		centre.x = CarConfigResolver.ResolveMassCentreX( kerbCentre.x, Car.FrontAxle.PositionForward,
			Car.RearAxle.PositionForward, removed, CgCentringPerMassFraction );
		Car.Rigidbody.MassCenterOverride = centre;
	}

	/// <summary>Kerb weight, and the weight after the strip but BEFORE any custom part's mass delta.
	/// <see cref="CarCustomParts"/> adds to this rather than to a base of its own, so changing the
	/// weight tier with custom parts fitted does what it says.</summary>
	public float FactoryMass => kerbMass;
	public float StrippedMass { get; private set; }

	/// <summary>What the car actually weighs right now, custom parts included - the garage readout.</summary>
	public float CurrentMass => Car?.Rigidbody.IsValid() == true ? Car.Rigidbody.Mass : 0f;

	/// <summary>
	/// Solves the drag/thrust equilibrium per gear with the exact runtime model (torque and
	/// boost curves, gearing, drivetrain efficiency, redline) and returns the best gear's top
	/// speed, capped by the installed ECU's speed limiter. Mass cancels: thrust and drag are
	/// both capability forces scaled by MassRatio. Returns 0 if the curves aren't initialized
	/// yet (Car.OnAwake order) - caller keeps the previous MaxSpeed in that case.
	/// </summary>
	float EstimateTopSpeed()
	{
		if ( Car.TorqueCurve.Length == 0 || Car.GearRatios is null || Car.GearRatios.Length == 0 )
			return 0f;

		var radius = Car.RearAxle?.WheelRadius > 0f ? Car.RearAxle.WheelRadius : 11.3f;
		if ( Car.FrontAxle?.IsDriven == true && Car.FrontAxle.WheelRadius > 0f )
			radius = Car.FrontAxle.WheelRadius;

		var best = 0f;

		foreach ( var gear in Car.GearRatios )
		{
			var reduction = gear * Car.FinalDriveRatio;
			if ( reduction <= 0.01f )
				continue;

			// Highest speed this gear can spin to at redline; equilibrium can't exceed it.
			var redlineSpeed = Car.RedlineRPM / ( reduction * 60f / ( MathF.PI * 2f ) ) * radius;

			// Bisect thrust(v) - drag(v) over the gear's usable range.
			float lo = 50f, hi = redlineSpeed;

			if ( Thrust( hi, reduction, radius ) > Drag( hi ) )
			{
				// Gear hits redline before drag wins - redline IS this gear's top speed.
				best = MathF.Max( best, redlineSpeed );
				continue;
			}

			for ( var i = 0; i < 24; i++ )
			{
				var mid = ( lo + hi ) * 0.5f;
				if ( Thrust( mid, reduction, radius ) > Drag( mid ) )
					lo = mid;
				else
					hi = mid;
			}

			best = MathF.Max( best, lo );
		}

		if ( Car.SpeedLimiter > 0f )
			best = MathF.Min( best, Car.SpeedLimiter );

		return best;
	}

	float Thrust( float speed, float reduction, float radius )
	{
		var rpm = speed / radius * reduction * ( 60f / ( MathF.PI * 2f ) );
		if ( rpm > Car.RedlineRPM )
			return 0f;

		var rpmFraction = MathX.Clamp( ( rpm - Car.IdleRPM ) / MathF.Max( 1f, Car.RedlineRPM - Car.IdleRPM ), 0f, 1f );
		var crank = Car.CrankTorqueAt( rpm );

		return crank * reduction * Car.DrivetrainEfficiency / radius;
	}

	float Drag( float speed ) => Car.DragCoefficient * speed * speed;

	/// <summary>
	/// Snaps sliders to the incoming tier's recommended defaults when a part slot changes -
	/// see the LastX properties' comment for the adopt-don't-stomp rule on first Apply. Values are
	/// intentionally in the 0.55-0.8 band: better than the generic 0.5 midpoint the moment the
	/// part bolts on, but never the maxed setting - the top of each range stays a reward for
	/// opening the tuning menu.
	/// </summary>
	void ApplyTierDefaults()
	{
		if ( !TierTrackingInitialized )
		{
			Log.Info( "[Tuning] Tier tracking initialized (adopting current parts - defaults apply from the NEXT part swap)" );
			TierTrackingInitialized = true;
			LastTurbo = Parts.Turbo;
			LastEcu = Parts.Ecu;
			LastGearbox = Parts.Gearbox;
			LastDifferential = Parts.Differential;
			LastSprings = Parts.Springs;
			LastDampers = Parts.Dampers;
			LastSwayBars = Parts.SwayBars;
			LastTires = Parts.Tires;
			LastBrakeBias = Parts.BrakeBiasController;
			LastFrontAero = Parts.FrontAero;
			LastRearAero = Parts.RearAero;
			return;
		}

		if ( Parts.Turbo != LastTurbo )
		{
			Log.Info( $"[Tuning] Turbo {LastTurbo} -> {Parts.Turbo}: BoostPercent/SpoolPercent snapped to tier defaults" );
			BoostPercent = Parts.Turbo switch
			{
				TurboTier.Stage1 => 0.7f,
				TurboTier.Stage2 => 0.75f,
				TurboTier.Stage3 => 0.8f,
				_ => 0.5f,
			};
			// Default spool leans responsive; laggier = more peak is the manual trade.
			SpoolPercent = Parts.Turbo == TurboTier.Stage3 ? 0.5f : 0.35f;
			LastTurbo = Parts.Turbo;
		}

		if ( Parts.Ecu != LastEcu )
		{
			EngineTunePercent = Parts.Ecu switch
			{
				EcuTier.Sport => 0.75f,
				EcuTier.Race => 0.8f,
				_ => 0.5f,
			};
			LastEcu = Parts.Ecu;
		}

		if ( Parts.Gearbox != LastGearbox )
		{
			// Slightly short final for punch, moderately tall added overdrives for the top end.
			FinalDrivePercent = Parts.Gearbox == GearboxTier.Stock ? 0.5f : 0.6f;
			OverdriveSpacingPercent = Parts.Gearbox switch
			{
				GearboxTier.StreetFiveSpeed => 0.55f,
				GearboxTier.RaceSixSpeed => 0.6f,
				_ => 0.5f,
			};
			LastGearbox = Parts.Gearbox;
		}

		if ( Parts.Differential != LastDifferential )
		{
			AccelLockPercent = Parts.Differential switch
			{
				DifferentialTier.Sport => 0.6f,
				DifferentialTier.Race => 0.7f,
				DifferentialTier.DriftSpec => 0.8f,
				_ => 0.5f,
			};
			DecelLockPercent = Parts.Differential switch
			{
				DifferentialTier.Sport => 0.5f,
				DifferentialTier.Race => 0.55f,
				DifferentialTier.DriftSpec => 0.7f,
				_ => 0.5f,
			};
			LastDifferential = Parts.Differential;
		}

		if ( Parts.Springs != LastSprings )
		{
			SpringStiffnessPercent = Parts.Springs == SpringsTier.Stock ? 0.5f : 0.6f;

			// Fitting suspension should not silently rewrite the steering: land mid-range, where the car
			// keeps roughly the lock it had, and leave going further as the driver's decision. Drift
			// hardware is the exception - reaching for it IS the reason to fit it.
			SteerAnglePercent = Parts.Springs == SpringsTier.Drift ? 0.75f : 0.35f;

			LastSprings = Parts.Springs;
		}

		if ( Parts.Dampers != LastDampers )
		{
			DamperPercent = Parts.Dampers == DampersTier.Stock ? 0.5f : 0.6f;
			LastDampers = Parts.Dampers;
		}

		if ( Parts.SwayBars != LastSwayBars )
		{
			AntiRollPercent = Parts.SwayBars == SwayBarTier.Stock ? 0.5f : 0.6f;
			LastSwayBars = Parts.SwayBars;
		}

		if ( Parts.Tires != LastTires )
		{
			// A fresh set of tires arrives at its compound's ideal pressure.
			TirePressure = Parts.TireData.IdealTirePressure;
			LastTires = Parts.Tires;
		}

		if ( Parts.BrakeBiasController != LastBrakeBias )
		{
			// Adjustable controllers default slightly front-biased - safe under panic braking.
			BrakeBiasPercent = Parts.BrakeBiasController == BrakeBiasTier.Fixed ? 0.5f : 0.6f;
			LastBrakeBias = Parts.BrakeBiasController;
		}

		if ( Parts.FrontAero != LastFrontAero )
		{
			FrontAeroAngle = Parts.FrontAero == FrontAeroTier.None ? 0.5f : 0.55f;
			LastFrontAero = Parts.FrontAero;
		}

		if ( Parts.RearAero != LastRearAero )
		{
			RearAeroAngle = Parts.RearAero == RearAeroTier.None ? 0.5f : 0.55f;
			LastRearAero = Parts.RearAero;
		}
	}

	/// <summary>
	/// The car's factory gear set, extended with overdrive gears if the installed gearbox
	/// guarantees more than the car has. The per-gear drop of the ADDED gears comes from
	/// <paramref name="spacingPercent"/> (see <see cref="OverdriveSpacingPercent"/>): 0 lerps to
	/// a close 0.85 step, 1 to a tall 0.60 step, 0.5 lands near a typical factory progression
	/// (~0.73 - a 4-speed's 1.29 -> 0.97 continues to ~0.70 for 5th, ~0.51 for 6th at default).
	/// Factory gears are copied untouched; always returns a fresh array so the tuning
	/// component's own array is never mutated.
	/// </summary>
	/// <summary>
	/// Measures the axle's STOCK tread width off its own tire models - the figure the width part
	/// then scales, so a narrow city car and a wide-bodied muscle car start from their real rubber
	/// instead of one shared constant.
	///
	/// A wheel is a disc: two bounds axes carry the diameter and ONE (the smallest) carries the
	/// width, so the measurement takes the smallest axis rather than a named one - it does not
	/// depend on how the importer orients the mesh. The tire models are the source (the rims run
	/// narrower and are only a fallback); left and right are authored separately, so both are
	/// sampled and averaged. The average is then snapped to a millimetre grid (see
	/// <see cref="StockWidthQuantizeMm"/>) - the raw bounding box jitters a few mm between models,
	/// and a stable figure matters more than precision the models can't actually support.
	///
	/// Returns 0 when the axle has no models at all, so the caller can fall back to
	/// <see cref="BaseWheelWidth"/>. Safe to call on every Apply: the source is the immutable Model
	/// assets, never the axle's own last result, so repeated applies never compound.
	/// </summary>
	float MeasureStockWheelWidth( CarAxle axle )
	{
		float sum = 0f;
		var count = 0;

		if ( axle.LeftTireModel is not null )
		{
			sum += ModelWidthAxis( axle.LeftTireModel );
			count++;
		}

		if ( axle.RightTireModel is not null )
		{
			sum += ModelWidthAxis( axle.RightTireModel );
			count++;
		}

		if ( count == 0 )
		{
			if ( axle.LeftRimModel is not null )
			{
				sum += ModelWidthAxis( axle.LeftRimModel );
				count++;
			}

			if ( axle.RightRimModel is not null )
			{
				sum += ModelWidthAxis( axle.RightRimModel );
				count++;
			}
		}

		if ( count == 0 )
			return 0f;

		// 1 unit = 1 inch, so the millimetre grid is a *25.4 round trip.
		return CarConfigResolver.QuantizeStockWidth( sum, count, StockWidthQuantizeMm );
	}

	/// <summary>The wheel's width axis: the smallest of the model's bounds extents.</summary>
	static float ModelWidthAxis( Model model )
	{
		var size = model.Bounds.Size;
		return MathF.Min( size.x, MathF.Min( size.y, size.z ) );
	}

	/// <summary>
	/// Puts the fitted section width on an axle - the number the physics reads and the scale the
	/// eye sees.
	///
	/// The stock figure comes from <see cref="MeasureStockWheelWidth"/> (model measurement, averaged
	/// onto a mm grid; <see cref="BaseWheelWidth"/> only where there is nothing to measure) and the
	/// installed width part scales it. The model is scaled on its LOCAL Y, which is the axle it spins
	/// about: Car.Visual builds the wheel's rotation as Angles(spin, steer, 0), so pitch is the spin
	/// and the wheel's width runs along Y. Scaling any other axis would make the tyre bigger in
	/// diameter instead of wider, which is a different upgrade entirely.
	/// </summary>
	void ApplyTireWidth( CarAxle axle, float scale )
	{
		if ( axle is null )
			return;

		var stockWidth = MeasureStockWheelWidth( axle );
		if ( stockWidth <= 0f )
			stockWidth = BaseWheelWidth;

		axle.WheelWidth = stockWidth * scale;
		axle.WidthScale = scale;

		SetWheelModelWidth( axle.Left.WheelObject, scale );
		SetWheelModelWidth( axle.Right.WheelObject, scale );
	}

	static void SetWheelModelWidth( GameObject model, float scale )
	{
		if ( model.IsValid() )
			model.LocalScale = new Vector3( 1f, scale, 1f );
	}

	static float[] BuildGearSet( float[] baseRatios, int minGearCount, float spacingPercent )
	{
		if ( baseRatios is null || baseRatios.Length == 0 )
			return baseRatios;

		var count = System.Math.Max( baseRatios.Length, minGearCount );
		var ratios = new float[count];
		baseRatios.CopyTo( ratios, 0 );

		if ( count == baseRatios.Length )
			return ratios;

		var step = CarConfigResolver.OverdriveStep( spacingPercent );

		for ( var i = baseRatios.Length; i < count; i++ )
			ratios[i] = ratios[i - 1] * step;

		return ratios;
	}

	static void TiltAeroModel( GameObject model, float pitchDegrees )
	{
		if ( model is null )
			return;

		model.LocalRotation = new Angles( pitchDegrees, 0f, 0f ).ToRotation();
	}

	/// <summary>The curve editor's nodes, or null when the curve was never touched (all zero -
	/// the serialized default, no legitimate tune sits at 0 everywhere).</summary>
	static float[] CurveNodes( float[] nodes )
	{
		if ( nodes is null || nodes.Length < 2 )
			return null;
		foreach ( var v in nodes )
			if ( v > 0.001f )
				return nodes;
		return null;
	}

	/// <summary>Per-RPM multipliers with mean 1: each node through the part's tune band, divided
	/// by the band value at the mean - so the curve moves torque AROUND the rev range without
	/// changing the total the mean already set.</summary>
	static float[] ShapeAround( float[] nodes, PartRange band, float mean )
	{
		if ( nodes is null )
			return null;
		var at = band.Lerp( mean );
		if ( at < 0.0001f )
			return null;
		var shape = new float[nodes.Length];
		for ( var i = 0; i < nodes.Length; i++ )
			shape[i] = band.Lerp( nodes[i] ) / at;
		return shape;
	}

	/// <summary>Nodes divided by their own mean - a magnitude-free shape, 1 when flat.</summary>
	static float[] NormalisedShape( float[] nodes )
	{
		if ( nodes is null )
			return null;
		var mean = nodes.Average();
		if ( mean < 0.0001f )
			return null;
		var shape = new float[nodes.Length];
		for ( var i = 0; i < nodes.Length; i++ )
			shape[i] = nodes[i] / mean;
		return shape;
	}
}
