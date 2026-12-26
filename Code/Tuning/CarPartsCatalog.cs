using System.Collections.Generic;

// ---- Engine bay ----
public enum AirIntakeTier { Stock, Sport, Race }
public enum ExhaustTier { Stock, Sport, Race }
public enum CamshaftTier { Stock, Sport, Race }
public enum EcuTier { Stock, Sport, Race }
public enum TurboTier { NaturallyAspirated, Stage1, Stage2, Stage3 }

// ---- Brakes ----
public enum BrakePadTier { Stock, Sport, Race }
public enum BrakeRotorTier { Stock, Sport, Race }
public enum BrakeBiasTier { Fixed, Adjustable, RaceAdjustable }

// ---- Transmission ----
public enum ClutchTier { Stock, Sport, Race }
public enum GearboxTier { Stock, StreetFiveSpeed, RaceSixSpeed }
public enum FlywheelTier { Stock, Lightweight, RaceLightweight }
public enum DifferentialTier { Open, Sport, Race, DriftSpec }

// ---- Suspension ----
public enum SpringsTier { Stock, Sport, Race, Drift }
public enum DampersTier { Stock, Sport, Race, Drift }
public enum SwayBarTier { Stock, Sport, Race, Drift }

// ---- Wheels & aero ----
public enum TireCompound { Street, Sport, SemiSlick, DriftSpec }

/// <summary>
/// Section width, as its own upgrade slot. Named for the tyre sizes a Mk1-sized car actually
/// wears, because "205" tells a player more than "stage 2" does.
/// </summary>
public enum TireWidthTier { Stock185, Wide205, Wide225, Wide245 }
/// <summary>
/// Stripping weight out of the car. Three stages, and they cost more than comfort each time:
/// the interior first (free real estate), then the glass and sound deadening, then the panels
/// and the last of the trim. It is the one upgrade that improves everything at once - power to
/// weight, braking, turn-in - which is exactly why the last stage is priced like an engine.
/// </summary>
public enum WeightReductionTier { Stock, Interior, Glass, FullStrip }

public enum FrontAeroTier { None, Lip, Splitter, RaceSplitter }
public enum RearAeroTier { None, DeckLid, Wing, GTWing }

/// <summary>A bolt-on power part: multiplies engine torque, optionally raises the redline.</summary>
public class EnginePartData
{
	public string Name;
	public float TorqueMultiplier = 1f;
	public float RedlineBonus = 0f;
}

/// <summary>ECU: widens the engine tune slider's range and, above Stock, removes the factory
/// speed limiter (or, in period terms for older cars, the engine restrictor).</summary>
public class EcuPartData
{
	public string Name;

	/// <summary>Multiplier band the EngineTunePercent slider moves across. Stock = locked map.</summary>
	public PartRange TuneRange;

	/// <summary>Fuel-cut speed in units/s (0 = derestricted). The factory map cuts engine torque
	/// above this, exactly like a real manufacturer limiter - the car coasts at the cap even if
	/// the drivetrain could pull past it. Nitro bypasses it (it's not engine torque).</summary>
	public float SpeedLimiter;

	/// <summary>
	/// Longitudinal slip ratio the traction control aims to hold, or 0 for no TC at all.
	///
	/// A TARGET, not a ban: 0.18 means the wheels are allowed to turn 18% faster than the road, so
	/// the car still lights them up out of a corner and still smokes on a launch - it just stops
	/// short of the state where all the power goes into heating the tyre. Bigger numbers are looser.
	///
	/// Fitted from the FIRST tier up, because without it a modern turbo build on the front axle
	/// cannot use any of its power: measured on the max-spec test car, the demanded acceleration
	/// beats the front tyres' grip by 3x in first and is still over it in third, and with the load
	/// transfer of a hard launch it stays over into fifth. The factory car has its own crude
	/// version - see Car.StockTractionControl.
	/// </summary>
	public float TractionSlipTarget;

	/// <summary>How sharply the TC pulls torque back, 1/s. High is a racing system that trims and
	/// releases in a breath; low is a lazy one that hangs on after the slip is gone.</summary>
	public float TractionResponse;
}

