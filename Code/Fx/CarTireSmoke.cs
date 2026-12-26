using Sandbox;
using System;

/// <summary>
/// Volumetric 3D tire smoke with aerodynamic ejection and wheel vortex wrapping.
/// Volumetric rolling-puff tire smoke renderer:
/// - 70% rearward ejection: violent thrust from the contact patch driven by tire slip velocity and oncoming wind.
/// - 30% wheel vortex: boundary-layer rotation entrained by tire tread, wrapping around the wheel and arch.
/// Uses a pre-allocated pool of 3D mesh puffs (smoke_puff.vmdl) with zero GC allocations during driving.
/// </summary>
[Title( "Car Tire Smoke" )]
[Category( "Physics" )]
[Icon( "cloud" )]
public class CarTireSmoke : Component
{
	[RequireComponent] public Car Car { get; set; }

	[Property, Group( "Look" )]
	public Model PuffModel { get; set; }

	[Property, Group( "Look" )]
	public Color SmokeTint { get; set; } = new( 0.84f, 0.83f, 0.82f );

	[Property, Group( "Look" )]
	public float PuffStartScale { get; set; } = 0.25f;

	[Property, Group( "Look" )]
	public float PuffEndScale { get; set; } = 1.15f;

	[Property, Group( "Dynamics" )]
	public float EmitRate { get; set; } = 14f;

	[Property, Group( "Dynamics" )]
	public float RateOverDistance { get; set; } = 3.5f;

	[Property, Group( "Dynamics" )]
	public float MinSlipThreshold { get; set; } = 130f;

	[Property, Group( "Dynamics" ), Range( 0f, 2f )]
	public float FrontSmokeDensity { get; set; } = 0.55f;

	[Property, Group( "Dynamics" ), Range( 0f, 2f )]
	public float RearSmokeDensity { get; set; } = 1.3f;

	[Property, Group( "Dynamics" ), Range( 0.2f, 1f )]
	public float FrontSmokeSize { get; set; } = 0.7f;

	[Property, Group( "Dynamics" )]
	public float FrontSmokeOutwardSpeed { get; set; } = 45f;

	[Property, Group( "Dynamics" )]
	public float FrontSmokeOutwardOffset { get; set; } = 8f;

	[Property, Group( "Dynamics" )]
	public float Drag { get; set; } = 2.2f;

	private float _minLifetime = 0.9f;
	private float _maxLifetime = 1.5f;
	private float _updraft = 18f;

	[Property, Group( "Dynamics" )]
	public float MinLifetime
	{
		get => _minLifetime;
		set => _minLifetime = Math.Clamp( value, 0.4f, 2.0f );
	}

	[Property, Group( "Dynamics" )]
	public float MaxLifetime
	{
		get => _maxLifetime;
		set => _maxLifetime = Math.Clamp( value, 0.6f, 2.5f );
	}

	[Property, Group( "Dynamics" )]
	public float Updraft
	{
		get => _updraft;
		set => _updraft = Math.Clamp( value, 0f, 35f );
	}

	[Property, Group( "Weather & Airflow" )]
	public float WindDrift { get; set; } = 0.65f;

	[Property, Group( "Weather & Airflow" )]
	public float WakeSuction { get; set; } = 0.45f;

	[Property, Group( "Weather & Airflow" )]
	public float WakeDistance { get; set; } = 380f;

	[Property, Group( "Weather & Airflow" )]
	public bool EnableWetSuppression { get; set; } = true;

	[Property, Group( "Weather & Airflow" )]
	public float WetSuppressionStart { get; set; } = 0.05f;

	[Property, Group( "Weather & Airflow" )]
	public float WetSuppressionEnd { get; set; } = 0.35f;

	/// <summary>How much of the smoke loose ground (gravel, dirt, sand, mud, grass, snow) removes, 0..1. 1 is none at all.</summary>
	[Property, Group( "Ground" ), Range( 0f, 1f )]
	public float LooseSuppression { get; set; } = 0.85f;

	static readonly string[] LooseNames = { "gravel", "dirt", "sand", "mud", "grass", "snow" };

	static bool IsLooseSurface( string surfaceName )
	{
		if ( string.IsNullOrEmpty( surfaceName ) )
			return false;
		foreach ( var name in LooseNames )
			if ( surfaceName.Contains( name, StringComparison.OrdinalIgnoreCase ) )
				return true;
		return false;
	}

