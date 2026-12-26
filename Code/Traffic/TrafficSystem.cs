using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Ambient traffic for the imported city: keeps <see cref="MaxCars"/> cars alive on the baked
/// network around the player.
///
/// This is the scene-side owner of a <see cref="TrafficNetworkResource"/> - drop it on the "Traffic"
/// object (where <see cref="TrafficSignalNetwork"/> already lives), point <see cref="Network"/> at
/// the .trafficnet file, press Play. It exists to make the bake CHECKABLE in the scene: the paths,
/// their heights and the junction hand-overs are what is being looked at, so there is a
/// <see cref="DebugDraw"/> overlay that draws the baked line around the player, marks the junction
/// crossings and the dead ends, and tags every car it spawns with "traffic" so the rest of the
/// project can tell them from the player's car.
///
/// WHY KINEMATIC (TRAFFIC-V3-DESIGN.md 3.1): the position and heading come from the arc length along
/// a baked line, so no controller integrates a heading error and a car cannot end up in a pavement,
/// on a roof, or spiralling off the road - which is exactly how the previous traffic system failed
/// in every case we measured. Making a hit car PHYSICAL is a later stage; this one is the paths.
///
/// UNITS: every property here is METRES (SI, what a human reads), and this class converts to engine
/// units with <see cref="TrafficNetwork.UnitsPerMetre"/> on the way in - so there are exactly two
/// conversion boundaries in the traffic module: here and inside TrafficNetwork, and the baked file
/// stays in metres like the game it came from.
///
/// DEAD ENDS: 120 of the 152 baked paths have no way on. A car that reaches one is recycled to
/// another part of the network rather than left standing (the design's answer for the 350 dead-end
/// corridors in the data - see TRAFFIC-V3-DESIGN.md 2.2a).
/// </summary>
[Title( "Traffic System" )]
[Category( "Traffic" )]
[Icon( "traffic" )]
public sealed class TrafficSystem : Component
{
	/// <summary>The baked network. Leave empty and the system loads
	/// <see cref="DefaultNetworkPath"/> instead, so dropping this component on an object is enough
	/// to see traffic.</summary>
	[Property] public new TrafficNetworkResource Network { get; set; }

	/// <summary>Where <see cref="Network"/> falls back to. Relative to Assets/.</summary>
	public const string DefaultNetworkPath = "traffic/bayview_v3.trafnet";

	/// <summary>Car models to spawn. Empty means <see cref="DefaultFleet"/>, which is the set of
	/// traffic cars already imported from the original game.</summary>
	[Property, Group( "Fleet" )] public List<Model> Fleet { get; set; } = new();

	/// <summary>Hard cap on simultaneously existing cars. They are kinematic bodies with a model
	/// renderer each, so this is a draw-call budget rather than a physics one.</summary>
	[Property, Group( "Fleet" )] public int MaxCars { get; set; } = 14;

	/// <summary>Spread of speed over the baked limit. The bake gives one limit per path; without
	/// this every car on a street drives in a convoy at exactly that speed.</summary>
	[Property, Group( "Fleet" ), Range( 0.5f, 1.0f )] public float SlowestFactor { get; set; } = 0.85f;
	[Property, Group( "Fleet" ), Range( 1.0f, 1.5f )] public float FastestFactor { get; set; } = 1.15f;

	/// <summary>How far above the baked height a car's origin sits, metres. The baked height comes
	/// from the city's own road edges, so this is the model's origin-to-road gap, not a terrain
	/// correction: raise it if the cars sit buried in the asphalt.</summary>
	[Property, Group( "Fleet" )] public float RideHeight { get; set; } = 0f;

	/// <summary>Yaw correction for the models, degrees. s&box models face +X and these came from
	/// the original game's own cars, so 0 is the expected value; this exists so a car that drives
	/// backwards is a one-field fix in the scene rather than a rebuild.</summary>
	[Property, Group( "Fleet" )] public float ModelYaw { get; set; } = 0f;

	/// <summary>Spawn annulus around the observer, metres.</summary>
	[Property, Group( "Spawn" )] public float SpawnNear { get; set; } = 70f;
	[Property, Group( "Spawn" )] public float SpawnFar { get; set; } = 350f;

