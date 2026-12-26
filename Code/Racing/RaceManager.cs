using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Runs a circuit race in the offline scene: the start gesture, the grid spawn, the countdown and the
/// lap/checkpoint bookkeeping. One of these lives in the scene; everything reaches it through
/// <see cref="Instance"/> (the pause menu's Events entry calls <see cref="StartCircuitRace"/>, and the
/// player can also launch it by blipping throttle+brake together on the start line).
///
/// The circuit is the hand-placed <see cref="RaceCheckpoint"/> loop (same holder the bot routes use).
/// Checkpoint 0 is the start/finish line; a lap only counts once every checkpoint on the loop has been
/// passed, but the pickup radius is deliberately forgiving and passing a later checkpoint back-fills the
/// ones before it, so clipping a corner wide never voids a clean lap.
/// </summary>
[Title( "Race Manager" )]
[Category( "Racing" )]
[Icon( "sports_score" )]
public sealed class RaceManager : Component
{
	public static RaceManager Instance { get; private set; }

	/// <summary>Car prefab cloned for each AI opponent. Optional - if unset, <see cref="RacerPrefabPath"/> is cloned by path instead.</summary>
	[Property] public GameObject RacerPrefab { get; set; }

	/// <summary>
	/// Prefab path cloned for opponents when <see cref="RacerPrefab"/> isn't wired. Defaults to the
	/// camera-less AI_Racer prefab - opponents must NOT carry the player's camera rig, or each clone's
	/// CarCameraSwitcher enables its own IsMainCamera camera on spawn and one of them steals the view.
	/// </summary>
	[Property] public string RacerPrefabPath { get; set; } = "prefabs/AI_Racer.prefab";

	/// <summary>Holder whose children carry the <see cref="RaceCheckpoint"/> loop. Auto-found if unset.</summary>
	[Property] public GameObject CheckpointHolder { get; set; }

	/// <summary>Number of AI opponents to put on the grid alongside the player.</summary>
	[Property, Group( "Race" ), Range( 0, 7 )] public int OpponentCount { get; set; } = 4;

	/// <summary>How strong the AI field is. One dial per event, applied to every opponent at spawn.</summary>
	public enum RaceDifficulty
	{
		/// <summary>Learning the track. Lifts early, wanders off the line, drops corners regularly.</summary>
		Rookie,
		/// <summary>Club pace. Tidy on the straights, still loses time in the quick corners.</summary>
		Amateur,
		/// <summary>Evenly matched with a driver who knows the circuit - this is the tuning the field was measured at.</summary>
		Pro,
		/// <summary>Quicker than the reference lap. Commits to corners and rarely blunders.</summary>
		Ace,
		/// <summary>Take the strength from <see cref="CustomStrength"/> instead of a named tier.</summary>
		Custom
	}

	/// <summary>
	/// Difficulty of the event. Read once per opponent in <see cref="ApplyOpponentPreset"/>, so it is a
	/// START-OF-RACE parameter: changing it mid-race does nothing until the next grid is built.
	/// </summary>
	[Property, Group( "Race" )] public RaceDifficulty Difficulty { get; set; } = RaceDifficulty.Pro;

	/// <summary>Strength used when <see cref="Difficulty"/> is <see cref="RaceDifficulty.Custom"/>. Ignored otherwise. 0 = Rookie end of every band, 1 = Ace end.</summary>
	[Property, Group( "Race" ), Range( 0f, 1f )] public float CustomStrength { get; set; } = 0.7f;

	/// <summary>
	/// <see cref="Difficulty"/> as the 0..1 scalar the opponent bands interpolate along.
	///
	/// Pro sits at 0.7 rather than at a tidy midpoint on purpose: the bands below are anchored so that
	/// 0.7 reproduces the pace the field was actually measured at (RaceGripFraction 0.70, 150-172 km/h,
	/// 44-48 s laps against a 44 s player best). Moving Pro would silently retune a field that is already
	/// known-good, so the tier positions bend around the measurement, not the other way round.
	/// </summary>
	public float DifficultyStrength => Difficulty switch
	{
		RaceDifficulty.Rookie => 0f,
		RaceDifficulty.Amateur => 0.35f,
		RaceDifficulty.Pro => 0.7f,
		RaceDifficulty.Ace => 1f,
		_ => MathX.Clamp( CustomStrength, 0f, 1f )
	};

	/// <summary>Log every car's lap time as it crosses the line - the readout for unattended benchmark runs.</summary>
	[Property, Group( "Debug" )] public bool LogLapTimes { get; set; } = true;

	/// <summary>
	/// Turn on the driver telemetry for the FIRST opponent only (speed, governed vs planned limit, who is
	/// ahead, lateral offset). Set in the scene before play - a runtime toggle never reaches the spawned
	/// racers, because the drivers are created when the grid is built.
	/// </summary>
	[Property, Group( "Debug" )] public bool DebugLogFirstRacer { get; set; }

	/// <summary>
	/// Hands the player's car to the AI for the duration of a debug run, so a race can be benchmarked
	/// with nobody at the wheel. The car still counts as the player for HUD/standings purposes.
	/// </summary>
	[Property, Group( "Debug" )] public bool DebugAiDrivesPlayer { get; set; }

	/// <summary>
	/// Laps in a race. The upper end is deliberately far above anything playable so a debug run can be
	/// left going for many laps without restarting the race between measurements - the AI route is
	/// chained Laps+1 times in AttachAiRoute, so this also decides how far the bots can drive.
	/// </summary>
	[Property, Group( "Race" ), Range( 1, 60 )] public int Laps { get; set; } = 3;

	/// <summary>How close (units) a car must pass a checkpoint for it to count. Generous on purpose - this is arcade, not a timing gate.</summary>
	[Property, Group( "Race" )] public float CheckpointRadius { get; set; } = 1400f;

	/// <summary>Seconds the player must hold throttle AND brake together, on the line, to launch the event.</summary>
	[Property, Group( "Start Gesture" )] public float HoldToStartSeconds { get; set; } = 0.9f;

	/// <summary>How near checkpoint 0 (units) the player must be for the throttle+brake gesture to arm.</summary>
	[Property, Group( "Start Gesture" )] public float StartLineRadius { get; set; } = 1600f;

	/// <summary>How long the race stopwatch shows the just-completed lap time instead of the running total, in seconds.</summary>
	[Property, Group( "Race" )] public float LapFlashSeconds { get; set; } = 2.5f;

	/// <summary>How long the split time + best-lap delta stays on screen after crossing a stint gate, in seconds.</summary>
	[Property, Group( "Race" )] public float SplitDisplaySeconds { get; set; } = 4f;

	/// <summary>Auto-generate low neon turn barriers at sharp track junctions in NFS Heat style (ghost, no collision).</summary>
	[Property, Group( "Barriers" )] public bool AutoSpawnJunctionBarriers { get; set; } = true;

	/// <summary>Width of the auto-generated turn barriers across the road.</summary>
	[Property, Group( "Barriers" )] public float AutoBarrierWidth { get; set; } = 480f;

	/// <summary>Minimum corner angle (degrees) to qualify as a junction requiring a turn barrier.</summary>
	[Property, Group( "Barriers" ), Range( 25f, 90f )] public float BarrierAngleThreshold { get; set; } = 55f;

