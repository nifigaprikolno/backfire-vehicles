using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Traffic lights for the imported city: junction phases plus the lamps that show them.
///
/// The junctions are not authored anywhere - they fall out of the road network. Every path in
/// <see cref="TrafficSystem.PathNetwork"/> is cut at its junctions, so path ENDPOINTS clustered
/// together are exactly one crossing, and the directions those paths leave in are its approaches.
/// Approaches are split into two phase groups by axis (the usual North/South vs East/West pair),
/// which is the same model redsnail.roadtool uses for its own intersections - reused here because
/// the AI only ever needs to ask one question: may I go?
///
/// Phase comes from the wall clock plus a per-junction offset, so it needs no networking and no
/// state: every client computes the same colour for the same junction at the same moment, and the
/// city does not blink in unison.
///
/// The lamps are separate from the signal HEADS. U22C baked its heads into the district mesh with
/// a single amber lens texture (which is why only amber ever lit), so the head cannot be recoloured
/// in place. Instead each head gets one quad hung just in front of its lens, drawn with an emissive
/// lamp mask; the phase swaps the material. Lamps only exist near the player, so a city-wide 377
/// of them costs nothing when you are across town.
/// </summary>
[Title( "Traffic Signal Network" )]
[Category( "Traffic" )]
[Icon( "traffic" )]
public sealed class TrafficSignalNetwork : Component
{
	/// <summary>The live network. Drivers reach it through here rather than searching the scene
	/// every tick - there is exactly one, and it outlives every car that asks it questions.</summary>
	public static TrafficSignalNetwork Instance { get; private set; }

	[Property] public RoadSignalResource SignalSet { get; set; }

	/// <summary>Road network the junctions are derived from. Falls back to the sibling
	/// <see cref="TrafficSystem"/>'s network when left empty.</summary>
	[Property] public RoadPathResource PathNetwork { get; set; }

	[Property, Group( "Timing" )] public float GreenSeconds { get; set; } = 18f;
	[Property, Group( "Timing" )] public float YellowSeconds { get; set; } = 3f;

	/// <summary>Gap between one axis going red and the other going green - nobody wants a T-bone
	/// because two greens overlapped by a frame.</summary>
	[Property, Group( "Timing" )] public float AllRedSeconds { get; set; } = 1.5f;

	/// <summary>Head must be this close to a junction to be adopted by it (units).</summary>
	[Property, Group( "Matching" )] public float SignalJunctionRadius { get; set; } = 1400f;

	/// <summary>Endpoints closer than this, and within <see cref="JunctionMaxDz"/>, are one junction.</summary>
	[Property, Group( "Matching" )] public float JunctionMergeRadius { get; set; } = 400f;

	/// <summary>Height separation that keeps an overpass from joining the crossing underneath.</summary>
	[Property, Group( "Matching" )] public float JunctionMaxDz { get; set; } = 250f;

	/// <summary>Lamps are only spawned within this distance of the player (meters).</summary>
	[Property, Group( "Lamps" )] public float LampDistance { get; set; } = 160f;

	[Property, Group( "Lamps" )] public bool ShowLamps { get; set; } = true;

	/// <summary>Draw junction phase colours in the game view.</summary>
	[Property, Group( "Editor" )] public bool DebugDraw { get; set; } = false;

	public enum Phase { Green, Yellow, Red }

	sealed class Junction
	{
		public Vector3 Position;
		public List<Vector3> Approaches = new();  // flat directions traffic ARRIVES from
		public float Offset;                      // phase offset, seconds
		public List<Lamp> Lamps = new();
	}

	sealed class Lamp
	{
		public RoadSignalData Data;
		public int Group;
		public GameObject Object;
		public Phase Shown = Phase.Red;
	}

	readonly List<Junction> junctions = new();
	Dictionary<(int, int), List<int>> junctionGrid;
	const float GridSize = 2048f;

	const string LampModel = "models/dev/plane.vmdl";
	const string MatRed = "materials/traffic/traffic_lamp_red.vmat";
	const string MatYellow = "materials/traffic/traffic_lamp_yellow.vmat";
	const string MatGreen = "materials/traffic/traffic_lamp_green.vmat";
	const float MToUnits = 39.3701f;

