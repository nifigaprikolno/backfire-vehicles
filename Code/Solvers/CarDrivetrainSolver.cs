using System;
using Sandbox;

/// <summary>
/// Pure drivetrain calculations. Curves and engine braking use the clutch RPM before the limiter;
/// the RPM returned to the car is the post-limiter value.
/// </summary>
internal static class CarDrivetrainSolver
{
	/// <summary>RPM a free-revving engine sheds per second while the limiter is cutting.</summary>
	const float LimiterDropRate = 3200f;

	/// <summary>
	/// Longest one cut may last, whatever the hysteresis or the pin says - the audible stutter rate. It is a
	/// RELEASE cap: it is only consulted once <see cref="RevLimiterParams.MinCutTime"/> has elapsed, never
	/// before, so a cut always lasts at least that long.
	/// </summary>
	const float MaxCutSeconds = 0.062f;

	// =================================================================================================
	// Launch
	// =================================================================================================

	/// <summary>What <see cref="SolveLaunchJudge"/> decided: the score, and the boost it armed (if any).</summary>
	internal readonly struct LaunchJudgeOutput
	{
		/// <summary>0..1 score of the launch revs against the perfect window. Written even on a miss.</summary>
		public float Quality { get; init; }
		/// <summary>Only an armed launch may take <see cref="BoostDuration"/>; the caller seeds the timer from it.</summary>
		public bool Armed { get; init; }
		/// <summary>Length of the armed boost, in seconds. The boost's run timer starts at this same value.</summary>
		public float BoostDuration { get; init; }
	}

	/// <summary>
	/// Scores the launch against the rev window and arms the boost. A miss scores zero and arms nothing, so
	/// bouncing off the limiter on the line is not merely unrewarded - it costs the bonus outright.
	/// </summary>
	internal static LaunchJudgeOutput SolveLaunchJudge( float engineRpm, float redlineRpm,
		float perfectLaunchCentre, float perfectLaunchWidth, float perfectLaunchSeconds )
	{
		var centre = redlineRpm * perfectLaunchCentre;
		var width = MathF.Max( 1f, redlineRpm * perfectLaunchWidth );

		var quality = MathX.Clamp( 1f - MathF.Abs( engineRpm - centre ) / width, 0f, 1f );

		if ( quality <= 0f )
			return new LaunchJudgeOutput { Quality = quality };

		var duration = perfectLaunchSeconds * quality;

		return new LaunchJudgeOutput { Quality = quality, Armed = true, BoostDuration = duration };
	}

	/// <summary>Advance the active launch timer by one geared tick and return its fading torque multiplier.</summary>
	static float StepLaunchBoost( ref float timer, float duration, float quality, float bonus, float deltaTime )
	{
		if ( timer <= 0f || duration <= 0.01f )
			return 1f;

		timer = MathF.Max( 0f, timer - deltaTime );

		return 1f + bonus * quality * ( timer / duration );
	}

	// =================================================================================================
	// Rev limiter
	// =================================================================================================

	/// <summary>Tuning the limiter needs; shared by the staged, neutral and geared branches.</summary>
	internal readonly struct RevLimiterParams
	{
		public float IdleRpm { get; init; }
		public float RedlineRpm { get; init; }
		/// <summary>How far below the redline the revs must fall before a cut releases.</summary>
		public float HysteresisRpm { get; init; }
		/// <summary>
		/// Shortest cut, so the interruption is audible instead of a single skipped spark. Every release
		/// condition - hysteresis, road-speed pin, <see cref="MaxCutSeconds"/>, lifted pedal - is checked only
		/// once it has elapsed.
		/// </summary>
		public float MinCutTime { get; init; }
	}

	/// <summary>The limiter's own state plus what it is asked to do this step.</summary>
	readonly struct RevLimiterInput
	{
		public float EngineRpm { get; init; }
		public bool Cutting { get; init; }
		public float Timer { get; init; }
		public float CutStartRpm { get; init; }
		/// <summary>
		/// Road-speed revs (<see cref="RoadSignalsOutput.GroundRpm"/>). The geared path pins a cut against
		/// them; the free-rev paths pass 0, since their revs are the engine's own.
		/// </summary>
		public float GroundRpm { get; init; }
		/// <summary>Throttle demand that opens a cut (above 0.1); a released pedal always releases one.</summary>
		public float Throttle { get; init; }
		/// <summary>True with the clutch open: the revs are the engine's own, so a cut may pull them down.</summary>
		public bool FreeRevving { get; init; }
		public float DeltaTime { get; init; }
	}

	/// <summary>The limiter's state after the step, plus the revs the engine should read.</summary>
	readonly struct RevLimiterOutput
	{
		public float EngineRpm { get; init; }
		public bool Cutting { get; init; }
		public float Timer { get; init; }
		public float CutStartRpm { get; init; }
	}

