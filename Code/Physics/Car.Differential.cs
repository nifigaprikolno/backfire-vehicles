using System;
using Sandbox;

public partial class Car
{
	/// <summary>
	/// Resolves each driven wheel against its own grip. Torque transfer stays inside the axle;
	/// forces still act on the axle centre, without a discontinuous left/right yaw couple.
	///
	/// This is the adapter only: it gathers the car's state into the solver's value structs, calls
	/// <see cref="CarDifferentialSolver.SolveAxleDrive"/> once, and writes the result back in one place.
	/// The arithmetic - and its left-then-right order contract - lives in <see cref="CarDifferentialSolver"/>.
	/// Resolving the gearbox's ratio without faulting on an unbuilt box is the one thing guarded here; see
	/// <see cref="DifferentialGearRatio"/>.
	/// </summary>
	float ApplyDifferentialDrive( CarAxle axle, float driveAccel, float leftCap, float rightCap, float brakeDemand, out float overload )
	{
		var result = CarDifferentialSolver.SolveAxleDrive(
			AxleParamsFor( axle ),
			new CarDifferentialSolver.AxleDifferentialInput
			{
				Left = DriveWheelFor( axle, axle.Left, leftCap ),
				Right = DriveWheelFor( axle, axle.Right, rightCap ),
				BrakeDemand = brakeDemand,
				DriveAccel = driveAccel,
				KineticBlend = axle.KineticBlend
			} );

		// The one write point for a driven axle: nothing else in this file mutates wheel state.
		axle.Left.FreeSpin = result.LeftFreeSpin;
		axle.Right.FreeSpin = result.RightFreeSpin;
		axle.KineticBlend = result.KineticBlend;
		axle.DiffEffectiveLock = result.EffectiveLock;
		axle.DiffTransferAccel = result.TransferAccel;
		axle.DiffLeftApplied = result.LeftApplied;
		axle.DiffRightApplied = result.RightApplied;
		axle.DiffOverload = result.Overload;
		axle.DiffLeftCap = leftCap;
		axle.DiffRightCap = rightCap;
		overload = result.Overload;

		return result.AppliedTotal;
	}

	/// <summary>
	/// Updates the AWD center differential torque split across front and rear axles.
	/// For FWD/RWD vehicles, sets static 1.0/0.0 shares with zero lock.
	/// </summary>
	void UpdateCenterDifferential()
	{
		if ( !FrontAxle.IsDriven || !RearAxle.IsDriven )
		{
			CenterDiffFrontShare = FrontAxle.IsDriven ? 1f : 0f;
			CenterDiffRearShare = RearAxle.IsDriven ? 1f : 0f;
			CenterDiffEffectiveLock = 0f;
			CenterDiffDisengaged = false;
			return;
		}

		var direction = CurrentGear < 0 ? -1f : 1f;
		var powering = CurrentGear != 0 && EngineTorquePerWheel * direction > 0.01f;
		var result = CarDifferentialSolver.SolveCenterDifferential(
			new CarDifferentialSolver.CenterDifferentialInput
			{
				BaseRearSplit = RearTorqueSplit,
				AccelLock = CenterDiffAccelLock,
				DecelLock = CenterDiffDecelLock,
				Preload = CenterDiffPreload,
				FrontAvgSpeed = ( FrontAxle.Left.SurfaceSpeed( CurrentGear ) + FrontAxle.Right.SurfaceSpeed( CurrentGear ) ) * 0.5f,
				RearAvgSpeed = ( RearAxle.Left.SurfaceSpeed( CurrentGear ) + RearAxle.Right.SurfaceSpeed( CurrentGear ) ) * 0.5f,
				FrontGrounded = FrontAxle.Left.IsGrounded || FrontAxle.Right.IsGrounded,
				RearGrounded = RearAxle.Left.IsGrounded || RearAxle.Right.IsGrounded,
				Powering = powering,
				HandbrakeHeld = HandbrakeHeld,
				HandbrakeDisengagesCenterDiff = HandbrakeDisengagesCenterDiff
			} );

		CenterDiffFrontShare = result.FrontShare;
		CenterDiffRearShare = result.RearShare;
		CenterDiffEffectiveLock = result.EffectiveLock;
		CenterDiffDisengaged = result.Disengaged;
	}

