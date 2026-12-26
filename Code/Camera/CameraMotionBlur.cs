using Sandbox;
using Sandbox.Rendering;

/// <summary>
/// Camera motion blur with an intensity that actually works, replacing the engine's
/// <see cref="Sandbox.MotionBlur"/>. Put it on a camera GameObject.
///
/// The engine component has one property, Scale, and it is not an intensity: measured in this scene, 0.2
/// and 1.0 give an identical amount of smear and 0 simply turns it off. So it is a toggle whose single
/// setting is far heavier than this game wants.
///
/// Velocity here comes from the engine's Motion class, which reprojects each pixel's world position
/// through the previous frame's view-projection - camera motion only, as Motion.hlsl states outright. For
/// a racer that suits: the dominant motion on screen is the static world flowing past, and reprojection
/// handles that exactly. What it cannot know is that the player's car travels WITH the camera, so
/// <see cref="NearFade"/> exists to keep the near field clear - that is the smeared car visible in the
/// engine version's output.
/// </summary>
[Title( "Camera Motion Blur" )]
[Category( "Post Processing" )]
[Icon( "motion_blur" )]
public sealed class CameraMotionBlur : Component
{
	[RequireComponent] public CameraComponent Camera { get; set; }

	/// <summary>Blur strength - the multiplier on how far a pixel travelled since last frame. This is the dial the engine's Scale never was.</summary>
	[Property, Range( 0f, 2f )] public float Strength { get; set; } = 0.5f;

	/// <summary>Hard ceiling on smear length, in pixels. Stops a fast pan or a spin from dragging the whole frame into paste.</summary>
	[Property, Range( 4f, 96f )] public float MaxBlur { get; set; } = 24f;

	/// <summary>Taps along the smear. More is smoother and costs linearly; 8 is enough at this blur length.</summary>
	[Property, Range( 2, 32 )] public int Samples { get; set; } = 8;

	/// <summary>
	/// Depth (world units) under which blur is faded out. The player's own car sits in this range and
	/// barely moves relative to the camera, but reprojection cannot tell - without this it smears, which
	/// is precisely what looks wrong about the engine's version.
	/// </summary>
	[Property, Range( 50f, 2000f )] public float NearFade { get; set; } = 400f;

	/// <summary>Diagnostics: 1 shows the velocity magnitude instead of the frame.</summary>
	[Property, Group( "Debug" ), Range( 0, 1 )] public int DebugView { get; set; } = 0;

	Material material;
	CommandList list;
	readonly RenderAttributes attributes = new();

	protected override void OnEnabled()
	{
		material = Material.FromShader( "shaders/camera_motion_blur.shader" );

		list = new CommandList( "Camera Motion Blur" );
		// After AO (700) and the light trails (850), before SMAA (900): blur belongs to the image, and
		// anti-aliasing should run on what finally ends up on screen.
		Camera.AddCommandList( list, Stage.AfterPostProcess, 870 );
	}

	protected override void OnDisabled()
	{
		if ( Camera.IsValid() && list is not null )
			Camera.RemoveCommandList( list );

		list = null;
	}

	protected override void OnUpdate()
	{
		if ( list is null || !material.IsValid() )
			return;

		list.Reset();

		if ( Strength <= 0.001f )
			return;

		list.Attributes.GrabFrameTexture( "ColorBuffer" );
		attributes.Set( "Strength", Strength );
		attributes.Set( "MaxBlur", MaxBlur );
		attributes.Set( "Samples", Samples );
		attributes.Set( "NearFade", NearFade );
		attributes.Set( "DebugView", DebugView );
		list.Blit( material, attributes );
	}
}
