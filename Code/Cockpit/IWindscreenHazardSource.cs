using Sandbox;

/// <summary>
/// Optional windscreen hazard source (interior condensation fog, mud/dirt splatter, and
/// active washer-fluid cycle) consumed by <see cref="CarWipers"/> and <see cref="CarGlassBehind"/>.
/// Implement on any vehicle component to drive windscreen fog/mud effects without coupling
/// the cockpit systems to a specific game mode.
/// </summary>
public interface IWindscreenHazardSource : IValid
{
	/// <summary>Whether the hazard source is currently active.</summary>
	bool Enabled { get; }

	/// <summary>True while an active windscreen wash cycle should run the wipers at high speed.</summary>
	bool WindscreenWashing { get; }

	/// <summary>Interior windscreen condensation fog amount (0..1).</summary>
	float FogLevel { get; }

	/// <summary>Windscreen mud/dirt occlusion amount (0..1).</summary>
	float DirtAmount { get; }

	/// <summary>Seed selecting the procedural windscreen mud splatter layout.</summary>
	float DirtSeed { get; }
}
