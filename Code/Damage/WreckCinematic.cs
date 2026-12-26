using System;
using Sandbox;

/// <summary>
/// Total-loss impact camera: when a vehicle is wrecked (<see cref="CarDamage"/>), time slows down,
/// the camera leaves the cabin and orbits the impact zone while the chassis folds over
/// <see cref="FoldSeconds"/> with letterbox bars, then smoothly returns time scale and camera control.
/// </summary>
[Title( "Wreck Cinematic" )]
[Category( "Vehicles" )]
[Icon( "movie" )]
public sealed class WreckCinematic : Component, ICameraModifier
{
	/// <summary>Length of the shot, real seconds.</summary>
	[Property, Range( 1f, 10f )] public float Seconds { get; set; } = 4.5f;

	/// <summary>Speed of time during the shot (1 = normal).</summary>
	[Property, Range( 0.05f, 1f )] public float SlowMotion { get; set; } = 0.25f;

	/// <summary>How long the body takes to fold, real seconds (<see cref="CarDamage"/> reads this).</summary>
	[Property, Range( 0.2f, 5f )] public float FoldSeconds { get; set; } = 1.6f;

	/// <summary>Orbit distance from the impact zone (units) and elevation height.</summary>
	[Property] public float Distance { get; set; } = 150f;
	[Property] public float Height { get; set; } = 45f;

	/// <summary>Angular camera sweep during the shot, degrees.</summary>
	[Property, Range( 0f, 270f )] public float Sweep { get; set; } = 110f;

	[Property, Range( 20f, 100f )] public float FieldOfView { get; set; } = 55f;

	public bool IsPlaying { get; private set; }

	/// <summary>Last camera view produced by this modifier.</summary>
	public CameraView LastView { get; private set; }

	int ICameraModifier.CameraOrder => 10000;

	float startYaw;
	Vector3 focus;
	RealTimeSince sinceStart;
	float timeScaleBefore = 1f;

	/// <summary>Starts the shot at <paramref name="impactLocal"/> (car space), pushed in along <paramref name="inwardLocal"/>.</summary>
	public void Play( Vector3 impactLocal, Vector3 inwardLocal )
	{
		var outwards = -inwardLocal.WithZ( 0f );
		if ( outwards.LengthSquared < 0.01f )
			outwards = Vector3.Forward;
		var side = Vector3.Cross( outwards.Normal, Vector3.Up );
		var start = WorldRotation * (outwards.Normal * 0.6f + side * 0.8f).Normal;
		startYaw = MathF.Atan2( start.y, start.x ) * (180f / MathF.PI);
		focus = impactLocal * 0.5f + new Vector3( 0f, 0f, 14f );

		if ( !IsPlaying )
			timeScaleBefore = Scene.TimeScale > 0f ? Scene.TimeScale : 1f;
		IsPlaying = true;
		sinceStart = 0;
		Scene.TimeScale = SlowMotion;
		Log.Info( $"[Backfire] cinematic: wreck at {impactLocal:0}" );
	}

	public void Stop()
	{
		if ( !IsPlaying )
			return;
		IsPlaying = false;
		Scene.TimeScale = timeScaleBefore;
	}

	protected override void OnDisabled() => Stop();

	protected override void OnUpdate()
	{
		if ( !IsPlaying )
			return;

		var t = (float)sinceStart;
		if ( t >= Seconds )
		{
			Stop();
			return;
		}

		var back = Math.Clamp( (t - (Seconds - 1f)) / 1f, 0f, 1f );
		Scene.TimeScale = MathX.Lerp( SlowMotion, timeScaleBefore, back * back );

		DrawBars( t );
	}

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( !IsPlaying || camera != Scene.Camera )
			return;

		var t = Math.Clamp( (float)sinceStart / Seconds, 0f, 1f );
		var ease = t * t * (3f - 2f * t);
		var yaw = (startYaw + Sweep * ease) * (MathF.PI / 180f);

		var target = WorldTransform.PointToWorld( focus );
		var around = new Vector3( MathF.Cos( yaw ), MathF.Sin( yaw ), 0f ) * (Distance * (1f - 0.15f * ease));
		var wanted = target + around + Vector3.Up * (Height + 20f * ease);

		var tr = Scene.Trace.Ray( target, wanted ).Radius( 6f ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "player", "item", "debris" ).Run();
		var position = tr.Hit ? tr.HitPosition + tr.Normal * 6f : wanted;

		view.Position = position;
		view.Rotation = Rotation.LookAt( target - position, Vector3.Up );
		view.FieldOfView = FieldOfView;
		view.ZNear = 2f;
		LastView = view;
	}

	void DrawBars( float t )
	{
		if ( !Scene.Camera.IsValid() )
			return;

		var show = Math.Clamp( MathF.Min( t / 0.3f, (Seconds - t) / 0.4f ), 0f, 1f );
		var bar = Screen.Height * 0.11f * show;
		if ( bar < 1f )
			return;

		using var hud = Scene.Camera.BeginHud();
		hud.Fill = new Fill( Color.Black );
		hud.Stroke = Stroke.None;
		hud.Rect( new Rect( 0f, 0f, Screen.Width, bar ), default );
		hud.Rect( new Rect( 0f, Screen.Height - bar, Screen.Width, bar ), default );
	}
}
