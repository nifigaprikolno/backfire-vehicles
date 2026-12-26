using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// One finished style award, exposed for the HUD to pick up.
/// </summary>
public class StyleEvent
{
	public string Label;
	public int Points;
	public TimeSince Age;

	/// <summary>Monotonic id - lets the HUD tell which events it has already queued for display.</summary>
	public int Sequence;
}

/// <summary>
/// NFS-style driving score. Watches the player's <see cref="Car"/> every fixed step and awards
/// points for: NEAR MISS (passing close by a traffic car without touching it), CLEAN SECTION
/// (reaching the next <see cref="CarStyleCheckpoint"/> without any collision since the previous
/// one), J-TURN (reversing, whipping the nose around, driving off forward), DONUT (each full
/// circle of tight throttle-on rotation), and three continuous streams - DRAFT (tucked in close
/// behind another moving car at speed), DRIFT (<see cref="Car.IsDrifting"/>, which also kicks off
/// with a flat <see cref="DriftInitialPoints"/> bonus), and AIRTIME (continuously airborne past
/// <see cref="AirtimeMinSeconds"/>, also with its own flat <see cref="AirtimeInitialPoints"/>
/// bonus) - which accrue points per second while held and post a summary entry when the streak
/// ends.
/// <see cref="CarStyleHud"/> renders the total and the event feed.
/// </summary>
[Title( "Car Style Points" )]
[Category( "Physics" )]
[Icon( "stars" )]
public class CarStylePoints : Component
{
	/// <summary>The car being scored. Left unset, finds the first non-AI car in the scene.</summary>
	[Property] public Car Car { get; set; }

	[Property, Group( "Points" )] public int NearMissPoints { get; set; } = 150;
	[Property, Group( "Points" )] public int JTurnPoints { get; set; } = 250;
	[Property, Group( "Points" )] public int DonutPoints { get; set; } = 100;

	/// <summary>Flat bonus awarded the instant a drift begins, before the per-second rate below starts accruing.</summary>
	[Property, Group( "Points" )] public int DriftInitialPoints { get; set; } = 50;

	[Property, Group( "Points" )] public float DriftPointsPerSecond { get; set; } = 100f;
	/// <summary>
	/// Cut 60 -> 25 the moment drafting also started paying in SPEED (Car.DraftDragReduction): the tow
	/// was being paid for twice, and per second it rivalled a hard drift while asking for nothing but a
	/// straight line. Chasing in someone's wake is still correct racecraft and still earns - just not
	/// more than committing to an angle.
	/// </summary>
	[Property, Group( "Points" )] public float DraftPointsPerSecond { get; set; } = 25f;

	/// <summary>Flat bonus awarded the instant continuous airtime scoring kicks in (after <see cref="AirtimeMinSeconds"/> airborne), before the per-second rate starts accruing.</summary>
	[Property, Group( "Points" )] public int AirtimeInitialPoints { get; set; } = 50;

	/// <summary>Raised 50 -> 80: air is rare, map-dependent and impossible to back out of once committed.</summary>
	[Property, Group( "Points" )] public float AirtimePointsPerSecond { get; set; } = 80f;

	/// <summary>How long the car must be continuously airborne before airtime starts scoring at all - a normal suspension bounce or a crest shouldn't count as a jump.</summary>
	[Property, Group( "Points" )] public float AirtimeMinSeconds { get; set; } = 0.35f;

	/// <summary>After any mid-air collision, airtime stops accruing for this many seconds before resuming (if the car is still up) - long enough that clipping traffic doesn't read as free stunt points, short enough that a jump which grazes something in passing keeps counting once it settles. Points already earned before the collision are kept, not refunded.</summary>
	[Property, Group( "Points" )] public float AirtimeCollisionPauseSeconds { get; set; } = 1f;

