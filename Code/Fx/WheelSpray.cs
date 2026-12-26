using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Wet-road wheel spray and drift rooster-tail plumes across every <see cref="Car"/> in the scene.
/// Issues batched <see cref="Graphics.DrawModelInstanced"/> calls via a single <see cref="SceneCustomObject"/>
/// for both water droplets and a softer rain mist layer, tracking emission credit per car and per wheel.
/// </summary>
[Title( "Wheel Spray" )]
[Category( "Weather" )]
[Icon( "water" )]
public sealed class WheelSpray : Component
{
	/// <summary>
	/// Optional host puddle sampler: <c>(scene, hitPosition, hitNormal, wetness) => puddleDepth (0..1)</c>.
	/// When null, spray scales from road wetness alone.
	/// </summary>
	public static Func<Scene, Vector3, Vector3, float, float> PuddleSampler { get; set; }

	/// <summary>How wet the road is, 0..1. No water, no spray.</summary>
	[Property, Range( 0f, 1f )] public float Wetness { get; set; } = 0f;

	/// <summary>When true, also reads the scene's <c>Wetness</c> render attribute if higher than <see cref="Wetness"/>.</summary>
	[Property] public bool ReadSceneWetnessAttribute { get; set; } = true;

	/// <summary>Rain intensity, 0..1. Adds a soft mist layer among the water droplets.</summary>
	[Property, Range( 0f, 1f )] public float RainIntensity { get; set; }

	/// <summary>World wind, units/second. Live puffs stream downwind.</summary>
	public Vector3 Wind { get; set; }

	/// <summary>How much of the wind the airborne mist picks up. Under 1 - a puff is heavier than air.</summary>
	[Property, Range( 0f, 1f ), Group( "Spray" )] public float WindDrift { get; set; } = 0.6f;

	/// <summary>Puffs alive at once across every car in the scene.</summary>
	[Property, Group( "Spray" )] public int MaxPuffs { get; set; } = 900;

	/// <summary>New puffs per second from one wheel at full speed and full wetness.</summary>
	[Property, Group( "Spray" )] public float RatePerWheel { get; set; } = 55f;

	/// <summary>Below this wheel speed nothing is thrown, in units/second. ~350 is about 30 km/h.</summary>
	[Property, Group( "Spray" )] public float MinSpeed { get; set; } = 350f;

	/// <summary>Wheel speed at which spray is at full rate, in units/second. ~2000 is about 180 km/h.</summary>
	[Property, Group( "Spray" )] public float FullSpeed { get; set; } = 2000f;

	/// <summary>How long one droplet puff lives, in seconds.</summary>
	[Property, Group( "Spray" )] public float Life { get; set; } = 0.55f;

	/// <summary>How wide a droplet puff opens to, in metres.</summary>
	[Property, Group( "Spray" )] public float Size { get; set; } = 0.55f;

	/// <summary>Soft mist puffs per droplet in full rain.</summary>
	[Property, Range( 0f, 2f ), Group( "Spray" )] public float MistPerDrop { get; set; } = 0.75f;

	/// <summary>Size of the soft mist cloud, in metres.</summary>
	[Property, Range( 0.05f, 2f ), Group( "Spray" )] public float MistSize { get; set; } = 0.38f;

	/// <summary>Lifetime of the soft mist layer, in seconds.</summary>
	[Property, Range( 0.05f, 1f ), Group( "Spray" )] public float MistLife { get; set; } = 0.28f;

	/// <summary>Size multiplier for all spray from the front axle.</summary>
	[Property, Range( 0.2f, 1f ), Group( "Spray" )] public float FrontSize { get; set; } = 0.72f;

	/// <summary>How much of the wheel's speed the puff keeps backwards.</summary>
	[Property, Range( 0f, 1f ), Group( "Spray" )] public float Throwback { get; set; } = 0.35f;

	/// <summary>Multiplier for lateral spray deflection when the tire slides sideways (wet drift rooster tail).</summary>
	[Property, Range( 0f, 2f ), Group( "Spray" )] public float DriftRoosterTail { get; set; } = 0.85f;

	/// <summary>How much free wheelspin (burnouts, standing wet launches) contributes to throwing spray.</summary>
	[Property, Range( 0f, 1.5f ), Group( "Spray" )] public float WheelSpinBoost { get; set; } = 0.5f;

	/// <summary>Only cars within this distance of the camera throw spray, in units.</summary>
	[Property, Group( "Spray" )] public float DrawDistance { get; set; } = 6000f;

	/// <summary>Puffs closer than this to the camera are culled so chase-camera lenses stay clear, in units.</summary>
	[Property, Group( "Spray" )] public float NearCut { get; set; } = 190f;

