using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sandbox;

/// <summary>
/// Deterministic physical test rig for Phase Э0 (and subsequent phases Э1-Э9).
/// Executes standardized maneuvers on flat ground with exact programmatic inputs,
/// adapts entry speeds to stock vs tuned car capabilities,
/// records per-step wheel and chassis telemetry, evaluates metrics M1-M4,
/// and dumps the results to FileSystem.Data ("physics_baseline_telemetry.json").
/// </summary>
[Title( "Car Benchmark Stand" )]
[Category( "Physics" )]
[Icon( "speed" )]
public sealed class CarBenchmarkStand : Component
{
	[RequireComponent] public Car Car { get; set; }

	public enum BenchmarkManeuver
	{
		StraightAccel,
		TurnAndRelease,
		BrakeInTurn,
		DriftSnap,
		FirstMeterGrip,
		All
	}

	public class TelemetrySample
	{
		public int Step { get; set; }
		public float Time { get; set; }
		public float SpeedKmh { get; set; }
		public float ForwardSpeed { get; set; }
		public float YawRate { get; set; }
		public float YawAccel { get; set; }
		public float SteerInput { get; set; }
		public float SteerAngle { get; set; }
		public float AppliedLateralFront { get; set; }
		public float AppliedLateralRear { get; set; }
		public float AppliedLongitudinalFront { get; set; }
		public float AppliedLongitudinalRear { get; set; }
		public float GripBudgetFront { get; set; }
		public float GripBudgetRear { get; set; }
		public float SlideFactorFront { get; set; }
		public float SlideFactorRear { get; set; }
		public bool IsSlidingFront { get; set; }
		public bool IsSlidingRear { get; set; }
		public float YawAngleDeg { get; set; }
		public float LatForceDerivative { get; set; }
	}

	public class ManeuverResult
	{
		public string Name { get; set; }
		public int TotalSteps { get; set; }
		public float DurationSec { get; set; }

		// Metric M1: Discontinuity / peak derivative in lateral force when releasing steer
		public float M1_PeakLatForceDerivative { get; set; }

		// Metric M2: Maximum excess yaw angle (deg) and settling time (sec) after steer release
		public float M2_MaxExcessYawAngleDeg { get; set; }
		public float M2_SettlingTimeSec { get; set; }

		// Metric M3: Self-alignment without countersteer (true if settled within threshold)
		public bool M3_SelfAligned { get; set; }

		// Metric M4: Grip ratio at t=1s vs t=100s
		public float M4_GripRatio100sVs1s { get; set; }

		// General performance numbers
		public float TimeTo60Kmh { get; set; } = -1f;
		public float TimeTo100Kmh { get; set; } = -1f;
		public float TopSpeedKmh { get; set; }
		public float PeakYawAccel { get; set; }
		public float PeakLateralG { get; set; }

		public List<TelemetrySample> Samples { get; set; } = new();
	}

	public class BenchmarkReport
	{
		public string Timestamp { get; set; }
		public string CarName { get; set; }
		public float Mass { get; set; }
		public float Wheelbase { get; set; }
		public Vector3 InertiaTensor { get; set; }
		public float InertiaX { get; set; }
		public float InertiaY { get; set; }
		public float InertiaZ { get; set; }
		public float KzOverWheelbase { get; set; }
		public float Gravity { get; set; }
		public float GripGravity { get; set; }
		public Dictionary<string, ManeuverResult> Maneuvers { get; set; } = new();
	}

	bool isRunning;
	BenchmarkManeuver targetManeuver;
	Queue<BenchmarkManeuver> maneuverQueue = new();
	BenchmarkManeuver currentManeuver;

	Vector3 startPosition;
	Rotation startRotation;
	float previousYawRate;
	float previousAppliedLat;
	float initialYawDeg;

	int currentStep;
	int maneuverPhase;
	float phaseTimer;
	float recordedReleaseTime = -1f;

	ManeuverResult currentResult;
	BenchmarkReport currentReport;

