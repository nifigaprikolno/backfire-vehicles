using System;
using Sandbox;

/// <summary>What the clutch is doing right now. Read-only telemetry - see <see cref="Car.ClutchState"/>.</summary>
public enum ClutchState
{
	/// <summary>Neutral or staged on the grid: no torque path between the engine and the wheels.</summary>
	Open,

	/// <summary>Closed: the engine turns with the driven wheels.</summary>
	Locked,

	/// <summary>Opened by a gear change; the engine is matching the new ratio and the clutch is closing again.</summary>
	Shifting,

	/// <summary>Slipping on purpose: the launch from a standstill, a line-lock burnout, or the revs settling after one.</summary>
	Slipping,
}

/// <summary>
/// The gearbox and the clutch.
///
/// ONE BOX. The gears are R, N, 1..N whichever mode the car is in. <see cref="ManualTransmission"/> and the
/// automatic differ only in WHO asks for a gear: the driver's shift buttons, or the shift map below. Both go
/// through <see cref="RequestGear"/>, so the rules about what can be engaged and what a change costs (the clutch
/// opens, the torque is interrupted for <see cref="ShiftDuration"/>) are written once and cannot drift apart.
///
/// ONE CLUTCH. <see cref="SolveClutchRPM"/> decides what the crank does; <see cref="ClutchTransmit"/> decides
/// how much of its torque reaches the wheels. The drive torque, traction control and limiter downstream are not
/// part of this file.
/// </summary>
public partial class Car
{
	/// <summary>What the clutch is doing: open, locked, mid-change or slipping.</summary>
	public ClutchState ClutchState { get; private set; } = ClutchState.Open;

	/// <summary>0 = clutch open, 1 = locked. Informational: the share of the engine that is tied to the wheels.</summary>
	public float ClutchEngagement { get; private set; }

	/// <summary>Torque that still reaches the wheels while the clutch is fully open in a gear change (a worn clutch never cuts it to zero).</summary>
	public const float ShiftResidualTorque = 0.1f;

	/// <summary>Share of a gear change, at its end, over which the clutch closes again.</summary>
	const float ShiftClosingShare = 0.4f;

	/// <summary>
	/// Driven-wheel tread speed (units/s, about 0.2 m/s) at or under which the car counts as STOPPED. Reverse is
	/// only ever offered to a car that is standing still or already turning its wheels backwards - a car creeping
	/// forward slowly is neither, and used to be handed Reverse the moment it dropped under a flat 50 u/s.
	/// </summary>
	public const float ReverseStillWheelSpeed = 8f;

	/// <summary>The torque factor of a clutch that is <paramref name="timeLeft"/> seconds from the end of a <paramref name="duration"/>-second change. Shared with the dyno's simulation.</summary>
	public static float ShiftTorqueFactor( float timeLeft, float duration )
	{
		if ( timeLeft <= 0f || duration <= 0.0001f )
			return 1f;

		var t = timeLeft / duration;
		if ( t >= ShiftClosingShare )
			return ShiftResidualTorque;

		return MathX.Lerp( 1f, ShiftResidualTorque, t / ShiftClosingShare );
	}

	/// <summary>Share of crank torque the clutch passes on this step.</summary>
	float ClutchTransmit() => ( ShiftTimer > 0f ? ShiftTorqueFactor( ShiftTimer, ShiftDuration ) : 1f ) * ( 1f - shiftClutchSlip );

	// ---- gear state ----

	int lastGear;
	int m_shiftRequest;
	TimeSince sinceShiftRequest = 999f;
	float shiftClutchSlip;
	bool shiftNeedsClutchReengage;

	/// <summary>Revs the clutch carried into the last step, see <see cref="SolveClutchRPM"/>. 1 right after a burnout, then decays.</summary>
	float m_clutchSlip;

	// ---- signals the shift map reads ----

	int lastAutoShiftDir;
	TimeSince sinceAutoShift = 999f;
	float lastForwardSpeed, smoothedForwardAccel;

	/// <summary>Driven-wheel revs the engine actually reads, runaway included - see <see cref="spinOverrev"/>.</summary>
	float wheelDrivenRPM;