	/// <summary>Tag applied to the instanced spray renderer so envmap probes can skip particles.</summary>
	[Property, Group( "Rendering" )] public string IgnoreEnvmapTag { get; set; } = "envmap_ignore_particles";

	/// <summary>Optional droplet billboard model path.</summary>
	[Property, Group( "Rendering" )] public string DropletModelPath { get; set; } = "models/weather/rain_streak.vmdl";

	/// <summary>Optional mist puff model path.</summary>
	[Property, Group( "Rendering" )] public string MistModelPath { get; set; } = "models/weather/smoke_puff.vmdl";

	/// <summary>How many puffs are alive. Read-only, for the inspector.</summary>
	[Property] public int LivePuffs => live;

	Model card;
	Model mistModel;
	SceneCustomObject renderer;

	Vector3[] pos = Array.Empty<Vector3>();
	Vector3[] vel = Array.Empty<Vector3>();
	float[] born = Array.Empty<float>();
	float[] seed = Array.Empty<float>();
	float[] life = Array.Empty<float>();
	bool[] mist = Array.Empty<bool>();
	bool[] front = Array.Empty<bool>();
	float[] scale = Array.Empty<float>();
	int cursor;
	int live;
	bool paused;

	struct CarEmitter
	{
		public Car Car;
		public float FrontLeft, FrontRight, RearLeft, RearRight;
	}

	readonly List<CarEmitter> cars = new();
	readonly List<CarEmitter> lookupCars = new();
	TimeUntil nextCarLookup;

	Transform[] scratch = Array.Empty<Transform>();
	Transform[] mistScratch = Array.Empty<Transform>();

	uint scatter = 0x1D2C3B4A;

	float NextFloat()
	{
		scatter ^= scatter << 13;
		scatter ^= scatter >> 17;
		scatter ^= scatter << 5;
		return (scatter & 0xFFFFFF) / (float)0x1000000;
	}

	void RefreshCars()
	{
		if ( !nextCarLookup )
			return;

		nextCarLookup = 1f;
		lookupCars.Clear();
		foreach ( var car in Scene.GetAllComponents<Car>() )
		{
			var emitter = new CarEmitter { Car = car };
			for ( int i = 0; i < cars.Count; i++ )
			{
				if ( cars[i].Car == car )
				{
					emitter = cars[i];
					break;
				}
			}
			lookupCars.Add( emitter );
		}
		cars.Clear();
		cars.AddRange( lookupCars );
	}

	protected override void OnEnabled()
	{
		card = string.IsNullOrWhiteSpace( DropletModelPath ) ? null : Model.Load( DropletModelPath );
		mistModel = string.IsNullOrWhiteSpace( MistModelPath ) ? null : Model.Load( MistModelPath );

		renderer = new SceneCustomObject( Scene.SceneWorld )
		{
			RenderOverride = Render,
			Bounds = BBox.FromPositionAndSize( Vector3.Zero, 1_000_000f ),
		};
		if ( !string.IsNullOrWhiteSpace( IgnoreEnvmapTag ) )
			renderer.Tags.Add( IgnoreEnvmapTag );

		Reallocate();
	}

	protected override void OnDisabled()
	{
		renderer?.Delete();
		renderer = null;
	}

	void Reallocate()
	{
		var want = Math.Max( 1, MaxPuffs );
		if ( pos.Length == want )
			return;

		pos = new Vector3[want];
		vel = new Vector3[want];
		born = new float[want];
		seed = new float[want];
		life = new float[want];
		mist = new bool[want];
		front = new bool[want];
		scale = new float[want];
		scratch = new Transform[want];
		mistScratch = new Transform[want];

		Array.Fill( born, -1000f );
	}

	protected override void OnUpdate()
	{
		if ( Backfire.IsScenePaused?.Invoke( Scene ) == true )
		{
			if ( !paused )
			{
				paused = true;
				Array.Fill( born, float.NegativeInfinity );
				live = 0;
				cars.Clear();
				lookupCars.Clear();
				nextCarLookup = 0f;
			}
			return;
		}
		paused = false;

		Reallocate();
		RefreshCars();

		var sceneWet = ReadSceneWetnessAttribute ? (Scene?.RenderAttributes?.GetFloat( "Wetness" ) ?? 0f) : 0f;
		var wet = MathF.Max( Wetness, sceneWet ).Clamp( 0f, 1f );
		var rain = RainIntensity.Clamp( 0f, 1f );
		var dt = Time.Delta;

		Advance( dt );

		if ( wet <= 0.05f )
			return;

		var camera = Scene.Camera;
		if ( !camera.IsValid() )
			return;

		var eye = camera.WorldPosition;
		var far2 = DrawDistance * DrawDistance;

		for ( int i = 0; i < cars.Count; i++ )
		{
			var emitter = cars[i];
			var car = emitter.Car;
			if ( !car.IsValid() )
				continue;

			if ( car.WorldPosition.DistanceSquared( eye ) > far2 )
				continue;

			Emit( car, car.FrontAxle, true, wet, rain, dt, ref emitter.FrontLeft, ref emitter.FrontRight );
			Emit( car, car.RearAxle, false, wet, rain, dt, ref emitter.RearLeft, ref emitter.RearRight );
			cars[i] = emitter;
		}
	}

