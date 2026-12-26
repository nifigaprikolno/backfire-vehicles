using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// One traced road polyline, in engine units. Split out of RoadPathResource.cs so it compiles
/// standalone (no GameResource, no engine attributes) - RoadGraph.cs and its offline test harness
/// (tools/roadgraph-check) need this type without pulling in the resource/asset machinery around it.
/// </summary>
public sealed class RoadPathData
{
	public string RoadClass { get; set; }
	public List<Vector3> Points { get; set; } = new();

	/// <summary>Measured width of the asphalt this centerline runs down, in units. Baked by the
	/// tracer from the road surface itself (the distance transform under the skeleton IS the half
	/// width), so a six-lane boulevard and an alley no longer share one guessed lane offset - which
	/// is what had oncoming traffic meeting on the centre line. 0 = unmeasured, fall back to the
	/// road class default.</summary>
	public float Width { get; set; }
}

// ---- .roadnet v2 -----------------------------------------------------------------------------------
//
// The three records below carry what the v1 file never had and the runtime therefore had to
// re-invent on every trip: topology, lanes, and which movements through a junction are legal.
// blender/bayview/roads.py bakes them from the city's own asphalt - see its header for what each one
// is measured from. They live HERE rather than beside the GameResource for the same reason
// RoadPathData does: tools/roadgraph-check compiles this file on its own against a Vector3 shim, so
// nothing in it may touch the engine.
//
// A v2 file still carries a full Paths section, one record per edge, so every consumer written
// against v1 keeps working untouched while the runtime is ported over piece by piece.

/// <summary>A place edges meet, baked. Positions are world-space engine units.</summary>
public sealed class RoadNode
{
	public int Id { get; set; }
	public Vector3 Pos { get; set; }

	/// <summary>"junction" (three or more legs), "joint" (a road continuing through), or "deadend".
	/// Baked from the leg count rather than re-derived, so a router and the tracer cannot disagree
	/// about what counts as a junction.</summary>
	public string Kind { get; set; }

	/// <summary>The open ground here is a ring with an island in it. Worth knowing because distance
	/// alone always prefers continuing round a roundabout to taking the exit - which is exactly how
	/// ambient traffic ends up orbiting one.</summary>
	public bool Roundabout { get; set; }

	/// <summary>Which drivable sheet this node belongs to. Two nodes on different sheets are never
	/// the same place however close they look in plan view - that is what keeps a flyover from
	/// welding itself to the street twelve metres below.</summary>
	public int Deck { get; set; }
}

/// <summary>One stretch of carriageway between two nodes, with its lanes measured rather than
/// guessed.</summary>
public sealed class RoadEdge
{
	public int Id { get; set; }
	public int From { get; set; }
	public int To { get; set; }
	public string RoadClass { get; set; }

	public List<Vector3> Points { get; set; } = new();

	/// <summary>Drivable width of the carriageway, measured across the direction of travel with
	/// barriers already subtracted - so a divided boulevard reports one carriageway, not both plus
	/// the reservation between them.</summary>
	public float Width { get; set; }

	/// <summary>Actual lane pitch on THIS edge: Width divided by the lane count. Not the nominal
	/// 3.6 m - the counts were fitted to the width that was measured, so lanes tile the carriageway
	/// exactly and no lane centre drifts toward a kerb on a road that happens to be wider.</summary>
	public float LaneWidth { get; set; }

	/// <summary>Lanes running in the direction <see cref="Points"/> is ordered, and against it.
	/// Asymmetric counts are the point, not an artefact: the three-lane road in the hills is 2+1,
	/// and splitting its width evenly would put oncoming traffic in an occupied lane.</summary>
	public int LanesForward { get; set; }

	/// <inheritdoc cref="LanesForward"/>
	public int LanesBackward { get; set; }

	public bool Oneway { get; set; }

	/// <summary>Where the two directions part, as a signed offset from the centreline along the
	/// RIGHT of <see cref="Points"/>' own order. Baked because it is NOT the middle: it comes from
	/// the measured position of the yellow solid line, and on a 2+1 road the centreline and the
	/// divider are half a lane apart. Assuming symmetry here is what would put a car on the wrong
	/// side of the paint.</summary>
	public float DividerOffset { get; set; }

	public float SpeedKmh { get; set; }

	/// <summary>Clear height above this edge, or 0 for open sky. Infinity has no JSON spelling, so
	/// the baker writes the clearance where there IS a deck overhead and zero where there is
	/// nothing above.</summary>
	public float Headroom { get; set; }

	/// <summary>
	/// Stretches of this edge nothing may drive on - a painted island, a hatched keep-clear, a lane
	/// closed off. See <see cref="RoadBlock"/>; empty on almost every edge.
	/// </summary>
	public List<RoadBlock> Blocks { get; set; } = new();

