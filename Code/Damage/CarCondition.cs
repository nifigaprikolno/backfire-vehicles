using System;
using Sandbox;

/// <summary>The parts of the car that wear (and can be repaired in the service).</summary>
public enum CarNode
{
	TireFrontLeft,
	TireFrontRight,
	TireRearLeft,
	TireRearRight,
	Brakes,
	Suspension,
	Engine,
	Glass,
	Body,
}

/// <summary>
/// P1: the state of the car. Every node wears from 0 (new) to 1 (worn out) from what happens on the stage - the
/// surface under the wheels, slip, braking, landings, hits - and wear takes a modest toll on how the car drives. It
/// never stops the car. The owner of the car simulates and syncs the numbers; the navigator's tablet shows them and
/// the service (P3) repairs them through <c>Repair</c>.
/// </summary>
[Title( "Car Condition" )]
[Category( "Vehicles" )]
[Icon( "build_circle" )]
public sealed class CarCondition : Component
{
	// ---- wear rates (fraction of the node per second under the stated conditions) ----
	[Property, Group( "Wear" )] public float TireRate { get; set; } = 1f / 2000f;

	/// <summary>
	/// How many times faster a tyre wears while it spins (wheelspin). Was a flat 4 for any slip, which a front-wheel-drive
	/// car pays all the time: its front axle spins under power and pushes wide in every corner.
	/// </summary>
	[Property, Group( "Wear" ), Range( 1f, 6f )] public float SpinWearMultiplier { get; set; } = 2.5f;

	/// <summary>How much of that extra a plain sideways slide (no wheelspin) costs: 0 = nothing, 1 = same as spinning.</summary>
	[Property, Group( "Wear" ), Range( 0f, 1f )] public float SlideWearShare { get; set; } = 0.5f;
	[Property, Group( "Wear" )] public float BrakeRate { get; set; } = 1f / 180f;
	[Property, Group( "Wear" )] public float EngineRate { get; set; } = 1f / 2400f;
	[Property, Group( "Wear" )] public float GlassRate { get; set; } = 1f / 2400f;

	/// <summary>
	/// Fraction of the suspension worn per second for each wheel that is pressed all the way to its stop (the depth into
	/// <see cref="OvertravelFull"/> scales it). It used to be a flat 0.0015 added on every physics step (~0.09 per second
	/// per wheel at 60 Hz), then 1/600 on the bump stop's first step: a landing that bottoms for a fraction of a second then
	/// cost 0.1% and the suspension seemed to wear only from hits. A hard landing now costs a visible percent or so.
	/// </summary>
	[Property, Group( "Wear" )] public float SuspensionRate { get; set; } = 1f / 40f;

	/// <summary>
	/// What the suspension can work off is its whole travel. When the ground asks a wheel to go further than that
	/// (<see cref="WheelState.Overtravel"/>: a landing, a rock or a rut the springs and the bump stop cannot take), it is damaged. The
	/// overtravel, as a share of the travel, that costs the full <see cref="SuspensionRate"/> per second.
	/// </summary>
	[Property, Group( "Wear" ), Range( 0.02f, 1f )] public float OvertravelFull { get; set; } = 0.35f;

	/// <summary>
	/// What the suspension wears from age alone over one stage (4%), whatever its length: the wear follows the distance driven,
	/// scaled by the length of the stage that is loaded (<see cref="FallbackStageKm"/> when none is).
	/// </summary>
	[Property, Group( "Wear" ), Range( 0f, 0.1f )] public float SuspensionStageWear { get; set; } = 0.04f;

	[Property, Group( "Wear" ), Range( 1f, 30f )] public float FallbackStageKm { get; set; } = 7f;

	/// <summary>Optional override for total stage length in metres (when &gt; 0, overrides <see cref="FallbackStageKm"/>).</summary>
	[Property, Group( "Wear" )] public float StageLengthMetersOverride { get; set; }

