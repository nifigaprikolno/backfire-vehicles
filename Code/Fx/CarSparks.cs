using System;
using Sandbox;

/// <summary>
/// Sparks thrown off a hard impact. Put it on the car GameObject next to <see cref="Car"/>.
///
/// Follows the same shape as <see cref="CarTireSmoke"/>: a small pool of pre-built emitters that get
/// moved and switched on, rather than particle systems created per hit - spawning a GameObject in a
/// collision handler is the kind of thing that shows up as a hitch exactly when the frame is already
/// busy resolving the crash.
///
/// The burst rides <see cref="Car.OnHardCollision"/>, which the car only raises past its own
/// MinCollisionDramaSpeed, so light door-to-door contact stays clean and only a real hit sparks.
/// </summary>
[Title( "Car Sparks" )]
[Category( "Physics" )]
[Icon( "local_fire_department" )]
public sealed class CarSparks : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>Impact speed (units/s) at which a hit throws <see cref="MaxSparks"/>. Below this the burst scales down; the car's own collision threshold decides whether there is a burst at all.</summary>
	[Property, Group( "Trigger" )] public float FullSparkSpeed { get; set; } = 260f;

	/// <summary>
	/// Impact speed (units/s) that counts as a genuine wreck, throwing <see cref="HeavySparks"/>.
	///
	/// Exists because the ordinary ramp saturates: it reaches MaxSparks at FullSparkSpeed and stops, so a
	/// 260 u/s scuff and an 800 u/s head-on produced an identical burst. Everything above the first
	/// threshold looked the same, which is exactly where the biggest hits should be reading as the biggest.
	/// </summary>
	[Property, Group( "Trigger" )] public float HeavySparkSpeed { get; set; } = 750f;

	/// <summary>Particles at <see cref="HeavySparkSpeed"/> and above. Sits well past MaxSparks - this is the wreck, not the scrape.</summary>
	/// <remarks>
	/// Deliberately NOT a [Property]. s&box serialises every [Property] into the prefab on save - including
	/// values identical to the initialiser, as "Lifetime": 0.55 in test_car.prefab shows - and the prefab
	/// then wins on load. That gave this number three homes (code plus two prefabs) which drifted: the
	/// prefab was running MaxSparks 90 against 70 in source, so a source edit did nothing. Without the
	/// attribute nothing is serialised and the code is the only copy. Still public, so game logic and
	/// Backfire integration can set it at runtime; it simply cannot be authored per-prefab any more.
	/// </remarks>
	public int HeavySparks { get; set; } = 110;
	/// <summary>Particles in the biggest burst.</summary>
	/// <remarks>
	/// Deliberately NOT a [Property]. s&box serialises every [Property] into the prefab on save - including
	/// values identical to the initialiser, as "Lifetime": 0.55 in test_car.prefab shows - and the prefab
	/// then wins on load. That gave this number three homes (code plus two prefabs) which drifted: the
	/// prefab was running MaxSparks 90 against 70 in source, so a source edit did nothing. Without the
	/// attribute nothing is serialised and the code is the only copy. Still public, so game logic and
	/// Backfire integration can set it at runtime; it simply cannot be authored per-prefab any more.
	/// </remarks>
	public int MaxSparks { get; set; } = 45;
	/// <summary>Smallest burst a qualifying hit still produces, so a marginal impact sparks a little instead of not at all.</summary>
	/// <remarks>
	/// Deliberately NOT a [Property]. s&box serialises every [Property] into the prefab on save - including
	/// values identical to the initialiser, as "Lifetime": 0.55 in test_car.prefab shows - and the prefab
	/// then wins on load. That gave this number three homes (code plus two prefabs) which drifted: the
	/// prefab was running MaxSparks 90 against 70 in source, so a source edit did nothing. Without the
	/// attribute nothing is serialised and the code is the only copy. Still public, so game logic and
	/// Backfire integration can set it at runtime; it simply cannot be authored per-prefab any more.
	/// </remarks>
	public int MinSparks { get; set; } = 6;
	/// <summary>How fast sparks leave the contact, units/s.</summary>
	[Property, Group( "Look" )] public float SparkSpeed { get; set; } = 420f;

	/// <summary>
	/// How much of the car's own sliding motion the sparks inherit, 0..1. This is what makes a scrape
	/// read as a scrape: real sparks are metal being torn off and carried along the direction of travel,
	/// so they trail behind the contact rather than puffing out of it evenly.
	/// </summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float SlideInherit { get; set; } = 0.55f;

	/// <summary>
	/// How much the cone randomises each spark's direction, 0..1 - the emitter's own VelocityRandom, and
	/// what stops a salvo reading as a single stream.
	///
	/// It has to fight the inherited slide, which is added to EVERY particle equally and so points them all
	/// the same way: at 800 u/s of slide that common term is 440 against the cone's own 420 spread across
	/// its angle, so the shared part wins and the spray collapses into a jet. Hence a high default here, and
	/// a slide inheritance for the scrape that is deliberately weaker than the bursts'.
	/// </summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float SpraySpread { get; set; } = 1f;

	/// <summary>
	/// Which of the holder's local axes the cone emits along. TRUE = up, which is what the engine actually
	/// does; FALSE = forward.
	///
	/// Exposed rather than hard-coded because I got it wrong once and the failure is silent: aiming with
	/// Rotation.LookAt puts FORWARD on the target and leaves UP pointing at the sky, so the whole spray went
	/// straight up and fell back under gravity. On screen that reads as evenly spaced vertical ticks along
	/// the wall - no spread, no direction - which looks like a randomisation bug rather than an axis one,
	/// and cost several passes chasing the wrong knob. If sparks ever fly perpendicular to the surface they
	/// came off, flip this.
	/// </summary>
	[Property, Group( "Advanced" )] public bool ConeEmitsAlongUp { get; set; } = true;

	/// <summary>
	/// When two cars hit each other, only ONE of them throws the burst.
	///
	/// Both cars raise OnHardCollision for the same contact, so without this the impact produces two salvos
	/// a few units apart - twice the particles, twice the lights, and it reads as obviously doubled rather
	/// than as one hit.
	/// </summary>
	[Property, Group( "Advanced" )] public bool SingleCarSparks { get; set; } = true;

	/// <summary>Length of a spark's trail in seconds. The trail is a curve through where the particle has actually been, so a spark that ricochets off the tarmac leaves a bent streak - which a stretched sprite cannot do, it only ever rotates.</summary>
	[Property, Group( "Trail" )] public float TrailLife { get; set; } = 0.12f;

	/// <summary>Width of the trail at the spark, tapering to nothing at its tail.</summary>
	[Property, Group( "Trail" )] public float TrailWidth { get; set; } = 0.45f;

	/// <summary>
	/// Size of a spark at birth; it shrinks to a ninth of this by the time it burns out.
	///
	/// Small on purpose. A spark is a chip of metal a millimetre across, and the streak is made by the
	/// stretch along its velocity, not by the dot being fat - at the old 1.6 the stretch produced lozenges
	/// rather than filaments.
	/// </summary>
	[Property, Group( "Look" ), Range( 0.05f, 3f )] public float SparkSize { get; set; } = 0.55f;

	/// <summary>How far the spark must move before the trail lays down another point. Small enough to curve, large enough not to spend points on a spark that is barely moving.</summary>
	[Property, Group( "Trail" )] public float TrailPointDistance { get; set; } = 2f;

	/// <summary>Logs what the scrape emitter is actually being fed, once a second while scraping. Diagnostic only.</summary>
	[Property, Group( "Advanced" )] public bool DebugScrape { get; set; } = false;

	/// <summary>
	/// DIAGNOSTIC. Strips everything that can remove a particle's velocity - collision, damping and the
	/// gravity force - so it is possible to tell whether the sparks are being launched wrong or launched
	/// correctly and then stopped.
	///
	/// The measured emitter values are all correct (cone 70, velocity multiplier 1, randomisation 1, start
	/// speed 147-420), so the launch is not the problem; something is taking the speed away within a frame
	/// or two. This isolates which of the three it is. Turn off once the culprit is known.
	/// </summary>
	[Property, Group( "Advanced" )] public bool DebugNoBraking { get; set; } = false;

	/// <summary>Seconds a spark lives before it burns out.</summary>
	[Property, Group( "Look" )] public float Lifetime { get; set; } = 0.55f;

	/// <summary>Colour of the hot end. Sparks fade from this toward dark red over their life.</summary>
	[Property, Group( "Look" )] public Color SparkTint { get; set; } = new( 1f, 0.72f, 0.28f );

	/// <summary>Overall emission brightness. Sparks are self-lit, so this wants to sit above 1 to read against a dark track.</summary>
	[Property, Group( "Look" ), Range( 0.5f, 12f )] public float Brightness { get; set; } = 5f;

	/// <summary>Sprite used per spark. Stretched along its velocity, so a plain round dot reads as a streak.</summary>
	[Property, Group( "Look" )] public string SparkTexture { get; set; } = "textures/particles/smoke/smoke_static_a.vtex";

	/// <summary>
	/// Half-angle of the spray, degrees. This is what a cone emitter buys over the sphere it replaced: the
	/// sphere threw sparks in every direction and relied on a velocity bias to make the salvo look
	/// directional, so half of every burst started by flying INTO the panel that made it and was only
	/// rescued by the collision response. A cone aimed away from the surface never emits into it at all.
	///
	/// 55 is a wide fan rather than a jet - a scrape sprays, it does not shoot.
	/// </summary>
	[Property, Group( "Look" ), Range( 5f, 89f )] public float SprayAngle { get; set; } = 45f;

		/// <summary>
	/// How much the spray leans BACKWARD along the slide rather than straight off the surface, 0..1.
	///
	/// Backward, not forward - that sign was the bug behind every "the sparks are just a line" symptom.
	/// Aiming the cone downstream launched sparks the same way the car was already going, at 150-420 u/s
	/// against the car's 800, so they simply fell behind and laid down an evenly spaced row along the wall.
	/// Every measured value was correct the whole time; only this direction was inverted.
	///
	/// At 0 the fan sprays straight out of the wall like a firework; at 1 it is flung almost purely astern.
	/// </summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float SprayAlongSlide { get; set; } = 0.85f;

	/// <summary>
	/// Tilts the whole fan downward, 0..1. The cone is aimed off the surface and astern, but a wide cone
	/// still throws a good share of its sparks over the roofline, where nothing is being ground away.
	/// Leaning the axis down keeps the spray where the contact is.
	/// </summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float SprayDownBias { get; set; } = 0.3f;

	/// <summary>
	/// Sparks for a SUSTAINED scrape, as opposed to the discrete bursts above.
	///
	/// The bursts ride Car.OnHardCollision, which the engine raises once per NEW contact - deliberately, so
	/// two resting bumpers do not re-trigger every physics step. The consequence is that dragging along a
	/// barrier produces exactly one burst at the moment of touching and then nothing, however long the
	/// scrape lasts. OnCollisionUpdate would be the natural hook and is a stub the engine does not enable;
	/// Rigidbody.Touching lists only triggers. So the contact is found here, by tracing sideways.
	/// </summary>
	[Property, Group( "Scrape" )] public bool ScrapeSparks { get; set; } = true;

	/// <summary>Sparks from the floor when the suspension is squashed flat and the belly drags on the road.</summary>
	[Property, Group( "Scrape" )] public bool BottomScrapeSparks { get; set; } = true;

	/// <summary>Height of the floor's underside above the car's origin (units): the lowest point of the body. S&amp;Pace's test car: 10.</summary>
	[Property, Group( "Scrape" )] public float BottomScrapeFloorHeight { get; set; } = 10f;

	/// <summary>How close the road must come to the floor's underside (units) for the belly to count as dragging.</summary>
	[Property, Group( "Scrape" )] public float BottomScrapeClearance { get; set; } = 3f;

	/// <summary>Tangential speed (units/s) below which a scrape stops throwing sparks. Metal has to be moving to tear.</summary>
	[Property, Group( "Scrape" )] public float ScrapeMinSpeed { get; set; } = 120f;

	/// <summary>Sparks per second at <see cref="ScrapeFullSpeed"/>, scaled down toward <see cref="ScrapeMinSpeed"/>.</summary>
	/// <remarks>
	/// Deliberately NOT a [Property]. s&box serialises every [Property] into the prefab on save - including
	/// values identical to the initialiser, as "Lifetime": 0.55 in test_car.prefab shows - and the prefab
	/// then wins on load. That gave this number three homes (code plus two prefabs) which drifted: the
	/// prefab was running MaxSparks 90 against 70 in source, so a source edit did nothing. Without the
	/// attribute nothing is serialised and the code is the only copy. Still public, so game logic and
	/// Backfire integration can set it at runtime; it simply cannot be authored per-prefab any more.
	/// </remarks>
	public float ScrapeRate { get; set; } = 75f;
	/// <summary>How much of the slide a SCRAPE spark inherits, as a fraction of <see cref="SlideInherit"/>. Lower than a burst's on purpose: a burst is thrown once and wants to trail the hit, while a scrape emits continuously from a contact that is already moving, so the same shared velocity just turns the spray into a stream.</summary>
	[Property, Group( "Scrape" ), Range( 0f, 1f )] public float ScrapeSlideFactor { get; set; } = 0.4f;

	/// <summary>Tangential speed at which the scrape emits at its full rate.</summary>
	[Property, Group( "Scrape" )] public float ScrapeFullSpeed { get; set; } = 900f;

	/// <summary>How far to either side the probe looks for a wall, in units. Just past the bodywork - this is contact, not proximity.</summary>
	[Property, Group( "Scrape" )] public float ScrapeProbe { get; set; } = 46f;

	/// <summary>
	/// Fraction of sparks that also become a real light, 0 disables the whole thing. A spark that only
	/// glows is a bright dot on a dark road; a spark that LIGHTS is what makes a scrape read at night,
	/// because the asphalt and the car's own flank flash with it.
	///
	/// Kept low on purpose. This is the one particle feature that can cost real frames - every lit particle
	/// is a dynamic light - so the burst lights a handful of sparks, not all ninety, and
	/// <see cref="SparkLightMax"/> caps it regardless of how big the burst was.
	/// </summary>
	[Property, Group( "Light" ), Range( 0f, 1f )] public float SparkLightRatio { get; set; } = 0.12f;

	/// <summary>Hard ceiling on lights from one burst. The ratio alone is not a bound - a 90-spark impact at ratio 0.12 would still ask for eleven.</summary>
	[Property, Group( "Light" ), Range( 0, 32 )] public int SparkLightMax { get; set; } = 6;

	/// <summary>Radius of a spark's light in units, falling to nothing as the spark burns out.</summary>
	[Property, Group( "Light" )] public float SparkLightRadius { get; set; } = 90f;

	/// <summary>Brightness of a spark's light at birth. Separate from the sprite's own <see cref="Brightness"/>, which only makes the dot brighter and lights nothing.</summary>
	[Property, Group( "Light" ), Range( 0f, 20f )] public float SparkLightBrightness { get; set; } = 2.5f;

	/// <summary>
	/// How many bursts can overlap. Impacts arrive in clusters - a car bounces off a wall two or three
	/// times in half a second - and a single emitter would cut its own previous burst short each time.
	/// </summary>
	/// <remarks>
	/// Deliberately NOT a [Property]. s&box serialises every [Property] into the prefab on save - including
	/// values identical to the initialiser, as "Lifetime": 0.55 in test_car.prefab shows - and the prefab
	/// then wins on load. That gave this number three homes (code plus two prefabs) which drifted: the
	/// prefab was running MaxSparks 90 against 70 in source, so a source edit did nothing. Without the
	/// attribute nothing is serialised and the code is the only copy. Still public, so game logic and
	/// Backfire integration can set it at runtime; it simply cannot be authored per-prefab any more.
	/// </remarks>
	public int PoolSize { get; set; } = 4;
	GameObject[] holders;
	ParticleConeEmitter[] emitters;
	ParticleEffect[] effects;
	ParticleLightRenderer[] lights;
	TimeSince debugTick;
	GameObject scrapeHolder;
	ParticleConeEmitter scrapeEmitter;
	ParticleEffect scrapeEffect;
	int next;
	TimeSince[] since;

	protected override void OnEnabled()
	{
		Build();

		if ( Car.IsValid() )
			Car.OnHardCollision += HandleImpact;
	}

	protected override void OnDisabled()
	{
		if ( Car.IsValid() )
			Car.OnHardCollision -= HandleImpact;

		scrapeHolder?.Destroy();
		scrapeHolder = null; scrapeEmitter = null; scrapeEffect = null;

		if ( holders is not null )
		{
			foreach ( var go in holders )
				go?.Destroy();
		}

		holders = null;
		emitters = null;
		effects = null;
		since = null;
	}

	void Build()
	{
		var n = Math.Clamp( PoolSize, 1, 8 );
		holders = new GameObject[n];
		emitters = new ParticleConeEmitter[n];
		effects = new ParticleEffect[n];
		lights = new ParticleLightRenderer[n];
		since = new TimeSince[n];

		for ( var i = 0; i < n; i++ )
			CreateEmitter( i );

		// One more, reserved for the sustained scrape. Kept separate from the pool rather than borrowing a
		// slot: the pool is round-robin and a burst arriving mid-scrape would otherwise cut the scrape off.
		BuildEmitter( out scrapeHolder, out scrapeEmitter, out scrapeEffect, out _, withSprites: false );
		scrapeEmitter.Loop = true;      // rate-driven, not a salvo - it runs for as long as the metal is dragging
		scrapeEmitter.Rate = 0f;
		scrapeEmitter.Burst = 0f;
		scrapeEmitter.Enabled = true;
		scrapeHolder.Enabled = true;
	}

	void CreateEmitter( int index )
	{
		BuildEmitter( out var g, out var e, out var f, out var l );
		holders[index] = g;
		emitters[index] = e;
		effects[index] = f;
		lights[index] = l;
		since[index] = 999f;
	}

	/// <summary>Builds one configured emitter. Shared by the burst pool and the standalone scrape emitter.</summary>
	void BuildEmitter( out GameObject holder, out ParticleConeEmitter cone, out ParticleEffect effect, out ParticleLightRenderer lightOut, bool withSprites = true )
	{
		// Parented to the SCENE, not to the car: a burst is thrown off at the moment of impact and then
		// belongs to the world. Hanging it under the car would drag every spark along as the car carries
		// on down the road, which reads as the car towing a firework.
		var go = new GameObject( true, "car sparks" );
		go.Tags.Add( "particles" );   // left out of the envmap probes' pictures

		var fx = go.AddComponent<ParticleEffect>();
		// Above HeavySparks, or the largest burst is silently clipped by the effect itself.
		// 420 x PoolSize 4 = 1680 slots for sparks alone, on top of airflow and smoke. An impact is a
		// one-frame dump by nature - no onset ramp can spread it - so the ceiling IS the cost.
		fx.MaxParticles = 220;
		fx.Lifetime = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = Lifetime * 0.2f, ConstantB = Lifetime };
		fx.StartVelocity = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = SparkSpeed * 0.35f, ConstantB = SparkSpeed };

		// Air drag, then gravity. Sparks are tiny and light: they leave fast, lose most of it almost at
		// once, and the arc that remains is what sells the weight.
		fx.Damping = DebugNoBraking ? 0f : 2.2f;
		fx.Force = !DebugNoBraking;
		fx.ForceDirection = new Vector3( 0f, 0f, -Scene.PhysicsWorld.Gravity.Length );
		fx.ForceScale = 1f;

		// Skitter along the tarmac instead of sinking through it. DieOnCollisionChance keeps the ground
		// from filling up with survivors after a big hit.
		fx.Collision = !DebugNoBraking;
		fx.CollisionRadius = 1f;
		fx.Bounce = 0.35f;
		fx.Friction = 0.5f;
		fx.DieOnCollisionChance = 0.35f;

		// DO NOT COLLIDE WITH CARS. Sparks are born in the gap between the bodywork and whatever it is
		// scraping - a couple of units of clearance - so with cars left collidable every particle is
		// immediately trapped between the wall and the car's own chassis box. It bounces twice, loses its
		// speed to Friction 0.5 and Bounce 0.35, and comes to rest. The velocity was always correct; it was
		// being eaten within a frame of being granted, which is why the salvo read as a stationary row no
		// matter what direction or spread it was given.
		fx.CollisionIgnore = new TagSet();
		fx.CollisionIgnore.Add( "car" );
		fx.CollisionIgnore.Add( "carghost" );
		fx.CollisionIgnore.Add( "trigger" );

		fx.ApplyColor = true;
		fx.Tint = SparkTint;
		fx.Brightness = Brightness;
		fx.ApplyAlpha = true;
		fx.Alpha = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = 1f, ConstantB = 0f };

		// Small AND stretched along travel - that pairing is what turns a round sprite into a spark
		// streak without needing a bespoke texture.
		fx.ApplyShape = true;
		// Small. A spark is a chip of hot metal, not an ember - at 3.5 they read as embers, and the stretch
		// that is supposed to turn them into streaks only made fat lozenges.
		fx.Scale = SparkScale();
		fx.Stretch = 4.5f;

		// The SCRAPE gets trails only. Dragging along a barrier throws a continuous shower, and rendering
		// every one of those as a sprite as well doubles the cost for a look that is mostly trail anyway -
		// what reads at speed is the streak, not the dot at its head.
		if ( withSprites )
		{
		var renderer = go.AddComponent<ParticleSpriteRenderer>();
		renderer.Sprite = Sprite.FromTexture( Texture.Load( SparkTexture ) );
		renderer.Shadows = false;
		// Sparks emit their own light - shading them by the scene's would black them out on an unlit
		// stretch of track, which is precisely where they matter most.
		renderer.Lighting = false;
		renderer.DepthFeather = 2f;
		}

		// The trail: a ribbon through the particle's own history, so a ricochet bends it. Colour and width
		// are taken from the particle, so it fades and shrinks with the spark instead of needing its own
		// curve to be kept in sync.
		var trail = go.AddComponent<ParticleTrailRenderer>();
		trail.LifeTime = TrailLife;
		trail.PointDistance = TrailPointDistance;
		trail.MaxPoints = 8;
		trail.TintFromParticle = true;

		// SET THE GRADIENT, do not rely on TintFromParticle alone. A ParticleTrailRenderer's Color is a
		// Gradient and its default is a turquoise ramp - which is exactly what the sparks turned when the
		// trails went in. TintFromParticle multiplies the particle's colour ONTO this, it does not replace
		// it, so leaving the default here tints every spark cyan.
		//
		// White with an alpha ramp: white so the particle's own colour comes through unaltered, and the
		// alpha falling to zero along the trail so the streak fades out behind the spark instead of ending
		// in a hard edge. Both tracks are filled explicitly - a Gradient keeps colour and alpha separately,
		// and assigning a plain Color leaves the alpha track empty.
		var trailGradient = new Gradient( new Gradient.ColorFrame( 0f, Color.White ) );
		trailGradient.AddAlpha( new Gradient.AlphaFrame( 0f, 1f ) );
		trailGradient.AddAlpha( new Gradient.AlphaFrame( 1f, 0f ) );
		trail.Color = trailGradient;
		trail.ScaleFromParticle = false;
		trail.Opaque = false;
		trail.CastShadows = false;
		trail.Width = new Curve( new Curve.Frame( 0f, TrailWidth ), new Curve.Frame( 1f, 0f ) );

		var trailMat = Material.Load( "materials/default/default_line.vmat" );
		if ( !trailMat.IsValid() )
		{
			trailMat = Material.FromShader( "shaders/line.shader" );
			if ( trailMat.IsValid() )
				trailMat.Set( "Color", Texture.White );
		}
		if ( trailMat.IsValid() )
		{
			var tex = trail.Texturing;
			tex.Material = trailMat;
			trail.Texturing = tex;
		}

		// A FRACTION of the sparks also light the world. This is what a scrape at night actually looks like -
		// the flank of the car and the road under it flash - and no amount of sprite brightness reproduces
		// it, because a bright sprite lights nothing but itself.
		//
		// SHADOWS OFF, and that is not a preference. A shadow-casting light costs a whole render pass; this
		// project already rations them so hard that ShadowBudget caps the entire track at eight casters out
		// of 178 spotlights. A burst that added six more, for a fifth of a second, would undo that.
		var light = go.AddComponent<ParticleLightRenderer>();
		light.Ratio = SparkLightRatio;
		light.MaximumLights = SparkLightMax;      // the ratio is not a bound on its own - 90 sparks x 0.12 is 11
		light.CastShadows = false;
		light.UseParticleColor = true;            // so the light matches whatever the spark faded to
		light.Scale = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = SparkLightRadius, ConstantB = 0f };
		light.Brightness = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = SparkLightBrightness, ConstantB = 0f };

		// Burst-only: Rate 0 and Loop off, so the emitter fires one salvo per enable and then stops.
		// This is the same default CarTireSmoke has to zero out to AVOID a puff on every enable - here
		// that behaviour is exactly what is wanted.
		var emitter = go.AddComponent<ParticleConeEmitter>( false );
		emitter.ConeAngle = SprayAngle;
		emitter.VelocityRandom = SpraySpread;
		emitter.VelocityMultiplier = 1f;
		fx.Scale = SparkScale();
		// ConeNear MUST NOT BE ZERO. Every working cone in the engine's own prefabs uses at least 0.1 -
		// brass ejection runs 1..32, bullet impacts 0.1..0.5 - and the reason shows up as soon as you ask
		// where the emission direction comes from: it is the vector from a point on the near plane to one on
		// the far plane. Collapse the near plane onto the origin and there is no vector to take, so the
		// particles are born with a direction of nothing and simply sit where they appeared. Every measured
		// value was right - cone angle, multiplier, randomisation, start speed - and none of them could
		// matter, because they all scale a direction that did not exist.
		emitter.ConeNear = 1f;
		emitter.ConeFar = 24f;
		// MUST NOT BE ZERO. This carried over from the sphere, where speed came from fx.StartVelocity along
		// the sphere's own radial direction and the emitter's Velocity could sit at 0. On a cone the
		// multiplier scales the CONE'S contribution, so zero deletes the axis, the spread and
		// VelocityRandom in one go - every particle then gets nothing but the shared InitialVelocity and
		// the salvo comes out as one identical stream. Which is exactly what it was doing.
		emitter.VelocityMultiplier = 1f;
		emitter.VelocityRandom = SpraySpread;
		emitter.CenterBias = 0.35f;      // denser along the axis than at the rim, like a real spray
		emitter.Rate = 0f;
		emitter.RateOverDistance = 0f;
		emitter.Loop = false;
		emitter.Burst = 0f;

		holder = go;
		cone = emitter;
		effect = fx;
		lightOut = light;
	}

	/// <summary>
	/// Turns a desired spray direction into a holder rotation, accounting for which local axis the cone
	/// emits along. LookAt aligns FORWARD, so when the cone uses UP the result needs a further quarter turn:
	/// pitching down by 90 takes the old forward to -up and brings up onto the aim.
	/// </summary>
	/// <summary>Leans a spray direction toward the ground by SprayDownBias, renormalised.</summary>
	Vector3 DownBiased( Vector3 aim )
	{
		var v = aim - Vector3.Up * MathX.Clamp( SprayDownBias, 0f, 1f );
		return v.LengthSquared > 0.0001f ? v.Normal : aim;
	}

	/// <summary>Size curve for a spark: SparkSize at birth, a ninth of it at death.</summary>
	ParticleFloat SparkScale() => new ParticleFloat
	{
		Type = ParticleFloat.ValueType.Range,
		Evaluation = ParticleFloat.EvaluationType.Life,
		ConstantA = SparkSize,
		ConstantB = SparkSize * 0.11f,
	};

	Rotation AimRotation( Vector3 aim )
	{
		var look = Rotation.LookAt( aim, Vector3.Up );
		return ConeEmitsAlongUp ? look * Rotation.FromPitch( 90f ) : look;
	}

	/// <summary>
	/// Finds a wall the bodywork is dragging along and runs the sustained emitter against it.
	///
	/// Traced rather than taken from the physics contact, because there is no contact to take: the engine
	/// raises a collision event once when the touch begins and never again while it lasts. The probe goes
	/// out to either side at chassis height, and a hit only counts as a scrape if the surface is a WALL
	/// (near-vertical normal - a floor is the suspension's business) and the car is actually sliding along
	/// it. Standing still against a barrier throws nothing, which is right: nothing is being torn.
	/// </summary>
	void UpdateScrape()
	{
		if ( !scrapeEmitter.IsValid() || !scrapeEffect.IsValid() )
			return;

		var rate = 0f;

		if ( ScrapeSparks && Car.IsValid() && Car.IsGrounded && Car.Rigidbody.IsValid() )
		{
			var vel = Car.Rigidbody.Velocity;
			var rot = Car.WorldRotation;
			var origin = Car.WorldPosition + Vector3.Up * 18f;

			SceneTraceResult best = default;
			var bestDot = 0f;

			foreach ( var side in new[] { rot.Right, -rot.Right } )
			{
				var tr = Scene.Trace.Ray( origin, origin + side * ScrapeProbe )
					.IgnoreGameObjectHierarchy( Car.GameObject )
					.WithoutTags( "trigger" )
					.Run();

				// Walls only. A near-horizontal normal means a barrier; anything mostly-up is ground.
				if ( !tr.Hit || MathF.Abs( tr.Normal.z ) > 0.55f )
					continue;

				var tangent = ( vel - tr.Normal * Vector3.Dot( vel, tr.Normal ) ).Length;
				if ( tangent > bestDot ) { bestDot = tangent; best = tr; }
			}

			if ( bestDot > ScrapeMinSpeed )
			{
				var n = best.Normal;
				var slide = vel - n * Vector3.Dot( vel, n );

				scrapeHolder.WorldPosition = best.HitPosition + n * 6f;
				scrapeHolder.WorldRotation = AimRotation(
					DownBiased( Vector3.Lerp( n, -slide.Normal, MathX.Clamp( SprayAlongSlide, 0f, 1f ) ).Normal ) );
				scrapeEffect.InitialVelocity = slide * SlideInherit * ScrapeSlideFactor;
				scrapeEmitter.ConeAngle = SprayAngle;
				scrapeEmitter.VelocityRandom = SpraySpread;
				scrapeEmitter.VelocityMultiplier = 1f;
				scrapeEffect.Scale = SparkScale();   // build-time value is not enough: emitters already alive keep the old one   // live, tunable without a rebuild

				var t = MathX.Clamp( ( bestDot - ScrapeMinSpeed ) / MathF.Max( 1f, ScrapeFullSpeed - ScrapeMinSpeed ), 0f, 1f );
				rate = ScrapeRate * t;
			}
			else
			{
				rate = DetachedWheelScrapeRate( vel );
			}

			if ( rate <= 0f && BottomScrapeSparks )
			{
				rate = BottomScrapeRate( vel, rot );
			}
		}

		scrapeEmitter.Rate = rate;

		if ( DebugScrape && rate > 0f && debugTick > 1f )
		{
			debugTick = 0f;
			Log.Info( $"[scrape] rate={rate:F0} " +
				$"cone={scrapeEmitter.ConeAngle.ConstantA} velMul={scrapeEmitter.VelocityMultiplier.ConstantA} " +
				$"velRand={scrapeEmitter.VelocityRandom.ConstantA} " +
				$"startVel={scrapeEffect.StartVelocity.ConstantA}..{scrapeEffect.StartVelocity.ConstantB} " +
				
				$"life={scrapeEffect.Lifetime.ConstantA:F2}..{scrapeEffect.Lifetime.ConstantB:F2} " +
				$"scale={scrapeEffect.Scale.ConstantA}..{scrapeEffect.Scale.ConstantB} " +
				$"force={scrapeEffect.Force} damping={scrapeEffect.Damping} " +
				$"rot={scrapeHolder.WorldRotation.Angles()}" );
		}
	}

	/// <summary>Runs the sustained metal-scrape emitter from each bare rim that's rolling on asphalt or gravel.</summary>
	float DetachedWheelScrapeRate( Vector3 velocity )
	{
		var bestSpeed = ScrapeMinSpeed;
		IncludeDetachedWheelScrape( Car.FrontAxle.Left, velocity, ref bestSpeed );
		IncludeDetachedWheelScrape( Car.FrontAxle.Right, velocity, ref bestSpeed );
		IncludeDetachedWheelScrape( Car.RearAxle.Left, velocity, ref bestSpeed );
		IncludeDetachedWheelScrape( Car.RearAxle.Right, velocity, ref bestSpeed );

		var t = MathX.Clamp( (bestSpeed - ScrapeMinSpeed) / MathF.Max( 1f, ScrapeFullSpeed - ScrapeMinSpeed ), 0f, 1f );
		return ScrapeRate * t;
	}

	void IncludeDetachedWheelScrape( WheelState wheel, Vector3 velocity, ref float bestSpeed )
	{
		if ( wheel is null || !wheel.TireDetached || !wheel.IsGrounded || !SparkSurface( wheel.SurfaceName ) )
			return;

		var normal = wheel.HitNormal.LengthSquared > 0.01f ? wheel.HitNormal.Normal : Vector3.Up;
		var slide = velocity - normal * Vector3.Dot( velocity, normal );
		var speed = slide.Length;
		if ( speed <= bestSpeed )
			return;

		bestSpeed = speed;
		scrapeHolder.WorldPosition = wheel.HitPosition + normal * 3f;
		scrapeHolder.WorldRotation = AimRotation(
			DownBiased( Vector3.Lerp( normal, -slide.Normal, MathX.Clamp( SprayAlongSlide, 0f, 1f ) ).Normal ) );
		scrapeEffect.InitialVelocity = slide * SlideInherit * ScrapeSlideFactor;
		scrapeEmitter.ConeAngle = SprayAngle;
		scrapeEmitter.VelocityRandom = SpraySpread;
		scrapeEmitter.VelocityMultiplier = 1f;
		scrapeEffect.Scale = SparkScale();
	}

	static bool SparkSurface( string surface ) =>
		!string.IsNullOrEmpty( surface ) &&
		(surface.Contains( "asphalt", StringComparison.OrdinalIgnoreCase ) || surface.Contains( "gravel", StringComparison.OrdinalIgnoreCase ));

	/// <summary>
	/// Sparks from the floor: with the suspension squashed flat the belly of the car (metal, but with next to no friction, see
	/// CarBodyColliders) drags on the road. A short ray from just inside the floor's underside straight down finds the road within
	/// <see cref="BottomScrapeClearance"/> of it - that is bottoming out - and the sparks are thrown back along the slide from
	/// that spot, in a fan that points up and rearwards (a wall scrape sprays outwards, this one trails behind the car).
	/// Returns the emitter rate, 0 when nothing is dragging.
	/// </summary>
	float BottomScrapeRate( Vector3 vel, Rotation rot )
	{
		const float inside = 6f;
		var origin = Car.WorldPosition + rot.Up * ( BottomScrapeFloorHeight + inside );
		var tr = Scene.Trace.Ray( origin, origin + rot.Down * ( inside + BottomScrapeClearance ) )
			.IgnoreGameObjectHierarchy( Car.GameObject )
			.WithoutTags( "trigger", "car", "carghost", "item", "player", "debris" )
			.Run();

		if ( !tr.Hit )
			return 0f;

		// ground-like only: a near-vertical face is the side probe's business
		if ( tr.Normal.z < 0.3f )
			return 0f;

		var slide = vel - tr.Normal * Vector3.Dot( vel, tr.Normal );
		var speed = slide.Length;
		if ( speed <= ScrapeMinSpeed )
			return 0f;

		var back = -slide.Normal;
		scrapeHolder.WorldPosition = tr.HitPosition + tr.Normal * 3f;
		scrapeHolder.WorldRotation = AimRotation( Vector3.Lerp( tr.Normal, back, 0.6f ).Normal );
		scrapeEffect.InitialVelocity = slide * SlideInherit * ScrapeSlideFactor;
		scrapeEmitter.ConeAngle = SprayAngle;
		scrapeEmitter.VelocityRandom = SpraySpread;
		scrapeEmitter.VelocityMultiplier = 1f;
		scrapeEffect.Scale = SparkScale();

		var t = MathX.Clamp( ( speed - ScrapeMinSpeed ) / MathF.Max( 1f, ScrapeFullSpeed - ScrapeMinSpeed ), 0f, 1f );
		return ScrapeRate * t;
	}

	void HandleImpact( float impactSpeed, Car otherCar )
	{
		// CAR VS CAR: pick one side to spark, and pick it the same way on both sides.
		//
		// A per-car coin flip does not work here - each car rolls its own and you get two bursts or none.
		// The seed has to be something both observers see identically, so it is built from the pair (order
		// independent, so both agree on the pair) plus the physics time of the hit, which is the same value
		// in the step that dispatches the event to both. Each car then simply asks whether it is the one
		// that came up.
		if ( SingleCarSparks && otherCar.IsValid() && otherCar.GameObject.IsValid() )
		{
			var mine = Car.GameObject.Id.GetHashCode();
			var theirs = otherCar.GameObject.Id.GetHashCode();
			var seed = HashCode.Combine( Math.Min( mine, theirs ), Math.Max( mine, theirs ), (int)( Time.Now * 1000f ) );

			var chosenIsLower = ( seed & 1 ) == 0;
			var iAmLower = mine < theirs;
			if ( chosenIsLower != iAmLower )
				return;
		}

		if ( emitters is null || !Car.IsValid() )
			return;

		// TWO STAGES. The first runs MinSparks -> MaxSparks over the ordinary range, which is what a scuff or
		// a kerb strike lives in. The second carries on past it toward HeavySparks, so a real wreck is
		// visibly bigger instead of hitting the same ceiling every scuff already reached.
		var t = MathX.Clamp( impactSpeed / MathF.Max( 1f, FullSparkSpeed ), 0f, 1f );
		var count = (int)MathF.Round( MathX.Lerp( MinSparks, MaxSparks, t ) );

		if ( impactSpeed > FullSparkSpeed && HeavySparkSpeed > FullSparkSpeed )
		{
			var heavy = MathX.Clamp( ( impactSpeed - FullSparkSpeed ) / ( HeavySparkSpeed - FullSparkSpeed ), 0f, 1f );
			count = (int)MathF.Round( MathX.Lerp( MaxSparks, HeavySparks, heavy ) );
		}
		if ( count <= 0 )
			return;

		var i = next % emitters.Length;
		next++;

		var emitter = emitters[i];
		var fx = effects[i];
		var go = holders[i];
		if ( !emitter.IsValid() || !go.IsValid() )
			return;

		var normal = Car.LastImpactNormal.LengthSquared > 0.01f ? Car.LastImpactNormal.Normal : Vector3.Up;

		// Lift the origin off the surface by the collision radius, or half the burst is born inside the
		// wall and gets eaten by the collision response on its first step.
		go.WorldPosition = Car.LastImpactPosition + normal * 6f;

		// Slide component: the car's velocity with the into-the-surface part removed. That is the metal
		// actually being dragged, and it is what the sparks should follow.
		var vel = Car.Rigidbody.IsValid() ? Car.Rigidbody.Velocity : Vector3.Zero;
		var slide = vel - normal * Vector3.Dot( vel, normal );

		// AIM THE CONE. Its axis is the object's forward, so the holder is turned to face where the sparks
		// should go - away from the surface, leaned downstream into the slide. That lean is the whole
		// character of a scrape: metal is being torn off and carried, so the fan trails the contact.
		//
		// Falls back to the bare normal when the car is barely moving, where the slide direction is noise.
		var aim = normal;
		if ( slide.LengthSquared > 100f )
			aim = DownBiased( Vector3.Lerp( normal, -slide.Normal, MathX.Clamp( SprayAlongSlide, 0f, 1f ) ).Normal );

		go.WorldRotation = AimRotation( aim );
		emitter.ConeAngle = SprayAngle;

		// Only the SLIDE is inherited now. The outward kick that used to be added here is what the cone
		// itself provides, and adding both would push the salvo off its own axis.
		fx.InitialVelocity = slide * SlideInherit;

		emitter.Burst = count;
		go.Enabled = true;
		emitter.Enabled = true;
		since[i] = 0f;
	}

	protected override void OnUpdate()
	{
		if ( emitters is null )
			return;

		UpdateScrape();

		// Switch the emitter back off once its salvo is away, so the next impact that lands on this pool
		// slot re-triggers a burst. The holder stays enabled until the particles have burnt out.
		for ( var i = 0; i < emitters.Length; i++ )
		{
			if ( !emitters[i].IsValid() )
				continue;

			if ( emitters[i].Enabled && since[i] > 0.05f )
				emitters[i].Enabled = false;

			if ( holders[i].IsValid() && holders[i].Enabled && since[i] > Lifetime + 0.5f )
				holders[i].Enabled = false;
		}
	}
}
