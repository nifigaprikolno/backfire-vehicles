using System;
using Sandbox;

public partial class Car
{
	/// <summary>
	/// Snap black box: continuously records per-wheel physics state into a ring buffer, and when
	/// yaw acceleration spikes (the "snap") it dumps the preceding 32 physics steps plus the following
	/// few to the console - a per-step record of what each tire was doing going INTO the snap, instead of
	/// guessing from 30fps video. Read the window length off the project's Fixed Update Frequency, do not
	/// assume: at 60Hz those 32 steps are 0.53s, and any timing read out of a dump (an oscillation period,
	/// say) is in STEPS until multiplied by the actual step. Physics sub-steps do not enter into it -
	/// OnFixedUpdate, and therefore this buffer, runs once per fixed update whatever the sub-step count.
	/// </summary>
	[Property, Group( "Debug" )] public bool LogSnapEvents { get; set; } = false;

	/// <summary>
	/// Yaw acceleration (rad/s²) that counts as a snap. A deliberate quick turn peaks around 2-4;
	/// energetic-but-intended events (cresting a rise mid-correction, unwinding a throttle spin)
	/// measured 7-9 in session logs and are noise, while every genuinely violent snap measured 13+ -
	/// the threshold sits between those two bands.
	/// </summary>
	[Property, Group( "Debug" )] public float SnapYawAccelThreshold { get; set; } = 12f;

	struct WheelSnap
	{
		public float Compression, Load, Budget, Long, Lat, Spin;
		public bool Grounded, Slipping;
	}

	struct SnapSample
	{
		public float Speed, YawRate, SteerAngle, DriveInput, SteerInput, Rpm, Fwd;
		public int Gear;
		public bool Player, Ai;
		public WheelSnap FL, FR, RL, RR;
	}

	/// <summary>A snap trigger is suppressed for this long after the driver actively moves the
	/// wheel - fast steering at speed legitimately spikes yaw acceleration past the threshold
	/// (front lat force saturates within a step), which is commanded rotation, not a snap. A real
	/// breakaway under STEADY steering still triggers.</summary>
	[Property, Group( "Debug" )] public float SnapSteerSuppressSeconds { get; set; } = 0.3f;

	/// <summary>How long after regaining ground contact a snap trigger stays suppressed. Covers both the
	/// take-off step, where every tire force vanishes at once, and the landing, where they all return.</summary>
	[Property, Group( "Debug" )] public float SnapAirSuppressSeconds { get; set; } = 0.35f;

	/// <summary>Logs a drivetrain line twice a second while on throttle: gear, RPM, speed, the
	/// torque the engine sends, the longitudinal force each driven wheel actually applied after
	/// the friction-circle clamp, and the grip budget - for diagnosing "chokes at N RPM".</summary>
	[Property, Group( "Debug" )] public bool LogDrivetrain { get; set; } = false;

	float drivetrainLogTimer;

	void UpdateDrivetrainLog()
	{
		if ( !LogDrivetrain || DriveInput <= 0.1f )
			return;

		drivetrainLogTimer -= Time.Delta;
		if ( drivetrainLogTimer > 0f )
			return;
		drivetrainLogTimer = 0.5f;

		var fl = FrontAxle.Left;
		var fr = FrontAxle.Right;
		Log.Info( $"[drive] gear={CurrentGear} rpm={EngineRPM:F0} v={SpeedKmh:F0}km/h in={DriveInput:F2} " +
			$"torque/wheel={EngineTorquePerWheel:F0} | FL long={fl.AppliedLongitudinal:F0} B={fl.GripBudget:F0} slip={fl.IsSlipping} " +
			$"| FR long={fr.AppliedLongitudinal:F0} B={fr.GripBudget:F0} slip={fr.IsSlipping}" );
	}

	const float SnapSteerRateThreshold = 3f;   // |dSteerInput/dt| (full-range/sec) that counts as "actively steering"

	const int SnapBufferSize = 32;
	SnapSample[] snapBuffer;
	int snapHead;
	float previousYawRate;
	float previousSteerInput;
	float steerSuppress;
	float airSuppress;
	float snapCooldown;
	int snapPostDump;