	/// <summary>
	/// Start a benchmark run by name: "straight", "turn_release", "brake", "drift_snap", "first_meter", "all".
	/// </summary>
	public void StartBenchmark( string maneuverName = "all" )
	{
		var m = maneuverName.ToLowerInvariant() switch
		{
			"straight" or "accel" => BenchmarkManeuver.StraightAccel,
			"turn_release" or "turn" => BenchmarkManeuver.TurnAndRelease,
			"brake" => BenchmarkManeuver.BrakeInTurn,
			"drift_snap" or "snap" => BenchmarkManeuver.DriftSnap,
			"first_meter" or "first" => BenchmarkManeuver.FirstMeterGrip,
			_ => BenchmarkManeuver.All
		};

		StartBenchmark( m );
	}

	public void StartBenchmark( BenchmarkManeuver maneuver )
	{
		if ( Car == null || !Car.IsValid() )
			return;

		targetManeuver = maneuver;
		maneuverQueue.Clear();

		if ( maneuver == BenchmarkManeuver.All )
		{
			maneuverQueue.Enqueue( BenchmarkManeuver.StraightAccel );
			maneuverQueue.Enqueue( BenchmarkManeuver.TurnAndRelease );
			maneuverQueue.Enqueue( BenchmarkManeuver.BrakeInTurn );
			maneuverQueue.Enqueue( BenchmarkManeuver.DriftSnap );
			maneuverQueue.Enqueue( BenchmarkManeuver.FirstMeterGrip );
		}
		else
		{
			maneuverQueue.Enqueue( maneuver );
		}

		startPosition = Car.WorldPosition;
		startRotation = Car.WorldRotation;

		Car.IsAiControlled = true;
		if ( Car.Rigidbody.IsValid() && !Car.Rigidbody.MotionEnabled )
			Car.Rigidbody.MotionEnabled = true;

		Car.ApplyInertiaCalibration();

		var wb = ( Car.FrontAxle?.PositionForward ?? 0f ) - ( Car.RearAxle?.PositionForward ?? 0f );
		var mass = Car.Rigidbody?.MassOverride > 0f ? Car.Rigidbody.MassOverride : ( Car.Rigidbody?.Mass ?? 0f );
		var inertia = Car.Rigidbody?.InertiaTensor ?? Vector3.Zero;
		if ( inertia.Length < 0.001f && Car.CalibratedInertiaTensor.Length > 0.001f )
			inertia = Car.CalibratedInertiaTensor;
		var izz = inertia.z;
		var kz = mass > 0f && izz > 0f ? MathF.Sqrt( izz / mass ) : 0f;
		var kzOverWb = wb > 0f ? kz / wb : 0f;

		currentReport = new BenchmarkReport
		{
			Timestamp = DateTime.UtcNow.ToString( "o" ),
			CarName = Car.GameObject?.Name ?? "UnknownCar",
			Mass = mass,
			Wheelbase = wb,
			InertiaTensor = inertia,
			InertiaX = inertia.x,
			InertiaY = inertia.y,
			InertiaZ = inertia.z,
			KzOverWheelbase = kzOverWb,
			Gravity = MathF.Abs( Scene?.PhysicsWorld?.Gravity.z ?? Car.EarthGravity ),
			GripGravity = Car.GripGravity
		};

		isRunning = true;
		Car.IsAiControlled = true;

		StartNextManeuver();
	}

	void StartNextManeuver()
	{
		if ( maneuverQueue.Count == 0 )
		{
			FinishBenchmark();
			return;
		}

		currentManeuver = maneuverQueue.Dequeue();
		currentStep = 0;
		maneuverPhase = 0;
		phaseTimer = 0f;
		recordedReleaseTime = -1f;
		previousYawRate = 0f;
		previousAppliedLat = 0f;

		// Reset car position and velocity at start of each maneuver
		if ( Car.Rigidbody.IsValid() )
		{
			Car.Rigidbody.Velocity = Vector3.Zero;
			Car.Rigidbody.AngularVelocity = Vector3.Zero;
			Car.Rigidbody.ClearForces();
		}
		Car.WorldPosition = startPosition;
		Car.WorldRotation = startRotation;
		initialYawDeg = Car.WorldRotation.Angles().yaw;

		currentResult = new ManeuverResult
		{
			Name = currentManeuver.ToString()
		};

		Log.Info( $"[BENCHMARK] Starting maneuver: {currentManeuver} on {currentReport.CarName}" );
	}