	/// <summary>True when something closes the WHOLE width somewhere along this edge, which is the
	/// case a router has to know about: whatever the lanes say, you cannot get from one end of this
	/// edge to the other.</summary>
	public bool IsSevered
	{
		get
		{
			if ( Blocks is null )
				return false;
			foreach ( var b in Blocks )
				if ( b.AllLanes && b.End > b.Start )
					return true;
			return false;
		}
	}

	/// <summary>
	/// The stretches of this edge a car may actually drive, with every full-width block cut out.
	/// One run holding the whole polyline when nothing blocks it, which is almost every edge.
	///
	/// This is what keeps a block from being merely decorative. Spawning, the corridor query and
	/// TryJoin all work off polylines rather than off the graph, so unless the blocked stretch is
	/// physically absent from the polylines they are handed, cars will be placed on it and will
	/// drive down it - the router avoiding the edge is not enough on its own.
	/// </summary>
	public List<List<Vector3>> ClearRuns()
	{
		var pts = Points;
		if ( pts is null || pts.Count < 2 )
			return new List<List<Vector3>>();
		if ( !IsSevered )
			return new List<List<Vector3>> { pts };

		var cum = new float[pts.Count];
		for ( var i = 1; i < pts.Count; i++ )
			cum[i] = cum[i - 1] + pts[i - 1].Distance( pts[i] );
		var total = cum[pts.Count - 1];
		if ( total <= 0f )
			return new List<List<Vector3>>();

		// Blocked intervals in arc length, sorted and merged - two blocks that touch are one gap.
		var cuts = new List<(float from, float to)>();
		foreach ( var b in Blocks )
		{
			if ( !b.AllLanes || b.End <= b.Start )
				continue;
			var from = Math.Clamp( b.Start, 0f, 1f ) * total;
			var to = Math.Clamp( b.End, 0f, 1f ) * total;
			if ( to > from )
				cuts.Add( (from, to) );
		}
		cuts.Sort( ( a, b ) => a.from.CompareTo( b.from ) );

		var merged = new List<(float from, float to)>();
		foreach ( var c in cuts )
		{
			if ( merged.Count > 0 && c.from <= merged[^1].to )
				merged[^1] = (merged[^1].from, Math.Max( merged[^1].to, c.to ));
			else
				merged.Add( c );
		}

		var runs = new List<List<Vector3>>();
		var cursor = 0f;
		foreach ( var (from, to) in merged )
		{
			if ( from > cursor )
				AddRun( runs, pts, cum, cursor, from );
			cursor = Math.Max( cursor, to );
		}
		if ( cursor < total )
			AddRun( runs, pts, cum, cursor, total );

		return runs;
	}

	/// <summary>The polyline of one fraction range along this edge - what a block covers, for
	/// drawing it.</summary>
	public List<Vector3> SpanPoints( float startFrac, float endFrac )
	{
		var pts = Points;
		var span = new List<Vector3>();
		if ( pts is null || pts.Count < 2 || endFrac <= startFrac )
			return span;

		var cum = new float[pts.Count];
		for ( var i = 1; i < pts.Count; i++ )
			cum[i] = cum[i - 1] + pts[i - 1].Distance( pts[i] );
		var total = cum[pts.Count - 1];
		if ( total <= 0f )
			return span;

		var from = Math.Clamp( startFrac, 0f, 1f ) * total;
		var to = Math.Clamp( endFrac, 0f, 1f ) * total;

		span.Add( PointAt( pts, cum, from ) );
		for ( var i = 0; i < pts.Count; i++ )
			if ( cum[i] > from && cum[i] < to )
				span.Add( pts[i] );
		span.Add( PointAt( pts, cum, to ) );
		return span;
	}

	/// <summary>How short a leftover stretch may be and still be worth driving, in units. Below a
	/// car length there is nowhere to be on it.</summary>
	const float MinRun = 200f;

	static void AddRun( List<List<Vector3>> runs, List<Vector3> pts, float[] cum, float from, float to )
	{
		if ( to - from < MinRun )
			return;

		var run = new List<Vector3> { PointAt( pts, cum, from ) };
		for ( var i = 0; i < pts.Count; i++ )
			if ( cum[i] > from && cum[i] < to )
				run.Add( pts[i] );
		run.Add( PointAt( pts, cum, to ) );

		if ( run.Count >= 2 )
			runs.Add( run );
	}

	static Vector3 PointAt( List<Vector3> pts, float[] cum, float at )
	{
		for ( var i = 1; i < pts.Count; i++ )
		{
			if ( cum[i] < at )
				continue;
			var span = cum[i] - cum[i - 1];
			var f = span <= 0f ? 0f : ( at - cum[i - 1] ) / span;
			return Vector3.Lerp( pts[i - 1], pts[i], f );
		}
		return pts[^1];
	}