/// <summary>
/// Tyre WIDTH, kept apart from the compound on purpose: rubber and section are two different
/// purchases, and a player who wants the look of a fat tyre should be able to buy it without
/// committing to a track compound - and should feel it when they do.
/// </summary>
public class TireWidthPartData
{
	public string Name;

	/// <summary>Tread width as a multiple of the car's authored <see cref="CarAxle.WheelWidth"/>. Drives the wheel model's scale across its axle and the width of the skidmarks.</summary>
	public float WidthScale = 1f;

	/// <summary>
	/// Grip multiplier on top of the compound's own <see cref="TirePartData.PeakGrip"/>.
	///
	/// Deliberately modest against the width: 245s are a third wider than 185s and worth about a
	/// tenth more grip, because a contact patch grows mostly in the wrong direction - longer, not
	/// stickier. Buying width for grip alone is a poor trade next to buying compound, which is the
	/// honest relationship and keeps the two slots from being the same upgrade twice.
	/// </summary>
	public float GripMultiplier = 1f;

	/// <summary>
	/// Multiplier on <see cref="Car.RollingResistance"/>. A wide tyre drags: more rubber deforming
	/// on the road, and the cost shows up as a slightly lazier roll-out and a marginally lower top
	/// speed. This is what stops the widest tyre from being a free win.
	/// </summary>
	public float RollingResistanceMultiplier = 1f;

	/// <summary>
	/// Multiplier on <see cref="Car.GripResponse"/> - how QUICKLY the tyre takes a set. A wider,
	/// heavier tyre with a taller sidewall answers the wheel a touch slower, so the car turns in
	/// less crisply even as it holds more mid-corner. The trade a real fitment makes.
	/// </summary>
	public float ResponseMultiplier = 1f;

	/// <summary>Steering-lock multiplier: a fat tyre fouls the arch before the rack runs out, so the widest fitments cost a little lock. Below 1 the car needs more room to turn around.</summary>
	public float SteerLockMultiplier = 1f;
}

/// <summary>Pads or rotors: multiply braking force. Both slots stack.</summary>
public class BrakePartData
{
	public string Name;
	public float ForceMultiplier = 1f;
}

/// <summary>Bias controller: widens the in-cabin brake bias adjustment range.</summary>
public class BrakeBiasPartData
{
	public string Name;
	public PartRange BiasRange;
}

public class ClutchPartData
{
	public string Name;

	/// <summary>Seconds of torque interruption per gear change.</summary>
	public float ShiftTime;
}

/// <summary>Gearbox: widens the final drive fine-tuning band around the base ratio, and can
/// add forward gears a car's factory box lacks (see <see cref="MinGearCount"/>).</summary>
public class GearboxPartData
{
	public string Name;

	/// <summary>Multiplier band applied to the base FinalDriveRatio by the FinalDrivePercent slider.</summary>
	public PartRange FinalDriveScale;

	/// <summary>
	/// Guaranteed forward gear count. If the car's own gear set has fewer, extra overdrive
	/// gears are appended (each continuing the factory box's top-gear ratio progression) until
	/// it has this many. 0 keeps the factory gear count. A car that already has more gears than
	/// this keeps them all.
	/// </summary>
	public int MinGearCount;

	/// <summary>Fraction of crank torque that survives the drivetrain to the wheels. A worn
	/// factory box eats ~10%; race hardware delivers nearly everything - which raises both
	/// acceleration AND the drag-equilibrium top speed.</summary>
	public float Efficiency = 0.9f;
}

public class FlywheelPartData
{
	public string Name;
	public float RevRateMultiplier = 1f;
	public float EngineBrakingMultiplier = 1f;
}

public class SpringsPartData
{
	public string Name;
	public PartRange Stiffness;
}

public class WeightPartData
{
	public string Name;

	/// <summary>Fraction of the car's kerb weight removed. Applied to the Rigidbody's mass, which
	/// is what every capability force scales against (see <see cref="Car.MassRatio"/>) - so this one
	/// number lifts acceleration, braking and cornering together, without touching any of them.</summary>
	public float MassRemovedFraction;

	/// <summary>What comes out, for the garage to show. A weight upgrade is the one where the
	/// player wants to know what they are giving up.</summary>
	public string Removes;
}

