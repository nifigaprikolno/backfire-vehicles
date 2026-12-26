using System;
using Sandbox;

/// <summary>
/// The engine-facing face of a baked traffic network: the same queries as
/// <see cref="TrafficNetQuery"/>, in engine units, with the car-shaped helpers the traffic system
/// needs (where to appear, what speed applies, where the path leads next).
///
/// UNITS: the file is in metres and the engine is in inches, so this class is the ONE place that
/// converts. Everything above it (the traffic system, the spawner, a debug draw) works in engine
/// units like the rest of the project, and everything below it (the file, the bake, the offline
/// check) works in metres like the game it came from. A metre mix-up is the classic s&box bug (a
/// car that looks like a toy and drives like a rocket), so the conversion is deliberately not
/// repeated anywhere else.
///
/// There is no instance state beyond the query: this is a plain object owned by whoever loads it
/// (the traffic system component), not a singleton - a static one would survive Play -> Stop -> Play
/// and hand the next session a network whose asset has been reloaded.
/// </summary>
public sealed class TrafficNetwork
{
	public const float UnitsPerMetre = 39.37f;

	public TrafficNetQuery Query { get; private set; }
	public string Region { get; private set; } = "";

	/// <summary>Non-fatal problems found while loading (dropped paths, repaired speed arrays). Empty
	/// on a clean bake; worth logging once when it is not, because every entry means traffic lost a
	/// road it was supposed to drive.</summary>
	public string[] Warnings { get; private set; } = Array.Empty<string>();

	public int Count => Query?.Count ?? 0;

	/// <summary>Builds the runtime network from an asset. Returns null when the asset is empty or
	/// missing, so the caller can decide what to do (the traffic system logs and stays off).</summary>
	public static TrafficNetwork Load( TrafficNetworkResource resource )
	{
		if ( resource == null || !resource.IsUsable )
			return null;

		var query = new TrafficNetQuery( resource.Paths );
		if ( query.Count == 0 )
			return null;

		return new TrafficNetwork
		{
			Query = query,
			Region = resource.Region ?? "",
			Warnings = query.Warnings.Count == 0 ? Array.Empty<string>() : CopyWarnings( query ),
		};
	}

	static string[] CopyWarnings( TrafficNetQuery query )
	{
		var outWarnings = new string[query.Warnings.Count];
		for ( var i = 0; i < outWarnings.Length; i++ )
			outWarnings[i] = query.Warnings[i];
		return outWarnings;
	}

	public Vector3 PointAt( int path, float s ) =>
		Query.PointAt( path, s / UnitsPerMetre ) * UnitsPerMetre;

	public Vector3 ForwardAt( int path, float s ) => Query.ForwardAt( path, s / UnitsPerMetre );

	/// <summary>Speed limit in engine units per second (the engine's speed unit), converted from the
	/// file's metres per second exactly once.</summary>
	public float LimitAt( int path, float s ) => Query.LimitAt( path, s / UnitsPerMetre ) * UnitsPerMetre;

	/// <summary>Usable arc length of a path, in engine units.</summary>
	public float LengthOf( int path ) => Query.UsableLength( path ) * UnitsPerMetre;

	public int LanesOf( int path ) => Query.Path( path ).Lanes;

	public string NameOf( int path ) => Query.Path( path ).Name ?? "";

	public float HeightAt( int path, float s ) => Query.HeightAt( path, s / UnitsPerMetre ) * UnitsPerMetre;

	// ---- the way on --------------------------------------------------------------------------------

	/// <summary>Index of the path this one leads into, or -1 at a dead end (respawn the car).</summary>
	public int NextPath( int path, int salt )
	{
		var next = Query.PickSuccessor( path, salt );
		return next < 0 ? -1 : next;
	}

	/// <summary>How far the car has to bridge to reach the next path, in engine units - the width of
	/// the junction it drives across. Zero when there is no way on.</summary>
	public float GapTo( int path, int salt )
	{
		var link = LinkOf( path, salt );
		return link == null ? 0f : link.Gap * UnitsPerMetre;
	}

