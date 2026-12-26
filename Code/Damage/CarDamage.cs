using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Volumes;

/// <summary>Where on the car a hit landed.</summary>
public enum CarZone
{
	Front,
	Rear,
	Left,
	Right,
	Roof,
	Under,
}

/// <summary>
/// What hits do to the car where they land: scratches and scuffs on the paint (decals), dents in the body (the engine's
/// <see cref="ModelDeformer"/>, a sphere pushed inwards at the hit), cracks and stone chips on the glass
/// (<see cref="CarGlassPane"/>), and panels that work loose and come off (<see cref="CarBodyPart"/>). It also keeps the
/// damage per side of the car and turns it into penalties: a knocked front wheel pulls the car to that side, torn-off
/// and flapping panels add drag, a smashed nose overheats the engine (<see cref="CarCondition"/> reads
/// <see cref="RadiatorFactor"/>).
///
/// The owner of the car decides (it simulates the collisions) and sends every mark, dent and part change to all machines,
/// so both players see the same car. Nothing here can stop the car (see 12-mishaps: no mishap ends a stage).
/// </summary>
[Title( "Car Damage" )]
[Category( "Vehicles" )]
[Icon( "car_crash" )]
public sealed partial class CarDamage : Component, Component.ICollisionListener
{
	// ---- marks ----
	[Property, Group( "Marks" )] public List<DecalDefinition> Scratches { get; set; } = new();
	[Property, Group( "Marks" )] public List<DecalDefinition> Scuffs { get; set; } = new();
	[Property, Group( "Marks" )] public List<DecalDefinition> Cracks { get; set; } = new();
	[Property, Group( "Marks" )] public List<DecalDefinition> Chips { get; set; } = new();

	/// <summary>Most paint marks kept on the car; the oldest go first.</summary>
	[Property, Group( "Marks" ), Range( 4, 200 )] public int MaxMarks { get; set; } = 48;

	/// <summary>
	/// Hit strength (0-1 of the way from <see cref="MinG"/> to <see cref="FullG"/>) from which a blow to the BODY
	/// shakes the glass: it can crack with no contact. Below it only a hit right on the pane marks it.
	/// </summary>
	[Property, Group( "Marks" ), Range( 0f, 1f )] public float GlassShockFrom { get; set; } = 0.08f;

	/// <summary>Strength at which a body hit cracks every pane that is within reach.</summary>
	[Property, Group( "Marks" ), Range( 0.1f, 1f )] public float GlassShockFull { get; set; } = 0.42f;

	/// <summary>How far (units) from the hit the shock still reaches a pane; the chance falls off to half at this distance.</summary>
	[Property, Group( "Marks" ), Range( 20f, 400f )] public float GlassShockReach { get; set; } = 150f;

	/// <summary>Most cracks and chips kept on the glass.</summary>
	[Property, Group( "Marks" ), Range( 2, 60 )] public int MaxGlassMarks { get; set; } = 16;

	/// <summary>Sliding speed along a surface (km/h) that leaves a scratch rather than a scuff.</summary>
	[Property, Group( "Marks" )] public float ScrapeKmh { get; set; } = 12f;

	// ---- dents (imprints) ----
	// A hit leaves an imprint shaped like what was hit: the obstacle is felt out at the contact (a trunk is narrow and
	// tall, a rock low, a wall wide) and the body inside that footprint is pushed in and folded back, most at the
	// surface and less towards the inside, fading out at the edges. Drawn by the engine's ModelDeformer on the GPU; the
	// car's collision never changes.

	/// <summary>Most imprints kept; past it, a new hit deepens the nearest one.</summary>
	[Property, Group( "Dents" ), Range( 0, 32 )] public int MaxDents { get; set; } = 12;

	/// <summary>How far a full-strength hit pushes the surface in, units.</summary>
	[Property, Group( "Dents" ), Range( 0f, 12f )] public float DentDepth { get; set; } = 7.5f;

	/// <summary>
	/// Deepest an ordinary imprint gets (head-on: <see cref="FrontFoldDepth"/>). The critical deformation, the body caved
	/// in, is only for a total loss (<see cref="TotalDentDepth"/>).
	/// </summary>
	[Property, Group( "Dents" ), Range( 0f, 20f )] public float MaxDentDepth { get; set; } = 9.5f;

	/// <summary>Head-on hits fold the nose back like an accordion, up to this many units (without a total loss).</summary>
	[Property, Group( "Dents" ), Range( 0f, 20f )] public float FrontFoldDepth { get; set; } = 11f;

	/// <summary>How far into the body the fold of an imprint reaches, per unit of depth (plus a base of 8 units).</summary>
	[Property, Group( "Dents" ), Range( 1f, 8f )] public float FoldReach { get; set; } = 4.2f;

	/// <summary>The x where the front stops folding (the bulkhead in front of the windscreen), car space.</summary>
	[Property, Group( "Dents" )] public float BulkheadX { get; set; } = 30f;

	/// <summary>Interior dashboard / gauge-cluster keep-out volume in car space (golf_gti_fullmodel carries both the outer shell and the dashboard).</summary>
	static readonly BBox DashboardKeepOut = new( new Vector3( 14.0f, -25.0f, 18.6f ), new Vector3( 29.8f, 25.0f, 30.3f ) );

	/// <summary>How close the obstacle's surface must come to the contact plane to count as pressing there, units.</summary>
	[Property, Group( "Dents" ), Range( 1f, 15f )] public float FootprintTouch { get; set; } = 5f;

	/// <summary>
	/// Peak g a hit needs to dent the body (about a 30 km/h stop against something solid); below it the body only gets
	/// marks. The dent grows from nothing here to full at <see cref="FullG"/>.
	/// </summary>
	[Property, Group( "Dents" ), Range( 0f, 100f )] public float DentMinG { get; set; } = 7f;

	// ---- hits ----
	// How hard a hit is, in g: the car's change of speed across the contact, measured over the hit (a bush that bends
	// stops the car far less than a tree at the same speed), spread over a crash pulse of PulseSeconds. Real g (9.81 m/s²),
	// not this world's gravity, so the numbers read like crash data: a 30 km/h stop against a wall is about 17 g.

	/// <summary>Seconds the change of speed is watched after a contact starts.</summary>
	[Property, Group( "Hits" ), Range( 0.03f, 0.3f )] public float MeasureSeconds { get; set; } = 0.1f;

	/// <summary>Length of the crash pulse the change of speed is spread over to make g, seconds.</summary>
	[Property, Group( "Hits" ), Range( 0.02f, 0.2f )] public float PulseSeconds { get; set; } = 0.05f;

	/// <summary>Below this g a contact is a touch: a scuff at most.</summary>
	[Property, Group( "Hits" ), Range( 0f, 30f )] public float MinG { get; set; } = 4f;

	/// <summary>g of a full-strength hit (about a 110 km/h stop).</summary>
	[Property, Group( "Hits" ), Range( 10f, 200f )] public float FullG { get; set; } = 54f;

	/// <summary>Module damage begins only once a hit is hard enough to dent bodywork.</summary>
	[Property, Group( "Hits" ), Range( 0f, 100f )] public float ModuleDamageFromG { get; set; } = 12f;

	/// <summary>How far from a hit (units) a panel's mounts still feel it: base plus more for a strong hit.</summary>
	[Property, Group( "Hits" )] public float PartReach { get; set; } = 12f;
	[Property, Group( "Hits" )] public float PartReachPerHit { get; set; } = 28f;

	/// <summary>Mount damage of a full-strength hit right on a part (1 = torn off at once).</summary>
	[Property, Group( "Hits" ), Range( 0f, 3f )] public float PartDamage { get; set; } = 2.15f;

	// ---- crumpling ----
	/// <summary>
	/// The car's collision box is nearly frictionless (it has to slide along barriers), so an off-centre hit on a trunk or
	/// a corner of a wall only pushed the car sideways and it slid past at speed: the crash "went somewhere else". A real
	/// body crumples and catches. On a hard sideways or head-on hit against something that does not move, the speed along
	/// the surface is cut too, by this much per unit of closing speed (Coulomb friction of the crumpling, 0 = off).
	/// </summary>
	[Property, Group( "Crumple" ), Range( 0f, 2f )] public float CrumpleFriction { get; set; } = 0.8f;

	/// <summary>Share of the rebound off the obstacle the car keeps after a crumpling hit (0 = dead stop against it).</summary>
	[Property, Group( "Crumple" ), Range( 0f, 1f )] public float CrumpleBounce { get; set; } = 0.1f;

	/// <summary>Most of the speed along the surface a crumpling hit may take (the rest carries the car on).</summary>
	[Property, Group( "Crumple" ), Range( 0f, 1f )] public float CrumpleMaxShare { get; set; } = 0.6f;

	/// <summary>Closing speed (km/h) from which a hit crumples (below it the car slides off as before).</summary>
	[Property, Group( "Crumple" ), Range( 0f, 100f )] public float CrumpleMinKmh { get; set; } = 20f;

	// ---- hood ----
	/// <summary>Braking of a wide-open hood at 100 km/h, units/s² (grows with the square of the speed and the opening).</summary>
	[Property, Group( "Hood" ), Range( 0f, 600f )] public float HoodAirBrake { get; set; } = 140f;

	/// <summary>
	/// Share of the car's speed taken while the air tears the hood off (it catches the wind like a sail as it goes), up to
	/// <see cref="HoodTearMaxKmh"/>, spread over <see cref="HoodTearSeconds"/>. After that only the drag of the gap stays.
	/// </summary>
	[Property, Group( "Hood" ), Range( 0f, 0.6f )] public float HoodTearSlow { get; set; } = 0.25f;
	[Property, Group( "Hood" ), Range( 0f, 80f )] public float HoodTearMaxKmh { get; set; } = 40f;
	[Property, Group( "Hood" ), Range( 0.05f, 1f )] public float HoodTearSeconds { get; set; } = 0.25f;

	/// <summary>
	/// Tumble of a torn-off hood, rad/s per m/s of the car's speed (capped at 20): the air lifts its front edge and throws
	/// it backwards over itself, the faster the car the faster it turns.
	/// </summary>
	[Property, Group( "Hood" ), Range( 0f, 0.5f )] public float HoodTearSpin { get; set; } = 0.12f;
	/// <summary>Upward release speed of a torn hood, in game units per second.</summary>
	[Property, Group( "Hood" ), Range( 0f, 1000f )] public float HoodTearUp { get; set; } = 420f;
	/// <summary>Forward release speed of a torn hood, in game units per second, to clear the windscreen.</summary>
	[Property, Group( "Hood" ), Range( 0f, 500f )] public float HoodTearForward { get; set; } = 120f;

	/// <summary>How much a head-on fold bows the hood up, units per unit of fold.</summary>
	[Property, Group( "Hood" ), Range( 0f, 1f )] public float HoodBuckle { get; set; } = 0.35f;

	// ---- total loss ----
	/// <summary>
	/// A hit this hard (peak g) wrecks the car: the body caves in around the hit, the panels near it come off, the engine,
	/// the suspension and the body are done and the car no longer drives.
	/// </summary>
	[Property, Group( "Total" ), Range( 30f, 200f )] public float TotalG { get; set; } = 72f;

	/// <summary>How far a roof landed on caves in, units (clamped above <see cref="RoofLineZ"/> + <see cref="CageClearanceAboveBelt"/>).</summary>
	[Property, Group( "Total" ), Range( 0f, 20f )] public float RoofCrushDepth { get; set; } = 5.5f;

	/// <summary>Vertical margin above <see cref="RoofLineZ"/> where the roll cage stops downward roof deformation.</summary>
	[Property, Group( "Total" ), Range( 0f, 20f )] public float CageClearanceAboveBelt { get; set; } = 6f;

	/// <summary>How far a wrecking hit pushes the body in, units (the only critical deformation; head-on it folds to the bulkhead).</summary>
	[Property, Group( "Total" ), Range( 0f, 30f )] public float TotalDentDepth { get; set; } = 8f;

	/// <summary>
	/// Height (car space) of the belt line, the bottom of the windows: a hit above it from the front or the side (a branch, an
	/// overhang) dents the roof but is never a total loss.
	/// </summary>
	[Property, Group( "Total" )] public float RoofLineZ { get; set; } = 32f;

	/// <summary>
	/// A blow from above (landing on the roof, a rollover) this hard (peak g) wrecks the car, though it is well under
	/// <see cref="TotalG"/>: a roof has no crumple zone, it caves in on the seats long before the car stops.
	/// </summary>
	[Property, Group( "Total" ), Range( 10f, 150f )] public float RoofWreckG { get; set; } = 55f;

	/// <summary>The roof's accumulated damage (0-1) from which the car is wrecked: a roof hammered in by several smaller blows is as dead as one hit hard.</summary>
	[Property, Group( "Total" ), Range( 0.3f, 1f )] public float RoofWreckZone { get; set; } = 0.85f;

	/// <summary>
	/// Share of the speed a wrecking hit took that carries on as the car's own motion: along the obstacle (or glancing off it), and
	/// turned into a spin or a tumble by where it was hit. A wreck does not just stop dead against what it hit.
	/// </summary>
	[Property, Group( "Total" ), Range( 0f, 1f )] public float WreckCarry { get; set; } = 0.35f;

	/// <summary>How much of the lost momentum turns into rotation, about the point it was hit (1 = as a rigid body would).</summary>
	[Property, Group( "Total" ), Range( 0f, 3f )] public float WreckTumble { get; set; } = 0.6f;

	/// <summary>How far from the hit (units) panels are torn off by a wrecking hit.</summary>
	[Property, Group( "Total" )] public float TotalReach { get; set; } = 40f;

	// ---- penalties ----
	/// <summary>Steering pull (degrees of front-wheel angle) from a full-strength hit on a front wheel.</summary>
	[Property, Group( "Penalty" ), Range( 0f, 6f )] public float PullPerHit { get; set; } = 2.5f;
	[Property, Group( "Penalty" ), Range( 0f, 8f )] public float MaxPull { get; set; } = 4f;

	// ---- modules (CarCondition), by where a full-strength hit lands (WearModules) ----
	/// <summary>Suspension wear from a full-strength hit at a wheel.</summary>
	[Property, Group( "Modules" ), Range( 0f, 1f )] public float WheelHitSuspension { get; set; } = 0.6f;