	/// <summary>
	/// True while the engine is over its shift point because the WHEELS are spinning, not because the car is going
	/// that fast. The automatic shifts on road speed, which cannot reach the shift point while a wheel spins on a
	/// climb - this is the state it needs another answer for.
	/// </summary>
	bool spinOverrev;

	/// <summary>True once the automatic has spent its one governor upshift inside the current slip episode.</summary>
	bool governorSpent;

	// Bridges limiter pulses; the post-upshift hold also covers longer shift torque cuts.
	float wheelspinLatchTimer;
	const float WheelspinLatchSeconds = 0.25f;

	/// <summary>Road speed at the last progress sample, and the seconds since it was taken.</summary>
	float progressSpeedRef, progressWindowTimer;

	/// <summary>True when the car gained road speed over the last half second. False until measured once.</summary>
	bool makingProgress, progressSampled;

	/// <summary>Seconds the car has gone nowhere in a row, at the progress cadence - the governor's dwell.</summary>
	float progresslessTimer;

	bool wasGrounded;
	TimeSince sinceLanded = 999f;

	float aiSpinOverrevTimer;
	float aiDownshiftLockTimer;

	// =========================================================================================================
	// Gear selection
	// =========================================================================================================

	/// <summary>The only place the gear changes. <paramref name="interrupt"/> opens the clutch for <see cref="ShiftDuration"/>.</summary>
	void SetGear( int gear, bool interrupt )
	{
		if ( gear == CurrentGear )
			return;

		CurrentGear = gear;

		if ( interrupt )
		{
			ShiftTimer = ShiftDuration;
			shiftClutchSlip = 0f;
			shiftNeedsClutchReengage = gear != 0;
			if ( ShiftTimer <= 0f )
			{
				shiftClutchSlip = 0f;
				shiftNeedsClutchReengage = false;
			}
		}
		else if ( gear != 0 )
		{
			// Normal launch clutch control handles Neutral engagement without a second torque gap.
			shiftClutchSlip = 0f;
			shiftNeedsClutchReengage = false;
		}
	}

	/// <summary>
	/// The driver, manual or automatic, asks for a gear. Refused when the box cannot take it right now: Reverse
	/// unless the wheels are stopped or already turning backwards, or a forward gear the road speed would turn
	/// past the redline.
	/// </summary>
	bool RequestGear( int gear, bool interrupt, float driveSpeed )
	{
		if ( gear == CurrentGear )
			return false;

		if ( !CanEngage( gear, driveSpeed ) )
		{
			var rpmAfter = gear > 0 && gear <= GearRatios.Length ? RpmAtRoadSpeed( gear, driveSpeed ) : 0f;
			Log.Info( $"[Backfire] gearbox: refused {CurrentGear}->{gear} speed={driveSpeed:F1} rpmAfter={rpmAfter:F0} redline={RedlineRPM:F0} reverseWheelLimit={ReverseStillWheelSpeed:F0}" );
			return false;
		}

		SetGear( gear, interrupt );
		return true;
	}

	bool CanEngage( int gear, float driveSpeed )
	{
		if ( gear == 0 )
			return true;

		if ( gear < 0 )
			return driveSpeed <= ReverseStillWheelSpeed;

		if ( gear > GearRatios.Length )
			return false;

		return RpmAtRoadSpeed( gear, driveSpeed ) <= RedlineRPM;
	}

	/// <summary>Engine revs the road speed would give in a forward <paramref name="gear"/>.</summary>
	float RpmAtRoadSpeed( int gear, float speed )
	{
		var radius = DrivenWheelRadius();
		if ( radius <= 0.01f )
			return 0f;

		return MathF.Abs( speed ) / radius * ( 60f / ( MathF.PI * 2f ) ) * GearRatios[gear - 1] * FinalDriveRatio;
	}

	float CurrentGearRatio() => CurrentGear > 0
		? GearRatios[Math.Clamp( CurrentGear - 1, 0, GearRatios.Length - 1 )]
		: ReverseGearRatio;

