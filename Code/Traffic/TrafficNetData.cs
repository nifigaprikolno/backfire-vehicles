using System.Collections.Generic;
using Sandbox;

/// <summary>
/// The baked traffic network the v3 system drives on: the paths traffic actually follows, with the
/// way each one continues already decided (see TRAFFIC-V3-DESIGN.md).
///
/// The original game keeps no road connectivity at all - four independent measurements of its own
/// data (file order, an along-path field, event order, and the segment set as a graph) each came
/// back negative, and the reason is that UG2 drives its ambient cars along the GEOMETRY of the
/// track, not along a graph. So the way on is not searched for at runtime either: it is baked here,
/// once, off-line, by asking, for every path end, which other path starts there heading the same
/// way. A car that reaches the end of a path takes the next one from that table. There is no A*.
///
/// Split out of TrafficNetworkResource.cs for the same reason RoadPathData.cs is split out of
/// RoadPathResource.cs: tools/trafficnet-check compiles this file on its own against a Vector3 shim
/// and validates a baked file, so nothing in it may touch the engine.
///
/// UNITS ARE METRES. The game's route data is planar and metric, and the city network the heights
/// were levelled against is metric too, so metres is the one space where the bake, the offline check
/// and the numbers in the design doc all agree. TrafficNetwork converts to engine units (inches)
/// exactly once, at that boundary.
/// </summary>
public sealed class TrafficPathRecord
{
	public int Id { get; set; }

	/// <summary>Name of the original corridor this path was chained from (the game's own
	/// TrackRoutesA## label). Kept for provenance: it says which street the path is.</summary>
	public string Name { get; set; } = "";

	/// <summary>Lane count measured from the game's own segment data (1..4). It caps the speed
	/// profile and tells the spawner how wide the carriageway is.</summary>
	public int Lanes { get; set; } = 1;

	/// <summary>Arc length between consecutive <see cref="Points"/>, in metres. The sampling is
	/// uniform, so the arc length of point i is exactly i * Step - which is why the file does not
	/// carry an s array at all.</summary>
	public float Step { get; set; } = 2f;

	/// <summary>True polyline length in metres. A fixed step cannot always land on the end, so the
	/// last point may sit up to one <see cref="Step"/> short of this.</summary>
	public float Length { get; set; }

	/// <summary>The original route pieces this path was chained from. Provenance only - the runtime
	/// never needs it, but a level problem in the game can be traced straight back to a piece.</summary>
	public List<int> Pieces { get; set; } = new();

	/// <summary>Arc lengths, in metres, where one source piece hands over to the next. The runtime
	/// does not use it either; it is what lets an offline check tell a defect AT a join (the bake's
	/// own doing) from a hairpin inside one piece (the original's geometry, which traffic may drive).</summary>
	public List<float> Joins { get; set; } = new();

	/// <summary>Centre line in metres: x, y, and a height from the city network (0 where the city
	/// has no road at all and the height was carried along the path instead - see the bake's
	/// z_from_city).</summary>
	public List<Vector3> Points { get; set; } = new();

	/// <summary>Speed limit per point, m/s, from measured curvature (v = sqrt(0.4g * R)) with a cap
	/// per lane count. Same length as <see cref="Points"/>.</summary>
	public List<float> Speed { get; set; } = new();

	/// <summary>Ways on from the end of this path, best first. Empty means a dead end: the car has
	/// nowhere to go and must be respawned somewhere else rather than stopped in the road.</summary>
	public List<TrafficLink> Successors { get; set; } = new();
}

/// <summary>One way on from the end of a path: where it goes, how far the car has to bridge to get
/// there, and how sharply it turns.</summary>
public sealed class TrafficLink
{
	/// <summary>Path id this link continues into.</summary>
	public int Path { get; set; }

	/// <summary>Where on that path the car joins it, in metres of arc length from its start. Almost
	/// always 0, but a chained path can own the target piece in the middle of itself (the chain walk
	/// breaks cycles), and sending the car to the first point of that path would put it back down the
	/// road it is already on.</summary>
	public float At { get; set; }

	/// <summary>Plan-view distance from the end of the current path to the start of that one, in
	/// metres. At a junction this is the width of the crossing, so it is distance the car drives
	/// through the junction rather than on a baked line.</summary>
	public float Gap { get; set; }

	/// <summary>Turn angle in degrees between the two directions of travel. Small means the road
	/// carries on; 90 is a right-angle turn.</summary>
	public float Angle { get; set; }
}
