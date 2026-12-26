using System;
using System.Collections.Generic;

/// <summary>
/// Reference price table for every upgrade in <see cref="CarPartsCatalog"/>.
/// Stock and None tiers are free; keys match the <c>slot:tier</c> strings accepted by
/// <see cref="CarParts.TryInstall"/>.
/// </summary>
public static class PartPrices
{
	static readonly HashSet<string> FreeTiers = new( StringComparer.OrdinalIgnoreCase )
	{
		"Stock", "None", "Open", "Fixed", "NaturallyAspirated", "Street", "Stock185",
	};

	static readonly Dictionary<string, long> Prices = new( StringComparer.OrdinalIgnoreCase )
	{
		// ---- engine ----
		["AirIntake:Sport"] = 1_200,
		["AirIntake:Race"] = 3_200,
		["Exhaust:Sport"] = 1_500,
		["Exhaust:Race"] = 4_000,
		["Camshaft:Sport"] = 2_500,
		["Camshaft:Race"] = 6_500,
		["Ecu:Sport"] = 2_000,
		["Ecu:Race"] = 5_500,
		["Turbo:Stage1"] = 6_000,
		["Turbo:Stage2"] = 14_000,
		["Turbo:Stage3"] = 28_000,

		// ---- transmission ----
		["Clutch:Sport"] = 1_300,
		["Clutch:Race"] = 3_600,
		["Gearbox:StreetFiveSpeed"] = 5_000,
		["Gearbox:RaceSixSpeed"] = 12_000,
		["Flywheel:Lightweight"] = 1_600,
		["Flywheel:RaceLightweight"] = 4_200,
		["Differential:Sport"] = 3_000,
		["Differential:Race"] = 7_500,
		["Differential:DriftSpec"] = 6_000,

		// ---- suspension ----
		["Springs:Sport"] = 2_200,
		["Springs:Race"] = 5_800,
		["Springs:Drift"] = 5_000,
		["Dampers:Sport"] = 2_400,
		["Dampers:Race"] = 6_200,
		["Dampers:Drift"] = 5_400,
		["SwayBars:Sport"] = 1_100,
		["SwayBars:Race"] = 2_900,
		["SwayBars:Drift"] = 2_600,

		// ---- weight ----
		["WeightReduction:Interior"] = 2_800,
		["WeightReduction:Glass"] = 8_500,
		["WeightReduction:FullStrip"] = 19_000,

		// ---- brakes ----
		["BrakePads:Sport"] = 900,
		["BrakePads:Race"] = 2_400,
		["BrakeRotors:Sport"] = 1_400,
		["BrakeRotors:Race"] = 3_800,
		["BrakeBiasController:Adjustable"] = 1_800,
		["BrakeBiasController:RaceAdjustable"] = 4_200,

		// ---- tires ----
		["Tires:Sport"] = 1_800,
		["Tires:SemiSlick"] = 5_200,
		["Tires:Drift"] = 4_400,

		// ---- section width ----
		["TireWidth:Wide205"] = 900,
		["TireWidth:Wide225"] = 2_100,
		["TireWidth:Wide245"] = 4_300,

		// ---- aero ----
		["FrontAero:Lip"] = 900,
		["FrontAero:Splitter"] = 2_400,
		["FrontAero:RaceSplitter"] = 5_200,
		["RearAero:DeckLid"] = 800,
		["RearAero:Wing"] = 2_600,
		["RearAero:GTWing"] = 5_600,
	};

	/// <summary>Canonical <c>slot:tier</c> key used across the price table and save data.</summary>
	public static string PartKey( string slot, string tier ) => $"{slot}:{tier}";

	/// <summary>Price of a slot/tier. Returns 0 for free stock tiers, or -1 if unpriced.</summary>
	public static long PriceOf( string slot, string tier )
	{
		if ( string.IsNullOrEmpty( slot ) || string.IsNullOrEmpty( tier ) )
			return -1;
		if ( FreeTiers.Contains( tier ) )
			return 0;
		return Prices.TryGetValue( PartKey( slot, tier ), out var price ) ? price : -1;
	}

	/// <summary>Full price table in display order.</summary>
	public static IEnumerable<KeyValuePair<string, long>> All => Prices;
}
