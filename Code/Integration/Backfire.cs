using System;
using System.Linq;
using Sandbox;

/// <summary>Acoustic material family for vehicle collision and roadside prop impacts.</summary>
public enum CarImpactMaterial : byte
{
	Concrete, Metal, Wood, Plastic, Straw, Dirt, Sand, Snow, Glass
}

/// <summary>
/// Implemented by scene weather/atmosphere components that provide road wetness (0 = dry, 1 = soaked)
/// for surface tire audio and FX. Hotload-safe alternative to <see cref="Backfire.RoadWetnessProvider"/>.
/// </summary>
public interface IRoadWetnessSource
{
	/// <summary>Current road wetness at <paramref name="worldPosition"/>, 0..1.</summary>
	float GetRoadWetness( Vector3 worldPosition );
}

/// <summary>
/// Implemented by roadside props or custom obstacles to override <see cref="CarSound"/>'s default
/// physics-surface acoustic classification on collision.
/// </summary>
public interface ICarImpactSurface
{
	CarImpactMaterial ImpactMaterial { get; }

	/// <summary>True if a hard hit should layer chassis crush audio on top of the material sound.</summary>
	bool IsSolidImpact { get; }
}

/// <summary>Optional classifier mapping a collided object to an acoustic material and solidity.</summary>
public delegate bool ImpactMaterialResolver( GameObject other, out CarImpactMaterial material, out bool solid );

/// <summary>
/// The integration facade for games that embed Backfire as ONE mechanic among many. Everything
/// a host game needs to hook driving into its own economy, XP, garage and world systems lives here:
/// events flow OUT (race lifecycle, style awards, part installs, seat changes), and the single
/// veto hook <see cref="PartInstallApproval"/> flows IN. The library never touches money or
/// experience - it reports and asks, the game decides.
///
/// HOTLOAD NOTE: these are static events - a code hotload can drop subscribers. Subscribe in your
/// component's OnEnabled (not OnStart) so re-enable re-subscribes, and unsubscribe in OnDisabled.
/// </summary>
public static class Backfire
{
	// ------------------------------------------------------------------ race lifecycle ----------
	// Raised by RaceManager. RaceFinished fires when the PLAYER finishes; read Standings /
	// PlayerPosition / BestLapText off the manager for payout math.

	public static event Action<RaceManager> RaceStarted;
	public static event Action<Car, int, float> LapCompleted;   // car, lap number, lap time
	public static event Action<RaceManager> RaceFinished;

	// ------------------------------------------------------------------ style / score -----------

	/// <summary>Every style award as it lands (near miss, drift, airtime...). Feed XP from here.</summary>
	public static event Action<Car, StyleEvent> StyleAwarded;

	// ------------------------------------------------------------------ tuning economy ----------

	/// <summary>
	/// The game's chance to veto a part install (insufficient funds, part not owned, level gate).
	/// null = everything is allowed. Only consulted by <see cref="CarParts.TryInstall"/> - loading a
	/// saved <see cref="CarConfig"/> applies directly and never asks (the player already owns that).
	/// </summary>
	public static Func<Car, string, string, bool> PartInstallApproval;

	/// <summary>A part actually got installed through <see cref="CarParts.TryInstall"/>: car, slot, tier. Charge the wallet here.</summary>
	public static event Action<Car, string, string> PartInstalled;

	// ------------------------------------------------------------------ paint finish -----------
	//
	// car_paint.shader has a flake layer, a chameleon shift and a clearcoat - it does NOT have a
	// list of finishes. Which combinations of those a game sells, and what it calls them, is the
	// game's decision, so CarConfig stores the finish as a plain string and routes it through these
	// two hooks rather than pretending to know what "Pearl" means. Unset = paint is colour only,
	// exactly as before.

	/// <summary>Asked for the car's current finish name when a <see cref="CarConfig"/> is captured.</summary>
	public static Func<Car, string> PaintFinishReader;

	/// <summary>Told to put a saved finish name back on a car when a <see cref="CarConfig"/> is applied.</summary>
	public static Action<Car, string> PaintFinishWriter;