	/// <summary>
	/// One cut/release decision, identical for all three branches. The timer measures the current phase; a
	/// free-revving cut also drags the revs down at <see cref="LimiterDropRate"/>. Coming OUT of a cut is
	/// gated behind <see cref="RevLimiterParams.MinCutTime"/>: only after that minimum has elapsed can the
	/// hysteresis, the road-speed pin, the <see cref="MaxCutSeconds"/> cap or a lifted pedal end it. What
	/// the result means is the caller's business - the geared path reports the cut as an ignition cut,
	/// while the free-rev paths derive their audio load from the PEDAL (<c>throttle * 0.6f</c>), not from
	/// the cut.
	/// </summary>
	static RevLimiterOutput SolveRevLimiter( in RevLimiterParams p, in RevLimiterInput input )
	{
		var dt = input.DeltaTime;
		var rpm = input.EngineRpm;
		var cutting = input.Cutting;
		var timer = input.Timer;
		var cutStartRpm = input.CutStartRpm;

		var pinned = !input.FreeRevving && input.GroundRpm >= p.RedlineRpm - 15f;

		if ( cutting )
		{
			timer += dt;

			if ( input.FreeRevving )
				rpm = MathF.Max( p.IdleRpm, cutStartRpm - LimiterDropRate * timer );

			if ( timer >= p.MinCutTime
				&& ( rpm <= p.RedlineRpm - p.HysteresisRpm
					|| ( pinned && timer >= 0.045f )
					|| timer >= MaxCutSeconds
					|| input.Throttle <= 0.1f ) )
			{
				cutting = false;
				timer = 0f;
			}
		}
		else
		{
			timer += dt;

			if ( input.Throttle > 0.1f && ( rpm >= p.RedlineRpm || ( !input.FreeRevving && input.GroundRpm >= p.RedlineRpm ) )
				&& ( !pinned || timer >= 0.040f ) )
			{
				cutting = true;
				timer = 0f;
				cutStartRpm = MathF.Min( rpm, p.RedlineRpm );
				rpm = cutStartRpm;
			}
		}

		rpm = MathX.Clamp( rpm, p.IdleRpm, p.RedlineRpm + 20f );

		return new RevLimiterOutput { EngineRpm = rpm, Cutting = cutting, Timer = timer, CutStartRpm = cutStartRpm };
	}

	// =================================================================================================
	// Free-revving engine (staged on the grid, or in neutral)
	// =================================================================================================

	/// <summary>
	/// Tuning of an engine that is not connected to the wheels. The RPM band is not repeated here - both
	/// free-rev branches read <see cref="RevLimiterParams.IdleRpm"/> and <see cref="RevLimiterParams.RedlineRpm"/>.
	/// </summary>
	internal readonly struct FreeRevParams
	{
		/// <summary>Revs/second at the flywheel's nominal inertia; each branch's inertia scale divides it.</summary>
		public float NeutralRevRate { get; init; }
		/// <summary>Raw tuning value, floored at 0.05 where it is used as a divisor.</summary>
		public float FlywheelInertia { get; init; }
	}

	/// <summary>What a free-revving step leaves behind: the crank, the limiter state and the audio load.</summary>
	internal readonly struct FreeRevOutput
	{
		public float EngineRpm { get; init; }
		public bool Cutting { get; init; }
		public float Timer { get; init; }
		public float CutStartRpm { get; init; }
		/// <summary>Load for AUDIO: how much fuel is being burnt, not how much torque comes out.</summary>
		public float EngineLoad { get; init; }
	}

	/// <summary>
	/// STAGED ON THE GRID: revs follow the throttle, nothing reaches the wheels. Proportional rather than a
	/// blip to redline, so the driver can hold a chosen launch RPM instead of only bouncing off the limiter.
	/// </summary>
	internal static FreeRevOutput SolveStagedEngine( in FreeRevParams p, in RevLimiterParams lim, float currentRpm,
		float stagedThrottle, bool cutting, float limTimer, float cutStartRpm, float dt )
	{
		var throttle = MathX.Clamp( stagedThrottle, 0f, 1f );
		var staged = MathX.Lerp( lim.IdleRpm, lim.RedlineRpm + 80f, throttle );

		var rpm = currentRpm;
		if ( !cutting )
			rpm = MathX.Approach( rpm, staged, p.NeutralRevRate * dt );

		var limiter = SolveRevLimiter( lim, new RevLimiterInput
		{
			EngineRpm = rpm, Cutting = cutting, Timer = limTimer, CutStartRpm = cutStartRpm,
			GroundRpm = 0f, Throttle = throttle, FreeRevving = true, DeltaTime = dt,
		} );

		return FreeRevFrom( limiter, throttle );
	}

	/// <summary>Decay time constant of a lifted pedal, as a share of the idle..redline span spent at NeutralRevRate.</summary>
	const float NeutralCoastShare = 0.35f;

	/// <summary>How far the crank may sit from the wheel revs with the clutch closed before it has to slip down.</summary>
	const float ClutchSettleBand = 60f;

	/// <summary>
	/// NEUTRAL: the engine is decoupled. RPM blips proportionally toward redline on THROTTLE and bounces crisply
	/// on the limiter at WOT; coasts back to idle on an exponential settle.
	///
	/// The pedal is the THROTTLE, never the signed drive axis: the brake used to arrive here as a full-scale
	/// negative pedal, so every brake press revved the engine to the limiter with the clutch open.
	/// The fall is set by pumping loss, not by the flywheel - dividing it by the inertia left a heavy flywheel
	/// (FlywheelInertia 1.0) bleeding 300 rpm/s, i.e. a needle that hangs ~700 rpm high and looks frozen.
	/// </summary>
	internal static FreeRevOutput SolveNeutralEngine( in FreeRevParams p, in RevLimiterParams lim, float currentRpm,
		float throttlePedal, bool cutting, float limTimer, float cutStartRpm, float dt )
	{
		var pedal = MathX.Clamp( throttlePedal, 0f, 1f );

		var rpm = currentRpm;

		if ( pedal > 0.01f )
		{
			if ( !cutting )
			{
				var targetRpm = MathX.Lerp( lim.IdleRpm, lim.RedlineRpm + 40f, pedal );
				var revRate = p.NeutralRevRate / MathF.Max( 0.05f, p.FlywheelInertia * 2.45f );
				rpm = MathX.Approach( rpm, targetRpm, revRate * dt );
			}
		}
		else
		{
			// Lifted: bleed toward idle with a time constant that does not depend on the flywheel.
			var tau = MathF.Max( 0.05f,
				( lim.RedlineRpm - lim.IdleRpm ) / MathF.Max( 1f, p.NeutralRevRate ) * NeutralCoastShare );
			rpm = lim.IdleRpm + ( rpm - lim.IdleRpm ) * MathF.Exp( -dt / tau );
		}

		var limiter = SolveRevLimiter( lim, new RevLimiterInput
		{
			EngineRpm = rpm, Cutting = cutting, Timer = limTimer, CutStartRpm = cutStartRpm,
			GroundRpm = 0f, Throttle = pedal, FreeRevving = true, DeltaTime = dt,
		} );

		return FreeRevFrom( limiter, pedal );
	}