	/// <summary>Sideways clearance (units) on EACH side of the player that counts as a near miss -
	/// a fixed 50-unit gap, not scaled by either car's actual width. The centre-to-centre trigger
	/// distance is 2x this.</summary>
	[Property, Group( "Near Miss" )] public float NearMissClearance { get; set; } = 50f;

	/// <summary>Minimum player speed (km/h) for a close pass to count - crawling past parked traffic isn't a stunt.</summary>
	[Property, Group( "Near Miss" )] public float NearMissMinSpeedKmh { get; set; } = 60f;

	/// <summary>Each successful evasion raises the next near miss's payout by another x1, up to this cap - colliding with a traffic car resets the streak to x1.</summary>
	[Property, Group( "Near Miss" )] public int NearMissMaxMultiplier { get; set; } = 5;

	/// <summary>Current near-miss streak multiplier (x1 to <see cref="NearMissMaxMultiplier"/>).</summary>
	public int NearMissMultiplier { get; private set; } = 1;

	/// <summary>Minimum reversing speed (units/sec) that arms a J-turn, and the forward speed that completes one.</summary>
	[Property, Group( "J-Turn" )] public float JTurnSpeedThreshold { get; set; } = 150f;

	/// <summary>The nose must swing at least this far around (degrees) between reversing and driving off forward.</summary>
	[Property, Group( "J-Turn" )] public float JTurnMinAngle { get; set; } = 120f;

	/// <summary>The whole maneuver must finish within this many seconds of the reverse phase starting.</summary>
	[Property, Group( "J-Turn" )] public float JTurnWindow { get; set; } = 4f;

	/// <summary>Yaw rate (rad/sec) that counts as spinning a donut while under throttle.</summary>
	[Property, Group( "Donut" )] public float DonutMinYawRate { get; set; } = 1.2f;

	/// <summary>Above this speed (units/sec) rotation is cornering, not a donut. 520 u/s ≈ 48 km/h at true engine scale.</summary>
	[Property, Group( "Donut" )] public float DonutMaxSpeed { get; set; } = 520f;

	/// <summary>Furthest behind another car (units) that still counts as drafting.</summary>
	// Tightened 21% (1080 -> 853) - the draft was crediting a tow from further back than it reads
	// on screen, where you are plainly in clean air.
	[Property, Group( "Draft" )] public float DraftMaxDistance { get; set; } = 853f;

	/// <summary>Minimum player speed (km/h) for the slipstream to matter.</summary>
	[Property, Group( "Draft" )] public float DraftMinSpeedKmh { get; set; } = 80f;

	/// <summary>How tightly the player must be lined up behind the car ahead, in degrees off the velocity direction.</summary>
	[Property, Group( "Draft" )] public float DraftMaxAngle { get; set; } = 15f;

	/// <summary>Seconds for the drag saving to build up (and bleed away) as the car enters or leaves the wake - see Car.DraftDragReduction.</summary>
	[Property, Group( "Draft" ), Range( 0.1f, 2f )] public float DraftBuildSeconds { get; set; } = 0.6f;

	/// <summary>How long a finished award stays available in <see cref="RecentEvents"/> for the HUD to pick up, in seconds.</summary>
	[Property, Group( "Feed" )] public float EventFadeSeconds { get; set; } = 4f;

	/// <summary>Running total, whole points.</summary>
	public int TotalPoints => (int)totalPoints;

	/// <summary>
	/// Bank the current total and start again from zero. The library does not decide WHEN this
	/// happens - a game that pays style out per race calls it after the payout, one that treats
	/// style as a career score never calls it at all. Returns what was cleared, so the caller can
	/// use it as read-and-reset in a single step.
	/// </summary>
	public int TakeTotal()
	{
		var banked = (int)totalPoints;
		totalPoints = 0f;
		return banked;
	}

	/// <summary>Points accrued by the drift currently in progress - 0 when not drifting.</summary>
	public int ActiveDriftPoints => (int)driftAccumulator;