	/// <summary>A car past this distance from the observer is despawned, metres.</summary>
	[Property, Group( "Spawn" )] public float DespawnFar { get; set; } = 550f;

	/// <summary>Minimum plan distance between two cars (metres), so a spawn never lands inside a car
	/// that is already there.</summary>
	[Property, Group( "Spawn" )] public float MinSpacing { get; set; } = 18f;

	[Property, Group( "Editor" )] public bool DebugDraw { get; set; } = true;

	/// <summary>How much of the network the overlay draws around the player, metres. Every sample
	/// within it costs a line, so this is a view distance, not a filter on the network.</summary>
	[Property, Group( "Editor" )] public float DebugRadius { get; set; } = 220f;

	/// <summary>Draw the way-on points and the dead ends. The single most useful thing to look at
	/// while the table of ways on is being judged.</summary>
	[Property, Group( "Editor" )] public bool DebugJunctions { get; set; } = true;

	/// <summary>The live network. Null until the resource is loaded, and every car checks it.</summary>
	public TrafficNetwork Net { get; private set; }

	/// <summary>Pending save bridge for Editor: picked up by Editor/TrafficNetworkSave to flush to disk.</summary>
	public static TrafficNetworkResource PendingSave { get; set; }
	public static string PendingJson { get; set; }

	/// <summary>Engine units - what <see cref="TrafficCar"/> expects.</summary>
	public float RideHeightUnits => RideHeight * TrafficNetwork.UnitsPerMetre;

	public Rotation ModelYawRotation => Rotation.FromYaw( ModelYaw );

	readonly List<TrafficCar> cars = new();
	readonly List<TrafficCar> puntedCars = new();
	int spawnSalt;
	float nextSpawnAt;
	bool loggedEmptyFleet;

	/// <summary>Seconds between two spawns while the fleet is filling. 0.08 s fills fourteen cars in
	/// about a second, which reads as traffic arriving rather than as a stutter.</summary>
	const float SpawnInterval = 0.08f;

	/// <summary>Seconds before trying again after a spawn attempt found nowhere to put a car.</summary>
	const float EmptyRetrySeconds = 0.5f;

	/// <summary>The imported traffic cars of the original game. Used when <see cref="Fleet"/> is
	/// empty, so the scene needs no setup beyond pointing at the network.</summary>
	public static readonly string[] DefaultFleet =
	{
		"models/traffic/traffic_vw_golf_vr6.vmdl",
		"models/traffic/traffic_vw_golf_5_gti.vmdl",
		"models/traffic/traffic_toyota_camry.vmdl",
		"models/traffic/traffic_honda_jazz.vmdl",
		"models/traffic/traffic_tesla_model3.vmdl",
		"models/traffic/traffic_nissan_leaf.vmdl",
		"models/traffic/traffic_volvo_v70.vmdl",
		"models/traffic/traffic_mercedes_a200.vmdl",
		"models/traffic/traffic_toyota_prius_taxi.vmdl",
		"models/traffic/traffic_ford_transit.vmdl",
		"models/traffic/traffic_mitsubishi_89colt.vmdl",
		"models/traffic/traffic_vw_beetle.vmdl",
	};

	public int CarCount => cars.Count;

	// ---- lifecycle --------------------------------------------------------------------------------