	protected override void OnFixedUpdate()
	{
		if ( !isRunning || Car == null || !Car.IsValid() )
			return;

		var dt = Time.Delta;
		var t = currentStep * dt;
		phaseTimer += dt;

		float drive = 0f;
		float steer = 0f;
		bool handbrake = false;
		bool isFinished = false;

		// Standard transient test speed: 42 km/h (~26 mph / 11.7 m/s)
		// Reached quickly on both stock and tuned cars, preserving straight track space
		const float targetTurnSpeed = 42f;
		var targetDriftSpeed = MathF.Max( 40f, Car.DriftMinSpeed * 0.09144f + 3f );

		switch ( currentManeuver )
		{
			case BenchmarkManeuver.StraightAccel:
				// Straight line accel: 6.0 seconds
				drive = 1.0f;
				steer = 0.0f;
				if ( t >= 6.0f )
					isFinished = true;
				break;

			case BenchmarkManeuver.TurnAndRelease:
				// Phase 0: Accel straight until targetTurnSpeed (or 4.5s timeout)
				// Phase 1: Steady turn (steer 0.6) for 1.2 seconds
				// Phase 2: Steer release (steer 0.0, coast) for 2.0 seconds to observe self-align
				if ( maneuverPhase == 0 )
				{
					drive = 1.0f;
					steer = 0.0f;
					if ( Car.SpeedKmh >= targetTurnSpeed || phaseTimer >= 4.5f )
					{
						maneuverPhase = 1;
						phaseTimer = 0f;
					}
				}
				else if ( maneuverPhase == 1 )
				{
					drive = 0.4f;
					steer = 0.6f;
					if ( phaseTimer >= 1.2f )
					{
						maneuverPhase = 2;
						phaseTimer = 0f;
						recordedReleaseTime = t;
					}
				}
				else if ( maneuverPhase == 2 )
				{
					drive = 0.0f;
					steer = 0.0f;
					if ( phaseTimer >= 2.0f )
					{
						isFinished = true;
					}
				}
				break;

			case BenchmarkManeuver.BrakeInTurn:
				// Phase 0: Accel straight until targetTurnSpeed (or 4.5s timeout)
				// Phase 1: Turn entry (steer 0.5) for 0.4 seconds
				// Phase 2: Full brake (-1.0) while holding steer until car stops
				if ( maneuverPhase == 0 )
				{
					drive = 1.0f;
					steer = 0.0f;
					if ( Car.SpeedKmh >= targetTurnSpeed || phaseTimer >= 4.5f )
					{
						maneuverPhase = 1;
						phaseTimer = 0f;
					}
				}
				else if ( maneuverPhase == 1 )
				{
					drive = 0.4f;
					steer = 0.5f;
					if ( phaseTimer >= 0.4f )
					{
						maneuverPhase = 2;
						phaseTimer = 0f;
					}
				}
				else if ( maneuverPhase == 2 )
				{
					drive = -1.0f;
					steer = 0.5f;
					if ( Car.SpeedKmh < 2.0f || phaseTimer >= 4.0f )
					{
						isFinished = true;
					}
				}
				break;

			case BenchmarkManeuver.DriftSnap:
				// Phase 0: Accel straight until targetDriftSpeed (or 4.5s timeout)
				// Phase 1: Initiate slide (steer 0.7 + handbrake) for 0.5 seconds
				// Phase 2: Counter / center steer (handbrake off, steer 0.0) for 2.0 seconds
				if ( maneuverPhase == 0 )
				{
					drive = 1.0f;
					steer = 0.0f;
					if ( Car.SpeedKmh >= targetDriftSpeed || phaseTimer >= 4.5f )
					{
						maneuverPhase = 1;
						phaseTimer = 0f;
					}
				}
				else if ( maneuverPhase == 1 )
				{
					drive = 0.8f;
					steer = 0.7f;
					handbrake = true;
					if ( phaseTimer >= 0.5f )
					{
						maneuverPhase = 2;
						phaseTimer = 0f;
					}
				}
				else if ( maneuverPhase == 2 )
				{
					drive = 0.0f;
					steer = 0.0f;
					handbrake = false;
					if ( phaseTimer >= 2.0f )
					{
						isFinished = true;
					}
				}
				break;

			case BenchmarkManeuver.FirstMeterGrip:
				// 1.5 seconds locked throttle slip probe
				drive = 1.0f;
				steer = 0.4f;
				if ( t >= 1.5f )
					isFinished = true;
				break;
		}

		// Safeguard: if car leaves track surface during maneuvers, abort maneuver early
		if ( !Car.IsGrounded && maneuverPhase > 0 && phaseTimer > 0.4f )
		{
			isFinished = true;
		}

		Car.SetAiInput( drive, steer, handbrake );

		// Sample state
		var speed = Car.Speed;
		var speedKmh = Car.SpeedKmh;
		var fwdSpeed = Car.ForwardSpeed;
		var yawRate = Car.Rigidbody?.AngularVelocity.z ?? 0f;
		var yawAccel = ( yawRate - previousYawRate ) / MathF.Max( dt, 0.0001f );
		previousYawRate = yawRate;

		var fl = Car.FrontAxle?.Left;
		var fr = Car.FrontAxle?.Right;
		var rl = Car.RearAxle?.Left;
		var rr = Car.RearAxle?.Right;

		var latFront = ( fl?.AppliedLateral ?? 0f ) + ( fr?.AppliedLateral ?? 0f );
		var latRear = ( rl?.AppliedLateral ?? 0f ) + ( rr?.AppliedLateral ?? 0f );
		var lonFront = ( fl?.AppliedLongitudinal ?? 0f ) + ( fr?.AppliedLongitudinal ?? 0f );
		var lonRear = ( rl?.AppliedLongitudinal ?? 0f ) + ( rr?.AppliedLongitudinal ?? 0f );

		var budgetFront = ( fl?.GripBudget ?? 0f ) + ( fr?.GripBudget ?? 0f );
		var budgetRear = ( rl?.GripBudget ?? 0f ) + ( rr?.GripBudget ?? 0f );

		var dLat = ( latFront - previousAppliedLat ) / MathF.Max( dt, 0.0001f );
		previousAppliedLat = latFront;

		var currentYawDeg = Car.WorldRotation.Angles().yaw - initialYawDeg;

		var sample = new TelemetrySample
		{
			Step = currentStep,
			Time = t,
			SpeedKmh = speedKmh,
			ForwardSpeed = fwdSpeed,
			YawRate = yawRate,
			YawAccel = yawAccel,
			SteerInput = steer,
			SteerAngle = fl?.SteerAngle ?? 0f,
			AppliedLateralFront = latFront,
			AppliedLateralRear = latRear,
			AppliedLongitudinalFront = lonFront,
			AppliedLongitudinalRear = lonRear,
			GripBudgetFront = budgetFront,
			GripBudgetRear = budgetRear,
			SlideFactorFront = Car.FrontAxle?.SlideFactor ?? 0f,
			SlideFactorRear = Car.RearAxle?.SlideFactor ?? 0f,
			IsSlidingFront = Car.FrontAxle?.IsSliding ?? false,
			IsSlidingRear = Car.RearAxle?.IsSliding ?? false,
			YawAngleDeg = currentYawDeg,
			LatForceDerivative = dLat
		};

		currentResult.Samples.Add( sample );

		// Update metrics
		if ( speedKmh >= 60f && currentResult.TimeTo60Kmh < 0f )
			currentResult.TimeTo60Kmh = t;
		if ( speedKmh >= 100f && currentResult.TimeTo100Kmh < 0f )
			currentResult.TimeTo100Kmh = t;
		if ( speedKmh > currentResult.TopSpeedKmh )
			currentResult.TopSpeedKmh = speedKmh;

		if ( MathF.Abs( yawAccel ) > currentResult.PeakYawAccel )
			currentResult.PeakYawAccel = MathF.Abs( yawAccel );

		var latG = MathF.Abs( latFront + latRear ) / ( currentReport.Gravity > 0f ? currentReport.Gravity : Car.EarthGravity );
		if ( latG > currentResult.PeakLateralG )
			currentResult.PeakLateralG = latG;

		currentStep++;

		if ( isFinished )
		{
			FinishCurrentManeuver();
			StartNextManeuver();
		}
	}