	/// <summary>Points accrued by the draft currently in progress - 0 when not drafting.</summary>
	public int ActiveDraftPoints => (int)draftAccumulator;

	/// <summary>Points accrued by the airtime streak currently in progress - 0 when grounded or under <see cref="AirtimeMinSeconds"/> into a jump.</summary>
	public int ActiveAirtimePoints => (int)airtimeAccumulator;

	/// <summary>Finished awards, newest last, pruned after <see cref="EventFadeSeconds"/>.</summary>
	public IReadOnlyList<StyleEvent> RecentEvents => recentEvents;

	float totalPoints;
	readonly List<StyleEvent> recentEvents = new();

	// Near miss - per-traffic-car pass state.
	class NearMissTrack
	{
		public bool Inside;
		public TimeSince Entered;
	}

	readonly Dictionary<Car, NearMissTrack> nearMissTracks = new();
	List<Car> otherCars = new();
	TimeSince sinceCarListRefresh = 999f;

	// Clean sectors, marker-driven (free roam - the race feeds the same award from its stint gates).
	List<CarStyleCheckpoint> checkpoints = new();
	readonly Dictionary<CarStyleCheckpoint, TimeSince> checkpointLastPass = new();
	TimeSince sinceLastCheckpoint;
	TimeSince sinceRaceSector = 999f;
	bool hasPassedCheckpoint;

	// J-turn.
	bool jTurnArmed;
	float jTurnYawAccum;
	float jTurnTimer;

	// Donut.
	float donutYawAccum;
	float donutBreakTimer;

	// Continuous streaks.
	float driftAccumulator;
	float driftEndTimer;
	bool wasDrifting;
	float draftAccumulator;
	float draftEndTimer;
	float airtimeAccumulator;
	float airtimeEndTimer;
	float airborneTimer;
	bool wasAirtimeScoring;
	float airtimeCollisionPause;

	protected override void OnFixedUpdate()
	{
		if ( Car is null || !Car.IsValid() )
			Car = Scene.GetAllComponents<Car>().FirstOrDefault( c => !c.IsAiControlled );

		if ( Car is null )
			return;

		PruneFeed();

		// No scoring while nobody's driving (parked, or the player is out walking around) - but
		// still let an in-progress streak finalize so its feed entry isn't swallowed.
		if ( !Car.IsPlayerControlled )
		{
			UpdateDrift( false );
			UpdateDraft( false );
			UpdateAirtime( true );
			return;
		}

		if ( sinceCarListRefresh > 1f )
		{
			// Traffic spawns/despawns rarely - no need to rescan the whole scene every step.
			otherCars.Clear();
			foreach ( var c in Scene.GetAllComponents<Car>() )
				if ( c != Car ) otherCars.Add( c );
			checkpoints.Clear();
			foreach ( var cp in Scene.GetAllComponents<CarStyleCheckpoint>() )
				checkpoints.Add( cp );
			sinceCarListRefresh = 0f;
		}

		var velocity = Car.Rigidbody?.Velocity ?? Vector3.Zero;
		var forwardSpeed = Vector3.Dot( velocity, Car.WorldRotation.Forward );
		var yawRate = Car.Rigidbody?.AngularVelocity.z ?? 0f;

		UpdateNearMiss();
		UpdateCleanSections();
		UpdateJTurn( forwardSpeed, yawRate );
		UpdateDonut( forwardSpeed, yawRate );
		// IsDrifting already encapsulates groundedness (with its own flicker grace) - re-ANDing raw
		// IsGrounded here reintroduced single-step wheel-lift flicker into the scoring stream.
		UpdateDrift( Car.IsDrifting );
		UpdateOvertakes( forwardSpeed );
		var drafting = IsDraftingNow( velocity );
		UpdateDraft( drafting );
		UpdateSlipstreamContrails( drafting );

		// ...and the physical half of the tow. Eased both ways over DraftBuildSeconds so slipping in and
		// out of the wake is a swell of speed rather than a switch.
		if ( Car.IsValid() )
			Car.DraftAmount = MathX.Approach( Car.DraftAmount, drafting ? 1f : 0f,
				Time.Delta / MathF.Max( 0.05f, DraftBuildSeconds ) );
		UpdateAirtime( Car.IsGrounded );
	}

