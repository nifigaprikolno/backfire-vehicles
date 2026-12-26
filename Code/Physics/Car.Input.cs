using System;
using Sandbox;

public partial class Car
{
	bool controllerShiftUpPending;
	bool controllerShiftDownPending;

	bool CanBufferControllerShifts => IsPlayerControlled && !IsAiControlled && !ExternalFreeze
		&& !UseRawKeyboardInput && !Input.Suppressed
		&& (LocalDrivingPreferences.Enabled ? LocalDrivingPreferences.Manual : ManualTransmission);

	// Keyboard edges are already buffered per physics step by the engine. Controller edges live in a
	// frame snapshot, so save them here and never poll that snapshot directly from the shift logic.
	void CaptureControllerShifts()
	{
		if ( !CanBufferControllerShifts )
		{
			ClearControllerShifts();
			return;
		}

		using ( Input.PlayerScope( Input.PlayerIndex.Controller1 ) )
		{
			controllerShiftUpPending |= Input.Pressed( ShiftUpAction );
			controllerShiftDownPending |= Input.Pressed( ShiftDownAction );
		}
	}

	void ClearControllerShifts() => controllerShiftUpPending = controllerShiftDownPending = false;

	protected override void OnDisabled() => ClearControllerShifts();

	/// <summary>
	/// Samples the default input device. Called once per fixed step from <see cref="OnFixedUpdate"/>.
	/// Pedals are the pad's analog triggers - or W/S on a keyboard - and the left stick's SIDEWAYS axis
	/// steers. The stick's forward axis is deliberately not a pedal any more: on a pad the hand already
	/// holds the stick to steer, so letting that same axis feed throttle meant every steering input
	/// arrived with gas attached. Reads nothing at all - every input state just goes false/zero - while
	/// <see cref="IsPlayerControlled"/> is false, so an unoccupied car doesn't react to whatever keys or
	/// triggers happen to be held globally.
	/// </summary>
	void ReadInput()
	{
		if ( !CanBufferControllerShifts )
			ClearControllerShifts();

		// An AI driver has already called SetAiInput() this tick (or the previous one - a single
		// step of lag is invisible for traffic driving) and owns Drive/Steer/Handbrake directly;
		// reading Input.* here would just stomp it back to whatever a human happens to be holding.
		if ( IsAiControlled )
		{
			// SetAiInput writes DriveInput straight through - no easing to see past.
			ThrottlePressed = DriveInput > 0.01f;
			return;
		}

		// PEDALS. The pad's triggers are the only analog source the engine offers a game: an action is
		// a bool (Input.Down), so a 0..1 pedal position can only come from Input.GetAnalog, which reads
		// the controller axis directly. Keys are the keyboard's contribution and also cover a session
		// with no pad connected.
		//
		// MAX, not sum: holding S and squeezing the left trigger at once is ONE pedal being pressed,
		// and adding them would rack the axis past 1 on a single foot.
		ThrottlePedal = MathF.Max(
			Input.Down( "Forward" ) ? 1f : 0f,
			MathF.Max( 0f, Input.GetAnalog( InputAnalog.RightTrigger ) ) );

		BrakeInput = MathF.Max(
			Input.Down( "Backward" ) ? 1f : 0f,
			MathF.Max( 0f, Input.GetAnalog( InputAnalog.LeftTrigger ) ) );

		// STAGED: the pedal builds revs whoever has the seat. The staged branch of the drivetrain turns it into
		// needle movement only - never drive torque - so this is the one way to rev a car that is being held.
		if ( LaunchStaging )
			StagedThrottle = ThrottlePedal;

		if ( !IsPlayerControlled )
		{
			// Everything else stays dead for an unoccupied car. UpdateDrivetrain refuses to turn the staged
			// throttle into drive torque while the flag is up.

			// Nobody is driving: the pedals stop being this car's readings at all, so an unoccupied car
			// that shares the pad doesn't light its brake lights or feed anything else.
			ThrottlePedal = 0f;
			BrakeInput = 0f;

			DriveInput = 0f;
			ThrottlePressed = false;

			SteerInput = SteerInputTarget = 0f;
			HandbrakeHeld = false;
			BurnoutHeld = false;
			ShiftUpPressed = ShiftDownPressed = ResetPressed = false;
			ResetHoldTimer = 0f;
			return;
		}

		if ( LocalDrivingPreferences.Enabled ) ManualTransmission = LocalDrivingPreferences.Manual;

        if ( UseRawKeyboardInput )
		{
			ReadRawKeyboardInput();
			return;
		}

		var move = Input.AnalogMove;

		// One axis for the drivetrain - throttle positive, brake negative - built from the pedals. Works
		// out the same as the old stick axis did, minus the stick.
		DriveInput = ManualTransmission && CurrentGear < 0
			? ThrottlePedal
			: MathX.Clamp( ThrottlePedal - BrakeInput, -1f, 1f );

		// The PEDAL, not the axis - anything that needs to know the instant the driver lifts has to read
		// the throttle on its own. A pad's trigger is genuine analog, so on a trigger the axis and the
		// pedal agree, which they never did while the pad throttled through the eased stick.
		ThrottlePressed = ThrottlePedal > 0.05f;

		// BOTH AT ONCE, read from the pedals rather than through the single axis, where gas and brake
		// subtract to zero and the car just sits there. A line-lock burnout needs them read SEPARATELY;
		// the burnout state sets its own drive force, so the cancelling axis costs nothing there
		// (see m_burnout in Car.Physics.cs).
		BurnoutHeld = ThrottlePedal > 0.5f && BrakeInput > 0.5f;

		SteerInputTarget = LocalDrivingPreferences.Enabled
			? LocalDrivingPreferences.Steering( move.y, Input.UsingController ) : move.y;

		HandbrakeHeld = Input.Down( HandbrakeAction );

		// Read the engine's fixed-step keyboard buffer separately: the default scope also reads the
		// controller snapshot and could replay the same press across several physics steps.
		using ( Input.PlayerScope( Input.PlayerIndex.KeyboardAndMouse ) )
		{
			ShiftUpPressed = Input.Pressed( ShiftUpAction ) || controllerShiftUpPending;
			ShiftDownPressed = Input.Pressed( ShiftDownAction ) || controllerShiftDownPending;
		}
		ClearControllerShifts();

		ReadResetInput();
	}

