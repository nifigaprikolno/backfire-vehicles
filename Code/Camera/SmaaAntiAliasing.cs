using Sandbox;
using Sandbox.Rendering;

/// <summary>
/// Spatial morphological anti-aliasing (SMAA 1x style) as a three-pass post-process. Put it on a camera
/// GameObject; it needs nothing else in the scene.
///
/// Why not the alternatives, measured rather than assumed:
/// - MSAA x2 costs about 40 fps here. This is a clustered FORWARD renderer, so MSAA multiplies SHADING per
///   sample, and the scene averages 30 lights per screen tile (47 worst case) - every extra sample walks
///   that list again. This pass costs the same three fullscreen passes no matter how many lights are lit.
/// - FSR3 (<c>r_upscaling 3</c>, quality preset Native) does give temporal AA at no render-scale cost, but
///   it trails and it smears noisy detail like hair. Nothing here is temporal: no history buffer, no
///   reprojection, no motion vectors, so it cannot trail and cannot smear anything across frames.
///
/// See shaders/smaa.shader for exactly which parts of SMAA are implemented - diagonals and sharp corners
/// are deliberately not, because those live in lookup tables that fail silently if reproduced wrong.
/// </summary>
[Title( "SMAA Anti-Aliasing" )]
[Category( "Post Processing" )]
[Icon( "blur_on" )]
public sealed class SmaaAntiAliasing : Component, Component.ExecuteInEditor
{
	[RequireComponent] public CameraComponent Camera { get; set; }

	/// <summary>Luma step between neighbouring pixels that counts as an edge. Lower catches more edges and more texture noise with them; higher misses shallow gradients.</summary>
	[Property, Range( 0.02f, 0.25f )] public float Threshold { get; set; } = 0.08f;

	/// <summary>
	/// How much an edge is allowed to be quieter than the strongest contrast near it before it is rejected.
	/// This is the dial that keeps busy TEXTURE from being treated as geometry: inside noise every
	/// neighbour is high-contrast, so no single step stands out. Raise it if fine detail is being softened.
	/// </summary>
	[Property, Range( 1f, 4f )] public float LocalContrast { get; set; } = 2f;

	/// <summary>How far along an edge the span search walks, in pixels. Longer spans reconstruct shallow near-horizontal lines better; the cost is paid on edge pixels only.</summary>
	[Property, Range( 4, 32 )] public int SearchSteps { get; set; } = 12;

	/// <summary>Diagnostics: 0 = normal, 1 = edge mask, 2 = blend weights, 3 = how much each pixel is being moved (x8). Use 1 first - it should trace silhouettes, not fill in noisy surfaces.</summary>
	[Property, Group( "Debug" ), Range( 0, 3 )] public int DebugView { get; set; } = 0;

	Material material;
	CommandList edgeList;
	CommandList weightList;
	CommandList blendList;
	readonly RenderAttributes edgeAttributes = new();
	readonly RenderAttributes weightAttributes = new();
	readonly RenderAttributes blendAttributes = new();
	Texture edges;
	Texture weights;

	// Per-instance target names. Two cameras sharing a name alias the same GPU texture, which on this
	// project's other post-process (LightTrails) showed up as one camera's data bleeding into another's.
	// The component Guid is stable across hotloads; a static counter is not.
	string TargetName( string slot ) => $"smaa_{slot}_{Id}";

	protected override void OnEnabled()
	{
		material = Material.FromShader( "shaders/smaa.shader" );

		edgeList = new CommandList( "SMAA Edges" );
		weightList = new CommandList( "SMAA Weights" );
		blendList = new CommandList( "SMAA Blend" );

		// Ordered after the light-trail composite (850/851) so the AA runs on the finished frame rather
		// than on something that still has passes to come.
		Camera.AddCommandList( edgeList, Stage.AfterPostProcess, 900 );
		Camera.AddCommandList( weightList, Stage.AfterPostProcess, 901 );
		Camera.AddCommandList( blendList, Stage.AfterPostProcess, 902 );
	}

	protected override void OnDisabled()
	{
		if ( Camera.IsValid() )
		{
			if ( edgeList is not null ) Camera.RemoveCommandList( edgeList );
			if ( weightList is not null ) Camera.RemoveCommandList( weightList );
			if ( blendList is not null ) Camera.RemoveCommandList( blendList );
		}

		edgeList = null;
		weightList = null;
		blendList = null;
		edges?.Dispose(); edges = null;
		weights?.Dispose(); weights = null;
	}

	void EnsureTargets()
	{
		var size = Screen.Size;
		if ( size.x < 16 || size.y < 16 )
			size = new Vector2( 1280, 720 );

		if ( edges is not null && edges.Size == size )
			return;

		edges?.Dispose();
		weights?.Dispose();

		// 8-bit is enough for both: edges are a 0/1 mask and weights are coverage fractions in 0..1.
		edges = Texture.CreateRenderTarget( TargetName( "edges" ), ImageFormat.RGBA8888, size );
		weights = Texture.CreateRenderTarget( TargetName( "weights" ), ImageFormat.RGBA8888, size );
	}

	protected override void OnUpdate()
	{
		if ( edgeList is null || weightList is null || blendList is null || !material.IsValid() )
			return;

		edgeList.Reset();
		weightList.Reset();
		blendList.Reset();

		EnsureTargets();

		// pass 0: colour -> edges
		edgeList.Attributes.GrabFrameTexture( "ColorBuffer" );
		edgeAttributes.Set( "Pass", 0 );
		edgeAttributes.Set( "Threshold", Threshold );
		edgeAttributes.Set( "LocalContrast", LocalContrast );
		edgeList.SetRenderTarget( RenderTarget.From( edges ) );
		edgeList.Blit( material, edgeAttributes );
		// SetRenderTarget is STICKY across command lists on this engine version - without clearing it the
		// next list's blit lands in this offscreen texture instead of where it belongs. That exact bug is
		// what made LightTrails invisible at any strength until it was found.
		edgeList.ClearRenderTarget();

		// pass 1: edges -> weights
		weightAttributes.Set( "Pass", 1 );
		weightAttributes.Set( "EdgesTex", edges );
		weightAttributes.Set( "SearchSteps", SearchSteps );
		weightList.SetRenderTarget( RenderTarget.From( weights ) );
		weightList.Blit( material, weightAttributes );
		weightList.ClearRenderTarget();

		// pass 2: colour + weights -> frame
		blendList.Attributes.GrabFrameTexture( "ColorBuffer" );
		blendAttributes.Set( "Pass", 2 );
		blendAttributes.Set( "EdgesTex", edges );
		blendAttributes.Set( "WeightsTex", weights );
		blendAttributes.Set( "DebugView", DebugView );
		blendList.Blit( material, blendAttributes );
	}
}