	// ------------------------------------------------------------------ environment / host hooks

	/// <summary>
	/// Optional road-wetness provider (0 = dry, 1 = soaked) consulted by <see cref="CarSound"/>
	/// before scanning for <see cref="IRoadWetnessSource"/> components in the scene. Unset + no
	/// scene source = 0 (dry unless the ground surface itself says puddle/water).
	/// </summary>
	public static Func<Scene, Vector3, float> RoadWetnessProvider;

	/// <summary>
	/// Optional hook for classifying collided objects into acoustic impact materials before
	/// <see cref="CarSound"/> checks <see cref="ICarImpactSurface"/> or <c>Surface.ResourceName</c>.
	/// Return true to supply an explicit material and solidity.
	/// </summary>
	public static ImpactMaterialResolver ImpactMaterialLookup;

	/// <summary>True while a host game is playing back a recorded replay rather than live gameplay.</summary>
	public static bool IsReplayPlayback { get; set; }

	/// <summary>Optional scene pause/generation predicate consulted by FX and optional extensions.</summary>
	public static Func<Scene, bool> IsScenePaused;

	/// <summary>Optional localization hook (key, fallback) -> localized string.</summary>
	public static Func<string, string, string> Localize;

	/// <summary>Returns the localized string for <paramref name="key"/>, or <paramref name="fallback"/> when no localizer is wired.</summary>
	public static string Translate( string key, string fallback ) => Localize is not null ? Localize( key, fallback ) : fallback;

	/// <summary>Global toggle for procedural windscreen/glass crack rendering in damage extensions.</summary>
	public static bool EnableGlassCracks { get; set; } = true;

	// ------------------------------------------------------------------ seat --------------------

	public static event Action<Car> DriverEntered;
	public static event Action<Car> DriverExited;

	// ------------------------------------------------------------------ car lifecycle -----------

	/// <summary>SwapCar completed: (old car - already being destroyed, new car). Update your references.</summary>
	public static event Action<Car, Car> CarSwapped;

	/// <summary>A car created through <see cref="SpawnCar"/> (SwapCar's spawns included).</summary>
	public static event Action<Car> CarSpawned;

	// ------------------------------------------------------------------ raisers (library-internal)

	internal static void RaiseRaceStarted( RaceManager rm ) => RaceStarted?.Invoke( rm );
	internal static void RaiseLapCompleted( Car car, int lap, float time ) => LapCompleted?.Invoke( car, lap, time );
	internal static void RaiseRaceFinished( RaceManager rm ) => RaceFinished?.Invoke( rm );
	internal static void RaiseStyleAwarded( Car car, StyleEvent e ) => StyleAwarded?.Invoke( car, e );
	internal static void RaisePartInstalled( Car car, string slot, string tier ) => PartInstalled?.Invoke( car, slot, tier );
	internal static void RaiseDriverEntered( Car car ) => DriverEntered?.Invoke( car );
	internal static void RaiseDriverExited( Car car ) => DriverExited?.Invoke( car );

	/// <summary>A <see cref="CarSeat"/> changed occupant, on every machine: (car, seat, previous, current). Either player may be null.</summary>
	public static event Action<Car, CarSeat, PlayerController, PlayerController> SeatOccupantChanged;

	internal static void RaiseSeatOccupantChanged( Car car, CarSeat seat, PlayerController previous, PlayerController current )
		=> SeatOccupantChanged?.Invoke( car, seat, previous, current );

	// ------------------------------------------------------------------ spawn / swap ------------

	public enum CarControl
	{
		/// <summary>Parked: no driver flags, the parking lock freezes it in place.</summary>
		None,
		Player,
		/// <summary>Flags the car AI-controlled. A route/driver must come from the prefab (e.g. an AI racer prefab) or be attached by the caller.</summary>
		Ai,
	}

