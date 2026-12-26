using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// NFS Underground style arcade car physics. Raycast-suspension wheels, a simplified
/// friction-circle tire model, handbrake drifting and nitro. Drop this on a chassis
/// GameObject alongside a Collider - a Rigidbody will be added automatically.
/// </summary>
/// <summary>
/// Phase Э7: Multi-tiered driving assists (PLAN.md §3.5, §5.Э7 & §9).
/// Pure physical modulation (force/torque/cap multipliers), 0 scripted writes to AngularVelocity.
/// </summary>
public enum DrivingAssistLevel
{
	/// <summary>Arcade / Stock: Full physical driving aids (active ABS, active TC, enhanced self-alignment).</summary>
	Casual,

	/// <summary>Sport: Relaxed driving aids (looser slip limits for ABS/TC, neutral self-alignment).</summary>
	Sport,

	/// <summary>Sim / Raw: Pure mechanical simulation (no ABS, no TC, raw caster trail).</summary>
	Sim
}

[Title( "Car" )]
[Category( "Physics" )]
[Icon( "directions_car" )]
public partial class Car : Component, Component.ICollisionListener
{
	[RequireComponent] public Rigidbody Rigidbody { get; set; }

	[Property, Group( "Axles" )] public CarAxle FrontAxle { get; set; } = new()
	{
		PositionForward = 50f,
		IsDriven = false,
		IsSteered = true,
		HandbrakeLocked = false,
	};

	[Property, Group( "Axles" )] public CarAxle RearAxle { get; set; } = new()
	{
		PositionForward = -50f,
		IsDriven = true,
		IsSteered = false,
		HandbrakeLocked = true,
	};

	/// <summary>
	/// Draws just one suspension ray and an 8-sided wheel disc instead of three rays and a
	/// 16-sided disc - cheaper to render with many cars visible at once. Turn this on for
	/// traffic/AI cars where you don't need the detailed per-wheel gizmo, off for the car(s)
	/// you're actively tuning.
	/// </summary>
	[Property, Group( "Debug" )] public bool SimplifiedGizmo { get; set; } = false;

	/// <summary>Logs height/vertical velocity/per-wheel compression to the console 5x per second - temporary instrumentation for hunting suspension oscillation.</summary>
	[Property, Group( "Debug" )] public bool LogSuspension { get; set; } = false;

	// Suspension is Earth-native; capability forces use true inches/s².
	// GravityPreset derives working values without rewriting tuning or upgrade data.
	// Tyre normal loads still use the actual world gravity, with no second grip multiplier.
	/// <summary>
	/// How much the four springs share one ground normal instead of each pushing along its own
	/// wheel's contact facet. 1 is fully shared, 0 restores per-wheel normals.
	///
	/// A road is a triangle mesh, so four wheels sit on facets a couple of degrees apart, and the
	/// horizontal parts of four differing spring forces leave a residual force and couple that make
	/// a PARKED car drift and slowly rotate. Sharing the normal removes that difference while
	/// leaving real slopes untouched - the shared normal simply tilts with the hill. See
	/// Car.Physics.UpdateGroundNormal.
	/// </summary>
	[Property, Group( "Suspension" ), Range( 0f, 1f )] public float SpringNormalSmoothing { get; set; } = 1f;

	/// <summary>
	/// Yaw the right-hand wheel models 180 degrees so their outer face points outward.
	/// </summary>
	/// <remarks>
	/// On by default because a wheel model is authored for ONE side - it has a face and a dish - and
	/// dropping the same model on both sides leaves the right-hand pair inside out. Turn it off only
	/// if the car supplies genuinely mirrored right-hand models of its own.
	/// </remarks>
	[Property, Group( "Visual" )] public bool MirrorRightWheels { get; set; } = true;

	[Property, Group( "Suspension" ), Range( 1f, 40f )] public float SpringLength { get; set; } = 14.5f;
	[Property, Group( "Suspension" )] public float SpringStrength { get; set; } = 22.5f;
	[Property, Group( "Suspension" )] public float SpringDamper { get; set; } = 3.1f;
	[Property, Group( "Suspension" ), Range( 0.2f, 2f )] public float DamperBumpScale { get; set; } = 0.75f;
	[Property, Group( "Suspension" ), Range( 0.2f, 2.5f )] public float DamperReboundScale { get; set; } = 1.25f;
	[Property, Group( "Powertrain" ), Range( 40f, 400f )] public float RevLimiterHysteresisRPM { get; set; } = 135f;
	[Property, Group( "Powertrain" ), Range( 0.015f, 0.15f )] public float RevLimiterMinCutTime { get; set; } = 0.048f;
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float LsdDecelLockRatio { get; set; } = 0.2f;

	/// <summary>
	/// Fraction of the suspension travel over which the bump stop engages, measured from full compression.
	/// 0.15 means the last 15% of the stroke progressively resists; below that the spring is untouched.
	///
	/// WAS 0.25, which put the stop's start at 10.5 of the 14 travel. At the spring rate this was measured
	/// against that left only ~1 unit above where the car rests, so the stop was engaged by ordinary
	/// braking and cornering load transfer rather than by end-of-travel events. 0.15 starts it at 11.9.
	///
	/// Read the margin off the springs the car ACTUALLY runs, not off this file's default: the catalog's
	/// stock tier rests at ~4.3 and the race tier near 1.6 (rest = gravity/(4*SpringStrength)), so the
	/// stop sits 7-10 units clear of normal ride and only genuine bottoming reaches it.
	/// </summary>
	[Property, Group( "Suspension" ), Range( 0.02f, 0.9f )] public float BumpStopZone { get; set; } = 0.15f;

	/// <summary>
	/// Extra acceleration the bump stop contributes at FULL compression (it ramps in quadratically across
	/// BumpStopZone). For scale, the linear spring alone reaches SpringLength x SpringStrength - 14 x 112
	/// = ~1570 on the test car's Race springs (~700 on stock ~50) - so this decides how much harder than
	/// the spring the end-stop pushes back.
	///
	/// WAS 900 (in the pre-F2 386.1 units, = ~1980 now), i.e. nearly 3x the entire spring, and it launched
	/// the car. Measured case (all figures in the pre-F2 units; multiply accelerations by 2.2026 for
	/// today's 850 world): a compression at 128 km/h whose curvature demanded ~1690 units/s² of support
	/// (~3720 now). The linear spring topped out at 1260 for four wheels (~2775 now), so the car
	/// bottomed, the stop fired, and the four wheels together made ~4900 (~10800 now) - roughly 4000 of
	/// net upward acceleration, which threw the car clear of the road. 500 (1101 now) lets that same dip
	/// settle at ~13.0 of the 14 travel: absorbed, not bottomed, and without the excess that did the
	/// throwing. Travel is a length and is unchanged by the rescale.
	///
	/// All spring and stop figures were rescaled with the world in F2 (gravity 386.1 -> 850, x2.2026) so
	/// the ratios in that measurement are unchanged. The catapult is also fenced off from the other side:
	/// MaxLandingForceFactor caps spring output at gravity x 0.25 x factor (2125 per wheel at 850 x 10).
	/// </summary>
	[Property, Group( "Suspension" )] public float BumpStopStrength { get; set; } = 500f;

	/// <summary>
	/// Fraction of the bump stop's force that still pushes while the wheel is EXTENDING again.
	///
	/// A rubber bump stop is not a spring you bounce off - it is heavily damped, so most of the energy it
	/// absorbs going in is lost as heat rather than handed back. Modelling it as a pure spring is what
	/// turned a bottom-out into a catapult: everything stored on the way into a compression came straight
	/// back out on the way up. 0.25 keeps enough to stop the wheel dead-dropping off the stop without
	/// returning the stored energy.
	/// </summary>
	[Property, Group( "Suspension" ), Range( 0f, 1f )] public float BumpStopRebound { get; set; } = 0.25f;

	/// <summary>
	/// Treat a short, near-vertical face under a wheel as a STEP to climb rather than a WALL to
	/// bounce off - see <see cref="ResolveStepContact"/>.
	///
	/// The city's driving surface is a set of separate collider meshes and there is a step wherever
	/// two of them meet. Read as a wall, a seam took that corner's grip away for the step AND shoved
	/// the chassis from below its mass centre, which is a nudge at walking pace and a car thrown
	/// sideways and onto its roof when the same seam is crossed in a drift. Read as a step, the wheel
	/// keeps its grip and the car climbs, which is what a joint a few units high deserves.
	///
	/// Switch it off to reproduce the old behaviour exactly - the wall branch then takes every
	/// near-vertical wheel contact, seams included.
	/// </summary>
	[Property, Group( "Suspension" )] public bool StepClimb { get; set; } = true;

	/// <summary>
	/// The tallest riser to treat as a step (<see cref="StepClimb"/>), in units of suspension
	/// compression. A kerb is about 10 cm, which is 4 units here; the default 10 is 25 cm, and sits
	/// just inside the bump stop's start at 11.9 (SpringLength 14, BumpStopZone 0.15) whatever this
	/// is set to - a step the spring alone can absorb is a step, and anything taller would fire the
	/// stop and pole-vault the car, so it is left as a wall.
	/// </summary>
	[Property, Group( "Suspension" )] public float StepMaxHeight { get; set; } = 10f;

	[Property, Group( "Suspension" )] public float AntiRollStiffness { get; set; } = 6.8f;

	/// <summary>
	/// The chassis mass (kg) all capability constants (engine/brake/nitro/aero) are tuned against.
	/// At this mass the car performs exactly as tuned; heavier accelerates/brakes proportionally
	/// worse, lighter better. Match this to the Rigidbody's mass to neutralize the effect.
	/// </summary>
	[Property, Group( "Engine" )] public float ReferenceMass { get; set; } = 810f;

	/// <summary>Capability-force scale: converts a per-reference-mass constant into per-actual-mass
	/// terms so the final ×Rigidbody.Mass application yields an absolute, mass-independent force.</summary>
	public float MassRatio => Rigidbody.IsValid() && Rigidbody.Mass > 1f ? ReferenceMass / Rigidbody.Mass : 1f;

	// Defaults model a 1976 VW Golf GTI Mk1 at true engine scale (1 unit = 1 inch, see
	// MetersPerUnit): 182 km/h top speed = 1990 u/s.
	[Property, Group( "Engine" )] public float MaxSpeed { get; set; } = 1990f;

	/// <summary>
	/// Speed the DRIVING AIDS normalise against - the steering-lock taper and the yaw stability
	/// damping. 0 falls back to <see cref="MaxSpeed"/>, which is what they always used.
	///
	/// WHY THEY NEED THEIR OWN REFERENCE. MaxSpeed is a per-build number: the drag-equilibrium
	/// ceiling this particular engine, gearing and body can reach. Normalising an AID against it
	/// means the SAME assist setting behaves differently on different cars - a slow build reaches a
	/// high speed fraction at an ordinary road speed, so it gets more steering taper and more yaw
	/// damping than a fast one doing exactly the same corner at exactly the same km/h.
	///
	/// Measured on the shipped cars: the race build reads MaxSpeed 3643 and the AI's near-stock build
	/// 1750, so at 100 km/h the AI was left with about half the steering lock and twice the yaw
	/// damping of the player - which is a large part of why the bots could not take a tight bend.
	/// It is not an AI problem; a player driving a stock car had the same handicap.
	///
	/// Give every car in a class the same figure here and the aids finally mean the same thing on
	/// all of them, whatever their power.
	/// </summary>
	[Property, Group( "Engine" )] public float HandlingReferenceSpeed { get; set; } = 0f;

	/// <summary>The speed the aids actually normalise against - see <see cref="HandlingReferenceSpeed"/>.</summary>
	public float AidReferenceSpeed => HandlingReferenceSpeed > 1f ? HandlingReferenceSpeed : MaxSpeed;

	/// <summary>
	/// Absolute velocity ceiling in units/s, enforced as a hard clamp every physics step - unlike
	/// <see cref="MaxSpeed"/> (the build's computed drag-equilibrium ceiling, a reference other
	/// systems scale against), nothing gets past this: not nitro, not a downhill run, not
	/// drafting stacked on a maxed build. Keeps extreme speed from outrunning the physics
	/// (60Hz wheel traces tunnel on bumps past ~4000 u/s). 0 disables. Default 3800 = 348 km/h,
	/// just above the best legitimate build's equilibrium.
	/// </summary>
	[Property, Group( "Engine" )] public float TopSpeedCap { get; set; } = 3800f;
	[Property, Group( "Engine" )] public float BrakeForce { get; set; } = 200f;

	/// <summary>
	/// Front axle's share of total braking force, 0-1. 0.5 splits evenly; factory cars run
	/// front-biased (~0.55-0.65) because weight transfers forward under braking. More rear bias
	/// rotates the car into corners under trail-braking but risks locking the rear.
	/// Adjustable in-game only with a brake bias controller installed (see CarPartsCatalog).
	/// </summary>
	[Property, Group( "Engine" ), Range( 0f, 1f )] public float BrakeBias { get; set; } = 0.55f;
	[Property, Group( "Engine" )] public float RollingResistance { get; set; } = 2f;

	/// <summary>If true, gears only change via <see cref="ShiftUpAction"/>/<see cref="ShiftDownAction"/> - no auto-shifting.</summary>
	[Property, Group( "Drivetrain" )] public bool ManualTransmission { get; set; } = false;

	/// <summary>Forward gear ratios, 1st to top gear - up to 9 entries. Index 0 is 1st gear. Default is the Mk1 GTI's 4-speed 020 box.</summary>
	[Property, Group( "Drivetrain" )] public float[] GearRatios { get; set; } =
	{
		3.45f, 1.94f, 1.29f, 0.97f,
	};

	[Property, Group( "Drivetrain" )] public float ReverseGearRatio { get; set; } = 3.17f;

	// The real 020 box's 3.90, usable directly now that the demo car runs full-size wheels
	// (11.32-unit radius = a real 175/70R13 at 1 unit = 1 inch). If your car model's wheels are
	// undersized relative to real life, scale this down proportionally - road speed per engine RPM
	// scales with wheel radius.
	[Property, Group( "Drivetrain" )] public float FinalDriveRatio { get; set; } = 3.9f;
	[Property, Group( "Drivetrain" )] public float IdleRPM { get; set; } = 900f;
	[Property, Group( "Drivetrain" )] public float RedlineRPM { get; set; } = 6900f;

	/// <summary>Full-scale reading of the dashboard tachometer, in RPM. The HUD rounds this up to whole
	/// thousands for its numbered divisions (the tach's "max zones"). 0 = auto, just above <see cref="RedlineRPM"/>.</summary>
	[Property, Group( "Dashboard" )] public float TachMaxRPM { get; set; } = 0f;

	/// <summary>Colour the dashboard paints the tachometer's red zone (redline and above).</summary>
	[Property, Group( "Dashboard" )] public Color TachRedlineColor { get; set; } = new Color( 1f, 0.23f, 0.18f );

	[Property, Group( "Drivetrain" )] public float UpshiftRPM { get; set; } = 6400f;
	[Property, Group( "Drivetrain" )] public float DownshiftRPM { get; set; } = 3000f;
	[Property, Group( "Drivetrain" )] public float ShiftDuration { get; set; } = 0.25f;

