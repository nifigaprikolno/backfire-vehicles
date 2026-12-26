using System;
using Sandbox;

/// <summary>
/// F6 (S&amp;Pace): the narrow door a network adapter uses to read the owner's driving state and to push it onto a
/// proxy copy of the car, whose own simulation is switched off (see <see cref="UsesSeats"/>). Nothing here changes how
/// a locally simulated car behaves.
/// </summary>
public partial class Car
{
	/// <summary>The inputs the physics is currently using (owner side).</summary>
	public float RemoteDriveInput => DriveInput;
	public float RemoteSteerInput => SteerInput;
	public bool RemoteHandbrake => HandbrakeHeld;

	/// <summary>
	/// Proxy side: put the owner's engine and input state on this car so everything that reads it - engine sound,
	/// tail lights, smoke - behaves as on the owner's machine.
	/// </summary>
	public void ApplyRemoteState( float rpm, int gear, float load, float boost, float drive, float steer, bool handbrake )
	{
		if ( gear != CurrentGear && gear != 0 && CurrentGear != 0 )
			remoteShiftUntil = Time.Now + ShiftDuration;

		EngineRPM = rpm;
		CurrentGear = gear;
		EngineLoad = load;
		CurrentBoost = boost;
		DriveInput = drive;
		SteerInput = steer;
		HandbrakeHeld = handbrake;

		// The pedals a proxy never reads: derived from the axis the owner sent, so the brake lights
		// (IsBraking) and anything else watching the pedal still behave here.
		ThrottlePedal = MathF.Max( 0f, drive );
		BrakeInput = MathF.Max( 0f, -drive );
	}

	/// <summary>Apply a recorded frame without running the local gearbox or input simulation.</summary>
	public void ApplyReplayState( float rpm, int gear, float load, float boost, float drive,
		float throttle, float brake, float steer, bool handbrake, bool ignitionCut, bool revLimiting )
	{
		if ( gear != CurrentGear && gear != 0 && CurrentGear != 0 )
			remoteShiftUntil = Time.Now + ShiftDuration;

		EngineRPM = rpm;
		CurrentGear = gear;
		EngineLoad = load;
		CurrentBoost = boost;
		DriveInput = drive;
		SteerInput = steer;
		SteerInputTarget = steer;
		HandbrakeHeld = handbrake;
		ThrottlePedal = MathX.Clamp( throttle, 0f, 1f );
		BrakeInput = MathX.Clamp( brake, 0f, 1f );
		ThrottlePressed = ThrottlePedal > 0.01f;
		IsIgnitionCut = ignitionCut;
		IsRevLimiting = revLimiting;
	}
}