	void UpdateSnapBlackbox()
	{
		if ( !LogSnapEvents )
			return;

		snapBuffer ??= new SnapSample[SnapBufferSize];

		var yawRate = Rigidbody.AngularVelocity.z;
		var yawAccel = ( yawRate - previousYawRate ) / Time.Delta;
		previousYawRate = yawRate;

		var steerRate = MathF.Abs( SteerInput - previousSteerInput ) / Time.Delta;
		previousSteerInput = SteerInput;
		if ( steerRate > SnapSteerRateThreshold )
			steerSuppress = SnapSteerSuppressSeconds;
		else
			steerSuppress = MathF.Max( 0f, steerSuppress - Time.Delta );

		snapBuffer[snapHead] = new SnapSample
		{
			Speed = Speed,
			YawRate = yawRate,
			SteerAngle = FrontAxle.Left.SteerAngle,
			DriveInput = DriveInput,
			SteerInput = SteerInput,
			Gear = CurrentGear,
			Rpm = EngineRPM,
			Fwd = ForwardSpeed,
			Player = IsPlayerControlled,
			Ai = IsAiControlled,
			FL = Capture( FrontAxle.Left ),
			FR = Capture( FrontAxle.Right ),
			RL = Capture( RearAxle.Left ),
			RR = Capture( RearAxle.Right ),
		};
		snapHead = ( snapHead + 1 ) % SnapBufferSize;

		snapCooldown = MathF.Max( 0f, snapCooldown - Time.Delta );

		// Keep logging a short tail after a trigger so the dump shows the snap developing, not
		// just its history.
		if ( snapPostDump > 0 )
		{
			LogSnapSample( "+", snapBuffer[( snapHead + SnapBufferSize - 1 ) % SnapBufferSize] );
			snapPostDump--;
			return;
		}

		// A snap is a GRIP event, so it needs tires on the road. Taking off removes every tire force in
		// one step, which reads as a yaw-acceleration spike as large as any breakaway - a 166 km/h dump
		// caught exactly that, all four wheels AIR and yaw falling from -1.98 to -0.55 the step the last
		// contact patch left. Landing does the same in reverse, so contact has to settle first.
		var groundedNow = FrontAxle.Left.IsGrounded || FrontAxle.Right.IsGrounded
			|| RearAxle.Left.IsGrounded || RearAxle.Right.IsGrounded;

		if ( !groundedNow )
			airSuppress = SnapAirSuppressSeconds;
		else
			airSuppress = MathF.Max( 0f, airSuppress - Time.Delta );

		var triggered = snapCooldown <= 0f
			&& !HandbrakeHeld
			&& steerSuppress <= 0f
			&& airSuppress <= 0f
			&& Speed > 300f
			&& MathF.Abs( yawAccel ) > SnapYawAccelThreshold;

		if ( !triggered )
			return;

		snapCooldown = 5f;
		snapPostDump = 8;

		Log.Info( $"[SNAP] yawAccel={yawAccel:F1} rad/s² at {SpeedKmh:F0} km/h - dumping last {SnapBufferSize} physics steps (oldest first):" );

		for ( int i = 0; i < SnapBufferSize; i++ )
		{
			var index = ( snapHead + i ) % SnapBufferSize;
			LogSnapSample( ( i - SnapBufferSize + 1 ).ToString(), snapBuffer[index] );
		}
	}

	static WheelSnap Capture( WheelState wheel ) => new()
	{
		Compression = wheel.Compression,
		Load = wheel.SpringLoad,
		Budget = wheel.GripBudget,
		Long = wheel.AppliedLongitudinal,
		Lat = wheel.AppliedLateral,
		Spin = wheel.FreeSpin,
		Grounded = wheel.IsGrounded,
		Slipping = wheel.IsSlipping,
	};

	static void LogSnapSample( string label, SnapSample s )
	{
		Log.Info(
			$"[snap {label}] v={s.Speed:F0} yaw={s.YawRate:F2} steer={s.SteerAngle:F1} in={s.DriveInput:F1}/{s.SteerInput:F1} " +
			$"g{s.Gear} rpm={s.Rpm:F0} fwd={s.Fwd:F0} drv={DriverTag( s )} | " +
			$"FL {Fmt( s.FL )} | FR {Fmt( s.FR )} | RL {Fmt( s.RL )} | RR {Fmt( s.RR )}" );
	}

	// "NONE" is the important value: with neither a player nor an AI in charge, the automatic parking
	// brake's velocity-ramped hold (capped at the brake hardware's force) is demanding on every wheel,
	// which at speed eats a large share of the friction circle longitudinally.
	static string DriverTag( SnapSample s ) => s.Player ? "P" : s.Ai ? "A" : "NONE";

	static string Fmt( WheelSnap w )
	{
		if ( !w.Grounded )
			return "AIR";

		var slip = w.Slipping ? "*" : "";
		return $"c{w.Compression:F1} B{w.Budget:F0} lon{w.Long:F0} lat{w.Lat:F0} spin{w.Spin:F0}{slip}";
	}
}