	protected override void OnEnabled()
	{
		Log.Info( $"[Traffic] Network property: {(Network != null ? $"set ({Network.ResourcePath}, usable={Network.IsUsable}, paths={Network.Paths?.Count})" : "null")}" );
		var fallback1 = ResourceLibrary.Get<TrafficNetworkResource>( DefaultNetworkPath );
		Log.Info( $"[Traffic] Fallback '{DefaultNetworkPath}': {(fallback1 != null ? $"found (v={fallback1.Version}, reg='{fallback1.Region}', paths={fallback1.Paths?.Count})" : "null")}" );
		var fallback2 = ResourceLibrary.Get<TrafficNetworkResource>( "traffic/bayview_v3" );
		Log.Info( $"[Traffic] Fallback 'traffic/bayview_v3': {(fallback2 != null ? $"found (usable={fallback2.IsUsable}, paths={fallback2.Paths?.Count})" : "null")}" );

		var chosen = ( Network != null && Network.IsUsable ) ? Network : ( fallback1 ?? fallback2 );
		Net = TrafficNetwork.Load( chosen );

		if ( Net is null )
		{
			Log.Warning( "[Traffic] no network: set Network on the Traffic System component, or bake " +
						 $"Assets/{DefaultNetworkPath}. Traffic stays off." );
			return;
		}

		foreach ( var warning in Net.Warnings )
			Log.Warning( $"[Traffic] network: {warning}" );

		Log.Info( $"[Traffic] {Net.Count} paths from {Net.Region}, " +
				  $"{Net.Query.Warnings.Count} load warnings" );

		SpawnUpTo( ObserverPosition() );
	}

	protected override void OnDisabled()
	{
		foreach ( var car in cars.ToArray() )
			car?.GameObject?.Destroy();
		cars.Clear();

		foreach ( var car in puntedCars.ToArray() )
			car?.GameObject?.Destroy();
		puntedCars.Clear();

		Net = null;
	}

	protected override void OnUpdate()
	{
		if ( Net is null )
			return;

		var observer = ObserverPosition();
		RetireDistant( observer );
		SpawnUpTo( observer );

		if ( DebugDraw )
			DrawDebug( observer );
	}

	// ---- spawning ---------------------------------------------------------------------------------

	/// <summary>
	/// Fill the fleet a car at a time. A spawn walks the whole network looking for a spot that suits
	/// the annulus, so fourteen of them in one frame is a visible hitch on the first frame of Play -
	/// and while the fleet is short because the player is somewhere with no road near, the search
	/// backs off instead of running every tick.
	/// </summary>
	void SpawnUpTo( Vector3 observer )
	{
		if ( cars.Count >= MaxCars || Time.Now < nextSpawnAt )
			return;

		nextSpawnAt = Time.Now + ( SpawnOne( observer ) ? SpawnInterval : EmptyRetrySeconds );
	}

	bool SpawnOne( Vector3 observer )
	{
		var salt = ++spawnSalt;
		if ( !Net.TrySpawnNear( observer, SpawnNear * TrafficNetwork.UnitsPerMetre,
								SpawnFar * TrafficNetwork.UnitsPerMetre, salt,
								out var path, out _, out var position, out _ ) )
			return false;

		// Never materialise a car inside one that is already there.
		var spacing = MinSpacing * TrafficNetwork.UnitsPerMetre;
		foreach ( var other in cars )
		{
			if ( other is null || !other.IsValid() ) continue;
			if ( other.PlanDistanceTo( position ) < spacing ) return false;
		}

		var model = PickModel( salt );
		if ( model is null || !model.IsValid() )
		{
			if ( !loggedEmptyFleet )
			{
				Log.Warning( "[Traffic] no usable car model: fill Fleet, or check that " +
							 $"Assets/{DefaultFleet[0]} still exists. No traffic spawned." );
				loggedEmptyFleet = true;
			}
			return false;
		}

		var go = new GameObject( true, $"Traffic Car" );
		go.Tags.Add( "traffic" );
		go.SetParent( GameObject );

		var renderer = go.Components.Create<ModelRenderer>();
		renderer.Model = model;

		var rb = go.Components.Create<Rigidbody>();
		rb.MotionEnabled = false;
		rb.MassOverride = 1200f;

		var bounds = model.Bounds;
		var col = go.Components.Create<BoxCollider>();
		col.Center = bounds.Center + Vector3.Up * 2f;
		col.Scale = new Vector3( bounds.Size.x * 0.95f, bounds.Size.y * 0.95f, bounds.Size.z * 0.90f );

		var car = go.Components.Create<TrafficCar>();
		car.Owner = this;
		car.Rigidbody = rb;
		car.Collider = col;
		car.Path = path;
		car.Salt = salt;
		car.PathName = Net.NameOf( path );
		car.SpeedScale = SlowestFactor + (FastestFactor - SlowestFactor) *
						 ( ( salt * 2654435761u % 1000 ) / 999f );
		car.S = Net.LengthOf( path ) * ( ( salt * 40503u % 1000 ) / 999f );

		cars.Add( car );
		return true;
	}

