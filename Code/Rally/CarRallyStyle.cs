using System;
using Sandbox;

/// <summary>
/// Optional stage/run progress source consumed by <see cref="CarRallyStyle"/> to evaluate the
/// Clean Start bonus (driving the opening distance without off-road excursions or recoveries).
/// All other rally style tricks operate standalone without this interface.
/// </summary>
public interface IRallyRunProgress : IValid
{
	/// <summary>True while the timed run/stage is actively underway.</summary>
	bool IsRunning { get; }

	/// <summary>Distance progressed along the route in engine units (1 m = 39.37 u).</summary>
	float DistanceUnits { get; }

	/// <summary>Number of track recoveries triggered so far during this run.</summary>
	int Recoveries { get; }

	/// <summary>Cumulative distance driven off-road beyond the road shoulder, in metres.</summary>
	float OffRoadMetres { get; }
}

/// <summary>
/// Rally driving style scorer: technique events (left-foot braking, clean four-wheel landing,
/// handbrake hairpin), an optional section award (clean start via <see cref="IRallyRunProgress"/>),
/// and two drama awards (survived a heavy impact, close wall evasion). Every manoeuvre carries an
/// independent cooldown and is suppressed during uncontrolled crash drama except Survive and Evasion.
/// </summary>
[Title( "Car Rally Style" )]
[Category( "Vehicles" )]
[Icon( "stars" )]
public sealed class CarRallyStyle : Component
{
	/// <summary>The car being scored. Left empty, resolves the nearest <see cref="Car"/> up the hierarchy.</summary>
	[Property] public Car Car { get; set; }

	/// <summary>Optional run-progress source for Clean Start tracking. Auto-resolved on the same GameObject if unset.</summary>
	public IRallyRunProgress Run { get; set; }

	[Property, Group( "Points" )] public int LeftFootPoints { get; set; } = 5;
	[Property, Group( "Points" )] public int LandingPoints { get; set; } = 10;
	[Property, Group( "Points" )] public int HairpinPoints { get; set; } = 10;
	[Property, Group( "Points" )] public int CleanStartPoints { get; set; } = 20;

	/// <summary>Divisor turning raw style points into <see cref="StageScore"/>.</summary>
	[Property, Group( "Points" ), Range( 1f, 50f )] public float DivideBy { get; set; } = 5f;

	[Property, Group( "Cooldowns" )] public float LeftFootCooldown { get; set; } = 3f;
	[Property, Group( "Cooldowns" )] public float LandingCooldown { get; set; } = 2f;
	[Property, Group( "Cooldowns" )] public float HairpinCooldown { get; set; } = 2.5f;
	[Property, Group( "Cooldowns" )] public float SurviveCooldown { get; set; } = 5f;
	[Property, Group( "Cooldowns" )] public float EvasionCooldown { get; set; } = 4f;

	/// <summary>Opening distance (metres) that must be driven cleanly to earn Clean Start.</summary>
	[Property, Group( "Clean Start" )] public float CleanStartMetres { get; set; } = 500f;

	/// <summary>Maximum allowed off-road distance (metres) before Clean Start is forfeited.</summary>
	[Property, Group( "Clean Start" )] public float CleanStartMaxOffRoadMetres { get; set; } = 0.5f;

	[Property, Group( "Drama" )] public int SurvivePoints { get; set; } = 25;
	[Property, Group( "Drama" )] public int EvasionPoints { get; set; } = 15;
	[Property, Group( "Drama" )] public float SurviveMinKmh { get; set; } = 30f;
	[Property, Group( "Drama" )] public float SurviveMinUpright { get; set; } = 0.7f;
	[Property, Group( "Drama" )] public float SurviveMinSeconds { get; set; } = 0.8f;
	[Property, Group( "Drama" )] public float SurviveWindowSeconds { get; set; } = 6f;
	[Property, Group( "Drama" )] public float SurviveQuietSeconds { get; set; } = 0.6f;

	[Property, Group( "Thresholds" )] public float LeftFootMinKmh { get; set; } = 40f;
	[Property, Group( "Thresholds" )] public float HairpinMinKmh { get; set; } = 60f;
	[Property, Group( "Thresholds" )] public float HairpinDriftSeconds { get; set; } = 0.5f;
	[Property, Group( "Thresholds" )] public float LandingMinAirSeconds { get; set; } = 0.35f;