	/// <summary>Runs the gear selection for this step, then stamps <see cref="TimeSinceGearChange"/> if ANY route moved the gear.</summary>
	void UpdateGearbox( float driveSpeed )
	{
		// Sample in both modes and during shifts: a torque cut must not end the slip episode.
		var slipping = spinOverrev || DrivenWheelsSpinning() || IsWheelSpinning;
		wheelspinLatchTimer = slipping ? WheelspinLatchSeconds
			: MathF.Max( 0f, wheelspinLatchTimer - Time.Delta );

		if ( IsAiControlled )
			UpdateAiGearbox( driveSpeed );
		else if ( EffectiveManualTransmission )
			UpdateManualGearbox( driveSpeed );
		else
			UpdateAutomaticGearbox( driveSpeed );

		// Watching the value beats stamping every assignment site - manual, automatic, reverse, a reset or a
		// network proxy all end up here, and one added later cannot forget the stamp.
		if ( CurrentGear != lastGear )
		{
			TimeSinceGearChange = 0f;
			lastGear = CurrentGear;
		}
	}

	/// <summary>
	/// Manual: sequential R - N - 1 .. N. A press during a change is held for a moment and taken when the clutch
	/// has closed, instead of being lost or stacked on top of the change in progress.
	/// </summary>
	void UpdateManualGearbox( float driveSpeed )
	{
		if ( ShiftUpPressed || ShiftDownPressed )
			Log.Info( $"[Backfire] gearbox: press up={ShiftUpPressed} down={ShiftDownPressed} gear={CurrentGear} shiftTimer={ShiftTimer:F2} req={m_shiftRequest} speed={driveSpeed:F1} parked={IsPlayerControlled}/{IsAiControlled}" );

		if ( ShiftUpPressed )
		{
			m_shiftRequest = 1;
			sinceShiftRequest = 0f;
		}
		else if ( ShiftDownPressed )
		{
			m_shiftRequest = -1;
			sinceShiftRequest = 0f;
		}

		if ( m_shiftRequest == 0 )
			return;

		if ( sinceShiftRequest > MathF.Max( 0.3f, ShiftDuration * 1.2f ) )
		{
			Log.Info( $"[Backfire] gearbox: request expired (req={m_shiftRequest}, age={sinceShiftRequest:F2}s, gear={CurrentGear})" );
			m_shiftRequest = 0;
			return;
		}

		if ( ShiftTimer > 0f )
		{
			Log.Info( $"[Backfire] gearbox: request held by shiftTimer={ShiftTimer:F2} req={m_shiftRequest} gear={CurrentGear}" );
			return;
		}
		var target = CurrentGear + m_shiftRequest;
		m_shiftRequest = 0;

		if ( target < -1 || target > GearRatios.Length )
		{
			Log.Info( $"[Backfire] gearbox: target {target} out of range (gears 1..{GearRatios.Length})" );
			return;
		}

		var from = CurrentGear;
		// A change that STARTS OR ENDS IN NEUTRAL does not interrupt the torque: there is no pair of ratios to
		// synchronize, and cutting it for ShiftDuration threw away the moment the driver had just built to pull
		// away with. Gear-to-gear still pays the full shift.
		var interrupt = from != 0 && target != 0;
		var engaged = RequestGear( target, interrupt, driveSpeed );
		Log.Info( $"[Backfire] gearbox: {from}->{target} engaged={engaged} interrupt={interrupt} speed={driveSpeed:F1} redline={RedlineRPM:F0}" );
	}

