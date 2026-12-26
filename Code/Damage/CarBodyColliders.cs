using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Builds per-zone convex hull chassis colliders (plastic bumpers, sheet-metal sides/roof, glass
/// windscreens, low-friction metallic underbody floor) from any <see cref="ICarHullProvider"/>
/// registered in <see cref="CarHullRegistry"/> for <see cref="HullProfile"/>.
/// When no hull provider matches, existing prefab colliders remain untouched.
/// </summary>
[Title( "Car Body Colliders" )]
[Category( "Vehicles" )]
[Icon( "directions_car" )]
public sealed class CarBodyColliders : Component
{
	/// <summary>Height of the floor's underside above the car's origin (model space, units).</summary>
	public const float FloorBottom = 10f;

	/// <summary>Lowest height of the front lip's collision hull (model space, units).</summary>
	public const float LipMinHeight = FloorBottom;

	/// <summary>Low-friction underbody surface asset path (falls back to built-in "metal" if absent).</summary>
	[Property] public string FloorSurface { get; set; } = "surfaces/car_underbody.surface";

	/// <summary>Hull profile key queried in <see cref="CarHullRegistry"/> (leave empty to keep prefab colliders).</summary>
	[Property] public string HullProfile { get; set; } = "";

	protected override void OnAwake()
	{
		if ( Scene.IsEditor )
			return;

		Build();
	}

	void Build()
	{
		foreach ( var child in GameObject.Children )
			if ( child.Name.StartsWith( "Body hull " ) )
				return;

		var bodyHulls = CarHullRegistry.GetBodyHulls( HullProfile );
		var partHulls = CarHullRegistry.GetPartHulls( HullProfile );
		if ( bodyHulls.Count == 0 && partHulls.Count == 0 )
			return;

		var made = 0;
		foreach ( var (name, points) in bodyHulls )
		{
			if ( points is null || points.Length < 4 )
				continue;

			var go = new GameObject( true, $"Body hull {name}" );
			go.Flags |= GameObjectFlags.NotSaved;
			go.NetworkMode = NetworkMode.Never;
			go.SetParent( GameObject, keepWorldPosition: false );

			var model = HullModel( name, points, out var how );
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Surface = SurfaceFor( name );
			made++;
			if ( how != "hull" )
				Log.Warning( $"[Backfire] car body: the {name} hull would not build from its {points.Length} points - {how}" );
		}

		foreach ( var (name, points) in partHulls )
		{
			if ( (name != "lip_front" && name != "lip") || points is null || points.Length < 4 )
				continue;

			var go = new GameObject( true, $"Body hull {name}" );
			go.Flags |= GameObjectFlags.NotSaved;
			go.NetworkMode = NetworkMode.Never;
			go.SetParent( GameObject, keepWorldPosition: false );

			var lift = LipMinHeight - points.Min( p => p.z );
			var lifted = lift > 0 ? points.Select( p => p.WithZ( p.z + lift ) ).ToArray() : points;
			var model = HullModel( name, lifted, out var how );
			if ( how != "hull" )
				Log.Warning( $"[Backfire] car body: the {name} hull would not build from its {points.Length} points - {how}" );

			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Surface = SurfaceFor( "floor" );
			made++;
		}

		if ( made > 0 )
			Log.Info( $"[Backfire] car body: {made} hull colliders on '{GameObject.Name}'" );
	}

	static Model HullModel( string name, Vector3[] points, out string how )
	{
		how = "hull";
		var model = Model.Builder.AddCollisionHull( points ).Create();
		if ( HullCount( model ) > 0 )
			return model;

		how = "built from 20 spread points instead";
		model = Model.Builder.AddCollisionHull( Spread( points, 20 ) ).Create();
		if ( HullCount( model ) > 0 )
			return model;

		how = "a box of its bounds instead";
		var bounds = BBox.FromPoints( points );
		return Model.Builder.AddCollisionBox( bounds.Size * 0.5f, bounds.Center ).Create();
	}

	static int HullCount( Model model ) => model?.Physics?.Parts.Sum( p => p.Hulls.Count ) ?? 0;

	static Vector3[] Spread( Vector3[] points, int count )
	{
		if ( points.Length <= count )
			return points;

		var taken = new List<Vector3> { points[0] };
		var nearest = new float[points.Length];
		for ( int i = 0; i < points.Length; i++ )
			nearest[i] = points[i].DistanceSquared( points[0] );

		while ( taken.Count < count )
		{
			var best = 0;
			for ( int i = 1; i < points.Length; i++ )
				if ( nearest[i] > nearest[best] )
					best = i;
			var p = points[best];
			taken.Add( p );
			for ( int i = 0; i < points.Length; i++ )
				nearest[i] = MathF.Min( nearest[i], points[i].DistanceSquared( p ) );
		}
		return taken.ToArray();
	}

	Surface SurfaceFor( string part )
	{
		var surface = part switch
		{
			"floor" => ResourceLibrary.Get<Surface>( FloorSurface ) ?? Surface.FindByName( "metal" ),
			"nose" or "tail" => Surface.FindByName( "plastic" ),
			"windshield" or "rearglass" => Surface.FindByName( "glass" ),
			_ => Surface.FindByName( "metal.sheet" ),
		};

		if ( surface is null )
			Log.Warning( $"[Backfire] car body: no surface for {part}" );
		return surface;
	}
}