	/// <summary>How fast RPM blips toward redline/idle in Neutral, in RPM/sec - purely cosmetic, no drive force.</summary>
	[Property, Group( "Drivetrain" )] public float NeutralRevRate { get; set; } = 6000f;

	/// <summary>
	/// Factory speed limiter/restrictor in units/s: engine torque fuel-cuts above this speed,
	/// like a real manufacturer cap - the car coasts at the limit even with drivetrain in hand.
	/// 0 = derestricted. Owned by the installed ECU (see CarPartsCatalog.Ecu); nitro is not
	/// engine torque and punches straight through it.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float SpeedLimiter { get; set; } = 1750f;

	/// <summary>
	/// Fraction of crank torque that survives to the wheels (drivetrain losses). Owned by the
	/// installed gearbox tier - a worn factory box eats ~10%, race hardware delivers nearly all
	/// of it, raising acceleration and drag-equilibrium top speed together.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0.5f, 1f )] public float DrivetrainEfficiency { get; set; } = 0.9f;

	// Not real-world Nm - per-mass torque, like every other force constant here. Sized from the
	// Mk1 GTI's 140 Nm / 810 kg through the gearing above. Reduced from the old 460 alongside the
	// true-scale wheel/final-drive correction (radius 7.35→11.32, final 1.9→3.9 changed the
	// gearing-to-wheel force multiplier by ×1.33) so per-mass wheel force - the launch feel - stays
	// what it was tuned to.
	// 120 gives ~0.35 real-g peak in 1st and a ~9s 0-100 km/h - the real 110hp Mk1 GTI's figures
	// at true 1in/unit scale. (The old 345 was carried over from tuning done under the false
	// 0.75in/unit assumption, where every displayed speed read 25% low - at honest scale it made
	// this shopping cart accelerate like a supercar.)
	[Property, Group( "Drivetrain" )] public float PeakTorque { get; set; } = 120f;

	/// <summary>Per-RPM torque shape from the tuning screen's ECU curve editor - a run of
	/// multipliers centred on 1, sampled across the rev range with linear interpolation. Null or
	/// empty means flat (stock). Set by <c>CarTuning.Apply</c> through <see cref="SetEcuMap"/>;
	/// node count is the caller's business, the sampler does not care.</summary>
	float[] ecuShape;

	/// <summary>Per-RPM boost shape from the turbo curve editor, same contract as the ECU map.</summary>
	float[] turboShape;

	public void SetEcuMap( float[] shape ) => ecuShape = shape;
	public void SetTurboMap( float[] shape ) => turboShape = shape;

	/// <summary>Sample a shape at rev fraction t: linear between nodes, 1 when unset.</summary>
	internal static float SampleShape( float[] shape, float t )
	{
		if ( shape is null || shape.Length == 0 )
			return 1f;
		if ( shape.Length == 1 )
			return shape[0];

		var x = MathX.Clamp( t, 0f, 1f ) * ( shape.Length - 1 );
		var i = (int)x;
		if ( i >= shape.Length - 1 )
			return shape[^1];
		return MathX.Lerp( shape[i], shape[i + 1], x - i );
	}

	/// <summary>
	/// Crank-level drag torque from the engine's pumping losses when coasting off-throttle in
	/// gear (same units as <see cref="PeakTorque"/>). Multiplied by RPM fraction and the total
	/// gear reduction, so releasing the throttle in a low gear slows the car noticeably while
	/// top-gear coasting barely does - and it fades to zero as revs fall to idle. 0 disables.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float EngineBraking { get; set; } = 135f;

	/// <summary>
	/// Arcade hill assist: cancels this fraction of gravity's along-slope pull for a car at
	/// <see cref="SlopeAssistReferenceTorque"/> power - and the help FADES as power-to-weight
	/// improves (a maxed engine build climbs on its own merit, the stock shopping cart gets a
	/// hand). Flat ground is mathematically unaffected (the tangential component is zero there),
	/// so launch feel and top speed never change. 0 disables.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float SlopeAssist { get; set; } = 0.25f;

	/// <summary>
	/// The effective torque (PeakTorque + boost, x MassRatio) at which <see cref="SlopeAssist"/>
	/// applies at full strength - stronger builds get proportionally less. Default matches the
	/// stock Mk1 GTI's 120.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float SlopeAssistReferenceTorque { get; set; } = 120f;
	[Property, Group( "Drivetrain" )] public Curve TorqueCurve { get; set; }

	[Property, Group( "Turbo" )] public float TurboPeakBoost { get; set; } = 0f;
	[Property, Group( "Turbo" )] public float TurboSpoolTime { get; set; } = 0.3f;

	/// <summary>
	/// Seconds for boost to dump once the throttle shuts, in the same units as
	/// <see cref="TurboSpoolTime"/>. 0 makes the lift instant.
	///
	/// Spooling and deflating are not the same speed - a compressor takes a moment to spin up and
	/// loses its pressure the instant the plate closes, which is the whole character of a turbo and
	/// the reason a lift is audible. Boost used to be a pure function of rpm, so it survived a lift
	/// entirely: the car sat on full boost through a corner and the next squeeze came back with no
	/// lag, which quietly deleted the part of the engine the player is meant to be managing.
	///
	/// This also paces how fast the plate itself shuts, which matters more than the pressure rate:
	/// DriveInput comes from the eased Input.AnalogMove, so on a keyboard the pedal reading glides
	/// back rather than dropping, and boost that merely tracked it bled away instead of dumping.
	/// 0.06 against a 0.3-0.6 spool makes a lift cost most of a second to earn back - the turbo is
	/// something to manage again, and short-shifting and holding the throttle mid-corner both pay.
	/// </summary>
	[Property, Group( "Turbo" )] public float TurboBlowoffTime { get; set; } = 0.06f;
	[Property, Group( "Turbo" )] public Curve TurboBoostCurve { get; set; }

	[Property, Group( "Steering" ), Range( 0f, 60f )] public float MaxSteerAngle { get; set; } = 31.5f;
	[Property, Group( "Steering" )] public float SteerResponse { get; set; } = 300f;

	/// <summary>
	/// How fast the raw steering INPUT itself ramps toward what's held, in 1/sec (5 ≈ full deflection
	/// in 0.2s). Digital sources (keyboard, <see cref="UseRawKeyboardInput"/>, <see cref="SetAiInput"/>)
	/// jump straight to -1/0/1 the instant a key is pressed; without this the wheel force built from
	/// that input arrives in a single physics step. This ramps the input itself, upstream of and in
	/// addition to <see cref="SteerResponse"/> (which paces the resulting wheel ANGLE) - together they
	/// keep both the input and the angle from snapping from 0 to full instantly.
	/// </summary>
	[Property, Group( "Steering" )] public float SteerInputSmoothing { get; set; } = 8f;

	/// <summary>
	/// Time constant of the ease on the WHEEL ANGLE, seconds - how long pressing or releasing a
	/// steering key takes to arrive. 0 disables it and leaves only the rack's flat rate limit.
	///
	/// A keyboard hands the car a hard -1/0/1, so every bit of steering feel has to be made here.
	/// <see cref="SteerInputSmoothing"/> used to do it, but it shapes the INPUT and the slip-angle
	/// limiter clamps what comes out of it: full input is ~27 degrees and the limiter allows ~2.4, so
	/// a press hit the limit 22 ms in and a release did nothing for ~195 ms and then let go at once.
	/// Held, held, held, snap. Easing the angle after the limiter instead gives press and release the
	/// same shape, and keeps it as the available lock changes with speed.
	///
	/// 0.02 gives instant, crisp keyboard response for arcade Underground 2 feel.
	/// </summary>
	[Property, Group( "Steering" ), Range( 0f, 0.5f )] public float SteerSmoothSeconds { get; set; } = 0.02f;

	[Property, Group( "Steering" )] public Curve SpeedSteerCurve { get; set; }

	/// <summary>
	/// How far past the front tyre's peak the driver is allowed to steer, as a multiple of the peak
	/// slip angle. THE sharpness dial. 0 disables the limiter and restores raw lock.
	///
	/// The angle a car can use is set by grip, not by the steering rack: atan(wheelbase * a / v²). At
	/// 100 km/h that is about 3.8 degrees on the reference car, while MaxSteerAngle and the speed taper
	/// were handing out 27.4 - so the entire useful range of the input was its first 14%, and the other
	/// 86% only dragged the front past its peak. One defect, two symptoms: the car darts at the
	/// smallest input, and refuses to turn when you ask for more. Neither is a grip problem, which is
	/// why raising TireFriction never fixed it.
	///
	/// 1.5 leaves half again the peak available, so full input still visibly pushes the nose wide and a
	/// slide is still something you can ask for on purpose - but roughly two thirds of the input travel
	/// now does something, instead of one seventh. Lower is sharper and more locked to the ideal line;
	/// higher restores more of the old freedom to overdrive the front. Below 1 the tyre can never reach
	/// its own peak, so the clamp in Car.Physics.LimitToSlipAngle refuses to go there.
	///
	/// Because it is measured against where the front axle is TRAVELLING, catching a slide is
	/// unaffected: opposite lock is free in proportion to how sideways the car already is.
	/// </summary>
	[Property, Group( "Steering" ), Range( 0f, 6f )] public float SteerSlipMargin { get; set; } = 0f;

	/// <summary>
	/// Master switch for the driving aids. Off hands the car over to the tyre model with nothing
	/// shaping the result: no yaw damping (<see cref="StabilityAssist"/>), no turn-in or counter-steer
	/// torque (<see cref="TurnInAssist"/>, <see cref="CounterSteerAssist"/>), and no steering limiter
	/// (<see cref="SteerSlipMargin"/>) - the full lock the rack offers, and the consequences.
	///
	/// Gated where each aid is applied rather than by zeroing the properties, so the tuned values
	/// survive being switched off and back on, and CarTuning cannot fight it.
	///
	/// Deliberately NOT included, because neither is an aid:
	///  - traction control is a PART. The car either has the ECU fitted or it does not, and there is
	///    a deliberately poor stock profile to make the upgrade worth buying; switching it off here
	///    would quietly refund a part the player bought.
	///  - SlopeAssist is traversal, not handling. A stock car cannot pull this city's hills without
	///    it, and an options toggle that strands the player on a gradient is a trap, not a challenge.
	/// </summary>
	/// <summary>
	/// Phase Э7: Multi-tiered driving assists (PLAN.md §5.Э7).
	/// Casual = Full aids (ABS, TC, boosted self-alignment).
	/// Sport = Relaxed aids (looser thresholds, natural self-alignment).
	/// Sim = Raw mechanical simulation (no ABS, no TC, raw caster trail).
	/// </summary>
	[Property, Group( "Assists" )]
	public DrivingAssistLevel AssistLevel
	{
		get => m_assistLevel;
		set
		{
			m_assistLevel = value;
			m_assistsEnabled = ( value != DrivingAssistLevel.Sim );
		}
	}
	DrivingAssistLevel m_assistLevel = DrivingAssistLevel.Casual;

	/// <summary>
	/// Master switch for the driving aids (PLAN.md §5.Э7).
	/// Backward compatible: false maps to Sim; true maps to Casual.
	/// </summary>
	[Property, Group( "Steering" )]
	public bool AssistsEnabled
	{
		get => m_assistsEnabled;
		set
		{
			m_assistsEnabled = value;
			if ( !value && m_assistLevel != DrivingAssistLevel.Sim )
				m_assistLevel = DrivingAssistLevel.Sim;
			else if ( value && m_assistLevel == DrivingAssistLevel.Sim )
				m_assistLevel = DrivingAssistLevel.Casual;
		}
	}
	bool m_assistsEnabled = true;

	/// <summary>
	/// Phase Э4: Master multiplier for physical tire self-aligning torque Mz = -F_lat * trail (PLAN.md §3.3 & §5.Э4).
	/// Set to 0 for instant rollback.
	/// </summary>
	[Property, Group( "Steering" ), Range( 0f, 3f )] public float AligningTorqueFactor { get; set; } = 1.0f;

	/// <summary>
	/// Phase Э4: Mechanical caster trail in inches / world units (PLAN.md §3.3).
	/// Physical lever arm behind kingpin axis for steered wheels (typical 1.0 - 2.5 in).
	/// </summary>
	[Property, Group( "Steering" ), Range( 0f, 5f )] public float CasterTrail { get; set; } = 1.5f;

	/// <summary>
	/// Phase Э4: Peak pneumatic trail in inches / world units at zero slip (PLAN.md §3.3).
	/// Fades to 0 as the tire slides (1 - SlideFactor), simulating contact patch saturation.
	/// </summary>
	[Property, Group( "Steering" ), Range( 0f, 3f )] public float PneumaticTrail { get; set; } = 1.2f;

	/// <summary>
	/// Phase Э5: Yaw inertia (Izz) calibration toggle per PLAN.md §3.4 & §5.Э5.
	/// Sets Izz = m * (TargetKzRatio * wheelbase)^2 (UG2 target window kz/wheelbase in [0.483 .. 0.574]).
	/// Set to false to revert to auto-calculated PhysX collider inertia via ResetInertiaTensor().
	/// </summary>
	[Property, Group( "Mass & Inertia" )] public bool CalibrateInertiaTensor { get; set; } = true;

	/// <summary>
	/// Phase Э5: Target kz / wheelbase ratio (UG2 median = 0.524, window [0.483 .. 0.574]).
	/// </summary>
	[Property, Group( "Mass & Inertia" ), Range( 0.45f, 0.60f )] public float TargetKzRatio { get; set; } = 0.524f;

	/// <summary>
	/// Phase Э5: Exact inertia tensor computed and applied by ApplyInertiaCalibration().
	/// </summary>
	public Vector3 CalibratedInertiaTensor { get; private set; }

	[Property, Group( "Grip" )] public float TireFriction { get; set; } = 1.85f;

	/// <summary>
	/// The gravity the tyre model sizes its grip budget in: the world's own. Grip capacity comes from
	/// suspension compression, and at rest four springs carry exactly gravity, so peak lateral
	/// acceleration lands at gravity x TireFriction - a tyre's bite read in the world it is driving in,
	/// with nothing in between. Read by the AI drivers and the dyno so their cornering estimates track
	/// the physics.
	/// </summary>
	public float GripGravity => Scene.PhysicsWorld.Gravity.Length;

	// ------------------------------------------------------------------ Grip v2 --------------------
	// The arcade tire model works in VELOCITY space: each step it removes lateral slip speed from an
	// axle, capped by that axle's grip capacity. A corrector that only ever shrinks a velocity toward
	// zero (never past it) cannot oscillate, which is the whole point of v2 - the relaxation filters,
	// stiction branches and friction-circle coupling of v1 existed to damp oscillations this model
	// cannot produce. Deliberately NEW property names: nothing serialized anywhere can override them.

	/// <summary>
	/// How snappily lateral slip dies inside the grip limit, 1/s (exponential: 20 = time constant 50ms).
	/// This is the "rail" feel dial. It also sets where the slide begins: an axle breaks away when
	/// slipSpeed x GripResponse exceeds its grip capacity, so higher response = earlier, sharper breakaway.
	/// </summary>
	[Property, Group( "Grip v2" )] public float GripResponse { get; set; } = 20f;

