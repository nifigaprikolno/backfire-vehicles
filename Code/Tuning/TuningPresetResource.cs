using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Data-driven factory tuning presets (e.g. Stock, Grip, Drift, Top Speed) authored as a
/// <see cref="GameResource"/> asset (<c>.presets</c>).
/// </summary>
[AssetType( Name = "Tuning Presets", Extension = "presets", Category = "Vehicles" )]
[Icon( "tune" )]
public sealed class TuningPresetResource : GameResource
{
	public List<TuningPresetEntry> Presets { get; set; } = new();
}

public sealed class TuningPresetEntry
{
	/// <summary>Stable key for save data and lookups.</summary>
	public string Id { get; set; } = "";

	/// <summary>Display label ("STOCK", "GRIP", "DRIFT", "TOP SPEED").</summary>
	public string Title { get; set; } = "";

	public TuneSetup Setup { get; set; } = new();
}
