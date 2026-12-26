using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Data-driven per-RPM floor/ceiling bands for ECU and turbo curve tuning, one entry per installed-part tier.
/// Entries are keyed by <c>EcuTier</c>/<c>TurboTier</c> enum value names ("Stock", "Sport", "Race",
/// "NaturallyAspirated", "Stage1", "Stage2", "Stage3").
/// </summary>
[AssetType( Name = "ECU/Turbo Part Limits", Extension = "partlim", Category = "Vehicles" )]
[Icon( "speed" )]
public sealed class EcuPartLimitsResource : GameResource
{
	public List<PartLimitsEntry> EcuParts { get; set; } = new();
	public List<PartLimitsEntry> TurboParts { get; set; } = new();
}

public sealed class PartLimitsEntry
{
	/// <summary>Matches an <c>EcuTier</c> or <c>TurboTier</c> enum value name exactly.</summary>
	public string Key { get; set; } = "";

	/// <summary>Display label ("STOCK ECU", "STAGE 1", ...).</summary>
	public string Name { get; set; } = "";

	public float FloorStart { get; set; }
	public float FloorEnd { get; set; }
	public float CeilStart { get; set; }
	public float CeilEnd { get; set; }

	/// <summary>When true (e.g. stock ECU), the curve cannot be edited until an aftermarket ECU is installed.</summary>
	public bool Locked { get; set; }
}