	/// <summary>
	/// A pass "opens" when the player gets within <see cref="NearMissDistance"/> of a traffic car at
	/// speed, and pays out when they've pulled clearly away again - checking at the exit, not the
	/// entry, so a pass that ends in a collision (TimeSinceCollision younger than the pass) awards
	/// nothing. No cooldown needed: the same car can't be re-entered without first exiting.
	/// Each successful evasion raises the streak multiplier one step (to x<see cref="NearMissMaxMultiplier"/>);
	/// touching a traffic car - anywhere, not just mid-pass - resets it to x1.
	/// </summary>
	void UpdateNearMiss()
	{
		if ( Car.TimeSinceCarCollision < 0.1f )
			NearMissMultiplier = 1;

		foreach ( var other in otherCars )
		{
			if ( !other.IsValid() )
				continue;

			// only MOVING traffic counts - the roadside parked rows (hundreds of Car rigs at
			// ~5 m spacing) would otherwise pay out like a slot machine on every drive-past
			if ( other.Speed < 150f )
				continue;

			if ( !nearMissTracks.TryGetValue( other, out var track ) )
			{
				track = new NearMissTrack();
				nearMissTracks[other] = track;
			}

			var distance = Car.WorldPosition.Distance( other.WorldPosition );

			// centre-to-centre trigger: a flat 50-unit gap on each side, regardless of either
			// car's actual width.
			var triggerDistance = NearMissClearance * 2f;

			if ( !track.Inside )
			{
				if ( distance < triggerDistance && Car.SpeedKmh > NearMissMinSpeedKmh )
				{
					track.Inside = true;
					track.Entered = 0f;
				}
			}
			else if ( distance > triggerDistance * 1.6f )
			{
				track.Inside = false;

				if ( Car.TimeSinceCollision > track.Entered )
				{
					var label = NearMissMultiplier > 1 ? $"NEAR MISS x{NearMissMultiplier}" : "NEAR MISS";
					Award( label, NearMissPoints * NearMissMultiplier );
					NearMissMultiplier = Math.Min( NearMissMultiplier + 1, NearMissMaxMultiplier );
				}
			}
		}
	}

	/// <summary>
	/// Clean driving pays out per checkpoint-to-checkpoint section: reaching any checkpoint with no
	/// collision since the PREVIOUS one awards the bonus. The first checkpoint of a run just opens
	/// the first section. A per-checkpoint re-pass cooldown stops idling inside one from re-firing.
	/// </summary>
	/// <summary>
	/// Points for clearing one sector - gate to gate with no contact. Was two separate mechanics
	/// (CLEAN SECTION on <see cref="CarStyleCheckpoint"/> markers, CLEAN SECTOR on race stint gates)
	/// running byte-identical tests; they are one award now, so this is the only clean-driving value.
	/// </summary>
	[Property, Group( "Clean Sector" )] public int CleanSectorPoints { get; set; } = 175;

	/// <summary>Cap on the consecutive-clean-sector streak multiplier.</summary>
	[Property, Group( "Clean Sector" )] public int CleanSectorMaxMultiplier { get; set; } = 3;

	/// <summary>Current clean-sector streak multiplier (x1 to <see cref="CleanSectorMaxMultiplier"/>). Resets the moment a sector is driven dirty.</summary>
	public int CleanSectorMultiplier { get; private set; } = 1;

	/// <summary>Points awarded per lap for crossing the start/finish line in the lead.</summary>
	[Property, Group( "Points" )] public int LapLeaderPoints { get; set; } = 125;

