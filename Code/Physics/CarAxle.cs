using Sandbox;

/// <summary>
/// Per-wheel runtime state, recalculated every physics step. Not exposed to the inspector.
/// </summary>
public class WheelState
{
	public bool IsGrounded;
	public float Compression;

	/// <summary>
	/// How far past the end of its travel the ground wanted this wheel last step (units, 0 = it fitted): the compression the
	/// sweep asked for minus SpringLength, which <see cref="Compression"/> is clamped to. A landing that the springs and the bump
	/// stop cannot absorb shows up here; the game reads it to wear the suspension.
	/// </summary>
	public float Overtravel;
	public Vector3 HitPosition;
	public Vector3 HitNormal;
	public float SteerAngle;
	public float SpinAngle;
	public float ForwardSpeed;

	/// <summary>True if this wheel's requested force exceeded its available grip last step - it's sliding, not gripping.</summary>
	public bool IsSlipping;

	/// <summary>
	/// Load this wheel contributes to the grip budget: compression-derived, NOT the full spring force.
	/// The damper term must arrest a fall vertically without granting cornering grip, or the first corner
	/// to touch down after a jump fires a one-sided yaw kick (v1 black box: c0.0 L613 B766 lat-766).
	/// </summary>
	public float GripLoad;

	/// <summary>Grip and rolling-drag multipliers of the surface under this wheel, raw per-step samples.</summary>
	public float SurfaceGrip = 1f;
	public float SurfaceDrag = 1f;

	/// <summary>
	/// F16: what the game puts on top of the surface under this wheel - a multiplier on its grip (1 = none) and an
	/// addition to its rolling drag (0 = none). Written from outside each physics step (the stage's water: a wheel in a
	/// stream grips less and drags more), applied after the surface is resolved, so the surface's own values are left alone.
	/// </summary>
	public float ExternalGrip = 1f;
	public float ExternalDrag = 0f;

	/// <summary>
	/// Extra wheel speed (units/s equivalent) from spinning up off the ground. A wheel with nothing to grip
	/// has no load to resist the engine, so it accelerates toward the drivetrain's own limit rather than
	/// staying pinned to road speed. Decays back once the tire is loaded again.
	/// </summary>
	public float FreeSpin;

	/// <summary>Signed tread speed; FreeSpin is an excess-speed magnitude in the selected gear's direction.</summary>
	public float SurfaceSpeed( int gear ) => ForwardSpeed + ( gear < 0 ? -FreeSpin : FreeSpin );

	// Telemetry snapshots of what the physics actually computed/applied last step, in per-mass
	// (acceleration) units - read by the debug HUD and the snap black-box recorder.
	public float SpringLoad;
	public float GripBudget;
	public float AppliedLongitudinal;
	public float AppliedLateral;

	/// <summary>The wheel's runtime visual root, built by Car.Visual from the axle's rim/tire Model
	/// refs - ONE GameObject per corner carrying both ModelRenderers, so rim and tire can never
	/// disagree on transform and every consumer has a single object to reason about.</summary>
	public GameObject WheelObject;
	public ModelRenderer RimRenderer;
	public ModelRenderer TireRenderer;
	public bool TireDetached;

	/// <summary>Resource name of the surface this wheel is currently touching ("Default" if the ground collider has none), or null while airborne. Read by CarSkidmarks to color marks per terrain.</summary>
	public string SurfaceName;

	/// <summary>The wheel's own steered lateral (right) axis at the contact point - lets CarSkidmarks lay marks at the tire's actual left/right tread edges instead of guessing from the chassis's unsteered axis.</summary>
	public Vector3 ContactRight;
}

/// <summary>
/// Configuration for one axle (front or rear) of a <see cref="Car"/>.
/// </summary>
public class CarAxle
{
	[Property, Group( "Layout" )] public float PositionForward { get; set; }
	[Property, Group( "Layout" )] public float TrackWidth { get; set; } = 58f;
	[Property, Group( "Layout" )] public float MountHeight { get; set; }
	[Property, Group( "Layout" )] public float WheelRadius { get; set; } = 8.4f;
	/// <summary>Effective rolling radius after the tire comes off. Uses 0.82 of WheelRadius.</summary>
	[Property, Group( "Layout" ), Range( 0.5f, 1f )] public float FlatRadiusScale { get; set; } = 0.82f;

