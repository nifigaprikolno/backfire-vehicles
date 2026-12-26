//=========================================================================================================
// Car Glass Shader:
// Two-sided automotive glass, premultiplied to separate reflected light from transmission, with rain drops that refract
// what is behind them, runners and their trails (car_water.hlsl). Materials: window_glass, glass_shattered.
//=========================================================================================================
// HEADER: Description = "Car Glass (premultiplied two-sided + refracting rain drops + runners + wipers)";
// HEADER: // Keep 11: raising it in a running editor made every material on this shader fail to load ("special dependency
// HEADER: // mismatch" on the shader, recompile suppressed) until the editor restarts. The code is v12.
// HEADER: Version = 11;

#include "sbox/pass.slangh"

Mode( VrForward );
Mode( ToolsShadingComplexity, "tools_shading_complexity.shader" );
#include "sbox/features.slangh"
Feature( F_TRANSLUCENT, 0..1, "Rendering" );

#include "sbox/shared.slangh"

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"

	// The car's own space: the drops are laid out in it, in inches (car_water.hlsl), and the object axes in world space
	// turn their tilt back into the world.
	float3 vPositionOs : TEXCOORD14;
	float3 vNormalOs : TEXCOORD15;
	float3 vObjectXWs : TEXCOORD8;
	float3 vObjectYWs : TEXCOORD9;
	float3 vObjectZWs : TEXCOORD10;
};

#if ( PROGRAM == VFX_PROGRAM_VS )
#include "sbox/vertex.slangh"

[shader( "vertex" )] PS_INPUT MainVs( VS_INPUT i )
{
	PS_INPUT o = ProcessVertex( i );

	o.vPositionOs = i.vPositionOs.xyz;
	float4 vTangentUOs_flTangentVSign;
	VS_DecodeObjectSpaceNormalAndTangent( i, o.vNormalOs, vTangentUOs_flTangentVSign );

	float3x4 matObjectToWorld = GetTransformMatrix( i.nInstanceTransformID, i.nBoneIndex.x );
	o.vObjectXWs = mul( matObjectToWorld, float4( 1.0, 0.0, 0.0, 0.0 ) );
	o.vObjectYWs = mul( matObjectToWorld, float4( 0.0, 1.0, 0.0, 0.0 ) );
	o.vObjectZWs = mul( matObjectToWorld, float4( 0.0, 0.0, 1.0, 0.0 ) );

	return FinalizeVertex( o );
}

#endif // VS

#if ( PROGRAM == VFX_PROGRAM_PS )
// PREMULTIPLIED ALPHA, as core glass.shader's layered mode. With the stock straight alpha (SRC_ALPHA, INV_SRC_ALPHA)
// Shade's output - diffuse AND specular - is multiplied by the opacity, and clean car glass is nearly clear: the sky and
// the street it should mirror barely registered. Reflection is not multiplied by alpha here; the glass's own
// (dim, tinted) diffuse is scaled by its opacity in the shader, and alpha only says how
// much of what is behind it gets through.
#define BLEND_MODE_ALREADY_SET 1
RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, INV_SRC_ALPHA );
RenderState( BlendOp, ADD );
RenderState( SrcBlendAlpha, ONE );
RenderState( DstBlendAlpha, INV_SRC_ALPHA );
RenderState( BlendOpAlpha, ADD );

// The log shows ~40 E41201 "argument might not be dynamic uniform" per combo, and one E41012: they are the engine's
// own lighting (cubemaps, decals, ambient light pass per-pixel cluster indices through UniformIndex()), every lit shader
// gets them (stage_water3 too), and #pragma warning( disable ) does not reach them - tried, ignored. Noise; but their
// COUNT is worth watching: it rises with the branches in front of Shade, and so does the compile time (see MainPs).
#define S_TRANSLUCENT 1
#include "sbox/pixel.slangh"
DynamicCombo( D_GLASS_WATER, 0..1, Sys( ALL ) );
DynamicCombo( D_GLASS_CRACKS, 0..1, Sys( ALL ) );
#include "wet_common.hlsl"
#include "car_water.hlsl"
// car_water v9: strict SPIR-V smoothstep edge0 < edge1, no bWantsFBCopyTexture, canonical CullMode, no Depth mode (include hash trigger)
// cabin side: the probe's reflection is dimmed by g_flCabinReflection (the probe never holds the cabin)

// Single-sided per shell by default via sbox/pixel_states.slangh (S_RENDER_BACKFACES -> CullMode NONE vs BACK):
// Two-shell car glass has opposing inner + outer shells, so backface culling halves cockpit overdraw; single-shell
// materials (glass_shattered.vmat) opt into F_RENDER_BACKFACES 1.

// The frame copied by CarGlassBehind.cs (only captured when wet/splash/condensation is active; zero FB copy in dry weather).
Texture2D g_tCarGlassBehind < Attribute( "CarGlassBehindTexture" ); SrgbRead( false ); >;
float g_flCarGlassBehindOn < Attribute( "CarGlassBehindOn" ); Default( 0.0 ); >;

// Compute-baked windscreen rain map from CarWindscreenRainMap.cs (pane-space CarWaterDrops at ~30 Hz).
Texture2D g_tRainMap < Attribute( "RainMap" ); SrgbRead( false ); >;
float g_flRainMapReady < Attribute( "RainMapReady" ); Default( 0.0 ); >;
float g_flRainMapWet < Attribute( "RainMapWet" ); Default( 1.0 ); >;

/// What is behind the glass at viewport uv `uv` (0..1) from CarGlassBehind.
float3 GlassBehind( float2 uv )
{
	return g_tCarGlassBehind.SampleLevel( g_sBilinearClamp, uv, 0 ).rgb;
}

float3 g_vGlassTint < UiType( Color ); Default3( 0.10, 0.12, 0.14 ); UiGroup( "Glass,10/10" ); >;
float g_flGlassOpacity < Default( 0.35 ); Range( 0.0, 1.0 ); UiGroup( "Glass,10/20" ); >;
float g_flGlassRoughness < Default( 0.02 ); Range( 0.0, 1.0 ); UiGroup( "Glass,10/30" ); >;
/// This material is on the OUTER shells - the side the rain lands on (window_glass_outer.vmat). The model's glass
/// is two shells, outer and inner, each with its own material: the outer one takes the drops and the wet film, seen
/// from outside; the inner one shows the same drops through the glass, seen from the cabin.
bool g_bOuterSurface < UiType( CheckBox ); Default( 0 ); UiGroup( "Glass,10/40" ); >;
/// Cabin-side suppression of the outside probe, which contains no cabin geometry.
float g_flCabinReflection < Default( 0.85 ); Range( 0.0, 1.0 ); UiGroup( "Glass,10/45" ); >;

/// Thickness of the glass, units: how far beyond the inner shell the outer surface (and its drops) lies when seen
/// from the cabin. Typical automotive glass: ~0.15 units between inner and outer shells.
float g_flGlassThickness < Default( 0.15 ); Range( 0.0, 1.0 ); UiGroup( "Glass,10/50" ); >;

/// Size of a big drop's cell, inches: the drop itself is a quarter to two thirds of it across, and a finer spray at
/// under half the size fills between them. Was beads per UV unit - see car_water.hlsl for why that could not work.
float g_flDropSize < Default( 0.5 ); Range( 0.2, 3.0 ); UiGroup( "Wet,40/10" ); >;
/// Share of cells holding a drop on soaked glass.
float g_flDropCover < Default( 0.6 ); Range( 0.0, 1.0 ); UiGroup( "Wet,40/20" ); >;
/// How far a drop bends what is seen through it. 1 = as a real bead: the image across it is turned over.
float g_flDropRefraction < Default( 1.0 ); Range( 0.0, 2.0 ); UiGroup( "Wet,40/30" ); >;
/// How dark a drop's rim goes. Light inside a bead leaves it at the steep edge, so the edge shows the dark of the
/// road and the cabin - the outline that makes rain on glass readable at all.
float g_flDropRim < Default( 0.65 ); Range( 0.0, 1.0 ); UiGroup( "Wet,40/40" ); >;