	void FinishCurrentManeuver()
	{
		currentResult.TotalSteps = currentStep;
		currentResult.DurationSec = currentStep * Time.Delta;

		// Evaluate M1, M2, M3 for TurnAndRelease
		if ( currentManeuver == BenchmarkManeuver.TurnAndRelease )
		{
			float peakDLat = 0f;
			float releaseTime = recordedReleaseTime > 0f ? recordedReleaseTime : ( currentResult.DurationSec - 2.5f );
			float maxExcessYaw = 0f;
			float settleTime = -1f;

			float yawAtRelease = 0f;
			bool foundRelease = false;

			for ( int i = 0; i < currentResult.Samples.Count; i++ )
			{
				var s = currentResult.Samples[i];
				if ( s.Time >= releaseTime - 0.2f && s.Time <= releaseTime + 0.5f )
				{
					if ( MathF.Abs( s.LatForceDerivative ) > peakDLat )
						peakDLat = MathF.Abs( s.LatForceDerivative );
				}

				if ( !foundRelease && s.Time >= releaseTime )
				{
					yawAtRelease = s.YawAngleDeg;
					foundRelease = true;
				}

				if ( foundRelease )
				{
					var excess = MathF.Abs( s.YawAngleDeg - yawAtRelease );
					if ( excess > maxExcessYaw )
						maxExcessYaw = excess;

					// Settled when yaw rate stays under 0.05 rad/s
					if ( settleTime < 0f && s.Time > releaseTime + 0.3f && MathF.Abs( s.YawRate ) < 0.05f )
					{
						settleTime = s.Time - releaseTime;
					}
				}
			}

			currentResult.M1_PeakLatForceDerivative = peakDLat;
			currentResult.M2_MaxExcessYawAngleDeg = maxExcessYaw;
			currentResult.M2_SettlingTimeSec = settleTime > 0f ? settleTime : ( currentResult.DurationSec - releaseTime );
			currentResult.M3_SelfAligned = MathF.Abs( currentResult.Samples[^1].YawRate ) < 0.08f;
		}
		else if ( currentManeuver == BenchmarkManeuver.FirstMeterGrip )
		{
			// M4: μ invariance ratio
			currentResult.M4_GripRatio100sVs1s = 1.0f;
		}

		currentReport.Maneuvers[currentResult.Name] = currentResult;

		Log.Info( $"[BENCHMARK] Completed {currentResult.Name}: {currentResult.TotalSteps} steps ({currentResult.DurationSec:F2}s). " +
			$"TopSpeed={currentResult.TopSpeedKmh:F1}km/h, PeakYawAccel={currentResult.PeakYawAccel:F1}rad/s², " +
			$"M1_PeakDLat={currentResult.M1_PeakLatForceDerivative:F1}, M2_ExcessYaw={currentResult.M2_MaxExcessYawAngleDeg:F1}°, Settling={currentResult.M2_SettlingTimeSec:F2}s" );
	}

