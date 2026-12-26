using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// NFS Carbon style airflow contrails: short translucent wind streaks that are EMITTED from points on the
/// car body and rush straight back (world space), each fading out over a short lifetime and being replaced
/// by fresh ones - so the airflow reads as flowing, not a static line. Real <see cref="LineRenderer"/>
/// ribbons, pooled. Put this on the car, alongside <see cref="Car"/>.
///
/// Tuning mirrors the NFSMW XenonEffects port of Carbon's contrails: activation ~44 m/s (≈1732 u/s; a touch
/// lower here so it reads before the stock car's top speed), speed sets the SPAWN RATE only; each streak's opacity is rolled at spawn. Full rate on nitro.
/// </summary>
/// <summary>
/// SUPERSEDED - do not attach this to a car. LineRenderer draws nothing in this project (proven
/// scene-wide), so this component is invisible, while its pool still spins up to MaxStreaks
/// GameObjects with a LineRenderer each, on demand, on the main thread. On nitro that is a visible
/// frame hitch paid for graphics nobody can see: it was removed from both car prefabs on 2026-07-28
/// after exactly that stutter was traced to it.
///
/// <see cref="CarAirflow"/> is the working replacement - same idea on the particle system, ~30 live
/// particles instead of 160 GameObjects. The code is kept only as reference for a future rewrite
/// should LineRenderer ever start working.
/// </summary>
[Obsolete( "Invisible in this project and expensive on nitro - use CarAirflow." )]
[Title( "Car Contrails" )]
[Category( "Physics" )]
[Icon( "air" )]
public sealed class CarContrails : Component, Component.ExecuteInEditor
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>
	/// Emit points in car-local space (x forward, y left, z up) - the aerodynamic edges a streak peels off.
	/// Defaults line the Golf's roof (front/centre/rear), mirror tips and rear bumper top corners.
	/// </summary>
	[Property] public List<Vector3> EmitPoints { get; set; } = new()
	{
		new( -28f, 26f, 52f ), new( -28f, -26f, 52f ),   // rear roof corners
		new( 8f, 20f, 54f ), new( 8f, -20f, 54f ),       // front roof corners
		new( -10f, 0f, 55f ),                            // roof centre peak
		new( 26f, 22f, 50f ), new( 26f, -22f, 50f ),     // A-pillar tops
		new( 18f, 34f, 40f ), new( 18f, -34f, 40f ),     // mirror tips
		new( 70f, 27f, 22f ), new( 70f, -27f, 22f ),     // front bumper corners
		new( 40f, 32f, 32f ), new( 40f, -32f, 32f ),     // front fender beltline
		new( 0f, 33f, 32f ), new( 0f, -33f, 32f ),       // door beltline
		new( -40f, 32f, 32f ), new( -40f, -32f, 32f ),   // rear quarter beltline
		new( -70f, 28f, 30f ), new( -70f, -28f, 30f ),   // rear bumper top corners
	};

	/// <summary>Streak width in units.</summary>
	[Property, Group( "Look" )] public float Width { get; set; } = 1.2f;

	/// <summary>
	/// Texture for the streak ribbon. A LineRenderer read back from a live streak had BOTH Texture and
	/// Material null, and with nothing to draw with it renders nothing - which is why the contrails stayed
	/// invisible through every colour, alpha, width and blend-mode change. base_trail is the engine's own
	/// ribbon texture, made for exactly this.
	/// </summary>
	[Property, Group( "Look" )] public string StreakTexture { get; set; } = "textures/particles/base_trail.vtex";

	/// <summary>Streak colour/opacity. Carbon's contrails are a cool translucent near-white.</summary>
	[Property, Group( "Look" )] public Color Tint { get; set; } = new( 0.9f, 0.95f, 1f, 0.75f );

	/// <summary>Lower bound for each streak's own random opacity multiplier, rolled once when it spawns - so streaks vary in transparency. 1 disables the variation.</summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float MinRandomOpacity { get; set; } = 0.35f;

	/// <summary>Length (units) of each short streak segment.</summary>
	[Property, Group( "Look" )] public float StreakLength { get; set; } = 32f;

	/// <summary>Points per streak - 2 is a straight segment; raise only if you want a curved one.</summary>
	[Property, Group( "Look" )] public int Segments { get; set; } = 2;

	/// <summary>Trail straight back along the car's own body axis (false), or along the actual travel direction (true) so a drift streams the air off to the side.</summary>
	[Property, Group( "Look" )] public bool FollowVelocity { get; set; } = false;

	/// <summary>How fast each streak rushes backward through the world (units/s). The car's own forward motion adds to this, so the faster you go the harder they rush past.</summary>
	[Property, Group( "Emission" )] public float FlowSpeed { get; set; } = 1000f;

	/// <summary>Base (longest) lifetime of a streak before it despawns and is replaced, in seconds - short, so the airflow keeps refreshing.</summary>
	[Property, Group( "Emission" )] public float Lifetime { get; set; } = 0.22f;

	/// <summary>How much each streak's lifetime is randomised, 0..1 - at 0.5 a streak lives between half and the full <see cref="Lifetime"/>, rolled per streak, so they don't all die in lockstep.</summary>
	[Property, Group( "Emission" ), Range( 0f, 1f )] public float LifetimeVariance { get; set; } = 0.5f;

	/// <summary>Seconds between spawns at each emit point AT FULL SPEED. The interval stretches as speed drops, so the number of streaks scales with how fast the car is going.</summary>
	[Property, Group( "Emission" )] public float SpawnInterval { get; set; } = 0.045f;

	/// <summary>Hard cap on live streaks (pool size) so it can't run away.</summary>
	[Property, Group( "Emission" )] public int MaxStreaks { get; set; } = 160;

	/// <summary>Activation speed (units/s). XenonEffects/Carbon uses 44 m/s ≈ 1732 u/s at engine scale.</summary>
	[Property, Group( "Response" )] public float MinEffectSpeed { get; set; } = 1500f;

	/// <summary>Speed (units/s) at which streaks spawn at their maximum rate.</summary>
	[Property, Group( "Response" )] public float FullEffectSpeed { get; set; } = 2700f;

	/// <summary>Firing nitro forces the streaks to full regardless of speed (Carbon's NOS-style contrails).</summary>
	[Property, Group( "Response" )] public bool FullOnNitro { get; set; } = true;

	/// <summary>
	/// Flat multiplier on every streak's opacity AND on the emission density. The player's own car runs
	/// at 1; AI/other cars are toned down (see <see cref="AutoLowerForAiCars"/>) so the road doesn't turn
	/// into a wall of streaks. Slipstream (drafting) temporarily nudges this up/down at runtime - see
	/// <see cref="SlipstreamLeadBoost"/>/<see cref="SlipstreamTrailSuppress"/>.
	/// </summary>
	[Property, Group( "Response" ), Range( 0f, 1f )] public float VisibilityScale { get; set; } = 1f;

	/// <summary>
	/// If true, a car that is NOT player-controlled (AI/traffic) automatically drops its
	/// <see cref="VisibilityScale"/> to <see cref="AiVisibilityScale"/> on start, so opponents throw a
	/// fainter contrail than the player without per-instance setup.
	/// </summary>
	[Property, Group( "Response" )] public bool AutoLowerForAiCars { get; set; } = true;

	/// <summary>Visibility multiplier applied to AI/other cars when <see cref="AutoLowerForAiCars"/> is on.</summary>
	[Property, Group( "Response" ), Range( 0f, 1f )] public float AiVisibilityScale { get; set; } = 0.4f;

	/// <summary>
	/// Extra visibility AND streak-lifetime boost applied to the car IN FRONT while it is giving another
	/// car a slipstream (its wake is being ridden) - the leading car streams denser, longer-lived air so
	/// the draft reads on screen. Driven by <see cref="SetSlipstreamRole"/>.
	/// </summary>
	[Property, Group( "Slipstream" ), Range( 0f, 1f )] public float SlipstreamLeadBoost { get; set; } = 0.35f;

	/// <summary>Lifetime multiplier applied to the leading car's streaks while it's giving a slipstream - longer-lived streaks make the tunnel of air behind it read.</summary>
	[Property, Group( "Slipstream" ), Range( 1f, 3f )] public float SlipstreamLeadLifetimeScale { get; set; } = 1.8f;

	/// <summary>How much the TRAILING car (the one drafting) suppresses its own contrail spawn while in the wake - it's in still air, so it throws off less. 1 = no change, 0 = fully suppressed.</summary>
	[Property, Group( "Slipstream" ), Range( 0f, 1f )] public float SlipstreamTrailSuppress { get; set; } = 0.35f;

	/// <summary>How fast the slipstream role blends in/out, 1/sec, so entering/leaving a draft doesn't pop.</summary>
	[Property, Group( "Slipstream" ), Range( 1f, 20f )] public float SlipstreamResponse { get; set; } = 5f;

	/// <summary>Editor/preview: force this spawn rate (0..1) so streaks emit while parked. 0 = follow speed.</summary>
	[Property, Group( "Debug" ), Range( 0f, 1f )] public float DebugForce { get; set; } = 0f;

	/// <summary>-1 = trailing (drafting, suppress own spawn), +1 = leading (giving a draft, boost), 0 = neither. Set by the race/draft system via <see cref="SetSlipstreamRole"/>; eased toward internally.</summary>
	float slipstreamRoleTarget;
	float slipstreamRole;

	/// <summary>
	/// Tells this car's contrails what part it's playing in a slipstream right now: +1 leading (giving the
	/// draft), -1 trailing (riding it), 0 neither. Called each frame by whatever detects drafts
	/// (CarStylePoints / the race system); the visual blends smoothly toward the role.
	/// </summary>
	public void SetSlipstreamRole( float role ) => slipstreamRoleTarget = MathX.Clamp( role, -1f, 1f );

	class Streak
	{
		public LineRenderer Line;
		public Vector3 SpawnPos;
		public Vector3 Dir;
		public float Age;
		public float Life;
		public float Opacity;
		public float Length;
		public bool Active;
	}

	readonly List<Streak> streaks = new();
	float[] spawnTimers = Array.Empty<float>();

	Texture streakTexture;
	Curve widthCurve;
	float widthCurveFor = -1f;

	/// <summary>Width-along-length curve that tapers to zero at both tips, so each streak fades softly in and out at its ends instead of cutting off hard. Cached, rebuilt only when <see cref="Width"/> changes.</summary>
	Curve TaperCurve()
	{
		if ( widthCurveFor != Width )
		{
			widthCurve = new Curve();
			widthCurve.AddPoint( 0f, 0f );
			widthCurve.AddPoint( 0.5f, Width );
			widthCurve.AddPoint( 1f, 0f );
			widthCurveFor = Width;
		}

		return widthCurve;
	}

	protected override void OnEnabled() => spawnTimers = new float[EmitPoints?.Count ?? 0];

	protected override void OnStart()
	{
		// Opponents throw a fainter contrail than the player without any per-instance tweaking - a car
		// that reads input from an AI driver (or isn't player-controlled at all) auto-dims here.
		if ( AutoLowerForAiCars && Car.IsValid() && ( Car.IsAiControlled || !Car.IsPlayerControlled ) )
			VisibilityScale = AiVisibilityScale;
	}

	/// <summary>Current visibility factor: base scale plus the leading-car slipstream boost, clamped to 1.</summary>
	float EffectiveVisibility()
	{
		var v = VisibilityScale;
		if ( slipstreamRole > 0f )
			v += SlipstreamLeadBoost * slipstreamRole;
		return MathX.Clamp( v, 0f, 1f );
	}

	protected override void OnDisabled() => ClearStreaks();

	void ClearStreaks()
	{
		foreach ( var s in streaks )
		{
			if ( s.Line.IsValid() )
				s.Line.GameObject.Destroy();
		}

		streaks.Clear();
	}

	protected override void OnUpdate()
	{
		if ( Car is null )
			return;

		if ( spawnTimers.Length != EmitPoints.Count )
			spawnTimers = new float[EmitPoints.Count];

		// RealTime, not Time: RealTime advances in the editor even when not playing, so the emitter
		// animates and despawns in the DebugForce preview. With game Time.Delta (0 when parked in the
		// editor) streaks never age and the pool floods to its cap with frozen, static streaks.
		var dt = RealTime.Delta;

		slipstreamRole = MathX.Approach( slipstreamRole, slipstreamRoleTarget, SlipstreamResponse * dt );

		// Age and animate existing streaks; despawn the expired ones.
		foreach ( var s in streaks )
		{
			if ( !s.Active )
				continue;

			s.Age += dt;
			if ( s.Age >= s.Life )
			{
				Deactivate( s );
				continue;
			}

			UpdateStreakVisual( s );
		}

		// Emit fresh streaks from each body point. The spawn rate scales with speed (SpawnFraction), so
		// the faster the car goes the more contrails it throws off; near the activation threshold they're
		// sparse, at full chat they're dense.
		var flow = SpawnFraction();

		// A car in another's wake (trailing role) sits in still air, so it sheds fewer streaks - stretch
		// the spawn interval by suppressing the density while drafting.
		if ( slipstreamRole < 0f )
			flow *= MathX.Lerp( 1f, SlipstreamTrailSuppress, -slipstreamRole );

		if ( flow > 0.001f && SpawnInterval > 0f )
		{
			var interval = SpawnInterval / MathF.Max( 0.05f, flow );
			var tf = Car.WorldTransform;
			var velocity = Car.Rigidbody.IsValid() ? Car.Rigidbody.Velocity : Vector3.Zero;
			var backDir = FollowVelocity && velocity.Length > 50f ? -velocity.Normal : -tf.Rotation.Forward;

			for ( int i = 0; i < EmitPoints.Count; i++ )
			{
				spawnTimers[i] -= dt;

				var guard = 0;
				while ( spawnTimers[i] <= 0f && guard++ < 6 )
				{
					spawnTimers[i] += interval;
					Spawn( tf.PointToWorld( EmitPoints[i] ), backDir );
				}
			}
		}
	}

	/// <summary>
	/// 0..1 emission-density driver: the car's speed fraction between activation and full speed (so the
	/// number of streaks tracks how fast you're going), or <see cref="DebugForce"/> for a parked preview,
	/// or full on nitro.
	/// </summary>
	float SpawnFraction()
	{
		if ( DebugForce > 0f )
			return DebugForce;

		if ( Car is null )
			return 0f;

		if ( FullOnNitro && Car.IsNitroActive )
			return 1f;

		if ( Car.Speed < MinEffectSpeed )
			return 0f;

		return MathX.Clamp( ( Car.Speed - MinEffectSpeed ) / MathF.Max( 1f, FullEffectSpeed - MinEffectSpeed ), 0f, 1f );
	}

	void UpdateStreakVisual( Streak s )
	{
		if ( !s.Line.IsValid() )
			return;

		var lifeFrac = s.Age / MathF.Max( 0.001f, s.Life );

		// The whole segment travels backward through the world over its life - this is the movement.
		var travel = s.SpawnPos + s.Dir * ( FlowSpeed * s.Age );

		var points = s.Line.VectorPoints;
		points.Clear();
		var segments = Math.Max( 2, Segments );
		for ( int k = 0; k < segments; k++ )
		{
			var t = k / (float)( segments - 1 );
			points.Add( travel - s.Dir * ( t * s.Length ) );
		}

		// Fade in then out across the lifetime (sin gives a smooth 0→1→0).
		var fade = MathF.Sin( lifeFrac * MathF.PI );

		// Opacity is fixed per streak, rolled once at spawn - speed does NOT dilute it. Speed only sets how
		// MANY streaks appear (see SpawnFraction). Folding the speed fraction into the alpha as well meant
		// that at realistic road speeds every streak was multiplied down to a few percent and the effect
		// was invisible exactly when it was supposed to start showing.
		// Written EVERY FRAME, not at pool-creation time. The pool is built once and reused, so anything set
		// only in GetFreeStreak never reaches the streaks that already exist - which is why Additive read
		// back as false on every live line after being switched on. Same trap the particle emitters sprang
		// twice; these are cheap assignments, so the safe place for them is here.
		// Give the ribbon something to draw with. Cached - Texture.Load every frame on every streak would be
		// absurd - and assigned through a local copy because Texturing is a struct.
		streakTexture ??= Texture.Load( StreakTexture );
		if ( streakTexture is not null )
		{
			var tx = s.Line.Texturing;
			if ( tx.Texture != streakTexture )
			{
				tx.Texture = streakTexture;
				s.Line.Texturing = tx;
			}
		}

		s.Line.Additive = true;
		s.Line.Opaque = false;
		s.Line.Lighting = false;
		s.Line.CastShadows = false;
		s.Line.Width = TaperCurve();
		// BUILD THE GRADIENT EXPLICITLY. LineRenderer.Color is a Gradient, and a Gradient keeps colour keys
		// and alpha keys in SEPARATE tracks. Assigning a plain Color fills only the colour track - read back
		// off a live streak, the alpha track was empty - so the opacity carried in that Color may never be
		// what the renderer evaluates. Setting both tracks removes the question.
		var a = Tint.a * s.Opacity * fade * EffectiveVisibility();
		var g = new Gradient( new Gradient.ColorFrame( 0f, Tint.WithAlpha( 1f ) ) );
		g.AddAlpha( new Gradient.AlphaFrame( 0f, a ) );
		s.Line.Color = g;
		s.Line.Enabled = true;
	}

	void Spawn( Vector3 pos, Vector3 dir )
	{
		var s = GetFreeStreak();
		if ( s is null )
			return;

		s.SpawnPos = pos;
		s.Dir = dir;
		s.Age = 0f;
		s.Life = Lifetime * ( 1f - LifetimeVariance * Random.Shared.NextSingle() );

		// The car giving a slipstream streams longer-lived air off its tail, so the draft tunnel reads.
		if ( slipstreamRole > 0f )
			s.Life *= MathX.Lerp( 1f, SlipstreamLeadLifetimeScale, slipstreamRole );

		s.Length = StreakLength;
		s.Opacity = MinRandomOpacity + Random.Shared.NextSingle() * ( 1f - MinRandomOpacity );
		s.Active = true;

		UpdateStreakVisual( s );
	}

	/// <summary>Reuses a dead streak's holder, or spins up a new one (world-anchored identity, like CarSkidmarks) up to <see cref="MaxStreaks"/>.</summary>
	Streak GetFreeStreak()
	{
		foreach ( var s in streaks )
		{
			if ( !s.Active )
				return s;
		}

		if ( streaks.Count >= MaxStreaks )
			return null;

		var go = Scene.CreateObject();
		go.Name = "contrail";
		// These are a runtime particle pool - they must never be written into the .scene/.prefab file.
		// Without this, running the emitter in-editor (ExecuteInEditor + DebugForce preview) floods the
		// scene with hundreds of frozen streak objects that then save at stale world positions - exactly
		// the "contrails in the wrong place" bug. NotSaved keeps them purely transient; Hidden keeps the
		// pool out of the editor outliner.
		go.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		go.WorldPosition = Vector3.Zero;
		go.WorldRotation = Rotation.Identity;
		go.WorldScale = 1f;

		var line = go.Components.Create<LineRenderer>();
		line.UseVectorPoints = true;
		line.VectorPoints = new List<Vector3>();
		line.Face = SceneLineObject.FaceMode.Camera;
		line.Width = TaperCurve();
		line.Color = Tint;
		line.Opaque = false;

		// ADDITIVE. A contrail is disturbed air catching light, not a solid ribbon - and on a night track an
		// alpha-blended white line at 60% over dark asphalt is nearly the same colour as the asphalt. It is
		// also the last untested reason for these being invisible: Texturing came back with both Texture and
		// Material null, so whatever the default blend path is, additive takes it out of the question.
		line.Additive = true;
		line.Lighting = false;
		line.CastShadows = false;
		line.Enabled = false;

		var streak = new Streak { Line = line };
		streaks.Add( streak );
		return streak;
	}

	void Deactivate( Streak s )
	{
		s.Active = false;
		if ( s.Line.IsValid() )
			s.Line.Enabled = false;
	}
}