	[Property, Group( "Ground" )]
	public bool GroundClamping { get; set; } = true;

	[Property, Group( "Ground" )]
	public float GroundClearance { get; set; } = 3f;

	struct SmokePuff
	{
		public GameObject Object;
		public ModelRenderer Renderer;
		public Vector3 Velocity;
		public bool IsActive;
		public bool IsVortex;
		public float Age;
		public float Lifetime;
		public float StartScale;
		public float EndScale;
		public float Intensity;

		// Wheel tracking for radial cylindrical wrapping
		public Vector3 WheelCenter;
		public Vector3 WheelAxis;
		public float TireRadius;
		public float TireWidth;
		public float GroundZ;
	}

	const int PoolCapacity = 200;
	SmokePuff[] pool;
	int poolHead;
	GameObject smokeRoot;

	float[] spawnAccumulators = new float[4];

	protected override void OnStart()
	{
		pool = new SmokePuff[PoolCapacity];
		poolHead = 0;

		// Decouple smoke from car hierarchy: puffs must remain stationary in world space,
		// never rotating or shifting with car chassis movements.
		smokeRoot = Scene.CreateObject();
		smokeRoot.Name = $"{GameObject?.Name ?? "Car"}_TireSmokePool";
		smokeRoot.Tags.Add( "particles" );   // the puffs under it inherit it: left out of the envmap probes' pictures
		smokeRoot.WorldPosition = Vector3.Zero;
		smokeRoot.WorldRotation = Rotation.Identity;

		for ( int i = 0; i < PoolCapacity; i++ )
		{
			var go = new GameObject( smokeRoot, false, $"puff_{i}" );
			var mr = go.AddComponent<ModelRenderer>();
			mr.Model = PuffModel ?? Model.Load( "models/weather/smoke_puff.vmdl" );
			mr.RenderType = ModelRenderer.ShadowRenderType.Off;
			mr.Tint = SmokeTint.WithAlpha( 0f );

			pool[i] = new SmokePuff
			{
				Object = go,
				Renderer = mr,
				IsActive = false
			};
		}
	}

