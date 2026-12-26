using System.Collections.Generic;
using Sandbox;

/// <summary>
/// The baked traffic network as an s&box asset - see TrafficNetData.cs for what is in it and
/// tools/bake_ug2_splines_v3.py for how it is made, and TRAFFIC-V3-DESIGN.md for why traffic
/// follows a baked table of ways on instead of searching a graph.
///
/// A new file lands as `Assets/traffic/bayview_v3.trafficnet`; like every other s&box asset it needs
/// one editor pass to be imported before the game can load it.
/// </summary>
[AssetType( Name = "Traffic Network", Extension = "trafnet", Category = "Traffic" )]
public sealed class TrafficNetworkResource : GameResource
{
	/// <summary>0 on a file that predates versioning, 1 for the current shape.</summary>
	public int Version { get; set; }

	/// <summary>Which region of the original game this was baked from, e.g. ROUTESL4RA - the file
	/// names the region, so a network can never be silently loaded against the wrong city.</summary>
	public string Region { get; set; } = "";

	public string Source { get; set; } = "";

	/// <summary>Free-text notes from the bake, including the sampling step and the unit convention
	/// (points are metres).</summary>
	public string Notes { get; set; } = "";

	public List<TrafficPathRecord> Paths { get; set; } = new();

	public bool IsUsable => Version >= 1 && Paths != null && Paths.Count > 0;
}