	/// <summary>
	/// Automatic: a driver pressing the same shift buttons for you. Throttle from a stop takes 1st, brake or
	/// reverse input while stopped (or already rolling backward) takes Reverse - no reverse button - and in a
	/// forward gear it shifts by road speed.
	/// </summary>
	void UpdateAutomaticGearbox( float driveSpeed )
	{
		if ( GearRatios.Length == 0 )
			return;

		// "Stopped, or already rolling backward" - judged on the DRIVEN WHEELS' own rotation, because that is the
		// only thing that says which way the car is actually going. A flat 50 u/s treated a car still creeping
		// forward as stopped and handed it Reverse (and, with Reverse, the brake pedal as reverse throttle).
		var rollingBackward = driveSpeed < -ReverseStillWheelSpeed;
		var wheelsStill = MathF.Abs( driveSpeed ) <= ReverseStillWheelSpeed;
		var stoppedOrReversing = rollingBackward || wheelsStill;

		if ( CurrentGear < 0 )
		{
			// ROLLING BACKWARD (or stopped): take 1st and let the forward drive arrest the car.
			// ROLLING FORWARD: reverse is wrong for the direction of travel and forward throttle makes no torque
			// in it, so leave for a gear that suits the speed rather than a blind 1st.
			if ( DriveInput > 0.01f )
				RequestGear( driveSpeed > 50f ? BestGearForSpeed( driveSpeed ) : 1, false, driveSpeed );

			return;
		}

		if ( CurrentGear == 0 )
		{
			if ( DriveInput > 0.01f )
				RequestGear( driveSpeed > 50f ? BestGearForSpeed( driveSpeed ) : 1, false, driveSpeed );
			else if ( DriveInput < -0.01f && stoppedOrReversing )
				RequestGear( -1, false, driveSpeed );

			return;
		}

		// A forward gear: brake/reverse input while stopped, or already rolling backward, engages Reverse
		// directly rather than passing through Neutral.
		if ( DriveInput < -0.01f && stoppedOrReversing )
		{
			RequestGear( -1, true, driveSpeed );
			return;
		}

		// Only the SHIFT COOLDOWN gates the map. Gating on the throttle disabled downshifts the moment the
		// driver lifted - exactly entering a corner.
		if ( ShiftTimer > 0f )
			return;

		// Airborne wheels spin freely, so RPM means nothing: hold the gear until landing.
		if ( !IsGrounded )
			return;

		// A slipping driven tyre by either measure: over the shift point while the road is not, or turning
		// appreciably faster than a near-stationary chassis.
		var wheelsSlipping = wheelspinLatchTimer > 0f;

		// ONE CORRECTION PER SLIP EPISODE: the governor may try the taller gear once; if the wheel still spins,
		// holding that gear is the answer. Without it the box ran 1->2->3->4 in two seconds.
		if ( !wheelsSlipping && sinceAutoShift >= AutoShiftHoldSeconds )
			governorSpent = false;

		// The governor: wheelspin on a climb with the road going nowhere. A taller gear LOWERS the wheel torque,
		// so the tyre stops overloading and the grip comes back by itself. It needs a DWELL of no progress, not
		// one bad reading - an ordinary launch spends its first half second spinning with no speed on the clock.
		var governor = spinOverrev && progressSampled && progresslessTimer >= AutoShiftHoldSeconds && !governorSpent;

		// A line lock, the revs re-settling after one, and wheelspin pin the engine to the limiter at a
		// standstill; shifting on that ran the box up to 6th and walked it back down. The governor is the
		// single shift wheelspin lets through.
		if ( m_burnout || m_clutchSlip > 0f )
			return;

		var blockUpshift = wheelsSlipping && GroundRPM < UpshiftRPM * 0.93f && !governor;
		if ( !blockUpshift && TryAutoUpshift( governor, driveSpeed ) )
			return;

		TryAutoDownshift( wheelsSlipping, driveSpeed );
	}

	/// <summary>
	/// Up, only while asking for power. By ROAD speed (<see cref="GroundRPM"/>): a spinning wheel's revs are not
	/// the car's, and shifting on them sent the box hunting through the whole burnout.
	/// </summary>
	bool TryAutoUpshift( bool governor, float driveSpeed )
	{
		if ( DriveInput <= 0.01f || CurrentGear >= GearRatios.Length )
			return false;

		if ( !( ( GroundRPM >= UpshiftRPM ) || governor ) )
			return false;

		if ( sinceAutoShift <= AutoShiftHoldSeconds || !UpshiftWouldStick( governor ) )
			return false;

		if ( !RequestGear( CurrentGear + 1, true, driveSpeed ) )
			return false;

		lastAutoShiftDir = 1;
		sinceAutoShift = 0f;
		governorSpent = governorSpent || governor;
		return true;
	}

