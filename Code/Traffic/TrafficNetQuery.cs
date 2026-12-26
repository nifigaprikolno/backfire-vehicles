using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Queries over a baked traffic network: where a car is on a path, which way it points, how fast it
/// may go, and which path it takes when this one runs out.
///
/// This is the engine-independent half of the runtime. It works in METRES on
/// <see cref="TrafficPathRecord"/> directly, uses no engine API beyond Vector3 arithmetic, and is
/// therefore compiled and exercised by tools/trafficnet-check against a real baked file - the same
/// split RoadPathData.cs/RoadGraph.cs used to have. TrafficNetwork.cs is the engine-side wrapper
/// that adds the unit conversion and the scene-facing helpers.
///
/// Everything here is deterministic and allocation-free per call: traffic runs this every tick for
/// every car, so no LINQ, no closures, no string work on the hot path.
/// </summary>
public sealed class TrafficNetQuery
{
	/// <summary>Side of the square buckets <see cref="TryNearest"/> searches, in metres. 50 m is
	/// about a city block here, so a query checks a few buckets instead of every path.</summary>
	public const float Cell = 50f;

	readonly List<TrafficPathRecord> _paths = new();
	readonly List<string> _warnings = new();
	readonly Dictionary<int, int> _indexOf = new();
	readonly Dictionary<long, List<int>> _grid = new();

	// Sample points for the nearest-path search, as three parallel lists (index into _paths, index
	// into that path's Points, position). Cheap to build, and no per-query allocation.
	readonly List<Vector3> _samplePos = new();
	readonly List<int> _samplePath = new();
	readonly List<int> _sampleIndex = new();

	public TrafficNetQuery( List<TrafficPathRecord> source )
	{
		if ( source == null || source.Count == 0 )
		{
			_warnings.Add( "the resource carries no paths" );
			return;
		}

		for ( var i = 0; i < source.Count; i++ )
		{
			var p = source[i];
			if ( p == null || p.Points == null || p.Points.Count < 2 )
			{
				_warnings.Add( $"path {i} has fewer than two points and was dropped" );
				continue;
			}

			if ( p.Speed == null || p.Speed.Count != p.Points.Count )
			{
				_warnings.Add( $"path {i} ({p.Name}) has {p.Points.Count} points but " +
							   $"{p.Speed?.Count ?? 0} speed samples; the missing ones take the first" );
				var s0 = p.Speed != null && p.Speed.Count > 0 ? p.Speed[0] : 10f;
				var fixedSpeeds = new List<float>( p.Points.Count );
				for ( var k = 0; k < p.Points.Count; k++ )
					fixedSpeeds.Add( p.Speed != null && k < p.Speed.Count ? p.Speed[k] : s0 );
				p.Speed = fixedSpeeds;
			}

			if ( p.Step <= 0.01f )
			{
				_warnings.Add( $"path {i} ({p.Name}) has step {p.Step}; taken as 2 m" );
				p.Step = 2f;
			}

			if ( p.Successors == null )
				p.Successors = new List<TrafficLink>();

			_indexOf[p.Id] = _paths.Count;
			_paths.Add( p );
		}

		// A link to a path that is not in the file is a link to nowhere: drop it now, loudly, rather
		// than let a car drive off the end of the world at the junction.
		foreach ( var p in _paths )
		{
			for ( var k = p.Successors.Count - 1; k >= 0; k-- )
			{
				var link = p.Successors[k];
				if ( link == null || !_indexOf.ContainsKey( link.Path ) )
				{
					_warnings.Add( $"path {p.Id} ({p.Name}) links to missing path " +
								   $"{link?.Path.ToString() ?? "null"}; dropped" );
					p.Successors.RemoveAt( k );
				}
			}
		}

		BuildGrid();
	}

	public int Count => _paths.Count;
	public IReadOnlyList<string> Warnings => _warnings;
	public TrafficPathRecord Path( int index ) => _paths[index];