	/// <summary>When true (e.g. during service/repair menus), wear accumulation pauses while effects still update.</summary>
	[Property, Group( "Wear" )] public bool PauseWear { get; set; }

	/// <summary>How much of the suspension a hit takes, relative to the body (the body takes 1).</summary>
	[Property, Group( "Wear" ), Range( 0f, 1f )] public float SuspensionHitShare { get; set; } = 0.30f;

	// ---- what a fully worn node costs ----
	// The losses grow faster than the wear (Curve): a scratched part is nearly as good as new, a beaten one is felt.

	/// <summary>Grip a fully worn tyre loses, PER WHEEL: one bald or cut tyre unbalances the car (it slides at that corner).</summary>
	[Property, Group( "Effect" ), Range( 0f, 0.6f )] public float TireGripLoss { get; set; } = 0.42f;
	[Property, Group( "Effect" ), Range( 0f, 0.8f )] public float BrakeLoss { get; set; } = 0.55f;
	[Property, Group( "Effect" ), Range( 0f, 0.8f )] public float EngineLoss { get; set; } = 0.50f;


	/// <summary>
	/// Engine wear from which it misfires under load: short cuts of power, more often the more worn it is
	/// (<see cref="MisfireCut"/> of the torque is left during one).
	/// </summary>
	[Property, Group( "Effect" ), Range( 0f, 1f )] public float MisfireFrom { get; set; } = 0.30f;
	[Property, Group( "Effect" ), Range( 0f, 1f )] public float MisfireCut { get; set; } = 0.35f;

	[Property, Group( "Effect" ), Range( 0f, 0.8f )] public float DamperLoss { get; set; } = 0.60f;

	/// <summary>Spring rate a fully worn suspension loses: the car sits lower, rolls and bottoms out more.</summary>
	[Property, Group( "Effect" ), Range( 0f, 0.6f )] public float SpringSag { get; set; } = 0.30f;

	/// <summary>Grip lost on every wheel by a fully worn suspension (bent arms, wrong camber and toe).</summary>
	[Property, Group( "Effect" ), Range( 0f, 0.4f )] public float SuspensionGripLoss { get; set; } = 0.15f;

	/// <summary>Wear (0..1) to loss (0..1): pow(wear, Curve).</summary>
	[Property, Group( "Effect" ), Range( 1f, 3f )] public float Curve { get; set; } = 1.25f;

	// ---- hits ----
	/// <summary>Body wear from any hit at <see cref="BodyFullKmh"/> or faster (it scales with the square of the speed).</summary>
	[Property, Group( "Wear" ), Range( 0f, 1f )] public float BodyHitDamage { get; set; } = 0.6f;

	/// <summary>Closing speed (km/h) of a hit that does the full <see cref="BodyHitDamage"/>.</summary>
	[Property, Group( "Wear" ), Range( 30f, 300f )] public float BodyFullKmh { get; set; } = 150f;

	/// <summary>Below this impact speed, a hit wears the body only; faster impacts may damage modules.</summary>
	[Property, Group( "Wear" ), Range( 0f, 100f )] public float ModuleDamageFromKmh { get; set; } = 30f;

	/// <summary>Engine wear from a head-on hit at <see cref="FrontalFullKmh"/> or faster (it scales with the square of the speed).</summary>
	[Property, Group( "Wear" ), Range( 0f, 1f )] public float FrontalEngineDamage { get; set; } = 0.22f;

	/// <summary>Closing speed (km/h) of a head-on hit that does the full <see cref="FrontalEngineDamage"/>.</summary>
	[Property, Group( "Wear" ), Range( 30f, 250f )] public float FrontalFullKmh { get; set; } = 120f;

	// Wear, 0..1, synced from the car's owner.
	[Sync] public float TireFl { get; set; }
	[Sync] public float TireFr { get; set; }
	[Sync] public float TireRl { get; set; }
	[Sync] public float TireRr { get; set; }
	[Sync] public float Brakes { get; set; }
	[Sync] public float Suspension { get; set; }
	[Sync] public float Engine { get; set; }
	[Sync] public float Glass { get; set; }
	[Sync] public float Body { get; set; }