	[Property, Group( "Evasion" )] public float EvasionMinKmh { get; set; } = 60f;
	[Property, Group( "Evasion" )] public float EvasionProbeDistance { get; set; } = 170f;
	[Property, Group( "Evasion" )] public float EvasionProbeRadius { get; set; } = 50f;
	[Property, Group( "Evasion" )] public float EvasionMaxSurfaceNormalZ { get; set; } = 0.6f;
	[Property, Group( "Evasion" )] public float EvasionQuietSeconds { get; set; } = 1.5f;

	/// <summary>Total raw style points earned this stage.</summary>
	public int TotalPoints { get; private set; }

	/// <summary>Number of tricks awarded this stage.</summary>
	public int Tricks { get; private set; }

	/// <summary>Scaled score contribution: <see cref="TotalPoints"/> / <see cref="DivideBy"/>.</summary>
	public float StageScore => TotalPoints / MathF.Max( 0.01f, DivideBy );

	/// <summary>Label of the most recently awarded trick.</summary>
	public string LastTrick { get; private set; } = "";

	TimeSince sinceLeftFoot = 999f;
	TimeSince sinceLanding = 999f;
	TimeSince sinceHairpin = 999f;
	TimeSince sinceSurvive = 999f;
	TimeSince sinceEvasion = 999f;

	bool leftFootArmed = true;
	float airborneFor;
	float handbrakeDriftFor;
	bool dramaSeen;
	bool cleanStartPending = true;
	bool cleanStartIntact = true;

	const float UnitsToMetres = 0.0254f;

	/// <summary>Resets all scores, trick counts, clean-start tracking, and cooldowns for a new run.</summary>
	public void ResetStage()
	{
		TotalPoints = 0;
		Tricks = 0;
		LastTrick = "";
		leftFootArmed = true;
		airborneFor = 0f;
		handbrakeDriftFor = 0f;
		cleanStartPending = true;
		cleanStartIntact = true;

		sinceLeftFoot = 999f;
		sinceLanding = 999f;
		sinceHairpin = 999f;
		sinceSurvive = 999f;
		sinceEvasion = 999f;
		dramaSeen = false;
	}

	protected override void OnAwake()
	{
		Car ??= GetComponentInParent<Car>();
		Run ??= GetComponent<IRallyRunProgress>() ?? GetComponentInParent<IRallyRunProgress>();
	}

	protected override void OnFixedUpdate()
	{
		if ( Scene.IsEditor || Car is null || !Car.IsValid() || IsProxy )
			return;

		var kmh = Car.SpeedKmh;

		UpdateLeftFoot( kmh );
		UpdateLanding( kmh );
		UpdateHairpin( kmh );
		UpdateCleanStart();
		UpdateDrama( kmh );
		UpdateEvasion( kmh );
	}

	void UpdateLeftFoot( float kmh )
	{
		var overlap = Car.ThrottlePedal > 0.5f && Car.BrakeInput > 0.2f;

		if ( !overlap )
		{
			leftFootArmed = true;
			return;
		}

		if ( !leftFootArmed || sinceLeftFoot < LeftFootCooldown )
			return;

		leftFootArmed = false;

		if ( Car.IsDrifting && kmh > LeftFootMinKmh )
		{
			if ( Award( Backfire.Translate( "style.left_foot", "Left-Foot Braking" ), LeftFootPoints ) )
				sinceLeftFoot = 0f;
		}
	}

	void UpdateLanding( float kmh )
	{
		var allDown = AllFourDown();

		if ( !allDown )
		{
			airborneFor = MathF.Min( airborneFor + Time.Delta, 10f );
			return;
		}

		var flew = airborneFor;
		airborneFor = 0f;

		if ( flew < LandingMinAirSeconds || kmh < 20f || sinceLanding < LandingCooldown )
			return;

		if ( Car.TimeSinceCollision < flew )
			return;

		if ( Award( Backfire.Translate( "style.landing", "Clean Landing" ), LandingPoints ) )
			sinceLanding = 0f;
	}

