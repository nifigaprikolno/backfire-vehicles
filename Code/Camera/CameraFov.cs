using System;
using Sandbox;

/// <summary>
/// The project's FOV convention: every lens is authored as a VERTICAL angle and every camera runs
/// with <see cref="CameraComponent.FovAxis"/> = Vertical.
///
/// Why vertical: a fixed horizontal FOV means a wider screen shows the same amount left-to-right
/// and LESS top-to-bottom - on 21:9 the road ahead is cropped away and the car fills more of the
/// frame than it does on 16:9. That is the wrong trade for a driving game, where the vertical
/// framing IS the composition - horizon, bonnet, mirrors. With the axis pinned to Vertical the
/// engine keeps that framing and widens the sides on wide displays natively; this class used to
/// emulate exactly that by rewriting a horizontal FOV per aspect, and now only has to make sure
/// the axis is actually set (a camera fresh from a prefab or created in code defaults to
/// Horizontal) and convert for the few readers that still need a horizontal angle.
///
/// Readers that project to the screen or test the view cone (flare projection, the traffic
/// spawner's frustum test) must NOT treat FieldOfView as horizontal any more - they go through
/// <see cref="HorizontalDegrees"/> / <see cref="VerticalDegrees"/>, which respect the camera's
/// actual axis, so a stray unconverted camera still computes correctly.
/// </summary>
public static class CameraFov
{
	/// <summary>The shape the OLD horizontal numbers were authored against - only used when
	/// converting a legacy horizontal angle into the vertical convention.</summary>
	public const float ReferenceAspect = 16f / 9f;

	/// <summary>Current display aspect, with a sane fallback before the swapchain exists.</summary>
	public static float ScreenAspect
	{
		get
		{
			var size = Screen.Size;
			return size.y > 1f ? size.x / size.y : ReferenceAspect;
		}
	}

	public static float VerticalFromHorizontal( float horizontal, float aspect )
	{
		var half = MathX.DegreeToRadian( MathX.Clamp( horizontal, 1f, 179f ) ) * 0.5f;
		return MathX.RadianToDegree( 2f * MathF.Atan( MathF.Tan( half ) / MathF.Max( 0.01f, aspect ) ) );
	}

	public static float HorizontalFromVertical( float vertical, float aspect )
	{
		var half = MathX.DegreeToRadian( MathX.Clamp( vertical, 1f, 179f ) ) * 0.5f;
		return MathX.RadianToDegree( 2f * MathF.Atan( MathF.Tan( half ) * MathF.Max( 0.01f, aspect ) ) );
	}

	/// <summary>The camera's VERTICAL angle, whatever axis it happens to run on.</summary>
	public static float VerticalDegrees( CameraComponent camera )
	{
		if ( !camera.IsValid() )
			return 30f;
		return camera.FovAxis == CameraComponent.Axis.Vertical
			? camera.FieldOfView
			: VerticalFromHorizontal( camera.FieldOfView, ScreenAspect );
	}

	/// <summary>The camera's HORIZONTAL angle on the current display, whatever axis it runs on.
	/// This is what view-cone tests and screen projections actually want.</summary>
	public static float HorizontalDegrees( CameraComponent camera )
	{
		if ( !camera.IsValid() )
			return 60f;
		return camera.FovAxis == CameraComponent.Axis.Vertical
			? HorizontalFromVertical( camera.FieldOfView, ScreenAspect )
			: camera.FieldOfView;
	}

	/// <summary>Write an authored VERTICAL FOV onto a camera, pinning the axis with it. Null-safe so
	/// call sites stay one line.</summary>
	public static void Apply( CameraComponent camera, float vertical )
	{
		if ( !camera.IsValid() )
			return;

		camera.FovAxis = CameraComponent.Axis.Vertical;
		camera.FieldOfView = MathX.Clamp( vertical, 10f, 120f );
	}
}