	/// <summary>
	/// Scores one race sector, called by <see cref="RaceManager"/> when the player crosses a STINT gate.
	/// A sector driven without touching a wall or another racer pays <see cref="CleanSectorPoints"/> times
	/// the running streak multiplier and steps that multiplier up (to <see cref="CleanSectorMaxMultiplier"/>);
	/// any contact in the sector pays nothing and drops the streak back to x1.
	/// </summary>
	public void AwardCleanSector( bool clean, bool fromMarker = false )
	{
		// A race owns sector scoring while its gates keep coming - see UpdateCleanSections. Timed rather
		// than latched, so markers wake back up once the player is out of the race and back in free roam.
		if ( !fromMarker )
			sinceRaceSector = 0f;

		if ( !clean )
		{
			CleanSectorMultiplier = 1;
			return;
		}

		var label = CleanSectorMultiplier > 1 ? $"CLEAN SECTOR x{CleanSectorMultiplier}" : "CLEAN SECTOR";
		Award( label, CleanSectorPoints * CleanSectorMultiplier );
		CleanSectorMultiplier = Math.Min( CleanSectorMultiplier + 1, CleanSectorMaxMultiplier );
	}

	/// <summary>Pays the per-lap leader bonus - <see cref="RaceManager"/> calls this when the player crosses the line in first place.</summary>
	public void AwardLapLeader() => Award( "LAP LEAD", LapLeaderPoints );

	/// <summary>
	/// The free-roam half of the clean-sector award: outside a race there are no stint gates, so a chain
	/// of <see cref="CarStyleCheckpoint"/> markers supplies them instead. Same test, same payout, same
	/// streak - it routes through <see cref="AwardCleanSector"/> rather than scoring separately. Skipped
	/// while a race is scoring sectors, so a course carrying both kinds of gate cannot pay twice.
	/// </summary>
	void UpdateCleanSections()
	{
		if ( sinceRaceSector < 60f )
			return;

		foreach ( var checkpoint in checkpoints )
		{
			if ( !checkpoint.IsValid() )
				continue;

			if ( Car.WorldPosition.Distance( checkpoint.WorldPosition ) > checkpoint.Radius )
				continue;

			if ( checkpointLastPass.TryGetValue( checkpoint, out var lastPass ) && lastPass < 10f )
				continue;

			checkpointLastPass[checkpoint] = 0f;

			if ( hasPassedCheckpoint )
				AwardCleanSector( Car.TimeSinceCollision > sinceLastCheckpoint, fromMarker: true );

			hasPassedCheckpoint = true;
			sinceLastCheckpoint = 0f;
		}
	}

	/// <summary>
	/// Armed by genuinely reversing; from that moment the nose's total swing accumulates, and
	/// driving off forward with at least <see cref="JTurnMinAngle"/> of swing inside
	/// <see cref="JTurnWindow"/> completes the maneuver.
	/// </summary>
	void UpdateJTurn( float forwardSpeed, float yawRate )
	{
		if ( forwardSpeed < -JTurnSpeedThreshold )
		{
			if ( !jTurnArmed )
			{
				jTurnArmed = true;
				jTurnYawAccum = 0f;
				jTurnTimer = 0f;
			}
		}

		if ( !jTurnArmed )
			return;

		jTurnTimer += Time.Delta;
		jTurnYawAccum += yawRate * Time.Delta;

		if ( jTurnTimer > JTurnWindow )
		{
			jTurnArmed = false;
			return;
		}

		if ( forwardSpeed > JTurnSpeedThreshold && MathF.Abs( jTurnYawAccum ) * ( 180f / MathF.PI ) > JTurnMinAngle )
		{
			jTurnArmed = false;
			Award( "J-TURN", JTurnPoints );
		}
	}

