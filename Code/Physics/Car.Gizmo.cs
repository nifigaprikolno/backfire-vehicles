using System;
using System.Linq;
using Sandbox;

public partial class Car
{
	/// <summary>
	/// Editor-only debug view: suspension rays and wheel discs, drawn in the chassis's local space.
	/// Green = wheel grounded, red = airborne. Helps tune axle layout without entering play mode.
	/// </summary>
	protected override void DrawGizmos()
	{
		DrawWheelGizmo( FrontAxle, FrontAxle.Left, -1f );
		DrawWheelGizmo( FrontAxle, FrontAxle.Right, 1f );
		DrawWheelGizmo( RearAxle, RearAxle.Left, -1f );
		DrawWheelGizmo( RearAxle, RearAxle.Right, 1f );
	}

	void DrawWheelGizmo( CarAxle axle, WheelState wheel, float side )
	{
		var mount = Vector3.Forward * axle.PositionForward
			+ Vector3.Right * side * axle.TrackWidth * 0.5f
			+ Vector3.Up * axle.MountHeight;

		var rayLength = SpringLength + axle.WheelRadius;

		Gizmo.Draw.Color = wheel.IsGrounded ? Color.Green : Color.Red;

		if ( SimplifiedGizmo )
		{
			// Just the center ray, matching how this addon's gizmo used to draw before the 3-point
			// suspension change - cheaper to render when a scene has many cars visible at once
			// (traffic/AI cars), at the cost of not showing the tire-width sampling.
			Gizmo.Draw.Line( mount, mount - Vector3.Up * rayLength );
		}
		else
		{
			var widthOffset = Vector3.Right * axle.WheelWidth * 0.5f;

			// Three sample points spanning the tire's width, matching CastWheelContact.
			Gizmo.Draw.Line( mount, mount - Vector3.Up * rayLength );
			Gizmo.Draw.Line( mount - widthOffset, mount - widthOffset - Vector3.Up * rayLength );
			Gizmo.Draw.Line( mount + widthOffset, mount + widthOffset - Vector3.Up * rayLength );
		}

		// Outside play mode nothing simulates, so wheel.Compression is 0 and the raw spring math
		// draws the wheel at full droop - permanently a few inches below where the model rests in
		// the saved scene. Substitute the static equilibrium compression (each wheel holding a
		// quarter of the body against gravity) so the editor gizmo lines up with the rest pose.
		// One gravity, the engine's own, and it is the same figure in the editor and on play.
		var compression = wheel.Compression;
		if ( Scene.IsEditor && EffectiveSpringStrength > 0f )
		{
			var gravity = Scene.PhysicsWorld.Gravity.Length;
			compression = MathF.Min( gravity * 0.25f / EffectiveSpringStrength, SpringLength );
		}

		var wheelCenter = mount - Vector3.Up * ( SpringLength - compression );
		var steerRotation = Rotation.FromAxis( Vector3.Up, wheel.SteerAngle );
		var forward = steerRotation * Vector3.Forward;
		var up = steerRotation * Vector3.Up;

		var segments = SimplifiedGizmo ? 8 : 16;
		var previous = wheelCenter + forward * axle.WheelRadius;

		for ( int i = 1; i <= segments; i++ )
		{
			var angle = i / (float)segments * MathF.PI * 2f;
			var point = wheelCenter + ( forward * MathF.Cos( angle ) + up * MathF.Sin( angle ) ) * axle.WheelRadius;
			Gizmo.Draw.Line( previous, point );
			previous = point;
		}
	}
}