	void UpdateHairpin( float kmh )
	{
		var sliding = Car.IsDrifting && Car.IsHandbrakeHeld && kmh > HairpinMinKmh;

		if ( sliding )
		{
			handbrakeDriftFor += Time.Delta;
			return;
		}

		var slid = handbrakeDriftFor;
		handbrakeDriftFor = 0f;

		if ( slid < HairpinDriftSeconds || sinceHairpin < HairpinCooldown )
			return;

		if ( Car.TimeSinceCollision < slid )
			return;

		if ( Award( Backfire.Translate( "style.hairpin", "Hairpin Drift" ), HairpinPoints ) )
			sinceHairpin = 0f;
	}

	void UpdateCleanStart()
	{
		if ( !cleanStartPending || !Run.IsValid() || !Run.IsRunning )
			return;

		var metres = Run.DistanceUnits * UnitsToMetres;

		if ( metres >= CleanStartMetres )
		{
			if ( cleanStartIntact )
			{
				if ( Award( Backfire.Translate( "style.clean_start", "Clean Start" ), CleanStartPoints ) )
					cleanStartPending = false;
				return;
			}

			cleanStartPending = false;
			Log.Info( $"[Backfire] style: clean start forfeited before {CleanStartMetres:F0} m" );
			return;
		}

		if ( Run.Recoveries > 0 )
		{
			if ( cleanStartIntact )
				Log.Info( $"[Backfire] style: clean start lost — recovery at {metres:F0} m" );
			cleanStartIntact = false;
			return;
		}

		if ( Run.OffRoadMetres > CleanStartMaxOffRoadMetres )
		{
			if ( cleanStartIntact )
				Log.Info( $"[Backfire] style: clean start lost — {Run.OffRoadMetres:F1} m off-road at {metres:F0} m" );
			cleanStartIntact = false;
		}
	}

	void UpdateDrama( float kmh )
	{
		if ( Car.IsInDrama )
			dramaSeen = true;

		if ( !dramaSeen )
			return;

		if ( Car.TimeSinceDrama > SurviveWindowSeconds )
		{
			dramaSeen = false;
			return;
		}

		if ( Car.TimeSinceDrama < SurviveMinSeconds )
			return;

		if ( !AllFourDown() || !IsUpright() || kmh < SurviveMinKmh )
			return;

		if ( Car.TimeSinceCollision < SurviveQuietSeconds || sinceSurvive < SurviveCooldown )
			return;

		dramaSeen = false;
		if ( Award( Backfire.Translate( "style.survived", "Survived" ), SurvivePoints, dramaLegal: true ) )
			sinceSurvive = 0f;
	}

	void UpdateEvasion( float kmh )
	{
		if ( kmh < EvasionMinKmh || sinceEvasion < EvasionCooldown )
			return;

		if ( Car.TimeSinceCollision < EvasionQuietSeconds )
			return;

		var body = Car.Rigidbody;
		if ( body is null || !body.IsValid() )
			return;

		var velocity = body.Velocity;
		if ( velocity.Length < 1f )
			return;

		var from = Car.WorldPosition;
		var to = from + velocity.Normal * EvasionProbeDistance;

		var trace = Scene.Trace
			.Sphere( EvasionProbeRadius, from, to )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( !trace.Hit )
			return;

		if ( MathF.Abs( trace.Normal.z ) > EvasionMaxSurfaceNormalZ )
			return;

		if ( Award( Backfire.Translate( "style.evasion", "Close Evasion" ), EvasionPoints, dramaLegal: true ) )
			sinceEvasion = 0f;
	}

	bool AllFourDown() =>
		Car.FrontAxle.Left.IsGrounded && Car.FrontAxle.Right.IsGrounded
		&& Car.RearAxle.Left.IsGrounded && Car.RearAxle.Right.IsGrounded;

	bool IsUpright() => Car.WorldRotation.Up.Dot( Vector3.Up ) > SurviveMinUpright;

	bool Award( string label, int points, bool dramaLegal = false )
	{
		if ( Car.IsInDrama && !dramaLegal )
		{
			Log.Info( $"[Backfire] style: {label} skipped during crash drama" );
			return false;
		}

		TotalPoints += points;
		Tricks++;
		LastTrick = label;

		Log.Info( $"[Backfire] style: {label} +{points} -> {TotalPoints} ({Tricks} tricks)" );
		return true;
	}
}