	/// <summary>
	/// Tight, slow, throttle-on rotation accumulates swept angle; every full 360° pays out. A short
	/// grace window forgives one bumpy step mid-circle, anything longer resets the sweep.
	/// </summary>
	void UpdateDonut( float forwardSpeed, float yawRate )
	{
		var spinning = Car.IsGrounded
			&& Car.Speed < DonutMaxSpeed
			&& MathF.Abs( yawRate ) > DonutMinYawRate
			&& Car.ThrottleInput > 0.3f;

		if ( spinning )
		{
			donutBreakTimer = 0f;
			donutYawAccum += MathF.Abs( yawRate ) * Time.Delta;

			if ( donutYawAccum > MathF.PI * 2f )
			{
				donutYawAccum -= MathF.PI * 2f;
				Award( "DONUT", DonutPoints );
			}
		}
		else
		{
			donutBreakTimer += Time.Delta;

			if ( donutBreakTimer > 0.6f )
				donutYawAccum = 0f;
		}
	}

	// ------------------------------------------------------------------ overtakes ---------------

	[Property, Group( "Overtake" )] public int OvertakePoints { get; set; } = 200;

	/// <summary>Repeat passes stack on one line, like near misses - carving through the field pays more than picking off one car.</summary>
	[Property, Group( "Overtake" ), Range( 1, 6 )] public int OvertakeMaxMultiplier { get; set; } = 4;

	/// <summary>Minimum speed (km/h) for a pass to count - rolling past a stopped car is not an overtake.</summary>
	[Property, Group( "Overtake" )] public float OvertakeMinSpeedKmh { get; set; } = 60f;

	/// <summary>Seconds a pass must stay clean, before and after, to be awarded. Contact inside the window cancels it.</summary>
	[Property, Group( "Overtake" )] public float OvertakeCleanWindow { get; set; } = 1.5f;

	/// <summary>How long after a pass another one still counts as part of the same move (drives the multiplier).</summary>
	[Property, Group( "Overtake" )] public float OvertakeChainWindow { get; set; } = 4f;

	readonly Dictionary<Car, bool> rivalWasAhead = new();
	readonly Dictionary<Car, float> passPending = new();
	float sinceLastOvertake = 999f;
	int overtakeChain;

	/// <summary>
	/// THE RACING EARNER. Every other trick belongs to free roam - traffic to skim, room to drift, a
	/// ramp to clear - and a clean circuit race offers none of them, so the one thing a race is actually
	/// about paid nothing at all. A pass is banked only if it stays clean for OvertakeCleanWindow on
	/// both sides, so punting a rival off the road is worth zero.
	/// </summary>
	void UpdateOvertakes( float forwardSpeed )
	{
		sinceLastOvertake += Time.Delta;
		if ( sinceLastOvertake > OvertakeChainWindow )
			overtakeChain = 0;

		var fast = Car.SpeedKmh >= OvertakeMinSpeedKmh && forwardSpeed > 0f;
		var fwd = Car.WorldRotation.Forward;

		// Pending passes ripen: awarded once they have stayed clean long enough.
		foreach ( var key in passPending.Keys.ToList() )
		{
			passPending[key] -= Time.Delta;
			if ( passPending[key] > 0f )
				continue;

			passPending.Remove( key );

			// Contact anywhere in the window voids it - that was a shunt, not a pass.
			if ( Car.TimeSinceCollision < OvertakeCleanWindow * 2f )
				continue;

			overtakeChain = Math.Min( overtakeChain + 1, MathF.Max( 1, OvertakeMaxMultiplier ).FloorToInt() );
			sinceLastOvertake = 0f;

			var label = overtakeChain > 1 ? $"OVERTAKE x{overtakeChain}" : "OVERTAKE";
			Award( label, OvertakePoints * overtakeChain );
		}

		foreach ( var other in otherCars )
		{
			if ( !other.IsValid() || !other.GameObject.Tags.Has( "race" ) )
				continue;

			var ahead = Vector3.Dot( other.WorldPosition - Car.WorldPosition, fwd ) > 0f;

			if ( rivalWasAhead.TryGetValue( other, out var was ) && was && !ahead && fast )
				passPending[other] = OvertakeCleanWindow;   // went from ahead to behind - ripen it

			rivalWasAhead[other] = ahead;
		}
	}

