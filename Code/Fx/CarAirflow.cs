using System;
using System.Linq;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Airflow streaks torn off the car at speed, built on the engine's particle system.
///
/// Replaces the LineRenderer pool in <see cref="CarContrails"/>, which spawns and updates correctly -
/// verified by reading the live objects: ninety of them, enabled, real world-space points, populated colour
/// AND alpha tracks, additive, textured - and still draws nothing. A LineRenderer placed in the scene by
/// hand with default settings, 20 units wide and opaque, is equally invisible, so whatever the cause is it
/// sits below CarContrails and not inside it. Rather than keep chasing it, this rebuilds the effect on the
/// system that is already proven to work in this project: the same ParticleEffect + emitter + renderer
/// stack that CarSparks uses.
///
/// The old component is left in place and untouched, so the two can be compared and this one dropped if it
/// turns out worse.
/// </summary>
[Title( "Car Airflow" )]
[Category( "Physics" )]
[Icon( "air" )]
public sealed class CarAirflow : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>
	/// Radius of the ring the streaks are born on, in units. The emitter spawns around the car rather than
	/// from a list of hand-placed points: a ring needs one number where the old component needed nineteen
	/// positions maintained against the body shape, and it stays right if the car model ever changes.
	/// </summary>
	[Property, Group( "Shape" )] public float Radius { get; set; } = 34f;

	/// <summary>
	/// How many concentric rings shed at once. One reads as a thin hoop; two or three give the burst a
	/// body, like a shockwave leaving the car rather than a single outline.
	///
	/// They all feed ONE ParticleEffect from the same object - one pool, one renderer, one trail
	/// setup - so a third ring costs a third more particles and nothing else. At the default rate that
	/// is ~24 alive per ring, so even three sit far under the pool.
	/// </summary>
	[Property, Group( "Shape" ), Range( 1, 4 )] public int RingCount { get; set; } = 3;

	/// <summary>Radius added per extra ring, units. 12 puts three rings at 34 / 46 / 58 - visibly separate without the outer one leaving the car's silhouette.</summary>
	[Property, Group( "Shape" ), Range( 0f, 40f )] public float RingRadiusStep { get; set; } = 12f;

	/// <summary>Density of each ring beyond the first, as a share of the innermost. Below 1 the outer rings read as a fading halo instead of three equal hoops.</summary>
	[Property, Group( "Shape" ), Range( 0.2f, 1f )] public float OuterRingDensity { get; set; } = 0.7f;

	/// <summary>How much of the ring's radius the spawn band occupies. A little thickness stops every streak starting on exactly the same circle, which reads as a hoop rather than as flow.</summary>
	[Property, Group( "Shape" ), Range( 0f, 1f )] public float Thickness { get; set; } = 0.35f;

	/// <summary>Squashes the ring across the car's width, 1 = circular. The car is wider than it is tall, so a flattened ring hugs the body instead of standing proud of the roof.</summary>
	[Property, Group( "Shape" ), Range( 0.2f, 1f )] public float Flatness { get; set; } = 0.85f;

	/// <summary>How far behind the car's origin the ring sits, in units. Behind the cabin, where the air has actually separated.</summary>
	[Property, Group( "Shape" )] public float BackOffset { get; set; } = -18f;

	/// <summary>
	/// Height of the ring's centre above the car's origin, in units. Together with <see cref="Radius"/> this
	/// decides whether the ring reaches over the roofline - the streaks only appear where the ring is, so a
	/// ring sitting low and behind produces flow that is only ever visible past the tail.
	/// </summary>
	[Property, Group( "Shape" )] public float Height { get; set; } = 22f;

	/// <summary>
	/// Stands the ring across the direction of travel instead of leaving it lying flat.
	///
	/// A ring emitter spawns in the plane perpendicular to its object's local UP - the same axis convention
	/// the cone emitter turned out to use. Left at the car's own rotation that plane is HORIZONTAL, so the
	/// streaks are born on an oval lying around the car at floor level rather than on a cross-section of the
	/// body, which reads as them appearing off to the sides and far away. A quarter turn puts local up along
	/// the car's nose and the ring stands upright, hugging the body.
	///
	/// A property rather than a constant because the axis convention is worth being able to flip without a
	/// recompile - guessing it wrong once already cost this project several passes.
	/// </summary>
	[Property, Group( "Shape" )] public bool RingFacesTravel { get; set; } = true;

	/// <summary>Speed (units/s) the streaks are thrown backward at, relative to the car. This is what makes them stream past rather than hang.</summary>
	[Property, Group( "Flow" )] public float FlowSpeed { get; set; } = 2400f;

	/// <summary>Seconds a streak lives. Short - this is disturbed air, not smoke.</summary>
	[Property, Group( "Flow" )] public float Lifetime { get; set; } = 0.13f;

	/// <summary>Streaks per second at <see cref="FullEffectSpeed"/>, scaling down to nothing at <see cref="MinEffectSpeed"/>.</summary>
	[Property, Group( "Flow" ), Range( 0f, 400f )] public float Rate { get; set; } = 165f;

	/// <summary>Speed (units/s) at which streaks start appearing at all.</summary>
	[Property, Group( "Response" )] public float MinEffectSpeed { get; set; } = 1100f;

	/// <summary>Speed at which the effect runs at its full rate.</summary>
	[Property, Group( "Response" )] public float FullEffectSpeed { get; set; } = 2700f;

	/// <summary>Full rate whenever nitro is firing, whatever the speed.</summary>
	[Property, Group( "Response" )] public bool FullOnNitro { get; set; } = true;

	/// <summary>
	/// Seconds for the flow to reach full density when it switches on (nitro, or crossing
	/// MinEffectSpeed). Short enough to still read as a punch, long enough that the onset is spread
	/// over several frames instead of landing in one.
	///
	/// It exists because the density used to STEP: below MinEffectSpeed the rate is a hard zero, and
	/// nitro forced it straight to full, so the emitter went 0 -> 230/s between two frames and dumped
	/// what it had been holding as a single ring - the halo, and the hitch that came with it. This is
	/// The note that used to sit here said this was NOT the MaxParticles cap, on the grounds that only ~24
	/// particles are ever alive against a pool of 400. That arithmetic describes the STEADY state and was
	/// measured correct - 65 alive under sustained nitro. It simply was not what the pool was doing: on the
	/// frame nitro is pressed the emitters dump 787-1196 at once and fill it. 0.09 was too short to spread
	/// that; 0.2 halves the slope, and <see cref="PoolPerRing"/> bounds whatever still lands in one frame.
	/// </summary>
	[Property, Group( "Response" ), Range( 0.02f, 0.5f )] public float OnsetSeconds { get; set; } = 0.2f;

	/// <summary>Seconds for the flow to fade out when it switches off. Slower than the onset - air does not stop dead.</summary>
	[Property, Group( "Response" ), Range( 0.05f, 1f )] public float FadeSeconds { get; set; } = 0.25f;

	/// <summary>
	/// Particle pool per ring. Total is this times <see cref="RingCount"/>.
	///
	/// Was 400 (1200 total), chosen so the pool "never clips the burst" - which turned out to be the
	/// problem rather than the safety margin. Measured: the steady flow holds 65 particles under nitro and
	/// ~110 at cruise, but the frame nitro is PRESSED dumps 787-1196 in one go, filling the pool and
	/// costing a 92ms frame. The burst is the effect worth keeping, so it is bounded rather than removed:
	/// 140 a ring leaves the flash six times the steady density while making a 1200-particle dump
	/// impossible. Raise it if the flash ever looks thin - the frame cost scales with it.
	/// </summary>
	/// <remarks>
	/// Deliberately NOT a [Property]. s&box serialises every [Property] into the prefab on save - including
	/// values identical to the initialiser, as "Lifetime": 0.55 in test_car.prefab shows - and the prefab
	/// then wins on load. That gave this number three homes (code plus two prefabs) which drifted: the
	/// prefab was running MaxSparks 90 against 70 in source, so a source edit did nothing. Without the
	/// attribute nothing is serialised and the code is the only copy. Still public, so game logic and
	/// Backfire integration can set it at runtime; it simply cannot be authored per-prefab any more.
	/// </remarks>
	public int PoolPerRing { get; set; } = 90;
	/// <summary>
	/// Scales the flow down when the machine cannot keep up, instead of letting it cost whatever it costs.
	///
	/// This exists because a fixed pool ceiling is a tuning for ONE machine, not a fix. The frame cost of
	/// this effect scales with particles created per frame, and particles created per frame scale with
	/// delta time - so a slower machine spawns MORE per frame and gets slower still. That feedback is why
	/// a hitch measured here would arrive worse, not milder, on weaker hardware. Dividing the budget by the
	/// smoothed frame time cuts the loop: the further behind the machine falls, the thinner the flow, and
	/// the cost stays bounded on hardware that cannot be tested here.
	/// </summary>
	[Property, Group( "Performance" )] public bool AdaptiveQuality { get; set; } = true;

	/// <summary>Frame time the effect aims to fit inside, seconds. Past this the flow starts thinning. 11ms is ~90fps.</summary>
	[Property, Group( "Performance" ), Range( 0.005f, 0.05f )] public float FrameBudget { get; set; } = 0.011f;

	/// <summary>Floor on the adaptive scale - how thin the flow is allowed to get before it stops giving ground.</summary>
	[Property, Group( "Performance" ), Range( 0.1f, 1f )] public float MinQuality { get; set; } = 0.3f;

	/// <summary>Force this rate fraction (0..1) regardless of speed, for previewing while parked. 0 follows speed.</summary>
	[Property, Group( "Response" ), Range( 0f, 1f )] public float DebugForce { get; set; } = 0f;

	/// <summary>
	/// Logs one line a second with the worst frame in that second and the state this component was in for it.
	/// The point is to settle whether a reported hitch belongs to this effect at all: if the worst frames
	/// carry toggle=True, the cost is tearing the emitters down and standing them back up; if they land on
	/// ordinary frames with the emitters long since live, it is something else on the nitro edge and this
	/// component is a bystander. Leave off in normal play - it logs from OnUpdate, once per second.
	/// </summary>
	[Property, Group( "Response" )] public bool LogStutter { get; set; } = false;

	/// <summary>
	/// How much longer a streak lives while this car is LEADING a slipstream, as a multiplier on
	/// <see cref="Lifetime"/>.
	///
	/// The base lifetime is deliberately short - streaks now leave at 2400 u/s, so the same duration that
	/// used to be a modest wake would throw them halfway across the track. Spending that budget here is the
	/// trade: ordinary flow dies quickly and cheaply, and the one case worth seeing at length, the tunnel of
	/// air behind a car being drafted, gets the long streaks instead.
	/// </summary>
	[Property, Group( "Slipstream" ), Range( 1f, 4f )] public float SlipstreamLifetimeScale { get; set; } = 2.4f;

	/// <summary>How much the density rises while leading a draft.</summary>
	[Property, Group( "Slipstream" ), Range( 1f, 3f )] public float SlipstreamRateScale { get; set; } = 1.5f;

	/// <summary>
	/// Density multiplier for the car RIDING the draft, at full effect. A car tucked into another's wake is
	/// sitting in air that has already been pulled along with the car in front, so there is less flow across
	/// its own body to shed - which is the same reason drafting works at all.
	/// </summary>
	[Property, Group( "Slipstream" ), Range( 0f, 1f )] public float SlipstreamTrailSuppress { get; set; } = 0.65f;

	/// <summary>How fast (1/sec) the visual eases between slipstream roles, so a draft starting or breaking never snaps.</summary>
	[Property, Group( "Slipstream" ), Range( 1f, 20f )] public float SlipstreamResponse { get; set; } = 5f;

	float slipstreamRoleTarget;
	float slipstreamRole;

	/// <summary>
	/// +1 leading (giving the draft), -1 trailing (riding it), 0 neither. Same signature as
	/// <see cref="CarContrails.SetSlipstreamRole"/> so CarStylePoints can drive either component.
	/// </summary>
	public void SetSlipstreamRole( float role ) => slipstreamRoleTarget = MathX.Clamp( role, -1f, 1f );

	/// <summary>Length of a streak's trail in seconds.</summary>
	[Property, Group( "Look" )] public float TrailLife { get; set; } = 0.16f;

	/// <summary>Width of the trail at its head, tapering to nothing at the tail.</summary>
	[Property, Group( "Look" )] public float TrailWidth { get; set; } = 1.6f;

	/// <summary>Colour of the streaks. Kept pale and cool - this is air catching light, not exhaust.</summary>
	/// <summary>Colour of the BURST - the nitro shockwave. Left exactly as it reads today.</summary>
	[Property, Group( "Look" )] public Color Tint { get; set; } = new( 0.85f, 0.92f, 1f );

	/// <summary>
	/// Colour of the ordinary flow torn off at speed. Paler and closer to white than the burst: the
	/// shockwave is an event and should announce itself, while the streaks that stream past all the
	/// time are just moving air and read better as a hint than as a statement.
	/// </summary>
	[Property, Group( "Look" )] public Color CruiseTint { get; set; } = new( 0.96f, 0.98f, 1f );

	/// <summary>
	/// Peak opacity of a burst streak. Pulled 0.2 -> 0.13: the ring stands proud of the roofline, so
	/// whatever it draws is read against the sky rather than against the car, and at 0.2 that edge was
	/// solid enough to look like geometry. Thinning it lets the overshoot pass as air instead.
	/// </summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float Opacity { get; set; } = 0.13f;

	/// <summary>
	/// Opacity of the ordinary at-speed flow - fainter than the burst, for the same reason CruiseTint is
	/// paler. Cut harder than the burst (0.09 -> 0.05) because this one is on screen continuously.
	/// </summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float CruiseOpacity { get; set; } = 0.05f;

	/// <summary>Seconds the look takes to cross between the cruise flow and the burst, so nitro does not snap the colour.</summary>
	[Property, Group( "Look" ), Range( 0.02f, 1f )] public float LookBlendSeconds { get; set; } = 0.12f;

	GameObject holder;
	ParticleEffect effect;
	/// <summary>The concentric emitters, innermost first. All on the holder, all feeding one effect.</summary>
	readonly List<ParticleRingEmitter> rings = new();

	/// <summary>Innermost ring - kept for the null checks that used to guard a single emitter.</summary>
	ParticleRingEmitter ring => rings.Count > 0 ? rings[0] : null;

	/// <summary>
	/// The effect itself. Off, and off by default: it is a chase-camera effect - from the cockpit the streaks are behind
	/// the player and never in frame - and it holds a particle pool and a renderer whether or not anyone sees it. Turn it
	/// on to have the airflow back.
	/// </summary>
	[Property] public bool AirflowOn { get; set; }

	protected override void OnEnabled()
	{
		if ( !AirflowOn )
			return;

		// Parented to the car, unlike the spark bursts: the ring has to travel with the body it is shedding
		// off, and the streaks are given their backward velocity relative to it.
		holder = new GameObject( GameObject, true, "car airflow" );
		holder.Tags.Add( "particles" );   // left out of the envmap probes' pictures
		holder.LocalPosition = new Vector3( BackOffset, 0f, Height );
		holder.LocalRotation = RingFacesTravel ? Rotation.FromPitch( 90f ) : Rotation.Identity;

		effect = holder.AddComponent<ParticleEffect>();
		// Headroom for every ring at once. ~24 alive per ring at the default rate, far more at the
		// slipstream extremes - 400 each keeps the pool from ever being the thing that clips the burst.
		effect.MaxParticles = PoolPerRing * Math.Clamp( RingCount, 1, 4 );
		effect.Lifetime = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = Lifetime * 0.6f, ConstantB = Lifetime };
		// ZERO, deliberately. StartVelocity is a SPEED along whatever direction the emitter hands the
		// particle, and a ring with VelocityFromCenter and VelocityFromRing both at zero hands it nothing -
		// so the speed was being applied along an undefined axis and every streak set off somewhere
		// different. All the motion comes from InitialVelocity below, which is one shared vector, and one
		// shared vector is what makes the streaks parallel and straight.
		effect.StartVelocity = 0f;

		// STRAIGHT, and that is the whole point of the request: a trail draws the path a particle actually
		// took, so anything that bends the path bends the streak. No gravity, no damping, no collision -
		// each streak is a ruler-straight line from where it was born to where it dies.
		effect.Force = false;
		effect.Damping = 0f;
		effect.Collision = false;

		effect.ApplyColor = true;
		effect.Tint = Tint;
		effect.ApplyAlpha = true;
		effect.Alpha = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = Opacity, ConstantB = 0f };

		var trail = holder.AddComponent<ParticleTrailRenderer>();
		trail.LifeTime = TrailLife;
		trail.PointDistance = 6f;
		trail.MaxPoints = 4;          // a straight line needs no more than a couple of points
		trail.TintFromParticle = true;
		trail.ScaleFromParticle = false;
		trail.Opaque = false;
		trail.CastShadows = false;

		// Set the gradient explicitly. A ParticleTrailRenderer's Color defaults to a CYAN ramp, and
		// TintFromParticle multiplies onto it rather than replacing it - which is exactly how the spark
		// trails came out turquoise. White plus a fade to nothing along the tail.
		var g = new Gradient( new Gradient.ColorFrame( 0f, Color.White ) );
		g.AddAlpha( new Gradient.AlphaFrame( 0f, 1f ) );
		g.AddAlpha( new Gradient.AlphaFrame( 1f, 0f ) );
		trail.Color = g;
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

		// One emitter per ring, all on the holder so every one of them feeds the single effect above.
		rings.Clear();
		for ( var i = 0; i < Math.Clamp( RingCount, 1, 4 ); i++ )
		{
			var r = holder.AddComponent<ParticleRingEmitter>();
			r.Radius = Radius + RingRadiusStep * i;
			r.Thickness = Thickness;
			r.Flatness = Flatness;

			// The one emitter parameter this component never assigned, so it ran on the engine default. It
			// emits per 100 units MOVED, which at 2600 units/s is a second, speed-driven spawn source
			// stacked on Rate - and nitro is exactly when speed climbs. Everything else here is written
			// explicitly for this reason; this was the gap.
			r.RateOverDistance = 0f;
			r.Angle = 360f;
			r.VelocityFromCenter = 0f;   // no outward puff - the flow is backward, not radial
			r.VelocityFromRing = 0f;
			r.Loop = true;
			r.Rate = 0f;
			r.Burst = 0f;
			rings.Add( r );
		}
	}

	protected override void OnDisabled()
	{
		holder?.Destroy();
		holder = null;
		effect = null;
		rings.Clear();   // the emitters lived on the holder that just went with it
	}

	protected override void OnUpdate()
	{
		if ( !AirflowOn )
			return;

		if ( !ring.IsValid() || !effect.IsValid() || !Car.IsValid() )
			return;

		LogStutterFrame();

		// Backward in the car's own frame, so the streaks stream past the body. Written every frame rather
		// than at build time - the emitters in this project have caught me out three times by keeping their
		// creation-time values while the code that set them had long since changed.
		holder.LocalPosition = new Vector3( BackOffset, 0f, Height );
		holder.LocalRotation = RingFacesTravel ? Rotation.FromPitch( 90f ) : Rotation.Identity;
		// The only velocity the streaks get: straight astern in the car's own frame, identical for every
		// particle. Anything per-particle here would bend the fan apart again.
		effect.StartVelocity = 0f;   // also written here: set only in OnEnabled it never reaches an emitter that already exists
		effect.InitialVelocity = -Car.WorldRotation.Forward * FlowSpeed;

		// The last setting in this component that was still assigned only at build time - the same trap the
		// notes above describe three times over. It matters more than the others: the pool is what bounds
		// the press-frame dump, so an effect built before the value changed would keep the old ceiling.
		effect.MaxParticles = PoolPerRing * Math.Clamp( RingCount, 1, 4 );

		slipstreamRole = MathX.Approach( slipstreamRole, slipstreamRoleTarget, SlipstreamResponse * Time.Delta );
		var lead = MathX.Clamp( slipstreamRole, 0f, 1f );

		// Lifetime and density both stretch while leading a draft; the trailing car sits in still air and is
		// left alone.
		var life = Lifetime * MathX.Lerp( 1f, SlipstreamLifetimeScale, lead );
		effect.Lifetime = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Seed, ConstantA = life * 0.6f, ConstantB = life };

		// LOOK: burst vs cruise. The shockwave keeps Tint/Opacity untouched; everything else runs the
		// paler, more transparent CruiseTint/CruiseOpacity. Eased so the crossover is not a pop.
		var burstTarget = Car.IsNitroActive ? 1f : 0f;
		burst = MathX.Approach( burst, burstTarget, Time.Delta / MathF.Max( 0.02f, LookBlendSeconds ) );

		effect.Tint = Color.Lerp( CruiseTint, Tint, burst );
		var alpha = MathX.Lerp( CruiseOpacity, Opacity, burst );
		effect.Alpha = new ParticleFloat { Type = ParticleFloat.ValueType.Range, Evaluation = ParticleFloat.EvaluationType.Life, ConstantA = alpha, ConstantB = 0f };

		// DENSITY IS RAMPED, never stepped - see OnsetSeconds. Fast attack, slower release.
		var target = Fraction();
		var ramp = target > density
			? 1f / MathF.Max( 0.02f, OnsetSeconds )
			: 1f / MathF.Max( 0.05f, FadeSeconds );
		density = MathX.Approach( density, target, ramp * Time.Delta );

		// While there is nothing to shed, the emitters are switched OFF rather than left running at a
		// rate of zero. An emitter that keeps ticking with nothing to emit is exactly what accumulates
		// the backlog this component was releasing in one lump the moment nitro raised the rate.
		// Heavily smoothed: this must track how fast the machine IS, not react to the single long frame the
		// burst itself causes - reacting to that would pump the flow thin and thick every time nitro fires.
		frameTime = frameTime <= 0f ? Time.Delta : MathX.Lerp( frameTime, Time.Delta, 0.03f );
		var qualityTarget = AdaptiveQuality
			? MathX.Clamp( FrameBudget / MathF.Max( 0.0001f, frameTime ), MathX.Clamp( MinQuality, 0.1f, 1f ), 1f )
			: 1f;
		quality = MathX.Approach( quality, qualityTarget, Time.Delta );

		var live = density > 0.002f;


		// Leading thickens the flow, riding thins it - opposite ends of the same signed role.
		var draft = MathX.Clamp( -slipstreamRole, 0f, 1f );
		var baseRate = Rate * density * quality
			* MathX.Lerp( 1f, SlipstreamRateScale, lead )
			* MathX.Lerp( 1f, SlipstreamTrailSuppress, draft );

		for ( var i = 0; i < rings.Count; i++ )
		{
			var r = rings[i];
			if ( !r.IsValid() )
				continue;

			if ( r.Enabled != live )
			{
				r.Enabled = live;
				toggledLastFrame = true;
			}

			if ( !live )
				continue;

			// Written every frame, like everything else here: an emitter that already exists never sees
			// a value set only at build time.
			r.Radius = Radius + RingRadiusStep * i;
			r.Thickness = Thickness;
			r.Flatness = Flatness;

			// The one emitter parameter this component never assigned, so it ran on the engine default. It
			// emits per 100 units MOVED, which at 2600 units/s is a second, speed-driven spawn source
			// stacked on Rate - and nitro is exactly when speed climbs. Everything else here is written
			// explicitly for this reason; this was the gap.
			r.RateOverDistance = 0f;

			// The outer rings run thinner, so the burst fades outward instead of reading as N hoops.
			r.Rate = i == 0 ? baseRate : baseRate * MathX.Clamp( OuterRingDensity, 0.2f, 1f );
			// Rate is a ParticleFloat, not a float - the assignment above goes through an implicit conversion,
			// and what that conversion puts in the fields is exactly what decides the real spawn rate.
			if ( i == 0 )
			{
				rate0A = r.Rate.ConstantA;
				rate0B = r.Rate.ConstantB;
				rate0Type = r.Rate.Type.ToString();
				rate0Eval = r.Rate.Evaluation.ToString();
			}
		}
	}

	/// <summary>
	/// Once a second, reports the frame count, the average, and the WORST single frame in that second along
	/// with the state that frame ran in. See <see cref="LogStutter"/>.
	///
	/// The alignment is the point, and it is why this sits at the TOP of OnUpdate: Time.Delta measures the
	/// frame that just ENDED, and neither <see cref="density"/> nor <see cref="toggledLastFrame"/> has been
	/// rewritten yet, so all three describe the same frame. Sample them after the update and the spike would
	/// be blamed on the state that followed it.
	/// </summary>
	void LogStutterFrame()
	{
		if ( !LogStutter )
		{
			// Reset the window too, so switching the probe back on mid-session does not fold a stale
			// partial second into the first line it prints.
			windowElapsed = 0f; windowFrames = 0; windowTotal = 0f; windowWorst = 0f; windowToggles = 0; peakParticles = 0;
			toggledLastFrame = false;
			return;
		}

		// Only the player's component reports. Four cars logging the same engine-wide frame time is three
		// copies of one number.
		if ( Car.IsAiControlled )
		{
			toggledLastFrame = false;
			return;
		}

		var dt = Time.Delta;
		windowFrames++;
		windowTotal += dt;

		if ( dt > windowWorst )
		{
			windowWorst = dt;
			worstToggle = toggledLastFrame;
			worstDensity = density;
			worstNitro = Car.IsNitroActive;
			worstSpeed = Car.Speed;
		}

		if ( toggledLastFrame )
			windowToggles++;

		var alive = effect.Particles?.Count ?? 0;
		if ( alive > peakParticles )
			peakParticles = alive;

		toggledLastFrame = false;

		// Report on a fixed wall-clock window rather than on a threshold. A threshold has to guess how big
		// a hitch is worth printing, and the previous guess (2.5x the average) was silent at 144fps, where
		// a 15ms stall is plainly felt but only 2.1x. An unconditional line per second cannot be silent:
		// if these stop appearing the probe is not running, which is itself the answer.
		windowElapsed += dt;
		if ( windowElapsed < 1f )
			return;

		var avg = windowTotal / MathF.Max( 1, windowFrames );

		// MaxParticles is assigned ONLY in the build method, and this file already carries three notes about
		// build-time values never reaching an emitter that already exists. So print what the pool actually
		// is at runtime rather than what the source says it should be - if live is pinned at max, the
		// emitter has nowhere to write and the flow visibly stops until room frees up.
		// rings.Count is what THIS component believes it owns; the second number counts the emitters actually
		// sitting on the holder. Build() calls rings.Clear(), which empties the list without destroying the
		// components - so if OnEnabled ever runs without a matching OnDisabled, every rebuild leaves its
		// emitters behind, all still feeding the one pool. A gap between these two numbers is that leak, and
		// the measured rate is what it costs.
		var liveEmitters = holder.IsValid() ? holder.Components.GetAll<ParticleRingEmitter>().Count() : 0;

		Log.Info( $"[airflow] {windowFrames}f avg {avg * 1000f:F1}ms | WORST {windowWorst * 1000f:F1}ms (density={worstDensity:F2} nitro={worstNitro} speed={worstSpeed:F0}) | pool {peakParticles}/{effect.MaxParticles} | emitters {rings.Count}/{liveEmitters} | ring0 {rate0Type} A={rate0A:F0} | quality {quality:F2}" );

		windowElapsed = 0f; windowFrames = 0; windowTotal = 0f; windowWorst = 0f; windowToggles = 0; peakParticles = 0;
	}

	bool toggledLastFrame;
	float windowElapsed, windowTotal, windowWorst, worstDensity, worstSpeed;
	int windowFrames, windowToggles, peakParticles;

	/// <summary>What the innermost emitter's Rate actually holds after the implicit float conversion.</summary>
	float rate0A, rate0B;

	/// <summary>Smoothed frame time and the adaptive scale derived from it. See AdaptiveQuality.</summary>
	float frameTime, quality = 1f;
	string rate0Type = "?", rate0Eval = "?";
	bool worstToggle, worstNitro;

	/// <summary>Smoothed density - the value the emitters actually run on. See OnsetSeconds.</summary>
	float density;

	/// <summary>0 = ordinary flow, 1 = nitro shockwave. Eased; drives tint and opacity only, never the shape.</summary>
	float burst;

	/// <summary>0..1 density: speed between the activation and full thresholds, or forced for a parked preview.</summary>
	float Fraction()
	{
		if ( DebugForce > 0f )
			return DebugForce;

		if ( FullOnNitro && Car.IsNitroActive )
			return 1f;

		if ( Car.Speed < MinEffectSpeed )
			return 0f;

		return MathX.Clamp( ( Car.Speed - MinEffectSpeed ) / MathF.Max( 1f, FullEffectSpeed - MinEffectSpeed ), 0f, 1f );
	}
}