	/// <summary>
	/// Fraction of grip capacity a SLIDING axle keeps (kinetic vs static friction). This is what makes a
	/// slide controllable rather than a spin: at 0.75 a drifting rear still corners at three quarters
	/// strength and recovers as slip speed falls. Lower = looser, longer slides.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0.3f, 1f )] public float KineticGripFraction { get; set; } = 0.82f;

	/// <summary>
	/// Width of the slide-in band, as a fraction of the grip limit. Small numbers are a knife edge -
	/// gripping one frame, sliding the next, which is what made the car let go so readily. Larger
	/// ones give the broad forgiving peak an arcade car lives on: at 1.6 the tyre still has most of
	/// its bite when asked for half again what it has.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0.2f, 3f )] public float GripFalloffBand { get; set; } = 1.6f;

	/// <summary>
	/// Seconds an axle takes to climb back from kinetic grip to full once it stops sliding. Breaking
	/// away stays instant - only the RETURN is paced. 0 restores the old immediate recovery.
	///
	/// The tyre curve is a pure function of the current slip speed, so grip came back the moment the
	/// slip did, and everything keyed to the slide came back with it in the same handful of steps: the
	/// grip cap, CounterSteerAssist vanishing, and TurnInAssist switching back on at full strength just
	/// as the car straightens. Measured on the reference car, all three completed inside ~0.24 s, which
	/// is what reads as the car suddenly snapping back onto its line at the end of a slide.
	///
	/// Real tyres do the same thing for a real reason - the contact patch has to be re-established, and
	/// force lags a slip-angle change by a relaxation length. v1 modelled that as a filter on the FORCE
	/// and it oscillated, which is why v2 removed it. This is the safe half of the same idea: pacing a
	/// COEFFICIENT that only ever withholds grip. Less force than the instantaneous curve allows cannot
	/// overshoot, so there is nothing for it to ring against.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0f, 1.5f )] public float GripRecoverySeconds { get; set; } = 0.05f;

	/// <summary>
	/// Fraction of <see cref="GripResponse"/> the corrector keeps while an axle is coming back from a
	/// slide. 1 disables this and restores the old snap.
	///
	/// GripRecoverySeconds paces the grip CAP, and that turned out to be only half the story: below
	/// the cap the applied force is slipSpeed x GripResponse, a proportional controller on lateral
	/// velocity whose time constant is 1/GripResponse - 50 ms at 20. Both axles run it at once, so
	/// whatever the cap was doing, the last of a slide was still wiped out in about a tenth of a
	/// second and the car snapped straight. Being felt with the driving aids switched OFF is what
	/// identified it as the tyre model rather than an assist.
	///
	/// Halving the gain through the recovery doubles that tail and lets the rotation die out instead
	/// of being cut off. It cannot make the car vague: while the axle is really sliding the cap is
	/// the smaller term and this does nothing, and once SlideFactor reaches 0 the gain is back to
	/// GripResponse exactly. Lower is a longer, looser settle; 1 is the old behaviour.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0.1f, 1f )] public float SlideResponseFraction { get; set; } = 1.0f;

	/// <summary>
	/// How strongly the corrector answers the part of an axle's slip that comes from the car ROTATING,
	/// as a fraction of <see cref="GripResponse"/>. 1 is the old behaviour, where rotation and
	/// translation were treated alike.
	///
	/// THE SETTLE DIAL. GripResponse has to do two unrelated jobs: it sets the breakaway slip window
	/// and it damps yaw rotation. 1.0 provides arcade Underground 2 rail grip and stability.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0.1f, 1f )] public float YawSlipResponse { get; set; } = 1.0f;

	/// <summary>
	/// PARK HOLD. Anchors a stopped, driverless car to the spot it stopped on, holding POSITION
	/// rather than fighting velocity.
	/// </summary>
	/// <remarks>
	/// The last piece of the parked-car-creeps saga, and the piece the other two could not supply.
	/// Any velocity-based answer - the corrector, stiction, damping - reaches equilibrium with a
	/// constant force at some NONZERO speed, because each step the force deposits a*dt of velocity
	/// before the answer can remove it. Road camber gives every parked car such a force, so every
	/// parked car crept at half a unit a second no matter how the grip was tuned. A position anchor
	/// answers a constant force with a constant sub-unit OFFSET instead: pushed off its point, it
	/// pushes back harder the further it is moved, and the steady state is zero speed by
	/// construction. The anchor breaks if the car is dragged past a couple of units - a genuinely
	/// steep slope or a shunt overwhelms the hold, gathers speed, and the car slides honestly.
	/// </remarks>
	[Property, Group( "Grip v2" )] public bool ParkHold { get; set; } = true;

	/// <summary>
	/// S&amp;Pace FORK: the game holds the car still and kinematic (a stage is being generated under it), even with a driver
	/// at the wheel - the parking lock would otherwise switch the body back on for a driven car every step. Not networked:
	/// set by the car's owner, who simulates it.
	/// </summary>
	public bool ExternalFreeze { get; set; }

	// Set by ProcessWheel when a wheel trace lands on a wall this step - see the wall branch.
	bool m_wheelOnWall;

	/// <summary>
	/// Speed below which <see cref="ParkHold"/> latches its anchor, in units/s. 0 disables parking
	/// entirely.
	///
	/// Historical note: this briefly also armed a per-step full slip cancel in the tyre corrector -
	/// "stiction" - which turned out to be the source of the parked-car shake rather than a cure for
	/// the creep (see the note at the corrector in Car.Physics). The name stays because the JOB
	/// stays: it marks the speed at which the car counts as trying to stand still.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0f, 60f )] public float StictionSpeed { get; set; } = 12f;

	/// <summary>Lateral grip fraction the handbrake leaves on its locked axle while held (blend-ramped over HandbrakeEngageTime). The drift entry dial.</summary>
	[Property, Group( "Grip v2" ), Range( 0f, 1f )] public float HandbrakeGripFraction { get; set; } = 0.45f;

	/// <summary>
	/// Arcade power-understeer, the one thing the differential transfer used to (badly) provide: at full
	/// throttle against the traction limit the driven axle loses this fraction of lateral grip, so the
	/// car pushes wide instead of carrying full cornering force. 0 disables.
	///
	/// HALVED from 0.12 to 0.06. This is the corner EXIT dial specifically - it only bites while the
	/// driven axle is at its traction limit under power, which is exactly the moment the car was
	/// failing to hook up and washing wide. Raising peak grip alone would not have fixed that, because
	/// the bleed is subtracted after the ceiling is chosen. A little is still wanted: at zero the car
	/// can be steered on the throttle with no penalty at all, which reads as being on rails.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0f, 0.5f )] public float PowerSteerBleed { get; set; } = 0.12f;

	/// <summary>
	/// The off-throttle mirror of <see cref="PowerSteerBleed"/>: lifting mid-corner puts the engine's
	/// braking torque through the differential, and an OPEN one lets the driven axle bleed this fraction
	/// of its cornering grip - the classic lift-off rotation. A locked decel diff keeps the axle tied
	/// together and stable (low bleed). Written by <see cref="CarTuning"/> from the installed
	/// differential's DecelLock band; hand-editable on cars without a tuning rig. 0 disables.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0f, 0.5f )] public float DecelSteerBleed { get; set; } = 0.12f;

	/// <summary>
	/// Throttle band over which <see cref="DecelSteerBleed"/> fades out, as a fraction of full
	/// throttle. 0 keeps the old behaviour: the bleed is on below 1% throttle and off above it.
	///
	/// WHY IT EXISTS. That 1% test was a one-step switch on a force. Trail-brake into a bend and the
	/// front axle is carrying the bleed - it is down a chunk of cornering grip - and the moment the
	/// driver blips, the whole of it comes back inside a single physics step while the nose is still
	/// loaded and the light rear is still following the old balance. The car snaps. Reported as
	/// "перегазовка создаёт сильную избыточную поворачиваемость", and it is the sharpest of the three
	/// regime switches the assists and bleeds had left in the model.
	///
	/// ZERO IS THE OLD BEHAVIOUR ON PURPOSE - a new [Property] arrives at the TYPE default on hotload,
	/// not at this initialiser, so a field whose zero means "off" cannot silently change a running
	/// session. Set it on the prefabs; verify on a fresh play start, never on a hotload.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0f, 1f )] public float LiftBleedBand { get; set; } = 0.35f;

	/// <summary>
	/// Small yaw torque toward the direction of travel while the rear axle is sliding - helps hold a
	/// drift angle without constant micro-correction. 0 disables.
	///
	/// WAS 2. Trimmed because it now lingers: GripRecoverySeconds paces SlideFactor's fall so grip
	/// comes back gradually, and this torque is scaled by that same SlideFactor - so it keeps pushing
	/// the car toward its travel direction through the whole recovery instead of ending with the
	/// slide. Landing on top of the driver's own correction, that reads as the car carrying on past
	/// straight and swapping ends. Lower is more work to hold a drift and less that catches it for you.
	/// </summary>
	[Property, Group( "Grip v2" )] public float CounterSteerAssist { get; set; } = 1.5f;

	/// <summary>
	/// How fast the drivetrain's torque at the wheels may change, in torque units per second. 0 lets
	/// it change instantly, which is the old behaviour.
	///
	/// The engine-braking and drive branches of the drivetrain write the same field with opposite
	/// signs, so lifting or blipping used to reverse the torque between two consecutive physics
	/// steps. On any car whose driven axle is also steered, that reversal is applied along the
	/// steered direction ahead of the mass centre - a yaw impulse the driver never asked for. A real
	/// crank has inertia; this is that inertia, expressed as a rate.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float DriveTorqueSlew { get; set; } = 2200f;