	/// <summary>Wear of that wheel's tyre (a cut, a bent rim) from a full-strength hit at it.</summary>
	[Property, Group( "Modules" ), Range( 0f, 1f )] public float WheelHitTire { get; set; } = 0.5f;
	/// <summary>Extra distance past the tyre radius (units) that still counts as a wheel-area hit (steering pull, suspension/tyre wear).</summary>
	[Property, Group( "Modules" ), Range( 0f, 16f )] public float WheelHitMargin { get; set; } = 4.5f;

	/// <summary>Inward normal alignment required (|x| or |y|) for a severe wheel hit to tear the tyre off the rim.</summary>
	[Property, Group( "Modules" ), Range( 0f, 1f )] public float TireDetachMinAlign { get; set; } = 0.45f;

	/// <summary>Wheel-hit severity at which a direct hit to the tyre/rim tears the tire off the rim.</summary>
	[Property, Group( "Modules" ), Range( 0f, 1f )] public float TireDetachmentSeverity { get; set; } = 0.78f;

	/// <summary>Engine wear (radiator, the engine bay) from a full-strength hit on the nose.</summary>
	[Property, Group( "Modules" ), Range( 0f, 1f )] public float FrontHitEngine { get; set; } = 0.16f;

	/// <summary>Suspension and engine (sump) wear from a full-strength hit from below: a rock, a crest, a landing.</summary>
	[Property, Group( "Modules" ), Range( 0f, 1f )] public float UnderHitSuspension { get; set; } = 0.35f;
	[Property, Group( "Modules" ), Range( 0f, 1f )] public float UnderHitEngine { get; set; } = 0.04f;

	/// <summary>Extra drag at full body wear (dents, gaps), on top of what loose and lost panels add.</summary>
	[Property, Group( "Penalty" ), Range( 0f, 0.5f )] public float BodyDrag { get; set; } = 0.22f;

	/// <summary>How much faster the engine wears with the front smashed in (radiator), at full front damage.</summary>
	[Property, Group( "Penalty" ), Range( 0f, 4f )] public float RadiatorHeat { get; set; } = 2f;

	// ---- state (owner simulates, synced) ----
	[Sync] public float ZoneFront { get; set; }
	[Sync] public float ZoneRear { get; set; }
	[Sync] public float ZoneLeft { get; set; }
	[Sync] public float ZoneRight { get; set; }
	[Sync] public float ZoneRoof { get; set; }
	[Sync] public float ZoneUnder { get; set; }

	/// <summary>Steering pull, degrees (positive = to the left).</summary>
	[Sync] public float Pull { get; set; }

	/// <summary>The car was wrecked by a hit of <see cref="TotalG"/> or more and does not drive until it is rebuilt.</summary>
	[Sync] public bool IsWrecked { get; set; }

	/// <summary>Peak g of the last hit that counted, and when it was (for the tablet).</summary>
	[Sync] public float LastHitG { get; set; }
	[Sync] public float LastHitTime { get; set; } = -1000f;

	/// <summary>Engine wear multiplier from the front damage (1 = intact).</summary>
	public float RadiatorFactor => 1f + RadiatorHeat * ZoneFront;

	public IReadOnlyList<CarBodyPart> Parts => parts;

	/// <summary>
	/// Bumped on every change to the outside of the car: dents, paint and glass marks, panels and glass, the steering
	/// pull and the wreck state. A cheap signature for the tablet and the service menu, which used to build
	/// <see cref="ExteriorSummary"/> (strings and LINQ) every frame just to notice a change.
	/// </summary>
	public int ExteriorRevision { get; private set; }

	void BumpExterior() => ExteriorRevision = ExteriorRevision == int.MaxValue ? 0 : ExteriorRevision + 1;

	public float Get( CarZone zone ) => zone switch
	{
		CarZone.Front => ZoneFront,
		CarZone.Rear => ZoneRear,
		CarZone.Left => ZoneLeft,
		CarZone.Right => ZoneRight,
		CarZone.Roof => ZoneRoof,
		_ => ZoneUnder,
	};

	enum MarkKind { Scratch, Scuff, Crack, Chip }

	/// <summary>Where an obstacle pressed, in the frame of the hit (y across, z up), relative to the contact point.</summary>
	struct Footprint
	{
		public float YMin, YMax, ZMin, ZMax;
		public static Footprint Around( float half, float halfZ ) => new() { YMin = -half, YMax = half, ZMin = -halfZ, ZMax = halfZ };
	}

	/// <summary>One imprint: its frame (car space), footprint, how far it is pushed in and how deep the fold reaches.</summary>
	sealed class Imprint
	{
		public Vector3 Point;
		public Rotation Frame;
		public float YMin, YMax, ZMin, ZMax, Depth, Reach;
		public Vector3 Push; // direction the metal is driven, car space (into the car, along the hit)
		public bool Critical;

		/// <summary>
		/// How much of the fold is in: 1 for a dent that is there at once, 0 to 1 for a wrecking hit whose fold grows over
		/// the cinematic. The metal, every panel copy and the rigid pieces all read this one number.
		/// </summary>
		public float Weight = 1f;

		public RealTimeSince Grown;
		public bool Growing;
		public GameObject Body;
		public ModelDeformer BodyDeformer;

		/// <summary>
		/// Copies on the panels the imprint reaches. A bumper, the lip, a lamp, a flare or the hood is its own model, so
		/// the body's deformer does not touch it: without its own copy the bumper stayed straight and the hit landed on the
		/// body behind it. A lamp glass is the exception - it is rigid, see <see cref="MoveFixtures"/>.
		/// </summary>
		public readonly Dictionary<CarBodyPart, ModelDeformer> Panels = new();

		/// <summary>Copies on the shell pieces that are not <see cref="CarBodyPart"/>s (the front lip): they bend with
		/// the body they belong to, and never hang, come off or take hits of their own.</summary>
		public readonly Dictionary<ModelRenderer, ModelDeformer> Shells = new();

		/// <summary>Copy on the glass (the "carglass" model): without it the windows stayed straight in a folded frame.</summary>
		public ModelDeformer Glass;
	}

	Car car;
	CarCondition condition;
	CarTuning tuning;
	readonly List<CarBodyPart> parts = new();
	readonly List<ModelRenderer> shell = new();
	readonly List<CarGlassPane> panes = new();
	readonly List<GameObject> marks = new();
	readonly List<GameObject> glassMarks = new();
	readonly List<Imprint> imprints = new();
#pragma warning disable SB3003 // Local owner-only throttle timers; not synced across host migration
	TimeSince sinceApply;
	TimeSince sinceScrape;
#pragma warning restore SB3003
	Vector3 lastMark;
	float glassChipped;
	float appliedDrag = 1f, appliedPull;
	Random random;

	protected override void OnStart()
	{
		car = GetComponent<Car>();
		condition = GetComponent<CarCondition>();
		tuning = GetComponent<CarTuning>();
		parts.AddRange( GetComponentsInChildren<CarBodyPart>() );
		passengerDoor = GetComponent<IDoorGlassHost>();
		panes.AddRange( GetComponentsInChildren<CarGlassPane>() );

		// the pieces of the shell modelled apart from the body model (the front lip under Body Parts) go with the body:
		// same fold, same collision, no state of their own. Never collect seated avatars, wheels, cockpit needles or the dashboard tablet.
		var bodyRenderer = GetComponent<ModelRenderer>();
		var glass = GlassRenderer();
		var bodyPartsRoot = GameObject.Children.FirstOrDefault( c => c.Name == "Body Parts" );
		if ( bodyPartsRoot.IsValid() )
		{
			foreach ( var r in bodyPartsRoot.GetComponentsInChildren<ModelRenderer>( true ) )
				if ( r.IsValid() && r != bodyRenderer && r != glass && (!passengerDoor.IsValid() || r != passengerDoor.DoorGlass)
					&& r.Components.Get<CarBodyPart>( true ) == null )
					shell.Add( r );
		}
		random = new Random( GameObject.Id.GetHashCode() );
		// one frame grab for every car's glass drops (CarGlassBehind.cs): the first car to start makes it
		if ( !Scene.GetAllComponents<CarGlassBehind>().Any() )
			Components.Create<CarGlassBehind>();
		InitDirt();
	}

	// ---------------------------------------------------------------- collisions (owner)

	void ICollisionListener.OnCollisionStart( Collision collision ) => Contact( collision, false );

	void ICollisionListener.OnCollisionUpdate( Collision collision )
	{
		// a persisting contact is a scrape; a few marks a second along it are enough
		if ( sinceScrape > 0.12f )
			Contact( collision, true );
	}

	void ICollisionListener.OnCollisionStop( CollisionStop collision ) { }

	void Contact( Collision collision, bool scrape )
	{
		if ( IsProxy || Scene.IsEditor || !car.IsValid() )
			return;

		// just moved by hand: the push out of whatever it was put into is not a crash (OnFixedUpdate)
		if ( sinceTeleport < 1f )
			return;

		var other = collision.Other.GameObject;
		if ( other.IsValid() && (other.Tags.Has( "debris" ) || other.Tags.Has( "item" ) || other.Tags.Has( "player" )
			|| other.Components.GetInAncestorsOrSelf<PlayerController>() is not null) )
			return;

		// Light breakable props (cones, posts, boards, bales) fly off without denting the car
		if ( other.IsValid() && other.Tags.Has( "breakable_prop" ) )
			return;

		var contact = collision.Contact;
		var world = WorldTransform;
		var point = world.PointToLocal( contact.Point );

		// the normal pointing into the car, car space
		var inward = world.NormalToLocal( contact.Normal ).Normal;
		if ( Vector3.Dot( inward, new Vector3( 0f, 0f, 20f ) - point ) < 0f )
			inward = -inward;

		var speed = world.NormalToLocal( contact.Speed );
		var along = speed - inward * Vector3.Dot( speed, inward );
		var slideKmh = along.Length * Car.MetersPerUnit * 3.6f;
		var hitKmh = MathF.Abs( contact.NormalSpeed ) * Car.MetersPerUnit * 3.6f;

		// a persisting contact only scrapes: pushing against a tree must not keep deepening the dent it made on contact
		if ( scrape && slideKmh < ScrapeKmh )
			return;

		// The point comes off the car's coarse collision shapes, whose top corners stick out where the body does not
		// (a tree took the hood's top edge for the place it hit). A sideways hit lands where both the body and the other
		// thing are: the bumper/grille band at the ends, door height on the sides, and within the other object's height.
		if ( MathF.Abs( inward.z ) < 0.5f )
		{
			var ends = MathF.Abs( point.x ) > 60f;
			var low = 7f;
			var high = ends ? 20f : 26f;
			if ( other.IsValid() )
			{
				var b = other.GetBounds();
				if ( b.Size.z > 1f )
				{
					low = MathF.Max( low, world.PointToLocal( b.Mins ).z + 2f );
					high = MathF.Min( high, world.PointToLocal( b.Maxs ).z - 2f );
				}
			}
			if ( high >= low )
				point = point.WithZ( Math.Clamp( point.z, low, high ) );
		}

		var source = collision.Self.Collider?.GameObject?.Name;
		var obstacle = collision.Other.Collider;

		// the direction of the hit: how the obstacle came at the car, from their velocities before the contact
		var otherVelocity = collision.Other.Body?.Velocity ?? Vector3.Zero;
		var push = DirectionOfHit( world.NormalToLocal( otherVelocity - stepVelocity ), inward );

		// crumpling: a hard hit against something fixed also takes the speed along it (not for landings: walls and trunks)
		if ( !scrape && CrumpleFriction > 0f && hitKmh >= CrumpleMinKmh && MathF.Abs( inward.z ) < 0.5f && IsFixed( collision ) )
			Crumple( world.NormalToWorld( inward ), MathF.Abs( contact.NormalSpeed ) );

		// a scrape or a graze: marks now, there is no strength to measure
		if ( scrape || hitKmh < 3f )
		{
			if ( slideKmh < ScrapeKmh )
				return;
			if ( scrape )
				sinceScrape = 0;
			var otherSurface = SurfaceOf( collision );
			Hit( point, inward, along, 0f, slideKmh, source, otherSurface: otherSurface );
			if ( scrape )
				FxImpact( contact.Point, contact.Normal, world.NormalToWorld( along ), otherSurface, slideKmh / (Car.MetersPerUnit * 3.6f), Math.Clamp( slideKmh / 80f, 0.1f, 0.5f ) * 0.5f );
			return;
		}

		// A real contact: watch what it does to the car's speed for MeasureSeconds, then judge it (OnFixedUpdate).
		// Contacts of the same hit (several points in a step or two) feed the one being measured; its place is the
		// contact that closed fastest.
		// A hit being measured is never dropped for a later contact: that is what lost the big ones (a 150 km/h trunk
		// hit, then a branch on the roof a few hundredths later started the measuring over from the already stopped car).
		if ( pending is not null )
		{
			if ( hitKmh > pending.HitKmh )
			{
				pending.Footprint = Probe( obstacle, point, inward );
				pending.Push = push;
				pending.Point = point;
				pending.Inward = inward;
				pending.Along = along;
				pending.HitKmh = hitKmh;
				pending.SlideKmh = slideKmh;
				pending.Source = source;
				pending.WorldPoint = contact.Point;
				pending.WorldNormal = contact.Normal;
				pending.OtherSurface = SurfaceOf( collision );
				pending.WheelCompressions = CaptureWheelCompressions();
			}
			return;
		}

		pending = new PendingHit
		{
			Point = point, Inward = inward, Along = along, HitKmh = hitKmh, SlideKmh = slideKmh, Source = source,
			Before = stepVelocity, Age = 0, Footprint = Probe( obstacle, point, inward ), Push = push,
			WorldPoint = contact.Point, WorldNormal = contact.Normal, OtherSurface = SurfaceOf( collision ),
			WheelCompressions = CaptureWheelCompressions(),
		};
	}

	/// <summary>
	/// Which way a hit drives the metal, car space: along the obstacle's motion relative to the car, but always into the
	/// car (a grazing hit mostly pushes in, the slide is the scratch's business). Without a usable motion, along the normal.
	/// </summary>
	static Vector3 DirectionOfHit( Vector3 relativeVelocity, Vector3 inward )
	{
		if ( relativeVelocity.LengthSquared < 1f )
			return inward;
		var d = relativeVelocity.Normal;
		if ( Vector3.Dot( d, inward ) < 0.25f )
			d = (d + inward * (0.25f - Vector3.Dot( d, inward ) + 0.1f)).Normal;
		return Vector3.Lerp( inward, d, 0.75f ).Normal;
	}