public class DampersPartData
{
	public string Name;
	public PartRange Damping;
}

public class SwayBarPartData
{
	public string Name;
	public PartRange AntiRoll;
}

public class TirePartData
{
	public string Name;

	/// <summary>Grip ceiling (<see cref="Car.TireFriction"/>) for this compound.</summary>
	public float PeakGrip;

	/// <summary>
	/// How SNAPPILY this compound answers the wheel (<see cref="Car.GripResponse"/>, 1/s). Peak grip is
	/// "how much", this is "how fast" - a track compound takes a set almost immediately, a hard street
	/// tire squirms into the corner.
	///
	/// THIS KNOB CUTS BOTH WAYS, and the first pass at these numbers got it wrong. Below the limit it is
	/// sharpness; AT the limit it decides where the axle lets go, because an axle slides once
	/// slipSpeed x Response exceeds its capacity - so the breakaway slip is capacity / Response. Set
	/// Response to rise FASTER than PeakGrip and the grippier tire breaks away EARLIER: 26 on semi-slicks
	/// (x1.4 from race suspension = 36) against 1.30 of grip broke away at 36 units of slip where stock
	/// street managed 54, and a fully upgraded car simply slid. Keep the ratio PeakGrip/Response roughly
	/// flat across the ladder; a small narrowing at the top is honest (a race tire does have a sharper
	/// peak), a large one is a bug.
	/// </summary>
	public float Response;

	/// <summary>
	/// Grip a SLIDING axle keeps (<see cref="Car.KineticGripFraction"/>). The progressiveness knob:
	/// high = the slide is gentle and catchable, low = the limit bites. A drift compound gives up peak
	/// grip precisely to buy this.
	/// </summary>
	public float KineticGrip;


	public PartRange TirePressure;
	public float IdealTirePressure;
	public float PressureSensitivity;
}

public class TurboPartData
{
	public string Name;
	public PartRange PeakBoost;
	public PartRange SpoolTime;
}

public class DifferentialPartData
{
	public string Name;
	public PartRange AccelLock;
	public PartRange DecelLock;
}

/// <summary>
/// A splitter or wing. The single Autosculpt-style angle slider in <see cref="CarTuning"/> moves
/// linearly across both <see cref="Downforce"/> and <see cref="Drag"/> together - shallower means
/// less drag (higher top speed) and less downforce (less grip); steeper is the opposite trade.
/// </summary>
public class AeroPartData
{
	public string Name;
	public PartRange Downforce;
	public PartRange Drag;

	/// <summary>How far the assigned visual model tilts at full angle, in degrees.</summary>
	public float MaxVisualTiltDegrees;
}

/// <summary>
/// Underground-2-style parts catalog: every slot is an INDIVIDUAL part installed separately.
/// Three semantics coexist:
///  - REPLACE: a higher tier in a slot fully replaces the lower one (pads, springs, clutch...).
///  - ENHANCE: flat performance multipliers that stack across slots (intake x exhaust x cam).
///  - WIDEN: parts whose whole job is a bigger fine-tuning band for a <see cref="CarTuning"/>
///    slider (ECU tune map, gearbox final-drive band, brake bias controller).
/// </summary>
public static class CarPartsCatalog
{
	// ================= ENGINE =================
	// Enhance parts: multipliers stack (all three Race = x1.26 torque before ECU tune).

	// Tier 3 parts are deliberately transformative, Underground-style: all three Race pieces
	// stack to ~x1.45 before the ECU tune, and with a maxed Stage 3 turbo the full build clears
	// 320 km/h (sized against drag 7.6e-6: ~93 in/s² of thrust at 3500 u/s).
	public static readonly Dictionary<AirIntakeTier, EnginePartData> AirIntake = new()
	{
		[AirIntakeTier.Stock] = new() { Name = "Stock Airbox", TorqueMultiplier = 1f },
		[AirIntakeTier.Sport] = new() { Name = "Sport Panel Filter", TorqueMultiplier = 1.05f },
		[AirIntakeTier.Race] = new() { Name = "Race Cold-Air Intake", TorqueMultiplier = 1.15f },
	};

