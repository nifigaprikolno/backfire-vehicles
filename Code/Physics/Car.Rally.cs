using System;
using Sandbox;

/// <summary>
/// F13 (S&amp;Pace): slip-angle rally handling layer with per-axle peak angles and speed-sensitive pad steering.
///
/// Two independent parts, both off by default so every other car keeps the Backfire model:
///  - <see cref="SlipAngleTires"/>: lateral force from the SLIP ANGLE against a per-axle peak (front 15 deg, rear 11 deg
///    on rally setups), falling to the sliding plateau past it, built up over a relaxation length. The rear
///    peaking earlier than the front is what makes the car rotate at the limit instead of washing wide.
///  - <see cref="PadSteering"/>: pad/keyboard steering - a rate-limited rack, lock that narrows with speed and
///    self-steer that turns the front wheels toward the direction of travel when the driver isn't steering against it.
/// </summary>
public partial class Car
{
	/// <summary>Lateral tyre force from the slip angle instead of the velocity corrector.</summary>
	[Property, Group( "Rally Tyres" )] public bool SlipAngleTires { get; set; } = false;

	/// <summary>Slip angle of peak cornering force on the front axle, degrees (typical rally setup: 14-16).</summary>
	[Property, Group( "Rally Tyres" ), Range( 3f, 30f )] public float FrontPeakSlipDeg { get; set; } = 15f;

	/// <summary>Same for the rear (rear_peak_slip: 10-12). Below the front's: the rear lets go first and the car rotates.</summary>
	[Property, Group( "Rally Tyres" ), Range( 3f, 30f )] public float RearPeakSlipDeg { get; set; } = 11f;

	/// <summary>
	/// How far past the peak (in multiples of the peak angle) the force takes to fall to the sliding plateau
	/// (<see cref="KineticGripFraction"/>). Small = a cliff, large = a long, catchable slide.
	/// </summary>
	[Property, Group( "Rally Tyres" ), Range( 0.2f, 5f )] public float SlipFalloffPeaks { get; set; } = 1.5f;

	/// <summary>
	/// Distance the tyre rolls to build its lateral force, units (relaxation length; a real tyre ~0.3-0.6 m). Force
	/// follows a slip change over this distance, so a flick loads the car up instead of snapping it round.
	/// </summary>
	[Property, Group( "Rally Tyres" ), Range( 0f, 60f )] public float TyreRelaxationLength { get; set; } = 16f;

	/// <summary>Speed below which the slip angle is measured against this one instead (no singularity at a crawl), u/s.</summary>
	[Property, Group( "Rally Tyres" ), Range( 50f, 400f )] public float SlipAngleLowSpeed { get; set; } = 160f;

	/// <summary>Rally pad steering: rate-limited rack, speed-sensitive lock, self-steer.</summary>
	[Property, Group( "Pad Steering" )] public bool PadSteering { get; set; } = false;

	/// <summary>Rack rate at a standstill, full locks per second (low_speed_steering_rate: 2).</summary>
	[Property, Group( "Pad Steering" ), Range( 0.5f, 10f )] public float PadSteerRateLow { get; set; } = 2f;

	/// <summary>Rack rate from <see cref="PadSteerRateHighKmh"/> up, full locks per second (high_speed_steering_rate: 3).</summary>
	[Property, Group( "Pad Steering" ), Range( 0.5f, 10f )] public float PadSteerRateHigh { get; set; } = 3f;

	/// <summary>Speed the rack reaches its high rate at, km/h (high_speed_for_steering_rate: 10-17 m/s).</summary>
	[Property, Group( "Pad Steering" )] public float PadSteerRateHighKmh { get; set; } = 50f;

	/// <summary>Multiplier on the rack rate when the wheel goes back toward centre (steering_rate_to_centre_mult).</summary>
	[Property, Group( "Pad Steering" ), Range( 0.5f, 4f )] public float PadReturnRateMult { get; set; } = 1.5f;

	/// <summary>
	/// Lock left at and above <see cref="PadLockEndKmh"/>, fraction of <see cref="MaxSteerAngle"/>. Standard
	/// rally pad curve holds 30 deg flat to 14 m/s, then narrows to 13 deg at 40 m/s (~0.43).
	/// </summary>
	[Property, Group( "Pad Steering" ), Range( 0.1f, 1f )] public float PadLockMinFraction { get; set; } = 0.43f;
	[Property, Group( "Pad Steering" )] public float PadLockStartKmh { get; set; } = 50f;
	[Property, Group( "Pad Steering" )] public float PadLockEndKmh { get; set; } = 145f;

	/// <summary>
	/// Self-steer: how much of the angle between the car's nose and its travel the front wheels take on their own,
	/// 0-1 - the castor straightening the wheels along the slide. Only while the driver is not steering against it
	/// (self-steer only when correcting), so a slide on purpose stays the driver's.
	/// </summary>
	[Property, Group( "Pad Steering" ), Range( 0f, 1f )] public float SelfSteer { get; set; } = 0.6f;

	/// <summary>Speed self-steer is fully in from, km/h (fades in from half of it).</summary>
	[Property, Group( "Pad Steering" )] public float SelfSteerFullKmh { get; set; } = 30f;

	[ConVar( "backfire_steer_debug", Help = "Debug: log the steering chain of the player car four times a second (0/1)" )]
	public static bool SteerDebug { get; set; }

	TimeSince sinceSteerDebug = 999f;

