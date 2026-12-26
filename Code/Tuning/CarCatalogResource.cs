using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Data-driven vehicle catalog asset (<c>.cardex</c>): defines available vehicles, pricing,
/// showroom metadata, and prefab paths without hardcoding rosters in C#.
/// </summary>
[AssetType( Name = "Car Dealership", Extension = "cardex", Category = "Vehicles" )]
[Icon( "storefront" )]
public sealed class CarCatalogResource : GameResource
{
	public List<CarCatalogEntry> Cars { get; set; } = new();
}

public sealed class CarCatalogEntry
{
	/// <summary>Stable key stored in saves. Renaming <see cref="Title"/> is safe; renaming this is not.</summary>
	public string Id { get; set; } = "";

	/// <summary>Display name on showroom cards.</summary>
	public string Title { get; set; } = "";

	/// <summary>Class label ("STREET", "TUNER", "EXOTIC", "RALLY").</summary>
	public string Class { get; set; } = "STREET";

	public long Price { get; set; }

	/// <summary>
	/// Prefab path resolved at spawn time via <see cref="GameObject.GetPrefab"/> so entries remain
	/// resilient across asset recompiles.
	/// </summary>
	public string Prefab { get; set; } = "";

	/// <summary>Resolve the prefab right now, or return null with a warning if not compiled yet.</summary>
	public GameObject LoadPrefab()
	{
		if ( string.IsNullOrWhiteSpace( Prefab ) )
			return null;
		var go = GameObject.GetPrefab( Prefab );
		if ( go is null )
			Log.Warning( $"[Backfire] cardex {Id}: prefab '{Prefab}' did not resolve" );
		return go;
	}

	/// <summary>Marks the default starter car given for free on first launch.</summary>
	public bool StarterCar { get; set; }

	/// <summary>Headline showroom specs.</summary>
	public string PowerText { get; set; } = "";
	public string DrivetrainText { get; set; } = "";

	/// <summary>Optional flavor text shown under headline specs.</summary>
	public string Description { get; set; } = "";
}
