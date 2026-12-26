using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// A shortcut / alternative line an AI racer can choose instead of the main checkpoint loop. Place a holder
/// with child empties for the shortcut waypoints (in order), point <see cref="WaypointHolder"/> at it (or
/// fill <see cref="Points"/> directly), and say which stretch of the main loop it replaces
/// (<see cref="FromCheckpoint"/> → <see cref="ToCheckpoint"/>). Each racer rolls independently at the start
/// of every lap whether to take it - the odds scale with <see cref="BaseChance"/>, the route's
/// <see cref="Advantage"/> (how good the line is, so a bad shortcut is picked rarely) and the driver's
/// racing-line skill. When taken, the racer bends onto it gradually over the last few checkpoints before
/// the entry (see RaceLineRoute) so there's no sharp swerve.
///
/// <see cref="CountsAsCollected"/> lists the main-loop checkpoint indices a racer should be credited for
/// when it takes this shortcut past them - the race's lap validation already back-fills skipped
/// checkpoints when a later one is reached, so this is mostly documentation/insurance for wide detours.
/// </summary>
[Title( "Race Alt Route" )]
[Category( "Racing" )]
[Icon( "alt_route" )]
public sealed class RaceAltRoute : Component
{
	/// <summary>Holder whose children (in order) are the shortcut waypoints. Optional if <see cref="Points"/> is filled.</summary>
	[Property] public GameObject WaypointHolder { get; set; }

	/// <summary>Explicit world-space shortcut waypoints, used when <see cref="WaypointHolder"/> is unset.</summary>
	[Property] public List<Vector3> Points { get; set; } = new();

	/// <summary>Main-loop checkpoint index the shortcut departs from - the racer starts bending toward it a few checkpoints early.</summary>
	[Property] public int FromCheckpoint { get; set; } = 0;

	/// <summary>Main-loop checkpoint index the shortcut rejoins at (racing resumes from here).</summary>
	[Property] public int ToCheckpoint { get; set; } = 1;

	/// <summary>Main checkpoint indices to credit as collected when this shortcut bypasses them (race lap validation also back-fills, so this is belt-and-braces).</summary>
	[Property] public List<int> CountsAsCollected { get; set; } = new();

	/// <summary>How good this line is, 0..1. Higher = the AI (especially skilled drivers) picks it more; a low value marks a risky/slow detour it mostly avoids.</summary>
	[Property, Range( 0f, 1f )] public float Advantage { get; set; } = 0.5f;

	/// <summary>Base per-lap probability a racer even considers this shortcut, before Advantage/skill weighting.</summary>
	[Property, Range( 0f, 1f )] public float BaseChance { get; set; } = 0.5f;

	[Property, Group( "Gizmo" )] public Color GizmoColor { get; set; } = new( 0.2f, 0.9f, 1f );

	/// <summary>The shortcut waypoints in world space, from the holder's children or <see cref="Points"/>.</summary>
	public List<Vector3> ResolvePoints()
	{
		if ( WaypointHolder.IsValid() && WaypointHolder.Children.Count > 0 )
			return WaypointHolder.Children.Where( c => c.IsValid() ).Select( c => c.WorldPosition ).ToList();

		return Points is { Count: > 0 } ? new List<Vector3>( Points ) : new List<Vector3>();
	}

	/// <summary>Whether this alt route has enough geometry and a sane checkpoint span to be usable.</summary>
	public bool IsUsable( int checkpointCount )
	{
		if ( FromCheckpoint < 0 || ToCheckpoint <= FromCheckpoint || ToCheckpoint > checkpointCount )
			return false;

		return ResolvePoints().Count >= 1;
	}

	/// <summary>Per-lap selection probability for a driver of the given racing-line skill (0..1).</summary>
	public float SelectionProbability( float driverSkill )
	{
		// Weight by how good the line is and by driver skill: a skilled driver leans harder toward a
		// high-advantage shortcut and shies from a poor one; BaseChance is the overall frequency knob.
		var advantageWeight = 0.3f + 0.7f * Advantage;
		var skillWeight = 0.5f + driverSkill;               // 0.5..1.5
		return Math.Clamp( BaseChance * advantageWeight * skillWeight, 0f, 1f );
	}

	protected override void DrawGizmos()
	{
		var pts = ResolvePoints();
		if ( pts.Count == 0 )
			return;

		Gizmo.Draw.Color = GizmoColor;
		for ( int i = 0; i < pts.Count; i++ )
		{
			var local = WorldTransform.PointToLocal( pts[i] );
			Gizmo.Draw.LineSphere( local, 40f );
			if ( i > 0 )
				Gizmo.Draw.Line( WorldTransform.PointToLocal( pts[i - 1] ), local );
		}

		Gizmo.Draw.Text( $"alt {FromCheckpoint}->{ToCheckpoint} adv {Advantage:0.0}", new Transform( WorldTransform.PointToLocal( pts[0] ) + Vector3.Up * 80f ) );
	}
}