	/// <summary>The frame of a hit, car space: x into the car, z up (or forward, for a hit from above or below).</summary>
	static Rotation FrameOf( Vector3 inward )
		=> Rotation.LookAt( inward, MathF.Abs( inward.z ) < 0.7f ? Vector3.Up : Vector3.Forward );

	/// <summary>
	/// Feels the obstacle out around the contact: along the hit's across and up axes, where its surface comes within
	/// <see cref="FootprintTouch"/> of the contact plane it is pressing on the car. A trunk gives a narrow, tall band, a
	/// rock a low one, a wall the whole side.
	/// </summary>
	Footprint Probe( Collider obstacle, Vector3 point, Vector3 inward )
	{
		var fallback = Footprint.Around( 8f, 8f );
		if ( !obstacle.IsValid() )
			return fallback;

		try
		{
			var world = WorldTransform;
			var frame = world.RotationToWorld( FrameOf( inward ) );
			var at = world.PointToWorld( point );
			float yMin = 0f, yMax = 0f, zMin = 0f, zMax = 0f;

			for ( var s = 4f; s <= 48f; s += 4f )
			{
				if ( Touches( obstacle, at + frame.Left * s ) ) yMax = s; else break;
			}
			for ( var s = 4f; s <= 48f; s += 4f )
			{
				if ( Touches( obstacle, at - frame.Left * s ) ) yMin = -s; else break;
			}
			for ( var s = 4f; s <= 40f; s += 4f )
			{
				if ( Touches( obstacle, at + frame.Up * s ) ) zMax = s; else break;
			}
			for ( var s = 4f; s <= 40f; s += 4f )
			{
				if ( Touches( obstacle, at - frame.Up * s ) ) zMin = -s; else break;
			}

			// at least a fist: the contact itself
			return new Footprint { YMin = MathF.Min( yMin, -3f ), YMax = MathF.Max( yMax, 3f ), ZMin = MathF.Min( zMin, -3f ), ZMax = MathF.Max( zMax, 3f ) };
		}
		catch ( Exception )
		{
			return fallback;
		}
	}

	bool Touches( Collider obstacle, Vector3 q ) => (obstacle.FindClosestPoint( q ) - q).Length <= FootprintTouch;

	/// <summary>The other side of a contact does not move: static geometry, or an object without a body that simulates.</summary>
	static bool IsFixed( Collision collision )
	{
		var other = collision.Other;
		if ( other.Collider is { } c && c.Static )
			return true;
		var body = other.GameObject?.Components.GetInAncestorsOrSelf<Rigidbody>();
		return !body.IsValid() || !body.MotionEnabled;
	}

	void Crumple( Vector3 inwardWorld, float closingSpeed )
	{
		var body = car.Rigidbody;
		if ( body is null )
			return;

		// A crumpling body does not bounce: the solver handed the car back most of its speed, away from the obstacle,
		// like a rubber ball off a trunk. Only CrumpleBounce of that rebound is kept.
		var v = body.Velocity;
		var away = Vector3.Dot( v, inwardWorld );
		if ( away > 0f )
			v -= inwardWorld * away * (1f - CrumpleBounce);

		var along = v - inwardWorld * Vector3.Dot( v, inwardWorld );
		var speed = along.Length;
		if ( speed < 1f )
		{
			body.Velocity = v;
			return;
		}

		var loss = MathF.Min( speed * CrumpleMaxShare, CrumpleFriction * closingSpeed );
		var was = body.Velocity.Length;
		body.Velocity = v - along / speed * loss;
		Log.Info( $"[Backfire] damage: crumple {was * Car.MetersPerUnit * 3.6f:F0} -> {body.Velocity.Length * Car.MetersPerUnit * 3.6f:F0} km/h" );
		body.AngularVelocity *= 1f - 0.5f * loss / MathF.Max( speed, 1f ); // the snag does not spin the car like a top either
	}

	sealed class PendingHit
	{
		public Vector3 Point, Inward, Along, Before;
		public float HitKmh, SlideKmh, PeakDelta;
		public string Source;
		public TimeSince Age;
		public Footprint Footprint;
		public Vector3 Push;
		// the other side of the contact, world space, for the impact effects
		public Vector3 WorldPoint, WorldNormal;
		public string OtherSurface;
		public Vector4 WheelCompressions;
	}

	Vector4 CaptureWheelCompressions() => new(
		car?.FrontAxle?.Left?.Compression ?? 0f,
		car?.FrontAxle?.Right?.Compression ?? 0f,
		car?.RearAxle?.Left?.Compression ?? 0f,
		car?.RearAxle?.Right?.Compression ?? 0f );

	PendingHit pending;
	Vector3 stepVelocity;
	Vector3 lastStepPosition;
#pragma warning disable SB3003 // Local owner-only teleport guard timer; not synced across host migration
	TimeSince sinceTeleport = 10f;
#pragma warning restore SB3003

	/// <summary>A jump between physics steps this much bigger than the car's speed explains is a hand move, not driving.</summary>
	const float TeleportUnits = 40f;

	/// <summary>Peak g of a change of speed (units/s), see <see cref="PulseSeconds"/>.</summary>
	float ToG( float deltaSpeed ) => deltaSpeed * Car.MetersPerUnit / MathF.Max( 0.01f, PulseSeconds ) / 9.81f;

	/// <summary>Watches the hit being measured; when the window is over, turns its g into damage.</summary>
	void MeasurePending()
	{
		var body = car.Rigidbody;
		if ( pending is null || body is null )
			return;

		// the whole change of the car's velocity: a round trunk or an angled wall also throws the car sideways, and that
		// is as much of the hit as the part straight back along the contact
		var delta = (body.Velocity - pending.Before).Length;
		pending.PeakDelta = MathF.Max( pending.PeakDelta, delta );
		if ( pending.Age < MeasureSeconds )
			return;

		var hit = pending;
		pending = null;

		var g = ToG( hit.PeakDelta );

		// How fast the car was going ALONG the surface it met, from its velocity before the contact. The contact's own
		// sliding speed is read after the solver has taken part of it (and a wall takes most of it at once), which made a
		// scrape at 35 km/h read as a scuff at 5.
		var beforeLocal = WorldRotation.Inverse * hit.Before;
		var alongBefore = beforeLocal - hit.Inward * Vector3.Dot( beforeLocal, hit.Inward );
		var slide = MathF.Max( hit.SlideKmh, alongBefore.Length * Car.MetersPerUnit * 3.6f );

		if ( g < MinG * 0.5f && slide < ScrapeKmh )
			return; // a nudge

		var severity = Math.Clamp( (g - MinG) / MathF.Max( 1f, FullG - MinG ), 0f, 1f );
		if ( severity > 0f )
		{
			LastHitG = g;
			LastHitTime = Time.Now;
		}

		Log.Info( $"[Backfire] damage: {g:F0} g (speed change {hit.PeakDelta * Car.MetersPerUnit * 3.6f:F0} km/h, closing {hit.HitKmh:F0} km/h, slide {hit.SlideKmh:F0} -> {slide:F0} km/h, before {hit.Before.Length * Car.MetersPerUnit * 3.6f:F0} km/h, inward {hit.Inward})" );
		Hit( hit.Point, hit.Inward, hit.Along.LengthSquared > 1f ? hit.Along : alongBefore, severity, slide, hit.Source, hit.Footprint, hit.Push, hit.WheelCompressions, hit.OtherSurface );

		if ( severity > 0f )
		{
			var slideWorld = WorldRotation * (hit.Along.LengthSquared > 1f ? hit.Along : alongBefore);
			FxImpact( hit.WorldPoint, hit.WorldNormal, slideWorld, hit.OtherSurface, hit.HitKmh / (Car.MetersPerUnit * 3.6f), 0.4f + severity * 1.6f );
		}

		// A hit up at the roof from the front or the side is a branch or an overhang, not a crash that stops the car through its
		// chassis: the body hull (CarBodyColliders) now reaches the roof, and a low branch stopping it dead read as a total loss
		// with the roof caved in to the seats. Up there it dents like any hit; only a blow from above (landing on the roof,
		// a rollover) can still wreck the car.
		var branch = hit.Point.z > RoofLineZ && MathF.Abs( hit.Inward.z ) < 0.6f;

		// A roof pressed in from above is a retirement well before TotalG: one hard landing on it, or the sum of several
		// (a rollover), caves it in onto the seats and the crew cannot go on.
		var fromAbove = hit.Inward.z < -0.7f && hit.Point.z > RoofLineZ - 8f;
		var roofCrushed = fromAbove && (g >= RoofWreckG || ZoneRoof >= RoofWreckZone);
		if ( roofCrushed && !IsWrecked )
			Log.Info( $"[Backfire] damage: roof crushed ({g:F0} g, roof damage {ZoneRoof:P0}): the crew retires" );

		if ( (g >= TotalG && !branch || roofCrushed) && !IsWrecked )
			Wreck( hit.Point, hit.Inward, g, hit.Footprint, hit.Push, hit.Before, roofCrushed );
		else if ( g >= TotalG && branch )
			Log.Info( $"[Backfire] damage: {g:F0} g at the roof ({hit.Point.z:F0} u up, from the side or the front): dented, not a total loss" );
	}

	float RoofStopZ() => RoofLineZ + CageClearanceAboveBelt;

	void ClampRoofImprint( float pointZ, float maxDepth, ref float depth, out float reach )
	{
		var available = MathF.Max( 2f, pointZ - RoofStopZ() );
		depth = MathF.Min( MathF.Min( depth, maxDepth ), available * MaxFoldFraction );
		reach = MathF.Max( depth / MaxFoldFraction + 0.5f, available );
	}

	/// <summary>Total loss: what a hit past <see cref="TotalG"/> does on top of a full-strength hit.</summary>
	void Wreck( Vector3 point, Vector3 inward, float g, Footprint footprint, Vector3 push, Vector3 before, bool roofCrushed )
	{
		IsWrecked = true;
		BumpExterior();
		PlayWreck( point, inward );
		lastPush = push;
		CarryOn( point, inward, before );

		// the body caves in where it was hit, the way the obstacle pressed; head-on, the nose folds back to the bulkhead
		point = OntoEnd( point, inward );
		var headOn = inward.x < -0.5f && point.x > 40f;
		var reach = headOn ? MathF.Max( 12f, point.x - BulkheadX ) : MathF.Max( 12f, TotalDentDepth * 2f );
		if ( inward.z < -0.7f && point.z > RoofLineZ - 8f )
		{
			// a roof landed on caves straight down onto the roll cage, never past RoofStopZ()
			var roofDepth = RoofCrushDepth;
			ClampRoofImprint( point.z, RoofCrushDepth, ref roofDepth, out var roofReach );
			var half = 28f;
			AddImprint( point, Vector3.Down, Vector3.Down, MathF.Max( footprint.YMin, -half ), MathF.Min( footprint.YMax, half ),
				MathF.Max( footprint.ZMin, -half ), MathF.Min( footprint.ZMax, half ), roofDepth, roofReach, true );
		}
		else
			AddImprint( point, inward, push, footprint.YMin, footprint.YMax, footprint.ZMin, footprint.ZMax, TotalDentDepth, reach, true );

		// Shatter glass before detaching doors so door glass breaks cleanly instead of disappearing with the leaf.
		var worldImpact = WorldTransform.PointToWorld( point );
		var shardScale = roofCrushed ? 0.45f : 1f;
		for ( var k = 0; k < panes.Count; k++ )
		{
			if ( !panes[k].IsValid() || IsPaneUnavailable( k ) )
				continue;
			var pane = panes[k];
			var nearHit = (pane.Clamp( worldImpact ) - worldImpact).Length <= TotalReach;
			if ( !pane.Windscreen && !roofCrushed && !nearHit )
				continue;
			var throwDir = pane.Windscreen
				? WorldRotation * inward * -250f
				: pane.WorldRotation.Forward * 160f + WorldRotation * inward * -120f;
			ShatterPane( k, throwDir, shardScale );
		}

		// whatever hangs near the hit comes off (outer doors pop ajar instead of all detaching on a roof wreck)
		for ( var i = 0; i < parts.Count; i++ )
		{
			var part = parts[i];
			if ( !part.IsValid() || part.State == BodyPartState.Lost )
				continue;
			var b = part.Bounds;
			var closest = new Vector3( Math.Clamp( point.x, b.Mins.x, b.Maxs.x ), Math.Clamp( point.y, b.Mins.y, b.Maxs.y ), Math.Clamp( point.z, b.Mins.z, b.Maxs.z ) );
			var dist = (point - closest).Length;
			if ( dist > TotalReach )
				continue;
			if ( part.Motion == LooseMotion.Door && dist > TotalReach * 0.55f && part.State != BodyPartState.Loose )
			{
				part.Damage = MathF.Max( part.Damage, part.LooseAt );
				SetPartState( i, (int)BodyPartState.Loose, point, Vector3.Zero );
				continue;
			}
			part.Damage = 1f;
			var outwards = (b.Center - point).WithZ( 0f ).Normal;
			SetPartState( i, (int)BodyPartState.Lost, point, WorldRotation * (outwards * 90f + Vector3.Up * 60f) );
		}

		if ( MathF.Abs( point.y ) > 5f )
			Pull = MathF.Sign( point.y ) * MaxPull;

		// the modules are done
		if ( condition.IsValid() )
		{
			condition.Set( CarNode.Engine, 1f );
			condition.Set( CarNode.Suspension, 1f );
			condition.Set( CarNode.Body, 1f );
			condition.Set( CarNode.Glass, MathF.Max( condition.Glass, 0.6f ) );
		}

		Log.Info( $"[Backfire] damage: TOTAL LOSS, {g:F0} g at {point:0}" );
	}

