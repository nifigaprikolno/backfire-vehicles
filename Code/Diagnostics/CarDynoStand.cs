using System;
using Sandbox;

/// <summary>
/// Virtual dyno stand: at game start (and on demand) it simulates a full standing-start
/// acceleration run with the same math the real drivetrain uses - gear ratios and auto-shift
/// points with shift torque gaps, torque/boost curves with turbo spool, drivetrain efficiency,
/// traction-limited launch, aero drag, rolling resistance, the ECU speed limiter and the hard
/// cap - without touching the physics world. Results are read by <see cref="Completed"/>-gated
/// properties and shown on the dyno debug HUD. Costs a few thousand float ops once; nothing
/// per-frame.
/// </summary>
[Title( "Car Dyno Stand" )]
[Category( "Physics" )]
[Icon( "speed" )]
public sealed class CarDynoStand : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>Fraction of total weight over the driven axle for the traction-limited launch
	/// phase (FWD Golf: ~0.62 static minus rearward transfer under acceleration).</summary>
	[Property, Range( 0.2f, 1f )] public float DrivenWeightShare { get; set; } = 0.55f;

	/// <summary>Speeds (km/h) the balance sheet reports cornering and aero figures at.</summary>
	[Property] public float[] BalanceSpeedsKmh { get; set; } = new[] { 50f, 100f, 150f, 200f };

	public bool Completed { get; private set; }
	public float TimeTo100 { get; private set; } = -1f;   // seconds to 100 km/h
	public float TimeTo160 { get; private set; } = -1f;
	public float TimeTo200 { get; private set; } = -1f;
	public float TimeTo300 { get; private set; } = -1f;
	public float QuarterMileTime { get; private set; } = -1f;
	public float QuarterMileTrapKmh { get; private set; } = -1f;
	public float TopSpeedKmh { get; private set; } = -1f;
	public float PeakAccelG { get; private set; } = -1f;

	// ---- balance sheet (see RunBalanceSheet) ----

	/// <summary>Share of static weight carried by the front axle, 0-1. 0.5 is even.</summary>
	public float FrontWeightShare { get; private set; } = -1f;

	/// <summary>
	/// Share of the car's total LATERAL grip the front axle provides, 0-1. Read it against
	/// <see cref="FrontWeightShare"/>: the gap between the two is what GripLoadSensitivity is doing,
	/// and a rear share far below its weight share is an axle that will let go first.
	/// </summary>
	public float FrontGripShare { get; private set; } = -1f;

	/// <summary>Share of total downforce produced at the front, 0-1. -1 when the car has no aero.</summary>
	public float AeroFrontShare { get; private set; } = -1f;

	/// <summary>Steady-state lateral acceleration in g at the slowest and fastest balance speeds.</summary>
	public float LateralGLow { get; private set; } = -1f;
	public float LateralGHigh { get; private set; } = -1f;

	/// <summary>Straight-line braking deceleration in g, tyre-limited.</summary>
	public float BrakingG { get; private set; } = -1f;

	bool hasRun;

	// Runs on the first update frame, not OnStart: CarTuning applies parts/tuning in ITS
	// OnStart, and component OnStart order is not guaranteed - by the first update every
	// component has fully initialized, so the dyno always measures the tuned car.
	protected override void OnUpdate()
	{
		if ( hasRun )
			return;

		hasRun = true;
		RunDyno();
	}

	[Button( "Run Dyno", "speed" )]
	public void RunDyno()
	{
		if ( Car is null || Car.GearRatios is null || Car.GearRatios.Length == 0 || Car.TorqueCurve.Length == 0 )
			return;

		const float dt = 1f / 120f;
		const float kmh = 1f / 39.37f * 3.6f; // units/s -> km/h
		const float quarterMile = 402.336f * 39.37f; // in units

		var radius = Car.FrontAxle?.IsDriven == true && Car.FrontAxle.WheelRadius > 0f
			? Car.FrontAxle.WheelRadius
			: ( Car.RearAxle?.WheelRadius > 0f ? Car.RearAxle.WheelRadius : 11.3f );

		// Traction ceiling for the launch phase - same friction-circle logic as ProcessWheel,
		// reduced to its longitudinal budget over the driven axle. Against the world's gravity,
		// because that is what the grip budget is sized in - see Car.GripGravity.
		var tractionCap = DrivenWeightShare * Car.GripGravity * Car.TireFriction;

		float v = 0f, distance = 0f, t = 0f, boost = 0f, shiftTimer = 0f, deadTime = 0f;
		var gear = 0;
		var peakAccel = 0f;

		TimeTo100 = TimeTo160 = TimeTo200 = TimeTo300 = QuarterMileTime = QuarterMileTrapKmh = -1f;

		for ( var step = 0; step < 120 * 240 && t < 240f; step++ )
		{
			var reduction = Car.GearRatios[gear] * Car.FinalDriveRatio;
			var rpm = MathF.Max( Car.IdleRPM, v / radius * reduction * ( 60f / ( MathF.PI * 2f ) ) );

			// Auto-shift with the real shift torque gap.
			if ( rpm >= Car.UpshiftRPM && gear < Car.GearRatios.Length - 1 && shiftTimer <= 0f )
			{
				gear++;
				shiftTimer = Car.ShiftDuration;
				continue;
			}

			rpm = MathF.Min( rpm, Car.RedlineRPM );
			var rpmFraction = MathX.Clamp( ( rpm - Car.IdleRPM ) / MathF.Max( 1f, Car.RedlineRPM - Car.IdleRPM ), 0f, 1f );

			// Turbo spools exactly like UpdateDrivetrain.
			var targetBoost = Car.BoostTorqueAt( rpm );
			var spoolRate = Car.TurboSpoolTime > 0.01f ? Car.TurboPeakBoost / Car.TurboSpoolTime : 100000f;
			boost = MathX.Approach( boost, targetBoost, spoolRate * dt );

			var crank = Car.CrankTorqueAt( rpm ) - Car.BoostTorqueAt( rpm ) + boost;
			var shiftPenalty = Car.ShiftTorqueFactor( shiftTimer, Car.ShiftDuration );
			shiftTimer = MathF.Max( 0f, shiftTimer - dt );

			var thrust = rpm >= Car.RedlineRPM ? 0f : crank * reduction * Car.DrivetrainEfficiency * shiftPenalty / radius * Car.MassRatio;

			// ECU fuel cut, traction limit, then resistances.
			if ( Car.SpeedLimiter > 0f && v >= Car.SpeedLimiter )
				thrust = 0f;

			thrust = MathF.Min( thrust, tractionCap );

			var accel = thrust - Car.DragCoefficient * Car.MassRatio * v * v - Car.RollingResistance * Car.MassRatio * 2f;
			peakAccel = MathF.Max( peakAccel, accel );

			v = MathF.Min( v + accel * dt, Car.TopSpeedCap > 0f ? Car.TopSpeedCap : float.MaxValue );
			distance += v * dt;
			t += dt;

			if ( TimeTo100 < 0f && v * kmh >= 100f ) TimeTo100 = t;
			if ( TimeTo160 < 0f && v * kmh >= 160f ) TimeTo160 = t;
			if ( TimeTo200 < 0f && v * kmh >= 200f ) TimeTo200 = t;
			if ( TimeTo300 < 0f && v * kmh >= 300f ) TimeTo300 = t;

			if ( QuarterMileTime < 0f && distance >= quarterMile )
			{
				QuarterMileTime = t;
				QuarterMileTrapKmh = v * kmh;
			}

			// Terminal: acceleration must stay dead for a sustained half-second at FULL torque.
			// Instantaneous checks kept false-triggering off the shift torque gap (the timer
			// decrements in the same iteration that still computes the penalized accel, so
			// "shiftTimer <= 0" was true on the gap's final negative-accel step) - the sheet
			// reported the 5th->6th upshift speed as top speed twice for that reason. Time-based
			// accumulation is immune to any single-step ordering artifact.
			if ( accel < 0.25f && shiftPenalty >= 1f && QuarterMileTime > 0f )
				deadTime += dt;
			else
				deadTime = 0f;

			if ( deadTime >= 0.5f )
				break;
		}

		TopSpeedKmh = v * kmh;
		PeakAccelG = peakAccel / MathF.Max( 1f, Scene.PhysicsWorld.Gravity.Length );
		Completed = true;

		Log.Info( $"[Dyno] 0-100 {Fmt( TimeTo100 )}s | 0-200 {Fmt( TimeTo200 )}s | 1/4mi {Fmt( QuarterMileTime )}s @ {QuarterMileTrapKmh:F0} km/h | top {TopSpeedKmh:F0} km/h | peak {PeakAccelG:F2}g" );
		Log.Info( $"[Dyno cfg] P={Car.PeakTorque:F0} B={Car.TurboPeakBoost:F0} spool={Car.TurboSpoolTime:F2}s final={Car.FinalDriveRatio:F2} gears={Car.GearRatios.Length} eff={Car.DrivetrainEfficiency:F2} drag={Car.DragCoefficient:E2} limiter={Car.SpeedLimiter:F0} redline={Car.RedlineRPM:F0}" );

		RunBalanceSheet();
	}

	/// <summary>
	/// The CORNERING half of the dyno: where the car's weight sits, where its downforce sits, and how
	/// much lateral and braking grip that adds up to at a set of speeds - all from the same formulas
	/// the tyre model uses, without touching the physics world.
	///
	/// WHY IT EXISTS. The acceleration run above answered "how fast", and every handling question had
	/// to be answered by driving and guessing. Balance is not guessable: it comes out of the mass
	/// centre's offset along the wheelbase, then gets reshaped by GripLoadSensitivity, then shifted
	/// again by aero that is applied at the axles rather than at the mass centre. Three multiplying
	/// effects, none of them visible in the inspector. The number that matters most is the gap between
	/// FrontWeightShare and FrontGripShare - an axle carrying 38% of the weight but supplying 22% of
	/// the grip is an axle that lets go first, and no amount of peak-grip tuning fixes that.
	///
	/// Layout-agnostic: everything is derived from the axle positions and the mass centre actually
	/// authored on the car, so a mid- or rear-engined chassis reads correctly without a special case.
	/// </summary>
	[Button( "Run Balance Sheet", "balance" )]
	public void RunBalanceSheet()
	{
		if ( Car?.FrontAxle is null || Car.RearAxle is null || Car.Rigidbody is null )
			return;

		const float kmhToUnits = 39.37f / 3.6f;

		var gravity = Scene.PhysicsWorld.Gravity.Length;
		if ( gravity < 1f )
			gravity = 1f;

		// One gravity decides WEIGHT and is what the "g" figures below are reported in, and it is also
		// what the tyre's grip budget is sized in, so the loads handed to AxleLateralCapacity need no
		// rescaling.
		var gripGravity = gravity;
		var gripScale = 1f;

		// ---- static balance from the geometry actually authored ----
		var front = Car.FrontAxle.PositionForward;
		var rear = Car.RearAxle.PositionForward;
		var wheelbase = front - rear;
		if ( MathF.Abs( wheelbase ) < 0.01f )
			return;

		// The mass centre override is in local space, x forward - the same axis PositionForward uses.
		var cg = Car.Rigidbody.OverrideMassCenter ? Car.Rigidbody.MassCenterOverride.x : ( front + rear ) * 0.5f;

		FrontWeightShare = MathX.Clamp( ( cg - rear ) / wheelbase, 0.05f, 0.95f );
		var rearWeightShare = 1f - FrontWeightShare;

		// ---- aero, per the ApplyAero formula ----
		var aeroTotal = Car.FrontDownforceStrength + Car.RearDownforceStrength;
		AeroFrontShare = aeroTotal > 0.001f ? Car.FrontDownforceStrength / aeroTotal : -1f;

		// Aero is fixed hardware (x ReferenceMass), the car's weight is not - so the ratio that
		// matters is scaled by how heavy THIS car is against the reference the wings were rated on.
		var massScale = Car.Rigidbody.Mass > 1f ? Car.ReferenceMass / Car.Rigidbody.Mass : 1f;

		Log.Info( $"[Balance] wheelbase {wheelbase:F1}u  cg {cg:F1}u fwd of centre {( cg - ( front + rear ) * 0.5f ):F1}u  "
			+ $"static {FrontWeightShare * 100f:F1}/{rearWeightShare * 100f:F1} front/rear" );

		if ( AeroFrontShare >= 0f )
			Log.Info( $"[Balance] aero {AeroFrontShare * 100f:F1}/{( 1f - AeroFrontShare ) * 100f:F1} front/rear "
				+ $"(F={Car.FrontDownforceStrength:F0} R={Car.RearDownforceStrength:F0} per reference mass)" );
		else
			Log.Info( "[Balance] aero: none fitted" );

		// ---- cornering at each speed mark ----
		var speeds = BalanceSpeedsKmh is { Length: > 0 } ? BalanceSpeedsKmh : new[] { 50f, 100f, 150f, 200f };

		for ( var i = 0; i < speeds.Length; i++ )
		{
			var kmh = speeds[i];
			var v = kmh * kmhToUnits;

			// Downforce follows the same curve the physics uses, at full load factor (a car cornering
			// on a flat road is sitting on its springs, which is what loadFactor 1 means).
			var speedFrac = MathX.Clamp( v / MathF.Max( 1f, Car.MaxSpeed ), 0f, 1f );
			var curveValue = Car.DownforceCurve.Length > 0 ? Car.DownforceCurve.Evaluate( speedFrac ) : speedFrac;

			var aeroFront = curveValue * Car.FrontDownforceStrength * massScale;
			var aeroRear = curveValue * Car.RearDownforceStrength * massScale;

			var capFront = AxleLateralCapacity( ( gravity * FrontWeightShare + aeroFront ) * gripScale, gripGravity );
			var capRear = AxleLateralCapacity( ( gravity * rearWeightShare + aeroRear ) * gripScale, gripGravity );

			var total = capFront + capRear;
			var lateralG = total / gravity;
			var gripShare = total > 0.001f ? capFront / total : 0.5f;

			// The radius a car holding that much lateral acceleration can actually turn at this speed.
			var radius = lateralG > 0.001f ? v * v / ( lateralG * gravity ) : 0f;

			if ( i == 0 )
			{
				LateralGLow = lateralG;
				FrontGripShare = gripShare;
			}

			LateralGHigh = lateralG;

			Log.Info( $"[Balance] {kmh,4:F0} km/h  lateral {lateralG:F2}g  grip {gripShare * 100f:F1}/{( 1f - gripShare ) * 100f:F1} front/rear  "
				+ $"min radius {radius / 39.37f:F0} m  aero +{( aeroFront + aeroRear ) / gravity * 100f:F0}% load" );
		}

		// ---- braking, tyre-limited rather than pedal-limited ----
		var brakeCap = AxleLateralCapacity( gravity * FrontWeightShare * gripScale, gripGravity )
			+ AxleLateralCapacity( gravity * rearWeightShare * gripScale, gripGravity );
		var pedal = Car.BrakeForce * 4f * Car.MassRatio;
		BrakingG = MathF.Min( brakeCap, pedal ) / gravity;

		Log.Info( $"[Balance] braking {BrakingG:F2}g (tyres {brakeCap / gravity:F2}g, pedal {pedal / gravity:F2}g, bias {Car.BrakeBias * 100f:F0}% front)" );

		if ( FrontGripShare >= 0f )
		{
			var drift = ( FrontGripShare - FrontWeightShare ) * 100f;
			Log.Info( $"[Balance] grip share sits {drift:+0.0;-0.0} points from weight share - "
				+ ( MathF.Abs( drift ) < 2f ? "axles are matched" : drift > 0f ? "the REAR is the weak axle" : "the FRONT is the weak axle" ) );
		}
	}

	/// <summary>
	/// One axle's lateral grip in acceleration units, applying the same load shaping the tyre model
	/// does: <c>GripLoad</c> is clipped at <c>MaxGripLoadFactor</c> x static and then pulled toward the
	/// static share by <c>GripLoadSensitivity</c>, so grip does NOT follow load one-for-one. Modelling
	/// that here is the whole reason the sheet can say something the weight distribution cannot.
	/// </summary>
	/// <remarks>
	/// Both arguments are in the world's gravity - the same figure SuspendWheel sizes GripLoad in.
	/// See Car.GripGravity.
	/// </remarks>
	float AxleLateralCapacity( float axleLoad, float gripGravity )
	{
		var staticShare = gripGravity * 0.25f;          // one wheel's share of an evenly loaded car
		var perWheel = MathF.Max( 0f, axleLoad ) * 0.5f;

		perWheel = MathF.Min( perWheel, staticShare * MathF.Max( 1f, Car.MaxGripLoadFactor ) );

		var s = MathX.Clamp( Car.GripLoadSensitivity, 0.05f, 1f );
		if ( s < 1f && perWheel > 0.001f )
			perWheel = staticShare * MathF.Pow( perWheel / staticShare, s );

		return perWheel * 2f * Car.TireFriction;
	}

	static string Fmt( float seconds ) => seconds < 0f ? "--" : seconds.ToString( "F1" );
}