	public class CarSpawnOptions
	{
		/// <summary>Car prefab to instantiate. null builds a minimal library car on the placeholder sphere - enough for prototypes with zero assets.</summary>
		public GameObject Prefab;
		public Vector3 Position;
		public Rotation Rotation = Rotation.Identity;
		/// <summary>Setup to apply after spawn (parts, tuning, paint). null = as authored / stock.</summary>
		public CarConfig Config;
		public CarControl Control = CarControl.None;
		/// <summary>Body tint override on top of Config (the tint-driven paint reads renderer Tint).</summary>
		public Color? Paint;
	}

	/// <summary>Spawn a drivable car from game logic. Returns the live Car component.</summary>
	public static Car SpawnCar( Scene scene, CarSpawnOptions options )
	{
		if ( scene is null || options is null )
			return null;

		GameObject go;

		if ( options.Prefab.IsValid() )
		{
			go = options.Prefab.Clone( options.Position, options.Rotation );
			go.WorldPosition = options.Position;
			go.WorldRotation = options.Rotation;
		}
		else
		{
			// The zero-asset car: placeholder sphere body, sphere collider, stock axles. It drives -
			// comically, but honestly - which is exactly what a prototype needs.
			go = new GameObject( true, "backfire car" );
			go.WorldPosition = options.Position;
			go.WorldRotation = options.Rotation;
			go.Tags.Add( "car" );

			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = Model.Load( "models/placeholder_car.vmdl" );

			var collider = go.AddComponent<SphereCollider>();
			collider.Radius = 30f;

			var body = go.AddComponent<Rigidbody>();
			body.MassOverride = 810f;

			go.AddComponent<Car>();
			go.AddComponent<CarParts>();
			go.AddComponent<CarTuning>();
			go.AddComponent<CarCustomParts>();
		}

		go.NetworkSpawn();

		var car = go.GetComponent<Car>();
		if ( !car.IsValid() )
		{
			Log.Warning( "[Backfire] SpawnCar: prefab has no Car component" );
			return null;
		}

		options.Config?.ApplyTo( car );

		if ( options.Paint is { } paint )
		{
			var body = car.GetComponent<ModelRenderer>();
			if ( body is not null )
				body.Tint = paint;
		}

		car.IsPlayerControlled = options.Control == CarControl.Player;
		car.IsAiControlled = options.Control == CarControl.Ai;

		CarSpawned?.Invoke( car );
		return car;
	}

	/// <summary>
	/// Replace a live car with another (prefab + optional config) in place: same transform, same
	/// motion (optionally), same control flags; every <see cref="CarCamera"/> tracking the old car
	/// retargets to the new one. The old car is destroyed. Returns the new Car.
	/// </summary>
	public static Car SwapCar( Car current, GameObject prefab, CarConfig config = null, bool preserveMotion = true )
	{
		if ( !current.IsValid() )
			return null;

		var scene = current.Scene;
		var velocity = current.Rigidbody.IsValid() ? current.Rigidbody.Velocity : Vector3.Zero;
		var angular = current.Rigidbody.IsValid() ? current.Rigidbody.AngularVelocity : Vector3.Zero;

		var replacement = SpawnCar( scene, new CarSpawnOptions
		{
			Prefab = prefab,
			Position = current.WorldPosition,
			Rotation = current.WorldRotation,
			Config = config,
			Control = current.IsPlayerControlled ? CarControl.Player
				: current.IsAiControlled ? CarControl.Ai
				: CarControl.None,
		} );

		if ( !replacement.IsValid() )
			return null;

		if ( preserveMotion && replacement.Rigidbody.IsValid() )
		{
			replacement.Rigidbody.Velocity = velocity;
			replacement.Rigidbody.AngularVelocity = angular;
		}

		// Every camera that was watching the old car watches the new one (Target is a GameObject).
		foreach ( var cam in scene.GetAllComponents<CarCamera>() )
		{
			if ( cam.Target == current.GameObject )
				cam.Target = replacement.GameObject;
		}

		CarSwapped?.Invoke( current, replacement );
		current.GameObject.Destroy();

		return replacement;
	}
}