	/// <summary>Tick this in the inspector (in play mode) to launch a race immediately, without driving to the line and doing the throttle+brake gesture. Resets itself.</summary>
	[Property, Group( "Debug" )] public bool DebugStartNow { get; set; }

	/// <summary>Front-to-back gap between the two grid rows (units).</summary>
	[Property, Group( "Grid" )] public float GridRowGap { get; set; } = 320f;

	/// <summary>Side offset of a grid column from the centre line (units).</summary>
	[Property, Group( "Grid" )] public float GridColumnOffset { get; set; } = 130f;

	/// <summary>How far behind checkpoint 0 the front row sits (units).</summary>
	[Property, Group( "Grid" )] public float GridStartBack { get; set; } = 260f;

	/// <summary>Popular car colours an opponent's paint Tint is rolled from at spawn.</summary>
	[Property, Group( "Grid" )] public List<Color> PopularColors { get; set; } = new()
	{
		new Color( 0.92f, 0.92f, 0.94f ),   // white
		new Color( 0.05f, 0.05f, 0.06f ),   // black
		new Color( 0.55f, 0.57f, 0.60f ),   // silver
		new Color( 0.30f, 0.33f, 0.38f ),   // grey
		new Color( 0.75f, 0.10f, 0.12f ),   // red
		new Color( 0.10f, 0.22f, 0.55f ),   // blue
	};

	public enum RacePhase { Idle, Starting, Countdown, Racing, Finished }

	/// <summary>Current phase - read by the overlay UI.</summary>
	public RacePhase Phase { get; private set; } = RacePhase.Idle;

	/// <summary>0..1 black-fade the overlay draws (fade out on launch, back in on the grid).</summary>
	public float FadeAmount { get; private set; }

	/// <summary>Countdown number to show (3,2,1) or 0 for "GO"; -1 when not counting down.</summary>
	public int CountdownNumber { get; private set; } = -1;

	/// <summary>Player's current lap (1-based) while racing.</summary>
	public int PlayerLap => player is not null && progress.TryGetValue( player, out var p ) ? p.Lap : 0;

	sealed class Progress
	{
		public int Lap = 1;
		public bool[] Collected;
		public int LastCheckpoint = -1;
		public bool Finished;
		public float LapStartTime;      // race-clock time this lap began
		public float LastLapTime;       // duration of the most recently completed lap
		public float BestLap;           // fastest completed lap (0 = none yet)

		/// <summary>Split time (seconds into the lap) at each stint gate this lap; -1 = not reached yet.</summary>
		public float[] StintSplits;

		/// <summary>Splits from the player's best lap so far, for the delta readout; -1 = none banked.</summary>
		public float[] BestStintSplits;
	}

	/// <summary>One line of the end-of-race results board.</summary>
	public sealed class ResultRow
	{
		public int Place;
		public string PlaceLabel;
		public string Name;
		public bool IsPlayer;

		/// <summary>Finish time on the race clock, formatted; "-" for cars still running when the screen froze.</summary>
		public string TotalText;

		/// <summary>This car's fastest completed lap, formatted; "-" if it never completed one.</summary>
		public string BestLapText;

		/// <summary>Gap to the winner's finish time, "+m:ss.ff"; "-" for the winner and for non-finishers.</summary>
		public string GapText;
	}

	/// <summary>Whether a race can be launched right now (Idle or on the results screen) - the pause menu's Events button and the free-roam prompt gate on this so the launch is locked mid-race.</summary>
	public bool CanStartRace => Phase == RacePhase.Idle || Phase == RacePhase.Finished;

	// ---- event identity ------------------------------------------------------------------------------
	// An event is a scene root named "RaceEventN - Harbor Sprint (Reverse)" carrying this manager. The
	// name is the single authoring surface for what the menus show, so the parsing lives here - one
	// vocabulary for the lobby's COURSE row, the pause menu's Events screen and the countdown overlay.

	/// <summary>Human title of an event root: the part after " - ", with the "(Reverse)" marker stripped (that is a tag, not a name).</summary>
	public static string EventTitleOf( GameObject root )
	{
		if ( !root.IsValid() )
			return "";

		var name = root.Name;
		var dash = name.IndexOf( " - ", StringComparison.Ordinal );
		var title = dash >= 0 ? name[( dash + 3 )..] : name;

		var rev = title.IndexOf( "(Reverse)", StringComparison.OrdinalIgnoreCase );
		if ( rev >= 0 )
			title = title[..rev] + title[( rev + "(Reverse)".Length )..];

		return title.Trim();
	}

	/// <summary>Whether this event root is a sprint - one long lap rather than a repeated circuit. Authored via the name.</summary>
	public static bool EventIsSprint( GameObject root ) =>
		root.IsValid() && root.Name.Contains( "Sprint", StringComparison.OrdinalIgnoreCase );

	/// <summary>Whether this event root runs its course against the forward direction - the "(Reverse)" twins.</summary>
	public static bool EventIsReverse( GameObject root ) =>
		root.IsValid() && root.Name.Contains( "(Reverse)", StringComparison.OrdinalIgnoreCase );

	/// <summary>Title of THIS event (the manager sits on the event root).</summary>
	public string EventTitle => EventTitleOf( GameObject );

	public bool IsSprint => EventIsSprint( GameObject );
	public bool IsReverse => EventIsReverse( GameObject );

	public readonly record struct BayviewCourseDef( int Number, string Title, bool IsSprint, bool IsReverse );

	public static readonly IReadOnlyList<BayviewCourseDef> KnownBayviewCourses = new BayviewCourseDef[]
	{
		new( 1, "Downtown Circuit", false, false ),
		new( 2, "District Loop", false, false ),
		new( 3, "Expressway Loop", false, false ),
		new( 4, "Downtown Circuit", false, true ),
		new( 5, "District Loop", false, true ),
		new( 6, "Expressway Loop", false, true ),
		new( 7, "Harbor Sprint", true, false ),
		new( 8, "Crosstown Sprint", true, false ),
		new( 9, "Coastline Sprint", true, false ),
		new( 10, "Uptown Sprint", true, false ),
	};

	/// <summary>Pending event index requested across scene load from the garage/lobby (1-based).</summary>
	public static int PendingRaceEventNumber { get; set; } = -1;

	/// <summary>Whether to immediately launch the pending race once the destination scene settles.</summary>
	public static bool PendingAutoStart { get; set; }

	/// <summary>
	/// Switches the enabled RaceEvent root in the given scene to the requested event index (1-based).
	/// </summary>
	public static bool SwitchEvent( Scene scene, int index )
	{
		if ( !scene.IsValid() )
			return false;

		static int NumberOf( GameObject go )
		{
			var n = 0; var any = false;
			foreach ( var ch in go.Name.AsSpan( "RaceEvent".Length ) )
			{
				if ( !char.IsDigit( ch ) ) break;
				n = n * 10 + ( ch - '0' ); any = true;
			}
			return any ? n : int.MaxValue;
		}

		var roots = scene.Children
			.Where( go => go.IsValid() && go.Name.StartsWith( "RaceEvent" ) )
			.OrderBy( NumberOf )
			.ThenBy( go => go.Name )
			.ToList();

		if ( roots.Count == 0 )
			return false;

		GameObject chosen = null;
		foreach ( var go in roots )
		{
			var prefix = $"RaceEvent{index}";
			var mine = go.Name.StartsWith( prefix )
				&& ( go.Name.Length == prefix.Length || !char.IsDigit( go.Name[prefix.Length] ) );
			if ( mine ) chosen = go;
			go.Enabled = false;
		}

		if ( chosen is null )
		{
			roots[0].Enabled = true;
			return false;
		}

		chosen.Enabled = true;
		return true;
	}

