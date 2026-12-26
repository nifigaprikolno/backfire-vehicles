using System;
using System.Globalization;
using Sandbox;

/// <summary>
/// First-person seated driver NeckFX camera modifier: gently looks into corners by combining
/// steering look-ahead, horizontal velocity/slip-angle tracking (so counter-steering in a slide
/// looks toward the road exit), and a subtle yaw-rate apex cue plus gentle horizon counter-roll.
///
/// Runs as an <see cref="ICameraModifier"/> after <see cref="PlayerController"/> (never mutating
/// <see cref="PlayerController.EyeAngles"/>) and before <see cref="SeatCameraPreferences"/> and
/// <see cref="WreckCinematic"/>.
/// </summary>
[Title( "Driver NeckFX" )]
[Category( "Vehicles" )]
[Icon( "visibility" )]
public sealed class DriverNeckFx : Component, ICameraModifier
{
	const float ReferenceGravity = WorldGravitySystem.RealGravity;

	/// <summary>Master multiplier for NeckFX on this seat (0 disables; multiplied by <see cref="LocalDrivingPreferences.NeckFxStrength"/>).</summary>
	[Property, Group( "NeckFX" ), Range( 0f, 2f )] public float Strength { get; set; } = 1f;

	/// <summary>Apply only to the driver seat so passengers are never pulled away from their view.</summary>
	[Property, Group( "NeckFX" )] public bool DriverOnly { get; set; } = true;

	/// <summary>Maximum look-into-corner yaw angle, degrees.</summary>
	[Property, Group( "NeckFX" ), Range( 0f, 25f )] public float MaxYawDegrees { get; set; } = 12f;

	/// <summary>Look-ahead yaw contributed by full steering input, degrees.</summary>
	[Property, Group( "NeckFX" ), Range( 0f, 18f )] public float SteerLookDegrees { get; set; } = 7.5f;

	/// <summary>Fraction of horizontal slip angle fed into head yaw so slides look toward actual travel direction.</summary>
	[Property, Group( "NeckFX" ), Range( 0f, 1f )] public float VelocityFollowFactor { get; set; } = 0.35f;

	/// <summary>Subtle apex look-in per rad/s of grounded yaw rate, degrees.</summary>
	[Property, Group( "NeckFX" ), Range( 0f, 8f )] public float YawRateLookDegrees { get; set; } = 2.5f;

	/// <summary>Subtle counter-roll hint into corners (degrees). 0 disables.</summary>
	[Property, Group( "NeckFX" ), Range( 0f, 5f )] public float MaxRollDegrees { get; set; } = 1.5f;

	/// <summary>Forward speed (km/h) where NeckFX begins ramping in.</summary>
	[Property, Group( "Speed Ramp" ), Range( 0f, 40f )] public float MinSpeedKmh { get; set; } = 6f;

	/// <summary>Forward speed (km/h) where NeckFX reaches full authority.</summary>
	[Property, Group( "Speed Ramp" ), Range( 5f, 80f )] public float FullSpeedKmh { get; set; } = 24f;

	/// <summary>Exponential smoothing rate (1/s) when turning into a corner.</summary>
	[Property, Group( "Smoothing" ), Range( 1f, 25f )] public float TurnInResponse { get; set; } = 7.5f;

	/// <summary>Exponential smoothing rate (1/s) when returning to dead center.</summary>
	[Property, Group( "Smoothing" ), Range( 1f, 25f )] public float ReturnResponse { get; set; } = 5.0f;

	/// <summary>Exponential smoothing rate (1/s) for the subtle roll hint.</summary>
	[Property, Group( "Smoothing" ), Range( 1f, 20f )] public float RollResponse { get; set; } = 4.5f;

	/// <summary>Current smoothed NeckFX yaw offset (degrees, positive = left).</summary>
	public float CurrentYawDegrees => currentYawDeg;

	/// <summary>Current smoothed NeckFX roll offset (degrees).</summary>
	public float CurrentRollDegrees => currentRollDeg;

	static float? ConsoleStrengthOverride;

	/// <summary>Live console control: <c>backfire_neckfx 0..2</c>, <c>backfire_neckfx off</c>, <c>backfire_neckfx auto</c>, or no args to inspect.</summary>
	[ConCmd( "backfire_neckfx" )]
	public static void NeckFxCommand( string value = "" )
	{
		if ( string.IsNullOrWhiteSpace( value ) )
		{
			var effective = ConsoleStrengthOverride ?? LocalDrivingPreferences.NeckFxStrength;
			var ov = ConsoleStrengthOverride.HasValue ? ConsoleStrengthOverride.Value.ToString( "F2", CultureInfo.InvariantCulture ) : "none";
			Log.Info( $"[Backfire] neckfx: strength={effective:F2} (setting={LocalDrivingPreferences.NeckFxStrength:F2}, override={ov})" );
			return;
		}

		if ( value.Equals( "auto", StringComparison.OrdinalIgnoreCase ) || value.Equals( "reset", StringComparison.OrdinalIgnoreCase ) )
		{
			ConsoleStrengthOverride = null;
			Log.Info( $"[Backfire] neckfx: override cleared (using setting {LocalDrivingPreferences.NeckFxStrength:F2})" );
			return;
		}

		if ( value.Equals( "off", StringComparison.OrdinalIgnoreCase ) )
		{
			ConsoleStrengthOverride = 0f;
			Log.Info( "[Backfire] neckfx: off (override=0)" );
			return;
		}

		if ( float.TryParse( value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed ) && float.IsFinite( parsed ) )
		{
			ConsoleStrengthOverride = Math.Clamp( parsed, 0f, 2f );
			Log.Info( $"[Backfire] neckfx: override={ConsoleStrengthOverride.Value:F2}" );
			return;
		}

		Log.Info( "[Backfire] neckfx: usage `backfire_neckfx <0..2|off|auto>`" );
	}

