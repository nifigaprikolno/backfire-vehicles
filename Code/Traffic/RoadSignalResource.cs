using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Traffic light heads found in the city geometry (blender/signal_extract.py). U22C welds its
/// signals into the district mesh, so these are not objects the game can move or recolour -
/// they are ANCHORS. <see cref="TrafficSignalNetwork"/> reads them, matches each head to a
/// junction of the road network, and hangs its own emissive lamp in front of the housing.
///
/// Regenerating the city regenerates this asset, so the lights follow the geometry.
/// </summary>
[AssetType( Name = "Road Signal Set", Extension = "signals", Category = "Traffic" )]
public sealed class RoadSignalResource : GameResource
{
	public List<RoadSignalData> Signals { get; set; } = new();
}

public sealed class RoadSignalData
{
	/// <summary>Centre of the head's geometry, world space.</summary>
	public Vector3 Position { get; set; }

	/// <summary>Flat direction the lens looks at - i.e. back down the lane it governs.</summary>
	public Vector3 Facing { get; set; }

	/// <summary>Top and bottom of the housing, used to place the lamp column.</summary>
	public float Top { get; set; }
	public float Bottom { get; set; }
}