	/// <summary>
	/// Down. The shift map RISES with throttle (<see cref="KickdownScale"/>) and works off throttle too (corner
	/// entry, braking). Never while the driven tyres slip: a shorter gear multiplies the same road speed into
	/// more revs and more wheel torque, so it can only make the slip worse - and it would undo the governor.
	/// </summary>
	bool TryAutoDownshift( bool wheelsSlipping, float driveSpeed )
	{
		var bogDownshiftCeiling = DownshiftRPM * ( DriveInput > 0.7f ? 1.15f : 1f );
		var boggedDown = GroundRPM < bogDownshiftCeiling;
		if ( CurrentGear <= 1 || ( wheelsSlipping && !boggedDown ) || EngineRPM >= UpshiftRPM * 0.90f )
			return false;

		// Always give an upshift its full dwell, even if road RPM is at the idle floor.
		if ( lastAutoShiftDir > 0 && sinceAutoShift < AutoShiftHoldSeconds )
			return false;

		var lowerRatio = GearRatios[CurrentGear - 2];
		var currentRatio = GearRatios[CurrentGear - 1];
		if ( currentRatio <= 0.0001f || lowerRatio <= 0.0001f )
			return false;

		var rpmAfter = MathF.Max( GroundRPM, EngineRPM ) * ( lowerRatio / currentRatio );

		// Never into a gear that lands at the upshift point: the box would shift straight back up and hunt.
		if ( rpmAfter > UpshiftRPM * 0.88f )
			return false;

		if ( GroundRPM > AutoDownshiftPoint( CurrentGear ) )
			return false;

		if ( !RequestGear( CurrentGear - 1, true, driveSpeed ) )
			return false;

		lastAutoShiftDir = -1;
		sinceAutoShift = 0f;
		return true;
	}

	// The upshift check must use the SAME kickdown threshold the destination gear will read.
	float AutoDownshiftPoint( int gear )
	{
		var demand = MathX.Clamp( DriveInput, 0f, 1f );
		var requested = DownshiftRPM * MathX.Lerp( 1f, MathF.Max( 1f, KickdownScale ), demand );
		var ratioStep = GearRatios[gear - 1] / MathF.Max( 0.0001f, GearRatios[gear - 2] );
		return MathF.Min( requested, UpshiftRPM * 0.85f * ratioStep );
	}

	/// <summary>
	/// Whether an upshift would survive being taken rather than being undone a moment later:
	///   1. Not just landed - a touchdown drags the wheels' revs through a wide swing.
	///   2. The next gear does not land at or under the downshift point (the twin of the downshift guard).
	///   3. Never straight back the other way (<see cref="AutoShiftHoldSeconds"/>).
	///   4. If the car is struggling, the next gear must not pull less. Judged together with the struggle:
	///      an upshift always costs pull, so testing that alone would refuse every shift.
	/// <paramref name="wheelsAreSpinning"/> skips 4 only: a wheel past its grip limit is not putting down either
	/// gear's pull, so comparing them refuses exactly the shift the governor exists to take.
	/// </summary>
	bool UpshiftWouldStick( bool wheelsAreSpinning )
	{
		if ( sinceLanded < LandingShiftDelay )
			return false;

		var currentRatio = GearRatios[CurrentGear - 1];
		var higherRatio = GearRatios[CurrentGear];

		if ( currentRatio <= 0.0001f || higherRatio <= 0.0001f )
			return true;

		var rpmAfter = GroundRPM * ( higherRatio / currentRatio );

		// Wheel flare cannot justify a gear the ROAD speed would immediately ask to leave.
		if ( rpmAfter <= AutoDownshiftPoint( CurrentGear + 1 ) * 1.06f )
			return false;

		if ( lastAutoShiftDir < 0 && sinceAutoShift < AutoShiftHoldSeconds )
			return false;

		if ( wheelsAreSpinning || smoothedForwardAccel >= UpshiftMinAccel || GroundRPM >= RedlineRPM * 0.96f )
			return true;

		var pullNow = CrankTorqueAt( GroundRPM ) * currentRatio;
		if ( pullNow <= 0.0001f )
			return true;

		return CrankTorqueAt( rpmAfter ) * higherRatio >= pullNow;
	}

	/// <summary>The forward gear that puts the engine nearest the middle of its band at this road speed.</summary>
	int BestGearForSpeed( float speed )
	{
		if ( DrivenWheelRadius() <= 0.01f || GearRatios.Length == 0 )
			return 1;

		var mid = ( UpshiftRPM + DownshiftRPM ) * 0.5f;
		var best = 1;
		var bestError = float.MaxValue;

		for ( var g = 1; g <= GearRatios.Length; g++ )
		{
			var rpm = RpmAtRoadSpeed( g, speed );
			if ( rpm > RedlineRPM )
				continue;

			var error = MathF.Abs( rpm - mid );
			if ( error < bestError )
			{
				bestError = error;
				best = g;
			}
		}

		return best;
	}