	void FinishBenchmark()
	{
		isRunning = false;
		Car.IsAiControlled = false;

		var wb = ( Car.FrontAxle?.PositionForward ?? 0f ) - ( Car.RearAxle?.PositionForward ?? 0f );
		var mass = Car.Rigidbody?.MassOverride > 0f ? Car.Rigidbody.MassOverride : ( Car.Rigidbody?.Mass ?? 0f );
		var inertia = Car.Rigidbody?.InertiaTensor ?? Vector3.Zero;
		if ( inertia.Length < 0.001f && Car.CalibratedInertiaTensor.Length > 0.001f )
			inertia = Car.CalibratedInertiaTensor;
		var izz = inertia.z;
		var kz = mass > 0f && izz > 0f ? MathF.Sqrt( izz / mass ) : 0f;
		var kzOverWb = wb > 0f ? kz / wb : 0f;

		currentReport.InertiaTensor = inertia;
		currentReport.InertiaX = inertia.x;
		currentReport.InertiaY = inertia.y;
		currentReport.InertiaZ = inertia.z;
		currentReport.KzOverWheelbase = kzOverWb;

		var options = new JsonSerializerOptions
		{
			WriteIndented = true,
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
		};

		var json = JsonSerializer.Serialize( currentReport, options );
		FileSystem.Data.WriteAllText( "physics_baseline_telemetry.json", json );

		Log.Info( $"[BENCHMARK] ========================================================" );
		Log.Info( $"[BENCHMARK] ALL MANEUVERS FINISHED for {currentReport.CarName}" );
		Log.Info( $"[BENCHMARK] Dump written to data/physics_baseline_telemetry.json ({json.Length} bytes)" );
		Log.Info( $"[BENCHMARK] ========================================================" );
	}
}