	/// <summary>
	/// The momentum a wreck keeps: part of what the hit took comes back as motion along the obstacle (never into it), a hop,
	/// and a spin or tumble from the lever of the contact about the car's middle.
	/// </summary>
	void CarryOn( Vector3 point, Vector3 inward, Vector3 before )
	{
		var body = car.Rigidbody;
		if ( body is null || WreckCarry <= 0f )
			return;

		var world = WorldTransform;
		var lost = before - body.Velocity;
		if ( lost.Length < 10f )
			return;

		var away = world.NormalToWorld( inward ); // out of the obstacle
		var carry = lost * WreckCarry;
		var into = Vector3.Dot( carry, away );
		if ( into < 0f )
			carry -= away * into; // it cannot go on into what stopped it: it slides along and off it

		// head-on there is nothing left along the obstacle: the car glances off the way the hit came at it, and bounces back
		var glance = carry.Length < lost.Length * WreckCarry * 0.3f;
		if ( glance && lastPush.LengthSquared > 0.01f )
		{
			var pushW = world.NormalToWorld( lastPush );
			var aside = pushW - away * Vector3.Dot( pushW, away );
			if ( aside.LengthSquared > 0.0001f )
				carry += -aside.Normal * lost.Length * WreckCarry * 0.5f;
		}
		carry += away * lost.Length * 0.08f;
		// no hop: thrown off the ground the seated driver drops out of the sitting pose and stands through the roof
		body.Velocity += carry;

		// the hit pushed at the contact, off the car's middle: that turns the car (rad/s; a car's radius of gyration ~45 units)
		var lever = world.PointToWorld( point ) - world.PointToWorld( new Vector3( 0f, 0f, 16f ) );
		var spin = Vector3.Cross( lever, -lost ) / (45f * 45f) * WreckTumble;
		body.AngularVelocity += spin;
		Log.Info( $"[Backfire] damage: wreck carries {carry.Length * Car.MetersPerUnit * 3.6f:F0} km/h on, spin {spin.Length:F1} rad/s" );
	}

	Vector3 lastPush;

	[Rpc.Broadcast]
	void PlayWreck( Vector3 point, Vector3 inward )
	{
		GameObject.GetOrAddComponent<WreckCinematic>().Play( point, inward );
	}

	/// <summary>
	/// The air has torn the hood off (called by the hood on the car's owner): it launches up and forward clear of the windscreen, and in that
	/// moment it brakes the car like a sail. Afterwards only its gap costs drag.
	/// </summary>
	public void TearOff( CarBodyPart part )
	{
		if ( IsProxy || !car.IsValid() || part is null || part.State == BodyPartState.Lost )
			return;

		var i = parts.IndexOf( part );
		if ( i < 0 )
			return;

		var body = car.Rigidbody;
		var v = body?.Velocity ?? Vector3.Zero;
		// Launch clear of the windscreen instead of letting the detached hood start inside its hull.
		// Keep most of the car's motion, with a strong upward kick and a little forward separation.
		var kick = WorldRotation.Up * HoodTearUp + WorldRotation.Forward * HoodTearForward - v * 0.06f;

		// it tumbles backwards: front edge up and over, about the car's across axis (a right-handed turn about Left would
		// take the front edge down, hence the minus), with a little wobble so no two go the same way
		var rate = MathF.Min( 20f, v.Length * Car.MetersPerUnit * HoodTearSpin );
		var wobble = new Vector3( (float)random.NextDouble() - 0.5f, 0f, (float)random.NextDouble() - 0.5f ) * (rate * 0.3f);
		var spin = WorldRotation * (Vector3.Left * -rate + wobble);
		SetPartState( i, (int)BodyPartState.Lost, part.Bounds.Center, kick, spin );

		if ( v.Length > 1f )
		{
			// the jolt is spread over HoodTearSeconds (OnFixedUpdate): a sail catching the wind, not a teleport
			var carMass = body?.PhysicsBody?.Mass ?? 1000f;
			var momentumShare = MathF.Min( HoodTearSlow, part.Mass / MathF.Max( 1f, carMass ) );
			tearBrakeLeft = MathF.Min( v.Length * momentumShare, HoodTearMaxKmh / 3.6f / Car.MetersPerUnit );
			tearBrakeRate = tearBrakeLeft / MathF.Max( 0.05f, HoodTearSeconds );
			Log.Info( $"[Backfire] damage: {part.Label} torn off by the air at {v.Length * Car.MetersPerUnit * 3.6f:F0} km/h, -{tearBrakeLeft * Car.MetersPerUnit * 3.6f:F0} km/h" );
		}
	}

	float tearBrakeLeft, tearBrakeRate;

	/// <summary>
	/// A loose part grinding along the road wears its mounts out (called every frame by <see cref="CarBodyPart"/>): the
	/// damage is small and continuous, so a bumper dragged over gravel comes off on its own instead of hanging forever.
	/// </summary>
	internal void DragWear( CarBodyPart part, float amount )
	{
		if ( IsProxy || !part.IsValid() || part.State != BodyPartState.Loose || amount <= 0f )
			return;

		part.Damage += amount;
		if ( part.Damage < MathF.Max( 1.05f, part.LostAt ) )
			return;

		var i = parts.IndexOf( part );
		if ( i < 0 )
			return;

		var kick = WorldRotation * (Vector3.Up * 30f + Vector3.Backward * 30f);
		SetPartState( i, (int)BodyPartState.Lost, part.Bounds.Center, kick );
		Log.Info( $"[Backfire] damage: {part.Label} ground off by the road" );
	}

	/// <summary>The air on an open hood, and the jolt of tearing it off (owner).</summary>
	void HoodBrake( float dt )
	{
		var body = car.Rigidbody;
		if ( body is null )
			return;

		var v = body.Velocity;
		var speed = v.Length;
		if ( speed < 1f )
			return;

		var slow = 0f;
		if ( tearBrakeLeft > 0f )
		{
			var step = MathF.Min( tearBrakeLeft, tearBrakeRate * dt );
			tearBrakeLeft -= step;
			slow += step;
		}

		foreach ( var part in parts )
		{
			if ( !part.IsValid() || part.Motion != LooseMotion.Hood || part.State != BodyPartState.Loose )
				continue;
			var kmh = speed * Car.MetersPerUnit * 3.6f;
			slow += HoodAirBrake * (kmh / 100f) * (kmh / 100f) * part.OpenFraction * dt;
		}

		if ( slow > 0f )
			body.Velocity = v - v / speed * MathF.Min( slow, speed );
	}

	/// <summary>
	/// The car is rebuilt (after a retirement, for the next stage): panels and glass back, the body straightened and
	/// repainted, every module new. Owner only.
	/// </summary>
	public void Rebuild()
	{
		if ( IsProxy )
			return;

		car = car.IsValid() ? car : GetComponent<Car>();
		car?.RefitTires();
		RefitParts();
		ClearGlass();
		ClearBody();
		ClearDirt();
		ZoneFront = ZoneRear = ZoneLeft = ZoneRight = ZoneRoof = ZoneUnder = 0f;
		IsWrecked = false;
		BumpExterior();
		tearBrakeLeft = 0f;
		GetComponent<WreckCinematic>()?.Stop();
		pending = null;
		if ( condition.IsValid() )
		{
			foreach ( var node in Enum.GetValues<CarNode>() )
				condition.Set( node, 0f );
			condition.ResetQuickRepairs(); // a new stage has new parts: no patches left, no faster wear
		}
		RestoreGlass();
		glassChipped = 0f;
		Log.Info( "[Backfire] damage: car rebuilt" );
	}

	/// <summary>One hit in car space: what it does to the paint, the body, the panels, the glass and the penalties.</summary>
	void Hit( Vector3 point, Vector3 inward, Vector3 along, float severity, float slideKmh, string source = null, Footprint? footprint = null, Vector3? push = null, Vector4? wheelCompressions = null, string otherSurface = null )
	{
		var contactPoint = point;
		point = OntoEnd( point, inward );
		var zone = ZoneOf( point, inward );

		AccumulateContactDirt( zone, severity, slideKmh, otherSurface );

		// ---- paint: a scratch where it slid, a scuff where it only pressed; not on the underside (nobody sees it) ----
		if ( zone != CarZone.Under && ((point - lastMark).Length > 3f || severity > 0.2f) )
		{
			var kind = slideKmh >= ScrapeKmh ? MarkKind.Scratch : MarkKind.Scuff;
			var scale = kind == MarkKind.Scratch
				? Math.Clamp( 0.95f + slideKmh / 60f + severity * 0.85f, 0.95f, 2.2f )
				: Math.Clamp( 1.15f + severity * 1.45f, 1.15f, 2.2f );
			// how deep it goes: a light graze only the lacquer, a fast scrape or a hard blow down to the metal
			var force = kind == MarkKind.Scratch
				? Math.Clamp( 0.22f + slideKmh / 75f + severity * 1.15f, 0.22f, 1f )
				: Math.Clamp( 0.28f + severity * 1.25f, 0.28f, 1f );
			if ( PaintMarkDecals )
				AddMark( (int)kind, point, inward, along, scale, random.Next() );
			else
				AddPaintMark( (int)kind, point, inward, along, scale, force, random.Next() );
			lastMark = point;
		}

		if ( severity <= 0f )
		{
			// a scrape still wears what sticks out: mirrors, flares, the lip
			WearParts( point, 0.06f * Math.Clamp( slideKmh / 60f, 0f, 1f ), 4f, true );
			return;
		}

		var hitG = MinG + severity * MathF.Max( 1f, FullG - MinG );
		// Keep mechanical module wear anchored to the original 60g reference scale so visual buffs don't accelerate mechanical breakdown.
		var mechanicalSeverity = Math.Clamp( (hitG - MinG) / MathF.Max( 1f, 60f - MinG ), 0f, 1f );
		var moduleThreshold = Math.Clamp( (ModuleDamageFromG - MinG) / MathF.Max( 1f, 60f - MinG ), 0f, 0.95f );
		var moduleSeverity = Math.Clamp( (mechanicalSeverity - moduleThreshold) / (1f - moduleThreshold), 0f, 1f );

		// ---- dent ----
		// the dent starts at DentMinG and grows to full at FullG, so the first dent is shallow and not a sudden crater
		var dentFrom = Math.Clamp( (DentMinG - MinG) / MathF.Max( 1f, FullG - MinG ), 0f, 0.95f );
		var dent = Math.Clamp( (severity - dentFrom) / (1f - dentFrom), 0f, 1f );
		if ( dent > 0f && zone != CarZone.Under )
		{
			var dentCurve = MathF.Pow( dent, 0.72f );
			var fp = footprint ?? Footprint.Around( 6f + 10f * dentCurve, 6f + 8f * dentCurve );
			var headOn = zone == CarZone.Front && inward.x < -0.6f;
			var depth = (headOn ? FrontFoldDepth : DentDepth) * MathF.Max( dentCurve, 0.28f );
			var reach = FoldReach * depth + 8f;
			var dentInward = inward;
			var dentPush = push ?? inward;
			if ( headOn )
				reach = MathF.Min( MathF.Max( reach, 20f ), MathF.Max( 12f, point.x - BulkheadX ) );
			else if ( zone == CarZone.Roof && inward.z < -0.7f )
			{
				ClampRoofImprint( point.z, RoofCrushDepth * 0.85f, ref depth, out reach );
				dentInward = Vector3.Down;
				dentPush = Vector3.Down;
			}
			AddImprint( point, dentInward, dentPush, fp.YMin, fp.YMax, fp.ZMin, fp.ZMax, depth, reach, false );
		}

		// ---- panels ----
		WearParts( point, PartDamage * MathF.Pow( severity, 0.95f ), PartReach + PartReachPerHit * severity, false );

		// ---- glass ----
		if ( severity >= 0.08f )
			CrackGlass( point, severity, zone );

		// ---- sides of the car ----
		switch ( zone )
		{
			case CarZone.Front: ZoneFront = MathF.Min( 1f, ZoneFront + moduleSeverity ); break;
			case CarZone.Rear: ZoneRear = MathF.Min( 1f, ZoneRear + moduleSeverity ); break;
			case CarZone.Left: ZoneLeft = MathF.Min( 1f, ZoneLeft + moduleSeverity ); break;
			case CarZone.Right: ZoneRight = MathF.Min( 1f, ZoneRight + moduleSeverity ); break;
			case CarZone.Roof: ZoneRoof = MathF.Min( 1f, ZoneRoof + moduleSeverity ); break;
			default: ZoneUnder = MathF.Min( 1f, ZoneUnder + moduleSeverity ); break;
		}

		// ---- a knocked wheel pulls the car to its side (front fully, rear a little) ----
		// Test against actual axle wheel centres (using live suspension compression and pre-OntoEnd contact point)
		// so roof/upper-fender rollover contacts, doors, and bumper corners do not count as wheel impacts or tear tyres off.
		var wheelHit = EvaluateWheelHit( contactPoint, inward, zone, wheelCompressions );
		if ( wheelHit.NearWheel )
		{
			var share = wheelHit.IsFront ? 1f : 0.35f;
			Pull = Math.Clamp( Pull + wheelHit.SideSign * PullPerHit * moduleSeverity * share, -MaxPull, MaxPull );
		}

		WearModules( zone, moduleSeverity, wheelHit );

		var wheelTag = wheelHit.DirectHit ? $"wheel#{wheelHit.WheelIndex}(direct)" : wheelHit.NearWheel ? $"wheel#{wheelHit.WheelIndex}(near)" : "no-wheel";
		Log.Info( $"[Backfire] damage: {zone} hit {severity:P0} at {point:0} [{wheelTag}], pull {Pull:F1}°{(source is null ? "" : $", from {source}")}" );
	}

	readonly struct WheelHitInfo
	{
		public readonly bool NearWheel;
		public readonly bool DirectHit;
		public readonly int WheelIndex;
		public readonly CarNode TireNode;
		public readonly bool IsFront;
		public readonly float SideSign;

		public WheelHitInfo( bool nearWheel, bool directHit, int wheelIndex, CarNode tireNode, bool isFront, float sideSign )
		{
			NearWheel = nearWheel;
			DirectHit = directHit;
			WheelIndex = wheelIndex;
			TireNode = tireNode;
			IsFront = isFront;
			SideSign = sideSign;
		}
	}