	/// <summary>
	/// Dedicated racing automatic gearbox for AI cars: responsive dynamic upshifts, emergency redline protection,
	/// repeatable wheelspin overrev upshifts (clearing residual clutch slip), and guarded downshifts.
	/// Leaves player manual and automatic paths completely untouched.
	/// </summary>
	void UpdateAiGearbox( float driveSpeed )
	{
		if ( GearRatios.Length == 0 )
			return;

		var rollingBackward = driveSpeed < -ReverseStillWheelSpeed;
		var wheelsStill = MathF.Abs( driveSpeed ) <= ReverseStillWheelSpeed;
		var stoppedOrReversing = rollingBackward || wheelsStill;

		if ( CurrentGear < 0 )
		{
			if ( DriveInput > 0.01f )
				RequestGear( driveSpeed > 50f ? BestGearForSpeed( driveSpeed ) : 1, false, driveSpeed );
			aiSpinOverrevTimer = 0f;
			return;
		}

		if ( CurrentGear == 0 )
		{
			if ( DriveInput > 0.01f )
				RequestGear( driveSpeed > 50f ? BestGearForSpeed( driveSpeed ) : 1, false, driveSpeed );
			else if ( DriveInput < -0.01f && stoppedOrReversing )
				RequestGear( -1, false, driveSpeed );
			aiSpinOverrevTimer = 0f;
			return;
		}

		if ( DriveInput < -0.01f && stoppedOrReversing )
		{
			RequestGear( -1, true, driveSpeed );
			aiSpinOverrevTimer = 0f;
			return;
		}

		aiDownshiftLockTimer = MathF.Max( 0f, aiDownshiftLockTimer - Time.Delta );

		if ( ShiftTimer > 0f || !IsGrounded )
		{
			aiSpinOverrevTimer = 0f;
			return;
		}

		if ( sinceLanded < 0.08f )
			return;

		if ( DriveInput > 0.05f && ( EngineRPM >= RedlineRPM * 0.94f || wheelDrivenRPM >= UpshiftRPM || IsRevLimiting ) )
			aiSpinOverrevTimer += Time.Delta;
		else
			aiSpinOverrevTimer = MathF.Max( 0f, aiSpinOverrevTimer - Time.Delta * 3f );

		if ( CurrentGear < GearRatios.Length )
		{
			float wotUpshift = MathF.Min( UpshiftRPM, RedlineRPM * 0.93f );
			float cruiseUpshift = MathF.Max( DownshiftRPM * 1.45f, RedlineRPM * 0.72f );
			float throttle = MathX.Clamp( DriveInput, 0f, 1f );
			float dynamicUpshift = MathX.Lerp( cruiseUpshift, wotUpshift, MathX.Clamp( throttle / 0.70f, 0f, 1f ) );
			float currentRatio = GearRatios[CurrentGear - 1];
			float higherRatio = GearRatios[CurrentGear];
			float rpmAfterUp = GroundRPM * ( higherRatio / MathF.Max( 0.0001f, currentRatio ) );

			bool normalUp = m_clutchSlip <= 0f
				&& sinceAutoShift >= 0.22f
				&& DriveInput > 0.01f
				&& GroundRPM >= dynamicUpshift
				&& rpmAfterUp >= DownshiftRPM * 0.85f;
			bool emergencyUp = sinceAutoShift >= 0.12f
				&& GroundRPM >= RedlineRPM * 0.93f;
			bool spinOverrevUp = sinceAutoShift >= 0.22f
				&& aiSpinOverrevTimer >= 0.30f
				&& DriveInput > 0.05f
				&& rpmAfterUp >= IdleRPM * 1.35f;

			if ( ( normalUp || emergencyUp || spinOverrevUp ) && RequestGear( CurrentGear + 1, true, driveSpeed ) )
			{
				if ( spinOverrevUp )
					m_clutchSlip = 0f;
				lastAutoShiftDir = 1;
				sinceAutoShift = 0f;
				aiSpinOverrevTimer = 0f;
				aiDownshiftLockTimer = spinOverrevUp ? 0.75f : 0.38f;
				return;
			}
		}

		if ( CurrentGear > 1 )
		{
			if ( aiDownshiftLockTimer > 0f || sinceAutoShift < 0.25f || spinOverrev || DrivenWheelsSpinning() || IsRevLimiting || EngineRPM >= RedlineRPM * 0.82f )
				return;

			float lowerRatio = GearRatios[CurrentGear - 2];
			float currentRatio = GearRatios[CurrentGear - 1];
			float rpmAfterDown = MathF.Max( GroundRPM, EngineRPM ) * ( lowerRatio / MathF.Max( 0.0001f, currentRatio ) );

			if ( rpmAfterDown > MathF.Min( UpshiftRPM, RedlineRPM * 0.93f ) * 0.78f )
				return;

			float downPoint = MathF.Min(
				DownshiftRPM * MathX.Lerp( 0.90f, 1.18f, MathX.Clamp( DriveInput, 0f, 1f ) ),
				UpshiftRPM * 0.74f * ( currentRatio / MathF.Max( 0.0001f, lowerRatio ) ) );

			if ( GroundRPM <= downPoint && RequestGear( CurrentGear - 1, true, driveSpeed ) )
			{
				lastAutoShiftDir = -1;
				sinceAutoShift = 0f;
				aiSpinOverrevTimer = 0f;
			}
		}
	}