	/// <summary>The car we're currently drafting behind, cached by <see cref="IsDraftingNow"/> so the slipstream contrail wiring can boost its wake. Null when not drafting.</summary>
	Car draftLeadCar;

	bool IsDraftingNow( Vector3 velocity )
	{
		draftLeadCar = null;

		if ( Car.SpeedKmh < DraftMinSpeedKmh )
			return false;

		var velocityDirection = velocity.Normal;
		var maxAngleCos = MathF.Cos( DraftMaxAngle * ( MathF.PI / 180f ) );

		foreach ( var other in otherCars )
		{
			if ( !other.IsValid() || other.Speed < 300f )
				continue;

			// only RACE AI counts for the slipstream - drafting behind calm ambient traffic
			// (or a parked row) isn't the skill move this is meant to reward
			if ( !other.GameObject.Tags.Has( "race" ) )
				continue;

			var toOther = other.WorldPosition - Car.WorldPosition;
			var distance = toOther.Length;

			if ( distance < 150f || distance > DraftMaxDistance )
				continue;

			// Lined up behind: the car ahead sits along our direction of travel.
			if ( Vector3.Dot( toOther / distance, velocityDirection ) > maxAngleCos )
			{
				draftLeadCar = other;
				return true;
			}
		}

		return false;
	}

	CarAirflow playerContrails;
	CarAirflow lastLeadContrails;

	/// <summary>
	/// While the player is drafting, tells the two cars' airflow streaks their slipstream role: the
	/// player (trailing) suppresses its own - it's in still air - and the car ahead (leading) streams
	/// denser, longer-lived air off its tail so the draft tunnel reads. Roles clear the moment the draft
	/// ends. See <see cref="CarAirflow.SetSlipstreamRole"/>.
	///
	/// Drives CarAirflow, NOT the older CarContrails: LineRenderer draws nothing in this project (proven
	/// scene-wide), which is exactly why the particle-based CarAirflow exists. Talking to the invisible
	/// component was the last thread keeping CarContrails alive.
	/// </summary>
	void UpdateSlipstreamContrails( bool drafting )
	{
		playerContrails ??= Car.GetComponent<CarAirflow>();

		// Lead car changed (or draft ended) - release the previous leader so it doesn't stay boosted.
		var lead = drafting ? draftLeadCar?.GetComponent<CarAirflow>() : null;
		if ( lastLeadContrails.IsValid() && lastLeadContrails != lead )
			lastLeadContrails.SetSlipstreamRole( 0f );
		lastLeadContrails = lead;

		if ( playerContrails.IsValid() )
			playerContrails.SetSlipstreamRole( drafting ? -1f : 0f );

		if ( lead.IsValid() )
			lead.SetSlipstreamRole( 1f );
	}

	/// <summary>
	/// Continuous streams (drift/draft) add to the total every step while active - the "continuously
	/// give points" part - and post one summary feed entry when the streak ends. The grace timer
	/// bridges a flickery half-second so one streak doesn't post as five fragments. A drift's FIRST
	/// step also adds a flat <see cref="DriftInitialPoints"/> kick, so the streak starts at +50 and
	/// climbs by <see cref="DriftPointsPerSecond"/> from there instead of ramping up from zero.
	/// </summary>
	void UpdateDrift( bool active )
	{
		if ( active )
		{
			driftEndTimer = 0f;

			var gained = DriftPointsPerSecond * Time.Delta;

			if ( !wasDrifting )
				gained += DriftInitialPoints;

			driftAccumulator += gained;
			totalPoints += gained;
			wasDrifting = true;
			return;
		}

		wasDrifting = false;

		if ( driftAccumulator <= 0f )
			return;

		driftEndTimer += Time.Delta;

		if ( driftEndTimer < 0.7f )
			return;

		// Points were already counted live - the entry is just the streak's receipt.
		if ( driftAccumulator >= 20f )
			PushEvent( "DRIFT", (int)driftAccumulator );

		driftAccumulator = 0f;
	}