	/// <summary>Quick repairs already spent on each node (two quick patches before full replacement).</summary>
	[Sync] public int QuickBrakes { get; set; }
	[Sync] public int QuickSuspension { get; set; }
	[Sync] public int QuickEngine { get; set; }
	[Sync] public int QuickBody { get; set; }

	/// <summary>
	/// Wear multiplier left by the last quick repair, per node: a patched part wears faster until it is replaced. Synced,
	/// so every machine wears its proxy the same way.
	/// </summary>
	[Sync] public float WearMultBrakes { get; set; } = 1f;
	[Sync] public float WearMultSuspension { get; set; } = 1f;
	[Sync] public float WearMultEngine { get; set; } = 1f;
	[Sync] public float WearMultBody { get; set; } = 1f;

	Car car;
	CarTuning tuning;
	CarDamage damage;
	float nextApplyAt;
	float appliedGrip = 1f, appliedBrake = 1f, appliedTorque = 1f, appliedDamper = 1f, appliedSpring = 1f;
	bool hooked;

	public float TireAverage => (TireFl + TireFr + TireRl + TireRr) * 0.25f;

	float Loss( float wear ) => MathF.Pow( MathX.Clamp( wear, 0f, 1f ), Curve );

	/// <summary>
	/// Grip multiplier of one wheel (0 FL, 1 FR, 2 RL, 3 RR) from its tyre and the suspension. Applied per wheel when
	/// an <see cref="ICarWaterState"/> component manages wheel grip; otherwise applied as an average across the car.
	/// </summary>
	public float WheelGrip( int wheel )
	{
		var tire = wheel switch { 0 => TireFl, 1 => TireFr, 2 => TireRl, _ => TireRr };
		if ( car.IsValid() && car.IsTireDetached( wheel ) )
			return 0.08f * (1f - SuspensionGripLoss * Loss( Suspension ));
		return (1f - TireGripLoss * Loss( tire )) * (1f - SuspensionGripLoss * Loss( Suspension ));
	}

	public float Get( CarNode node ) => node switch
	{
		CarNode.TireFrontLeft => TireFl,
		CarNode.TireFrontRight => TireFr,
		CarNode.TireRearLeft => TireRl,
		CarNode.TireRearRight => TireRr,
		CarNode.Brakes => Brakes,
		CarNode.Suspension => Suspension,
		CarNode.Engine => Engine,
		CarNode.Glass => Glass,
		_ => Body,
	};

	/// <summary>Sets a node's wear directly (owner machine). 0 = as new.</summary>
	public void Set( CarNode node, float wear )
	{
		wear = MathX.Clamp( wear, 0f, 1f );
		switch ( node )
		{
			case CarNode.TireFrontLeft: TireFl = wear; break;
			case CarNode.TireFrontRight: TireFr = wear; break;
			case CarNode.TireRearLeft: TireRl = wear; break;
			case CarNode.TireRearRight: TireRr = wear; break;
			case CarNode.Brakes: Brakes = wear; break;
			case CarNode.Suspension: Suspension = wear; break;
			case CarNode.Engine: Engine = wear; break;
			case CarNode.Glass: Glass = wear; break;
			default: Body = wear; break;
		}
	}

	/// <summary>Quick repairs a node gets before it has to be replaced (two patches, then replacement).</summary>
	public const int MaxQuickRepairs = 2;

	/// <summary>
	/// Only brakes, suspension, the engine and the bodywork can be patched at the roadside. Tyres and glass are
	/// replace-only: a tyre goes on the rim, glass goes in the frame.
	/// </summary>
	public static bool SupportsQuickRepair( CarNode node )
		=> node is CarNode.Brakes or CarNode.Suspension or CarNode.Engine or CarNode.Body;