	/// <summary>
	/// A free-revving branch reports the cut ONCE, as <see cref="FreeRevOutput.Cutting"/>; the audio flags
	/// downstream are copies of it. The ORIGINAL also wrote the load here -
	/// <c>if ( freeRevving ) EngineLoad = MathX.Clamp( throttle * 0.6f, 0f, 1f )</c> at the tail of the
	/// shipped <c>UpdateRevLimiter</c> - so the staged and neutral branches do touch <c>EngineLoad</c> after
	/// all, and it follows the PEDAL rather than the cut. This slice keeps doing it to stay bit-identical.
	/// </summary>
	static FreeRevOutput FreeRevFrom( in RevLimiterOutput limiter, float throttle )
	{
		return new FreeRevOutput
		{
			EngineRpm = limiter.EngineRpm,
			Cutting = limiter.Cutting,
			Timer = limiter.Timer,
			CutStartRpm = limiter.CutStartRpm,
			EngineLoad = MathX.Clamp( throttle * 0.6f, 0f, 1f ),
		};
	}

	// =================================================================================================
	// Clutch
	// =================================================================================================

	/// <summary>Clutch tuning and the step's delta time.</summary>
	internal readonly struct ClutchParams
	{
		public float IdleRpm { get; init; }
		public float RedlineRpm { get; init; }
		public float NeutralRevRate { get; init; }
		public float FlywheelInertia { get; init; }
		/// <summary>Rate a line-locked engine climbs to the redline at.</summary>
		public float ClutchSlipRevRate { get; init; }
		public float BiteRpm { get; init; }
		public float LaunchRpm { get; init; }
		/// <summary>Seconds the revs take to settle onto the wheels after a burnout, shift or launch slip.</summary>
		public float ReengageTime { get; init; }
		/// <summary>Torque that still reaches the wheels with the clutch fully open mid-shift.</summary>
		public float ShiftResidualTorque { get; init; }
		public float DeltaTime { get; init; }
	}

	/// <summary>Everything the clutch reads off the car this step - state it carries plus the inputs it is fed.</summary>
	internal readonly struct ClutchInput
	{
		public float EngineRpm { get; init; }
		/// <summary>Slip carried into the last step as a 0..1 share of engagement - a fraction, not an RPM. 1 right after a burnout, then decays to 0 as the plates close.</summary>
		public float ClutchSlip { get; init; }
		/// <summary>Seconds left of the gear change, 0 when none is running.</summary>
		public float ShiftTimer { get; init; }
		/// <summary>Closing factor of the running change, resolved by <c>Car.ShiftTorqueFactor</c> so the curve exists once.</summary>
		public float ShiftTorque { get; init; }
		/// <summary>Post-shift slip - the second, independent settle after a change.</summary>
		public float ShiftClutchSlip { get; init; }
		/// <summary>Road-speed revs, still the PREVIOUS step's sample: the clutch is solved before the signals update.</summary>
		public float GroundRpm { get; init; }
		public int Gear { get; init; }
		/// <summary>Signed throttle axis - backing up is a negative pedal.</summary>
		public float DriveInput { get; init; }
		public float ShaftRpm { get; init; }
		/// <summary>Driven-wheel revs, clamped to idle..redline+120 by the caller.</summary>
		public float WheelRpm { get; init; }
		public bool Burnout { get; init; }
		/// <summary>This step's pre-limit cut flag; the burnout climb holds while it is set.</summary>
		public bool RevLimiterCutting { get; init; }
		public bool ManualTransmission { get; init; }
		public float ThrottlePedal { get; init; }
	}

	/// <summary>What the crank does, and the clutch state that explains it.</summary>
	internal readonly struct ClutchOutput
	{
		public float EngineRpm { get; init; }
		public ClutchState State { get; init; }
		public float Engagement { get; init; }
		public float ClutchSlip { get; init; }
		public float ShiftClutchSlip { get; init; }
	}