	void Emit( Car car, CarAxle axle, bool isFront, float wet, float rain, float dt, ref float leftCredit, ref float rightCredit )
	{
		if ( axle is null )
			return;

		Throw( car, axle, axle.Left, isFront, wet, rain, dt, ref leftCredit );
		Throw( car, axle, axle.Right, isFront, wet, rain, dt, ref rightCredit );
	}

	/// <summary>Spawn this wheel's share of puffs for the frame, including wet drift rooster tails and burnout wheelspin.</summary>
	void Throw( Car car, CarAxle axle, WheelState wheel, bool isFront, float wet, float rain, float dt, ref float credit )
	{
		if ( wheel is null || !wheel.IsGrounded )
			return;

		var wheelVel = car.Rigidbody.IsValid() ? car.Rigidbody.GetVelocityAtPoint( wheel.HitPosition ) : Vector3.Zero;
		var latSpeed = Vector3.Dot( wheelVel, wheel.ContactRight );
		var spinSpeed = MathF.Abs( wheel.ForwardSpeed + wheel.FreeSpin * WheelSpinBoost );
		var latSpeedAbs = MathF.Abs( latSpeed );
		var effectiveSpeed = MathF.Sqrt( spinSpeed * spinSpeed + latSpeedAbs * latSpeedAbs );

		if ( effectiveSpeed < MinSpeed )
			return;

		var fast = MathX.LerpInverse( effectiveSpeed, MinSpeed, MathF.Max( MinSpeed + 1f, FullSpeed ) ).Clamp( 0f, 1f );

		var puddle = PuddleSampler is not null
			? Math.Clamp( PuddleSampler( Scene, wheel.HitPosition, wheel.HitNormal, wet ), 0f, 1f )
			: 0f;

		var slideMultiplier = 1f + (axle?.SlideFactor ?? 0f) * 0.65f;
		var puffScale = 1f + puddle * 0.45f;
		var velocityBoost = 1f + puddle * 0.3f;
		credit += RatePerWheel * fast * wet * (1f + puddle * 1.5f) * slideMultiplier * dt;

		var spawn = (int)credit;
		if ( spawn <= 0 )
			return;

		credit -= spawn;
		spawn = Math.Min( spawn, 10 );   // never let one long frame empty the pool into a single wheel

		// Backwards along the wheel's travel, and up: the sheet a tyre peels off the road goes over the arch.
		var back = -wheel.ContactRight.Cross( wheel.HitNormal ).Normal;
		if ( back.LengthSquared < 0.01f )
			back = Vector3.Backward;

		if ( wheel.ForwardSpeed < 0f && MathF.Abs( wheel.ForwardSpeed ) > MathF.Abs( wheel.FreeSpin ) )
			back = -back;

		var carRight = car.WorldRotation.Right;
		var side = Vector3.Dot( wheel.HitPosition - car.WorldPosition, carRight ) >= 0f ? 1f : -1f;
		var outward = carRight * side;

		// Lateral rooster-tail boost when sliding sideways across wet pavement.
		var roosterBoost = 1f + MathF.Min( latSpeedAbs / 400f, 1.6f );
		var wheelWidth = axle?.WheelWidth ?? 8f;

		for ( int n = 0; n < spawn; n++ )
		{
			Spawn( wheel, back, outward, spinSpeed, effectiveSpeed, latSpeed, latSpeedAbs, roosterBoost, wheelWidth, isFront, puffScale, velocityBoost, isMist: false );
			if ( rain > 0.02f && NextFloat() < Math.Clamp( MistPerDrop * rain, 0f, 1f ) )
				Spawn( wheel, back, outward, spinSpeed, effectiveSpeed, latSpeed, latSpeedAbs, roosterBoost, wheelWidth, isFront, puffScale, velocityBoost, isMist: true );
		}
	}