	/// <summary>
	/// RESET IS A HOLD. On a pad its button is also "leave the seat" (see <see cref="CarSeat"/>): a tap
	/// gets the driver out, a hold resets the car, and the seat decides the same way off the SAME
	/// threshold - <see cref="ResetHoldTime"/> - so the two can never disagree about which gesture a
	/// given press was. Nothing on the keyboard doubles as reset, so it holds there too: one rule, no
	/// guessing which device is in use. Fires on the single step the hold crosses the threshold, and
	/// not again until the button is released, so leaning on it doesn't reset every step.
	/// </summary>
	void ReadResetInput()
	{
		if ( string.IsNullOrEmpty( ResetAction ) )
		{
			ResetHoldTimer = 0f;
			ResetPressed = false;
			return;
		}

		if ( ResetHoldTime <= 0f )
		{
			ResetHoldTimer = 0f;
			ResetHoldTriggered = false;
			ResetPressed = Input.Pressed( ResetAction );
			return;
		}

		AdvanceResetHold( Input.Down( ResetAction ), Time.Delta );
	}

	/// <summary>Latched until the next reset press, so releasing after a reset cannot also exit the seat.</summary>
	public bool ResetHoldTriggered { get; private set; }
	void AdvanceResetHold( bool down, float delta )
	{
		var holdTime = MathF.Max( ResetHoldTime, 0.05f );
		if ( down && ResetHoldTimer <= 0f ) ResetHoldTriggered = false;
		ResetHoldTimer = down ? ResetHoldTimer + delta : 0f;
		ResetPressed = down && !ResetHoldTriggered && ResetHoldTimer >= holdTime;
		if ( ResetPressed ) ResetHoldTriggered = true;
	}

	/// <summary>
	/// W/S drive, A/D steer, Space handbrake, Q/E shift down/up, R (held) reset - fixed keys,
	/// per <see cref="UseRawKeyboardInput"/>'s doc comment these aren't meant to be remapped. If
	/// left/right or forward/back come out backwards for your project, swap the +/- signs below.
	/// Nitro is NOT here: it runs on its own component (CarNitro) and reads its own action, so this
	/// path has no nitro at all - which is correct for a diagnostic switch.
	/// </summary>
	void ReadRawKeyboardInput()
	{
		ThrottlePedal = Input.Keyboard.Down( "W" ) ? 1f : 0f;
		BrakeInput = Input.Keyboard.Down( "S" ) ? 1f : 0f;

		DriveInput = ManualTransmission && CurrentGear < 0
			? ThrottlePedal
			: ThrottlePedal - BrakeInput;
		ThrottlePressed = ThrottlePedal > 0.05f;
		BurnoutHeld = ThrottlePedal > 0.5f && BrakeInput > 0.5f;
		SteerInputTarget = ( Input.Keyboard.Down( "D" ) ? 1f : 0f ) - ( Input.Keyboard.Down( "A" ) ? 1f : 0f );

		HandbrakeHeld = Input.Keyboard.Down( "SPACE" );

		ShiftUpPressed = Input.Keyboard.Pressed( "E" );
		ShiftDownPressed = Input.Keyboard.Pressed( "Q" );

		// Same hold rule as the action path (0 = instant tap), so a seat's tap-to-leave can never sit
		// above a reset that fired earlier on this path than on that one.
		if ( ResetHoldTime <= 0f )
		{
			ResetHoldTimer = 0f;
			ResetHoldTriggered = false;
			ResetPressed = Input.Keyboard.Pressed( "R" );
		}
		else
		{
			AdvanceResetHold( Input.Keyboard.Down( "R" ), Time.Delta );
		}
	}
}