	public static readonly Dictionary<ExhaustTier, EnginePartData> Exhaust = new()
	{
		[ExhaustTier.Stock] = new() { Name = "Stock Exhaust", TorqueMultiplier = 1f },
		[ExhaustTier.Sport] = new() { Name = "Sport Cat-Back", TorqueMultiplier = 1.07f },
		[ExhaustTier.Race] = new() { Name = "Race Straight-Pipe", TorqueMultiplier = 1.18f },
	};

	public static readonly Dictionary<CamshaftTier, EnginePartData> Camshaft = new()
	{
		[CamshaftTier.Stock] = new() { Name = "Stock Cam", TorqueMultiplier = 1f, RedlineBonus = 0f },
		[CamshaftTier.Sport] = new() { Name = "Sport Cam", TorqueMultiplier = 1.08f, RedlineBonus = 400f },
		// The raised redline is load-bearing for top speed: 6th gear at hardcap speeds spins
		// ~7000+ RPM depending on final drive - without the ceiling the engine caps out first.
		[CamshaftTier.Race] = new() { Name = "Race Cam", TorqueMultiplier = 1.25f, RedlineBonus = 1100f },
	};

	// Widen part: the ECU unlocks the EngineTunePercent slider's band AND removes the factory
	// speed restrictor - the single most visible top-speed upgrade. Stock cuts fuel at 1750 u/s
	// (~160 km/h); anything better lets the drivetrain pull to its real drag/gearing limit.
	// Detuning below 1.0 trades top-end for smoother throttle (useful on slick surfaces).
	public static readonly Dictionary<EcuTier, EcuPartData> Ecu = new()
	{
		// TractionSlipTarget 0 on the stock map: the factory car's own nannying is a property of the
		// CAR, not of this part - see Car.StockTractionControl - so a car that shipped without TC has
		// none until the first tier, and one that shipped with it keeps its crude system until this
		// part replaces it.
		[EcuTier.Stock] = new() { Name = "Factory ECU (restricted)", TuneRange = (1f, 1f), SpeedLimiter = 1750f, TractionSlipTarget = 0f, TractionResponse = 0f },
		[EcuTier.Sport] = new() { Name = "Street ECU (derestricted)", TuneRange = (0.97f, 1.06f), SpeedLimiter = 0f, TractionSlipTarget = 0.16f, TractionResponse = 9f },
		[EcuTier.Race] = new() { Name = "Race ECU", TuneRange = (0.93f, 1.2f), SpeedLimiter = 0f, TractionSlipTarget = 0.26f, TractionResponse = 16f },
	};

	public static readonly Dictionary<TireWidthTier, TireWidthPartData> TireWidth = new()
	{
		[TireWidthTier.Stock185] = new() { Name = "185 (stock)", WidthScale = 1f,    GripMultiplier = 1f,    RollingResistanceMultiplier = 1f,   ResponseMultiplier = 1f,    SteerLockMultiplier = 1f },
		[TireWidthTier.Wide205]  = new() { Name = "205",         WidthScale = 1.11f, GripMultiplier = 1.04f, RollingResistanceMultiplier = 1.05f, ResponseMultiplier = 0.98f, SteerLockMultiplier = 1f },
		[TireWidthTier.Wide225]  = new() { Name = "225",         WidthScale = 1.22f, GripMultiplier = 1.08f, RollingResistanceMultiplier = 1.11f, ResponseMultiplier = 0.96f, SteerLockMultiplier = 0.98f },
		[TireWidthTier.Wide245]  = new() { Name = "245",         WidthScale = 1.32f, GripMultiplier = 1.11f, RollingResistanceMultiplier = 1.18f, ResponseMultiplier = 0.93f, SteerLockMultiplier = 0.95f },
	};