	int ICameraModifier.CameraOrder => 8900;

	CarSeat seat;
	Car trackedCar;
	PlayerController trackedOccupant;
	WreckCinematic cachedWreck;

	float currentYawDeg;
	float currentRollDeg;
	float lastStepTime = -1f;
	Vector3 lastCarPos;
	float lastCarYaw;
	bool hasCarPose;

	protected override void OnDisabled() => ResetState();
	protected override void OnDestroy() => ResetState();

	/// <summary>Clears smoothed head rotation immediately (seat change, teleport, reset, wreck).</summary>
	public void ResetState()
	{
		currentYawDeg = 0f;
		currentRollDeg = 0f;
		lastStepTime = -1f;
		hasCarPose = false;
	}

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( !camera.IsValid() || camera != Scene.Camera )
			return;

		seat ??= GetComponent<CarSeat>();
		if ( !seat.IsValid() || !seat.IsLocallyOccupied )
		{
			ResetState();
			trackedCar = null;
			trackedOccupant = null;
			cachedWreck = null;
			return;
		}

		if ( DriverOnly && seat.Role != CarSeatRole.Driver )
		{
			ResetState();
			return;
		}

		var car = seat.Car;
		var occupant = seat.Occupant;
		if ( !car.IsValid() || !occupant.IsValid() || occupant.IsProxy )
		{
			ResetState();
			return;
		}

		if ( !occupant.UseCameraControls || occupant.ThirdPerson )
		{
			ResetState();
			return;
		}

		if ( car != trackedCar || occupant != trackedOccupant )
		{
			ResetState();
			trackedCar = car;
			trackedOccupant = occupant;
			cachedWreck = car.GetComponent<WreckCinematic>();
		}

		if ( !cachedWreck.IsValid() )
			cachedWreck = car.GetComponent<WreckCinematic>();
		if ( cachedWreck.IsValid() && cachedWreck.IsPlaying )
		{
			ResetState();
			return;
		}

		var carPos = car.WorldPosition;
		var carYaw = car.WorldRotation.Yaw();
		if ( hasCarPose )
		{
			var jumpDistSq = (carPos - lastCarPos).LengthSquared;
			var jumpYawAbs = MathF.Abs( NormalizeAngle( carYaw - lastCarYaw ) );
			if ( jumpDistSq > 160000f || jumpYawAbs > 60f )
				ResetState();
		}
		lastCarPos = carPos;
		lastCarYaw = carYaw;
		hasCarPose = true;

		var userStrength = ConsoleStrengthOverride ?? Math.Clamp( LocalDrivingPreferences.NeckFxStrength, 0f, 1.5f );
		var strength = Math.Clamp( Strength * userStrength, 0f, 2f );
		if ( strength <= 0.001f )
		{
			ResetState();
			return;
		}

		if ( Time.Now != lastStepTime )
		{
			var dt = Math.Clamp( Time.Delta, 0f, 0.1f );
			lastStepTime = Time.Now;
			StepSmoothing( car, occupant, strength, dt );
		}

		if ( MathF.Abs( currentYawDeg ) > 0.0005f )
		{
			var seatUp = seat.WorldRotation.Up;
			if ( seatUp.LengthSquared > 1e-4f )
				view.Rotation = Rotation.FromAxis( seatUp.Normal, currentYawDeg ) * view.Rotation;
		}