	Model PickModel( int salt )
	{
		if ( Fleet is { Count: > 0 } )
			return Fleet[(int)( (uint)salt % (uint)Fleet.Count )];

		var path = DefaultFleet[(int)( (uint)salt % (uint)DefaultFleet.Length )];
		return Model.Load( path );
	}

	void RetireDistant( Vector3 observer )
	{
		var limit = DespawnFar * TrafficNetwork.UnitsPerMetre;

		for ( var i = cars.Count - 1; i >= 0; i-- )
		{
			var car = cars[i];
			if ( car is null || !car.IsValid() )
			{
				cars.RemoveAt( i );
				continue;
			}

			if ( ( car.WorldPosition - observer ).Length < limit )
				continue;

			car.GameObject.Destroy();
			cars.RemoveAt( i );
		}

		for ( var i = puntedCars.Count - 1; i >= 0; i-- )
		{
			var car = puntedCars[i];
			if ( car is null || !car.IsValid() )
			{
				puntedCars.RemoveAt( i );
				continue;
			}

			if ( ( car.WorldPosition - observer ).Length < limit )
				continue;

			car.GameObject.Destroy();
			puntedCars.RemoveAt( i );
		}
	}

	/// <summary>A car reached a path with no way on. It is retired here and the fleet tops itself
	/// back up on the next tick, which is the whole respawn policy of this stage.</summary>
	public void OnDeadEnd( TrafficCar car )
	{
		if ( car is null ) return;
		cars.Remove( car );
		car.GameObject?.Destroy();
	}

	/// <summary>
	/// Car was struck by a racer and transitioned into dynamic physics. Move it out of the active
	/// fleet so it frees up a slot for ambient traffic, while keeping track of it until it settles.
	/// </summary>
	public void OnCarPunted( TrafficCar car )
	{
		if ( car is null ) return;
		if ( cars.Remove( car ) )
		{
			puntedCars.Add( car );
		}
	}

	/// <summary>
	/// A punted car has come to a stop or timed out: destroy it.
	/// </summary>
	public void RetirePunted( TrafficCar car )
	{
		if ( car is null ) return;
		puntedCars.Remove( car );
		if ( car.IsValid() )
			car.GameObject?.Destroy();
	}

	/// <summary>Throw the fleet away and rebuild it - a scene button, because watching respawns
	/// work is most of what this component is for.</summary>
	[Button( "Respawn Fleet" ), Group( "Editor" )]
	public void Respawn()
	{
		foreach ( var car in cars.ToArray() )
			car?.GameObject?.Destroy();
		cars.Clear();

		foreach ( var car in puntedCars.ToArray() )
			car?.GameObject?.Destroy();
		puntedCars.Clear();

		nextSpawnAt = 0f;
		SpawnUpTo( ObserverPosition() );
		Log.Info( $"[Traffic] respawned {cars.Count} cars over {Net?.Count ?? 0} paths" );
	}

