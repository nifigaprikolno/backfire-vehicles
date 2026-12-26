using System;
using Sandbox;

/// <summary>
/// Makes a proxy copy of a vehicle look and sound alive in multiplayer. The owner's machine simulates
/// the car while the engine syncs its transform; this adapter replicates what the transform cannot carry:
/// engine RPM, gear, load, boost, pedals, steering, spring compressions, and wheel forward speed.
/// On proxies, those drive the wheel models (<see cref="WheelState"/>), engine audio, and lights via
/// <see cref="Car.ApplyRemoteState"/>. Place it on the vehicle prefab so it replicates on spawn.
/// </summary>
[Title( "Car Net Sync" )]
[Category( "Vehicles" )]
[Icon( "sync" )]
public sealed class CarNetSync : Component
{
	[Sync] public float Rpm { get; set; }
	[Sync] public int Gear { get; set; }
	[Sync] public float Load { get; set; }
	[Sync] public float Boost { get; set; }
	[Sync] public float Drive { get; set; }
	[Sync] public float Steer { get; set; }
	[Sync] public bool Handbrake { get; set; }

	/// <summary>Speed along the car's forward axis, units/s: turns the wheels.</summary>
	[Sync] public float ForwardSpeed { get; set; }

	/// <summary>Visual steering angle of the front wheels, degrees.</summary>
	[Sync] public float SteerAngle { get; set; }

	[Sync] public float CompressionFl { get; set; }
	[Sync] public float CompressionFr { get; set; }
	[Sync] public float CompressionRl { get; set; }
	[Sync] public float CompressionRr { get; set; }

	Car car;

	protected override void OnFixedUpdate()
	{
		if ( Scene.IsEditor )
			return;

		if ( !car.IsValid() )
			car = GetComponent<Car>();
		if ( !car.IsValid() )
			return;

		if ( !IsProxy )
		{
			Write();
			return;
		}

		Apply();
	}

	// Only transmit synced floats when they move past a perceptible threshold,
	// or return to exact rest (0).
	static bool Moved( float current, float value, float step ) => MathF.Abs( current - value ) > step || (value == 0f && current != 0f);

	void Write()
	{
		Gear = car.CurrentGear;
		Handbrake = car.RemoteHandbrake;

		var rpm = car.EngineRPM;
		if ( Moved( Rpm, rpm, 15f ) ) Rpm = rpm;
		var load = car.EngineLoad;
		if ( Moved( Load, load, 0.02f ) ) Load = load;
		var boost = car.CurrentBoost;
		if ( Moved( Boost, boost, 0.02f ) ) Boost = boost;
		var drive = car.RemoteDriveInput;
		if ( Moved( Drive, drive, 0.02f ) ) Drive = drive;
		var steer = car.RemoteSteerInput;
		if ( Moved( Steer, steer, 0.01f ) ) Steer = steer;
		var speed = car.ForwardSpeed;
		if ( Moved( ForwardSpeed, speed, 2f ) ) ForwardSpeed = speed;   // units/s: 2 is about 0.2 km/h
		var angle = car.FrontAxle?.Left?.SteerAngle ?? 0f;
		if ( Moved( SteerAngle, angle, 0.25f ) ) SteerAngle = angle;

		// Spring compression in units: 0.1 u (~2.5 mm) is below visible wheel-arch movement.
		var fl = car.FrontAxle?.Left?.Compression ?? 0f;
		if ( Moved( CompressionFl, fl, 0.1f ) ) CompressionFl = fl;
		var fr = car.FrontAxle?.Right?.Compression ?? 0f;
		if ( Moved( CompressionFr, fr, 0.1f ) ) CompressionFr = fr;
		var rl = car.RearAxle?.Left?.Compression ?? 0f;
		if ( Moved( CompressionRl, rl, 0.1f ) ) CompressionRl = rl;
		var rr = car.RearAxle?.Right?.Compression ?? 0f;
		if ( Moved( CompressionRr, rr, 0.1f ) ) CompressionRr = rr;
	}

	void Apply()
	{
		car.ApplyRemoteState( Rpm, Gear, Load, Boost, Drive, Steer, Handbrake );

		var dt = Time.Delta;
		Wheel( car.FrontAxle, car.FrontAxle?.Left, CompressionFl, SteerAngle, dt );
		Wheel( car.FrontAxle, car.FrontAxle?.Right, CompressionFr, SteerAngle, dt );
		Wheel( car.RearAxle, car.RearAxle?.Left, CompressionRl, 0f, dt );
		Wheel( car.RearAxle, car.RearAxle?.Right, CompressionRr, 0f, dt );
	}

	void Wheel( CarAxle axle, WheelState wheel, float compression, float steer, float dt )
	{
		if ( axle is null || wheel is null )
			return;

		wheel.Compression = compression;
		wheel.SteerAngle = steer;
		wheel.IsGrounded = false; // PlaceWheel then uses the spring position, no ground trace on a proxy

		var radius = MathF.Max( 1f, axle.WheelRadius );
		wheel.SpinAngle = (wheel.SpinAngle + ForwardSpeed / radius * (180f / MathF.PI) * dt) % 360f;
	}
}
