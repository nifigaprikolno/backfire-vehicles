using System;
using Sandbox;

/// <summary>
/// Central pooled burst-particle emitter system for surface dust, debris puffs, and shattering glass bursts.
/// Keeps a bounded pool of emitters so collisions and multi-car traffic never exceed the particle budget.
///
/// Quality: <c>backfire_fx 0..3</c>. 0 is off, 1 low, 2 normal, 3 high (scales particle count only).
/// </summary>
public sealed class FxSystem : GameObjectSystem<FxSystem>
{
	/// <summary>Effects quality, 0 off .. 3 high.</summary>
	[ConVar( "backfire_fx", Help = "Impact and dust effects quality: 0 off, 1 low, 2 normal, 3 high" )]
	public static int Quality { get; set; } = 2;

	/// <summary>Tag applied to pooled FX holders so scene reflection probes can ignore particles.</summary>
	[Property] public string IgnoreEnvmapTag { get; set; } = "envmap_ignore_particles";

	const int PoolSize = 12;
	const float DrawDistance = 9000f;

	GameObject[] holders;
	ParticleEffect[] effects;
	ParticleConeEmitter[] emitters;
	ParticleSpriteRenderer[] sprites;
	TimeSince[] since;
	float[] life;
	int next;

	Texture puffTexture;
	Texture glassShardTexture;
	Sprite puffSprite;
	Sprite glassShardSprite;

