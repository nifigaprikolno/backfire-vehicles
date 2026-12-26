using System;
using Sandbox;

/// <summary>
/// One point along a traffic lane. Chain these with <see cref="Next"/> to build a route - point the
/// last one's <see cref="Next"/> back at the first to close a loop, or leave it null for a dead-end
/// route a car drives to once and stops at. A two-way road is just two independent chains, one per
/// direction, each offset to its own side of the road.
///
/// Draws itself as a small ring plus an arrow toward <see cref="Next"/> in the editor (visible
/// whenever the GameObject is selected or the component is otherwise shown) - lets you see the lane
/// you're building and its direction while placing points, instead of authoring blind.
/// </summary>
[Title( "Car Waypoint" )]
[Category( "Physics" )]
[Icon( "place" )]
public class CarWaypoint : Component
{
	/// <summary>The next point in this lane. Null means "end of the route" - a car following the chain stops here instead of advancing.</summary>
	[Property] public CarWaypoint Next { get; set; }

	/// <summary>Speed limit approaching this point, in km/h. 0 means no override - the driving car's own cruise speed applies.</summary>
	[Property] public float SpeedLimitKmh { get; set; } = 0f;

	[Property, Group( "Gizmo" )] public Color GizmoColor { get; set; } = Color.Cyan;
	[Property, Group( "Gizmo" )] public float MarkerRadius { get; set; } = 18f;

	protected override void DrawGizmos()
	{
		Gizmo.Draw.Color = GizmoColor;

		// Small flat ring marking the point itself - same manual-circle technique Car.Gizmo.cs
		// uses for the wheel discs (no assumed "draw a sphere" gizmo helper).
		const int segments = 12;
		var previous = Vector3.Forward * MarkerRadius;

		for ( int i = 1; i <= segments; i++ )
		{
			var angle = i / (float)segments * MathF.PI * 2f;
			var point = ( Vector3.Forward * MathF.Cos( angle ) + Vector3.Right * MathF.Sin( angle ) ) * MarkerRadius;
			Gizmo.Draw.Line( previous, point );
			previous = point;
		}

		if ( Next is null || !Next.IsValid() )
			return;

		// Next's position converted into this waypoint's local gizmo space - DrawGizmos coordinates
		// are local to the GameObject the component sits on (same as every other gizmo in this
		// project), and waypoints are separate GameObjects scattered across the map.
		var toNext = WorldTransform.PointToLocal( Next.GameObject.WorldPosition );

		Gizmo.Draw.Color = Color.Yellow;
		Gizmo.Draw.Line( Vector3.Zero, toNext );

		var direction = toNext.Normal;
		var arrowBase = toNext - direction * 24f;
		var side = Vector3.Cross( direction, Vector3.Up ).Normal * 8f;

		Gizmo.Draw.Line( toNext, arrowBase + side );
		Gizmo.Draw.Line( toNext, arrowBase - side );
	}
}