	/// <summary>Centre of one lane, as a signed offset from the centreline along the right of
	/// <see cref="Points"/>' own order. Lane 0 is always the one against the divider, so the
	/// numbering does not shift when a road widens.</summary>
	/// <summary>
	/// The point half way along this edge BY LENGTH.
	///
	/// Every hand edit is anchored on it, so it has to mean the same place however the edge is
	/// stored. The obvious Points[Count/2] does not: it is an INDEX, and reversing an edge with an
	/// even number of points lands it on a different vertex - on a two-point link, on the far end.
	/// An edit anchored there would go looking for its edge a hundred metres away and come back
	/// stale, which is the quietest way this format can lose someone's work.
	/// </summary>
	public Vector3 MidPoint
	{
		get
		{
			if ( Points is not { Count: > 0 } )
				return Vector3.Zero;
			if ( Points.Count == 1 )
				return Points[0];

			var total = 0f;
			for ( var i = 0; i < Points.Count - 1; i++ )
				total += Points[i].Distance( Points[i + 1] );

			var half = total * 0.5f;
			var walked = 0f;

			for ( var i = 0; i < Points.Count - 1; i++ )
			{
				var step = Points[i].Distance( Points[i + 1] );
				if ( walked + step >= half )
				{
					var t = step > 0.001f ? ( half - walked ) / step : 0f;
					return Vector3.Lerp( Points[i], Points[i + 1], t );
				}
				walked += step;
			}

			return Points[Points.Count - 1];
		}
	}

	/// <summary>
	/// Turn this edge round: the same road, described from the other end.
	///
	/// Everything that is stored RELATIVE to the point order has to turn with it, and each of these
	/// is silent when missed. The polyline reverses; the lane counts swap sides; the divider offset
	/// changes sign, because the road's right becomes its left and lanes measured from the divider
	/// would otherwise land on the oncoming side; and a block, being a fraction ALONG the edge,
	/// becomes the mirrored fraction with its two lane lists swapped.
	/// </summary>
	public void Reverse()
	{
		( From, To ) = ( To, From );
		Points?.Reverse();
		( LanesForward, LanesBackward ) = ( LanesBackward, LanesForward );
		DividerOffset = -DividerOffset;

		// The taper points the other way now. Resolved before swapping, because null means "same as
		// the start" and after the swap the start is a different number.
		var wEnd = WidthEnd ?? Width;
		var mEnd = MedianEnd ?? MedianWidth;
		( Width, WidthEnd ) = ( wEnd, Width );
		( MedianWidth, MedianEnd ) = ( mEnd, MedianWidth );

		var lanes = Math.Max( 1, LanesForward + LanesBackward );
		if ( Width > 0f )
			LaneWidth = Width / lanes;

		if ( Blocks is null )
			return;

		foreach ( var b in Blocks )
		{
			( b.Start, b.End ) = ( 1f - b.End, 1f - b.Start );
			( b.ForwardLanes, b.BackwardLanes ) = ( b.BackwardLanes, b.ForwardLanes );
		}
	}

	/// <summary>
	/// Width of a PHYSICAL median between the two directions, in units. Zero for an undivided road,
	/// which is what every road traced so far is.
	///
	/// Without it the two directions are packed tight against the divider line - the innermost lane
	/// each way share an edge - so a boulevard with a planted strip down the middle put its oncoming
	/// lane exactly where the strip is, and traffic drove along the kerb stones. The offset below
	/// pushes each side out by half of this, so the strip is the gap in the middle rather than road.
	///
	/// Kept as a width on ONE edge rather than modelled as two one-way edges on purpose: the tracer
	/// measures a centreline and a divider from the paint and can be taught to measure this the same
	/// way, whereas it cannot invent two carriageways. Roads whose carriageways genuinely part
	/// company - different streets around a block, their own ramps - do want to be two one-way edges,
	/// and that is a hand edit on those roads rather than the model for all of them.
	/// </summary>
	public float MedianWidth { get; set; }

	/// <summary>
	/// Width at the FAR end of this edge - at the node it runs to - or null for a road that keeps
	/// one width the whole way.
	///
	/// Roads widen gradually. A turn lane appears over fifty metres of taper, not at a line across
	/// the asphalt, and with a single width per edge the only way to say "wider here" was to cut the
	/// edge and step the value, which reads as the road jumping sideways at a node.
	///
	/// STORED AT THE FAR END RATHER THAN PER VERTEX, and per edge rather than per node. Per vertex
	/// would be more faithful and would have to be measured by a tracer that does not measure it
	/// yet; per NODE would be wrong at any junction where a narrow street meets a boulevard, because
	/// the two would be forced to agree. An edge carrying its own value at each end can taper
	/// independently of whatever meets it there.
	///
	/// Null rather than zero for "no taper" so that every network written before this reads back
	/// exactly as it did - zero is a legitimate width for nothing and a legitimate median.
	/// </summary>
	public float? WidthEnd { get; set; }

