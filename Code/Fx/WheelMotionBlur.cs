using System;
using System.Linq;
using Sandbox;
using Sandbox.Rendering;

/// <summary>
/// Per-wheel rotational motion blur. Projects each of the car's four wheel hubs to a screen-space disc
/// and drives <c>shaders/wheel_spin_blur.shader</c>, which smears the frame tangentially inside each disc
/// so fast-spinning spokes blur into a disc. The blur amount follows each wheel's own rolling speed, so it
/// fades in as you accelerate and (unlike the fullscreen effect) still shows on a wheel that's spun up
/// while the car itself is barely moving - e.g. a burnout. Put this on the chase
/// <see cref="CameraComponent"/> GameObject, alongside <see cref="CarCamera"/>/<see cref="SpeedPostProcess"/>.
/// </summary>
[Title( "Wheel Motion Blur" )]
[Category( "Physics" )]
[Icon( "blur_circular" )]
public sealed class WheelMotionBlur : Component, Component.ExecuteInEditor
{
	[RequireComponent] public CameraComponent Camera { get; set; }

	/// <summary>Car whose wheels get blurred. Auto-finds the first <see cref="Car"/> in the scene if unset.</summary>
	[Property] public Car Target { get; set; }

	/// <summary>Wheel rolling speed (units/s of contact-patch travel) below which there's no blur.</summary>
	[Property, Group( "Response" )] public float MinSpinSpeed { get; set; } = 350f;

	/// <summary>Wheel rolling speed (units/s) at which the blur reaches full strength.</summary>
	[Property, Group( "Response" )] public float FullSpinSpeed { get; set; } = 1600f;

	/// <summary>Overall smear length multiplier - how far a rim pixel streaks along its arc at full spin.</summary>
	[Property, Group( "Look" ), Range( 0f, 3f )] public float BlurScale { get; set; } = 1.4f;

	/// <summary>Fudge factor on the projected wheel radius, to cover the tyre + a little slack around it.</summary>
	[Property, Group( "Look" ), Range( 0.5f, 2f )] public float ScreenRadiusPad { get; set; } = 1.15f;

	/// <summary>Editor-only: force this spin amount (0..1) on every on-screen wheel to preview the look without driving. 0 = follow real wheel speed.</summary>
	[Property, Group( "Debug" ), Range( 0f, 1f )] public float DebugSpin { get; set; } = 0f;

	Material material;
	CommandList commandList;
	readonly RenderAttributes attributes = new();

	protected override void OnEnabled()
	{
		material = Material.FromShader( "shaders/wheel_spin_blur.shader" );
		commandList = new CommandList( "Wheel Motion Blur" );
		// Order 900 puts it before SpeedPostProcess (1000) so the wheels blur first and the speed lines
		// draw on top of the finished frame.
		Camera.AddCommandList( commandList, Stage.AfterPostProcess, 900 );
	}

	protected override void OnDisabled()
	{
		if ( commandList is not null && Camera.IsValid() )
			Camera.RemoveCommandList( commandList );

		commandList = null;
	}

	protected override void OnUpdate()
	{
		Target ??= Scene.GetAllComponents<Car>().FirstOrDefault();

		RecordCommandList();
	}

	/// <summary>
	/// Resolves the GameObject standing in for a wheel. Prefers the runtime wheel root that
	/// <see cref="Car"/> builds from the axle's Model refs (it carries both rim and tire, so it is
	/// the full silhouette the blur disc should cover), but falls back to a same-named child on the
	/// car - the child hierarchy (WheelFL/FR/RL/RR) survives copies between scenes.
	/// </summary>
	GameObject ResolveWheel( WheelState wheel, string childName )
	{
		var runtime = wheel?.WheelObject;
		if ( runtime.IsValid() )
			return runtime;

		return Target.GameObject.Children.FirstOrDefault( c => c.IsValid() && c.Name == childName );
	}

	/// <summary>
	/// Projects one wheel to a screen disc and works out its spin amount. Returns (centreUv.x, centreUv.y,
	/// radiusAsFractionOfHeight, spin01), or <see cref="Vector4.Zero"/> when the wheel is behind the
	/// camera, too small on screen, or not spinning enough to bother blurring. Output is normalised so the
	/// shader can rebuild pixel coords at whatever resolution it actually renders at.
	/// </summary>
	Vector4 ProjectWheel( GameObject model, float radius, WheelState state )
	{
		if ( model is null || !model.IsValid() )
			return Vector4.Zero;

		var spin = DebugSpin > 0f
			? DebugSpin
			: MathX.Clamp( ( MathF.Abs( state?.ForwardSpeed ?? 0f ) - MinSpinSpeed )
				/ MathF.Max( 1f, FullSpinSpeed - MinSpinSpeed ), 0f, 1f );

		if ( spin <= 0.001f )
			return Vector4.Zero;

		var screen = Camera.ScreenRect;
		if ( screen.Height < 1f )
			return Vector4.Zero;

		var bounds = BBox.FromPositionAndSize( model.WorldPosition, radius * 2f );
		var rect = Camera.BBoxToScreenPixels( bounds, out var behind );
		if ( behind )
			return Vector4.Zero;

		var radiusPx = MathF.Min( rect.Width, rect.Height ) * 0.5f * ScreenRadiusPad;
		if ( radiusPx < 2f )
			return Vector4.Zero;

		var centerUv = new Vector2( rect.Center.x / screen.Width, rect.Center.y / screen.Height );
		var radiusFrac = radiusPx / screen.Height;

		return new Vector4( centerUv.x, centerUv.y, radiusFrac, spin );
	}

	void RecordCommandList()
	{
		if ( commandList is null || !material.IsValid() )
			return;

		commandList.Reset();

		if ( Target is null )
			return;

		var w0 = ProjectWheel( ResolveWheel( Target.FrontAxle.Left, "WheelFL" ), Target.FrontAxle.WheelRadius, Target.FrontAxle.Left );
		var w1 = ProjectWheel( ResolveWheel( Target.FrontAxle.Right, "WheelFR" ), Target.FrontAxle.WheelRadius, Target.FrontAxle.Right );
		var w2 = ProjectWheel( ResolveWheel( Target.RearAxle.Left, "WheelRL" ), Target.RearAxle.WheelRadius, Target.RearAxle.Left );
		var w3 = ProjectWheel( ResolveWheel( Target.RearAxle.Right, "WheelRR" ), Target.RearAxle.WheelRadius, Target.RearAxle.Right );

		// Nothing on screen is spinning fast enough - leave the list empty and skip the grab+blit.
		if ( w0 == Vector4.Zero && w1 == Vector4.Zero && w2 == Vector4.Zero && w3 == Vector4.Zero )
			return;

		commandList.Attributes.GrabFrameTexture( "ColorBuffer" );

		attributes.Set( "Wheel0", w0 );
		attributes.Set( "Wheel1", w1 );
		attributes.Set( "Wheel2", w2 );
		attributes.Set( "Wheel3", w3 );
		attributes.Set( "WheelBlurScale", BlurScale );

		commandList.Blit( material, attributes );
	}
}