	/// <summary>
	/// Traces real road/terrain geometry heights from the active S&Box scene using physics raycasts.
	/// Walks along all baked paths and updates their Z coordinates, constrained to maintain
	/// flyover/underpass separation on multi-level junctions. Saves result back to disk.
	/// </summary>
	[Button( "Trace Heights From Scene" ), Group( "Bake" )]
	public void TraceHeightsFromScene()
	{
		var netResource = Network ?? ResourceLibrary.Get<TrafficNetworkResource>( DefaultNetworkPath );
		if ( netResource == null || netResource.Paths == null || netResource.Paths.Count == 0 )
		{
			Log.Warning( "[Traffic] No network resource loaded to trace heights!" );
			return;
		}

		Log.Info( $"[Traffic] Starting height trace across {netResource.Paths.Count} paths..." );
		int totalPoints = 0;
		int hitCount = 0;
		int missCount = 0;

		foreach ( var path in netResource.Paths )
		{
			if ( path.Points == null || path.Points.Count == 0 ) continue;
			totalPoints += path.Points.Count;

			float? lastZMetres = null;

			for ( int i = 0; i < path.Points.Count; i++ )
			{
				var pt = path.Points[i];
				float wx = pt.x * TrafficNetwork.UnitsPerMetre;
				float wy = pt.y * TrafficNetwork.UnitsPerMetre;

				SceneTraceResult tr = default;
				// 1. Try constrained vertical window around previous point (+6m to -10m)
				// This ensures we stay on the same level of flyovers / multilevel interchanges
				if ( lastZMetres.HasValue )
				{
					float zUnits = lastZMetres.Value * TrafficNetwork.UnitsPerMetre;
					tr = Scene.Trace.Ray( new Vector3( wx, wy, zUnits + 250f ), new Vector3( wx, wy, zUnits - 400f ) )
						.WithoutTags( "traffic", "car", "player", "trigger" )
						.Run();
				}

				// 2. If no prior height or window missed (e.g. sharp ramp entry), sweep whole column
				if ( !tr.Hit )
				{
					tr = Scene.Trace.Ray( new Vector3( wx, wy, 25000f ), new Vector3( wx, wy, -5000f ) )
						.WithoutTags( "traffic", "car", "player", "trigger" )
						.Run();
				}

				if ( tr.Hit )
				{
					float zMetres = tr.HitPosition.z / TrafficNetwork.UnitsPerMetre;
					path.Points[i] = new Vector3( pt.x, pt.y, zMetres );
					lastZMetres = zMetres;
					hitCount++;
				}
				else
				{
					if ( lastZMetres.HasValue )
						path.Points[i] = new Vector3( pt.x, pt.y, lastZMetres.Value );
					missCount++;
				}
			}
		}

		Log.Info( $"[Traffic] Height trace finished: {hitCount}/{totalPoints} points hit geometry ({missCount} missed/bridged)." );
		SaveNetworkResourceToDisk( netResource, "traffic/bayview_v3.trafnet" );
	}

	void SaveNetworkResourceToDisk( TrafficNetworkResource net, string filename )
	{
		var sb = new System.Text.StringBuilder();
		sb.AppendLine( "{" );
		sb.AppendLine( $" \"Version\": {net.Version}," );
		sb.AppendLine( $" \"Region\": \"{net.Region}\"," );
		sb.AppendLine( $" \"Source\": \"{net.Source}\"," );
		sb.AppendLine( $" \"Notes\": \"{net.Notes}\"," );
		sb.AppendLine( " \"Paths\": [" );

		for ( int p = 0; p < net.Paths.Count; p++ )
		{
			var path = net.Paths[p];
			sb.AppendLine( "  {" );
			sb.AppendLine( $"   \"Id\": {path.Id}," );
			sb.AppendLine( $"   \"Name\": \"{path.Name}\"," );
			sb.AppendLine( $"   \"Lanes\": {path.Lanes}," );
			sb.AppendLine( $"   \"Step\": {path.Step.ToString( System.Globalization.CultureInfo.InvariantCulture )}," );
			sb.AppendLine( $"   \"Length\": {path.Length.ToString( "0.000", System.Globalization.CultureInfo.InvariantCulture )}," );
			sb.AppendLine( $"   \"Pieces\": [{(path.Pieces != null ? string.Join( ", ", path.Pieces ) : "")}]," );
			sb.AppendLine( $"   \"Joins\": [{(path.Joins != null ? string.Join( ", ", path.Joins.Select( j => j.ToString( "0.0", System.Globalization.CultureInfo.InvariantCulture ) ) ) : "")}]," );

			sb.AppendLine( "   \"Points\": [" );
			for ( int i = 0; i < path.Points.Count; i++ )
			{
				var pt = path.Points[i];
				string comma = ( i < path.Points.Count - 1 ) ? "," : "";
				sb.AppendLine( $"    \"{pt.x.ToString( "0.000", System.Globalization.CultureInfo.InvariantCulture )},{pt.y.ToString( "0.000", System.Globalization.CultureInfo.InvariantCulture )},{pt.z.ToString( "0.000", System.Globalization.CultureInfo.InvariantCulture )}\"{comma}" );
			}
			sb.AppendLine( "   ]," );

			sb.AppendLine( $"   \"Speed\": [{(path.Speed != null ? string.Join( ", ", path.Speed.Select( s => s.ToString( "0.00", System.Globalization.CultureInfo.InvariantCulture ) ) ) : "")}]," );

			sb.AppendLine( "   \"Successors\": [" );
			if ( path.Successors != null )
			{
				for ( int s = 0; s < path.Successors.Count; s++ )
				{
					var link = path.Successors[s];
					string comma = ( s < path.Successors.Count - 1 ) ? "," : "";
					sb.AppendLine( $"    {{ \"Path\": {link.Path}, \"At\": {link.At.ToString( "0.00", System.Globalization.CultureInfo.InvariantCulture )}, \"Gap\": {link.Gap.ToString( "0.00", System.Globalization.CultureInfo.InvariantCulture )}, \"Angle\": {link.Angle.ToString( "0.00", System.Globalization.CultureInfo.InvariantCulture )} }}{comma}" );
				}
			}
			sb.AppendLine( "   ]" );

			string pComma = ( p < net.Paths.Count - 1 ) ? "," : "";
			sb.AppendLine( $"  }}{pComma}" );
		}

		sb.AppendLine( " ]" );
		sb.AppendLine( "}" );

		FileSystem.Data.WriteAllText( filename, sb.ToString() );
		PendingJson = sb.ToString();
		PendingSave = net;
		Log.Info( $"[Traffic] Saved updated network with traced heights to FileSystem.Data: {filename}" );
	}