	/// <summary>
	/// Phase Э6: Rotational moment of inertia of engine crank and flywheel in kg*m^2 equivalent.
	/// Controls engine free-rev acceleration and inertia reflected through gearing (PLAN.md §3.5 & §5.Э6).
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0.05f, 1.0f )] public float FlywheelInertia { get; set; } = 0.20f;

	/// <summary>
	/// Phase Э6: Rotational moment of inertia of each wheel assembly (rim + tire) in kg*m^2 equivalent.
	/// Controls wheel spin acceleration under overload (replacing arbitrary FreeSpinRate per PLAN.md §3.5).
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0.2f, 3.0f )] public float WheelRotationalInertia { get; set; } = 1.0f;

	/// <summary>
	/// Phase Э6: Constant torque split ratio sent to the rear axle for AWD layouts (PLAN.md §3.5 & handling spec §2.3).
	/// FWD = 0.0, RWD = 1.0, AWD = 0.50 (50/50) or 0.575 (rear-bias).
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float RearTorqueSplit { get; set; } = 0.5f;

	/// <summary>
	/// Acceleration-side differential lock; authored locked differentials may use the full range.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float LsdLockRatio { get; set; } = 0.66f;

	/// <summary>Front axle accel lock; negative (-1) falls back to <see cref="LsdLockRatio"/>.</summary>
	[Property, Group( "Drivetrain" ), Range( -1f, 1f )] public float FrontDiffAccelLock { get; set; } = -1f;

	/// <summary>Front axle decel lock; negative (-1) falls back to <see cref="LsdDecelLockRatio"/>.</summary>
	[Property, Group( "Drivetrain" ), Range( -1f, 1f )] public float FrontDiffDecelLock { get; set; } = -1f;

	/// <summary>Front axle differential preload (0..0.5).</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 0.5f )] public float FrontDiffPreload { get; set; } = 0.08f;

	/// <summary>Rear axle accel lock; negative (-1) falls back to <see cref="LsdLockRatio"/>.</summary>
	[Property, Group( "Drivetrain" ), Range( -1f, 1f )] public float RearDiffAccelLock { get; set; } = -1f;

	/// <summary>Rear axle decel lock; negative (-1) falls back to <see cref="LsdDecelLockRatio"/>.</summary>
	[Property, Group( "Drivetrain" ), Range( -1f, 1f )] public float RearDiffDecelLock { get; set; } = -1f;

	/// <summary>Rear axle differential preload (0..0.5).</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 0.5f )] public float RearDiffPreload { get; set; } = 0.10f;

	/// <summary>AWD center differential accel lock (0..1).</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float CenterDiffAccelLock { get; set; } = 0.45f;

	/// <summary>AWD center differential decel lock (0..1).</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float CenterDiffDecelLock { get; set; } = 0.20f;

	/// <summary>AWD center differential preload (0..0.5).</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 0.5f )] public float CenterDiffPreload { get; set; } = 0.10f;

	/// <summary>When true, pulling the handbrake decouples the rear axle through the AWD center differential.</summary>
	[Property, Group( "Drivetrain" )] public bool HandbrakeDisengagesCenterDiff { get; set; } = true;

	/// <summary>Gain on the yaw couple induced by asymmetric left/right drive forces (0..1).</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float DiffYawTorqueGain { get; set; } = 0.25f;

	/// <summary>Two-way friction circle coupling: how strongly lateral slip trims longitudinal traction capacity (0..1).</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float LateralLonCoupling { get; set; } = 0.55f;

	/// <summary>Runtime AWD center differential front torque share (0..1).</summary>
	public float CenterDiffFrontShare { get; private set; } = 0.5f;

	/// <summary>Runtime AWD center differential rear torque share (0..1).</summary>
	public float CenterDiffRearShare { get; private set; } = 0.5f;

	/// <summary>Runtime AWD center differential effective lock ratio (0..1).</summary>
	public float CenterDiffEffectiveLock { get; private set; }

	/// <summary>True when the AWD center differential is disengaged (e.g. handbrake decoupling).</summary>
	public bool CenterDiffDisengaged { get; private set; }

	/// <summary>
	/// Phase Э6: Engine RPM at which automatic launch clutch fully engages without slipping (PLAN.md §3.5).
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 1200f, 4000f )] public float ClutchBiteRPM { get; set; } = 1800f;

	/// <summary>Launch clutch target at full throttle in 1st or Reverse. Light throttle retains ClutchBiteRPM.</summary>
	[Property, Group( "Drivetrain" ), Range( 1200f, 6000f )] public float LaunchClutchRPM { get; set; } = 4000f;

	/// <summary>
	/// How much of <see cref="PowerSteerBleed"/> a STEERED axle suffers. Power understeer belongs to
	/// the driven axle, but an all-wheel-drive car drives the front too - bleeding cornering grip
	/// there fought the steering itself and produced the heavy push this was built to avoid. A
	/// quarter keeps the flavour without the plough; 0 removes it from the front entirely.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0f, 1f )] public float SteeredAxleBleedShare { get; set; } = 0f;

	/// <summary>
	/// ARCADE TURN-IN. A yaw torque toward the way the front wheels point, applied while grounded
	/// and steering - the thing that makes an arcade racer bite into a corner instead of arguing
	/// with it. It is scaled by how much steering is asked for, fades in with speed and fades back
	/// out past <see cref="TurnInFullSpeed"/> so it never spins the car on a straight. 0 disables.
	/// </summary>
	[Property, Group( "Grip v2" ), Range( 0f, 12f )] public float TurnInAssist { get; set; } = 5.5f;

	/// <summary>Speed (units/s) at which turn-in assist reaches full strength. Below this it eases in, so parking manoeuvres stay normal.</summary>
	[Property, Group( "Grip v2" )] public float TurnInFullSpeed { get; set; } = 700f;

	/// <summary>
	/// Minimum seconds between two launch pops. Without it, a car rubbing a wall through a long
	/// corner re-armed the pop every time the body settled and left the ground higher on each
	/// touch. 1.2 s is longer than any real ramp sequence and short enough for a rhythm of jumps.
	/// </summary>
	[Property, Group( "Airborne" )] public float PopCooldown { get; set; } = 1.2f;

	/// <summary>
	/// Hard ceiling on vertical velocity right after a launch pop, units/s, at this project's single
	/// gravity. ~9 m/s - a proper jump, not a rocket. A ceiling on SPEED only reads as a ceiling on
	/// HEIGHT while gravity holds still, which it does here.
	/// </summary>
	[Property, Group( "Airborne" )] public float MaxLaunchSpeed { get; set; } = 240f;

	/// <summary>
	/// The revs the engine WOULD show if the driven wheels were gripping - chassis speed through the
	/// current ratio. The automatic shifts on this rather than on <see cref="EngineRPM"/>, because a
	/// spinning wheel's revs are not the car's: they sent the box hunting up and down through the
	/// whole burnout.
	/// </summary>
	public float GroundRPM { get; internal set; }

	/// <summary>True while a driven wheel is spinning up meaningfully faster than the road - blocks automatic upshifts.</summary>
	public bool IsWheelSpinning { get; internal set; }

	/// <summary>
	/// Longitudinal slip RATIO above which the box treats the drivetrain as spinning up and holds the
	/// gear - 0.28 means the engine is turning 28% faster than the road speed in this gear would give.
	///
	/// A ratio, not a slip speed, because raw slip also rises when a wheel slides sideways: on a
	/// front-driver every corner tripped the old speed threshold and the box refused to change up
	/// while the car was still accelerating hard. And even a genuine slip is overridden when the
	/// forward acceleration is above <see cref="UpshiftMinAccel"/> - a car that is actually gaining
	/// speed wants the next gear whatever its tyres are doing.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0.05f, 1f )] public float WheelspinShiftBlock { get; set; } = 0.28f;

	/// <summary>
	/// Slip ratio the traction control holds, or 0 for no TC. Written by CarTuning from the ECU
	/// tier; the factory system below overrides it while no ECU part is fitted.
	/// </summary>
	[Property, Group( "Traction Control" ), Range( 0f, 0.6f )] public float TractionSlipTarget { get; set; } = 0f;

	/// <summary>How fast the TC trims torque and gives it back, 1/s.</summary>
	[Property, Group( "Traction Control" ), Range( 1f, 30f )] public float TractionResponse { get; set; } = 10f;

	/// <summary>How much torque the TC may take away at most, 0..1. Below 1 it can never fully cut the engine, which keeps a slide catchable instead of the car going dead mid-corner.</summary>
	[Property, Group( "Traction Control" ), Range( 0.2f, 1f )] public float TractionMaxCut { get; set; } = 0.85f;

	/// <summary>
	/// This car left the factory with traction control - a crude one.
	///
	/// A period nannying system, not a racing differential-brake: it notices slip late, takes a lot
	/// of torque when it does, and is slow to hand it back, which is exactly how those systems felt
	/// and why the first thing anyone did was fit an aftermarket ECU. Set it on cars that should
	/// feel strangled until the player buys their way out of it; the first ECU tier replaces it with
	/// a system that lets the wheels turn (see CarPartsCatalog.Ecu).
	///
	/// Only meaningful while the stock ECU is fitted - any tier above it supplies its own numbers.
	/// </summary>
	[Property, Group( "Traction Control" )] public bool StockTractionControl { get; set; } = false;

	/// <summary>Slip target the factory system aims for - deliberately tight, see <see cref="StockTractionControl"/>.</summary>
	[Property, Group( "Traction Control" ), Range( 0.01f, 0.3f )] public float StockTractionSlipTarget { get; set; } = 0.06f;

	/// <summary>How hard the factory system grabs, 1/s. Low on purpose: it hangs on well after the slip has gone.</summary>
	[Property, Group( "Traction Control" ), Range( 0.5f, 20f )] public float StockTractionResponse { get; set; } = 4f;

	/// <summary>Torque the factory system is allowed to take, 0..1. Near-total - that flat, dead feeling.</summary>
	[Property, Group( "Traction Control" ), Range( 0.2f, 1f )] public float StockTractionMaxCut { get; set; } = 0.97f;

	/// <summary>0..1, how much torque the traction control is taking away right now - for the HUD light and the tuning readout.</summary>
	public float TractionCut { get; private set; }

	/// <summary>True while any traction control is fitted at all.</summary>
	public bool HasTractionControl => StockTractionControl || TractionSlipTarget > 0.001f;

	/// <summary>
	/// Speed-proportional drag on SOFT ground (grass/dirt/sand), 1/s - the plough effect a rolling-
	/// resistance constant cannot give. Scaled by how soft the surface is (its RollingDrag above 1,
	/// clamped at 1): at 0.12 a car doing 800 u/s across grass loses ~96 u/s^2 to the ground - enough
	/// that flooring it off-road feels reluctant, not enough to feel like a wall.
	/// </summary>
	[Property, Group( "Grip v2" )] public float SoftGroundDrag { get; set; } = 0.12f;

	/// <summary>
	/// Bump amplitude on SOFT ground, units of suspension compression (+/-). World-space deterministic
	/// value noise (integer hash, multiplayer-safe like WornAsphaltGrip) perturbs each wheel's measured
	/// compression, so grass genuinely rumbles through the springs - the wheels visibly work, the body
	/// shakes, and at speed it reads as real rough ground rather than a flat green carpet.
	/// </summary>
	[Property, Group( "Grip v2" )] public float SoftGroundBumpiness { get; set; } = 1.2f;
	/// <summary>
	/// How much of a locked wheel's OWN grip budget the handbrake demands longitudinally, 0..1. What is left
	/// for cornering follows from the friction circle: sqrt(1 - f^2).
	///
	/// A fraction, not the old speed multiplier. That version asked for speed x 1.6 newtons-equivalent, which
	/// passes the whole budget at about 190 u/s - so below walking pace the handbrake did almost nothing and
	/// above it the rear had exactly zero lateral grip. An on/off switch with a threshold, which is the
	/// arcade behaviour this was meant to get away from.
	///
	/// Asking for a share of the budget instead makes the slide the SAME depth at every speed: at 0.85 the
	/// rear keeps 53% of its cornering grip whether the car is doing 40 or 200. That is what makes it
	/// modulable - the driver sets the angle with steering and throttle, not by hitting a speed threshold.
	/// </summary>
	[Property, Group( "Grip" ), Range( 0f, 1f )] public float HandbrakeLockFraction { get; set; } = 0.85f;

	/// <summary>
	/// How fast (units/s per second) an unloaded driven wheel spins up under throttle. A wheel in the air
	/// meets no resistance, so it runs away to whatever the gearing allows - which is what puts the engine
	/// on the limiter over a jump.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float FreeSpinRate { get; set; } = 3000f;

	/// <summary>
	/// How fast that runaway bleeds off once the wheel is loaded again, units/s per second.
	///
	/// Normal grip recovery stays fast. During a short ignition cut or staged-launch release,
	/// UpdateWheelSpin limits this decay so the wheel does not lose all its momentum in two ticks.
	/// The limiter alternates cut/firing windows independently of this state.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float FreeSpinDecay { get; set; } = 9000f;

	/// <summary>
	/// Seconds the spinning-tire grip multiplier takes to travel its whole 1 -> KineticGripFraction range,
	/// both ways. The decay above is fast so the limiter bounces instead of dying, so the FORCE is what
	/// needs easing: with the blend applied raw, applied longitudinal force swung 27..140 u/s^2 inside one
	/// launch and the car read as grabbing and dropping grip on its own.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 0.5f )] public float KineticGripBlendSeconds { get; set; } = 0.12f;

	/// <summary>
	/// How far the automatic's downshift point climbs with throttle - the shift map every real automatic
	/// has. 1 = a flat RPM floor (the old behaviour, lazy in long corners); 1.5 means full throttle
	/// downshifts at 1.5x DownshiftRPM, so asking for power drops a gear instead of waiting for the revs
	/// to sag. The anti-hunting guard in HandleAutomaticShifting still refuses any downshift that would
	/// land at the upshift point, so raising this cannot make the box oscillate.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float KickdownScale { get; set; } = 1.5f;

	/// <summary>Speed (units/s) below which throttle-and-brake together holds a burnout instead of just fighting itself.</summary>
	[Property, Group( "Drivetrain" )] public float BurnoutMaxSpeed { get; set; } = 220f;

	/// <summary>
	/// Share of the brake that still holds the car during a burnout. Applied to the UNDRIVEN wheels only, so
	/// the driven pair is free to light up while the car stays put - which is what a line lock does.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1f )] public float BurnoutHoldStrength { get; set; } = 1f;

	/// <summary>
	/// How fast (RPM/sec) the engine climbs against a slipping clutch during a burnout. This is what lets a
	/// stationary car make real torque: without it the revs are pinned to wheel speed, and a standing car
	/// makes only idle torque - far too little to break traction, so the wheels never spin and the revs
	/// never rise.
	/// </summary>
	[Property, Group( "Drivetrain" )] public float ClutchSlipRevRate { get; set; } = 4500f;

	/// <summary>
	/// Grip the DRIVEN wheels keep during a line lock, as a fraction of normal.
	///
	/// Not the drift multiplier again - this one is confined to a deliberate burnout, and it stands for
	/// something real: a tire being spun in place heats, glazes and starts riding on its own melted rubber,
	/// which is why the smoke appears and why holding one is easy once it starts.
	///
	/// It is needed because the numbers do not otherwise allow it. Measured from the car: a rear wheel's
	/// budget is about 325 while full throttle in first delivers roughly 300 of force, so the tires never
	/// quite break loose and the whole effect deadlocks. This tips that balance where a driver is explicitly
	/// asking for it, and nowhere else.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0.1f, 1f )] public float BurnoutGripFactor { get; set; } = 0.5f;

	/// <summary>Seconds for the revs to settle back to what the wheels are doing after a burnout ends. Instant would drop the needle to idle the moment the brake is released, throwing away the launch.</summary>
	[Property, Group( "Drivetrain" )] public float ClutchReengageTime { get; set; } = 0.55f;

	/// <summary>
	/// Seconds for the handbrake to reach full effect after it is pulled.
	///
	/// Was effectively zero - the blend was pegged straight to 1 on press - so the rear axle went from full
	/// grip collapsed in one physics step and the car snapped sideways. Release was already
	/// eased over HandbrakeGripRecovery; this is the matching ramp on the way in, and it is what turns a
	/// pull into the rear letting go rather than being switched off.
	/// </summary>
	[Property, Group( "Grip" ), Range( 0f, 1f )] public float HandbrakeEngageTime { get; set; } = 0.12f;

	/// <summary>
	/// Seconds for a handbrake-locked axle's lateral grip to blend back to full after the handbrake
	/// is released. Instant restoration snapped the car violently straight mid-slide; this eases the
	/// rear tires back onto the friction circle so a drift exit settles instead of jerking.
	/// </summary>
	[Property, Group( "Grip" ), Range( 0f, 2f )] public float HandbrakeGripRecovery { get; set; } = 0.5f;

	/// <summary>
	/// SUPERSEDED, nothing reads it. The v1 parking hold this scaled was replaced in the v2 tire
	/// rewrite: an unpiloted car now brakes with the ordinary brake hardware (velocity-ramped,
	/// friction-circle capped - see the unpiloted branch in ApplyAxleTires) and the can't-slide
	/// guarantee lives in <see cref="ParkingLockSpeed"/>'s kinematic lock. Kept only so scenes and
	/// prefabs that serialized it keep deserializing.
	/// </summary>
	[Property, Hide] public float ParkingBrakeStrength { get; set; } = 20f;

	/// <summary>
	/// Below this speed, an unpiloted and grounded car goes fully kinematic (its Rigidbody stops
	/// being simulated) instead of merely being grip-braked - a hard guarantee it can't creep down
	/// any slope while parked. Reactivates instantly when a player enters. ~1 km/h by default;
	/// raise it if cars are visibly still sliding when they lock, lower it if they snap to a stop
	/// too abruptly.
	/// </summary>
	[Property, Group( "Grip" )] public float ParkingLockSpeed { get; set; } = 15f;

	/// <summary>
	/// How far above the contact patch the LATERAL tire force is applied - the classic arcade
	/// "roll center" trick. At 0 (fully physical) a hard high-speed corner generates enough roll
	/// torque to tip the car over, and load transfer makes it self-reinforcing; lifting the
	/// application point toward the center of mass leaves cornering force identical but removes
	/// most of the roll lever. Should stay a little below the Rigidbody's mass center height.
	///
	/// Only used when <see cref="AutoLateralForceLift"/> is off - see
	/// <see cref="Car.EffectiveLateralForceLift"/>, which derives it from the car's own geometry
	/// instead. With grip and weight on the same gravity that derivation no longer depends on gravity
	/// at all: the lever it solves for is (track / 2) * RollMarginTarget / TireFriction.
	///
	/// The lever is massCentreZ - contactZ - lift, and where the car settles on it does NOT follow the
	/// static sum, because GripLoadSensitivity makes grip follow the SQUARE ROOT of load: transferring
	/// weight onto two wheels loses grip overall, so lateral acceleration self-limits before the inside
	/// pair actually leaves the ground. Solving that loop for the reference car:
	///
	///   mu 1.45, lift 9:                          1.31g, inside wheels at 23% of static
	///   mu 1.45, derived lift:                    2.20g, inside wheels at 22% of static
	///   grippiest tyres (1.82), derived lift:     2.57g, inside wheels at 9%
	///
	/// Raise it if a fully-tyred car lifts a wheel; lower it, and stiffen the sway bars instead, if the
	/// body looks unnaturally flat. Must stay below the mass centre height or the car leans INTO corners.
	/// </summary>
	[Property, Group( "Grip" )] public float LateralForceLift { get; set; } = 15f;

	/// <summary>
	/// Derive <see cref="LateralForceLift"/> from the car's own geometry each step instead of using the
	/// authored number. On by default; see <see cref="Car.EffectiveLateralForceLift"/> for the formula.
	///
	/// Needs an authored mass centre (Rigidbody.OverrideMassCenter) to measure against - without one it
	/// quietly stands aside and the authored lift is used.
	/// </summary>
	[Property, Group( "Grip" )] public bool AutoLateralForceLift { get; set; } = true;

	/// <summary>
	/// How close to lifting its inside wheels the car is allowed to get, as a fraction of the static
	/// rollover threshold. Only read when <see cref="AutoLateralForceLift"/> is on.
	///
	/// 0.82 is the margin the car historically ran at, and feeding it back through the formula returns
