using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Low neon turn barrier in the style of NFS Heat:
/// A low glowing ribbon/strip standing across road junctions to clearly indicate
/// the track route and block off incorrect streets.
///
/// GHOST / NO COLLISION:
/// This component deliberately carries NO collider components. Cars pass right through
/// without impact or physics snagging, preserving high-speed arcade flow even if clipped.
/// </summary>
[Title( "Race Turn Barrier" )]
[Category( "Racing" )]
[Icon( "fence" )]
public sealed class RaceTurnBarrier : Component
{
	/// <summary>Total width of the barrier across the road (units). 400..600 spans a typical Bayview street.</summary>
	[Property, Group( "Dimensions" )] public float Width { get; set; } = 480f;

	/// <summary>Height of the neon strip (units). 20 is ~50 cm, sitting low near bumper level.</summary>
	[Property, Group( "Dimensions" )] public float Height { get; set; } = 20f;

	/// <summary>Height of the bottom edge above the road surface (units). 12 is ~30 cm, floating cleanly above tarmac.</summary>
	[Property, Group( "Dimensions" )] public float GroundOffset { get; set; } = 12f;

	/// <summary>Primary neon color - Halogen Ice Cyan (laser rails & ambient body).</summary>
	[Property, Group( "Style" )] public Color NeonColorPrimary { get; set; } = new( 0.12f, 0.85f, 1.0f, 1f );

	/// <summary>Secondary neon color - Halogen Electric Amber (directional turn chevrons).</summary>
	[Property, Group( "Style" )] public Color NeonColorSecondary { get; set; } = new( 1.0f, 0.72f, 0.16f, 1f );

	/// <summary>HDR glow brightness multiplier (powers Bloom post-processing).</summary>
	[Property, Group( "Style" ), Range( 1f, 10f )] public float Brightness { get; set; } = 3.5f;

	/// <summary>Speed of the chromatic neon wave and flowing chevrons.</summary>
	[Property, Group( "Style" )] public float FlowSpeed { get; set; } = 2.5f;

	/// <summary>Angle/direction for chevrons on barrier (+1 = right turn, -1 = left turn, 0 = hazard block).</summary>
	[Property, Group( "Style" ), Range( -1f, 1f )] public float ChevronDirection { get; set; } = 0f;

	/// <summary>Whether this barrier is only visible while an organized race is running.</summary>
	[Property, Group( "Behavior" )] public bool RaceOnly { get; set; } = true;

	/// <summary>Distance (units) within which the barrier is fully visible and rendered.</summary>
	[Property, Group( "Behavior" )] public float VisibleDistance { get; set; } = 7000f;

	// Runtime visual hierarchy (NotSaved | Hidden)
	GameObject visualRoot;
	ModelRenderer ribbonRenderer;
	ModelRenderer groundGlowRenderer;
	Model ribbonModel;
	Model groundGlowModel;

	const string BarrierMaterial = "materials/heat_neon_barrier.vmat";

	protected override void OnEnabled()
	{
		EnsureVisuals();
	}

	protected override void OnDisabled()
	{
		DestroyVisuals();
	}

	void DestroyVisuals()
	{
		if ( visualRoot.IsValid() )
			visualRoot.Destroy();

		visualRoot = null;
		ribbonRenderer = null;
		groundGlowRenderer = null;
		ribbonModel = null;
		groundGlowModel = null;
	}

	Model BuildRibbonModel( Material mat )
	{
		var mesh = new Mesh( mat );
		var halfW = Width * 0.5f;
		var h = Height;

		// Pure vertical flat quad facing forward (+X), spanning road width along Y (-halfW .. +halfW)
		var v0 = new Vertex { Position = new Vector3( 0f, -halfW, 0f ), Normal = Vector3.Forward, TexCoord0 = new Vector2( 0f, 0f ), Color = Color.White };
		var v1 = new Vertex { Position = new Vector3( 0f, halfW, 0f ), Normal = Vector3.Forward, TexCoord0 = new Vector2( 1f, 0f ), Color = Color.White };
		var v2 = new Vertex { Position = new Vector3( 0f, halfW, h ), Normal = Vector3.Forward, TexCoord0 = new Vector2( 1f, 1f ), Color = Color.White };
		var v3 = new Vertex { Position = new Vector3( 0f, -halfW, h ), Normal = Vector3.Forward, TexCoord0 = new Vector2( 0f, 1f ), Color = Color.White };

		mesh.CreateVertexBuffer( 4, new[] { v0, v1, v2, v3 } );
		// Double-sided index ordering so it renders seamlessly from both front and rear
		mesh.CreateIndexBuffer( 12, new[] { 0, 1, 2, 0, 2, 3, 2, 1, 0, 3, 2, 0 } );
		mesh.Bounds = BBox.FromPositionAndSize( new Vector3( 0f, 0f, h * 0.5f ), new Vector3( 10f, Width, h + 4f ) );

		return Model.Builder.AddMesh( mesh ).Create();
	}