	/// <summary>Immediately engages the forward gear matching <paramref name="speedUnits"/> (used when spawning rolling AI cars).</summary>
	public void EngageBestGearForSpeed( float speedUnits )
	{
		var target = speedUnits > 50f ? BestGearForSpeed( speedUnits ) : 1;
		SetGear( target, interrupt: false );
		lastAutoShiftDir = 0;
		sinceAutoShift = AutoShiftHoldSeconds;
		aiSpinOverrevTimer = 0f;
		aiDownshiftLockTimer = 0.25f;
	}

	/// <summary>
	/// Crank torque the engine would make at a given RPM - the same natural-plus-boost sum the drivetrain uses,
	/// evaluated for a gear the car is not in yet.
	///
	/// PUBLIC so the tuning screen's dyno graph can plot the curve the physics actually runs on, instead of a
	/// second copy that silently stops matching the day anyone touches the boost model.
	/// </summary>
	internal float BoostTorqueAt( float rpm )
	{
		var f = MathX.Clamp( ( rpm - IdleRPM ) / MathF.Max( 1f, RedlineRPM - IdleRPM ), 0f, 1f );
		return ( TurboBoostCurve.Length > 0 ? TurboBoostCurve.Evaluate( f ) : 1f ) * TurboPeakBoost * SampleShape( turboShape, f );
	}

	public float CrankTorqueAt( float rpm )
	{
		var f = MathX.Clamp( ( rpm - IdleRPM ) / MathF.Max( 1f, RedlineRPM - IdleRPM ), 0f, 1f );
		return TorqueCurve.Evaluate( f ) * PeakTorque * SampleShape( ecuShape, f )
			+ ( TurboBoostCurve.Length > 0 ? TurboBoostCurve.Evaluate( f ) : 1f ) * TurboPeakBoost * SampleShape( turboShape, f );
	}

	// =========================================================================================================
	// Signals the shift map reads
	// =========================================================================================================

	/// <summary>
	/// Measured, not modelled: forward acceleration (smoothed hard - raw frame-to-frame delta on live suspension
	/// is noise), progress over a half-second window, and the time since touchdown. Run after the shift
	/// decision, as it always was, so the decision reads the previous step.
	/// </summary>
	void UpdateGearboxTelemetry()
	{
		var forwardNow = ForwardSpeed;
		if ( Time.Delta > 0.0001f )
			smoothedForwardAccel = MathX.Lerp( smoothedForwardAccel, ( forwardNow - lastForwardSpeed ) / Time.Delta, 0.08f );
		lastForwardSpeed = forwardNow;

		// PROGRESS OVER A WINDOW: instantaneous acceleration reads zero the instant a launch begins, which made
		// the governor take 2nd gear 0.5 s into every start.
		progressWindowTimer += Time.Delta;

		if ( progressWindowTimer >= 0.5f )
		{
			var window = progressWindowTimer;
			makingProgress = forwardNow - progressSpeedRef > UpshiftMinAccel * window;
			progressSpeedRef = forwardNow;
			progressWindowTimer = 0f;
			progressSampled = true;
			progresslessTimer = makingProgress ? 0f : progresslessTimer + window;
		}

		if ( IsGrounded && !wasGrounded )
			sinceLanded = 0f;
		wasGrounded = IsGrounded;
	}