	public static readonly Dictionary<TurboTier, TurboPartData> Turbo = new()
	{
		[TurboTier.NaturallyAspirated] = new()
		{
			Name = "N/A (No Turbo)",
			PeakBoost = (0f, 0f),
			SpoolTime = (0f, 0f),
		},
		// Boost adds directly onto the effective peak torque (120 stock at true scale), shaped
		// by the boost curve: Stage 1 is a mild +5-13% bump, Stage 3 up to +60% - a built engine.
		[TurboTier.Stage1] = new()
		{
			Name = "Stage 1 Turbo",
			PeakBoost = (10f, 30f),
			SpoolTime = (0.15f, 0.35f),
		},
		[TurboTier.Stage2] = new()
		{
			Name = "Stage 2 Turbo",
			// A serious street build: more than doubles the stock engine at full boost.
			PeakBoost = (50f, 130f),
			SpoolTime = (0.25f, 0.55f),
		},
		[TurboTier.Stage3] = new()
		{
			Name = "Stage 3 Turbo",
			// Biggest peak power but the slowest spool - most laggy off the line. Deliberately
			// MORE thrust than the 348 km/h TopSpeedCap needs: the surplus goes into savage
			// acceleration at every speed below the cap, and the ceiling itself stays inside
			// the intended 320-350 km/h window because the cap enforces it. A maxed build is
			// traction-limited off the line - LSD and launch discipline become relevant.
			PeakBoost = (130f, 300f),
			SpoolTime = (0.4f, 0.8f),
		},
	};

	// ================= BRAKES =================
	// Pads and rotors are REPLACE parts that STACK with each other (both Race = x1.82 force).

	public static readonly Dictionary<BrakePadTier, BrakePartData> BrakePads = new()
	{
		[BrakePadTier.Stock] = new() { Name = "Stock Pads", ForceMultiplier = 1f },
		[BrakePadTier.Sport] = new() { Name = "Sport Pads", ForceMultiplier = 1.2f },
		[BrakePadTier.Race] = new() { Name = "Race Pads", ForceMultiplier = 1.4f },
	};

	public static readonly Dictionary<BrakeRotorTier, BrakePartData> BrakeRotors = new()
	{
		[BrakeRotorTier.Stock] = new() { Name = "Stock Rotors", ForceMultiplier = 1f },
		[BrakeRotorTier.Sport] = new() { Name = "Slotted Rotors", ForceMultiplier = 1.15f },
		[BrakeRotorTier.Race] = new() { Name = "Big Brake Kit", ForceMultiplier = 1.3f },
	};

	// Widen part: without a controller the bias is fixed at the factory 0.55 front.
	public static readonly Dictionary<BrakeBiasTier, BrakeBiasPartData> BrakeBiasController = new()
	{
		[BrakeBiasTier.Fixed] = new() { Name = "Factory Fixed Bias", BiasRange = (0.55f, 0.55f) },
		[BrakeBiasTier.Adjustable] = new() { Name = "Adjustable Prop Valve", BiasRange = (0.45f, 0.65f) },
		[BrakeBiasTier.RaceAdjustable] = new() { Name = "Race Bias Controller", BiasRange = (0.35f, 0.75f) },
	};

	// ================= TRANSMISSION =================

	// Replace part: better clutches shorten the torque gap on every shift.
	public static readonly Dictionary<ClutchTier, ClutchPartData> Clutch = new()
	{
		[ClutchTier.Stock] = new() { Name = "Stock Clutch", ShiftTime = 0.35f },
		[ClutchTier.Sport] = new() { Name = "Sport Clutch", ShiftTime = 0.2f },
		[ClutchTier.Race] = new() { Name = "Race Twin-Plate", ShiftTime = 0.1f },
	};

	// Widen part: better boxes allow regearing the final drive further from stock, add gears the
	// factory box lacks (the Mk1's 4-speed gains a 5th at Street, a 6th at Race), and waste less
	// power between crank and wheels - the efficiency gain raises acceleration and top speed in
	// every gear, while the extra overdrives keep the engine in its power band at high speed.
	public static readonly Dictionary<GearboxTier, GearboxPartData> Gearbox = new()
	{
		[GearboxTier.Stock] = new() { Name = "Stock Gearbox", FinalDriveScale = (0.95f, 1.05f), MinGearCount = 0, Efficiency = 0.9f },
		[GearboxTier.StreetFiveSpeed] = new() { Name = "Street 5-Speed (close ratio)", FinalDriveScale = (0.85f, 1.2f), MinGearCount = 5, Efficiency = 0.94f },
		[GearboxTier.RaceSixSpeed] = new() { Name = "Race 6-Speed Sequential", FinalDriveScale = (0.7f, 1.35f), MinGearCount = 6, Efficiency = 0.97f },
	};