	protected override void OnDestroy()
	{
		if ( smokeRoot.IsValid() )
		{
			smokeRoot.Destroy();
			smokeRoot = null;
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( Car is null || pool is null )
			return;

		UpdateWheelSpawning( 0, Car.FrontAxle, Car.FrontAxle.Left );
		UpdateWheelSpawning( 1, Car.FrontAxle, Car.FrontAxle.Right );
		UpdateWheelSpawning( 2, Car.RearAxle, Car.RearAxle.Left );
		UpdateWheelSpawning( 3, Car.RearAxle, Car.RearAxle.Right );
	}

	void UpdateWheelSpawning( int index, CarAxle axle, WheelState wheel )
	{
		if ( axle is null || wheel is null )
			return;
		if ( wheel.TireDetached )
		{
			spawnAccumulators[index] = 0f;
			return;
		}

		if ( !wheel.IsGrounded || !wheel.IsSlipping )
		{
			spawnAccumulators[index] = 0f;
			return;
		}

		// Check road wetness from weather controller / scene attributes
		var attrs = Scene?.RenderAttributes;
		float wetness = attrs?.GetFloat( "Wetness" ) ?? 0f;

		float wetFactor = 1f;
		if ( EnableWetSuppression && wetness > WetSuppressionStart )
		{
			wetFactor = MathX.LerpInverse( wetness, WetSuppressionEnd, WetSuppressionStart ).Clamp( 0f, 1f );
			if ( wetFactor <= 0.001f )
			{
				spawnAccumulators[index] = 0f;
				return;
			}
		}

		// Loose ground (gravel, dirt, sand...) throws dust, not rubber smoke: the host game's wheel dust replaces it.
		if ( LooseSuppression > 0f && IsLooseSurface( wheel.SurfaceName ) )
		{
			wetFactor *= 1f - Math.Clamp( LooseSuppression, 0f, 1f );
			if ( wetFactor <= 0.001f )
			{
				spawnAccumulators[index] = 0f;
				return;
			}
		}

		var carVel = Car.Rigidbody?.Velocity ?? Vector3.Zero;
		var axleAxis = wheel.ContactRight.Length > 0.1f ? wheel.ContactRight.Normal : Car.WorldRotation.Right;
		var wheelFwd = Vector3.Cross( axleAxis, wheel.HitNormal ).Normal;

		// Calculate true physical slip magnitude at contact patch
		float latSpeed = Vector3.Dot( carVel, axleAxis );
		float latSlip = MathF.Abs( latSpeed );
		float spinSlip = MathF.Abs( wheel.FreeSpin );
		float slipMag = MathF.Sqrt( latSlip * latSlip + spinSlip * spinSlip );

		// Do not emit smoke for minor roll/steer friction - only real slides and burnouts smoke
		if ( slipMag < MinSlipThreshold )
		{
			spawnAccumulators[index] = 0f;
			return;
		}

		// Normalized slip intensity [0..1]
		float slipIntensity = MathX.Clamp( ( slipMag - MinSlipThreshold ) / 350f, 0.15f, 1f );

		// Scaled rate: only ramps up during deep drift or hard burnout, scaled by wetness factor
		float speedUnits = carVel.Length;
		bool isFront = axle == Car.FrontAxle;
		float density = MathF.Max( 0f, isFront ? FrontSmokeDensity : RearSmokeDensity );
		float currentRate = slipIntensity * ( EmitRate + ( speedUnits / 150f ) * RateOverDistance ) * wetFactor * density;
		spawnAccumulators[index] += currentRate * Time.Delta;

		int toSpawn = (int)spawnAccumulators[index];
		spawnAccumulators[index] -= toSpawn;

		for ( int s = 0; s < toSpawn; s++ )
		{
			SpawnPuff( axle, wheel, carVel, wheelFwd, axleAxis, slipIntensity, spinSlip, latSlip, latSpeed, wetFactor, isFront, density );
		}
	}

	void SpawnPuff( CarAxle axle, WheelState wheel, Vector3 carVel, Vector3 wheelFwd, Vector3 axleAxis, float slipIntensity, float spinSlip, float latSlip, float latSpeed, float wetFactor, bool isFront, float density )
	{
		int puffIndex = poolHead;
		poolHead = ( poolHead + 1 ) % PoolCapacity;

		ref var puff = ref pool[puffIndex];
		puff.IsActive = true;
		puff.Age = 0f;
		puff.Lifetime = Random.Shared.Float( MinLifetime, MaxLifetime );
		var sizeScale = isFront ? Math.Clamp( FrontSmokeSize, 0.2f, 1f ) : 1f;
		puff.StartScale = PuffStartScale * sizeScale * Random.Shared.Float( 0.85f, 1.2f );
		puff.EndScale = PuffEndScale * sizeScale * Random.Shared.Float( 0.9f, 1.25f ) * MathX.Lerp( 0.80f, 1.15f, slipIntensity );
		puff.Intensity = slipIntensity * wetFactor * density;
		puff.GroundZ = wheel.HitPosition.z;

		var wheelCenter = wheel.WheelObject?.WorldPosition ?? ( wheel.HitPosition + wheel.HitNormal * axle.WheelRadius );
		var outward = Vector3.Zero;
		if ( isFront )
		{
			var carRight = Car.WorldRotation.Right;
			var side = Vector3.Dot( wheelCenter - Car.WorldPosition, carRight ) >= 0f ? 1f : -1f;
			outward = carRight * side;
		}
		puff.WheelCenter = wheelCenter;
		puff.WheelAxis = axleAxis;
		puff.TireRadius = axle.WheelRadius;
		puff.TireWidth = axle.WheelWidth;

		// 80% rearward contact patch ejection vs 20% wheel boundary vortex
		bool isVortex = Random.Shared.NextSingle() < 0.20f;
		puff.IsVortex = isVortex;

		if ( isVortex )
		{
			// Spawn along the tire tread surface
			float theta = Random.Shared.NextSingle() * MathF.Tau;
			float widthOffset = ( Random.Shared.NextSingle() - 0.5f ) * axle.WheelWidth * 0.8f;

			var localPos = wheelFwd * ( MathF.Cos( theta ) * axle.WheelRadius )
			             + wheel.HitNormal * ( MathF.Sin( theta ) * axle.WheelRadius )
			             + axleAxis * widthOffset;

			puff.Object.WorldPosition = wheelCenter + localPos + outward * ( isFront ? FrontSmokeOutwardOffset : 0f );

			// Boundary vortex velocity: light tangential fling, mostly remaining at the wheel wake
			float wheelLinearSpeed = wheel.SurfaceSpeed( Car.CurrentGear );
			float omega = wheelLinearSpeed / MathF.Max( axle.WheelRadius, 1f );
			var rel = puff.Object.WorldPosition - wheelCenter;
			var radial = ( rel - axleAxis * Vector3.Dot( rel, axleAxis ) ).Normal;

			var tangVel = Vector3.Cross( axleAxis * omega, rel ) * 0.15f;
			var centVel = radial * Math.Clamp( omega * omega * axle.WheelRadius * 0.002f, 0f, 40f ) * 0.1f;

			puff.Velocity = tangVel + centVel - carVel * 0.10f + outward * ( isFront ? FrontSmokeOutwardSpeed : 0f );
		}
		else
		{
			// Contact patch ejection behind the tire
			float widthOffset = ( Random.Shared.NextSingle() - 0.5f ) * axle.WheelWidth * 0.85f;
			var baseSpawnPos = wheel.HitPosition + wheel.HitNormal * 2.5f + axleAxis * widthOffset - wheelFwd * 6f
				+ outward * ( isFront ? FrontSmokeOutwardOffset : 0f );
			puff.Object.WorldPosition = baseSpawnPos;

			// Particles shoot rearward from tread friction (-wheelFwd), with lateral component from drift slide
			var ejectDir = -wheelFwd * ( 0.6f + spinSlip * 0.001f )
			             - axleAxis * ( MathF.Sign( latSpeed ) * ( latSlip * 0.001f ) )
			             - carVel.Normal * 0.2f
			             + outward * ( isFront ? 0.45f : 0f );

			var dir = ejectDir.Length > 0.01f ? ejectDir.Normal : -wheelFwd;
			float coneAngle = MathX.DegreeToRadian( 20f );
			float ejectSpeed = Math.Clamp( 20f + spinSlip * 0.12f + latSlip * 0.15f, 25f, 120f );

			puff.Velocity = SampleCone( dir, coneAngle ) * ejectSpeed + outward * ( isFront ? FrontSmokeOutwardSpeed : 0f );
		}

		puff.Object.WorldRotation = Rotation.Random;
		puff.Object.WorldScale = puff.StartScale;

		var currentTint = wetFactor < 0.95f
			? Color.Lerp( SmokeTint, new Color( 0.93f, 0.95f, 0.98f ), ( 1f - wetFactor ) * 0.7f )
			: SmokeTint;
		puff.Renderer.Tint = currentTint.WithAlpha( 0.02f );
		puff.Object.Enabled = true;
	}

	protected override void OnUpdate()
	{
		if ( pool is null )
			return;

		float dt = Time.Delta;

		var attrs = Scene?.RenderAttributes;
		var wind = attrs?.GetVector( "WeatherWind" ) ?? Vector3.Zero;

		var carPos = Car?.WorldPosition ?? Vector3.Zero;
		var carFwd = Car?.WorldRotation.Forward ?? Vector3.Forward;
		var carVel = Car?.Rigidbody?.Velocity ?? Vector3.Zero;
		float carSpeed = carVel.Length;

		for ( int i = 0; i < PoolCapacity; i++ )
		{
			ref var puff = ref pool[i];
			if ( !puff.IsActive )
				continue;

			puff.Age += dt;
			if ( puff.Age >= puff.Lifetime )
			{
				puff.IsActive = false;
				puff.Object.Enabled = false;
				continue;
			}

			float t = puff.Age / puff.Lifetime;

			// Buoyancy: hot tire smoke lifts faster initially, easing as it cools
			float buoyancy = MathX.Lerp( 1.45f, 0.45f, t );
			puff.Velocity += Vector3.Up * ( Updraft * buoyancy * dt );

			// Atmospheric wind coupling: live puffs drift with the weather
			puff.Velocity += wind * ( WindDrift * dt );

			// Vehicle aerodynamic slipstream & diffuser suction wake
			if ( carSpeed > 100f )
			{
				var toPuff = puff.Object.WorldPosition - carPos;
				float distBehind = -Vector3.Dot( toPuff, carFwd );

				if ( distBehind > 10f && distBehind < WakeDistance )
				{
					var lateralOffset = toPuff + carFwd * distBehind;
					float lateralDist = lateralOffset.Length;
					float wakeRadius = 60f + ( distBehind / WakeDistance ) * 120f;

					if ( lateralDist < wakeRadius )
					{
						float distFactor = 1f - ( distBehind / WakeDistance );
						float latFactor = 1f - ( lateralDist / wakeRadius );
						float wakeInfluence = distFactor * latFactor;

						// Forward pull in the low-pressure suction cavity
						puff.Velocity += carVel * ( wakeInfluence * WakeSuction * dt * 2.2f );

						// Outward expansion from diffuser vortices
						if ( lateralDist > 1f )
						{
							var outwardDir = lateralOffset.Normal;
							puff.Velocity += outwardDir * ( wakeInfluence * 45f * dt );
						}
					}
				}
			}

			// Air drag deceleration: smoke halts relative to ambient air
			puff.Velocity = Vector3.Lerp( puff.Velocity, Vector3.Zero, Drag * dt );

			// Wheel cylinder wrapping: push vortex particles out of tire mesh
			if ( puff.IsVortex && t < 0.35f )
			{
				var rel = puff.Object.WorldPosition - puff.WheelCenter;
				var axial = puff.WheelAxis * Vector3.Dot( rel, puff.WheelAxis );
				var radial = rel - axial;
				float r = radial.Length;
				float safeRadius = puff.TireRadius + 1.8f;

				if ( r < safeRadius && MathF.Abs( Vector3.Dot( rel, puff.WheelAxis ) ) < puff.TireWidth * 0.65f )
				{
					var rNorm = radial.Normal;
					puff.Object.WorldPosition = puff.WheelCenter + axial + rNorm * safeRadius;
					float vRad = Vector3.Dot( puff.Velocity, rNorm );
					if ( vRad < 0f )
						puff.Velocity -= rNorm * vRad * 1.4f;
				}
			}

			// Integrate movement in world space
			puff.Object.WorldPosition += puff.Velocity * dt;

			// Ground clamping / surface deflection: smoke hugs the road plane without clipping
			if ( GroundClamping )
			{
				float floorZ = puff.GroundZ + GroundClearance;
				if ( puff.Object.WorldPosition.z < floorZ )
				{
					var p = puff.Object.WorldPosition;
					p.z = floorZ;
					puff.Object.WorldPosition = p;

					if ( puff.Velocity.z < 0f )
						puff.Velocity = new Vector3( puff.Velocity.x * 1.05f, puff.Velocity.y * 1.05f, MathF.Abs( puff.Velocity.z ) * 0.15f + 4f );
				}
			}

			// Tumble rotation
			puff.Object.WorldRotation *= Rotation.FromAxis( Vector3.Up, 35f * dt );

			// Billow expansion curve: smooth natural puff growth
			float scaleFactor = MathF.Sin( Math.Clamp( t * MathF.PI * 0.60f, 0f, MathF.PI * 0.5f ) );
			puff.Object.WorldScale = MathX.Lerp( puff.StartScale, puff.EndScale, scaleFactor );

			// Density fade: quick fade-in, long atmospheric fade-out, scaled by slip intensity
			float fadeIn = Math.Clamp( t / 0.15f, 0f, 1f );
			float fadeOut = Math.Clamp( ( 1f - t ) / 0.65f, 0f, 1f );
			float alpha = fadeIn * fadeOut * 0.42f * puff.Intensity;

			puff.Renderer.Tint = puff.Renderer.Tint.WithAlpha( alpha );
		}
	}

	static Vector3 SampleCone( Vector3 dir, float halfAngleRad )
	{
		float cosT = MathF.Cos( halfAngleRad );
		float u = Random.Shared.NextSingle();
		float phi = Random.Shared.NextSingle() * MathF.Tau;
		float cosA = 1f - u * ( 1f - cosT );
		float sinA = MathF.Sqrt( MathF.Max( 0f, 1f - cosA * cosA ) );

		var up = MathF.Abs( dir.z ) < 0.95f ? Vector3.Up : Vector3.Right;
		var tangent = Vector3.Cross( dir, up ).Normal;
		var bitan = Vector3.Cross( dir, tangent );

		return dir * cosA + ( tangent * MathF.Cos( phi ) + bitan * MathF.Sin( phi ) ) * sinA;
	}
}