	public int QuickRepairsUsed( CarNode node ) => node switch
	{
		CarNode.Brakes => QuickBrakes,
		CarNode.Suspension => QuickSuspension,
		CarNode.Engine => QuickEngine,
		CarNode.Body => QuickBody,
		_ => 0,
	};

	/// <summary>Patches left on a node; 0 for the nodes that cannot be patched at all.</summary>
	public int QuickRepairsLeft( CarNode node )
		=> SupportsQuickRepair( node ) ? Math.Max( 0, MaxQuickRepairs - QuickRepairsUsed( node ) ) : 0;

	public bool CanQuickRepairNode( CarNode node ) => SupportsQuickRepair( node ) && QuickRepairsLeft( node ) > 0;

	void SetQuickRepairs( CarNode node, int used )
	{
		switch ( node )
		{
			case CarNode.Brakes: QuickBrakes = used; break;
			case CarNode.Suspension: QuickSuspension = used; break;
			case CarNode.Engine: QuickEngine = used; break;
			case CarNode.Body: QuickBody = used; break;
		}
	}

	void SetWearMult( CarNode node, float value )
	{
		switch ( node )
		{
			case CarNode.Brakes: WearMultBrakes = value; break;
			case CarNode.Suspension: WearMultSuspension = value; break;
			case CarNode.Engine: WearMultEngine = value; break;
			case CarNode.Body: WearMultBody = value; break;
		}
	}

	/// <summary>
	/// How much faster a node wears than new: the multiplier left by its last quick repair (never below 1). Tyres and
	/// glass are never patched, so they always wear at 1.
	/// </summary>
	float WearRate( CarNode node ) => node switch
	{
		CarNode.Brakes => MathF.Max( 1f, WearMultBrakes ),
		CarNode.Suspension => MathF.Max( 1f, WearMultSuspension ),
		CarNode.Engine => MathF.Max( 1f, WearMultEngine ),
		CarNode.Body => MathF.Max( 1f, WearMultBody ),
		_ => 1f,
	};

	/// <summary>Applies impact wear from <see cref="CarDamage"/> scaled by any quick-repair wear penalty (owner only).</summary>
	public void AddImpactWear( CarNode node, float amount )
	{
		if ( IsProxy || amount <= 0f )
			return;
		Set( node, Get( node ) + amount * WearRate( node ) );
	}

	/// <summary>
	/// Quick repair (owner only): the part is patched at the roadside, back to near-new but wearing faster until it is
	/// replaced. Only what <see cref="SupportsQuickRepair"/> allows, and only twice.
	/// </summary>
	public void ApplyQuickRepair( CarNode node )
	{
		if ( IsProxy || !SupportsQuickRepair( node ) )
			return;

		var used = QuickRepairsUsed( node );
		if ( used >= MaxQuickRepairs )
			return;

		var next = used + 1;
		// a hand-patched body keeps more of its wear than a roadside fix of a module
		var residual = node == CarNode.Body
			? (next == 1 ? 0.15f : 0.25f)
			: (next == 1 ? 0.10f : 0.18f);
		// min, not set: a patch must never make a barely worn part MORE worn (bodywork is patched for loose panels)
		Set( node, MathF.Min( Get( node ), residual ) );
		SetQuickRepairs( node, next );
		SetWearMult( node, next == 1 ? 2.0f : 3.0f );
	}

	/// <summary>
	/// Replacement of a part (owner only): a new part, no wear, and it wears at the normal rate again. Works for every
	/// node including the bodywork (new bodywork means new glass too). A new tyre also goes back on its rim.
	/// </summary>
	public void ApplyFullRepair( CarNode node )
	{
		if ( IsProxy )
			return;

		Set( node, 0f );
		if ( node == CarNode.Body )
			Glass = 0f; // glass has no row of its own: new bodywork comes with new windows
		SetQuickRepairs( node, 0 );
		SetWearMult( node, 1f );

		if ( node is CarNode.TireFrontLeft or CarNode.TireFrontRight or CarNode.TireRearLeft or CarNode.TireRearRight )
		{
			if ( !car.IsValid() )
				car = GetComponent<Car>();
			car?.RefitTire( (int)node - (int)CarNode.TireFrontLeft );
		}
	}