	// Enhance part: lighter flywheels rev (and engine-brake) harder.
	public static readonly Dictionary<FlywheelTier, FlywheelPartData> Flywheel = new()
	{
		[FlywheelTier.Stock] = new() { Name = "Stock Flywheel", RevRateMultiplier = 1f, EngineBrakingMultiplier = 1f },
		[FlywheelTier.Lightweight] = new() { Name = "Lightweight Flywheel", RevRateMultiplier = 1.5f, EngineBrakingMultiplier = 1.15f },
		[FlywheelTier.RaceLightweight] = new() { Name = "Race Flywheel", RevRateMultiplier = 2f, EngineBrakingMultiplier = 1.3f },
	};

	public static readonly Dictionary<DifferentialTier, DifferentialPartData> Differential = new()
	{
		[DifferentialTier.Open] = new()
		{
			Name = "Open",
			AccelLock = (0f, 0f),
			DecelLock = (0f, 0f),
		},
		[DifferentialTier.Sport] = new()
		{
			Name = "Sport LSD",
			AccelLock = (0.2f, 0.6f),
			DecelLock = (0.1f, 0.4f),
		},
		[DifferentialTier.Race] = new()
		{
			Name = "Race LSD",
			// High lock for strong corner-exit traction - the "lean grip" pick.
			AccelLock = (0.4f, 0.85f),
			DecelLock = (0.2f, 0.6f),
		},
		[DifferentialTier.DriftSpec] = new()
		{
			Name = "Drift Spec (near-locked)",
			// Near-fully locked so both rear wheels spin together through a slide - the "lean drift" pick.
			AccelLock = (0.7f, 1f),
			DecelLock = (0.5f, 0.9f),
		},
	};

	// ================= WEIGHT =================
	// Fractions of kerb weight, sized against what a real stripped street car loses: seats, trim
	// and carpet are the cheap 6%; glass, sound deadening and the rear bench take it to 13%; a
	// full strip with panels and a cage credit lands near 20%. Beyond that a road car stops being
	// one, and the handling model would start rewarding a number instead of a decision.

	public static readonly Dictionary<WeightReductionTier, WeightPartData> WeightReduction = new()
	{
		[WeightReductionTier.Stock] = new()
		{
			Name = "Factory Weight",
			MassRemovedFraction = 0f,
			Removes = "-",
		},
		[WeightReductionTier.Interior] = new()
		{
			Name = "Interior Strip",
			MassRemovedFraction = 0.06f,
			Removes = "REAR SEATS · TRIM · CARPET",
		},
		[WeightReductionTier.Glass] = new()
		{
			Name = "Lexan & Deadening",
			MassRemovedFraction = 0.13f,
			Removes = "GLASS · SOUND DEADENING · A/C",
		},
		[WeightReductionTier.FullStrip] = new()
		{
			Name = "Full Strip",
			MassRemovedFraction = 0.20f,
			Removes = "PANELS · DASH · EVERYTHING",
		},
	};

	// ================= SUSPENSION =================
	// Springs, dampers and sway bars are now separate REPLACE parts - mix freely, e.g. Race
	// springs on Drift sway bars. Values are per-mass (acceleration) units, like everything on
	// Car - see the calibration note at the top of Car.cs. For scale: rest compression across
	// four wheels has to add up to gravity, and the world's gravity is the engine's own 850.
	// The ranges are the real-gravity (386.1) tunings scaled back up by the inverse of the factor
	// that made them: stiffness and anti-roll x2.2026, dampers x1.4837 - same rest compression,
	// ride height and damping ratio as before, expressed natively at 850.

	public static readonly Dictionary<SpringsTier, SpringsPartData> Springs = new()
	{
		[SpringsTier.Stock] = new() { Name = "Stock Springs", Stiffness = (18.0f, 27.0f) },
		[SpringsTier.Sport] = new() { Name = "Sport Lowering Springs", Stiffness = (26.0f, 40.0f) },
		[SpringsTier.Race] = new() { Name = "Race Coilover Springs", Stiffness = (40.0f, 58.0f) },
		[SpringsTier.Drift] = new() { Name = "Drift Springs", Stiffness = (25.0f, 36.0f) },
	};