	/// <summary>"SPRINT" or "CIRCUIT" - the word the menus put next to the event.</summary>
	public string EventTypeLabel => IsSprint ? "SPRINT" : "CIRCUIT";

	/// <summary>True while the player is in free-roam near the start line and could launch a race - drives the "Start Race" prompt.</summary>
	public bool ShowStartPrompt =>
		Phase == RacePhase.Idle
		&& checkpoints.Count > 0
		&& player.IsValid()
		&& player.WorldPosition.Distance( checkpoints[0] ) < StartLineRadius;

	/// <summary>Prompt text shown near the start line in free-roam.</summary>
	public string StartPromptText { get; set; } = "Hold Gas + Brake to Start Race";

	/// <summary>Final standings, populated when the player finishes - the results overlay renders this.</summary>
	public List<ResultRow> Results { get; } = new();

	/// <summary>Whether the in-race HUD (position / clock / best lap) should be showing.</summary>
	public bool ShowRaceHud => Phase == RacePhase.Racing;

	/// <summary>Live race position of the player (1 = leading), from laps → checkpoints collected → proximity to the next checkpoint.</summary>
	public int PlayerPosition { get; private set; } = 1;

	/// <summary>Total cars in the race (player + opponents).</summary>
	public int ParticipantCount { get; private set; } = 1;

	/// <summary>"3/4" style position label.</summary>
	public string PositionText => $"{PlayerPosition}/{ParticipantCount}";

	/// <summary>Seconds elapsed since the lights went out (GO).</summary>
	public float RaceTime { get; private set; }

	/// <summary>
	/// The big stopwatch text: normally the running race time, but for 2.5s after the player crosses the
	/// line it shows the lap they just set instead, then snaps back to the total.
	/// </summary>
	public string StopwatchText => lapFlashTimer > 0f && player.IsValid() && progress.TryGetValue( player, out var p )
		? FormatTime( p.LastLapTime )
		: FormatTime( RaceTime );

	/// <summary>True while the stopwatch is flashing the just-completed lap time rather than the total.</summary>
	public bool StopwatchIsLap => lapFlashTimer > 0f;

	/// <summary>Best-lap line for the HUD - the player's fastest completed lap, or dashes before one exists.</summary>
	public string BestLapText => player.IsValid() && progress.TryGetValue( player, out var p ) && p.BestLap > 0f
		? FormatTime( p.BestLap )
		: "--:--";

	/// <summary>Time into the current lap, for the HUD's running lap clock.</summary>
	public float CurrentLapTime => player.IsValid() && progress.TryGetValue( player, out var p )
		? MathF.Max( 0f, RaceTime - p.LapStartTime )
		: 0f;

	public string CurrentLapText => FormatTime( CurrentLapTime );

	/// <summary>Which lap the player is on (1-based) - HUD "LAP 2/3".</summary>
	public int CurrentLap => player.IsValid() && progress.TryGetValue( player, out var p ) ? p.Lap : 1;

	/// <summary>How many stint gates this circuit has (should be 3).</summary>
	public int StintCount => stintIndices.Count;

	/// <summary>How many stint gates the player has banked on the current lap - HUD lap pips.</summary>
	public int StintsBanked { get; private set; }

	// ---- split / delta readout (top-centre in the HUD) ----

	/// <summary>Split time at the stint gate the player most recently crossed, formatted. Empty before the first one.</summary>
	public string LastSplitText { get; private set; } = "";

	/// <summary>Signed delta (seconds) of that split against the same gate on the player's best lap. 0 with <see cref="HasSplitDelta"/> false means no comparison exists yet.</summary>
	public float LastSplitDelta { get; private set; }

	/// <summary>True when <see cref="LastSplitDelta"/> is meaningful (the player has a banked best lap to compare against).</summary>
	public bool HasSplitDelta { get; private set; }

	/// <summary>"-1.284" / "+0.902" style delta text.</summary>
	public string SplitDeltaText => ( LastSplitDelta <= 0f ? "-" : "+" ) + MathF.Abs( LastSplitDelta ).ToString( "0.000" );

	/// <summary>True while the split panel should be on screen (a few seconds after crossing a stint gate).</summary>
	public bool ShowSplit => splitFlashTimer > 0f;

	/// <summary>One row of the live FIELD list (running order with gaps to the player).</summary>
	public sealed class FieldRow
	{
		public int Place;
		public string Name;
		public bool IsPlayer;
		/// <summary>Seconds this car is AHEAD of the player (positive) or behind them (negative). 0 for the player. Matches the usual timing-screen convention: "+4.10" is time you'd have to make up.</summary>
		public float Gap;
		public string GapText;
	}

	/// <summary>Live running order with gaps - rebuilt each frame while racing.</summary>
	public List<FieldRow> Field { get; } = new();

	Car player;
	readonly List<Car> opponents = new();
	readonly Dictionary<Car, Progress> progress = new();
	readonly List<Car> finishOrder = new();

	/// <summary>Race-clock time each finisher crossed the line at - the timing screen's raw material.</summary>
	readonly Dictionary<Car, float> finishTimes = new();
	List<Vector3> checkpoints = new();

	/// <summary>Indices into <see cref="checkpoints"/> that are STINT gates - mandatory, sector-scoring, split-timed. Always contains 0.</summary>
	readonly List<int> stintIndices = new();

	float holdTimer;
	float phaseTimer;
	float lapFlashTimer;    // counts down 2.5s while the stopwatch shows the just-set lap time
	float splitFlashTimer;  // how long the split/delta panel stays up after a stint gate

	protected override void OnEnabled() => Instance = this;
	protected override void OnDisabled()
	{
		ClearGeneratedBarriers();
		if ( Instance == this ) Instance = null;
	}

	protected override void OnUpdate()
	{
		if ( PendingRaceEventNumber > 0 )
		{
			var targetNum = PendingRaceEventNumber;
			PendingRaceEventNumber = -1;
			SwitchEvent( Scene, targetNum );
			return; // Re-evaluate on next frame once the target event is active
		}

		if ( PendingAutoStart && Phase == RacePhase.Idle )
		{
			var p = FindPlayer();
			if ( p.IsValid() && checkpoints.Count >= 2 )
			{
				PendingAutoStart = false;
				StartCircuitRace();
			}
		}

		if ( DebugStartNow )
		{
			DebugStartNow = false;
			StartCircuitRace();
		}

		switch ( Phase )
		{
			case RacePhase.Idle:
				TickStartGesture();
				break;
			case RacePhase.Starting:
				TickStarting();
				break;
			case RacePhase.Countdown:
				TickCountdown();
				break;
			case RacePhase.Racing:
				TickRacing();
				break;
			case RacePhase.Finished:
				TickFinished();
				break;
		}
	}