	/// <summary>
	/// What the crank does this step, from the first rule that applies:
	///   burnout    - slips against the line-locked car and climbs to the redline;
	///   re-settle  - after a burnout the revs fall back to the wheels over the re-engage time;
	///   gear change - the clutch is open, the engine matches the new ratio and then the clutch closes;
	///   post-shift - the second settle, once the change itself is over;
	///   launch     - near standstill in gear the clutch slips so the revs can climb to the bite point;
	///   otherwise  - locked, the crank follows the driven wheels.
	/// </summary>
	internal static ClutchOutput SolveClutchRpm( in ClutchParams p, in ClutchInput input )
	{
		var dt = p.DeltaTime;
		var rpm = input.EngineRpm;

		if ( input.Burnout )
		{
			if ( !input.RevLimiterCutting )
				rpm = MathX.Approach( rpm, p.RedlineRpm + 80f, p.ClutchSlipRevRate * dt );

			return Clutch( rpm, ClutchState.Slipping, 0.5f, 1f, input.ShiftClutchSlip );
		}

		if ( input.ClutchSlip > 0f )
		{
			// The clutch does not bite instantly, and neither should the needle: dropping straight to wheel
			// speed on release threw away every rev that was just built.
			var slip = MathF.Max( 0f, input.ClutchSlip - dt / MathF.Max( 0.01f, p.ReengageTime ) );
			rpm = MathX.Approach( rpm, input.WheelRpm, p.RedlineRpm * dt / MathF.Max( 0.01f, p.ReengageTime ) );

			return Clutch( rpm, ClutchState.Slipping, 1f - slip, slip, input.ShiftClutchSlip );
		}

		if ( input.ShiftTimer > 0f )
		{
			// With the clutch open the crank keeps its stored momentum. It coasts toward the new ratio's
			// revs when the pedal is released, then the synchronizing clutch transfers the rest.
			// POWER is the THROTTLE PEDAL in every gear. In an automatic's Reverse the drive axis carries the
			// brake as reverse throttle, and reading that here sped the settle up on the brake.
			var asksForPower = input.ThrottlePedal > 0.01f;
			var inertiaScale = asksForPower ? 5f : 20f;
			// Floored: the same inertia divisor that froze a heavy flywheel in neutral froze a shift settle.
			var settleRate = MathF.Max( p.NeutralRevRate / MathF.Max( 0.05f, p.FlywheelInertia * inertiaScale ),
				( p.RedlineRpm - p.IdleRpm ) * 0.35f );
			rpm = MathX.Approach( rpm, input.WheelRpm, settleRate * dt );

			var engagement = ( input.ShiftTorque - p.ShiftResidualTorque ) / ( 1f - p.ShiftResidualTorque );

			return Clutch( rpm, ClutchState.Shifting, engagement, input.ClutchSlip, input.ShiftClutchSlip );
		}

		if ( input.ShiftClutchSlip > 0f )
		{
			var slip = MathF.Max( 0f, input.ShiftClutchSlip - dt / MathF.Max( 0.01f, p.ReengageTime ) );
			rpm = MathX.Approach( rpm, input.WheelRpm, p.RedlineRpm * dt / MathF.Max( 0.01f, p.ReengageTime ) );

			return Clutch( rpm, ClutchState.Slipping, 1f - slip, input.ClutchSlip, slip );
		}

		// Launch: throttle with the driven wheels slower than the bite RPM - slip so the revs can climb
		// without stalling or deadlocking at idle. A launch clutch passes the full engine torque while it
		// slips, and the bite point rises with the pedal and falls as the car gets rolling.
		// The PEDAL, not the signed drive axis: a brake press is not throttle demand, in Reverse most of all -
		// |DriveInput| there is what revved the engine to LaunchClutchRPM (4000) on every brake application.
		var throttleFrac = MathX.Clamp( input.ThrottlePedal, 0f, 1f );
		var isLaunchGear = input.Gear == 1 || input.Gear < 0;
		// Only 1st gear and Reverse at low launch speed (GroundRpm < LaunchRpm) pull the bite point toward
		// LaunchRpm; gears 2+ stay locked down to a minimal near-idle anti-stall threshold (~1250 RPM).
		float biteRpm;
		if ( isLaunchGear && input.GroundRpm < p.LaunchRpm )
		{
			var hardLaunch = MathX.Clamp( ( throttleFrac - 0.5f ) * 2f, 0f, 1f );
			biteRpm = MathX.Lerp( p.BiteRpm, MathF.Max( p.BiteRpm, p.LaunchRpm ),
				hardLaunch * ( 1f - MathX.Clamp( ( input.GroundRpm - p.BiteRpm ) / MathF.Max( 1f, p.LaunchRpm - p.BiteRpm ), 0f, 1f ) ) );
		}
		else
		{
			biteRpm = MathF.Min( p.BiteRpm, p.IdleRpm + 350f );
		}
		var launchTarget = MathX.Lerp( p.IdleRpm, MathF.Min( biteRpm, p.RedlineRpm ), throttleFrac );

		if ( input.ShaftRpm < launchTarget && throttleFrac > 0.05f )
		{
			var revRate = ( p.NeutralRevRate * 0.8f ) / MathF.Max( 0.05f, p.FlywheelInertia * 5f );
			rpm = MathX.Approach( rpm, launchTarget, revRate * dt );

			return Clutch( rpm, ClutchState.Slipping, MathX.Clamp( input.ShaftRpm / MathF.Max( 1f, rpm ), 0f, 1f ),
				input.ClutchSlip, input.ShiftClutchSlip );
		}

		// CLOSED, BUT NEVER IN ONE STEP. A closed clutch whose crank sits above the revs the wheels give - the
		// instant a gear is taken from Neutral, or the pedal is lifted mid-launch - used to be overwritten onto
		// wheel speed, which is the needle snapping to idle. Slip for one re-engage time instead: the plates
		// still pass the crank's torque, so the momentum the driver built is not thrown away.
		if ( MathF.Abs( rpm - input.WheelRpm ) > ClutchSettleBand )
			return Clutch( MathX.Approach( rpm, input.WheelRpm, p.RedlineRpm * dt / MathF.Max( 0.01f, p.ReengageTime ) ),
				ClutchState.Slipping, 1f, input.ClutchSlip, input.ShiftClutchSlip );

		return Clutch( input.WheelRpm, ClutchState.Locked, 1f, input.ClutchSlip, input.ShiftClutchSlip );
	}