	public static readonly Dictionary<DampersTier, DampersPartData> Dampers = new()
	{
		[DampersTier.Stock] = new() { Name = "Stock Dampers", Damping = (2.6f, 3.6f) },
		[DampersTier.Sport] = new() { Name = "Sport Dampers", Damping = (3.3f, 4.4f) },
		[DampersTier.Race] = new() { Name = "Race Adjustable Dampers", Damping = (4.3f, 5.5f) },
		[DampersTier.Drift] = new() { Name = "Drift Dampers", Damping = (2.8f, 3.9f) },
	};

	public static readonly Dictionary<SwayBarTier, SwayBarPartData> SwayBars = new()
	{
		[SwayBarTier.Stock] = new() { Name = "Stock Sway Bars", AntiRoll = (6.8f, 11.4f) },
		[SwayBarTier.Sport] = new() { Name = "Sport Sway Bars", AntiRoll = (9.5f, 15.0f) },
		// Heavily anti-rolled for maximum mid-corner grip - the "lean grip" pick.
		[SwayBarTier.Race] = new() { Name = "Race Sway Bars", AntiRoll = (13.6f, 21.8f) },
		// Soft so weight transfers quickly to break the rear loose - the "lean drift" pick.
		[SwayBarTier.Drift] = new() { Name = "Drift Sway Bars", AntiRoll = (4.0f, 8.2f) },
	};

	// ================= WHEELS & AERO =================

	public static readonly Dictionary<TireCompound, TirePartData> Tires = new()
	{
		// STAGE 2 AND 3 GRIP RAISED, SLIDE UNCHANGED. Street is the baseline the car was tuned around
		// and is deliberately left alone; the paid compounds are what got grippier, so an upgrade you
		// buy is what you feel on corner exit rather than a silent buff to every car in the world.
		//
		// Sport +9% peak, Semi-Slick +6%, and each one's KineticGrip FRACTION came down by exactly the
		// reciprocal, so peak x kinetic - the force a SLIDING tyre still makes - is bit-for-bit what it
		// was: .998 and 1.178. They therefore bite harder when hooked up while a handbrake turn, a
		// provoked drift and a locked axle slide exactly as before. Widening that gap IS the arcade
		// feel: strong when planted, unmistakable when broken loose.
		//
		// Semi-Slick got the smaller rise on purpose. The note below records that 1.75 put a rear
		// wheel's budget above the drive force and no build could break traction at all; 1.64 keeps a
		// clear margin under that ceiling so launch wheelspin survives on the top compound.
		//
		// There is no drift grip multiplier any more - the concept is gone, not merely set to 1, because a
		// value of 1 sitting in a table is an invitation for it to come back. The tire model has a real
		// friction circle in which longitudinal force takes its share first and lateral gets
		// sqrt(budget^2 - long^2), so a handbrake-locked axle already loses its cornering grip on its own.
		// PeakGrip alone now separates a drift compound from a slick.
		//
		// PEAKGRIP IS AUTHORITATIVE: CarTuning.Apply writes it onto Car.TireFriction every Awake, so setting
		// TireFriction on the component itself is silently undone.
		//
		// RESPONSE CUT ~45% ACROSS THE LADDER (2026-08-14), KINETIC RAISED. The breakaway slip of an
		// axle is capacity/Response, and at the old figures that worked out to about 28 units/s on the
		// test car - roughly 2.5 km/h of sideways movement between "gripping" and "gone". There was
		// effectively no progressive zone at all: the car was either stuck to the road or already
		// sliding, which is what the user described as machines letting go far more sharply than the
		// Underground games they are modelled on ("даже в дрифт физике не было таких резких срывов").
		// Halving Response doubles that window without touching how much grip a compound has.
		//
		// The paired rise in KineticGrip is the other half of the same request - angle should be
		// gathered up compliantly and then HELD. It deliberately breaks the old invariant that
		// PeakGrip x KineticGrip stayed bit-for-bit constant between Sport and Semi-Slick: that
		// invariant kept upgrades from changing slide behaviour, but it also pinned every compound to
		// the same abrupt slide. The ORDERING is what carries the upgrade story and that is preserved.
		[TireCompound.Street] = new()
		{
			Name = "Street",
			PeakGrip = 1.08f,
			Response = 11.0f,
			KineticGrip = 0.85f,
			TirePressure = (26f, 36f),
			IdealTirePressure = 32f,
			PressureSensitivity = 0.02f,
		},
		[TireCompound.Sport] = new()
		{
			Name = "Sport",
			PeakGrip = 1.40f,
			Response = 12.0f,
			KineticGrip = 0.78f,
			TirePressure = (24f, 34f),
			IdealTirePressure = 30f,
			PressureSensitivity = 0.025f,
		},
		[TireCompound.SemiSlick] = new()
		{
			Name = "Semi-Slick",
			// Highest grip ceiling - the "lean grip" pick.
			PeakGrip = 1.64f,
			Response = 13.0f,
			KineticGrip = 0.78f,
			TirePressure = (20f, 30f),
			IdealTirePressure = 26f,
			PressureSensitivity = 0.03f,
		},
		[TireCompound.DriftSpec] = new()
		{
			Name = "Drift Spec",
			// Lower peak grip so the rear breaks away predictably - the "lean drift" pick.
			PeakGrip = 0.92f,
			Response = 8.5f,
			KineticGrip = 0.90f,
			TirePressure = (18f, 28f),
			IdealTirePressure = 22f,
			PressureSensitivity = 0.015f,
		},
	};