	float CycleLength => 2f * ( GreenSeconds + YellowSeconds + AllRedSeconds );

	protected override void OnEnabled()
	{
		Instance = this;
		Build();
	}

	protected override void OnDisabled()
	{
		if ( Instance == this )
			Instance = null;
		foreach ( var j in junctions )
			foreach ( var l in j.Lamps )
				l.Object?.Destroy();
		junctions.Clear();
		junctionGrid = null;
	}

	// ---- build ----

	/// <summary>Rebuild the junction graph from the current road network. Runs on enable, but the
	/// editor loads a scene's resources in its own order, so this is also a button: press it after
	/// swapping the .roadnet and the crossings follow.</summary>
	[Button( "Rebuild Junctions" ), Group( "Editor" )]
	public void Rebuild()
	{
		Build();
		Log.Info( $"[Signals] {junctions.Count} junctions, {LampCount} lamps attached " +
			$"of {SignalSet?.Signals.Count ?? 0} heads" );
	}

	void Build()
	{
		junctions.Clear();
		// TODO(traffic-v3): this used to fall back to the traffic system's road network when its own
		// slot was empty. That system is gone, so the signal network reads only its own PathNetwork
		// slot now - point it at the .roadnet resource. The new traffic layer imports these same
		// junctions when it starts obeying the lights.
		var net = PathNetwork;
		if ( net is null || net.Paths is null || net.Paths.Count == 0 )
			return;

		// endpoints + the direction the road runs INTO that end
		var ends = new List<(Vector3 pos, Vector3 dir)>();
		foreach ( var path in net.Paths )
		{
			var pts = path.Points;
			if ( pts.Count < 2 )
				continue;
			ends.Add( (pts[0], ( pts[0] - pts[1] ).WithZ( 0 ).Normal) );
			ends.Add( (pts[^1], ( pts[^1] - pts[^2] ).WithZ( 0 ).Normal) );
		}

		var used = new bool[ends.Count];
		for ( var i = 0; i < ends.Count; i++ )
		{
			if ( used[i] )
				continue;
			var cluster = new List<int> { i };
			used[i] = true;
			for ( var k = i + 1; k < ends.Count; k++ )
			{
				if ( used[k] )
					continue;
				if ( MathF.Abs( ends[k].pos.z - ends[i].pos.z ) > JunctionMaxDz )
					continue;
				if ( ends[k].pos.WithZ( 0 ).Distance( ends[i].pos.WithZ( 0 ) ) > JunctionMergeRadius )
					continue;
				cluster.Add( k );
				used[k] = true;
			}
			// a junction needs at least three legs; two is just where one road was cut in half
			if ( cluster.Count < 3 )
				continue;

			var j = new Junction
			{
				Position = cluster.Aggregate( Vector3.Zero, ( a, k ) => a + ends[k].pos ) / cluster.Count,
			};
			foreach ( var k in cluster )
				j.Approaches.Add( ends[k].dir );
			// deterministic per-junction offset: same everywhere, but neighbours are out of step
			j.Offset = MathF.Abs( HashCode.Combine( (int)j.Position.x, (int)j.Position.y ) % 1000 ) / 1000f * CycleLength;
			junctions.Add( j );
		}

		AttachSignals();
		BuildGrid();
	}

	/// <summary>Adopt each extracted head into the nearest junction, and file it under the phase
	/// group its lens faces. A head with no junction nearby is dropped - it is a stray lamp texture
	/// on a building, not a signal.</summary>
	void AttachSignals()
	{
		if ( SignalSet is null )
			return;

		foreach ( var s in SignalSet.Signals )
		{
			Junction best = null;
			var bestDist = SignalJunctionRadius;
			foreach ( var j in junctions )
			{
				var d = j.Position.WithZ( 0 ).Distance( s.Position.WithZ( 0 ) );
				if ( d < bestDist )
				{
					bestDist = d;
					best = j;
				}
			}
			if ( best is null )
				continue;
			best.Lamps.Add( new Lamp { Data = s, Group = GroupFor( best, s.Facing ) } );
		}
	}