	static ClutchOutput Clutch( float rpm, ClutchState state, float engagement, float slip, float shiftSlip )
	{
		return new ClutchOutput
		{
			EngineRpm = rpm, State = state, Engagement = engagement, ClutchSlip = slip, ShiftClutchSlip = shiftSlip,
		};
	}

	// =================================================================================================
	// Road signals
	// =================================================================================================

	/// <summary>What the road signals need from the car and the gearbox tuning.</summary>
	internal readonly struct RoadSignalsParams
	{
		public float IdleRpm { get; init; }
		public float RedlineRpm { get; init; }
		public float FinalDriveRatio { get; init; }
		/// <summary>Effective driven radius - the caller resolves it across a mixed-size driven axle.</summary>
		public float WheelRadius { get; init; }
		public float UpshiftRpm { get; init; }
		/// <summary>Chassis forward speed; the spin is not in it, so a burnout cannot fake road speed.</summary>
		public float ForwardSpeed { get; init; }
		/// <summary>Slip ratio above which the shift is blocked while the car is not gaining speed.</summary>
		public float WheelspinShiftBlock { get; init; }
		public float SmoothedForwardAccel { get; init; }
		public float UpshiftMinAccel { get; init; }
	}

	/// <summary>The ratio the step is solved in, and the driven wheels' own revs.</summary>
	internal readonly struct RoadSignalsInput
	{
		public float GearRatio { get; init; }
		public float ShaftRpm { get; init; }
	}

	/// <summary>What the engine would read gripping, what it does read, and the slip between them.</summary>
	internal readonly struct RoadSignalsOutput
	{
		/// <summary>Revs the chassis speed maps to through the engaged ratio - the limiter pins against these.</summary>
		public float GroundRpm { get; init; }
		/// <summary>RPM the driven WHEELS actually turn at - slip and runaway included, so this is not the crank's revs.</summary>
		public float WheelDrivenRpm { get; init; }
		/// <summary>True while the wheels are past the shift point but the car is not.</summary>
		public bool SpinOverrev { get; init; }
		/// <summary>Longitudinal slip ratio for traction control; 0 below a crawl.</summary>
		public float SlipRatio { get; init; }
		/// <summary>True while the slip is enough to block a shift and the car is not gaining speed.</summary>
		public bool IsWheelSpinning { get; init; }
	}

	/// <summary>
	/// What the driven wheels do relative to the road. A RATIO, not a slip speed (sideways sliding also
	/// raises the wheel runaway), measured on the DRIVEN WHEELS' revs rather than the crank's: a slipping
	/// launch clutch holds the crank at its bite point while the road is still slow, which read as 50-90%
	/// wheelspin and had traction control strangle every start.
	/// </summary>
	internal static RoadSignalsOutput SolveRoadSignals( in RoadSignalsParams p, in RoadSignalsInput input )
	{
		var groundAngular = MathF.Abs( p.ForwardSpeed ) / MathF.Max( 1f, p.WheelRadius );
		var groundRpm = MathX.Clamp( groundAngular * ( 60f / ( MathF.PI * 2f ) ) * input.GearRatio * p.FinalDriveRatio,
			p.IdleRpm, p.RedlineRpm );

		var wheelDrivenRpm = MathF.Max( p.IdleRpm, input.ShaftRpm );
		var spinOverrev = wheelDrivenRpm >= p.UpshiftRpm && groundRpm < p.UpshiftRpm;

		var slipRatio = groundRpm > p.IdleRpm * 1.05f
			? wheelDrivenRpm / MathF.Max( 1f, groundRpm ) - 1f
			: 0f;

		return new RoadSignalsOutput
		{
			GroundRpm = groundRpm,
			WheelDrivenRpm = wheelDrivenRpm,
			SpinOverrev = spinOverrev,
			SlipRatio = slipRatio,
			IsWheelSpinning = slipRatio > p.WheelspinShiftBlock && p.SmoothedForwardAccel < p.UpshiftMinAccel,
		};
	}

	// =================================================================================================
	// Traction control
	// =================================================================================================

	/// <summary>
	/// Tuning of the traction control. A TARGET, NOT A BAN: the cut only starts once slip passes the target,
	/// so a launch still lights the tyres up and a corner exit still steps out - the system stops the state
	/// where all the power goes into heat and none into speed. MaxCut is the deepest cut the system may
	/// take: at its default it keeps a floor under the torque, and only at <c>MaxCut == 1</c> can the
	/// multiplier actually reach 0 (torque fully pulled, not merely trimmed). The step's delta time is an
	/// argument of the solve, not a field here.
	/// </summary>
	internal readonly struct TractionParams
	{
		public bool AssistsEnabled { get; init; }
		public DrivingAssistLevel AssistLevel { get; init; }
		/// <summary>The car's own target; an ECU tier writes it and takes over from the factory system.</summary>
		public float SlipTarget { get; init; }
		public float Response { get; init; }
		public float MaxCut { get; init; }
		public bool StockControl { get; init; }
		public float StockSlipTarget { get; init; }
		public float StockResponse { get; init; }
		public float StockMaxCut { get; init; }
	}

	readonly struct TractionInput
	{
		public float SlipRatio { get; init; }
		/// <summary>Throttle demand as it stands after the speed limiter - the gate, not the force.</summary>
		public float Throttle { get; init; }
		/// <summary>The throttle multiplier carried from the last step, 1 when nothing is being pulled.</summary>
		public float State { get; init; }
		public bool IsGrounded { get; init; }
		public int Gear { get; init; }
	}

	readonly struct TractionOutput
	{
		/// <summary>1 - state, i.e. how much torque the system is holding back.</summary>
		public float Cut { get; init; }
		/// <summary>The throttle multiplier the caller applies to its own throttle; 1 when nothing is pulled.</summary>
		public float State { get; init; }
	}