	/// <summary>Every part is new: no patch counters left, every wear multiplier back to 1.</summary>
	public void ResetQuickRepairs()
	{
		if ( IsProxy )
			return;

		QuickBrakes = QuickSuspension = QuickEngine = QuickBody = 0;
		WearMultBrakes = WearMultSuspension = WearMultEngine = WearMultBody = 1f;
	}

	/// <summary>
	/// The car was wrecked and dragged back to service: everything is worn the same, nothing is broken and nothing
	/// was patched. Owner only.
	/// </summary>
	public void ApplyWreckBaseline()
	{
		if ( IsProxy )
			return;

		Brakes = 0.25f;
		Suspension = 0.25f;
		Engine = 0.25f;
		Body = 0.25f;
		TireFl = TireFr = TireRl = TireRr = 0f;
		Glass = 0f;
		ResetQuickRepairs();
	}

	/// <summary>Captures all 9 wear nodes, 4 quick-repair counters, and 4 wear multipliers.</summary>
	public CarConditionSnapshot CaptureSnapshot() => new()
	{
		TireFl = TireFl,
		TireFr = TireFr,
		TireRl = TireRl,
		TireRr = TireRr,
		Brakes = Brakes,
		Suspension = Suspension,
		Engine = Engine,
		Glass = Glass,
		Body = Body,
		QuickBrakes = QuickBrakes,
		QuickSuspension = QuickSuspension,
		QuickEngine = QuickEngine,
		QuickBody = QuickBody,
		WearMultBrakes = WearMultBrakes,
		WearMultSuspension = WearMultSuspension,
		WearMultEngine = WearMultEngine,
		WearMultBody = WearMultBody,
	};

	/// <summary>Silently restores all 9 wear nodes, quick-repair counters, and multipliers, then pushes tuning effects immediately (owner only).</summary>
	public void ApplySnapshot( CarConditionSnapshot snap )
	{
		if ( snap is null || IsProxy )
			return;

		TireFl = MathX.Clamp( snap.TireFl, 0f, 1f );
		TireFr = MathX.Clamp( snap.TireFr, 0f, 1f );
		TireRl = MathX.Clamp( snap.TireRl, 0f, 1f );
		TireRr = MathX.Clamp( snap.TireRr, 0f, 1f );
		Brakes = MathX.Clamp( snap.Brakes, 0f, 1f );
		Suspension = MathX.Clamp( snap.Suspension, 0f, 1f );
		Engine = MathX.Clamp( snap.Engine, 0f, 1f );
		Glass = MathX.Clamp( snap.Glass, 0f, 1f );
		Body = MathX.Clamp( snap.Body, 0f, 1f );

		QuickBrakes = Math.Clamp( snap.QuickBrakes, 0, MaxQuickRepairs );
		QuickSuspension = Math.Clamp( snap.QuickSuspension, 0, MaxQuickRepairs );
		QuickEngine = Math.Clamp( snap.QuickEngine, 0, MaxQuickRepairs );
		QuickBody = Math.Clamp( snap.QuickBody, 0, MaxQuickRepairs );

		WearMultBrakes = MathF.Max( 1f, snap.WearMultBrakes );
		WearMultSuspension = MathF.Max( 1f, snap.WearMultSuspension );
		WearMultEngine = MathF.Max( 1f, snap.WearMultEngine );
		WearMultBody = MathF.Max( 1f, snap.WearMultBody );

		if ( !car.IsValid() ) car = GetComponent<Car>();
		tuning ??= GetComponent<CarTuning>();
		nextApplyAt = 0f;
		appliedGrip = appliedBrake = appliedTorque = appliedDamper = appliedSpring = -1f;
		PushEffects();
	}