/// the lift the car ran with. Lower means a flatter, safer car; higher lets it lean further before
/// the tyres give up,
	/// and past 1 it tips instead of sliding.
	/// </summary>
	[Property, Group( "Grip" ), Range( 0.3f, 1.5f )] public float RollMarginTarget { get; set; } = 0.82f;

	/// <summary>
	/// Same trick for the LONGITUDINAL tire force - the anti-stoppie lever. At 0 a full-brake
	/// stop with upgraded pads applies the whole braking force at ground level, ~20 units below
	/// the mass center; combined with load-boosted front grip the pitch torque beats the car's
	/// own weight and it stands on its nose. Lifting the application point most of the way to
	/// the mass center keeps 30-40% of the dive/squat for feel and kills the endo.
	/// </summary>
	[Property, Group( "Grip" )] public float LongitudinalForceLift { get; set; } = 12f;

	/// <summary>
	/// Caps the wheel LOAD used to compute the grip budget at this multiple of the wheel's static
	/// share (~gravity/4). Real tires don't grip proportionally harder forever - grip saturates
	/// with load ("tire load sensitivity"). Without this, a hard jump landing spikes a wheel's load
	/// to 15x static for one step, granting it a matching spike of lateral grip that yaws the car
	/// violently as it touches down one corner at a time. Only the transient landing spike is
	/// clipped; normal cornering weight transfer (~2x static) is well under the cap. The vertical
	/// spring/damper force that actually absorbs the landing is unaffected - only grip is limited.
	/// </summary>
	[Property, Group( "Grip" )] public float MaxGripLoadFactor { get; set; } = 3f;

	/// <summary>
	/// How strongly a wheel's grip follows its instantaneous suspension load, 0-1. 1 is fully
	/// linear (grip swings 1:1 with every compression spike and roll transfer - nervous over
	/// bumps); lower values compress the relationship geometrically around the static share, so
	/// a loaded-up outside wheel gains less and an unloading inside wheel keeps more. Zero load
	/// is still zero grip and a wheel at exactly its static share is unaffected, whatever this
	/// is set to - only the SWING around that point shrinks.
	/// </summary>
	[Property, Group( "Grip" ), Range( 0.1f, 1f )] public float GripLoadSensitivity { get; set; } = 0.5f;

	/// <summary>
	/// Absolute ceiling on a single wheel's vertical spring/damper force, as a multiple of its
	/// static share (~gravity/4). Unlike the old landing cap (which scaled UP with impact speed and
	/// so wasn't really a cap for a big enough fall), this is a hard limit - after a long jump, one
	/// corner landing alone could spike to 12x+ static load, and that huge one-sided vertical force
	/// (applied off-center) whips the chassis in yaw/roll even though lateral grip was fine. A hard
	/// landing now takes 2-3 steps to fully arrest instead of one - bounded per step, no spike.
	/// </summary>
	[Property, Group( "Suspension" )] public float MaxLandingForceFactor { get; set; } = 10f;

	/// <summary>
	/// How fast a tire's contact patch must actually be sliding across the ground (units/sec)
	/// before it counts as slipping for visual FX - smoke and skid marks. Being at the grip limit
	/// isn't slipping; sliding is. Without this gate, a tire merely working at its limit going
	/// straight or cruising lit up the smoke. Roughly: sideways slide for cornering, or wheelspin
	/// for a launch.
	/// </summary>
	[Property, Group( "Grip" )] public float SlipSpeedThreshold { get; set; } = 50f;

	/// <summary>
	/// Once a wheel is flagged as slipping, its exit thresholds shrink to this fraction of the
	/// normal entry thresholds before it's considered to have stopped. Without this, a real drift
	/// naturally hovers right around the raw threshold (weight transfer, small steering
	/// corrections), so the flag flickered true/false every step or two - which fragmented the
	/// skidmark ribbon into disconnected stubs and made the tire smoke/HUD SLIP indicator flicker
	/// with it. Lower = harder to release once slipping = more continuous marks/smoke, at the cost
	/// of a slip reading lingering slightly after real grip returns.
	/// </summary>
	[Property, Group( "Grip" ), Range( 0.3f, 1f )] public float SlipReleaseFraction { get; set; } = 0.7f;

	/// <summary>
	/// Speed window (units/sec) for the automatic's brake hold: with no input and the car's forward
	/// speed under this, the hold engages (see <see cref="AutoBrakeHold"/> and the hold branch in
	/// ApplyAxleTires). The name is a v1 leftover - the per-wheel stiction branch it described was
	/// removed in the v2 tire rewrite, whose continuous lateral corrector plus the kinematic
	/// <see cref="ParkingLockSpeed"/> lock cover parking without it. This threshold is its one
	/// remaining consumer.
	/// </summary>
	[Property, Group( "Grip" )] public float StictionSpeedThreshold { get; set; } = 25f;

	/// <summary>
	/// Automatic-transmission brake hold: with <see cref="ManualTransmission"/> off, a stopped car
	/// with no throttle/brake input holds itself with its brakes (like a modern automatic's
	/// brake-hold) - but the hold is capped at <see cref="BrakeForce"/> per wheel, real brakes, so
	/// a slope steep enough to overpower them makes the car move anyway. Manual-transmission cars
	/// don't get this (roll freely without input, use the handbrake), matching how the two are
	/// driven. Lateral (sideways) hold is the tires' stiction, not brakes, and applies regardless.
	/// </summary>
	[Property, Group( "Grip" )] public bool AutoBrakeHold { get; set; } = true;

	/// <summary>
	/// Slip angle (degrees, between the car's actual heading and its actual travel direction) past
	/// which the car counts as genuinely drifting - see <see cref="UpdateDriftState"/>. This is the
	/// standard arcade-racer definition: how far the nose is pointed away from where the car is
	/// actually going, not any single wheel's raw slip speed. Below this the car is just cornering
	/// hard, however much an individual tire happens to be sliding.
	/// </summary>
	[Property, Group( "Grip" )] public float DriftSlipAngle { get; set; } = 13f;

	/// <summary>
	/// Slip angle (degrees) past which the car counts as having LOST the drift - spun out, sliding
	/// near-sideways - rather than holding it, so <see cref="IsDrifting"/> drops. This replaced an
	/// all-four-wheels-slipping exclusion that turned out to fire routinely mid-drift (see
	/// <see cref="UpdateDriftState"/>) and kept legitimate drifts from registering.
	/// </summary>
	[Property, Group( "Grip" )] public float MaxDriftSlipAngle { get; set; } = 70f;

	/// <summary>
	/// The slip angle must stay past <see cref="DriftSlipAngle"/> continuously for this many seconds
	/// before <see cref="IsDrifting"/> actually flips true - a quick correction that snaps the angle
	/// back out (a brief flick, a bump) shouldn't instantly count as "in a drift" for the systems
	/// reading the flag (camera, nitro gain, style scoring). Kept small - this is a commit-to-the-
	/// slide debounce, not meant to be felt as input lag.
	/// </summary>
	[Property, Group( "Grip" )] public float DriftTransitionSeconds { get; set; } = 0.2f;

	/// <summary>
	/// How long the drift conditions may lapse (a step of wheel-lift over a bump, the angle grazing
	/// the threshold) before the drift state actually resets - without this, one bad 60Hz step
	/// restarted the whole <see cref="DriftTransitionSeconds"/> countdown and bumpy-road drifts never
	/// registered at all. Also smooths the EXIT: a drift ends this long after conditions genuinely
	/// stop, not the instant they first flicker.
	/// </summary>
	[Property, Group( "Grip" )] public float DriftGraceSeconds { get; set; } = 0.15f;

	/// <summary>Below this speed (units/sec) <see cref="IsDrifting"/> can't trigger regardless of
	/// slip angle - parking-lot shuffles and slow U-turns are not drifts. 383 u/s = 35 km/h.</summary>
	[Property, Group( "Grip" )] public float DriftMinSpeed { get; set; } = 383f;

	/// <summary>
	/// Hidden yaw damper, the arcade-racer stability aid: bleeds rotation the STEERING did not ask
	/// for, at a rate that grows with vehicle speed, catching the violent snap-rotation when a rear
	/// wheel momentarily skims over a bump and loses grip at high speed. Fades out with the handbrake
	/// so deliberate drifts spin freely. 0 disables.
	///
	/// RESTORED at 2.5 now that v2 handling is settled. It was zeroed during the v1 rework so the assist
	/// would stop masking the real behaviour - and then never switched back on, which left every car,
	/// player and AI alike, with nothing damping yaw at all. That reads as the whole field sliding, and
	/// no amount of tire tuning fixes it because the tires were never the problem.
	///
	/// "Did not ask for" is the load-bearing part, and it was not always true: this damped the ABSOLUTE
	/// yaw rate, so it fought cornering and spinning with equal enthusiasm - at 2.5 it pulled a car at
	/// 100 km/h toward zero rotation with a 1.33 s time constant, all the way through every bend, which
	/// is felt as chronic understeer no tyre setting can cure. See Car.Physics.ApplyStabilityAssist for
	/// what replaced it and why the handbrake's hard on/off switch had to go with it.
	///
	/// Deliberately modest: it is a safety net for the momentary rear-wheel skim over a bump, not a
	/// substitute for grip.
	/// </summary>
	[Property, Group( "Grip" )] public float StabilityAssist { get; set; } = 2.5f;

	/// <summary>
	/// Phase Э1 rollback toggle: D1 StabilityAssist is disabled by default to prevent scripted AngularVelocity damping.
	/// </summary>
	[Property, Group( "Assists" )] public bool EnableLegacyStabilityAssist { get; set; } = false;

	/// <summary>
	/// Phase Э1 rollback toggle: D2-D7 damping mechanisms disabled by default per PLAN.md.
	/// </summary>
	[Property, Group( "Assists" )] public bool EnableLegacyDamping { get; set; } = false;

	/// <summary>
	/// Phase Э1 rollback toggle: A1-A2 synthetic turn-in / countersteer torques disabled by default per PLAN.md.
	/// </summary>
	[Property, Group( "Assists" )] public bool EnableLegacyAssists { get; set; } = false;

	/// <summary>
	/// Phase Э2 rollback toggle: Legacy Pacejka shape formula disabled by default per PLAN.md §3.1 &amp; §5.Э2.
	/// </summary>
	[Property, Group( "Assists" )] public bool EnableLegacyTirePacejka { get; set; } = false;

	/// <summary>
	/// Phase Э6 rollback toggle: When true, uses legacy DriveTorqueSlew rate-limiter.
	/// When false (default), drive torque is physically filtered by engine flywheel and wheel rotational inertia per PLAN.md §3.5 &amp; §5.Э6.
	/// </summary>
	[Property, Group( "Assists" )] public bool EnableLegacyDriveTorqueSlew { get; set; } = false;

	/// <summary>
	/// Derives effective tire friction mu for an axle, applying axle asymmetry with driven axle bonus (PLAN.md §3.1).
	/// FWD: a = -0.028 (front bonus), AWD: a = +0.041 (rear agility), RWD: a = +0.036 (rear traction).
	/// </summary>
	public float GetAxleTireFriction( CarAxle axle )
	{
		if ( axle is null )
			return TireFriction;

		if ( axle.TireFrictionOverride > 0f )
			return axle.TireFrictionOverride;

		bool frontDriven = FrontAxle?.IsDriven ?? false;
		bool rearDriven = RearAxle?.IsDriven ?? true;

		float a;
		if ( frontDriven && !rearDriven )
			a = -0.028f; // FWD
		else if ( frontDriven && rearDriven )
			a = 0.041f;  // AWD
		else
			a = 0.036f;  // RWD

		// μ_front = μ * (1 - a), μ_rear = μ * (1 + a)
		float factor = ( axle == FrontAxle ) ? ( 1f - a ) : ( 1f + a );
		return TireFriction * factor;
	}


	[Property, Group( "Tires" )] public float TirePressure { get; set; } = 30f;
	[Property, Group( "Tires" )] public float IdealTirePressure { get; set; } = 30f;
	[Property, Group( "Tires" )] public float PressureSensitivity { get; set; } = 0.02f;

	/// <summary>
	/// The <see cref="Sandbox.Surface.Friction"/> value that counts as "neutral" (1x) grip -
	/// matches the engine's default.surface. A hit surface's own Friction is scaled against this,
	/// so e.g. slippy_wheels.surface (Friction 0.01) comes out to roughly 0.0125x grip.
	/// </summary>
	[Property, Group( "Tires" )] public float ReferenceSurfaceFriction { get; set; } = 0.8f;

	/// <summary>
	/// Quick per-surface grip multipliers, matched by the hit <see cref="Sandbox.Surface"/>'s
	/// <see cref="Sandbox.Resource.ResourceName"/> (e.g. "grass" for "surfaces/grass.surface").
	/// Checked before falling back to <see cref="ReferenceSurfaceFriction"/> scaling - lets you
	/// tune terrain feel without creating/editing .surface assets.
	///
	/// Arguments are (name, grip, rollingDrag, gripVariance, varianceCell). Drag above 1 also switches
	/// on the suspension's bump noise, so it is what makes a surface feel UNEVEN; variance makes it
	/// feel PATCHY. Paving is usually a little of both.
	///
	/// A car's own copy of this list is what actually runs, and it is serialized - so a car authored
	/// before an entry was added here keeps the old list, silently. Adding a surface means adding it
	/// to the prefabs too.
	/// </summary>
	[Property, Group( "Tires" )] public List<SurfaceGripOverride> SurfaceGripOverrides { get; set; } = new()
	{
		new( "asphalt", 1f ),
		// Secondary roads. Matched EXACTLY, before the substring pass would hand it to "asphalt" -
		// 0.895 +- 0.065 is the same 0.83..0.96 band the old bespoke WornAsphaltGrip produced.
		new( "asphalt_worn", 0.895f, 1f, 0.065f ),
		new( "concrete", 0.95f ),
		// The plaza slabs. Polished stone: slicker than concrete, and never quite flat - the drag
		// gives the suspension its bump field, the variance gives the tyre good and bad slabs. Left
		// alone it resolved through the friction fallback to 1.025x, i.e. GRIPPIER than asphalt.
		new( "granite", 0.9f, 1.1f, 0.06f ),
		// Old-town streets. Rounder and lumpier than the plaza, and wet in the shade.
		new( "cobblestone", 0.88f, 1.15f, 0.05f ),
		// pedestrian paving: grip deliberately under the 0.9 threshold so the camera's
		// offroad shake branch fires on it, same as dirt; slight seam-rattle drag
		new( "tile", 0.85f, 1.1f ),
		new( "dirt", 0.7f, 1.8f ),
		new( "gravel", 0.65f, 2f ),
		new( "grass", 0.55f, 2.5f ),
		new( "sand", 0.5f, 3f ),
		new( "mud", 0.45f, 3f ),
		new( "rock", 0.85f ),
		// Piers and boardwalks. Slippery, and patchy where the planks are damp.
		new( "wood", 0.65f, 1.05f, 0.05f ),
		new( "metal", 0.5f ),
		new( "puddle", 0.35f, 1.5f ),
		new( "water", 0.35f, 2f ),
		new( "snow", 0.42f, 2.0f, 0.03f ),
		new( "ice", 0.24f, 0.85f, 0.04f ),
	};

	[Property, Group( "Aero" )] public Curve DownforceCurve { get; set; }

	/// <summary>Downforce applied at the front axle, not the center of mass - imbalancing this vs <see cref="RearDownforceStrength"/> shifts front/rear grip and induces a real pitch moment, like a mismatched splitter/wing.</summary>
	[Property, Group( "Aero" )] public float FrontDownforceStrength { get; set; } = 100f;

	/// <summary>Downforce applied at the rear axle. See <see cref="FrontDownforceStrength"/>.</summary>
	[Property, Group( "Aero" )] public float RearDownforceStrength { get; set; } = 150f;

	/// <summary>Aerodynamic drag coefficient - opposes velocity with a force proportional to speed squared, so top speed is an emergent balance against drivetrain force rather than a hard cap. Default puts the drag-thrust balance at ~1990 u/s = a true 182 km/h (1 unit = 1 inch), matching the Mk1 GTI.</summary>
	// Sized so drag equals top-gear thrust at MaxSpeed (1990 u/s = 182 km/h) with the realistic
	// 120 PeakTorque - the car plateaus at its true top speed instead of hitting a wall.
	[Property, Group( "Aero" )] public float DragCoefficient { get; set; } = 0.0000076f;

	/// <summary>
	/// Share of aero drag removed when fully inside another car's wake. Drafting used to be worth style
	/// points and a prettier contrail and nothing else - the tow you can see had no effect you could
	/// feel. 0.35 is a real but modest gain: sitting in the slipstream on a long straight reels the car
	/// ahead in instead of holding station behind it.
	///
	/// Applied in ApplyAero against <see cref="DraftAmount"/>, NOT by writing DragCoefficient - that
	/// field is re-derived from the aero parts by CarTuning.Apply on every awake and part change, so
	/// anything written into it directly is undone without warning.
	/// </summary>
	[Property, Group( "Aero" ), Range( 0f, 0.7f )] public float DraftDragReduction { get; set; } = 0.35f;

	/// <summary>
	/// How deep in another car's wake this car currently is, 0..1 - driven by whatever detects the
	/// draft (CarStylePoints for the player). Runtime state, deliberately not serialized.
	/// </summary>
	public float DraftAmount { get; set; }

	[Property, Group( "Aero" ), Range( 0f, 10f )] public float AirStabilizationStrength { get; set; } = 1.5f;
	[Property, Group( "Aero" )] public float AirAngularDamping { get; set; } = 0.5f;

	/// <summary>How strongly an airborne car pitches its nose to FOLLOW ITS FLIGHT ARC (the
	/// arcade-racer jump feel). Kills the backflip tendency at takeoff - the rear suspension's
	/// last shove plus the under-CG drive force leave every launch with a nose-up spin, and
	/// plain damping only slows it; this actively points the car along where it's flying.</summary>
	[Property, Group( "Aero" ), Range( 0f, 10f )] public float AirPitchFollowStrength { get; set; } = 2f;

	/// <summary>Fraction of the PITCH spin stripped once at the moment the car leaves the ground.
	/// The launch kick (rear suspension's last shove + under-CG drive force) is an impulse - the
	/// follow/damping torques above only fight it gradually, so a strong kick still reads as a
	/// backflip. This removes the kick itself at its source; yaw and roll are untouched.</summary>
	[Property, Group( "Aero" ), Range( 0f, 1f )] public float TakeoffPitchKill { get; set; } = 0.85f;

	/// <summary>Per-second decay rate of ROLL spin while airborne. Hitting a kicker mid-corner
	/// loads one side's springs harder than the other, so their final shove is a roll impulse -
	/// left alone it flips the car onto its side before the (deliberately weak) air-stabilization
	/// torque can catch it. A continuous bleed (rather than a one-shot kill at the takeoff edge,
	/// which visibly froze tumbles mid-air) drains the spin over the first fraction of a second of
	/// flight, so it reads as settling, not stopping. Yaw is untouched so slides carry into the air.</summary>
	[Property, Group( "Aero" ), Range( 0f, 10f )] public float AirRollDamping { get; set; } = 4f;

	/// <summary>Upward pop at the moment of takeoff, scaled by speed AND by how loaded the
	/// suspension was just before leaving the ground - a raycast suspension releases the ramp lip
	/// instantly instead of returning the springs' energy like a real wheel, so ramps read glued.
	/// A compressed-at-the-lip car (real kicker) pops hard; rolling off a curb barely registers.
	/// 0 = off. At 0.5, a loaded car at full speed gains ~2-4 m/s of vertical.
	///
	/// The pop is a velocity impulse and therefore gravity-blind, but what a player reads off a ramp is