	public FxSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 0, Tick, "FxSystem" );
	}

	/// <summary>Count multiplier for the current quality level.</summary>
	public static float QualityScale => Quality switch { <= 0 => 0f, 1 => 0.5f, 2 => 1f, _ => 1.6f };

	/// <summary>
	/// A cloud of dust thrown from <paramref name="position"/> along <paramref name="direction"/>.
	/// <paramref name="speed"/> is units/second, <paramref name="amount"/> is a 0..1+ strength (severity).
	/// </summary>
	public void Puff( Vector3 position, Vector3 direction, SurfaceFx fx, float speed, float amount, float sizeScale = 1f )
	{
		if ( QualityScale <= 0f || fx.Density <= 0f || amount <= 0f )
			return;

		var cam = Scene.Camera;
		if ( cam.IsValid() && (cam.WorldPosition - position).LengthSquared > DrawDistance * DrawDistance )
			return;

		Build();
		if ( holders is null )
			return;

		var i = next % PoolSize;
		next++;

		var go = holders[i];
		var emitter = emitters[i];
		var effect = effects[i];
		if ( !go.IsValid() || !emitter.IsValid() || !effect.IsValid() )
			return;
		sprites[i].Sprite = puffSprite;
		emitter.ConeAngle = 55f;
		emitter.ConeNear = 1f;
		emitter.ConeFar = 24f;

		var dir = direction.LengthSquared > 0.01f ? direction.Normal : Vector3.Up;
		go.WorldPosition = position + dir * 4f;
		go.WorldRotation = Rotation.LookAt( dir );

		var strength = Math.Clamp( amount, 0.1f, 2f );
		var count = (int)MathF.Round( 14f * fx.Density * strength * QualityScale );
		if ( count <= 0 )
			return;

		var size = fx.Size * 40f * (0.6f + 0.5f * strength) * Math.Clamp( sizeScale, 0.1f, 2f );
		effect.Tint = fx.Dust.WithAlpha( 1f );
		effect.Alpha = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = fx.Dust.a, ConstantB = 0f };
		effect.Lifetime = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = fx.Life * 0.6f, ConstantB = fx.Life };
		effect.StartVelocity = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = speed * 0.1f, ConstantB = Math.Clamp( speed * 0.35f, 60f, 500f ) };
		effect.Scale = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = size * 0.5f, ConstantB = size };

		life[i] = fx.Life;
		emitter.Burst = count;
		go.Enabled = true;
		emitter.Enabled = true;
		since[i] = 0f;
	}

	/// <summary>A brief spray of bright, angular glints when a car window breaks.</summary>
	public void GlassBurst( Vector3 position, Vector3 direction, float strength = 1f )
	{
		if ( QualityScale <= 0f )
			return;

		var cam = Scene.Camera;
		if ( cam.IsValid() && (cam.WorldPosition - position).LengthSquared > DrawDistance * DrawDistance )
			return;

		Build();
		if ( holders is null )
			return;

		var i = next++ % PoolSize;
		var go = holders[i];
		var emitter = emitters[i];
		var effect = effects[i];
		if ( !go.IsValid() || !emitter.IsValid() || !effect.IsValid() )
			return;

		var dir = direction.LengthSquared > 0.01f ? direction.Normal : Vector3.Up;
		go.WorldPosition = position + dir * 1.5f;
		go.WorldRotation = Rotation.LookAt( dir );
		sprites[i].Sprite = glassShardSprite;

		var amount = Math.Clamp( strength, 0.25f, 2f ) * QualityScale;
		effect.Tint = new Color( 0.72f, 0.9f, 1f, 1f );
		effect.Alpha = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = 0.95f, ConstantB = 0f };
		effect.Lifetime = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = 0.45f, ConstantB = 1.1f };
		effect.StartVelocity = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = 90f * amount, ConstantB = 340f * amount };
		effect.Scale = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = 2.5f, ConstantB = 8f };

		life[i] = 1.1f;
		emitter.ConeAngle = 78f;
		emitter.ConeNear = 1f;
		emitter.ConeFar = 18f;
		emitter.Burst = 20f * amount;
		go.Enabled = true;
		emitter.Enabled = true;
		since[i] = 0f;
	}

	void Tick()
	{
		if ( emitters is null )
			return;

		for ( var i = 0; i < PoolSize; i++ )
		{
			if ( !emitters[i].IsValid() )
				continue;

			// The salvo is away after a frame or two; switch the emitter off so the next use re-triggers it.
			if ( emitters[i].Enabled && since[i] > 0.05f )
				emitters[i].Enabled = false;

			if ( holders[i].IsValid() && holders[i].Enabled && since[i] > life[i] + 0.5f )
				holders[i].Enabled = false;
		}
	}

	void Build()
	{
		if ( holders is not null )
			return;

		puffTexture ??= MakePuffTexture();
		glassShardTexture ??= MakeGlassShardTexture();
		puffSprite ??= Sprite.FromTexture( puffTexture );
		glassShardSprite ??= Sprite.FromTexture( glassShardTexture );

		holders = new GameObject[PoolSize];
		effects = new ParticleEffect[PoolSize];
		emitters = new ParticleConeEmitter[PoolSize];
		sprites = new ParticleSpriteRenderer[PoolSize];
		since = new TimeSince[PoolSize];
		life = new float[PoolSize];

		for ( var i = 0; i < PoolSize; i++ )
		{
			// Scene child, not parented to a car: the cloud belongs to the world once it is thrown.
			var go = new GameObject( false, "fx dust" ) { Flags = GameObjectFlags.NotSaved };
			if ( !string.IsNullOrWhiteSpace( IgnoreEnvmapTag ) )
				go.Tags.Add( IgnoreEnvmapTag );

			var fx = go.AddComponent<ParticleEffect>();
			fx.MaxParticles = 80;
			fx.Damping = 2.5f;
			fx.Force = true;
			fx.ForceDirection = new Vector3( 0f, 0f, 20f );   // dust drifts up a little, it does not fall
			fx.ForceScale = 1f;
			fx.Collision = false;
			fx.ApplyColor = true;
			fx.ApplyAlpha = true;
			fx.ApplyShape = true;

			var sprite = go.AddComponent<ParticleSpriteRenderer>();
			sprites[i] = sprite;
			sprite.Sprite = puffSprite;
			sprite.Shadows = false;
			sprite.Lighting = true;
			sprite.DepthFeather = 24f;
			sprite.Opaque = false;

			var emitter = go.AddComponent<ParticleConeEmitter>( false );
			emitter.ConeAngle = 55f;
			emitter.ConeNear = 1f;     // must not be zero, see CarSparks
			emitter.ConeFar = 24f;
			emitter.VelocityMultiplier = 1f;
			emitter.VelocityRandom = 0.5f;
			emitter.CenterBias = 0.2f;
			emitter.Rate = 0f;
			emitter.RateOverDistance = 0f;
			emitter.Loop = false;
			emitter.Burst = 0f;

			holders[i] = go;
			effects[i] = fx;
			emitters[i] = emitter;
			since[i] = 999f;
		}
	}

	/// <summary>A soft round puff with a ragged edge, drawn once in code so no texture asset is needed.</summary>
	static Texture MakePuffTexture()
	{
		const int size = 64;
		var data = new byte[size * size * 4];
		var rng = new Random( 1337 );
		var wobble = new float[16];
		for ( var k = 0; k < wobble.Length; k++ )
			wobble[k] = 0.8f + (float)rng.NextDouble() * 0.4f;

		for ( var y = 0; y < size; y++ )
		for ( var x = 0; x < size; x++ )
		{
			var dx = (x + 0.5f) / size * 2f - 1f;
			var dy = (y + 0.5f) / size * 2f - 1f;
			var r = MathF.Sqrt( dx * dx + dy * dy );
			var angle = MathF.Atan2( dy, dx );
			var t = (angle / (MathF.PI * 2f) + 0.5f) * wobble.Length;
			var a = wobble[(int)t % wobble.Length];
			var b = wobble[((int)t + 1) % wobble.Length];
			var edge = MathX.Lerp( a, b, t - MathF.Floor( t ) );

			var f = Math.Clamp( 1f - r / edge, 0f, 1f );
			f = f * f * (3f - 2f * f);   // smoothstep

			var i = (y * size + x) * 4;
			data[i] = data[i + 1] = data[i + 2] = 255;
			data[i + 3] = (byte)(f * 255f);
		}

		return Texture.Create( size, size ).WithData( data ).WithMips().Finish();
	}

	/// <summary>A hard edged, asymmetrical shard sprite so the breakup reads as glass, not dust.</summary>
	static Texture MakeGlassShardTexture()
	{
		const int size = 32;
		var data = new byte[size * size * 4];
		for ( var y = 0; y < size; y++ )
		for ( var x = 0; x < size; x++ )
		{
			// A narrow, irregular kite with a bright fracture edge.
			var inside = InTriangle( x, y, 15f, 1f, 29f, 13f, 18f, 30f )
				|| InTriangle( x, y, 15f, 1f, 18f, 30f, 5f, 22f );
			var i = (y * size + x) * 4;
			data[i] = 185;
			data[i + 1] = 225;
			data[i + 2] = 255;
			data[i + 3] = inside ? (byte)255 : (byte)0;
		}

		return Texture.Create( size, size ).WithData( data ).WithMips().Finish();
	}

	static bool InTriangle( float px, float py, float ax, float ay, float bx, float by, float cx, float cy )
	{
		static float Edge( float x0, float y0, float x1, float y1, float x, float y )
			=> (x - x0) * (y1 - y0) - (y - y0) * (x1 - x0);

		var a = Edge( ax, ay, bx, by, px, py );
		var b = Edge( bx, by, cx, cy, px, py );
		var c = Edge( cx, cy, ax, ay, px, py );
		return (a >= 0f && b >= 0f && c >= 0f) || (a <= 0f && b <= 0f && c <= 0f);
	}

	/// <summary>Convenience for callers: the scene's system, or null outside a scene.</summary>
	public new static FxSystem Current => Game.ActiveScene?.GetSystem<FxSystem>();

	[ConCmd( "backfire_fx_test" )]
	public static void Test( string surface = "gravel", float amount = 1f )
	{
		var scene = Game.ActiveScene;
		var cam = scene?.Camera;
		if ( !cam.IsValid() )
			return;

		var tr = scene.Trace.Ray( cam.WorldPosition, cam.WorldPosition + cam.WorldRotation.Forward * 1500f ).Run();
		var pos = tr.Hit ? tr.HitPosition : cam.WorldPosition + cam.WorldRotation.Forward * 600f;
		var normal = tr.Hit ? tr.Normal : Vector3.Up;

		scene.GetSystem<FxSystem>().Puff( pos, normal, FxSurfaces.Get( surface ), 500f, amount );
		Log.Info( $"[Backfire] fx test: {surface} x{amount} at {pos}" );
	}
}