	void UpdateDraft( bool active )
	{
		if ( active )
		{
			draftEndTimer = 0f;
			var gained = DraftPointsPerSecond * Time.Delta;
			draftAccumulator += gained;
			totalPoints += gained;
			return;
		}

		if ( draftAccumulator <= 0f )
			return;

		draftEndTimer += Time.Delta;

		if ( draftEndTimer < 0.7f )
			return;

		if ( draftAccumulator >= 20f )
			PushEvent( "DRAFT", (int)draftAccumulator );

		draftAccumulator = 0f;
	}

	/// <summary>
	/// Continuous airtime, same shape as <see cref="UpdateDrift"/>: a flat <see cref="AirtimeInitialPoints"/>
	/// kick the moment scoring starts, then <see cref="AirtimePointsPerSecond"/> for as long as the
	/// car stays up. Scoring only starts once the car has been continuously airborne for
	/// <see cref="AirtimeMinSeconds"/> - a normal suspension bounce or a crest shouldn't pay out like
	/// a real jump, and <see cref="airborneTimer"/> resets the instant any wheel touches back down.
	/// </summary>
	void UpdateAirtime( bool grounded )
	{
		if ( grounded )
		{
			airborneTimer = 0f;
			airtimeCollisionPause = 0f;
		}
		else
		{
			airborneTimer += Time.Delta;

			// A mid-air collision pauses SCORING (not the streak itself) for AirtimeCollisionPauseSeconds
			// - whatever's already been earned this jump is kept, not refunded; only new accrual is
			// gated for a beat so getting knocked around by traffic doesn't read as free stunt points.
			if ( Car.TimeSinceCollision < Time.Delta * 1.5f )
				airtimeCollisionPause = AirtimeCollisionPauseSeconds;

			airtimeCollisionPause = MathF.Max( 0f, airtimeCollisionPause - Time.Delta );
		}

		var active = !grounded && airtimeCollisionPause <= 0f && airborneTimer >= AirtimeMinSeconds;

		if ( active )
		{
			airtimeEndTimer = 0f;

			var gained = AirtimePointsPerSecond * Time.Delta;

			if ( !wasAirtimeScoring )
				gained += AirtimeInitialPoints;

			airtimeAccumulator += gained;
			totalPoints += gained;
			wasAirtimeScoring = true;
			return;
		}

		wasAirtimeScoring = false;

		if ( airtimeAccumulator <= 0f )
			return;

		airtimeEndTimer += Time.Delta;

		if ( airtimeEndTimer < 0.7f )
			return;

		if ( airtimeAccumulator >= 20f )
			PushEvent( "AIRTIME", (int)airtimeAccumulator );

		airtimeAccumulator = 0f;
	}

	void Award( string label, int points )
	{
		totalPoints += points;
		PushEvent( label, points );

		// Style pays in boost. Past a full tank it becomes overcharge - the reward for banking style and
		// NOT spending it is a bigger bottle (Car.AddStyleNitro).
		Car?.AddStyleNitro( points );
	}

	int eventSequence;

	Car styleCar;

	void PushEvent( string label, int points )
	{
		var e = new StyleEvent { Label = label, Points = points, Age = 0f, Sequence = ++eventSequence };
		recentEvents.Add( e );

		// Integration: every award goes out the facade so the host game can feed XP/economy from it.
		styleCar ??= GetComponent<Car>();
		Backfire.RaiseStyleAwarded( styleCar, e );
	}

	void PruneFeed()
	{
		recentEvents.RemoveAll( e => e.Age > EventFadeSeconds );
	}
}