	/// <summary>Which phase group a direction belongs to. The junction's FIRST approach defines the
	/// reference axis; anything within 45 degrees of it shares its phase, the rest get the other one.</summary>
	static int GroupFor( Junction j, Vector3 dir )
	{
		if ( j.Approaches.Count == 0 )
			return 0;
		var axis = j.Approaches[0].WithZ( 0 ).Normal;
		var d = MathF.Abs( Vector3.Dot( dir.WithZ( 0 ).Normal, axis ) );
		return d > 0.5f ? 0 : 1;
	}

	void BuildGrid()
	{
		junctionGrid = new();
		for ( var i = 0; i < junctions.Count; i++ )
		{
			var key = Key( junctions[i].Position );
			if ( !junctionGrid.TryGetValue( key, out var list ) )
				junctionGrid[key] = list = new();
			list.Add( i );
		}
	}

	static (int, int) Key( Vector3 p ) => ((int)MathF.Floor( p.x / GridSize ), (int)MathF.Floor( p.y / GridSize ));

	// ---- phase ----

	Phase PhaseOf( Junction j, int group )
	{
		var t = ( Time.Now + j.Offset ) % CycleLength;
		var half = GreenSeconds + YellowSeconds + AllRedSeconds;
		var mine = group == 0 ? t : t - half;
		if ( mine < 0f || mine >= half )
			return Phase.Red;
		if ( mine < GreenSeconds )
			return Phase.Green;
		if ( mine < GreenSeconds + YellowSeconds )
			return Phase.Yellow;
		return Phase.Red;
	}

	/// <summary>May a car arriving at <paramref name="at"/> heading <paramref name="heading"/> cross?
	/// True when there is no junction there, no lights on it, or its axis has green. Yellow counts as
	/// stop only if the car can still pull up in time - <paramref name="canStop"/> carries that.</summary>
	public bool MayProceed( Vector3 at, Vector3 heading, bool canStop, out Vector3 stopPoint )
	{
		stopPoint = at;
		var j = NearestJunction( at, JunctionMergeRadius * 4f );
		if ( j is null || j.Lamps.Count == 0 )
			return true;

		// approaching direction is the reverse of travel: the same convention the extracted
		// heads use (a lens looks back down the lane it governs)
		var group = GroupFor( j, -heading.WithZ( 0 ).Normal );
		var phase = PhaseOf( j, group );
		if ( phase == Phase.Green )
			return true;
		if ( phase == Phase.Yellow && !canStop )
			return true;

		// stop line: one junction radius back down our own approach
		stopPoint = j.Position - heading.WithZ( 0 ).Normal * JunctionMergeRadius;
		return false;
	}

	/// <summary>The junction a car heading <paramref name="heading"/> from <paramref name="at"/> is
	/// about to arrive at, and whether it is signalled. Unsignalled ones are where priority-to-right
	/// applies - at a lit junction the lamps already say who goes.</summary>
	public bool TryGetJunctionAhead( Vector3 at, Vector3 heading, float lookahead, out Vector3 position, out bool signalled )
	{
		position = at;
		signalled = false;
		var probe = at + heading.WithZ( 0 ).Normal * lookahead * 0.5f;
		var j = NearestJunction( probe, MathF.Max( lookahead * 0.5f, JunctionMergeRadius * 2f ) );
		if ( j is null )
			return false;

		// behind us already - clearing it is the right move, not stopping in it
		if ( Vector3.Dot( j.Position - at, heading.WithZ( 0 ).Normal ) <= 0f )
			return false;

		position = j.Position;
		signalled = j.Lamps.Count > 0;
		return true;
	}