/// HEIGHT, and height is v²/2g. One gravity means one meaning: the number below is a plain taste
/// dial - lower for flatter, more grounded ramps.</summary>
	[Property, Group( "Aero" ), Range( 0f, 1.5f )] public float TakeoffPop { get; set; } = 0.04f;

	/// <summary>
	/// Impact speed along the contact normal (units/sec) a collision needs to reach before it
	/// counts as a "hard" hit at all - below this, nothing happens: no extra shove, no
	/// <see cref="OnHardCollision"/> event. Filters out the constant light nudges of queued traffic
	/// or a graze against a wall so only real hits register.
	/// </summary>
	[Property, Group( "Collision" )] public float MinCollisionDramaSpeed { get; set; } = 150f;

	/// <summary>Fraction of impact speed added as an extra separating shove on a car-vs-car hit, on top of whatever the engine's own rigid-body solver already resolved.</summary>
	[Property, Group( "Collision" )] public float DramaImpulseScale { get; set; } = 0.5f;

	/// <summary>Hard ceiling on the extra shove speed, so a genuinely huge hit still reads as a bad crash rather than launching either car.</summary>
	[Property, Group( "Collision" )] public float MaxDramaSpeedBoost { get; set; } = 300f;

	/// <summary>How much of the shove turns into spin, scaled by how off-center the hit landed (a corner clip should visibly rock the car; a dead-center shove shouldn't spin it at all).</summary>
	/// <summary>
	/// How much of a hit's impulse becomes SPIN. This is the single biggest contributor to cars
	/// pirouetting off light contact - halved from 0.025 because the old value turned a glancing clip
	/// into a full rotation, which reads as weightless.
	/// </summary>
	[Property, Group( "Collision" )] public float DramaSpinScale { get; set; } = 0.012f;

	/// <summary>Hard ceiling on the extra spin, in rad/s.</summary>
	[Property, Group( "Collision" )] public float MaxDramaSpin { get; set; } = 1.8f;

	/// <summary>Impact speed ABOVE MinCollisionDramaSpeed that earns full loosening. Larger = only genuine slams unsettle the car; the taps in between scale smoothly from nothing.</summary>
	[Property, Group( "Collision" )] public float CollisionSeverityRange { get; set; } = 650f;

	/// <summary>How much of the stability assist a full-severity hit is allowed to switch off, 0..1. Below 1 the car keeps a core of composure even in a big hit, so it slides rather than pirouettes.</summary>
	[Property, Group( "Collision" ), Range( 0f, 1f )] public float CollisionAssistCut { get; set; } = 0.95f;

	/// <summary>
	/// Lateral-grip multiplier at FULL collision loosening. A car-vs-car hit hands out spin and a
	/// shove, but with full tire grip and stability assist those die within a couple of physics
	/// steps and every hit reads as riding on rails. For a moment after a hard hit the tires let
	/// go to this fraction (and stability assist stands down), so cars can genuinely spin each
	/// other out; grip blends back over <see cref="CollisionGripRecovery"/>.
	/// </summary>
	[Property, Group( "Collision" ), Range( 0f, 1f )] public float CollisionGripMultiplier { get; set; } = 0.45f;

	/// <summary>Seconds for tire grip and stability assist to blend back to full strength after a hard car-vs-car hit.</summary>
	/// <summary>
	/// Seconds for tire grip and stability assist to blend back to full after a hard car-vs-car hit.
	///
	/// This is what decides how long a spin LASTS. At 1.2s a car sent sideways had full grip back before
	/// it had finished rotating, so it caught itself and drove on as if nothing had happened - the hit
	/// looked violent but cost nothing. Stretched so a big one genuinely takes a while to gather up. The
	/// loosening is proportional to how hard the hit was, so a light knock still clears almost at once.
	/// </summary>
	[Property, Group( "Collision" ), Range( 0f, 6f )] public float CollisionGripRecovery { get; set; } = 3.0f;

	/// <summary>
	/// Fires once per new hard collision (gated by <see cref="MinCollisionDramaSpeed"/>) with the
	/// impact speed along the contact normal, and - if the other object was also a Car - that Car,
	/// otherwise null (a hard hit against a wall/prop still fires this with a null Car). A traffic
	/// AI driver subscribes to this to know when it's been hit hard enough to be taken out of service.
	/// </summary>
	public event Action<float, Car> OnHardCollision;

	/// <summary>Survey tool: log every impact against the WORLD (walls, kerbs, scenery) with its position, so snag points in the track can be located from the data rather than by eye. Noisy - turn on for a lap or two.</summary>
	[Property, Group( "Collision" )] public bool LogWorldHits { get; set; }

	/// <summary>Minimum impact speed (units/s) worth logging when <see cref="LogWorldHits"/> is on - filters out the constant kerb rumble.</summary>
	[Property, Group( "Collision" )] public float WorldHitLogSpeed { get; set; } = 120f;

	/// <summary>How many fixed steps of history the snag recorder keeps either side of a hit. 25 is about half a second each way.</summary>
	[Property, Group( "Collision" )] public int SnagWindowFrames { get; set; } = 25;

	// NITRO LIVES ON ITS OWN COMPONENT (CarNitro) - force, drain, recharge, overcharge and the action
	// name all moved there, so a car without that component simply has no nitro. Read the bottle through
	// the passthroughs below (NitroCharge / IsNitroActive), or the component itself via Nitro.

	/// <summary>How upright (dot of local Up vs world Up) counts as a safe spot to remember for <see cref="Recover"/> - 1 is dead level, 0 is on its side.</summary>
	[Property, Group( "Reset" ), Range( 0f, 1f )] public float MinUprightDotForValidPosition { get; set; } = 0.7f;

	/// <summary>Vertical nudge applied above the remembered position on reset, so the car doesn't spawn re-clipped into the ground.</summary>
	[Property, Group( "Reset" )] public float RespawnHeightOffset { get; set; } = 20f;

	/// <summary>How long after a reset the chassis ignores DYNAMIC objects (other cars, physics props) so the car can't be respawned violently into one - static map geometry still collides normally the whole time.</summary>
	[Property, Group( "Reset" )] public float ResetInvincibilityDuration { get; set; } = 2f;

	/// <summary>
	/// Auto-recovers the player's car (same as pressing <see cref="ResetAction"/>) after
	/// <see cref="StuckRecoveryDelay"/> seconds in either of two unrecoverable states:
	/// ROLLED OVER - on its roof or side (<see cref="RolledOverMaxUpDot"/>) with no weight on any
	/// wheel's suspension - or TUMBLING AFTER A CRASH - airborne and spinning fast
	/// (<see cref="TumbleSpinThreshold"/>) within <see cref="RecentCollisionWindow"/> seconds of a
	/// hard car-vs-car hit. A clean long jump triggers neither: zero suspension load alone doesn't
	/// count while the car is upright and not post-crash. Only applies while
	/// <see cref="IsPlayerControlled"/> - never fires on a parked or AI-driven car.
	/// </summary>
	[Property, Group( "Reset" )] public bool AutoRecoverWhenStuck { get; set; } = true;

	/// <summary>Angular speed (rad/s) past which an airborne post-crash car counts as tumbling for <see cref="AutoRecoverWhenStuck"/>. ~2 is a violent end-over-end, well past any deliberate jump rotation.</summary>
	[Property, Group( "Reset" )] public float TumbleSpinThreshold { get; set; } = 2f;

	/// <summary>How long after a hard car-vs-car hit the airborne-tumbling recovery condition stays armed, in seconds.</summary>
	[Property, Group( "Reset" )] public float RecentCollisionWindow { get; set; } = 10f;

	/// <summary>
	/// How far over the car must be for <see cref="AutoRecoverWhenStuck"/> to count it as rolled:
	/// the dot of the car's local Up against world Up must be BELOW this. 0.35 ≈ tipped more than
	/// ~70° - past the point the suspension could ever right it - covering both "on its side" and
	/// "on its roof" while never matching any drivable attitude, banked corners included.
	/// </summary>
	[Property, Group( "Reset" ), Range( -1f, 1f )] public float RolledOverMaxUpDot { get; set; } = 0.35f;

	/// <summary>Seconds of near-zero total suspension load before <see cref="AutoRecoverWhenStuck"/> triggers.</summary>
	[Property, Group( "Reset" )] public float StuckRecoveryDelay { get; set; } = 3.5f;

	/// <summary>
	/// Coulomb friction coefficient for the CHASSIS sliding on the ground - i.e. the car on its roof or
	/// side. Deceleration is this times gravity, so 0.55 sheds about 470 u/s per second.
	///
	/// Exists because the chassis colliders sit on surfaces/slippy_wheels.surface (Friction 0.01) on
	/// purpose - that is what makes the car slide along barriers rather than catch on them, and
	/// CarWallSmoothing assumes it. This restores realistic friction for the one case that surface gets
	/// badly wrong, without touching the case it gets right. 0 disables it.
	/// </summary>
	[Property, Group( "Reset" )] public float BodyScrapeFriction { get; set; } = 0.55f;

	/// <summary>How fast (1/sec) a rolled-over car's spin is bled off while the chassis is scraping. Sheet metal on tarmac does not pirouette.</summary>
	[Property, Group( "Reset" )] public float BodyScrapeSpinDamping { get; set; } = 2.5f;

	/// <summary>How far below the car's origin the scrape probe looks for ground, in units. Must clear the body's own half-height but stay short enough that a car tumbling in mid-air does not register as scraping.</summary>
	[Property, Group( "Reset" )] public float BodyScrapeProbe { get; set; } = 45f;


	/// <summary>
	/// How far <see cref="AutoRecoverWhenStuck"/> searches from the car's current position for a
	/// walkable NavMesh point to recover onto, before falling back to the last remembered safe
	/// spot. Keeps the auto-recovery from teleporting the player clear across the map to some
	/// distant walkable island - if nothing NavMesh-walkable is actually nearby, the old
	/// last-safe-position fallback is almost always the better choice anyway.
	/// </summary>
	[Property, Group( "Reset" )] public float AutoRecoveryNavMeshSearchRadius { get; set; } = 2000f;

	[Property, Group( "Input Actions" )] public string HandbrakeAction { get; set; } = "Handbrake";

	/// <summary>Action name for a sequential upshift (R → N → 1 → 2 → ... → top gear). Define it in Project Settings → Input.</summary>
	[Property, Group( "Input Actions" )] public string ShiftUpAction { get; set; } = "ShiftUp";

	/// <summary>Action name for a sequential downshift (top gear → ... → 1 → N → R). Define it in Project Settings → Input.</summary>
	[Property, Group( "Input Actions" )] public string ShiftDownAction { get; set; } = "ShiftDown";

	/// <summary>Action name for <see cref="Reset"/> - flips/un-sticks the car back to its last remembered safe position. Define it in Project Settings → Input.</summary>
	[Property, Group( "Input Actions" )] public string ResetAction { get; set; } = "Reset";

	/// <summary>
	/// How long <see cref="ResetAction"/> has to be held before the car resets, in seconds. Set to 0
	/// for an instant tap-to-reset on non-seated cars. On a pad with <see cref="CarSeat"/>, a hold
	/// disambiguates reset from tapping the same button to leave the seat - the seat reads this same
	/// threshold so the two gestures can never overlap.
	/// </summary>
	[Property, Group( "Input Actions" ), Range( 0f, 2f )] public float ResetHoldTime { get; set; } = 0.5f;

	/// <summary>
	/// If true, bypasses named Input Actions entirely and reads WASD/Space/Shift/Q/E/R straight
	/// from the keyboard via <c>Input.Keyboard</c>. Per s&amp;box's own docs this is a fallback,
	/// not a replacement - raw keys can't be rebound by players at all, unlike everything above.
	/// Useful on a fresh project whose Input Settings don't have Forward/Backward/Left/Right/
	/// Jump/Run configured yet, or to sanity-check whether a "car doesn't respond to input"
	/// problem is actually a missing action configuration rather than a physics bug.
	/// </summary>
	[Property, Group( "Input Actions" )] public bool UseRawKeyboardInput { get; set; } = false;

	/// <summary>Current nitro charge, 0 - <see cref="CarNitro.MaxCharge"/>. Zero when this car has no
	/// <see cref="CarNitro"/> component, which is how a project says "no nitro here".</summary>
	public float NitroCharge => Nitro.IsValid() ? Nitro.Charge : 0f;

	/// <summary>True while nitro is actually firing (held with charge remaining) - drives camera shake and FX.</summary>
	public bool IsNitroActive => Nitro.IsValid() && Nitro.IsFiring;

	/// <summary>The nitro bolt-on, if this car has one. Resolved lazily and re-checked, so adding or
	/// removing the component at runtime needs no wake-up call on the car.</summary>
	public CarNitro Nitro => nitro.IsValid() ? nitro : ( nitro = GetComponent<CarNitro>() );

	CarNitro nitro;

	/// <summary>True if any wheel is touching ground.</summary>
	public bool IsGrounded =>
		FrontAxle.Left.IsGrounded || FrontAxle.Right.IsGrounded ||
		RearAxle.Left.IsGrounded || RearAxle.Right.IsGrounded;

	/// <summary>True while a handbrake-locked axle is sliding sideways.</summary>
	public bool IsDrifting { get; private set; }

	public float Speed => Rigidbody is null ? 0f : Rigidbody.Velocity.Length;

	/// <summary>
	/// Engine unit conversion: 1 s&amp;box unit = 1 inch = 0.0254 m. Verified against the engine
	/// itself, not Source 1 folklore: the citizen model's own source comment ("letting the engine
	/// take care of the conversion to inches"), Sandbox.System.xml's "Source: ... scale = inches"
	/// coordinate doc, MathX.InchToMeter(1) == 0.0254 in the shipped DLL, and PlayerController's
	/// default BodyHeight of 72 (= a 6ft capsule). The old 0.01905 here (0.75in/unit, 16 units/ft)
	/// was Source 1 Hammer lore and under-reported every displayed speed by 25%.
	/// </summary>
	public const float MetersPerUnit = 0.0254f;

	/// <summary>Speed in km/h at Source scale (0.75 inches per unit).</summary>
	public float SpeedKmh => Speed * MetersPerUnit * 3.6f;

	/// <summary>Speed in mph at Source scale (0.75 inches per unit).</summary>
	public float SpeedMph => Speed * MetersPerUnit * 2.2369363f;

	/// <summary>Current simulated engine speed, in RPM.</summary>
	public float EngineRPM { get; private set; }

	/// <summary>Current gear: -1 = Reverse, 0 = Neutral, 1..N = forward gear N (index N-1 into <see cref="GearRatios"/>).</summary>
	public int CurrentGear { get; private set; }

	/// <summary>"R", "N", or the gear number - <see cref="CurrentGear"/> formatted for display.</summary>
	public string GearLabel => CurrentGear switch
	{
		< 0 => "R",
		0 => "N",
		_ => CurrentGear.ToString(),
	};

	/// <summary>Current turbo boost contribution to crank torque, smoothed for spool lag.</summary>
	public float CurrentBoost { get; private set; }

	/// <summary>
	/// How hard the engine is actually working right now: crank torque being produced, as a fraction
	/// of <see cref="PeakTorque"/>. Can exceed 1 on boost.
	///
	/// This is the signal a sampled engine loop has no way to represent, and the reason the sound
	/// was flat: <see cref="EngineRPM"/> alone cannot tell dragging the car up a hill at full
	/// throttle from coasting down the other side at the same revs. Load is what separates them -
	/// it is the amount of fuel being burnt, so it sets how loud each combustion pulse is.
	///
	/// In neutral there is no load in the drivetrain sense, but fuel still burns when the driver
	/// blips it, so free revving reports a reduced load rather than zero.
	/// </summary>
	public float EngineLoad { get; private set; }

	/// <summary>
	/// True while the engine is NOT being allowed to fire - the rev limiter's interrupter
	/// (<see cref="RevLimiterCutSeconds"/>), over-gearing, or the factory speed limiter's fuel cut.
	///
	/// Deliberately a separate signal from load. Load going to zero and ignition being cut sound
	/// nothing alike: the first is an engine going quiet, the second is an engine still spinning at
	/// the redline with the fuel taken away, which is where the limiter's hard stutter comes from.
	/// </summary>
	public bool IsIgnitionCut { get; private set; }

	/// <summary>
	/// True specifically while the REV LIMITER's interrupter is cutting, as opposed to the other
	/// things that stop the engine firing.
	///
	/// Kept separate because it sounds nothing like them. A gearshift or the speed limiter closes
	/// the throttle and takes the fuel away, so the engine genuinely goes quiet. An ignition-cut
	/// limiter does not: fuel keeps being delivered while the spark is interrupted, so some
	/// cylinders still light, and the unburnt charge from the ones that did not lights again in the
	/// hot exhaust. That is why bouncing off a limiter is one of the LOUDEST noises a car makes -
	/// a ragged crackling and spitting - and treating it as "engine off for 60ms" makes the car
	/// fall silent exactly where it should be shouting.
	/// </summary>
	public bool IsRevLimiting { get; private set; }

	/// <summary>True during the torque interruption of a gear change (see <see cref="ShiftDuration"/>).</summary>
	public bool IsShifting => ShiftTimer > 0f || Time.Now < remoteShiftUntil;

	/// <summary>Proxy side: a gear change reported by the owner keeps <see cref="IsShifting"/> up for <see cref="ShiftDuration"/>, since a proxy has no drivetrain step to run the timer.</summary>
	float remoteShiftUntil;

	/// <summary>True while the post-<see cref="Recover"/> ghost window is active - the car ignores other cars/props (but still collides with the static map).</summary>
	public bool IsRecoveryInvincible => ResetInvincibilityTimer > 0f;

	/// <summary>Resource name of the surface under whichever wheel currently carries the most load, or "Airborne" if none are grounded.</summary>
	public string CurrentSurfaceName { get; private set; } = "Airborne";

	/// <summary>Grip multiplier <see cref="CurrentSurfaceName"/> is contributing right now.</summary>
	public float CurrentSurfaceGripMultiplier { get; private set; } = 1f;

	/// <summary>Raw forward/back drive input, -1..1.</summary>
	public float ThrottleInput => DriveInput;

	/// <summary>
	/// Throttle pedal on its own, 0..1 - a pad's right trigger, or W. Separate from
	/// <see cref="ThrottleInput"/> (which is the two pedals subtracted into one axis) because a brake
	/// that only knows the axis cannot be pressed while the gas is.
	/// </summary>
	public float ThrottlePedal { get; private set; }

	/// <summary>Brake pedal on its own, 0..1 - a pad's left trigger, or S. Scales the brake force: half a
	/// pedal is half the braking (see Car.Physics.cs), which is the whole point of an analog pedal.</summary>
	public float BrakeInput { get; private set; }

	/// <summary>True while the driver is actually asking for throttle, read from the pedal rather than
	/// the two-pedal axis. Anything that must know the INSTANT of a lift - the turbo's blow-off above
	/// all - has to look at the pedal, the same way the line lock reads its two pedals directly.</summary>
	public bool ThrottlePressed { get; private set; }

	/// <summary>Raw steering input, -1..1.</summary>
	public float SteeringInput => SteerInput;

	public bool IsHandbrakeHeld => HandbrakeHeld;

	/// <summary>
	/// Staged on the grid: the car is held for the countdown but the driver may still build revs.
	///
	/// The freeze works by clearing IsPlayerControlled, and Car.Input answers that by zeroing every input
	/// and returning - so the throttle was not merely ineffective, it was never read. This lets the throttle
	/// through while still refusing drive torque, which is what makes choosing a launch RPM possible.
	/// </summary>
	[Property, Group( "Drivetrain" )] public bool LaunchStaging { get; set; }

	/// <summary>
	/// Centre of the perfect-launch rev window, as a fraction of redline. Expressed as a fraction rather
	/// than an RPM so the window follows the engine: a tuned car whose redline has moved keeps a window in
	/// the same place relative to its own power, instead of one that silently drifts off the torque peak.
	/// </summary>
	[Property, Group( "Launch" ), Range( 0.2f, 0.95f )] public float PerfectLaunchCentre { get; set; } = 0.62f;

	/// <summary>Half-width of the window, again as a fraction of redline. Miss by more than this and the launch scores nothing.</summary>
	[Property, Group( "Launch" ), Range( 0.02f, 0.3f )] public float PerfectLaunchWidth { get; set; } = 0.08f;

	/// <summary>Extra crank torque at a dead-centre launch, as a fraction. Scaled by how close the launch was and bled off over its duration.</summary>
	[Property, Group( "Launch" ), Range( 0f, 1.5f )] public float PerfectLaunchTorqueBonus { get; set; } = 0.45f;

	/// <summary>How long a dead-centre launch keeps pulling. A partial hit gets proportionally less.</summary>
	[Property, Group( "Launch" ), Range( 0.5f, 6f )] public float PerfectLaunchSeconds { get; set; } = 2.5f;

	/// <summary>Low edge of the rev window, RPM - what a launch gauge should draw.</summary>
	public float PerfectLaunchLowRPM => RedlineRPM * MathF.Max( 0f, PerfectLaunchCentre - PerfectLaunchWidth );

	/// <summary>High edge of the rev window, RPM.</summary>
	public float PerfectLaunchHighRPM => RedlineRPM * ( PerfectLaunchCentre + PerfectLaunchWidth );

	/// <summary>How good the last launch was: 1 dead centre, 0 outside the window entirely.</summary>
	public float LaunchQuality { get; set; }

	/// <summary>Time since the last launch that scored anything. Drives the dash flash.</summary>
	public TimeSince TimeSincePerfectLaunch { get; set; } = 999f;

	/// <summary>Time since the gear last changed, by any route - manual, automatic or reverse.</summary>
	public TimeSince TimeSinceGearChange { get; set; } = 999f;

	/// <summary>
	/// Forward acceleration (units/s^2) below which the car counts as STRUGGLING, and an upshift that would
	/// cost pull is refused.
	///
	/// The test is deliberately conditional, because an unconditional one cannot work: every upshift trades
	/// revs for ratio and so loses pull by definition - measured on the stock car, 1st to 2nd keeps 0.775
	/// of it. A rule demanding more than that refuses every shift there is, which is exactly what an
	/// earlier attempt here did. So pull is only compared when the car has nothing in hand: climbing at
	/// walking pace, any loss stalls it and the box drops straight back down, which is the oscillation
	/// this exists to stop. Accelerating healthily, the loss is normal and no comparison applies.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 300f )] public float UpshiftMinAccel { get; set; } = 55f;

	/// <summary>
	/// Seconds of fuel cut once the engine reaches the redline. A real limiter interrupts the engine; this
	/// one had none, and TorqueCurve still evaluates to half of peak at its top end - so an engine pinned
	/// against the limiter went on making torque indefinitely and the car simply kept accelerating.
	/// </summary>
	[Property, Group( "Engine" ), Range( 0.01f, 0.3f )] public float RevLimiterCutSeconds { get; set; } = 0.06f;

	/// <summary>
	/// Hard speed ceiling per gear, as a fraction over the speed the gear reaches at redline. A gear cannot
	/// physically drive the car faster than its own ratio allows, so past this the drive torque is cut -
	/// a second, independent guard against the same runaway, since it needs no correct RPM to work.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 1f, 1.5f )] public float GearSpeedCeiling { get; set; } = 1.06f;

	/// <summary>
	/// How long the automatic holds a gear against a shift in the OPPOSITE direction to the one it just
	/// made. Same-direction shifts are unaffected, so running up through the box stays quick.
	///
	/// This is the guard that actually stops hunting, because the two shift maps can legitimately overlap:
	/// the downshift point rises with throttle (KickdownScale), so a gear that was fine to take at part
	/// throttle becomes one the box wants to leave the instant the pedal goes down. Reasoning about RPM
	/// alone cannot resolve that - only refusing to immediately undo a decision can.
	/// </summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 3f )] public float AutoShiftHoldSeconds { get; set; } = 0.9f;

	/// <summary>Seconds after touching down before the automatic may shift up again. A landing spins the wheels back up through a wide RPM swing, and a shift taken on that swing is a shift taken on noise.</summary>
	[Property, Group( "Drivetrain" ), Range( 0f, 1.5f )] public float LandingShiftDelay { get; set; } = 0.4f;

	/// <summary>
	/// Throttle used while <see cref="LaunchStaging"/> is up, 0..1. Separate from DriveInput because the two
	/// have different sources on the grid: the player's comes from their own pedal, an opponent's from the
	/// race manager, since an AI car has no input at all while the field is frozen.
	/// </summary>
	public float StagedThrottle { get; set; }

	/// <summary>True while throttle and brake are both held - the line-lock burnout request.</summary>
	public bool IsBurnoutHeld => BurnoutHeld;
	public bool IsNitroHeld => Nitro.IsValid() && Nitro.Held;

	/// <summary>Signed speed along the car's own forward axis (units/s): positive driving forward, negative rolling backward.</summary>
	public float ForwardSpeed => Rigidbody.IsValid() ? Vector3.Dot( Rigidbody.Velocity, WorldRotation.Forward ) : 0f;

	/// <summary>
	/// True only when the car is genuinely travelling BACKWARDS - the rearward component of its motion
	/// beats the sideways one, i.e. it is pointing more than 135 degrees away from where it is going.
	///
	/// A bare <c>ForwardSpeed &lt; 0</c> is not that test. In a big slide the nose swings past 90 degrees off
	/// the direction of travel and ForwardSpeed goes negative while the car is still doing 900 units/s
	/// sideways. Read that way, "throttle held while rolling backwards" fired mid-spin and dropped full
	/// brake force on all four wheels; being larger than the grip budget it took the whole friction circle,
	/// and with longitudinal priority the cornering grip went to zero everywhere in ONE step - the black
	/// box caught the front pair going lat -332 -> 0 and lon 1 -> 331 between two consecutive samples.
	/// That is unrecoverable by construction, and it is the jolt itself.
	/// </summary>
	public bool IsTravellingBackwards
	{
		get
		{
			if ( !Rigidbody.IsValid() )
				return false;

			var back = -ForwardSpeed;
			if ( back < ReverseStillWheelSpeed )
				return false;

			return back > MathF.Abs( Vector3.Dot( Rigidbody.Velocity, WorldRotation.Right ) );
		}
	}

	/// <summary>True while Reverse gear is engaged - drives the reverse (white) lights.</summary>
	public bool IsReversing => CurrentGear < 0;

	/// <summary>
	/// True while the driver is actually braking: pressing the pedal opposite to the way the car is
	/// travelling (so it works coasting in Neutral, in the wrong gear, or off-throttle), or holding the
	/// handbrake. This is the same condition the physics uses to apply brake force (see Car.Physics.cs).
	/// On an automatic in reverse, the throttle pedal reads as braking here too - pressing forward while
	/// rolling backward is a brake, matching how the physics treats it - so the brake lights light up.
	/// The plain <see cref="DriveInput"/> term stays for the two cases that only ever push an axis:
	/// an AI driver (SetAiInput) and a network proxy (ApplyRemoteState).
	/// </summary>
	bool EffectiveManualTransmission => ManualTransmission && !IsAiControlled;

	public bool IsBraking =>
		HandbrakeHeld
		|| ( BrakeInput > 0.05f && ( EffectiveManualTransmission || CurrentGear >= 0 || ForwardSpeed > ReverseStillWheelSpeed ) )
		|| ( DriveInput < -0.01f && ForwardSpeed > ReverseStillWheelSpeed )
		|| ( !EffectiveManualTransmission && ThrottlePedal > 0.01f && ForwardSpeed < -ReverseStillWheelSpeed );

	/// <summary>
	/// Whether this car currently reads driving input at all. Defaults to true, so a `Car` with no
	/// entry system attached still drives directly, same as always - <see cref="CarEntryTrigger"/>
	/// sets this false until a player actually gets in, for scenes that want walk-up-and-drive.
	/// </summary>
	public bool IsPlayerControlled { get; set; } = true;

	/// <summary>
	/// True while an AI driver owns this car's input instead of a human - the racer layer's agent
	/// calls <see cref="SetAiInput"/>. Kept separate from <see cref="IsPlayerControlled"/> so the two
	/// never fight: with this
	/// true, <see cref="ReadInput"/> stops overwriting <see cref="DriveInput"/>/<see cref="SteerInput"/>
	/// (the AI sets them directly via <see cref="SetAiInput"/>), and the automatic parking-lock only
	/// engages when NEITHER a player nor an AI is driving - a traffic car stopped at a light stays
	/// simulated, it doesn't go kinematic just because its throttle happens to be zero.
	/// </summary>
	public bool IsAiControlled { get; set; }

	/// <summary>
	/// External driver hook - an AI component calls this once per fixed update (its own, not
	/// necessarily synchronized with <see cref="OnFixedUpdate"/>; a one-step lag is imperceptible
	/// for traffic driving) to set throttle/steer/handbrake in place of reading <c>Input.*</c>.
	/// Requires <see cref="IsAiControlled"/> to be true or <see cref="ReadInput"/> overwrites these
	/// back to zero next step.
	/// </summary>
	public void SetAiInput( float drive, float steer, bool handbrakeHeld = false, bool nitroHeld = false )
	{
		DriveInput = MathX.Clamp( drive, -1f, 1f );
		SteerInputTarget = MathX.Clamp( steer, -1f, 1f );
		HandbrakeHeld = handbrakeHeld;

		// The pedals are derived from the single axis an AI drives with, so the physics' brake force
		// (which scales by BrakeInput) still gets a full pedal out of drive = -1 and nothing at all
		// out of a trailing throttle.
		ThrottlePedal = MathF.Max( 0f, DriveInput );
		BrakeInput = MathF.Max( 0f, -DriveInput );

		// Same flag the player's input path sets - so an AI pressing nitro goes through the same
		// component: real force, real charge drain, and IsNitroActive drives the exact same
		// FX/sound stack (NitroFX flames, CarSound hiss, CarAirflow burst). Nothing about an AI
		// boost is special-cased, which is what lets the race rubber banding read as honest driving.
		if ( Nitro.IsValid() )
			Nitro.SetAiHeld( nitroHeld );
	}

	float SteerInput;
	float SteerInputTarget;
	float DriveInput;
	float ResetHoldTimer;
	bool HandbrakeHeld;
	bool BurnoutHeld;
	bool ShiftUpPressed;
	bool ShiftDownPressed;
	bool ResetPressed;
	float ShiftTimer;
	float EngineTorquePerWheel;
	float ResetInvincibilityTimer;
	float StuckTimer;
	float RecentCollisionTimer;
	float TrackedSurfaceLoad;
	float DriftTimer;
	float DriftLapseTimer;
	/// <summary>The one ground normal all four springs push along - see Car.Physics.UpdateGroundNormal. Starts as world up so the first step before any wheel has traced is sane.</summary>
	Vector3 m_groundNormal = Vector3.Up;

	// Park-hold anchor state - see Car.Physics.ApplyParkHold.
	bool m_parkLatched;
	Vector3 m_parkAnchorPos;
	Vector3 m_parkAnchorFwd;

	// Parked-sleep state - see the player branch of Car.Physics.UpdateParkingLock. NOTE the hotload
	// gotcha: these arrive as default(false/0) when hot-swapped into a live session, which for a
	// "start asleep later" latch is exactly the safe default.
	bool m_parkSleeping;
	float m_parkSleepTimer;
	Vector3 LastValidPosition;
	Rotation LastValidRotation = Rotation.Identity;
	Vector3? m_staticComAnchor;
	bool m_inertiaCalibrated;
	bool m_inertiaReported;
	bool m_inertiaWarned;

	protected override void OnAwake()
	{
		LastValidPosition = WorldPosition;
		LastValidRotation = WorldRotation;

		// Every car wears the "car" tag so the recovery-ghost collision rules (and anything else
		// that wants to identify cars by tag) can match it - see Car.Reset.cs / Collision.config.
		GameObject.Tags.Add( CarTag );

		// Tapers hard with speed: full 32° only near standstill, ~16° at city speeds, under 4° at
		// top speed - the old flat-ish taper still allowed ~11° at 180 km/h, which is snap-roll
		// territory for any car.
		SpeedSteerCurve = EnsureDefaultCurve( SpeedSteerCurve, (0f, 1f), (0.35f, 0.85f), (1f, 0.55f) );
		// 0.3 at top speed left about nine degrees of lock - the car physically could not take a
		// fast bend. 0.55 keeps high-speed stability while giving the front something to work with.
		DownforceCurve = EnsureDefaultCurve( DownforceCurve, (0f, 0f), (1f, 1f) );
		TorqueCurve = EnsureDefaultCurve( TorqueCurve, (0f, 0.5f), (0.25f, 0.85f), (0.55f, 1f), (0.8f, 0.9f), (1f, 0.5f) );
		TurboBoostCurve = EnsureDefaultCurve( TurboBoostCurve, (0f, 0f), (0.3f, 0.2f), (0.5f, 0.9f), (0.75f, 1f), (1f, 0.85f) );

		if ( GameObject.GetComponent<Collider>( true ) is null )
			Log.Warning( $"{GameObject.Name}: Car has no Collider - suspension forces need one on the chassis." );
	}

	/// <summary>Drift between the tensor a car should have and the one its body actually carries, above which a
	/// milestone check re-applies it. 2% is inside the noise of PhysX's own bookkeeping; anything bigger is a
	/// tensor that got thrown away (body went kinematic and came back, mass changed).</summary>
	[Property, Group( "Physics" )] public float InertiaDriftReapplyThreshold { get; set; } = 0.02f;

	/// <summary>
	/// Applies calibrated PhysX inertia tensor based on car wheelbase, track width, and mass (PLAN.md §3.4 & §5.Э5).
	/// Target ratio kz / wheelbase = TargetKzRatio (0.524, UG2 golden median).
	///
	/// SILENT by design. This is called from the physics step whenever the body needs re-asserting, and it used to
	/// print a full readback every single time - on a parked car that meant a per-step speaker and a per-step
	/// string build, which is real CPU for a number nobody was reading. Now the only line it prints is the FIRST
	/// calibration of a car (the prefab-load proof, once), and <see cref="VerifyInertia"/> is what reports numbers
	/// afterwards, at the milestones the game actually cares about.
	/// </summary>
	bool gravityPresetChecked;
	public void ApplyInertiaCalibration()
	{
		// OnStart calls this method before any physics steps. Warn once, even on re-calibration.
		if ( !Scene.IsEditor && !gravityPresetChecked )
		{
			gravityPresetChecked = true;
			if ( MathF.Abs( Scene.PhysicsWorld.Gravity.Length - PresetGravity ) > 25f )
				Log.Warning( $"[Car] GravityPreset {GravityPreset} ({PresetGravity} u/s²) mismatches Scene.PhysicsWorld.Gravity {Scene.PhysicsWorld.Gravity}." );
		}
		// Calibration switched off: PhysicsX's own tensor is the answer, and nothing here should write one.
		if ( !CalibrateInertiaTensor )
		{
			CalibratedInertiaTensor = Vector3.Zero;
			if ( Rigidbody is not null && Rigidbody.IsValid() )
				Rigidbody.ResetInertiaTensor();
			return;
		}

		if ( !TryComputeInertia( out var tensor, out var mass, out var wb, out var kzOverWb, out var why ) )
		{
			if ( !m_inertiaWarned )
			{
				m_inertiaWarned = true;
				Log.Warning( $"[INERTIA] {GameObject?.Name}: {why}" );
			}
			return;
		}

		CalibratedInertiaTensor = tensor;
		var body = Rigidbody.PhysicsBody;
		var beforeRot = body?.InertiaRotation ?? Rotation.Identity;

		var rot = beforeRot;
		if ( float.IsNaN( rot.x ) || ( rot.x == 0f && rot.y == 0f && rot.z == 0f && rot.w == 0f ) )
			rot = Rotation.Identity;

		if ( body != null && body.IsValid() )
		{
			body.SetInertiaTensor( tensor, rot );
		}
		else
		{
			Rigidbody.InertiaTensor = tensor;
		}

		// CALIBRATED MEANS WRITTEN, not "motion is enabled". It used to be assigned Rigidbody.MotionEnabled, so
		// every frame a parked (kinematic) car spent waiting re-armed the whole calibration in OnFixedUpdate and
		// re-printed the readback - the spam. Re-arming belongs to the one transition that actually needs it:
		// kinematic -> dynamic (Car.Physics.cs re-applies there).
		m_inertiaCalibrated = true;

		if ( !m_inertiaReported )
		{
			m_inertiaReported = true;
			Log.Info( $"[INERTIA] calibrated {GameObject?.Name}: mass={mass:F0}, wb={wb:F1}, tensor={tensor}, kz/wb={kzOverWb:F3}, rot={rot}, body={body?.BodyType}" );
		}
	}

	/// <summary>
	/// Recomputes the tensor this car SHOULD have, compares it with what the body actually carries and prints ONE
	/// line either way. This is the only place the inertia numbers are audited - call it at the milestones instead
	/// of leaving it to the physics loop: prefab load reports itself, the game calls this on stage start and end
	/// and on entering / leaving the service pocket.
	///
	/// Drift past <see cref="InertiaDriftReapplyThreshold"/> means PhysX threw the tensor away: the line says so
	/// and the tensor is re-applied on the spot, so a milestone both reports and repairs.
	/// </summary>
	public void VerifyInertia( string milestone )
	{
		if ( !CalibrateInertiaTensor || Rigidbody is null || !Rigidbody.IsValid() )
			return;

		if ( !TryComputeInertia( out var expected, out var mass, out var wb, out var kzOverWb, out _ ) )
			return;

		var live = Rigidbody.InertiaTensor;
		var drift = RelativeDrift( expected, live );

		if ( !m_inertiaCalibrated || drift > InertiaDriftReapplyThreshold )
		{
			ApplyInertiaCalibration();
			live = Rigidbody.InertiaTensor;
			drift = RelativeDrift( expected, live );
			Log.Info( $"[INERTIA] check @{milestone}: drift {drift * 100f:F1}% -> re-applied; expected={expected}, live={live}, mass={mass:F0}, wb={wb:F1}, kz/wb={kzOverWb:F3}" );
			return;
		}

		Log.Info( $"[INERTIA] check @{milestone}: ok, drift {drift * 100f:F1}%; tensor={live}, mass={mass:F0}, wb={wb:F1}, kz/wb={kzOverWb:F3}" );
	}

	/// <summary>Tensor this chassis should carry right now, or false with the reason it cannot be computed.</summary>
	bool TryComputeInertia( out Vector3 tensor, out float mass, out float wheelbase, out float kzOverWb, out string why )
	{
		tensor = default;
		mass = 0f;
		wheelbase = 0f;
		kzOverWb = 0f;
		why = null;

		if ( Rigidbody == null || !Rigidbody.IsValid() )
		{
			why = "ApplyInertiaCalibration: Rigidbody is null or invalid";
			return false;
		}

		var wb = ( FrontAxle?.PositionForward ?? 0f ) - ( RearAxle?.PositionForward ?? 0f );
		if ( wb <= 10f )
		{
			why = $"ApplyInertiaCalibration: wheelbase too small ({wb})";
			return false;
		}

		var m = Rigidbody.MassOverride > 0f ? Rigidbody.MassOverride : Rigidbody.Mass;
		if ( m <= 1f )
		{
			why = $"ApplyInertiaCalibration: mass too small ({m})";
			return false;
		}

		var track = ( ( FrontAxle?.TrackWidth ?? 60f ) + ( RearAxle?.TrackWidth ?? 60f ) ) * 0.5f;

		// PLAN.md §3.4 & handling spec §2.1 & §5.A6:
		// Target radius of gyration kz = TargetKzRatio * wheelbase (median 0.524)
		// Izz = mass * kz^2
		// Ixx (roll) = mass * (0.40 * track)^2
		// Iyy (pitch) = mass * (0.50 * wheelbase)^2
		var kz = TargetKzRatio * wb;
		var izz = m * ( kz * kz );
		var kx = 0.40f * track;
		var ixx = m * ( kx * kx );
		var ky = 0.50f * wb;
		var iyy = m * ( ky * ky );

		tensor = new Vector3( ixx, iyy, izz );
		mass = m;
		wheelbase = wb;
		kzOverWb = kz / wb;
		return true;
	}

	/// <summary>How far the live tensor is from the expected one, as a fraction of the expected magnitude.</summary>
	static float RelativeDrift( Vector3 expected, Vector3 live )
	{
		var magnitude = expected.Length;
		if ( magnitude <= 0.001f )
			return 0f;

		return ( live - expected ).Length / magnitude;
	}

	static Curve EnsureDefaultCurve( Curve curve, params (float x, float y)[] points )
	{
		// A single-point curve is a constant - almost always inspector-click debris rather than an
		// intentional shape (a flat SpeedSteerCurve, for instance, means half steering angle at ANY
		// speed). Treat anything under two points as unset so the shaped default applies.
		if ( curve.Length >= 2 )
			return curve;

		var result = new Curve();
		foreach ( var (x, y) in points )
			result.AddPoint( x, y );

		return result;
	}
}