	/// <summary>
	/// After the revs are solved: what the CRANK would read with the driven wheels gripping
	/// (<see cref="GroundRPM"/>), what the driven WHEELS actually turn at - slip and runaway included, so
	/// not a crank figure - and the longitudinal slip between them. The arithmetic is
	/// <see cref="CarDrivetrainSolver.SolveRoadSignals"/>; this adapter is the only place those four
	/// fields are written. Returns the slip ratio for traction control.
	/// </summary>
	float UpdateRoadSignals( float gearRatio, float shaftRPM )
	{
		var signals = CarDrivetrainSolver.SolveRoadSignals(
			new CarDrivetrainSolver.RoadSignalsParams
			{
				IdleRpm = IdleRPM,
				RedlineRpm = RedlineRPM,
				FinalDriveRatio = FinalDriveRatio,
				WheelRadius = DrivenWheelRadius(),
				UpshiftRpm = UpshiftRPM,
				ForwardSpeed = ForwardSpeed,
				WheelspinShiftBlock = WheelspinShiftBlock,
				SmoothedForwardAccel = smoothedForwardAccel,
				UpshiftMinAccel = UpshiftMinAccel,
			},
			new CarDrivetrainSolver.RoadSignalsInput { GearRatio = gearRatio, ShaftRpm = shaftRPM } );

		GroundRPM = signals.GroundRpm;
		wheelDrivenRPM = signals.WheelDrivenRpm;
		spinOverrev = signals.SpinOverrev;
		IsWheelSpinning = signals.IsWheelSpinning;

		return signals.SlipRatio;
	}

	// =========================================================================================================
	// Clutch
	// =========================================================================================================

	void SetClutch( ClutchState state, float engagement )
	{
		ClutchState = state;
		ClutchEngagement = engagement;
	}

	/// <summary>
	/// What the crank does this step - the rules are documented on
	/// <see cref="CarDrivetrainSolver.SolveClutchRpm"/>. This adapter writes the PRE-LIMITER clutch result:
	/// the clutch state and the crank revs before the rev limiter's ignition cut. The geared step then
	/// overwrites <see cref="EngineRPM"/> with its post-limiter value, so this is not the only write to
	/// that field even within one tick.
	/// </summary>
	void SolveClutchRPM( float shaftRPM, float wheelRPM )
	{
		var clutch = CarDrivetrainSolver.SolveClutchRpm(
			new CarDrivetrainSolver.ClutchParams
			{
				IdleRpm = IdleRPM,
				RedlineRpm = RedlineRPM,
				NeutralRevRate = NeutralRevRate,
				FlywheelInertia = FlywheelInertia,
				ClutchSlipRevRate = ClutchSlipRevRate,
				BiteRpm = ClutchBiteRPM,
				LaunchRpm = LaunchClutchRPM,
				ReengageTime = ClutchReengageTime,
				ShiftResidualTorque = ShiftResidualTorque,
				DeltaTime = Time.Delta,
			},
			new CarDrivetrainSolver.ClutchInput
			{
				EngineRpm = EngineRPM,
				ClutchSlip = m_clutchSlip,
				ShiftTimer = ShiftTimer,
				// Resolved here so the closing curve exists once, in ShiftTorqueFactor.
				ShiftTorque = ShiftTimer > 0f ? ShiftTorqueFactor( ShiftTimer, ShiftDuration ) : 1f,
				ShiftClutchSlip = shiftClutchSlip,
				GroundRpm = GroundRPM,
				Gear = CurrentGear,
				DriveInput = DriveInput,
				ShaftRpm = shaftRPM,
				WheelRpm = wheelRPM,
				Burnout = m_burnout,
				RevLimiterCutting = revLimiterCutting,
				ManualTransmission = EffectiveManualTransmission,
				ThrottlePedal = ThrottlePedal,
			} );

		EngineRPM = clutch.EngineRpm;
		ClutchState = clutch.State;
		ClutchEngagement = clutch.Engagement;
		m_clutchSlip = clutch.ClutchSlip;
		shiftClutchSlip = clutch.ShiftClutchSlip;
	}
}