	// ---- start gesture: blip throttle + brake together, on the line ----
	void TickStartGesture()
	{
		var p = FindPlayer();
		if ( p is null )
		{
			holdTimer = 0f;
			return;
		}

		// Throttle + brake held together. WASD collapses onto one axis (so W+S cancel in AnalogMove);
		// read the raw keys so the "hold gas and brake" blip is detectable regardless of input mode.
		var gasAndBrake = Input.Keyboard.Down( "W" ) && Input.Keyboard.Down( "S" );
		var onLine = checkpoints.Count > 0 && p.WorldPosition.Distance( checkpoints[0] ) < StartLineRadius;

		if ( gasAndBrake && onLine && p.Speed < 200f )
		{
			holdTimer += Time.Delta;
			if ( holdTimer >= HoldToStartSeconds )
				StartCircuitRace();
		}
		else
		{
			holdTimer = 0f;
		}
	}

	/// <summary>Public entry - the pause menu's Events → Circuit Race → Start calls this, and so does the on-line throttle+brake gesture.</summary>
	public void StartCircuitRace()
	{
		if ( Phase != RacePhase.Idle && Phase != RacePhase.Finished )
			return;

		if ( !ResolveCheckpoints() )
		{
			Log.Warning( "[RaceManager] No checkpoint loop found - can't start a race." );
			return;
		}

		FindPlayer();
		if ( player is null )
		{
			Log.Warning( "[RaceManager] No player car found - can't start a race." );
			return;
		}

		holdTimer = 0f;
		phaseTimer = 0f;
		FadeAmount = 0f;
		Phase = RacePhase.Starting;
	}

	// ---- fade to black, build the grid, fade back in ----
	void TickStarting()
	{
		phaseTimer += Time.Delta;

		const float fadeOut = 0.6f;

		if ( phaseTimer <= fadeOut )
		{
			FadeAmount = MathX.Clamp( phaseTimer / fadeOut, 0f, 1f );
			return;
		}

		// At full black: tear down stray cars and build the grid exactly once.
		if ( !gridBuilt )
		{
			BuildGrid();
			gridBuilt = true;
		}

		// Hold black a beat, then begin the countdown (the fade-in runs under it).
		if ( phaseTimer > fadeOut + 0.35f + MathF.Max( 0f, PreCountdownDelay ) )
		{
			Phase = RacePhase.Countdown;
			phaseTimer = 0f;
			CountdownNumber = 3;
		}
	}

	/// <summary>
	/// Extra pause on black after the grid is built, before "3" appears. The grid used to snap into the
	/// countdown the moment it existed, which gave no beat to register having been placed on it - and no
	/// time to settle on a launch RPM before the numbers start.
	/// </summary>
	[Property, Group( "Race" ), Range( 0f, 4f )] public float PreCountdownDelay { get; set; } = 1f;

	bool gridBuilt;

	// ---- authored grid anchor -------------------------------------------------------------------------
	// Where the cars sit in the scene as authored is treated as the grid's origin and heading: the front of
	// the pack goes at the frontmost car's position, pointing the way the cars were pointed. Captured once
	// at start, BEFORE any race moves anything, so re-running a race can't drift the grid down the track.

	Vector3 gridAnchor;
	Vector3 gridForward;
	bool gridCaptured;

	/// <summary>How high above the traced ground a grid slot places the chassis origin.</summary>
	[Property, Group( "Grid" )] public float GridGroundClearance { get; set; } = 20f;

	/// <summary>
	/// Records the authored arrangement of the cars in the scene: heading from their average facing, and
	/// the anchor from whichever car is furthest FORWARD along that heading (so the pack builds backward
	/// from the front car rather than overlapping it).
	/// </summary>
	void CaptureAuthoredGrid()
	{
		var cars = Scene.GetAllComponents<Car>().Where( c => c.IsValid() ).ToList();
		if ( cars.Count == 0 )
			return;

		var heading = Vector3.Zero;
		foreach ( var c in cars )
			heading += c.WorldRotation.Forward.WithZ( 0f );

		gridForward = heading.Normal;
		if ( gridForward.Length < 0.1f )
			gridForward = cars[0].WorldRotation.Forward.WithZ( 0f ).Normal;

		var frontmost = cars[0];
		var bestDot = Vector3.Dot( frontmost.WorldPosition, gridForward );
		foreach ( var c in cars )
		{
			var d = Vector3.Dot( c.WorldPosition, gridForward );
			if ( d > bestDot ) { bestDot = d; frontmost = c; }
		}

		// Anchor sits one row-gap AHEAD of the frontmost car, because the slot builder counts backward
		// from the anchor by GridStartBack - this keeps pole roughly on the authored front car.
		gridAnchor = frontmost.WorldPosition + gridForward * GridStartBack;

		// Authored placement only counts if it actually sits NEAR THE START LINE. The lobby broke the
		// old assumption quietly: the only authored car in the scene is now the player's, and it is
		// authored on the garage podium - an anchor there built the whole grid on the pit building's
		// roof. Too far from the line means "nothing race-worthy was authored": leave gridCaptured
		// false and BuildGrid's fallback anchors the pack on checkpoints[0] with the route's heading.
		if ( checkpoints.Count > 0 && gridAnchor.Distance( checkpoints[0] ) > StartLineRadius )
		{
			gridForward = Vector3.Zero;   // or BuildGrid would keep the garage heading with the line anchor
			return;
		}

		gridCaptured = true;
	}

	/// <summary>Drops a grid slot onto the surface beneath it so the car spawns sitting on the road, not floating or buried.</summary>
	Vector3 GroundSlot( Vector3 slot )
	{
		var tr = Scene.Trace.Ray( slot + Vector3.Up * 600f, slot - Vector3.Up * 1200f )
			.WithoutTags( "car", "trigger" )
			.Run();

		return tr.Hit ? tr.HitPosition + Vector3.Up * GridGroundClearance : slot + Vector3.Up * GridGroundClearance;
	}