	/// <summary>Who traffic is kept around: the player's car, else the camera, else this object.
	/// The player car carries no "traffic" tag, so the two never get mixed up.</summary>
	Vector3 ObserverPosition()
	{
		var player = Scene.GetAllComponents<Car>().FirstOrDefault( c => c.IsPlayerControlled && !c.IsAiControlled );
		if ( player is not null )
			return player.WorldPosition;

		if ( Scene.Camera is not null )
			return Scene.Camera.WorldPosition;

		return WorldPosition;
	}

	// ---- debug ------------------------------------------------------------------------------------

	/// <summary>
	/// Draw the bake in the game view: the centre line (green), the piece the car in question is on
	/// (cyan), a crossing between paths (red), a way on (yellow) and a dead end (dark red). This is
	/// how the paths and the table of ways on get judged by eye before there is anything to judge
	/// them with in motion.
	/// </summary>
	void DrawDebug( Vector3 observer )
	{
		var radius = DebugRadius * TrafficNetwork.UnitsPerMetre;
		var radiusSq = radius * radius;

		for ( var i = 0; i < Net.Count; i++ )
		{
			var length = Net.LengthOf( i );
			var probes = 1 + (int)( length / ( 10f * TrafficNetwork.UnitsPerMetre ) );

			for ( var k = 0; k < probes; k++ )
			{
				var s = length * k / MathF.Max( 1, probes );
				var a = Net.PointAt( i, s );
				if ( ( a - observer ).LengthSquared > radiusSq )
					continue;

				var b = Net.PointAt( i, s + 10f * TrafficNetwork.UnitsPerMetre );
				DebugOverlay.Line( a, b, Color.Green );

				if ( !DebugJunctions )
					continue;

				var end = Net.PointAt( i, length );
				if ( ( end - observer ).LengthSquared > radiusSq )
					continue;

				// The way on leaves from the END of the path; colour it by whether there is one.
				DebugOverlay.Line( end, end + Vector3.Up * 80f,
					Net.HasWayOn( i ) ? Color.Yellow : new Color( 0.5f, 0f, 0f ) );
			}
		}

		foreach ( var car in cars )
		{
			if ( car is null || !car.IsValid() ) continue;

			var a = car.WorldPosition + Vector3.Up * 40f;
			DebugOverlay.Line( a, a + Net.ForwardAt( car.Path, car.S ) * 120f, Color.Cyan );
		}
	}
}