	/// <summary>Tire cross-section width - spaces the left/center/right ground-contact sample points used for suspension.</summary>
	[Property, Group( "Layout" )] public float WheelWidth { get; set; } = 8f;

	[Property, Group( "Behaviour" )] public bool IsDriven { get; set; }
	[Property, Group( "Behaviour" )] public bool IsSteered { get; set; }
	[Property, Group( "Behaviour" )] public bool HandbrakeLocked { get; set; }
	[Property, Group( "Behaviour" )] public float TireFrictionOverride { get; set; } = 0f;

	/// <summary>
	/// This axle's anti-roll bar stiffness. 0 means "use the car's <c>AntiRollStiffness</c>", which is
	/// what every car did before this existed.
	///
	/// Balance lives in the DIFFERENCE between the two axles' bars - the stiffer end carries more
	/// lateral load transfer and runs out of grip first - so a single shared figure could set how much
	/// the car rolls but never where it lets go. Which end wants stiffening is a property of the car,
	/// not of the engine: a nose-heavy front-driver wants the front bar raised so its light rear stops
	/// stepping out, a mid- or rear-engined car wants the reverse.
	/// </summary>
	[Property, Group( "Behaviour" )] public float AntiRollStiffness { get; set; }

	[Property, Group( "Visual" )] public Model LeftRimModel { get; set; }
	[Property, Group( "Visual" )] public Model LeftTireModel { get; set; }
	[Property, Group( "Visual" )] public Model RightRimModel { get; set; }
	[Property, Group( "Visual" )] public Model RightTireModel { get; set; }

	/// <summary>
	/// Visual width multiplier for the rim/tire models, applied on their local spin axis (the width
	/// axis). Written by CarTuning's tire-width upgrade and consumed by Car.Visual when the wheel
	/// GameObjects are built - OnStart order between the two components isn't guaranteed, so the
	/// scale can't just be pushed onto the objects at apply time.
	/// </summary>
	public float WidthScale = 1f;

	public WheelState Left { get; } = new();
	public WheelState Right { get; } = new();

	/// <summary>
	/// True while this axle's lateral demand exceeds its grip capacity - the axle as a whole is sliding.
	/// The v2 tire model works per axle, so the slide state lives here; per-wheel IsSlipping is derived
	/// from it for the FX consumers (smoke, marks) that think in wheels.
	/// </summary>
	public bool IsSliding;

	/// <summary>
	/// Eased form of "how far into kinetic grip this axle is", 0 = full grip, 1 = all the way onto
	/// <c>KineticGripFraction</c>. Driven by the wheel runaway but rate-limited by <c>KineticGripBlendSeconds</c>
	/// so the drive force never steps when a tire starts or stops spinning.
	/// </summary>
	public float KineticBlend = 1f;

	/// <summary>
	/// How far past its grip limit this axle is, 0 (fully gripping) to 1 (all the way onto kinetic
	/// grip). The continuous form of <see cref="IsSliding"/>, and the same number the tire model
	/// already computes to roll grip off past the limit - stored here so the driving aids can FADE
	/// with the slide instead of switching on a bool.
	///
	/// That distinction is the whole point. The aids used to test IsSliding: TurnInAssist vanished
	/// outright the moment the front let go, and CounterSteerAssist appeared outright the moment the
	/// rear did. Both are yaw torques, so each was a step change in the car's rotation exactly at the
	/// boundary where the driver is least able to absorb one - the same "no regime switches in
	/// forces" failure v2 was written to make impossible, reintroduced through the assists.
	///
	/// Rises instantly with the tyre curve, but falls no faster than Car.GripRecoverySeconds allows -
	/// so this is the one number pacing how the grip cap, CounterSteerAssist and TurnInAssist all come
	/// back after a slide, instead of the three of them landing together.
	/// </summary>
	public float SlideFactor;

	public float DiffEffectiveLock;
	public float DiffTransferAccel;
	public float DiffLeftApplied;
	public float DiffRightApplied;
	public float DiffOverload;
	public float DiffYawTorque;
	public float ActiveAxleShare;
	public float DiffLeftCap;
	public float DiffRightCap;
}