	void BuildGrid()
	{
		// Unload every other car (opponents from a previous run, ambient traffic) - keep the player.
		foreach ( var car in Scene.GetAllComponents<Car>().ToList() )
		{
			if ( car == player || !car.IsValid() )
				continue;
			car.GameObject.Destroy();
		}
		opponents.Clear();
		progress.Clear();

		// Grid basis: anchored on where the cars were AUTHORED in the scene (see gridAnchor/gridForward,
		// captured at start), falling back to the start line if nothing was authored. Facing is yaw-only so
		// every car sits parallel to the ground, and the slots are re-spaced at a uniform interval rather
		// than wherever they happened to be dragged.
		var start = gridCaptured ? gridAnchor : checkpoints[0];
		var forward = gridForward;

		if ( forward.Length < 0.1f )
		{
			var ahead = checkpoints[Math.Min( 1, checkpoints.Count - 1 )];
			forward = ( ahead - checkpoints[0] ).WithZ( 0f ).Normal;
			if ( forward.Length < 0.1f ) forward = Vector3.Forward;
		}

		var right = Vector3.Cross( Vector3.Up, forward ).Normal;
		var faceRot = Rotation.LookAt( forward, Vector3.Up );   // pitch/roll zero = parallel to the ground

		var slots = new List<Vector3>();
		var total = OpponentCount + 1;
		for ( int i = 0; i < total; i++ )
		{
			int row = i / 2;      // two cars per row
			int col = i % 2;      // 0 = left, 1 = right
			var back = GridStartBack + row * GridRowGap;
			var side = ( col == 0 ? 1f : -1f ) * GridColumnOffset;
			slots.Add( GroundSlot( start - forward * back + right * side ) );
		}

		// Player takes pole (slot 0), opponents fill the rest.
		PlaceCar( player, slots[0], faceRot );
		progress[player] = NewProgress();

		// Unattended benchmark: let the AI drive the player's car too, so the whole field is on the same
		// controller and the lap times are comparable.
		if ( DebugAiDrivesPlayer )
		{
			player.IsAiControlled = true;
			AttachAiRoute( player.GameObject, player, startOffset: 0 );
			ApplyOpponentPreset( player.GameObject );
		}

		for ( int i = 0; i < OpponentCount; i++ )
		{
			var slot = slots[i + 1];
			var go = CloneRacer( new Transform( slot, faceRot ) );
			if ( !go.IsValid() )
				break;
			go.Name = $"Racer{i + 1}";
			go.Tags.Add( "race" );

			var car = go.GetComponent<Car>();
			if ( !car.IsValid() )
				continue;

			car.IsAiControlled = true;
			car.IsPlayerControlled = false;

			TintOpponent( go, i );
			AttachAiRoute( go, car, startOffset: 0 );
			ApplyOpponentPreset( go );

			opponents.Add( car );
			progress[car] = NewProgress();
		}
	}

	/// <summary>
	/// Rolls a per-opponent "tuning preset" so the field isn't a train of identical cars: each gets its own
	/// top pace, cornering commitment, racing-line skill and error rate, all interpolated from the event's
	/// <see cref="Difficulty"/> and then rolled inside that tier's band. (Hook deeper CarParts/CarTuning
	/// variation here once the multi-car roster lands - the camera-less AI_Racer shell is where a random
	/// model would be swapped in too.)
	/// </summary>
	void ApplyOpponentPreset( GameObject go )
	{
		// TODO(traffic-v3): this method used to roll the whole opponent personality into a
		// RaceAIDriver - pace ceiling off the car's own top speed, cornering grip fraction, racing-line
		// skill, mistake rate and severity, aggression and the rubber-band strength. That class went
		// with the old traffic system. The new racer layer owns its own skill preset; when it lands,
		// this is the method that rolls it, and the numbers this block used are the reference the old
		// lap times (44-48 s) were measured at.
	}

	/// <summary>
	/// Rolls a value inside a band whose ends are themselves interpolated by difficulty: the band runs
	/// (<paramref name="rookieLo"/>..<paramref name="rookieHi"/>) at strength 0 and
	/// (<paramref name="aceLo"/>..<paramref name="aceHi"/>) at strength 1. Keeps the field varied at every
	/// tier instead of collapsing each difficulty to a single identical driver.
	/// </summary>
	static float RollBand( float rookieLo, float aceLo, float rookieHi, float aceHi, float strength )
	{
		var lo = MathX.Lerp( rookieLo, aceLo, strength );
		var hi = MathX.Lerp( rookieHi, aceHi, strength );
		return MathX.Lerp( lo, hi, Random.Shared.NextSingle() );
	}

	/// <summary>Instantiates one opponent, from the wired prefab reference if set, otherwise by path.</summary>
	GameObject CloneRacer( Transform t )
	{
		var go = RacerPrefab.IsValid()
			? RacerPrefab.Clone( t.Position, t.Rotation )
			: GameObject.Clone( RacerPrefabPath, t );

		if ( !go.IsValid() )
			return go;

		// FORCE the grid transform. The car prefabs carry a baked root rotation (yaw ~80 deg, pitch ~3.6)
		// from however they were authored, and cloning composes that with the transform passed in - so
		// every bot arrived on the grid sideways and burned several seconds slewing round before it could
		// even start. The player never showed it because PlaceCar assigns WorldRotation outright.
		go.WorldPosition = t.Position;
		go.WorldRotation = t.Rotation;

		var rb = go.GetComponent<Rigidbody>();
		if ( rb.IsValid() )
		{
			rb.Velocity = Vector3.Zero;
			rb.AngularVelocity = Vector3.Zero;
		}

		return go;
	}

	Progress NewProgress()
	{
		var slots = Math.Max( 1, stintIndices.Count );
		var p = new Progress
		{
			Collected = new bool[checkpoints.Count],
			StintSplits = new float[slots],
			BestStintSplits = new float[slots],
		};

		Array.Fill( p.StintSplits, -1f );
		Array.Fill( p.BestStintSplits, -1f );
		return p;
	}

	void PlaceCar( Car car, Vector3 pos, Rotation rot )
	{
		car.GameObject.WorldPosition = pos;
		car.GameObject.WorldRotation = rot;
		if ( car.Rigidbody.IsValid() )
		{
			car.Rigidbody.Velocity = Vector3.Zero;
			car.Rigidbody.AngularVelocity = Vector3.Zero;
		}
	}

	void TintOpponent( GameObject go, int index )
	{
		var renderer = go.GetComponent<ModelRenderer>();
		if ( !renderer.IsValid() || PopularColors.Count == 0 )
			return;

		// Vary the colour per opponent without true randomness needing a seed - offset into the list.
		var color = PopularColors[( index + Random.Shared.Next( PopularColors.Count ) ) % PopularColors.Count];
		renderer.Tint = color;
	}

	/// <summary>Gives a freshly-spawned opponent a checkpoint route + AI driver, mirroring the scene racers.</summary>
	void AttachAiRoute( GameObject go, Car car, int startOffset )
	{
		// TODO(traffic-v3): this used to create a RaceAIDriver + RaceLineRoute pair on the spawned
		// opponent and hand it the checkpoint holder. The new racer layer takes its driving line from
		// the original game's own route files (Routes<NNNN>F.bin / Routes<NNNN>B.bin) plus the track
		// position markers, so this is where that agent gets attached instead.
	}

	// ---- countdown 3-2-1-GO, cars frozen ----
	void TickCountdown()
	{
		phaseTimer += Time.Delta;

		// Fade the screen back in over the first part of the countdown.
		FadeAmount = MathX.Clamp( 1f - phaseTimer / 0.6f, 0f, 1f );

		// Freeze everyone until GO.
		FreezeAll( true );

		var remaining = 3 - (int)phaseTimer;   // 3 at t=0, 2 at t>=1, 1 at t>=2
		// Blip the field. Each car gets its own rate and phase off its index, so the grid sounds like several
		// engines being held rather than one sample played N times - synchronised revving reads as a bug.
		// Only the sound and the needle move: LaunchStaging refuses drive torque, so nobody creeps.
		for ( var i = 0; i < opponents.Count; i++ )
		{
			var car = opponents[i];
			if ( !car.IsValid() )
				continue;

			var phase = i * 1.7f;
			var rate = 2.6f + ( i % 3 ) * 0.7f;
			var wave = 0.5f + 0.5f * MathF.Sin( Time.Now * rate + phase );
			car.StagedThrottle = 0.3f + 0.5f * wave * wave;   // squared, so it sits low and stabs up
		}

		CountdownNumber = Math.Max( 0, remaining );

		if ( phaseTimer >= 3f )
		{
			CountdownNumber = 0;      // GO
			FreezeAll( false );
			Phase = RacePhase.Racing;
			Backfire.RaiseRaceStarted( this );
			phaseTimer = 0f;

			// Start the race clock. Every car's first lap begins now.
			RaceTime = 0f;
			lapFlashTimer = 0f;
			splitFlashTimer = 0f;
			lastStintTimeForClean = 0f;
			LastSplitText = "";
			HasSplitDelta = false;
			LastSplitDelta = 0f;
			StintsBanked = 1;   // the line itself counts as banked at the start of a lap

			foreach ( var p in progress.Values )
				p.LapStartTime = 0f;
		}
	}