float g_flWindscreenCondensation < Attribute( "WindscreenCondensation" ); Default( 0.0 ); >;
float g_flWindscreenBlurReady < Attribute( "WindscreenBlurReady" ); Default( 0.0 ); >;
Texture2D g_tWindscreenBlurTexture < Attribute( "WindscreenBlurTexture" ); SrgbRead( false ); >;
// CarWipers / windscreen hazard mud splatter: x = dirt amount 0..1, y = deterministic splatter seed.
float4 g_vWindscreenDirt < Attribute( "WindscreenDirt" ); Default4( 0, 0, 0, 0 ); >;

// CarWipers object-space contract; safe invalid-pane defaults for all other glass.
float4 g_vWindscreenC < Attribute( "WindscreenC" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vWindscreenU < Attribute( "WindscreenU" ); Default4( 0, 1, 0, 24.8 ); >;
float4 g_vWindscreenV < Attribute( "WindscreenV" ); Default4( 0, 0, 1, 12.5 ); >;
float4 g_vWindscreenN < Attribute( "WindscreenN" ); Default4( 1, 0, 0, 0 ); >;
float4 g_vWiperState < Attribute( "WiperState" ); Default4( 0, 1, 0.5, 120 ); >;
float4 g_vWiperSplash < Attribute( "WiperSplash" ); Default4( 0, 0, 120, 0 ); >;
float4 g_vWiperVisual < Attribute( "WiperVisual" ); Default4( 0, 0, 0, 0 ); >;
float3 g_vWiperDriverPivot < Attribute( "WiperDriverPivot" ); Default3( 0, 0, 0 ); >;
float3 g_vWiperPassengerPivot < Attribute( "WiperPassengerPivot" ); Default3( 0, 0, 0 ); >;
float4 g_vWiperDriverContact < Attribute( "WiperDriverContact" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vWiperPassengerContact < Attribute( "WiperPassengerContact" ); Default4( 0, 0, 0, 0 ); >;

/// Peak attenuation of transmission at a fracture, before view-angle weighting.
float g_flCrackOpacity < Default( 0.52 ); Range( 0.0, 1.0 ); UiGroup( "Cracks,60/10" ); >;
/// Fractured edges scatter scene light, without emission or a brightness floor.
float g_flCrackRoughness < Default( 0.46 ); Range( 0.0, 1.0 ); UiGroup( "Cracks,60/20" ); >;

/// Panes broken out of the car (CarDamage): rest-pose object-space boxes, centre (w = 1 when used) and the pane's two
/// axes over its half sizes (matches GlassCrack and WindscreenC/U/V/N). The glass inside them is not drawn.
float4 g_vBrokenPane0C < Attribute( "BrokenPane0C" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane0U < Attribute( "BrokenPane0U" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane0V < Attribute( "BrokenPane0V" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane1C < Attribute( "BrokenPane1C" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane1U < Attribute( "BrokenPane1U" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane1V < Attribute( "BrokenPane1V" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane2C < Attribute( "BrokenPane2C" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane2U < Attribute( "BrokenPane2U" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane2V < Attribute( "BrokenPane2V" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane3C < Attribute( "BrokenPane3C" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane3U < Attribute( "BrokenPane3U" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane3V < Attribute( "BrokenPane3V" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane4C < Attribute( "BrokenPane4C" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane4U < Attribute( "BrokenPane4U" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane4V < Attribute( "BrokenPane4V" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane5C < Attribute( "BrokenPane5C" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane5U < Attribute( "BrokenPane5U" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vBrokenPane5V < Attribute( "BrokenPane5V" ); Default4( 0, 0, 0, 0 ); >;

/// Is this glass inside a broken pane's box AND part of that pane? 0 = no, 1 = yes: cut it out, 2 = yes, but it is one
/// of the teeth the break leaves in the frame. The box alone is not enough: it reaches 8 units either side of the pane
/// to take its curve, and at the pillars that slab cut into the neighbouring glass too - a broken windscreen took the
/// front corner of both door windows with it. A pixel belongs to the pane only if its face lies within ~50 degrees of
/// the pane's own (either side: the glass is two shells with opposite normals).
///
/// The teeth: glass breaks out of a frame, not off it - the rubber gasket holds a subtle rim of shattered laminated
/// glass shards (~0.4..1.4 inches inward from the box edge, which sits 2 out from the pane's), hashed in object space
/// along the edge so they stay locked to the glass at any speed and under ModelDeformer bending.
///
/// Only the empty slot returns early (a uniform - the same for every pixel); the rest is selects (see car_water.hlsl
/// on why there are no branches on a pixel's own values in front of the lighting).
float BrokenPane( float3 p, float3 nGeo, float4 c, float4 u, float4 v, float seed )
{
	if ( c.w < 0.5 )
		return 0.0;
	float3 d = p - c.xyz;
	float3 crossUv = cross( u.xyz, v.xyz );
	float3 n = crossUv / max( length( crossUv ), 1e-4 );
	float du = dot( d, u.xyz );
	float dv = dot( d, v.xyz );
	bool inside = abs( du ) <= 1.0 && abs( dv ) <= 1.0 && abs( dot( d, n ) ) < 8.0 && abs( dot( nGeo, n ) ) > 0.65;

	// units in from the box's edge, and the position along that edge
	float hu = 1.0 / max( length( u.xyz ), 1e-4 );
	float hv = 1.0 / max( length( v.xyz ), 1e-4 );
	float eu = ( 1.0 - abs( du ) ) * hu;
	float ev = ( 1.0 - abs( dv ) ) * hv;
	bool sideEdge = eu < ev;
	float edge = sideEdge ? eu : ev;
	float along = sideEdge ? dv * hv : du * hu;
	float side = sideEdge ? ( du > 0.0 ? 1.0 : 2.0 ) : ( dv > 0.0 ? 3.0 : 4.0 );

	const float segment = 1.15;
	float cell = floor( along / segment );
	float2 h = WetHash2( float2( cell, side * 17.0 + seed * 5.3 ) );
	float t = frac( along / segment );
	float peak = lerp( 0.25, 0.75, h.y );
	float tooth = t < peak ? t / peak : ( 1.0 - t ) / ( 1.0 - peak );
	float height = h.x < 0.35 ? 0.0 : lerp( 0.4, 1.4, ( h.x - 0.35 ) / 0.65 );
	// a finer, ragged edge on the shard
	height *= 0.8 + 0.2 * WetHash1( float2( floor( along / 0.35 ), side + seed ) );

	float state = edge < height * tooth ? 2.0 : 1.0;
	return inside ? state : 0.0;
}

/// 0 = glass, 1 = cut out (a broken pane), 2 = a tooth left in a broken pane's frame.
float BrokenPaneState( float3 p, float3 nGeo )
{
	float s0 = BrokenPane( p, nGeo, g_vBrokenPane0C, g_vBrokenPane0U, g_vBrokenPane0V, 0.0 );
	float s1 = BrokenPane( p, nGeo, g_vBrokenPane1C, g_vBrokenPane1U, g_vBrokenPane1V, 1.0 );
	float s2 = BrokenPane( p, nGeo, g_vBrokenPane2C, g_vBrokenPane2U, g_vBrokenPane2V, 2.0 );
	float s3 = BrokenPane( p, nGeo, g_vBrokenPane3C, g_vBrokenPane3U, g_vBrokenPane3V, 3.0 );
	float s4 = BrokenPane( p, nGeo, g_vBrokenPane4C, g_vBrokenPane4U, g_vBrokenPane4V, 4.0 );
	float s5 = BrokenPane( p, nGeo, g_vBrokenPane5C, g_vBrokenPane5U, g_vBrokenPane5V, 5.0 );

	// a tooth of one pane wins over the cut of another (where two boxes overlap at a pillar)
	bool tooth = s0 == 2.0 || s1 == 2.0 || s2 == 2.0 || s3 == 2.0 || s4 == 2.0 || s5 == 2.0;
	bool cut = s0 == 1.0 || s1 == 1.0 || s2 == 1.0 || s3 == 1.0 || s4 == 1.0 || s5 == 1.0;
	return tooth ? 2.0 : ( cut ? 1.0 : 0.0 );
}

//---- Cracks, drawn by the glass itself -----------------------------------------------------------------------
// CarDamage.Glass hands over up to 8 (GlassCrack0..7, and their count): centre (car = model space) and radius;
// outward normal and kind (0 spider web on the laminated windscreen, 1 stone chip, 2 crazing of tempered glass); seed.
// Read against the model's REST-POSE position, so a crack stays on its glass where the body's folds bend it - a decal
// is a box fixed to the car, and the glass slid out of it. Drawn from the front face only, through the glass's
// thickness: a crack is a fracture through the pane - a hair face-on, a bright band at a slant - and drawn once.
//
// Branches only on what is the same for every pixel (the count, the slot, the kind); a pixel's own values go through
// selects (see car_water.hlsl: branches in front of the lighting are what made this shader's compile stall the editor).
float4 g_vGlassCrack0P < Attribute( "GlassCrack0P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack0N < Attribute( "GlassCrack0N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack0S < Attribute( "GlassCrack0S" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack1P < Attribute( "GlassCrack1P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack1N < Attribute( "GlassCrack1N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack1S < Attribute( "GlassCrack1S" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack2P < Attribute( "GlassCrack2P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack2N < Attribute( "GlassCrack2N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack2S < Attribute( "GlassCrack2S" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack3P < Attribute( "GlassCrack3P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack3N < Attribute( "GlassCrack3N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack3S < Attribute( "GlassCrack3S" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack4P < Attribute( "GlassCrack4P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack4N < Attribute( "GlassCrack4N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack4S < Attribute( "GlassCrack4S" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack5P < Attribute( "GlassCrack5P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack5N < Attribute( "GlassCrack5N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack5S < Attribute( "GlassCrack5S" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack6P < Attribute( "GlassCrack6P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack6N < Attribute( "GlassCrack6N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack6S < Attribute( "GlassCrack6S" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack7P < Attribute( "GlassCrack7P" ); Default4( 0, 0, 0, 0 ); >;
float4 g_vGlassCrack7N < Attribute( "GlassCrack7N" ); Default4( 0, 0, 1, 0 ); >;
float4 g_vGlassCrack7S < Attribute( "GlassCrack7S" ); Default4( 0, 0, 0, 0 ); >;

float g_flGlassCrackCount < Attribute( "GlassCrackCount" ); Default( 0.0 ); >;

/// Crack slot k's attributes (the attributes are separate uniforms - this picks one by index, so the cracks run in a loop).
void GlassCrackSlot( int k, out float4 P, out float4 N, out float4 S )
{
	if ( k == 0 ) { P = g_vGlassCrack0P; N = g_vGlassCrack0N; S = g_vGlassCrack0S; }
	else if ( k == 1 ) { P = g_vGlassCrack1P; N = g_vGlassCrack1N; S = g_vGlassCrack1S; }
	else if ( k == 2 ) { P = g_vGlassCrack2P; N = g_vGlassCrack2N; S = g_vGlassCrack2S; }
	else if ( k == 3 ) { P = g_vGlassCrack3P; N = g_vGlassCrack3N; S = g_vGlassCrack3S; }
	else if ( k == 4 ) { P = g_vGlassCrack4P; N = g_vGlassCrack4N; S = g_vGlassCrack4S; }
	else if ( k == 5 ) { P = g_vGlassCrack5P; N = g_vGlassCrack5N; S = g_vGlassCrack5S; }
	else if ( k == 6 ) { P = g_vGlassCrack6P; N = g_vGlassCrack6N; S = g_vGlassCrack6S; }
	else { P = g_vGlassCrack7P; N = g_vGlassCrack7N; S = g_vGlassCrack7S; }
}

/// Distance (units) to the nearest edge of a field of Voronoi cells `cell` across - the cubes tempered glass crazes
/// into, and the crushed middle of a blow. `edgeDir` is the edge's own direction.
float CrackCells( float2 q, float cell, float seed, out float2 edgeDir )
{
	float2 g = q / cell;
	float2 c = floor( g );
	float2 f = g - c;
	float d1 = 1e9;
	float d2 = 1e9;
	float2 p1 = float2( 0.0, 0.0 );
	float2 p2 = float2( 1.0, 0.0 );
	[unroll]
	for ( int y = -1; y <= 1; y++ )
	{
		[unroll]
		for ( int x = -1; x <= 1; x++ )
		{
			float2 n = float2( x, y );
			float2 o = n + 0.15 + 0.7 * WetHash2( c + n + seed );
			float2 r = o - f;
			float d = dot( r, r );
			bool first = d < d1;
			bool second = !first && d < d2;
			d2 = first ? d1 : ( second ? d : d2 );
			p2 = first ? p1 : ( second ? o : p2 );
			d1 = first ? d : d1;
			p1 = first ? o : p1;
		}
	}
	float2 diff = p2 - p1;
	float dSq = dot( diff, diff );
	float2 axis = dSq > 1e-10 ? diff * rsqrt( dSq ) : float2( 1.0, 0.0 );
	edgeDir = float2( -axis.y, axis.x );
	return abs( dot( f - ( p1 + p2 ) * 0.5, axis ) ) * cell;
}

// Resolve fine lines without letting subpixel branches become as strong as the main fractures.
float CrackStroke( float dist, float hair, float px )
{
	float w = max( hair, px * 0.75 );
	return ( 1.0 - smoothstep( w * 0.3, w, dist ) ) * sqrt( hair / w );
}

void CrackLine( float2 p, float2 a, float2 b, float width, float px, float weight,
	inout float best, inout float2 bestDir )
{
	float2 ab = b - a;
	float lenSq = max( dot( ab, ab ), 1e-6 );
	float along = saturate( dot( p - a, ab ) / lenSq );
	float c = CrackStroke( length( p - ( a + ab * along ) ), width * lerp( 1.0, 0.46, along ), px ) * weight;
	bool take = c > best;
	best = max( best, c );
	bestDir = take ? ab * rsqrt( lenSq ) : bestDir;
}

// Seeded, unequal, two-segment trunks. Connections use their actual bend points, not a separate circle.
void CrackTrunk( float j, float R, float seed, out float2 bend, out float2 tip, out float2 h )
{
	j -= 6.0 * floor( j / 6.0 );
	h = WetHash2( float2( j, seed ) );
	float angle = ( j + 0.5 + ( h.x - 0.5 ) * 0.72 ) * 1.04719755;
	float endAngle = angle + ( h.y - 0.5 ) * 0.36;
	float reach = R * lerp( 0.56, 0.99, h.y );
	bend = float2( cos( angle ), sin( angle ) ) * reach * lerp( 0.42, 0.61, h.x );
	tip = float2( cos( endAngle ), sin( endAngle ) ) * reach;
}

void CrackSpider( float2 q, float R, float seed, float px, inout float best, inout float2 dir )
{
	float2 qSafe = dot( q, q ) > 1e-10 ? q : float2( 1.0, 0.0 );
	float sector = floor( atan2( qSafe.y, qSafe.x ) * 0.95492966 );
	float2 a, b, h;
	CrackTrunk( sector - 1.0, R, seed, a, b, h );
	[unroll]
	for ( int k = 0; k < 3; k++ )
	{
		float2 c, d, nextHash;
		CrackTrunk( sector + k, R, seed, c, d, nextHash );
		float2 ba = b - a;
		float baSq = dot( ba, ba );
		float2 axis = baSq > 1e-10 ? ba * rsqrt( baSq ) : float2( 1.0, 0.0 );
		float2 crossAxis = float2( -axis.y, axis.x );
		float2 fork = a + R * ( axis * lerp( 0.11, 0.22, h.y ) + crossAxis * ( h.x < 0.5 ? -0.13 : 0.13 ) );
		CrackLine( q, 0.0, a, lerp( 0.026, 0.042, h.x ), px, 0.95, best, dir );
		CrackLine( q, a, b, 0.018, px, 0.85, best, dir );
		CrackLine( q, a, fork, 0.010, px, 0.48, best, dir );
		CrackLine( q, a * 0.52, c * 0.62, 0.007, px, h.y > 0.36 ? 0.32 : 0.0, best, dir );
		CrackLine( q, lerp( a, b, 0.22 ), lerp( c, d, 0.38 ), 0.006, px, h.x > 0.66 ? 0.25 : 0.0, best, dir );
		a = c;
		b = d;
		h = nextHash;
	}
}

void CrackChip( float2 q, float R, float seed, float px,
	inout float best, inout float2 dir, inout float milk )
{
	float2 h = WetHash2( float2( seed, 53.4 ) );
	float angle = h.x * 6.2831853;
	float2 axis = float2( cos( angle ), sin( angle ) );
	float2 side = float2( -axis.y, axis.x );
	float2 u = float2( dot( q, axis ), dot( q, side ) );
	float2 dent = ( u - R * float2( 0.035, -0.024 ) ) * float2( 1.0, 1.65 );
	float rho = length( dent );
	float arc = smoothstep( -0.06, 0.04, dent.x / R + 0.50 * dent.y / R );
	float rim = CrackStroke( abs( rho - R * 0.13 ), 0.012, px ) * arc * 0.65;
	bool take = rim > best;
	float2 rimVec = side * dent.x - axis * dent.y * 1.65;
	float rimVecSq = dot( rimVec, rimVec );
	dir = take ? ( rimVecSq > 1e-10 ? rimVec * rsqrt( rimVecSq ) : axis ) : dir;
	best = max( best, rim );
	CrackLine( q, axis * ( R * 0.08 ), R * ( axis * lerp( 0.50, 0.68, h.y ) + side * 0.10 ),
		0.015, px, 0.65, best, dir );
	CrackLine( q, -side * ( R * 0.05 ), -R * ( side * 0.26 + axis * 0.15 ), 0.008, px, 0.40, best, dir );
	float pit = 1.0 - smoothstep( R * 0.04, R * 0.14 + px * 0.5, rho );
	milk = max( milk, pit * 0.28 * saturate( R * 0.14 / max( px * 0.5, R * 0.14 ) ) );
}

/// One crack's share of this pixel. `throughOs`: the view's path through the glass (model space), sampled along so a
/// slant shows the fracture as a band. Coverage of the lines, milkiness (crushed or crazed glass), and the fracture
/// face's normal (model space, in the glass's plane) of the strongest line.
void EvalCrack( float4 P, float4 N, float4 S, float3 posOs, float3 nOs, float3 throughOs, float px, float chipDepth,
	inout float cov, inout float milk, inout float3 faceOs )
{
	float3 n = CarSafeNormalize3( N.xyz, float3( 0.0, 0.0, 1.0 ) );
	float3 d = posOs - P.xyz;
	float R = max( P.w, 0.01 );
	float3 t = CarSafeNormalize3( abs( n.z ) < 0.9 ? cross( n, float3( 0.0, 0.0, 1.0 ) ) : cross( n, float3( 1.0, 0.0, 0.0 ) ), float3( 1.0, 0.0, 0.0 ) );
	float3 b = cross( n, t );
	float2 q = float2( dot( d, t ), dot( d, b ) );
	float2 dq = float2( dot( throughOs, t ), dot( throughOs, b ) );
	int kind = ( int )round( N.w );
	float seed = S.x;

	// on this crack's glass: near its plane, facing its way, inside its reach
	float here = ( abs( dot( d, n ) ) <= 6.0 && abs( dot( nOs, n ) ) >= 0.6 && length( q ) <= R + 1.0 ) ? 1.0 : 0.0;

	float best = 0.0;
	float2 bestDir = float2( 1.0, 0.0 );
	float milkHere = 0.0;

	// the kind is the same for every pixel: a real branch, not a pixel's
	[branch]
	if ( kind == 2 )
	{
		// crazed tempered glass: milky all over its pane - the pane's rectangle (S.yz: half width, half height), not a
		// circle, or it spills onto the next window in the same plane - its edge fraying under the rubber
		float2 inRect = 1.0 - smoothstep( S.yz - 0.3, S.yz + 0.3, abs( q ) );
		float rect = inRect.x * inRect.y;
		milkHere = 0.3 * rect;
		[unroll]
		for ( int s = 0; s < 3; s++ )
		{
			float2 dir;
			float dist = CrackCells( q + dq * ( s * 0.5 ), 0.45, seed, dir );
			float c = CrackStroke( dist, 0.012, px ) * rect;
			bool take = c > best;
			best = take ? c : best;
			bestDir = take ? dir : bestDir;
		}
	}
	else if ( kind == 1 )
	{
		// An impact pit near the exposed surface, not a full-thickness miniature spider web.
		// From outside it lies by the near shell; from inside it lies across the pane.
		CrackChip( q + dq * chipDepth, R, seed, px, best, bestDir, milkHere );
	}
	else
	{
		[unroll]
		for ( int s = 0; s < 3; s++ )
		{
			float2 qs = q + dq * ( s * 0.5 );
			CrackSpider( qs, R, seed, px, best, bestDir );
			float2 core = qs / R;
			float crushed = 1.0 - smoothstep( 0.025, 0.095, length( core * float2( 1.0, 1.45 ) ) );
			milkHere = max( milkHere, crushed * 0.48 );
		}
	}

	best *= here;
	milk = max( milk, milkHere * here );
	bool better = best > cov;
	cov = better ? best : cov;
	faceOs = better ? t * -bestDir.y + b * bestDir.x : faceOs;
}

// Stationary inner beads, in pane inches. One jittered cell suffices: even the largest bead and its AA
// support stay inside the cell. Unresolved beads fade into the film instead of sparkling as the car moves.
float2 CondensationBead( float2 pane, float pixelInches, float density, out float coverage, out float rimLight )
{
	const float cellInches = 0.68;
	float2 grid = pane / cellInches;
	float2 cell = floor( grid );
	float2 jitter = WetHash2( cell + 27.41 );
	float2 shape = WetHash2( cell + 81.17 );
	float size = shape.x * shape.x;
	float radius = lerp( 0.09, 0.23, size );
	float2 q = frac( grid ) - 0.5 - ( jitter - 0.5 ) * 0.36;
	q.y /= lerp( 0.82, 1.14, jitter.x );
	q.x += q.y * ( jitter.y - 0.5 ) * 0.19;
	float dist = length( q );
	float rho = dist / radius;
	float footprint = pixelInches / cellInches;
	float aa = clamp( footprint * 0.55, 0.004, 0.04 );
	float resolved = 1.0 - smoothstep( 0.65, 1.6, footprint / radius );
	float appears = smoothstep( shape.y - 0.1, shape.y + 0.1, density );
	coverage = ( 1.0 - smoothstep( radius - aa, radius + aa, dist ) ) * resolved * appears;
	float2 outward = q / max( dist, 1e-4 );
	float rim = smoothstep( 0.48, 0.94, rho );
	float facingUp = dot( outward, float2( -0.32, 0.95 ) );
	rimLight = rim * ( 0.55 * smoothstep( 0.12, 0.98, facingUp ) - 0.40 * smoothstep( -0.2, 0.95, -facingUp ) );
	return outward * CarDropCap( rho, 0.85 );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	// NO BRANCHES ON THIS PIXEL'S OWN VALUES in front of Shade - no discard, no [branch] on a pixel's data, no early
	// return: masks (0/1) and selects. The compiler checks every texture read in the engine's lighting for uniform
	// control flow, once for every way through the code that reaches it; as the water and the cracks piled their
	// branches up here the compile went from 20 s to five minutes and once stalled the editor. Branches stay only on
	// what is the same for every pixel: the weather, the material's switches, the crack count.

	float3 vPositionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
	float3 vGeoNormalWs = CarSafeNormalize3( i.vNormalWs, float3( 0.0, 0.0, 1.0 ) );
	float3 vNOs = float3( 0.0, 0.0, 1.0 );

	#if ( D_GLASS_CRACKS )
	// Draw-uniform gate: skip all 6 pane tests and the 9-cell broken-tooth Voronoi on undamaged windows.
	float flAnyBrokenPane = max( max( g_vBrokenPane0C.w, g_vBrokenPane1C.w ),
		max( max( g_vBrokenPane2C.w, g_vBrokenPane3C.w ), max( g_vBrokenPane4C.w, g_vBrokenPane5C.w ) ) );
	float flBroken = 0.0;
	[branch]
	if ( flAnyBrokenPane > 0.5 )
	{
		vNOs = CarSafeNormalize3( i.vNormalOs, float3( 0.0, 0.0, 1.0 ) );
		flBroken = BrokenPaneState( i.vPositionOs, vNOs );
	}
	float flCut = ( flBroken > 0.5 && flBroken < 1.5 ) ? 1.0 : 0.0;
	float flTooth = flBroken > 1.5 ? 1.0 : 0.0;
	#else
	float flAnyBrokenPane = 0.0;
	float flCut = 0.0;
	float flTooth = 0.0;
	#endif

	Material m = Material::Init( i );

	// The model's glass is two shells (outer, normals out, material with g_bOuterSurface; inner, normals in; ~0.15
	// apart), drawn two-sided. From either side the eye meets ONE front face - the near shell - and one back face -
	// the far one. Only a front face draws the rain and the cracks, so they are drawn once and not doubled by the
	// parallax of the gap: the outer shell from outside, with the drops on it; the inner shell from the cabin, with
	// the drops seen through the glass on the outer surface. The back face is plain glass, tint and reflection only.
	float flFront = i.face ? 1.0 : 0.0;
	float3 vViewNormalWs = i.face ? vGeoNormalWs : -vGeoNormalWs;

	// Which side of the glass the eye is on, without knowing where the camera is: the near shell seen from the
	// cabin is the INNER material's front face, from outside it is the OUTER material's; the far shell is the
	// other way round. bOuter XOR front-face is 1 for a pixel seen from the cabin, 0 for one seen from outside.
	float flCabin = abs( ( g_bOuterSurface ? 1.0 : 0.0 ) - flFront ) > 0.5 ? 1.0 : 0.0;

	m.Albedo = g_vGlassTint;
	m.Normal = vViewNormalWs;
	m.Roughness = g_flGlassRoughness;
	m.Metalness = 0.0;
	float3 vRayWs = CarSafeNormalize3( i.vPositionWithOffsetWs.xyz, float3( 1.0, 0.0, 0.0 ) );
	float flGrazing = 1.0 - smoothstep( 0.08, 0.60, saturate( dot( -vRayWs, vViewNormalWs ) ) );
	// AO gates the stock environment specular. Use the near shell for the main reflection so the two
	// shells don't add two strong highlights. Even at a slant the cabin sees little of the exterior probe.
	float flExteriorGlance = flGrazing * ( 1.0 - flCabin ) * flFront;
	float flExteriorAO = lerp( 0.78, 1.0, flGrazing );
	float flCabinAO = ( 1.0 - g_flCabinReflection ) * lerp( 1.0, 1.65, flGrazing );
	m.AmbientOcclusion = saturate( lerp( lerp( flExteriorAO, flCabinAO, flCabin ) * lerp( 0.72, 1.0, flFront ), 0.85, flTooth ) );
	m.TintMask = 1.0;
	m.Emission = float3( 0.0, 0.0, 0.0 );
	m.Transmission = 0;

	// a tooth left in a broken frame: crazed laminated glass edge, frosted with higher roughness to catch light
	float flCleanA = saturate( g_flGlassOpacity * lerp( 1.0, 2.7, flExteriorGlance ) );
	float flGlassA = lerp( flCleanA, max( flCleanA, 0.58 ), flTooth );
	m.Roughness = lerp( m.Roughness, 0.52, flTooth );

	// the pixel's footprint in the car's inches (derivatives: before any branch)
	float flInchesPerPixel = max( length( ddx( i.vPositionOs ) ), length( ddy( i.vPositionOs ) ) );

	bool bOuter = g_bOuterSurface;
	float2 vScreenUv = CalculateViewportUv( i.vPositionSs.xy );
	float2 vEdge = 1.5 / max( g_vViewportSize, 1.0 );

	// All effect gates before Shade are draw-uniform so bone-dry, intact, clean glass skips object-space setup and all loops.
	#if ( D_GLASS_WATER )
	float flSplashUniform = g_vWiperSplash.x;
	float flWetHoldUniform = g_vWiperSplash.w;
	bool bWantsWater = ( max( g_flWetness, max( flSplashUniform, flWetHoldUniform ) ) > 0.001 )
		|| ( g_vWindscreenC.w > 0.5 && g_vWiperVisual.x > 0.5 && g_vWiperVisual.y > 0.5 );
	bool bWantsCondensation = !bOuter && g_vWindscreenC.w > 0.5 && g_flWindscreenBlurReady > 0.5 && g_flWindscreenCondensation > 0.001;
	#else
	bool bWantsWater = false;
	bool bWantsCondensation = false;
	#endif
	#if ( D_GLASS_CRACKS )
	int nCracks = ( int )min( g_flGlassCrackCount, 8.0 );
	#else
	int nCracks = 0;
	#endif
	bool bWantsDirt = g_vWindscreenC.w > 0.5 && g_vWindscreenDirt.x > 0.001;
	bool bNeedsObjectFrame = bWantsWater || ( flAnyBrokenPane > 0.5 ) || ( nCracks > 0 ) || bWantsCondensation || bWantsDirt;

	float3 vObjX = float3( 1.0, 0.0, 0.0 );
	float3 vObjY = float3( 0.0, 1.0, 0.0 );
	float3 vObjZ = float3( 0.0, 0.0, 1.0 );
	float3 vThrough = float3( 0.0, 0.0, 0.0 );
	[branch]
	if ( bNeedsObjectFrame )
	{
		vObjX = CarSafeNormalize3( i.vObjectXWs, float3( 1.0, 0.0, 0.0 ) );
		vObjY = CarSafeNormalize3( i.vObjectYWs, float3( 0.0, 1.0, 0.0 ) );
		vObjZ = CarSafeNormalize3( i.vObjectZWs, float3( 0.0, 0.0, 1.0 ) );
		float3 vRayOs = float3( dot( vRayWs, vObjX ), dot( vRayWs, vObjY ), dot( vRayWs, vObjZ ) );
		vNOs = CarSafeNormalize3( i.vNormalOs, float3( 0.0, 0.0, 1.0 ) );
		float flSideSign = dot( vRayOs, -vNOs ) >= 0.0 ? 1.0 : -1.0;
		float3 vInGlass = CarSafeNormalize3( lerp( vRayOs, -vNOs * flSideSign, 0.33 ), vRayOs );
		vThrough = vInGlass * ( g_flGlassThickness / max( abs( dot( vInGlass, vNOs ) ), 0.25 ) );
	}

	//---- Water --------------------------------------------------------------------------------------------
	float flDrop = 0.0;
	float3 vDropLight = float3( 0.0, 0.0, 0.0 );
	float3 vDropGlint = float3( 0.0, 0.0, 0.0 );
	float flWiperBlade = 0.0;

	#if ( D_GLASS_WATER )
	[branch]
	if ( bWantsWater )
	{
		// the outer surface's normal, whichever shell this is: it is what the rain and the flow see
		float3 vOutOs = bOuter ? vNOs : -vNOs;
		float flExposure = WetExposure( vOutOs, 0.9 );
		float flWet = saturate( g_flWetness ) * WetSkyAccess( vPositionWs ) * flExposure * flFront * ( 1.0 - flTooth );

		// From the cabin the drops lie on the far side of the glass: where the view's path comes out of it.
		float3 vDropPosOs = bOuter ? i.vPositionOs : i.vPositionOs + vThrough;
		CarWindscreen screen = CarWindscreenFx( vDropPosOs, vOutOs,
			g_vWindscreenC, g_vWindscreenU, g_vWindscreenV, g_vWindscreenN,
			g_vWiperState, g_vWiperSplash, g_vWiperVisual,
			g_vWiperDriverPivot, g_vWiperPassengerPivot, g_vWiperDriverContact, g_vWiperPassengerContact, g_flRainNow, g_flCarAirflowTime, flInchesPerPixel );
		float onPane = screen.OnPane;
		flWet = max( flWet, onPane * flWetHoldUniform * flFront * ( 1.0 - flTooth ) );
		float flWaterFace = flFront * ( 1.0 - flTooth );
		flWiperBlade = screen.BladeAlpha * flWaterFace;

		// glass is wet already as a film: glossier (outside only - the cabin side is dry)
		if ( bOuter )
			m.Roughness = lerp( m.Roughness, min( m.Roughness, 0.01 ), flWet );

		CarDrops drops;
		[branch]
		if ( g_flRainMapReady > 0.5 && onPane > 0.5 )
		{
			float cellA = max( g_flDropSize, 0.05 );
			float cellB = cellA * 0.45;
			float lodA = saturate( ( flInchesPerPixel / cellA - 0.12 ) / 0.21 );
			float lodB = saturate( ( flInchesPerPixel / cellB - 0.12 ) / 0.21 );
			float detailKeep = 1.0 - max( lodA * 0.55, lodB * 0.45 );
			float wetScale = saturate( flWet / max( g_flRainMapWet, 1e-3 ) );
			float3 fromPaneRm = vDropPosOs - g_vWindscreenC.xyz;
			float2 rmUv = saturate( float2( dot( fromPaneRm, g_vWindscreenU.xyz ), dot( fromPaneRm, g_vWindscreenV.xyz ) ) * 0.5 + 0.5 );
			float4 rm = g_tRainMap.SampleLevel( g_sBilinearClamp, rmUv, 0 );
			float3 leftUnitRm = CarSafeNormalize3( g_vWindscreenU.xyz, float3( 0.0, 1.0, 0.0 ) );
			float3 upUnitRm = CarSafeNormalize3( g_vWindscreenV.xyz, float3( 0.0, 0.0, 1.0 ) );
			drops.Coverage = rm.x * detailKeep * wetScale;
			drops.Rim = rm.y * detailKeep;
			drops.TiltOs = ( leftUnitRm * rm.z + upUnitRm * rm.w ) * detailKeep;
			drops.Radius = 0.0;
			float fillRm = g_flDropCover * saturate( flWet * 1.5 );
			drops.Haze = saturate( fillRm * ( 0.3 * lodA + 0.25 * lodB ) );
		}
		else
		{
			drops = CarWaterDrops( vDropPosOs, vOutOs, flWet, g_flRainNow, g_flCarAirflowTime,
				CarWaterAirOs(), g_flDropSize, g_flDropCover, flInchesPerPixel );
		}

		// Blade-age clearing applies to beads, streams AND unresolved haze, not just alpha.
		drops.Coverage *= screen.Regrow;
		drops.Rim *= screen.Regrow;
		drops.TiltOs *= screen.Regrow;
		drops.Haze *= screen.Regrow;
		float sheetMask = screen.SheetMask * flWaterFace;
		float ridge = screen.Ridge * flWaterFace;
		float outerBead = screen.OuterBead * flWaterFace;
		float effectiveWet = flWet;
		float ridgeWet = saturate( effectiveWet * 1.8f + g_vWiperSplash.x );
		drops.Coverage = saturate( max( drops.Coverage, max( sheetMask * 0.94f,
			( ridge * 0.88f + outerBead * 0.55f ) * ridgeWet ) ) );
		drops.TiltOs += ( screen.SplashTiltOs + screen.RidgeTiltOs * ridgeWet ) * flWaterFace;
		// The micro-film catches a faint sheen, but never refills the cleared view with old haze.
		drops.Haze += screen.FilmTrail * saturate( effectiveWet ) * flWaterFace;
		m.Roughness = lerp( m.Roughness, 0.01, screen.FilmTrail * flWet );

		// drops too fine for this pixel: an even, faintly milky film (its sheen only on the wet side)
		flGlassA = saturate( flGlassA + drops.Haze * 0.08 );
		if ( bOuter )
			m.Roughness = saturate( m.Roughness + drops.Haze * 0.06 );

		flDrop = drops.Coverage;
		float3 vTiltWs = vObjX * drops.TiltOs.x + vObjY * drops.TiltOs.y + vObjZ * drops.TiltOs.z;

		// the water's surface: the bead's dome bends the reflection, and water is a mirror - seen from outside.
		// From the cabin the eye meets dry glass first: the drop shows only by what it does to the light.
		if ( bOuter )
		{
			m.Normal = CarSafeNormalize3( m.Normal + vTiltWs * flDrop, vViewNormalWs );
			m.Roughness = lerp( m.Roughness, 0.015, flDrop );
		}

		// A bead is a wide-angle lens: through it the eye sees a whole small world, turned over - from the cabin, the
		// dark ground in the top of each drop and the bright sky in its bottom. Only read CarGlassBehind when the
		// copy is active (draw-uniform); when off, drops still bend the specular reflection through m.Normal.
		[branch]
		if ( g_flCarGlassBehindOn > 0.5 )
		{
			float3 vNearWs = i.vPositionWithOffsetWs.xyz;
			float4 vClip0 = Position4WsToPs( float4( vNearWs, 0.0 ) );
			float4 vClip1 = Position4WsToPs( float4( vNearWs + vTiltWs, 0.0 ) );
			float invW0 = rcp( max( abs( vClip0.w ), 1e-4 ) ) * ( vClip0.w >= 0.0 ? 1.0 : -1.0 );
			float invW1 = rcp( max( abs( vClip1.w ), 1e-4 ) ) * ( vClip1.w >= 0.0 ? 1.0 : -1.0 );
			float2 vTiltSs = ( vClip1.xy * invW1 - vClip0.xy * invW0 ) * float2( 0.5, -0.5 );
			float flSlope = length( drops.TiltOs );
			float2 vTurn = vTiltSs * ( flSlope / max( length( vTiltSs ), 1e-5 ) ) * 0.05 * g_flDropRefraction
				* ( 1.0f + sheetMask * 2.2f + ridge * 1.1f );
			float2 vUv = clamp( vScreenUv - vTurn, vEdge, 1.0 - vEdge );
			float3 vBehind = GlassBehind( vUv );

			// the rim: light inside the bead leaves it at the steep edge, a thin dark line at the very edge - from the
			// cabin only the last bit of it, or every drop is a ring
			float flRim = bOuter ? drops.Rim : smoothstep( 0.6, 1.0, drops.Rim );
			vDropLight = vBehind * ( 1.0 - flRim * g_flDropRim ) * 0.92;

			if ( bOuter )
			{
				float3 vDome = CarSafeNormalize3( vViewNormalWs + vTiltWs, vViewNormalWs );
				float3 vMirror = reflect( vRayWs, vDome );
				float4 vClipR = Position4WsToPs( float4( vNearWs + vMirror * 400.0, 0.0 ) );
				float2 vUvR = vClipR.xy / max( abs( vClipR.w ), 1e-4 ) * float2( 0.5, -0.5 ) + 0.5;
				float flOnScreen = ( vClipR.w > 0.0 && all( vUvR > 0.0 ) && all( vUvR < 1.0 ) ) ? 1.0 : 0.0;
				float3 vMirrored = GlassBehind( clamp( vUvR, vEdge, 1.0 - vEdge ) );
				float flCos = saturate( dot( -vRayWs, vDome ) );
				float flOmc = 1.0 - flCos;
				float flOmc2 = flOmc * flOmc;
				float flFresnel = 0.02 + 0.98 * ( flOmc2 * flOmc2 * flOmc );
				vDropGlint = vMirrored * flOnScreen * saturate( flFresnel * 2.5 ) * ( 1.0 - flRim * 0.5 ) * flDrop;
			}
		}
		else
		{
			flDrop = 0.0;
		}
	}
	#endif

	//---- Cracks ---------------------------------------------------------------------------------------------
	// Drawn by the glass (EvalCrack), on the front face only: the near shell draws the crack through the glass's
	// thickness, the far one nothing - no decal, no doubled crack. The count is the same for every pixel.
	#if ( D_GLASS_CRACKS )
	float flCrack = 0.0;
	float flMilk = 0.0;
	float3 vFaceOs = float3( 0.0, 0.0, 0.0 );
	[loop]
	for ( int k = 0; k < nCracks; k++ )
	{
		float4 cP, cN, cS;
		GlassCrackSlot( k, cP, cN, cS );
		EvalCrack( cP, cN, cS, i.vPositionOs, vNOs, vThrough, flInchesPerPixel, bOuter ? 0.08 : 0.92, flCrack, flMilk, vFaceOs );
	}

	// a tooth left in a broken frame is crazed through (uniform-gated: zero cost on intact glass)
	[branch]
	if ( flAnyBrokenPane > 0.5 )
	{
		float3 tT = CarSafeNormalize3( abs( vNOs.z ) < 0.9 ? cross( vNOs, float3( 0.0, 0.0, 1.0 ) ) : cross( vNOs, float3( 1.0, 0.0, 0.0 ) ), float3( 1.0, 0.0, 0.0 ) );
		float3 tB = cross( vNOs, tT );
		float2 dirT;
		float dT = CrackCells( float2( dot( i.vPositionOs, tT ), dot( i.vPositionOs, tB ) ), 0.35, 5.0, dirT );
		float wT = max( 0.012, flInchesPerPixel * 0.75 );
		float cT = ( 1.0 - smoothstep( wT * 0.3, wT, dT ) ) * sqrt( 0.012 / wT ) * flTooth;
		bool takeT = cT > flCrack;
		flCrack = takeT ? cT : flCrack;
		vFaceOs = takeT ? tT * -dirT.y + tB * dirT.x : vFaceOs;
		flMilk = max( flMilk, 0.52 * flTooth );
	}

	flCrack *= flFront;
	flMilk *= flFront;

	float flCrackA = saturate( flCrack * g_flCrackOpacity * lerp( 0.48, 0.90, flGrazing ) + flMilk * 0.38 );
	#else
	float flCrack = 0.0;
	float flMilk = 0.0;
	float3 vFaceOs = float3( 0.0, 0.0, 0.0 );
	float flCrackA = 0.0;
	#endif

	//---- Premultiplied composite --------------------------------------------------------------------------
	// glass: its tint at its opacity; a drop: replaces what is behind it with its own bent view of it
	float flDropA = flDrop * ( 1.0 - flCrackA );
	float flAlpha = flGlassA + ( 1.0 - flGlassA ) * flDropA;
	float3 vTint = lerp( g_vGlassTint, float3( 0.68, 0.74, 0.76 ), 0.65 * flTooth );
	m.Albedo = vTint * flGlassA;
	m.Emission = vDropLight * flDropA * ( 1.0 - flGlassA ) + vDropGlint * ( 1.0 - flCrackA );

	#if ( D_GLASS_CRACKS )
	// Fractures attenuate transmission and redirect scene light. A little lit scatter fills the crushed
	// core; the hairlines themselves read mainly from transmission contrast and their tilted facets.
	flAlpha = lerp( flAlpha, 1.0, flCrackA );
	float3 vCrackAlbedo = lerp( float3( 0.19, 0.22, 0.24 ), float3( 0.52, 0.58, 0.60 ), flTooth );
	m.Albedo = lerp( m.Albedo, vCrackAlbedo, flCrackA );
	m.Roughness = lerp( m.Roughness, g_flCrackRoughness, saturate( flCrack * 0.58 + flMilk ) );
	m.AmbientOcclusion = max( m.AmbientOcclusion, lerp( 0.90, 0.78, flCabin ) * saturate( flCrack + flMilk ) );
	float3 vFaceWs = vObjX * vFaceOs.x + vObjY * vFaceOs.y + vObjZ * vFaceOs.z;
	vFaceWs = dot( vFaceWs, vRayWs ) > 0.0 ? -vFaceWs : vFaceWs;
	m.Normal = CarSafeNormalize3( m.Normal + vFaceWs * flCrack * lerp( 0.42, 0.92, flGrazing ), vViewNormalWs );
	#endif

	#if ( D_GLASS_WATER )
	// Optional shader blades: one front shell, opaque premultiplied matte rubber, no water glint.
	flAlpha = lerp( flAlpha, 0.98, flWiperBlade );
	m.Albedo = lerp( m.Albedo, float3( 0.025, 0.027, 0.03 ) * 0.98, flWiperBlade );
	m.Roughness = lerp( m.Roughness, 0.72, flWiperBlade );
	m.Normal = CarSafeNormalize3( lerp( m.Normal, vViewNormalWs, flWiperBlade ), vViewNormalWs );
	m.Emission *= 1.0 - flWiperBlade;
	#endif
	m.Opacity = flAlpha;

	float4 vShaded = ShadingModelStandard::Shade( i, m );

	// Shade fogged the colour as if the glass were opaque - lerp( colour, fog, f ) adds the fog's whole light. Over
	// premultiplied glass only the glass's own share of it belongs here: the scene behind already carries its fog.
	// The fog is affine in the colour, so Apply( 0 ) is exactly the part it added.
	if ( g_bFogEnabled && !DepthNormals::WantsDepthNormals() && !ToolsVis::WantsToolsVis() )
	{
		float3 vFogLight = Fog::Apply( vPositionWs, i.vPositionSs.xy, float3( 0.0, 0.0, 0.0 ) );
		vShaded.rgb = max( vShaded.rgb - vFogLight * ( 1.0 - vShaded.a ), 0.0 );
	}

	// V2: the inner pane owns the microfilm and beads. Only the transmitted view is Gaussian; the droplet
	// profiles stay sharp. Never sample the sharp frame for them or the road reappears through each bead.
	#if ( D_GLASS_WATER )
	[branch]
	if ( !bOuter && i.face && g_vWindscreenC.w > 0.5 && g_flWindscreenBlurReady > 0.5 && g_flWindscreenCondensation > 0.001 )
	{
		float3 fromPane = i.vPositionOs - g_vWindscreenC.xyz;
		float2 uv = float2( dot( fromPane, g_vWindscreenU.xyz ), dot( fromPane, g_vWindscreenV.xyz ) );
		float edge = max( abs( uv.x ), abs( uv.y ) );
		float faceAlign = abs( dot( vNOs, g_vWindscreenN.xyz ) );
		float onPane = step( edge, 1.03 ) * step( abs( dot( fromPane, g_vWindscreenN.xyz ) ), 6.5 )
			* smoothstep( 0.55, 0.72, faceAlign );
		[branch]
		if ( onPane > 0.0 && flCut < 0.5 )
		{
			float level = saturate( g_flWindscreenCondensation );
			float2 pane = uv * float2( g_vWindscreenU.w, g_vWindscreenV.w );
			float patch = WetValue( pane * 0.38 + 19.7 );
			float cloudLine = 1.14 - 1.50 * level;
			float cloud = smoothstep( cloudLine - 0.07, cloudLine + 0.15, edge + ( patch - 0.5 ) * 0.12 );
			float mixAmount = onPane * cloud * lerp( 0.93, 0.99, smoothstep( 0.1, 0.9, edge ) )
				* ( 1.0 - flWiperBlade ) * ( 1.0 - flCrackA );
			float micro = ( WetValue( pane * 7.5 + 43.2 ) - 0.5 )
				* ( 1.0 - smoothstep( 0.035, 0.095, flInchesPerPixel ) );
			float bead, rimLight;
			float2 tilt = CondensationBead( pane, flInchesPerPixel, level * lerp( 0.22, 0.75, patch ), bead, rimLight );
			float3 bendOs = g_vWindscreenU.xyz * g_vWindscreenU.w * tilt.x + g_vWindscreenV.xyz * g_vWindscreenV.w * tilt.y;
			float3 bendWs = vObjX * bendOs.x + vObjY * bendOs.y + vObjZ * bendOs.z;
			float3 pos = i.vPositionWithOffsetWs.xyz;
			float4 clip0 = Position4WsToPs( float4( pos, 0.0 ) );
			float4 clip1 = Position4WsToPs( float4( pos - bendWs * ( bead * 0.42 ), 0.0 ) );
			float cInvW0 = rcp( max( abs( clip0.w ), 1e-4 ) ) * ( clip0.w >= 0.0 ? 1.0 : -1.0 );
			float cInvW1 = rcp( max( abs( clip1.w ), 1e-4 ) ) * ( clip1.w >= 0.0 ? 1.0 : -1.0 );
			float2 bendUv = ( clip1.xy * cInvW1 - clip0.xy * cInvW0 ) * float2( 0.5, -0.5 );
			float3 blurred = g_tWindscreenBlurTexture.SampleLevel( g_sBilinearClamp, clamp( vScreenUv + bendUv, vEdge, 1.0 - vEdge ), 0 ).rgb;
			float luma = dot( blurred, float3( 0.2126, 0.7152, 0.0722 ) );
			float scatter = ( 0.03 + 0.055 * patch + 0.08 * micro ) * level;
			float3 cloudy = blurred * ( 0.92 + bead * rimLight ) + scatter * ( 0.06 + luma * 0.35 );
			// Replace transmission as well as colour so the unfiltered backdrop cannot show through the fog.
			vShaded = lerp( vShaded, float4( cloudy, 1.0 ), mixAmount );
		}
	}
	#endif

	// Windscreen mud splatter (CarWipers.WindscreenDirt: x = amount 0..1, y = seed). Evaluated post-Shade behind a
	// draw-uniform gate so it adds zero branches in front of lighting and zero cost on clean glass.
	[branch]
	if ( g_vWindscreenC.w > 0.5 && g_vWindscreenDirt.x > 0.001 )
	{
		if ( i.face && flCut < 0.5 )
		{
			float3 fromPane = i.vPositionOs - g_vWindscreenC.xyz;
			float2 uv = float2( dot( fromPane, g_vWindscreenU.xyz ), dot( fromPane, g_vWindscreenV.xyz ) );
			float edge = max( abs( uv.x ), abs( uv.y ) );
			float faceAlign = abs( dot( vNOs, CarSafeNormalize3( g_vWindscreenN.xyz, float3( 1.0, 0.0, 0.0 ) ) ) );
			float onPane = step( edge, 1.03 ) * step( abs( dot( fromPane, g_vWindscreenN.xyz ) ), 6.5 )
				* smoothstep( 0.55, 0.72, faceAlign );
			if ( onPane > 0.0 )
			{
				float dirtLevel = saturate( g_vWindscreenDirt.x );
				float dirtSeed = g_vWindscreenDirt.y * 97.3;
				float2 pane = uv * float2( max( g_vWindscreenU.w, 8.0 ), max( g_vWindscreenV.w, 6.0 ) );
				float coarse = WetValue( pane * 0.24 + dirtSeed );
				float fine = WetValue( pane * 0.95 - dirtSeed * 1.7 + 13.4 );
				float specks = WetValue( pane * 2.6 + dirtSeed * 2.3 + 41.1 );
				float lowerBias = saturate( 0.65 - uv.y * 0.35 );
				float pattern = coarse * 0.52 + fine * 0.33 + specks * 0.15 + lowerBias * 0.22;
				float thresh = lerp( 1.12, 0.42, dirtLevel );
				float mudMask = smoothstep( thresh, thresh + 0.18, pattern ) * onPane * ( 1.0 - flWiperBlade );
				float mudAlpha = saturate( mudMask * lerp( 0.72, 0.96, dirtLevel ) );
				float3 mudAlbedo = lerp( float3( 0.13, 0.095, 0.065 ), float3( 0.075, 0.055, 0.038 ), fine );
				float3 sunDir = CarSafeNormalize3( -g_DirectionalLightDirection.xyz, float3( 0.0, 0.0, 1.0 ) );
				float sunNdl = g_DirectionalLightEnabled ? saturate( dot( vViewNormalWs, sunDir ) * 0.65 + 0.35 ) : 0.0;
				float3 mudLit = mudAlbedo * ( g_DirectionalLightColor.rgb * ( sunNdl * 0.55 ) + float3( 0.14, 0.13, 0.12 ) );
				vShaded = lerp( vShaded, float4( mudLit, 1.0 ), mudAlpha );
			}
		}
	}

	// a broken-out pane: nothing (premultiplied: no light added, nothing behind held back)
	return vShaded * ( 1.0 - flCut );
}

#endif // PS