	/// <summary>
	/// The throttle multiplier that holds longitudinal slip near its target. ASYMMETRIC IN TIME: pulling
	/// torque is immediate (the slip is happening now); giving it back runs at the response rate. That is
	/// what separates a race controller from the factory one, which hangs on for the better part of a second
	/// after the wheels have gripped again.
	/// </summary>
	static TractionOutput SolveTractionThrottle( in TractionParams p, in TractionInput input, float deltaTime )
	{
		if ( !p.AssistsEnabled || p.AssistLevel == DrivingAssistLevel.Sim )
			return new TractionOutput { Cut = 0f, State = 1f };

		var fitted = p.SlipTarget > 0.001f;
		var stock = !fitted && p.StockControl;

		if ( !fitted && !stock )
			return new TractionOutput { Cut = 0f, State = 1f };

		var target = stock ? p.StockSlipTarget : p.SlipTarget;
		var response = MathF.Max( 0.5f, stock ? p.StockResponse : p.Response );
		var maxCut = MathX.Clamp( stock ? p.StockMaxCut : p.MaxCut, 0f, 1f );

		// Sport relaxes the slip target and halves the torque cut.
		if ( p.AssistLevel == DrivingAssistLevel.Sport )
		{
			target *= 1.5f;
			maxCut *= 0.5f;
		}

		// Off the throttle, in the air or rolling backwards there is nothing to control - release so the
		// system is never the reason a car will not pull away.
		if ( input.Throttle <= 0.01f || !input.IsGrounded || input.Gear < 0 )
		{
			var released = MathX.Approach( input.State, 1f, response * deltaTime );

			return new TractionOutput { Cut = 1f - released, State = released };
		}

		var state = input.State;
		var excess = input.SlipRatio - target;

		if ( excess > 0f )
		{
			// Proportional to how far past the target it is, and immediate: a slip is a fact, not a trend.
			// Normalised by the target so a tight system reacts to a small overshoot, a loose one ignores it.
			var demand = MathX.Clamp( excess / MathF.Max( 0.02f, target ), 0f, 1f );
			state = MathF.Min( state, 1f - demand * maxCut );
		}
		else
		{
			state = MathX.Approach( state, 1f, response * deltaTime );
		}

		state = MathX.Clamp( state, 1f - maxCut, 1f );

		return new TractionOutput { Cut = 1f - state, State = state };
	}

	// =================================================================================================
	// Geared powertrain
	// =================================================================================================

	/// <summary>Tuning of the geared torque path; the curves themselves are evaluated by the caller.</summary>
	internal readonly struct GearedPowertrainParams
	{
		public RevLimiterParams Limiter { get; init; }
		public TractionParams Traction { get; init; }
		public float PeakTorque { get; init; }
		public float FinalDriveRatio { get; init; }
		/// <summary>Gearbox-tier losses between crank and wheels.</summary>
		public float DrivetrainEfficiency { get; init; }
		/// <summary>Pumping-loss torque at the redline, scaled by <c>rpmFraction</c> at use.</summary>
		public float EngineBraking { get; init; }
		public float TurboPeakBoost { get; init; }
		public float TurboSpoolTime { get; init; }
		public float TurboBlowoffTime { get; init; }
		/// <summary>Stock ECU cap; at or above it the throttle stops making torque. 0 = derestricted.</summary>
		public float SpeedLimiter { get; init; }
		public float FlywheelInertia { get; init; }
		public float WheelRotationalInertia { get; init; }
		public float DriveTorqueSlew { get; init; }
		public bool EnableLegacyDriveTorqueSlew { get; init; }
		public float PerfectLaunchTorqueBonus { get; init; }
	}

	/// <summary>The step's state and the numbers the curves already produced from <c>rpmFraction</c>.</summary>
	internal readonly struct GearedPowertrainInput
	{
		/// <summary>Torque curve at <see cref="RpmFraction"/>: base curve times peak torque times the ECU shape.</summary>
		public float NaturalTorque { get; init; }
		/// <summary>Turbo curve at <see cref="RpmFraction"/>: curve times peak boost times the turbo shape.</summary>
		public float BoostCurveTorque { get; init; }
		/// <summary>(CrankRevs - idle) / (redline - idle), 0..1 - the single fraction both curves are read at.</summary>
		public float RpmFraction { get; init; }
		/// <summary>The clutch's answer, BEFORE the ignition cut. The only revs the curves see.</summary>
		public float CrankRpmPreLimit { get; init; }
		public float GroundRpm { get; init; }
		public float CurrentBoost { get; init; }
		public ClutchState ClutchState { get; init; }
		/// <summary>Share of crank torque that reaches the wheels: the shift curve times the open clutch.</summary>
		public float ClutchTransmit { get; init; }
		public float SlipRatio { get; init; }
		/// <summary>Average driven-wheel road speed, for the stock speed limiter.</summary>
		public float DriveSpeed { get; init; }
		/// <summary>Average driven-wheel angular speed; its SIGN is what engine braking opposes.</summary>
		public float WheelAngularSpeed { get; init; }
		public int WheelCount { get; init; }
		public float GearRatio { get; init; }
		public float DriveInput { get; init; }
		public int CurrentGear { get; init; }
		public float LaunchBoostTimer { get; init; }
		public float LaunchBoostDuration { get; init; }
		public float LaunchQuality { get; init; }
		public bool RevLimiterCutting { get; init; }
		public float RevLimiterTimer { get; init; }
		public float LimiterCutStartRpm { get; init; }
		/// <summary>The traction multiplier carried from the last step.</summary>
		public float TractionThrottleState { get; init; }
		/// <summary>The filtered drive torque carried from the last step (<c>m_driveTorque</c>).</summary>
		public float DriveTorqueFilterState { get; init; }
		public float DeltaTime { get; init; }
		public bool Burnout { get; init; }
		public bool ThrottlePressed { get; init; }
		public bool ManualTransmission { get; init; }
		public bool IsAiControlled { get; init; }
		public bool IsGrounded { get; init; }
	}