	/// <inheritdoc cref="WidthEnd"/>
	public float? MedianEnd { get; set; }

	/// <summary>Width a fraction <paramref name="t"/> of the way along, 0 at From and 1 at To.</summary>
	public float WidthAt( float t )
		=> WidthEnd is { } end ? Width + ( end - Width ) * Math.Clamp( t, 0f, 1f ) : Width;

	/// <inheritdoc cref="WidthAt"/>
	public float MedianAt( float t )
		=> MedianEnd is { } end
			? MedianWidth + ( end - MedianWidth ) * Math.Clamp( t, 0f, 1f )
			: MedianWidth;

	/// <summary>
	/// Lane width a fraction along. The LANE COUNT does not taper - it cannot, an edge has one - so a
	/// widening road is one whose lanes fatten. To gain a LANE instead, cut the edge and give the
	/// halves different counts with matching widths at the join, which is smooth because both sides
	/// read the same number there.
	/// </summary>
	public float LaneWidthAt( float t )
	{
		var lanes = Math.Max( 1, LanesForward + LanesBackward );

		// THE MEDIAN COMES OUT OF THE WIDTH, it is not added to it. Width is what the tracer measures
		// across the carriageway paint, and a planted strip down the middle is inside that - it takes
		// area from the lanes rather than making the road wider. Adding the gap on top instead grew
		// every divided road by the width of its own median.
		//
		// Both readings stay expressible because the two taper independently: hold Width and grow the
		// median and the lanes narrow with the kerbs where they are; grow both together and the lanes
		// keep their width while the road spreads.
		var w = WidthAt( t ) - MathF.Max( 0f, MedianAt( t ) );
		return w > 0.1f ? w / lanes : LaneWidth;
	}

	/// <summary>
	/// Offset of a lane's centre from the edge's own centreline, positive to the right of its point
	/// order. <paramref name="t"/> is the fraction along, so a tapering road is sampled where the car
	/// actually is; the default samples the middle, which is what a caller with no position gets.
	/// </summary>
	public float LaneOffset( int lane, bool forward, float t = 0.5f )
	{
		var gap = MathF.Max( 0f, MedianAt( t ) ) * 0.5f;
		var lw = LaneWidthAt( t );

		return forward
			? DividerOffset + gap + ( lane + 0.5f ) * lw
			: DividerOffset - gap - ( lane + 0.5f ) * lw;
	}
}

/// <summary>
/// A stretch of one edge that traffic may not use.
///
/// A SPAN ALONG THE ROAD, NOT A REGION IN THE WORLD. The thing being described is a painted island
/// in the middle of a carriageway, a hatched area in front of a turn, a lane taken out of service -
/// all of them a piece of a road rather than a place. Expressed that way it survives the road being
/// re-traced, moves with it, and needs no separate spatial lookup at runtime: a car already knows
/// which edge it is on and how far along.
///
/// <see cref="Start"/> and <see cref="End"/> are fractions of the edge's length in its own point
/// order, so 0.4-0.6 is the middle fifth whatever the edge measures.
///
/// NOTHING IN THIS CITY'S PAINT SAYS "ISLAND". The rdp_* materials name lanes, crossings, parking,
/// shoulder, grill and cobbles, and nothing that reads as hatching - checked over every road
/// material in Bayview. So these are authored by hand in the traffic network editor rather than
/// found by the tracer, which is exactly what that editor is for.
/// </summary>
public sealed class RoadBlock
{
	public float Start { get; set; }
	public float End { get; set; }

	/// <summary>The whole carriageway is closed over this span. False means only the lanes listed
	/// below are - which the geometry can describe today, though nothing drives lanes yet.</summary>
	public bool AllLanes { get; set; } = true;

	/// <summary>Blocked lane indices, numbered outward from the divider exactly as
	/// <see cref="RoadEdge.LaneOffset"/> numbers them. Ignored while <see cref="AllLanes"/>.</summary>
	public List<int> ForwardLanes { get; set; } = new();

	/// <inheritdoc cref="ForwardLanes"/>
	public List<int> BackwardLanes { get; set; } = new();
}

/// <summary>
/// One legal movement through a junction, lane to lane, with the arc to drive it.
///
/// The arc was checked against the free space at bake time - a connector that left the drivable
/// ground was thrown away rather than written - which is the whole reason this exists as baked
/// geometry instead of a curve the runtime improvises and then traces to find out it crosses a wall.
/// </summary>
public sealed class RoadTurn
{
	public int Node { get; set; }
	public int FromEdge { get; set; }
	public int FromLane { get; set; }
	public int ToEdge { get; set; }
	public int ToLane { get; set; }
	public List<Vector3> Points { get; set; } = new();
}