	void FreezeAll( bool frozen )
	{
		// Player: withhold input by clearing player control; the physics parking-lock keeps it still.
		if ( player.IsValid() )
		{
			player.IsPlayerControlled = !frozen;

			// Held, but allowed to build revs - see Car.LaunchStaging. Cleared on GO along with the freeze,
			// so whatever RPM was on the dial carries straight into the launch.
			player.LaunchStaging = frozen;
		}

		foreach ( var car in opponents )
		{
			if ( !car.IsValid() )
				continue;

			car.IsAiControlled = !frozen;
			car.LaunchStaging = frozen;

			if ( !frozen )
				car.StagedThrottle = 0f;
		}
	}

	/// <summary>
	/// Abandon the current run and hand the world back: opponents despawned, the player unfrozen and
	/// driving again, phase back to Idle so a new event can be started. Deliberately does NOT write
	/// standings or raise RaceFinished - nothing was finished, and a payout for quitting would be a
	/// hole in any economy hooked to that event.
	/// </summary>
	public void AbortRace()
	{
		if ( Phase == RacePhase.Idle )
			return;

		DespawnOpponents();
		FreezeAll( false );

		progress.Clear();
		Results.Clear();
		gridBuilt = false;
		phaseTimer = 0f;
		holdTimer = 0f;
		FadeAmount = 0f;
		CountdownNumber = -1;
		Phase = RacePhase.Idle;
	}

	// ---- racing: checkpoint + lap bookkeeping ----
	void TickRacing()
	{
		CountdownNumber = -1;

		RaceTime += Time.Delta;
		if ( lapFlashTimer > 0f )
			lapFlashTimer -= Time.Delta;
		if ( splitFlashTimer > 0f )
			splitFlashTimer -= Time.Delta;

		foreach ( var kv in progress )
		{
			var car = kv.Key;
			if ( !car.IsValid() || kv.Value.Finished )
				continue;

			UpdateCarProgress( car, kv.Value );
		}

		UpdatePositions();

		if ( player.IsValid() && progress.TryGetValue( player, out var pp ) && pp.Finished )
		{
			// Player crossed the line for the last time: freeze the standings, clear the opponents
			// out of the world so it's clean free-roam again, and hand straight back to open driving
			// (the player already has control - we never took it after the countdown).
			BuildResults();
			DespawnOpponents();

			Phase = RacePhase.Finished;
			Backfire.RaiseRaceFinished( this );
			phaseTimer = 0f;
		}
	}

	/// <summary>
	/// Live standings. Cars are ranked by lap, then by how many checkpoints they've banked this lap, and
	/// where those tie (the common case - two cars on the same stretch), by who is CLOSER to their next
	/// checkpoint. Finishers always outrank runners, in the order they crossed.
	/// </summary>
	void UpdatePositions()
	{
		ParticipantCount = progress.Count;

		var ranked = progress.Keys
			.Where( c => c.IsValid() )
			.OrderByDescending( c => progress[c].Finished ? 1 : 0 )
			.ThenBy( c => progress[c].Finished ? finishOrder.IndexOf( c ) : int.MaxValue )
			.ThenByDescending( c => progress[c].Lap )
			.ThenByDescending( c => progress[c].Collected.Count( x => x ) )
			.ThenBy( c => DistanceToNextCheckpoint( c, progress[c] ) )
			.ToList();

		var index = ranked.IndexOf( player );
		if ( index >= 0 )
			PlayerPosition = index + 1;

		BuildField( ranked );
	}

	/// <summary>
	/// Rebuilds the FIELD list: running order with each rival's gap to the player, estimated as the
	/// difference in distance travelled along the route divided by the player's current speed - the usual
	/// arcade approximation, and stable enough to read at a glance.
	/// </summary>
	void BuildField( List<Car> ranked )
	{
		Field.Clear();

		var playerDistance = RouteDistance( player );
		var referenceSpeed = MathF.Max( 300f, player.IsValid() ? player.Speed : 300f );

		for ( int i = 0; i < ranked.Count; i++ )
		{
			var car = ranked[i];
			var isPlayer = car == player;

			// Positive = this car is AHEAD of the player (time to make up), negative = behind - the
			// convention every timing screen uses, and what the HUD's colouring assumes.
			var gap = isPlayer ? 0f : ( RouteDistance( car ) - playerDistance ) / referenceSpeed;

			Field.Add( new FieldRow
			{
				Place = i + 1,
				Name = isPlayer ? "YOU" : car.GameObject.Name,
				IsPlayer = isPlayer,
				Gap = gap,
				GapText = isPlayer ? "-" : ( gap < 0f ? "-" : "+" ) + MathF.Abs( gap ).ToString( "0.00" ),
			} );

			if ( !isPlayer )
				FeedPaceHint( car, gap );
		}
	}

	/// <summary>
	/// Master switch for the race director's rubber banding, scaling every driver's response
	/// (the old racer driver exposed a RubberBandStrength field that this value was written into at grid
	/// build). 0 turns the whole system off - gaps then evolve purely from the difficulty preset.
	/// </summary>
	[Property, Group( "Opponents" ), Range( 0f, 1f )] public float RubberBandStrength { get; set; } = 0.5f;

	/// <summary>
	/// The race director's half of the rubber band: translate this rival's live gap into a pace hint
	/// for its driver, +1 (push - you're dropping out of the race) to -1 (ease - you're walking away
	/// with it). Both directions have a DEADBAND around the player where the hint is zero, so a close
	/// fight is never touched: a rival starts pushing only past 1.5 s behind (full push at 6 s) and
	/// starts easing only past 2.5 s ahead (full ease at 10 s). The driver eases the hint in over
	/// seconds and answers with real inputs - a nitro press behind, a slightly earlier lift ahead -
	/// so nothing here ever writes a force or a grip number. Skipped for finished cars: the podium
	/// is settled, let them drive home honestly.
	/// </summary>
	void FeedPaceHint( Car car, float gapSeconds )
	{
		// TODO(traffic-v3): the hint used to go into RaceAIDriver.SetPaceTarget, which eased it in over
		// seconds and answered with real inputs. The new racer agent takes the same -1 (ease) .. +1
		// (push) number; until it exists nothing consumes the hint, but the gap maths above it is the
		// part worth keeping - it is what the deadband was tuned against.
	}