	/// <summary>List index of a path id, or -1 when the file has no such path.</summary>
	public int IndexOf( int id ) => _indexOf.TryGetValue( id, out var i ) ? i : -1;

	/// <summary>Arc length the samples actually cover: the file's Length can be up to one step
	/// longer, because a fixed step cannot always land on the true end of the polyline.</summary>
	public float UsableLength( int index ) =>
		MathF.Max( 0f, ( _paths[index].Points.Count - 1 ) * _paths[index].Step );

	/// <summary>Interpolated centre line position at arc length s (metres, clamped to the path).</summary>
	public Vector3 PointAt( int index, float s )
	{
		var p = _paths[index];
		var usable = UsableLength( index );
		if ( s <= 0f ) return p.Points[0];
		if ( s >= usable ) return p.Points[p.Points.Count - 1];

		var f = s / p.Step;
		var k = (int)f;
		var t = f - k;
		return Vector3.Lerp( p.Points[k], p.Points[k + 1], t );
	}

	/// <summary>Unit forward direction at arc length s. The direction of the SEGMENT the car is on,
	/// so a car parked exactly on a sample point does not flip around on a tie.</summary>
	public Vector3 ForwardAt( int index, float s )
	{
		var p = _paths[index];
		var usable = UsableLength( index );
		var k = s <= 0f ? 0 : Math.Clamp( (int)( s / p.Step ), 0, p.Points.Count - 2 );
		if ( s >= usable ) k = p.Points.Count - 2;

		var d = p.Points[k + 1] - p.Points[k];
		var len = d.Length;
		return len < 1e-4f ? new Vector3( 1f, 0f, 0f ) : d / len;
	}

	/// <summary>Speed limit at arc length s, m/s, linearly between samples.</summary>
	public float LimitAt( int index, float s )
	{
		var p = _paths[index];
		var usable = UsableLength( index );
		if ( s <= 0f ) return p.Speed[0];
		if ( s >= usable ) return p.Speed[p.Speed.Count - 1];

		var f = s / p.Step;
		var k = (int)f;
		var t = f - k;
		return p.Speed[k] + ( p.Speed[k + 1] - p.Speed[k] ) * t;
	}

	/// <summary>Height at arc length s, metres. A separate call rather than three coordinates
	/// because the height is the one channel traffic may have to correct with a trace.</summary>
	public float HeightAt( int index, float s ) => PointAt( index, s ).z;

	/// <summary>Number of ways on from this path's end (0 = dead end).</summary>
	public int LinkCount( int index ) => _paths[index].Successors.Count;

	public TrafficLink Link( int index, int k ) => _paths[index].Successors[k];

	/// <summary>
	/// Which path the car takes when it reaches the end of this one, or -1 at a dead end.
	///
	/// `salt` is the car's own stable number: with several ways on, cars spread over them instead of
	/// all queueing down the best one, and one car always makes the same choice again (no per-car
	/// state and no random numbers on the hot path).
	/// </summary>
	public int PickSuccessor( int index, int salt )
	{
		var links = _paths[index].Successors;
		if ( links.Count == 0 ) return -1;
		if ( links.Count == 1 ) return _indexOf[links[0].Path];

		var pick = salt % links.Count;
		if ( pick < 0 ) pick += links.Count;
		return _indexOf[links[pick].Path];
	}

