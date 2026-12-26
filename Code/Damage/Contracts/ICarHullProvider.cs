using System;
using System.Collections.Generic;

/// <summary>
/// Optional provider for precomputed convex hull point clouds used by
/// <see cref="CarBodyColliders"/> (chassis zone hulls) and <see cref="CarBodyPart"/>
/// (detachable part trigger hulls). Register one or more providers via
/// <see cref="CarHullRegistry"/> to supply custom per-vehicle collision clouds without
/// hardcoding vehicle geometry in the core library.
/// </summary>
public interface ICarHullProvider
{
	/// <summary>
	/// Returns named convex-hull point clouds (in car-local inches) for chassis colliders
	/// matching <paramref name="profile"/>, or <see langword="null"/> if unhandled.
	/// </summary>
	IReadOnlyList<(string Name, Vector3[] Points)> GetBodyHulls( string profile );

	/// <summary>
	/// Returns named convex-hull point clouds (in part-local inches) for detachable parts
	/// matching <paramref name="profile"/>, or <see langword="null"/> if unhandled.
	/// </summary>
	IReadOnlyList<(string Name, Vector3[] Points)> GetPartHulls( string profile );
}

/// <summary>
/// Global registry of <see cref="ICarHullProvider"/> instances consulted by
/// <see cref="CarBodyColliders"/> and <see cref="CarBodyPart"/>. When no provider matches
/// a profile, both components fall back gracefully to existing colliders or model bounds.
/// </summary>
public static class CarHullRegistry
{
	static readonly List<ICarHullProvider> providers = new();

	static readonly (string Name, Vector3[] Points)[] Empty = Array.Empty<(string, Vector3[])>();

	/// <summary>Registers a hull provider (most recently registered is queried first).</summary>
	public static void Register( ICarHullProvider provider )
	{
		if ( provider is null || providers.Contains( provider ) )
			return;

		providers.Insert( 0, provider );
	}

	/// <summary>Removes a previously registered hull provider.</summary>
	public static void Unregister( ICarHullProvider provider )
	{
		if ( provider is not null )
			providers.Remove( provider );
	}

	/// <summary>Clears all registered providers.</summary>
	public static void Clear() => providers.Clear();

	/// <summary>Looks up body convex hull clouds for <paramref name="profile"/>.</summary>
	public static IReadOnlyList<(string Name, Vector3[] Points)> GetBodyHulls( string profile )
	{
		if ( string.IsNullOrWhiteSpace( profile ) )
			return Empty;

		for ( int i = 0; i < providers.Count; i++ )
		{
			var result = providers[i].GetBodyHulls( profile );
			if ( result is not null && result.Count > 0 )
				return result;
		}

		return Empty;
	}

	/// <summary>Looks up detachable-part convex hull clouds for <paramref name="profile"/>.</summary>
	public static IReadOnlyList<(string Name, Vector3[] Points)> GetPartHulls( string profile )
	{
		if ( string.IsNullOrWhiteSpace( profile ) )
			return Empty;

		for ( int i = 0; i < providers.Count; i++ )
		{
			var result = providers[i].GetPartHulls( profile );
			if ( result is not null && result.Count > 0 )
				return result;
		}

		return Empty;
	}

	/// <summary>Builds the 8 corners of a local bounding box as a fallback convex hull cloud.</summary>
	public static Vector3[] BoxCorners( BBox bounds )
	{
		var min = bounds.Mins;
		var max = bounds.Maxs;
		return new[]
		{
			new Vector3( min.x, min.y, min.z ),
			new Vector3( max.x, min.y, min.z ),
			new Vector3( min.x, max.y, min.z ),
			new Vector3( max.x, max.y, min.z ),
			new Vector3( min.x, min.y, max.z ),
			new Vector3( max.x, min.y, max.z ),
			new Vector3( min.x, max.y, max.z ),
			new Vector3( max.x, max.y, max.z ),
		};
	}
}