	/// <summary>Localized component label for repair menus and telemetry.</summary>
	public static string Label( CarNode node ) => node switch
	{
		CarNode.TireFrontLeft => Backfire.Translate( "car.node.tire_fl", "Front-Left Tire" ),
		CarNode.TireFrontRight => Backfire.Translate( "car.node.tire_fr", "Front-Right Tire" ),
		CarNode.TireRearLeft => Backfire.Translate( "car.node.tire_rl", "Rear-Left Tire" ),
		CarNode.TireRearRight => Backfire.Translate( "car.node.tire_rr", "Rear-Right Tire" ),
		CarNode.Brakes => Backfire.Translate( "car.node.brakes", "Brakes" ),
		CarNode.Suspension => Backfire.Translate( "car.node.suspension", "Suspension" ),
		CarNode.Engine => Backfire.Translate( "car.node.engine", "Engine" ),
		CarNode.Glass => Backfire.Translate( "car.node.glass", "Glass" ),
		_ => Backfire.Translate( "car.node.body", "Body" ),
	};

	protected override void OnFixedUpdate()
	{
		if ( Scene.IsEditor || IsProxy )
			return;

		if ( !car.IsValid() )
			car = GetComponent<Car>();
		if ( !car.IsValid() )
			return;

		tuning ??= GetComponent<CarTuning>();

		if ( !hooked )
		{
			car.OnHardCollision += OnHit;
			hooked = true;
		}

		if ( PauseWear )
		{
			PushEffects();
			return;
		}
		Wear( Time.Delta );
		PushEffects();
		Misfire();
	}

	TimeUntil misfireEnds, nextMisfireCheck;
	float misfireFull = -1f;
	readonly Random rng = new();

	/// <summary>
	/// A worn engine misfires under load: for a moment it gives <see cref="MisfireCut"/> of its torque. Written straight into
	/// the car's torque and put back after; a tuning Apply in the middle only ends the cut early.
	/// </summary>
	void Misfire()
	{
		if ( misfireFull >= 0f )
		{
			if ( !misfireEnds )
				return;
			if ( MathF.Abs( car.PeakTorque - misfireFull * MisfireCut ) < 0.01f )
				car.PeakTorque = misfireFull;
			misfireFull = -1f;
		}

		if ( Engine < MisfireFrom || car.ThrottleInput < 0.3f || car.EngineRPM < car.IdleRPM * 1.5f || !nextMisfireCheck )
			return;
		nextMisfireCheck = 0.1f;

		// chance per check grows from nothing at MisfireFrom to about one every second when the engine is dead
		var bad = (Engine - MisfireFrom) / MathF.Max( 0.05f, 1f - MisfireFrom );
		if ( rng.NextSingle() >= 0.1f * bad )
			return;

		misfireFull = car.PeakTorque;
		car.PeakTorque = misfireFull * MisfireCut;
		misfireEnds = 0.08f + 0.15f * rng.NextSingle();
	}

	protected override void OnDisabled()
	{
		if ( hooked && car.IsValid() )
			car.OnHardCollision -= OnHit;
		hooked = false;
	}