	/// <summary>
	/// Excess tread speed after one stand-alone step: breakaway/recovery hysteresis and a gear-dependent
	/// ceiling, never a drive force. This is the airborne and undriven-axle path.
	/// </summary>
	void UpdateWheelSpin( CarAxle axle, WheelState wheel, float overload )
	{
		var other = ReferenceEquals( wheel, axle.Left ) ? axle.Right : axle.Left;

		// The one write point for a wheel updated on its own.
		wheel.FreeSpin = CarDifferentialSolver.SolveWheelSpin(
			WheelParamsFor( axle ),
			SpinStateOf( wheel ),
			WheelRadiusFor( axle, wheel ),
			other.SurfaceSpeed( CurrentGear ),
			overload );
	}

	float AxleAccelLock( CarAxle axle )
	{
		if ( axle == FrontAxle )
			return FrontDiffAccelLock >= 0f ? FrontDiffAccelLock : LsdLockRatio;
		if ( axle == RearAxle )
			return RearDiffAccelLock >= 0f ? RearDiffAccelLock : LsdLockRatio;
		return LsdLockRatio;
	}

	float AxleDecelLock( CarAxle axle )
	{
		if ( axle == FrontAxle )
			return FrontDiffDecelLock >= 0f ? FrontDiffDecelLock : LsdDecelLockRatio;
		if ( axle == RearAxle )
			return RearDiffDecelLock >= 0f ? RearDiffDecelLock : LsdDecelLockRatio;
		return LsdDecelLockRatio;
	}

	float AxlePreload( CarAxle axle )
	{
		if ( axle == FrontAxle )
			return FrontDiffPreload;
		if ( axle == RearAxle )
			return RearDiffPreload;
		return 0f;
	}

	CarDifferentialSolver.AxleDifferentialParams AxleParamsFor( CarAxle axle )
		=> new()
		{
			Wheel = WheelParamsFor( axle ),
			LsdDecelLock = AxleDecelLock( axle ),
			LsdPreload = AxlePreload( axle ),
			KineticBlendSeconds = KineticGripBlendSeconds
		};

	/// <summary>Gathers the tuning and the step's throttle/gear state the spin model reads.</summary>
	CarDifferentialSolver.WheelSpinParams WheelParamsFor( CarAxle axle )
		=> new()
		{
			Gear = CurrentGear,
			GearRatio = DifferentialGearRatio(),
			FinalDrive = FinalDriveRatio,
			RedlineRpm = RedlineRPM,
			LsdLock = AxleAccelLock( axle ),
			WheelInertia = WheelRotationalInertia,
			FlywheelInertia = FlywheelInertia,
			SpinRate = FreeSpinRate,
			SpinDecay = FreeSpinDecay,
			KineticFraction = KineticGripFraction,
			DeltaTime = Time.Delta,
			LaunchSpinTimer = launchSpinTimer,
			DriveInput = DriveInput,
			IsDriven = axle.IsDriven,
			IsHandbrakeEngaged = axle.HandbrakeLocked && HandbrakeHeld,
			LaunchStaging = LaunchStaging,
			Burnout = m_burnout,
			RevLimiterCutting = revLimiterCutting
		};

	/// <summary>
	/// The selected gear's ratio, with the one way <c>CurrentGearRatio()</c> can fault guarded out: a null or
	/// empty <c>GearRatios</c> now answers 0 instead of throwing out of <c>Math.Clamp</c> and the indexer.
	/// With ratios in the car - every real one - this is <c>CurrentGearRatio()</c> exactly, reverse gear and
	/// neutral included (both answer with <c>ReverseGearRatio</c>). The ceiling floors that 0 at 0.0001, so a
	/// ratio-less box stops clamping instead of tearing the step down.
	/// </summary>
	float DifferentialGearRatio()
	{
		if ( CurrentGear <= 0 )
			return ReverseGearRatio;

		return GearRatios is { Length: > 0 } ? CurrentGearRatio() : 0f;
	}

	/// <summary>One wheel as the spin model sees it: the spin it carries, how fast it travels, whether it is down.</summary>
	CarDifferentialSolver.WheelSpinState SpinStateOf( WheelState wheel )
		=> new()
		{
			FreeSpin = wheel.FreeSpin,
			ForwardSpeed = wheel.ForwardSpeed,
			IsGrounded = wheel.IsGrounded
		};

	/// <summary>One wheel plus the drive request aimed at it: the grip cap and the rolling radius the ceiling reflects through.</summary>
	CarDifferentialSolver.DriveWheelInput DriveWheelFor( CarAxle axle, WheelState wheel, float cap )
		=> new()
		{
			State = SpinStateOf( wheel ),
			Cap = cap,
			WheelRadius = WheelRadiusFor( axle, wheel )
		};
}