	/// <summary>
	/// Matches a car-space contact against the car's real wheel geometry (same coordinates as <c>Car.Gizmo</c>).
	/// Roof/underbody hits and downward blows (rollover onto roof or upper arch) never hit a wheel;
	/// detaching a tyre additionally requires a direct lateral/frontal blow at rim/sidewall height.
	/// </summary>
	WheelHitInfo EvaluateWheelHit( Vector3 contactPoint, Vector3 inward, CarZone zone, Vector4? wheelCompressions = null )
	{
		if ( !car.IsValid() || zone is CarZone.Roof or CarZone.Under )
			return default;

		var dir = inward.LengthSquared > 0.0001f ? inward.Normal : Vector3.Zero;
		// Downward blows from above (landing on the roof, glancing off the A-pillar/upper fender in a roll) miss the wheels.
		if ( dir.z < -0.5f )
			return default;

		var springLen = MathF.Max( 0f, car.SpringLength );
		var comps = wheelCompressions ?? CaptureWheelCompressions();
		var bestScore = float.MaxValue;
		var best = default( WheelHitInfo );

		void TestWheel( CarAxle axle, float rawComp, int index, CarNode node, bool isFront, float sideSign )
		{
			if ( axle is null )
				return;

			var radius = MathF.Max( 6f, axle.WheelRadius );
			var halfWidth = MathF.Max( 3f, axle.WheelWidth * 0.5f );
			var hubX = axle.PositionForward;
			var hubY = sideSign * axle.TrackWidth * 0.5f;
			var comp = Math.Clamp( rawComp, 0f, springLen );
			var hubZ = axle.MountHeight - (springLen - comp);

			// Must be on this wheel's side of the car, outside the inner chassis centerline.
			if ( contactPoint.y * sideSign < 0f )
				return;
			var absY = MathF.Abs( contactPoint.y );
			var absHubY = MathF.Abs( hubY );
			if ( absY < absHubY - halfWidth - 6f || absY > absHubY + halfWidth + WheelHitMargin + 6f )
				return;

			var dx = contactPoint.x - hubX;
			var dz = contactPoint.z - hubZ;
			var radialXZ = MathF.Sqrt( dx * dx + dz * dz );
			var nearRadius = radius + WheelHitMargin;
			if ( radialXZ > nearRadius || radialXZ >= bestScore )
				return;

			// Direct tyre/rim hit: inside the tighter radial band, below upper-fender height,
			// near the outer tyre plane, and aimed laterally or low-frontally into the wheel.
			var dyOuterMin = absHubY - halfWidth - 2f;
			var inDirectBand = radialXZ <= radius * 1.15f
				&& dz <= radius * 0.75f
				&& absY >= dyOuterMin;
			var aimedAtWheel = MathF.Abs( dir.y ) >= TireDetachMinAlign
				|| (MathF.Abs( dir.x ) >= TireDetachMinAlign && dz <= radius * 0.55f);
			var direct = inDirectBand && aimedAtWheel;

			bestScore = radialXZ;
			best = new WheelHitInfo( true, direct, index, node, isFront, sideSign );
		}

		// Left is +Y, Right is -Y (matches Car.Gizmo: Vector3.Right * -1f = Left).
		TestWheel( car.FrontAxle, comps.x, 0, CarNode.TireFrontLeft, true, 1f );
		TestWheel( car.FrontAxle, comps.y, 1, CarNode.TireFrontRight, true, -1f );
		TestWheel( car.RearAxle, comps.z, 2, CarNode.TireRearLeft, false, 1f );
		TestWheel( car.RearAxle, comps.w, 3, CarNode.TireRearRight, false, -1f );

		return best;
	}

	/// <summary>
	/// What the hit does to the car's modules (<see cref="CarCondition"/>), by where it landed: a blow at a wheel bends the
	/// suspension and cuts that tyre, the nose takes the radiator and the engine, a hit from below (a rock, a hard landing)
	/// the sump and the suspension. The condition's own share of every hit (by closing speed) comes on top.
	/// </summary>
	void WearModules( CarZone zone, float severity, WheelHitInfo wheelHit )
	{
		if ( !condition.IsValid() || severity <= 0f )
			return;

		void Add( CarNode node, float amount )
		{
			if ( amount > 0f )
				condition.AddImpactWear( node, amount );
		}

		if ( wheelHit.NearWheel )
		{
			Add( CarNode.Suspension, WheelHitSuspension * severity );
			if ( wheelHit.DirectHit && severity >= TireDetachmentSeverity && car.IsValid() )
			{
				condition.Set( wheelHit.TireNode, 1f );
				car.DetachTire( wheelHit.WheelIndex );
			}
			else
				Add( wheelHit.TireNode, WheelHitTire * severity );
		}

		switch ( zone )
		{
			case CarZone.Front:
				Add( CarNode.Engine, FrontHitEngine * severity );
				break;
			case CarZone.Under:
				Add( CarNode.Suspension, UnderHitSuspension * severity );
				Add( CarNode.Engine, UnderHitEngine * severity );
				break;
		}
	}

	/// <summary>
	/// A hit straight on the nose (or the tail) lands on the collision hull, whose box ends at about x = 40 - the wheel arch,
	/// not the bumper - so a pole taken head-on read as a hit on the side behind the wheel, dented 4 units there, and the
	/// front stood straight. Pushed along x out to the farthest part of the car at that end (the plastic bumper), the fold
	/// starts at the bumper and runs back to the bulkhead.
	/// </summary>
	Vector3 OntoEnd( Vector3 point, Vector3 inward )
	{
		if ( MathF.Abs( inward.x ) < 0.6f )
			return point;
		EndsX( out var tail, out var nose );
		return inward.x < 0f ? point.WithX( MathF.Max( point.x, nose - 1f ) ) : point.WithX( MathF.Min( point.x, tail + 1f ) );
	}

	float endTail, endNose;
	bool endsKnown;

	/// <summary>The car's extent along x, car space: the body model and every body part (bumpers, lip, lamps).</summary>
	void EndsX( out float tail, out float nose )
	{
		if ( !endsKnown )
		{
			float lo = float.MaxValue, hi = float.MinValue;
			foreach ( var r in Components.GetAll<ModelRenderer>( FindMode.EnabledInSelf ) )
			{
				if ( r.Model is null ) continue;
				lo = MathF.Min( lo, r.Model.Bounds.Mins.x );
				hi = MathF.Max( hi, r.Model.Bounds.Maxs.x );
			}
			foreach ( var part in parts )
			{
				if ( !part.IsValid() || part.Bounds.Size.LengthSquared < 0.01f ) continue;
				lo = MathF.Min( lo, part.Bounds.Mins.x );
				hi = MathF.Max( hi, part.Bounds.Maxs.x );
			}
			endTail = lo == float.MaxValue ? -72f : lo;
			endNose = hi == float.MinValue ? 72f : hi;
			endsKnown = parts.Count > 0;
		}
		tail = endTail;
		nose = endNose;
	}

	CarZone ZoneOf( Vector3 point, Vector3 inward )
	{
		if ( inward.z > 0.7f )
			return CarZone.Under; // pushed up from below: a crest, a rock, a landing on the sump
		if ( inward.z < -0.7f && point.z > RoofLineZ - 8f )
			return CarZone.Roof;   // the top edge of the body hull sits at about 30: a landing on it is the roof's, not the side's

		// the way the hit pushes decides first: head-on is the front's even when the contact is out at a corner of the hull
		if ( inward.x < -0.7f )
			return CarZone.Front;
		if ( inward.x > 0.7f )
			return CarZone.Rear;

		var fx = point.x / 72f;
		var fy = point.y / 30f;
		if ( MathF.Abs( fx ) > MathF.Abs( fy ) * 1.6f )
			return fx > 0f ? CarZone.Front : CarZone.Rear;
		return fy > 0f ? CarZone.Left : CarZone.Right;
	}

	void WearParts( Vector3 point, float amount, float reach, bool scrape )
	{
		if ( amount <= 0f )
			return;

		for ( var i = 0; i < parts.Count; i++ )
		{
			var part = parts[i];
			if ( !part.IsValid() || part.State == BodyPartState.Lost )
				continue;

			var b = part.Bounds;
			var closest = new Vector3( Math.Clamp( point.x, b.Mins.x, b.Maxs.x ), Math.Clamp( point.y, b.Mins.y, b.Maxs.y ), Math.Clamp( point.z, b.Mins.z, b.Maxs.z ) );
			var near = 1f - (point - closest).Length / MathF.Max( 0.5f, reach );
			if ( near <= 0f )
				continue;

			part.Damage += amount * near / MathF.Max( 0.2f, part.Strength );

			// a part already on its last mounts is knocked about by every hit
			if ( part.State == BodyPartState.Loose && amount * near > 0.05f )
				part.Nudge( amount * near );

			// a loose part holds on until LostAt: it hangs, flaps and can be ground off the car by the road itself
			// (CarBodyPart.Touch -> DragWear); a hood is only unlatched by hits, the air tears it off (CarBodyPart, TearOff)
			var state = part.Damage >= MathF.Max( 1.05f, part.LostAt ) && part.Motion != LooseMotion.Hood ? BodyPartState.Lost
				: part.Damage >= 1f && part.Motion == LooseMotion.Hood ? BodyPartState.Loose
				: part.Damage >= part.LooseAt && !part.BreaksInPlace ? BodyPartState.Loose
				: part.State == BodyPartState.Attached && part.Damage >= part.DamagedAt && part.HasDamagedStage ? BodyPartState.Damaged
				: part.State;
			if ( state == part.State )
				continue;

			// torn off: thrown outwards and back from the hit, a little up
			var outwards = (b.Center - point).WithZ( 0f ).Normal;
			var kick = WorldRotation * (outwards * 60f + Vector3.Up * 40f + Vector3.Backward * (scrape ? 40f : 0f));
			SetPartState( i, (int)state, point, kick );
			Log.Info( $"[Backfire] damage: {part.Label} {(state == BodyPartState.Lost ? (part.BreaksInPlace ? "broken" : "torn off") : state == BodyPartState.Damaged ? "damaged" : "loose")}" );
		}
	}

	void CrackGlass( Vector3 point, float severity, CarZone zone )
	{
		var world = WorldTransform;
		var at = world.PointToWorld( point );
		if ( UseBrokenGlassLook && severity >= BrokenGlassSeverity && panes.Count > 0 )
			BreakGlassLook();

		foreach ( var pane in panes )
		{
			if ( !pane.IsValid() )
				continue;

			// a crack stays on its glass: no bigger than the pane, its middle far enough from the edges; small, the
			// heavy damage is the broken-glass look of the whole glass part
			var maxCrack = MathF.Min( 0.8f, MathF.Min( pane.Size.x, pane.Size.y ) * 0.9f / 16f );
			var crackScale = Math.Clamp( 0.4f + 0.5f * severity, MathF.Min( 0.4f, maxCrack ), maxCrack );
			var onGlass = pane.Clamp( at, 8f * crackScale );
			var distance = (onGlass - at).Length;

			// a heavy hit on the nose or a roll bends the frame and cracks the screen wherever
			var frame = pane.Windscreen && severity > 0.45f && (zone == CarZone.Front || zone == CarZone.Roof);
			if ( frame )
				onGlass = RandomOn( pane );
			else if ( distance > 6f + 16f * severity )
			{
				// Not touched, but the body took it: the shock runs through the frame into the glass. The chance
				// grows with the blow and falls with the distance (to half at GlassShockReach); the crack starts at
				// the point of the pane nearest the hit and wanders a little, since the glass gives at its weakest.
				var strength = Math.Clamp( (severity - GlassShockFrom) / MathF.Max( 0.05f, GlassShockFull - GlassShockFrom ), 0f, 1f );
				if ( strength <= 0f )
					continue;
				var chance = strength * (1f - 0.5f * Math.Clamp( distance / MathF.Max( 1f, GlassShockReach ), 0f, 2f ));
				if ( pane.Windscreen )
					chance *= 1.25f;
				if ( (float)random.NextDouble() >= chance )
					continue;

				var wander = pane.WorldTransform.PointToWorld( new Vector3( 0f,
					((float)random.NextDouble() - 0.5f) * pane.Size.x * 0.5f,
					((float)random.NextDouble() - 0.5f) * pane.Size.y * 0.5f ) );
				onGlass = Vector3.Lerp( onGlass, wander, 0.5f );
				onGlass = pane.Clamp( onGlass, 8f * crackScale );
			}

			// a hard blow on the pane, or one crack too many, breaks it out instead of cracking it once more
			if ( IsPaneUnavailable( panes.IndexOf( pane ) ) )
				continue;
			var direct = distance <= 6f + 16f * severity;
			var strongBodyShock = severity >= 0.48f && distance < GlassShockReach * 0.65f;

			// Tempered glass (every pane but the laminated windscreen) does not crack: it holds, or it goes all at once.
			// The shock of a blow elsewhere on the car, or a light one on it, leaves it whole - except on strong
			// body impacts within reach where the chassis shock crazes or shatters nearby panes.
			if ( !pane.Windscreen && ((!direct && !strongBodyShock) || severity < TemperedCrazeSeverity) )
				continue;

			if ( (severity >= 0.2f || frame) && TryShatter( pane, severity, direct || strongBodyShock, frame, at ) )
				continue;

			var kind = severity >= 0.2f || frame ? MarkKind.Crack : MarkKind.Chip;
			var scale = kind == MarkKind.Crack ? crackScale : 1f;
			var local = world.PointToLocal( onGlass );
			var inward = world.NormalToLocal( -pane.WorldRotation.Forward );
			AddMark( (int)kind, local, inward, world.NormalToLocal( pane.WorldRotation.Up ), scale, random.Next() );
		}
	}

	Vector3 RandomOn( CarGlassPane pane )
	{
		var y = ((float)random.NextDouble() - 0.5f) * MathF.Max( 0f, pane.Size.x - 16f );
		var z = ((float)random.NextDouble() - 0.5f) * MathF.Max( 0f, pane.Size.y - 16f );
		return pane.WorldTransform.PointToWorld( new Vector3( 0f, y, z ) );
	}