	/// <summary>backfire_steer_debug 1: stick -> rack -> self-steer -> wheel angle, plus the slide state of both axles and the handbrake.</summary>
	void LogSteerDebug( float target )
	{
		if ( !SteerDebug || !IsPlayerControlled || sinceSteerDebug < 0.25f )
			return;

		sinceSteerDebug = 0f;
		Log.Info( $"[steer] {SpeedKmh:F0}km/h stick={SteerInputTarget:F2} rack={PadSteerPosition:F2} target={target:F1}deg " +
			$"wheelL={FrontAxle.Left.SteerAngle:F1} wheelR={FrontAxle.Right.SteerAngle:F1} trim={SteerTrim:F1} " +
			$"bodySlip={BodySlipDeg:F1} yawRate={Rigidbody.AngularVelocity.z:F2} " +
			$"slideF={FrontAxle.SlideFactor:F2} slideR={RearAxle.SlideFactor:F2} relaxF={m_relaxedLatFront:F0} relaxR={m_relaxedLatRear:F0} " +
			$"hb={( HandbrakeHeld ? 1 : 0 )}/{m_handbrakeGripBlend:F2}" );
	}

	/// <summary>The rate-limited steering position, -1..1 (+ = left).</summary>
	public float PadSteerPosition { get; private set; }

	/// <summary>Angle between the nose and the direction of travel, degrees, + = travelling left of the nose.</summary>
	public float BodySlipDeg { get; private set; }

	// relaxed lateral force per axle (signed acceleration along the axle's right)
	float m_relaxedLatFront, m_relaxedLatRear;

	/// <summary>Wheel angle the pad steering asks for this step, degrees (+ = left).</summary>
	float PadSteerTarget()
	{
		var kmh = MathF.Abs( ForwardSpeed ) * MetersPerUnit * 3.6f;

		var rate = MathX.Lerp( PadSteerRateLow, PadSteerRateHigh, MathX.Clamp( kmh / MathF.Max( 1f, PadSteerRateHighKmh ), 0f, 1f ) );
		var wanted = SteerInputTarget;
		var returning = MathF.Abs( wanted ) < MathF.Abs( PadSteerPosition ) || wanted * PadSteerPosition < 0f;
		if ( returning )
			rate *= PadReturnRateMult;
		PadSteerPosition = MathX.Approach( PadSteerPosition, wanted, rate * Time.Delta );

		var lockT = MathX.Clamp( (kmh - PadLockStartKmh) / MathF.Max( 1f, PadLockEndKmh - PadLockStartKmh ), 0f, 1f );
		var lockFraction = MathX.Lerp( 1f, PadLockMinFraction, lockT );
		var target = PadSteerPosition * MaxSteerAngle * lockFraction;

		// self-steer toward the travel: the wheels line up with the slide unless the driver steers against it
		var flat = Rigidbody.Velocity.WithZ( 0f );
		var fwd = WorldRotation.Forward.WithZ( 0f ).Normal;
		var left = WorldRotation.Left.WithZ( 0f ).Normal;
		var vf = Vector3.Dot( flat, fwd );
		BodySlipDeg = flat.Length > 30f ? MathF.Atan2( Vector3.Dot( flat, left ), MathF.Abs( vf ) ) * (180f / MathF.PI) : 0f;

		if ( SelfSteer > 0f && vf > 0f && IsGrounded )
		{
			var fade = MathX.Clamp( (kmh - SelfSteerFullKmh * 0.5f) / MathF.Max( 1f, SelfSteerFullKmh * 0.5f ), 0f, 1f );
			var counter = MathX.Clamp( BodySlipDeg, -MaxSteerAngle, MaxSteerAngle ) * SelfSteer * fade;
			var against = PadSteerPosition * counter < 0f && MathF.Abs( PadSteerPosition ) > 0.1f;
			if ( !against && MathF.Abs( counter ) > MathF.Abs( target ) )
				target = counter;
		}

		return target;
	}

	/// <summary>
	/// The slip-angle lateral force of one axle, acceleration units, signed along the axle's right. Rises with the slip
	/// angle to <paramref name="latCap"/> at the axle's peak, falls to the sliding plateau past it, and is built up over
	/// <see cref="TyreRelaxationLength"/>. Never more than would reverse the slip in one step.
	///
	/// This is the adapter only: the arithmetic lives in <see cref="CarTireSolver.SolveSlipAngleLateral"/>, which
	/// <see cref="ApplyAxleTires"/> calls directly for the same model. This gathers the tuning and this axle's slide
	/// state, and writes the slide state back where the rest of the car reads it.
	/// </summary>
	float SlipAngleLateral( CarAxle axle, float vLat, float vFwd, float latCap, float demandLat, float wantLat )
	{
		var result = CarTireSolver.SolveSlipAngleLateral(
			BuildSlipAngleParams( axle ),
			new CarTireSolver.SlipAngleInput
			{
				VLat = vLat,
				VFwd = vFwd,
				LatCap = latCap,
				DemandLat = demandLat,
				WantLat = wantLat,
				CurrentSlideFactor = axle.SlideFactor,
				CurrentRelaxedLat = axle == FrontAxle ? m_relaxedLatFront : m_relaxedLatRear
			} );

		axle.SlideFactor = result.SlideFactor;
		axle.IsSliding = result.IsSliding;

		if ( axle == FrontAxle )
			m_relaxedLatFront = result.RelaxedLat;
		else
			m_relaxedLatRear = result.RelaxedLat;

		return result.LatAccel;
	}
}