	void Wear( float dt )
	{
		var speed = car.SpeedKmh;
		var speedFactor = 0.3f + MathX.Clamp( speed / 150f, 0f, 1.5f );

		// Tyres: time on the road, scaled by speed and surface, plus a lot more while they slide.
		TireFl = Tire( TireFl, car.FrontAxle?.Left, dt * WearRate( CarNode.TireFrontLeft ), speedFactor );
		TireFr = Tire( TireFr, car.FrontAxle?.Right, dt * WearRate( CarNode.TireFrontRight ), speedFactor );
		TireRl = Tire( TireRl, car.RearAxle?.Left, dt * WearRate( CarNode.TireRearLeft ), speedFactor );
		TireRr = Tire( TireRr, car.RearAxle?.Right, dt * WearRate( CarNode.TireRearRight ), speedFactor );

		if ( car.IsBraking && speed > 20f )
			Brakes = MathF.Min( 1f, Brakes + dt * BrakeRate * (speed / 120f) * WearRate( CarNode.Brakes ) );

		var redline = MathF.Max( 1f, car.RedlineRPM );
		var hot = car.EngineRPM > redline * 0.9f ? 3f : 1f;
		damage ??= GetComponent<CarDamage>();
		var radiator = damage.IsValid() ? damage.RadiatorFactor : 1f; // a smashed nose runs hot
		Engine = MathF.Min( 1f, Engine + dt * EngineRate * hot * radiator * WearRate( CarNode.Engine ) );

		if ( IsLoose( car.CurrentSurfaceName ) && speed > 30f )
			Glass = MathF.Min( 1f, Glass + dt * GlassRate * (speed / 100f) * WearRate( CarNode.Glass ) );

		// Age: a little with every metre, so a whole stage costs SuspensionStageWear.
		var stageMetres = StageLengthMetersOverride > 0f
			? StageLengthMetersOverride
			: FallbackStageKm * 1000f;
		var metres = speed / 3.6f * dt;
		Suspension = MathF.Min( 1f, Suspension + SuspensionStageWear * metres / MathF.Max( 500f, stageMetres ) * WearRate( CarNode.Suspension ) );

		// Overload: the ground asked for more compression than the suspension has travel for; the further past the end, the worse.
		var full = MathF.Max( 0.01f, car.SpringLength * OvertravelFull );
		var overload = Overload( car.FrontAxle?.Left, full ) + Overload( car.FrontAxle?.Right, full )
			+ Overload( car.RearAxle?.Left, full ) + Overload( car.RearAxle?.Right, full );
		if ( overload > 0f )
			Suspension = MathF.Min( 1f, Suspension + SuspensionRate * overload * dt * WearRate( CarNode.Suspension ) );
	}

	static float Overload( WheelState wheel, float full )
		=> wheel is null ? 0f : MathX.Clamp( wheel.Overtravel / full, 0f, 1f );

	float Tire( float wear, WheelState wheel, float dt, float speedFactor )
	{
		if ( wheel is null || !wheel.IsGrounded )
			return wear;

		// a spinning tyre pays the full multiplier, one that only slides sideways (understeer on the driven front axle)
		// pays SlideWearShare of the extra
		var slip = 1f;
		if ( wheel.IsSlipping )
			slip = wheel.FreeSpin > 150f ? SpinWearMultiplier : 1f + (SpinWearMultiplier - 1f) * SlideWearShare;

		var rate = TireRate * speedFactor * SurfaceFactor( wheel.SurfaceName ) * slip;
		return MathF.Min( 1f, wear + rate * dt );
	}

	static bool IsLoose( string surface )
		=> surface is not null && (surface.StartsWith( "gravel" ) || surface.StartsWith( "sand" ) || surface.StartsWith( "dirt" ));

	static float SurfaceFactor( string surface )
	{
		if ( surface is null ) return 0.8f;
		if ( surface.StartsWith( "sand" ) ) return 1.3f;
		if ( surface.StartsWith( "gravel" ) || surface.StartsWith( "dirt" ) ) return 1f;
		if ( surface.StartsWith( "asphalt_worn" ) ) return 0.6f;
		if ( surface.StartsWith( "asphalt" ) || surface.StartsWith( "concrete" ) ) return 0.5f;
		return 0.8f;
	}

