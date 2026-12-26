using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Serialized racing line for a closed circuit: holds one lap of world-space points (e.g. converted from
/// an Assetto Corsa fast_lane.ai) and hands the route to the sibling <see cref="RaceAIDriver"/> on start.
/// <see cref="RaceAIDriver"/> stops at the end of its route, so a closed track is faked by repeating the
/// lap <see cref="Laps"/> times - the loop-closing segment between repeats is what carries the car across
/// the start/finish line.
/// </summary>
[Title( "Race Line Route" )]
[Category( "Physics" )]
[Icon( "route" )]
public sealed class RaceLineRoute : Component
{
	/// <summary>Resolved from siblings at start - deliberately NOT [RequireComponent]: a null serialized
	/// reference on an MCP/scene-authored component makes the require system spawn a DUPLICATE driver
	/// (and transitively a duplicate Car = double physics) in the play clone instead of finding the
	/// existing sibling.</summary>
	public RaceAIDriver Driver { get; set; }

	/// <summary>One lap of the racing line, world-space, in order.</summary>
	[Property] public List<Vector3> Points { get; set; } = new();

	/// <summary>
	/// Hand-placed route mode: a holder GameObject whose children carry <see cref="RaceCheckpoint"/>
	/// markers. When set (and it has 2+ checkpoints), the lap is built through the checkpoints in their
	/// order - smoothed with a closed Catmull-Rom spline resampled every <see cref="SmoothSpacing"/>
	/// units - and <see cref="Points"/> is ignored. Clear it to fall back to the baked line.
	/// </summary>
	[Property] public GameObject Checkpoints { get; set; }

	/// <summary>Resample spacing (units) of the smoothed checkpoint route. ~400 matches the baked AI
	/// line's density, which the driver's corner-speed planner is tuned around.</summary>
	[Property] public float SmoothSpacing { get; set; } = 400f;

	/// <summary>Dense samples taken per checkpoint segment before the arc-length resample. Fixed per segment, so closely-spaced checkpoints still get a curve rather than a single point.</summary>
	[Property] public int DenseSamplesPerSegment { get; set; } = 16;

	/// <summary>
	/// Light smoothing passes over the resampled line. Kept at 0 by default: this line is what the
	/// driver's corner planner measures curvature ON, so rounding it makes every bend read faster than it
	/// really is. Measured with 2 passes - the planner stopped braking altogether (planned speed pinned at
	/// the top-speed cap) and the cars ran wide, cross-track error climbing past 490 units. The even
	/// arc-length resampling above is what the planner actually needed; this is only for cosmetic wobble.
	/// </summary>
	[Property, Range( 0, 8 )] public int SmoothPasses { get; set; } = 0;

	/// <summary>How many times the lap is chained into the route handed to the driver.</summary>
	[Property, Range( 1, 120 )] public int Laps { get; set; } = 10;

	/// <summary>Start this car at a different point index along the lap (grid spread without overlapping spawns).</summary>
	[Property] public int StartOffset { get; set; } = 0;

	protected override void OnStart()
	{
		Driver = Driver.IsValid() ? Driver : Components.Get<RaceAIDriver>();

		var lapPoints = BuildCheckpointLap() ?? Points;

		Log.Info( $"[RaceLineRoute] {GameObject.Name}: driver={(Driver.IsValid() ? "ok" : "NULL")} points={lapPoints?.Count ?? -1} laps={Laps} mode={(lapPoints != Points ? "checkpoints" : "baked")}" );

		if ( Driver is null || lapPoints is null || lapPoints.Count < 2 )
			return;

		// Self-heal the [RequireComponent] duplicate chain: RaceAIDriver added via editor tooling
		// serializes a null Car reference, and the require system then spawns a SECOND Car (and CarParts)
		// on the play clone instead of finding the prefab's - double physics. Keep the first (prefab)
		// instance of each, destroy the extras, and point the driver at the survivor.
		var cars = Components.GetAll<Car>().ToList();
		for ( var i = 1; i < cars.Count; i++ )
			cars[i].Destroy();
		var parts = Components.GetAll<CarParts>().ToList();
		for ( var i = 1; i < parts.Count; i++ )
			parts[i].Destroy();

		if ( cars.Count > 0 )
		{
			// The driver's OnStart already ran against the (destroyed) duplicate - re-point it at the
			// surviving Car and restore the AI-ownership flag it set there.
			Driver.Car = cars[0];
			cars[0].IsAiControlled = true;
		}

		var lap = lapPoints;
		if ( StartOffset > 0 && StartOffset < lap.Count )
			lap = lap.Skip( StartOffset ).Concat( lap.Take( StartOffset ) ).ToList();

		var route = new List<Vector3>( lap.Count * Laps );
		for ( var i = 0; i < Laps; i++ )
			route.AddRange( lap );

		Driver.SetExternalRoute( route );
	}

	/// <summary>
	/// Builds one smoothed lap through the hand-placed <see cref="Checkpoints"/>, or null when the
	/// holder isn't set / has fewer than 2 markers (then the baked <see cref="Points"/> lap applies).
	/// Closed Catmull-Rom through the checkpoint positions, resampled roughly every
	/// <see cref="SmoothSpacing"/> units so the driver's lookahead-based corner planner sees the same
	/// point density it was tuned on with the baked AI line.
	/// </summary>
	List<Vector3> BuildCheckpointLap()
	{
		// The serialized holder reference is the scene-transfer weak spot (nulls out on prefab moves /
		// editor-vs-disk races), so fall back to FINDING the checkpoints: any RaceCheckpoint in the
		// scene identifies the holder via its parent. Explicit ref still wins when set (multiple routes).
		var holder = Checkpoints;
		if ( !holder.IsValid() )
			holder = Scene.GetAllComponents<RaceCheckpoint>().FirstOrDefault()?.GameObject?.Parent;

		if ( !holder.IsValid() )
			return null;

		var marker = holder.Children
			.Select( c => c.Components.Get<RaceCheckpoint>() )
			.FirstOrDefault( c => c is not null );

		var cps = marker is not null
			? marker.OrderedSiblings().Select( c => c.WorldPosition ).ToList()
			: holder.Children.Select( c => c.WorldPosition ).ToList(); // plain empties work too

		if ( cps.Count < 2 )
			return null;

		// Give this racer a chance to swap stretches of the loop for shortcut lines. Done on the raw
		// checkpoint list, before smoothing, so the Catmull-Rom below still produces a continuous drivable
		// curve through the substituted points.
		cps = ApplyAltRoutes( cps );

		// STEP 1 - sample the spline densely, a FIXED number of samples per segment regardless of how long
		// that segment is. The old code took ceil(length / SmoothSpacing) samples, so any pair of
		// checkpoints closer together than SmoothSpacing produced exactly ONE point: the checkpoint
		// itself. Wherever checkpoints were placed close together the "smoothed" route was really the raw
		// hand-placed polyline, kinks and all.
		var n = cps.Count;
		var dense = new List<Vector3>( n * DenseSamplesPerSegment );
		for ( var i = 0; i < n; i++ )
		{
			var p0 = cps[( i - 1 + n ) % n];
			var p1 = cps[i];
			var p2 = cps[( i + 1 ) % n];
			var p3 = cps[( i + 2 ) % n];

			for ( var s = 0; s < DenseSamplesPerSegment; s++ )
			{
				var t = s / (float)DenseSamplesPerSegment;
				var t2 = t * t;
				var t3 = t2 * t;
				// standard centripetal-ish Catmull-Rom (uniform form)
				dense.Add( 0.5f * ( 2f * p1
					+ ( p2 - p0 ) * t
					+ ( 2f * p0 - 5f * p1 + 4f * p2 - p3 ) * t2
					+ ( 3f * p1 - p0 - 3f * p2 + p3 ) * t3 ) );
			}
		}

		// STEP 2 - resample at a constant ARC LENGTH. The driver's corner planner measures curvature from
		// the circumradius of three CONSECUTIVE route points, which is meaningless when their spacing
		// varies: measured on the old route, spacing ran from 74 to 698 units and the planned speed
		// thrashed between 59 and 115 km/h several times a second, so the bots spent the lap alternating
		// full throttle and full brake. Even spacing makes that radius a stable reading.
		var spacing = MathF.Max( 50f, SmoothSpacing );
		var lap = new List<Vector3>();
		var carried = 0f;
		for ( var i = 0; i < dense.Count; i++ )
		{
			var a = dense[i];
			var b = dense[( i + 1 ) % dense.Count];
			var segLen = a.Distance( b );
			if ( segLen < 0.001f )
				continue;

			// Walk this dense segment, dropping a point every `spacing` units of travel.
			for ( var d = spacing - carried; d < segLen; d += spacing )
				lap.Add( Vector3.Lerp( a, b, d / segLen ) );

			carried = ( carried + segLen ) % spacing;
		}

		if ( lap.Count < 3 )
			return dense;

		// STEP 3 - a couple of light smoothing passes to take the high-frequency wobble out of the
		// hand-placed checkpoints without moving the line off the road. Closed loop, so it wraps.
		for ( var pass = 0; pass < SmoothPasses; pass++ )
		{
			var src = new List<Vector3>( lap );
			var count = src.Count;
			for ( var i = 0; i < count; i++ )
			{
				var prev = src[( i - 1 + count ) % count];
				var next = src[( i + 1 ) % count];
				lap[i] = src[i] + ( prev + next - src[i] * 2f ) * 0.25f;
			}
		}

		return lap;
	}

	/// <summary>How hard the checkpoints leading into a shortcut's entry are nudged toward it (nearest first) - a gradual turn-in over ~3 checkpoints instead of a sharp swerve.</summary>
	static readonly float[] AltBlendFactors = { 0.55f, 0.3f, 0.12f };

	/// <summary>
	/// For each usable <see cref="RaceAltRoute"/> in the scene, this racer rolls (weighted by the route's
	/// Advantage and the driver's racing-line skill) whether to take it this lap. Chosen, non-overlapping
	/// shortcuts replace their [FromCheckpoint, ToCheckpoint) stretch with the shortcut points, and the few
	/// checkpoints leading into the entry are eased toward it so the line bends onto the shortcut over ~3
	/// checkpoints rather than snapping across.
	/// </summary>
	List<Vector3> ApplyAltRoutes( List<Vector3> cps )
	{
		var alts = Scene.GetAllComponents<RaceAltRoute>()
			.Where( a => a.IsValid() && a.IsUsable( cps.Count ) )
			.OrderBy( a => a.FromCheckpoint )
			.ToList();

		if ( alts.Count == 0 )
			return cps;

		var skill = Driver.IsValid() ? Driver.RacingLineBase : 0.8f;

		// Pick non-overlapping shortcuts with an independent per-lap roll each.
		var chosen = new List<RaceAltRoute>();
		var claimedUntil = -1;
		foreach ( var alt in alts )
		{
			if ( alt.FromCheckpoint <= claimedUntil )
				continue; // overlaps a shortcut already taken this lap

			if ( Random.Shared.NextSingle() < alt.SelectionProbability( skill ) )
			{
				chosen.Add( alt );
				claimedUntil = alt.ToCheckpoint - 1;
			}
		}

		if ( chosen.Count == 0 )
			return cps;

		var result = new List<Vector3>( cps.Count );
		var byFrom = chosen.ToDictionary( a => a.FromCheckpoint );

		var i = 0;
		while ( i < cps.Count )
		{
			if ( byFrom.TryGetValue( i, out var alt ) )
			{
				var pts = alt.ResolvePoints();

				// Ease the already-placed run-in checkpoints toward the shortcut entry (nearest strongest).
				for ( int k = 0; k < AltBlendFactors.Length; k++ )
				{
					var idx = result.Count - 1 - k;
					if ( idx < 0 )
						break;
					result[idx] = Vector3.Lerp( result[idx], pts[0], AltBlendFactors[k] );
				}

				result.AddRange( pts );
				i = alt.ToCheckpoint;   // skip the bypassed checkpoints; racing resumes at ToCheckpoint
			}
			else
			{
				result.Add( cps[i] );
				i++;
			}
		}

		return result;
	}
}