	/// <summary>
	/// The point on the network nearest to `at`, with the arc length along that path. Used to place
	/// a respawned car on a real path (dead ends need it) and to pick up a car that has somehow left
	/// the network. Returns false only when the network has no usable path at all.
	/// </summary>
	public bool TryNearest( Vector3 at, out int path, out float s )
	{
		path = -1;
		s = 0f;
		if ( _samplePos.Count == 0 ) return false;

		var cx = (int)MathF.Floor( at.x / Cell );
		var cy = (int)MathF.Floor( at.y / Cell );
		var best = float.MaxValue;
		var bestSample = -1;

		// Expand square rings until something is found, then one more ring so a point just over a
		// bucket edge cannot lose to a closer sample on the far side of the first hit.
		for ( var r = 0; r <= 64; r++ )
		{
			for ( var gx = cx - r; gx <= cx + r; gx++ )
			for ( var gy = cy - r; gy <= cy + r; gy++ )
			{
				if ( r > 0 && Math.Abs( gx - cx ) != r && Math.Abs( gy - cy ) != r ) continue;
				if ( !_grid.TryGetValue( Key( gx, gy ), out var bucket ) ) continue;

				for ( var b = 0; b < bucket.Count; b++ )
				{
					var si = bucket[b];
					var d2 = SquaredPlan( at, _samplePos[si] );
					if ( d2 < best )
					{
						best = d2;
						bestSample = si;
					}
				}
			}

			if ( bestSample >= 0 && r > 0 ) break;
		}

		if ( bestSample < 0 ) return false;

		// Refine onto the segment: the nearest SAMPLE can be up to half a step off the line the car
		// should stand on, which at a junction would put it on the pavement.
		path = _samplePath[bestSample];
		var idx = _sampleIndex[bestSample];
		var pts = _paths[path].Points;
		var bestS = idx * _paths[path].Step;
		best = SquaredPlan( at, pts[idx] );

		for ( var k = idx - 1; k <= idx; k++ )
		{
			if ( k < 0 || k + 1 >= pts.Count ) continue;
			var t = ProjectOnSegment( at, pts[k], pts[k + 1] );
			var proj = Vector3.Lerp( pts[k], pts[k + 1], t );
			var d2 = SquaredPlan( at, proj );
			if ( d2 < best )
			{
				best = d2;
				bestS = ( k + t ) * _paths[path].Step;
			}
		}

		s = Math.Clamp( bestS, 0f, UsableLength( path ) );
		return true;
	}

	/// <summary>Straight-line distance between two arc-length positions on the SAME path, in
	/// metres. Plan view - the height is never what decides whether a car has reached something.</summary>
	public float PlanDistanceOnPath( int index, float a, float b )
	{
		var pa = PointAt( index, a );
		var pb = PointAt( index, b );
		var dx = pa.x - pb.x;
		var dy = pa.y - pb.y;
		return MathF.Sqrt( dx * dx + dy * dy );
	}

	void BuildGrid()
	{
		_grid.Clear();
		_samplePos.Clear();
		_samplePath.Clear();
		_sampleIndex.Clear();

		for ( var i = 0; i < _paths.Count; i++ )
		{
			var pts = _paths[i].Points;
			for ( var k = 0; k < pts.Count; k++ )
			{
				var pt = pts[k];
				var key = Key( (int)MathF.Floor( pt.x / Cell ), (int)MathF.Floor( pt.y / Cell ) );
				if ( !_grid.TryGetValue( key, out var bucket ) )
				{
					bucket = new List<int>( 8 );
					_grid[key] = bucket;
				}
				bucket.Add( _samplePos.Count );
				_samplePos.Add( pt );
				_samplePath.Add( i );
				_sampleIndex.Add( k );
			}
		}
	}

	static long Key( int x, int y ) => ( (long)x << 32 ) ^ (uint)y;

	static float SquaredPlan( Vector3 a, Vector3 b )
	{
		var dx = a.x - b.x;
		var dy = a.y - b.y;
		return dx * dx + dy * dy;
	}

	static float ProjectOnSegment( Vector3 at, Vector3 a, Vector3 b )
	{
		var dx = b.x - a.x;
		var dy = b.y - a.y;
		var len2 = dx * dx + dy * dy;
		if ( len2 < 1e-6f ) return 0f;
		var t = ( ( at.x - a.x ) * dx + ( at.y - a.y ) * dy ) / len2;
		return Math.Clamp( t, 0f, 1f );
	}
}