	Model BuildGroundGlowModel( Material mat )
	{
		var mesh = new Mesh( mat );
		var halfW = Width * 0.52f;
		var depth = 35f;

		// Horizontal quad resting just above the asphalt to cast ambient neon glow on road surface
		var v0 = new Vertex { Position = new Vector3( -depth, -halfW, 1.2f ), Normal = Vector3.Up, TexCoord0 = new Vector2( 0f, 0f ), Color = Color.White };
		var v1 = new Vertex { Position = new Vector3( -depth, halfW, 1.2f ), Normal = Vector3.Up, TexCoord0 = new Vector2( 1f, 0f ), Color = Color.White };
		var v2 = new Vertex { Position = new Vector3( depth, halfW, 1.2f ), Normal = Vector3.Up, TexCoord0 = new Vector2( 1f, 1f ), Color = Color.White };
		var v3 = new Vertex { Position = new Vector3( depth, -halfW, 1.2f ), Normal = Vector3.Up, TexCoord0 = new Vector2( 0f, 1f ), Color = Color.White };

		mesh.CreateVertexBuffer( 4, new[] { v0, v1, v2, v3 } );
		mesh.CreateIndexBuffer( 12, new[] { 0, 1, 2, 0, 2, 3, 2, 1, 0, 3, 2, 0 } );
		mesh.Bounds = BBox.FromPositionAndSize( Vector3.Zero, new Vector3( depth * 2f, Width, 6f ) );

		return Model.Builder.AddMesh( mesh ).Create();
	}

	void EnsureVisuals()
	{
		if ( visualRoot.IsValid() )
			return;

		var root = Scene.CreateObject();
		root.Name = "heat_neon_barrier";
		root.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		root.SetParent( GameObject, false );
		root.WorldPosition = WorldPosition;
		root.WorldRotation = WorldRotation;

		var mat = Material.Load( BarrierMaterial );
		if ( mat is null || mat.IsError )
			mat = Material.Load( "materials/dev/primary_white.vmat" );

		// 1. Main vertical flat neon sprite ribbon (floating above ground)
		ribbonModel = BuildRibbonModel( mat );
		var ribbonObj = Scene.CreateObject();
		ribbonObj.Name = "ribbon_sprite";
		ribbonObj.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		ribbonObj.SetParent( root, false );
		ribbonObj.LocalPosition = new Vector3( 0f, 0f, GroundOffset );

		ribbonRenderer = ribbonObj.Components.Create<ModelRenderer>();
		ribbonRenderer.Model = ribbonModel;

		// 2. Ground reflection glow pool (soft neon light spill on tarmac)
		groundGlowModel = BuildGroundGlowModel( mat );
		var glowObj = Scene.CreateObject();
		glowObj.Name = "ground_glow";
		glowObj.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		glowObj.SetParent( root, false );
		glowObj.LocalPosition = Vector3.Zero;

		groundGlowRenderer = glowObj.Components.Create<ModelRenderer>();
		groundGlowRenderer.Model = groundGlowModel;

		visualRoot = root;
	}

	protected override void OnUpdate()
	{
		EnsureVisuals();

		if ( !visualRoot.IsValid() )
			return;

		visualRoot.WorldPosition = WorldPosition;
		visualRoot.WorldRotation = WorldRotation;

		// Check race-only condition
		if ( RaceOnly )
		{
			var rm = RaceManager.Instance;
			var raceActive = rm is not null && rm.Phase is RaceManager.RacePhase.Starting or RaceManager.RacePhase.Countdown or RaceManager.RacePhase.Racing;
			if ( !raceActive )
			{
				SetVisible( false );
				return;
			}
		}

		// Proximity cull against player / camera
		var cam = Scene.Camera;
		if ( cam.IsValid() && WorldPosition.Distance( cam.WorldPosition ) > VisibleDistance )
		{
			SetVisible( false );
			return;
		}

		SetVisible( true );

		// Dynamic shader parameter updates for vibrant NFS Heat glow & chromatic wave
		if ( ribbonRenderer.IsValid() && ribbonRenderer.SceneObject is not null )
		{
			var attrs = ribbonRenderer.SceneObject.Attributes;
			attrs.Set( "NeonColorPrimary", NeonColorPrimary );
			attrs.Set( "NeonColorSecondary", NeonColorSecondary );
			attrs.Set( "Brightness", Brightness );
			attrs.Set( "FlowSpeed", FlowSpeed );
			attrs.Set( "ChevronDirection", ChevronDirection );
		}

		if ( groundGlowRenderer.IsValid() && groundGlowRenderer.SceneObject is not null )
		{
			var attrs = groundGlowRenderer.SceneObject.Attributes;
			attrs.Set( "NeonColorPrimary", NeonColorPrimary * 0.45f );
			attrs.Set( "NeonColorSecondary", NeonColorSecondary * 0.45f );
			attrs.Set( "Brightness", Brightness * 0.4f );
			attrs.Set( "FlowSpeed", FlowSpeed );
			attrs.Set( "ChevronDirection", ChevronDirection );
		}
	}

	void SetVisible( bool visible )
	{
		if ( ribbonRenderer.IsValid() ) ribbonRenderer.Enabled = visible;
		if ( groundGlowRenderer.IsValid() ) groundGlowRenderer.Enabled = visible;
	}

	protected override void DrawGizmos()
	{
		Gizmo.Draw.Color = NeonColorPrimary;

		var halfW = Width * 0.5f;
		var p0 = Vector3.Right * -halfW + Vector3.Up * GroundOffset;
		var p1 = Vector3.Right * halfW + Vector3.Up * GroundOffset;
		var p2 = p1 + Vector3.Up * Height;
		var p3 = p0 + Vector3.Up * Height;

		// Quad face
		Gizmo.Draw.Line( p0, p1 );
		Gizmo.Draw.Line( p1, p2 );
		Gizmo.Draw.Line( p2, p3 );
		Gizmo.Draw.Line( p3, p0 );

		// Direction arrow showing which side faces oncoming racers
		Gizmo.Draw.Color = NeonColorSecondary;
		Gizmo.Draw.Arrow( Vector3.Up * ( GroundOffset + Height * 0.5f ), Vector3.Up * ( GroundOffset + Height * 0.5f ) + Vector3.Forward * 120f );
	}
}
