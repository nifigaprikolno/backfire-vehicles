using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Road centerline network exported by the blockout generator (blender/gen_roads.py) -
/// every traced road polyline in engine units, tagged with its road class. The traffic
/// system spawns and drives AI cars along these. Regenerating the roads regenerates
/// this asset in lockstep, so traffic always matches the actual geometry.
///
/// See RoadPathData.cs for the per-path record - split out so it compiles without this resource
/// wrapper's engine attributes.
///
/// VERSION 2 ADDS A GRAPH. blender/bayview/roads.py traces the Bayview network out of the city's own
/// asphalt with the collision shell subtracted, so it can bake what v1 had no room for: nodes, edges
/// with real lane counts, and the legal movements through each junction. A v2 file still carries a
/// full <see cref="Paths"/> section - one record per edge, identical in shape to v1 - so everything
/// written against the old format keeps working while the runtime is ported over piece by piece.
/// <see cref="Version"/> is 0 on a v1 file, which is exactly how a reader tells them apart.
/// </summary>
[AssetType( Name = "Road Path Network", Extension = "roadnet", Category = "Traffic" )]
public sealed class RoadPathResource : GameResource
{
	public List<RoadPathData> Paths { get; set; } = new();

	/// <summary>0 or 1 for a network with no graph baked into it, 2 for one that has - see the
	/// class doc.</summary>
	public int Version { get; set; }

	public List<RoadNode> Nodes { get; set; } = new();
	public List<RoadEdge> Edges { get; set; } = new();
	public List<RoadTurn> Turns { get; set; } = new();

	/// <summary>True when this file carries a baked graph worth reading instead of one inferred from
	/// <see cref="Paths"/> by clustering their endpoints.</summary>
	public bool HasGraph => Version >= 2 && Nodes.Count > 0 && Edges.Count > 0;
}
