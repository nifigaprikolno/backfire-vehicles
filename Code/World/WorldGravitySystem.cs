using System;
using Sandbox;

/// <summary>
/// Optional scene system that maintains real-world Earth gravity (9.81 m/s² = 386.22047 u/s² at
/// 1 u = 0.0254 m) across non-additive scene loads where <see cref="Scene"/> recreates
/// <see cref="PhysicsWorld"/> at s&amp;box's default -850.
///
/// Opt-in by default (<see cref="Enabled"/> = <see langword="false"/>) so projects using
/// <see cref="CarGravityPreset.Sbox850"/> keep stock gravity unless explicitly enabled in
/// Scene Properties (<c>WorldGravitySystem.Enabled</c>).
/// </summary>
[Title( "World Gravity" )]
[Icon( "south" )]
public sealed class WorldGravitySystem : GameObjectSystem<WorldGravitySystem>
{
	/// <summary>Exact real-world Earth gravity: 9.81 m/s² ÷ 0.0254 m/u = 386.22047244... (float32: 386.220459).</summary>
	public const float RealGravity = 386.22047f;
	public static readonly Vector3 RealGravityVector = new( 0f, 0f, -RealGravity );

	public const float DefaultPlayerJumpSpeed = 160f; // Above the 140 u/s NonJumpVelocity stick threshold; ~84 cm jump height at 1g.
	public const float LegacyJumpSpeedThreshold = 220f; // Catches stock 268.33 / 300 jump speeds tuned for -850 gravity.

	bool _enabled;
	Vector3 _gravity = RealGravityVector;
	TimeUntil nextPlayerCheck;

	/// <summary>
	/// Enables automatic gravity application and post-reload repair for this scene.
	/// Defaults to <see langword="false"/> so consuming projects opt in explicitly.
	/// </summary>
	[Property, Title( "Enabled" )]
	public bool Enabled
	{
		get => _enabled;
		set
		{
			_enabled = value;
			if ( _enabled )
				ApplyGravity( force: true );
		}
	}

	/// <summary>
	/// When true (and <see cref="Enabled"/> is true), automatically scales down stock -850
	/// <see cref="PlayerController.JumpSpeed"/> and disables bunny-hopping for real-world 1g feel.
	/// </summary>
	[Property, Title( "Adjust Player Jump For Real Gravity" )]
	public bool AdjustPlayerJumpForRealGravity { get; set; } = false;

	/// <summary>
	/// Scene gravity vector in units/s² serialized under <c>SceneProperties.GameObjectSystems.WorldGravitySystem</c>.
	/// Applied automatically when <see cref="Enabled"/> is true.
	/// </summary>
	[Property, Title( "Gravity" )]
	public Vector3 Gravity
	{
		get => _gravity;
		set
		{
			// Guard against default(Vector3) coming from unconfigured Systems.config / Inspector reset.
			_gravity = value.LengthSquared < 1e-4f ? RealGravityVector : value;
			if ( _enabled )
				ApplyGravity( force: true );
		}
	}

	public WorldGravitySystem( Scene scene ) : base( scene )
	{
		Listen( Stage.SceneLoaded, -1000, OnSceneLoaded, "WorldGravitySceneLoaded" );
		Listen( Stage.StartFixedUpdate, -1000, EnsureGravity, "WorldGravityFixedEnsure" );
		Listen( Stage.StartUpdate, -100, Tick, "WorldGravityEnsure" );
	}

	void OnSceneLoaded()
	{
		if ( !_enabled )
			return;

		// Scene.BuildScene() deletes and lazily recreates PhysicsWorld at -850 across non-additive scene loads.
		ApplyGravity( force: true );
	}

	void EnsureGravity()
	{
		if ( !_enabled )
			return;

		ApplyGravity( force: false );
	}

	void ApplyGravity( bool force )
	{
		var pw = Scene?.PhysicsWorld;
		if ( pw is null )
			return;

		if ( force )
		{
			if ( pw.Gravity != _gravity )
				pw.Gravity = _gravity;
			return;
		}

		// Repair engine-default resets (-850 s&box / -800 legacy Source) while preserving intentional slope-test vectors.
		var len = pw.Gravity.Length;
		if ( MathF.Abs( len - 850f ) < 10f || MathF.Abs( len - 800f ) < 10f )
			pw.Gravity = _gravity;
	}

	void Tick()
	{
		if ( !_enabled || Scene is null )
			return;

		EnsureGravity();

		if ( Scene.IsEditor || !AdjustPlayerJumpForRealGravity )
			return;

		if ( nextPlayerCheck > 0f )
			return;

		nextPlayerCheck = 0.5f;
		foreach ( var pc in Scene.GetAllComponents<PlayerController>() )
		{
			if ( pc.JumpSpeed > LegacyJumpSpeedThreshold )
				pc.JumpSpeed = DefaultPlayerJumpSpeed;

			if ( pc.GetComponent<Sandbox.Movement.MoveModeWalk>() is { } walk && walk.EnableBunnyHopping )
				walk.EnableBunnyHopping = false;
		}
	}
}