	void OnHit( float impactSpeed, Car other )
	{
		if ( IsProxy )
			return;

		// The old scale was impactSpeed / 1000 clamped to 0.3, which is full at about 27 km/h: a tap and a crash cost the
		// same. Now the damage grows with the square of the closing speed up to BodyFullKmh; suspension and glass keep
		// their shares of it only after the module threshold. A hit under ~10 km/h is a nudge and costs nothing.
		var impactKmh = impactSpeed * 0.0254f * 3.6f;
		var k = MathX.Clamp( impactKmh / MathF.Max( 1f, BodyFullKmh ), 0f, 1f );
		var hit = impactKmh < 10f ? 0f : BodyHitDamage * k * k;
		// A patched part is weaker, not only in time: a quick repair's 2x/3x shows up in what hits take too
		Body = MathF.Min( 1f, Body + hit * WearRate( CarNode.Body ) );
		var moduleSeverity = MathX.Clamp( (impactKmh - ModuleDamageFromKmh) / MathF.Max( 1f, BodyFullKmh - ModuleDamageFromKmh ), 0f, 1f );
		Suspension = MathF.Min( 1f, Suspension + hit * SuspensionHitShare * moduleSeverity * WearRate( CarNode.Suspension ) );
		Glass = MathF.Min( 1f, Glass + hit * 0.25f * moduleSeverity );

		// A strong head-on hit also goes into the engine bay, growing with speed up to FrontalFullKmh.
		// "Head-on" = the contact is on the front half and its normal runs along the car.
		var local = car.WorldTransform.PointToLocal( car.LastImpactPosition );
		var along = MathF.Abs( Vector3.Dot( car.LastImpactNormal, car.WorldRotation.Forward ) );
		if ( local.x > 0f && along > 0.6f )
		{
			var kmh = impactSpeed * 0.0254f * 3.6f;
			var severity = MathX.Clamp( (kmh - ModuleDamageFromKmh) / MathF.Max( 1f, FrontalFullKmh - ModuleDamageFromKmh ), 0f, 1f );
			Engine = MathF.Min( 1f, Engine + FrontalEngineDamage * severity * severity * WearRate( CarNode.Engine ) );
		}
	}

	ICarWaterState water;

	/// <summary>Folds the wear into the car's tuning multipliers (at most twice a second, only when something moved).</summary>
	void PushEffects()
	{
		if ( !tuning.IsValid() || RealTime.Now < nextApplyAt )
			return;

		damage ??= GetComponent<CarDamage>();
		water ??= GetComponent<ICarWaterState>();

		// When a host water component manages per-wheel external grip, it reads WheelGrip directly; otherwise average across the car.
		var grip = water.IsValid() && water.ManagesWheelGrip ? 1f : (1f - TireGripLoss * Loss( TireAverage )) * (1f - SuspensionGripLoss * Loss( Suspension ));
		var brake = 1f - BrakeLoss * Loss( Brakes );
		var drowned = water.IsValid() && water.IsEngineDisabled;
		var torque = (damage.IsValid() && damage.IsWrecked) || drowned ? 0f : 1f - EngineLoss * Loss( Engine ); // a wreck, or an engine under water, does not drive
		var damper = 1f - DamperLoss * Loss( Suspension );
		var spring = 1f - SpringSag * Loss( Suspension );

		if ( MathF.Abs( grip - appliedGrip ) < 0.004f && MathF.Abs( brake - appliedBrake ) < 0.004f
			&& MathF.Abs( torque - appliedTorque ) < 0.004f && MathF.Abs( damper - appliedDamper ) < 0.004f
			&& MathF.Abs( spring - appliedSpring ) < 0.004f )
			return;

		nextApplyAt = RealTime.Now + 0.5f;
		appliedGrip = grip;
		appliedBrake = brake;
		appliedTorque = torque;
		appliedDamper = damper;
		appliedSpring = spring;

		tuning.WearGrip = grip;
		tuning.WearBrake = brake;
		tuning.WearTorque = torque;
		tuning.WearDamper = damper;
		tuning.WearSpring = spring;
		tuning.Apply();
		misfireFull = -1f; // Apply wrote the full torque back
	}
}