		if ( MathF.Abs( currentRollDeg ) > 0.0005f )
			view.Rotation = view.Rotation * Rotation.FromRoll( currentRollDeg );
	}

	void StepSmoothing( Car car, PlayerController occupant, float strength, float dt )
	{
		var forwardSpeed = car.ForwardSpeed;
		if ( !float.IsFinite( forwardSpeed ) ) forwardSpeed = 0f;
		var forwardKmh = forwardSpeed * Car.MetersPerUnit * 3.6f;

		var speedWeight = (car.IsReversing || forwardKmh <= 1f)
			? 0f
			: SmoothStep( MinSpeedKmh, MathF.Max( MinSpeedKmh + 1f, FullSpeedKmh ), forwardKmh );

		var uprightWeight = SmoothStep( 0.35f, 0.75f, car.WorldRotation.Up.z );

		var eyeAngles = occupant.EyeAngles;
		var manualYawAbs = MathF.Abs( NormalizeAngle( eyeAngles.yaw ) );
		var manualPitchAbs = MathF.Abs( NormalizeAngle( eyeAngles.pitch ) );
		var manualLookWeight = (1f - SmoothStep( 18f, 45f, manualYawAbs ))
			* (1f - SmoothStep( 25f, 50f, manualPitchAbs ));

		var authority = speedWeight * uprightWeight * manualLookWeight;
		var targetYawDeg = 0f;
		var targetRollDeg = 0f;

		if ( authority > 0.0001f )
		{
			var steer = Math.Clamp( car.SteeringInput, -1f, 1f );
			var steerYaw = steer * SteerLookDegrees;

			var rb = car.Rigidbody;
			var vel = rb.IsValid() ? rb.Velocity : Vector3.Zero;
			var yawRate = rb.IsValid() ? rb.AngularVelocity.z : 0f;
			if ( !float.IsFinite( yawRate ) )
				yawRate = 0f;

			var spinCalm = 1f - SmoothStep( 2.6f, 4.5f, MathF.Abs( yawRate ) );

			var velYaw = 0f;
			var fwdHoriz = car.WorldRotation.Forward.WithZ( 0f );
			var velHoriz = vel.WithZ( 0f );
			var fwdLenSq = fwdHoriz.LengthSquared;
			var velLenSq = velHoriz.LengthSquared;
			if ( fwdLenSq > 1e-4f && velLenSq > 3600f )
			{
				var fwdDir = fwdHoriz / MathF.Sqrt( fwdLenSq );
				var velDir = velHoriz / MathF.Sqrt( velLenSq );
				var slipDot = Math.Clamp( Vector3.Dot( fwdDir, velDir ), -1f, 1f );
				var slipCross = Vector3.Cross( fwdDir, velDir ).z;
				var slipAngleDeg = MathF.Atan2( slipCross, slipDot ) * (180f / MathF.PI);
				var forwardAlign = SmoothStep( 0.25f, 0.70f, slipDot );
				if ( float.IsFinite( slipAngleDeg ) )
					velYaw = slipAngleDeg * VelocityFollowFactor * forwardAlign * spinCalm;
			}

			var groundedWeight = car.IsGrounded ? 1f : 0.25f;
			var yawCue = Math.Clamp( yawRate, -2.5f, 2.5f ) * YawRateLookDegrees * spinCalm * groundedWeight;

			var maxYaw = MathF.Max( 0f, MaxYawDegrees ) * strength;
			targetYawDeg = Math.Clamp( (steerYaw + velYaw + yawCue) * strength, -maxYaw, maxYaw ) * authority;

			if ( MaxRollDegrees > 0.001f && car.IsGrounded )
			{
				var latG = Math.Clamp( (forwardSpeed * yawRate) / ReferenceGravity, -1.5f, 1.5f );
				var maxRoll = MaxRollDegrees * MathF.Min( strength, 1.25f );
				targetRollDeg = Math.Clamp( -(latG / 1.5f) * maxRoll, -maxRoll, maxRoll ) * authority * spinCalm;
			}
		}

		if ( !float.IsFinite( targetYawDeg ) ) targetYawDeg = 0f;
		if ( !float.IsFinite( targetRollDeg ) ) targetRollDeg = 0f;

		var turningIn = MathF.Abs( targetYawDeg ) > MathF.Abs( currentYawDeg ) && targetYawDeg * currentYawDeg >= 0f;
		var yawResponse = MathF.Max( 0.1f, turningIn ? TurnInResponse : ReturnResponse );
		var yawBlend = 1f - MathF.Exp( -yawResponse * dt );
		var rollBlend = 1f - MathF.Exp( -MathF.Max( 0.1f, RollResponse ) * dt );

		currentYawDeg = MathX.Lerp( currentYawDeg, targetYawDeg, yawBlend );
		currentRollDeg = MathX.Lerp( currentRollDeg, targetRollDeg, rollBlend );

		if ( !float.IsFinite( currentYawDeg ) || (targetYawDeg == 0f && MathF.Abs( currentYawDeg ) < 0.001f) )
			currentYawDeg = 0f;
		if ( !float.IsFinite( currentRollDeg ) || (targetRollDeg == 0f && MathF.Abs( currentRollDeg ) < 0.001f) )
			currentRollDeg = 0f;
	}

	static float SmoothStep( float edge0, float edge1, float x )
	{
		var span = edge1 - edge0;
		if ( MathF.Abs( span ) < 1e-5f )
			return x >= edge1 ? 1f : 0f;
		var t = Math.Clamp( (x - edge0) / span, 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	static float NormalizeAngle( float deg )
	{
		if ( !float.IsFinite( deg ) )
			return 0f;
		deg %= 360f;
		if ( deg > 180f ) deg -= 360f;
		else if ( deg < -180f ) deg += 360f;
		return deg;
	}
}