	/// <summary>Everything the geared path writes back, in one value.</summary>
	internal readonly struct GearedPowertrainOutput
	{
		public float CurrentBoost { get; init; }
		/// <summary>Post-limit crank revs - what the engine reads and the next step's clutch starts from.</summary>
		public float EngineRpm { get; init; }
		public bool RevLimiterCutting { get; init; }
		public float RevLimiterTimer { get; init; }
		public float LimiterCutStartRpm { get; init; }
		/// <summary>Seconds of launch boost left, after this step's debit(s).</summary>
		public float LaunchBoostTimer { get; init; }
		public float TractionThrottleState { get; init; }
		public float TractionCut { get; init; }
		public bool IsIgnitionCut { get; init; }
		/// <summary>Load for AUDIO: how much fuel is being burnt, not how much torque comes out.</summary>
		public float EngineLoad { get; init; }
		/// <summary>The filtered torque carried into the next step - BEFORE this step's ignition gate.</summary>
		public float DriveTorque { get; init; }
		/// <summary>Signed per-wheel drive torque handed to the tire model, ignition gate included.</summary>
		public float EngineTorquePerWheel { get; init; }
	}

	/// <summary>
	/// The whole geared tick, in the order the car does it: boost, rev limiter, crank torque, throttle and
	/// direction, speed limiter, traction control, audio load, wheel torque, engine braking, the inertia
	/// filter, then the ignition gate last - so the filter is fed smooth torque and only the force that
	/// actually reaches the tires is gated.
	/// </summary>
	internal static GearedPowertrainOutput SolveGearedPowertrain( in GearedPowertrainParams p, in GearedPowertrainInput input )
	{
		var dt = input.DeltaTime;
		var redline = p.Limiter.RedlineRpm;

		// A RELEASED PEDAL IS A RELEASED PEDAL, whatever the axis still reads: s&box eases the keyboard
		// axis, so letting go hands over a value gliding down rather than a zero, and a target chasing that
		// glide bleeds the boost away instead of dumping it.
		var pedal = MathX.Clamp( input.DriveInput, 0f, 1f );
		var throttleOpen = input.Burnout ? 1f
			: input.ThrottlePressed ? pedal
			: 0f;

		var targetBoost = input.BoostCurveTorque * throttleOpen;

		// Deflating is its own, faster rate: a turbo takes a moment to spin up and dumps in an instant.
		var spoolRate = p.TurboSpoolTime > 0.01f ? p.TurboPeakBoost / p.TurboSpoolTime : 100000f;
		var blowoffRate = p.TurboBlowoffTime > 0.01f ? p.TurboPeakBoost / p.TurboBlowoffTime : 100000f;

		var boost = MathX.Approach( input.CurrentBoost, targetBoost,
			( targetBoost < input.CurrentBoost ? blowoffRate : spoolRate ) * dt );

		var limiter = SolveRevLimiter( p.Limiter, new RevLimiterInput
		{
			EngineRpm = input.CrankRpmPreLimit,
			Cutting = input.RevLimiterCutting,
			Timer = input.RevLimiterTimer,
			CutStartRpm = input.LimiterCutStartRpm,
			GroundRpm = input.GroundRpm,
			Throttle = input.Burnout ? 1f : MathF.Abs( input.DriveInput ),
			FreeRevving = input.ClutchState != ClutchState.Locked,
			DeltaTime = dt,
		} );

		// Road speed above the redline cuts even when the wheels' own revs are still under it - the car is
		// out of gear, not out of revs.
		var overGeared = input.GroundRpm >= redline;
		var limiterCut = ( limiter.Cutting || overGeared ) ? 0f : 1f;

		// Smooth uncut torque; the ignition gate is applied only after the flywheel filter.

		var launchTimer = input.LaunchBoostTimer;
		var launchBoost = StepLaunchBoost( ref launchTimer, input.LaunchBoostDuration, input.LaunchQuality,
			p.PerfectLaunchTorqueBonus, dt );
		var crankTorque = ( input.NaturalTorque + boost ) * launchBoost;

		var clutchTransmit = input.ClutchTransmit;

		// Throttle only makes torque when it matches the engaged gear's direction - forward throttle in
		// Reverse (or vice versa) does nothing here; the wheel path treats it as braking. ONE EXCEPTION: in
		// manual Reverse a PLAYER's positive pedal is real throttle (second branch below), so the
		// wrong-direction rule never disarms a human backing up; only the AI is held to it.
		var throttle = 0f;
		var direction = 1f;

		// During a line lock the axis reads zero - gas and brake cancel - so the burnout flag stands in for
		// full throttle. The undriven wheels are doing the holding.
		if ( input.CurrentGear > 0 && ( input.DriveInput > 0.01f || input.Burnout ) )
		{
			throttle = input.Burnout ? 1f : input.DriveInput;
			direction = 1f;
		}
		else if ( input.CurrentGear < 0 && input.ManualTransmission && !input.IsAiControlled && input.DriveInput > 0.01f )
		{
			throttle = input.DriveInput;
			direction = -1f;
		}
		else if ( input.CurrentGear < 0 && input.DriveInput < -0.01f && input.DriveSpeed <= Car.ReverseStillWheelSpeed )
		{
			// THE BRAKE IS REVERSE THROTTLE ONLY FROM A STANDSTILL OR ALREADY ROLLING BACKWARD. It is this box's only
			// reverse control, but while the wheels still turn FORWARD it has to be a brake - otherwise a car that
			// rolled forward in Reverse was accelerated backwards by the very pedal that should stop it. DriveSpeed
			// is the driven wheels' own signed tread speed, so its SIGN is the direction of rotation.
			throttle = -input.DriveInput;
			direction = -1f;
		}

		// Factory speed limiter: deliberately a hard cut, like the real thing - throttle simply stops making
		// torque, so the car plateaus there and coasts.
		var speedLimited = p.SpeedLimiter > 0f && MathF.Abs( input.DriveSpeed ) >= p.SpeedLimiter;
		if ( speedLimited )
			throttle = 0f;

		// TRACTION CONTROL, applied to the throttle rather than to the wheel force, because that is where a
		// real system acts and because it has to be visible in the revs.
		var traction = SolveTractionThrottle( p.Traction, new TractionInput
		{
			SlipRatio = input.SlipRatio,
			Throttle = throttle,
			State = input.TractionThrottleState,
			IsGrounded = input.IsGrounded,
			Gear = input.CurrentGear,
		}, dt );

		throttle *= traction.State;

		// ---- audio telemetry (read-only; nothing below reads it back) ----
		// The rev-limiter flag is reported by the limiter state itself; only the ignition cut is derived.
		var isIgnitionCut = limiter.Cutting || speedLimited;

		// Load for AUDIO is how much fuel is being burnt, not how much torque comes out: what decides the
		// fuel is the throttle plate, which is why an ignition cut leaves the charge coming and stays loud.


		var gearedLoad = p.PeakTorque > 1f ? crankTorque * clutchTransmit * throttle / p.PeakTorque : 0f;
		// The neutral term of the original expression was dead on this path - the geared branch is never in
		// neutral - so it is folded to zero. MathF.Max is kept so the arithmetic stays bit-identical.
		var engineLoad = MathX.Clamp( MathF.Max( gearedLoad, 0f ), 0f, 2f );

		var wheelTorque = crankTorque * input.GearRatio * p.FinalDriveRatio * clutchTransmit * throttle * p.DrivetrainEfficiency;
		var torquePerWheel = direction * wheelTorque / input.WheelCount;

		// ENGINE BRAKING - off throttle in gear, mechanical friction + pumping losses drag the driven wheels.
		// Non-zero base pumping loss plus a rising high-RPM compression curve gives real rally downshift bite,
		// while the low-speed ramp keeps near-standstill smooth with no sign flip.
		var absWheelAng = MathF.Abs( input.WheelAngularSpeed );
		if ( throttle <= 0f && absWheelAng > 0.5f )
		{
			var lowSpeedFade = MathX.Clamp( ( absWheelAng - 0.5f ) / 1.5f, 0f, 1f );
			var rpmFrac = MathX.Clamp( input.RpmFraction, 0f, 1f );
			var revDrag = 0.20f + 0.80f * rpmFrac + 0.45f * rpmFrac * rpmFrac;
			var brakeTorque = p.EngineBraking * revDrag * lowSpeedFade * input.GearRatio * p.FinalDriveRatio * clutchTransmit;
			torquePerWheel = -MathF.Sign( input.WheelAngularSpeed ) * brakeTorque / input.WheelCount;
		}

		// A TORQUE SIGN FLIP IN ONE STEP is the artefact: lift off and it is engine braking, blip and the very
		// next step it is full drive. On a steered driven axle that reversal lands as a yaw impulse. The
		// filter SMOOTHS the sign change over a few steps - it does not forbid it, and a large enough request
		// still crosses zero inside one tick, only tapered instead of as a step.
		var filtered = torquePerWheel;

		if ( p.EnableLegacyDriveTorqueSlew && p.DriveTorqueSlew > 0f )
		{
			filtered = MathX.Approach( input.DriveTorqueFilterState, torquePerWheel, p.DriveTorqueSlew * dt );
		}
		else
		{
			// Physical rotational inertia: I_eff = N_w * I_w + G^2 * I_flywheel, filtered as a first-order lag.
			float totalG = MathF.Abs( input.GearRatio * p.FinalDriveRatio );
			float reflectedFlywheel = ( totalG * totalG ) * p.FlywheelInertia * 0.005f;
			float totalInertia = ( input.WheelCount * p.WheelRotationalInertia * 0.5f ) + reflectedFlywheel;
			float tau = MathX.Clamp( totalInertia * 0.02f, 0.02f, 0.10f );
			filtered = MathX.Lerp( input.DriveTorqueFilterState, torquePerWheel, dt / ( dt + tau ) );
		}

		// The filter state is stored BEFORE the ignition gate - it is the smooth torque the flywheel model
		// integrates, not the interrupted force the tires see.
		var driveTorque = filtered;

		if ( filtered * direction > 0f )
			filtered *= limiterCut;

		return new GearedPowertrainOutput
		{
			CurrentBoost = boost,
			EngineRpm = limiter.EngineRpm,
			RevLimiterCutting = limiter.Cutting,
			RevLimiterTimer = limiter.Timer,
			LimiterCutStartRpm = limiter.CutStartRpm,
			LaunchBoostTimer = launchTimer,
			TractionThrottleState = traction.State,
			TractionCut = traction.Cut,
			IsIgnitionCut = isIgnitionCut,
			EngineLoad = engineLoad,
			DriveTorque = driveTorque,
			EngineTorquePerWheel = filtered,
		};
	}
}
