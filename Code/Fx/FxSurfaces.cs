using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>What a surface throws up when it is hit or driven over.</summary>
public enum FxDebrisKind
{
	None,
	Stones,
	Splinters,
	Clods,
	Grass,
	Snow,
}

/// <summary>How one kind of ground looks when it is disturbed. Colours are linear, alpha is the puff's peak opacity.</summary>
public readonly record struct SurfaceFx(
	Color Dust,
	float Density,
	float Size,
	float Life,
	FxDebrisKind Debris,
	float MinImpactSpeed )
{
	/// <summary>Nothing visible: hard clean ground such as dry metal or an unknown surface.</summary>
	public static readonly SurfaceFx None = new( new Color( 0.6f, 0.6f, 0.6f, 0f ), 0f, 0f, 0f, FxDebrisKind.None, float.MaxValue );
}

/// <summary>
/// Surface name -> <see cref="SurfaceFx"/>. Names are matched the way the car's grip table is: exact, then by
/// substring, so "asphalt_worn" and "gravel_road" both find an entry. Keys mirror <c>Car.SurfaceGripOverrides</c>
/// and <c>CarSkidmarks.SurfaceColors</c> so a surface that grips differently also looks different.
/// </summary>
public static class FxSurfaces
{
	static readonly Dictionary<string, SurfaceFx> table = new( StringComparer.OrdinalIgnoreCase )
	{
		// Hard ground: a faint grey puff from paint and grit.
		["asphalt"] = new( new Color( 0.55f, 0.55f, 0.56f, 0.30f ), 0.5f, 0.8f, 0.7f, FxDebrisKind.Stones, 350f ),
		["asphalt_worn"] = new( new Color( 0.56f, 0.55f, 0.52f, 0.34f ), 0.6f, 0.9f, 0.8f, FxDebrisKind.Stones, 320f ),
		["concrete"] = new( new Color( 0.70f, 0.70f, 0.68f, 0.38f ), 0.7f, 0.9f, 0.8f, FxDebrisKind.Stones, 320f ),
		["cobblestone"] = new( new Color( 0.62f, 0.60f, 0.56f, 0.34f ), 0.7f, 0.9f, 0.8f, FxDebrisKind.Stones, 300f ),
		["tile"] = new( new Color( 0.72f, 0.70f, 0.66f, 0.30f ), 0.5f, 0.8f, 0.7f, FxDebrisKind.Stones, 350f ),
		["granite"] = new( new Color( 0.66f, 0.65f, 0.64f, 0.40f ), 0.8f, 0.9f, 0.8f, FxDebrisKind.Stones, 300f ),
		["rock"] = new( new Color( 0.62f, 0.60f, 0.57f, 0.45f ), 1.0f, 1.1f, 0.9f, FxDebrisKind.Stones, 260f ),

		// Loose ground.
		["gravel"] = new( new Color( 0.62f, 0.58f, 0.50f, 0.50f ), 1.2f, 1.2f, 1.0f, FxDebrisKind.Stones, 180f ),
		["dirt"] = new( new Color( 0.52f, 0.40f, 0.28f, 0.55f ), 1.3f, 1.4f, 1.2f, FxDebrisKind.Clods, 160f ),
		["sand"] = new( new Color( 0.82f, 0.72f, 0.52f, 0.55f ), 1.5f, 1.6f, 1.3f, FxDebrisKind.None, 140f ),
		["mud"] = new( new Color( 0.30f, 0.22f, 0.15f, 0.60f ), 1.0f, 1.0f, 0.9f, FxDebrisKind.Clods, 160f ),
		["grass"] = new( new Color( 0.42f, 0.46f, 0.28f, 0.35f ), 0.8f, 1.0f, 0.9f, FxDebrisKind.Grass, 200f ),
		["snow"] = new( new Color( 0.92f, 0.95f, 1.00f, 0.60f ), 1.4f, 1.5f, 1.4f, FxDebrisKind.Snow, 140f ),
		// Deep, loose roadside snowbanks: a bigger, denser, longer-lived powder burst from lower speed.
		["snowbank"] = new( new Color( 0.94f, 0.96f, 1.00f, 0.72f ), 2.0f, 2.1f, 1.8f, FxDebrisKind.Snow, 90f ),
		["ice"] = new( new Color( 0.82f, 0.90f, 0.98f, 0.32f ), 0.55f, 0.85f, 0.65f, FxDebrisKind.Snow, 260f ),

		// Props.
		["wood"] = new( new Color( 0.60f, 0.48f, 0.34f, 0.35f ), 0.8f, 0.8f, 0.8f, FxDebrisKind.Splinters, 250f ),

		// Water surfaces: light white mist on impact.
		["puddle"] = new( new Color( 0.85f, 0.90f, 0.95f, 0.45f ), 1.0f, 1.0f, 0.7f, FxDebrisKind.None, 200f ),
		["water"] = new( new Color( 0.85f, 0.90f, 0.95f, 0.45f ), 1.0f, 1.0f, 0.7f, FxDebrisKind.None, 200f ),
	};

	// Longest keys first, so "asphalt_worn" is tried before "asphalt" when substring matching.
	static readonly string[] bySpecificity = BuildOrder();

	static string[] BuildOrder()
	{
		var keys = new List<string>( table.Keys );
		keys.Sort( ( a, b ) => b.Length.CompareTo( a.Length ) );
		return keys.ToArray();
	}

	/// <summary>Profile for a surface name; <see cref="SurfaceFx.None"/> when nothing matches.</summary>
	public static SurfaceFx Get( string surfaceName )
	{
		if ( string.IsNullOrEmpty( surfaceName ) )
			return SurfaceFx.None;

		if ( table.TryGetValue( surfaceName, out var exact ) )
			return exact;

		foreach ( var key in bySpecificity )
			if ( surfaceName.Contains( key, StringComparison.OrdinalIgnoreCase ) )
				return table[key];

		return SurfaceFx.None;
	}

	/// <summary>True when the surface throws up a visible cloud at all.</summary>
	public static bool Dusty( string surfaceName ) => Get( surfaceName ).Density > 0f;

	/// <summary>
	/// Wet ground does not lift dry dust: it flings darker, heavier spray. Blends the colour toward a wet brown-grey
	/// and shortens the life. <paramref name="wetness"/> is 0..1.
	/// </summary>
	public static SurfaceFx Wet( SurfaceFx fx, float wetness )
	{
		wetness = Math.Clamp( wetness, 0f, 1f );
		if ( wetness <= 0.01f || fx.Density <= 0f )
			return fx;

		var wetColour = new Color( 0.38f, 0.37f, 0.36f, fx.Dust.a );
		return fx with
		{
			Dust = Color.Lerp( fx.Dust, wetColour, wetness * 0.7f ),
			Life = fx.Life * (1f - 0.3f * wetness),
		};
	}
}