	public static readonly Dictionary<FrontAeroTier, AeroPartData> FrontAero = new()
	{
		[FrontAeroTier.None] = new()
		{
			Name = "None",
			Downforce = (0f, 0f),
			Drag = (0f, 0f),
			MaxVisualTiltDegrees = 0f,
		},
		// Drag adders are deliberately ARCADE-cheap (Blackbox-style): aero is mostly free
		// downforce, costing at worst ~10% top speed at full angle - realistic drag numbers
		// tripled the body's total drag and walled a maxed build at ~200 km/h.
		[FrontAeroTier.Lip] = new()
		{
			Name = "Lip Splitter",
			Downforce = (6f, 18f),
			Drag = (0.0000001f, 0.0000003f),
			MaxVisualTiltDegrees = 6f,
		},
		[FrontAeroTier.Splitter] = new()
		{
			Name = "Splitter",
			Downforce = (18f, 48f),
			Drag = (0.0000003f, 0.0000006f),
			MaxVisualTiltDegrees = 12f,
		},
		[FrontAeroTier.RaceSplitter] = new()
		{
			Name = "Race Splitter",
			// Biggest front-end grip on offer, at the highest front-end drag cost - the "lean grip" pick.
			Downforce = (48f, 96f),
			Drag = (0.0000005f, 0.000001f),
			MaxVisualTiltDegrees = 18f,
		},
	};

	public static readonly Dictionary<RearAeroTier, AeroPartData> RearAero = new()
	{
		[RearAeroTier.None] = new()
		{
			Name = "None",
			Downforce = (0f, 0f),
			Drag = (0f, 0f),
			MaxVisualTiltDegrees = 0f,
		},
		[RearAeroTier.DeckLid] = new()
		{
			Name = "Deck Lid Spoiler",
			Downforce = (12f, 36f),
			Drag = (0.00000015f, 0.0000004f),
			MaxVisualTiltDegrees = 8f,
		},
		[RearAeroTier.Wing] = new()
		{
			Name = "Wing",
			Downforce = (36f, 108f),
			Drag = (0.0000004f, 0.000001f),
			MaxVisualTiltDegrees = 20f,
		},
		[RearAeroTier.GTWing] = new()
		{
			Name = "GT Wing",
			// Highest rear downforce ceiling for corner-exit stability, at the steepest drag cost -
			// dial the angle down for top speed, up for a plantable, easy-to-catch rear end.
			Downforce = (108f, 216f),
			Drag = (0.00000075f, 0.00000175f),
			MaxVisualTiltDegrees = 35f,
		},
	};
}
