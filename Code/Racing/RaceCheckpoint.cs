using System;
using System.Linq;
using Sandbox;

/// <summary>
/// One hand-placed checkpoint of a bot race route. Drop these as children of a single holder GameObject
/// and point the race line's checkpoints property at the holder - the route runs through
/// every checkpoint in HIERARCHY ORDER (drag to reorder, or force an explicit <see cref="Order"/>) and
/// closes back to the first, smoothed into a drivable curve. Draws a ring, its index and a yellow line to
/// the next checkpoint in the editor so the loop is visible while placing.
/// </summary>
[Title( "Race Checkpoint" )]
[Category( "Physics" )]
[Icon( "flag" )]
public class RaceCheckpoint : Component
{
	/// <summary>Explicit ordering override. -1 (default) uses the child order under the holder - drag
	/// checkpoints in the hierarchy to reorder. Mixed usage sorts by Order first, hierarchy second.</summary>
	[Property] public int Order { get; set; } = -1;

	/// <summary>
	/// Marks this as a STINT checkpoint - a mandatory timing gate. A lap only counts if every stint
	/// checkpoint was passed, they define the sectors the CLEAN SECTOR bonus is scored over, and each one
	/// is a split point measured against the player's best lap. Every OTHER checkpoint is purely an AI
	/// navigation waypoint and can be cut freely.
	///
	/// A race wants THREE of them, and checkpoint 0 (the start/finish line) always counts as one whether
	/// this is ticked or not - so mark two more around the lap. <see cref="RaceManager"/> warns if the
	/// total isn't three.
	/// </summary>
	[Property] public bool Stint { get; set; }

	[Property, Group( "Gizmo" )] public Color GizmoColor { get; set; } = Color.Orange;
	[Property, Group( "Gizmo" )] public float MarkerRadius { get; set; } = 60f;

	protected override void DrawGizmos()
	{
		if ( Gizmo.Camera is not null && WorldPosition.DistanceSquared( Gizmo.Camera.Position ) > 8000f * 8000f )
			return;

		var ordered = OrderedSiblings();
		var myIndex = ordered.IndexOf( this );

		// Index 0 is the start/finish line and is ALWAYS a stint gate, ticked or not.
		var isStint = Stint || myIndex == 0;

		// Stint gates read differently at a glance: cyan, a wider double ring and a tall pole, so the
		// three mandatory timing gates stand out from the navigation-only waypoints.
		Gizmo.Draw.Color = isStint ? new Color( 0.55f, 0.92f, 1f ) : GizmoColor;

		// flat ring, same manual-circle technique as CarWaypoint/Car.Gizmo
		const int segments = 16;
		var radius = isStint ? MarkerRadius * 1.6f : MarkerRadius;
		var previous = Vector3.Forward * radius;
		for ( int i = 1; i <= segments; i++ )
		{
			var angle = i / (float)segments * MathF.PI * 2f;
			var point = ( Vector3.Forward * MathF.Cos( angle ) + Vector3.Right * MathF.Sin( angle ) ) * radius;
			Gizmo.Draw.Line( previous, point );
			previous = point;
		}

		if ( isStint )
		{
			// second, inner ring + gate posts
			previous = Vector3.Forward * MarkerRadius;
			for ( int i = 1; i <= segments; i++ )
			{
				var angle = i / (float)segments * MathF.PI * 2f;
				var point = ( Vector3.Forward * MathF.Cos( angle ) + Vector3.Right * MathF.Sin( angle ) ) * MarkerRadius;
				Gizmo.Draw.Line( previous, point );
				previous = point;
			}

			Gizmo.Draw.Line( Vector3.Right * radius, Vector3.Right * radius + Vector3.Up * 260f );
			Gizmo.Draw.Line( Vector3.Right * -radius, Vector3.Right * -radius + Vector3.Up * 260f );
			Gizmo.Draw.Line( Vector3.Right * radius + Vector3.Up * 260f, Vector3.Right * -radius + Vector3.Up * 260f );
		}

		Gizmo.Draw.Line( Vector3.Zero, Vector3.Up * ( isStint ? 260f : 120f ) ); // pole so it reads from chase height

		if ( myIndex < 0 )
			return;

		Gizmo.Draw.Text( isStint ? $"{myIndex} · STINT" : $"{myIndex}", new Transform( Vector3.Up * ( isStint ? 285f : 140f ) ) );

		// yellow line + arrowhead to the NEXT checkpoint (wrapping), so the loop direction is obvious
		var next = ordered[( myIndex + 1 ) % ordered.Count];
		if ( next == this )
			return;

		var toNext = WorldTransform.PointToLocal( next.WorldPosition );
		Gizmo.Draw.Color = Color.Yellow;
		Gizmo.Draw.Line( Vector3.Zero, toNext );

		var direction = toNext.Normal;
		var arrowBase = toNext - direction * 40f;
		var side = Vector3.Cross( direction, Vector3.Up ).Normal * 14f;
		Gizmo.Draw.Line( toNext, arrowBase + side );
		Gizmo.Draw.Line( toNext, arrowBase - side );
	}

	/// <summary>All checkpoints under the same holder, in route order (Order override first, hierarchy second).</summary>
	public System.Collections.Generic.List<RaceCheckpoint> OrderedSiblings()
	{
		var parent = GameObject.Parent;
		if ( parent is null )
			return new() { this };

		var list = new System.Collections.Generic.List<(RaceCheckpoint cp, int index)>();
		int idx = 0;
		foreach ( var child in parent.Children )
		{
			if ( child.Components.Get<RaceCheckpoint>() is { Active: true } cp )
			{
				list.Add( (cp, idx) );
			}
			idx++;
		}

		list.Sort( ( a, b ) =>
		{
			int ordA = a.cp.Order < 0 ? int.MaxValue : a.cp.Order;
			int ordB = b.cp.Order < 0 ? int.MaxValue : b.cp.Order;
			int cmp = ordA.CompareTo( ordB );
			return cmp != 0 ? cmp : a.index.CompareTo( b.index );
		} );

		var result = new System.Collections.Generic.List<RaceCheckpoint>( list.Count );
		for ( int i = 0; i < list.Count; i++ )
			result.Add( list[i].cp );
		return result;
	}
}