	/// <summary>Arc length, in engine units from that path's start, at which the car joins the path
	/// this one leads into. Zero for the ordinary case of a junction; non-zero when the next path
	/// already owns the road the car is joining mid-way.</summary>
	public float EntryAt( int path, int salt )
	{
		var link = LinkOf( path, salt );
		return link == null ? 0f : link.At * UnitsPerMetre;
	}

	TrafficLink LinkOf( int path, int salt )
	{
		var links = Query.Path( path ).Successors;
		if ( links.Count == 0 ) return null;
		var pick = salt % links.Count;
		if ( pick < 0 ) pick += links.Count;
		return links[pick];
	}

	// ---- placing a car -----------------------------------------------------------------------------

	/// <summary>True when this path runs somewhere: the spawner uses it to skip the 350-odd pieces
	/// that are dead ends and would strand a car the moment it started.</summary>
	public bool HasWayOn( int path ) => Query.LinkCount( path ) > 0;

	/// <summary>Nearest place on the network to a world position, in engine units. This is how a car
	/// that ran to a dead end comes back: it is put on the nearest real path rather than left
	/// standing in the road.</summary>
	public bool TryPlace( Vector3 worldPosition, out int path, out float s )
	{
		if ( Query == null )
		{
			path = -1;
			s = 0f;
			return false;
		}

		var ok = Query.TryNearest( worldPosition / UnitsPerMetre, out path, out var metres );
		s = metres * UnitsPerMetre;
		return ok;
	}

	/// <summary>A path to start a new car on, picked from the ones that actually lead somewhere.
	/// `salt` spreads the choice, so a spawn wave does not put every car on one street.</summary>
	public int SpawnPath( int salt, bool throughOnly = true )
	{
		if ( Count == 0 ) return -1;

		var total = 0;
		for ( var i = 0; i < Count; i++ )
			if ( !throughOnly || HasWayOn( i ) )
				total++;

		if ( total == 0 )
			return Math.Abs( salt ) % Count;

		var want = salt % total;
		if ( want < 0 ) want += total;

		for ( var i = 0; i < Count; i++ )
		{
			if ( throughOnly && !HasWayOn( i ) ) continue;
			if ( want-- == 0 ) return i;
		}

		return 0;
	}

	/// <summary>A spawn point at most <paramref name="maxDistance"/> from an observer and no closer
	/// than <paramref name="minDistance"/> - so traffic appears where the player cannot watch it
	/// blink into existence. Returns false when nothing in the network fits that ring.</summary>
	public bool TrySpawnNear( Vector3 observer, float minDistance, float maxDistance, int salt,
							  out int path, out float s, out Vector3 position, out Vector3 forward )
	{
		path = -1;
		s = 0f;
		position = default;
		forward = default;
		if ( Count == 0 ) return false;

		var minSq = minDistance * minDistance;
		var maxSq = maxDistance * maxDistance;
		var start = Math.Abs( salt ) % Count;

		for ( var step = 0; step < Count; step++ )
		{
			var i = ( start + step ) % Count;
			var length = LengthOf( i );
			// Allow paths with ways on, or dead ends with enough room to drive (>= 40m)
			if ( !HasWayOn( i ) && length < 40f * UnitsPerMetre ) continue;

			var probeCount = 1 + (int)( length / ( 20f * UnitsPerMetre ) );
			for ( var probe = 0; probe < probeCount; probe++ )
			{
				// Deterministic spread along the path from the salt, so repeated calls at the same
				// spot keep walking the network instead of testing the same first metre.
				var t = ( ( salt * 7919 + step * 104729 + probe * 1299709 ) % 1000 ) / 1000f;
				var at = t * length;
				var p = PointAt( i, at );
				var d2 = ( p - observer ).LengthSquared;
				if ( d2 < minSq || d2 > maxSq ) continue;

				path = i;
				s = at;
				position = p;
				forward = ForwardAt( i, at );
				return true;
			}
		}

		return false;
	}
}
