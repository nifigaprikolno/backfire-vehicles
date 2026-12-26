using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Manages local-only environment probes attached to a vehicle prefab (e.g. a hood probe) so cubemap
/// captures only run on the machine actively driving the car (<see cref="Car.IsLocallyDriven"/>) and
/// hop in discrete world-space steps rather than recapturing every frame while moving.
/// </summary>
[Title( "Car Envmap (local)" )]
[Category( "Vehicles" )]
[Icon( "blur_on" )]
public sealed class CarEnvmapLocal : Component
{
	/// <summary>
	/// Optional host predicate returning true when an external scene reflection probe system owns
	/// local reflections and car-mounted probes should stand down to avoid duplicate captures.
	/// </summary>
	public static Func<Scene, bool> ExternalProbesActive { get; set; }

	/// <summary>Dev: <c>backfire_sit</c> puts the local on-foot player into the first player car's driver seat.</summary>
	[ConCmd( "backfire_sit" )]
	public static void SitCommand()
	{
		var scene = Game.ActiveScene;
		var car = scene?.GetAllComponents<Car>().FirstOrDefault( c => !c.IsAiControlled );
		var player = scene?.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy && !p.GameObject.Tags.Has( "ai" ) );
		if ( !car.IsValid() || !player.IsValid() || car.DriverSeat is null )
		{
			Log.Info( "[Backfire] sit: no car, no player or no driver seat" );
			return;
		}

		var seated = car.DriverSeat.TryEnter( player );
		Log.Info( $"[Backfire] sit: {(seated ? "seated" : "refused")}; occupant {(car.DriverSeat.Occupant.IsValid() ? car.DriverSeat.Occupant.GameObject.Name : "none")}, " +
			$"locally occupied {car.DriverSeat.IsLocallyOccupied}, locally driven {car.IsLocallyDriven}, uses seats {car.UsesSeats}" );
	}

	/// <summary>Dev: <c>backfire_envmap on|off</c> toggles car environment probe drivers and scene probes.</summary>
	[ConCmd( "backfire_envmap" )]
	public static void EnvmapCommand( string state = "off" )
	{
		var scene = Game.ActiveScene;
		if ( scene is null )
			return;

		var on = state == "on";
		foreach ( var drive in scene.Components.GetAll<CarEnvmapLocal>( FindMode.EverythingInSelfAndDescendants ) )
			drive.Enabled = on;

		var n = 0;
		foreach ( var probe in scene.GetAllComponents<EnvmapProbe>() )
		{
			if ( !on )
				probe.Enabled = false;
			n++;
		}
		Log.Info( $"[Backfire] envmap: probes {(on ? "driven again" : "OFF")} ({n} found)" );
	}

	protected override void OnEnabled()
	{
		wasOn = null;
		nextCheck = 0;
	}

	/// <summary>
	/// Distance (units) the car drives from its detached probes before they hop to the new position and recapture.
	/// 800 u is ~20 m (roughly one hop every 0.7 s at 100 km/h).
	/// </summary>
	[Property] public float HopDistance { get; set; } = 800f;

	Car car;
	TimeUntil nextCheck;
	bool? wasOn;

	readonly List<(EnvmapProbe Probe, Vector3 Offset)> detached = new();
	bool detachedDone;

	void Detach()
	{
		detachedDone = true;
		foreach ( var probe in GameObject.Components.GetAll<EnvmapProbe>( FindMode.EverythingInSelfAndDescendants ).ToList() )
		{
			var go = probe.GameObject;
			var offset = WorldTransform.PointToLocal( go.WorldPosition );
			go.SetParent( Scene, true );
			probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.OnEnabled;
			detached.Add( (probe, offset) );
		}
	}

	void Follow( bool all )
	{
		foreach ( var (probe, offset) in detached )
		{
			if ( !probe.IsValid() )
				continue;
			var target = WorldTransform.PointToWorld( offset );
			if ( !all && (probe.WorldPosition - target).LengthSquared < HopDistance * HopDistance )
				continue;
			probe.GameObject.WorldPosition = target;
			probe.GameObject.WorldRotation = Rotation.FromYaw( WorldRotation.Yaw() );
			probe.Dirty = true;
		}
	}

	protected override void OnDestroy()
	{
		foreach ( var (probe, _) in detached )
			if ( probe.IsValid() )
				probe.GameObject.Destroy();
		detached.Clear();
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor || !nextCheck )
			return;

		var paused = Backfire.IsScenePaused?.Invoke( Scene ) == true;
		if ( paused && !detachedDone )
			return;
		nextCheck = 0.25f;

		if ( !detachedDone )
			Detach();

		var on = !paused && WantsProbes();
		if ( on )
			Follow( all: on != wasOn );
		if ( on == wasOn )
			return;
		wasOn = on;

		foreach ( var (probe, _) in detached )
			if ( probe.IsValid() )
				probe.Enabled = on;
		Log.Info( $"[Backfire] envmap: {GameObject.Name} {(on ? "driven here: probes ON" : "not driven here: probes OFF")} ({detached.Count} found)" );
	}

	bool WantsProbes()
	{
		car ??= GetComponent<Car>();
		var externalOwnsReflections = ExternalProbesActive?.Invoke( Scene ) == true;
		return !externalOwnsReflections && car.IsValid() && !car.IsAiControlled && car.IsLocallyDriven;
	}
}