	/// <summary>
	/// How far this car has travelled along the route: whole laps, plus the cumulative checkpoint-to-
	/// checkpoint distance up to its last checkpoint, plus the straight-line hop from there to the car.
	/// </summary>
	float RouteDistance( Car car )
	{
		if ( !car.IsValid() || !progress.TryGetValue( car, out var p ) || routeCumulative.Count == 0 )
			return 0f;

		var lastIdx = Math.Clamp( p.LastCheckpoint, 0, routeCumulative.Count - 1 );
		var lapDistance = routeCumulative[^1];

		var travelled = ( p.Lap - 1 ) * lapDistance + routeCumulative[lastIdx];
		travelled += car.WorldPosition.Distance( checkpoints[lastIdx] );

		return travelled;
	}

	/// <summary>Cumulative route distance at each checkpoint; last entry is the full lap length.</summary>
	readonly List<float> routeCumulative = new();

	void BuildRouteDistances()
	{
		routeCumulative.Clear();
		if ( checkpoints.Count == 0 )
			return;

		var total = 0f;
		routeCumulative.Add( 0f );

		for ( int i = 1; i < checkpoints.Count; i++ )
		{
			total += checkpoints[i].Distance( checkpoints[i - 1] );
			routeCumulative.Add( total );
		}

		// close the loop so the last entry is a genuine full-lap length
		routeCumulative[^1] = total + checkpoints[0].Distance( checkpoints[^1] );
	}

	/// <summary>How far this car still is from the checkpoint it hasn't collected yet - the same-progress tiebreaker.</summary>
	float DistanceToNextCheckpoint( Car car, Progress p )
	{
		if ( checkpoints.Count == 0 )
			return 0f;

		// First uncollected checkpoint is the one it's driving toward; a full set means it's heading to the line.
		var target = 0;
		for ( int i = 0; i < p.Collected.Length && i < checkpoints.Count; i++ )
		{
			if ( !p.Collected[i] )
			{
				target = i;
				break;
			}
		}

		return car.WorldPosition.Distance( checkpoints[target] );
	}

	/// <summary>m:ss.mmm for the HUD clocks. Zero/unset reads as dashes via the callers.</summary>
	public static string FormatTime( float seconds )
	{
		if ( seconds <= 0f )
			return "0:00.000";

		var minutes = (int)( seconds / 60f );
		var rest = seconds - minutes * 60f;
		return $"{minutes}:{rest:00.000}";
	}

	/// <summary>Freezes the final standings from the finish order plus whoever hadn't finished yet, ranked by progress.</summary>
	void BuildResults()
	{
		Results.Clear();

		var ordered = new List<Car>( finishOrder.Where( c => c.IsValid() ) );

		// Anyone still running when the player finished is ranked behind the finishers by how far they got.
		var remaining = progress.Keys
			.Where( c => c.IsValid() && !ordered.Contains( c ) )
			.OrderByDescending( c => progress[c].Lap )
			.ThenByDescending( c => progress[c].Collected.Count( x => x ) );

		ordered.AddRange( remaining );

		// The winner's clock is the zero every gap is quoted against. The screen freezes when the
		// PLAYER crosses, so anyone still out on track has no finish time - they classify by distance
		// (the ordering above) and their time columns honestly read "-" instead of a fabricated total.
		var winnerTime = ordered.Count > 0 && finishTimes.TryGetValue( ordered[0], out var wt ) ? wt : 0f;

		var place = 1;
		foreach ( var car in ordered )
		{
			var finished = finishTimes.TryGetValue( car, out var total );
			var bestLap = progress.TryGetValue( car, out var pr ) ? pr.BestLap : 0f;

			Results.Add( new ResultRow
			{
				Place = place,
				PlaceLabel = Ordinal( place ),
				Name = car == player ? "YOU" : car.GameObject.Name,
				IsPlayer = car == player,
				TotalText = finished ? FormatTime( total ) : "-",
				BestLapText = bestLap > 0f ? FormatTime( bestLap ) : "-",
				GapText = finished && place > 1 ? "+" + FormatTime( total - winnerTime ) : "-",
			} );
			place++;
		}
	}

	/// <summary>Destroys the AI opponents so the world returns to plain free-roam the instant the race ends.</summary>
	void DespawnOpponents()
	{
		foreach ( var car in opponents )
		{
			if ( car.IsValid() )
				car.GameObject.Destroy();
		}

		opponents.Clear();
	}

	void UpdateCarProgress( Car car, Progress p )
	{
		var pos = car.WorldPosition;

		// Collect any checkpoint we're inside of, and back-fill everything before it on this lap - so a
		// clipped corner still counts as long as you keep going forward. Note this back-fill is what makes
		// the NAVIGATION checkpoints skippable in practice; the stint gates below are the hard ones.
		for ( int i = 0; i < checkpoints.Count; i++ )
		{
			if ( p.Collected[i] )
				continue;

			if ( pos.Distance( checkpoints[i] ) >= CheckpointRadius )
				continue;

			// A STINT gate must be driven through on its own - it is NOT back-filled by reaching a later
			// checkpoint, which is what makes it impossible to skip.
			var stintSlot = stintIndices.IndexOf( i );
			if ( stintSlot > 0 )
			{
				OnStintPassed( car, p, stintSlot );
			}

			p.Collected[i] = true;

			// Back-fill only the NAVIGATION checkpoints behind us; leave unpassed stint gates unset.
			for ( int j = 0; j < i; j++ )
			{
				if ( !stintIndices.Contains( j ) )
					p.Collected[j] = true;
			}

			p.LastCheckpoint = i;
		}

		if ( car == player )
			StintsBanked = stintIndices.Count( idx => idx < p.Collected.Length && p.Collected[idx] );

		// A lap completes at the start/finish line once every STINT gate has been passed. Navigation
		// checkpoints are deliberately not required.
		bool nearStart = pos.Distance( checkpoints[0] ) < CheckpointRadius;
		bool stintsDone = stintIndices.All( idx => idx == 0 || ( idx < p.Collected.Length && p.Collected[idx] ) );

		if ( nearStart && stintsDone && p.LastCheckpoint >= stintIndices.Max() )
		{
			// Lap time = now minus when this lap began, off the shared race clock.
			p.LastLapTime = RaceTime - p.LapStartTime;

			// Grab the PREVIOUS best-lap reference before it's overwritten below - otherwise a new best lap
			// would be compared against itself and the delta would always read 0.000.
			var previousBestLapSplit = p.BestStintSplits[0];

			var isBest = p.BestLap <= 0f || p.LastLapTime < p.BestLap;
			if ( isBest )
			{
				p.BestLap = p.LastLapTime;

				// Bank this lap's splits as the reference the delta is measured against.
				Array.Copy( p.StintSplits, p.BestStintSplits, p.StintSplits.Length );
				p.BestStintSplits[0] = p.LastLapTime;   // slot 0 = the full lap (crossing the line)
			}

			if ( car == player )
			{
				// The stopwatch shows the lap just set for a moment instead of the running total, and the
				// line itself is stint gate 0 - so it posts a split/delta too.
				lapFlashTimer = LapFlashSeconds;
				PostSplit( p, 0, p.LastLapTime, previousBestLapSplit );
				AwardCleanSectorIfClean( car );

				// Leading the field across the line pays a per-lap bonus.
				if ( PlayerPosition == 1 )
					car.GetComponent<CarStylePoints>()?.AwardLapLeader();
			}

			// Every car's lap, not just the player's - this is what an unattended benchmark run reads.
			if ( LogLapTimes )
				Log.Info( $"[lap] {car.GameObject.Name} lap={p.Lap} time={p.LastLapTime:F2}s best={p.BestLap:F2}s raceTime={RaceTime:F1}s" );
			Backfire.RaiseLapCompleted( car, p.Lap, p.LastLapTime );

			p.LapStartTime = RaceTime;
			p.Lap++;
			p.LastCheckpoint = 0;
			Array.Clear( p.Collected, 0, p.Collected.Length );
			Array.Fill( p.StintSplits, -1f );
			p.Collected[0] = true;

			if ( p.Lap > Laps )
			{
				p.Finished = true;
				p.Lap = Laps;
				if ( !finishOrder.Contains( car ) )
				{
					finishOrder.Add( car );
					finishTimes[car] = RaceTime;
				}
			}
		}
	}