	// ---------------------------------------------------------------- penalties, stone chips (owner)

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || Scene.IsEditor || !car.IsValid() )
			return;

		// Moved by hand (the editor's gizmo in play, a teleport): the car jumped further than its speed takes it, and the
		// physics pushes it out of the ground it was put into. Those contacts are not crashes: none counts for a second.
		var moved = WorldPosition - lastStepPosition - stepVelocity * Time.Delta;
		lastStepPosition = WorldPosition;
		if ( moved.Length > TeleportUnits )
		{
			sinceTeleport = 0f;
			pending = null;
		}

		// the velocity this step starts with: a contact found during the step compares against it
		MeasurePending();
		HoodBrake( Time.Delta );
		UpdateDirt( Time.Delta );
		if ( IsWrecked )
			car.EngineBraking = 0f; // a dead engine does not hold the car back (CarTuning.Apply puts it back on rebuild)
		stepVelocity = car.Rigidbody?.Velocity ?? Vector3.Zero;

		// stones off the road: one chip on the windscreen for every bit of glass wear (CarCondition counts it)
		if ( condition.IsValid() && condition.Glass - glassChipped > 0.06f )
		{
			glassChipped = condition.Glass;
			var screen = panes.FirstOrDefault( p => p.IsValid() && p.Windscreen );
			if ( screen.IsValid() && !IsPaneBroken( panes.IndexOf( screen ) ) )
			{
				var world = WorldTransform;
				var local = world.PointToLocal( RandomOn( screen ) );
				AddMark( (int)MarkKind.Chip, local, world.NormalToLocal( -screen.WorldRotation.Forward ), world.NormalToLocal( screen.WorldRotation.Up ), 0.8f, random.Next() );
			}
		}
		else if ( condition.IsValid() && condition.Glass < glassChipped )
		{
			glassChipped = condition.Glass; // the glass was replaced
		}

		if ( sinceApply < 0.5f )
			return;
		sinceApply = 0;

		// a repair needs no push here: the next tick recomputes the drag from the parts and the body's wear and the
		// steering trim from Pull, so both converge on their new value within half a second of the repair
		var drag = 1f + BodyDrag * (condition.IsValid() ? condition.Body : 0f);
		foreach ( var part in parts )
		{
			if ( part.IsValid() )
				drag += part.DragNow;
		}

		if ( MathF.Abs( Pull - appliedPull ) > 0.01f )
		{
			appliedPull = Pull;
			car.SteerTrim = Pull;
		}

		if ( tuning.IsValid() && MathF.Abs( drag - appliedDrag ) > 0.002f )
		{
			appliedDrag = drag;
			tuning.WearDrag = drag;
			tuning.Apply();
		}
	}

	/// <summary>
	/// A hit as if from a collision, for tests and dev tools: <paramref name="point"/> in car space, the push direction into
	/// the car, strength 0-1 and the sliding speed along the surface. Owner only.
	/// </summary>
	public void SimulateHit( Vector3 point, Vector3 inward, float severity, float slideKmh = 0f, Vector3 along = default )
	{
		if ( IsProxy || !car.IsValid() )
			return;
		Hit( point, inward.Normal, along, Math.Clamp( severity, 0f, 1f ), slideKmh );
	}

	// ---------------------------------------------------------------- repairs (owner; for the service, P3)

	/// <summary>Puts every panel and lamp back on and straightens the wheels. Dents and scratches stay: bodywork is not repaired.</summary>
	public void RefitParts()
	{
		if ( IsProxy )
			return;

		for ( var i = 0; i < parts.Count; i++ )
		{
			if ( !parts[i].IsValid() )
				continue;
			parts[i].Damage = 0f;
			SetPartState( i, (int)BodyPartState.Attached, Vector3.Zero, Vector3.Zero );
		}
		Pull = 0f;
		BumpExterior();
	}

	/// <summary>Broken panes, cracked or chipped glass: the windows are replaced with the bodywork, never patched.</summary>
	public bool HasGlassDamage => brokenPanes.Count > 0 || glassCracks.Count > 0 || glassMarks.Count > 0;

	/// <summary>What a quick body repair still fixes: dents, steering pull and the panels that hang loose.</summary>
	public bool HasQuickBodyDamage => imprints.Count > 0 || MathF.Abs( Pull ) > 0.05f
		|| parts.Any( p => p.IsValid() && !p.BreaksInPlace && p.State == BodyPartState.Loose );

	/// <summary>Anything at all for the bodywork service: dents, paint, loose or missing parts, glass, side damage.</summary>
	public bool HasExteriorDamage => HasQuickBodyDamage || HasGlassDamage || marks.Count > 0 || paintMarks.Count > 0
		|| ZoneFront > 0.02f || ZoneRear > 0.02f || ZoneLeft > 0.02f || ZoneRight > 0.02f || ZoneRoof > 0.02f
		|| parts.Any( p => p.IsValid() && p.State != BodyPartState.Attached );

	/// <summary>Short Russian summary of the outside, for the tablet. Empty when the car is clean.</summary>
	public string ExteriorSummary()
	{
		if ( !HasExteriorDamage )
			return string.Empty;

		var lost = 0;
		var loose = 0;
		var lamps = 0;
		foreach ( var part in parts )
		{
			if ( !part.IsValid() )
				continue;
			if ( part.BreaksInPlace )
			{
				if ( part.State != BodyPartState.Attached )
					lamps++; // a broken headlight or taillight
				continue;
			}
			if ( part.State == BodyPartState.Lost )
				lost++;
			else if ( part.State == BodyPartState.Loose )
				loose++;
		}

		var bits = new List<string>();
		if ( lost > 0 )
			bits.Add( string.Format( Backfire.Translate( "car.damage.lost", "{0} lost" ), lost ) );
		if ( loose > 0 )
			bits.Add( string.Format( Backfire.Translate( "car.damage.loose", "{0} loose" ), loose ) );
		if ( lamps > 0 )
			bits.Add( string.Format( Backfire.Translate( "car.damage.lamps", "{0} lamps" ), lamps ) );
		if ( HasGlassDamage )
			bits.Add( Backfire.Translate( "car.damage.glass", "glass" ) );
		if ( MathF.Abs( Pull ) > 0.05f )
			bits.Add( string.Format( Backfire.Translate( "car.damage.pull", "pull {0}°" ), $"{Pull:0.0}" ) );
		if ( bits.Count == 0 )
		{
			if ( imprints.Count > 0 )
				bits.Add( string.Format( Backfire.Translate( "car.damage.dents", "{0} dents" ), imprints.Count ) );
			else
				bits.Add( Backfire.Translate( "car.damage.scratches", "scratches" ) );
		}
		return string.Join( ", ", bits );
	}

	/// <summary>
	/// Rally-style quick body repair (owner only): the worst of the dents come out, the panels that still have bolts
	/// are re-hung and the wheels are straightened. Lost panels, broken lamps and the glass are replacement-only; the
	/// scratches and the paint stay (ClearBody only runs on a full repair).
	/// </summary>
	public void QuickRepairBody()
	{
		if ( IsProxy )
			return;

		Pull = 0f;

		var rehung = new List<int>();
		for ( var i = 0; i < parts.Count; i++ )
		{
			if ( !parts[i].IsValid() || parts[i].BreaksInPlace || parts[i].State != BodyPartState.Loose )
				continue;
			parts[i].Damage = 0f;
			SetPartState( i, (int)BodyPartState.Attached, Vector3.Zero, Vector3.Zero );
			rehung.Add( i );
		}

		// the side damage the modules read (radiator, penalties) is partly knocked back into shape
		ZoneFront *= 0.4f;
		ZoneRear *= 0.4f;
		ZoneLeft *= 0.4f;
		ZoneRight *= 0.4f;
		ZoneRoof *= 0.4f;
		ZoneUnder *= 0.4f;
		ReduceDirt( 0.6f );

		PerformQuickRepairFitAndPatch( rehung );
		BumpExterior();
	}

	/// <summary>
	/// Every dent comes out by <paramref name="depthScale"/>; the ones left shallower than 0.35 are gone, their
	/// deformers with them. The paint marks are not touched: <see cref="ClearBody"/> is the full repair.
	/// </summary>
	[Rpc.Broadcast]
	void StraightenBodyPartial( float depthScale )
	{
		for ( var n = imprints.Count - 1; n >= 0; n-- )
		{
			var imprint = imprints[n];
			imprint.Depth *= depthScale;
			if ( imprint.Depth < 0.35f )
			{
				DestroyImprint( imprint );
				imprints.RemoveAt( n );
				continue;
			}
			Shape( imprint );
		}

		ShapeHoodBow();
		MoveFixtures();
		BumpExterior();
	}

	/// <summary>
	/// New bodywork (owner only): panels and lamps back on, every dent and scratch gone, and the glass replaced with
	/// it. The tyres are not touched: they are their own rows in the service.
	/// </summary>
	public void FullRepairBody()
	{
		if ( IsProxy )
			return;

		RefitParts();
		ClearBody();
		ClearRepairPatches();
		ReplaceGlass();
		RestoreGlass(); // the frame is straight again: the "broken glass" look has to go with the cracks
		glassChipped = 0f;
		ZoneFront = ZoneRear = ZoneLeft = ZoneRight = ZoneRoof = ZoneUnder = 0f;
		BumpExterior();
	}

	/// <summary>Depth of the box a glass crack is projected in (units) and how far it sits into the car from the pane's plane.</summary>
	[Property, Group( "Marks" ), Range( 0.2f, 6f )] public float GlassMarkDepth { get; set; } = 2.5f;
	[Property, Group( "Marks" ), Range( -3f, 3f )] public float GlassMarkOffset { get; set; } = 0f;

	/// <summary>Dev: <c>backfire_crack_depth depth offset</c> sets them for the next cracks.</summary>
	[ConCmd( "backfire_crack_depth" )]
	public static void CrackDepthCommand( float depth = 2.5f, float offset = 0f )
	{
		foreach ( var damage in Game.ActiveScene?.GetAllComponents<CarDamage>() ?? Enumerable.Empty<CarDamage>() )
		{
			damage.GlassMarkDepth = depth;
			damage.GlassMarkOffset = offset;
		}
		Log.Info( $"[Backfire] crack depth {depth}, offset {offset}" );
	}

	/// <summary>Dev: <c>backfire_scratch [scale] [kind 0 scratch 1 scuff 2 simulated scrape] [force 0..1]</c> lays a paint mark on the left door.</summary>
	[ConCmd( "backfire_scratch" )]
	public static void ScratchCommand( float scale = 1.5f, int kind = 0, float force = 0.5f )
	{
		var damage = Game.ActiveScene?.GetAllComponents<CarDamage>().FirstOrDefault();
		if ( damage is null )
			return;
		var world = damage.WorldTransform;
		var from = world.PointToWorld( new Vector3( 4f + damage.random.Next( -25, 25 ), 120f, 22f + damage.random.Next( -4, 6 ) ) );
		var to = world.PointToWorld( new Vector3( 0f, 0f, 22f ) );
		var hit = damage.Scene.Trace.Ray( from, to ).Run();
		var point = hit.Hit && hit.GameObject.IsValid() && hit.GameObject.Root == damage.GameObject.Root ? hit.HitPosition : world.PointToWorld( new Vector3( 0f, 33f, 22f ) );
		var local = world.PointToLocal( point );
		if ( kind >= 2 )
		{
			damage.SimulateHit( local, world.NormalToLocal( (to - from).Normal ), 0.1f, 30f, Vector3.Forward * 8f );
			Log.Info( $"[Backfire] scratch: simulated hit at local {local}, marks now {damage.marks.Count}" );
			return;
		}
		var markKind = kind == 0 ? (int)MarkKind.Scratch : (int)MarkKind.Scuff;
		if ( damage.PaintMarkDecals )
			damage.AddMark( markKind, local, world.NormalToLocal( (to - from).Normal ), Vector3.Forward, scale, damage.random.Next() );
		else
			damage.AddPaintMark( markKind, local, world.NormalToLocal( (to - from).Normal ), Vector3.Forward, scale, force, damage.random.Next() );
		Log.Info( $"[Backfire] scratch: decal marks {damage.marks.Count}; mark at local {local} (ray hit {hit.Hit} {(hit.GameObject.IsValid() ? hit.GameObject.Name : "-")})" );
	}

	[ConCmd( "backfire_crack_clear" )]
	public static void CrackClearCommand()
		=> Game.ActiveScene?.GetAllComponents<CarDamage>().FirstOrDefault()?.ClearGlass();

	/// <summary>Dev: <c>backfire_crack [pane] [scale]</c> puts one crack in the middle of a pane (0 = windscreen) and prints how many glass marks there are.</summary>
	[ConCmd( "backfire_crack" )]
	public static void CrackCommand( int pane = 0, float scale = 1.2f )
	{
		var damage = Game.ActiveScene?.GetAllComponents<CarDamage>().FirstOrDefault();
		if ( damage is null )
		{
			Log.Info( "[Backfire] crack: no car damage component" );
			return;
		}
		damage.DevCrack( pane, scale );
	}

	void DevCrack( int index, float scale )
	{
		if ( index < 0 || index >= panes.Count || !panes[index].IsValid() )
		{
			Log.Info( $"[Backfire] crack: pane {index} does not exist ({panes.Count} panes)" );
			return;
		}

		var pane = panes[index];
		var world = WorldTransform;
		var local = world.PointToLocal( pane.WorldPosition );
		var inward = world.NormalToLocal( -pane.WorldRotation.Forward );
		AddMark( (int)MarkKind.Crack, local, inward, world.NormalToLocal( pane.WorldRotation.Up ), scale, random.Next() );
		Log.Info( $"[Backfire] crack: pane {index} '{pane.GameObject.Parent?.Name}' at {pane.WorldPosition} facing {pane.WorldRotation.Forward}, glass marks now {glassMarks.Count}" );
	}

	/// <summary>New glass: all cracks and chips go.</summary>
	public void ReplaceGlass()
	{
		if ( IsProxy )
			return;
		ClearGlass();
	}

	// ---------------------------------------------------------------- impact effects

	/// <summary>The surface of whatever the car touched (the other side of the contact), "" when it has none.</summary>
	static string SurfaceOf( Collision collision )
	{
		try
		{
			return collision.Other.Shape?.Surface?.ResourceName ?? "";
		}
		catch
		{
			return "";
		}
	}

	/// <summary>Owner side: sends one impact to every machine, which each throw their own dust.</summary>
	void FxImpact( Vector3 worldPoint, Vector3 worldNormal, Vector3 slide, string surface, float speed, float amount )
	{
		if ( FxSystem.Quality <= 0 || !FxSurfaces.Dusty( surface ) )
			return;
		FxImpactAll( worldPoint, worldNormal, slide, surface, speed, amount );
	}

	[Rpc.Broadcast]
	void FxImpactAll( Vector3 worldPoint, Vector3 worldNormal, Vector3 slide, string surface, float speed, float amount )
	{
		var fx = FxSurfaces.Get( surface );
		if ( fx.Density <= 0f || speed < fx.MinImpactSpeed * 0.3f )
			return;

		// out of the surface, leaning into the slide: dust is carried on by the car's motion
		var normal = worldNormal.LengthSquared > 0.01f ? worldNormal.Normal : Vector3.Up;
		var dir = slide.LengthSquared > 100f ? Vector3.Lerp( normal, slide.Normal, 0.45f ).Normal : normal;
		FxSystem.Current?.Puff( worldPoint, dir, fx, speed, amount );
	}

	// ---------------------------------------------------------------- what every machine does

	[Rpc.Broadcast]
	void AddMark( int kind, Vector3 position, Vector3 inward, Vector3 along, float scale, int variant )
	{
		var set = (MarkKind)kind switch
		{
			MarkKind.Scratch => Scratches,
			MarkKind.Scuff => Scuffs,
			MarkKind.Crack => Cracks,
			_ => Chips,
		};
		var definition = set?.Where( d => d is not null ).ElementAtOrDefault( Math.Abs( variant ) % Math.Max( 1, set.Count ) );
		// glass is cracked by its own shader now (CarDamage.Glass, car_glass.shader): no decal
		if ( kind is (int)MarkKind.Crack or (int)MarkKind.Chip )
		{
			AddGlassCrack( kind == (int)MarkKind.Chip, position, inward, scale, variant );
			return;
		}

		Log.Info( $"[Backfire] damage: mark {(MarkKind)kind} at {position} scale {scale:F2} (variant {Math.Abs( variant ) % Math.Max( 1, set?.Count ?? 1 )}, {(definition is null ? "no definition" : "ok")})" );
		if ( definition is null )
			return;

		var glass = kind is (int)MarkKind.Crack or (int)MarkKind.Chip;
		var go = new GameObject( true, glass ? "Glass Crack" : "Paint Mark" );
		go.Flags |= GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.Enabled = Backfire.EnableGlassCracks || !glass;
		go.SetParent( GameObject, keepWorldPosition: false );
		if ( glass )
			go.Tags.Add( "glasscrack" );   // the environment probes leave it out, so the glass does not reflect its own cracks

		// the decal looks into the surface; its width runs along the slide (a scratch follows the movement)
		inward = inward.Normal;
		var side = along - inward * Vector3.Dot( along, inward );
		if ( side.LengthSquared < 0.0001f )
			side = MathF.Abs( inward.z ) < 0.9f ? Vector3.Up : Vector3.Forward;
		// a little into the car, so the decal box takes the car's skin and not the wall it scraped
		var depth = glass ? GlassMarkDepth : 4f;
		go.LocalPosition = position + inward * (glass ? GlassMarkOffset : depth * 0.35f);
		go.LocalRotation = Rotation.LookAt( inward, Vector3.Cross( inward, side.Normal ) );

		var decal = go.AddComponent<Decal>();
		decal.Decals = new List<DecalDefinition> { definition };
		decal.Rotation = (MarkKind)kind == MarkKind.Scratch ? 0f : (variant % 360);
		decal.Scale = scale;
		decal.Depth = depth;
		decal.SortLayer = glass ? 2u : 1u;
		// The glass is an outer and an inner shell with opposite normals: a crack fades with the angle to the surface normal,
		// so at full attenuation it stays on the shell that faces out and does not double on the inner one (car_glass.shader).
		if ( glass )
			decal.AttenuationAngle = 1f;

		var list = glass ? glassMarks : marks;
		list.Add( go );
		BumpExterior();
		var max = glass ? MaxGlassMarks : MaxMarks;
		while ( list.Count > max )
		{
			if ( list[0].IsValid() )
				list[0].Destroy();
			list.RemoveAt( 0 );
		}
	}

	[Rpc.Broadcast]
	void ClearGlass()
	{
		brokenPanes.Clear();
		paneCracks.Clear();
		glassCracks.Clear();
		glassCracksDirty = true;
		paneBend.Clear();
		UpdateBrokenGlass();
		foreach ( var go in glassMarks )
			if ( go.IsValid() )
				go.Destroy();
		glassMarks.Clear();
		BumpExterior();
	}

	/// <summary>Takes one dent off the car: its copies on the body, the panels, the shell pieces and the glass.</summary>
	void DestroyImprint( Imprint imprint )
	{
		if ( imprint.Body.IsValid() ) imprint.Body.Destroy();
		foreach ( var d in imprint.Panels.Values )
			if ( d.IsValid() )
				d.GameObject.Destroy();
		if ( imprint.Glass.IsValid() )
			imprint.Glass.GameObject.Destroy();
		foreach ( var d in imprint.Shells.Values )
			if ( d.IsValid() )
				d.GameObject.Destroy();
	}

	[Rpc.Broadcast]
	void ClearBody()
	{
		foreach ( var go in marks )
			if ( go.IsValid() )
				go.Destroy();
		marks.Clear();
		ClearPaintMarks();
		ClearDirt();
		ClearRepairPatches();
		foreach ( var imprint in imprints )
			DestroyImprint( imprint );
		imprints.Clear();
		if ( hoodBow.IsValid() )
			hoodBow.GameObject.Destroy();
		hoodBow = null;
		MoveFixtures();
		BumpExterior();
	}

	[Rpc.Broadcast]
	void AddImprint( Vector3 point, Vector3 inward, Vector3 push, float yMin, float yMax, float zMin, float zMax, float depth, float reach, bool critical )
	{
		if ( MaxDents <= 0 || depth <= 0.05f )
			return;

		inward = inward.Normal;
		push = push.LengthSquared > 0.01f ? push.Normal : inward;
		// Along the flat cabin doors/A-pillars, a post corner can report an angled normal that twists the deformer box
		// diagonally into the dashboard bulkhead; keep side cabin imprints perpendicular to the door skin.
		if ( MathF.Abs( point.y ) > 22f && point.x >= 6f && point.x <= 33f && MathF.Abs( inward.y ) > 0.45f )
			inward = new Vector3( 0f, -MathF.Sign( point.y ), 0f );
		var frame = FrameOf( inward );
		var cap = critical ? TotalDentDepth : MathF.Max( MaxDentDepth, inward.x < -0.6f ? FrontFoldDepth : 0f );

		// a hit on top of an old imprint from the same side widens and deepens that one instead of stacking a new one
		Imprint merge = null;
		var best = float.MaxValue;
		foreach ( var old in imprints )
		{
			if ( Vector3.Dot( old.Frame.Forward, inward ) < 0.8f )
				continue;
			var rel = old.Frame.Inverse * (point - old.Point);
			var gap = MathF.Max( 0f, MathF.Max( old.YMin - (rel.y + yMax), (rel.y + yMin) - old.YMax ) ) + MathF.Max( 0f, MathF.Max( old.ZMin - (rel.z + zMax), (rel.z + zMin) - old.ZMax ) );
			if ( gap < 4f && gap < best )
			{
				best = gap;
				merge = old;
			}
		}
		if ( merge is null && imprints.Count >= MaxDents )
			merge = imprints.OrderBy( i => (i.Point - point).LengthSquared ).First();
		if ( critical && imprints.Count < MaxDents + 4 )
			merge = null; // the wreck's own fold, so it can grow in front of the camera

		if ( merge is not null )
		{
			var rel = merge.Frame.Inverse * (point - merge.Point);
			merge.YMin = MathF.Min( merge.YMin, rel.y + yMin );
			merge.YMax = MathF.Max( merge.YMax, rel.y + yMax );
			merge.ZMin = MathF.Min( merge.ZMin, rel.z + zMin );
			merge.ZMax = MathF.Max( merge.ZMax, rel.z + zMax );
			merge.Critical |= critical;
			var limit = merge.Critical ? TotalDentDepth : cap;
			merge.Depth = MathF.Min( MathF.Max( limit, merge.Depth ), MathF.Max( merge.Depth, depth ) + 0.5f * MathF.Min( merge.Depth, depth ) );
			merge.Reach = MathF.Max( merge.Reach, reach );
			merge.Push = (merge.Push + push * MathF.Max( 0.2f, depth / MathF.Max( 0.1f, merge.Depth ) )).Normal;
			Shape( merge );
		}
		else
		{
			var imprint = new Imprint
			{
				Point = point, Frame = frame, YMin = yMin, YMax = yMax, ZMin = zMin, ZMax = zMax,
				Depth = MathF.Min( cap, depth ), Reach = reach, Critical = critical, Push = push,
			};
			imprint.Body = MakeDeformer( GameObject, imprint, out imprint.BodyDeformer );
			imprints.Add( imprint );
			Shape( imprint );
			if ( critical )
			{
				// the body folds over the cinematic's fold time instead of jumping to its end shape
				imprint.Growing = true;
				imprint.Grown = 0;
				SetWeight( imprint, 0f );
			}
		}

		ShapeHoodBow();
		MoveFixtures();
		BumpExterior();

		// the owner decides what the new shape does to the glass; cracks and breaks go out to everyone from there
		if ( !IsProxy )
			BendGlass();
	}

	GameObject MakeDeformer( GameObject owner, Imprint imprint, out ModelDeformer deformer )
	{
		var go = new GameObject( true, "Imprint" );
		go.Flags |= GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.SetParent( owner, keepWorldPosition: false );
		go.LocalPosition = imprint.Point;
		go.LocalRotation = imprint.Frame;
		deformer = go.AddComponent<ModelDeformer>();
		deformer.Operation = ModelDeformer.OperationType.Transform;
		deformer.TransformBlend = 1f; // full in the middle of the footprint, nothing at its edges: no cut lines
		deformer.Weight = 1f;
		// the fold shears the box, and the engine's TransformFrame rescales the vertex normal by the cofactor of that
		// Jacobian: with the default Accurate mode a shear steep enough to push det(J) through zero turned the paint
		// inside out on the shaded flank. Smooth shading spreads the frame over a neighbourhood instead
		deformer.NormalMode = ModelDeformer.NormalModeType.Smooth;
		deformer.NormalSmoothingRadius = 3.5f;
		return go;
	}

	/// <summary>
	/// How much of its reach a fold may take (55%, the metal keeps >= 0.45 of it): deeper than that the box's own
	/// compression plus any shear at all turns the vertex map's Jacobian determinant negative and the paint normal flips.
	/// </summary>
	const float MaxFoldFraction = 0.55f;

	/// <summary>The shape of an imprint's box, in its frame: x from outside the car to the end of the fold.</summary>
	const float OutsideReach = 24f;

	/// <summary>
	/// How far the fold reaches up and down from the contact, car space. A hit anywhere on the shell buckles its whole
	/// height (the bonnet, the wings, the belt line all fold with the nose); a low hit never reaches over the roof.
	/// </summary>
	const float FoldHeight = 24f;

	void BoxOf( Imprint i, out BBox box, out Vector3 scale, out Vector3 translation )
	{
		var marginY = MathF.Max( 6f, 0.5f * (i.YMax - i.YMin) ) + i.Depth * 0.5f;
		// the fold spans the height of the shell, not a band around the contact: with the height fade biting inside the
		// car the bonnet sat halfway up the box and got 0.57 of the nose's fold - it lagged behind the bumper and the
		// wings instead of folding with them
		var marginZ = MathF.Max( FoldHeight, 0.4f * (i.ZMax - i.ZMin) ) + i.Depth * 0.5f;
		var reach = MathF.Max( i.Reach, i.Depth + 2f );
		box = new BBox( new Vector3( -OutsideReach, i.YMin - marginY, i.ZMin - marginZ ), new Vector3( reach, i.YMax + marginY, i.ZMax + marginZ ) );

		// folds the box along x towards its inner face: the surface (x = 0) goes in by Depth, the inner face stays
		// the fold may never take more than MaxFoldFraction of the reach, see there
		var effDepth = MathF.Min( i.Depth, reach * MaxFoldFraction );
		var keep = MathF.Max( 0.45f, 1f - effDepth / reach );
		var centre = (reach - OutsideReach) * 0.5f;
		scale = new Vector3( keep, 1f, 1f );

		// the direction of the hit: an oblique hit also shoves the metal sideways (or up/down) as it pushes it in, so the
		// imprint leans the way the obstacle came instead of being a straight poke along the normal
		var p = i.Frame.Inverse * i.Push;
		var into = MathF.Max( 0.25f, p.x );
		// a wreck's deep fold leans far less: at 1.5 x its depth the whole side of the car slid off like a blade.
		// Either way the lean is bounded by the depth (it must not outrun the compression) and by the box's own fade
		// band (it must not outrun the gradient the shading frame is solved over): past either, det(J) of the vertex map
		// crosses zero, the cofactor that TransformFrame multiplies the normal by goes negative, and the panel shades
		// with its normal flipped - sunlit on the shaded flank, black on the lit one
		var fadeWidth = FadeWidth( box );
		var maxShear = MathF.Min( effDepth * (i.Critical ? 0.5f : 0.85f), fadeWidth * 0.30f );
		var side = Math.Clamp( i.Depth * p.y / into, -maxShear, maxShear );
		var lift = Math.Clamp( i.Depth * p.z / into, -maxShear, maxShear );
		var shove = ClampShove( fadeWidth, side, lift );
		translation = new Vector3( (1f - keep) * (reach - centre), shove.y, shove.z );
	}

	/// <summary>Half the shortest side of a box: the width of the band its influence ramps over at each edge.</summary>
	static float FadeWidth( BBox box ) => 0.5f * MathF.Min( box.Size.x, MathF.Min( box.Size.y, box.Size.z ) );

	/// <summary>
	/// Caps a lateral / vertical shove against the fade band of the box it happens in. The engine's DeformationVolume
	/// adds <c>delta * influenceGradient</c>, so a shove steeper than the band's own gradient drives the vertex map's
	/// Jacobian determinant negative; <c>Deformation::TransformFrame</c> then multiplies the vertex normal by
	/// <c>det(J) * (J^-1)^T</c>, i.e. by a negative cofactor, and the surface shades with its normal flipped 180
	/// degrees. Keeping each axis and the diagonal pair well under the band width keeps det(J) strictly positive.
	/// </summary>
	static Vector3 ClampShove( float fade, float y, float z )
	{
		var limit = fade * 0.30f;
		y = Math.Clamp( y, -limit, limit );
		z = Math.Clamp( z, -limit, limit );

		// a diagonal shove adds both clamped axes, so the pair is capped as a vector as well
		var cap = fade * 0.35f;
		var len = MathF.Sqrt( y * y + z * z );
		if ( len > cap && len > 0.0001f )
		{
			var k = cap / len;
			y *= k;
			z *= k;
		}

		return new Vector3( 0f, y, z );
	}

	void Shape( Imprint i )
	{
		BoxOf( i, out var box, out var scale, out var translation );

		// every panel the imprint's box reaches bends with it (the box only grows, so copies are only ever added)
		var reach = BBox.FromPoints( box.Corners.Select( c => i.Point + i.Frame * c ) );
		foreach ( var part in parts )
		{
			if ( !part.IsValid() || i.Panels.ContainsKey( part ) )
				continue;
			var b = part.Bounds;
			if ( b.Size.LengthSquared < 0.01f || !reach.Overlaps( b ) )
				continue;

			// a part that has left the car has its renderer off, and a deformer without a renderer above it resolves its
			// target up to the body: its copy folded the same dent into the shell a second time
			if ( part.State == BodyPartState.Lost )
				continue;

			// a lamp glass is a rigid piece, not a sheet of metal: warped by the fold it looked like melted plastic
			// stuck in a crumpled nose. It rides the body as a whole instead (MoveFixtures) - no deformer of its own.
			if ( part.BreaksInPlace )
				continue;
			MakeDeformer( part.GameObject, i, out var copy );
			i.Panels[part] = copy;
		}

		// shell pieces (the lip) take the same fold as the body they are bolted to
		foreach ( var r in shell )
		{
			if ( !r.IsValid() || i.Shells.ContainsKey( r ) )
				continue;
			var b = r.Model?.Bounds ?? default;
			if ( b.Size.LengthSquared < 0.01f || !reach.Overlaps( b ) )
				continue;
			MakeDeformer( r.GameObject, i, out var copy );
			i.Shells[r] = copy;
		}

		// the glass is its own model too, and bends with the frame it sits in
		var glass = GlassRenderer();
		if ( !i.Glass.IsValid() && glass.IsValid() && glass.Model is not null && reach.Overlaps( glass.Model.Bounds ) )
			MakeDeformer( glass.GameObject, i, out i.Glass );

		foreach ( var d in i.Panels.Values.Append( i.Glass ).Concat( i.Shells.Values ) )
		{
			if ( !d.IsValid() )
				continue;
			d.SceneVolume = new SceneVolume { Type = SceneVolume.VolumeTypes.Box, Box = box };
			d.ScaleFactor = scale;
			d.Translation = translation;
		}

		if ( i.BodyDeformer.IsValid() )
		{
			ClipBodyOutOfDashboard( i, box, scale, translation, out var bodyBox, out var bodyScale, out var bodyTrans, out var bodyActive );
			i.BodyDeformer.Enabled = bodyActive;
			if ( bodyActive )
			{
				i.BodyDeformer.SceneVolume = new SceneVolume { Type = SceneVolume.VolumeTypes.Box, Box = bodyBox };
				i.BodyDeformer.ScaleFactor = bodyScale;
				i.BodyDeformer.Translation = bodyTrans;
			}
		}
	}

	/// <summary>
	/// Keeps <see cref="Imprint.BodyDeformer"/> out of <see cref="DashboardKeepOut"/>: <c>golf_gti_fullmodel</c> welds the
	/// dashboard backing triangles from door to door (|y| up to 24.6), so pulling one outer corner of the dash swings the
	/// backing mesh in front of both gauge dials. Separate exterior panels keep the full box.
	/// </summary>
	static void ClipBodyOutOfDashboard( Imprint i, BBox box, Vector3 scale, Vector3 translation,
		out BBox bodyBox, out Vector3 bodyScale, out Vector3 bodyTrans, out bool active )
	{
		bodyBox = box;
		bodyScale = scale;
		bodyTrans = translation;
		active = true;

		var dashInFrame = BBox.FromPoints( DashboardKeepOut.Corners.Select( c => i.Frame.Inverse * (c - i.Point) ) );
		if ( !bodyBox.Overlaps( dashInFrame ) )
			return;

		// Primary cut: stop inward reach before the dashboard bulkhead / cabin side wall.
		var maxReach = dashInFrame.Mins.x - 0.25f;
		if ( maxReach >= 0.6f )
		{
			// the depth never eats more than 55% of the reach (keep >= 0.45): at 75% the box's own compression plus the
			// un-clamped shear took the Jacobian determinant through zero and the clipped body's paint normals flipped
			var clippedDepth = MathF.Min( i.Depth, maxReach * 0.55f );
			var keep = 1f - clippedDepth / maxReach;
			var centre = (maxReach - OutsideReach) * 0.5f;
			bodyBox = new BBox( new Vector3( bodyBox.Mins.x, bodyBox.Mins.y, bodyBox.Mins.z ),
				new Vector3( maxReach, bodyBox.Maxs.y, bodyBox.Maxs.z ) );
			bodyScale = new Vector3( keep, 1f, 1f );
			var shearFade = Math.Clamp( (maxReach - 2.5f) / 4f, 0f, 1f );

			// the clipped box is shorter than the imprint's, so its fade band is shorter too: cap the shear on the shape
			// that is actually deformed, not on the one it was taken from
			var shear = ClampShove( FadeWidth( bodyBox ), translation.y * shearFade, translation.z * shearFade );
			bodyTrans = new Vector3( (1f - keep) * (maxReach - centre), shear.y, shear.z );
			return;
		}

		// Secondary cut: trim laterally / vertically along whichever face leaves the largest remaining imprint slab.
		float cutYHi = dashInFrame.Mins.y - 0.25f - bodyBox.Mins.y;
		float cutYLo = bodyBox.Maxs.y - (dashInFrame.Maxs.y + 0.25f);
		float cutZHi = dashInFrame.Mins.z - 0.25f - bodyBox.Mins.z;
		float cutZLo = bodyBox.Maxs.z - (dashInFrame.Maxs.z + 0.25f);
		float best = MathF.Max( MathF.Max( cutYHi, cutYLo ), MathF.Max( cutZHi, cutZLo ) );
		if ( best < 1f )
		{
			active = false;
			return;
		}

		if ( best == cutYHi )
			bodyBox = new BBox( bodyBox.Mins, new Vector3( bodyBox.Maxs.x, dashInFrame.Mins.y - 0.25f, bodyBox.Maxs.z ) );
		else if ( best == cutYLo )
			bodyBox = new BBox( new Vector3( bodyBox.Mins.x, dashInFrame.Maxs.y + 0.25f, bodyBox.Mins.z ), bodyBox.Maxs );
		else if ( best == cutZHi )
			bodyBox = new BBox( bodyBox.Mins, new Vector3( bodyBox.Maxs.x, bodyBox.Maxs.y, dashInFrame.Mins.z - 0.25f ) );
		else
			bodyBox = new BBox( new Vector3( bodyBox.Mins.x, bodyBox.Mins.y, dashInFrame.Maxs.z + 0.25f ), bodyBox.Maxs );

		// the trimmed box fades over a shorter band than the full one: cap the shear again on what is actually left,
		// or the cut alone can flip this box's paint normals the way the un-clipped shear did
		var capped = ClampShove( FadeWidth( bodyBox ), bodyTrans.y, bodyTrans.z );
		bodyTrans = new Vector3( bodyTrans.x, capped.y, capped.z );
	}

	/// <summary>
	/// Mutes the copies of a part that left the car (and turns them back on when it is bolted on again): with the part's
	/// renderer off a live copy resolves its target up to the body and folds the same dent into the shell twice.
	/// </summary>
	internal void SetPartCopies( CarBodyPart part, bool on )
	{
		foreach ( var i in imprints )
			if ( i.Panels.TryGetValue( part, out var d ) && d.IsValid() )
				d.Enabled = on;
	}

	static void SetWeight( Imprint i, float weight )
	{
		i.Weight = weight;
		foreach ( var d in i.Panels.Values.Prepend( i.BodyDeformer ).Append( i.Glass ).Concat( i.Shells.Values ) )
			if ( d.IsValid() )
				d.Weight = weight;
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor )
			return;

		var fold = GetComponent<WreckCinematic>()?.FoldSeconds ?? 1.5f;
		var grew = false;
		foreach ( var i in imprints )
		{
			if ( !i.Growing )
				continue;
			var t = Math.Clamp( (float)i.Grown / MathF.Max( 0.05f, fold ), 0f, 1f );
			SetWeight( i, 1f - (1f - t) * (1f - t) * (1f - t) ); // fast, then settling: metal giving way
			grew = true;
			if ( t >= 1f )
				i.Growing = false;
		}

		// the rigid pieces ride the fold at whatever of it is in this frame, exactly as the metal and the copies do
		if ( grew )
		{
			ShapeHoodBow();
			MoveFixtures();
		}
	}

	/// <summary>
	/// How far an imprint moves a point (car space), the way the deformer does it, roughly: for the rigid pieces (which have
	/// no copy of their own), the bend of the glass and the rest pose of the paint.
	/// </summary>
	Vector3 Displacement( Imprint i, Vector3 at )
	{
		BoxOf( i, out var box, out var scale, out var translation );
		var q = i.Frame.Inverse * (at - i.Point);
		if ( !box.Contains( q ) )
			return Vector3.Zero;

		var half = box.Size * 0.5f;
		var smallest = MathF.Max( 0.5f, MathF.Min( half.x, MathF.Min( half.y, half.z ) ) );
		var edge = MathF.Min( MathF.Min( q.x - box.Mins.x, box.Maxs.x - q.x ), MathF.Min( MathF.Min( q.y - box.Mins.y, box.Maxs.y - q.y ), MathF.Min( q.z - box.Mins.z, box.Maxs.z - q.z ) ) );
		var weight = Math.Clamp( edge / smallest, 0f, 1f );
		var cx = box.Center.x;
		var moved = cx + scale.x * (q.x - cx) + translation.x;
		return i.Frame * new Vector3( moved - q.x, translation.y, translation.z ) * weight;
	}

	/// <summary>
	/// How far the metal at a point (car space) has moved: every imprint's fold summed, each at its own weight. A dent is
	/// there at once; the fold of a wrecking hit arrives over the cinematic, so the same point is read again while it grows.
	/// </summary>
	Vector3 MetalShift( Vector3 at )
	{
		var shift = Vector3.Zero;
		foreach ( var i in imprints )
			shift += Displacement( i, at ) * Math.Clamp( i.Weight, 0f, 1f );
		return shift;
	}

	/// <summary>
	/// Rigid pieces - a lamp glass - are not bent by the fold, they are carried by it: each one moves with the metal at its
	/// own middle, summed over every imprint. Everything else is a sheet and gets its own copy of the fold
	/// (<see cref="Shape"/>), which needs no offset at all.
	///
	/// A lamp used to ride on the imprint that happened to hold it, at its final depth, from the first frame - so when a
	/// wreck folded the nose over the cinematic the lamp stood in the air ahead of the metal for the whole shot, and a
	/// second dent anywhere near it was ignored outright.
	/// </summary>
	void MoveFixtures()
	{
		foreach ( var part in parts )
		{
			if ( !part.IsValid() || !part.BreaksInPlace )
				continue;

			// the middle and the corners: a lamp that only the edge of a fold catches moves by less than one in its middle
			var bounds = part.Bounds;
			if ( bounds.Size.LengthSquared < 0.01f )
				continue;

			var shift = MetalShift( bounds.Center );
			var count = 1;
			foreach ( var corner in bounds.Corners )
			{
				shift += MetalShift( corner );
				count++;
			}
			part.CrushOffset = shift / count;
		}
	}

	ModelDeformer hoodBow;

	/// <summary>A nose folded back pushes the hood up into a bow in the middle.</summary>
	void ShapeHoodBow()
	{
		var hood = parts.FirstOrDefault( x => x.IsValid() && x.Motion == LooseMotion.Hood );
		if ( !hood.IsValid() )
			return;

		// the fold the dents themselves were capped at (BoxOf), so the bow can never outrun the nose it sits on
		var fold = imprints
			.Where( i => i.Frame.Forward.x < -0.6f )
			.Select( i => MathF.Min( i.Depth, MathF.Max( i.Reach, i.Depth + 2f ) * MaxFoldFraction ) * i.Weight )
			.DefaultIfEmpty( 0f )
			.Max();
		var bounds = hood.Bounds;
		var hoodRadius = MathF.Max( 10f, MathF.Max( bounds.Size.x, bounds.Size.y ) * 0.7f );
		// a bow that lifts the hood by more than half its own size reads as the hood coming off, not folding
		var lift = MathF.Min( fold * HoodBuckle, 0.5f * hoodRadius );
		if ( lift < 0.3f )
		{
			if ( hoodBow.IsValid() )
				hoodBow.Enabled = false;
			return;
		}

		if ( !hoodBow.IsValid() )
		{
			var go = new GameObject( true, "Hood Bow" );
			go.Flags |= GameObjectFlags.NotSaved;
			go.NetworkMode = NetworkMode.Never;
			go.SetParent( hood.GameObject, keepWorldPosition: false );
			var b = bounds;
			go.LocalPosition = new Vector3( b.Center.x, b.Center.y, b.Maxs.z );
			hoodBow = go.AddComponent<ModelDeformer>();
			hoodBow.Operation = ModelDeformer.OperationType.Transform;
			hoodBow.TransformBlend = 1f;
			hoodBow.Weight = 1f;
			// the bow moves the hood in z only, but it is still a deformation volume: smooth its shading frame too, a
			// touch wider than the folds because the hood is one big sheet
			hoodBow.NormalMode = ModelDeformer.NormalModeType.Smooth;
			hoodBow.NormalSmoothingRadius = 4f;
			hoodBow.Priority = 10; // on the folded hood
			hoodBow.SceneVolume = new SceneVolume { Type = SceneVolume.VolumeTypes.Sphere, Sphere = new Sphere( Vector3.Zero, hoodRadius ) };
		}
		hoodBow.Enabled = true;
		hoodBow.Translation = new Vector3( 0f, 0f, lift );
	}

	[Rpc.Broadcast]
	void SetPartState( int index, int state, Vector3 from, Vector3 kick, Vector3 spin = default )
	{
		if ( index < 0 || index >= parts.Count || !parts[index].IsValid() )
			return;

		parts[index].SetState( (BodyPartState)state, from, kick, spin );
		BumpExterior();
	}
}
