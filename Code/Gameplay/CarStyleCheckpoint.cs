using System;
using Sandbox;

/// <summary>
/// A course marker for <see cref="CarStylePoints"/>' clean-driving bonus: place a chain of these
/// along a course, and each time the player's car passes within <see cref="Radius"/> of one having
/// not collided with anything since the previous checkpoint, a CLEAN SECTION award fires. Purely a
/// position + radius - no collider or trigger setup needed.
/// </summary>
[Title( "Car Style Checkpoint" )]
[Category( "Physics" )]
[Icon( "flag" )]
public class CarStyleCheckpoint : Component
{
	/// <summary>How close (units) the car must pass to count as reaching this checkpoint.</summary>
	[Property] public float Radius { get; set; } = 400f;

	protected override void DrawGizmos()
	{
		Gizmo.Draw.Color = Color.Orange.WithAlpha( 0.6f );

		// Flat ring showing the pass radius - same manual-circle technique CarWaypoint uses
		// (no assumed circle-drawing gizmo helper).
		const int segments = 24;
		var previous = Vector3.Forward * Radius;

		for ( int i = 1; i <= segments; i++ )
		{
			var angle = i / (float)segments * MathF.PI * 2f;
			var point = ( Vector3.Forward * MathF.Cos( angle ) + Vector3.Right * MathF.Sin( angle ) ) * Radius;
			Gizmo.Draw.Line( previous, point );
			previous = point;
		}

		Gizmo.Draw.Line( Vector3.Zero, Vector3.Up * 150f );
	}
}