	/// <summary>
	/// A car crossed a mid-lap stint gate: stamp its split, and for the player post the split/delta readout
	/// and pay the CLEAN SECTOR bonus if the sector was driven without contact.
	/// </summary>
	void OnStintPassed( Car car, Progress p, int stintSlot )
	{
		if ( stintSlot < 0 || stintSlot >= p.StintSplits.Length )
			return;

		var split = RaceTime - p.LapStartTime;
		p.StintSplits[stintSlot] = split;

		if ( car != player )
			return;

		PostSplit( p, stintSlot, split, p.BestStintSplits[stintSlot] );
		AwardCleanSectorIfClean( car );
	}

	/// <summary>Pushes a split onto the HUD, with a delta against the same gate on the best lap when one exists.</summary>
	void PostSplit( Progress p, int stintSlot, float split, float reference )
	{
		LastSplitText = FormatTime( split );
		HasSplitDelta = reference > 0f;
		LastSplitDelta = HasSplitDelta ? split - reference : 0f;
		splitFlashTimer = SplitDisplaySeconds;
	}

	/// <summary>
	/// Scores the sector that just ended at this stint gate. Clean means no contact with a wall OR another
	/// racer since the previous gate - <see cref="Car.TimeSinceCollision"/> covers both (it tracks any
	/// solid contact), so a sector is clean when the last contact predates the sector's start.
	/// </summary>
	void AwardCleanSectorIfClean( Car car )
	{
		var style = car.GetComponent<CarStylePoints>();
		if ( !style.IsValid() )
			return;

		var sectorDuration = RaceTime - lastStintTimeForClean;
		style.AwardCleanSector( car.TimeSinceCollision > sectorDuration );

		lastStintTimeForClean = RaceTime;
	}

	float lastStintTimeForClean;

	/// <summary>How long the results board stays up before it clears and the launch is available again.</summary>
	[Property, Group( "Race" )] public float ResultsDisplaySeconds { get; set; } = 8f;

	/// <summary>Elapsed time in the current phase.</summary>
	public float PhaseTimer => phaseTimer;

	/// <summary>
	/// Clears the results screen immediately and returns to free roam.
	/// </summary>
	public void DismissResults()
	{
		if ( Phase != RacePhase.Finished )
			return;

		Phase = RacePhase.Idle;
		gridBuilt = false;
		CountdownNumber = -1;
		Results.Clear();
		finishOrder.Clear();
		finishTimes.Clear();
		progress.Clear();
		phaseTimer = 0f;
	}

	/// <summary>
	/// Restarts the current race immediately from the starting grid.
	/// </summary>
	public void RestartRace()
	{
		DismissResults();
		StartCircuitRace();
	}

	void TickFinished()
	{
		// Quick prompts: R to restart, Space/Enter to dismiss results and drive on
		if ( Input.Keyboard.Pressed( "R" ) )
		{
			RestartRace();
			return;
		}

		if ( Input.Keyboard.Pressed( "space" ) || Input.Keyboard.Pressed( "enter" ) )
		{
			DismissResults();
			return;
		}

		phaseTimer += Time.Delta;

		if ( phaseTimer > ResultsDisplaySeconds )
		{
			DismissResults();
		}
	}

	// ---- helpers ----
	Car FindPlayer()
	{
		if ( player.IsValid() && player.IsPlayerControlled && !player.IsAiControlled )
			return player;

		player = Scene.GetAllComponents<Car>().FirstOrDefault( c => c.IsPlayerControlled && !c.IsAiControlled );
		return player;
	}

	bool ResolveCheckpoints()
	{
		var holder = CheckpointHolder;
		if ( !holder.IsValid() )
			holder = Scene.GetAllComponents<RaceCheckpoint>().FirstOrDefault()?.GameObject?.Parent;

		if ( !holder.IsValid() )
			return false;

		CheckpointHolder = holder;

		var marker = holder.Children
			.Select( c => c.Components.Get<RaceCheckpoint>() )
			.FirstOrDefault( c => c is not null );

		var ordered = marker?.OrderedSiblings();

		checkpoints = ordered is not null
			? ordered.Select( c => c.WorldPosition ).ToList()
			: holder.Children.Select( c => c.WorldPosition ).ToList();

		// STINT gates: index 0 (the start/finish line) always counts, plus anything flagged Stint.
		stintIndices.Clear();
		stintIndices.Add( 0 );

		if ( ordered is not null )
		{
			for ( int i = 1; i < ordered.Count; i++ )
			{
				if ( ordered[i].Stint )
					stintIndices.Add( i );
			}
		}

		BuildRouteDistances();

		if ( stintIndices.Count < 3 )
		{
			Log.Warning( $"[RaceManager] Expected at least 3 stint checkpoints (checkpoint 0 plus at least two flagged Stint), found {stintIndices.Count}. " +
				"Tick 'Stint' on more RaceCheckpoints - stint gates are the mandatory timing/sector gates." );
		}

		return checkpoints.Count >= 2;
	}

	protected override void OnStart()
	{
		ResolveCheckpoints();

		// Snapshot the authored car arrangement before anything moves it - this is the grid's anchor.
		CaptureAuthoredGrid();

		// Auto-generate NFS Heat style low neon barriers at road junctions along the route
		BuildJunctionBarriers();
	}

	readonly List<GameObject> autoBarriers = new();

	public void ClearGeneratedBarriers()
	{
		foreach ( var go in autoBarriers )
		{
			if ( go.IsValid() )
				go.Destroy();
		}
		autoBarriers.Clear();
	}

	/// <summary>
	/// Detects sharp road turns (junctions) along the checkpoint route and spawns low neon
	/// turn barriers in NFS Heat style across the false straight exits.
	/// </summary>
	public void BuildJunctionBarriers()
	{
		// TODO(traffic-v3): barriers were RaceTurnBarrier components placed across the false straight
		// exits of sharp junctions, built from the checkpoint list. That component went with the old
		// racer system; the new racer layer brings its own turn furniture (and the junction geometry
		// now comes from the original game's junction footprints). Until then this only clears what an
		// earlier run generated.
		ClearGeneratedBarriers();
	}

	static string Ordinal( int n ) => n switch { 1 => "1st", 2 => "2nd", 3 => "3rd", _ => $"{n}th" };
}