	void Spawn(
		WheelState wheel,
		Vector3 back,
		Vector3 outward,
		float spinSpeed,
		float effectiveSpeed,
		float latSpeed,
		float latSpeedAbs,
		float roosterBoost,
		float wheelWidth,
		bool isFront,
		float puffScale,
		float velocityBoost,
		bool isMist )
	{
		cursor = (cursor + 1) % pos.Length;

		var jitterUp = (0.5f + NextFloat() * 0.9f) * (isMist ? 1f : roosterBoost);
		var sidewaysSpread = (NextFloat() * 2f - 1f) * (0.25f + MathF.Min( latSpeedAbs / 600f, 0.65f ));
		var widthOffset = (NextFloat() * 2f - 1f) * (wheelWidth * 0.45f);
		var sideOffset = outward * (isMist ? 10f + NextFloat() * 12f : 2f + NextFloat() * 5f);

		pos[cursor] = wheel.HitPosition
			+ wheel.HitNormal * (4f + NextFloat() * 6f)
			+ wheel.ContactRight * widthOffset
			+ sideOffset;

		vel[cursor] = back * (spinSpeed * Throwback * (isMist ? 0.3f : 0.6f + NextFloat() * 0.6f))
			+ wheel.HitNormal * (effectiveSpeed * (isMist ? 0.04f : 0.10f * jitterUp) * velocityBoost)
			+ outward * ((isMist ? 30f + effectiveSpeed * 0.025f : effectiveSpeed * 0.02f) * velocityBoost)
			+ wheel.ContactRight * (latSpeed * DriftRoosterTail * (isMist ? 0.25f : 0.4f + NextFloat() * 0.5f) + effectiveSpeed * sidewaysSpread * (isMist ? 0.06f : 0.18f));

		born[cursor] = Time.Now;
		seed[cursor] = NextFloat();
		life[cursor] = isMist ? Math.Clamp( MistLife, 0.05f, 1f ) : MathF.Max( 0.05f, Life );
		mist[cursor] = isMist;
		front[cursor] = isFront;
		scale[cursor] = puffScale;
	}

	/// <summary>Move every live puff. Spray slows in air fast - it is water, not smoke.</summary>
	void Advance( float dt )
	{
		live = 0;
		var drag = MathF.Exp( -3.5f * dt );
		var windStep = Wind * (WindDrift * dt);

		for ( int i = 0; i < pos.Length; i++ )
		{
			var age = Time.Now - born[i];
			if ( age < 0f || age > life[i] )
				continue;

			vel[i] *= drag;
			vel[i] += Vector3.Down * 400f * dt;
			vel[i] += windStep;
			pos[i] += vel[i] * dt;
			live++;
		}
	}

	void Render( SceneObject _ )
	{
		if ( (!card.IsValid() && !mistModel.IsValid()) || live <= 0 )
			return;

		var camera = Scene.Camera;
		if ( !camera.IsValid() )
			return;

		var eye = camera.WorldPosition;
		var near2 = NearCut * NearCut;
		var count = 0;
		var mistCount = 0;

		for ( int i = 0; i < pos.Length; i++ )
		{
			var age = Time.Now - born[i];
			if ( age < 0f || age > life[i] )
				continue;

			if ( pos[i].DistanceSquared( eye ) < near2 )
				continue;

			var t = age / life[i];

			var open = MathF.Sqrt( t );
			var close = t < 0.55f ? 1f : 1f - (t - 0.55f) / 0.45f;
			var sizeScale = front[i] ? Math.Clamp( FrontSize, 0.2f, 1f ) : 1f;
			var size = (mist[i] ? MistSize : Size) * sizeScale * (0.35f + open * 0.9f) * close * (0.7f + seed[i] * 0.6f) * scale[i];
			if ( size <= 0.002f )
				continue;

			var toCam = eye - pos[i];
			toCam.z = 0f;
			if ( toCam.LengthSquared < 0.001f )
				toCam = Vector3.Forward;

			var yaw = MathF.Atan2( toCam.y, toCam.x ).RadianToDegree() - 90f;

			var transform = new Transform(
				pos[i],
				Rotation.FromYaw( yaw ),
				new Vector3( size, mist[i] ? 0.7f : 1f, size * (mist[i] ? 0.9f : 0.62f) ) );
			if ( mist[i] ) mistScratch[mistCount++] = transform;
			else scratch[count++] = transform;
		}

		if ( count > 0 && card.IsValid() )
			Graphics.DrawModelInstanced( card, scratch.AsSpan( 0, count ) );
		if ( mistCount > 0 && mistModel.IsValid() )
			Graphics.DrawModelInstanced( mistModel, mistScratch.AsSpan( 0, mistCount ) );
	}
}
