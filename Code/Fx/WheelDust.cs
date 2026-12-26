using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Dust, gravel and mud thrown by the wheels, and the puff of a landing after a jump. One component for every car
/// in the scene (like <see cref="WheelSpray"/>), reading each wheel's own surface, so a car crossing from tarmac
/// to gravel starts throwing at the boundary. The effects themselves are <see cref="FxSystem"/>'s.
///
/// Local on every machine: it only reads wheel state, which proxy cars receive from <see cref="CarNetSync"/>.
/// </summary>
[Title( "Wheel Dust" )]
[Category( "Weather" )]
[Icon( "grain" )]
public sealed class WheelDust : Component
{
	/// <summary>How wet the road is, 0..1. Wet ground throws darker, shorter spray.</summary>
	[Property, Range( 0f, 1f )] public float Wetness { get; set; }

	/// <summary>Seconds between puffs from one wheel.</summary>
	[Property, Group( "Dust" )] public float Interval { get; set; } = 0.09f;

	/// <summary>Wheel speed (units/second) at which the dust is at full strength.</summary>
	[Property, Group( "Dust" )] public float FullSpeed { get; set; } = 1800f;
	/// <summary>Front-wheel dust density relative to the current surface.</summary>
	[Property, Group( "Dust" ), Range( 0f, 2f )] public float FrontDensity { get; set; } = 0.55f;
	/// <summary>Rear-wheel dust density relative to the current surface.</summary>
	[Property, Group( "Dust" ), Range( 0f, 2f )] public float RearDensity { get; set; } = 1.3f;
	/// <summary>How far front-wheel dust is displaced outward from the body, in game units.</summary>
	[Property, Group( "Dust" )] public float FrontOutwardOffset { get; set; } = 5f;
	/// <summary>Size multiplier for dust from front wheels.</summary>
	[Property, Group( "Dust" ), Range( 0.2f, 1f )] public float FrontSize { get; set; } = 0.72f;

	/// <summary>Only cars within this distance of the camera throw dust, in units.</summary>
	[Property, Group( "Dust" )] public float DrawDistance { get; set; } = 6000f;

	/// <summary>Downward speed (units/second) a landing needs to raise a puff. ~350 is a drop of about 2 m.</summary>
	[Property, Group( "Landing" )] public float LandingSpeed { get; set; } = 350f;

	sealed class WheelMemory
	{
		public TimeSince Since = 99f;
		public bool WasGrounded = true;
		public float FallSpeed;
	}

	readonly Dictionary<WheelState, WheelMemory> memory = new();
	readonly List<Car> cachedCars = new();
	TimeUntil nextCarScan;

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor )
			return;
		if ( Backfire.IsScenePaused?.Invoke( Scene ) == true )
		{
			memory.Clear();   // do not carry a pending landing puff across pauses/transitions
			return;
		}
		if ( FxSystem.QualityScale <= 0f )
			return;

		var fxSystem = FxSystem.Current;
		var camera = Scene.Camera;
		if ( fxSystem is null || !camera.IsValid() )
			return;

		if ( nextCarScan <= 0f )
		{
			nextCarScan = 0.5f;
			cachedCars.Clear();
			foreach ( var c in Scene.GetAllComponents<Car>() )
			{
				if ( c.IsValid() )
					cachedCars.Add( c );
			}
		}

		var eye = camera.WorldPosition;
		var far2 = DrawDistance * DrawDistance;

		for ( int i = 0; i < cachedCars.Count; i++ )
		{
			var car = cachedCars[i];
			if ( !car.IsValid() || car.WorldPosition.DistanceSquared( eye ) > far2 )
				continue;

			var fall = car.Rigidbody.IsValid() ? -car.Rigidbody.Velocity.z : 0f;
			Throw( fxSystem, car, car.FrontAxle, true, fall );
			Throw( fxSystem, car, car.RearAxle, false, fall );
		}
	}

	void Throw( FxSystem fxSystem, Car car, CarAxle axle, bool front, float fallSpeed )
	{
		if ( axle is null )
			return;

		Wheel( fxSystem, car, axle.Left, front, fallSpeed );
		Wheel( fxSystem, car, axle.Right, front, fallSpeed );
	}

	void Wheel( FxSystem fxSystem, Car car, WheelState wheel, bool front, float fallSpeed )
	{
		if ( wheel is null )
			return;

		if ( !memory.TryGetValue( wheel, out var m ) )
			memory[wheel] = m = new WheelMemory();

		if ( !wheel.IsGrounded )
		{
			// remember how fast it was coming down, the first grounded frame already has that taken by the spring
			m.FallSpeed = MathF.Max( m.FallSpeed, fallSpeed );
			m.WasGrounded = false;
			return;
		}

		var fx = FxSurfaces.Wet( FxSurfaces.Get( wheel.SurfaceName ), Wetness );
		var density = MathF.Max( 0f, front ? FrontDensity : RearDensity );
		var right = car.WorldRotation.Right;
		var side = Vector3.Dot( wheel.HitPosition - car.WorldPosition, right ) >= 0f ? 1f : -1f;
		var outward = right * side;
		var source = wheel.HitPosition + (front ? outward * FrontOutwardOffset : Vector3.Zero);

		// ---- landing ----
		if ( !m.WasGrounded )
		{
			m.WasGrounded = true;
			var drop = m.FallSpeed;
			m.FallSpeed = 0f;
			if ( drop > LandingSpeed && fx.Density > 0f )
			{
				var landAmount = Math.Clamp( (drop - LandingSpeed) / 900f + 0.4f, 0.4f, 1.6f ) * 0.5f;
				fxSystem.Puff( source, (wheel.HitNormal + (front ? outward * 0.4f : Vector3.Zero)).Normal, fx, drop, landAmount * density, front ? FrontSize : 1f );
			}
		}

		if ( fx.Density <= 0f || density <= 0f || m.Since < Interval / density )
			return;

		var speed = MathF.Abs( wheel.ForwardSpeed );
		if ( speed < fx.MinImpactSpeed )
			return;

		// loose ground lifts dust whenever it is driven on; hard ground only when the tyre is breaking away
		var loose = fx.Density >= 1f;
		if ( !loose && !wheel.IsSlipping )
			return;

		m.Since = 0f;

		// backwards along the wheel's travel, like the rain spray: a sheet peeled off the road
		var back = -wheel.ContactRight.Cross( wheel.HitNormal ).Normal;
		if ( back.LengthSquared < 0.01f )
			back = Vector3.Backward;
		if ( wheel.ForwardSpeed < 0f )
			back = -back;

		var fast = Math.Clamp( speed / MathF.Max( 1f, FullSpeed ), 0f, 1f );
		var amount = ((loose ? 0.25f : 0.15f) + fast * (loose ? 0.6f : 0.4f)) * density;
		var dir = (back * 0.7f + wheel.HitNormal * 0.5f + (front ? outward * 0.5f : Vector3.Zero)).Normal;

		fxSystem.Puff( source, dir, fx, speed * 0.5f, amount, front ? FrontSize : 1f );
	}
}