	Junction NearestJunction( Vector3 at, float radius )
	{
		if ( junctionGrid is null )
			return null;
		var (kx, ky) = Key( at );
		Junction best = null;
		var bestDist = radius;
		for ( var dx = -1; dx <= 1; dx++ )
		{
			for ( var dy = -1; dy <= 1; dy++ )
			{
				if ( !junctionGrid.TryGetValue( (kx + dx, ky + dy), out var list ) )
					continue;
				foreach ( var i in list )
				{
					var j = junctions[i];
					if ( MathF.Abs( j.Position.z - at.z ) > JunctionMaxDz * 2f )
						continue;   // the crossing overhead is not our crossing
					var d = j.Position.WithZ( 0 ).Distance( at.WithZ( 0 ) );
					if ( d < bestDist )
					{
						bestDist = d;
						best = j;
					}
				}
			}
		}
		return best;
	}

	// ---- lamps ----

	TimeUntil nextLampTick;

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor )
			return;

		if ( nextLampTick )
		{
			nextLampTick = 0.25f;
			// the scene's resources are not guaranteed to be in place when OnEnabled runs, so the
			// first tick that finds an empty graph builds it once the network really is loaded
			if ( junctions.Count == 0 )
				Build();
			UpdateLamps();
		}

		if ( !DebugDraw )
			return;
		foreach ( var j in junctions )
		{
			var c = PhaseOf( j, 0 ) switch
			{
				Phase.Green => Color.Green,
				Phase.Yellow => Color.Yellow,
				_ => Color.Red,
			};
			Scene.DebugOverlay.Sphere( new Sphere( j.Position + Vector3.Up * 200f, 60f ), c );
		}
	}

	void UpdateLamps()
	{
		if ( !ShowLamps )
			return;

		var player = Scene.GetAllComponents<Car>()
			.FirstOrDefault( c => !c.IsAiControlled && !c.GameObject.Tags.Has( "traffic" ) );
		var origin = player?.WorldPosition ?? Scene.Camera?.WorldPosition ?? Vector3.Zero;
		var on = LampDistance * MToUnits;
		var off = on * 1.2f;

		foreach ( var j in junctions )
		{
			var d = j.Position.Distance( origin );
			if ( d > off )
			{
				foreach ( var l in j.Lamps )
				{
					if ( l.Object.IsValid() )
					{
						l.Object.Destroy();
						l.Object = null;
					}
				}
				continue;
			}
			if ( d > on )
				continue;

			foreach ( var l in j.Lamps )
			{
				var phase = PhaseOf( j, l.Group );
				if ( !l.Object.IsValid() )
					SpawnLamp( l );
				if ( l.Object.IsValid() && l.Shown != phase )
				{
					l.Shown = phase;
					ApplyPhase( l, phase );
				}
			}
		}
	}

	void SpawnLamp( Lamp l )
	{
		var go = new GameObject( true, "SignalLamp" );
		go.Tags.Add( "signal" );
		// stand the quad just clear of the housing so it never z-fights the baked lens
		var facing = l.Data.Facing.WithZ( 0 ).Normal;
		if ( facing.LengthSquared < 0.5f )
			facing = Vector3.Forward;
		var height = MathF.Max( 12f, l.Data.Top - l.Data.Bottom );
		go.WorldPosition = l.Data.Position + facing * 3f;
		// plane.vmdl lies in XY facing up: pitch it upright, then aim it down the lane
		go.WorldRotation = Rotation.LookAt( facing, Vector3.Up ) * Rotation.FromPitch( 90f );
		go.WorldScale = new Vector3( height / 100f, height / 100f, 1f );

		var r = go.Components.Create<ModelRenderer>();
		r.Model = Model.Load( LampModel );
		r.RenderType = ModelRenderer.ShadowRenderType.Off;
		l.Object = go;
		l.Shown = (Phase)( -1 );
	}

	static void ApplyPhase( Lamp l, Phase phase )
	{
		var r = l.Object?.Components.Get<ModelRenderer>();
		if ( r is null )
			return;
		r.MaterialOverride = Material.Load( phase switch
		{
			Phase.Green => MatGreen,
			Phase.Yellow => MatYellow,
			_ => MatRed,
		} );
	}

	/// <summary>Junction count, for the debug HUD and for a quick sanity check after a rebuild.</summary>
	public int JunctionCount => junctions.Count;

	/// <summary>How many extracted heads actually found a junction to belong to.</summary>
	public int LampCount => junctions.Sum( j => j.Lamps.Count );
}
