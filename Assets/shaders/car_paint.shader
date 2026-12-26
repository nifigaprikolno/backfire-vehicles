//=========================================================================================================
// Two-layer automotive car paint: a coloured BASE COAT - pearlescent two-tone shift (chameleon
// chameleon), metal flakes that are tilted micro-mirrors - under a clear LACQUER that carries the sharp white
// reflection and the rain (car_water.hlsl). Per-instance colour works through ModelRenderer.Tint (multiplied
// into the paint), so every car can run its own colour on one material.
//=========================================================================================================
// HEADER: Description = "Automotive car paint (base coat + clear lacquer, pearlescent, flakes, rain)";
// HEADER: Version = 3;

#include "sbox/pass.slangh"

Mode( VrForward );
Mode( Depth, S_MODE_DEPTH );
Mode( ToolsShadingComplexity, "tools_shading_complexity.shader" );

#include "sbox/features.slangh"
#include "sbox/shared.slangh"

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"

	// The car's own space: the rain drops and the flakes are laid out in it, in inches, and the object axes in world
	// space turn their tilts back into the world.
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
	#include "sbox/pixel.slangh"
	#include "sbox/classes/light.slangh"
	#include "sbox/classes/ambient_light.slangh"
	#include "sbox/classes/env_map.slangh"

	// Weather. Declares the Wetness / RainAmount / WetTime attributes, shared with the road so a wet car and a wet
	// street agree about what water does. Costs nothing while Wetness is 0, which is its default.
	#include "wet_common.hlsl"
	#include "car_water.hlsl"
	// car_water v9 (strict SPIR-V smoothstep edge0 < edge1 + wave-uniform analytic clearcoat + flake distance early-out), two-layer paint (F21), marks drawn by the paint (F22). This comment exists to change this file's hash - the shader
	// compiler hashes only the .shader source, so an include edit alone leaves a stale .shader_c behind.

	//---- Paint ----
	/// Use a pearl pigment for neutral tints and filter the metallic flakes. Off keeps the legacy finish.
	bool g_bRefinedPaint < UiType( CheckBox ); Default( 0 ); UiGroup( "Paint,10/2" ); >;

	/// When on, the paint is coloured entirely by the per-instance ModelRenderer.Tint (arriving in vVertexColor):
	/// g_vPaintColor acts as a neutral multiplier (leave it white), and the pearlescent shift colour is DERIVED from
	/// the tint by hue-rotating it. One base material can then be any colour just by changing Tint.
	/// When off, g_vPaintColor / g_vPaintShiftColor set the colours and the tint only multiplies on top.
	bool g_flTintAsBase < UiType( CheckBox ); Default( 0 ); UiGroup( "Paint,10/5" ); >;

	float3 g_vPaintColor      < UiType( Color ); Default3( 0.05, 0.25, 0.85 ); UiGroup( "Paint,10/10" ); >;
	float3 g_vPaintShiftColor < UiType( Color ); Default3( 0.55, 0.05, 0.75 ); UiGroup( "Paint,10/20" ); >;

	/// Hue rotation (degrees) applied to the tint to synthesise the pearlescent shift colour when g_flTintAsBase is
	/// on. ~40-70 gives a lively chameleon flip; 0 shifts toward a plain brightened version of the same hue.
	float g_flShiftHue < Default( 50.0 ); Range( -180.0, 180.0 ); UiGroup( "Paint,10/22" ); >;

	/// How far the derived shift colour is lifted toward white (pearlescent sheen) when g_flTintAsBase is on.
	float g_flShiftBrighten < Default( 0.25 ); Range( 0.0, 1.0 ); UiGroup( "Paint,10/24" ); >;

	/// 0 = no colour shift, 1 = full chameleon flip toward the shift colour at grazing angles.
	float g_flShiftStrength < Default( 0.85 ); Range( 0.0, 1.0 ); UiGroup( "Paint,10/30" ); >;

	/// Falloff of the shift: higher keeps the base colour face-on longer and snaps to the shift colour only right at
	/// the silhouette.
	float g_flShiftExponent < Default( 2.5 ); Range( 0.5, 8.0 ); UiGroup( "Paint,10/40" ); >;

	//---- Base coat ----
	/// Roughness of the coloured coat under the lacquer: its broad, coloured highlight. The sharp reflection is the
	/// lacquer's, so this can stay rough enough (0.3-0.45) for the colour to hold in shade.
	float g_flPaintRoughness < Default( 0.38 ); Range( 0.0, 1.0 ); UiGroup( "Base Coat,20/10" ); >;
	/// How metallic the base coat is. A metal has no diffuse, so in pure indirect light (under a bridge, in shade)
	/// a high value renders the colour near-black: 0.3-0.6 is metallic paint, the gloss comes from the lacquer.
	float g_flPaintMetalness < Default( 0.5 ); Range( 0.0, 1.0 ); UiGroup( "Base Coat,20/20" ); >;

	//---- Flakes ----
	/// Size of a flake's cell, inches. Real flakes are far smaller; this is the glitter that reads up close. Flakes
	/// a pixel cannot hold fade out - at a distance their average is the base coat's roughness.
	float g_flFlakeSize < Default( 0.035 ); Range( 0.005, 0.3 ); UiGroup( "Flakes,30/10" ); >;
	/// Share of cells holding a flake. 0 turns them off.
	float g_flFlakeDensity < Default( 0.5 ); Range( 0.0, 1.0 ); UiGroup( "Flakes,30/20" ); >;
	/// How far a flake leans off the panel: each is a little mirror at its own angle, so it lights up only where it
	/// throws the sun or the sky at the eye.
	float g_flFlakeTilt < Default( 0.35 ); Range( 0.0, 1.0 ); UiGroup( "Flakes,30/30" ); >;

	//---- Clearcoat ----
	/// Roughness of the clear lacquer - the sharp white reflection over the colour.
	float g_flCoatRoughness < Default( 0.04 ); Range( 0.0, 1.0 ); UiGroup( "Clearcoat,40/10" ); >;
	/// How much lacquer: 1 = a glossy car, 0 = bare base coat (satin, primer).
	float g_flCoatStrength < Default( 1.0 ); Range( 0.0, 1.0 ); UiGroup( "Clearcoat,40/20" ); >;

	//---- Wet ----
	/// Size of a big drop's cell on the bodywork, inches: the drop is a quarter to two thirds of it across, with a
	/// finer spray at under half the size between.
	float g_flDropSize < Default( 0.5 ); Range( 0.2, 3.0 ); UiGroup( "Wet,50/10" ); >;
	/// Share of cells holding a drop on a soaked, upward-facing panel (the flanks hold fewer, the underside none).
	float g_flDropCover < Default( 0.55 ); Range( 0.0, 1.0 ); UiGroup( "Wet,50/20" ); >;
	/// How dark a bead's rim goes over the paint - the steep edge reflects the dark ground, not the sky.
	float g_flDropRim < Default( 0.5 ); Range( 0.0, 1.0 ); UiGroup( "Wet,50/30" ); >;

	//---- Optional livery/base texture (defaults to flat white = pure paint colour) ----
	CreateInputTexture2D( TextureColor, Srgb, 8, "", "_color", "Paint,10/50", Default3( 1.0, 1.0, 1.0 ) );
	Texture2D g_tColor < Channel( RGB, Box( TextureColor ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;

	// Baked ambient occlusion. AC ships *_Mixed_AO / *_Ambient as a shading map, not colour, so it lands here rather
	// than in TextureColor - the colour comes from the renderer Tint.
	CreateInputTexture2D( TextureAmbientOcclusion, Linear, 8, "", "_ao", "Paint,10/60", Default( 1.0 ) );
	Texture2D g_tAo < Channel( RGB, Box( TextureAmbientOcclusion ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;

	//---- Damage marks (procedural scratches and scuffs drawn by the paint) ----
	/// Roughness of the primer, where a mark went through the colour. It also takes the lacquer away, so a grey line is
	/// not lost against the sky it would otherwise mirror.
	float g_flMarkRoughness < Default( 0.75 ); Range( 0.0, 1.0 ); UiGroup( "Damage,60/10" ); >;
	/// Metalness of the primer - scratched-through paint is primer, not flake.
	float g_flMarkMetalness < Default( 0.05 ); Range( 0.0, 1.0 ); UiGroup( "Damage,60/20" ); >;
	/// Colour of the primer under the paint.
	float3 g_vPrimerColor < UiType( Color ); Default3( 0.42, 0.42, 0.4 ); UiGroup( "Damage,60/30" ); >;
	/// Colour of the bare steel, where a mark went through the primer as well.
	float3 g_vBareMetalColor < UiType( Color ); Default3( 0.62, 0.62, 0.64 ); UiGroup( "Damage,60/40" ); >;
	/// Roughness of the bare steel - scraped, so bright but not a mirror.
	float g_flBareMetalRoughness < Default( 0.3 ); Range( 0.0, 1.0 ); UiGroup( "Damage,60/50" ); >;
	/// How pale a cut in the lacquer goes: a scratch scatters the light into a light line over the colour.
	float g_flScratchLight < Default( 0.25 ); Range( 0.0, 1.0 ); UiGroup( "Damage,60/60" ); >;

	TextureAttribute( LightSim_DiffuseAlbedoTexture, g_tColor );
	TextureAttribute( RepresentativeTexture, g_tColor );

	/// Rotate a colour around the luminance (1,1,1) axis by 'angleRad' - a hue shift that keeps brightness roughly
	/// constant. Used to synthesise the pearlescent shift colour from the tint.
	float3 HueRotate( float3 col, float angleRad )
	{
		const float3 axis = float3( 0.57735, 0.57735, 0.57735 ); // normalize( 1,1,1 )
		float c = cos( angleRad );
		float s = sin( angleRad );
		return col * c + cross( axis, col ) * s + axis * dot( axis, col ) * ( 1.0 - c );
	}

	/// Object-space vector to world space, through pre-normalized object axes.
	float3 ObjectToWorldDirAxes( float3 objX, float3 objY, float3 objZ, float3 v )
	{
		return objX * v.x + objY * v.y + objZ * v.z;
	}

	/// A flake under this pixel: 0-1 coverage, and its lean (object space, along the face).
	///
	/// Laid on the plane the face looks along most (no blend: a flake is far too small for the seam to show), in
	/// inches, so it is one size on every panel - the old UV cells came out a different size on each atlas island,
	/// in a grid that turned with it. Each flake is a tilted mirror; it does not brighten the colour. The glint is
	/// the lighting's: lit where the tilted normal throws the sun or the sky at the eye, dark where it does not.
	float FlakeOs( float3 posOs, float3 normalOs, float size, float density, float tilt, out float3 leanOs )
	{
		leanOs = float3( 0.0, 0.0, 0.0 );

		float3 N = CarSafeNormalize3( normalOs, float3( 0.0, 0.0, 1.0 ) );
		float3 a = abs( N );
		bool alongX = a.x >= a.y && a.x >= a.z;
		bool alongY = !alongX && a.y >= a.z;
		float3 e1 = alongX ? float3( 0.0, 1.0, 0.0 ) : float3( 1.0, 0.0, 0.0 );
		float3 e2 = ( alongX || alongY ) ? float3( 0.0, 0.0, 1.0 ) : float3( 0.0, 1.0, 0.0 );

		float2 g = float2( dot( posOs, e1 ), dot( posOs, e2 ) ) / max( size, 1e-4 );
		float2 cell = floor( g );
		float2 h = WetHash2( cell + 71.3 );
		float2 k = WetHash2( cell + 13.9 );

		float2 local = frac( g ) - ( 0.25 + h * 0.5 );
		float speck = ( 1.0 - smoothstep( 0.16, 0.30, length( local ) ) ) * ( k.x <= density ? 1.0 : 0.0 );

		float2 t = ( float2( h.y, k.y ) * 2.0 - 1.0 ) * tilt;
		leanOs = e1 * t.x + e2 * t.y;
		leanOs -= N * dot( leanOs, N );
		return speck;
	}

	/// Screen-filtered, object-anchored flake on one projection. The widened support stays inside its cell.
	float FilteredFlake( float2 grid, float2 dx, float2 dy, float seed, float density, out float2 lean )
	{
		float footprint = max( length( dx + dy ), length( dx - dy ) );
		float fade = 1.0 - smoothstep( 0.18, 0.60, footprint );
		float2 cell = floor( grid );
		float2 h = WetHash2( cell + seed );
		float2 k = WetHash2( cell + seed + 19.7 );
		float r = length( frac( grid ) - ( 0.30 + 0.40 * h ) );
		float aa = min( 0.5 * footprint, 0.055 );
		float coverage = ( 1.0 - smoothstep( 0.12 - aa, 0.24 + aa, r ) ) * fade;
		coverage *= k.x < density ? 1.0 : 0.0;
		lean = ( float2( h.y, k.y ) * 2.0 - 1.0 ) * coverage;
		return coverage;
	}

	float FilteredFlakeOs( float3 grid, float3 dx, float3 dy, float3 N, out float3 leanOs )
	{
		// Blend the projections so a curved panel never switches its flake field at a dominant-axis boundary.
		float3 weights = N * N;
		weights *= weights;
		weights /= max( weights.x + weights.y + weights.z, 1e-6 );
		float2 x, y, z;
		float cx = FilteredFlake( grid.yz, dx.yz, dy.yz, 71.3, g_flFlakeDensity, x );
		float cy = FilteredFlake( grid.xz, dx.xz, dy.xz, 91.3, g_flFlakeDensity, y );
		float cz = FilteredFlake( grid.xy, dx.xy, dy.xy, 119.3, g_flFlakeDensity, z );
		leanOs = float3( 0.0, x.x, x.y ) * weights.x + float3( y.x, 0.0, y.y ) * weights.y
			+ float3( z.x, z.y, 0.0 ) * weights.z;
		leanOs = ( leanOs - N * dot( leanOs, N ) ) * g_flFlakeTilt;
		return dot( float3( cx, cy, cz ), weights );
	}

	//---- Damage marks, drawn by the paint itself ------------------------------------------------------------------
	// CarDamage hands each renderer the marks within its reach - up to 16 (PaintMark0..15, and their count), in that
	// model's own space: P = centre, w = half width across (a scuff's radius); N = outward normal, w = kind (0 scuff,
	// 1 scratch) + seed / 100; A = along the slide times the half length, w = force 0-1 - how deep it went: through
	// the lacquer, then through the colour to the primer, then through the primer to the metal.
	// They were decals: a decal is a box, and at a fender it laid the scratch over the tyre, the rim and the black trim
	// too. This is the paint's own, so only the paint takes it - read against the rest pose, so a dent bends it with
	// the panel. Branches only on what every pixel shares (the count, the slot, the kind), as in car_glass.shader.
	float4 g_vPaintMark0P < Attribute( "PaintMark0P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark0N < Attribute( "PaintMark0N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark0A < Attribute( "PaintMark0A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark1P < Attribute( "PaintMark1P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark1N < Attribute( "PaintMark1N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark1A < Attribute( "PaintMark1A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark2P < Attribute( "PaintMark2P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark2N < Attribute( "PaintMark2N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark2A < Attribute( "PaintMark2A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark3P < Attribute( "PaintMark3P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark3N < Attribute( "PaintMark3N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark3A < Attribute( "PaintMark3A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark4P < Attribute( "PaintMark4P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark4N < Attribute( "PaintMark4N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark4A < Attribute( "PaintMark4A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark5P < Attribute( "PaintMark5P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark5N < Attribute( "PaintMark5N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark5A < Attribute( "PaintMark5A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark6P < Attribute( "PaintMark6P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark6N < Attribute( "PaintMark6N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark6A < Attribute( "PaintMark6A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark7P < Attribute( "PaintMark7P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark7N < Attribute( "PaintMark7N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark7A < Attribute( "PaintMark7A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark8P < Attribute( "PaintMark8P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark8N < Attribute( "PaintMark8N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark8A < Attribute( "PaintMark8A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark9P < Attribute( "PaintMark9P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark9N < Attribute( "PaintMark9N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark9A < Attribute( "PaintMark9A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark10P < Attribute( "PaintMark10P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark10N < Attribute( "PaintMark10N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark10A < Attribute( "PaintMark10A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark11P < Attribute( "PaintMark11P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark11N < Attribute( "PaintMark11N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark11A < Attribute( "PaintMark11A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark12P < Attribute( "PaintMark12P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark12N < Attribute( "PaintMark12N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark12A < Attribute( "PaintMark12A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark13P < Attribute( "PaintMark13P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark13N < Attribute( "PaintMark13N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark13A < Attribute( "PaintMark13A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark14P < Attribute( "PaintMark14P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark14N < Attribute( "PaintMark14N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark14A < Attribute( "PaintMark14A" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark15P < Attribute( "PaintMark15P" ); Default4( 0, 0, 0, 0 ); >;
	float4 g_vPaintMark15N < Attribute( "PaintMark15N" ); Default4( 0, 0, 1, 0 ); >;
	float4 g_vPaintMark15A < Attribute( "PaintMark15A" ); Default4( 0, 0, 0, 0 ); >;

	float g_flPaintMarkCount < Attribute( "PaintMarkCount" ); Default( 0.0 ); >;

	/// Mark slot k's attributes (separate uniforms - picked by index, so the marks run in a loop).
	void PaintMarkSlot( int k, out float4 P, out float4 N, out float4 A )
	{
		if ( k == 0 ) { P = g_vPaintMark0P; N = g_vPaintMark0N; A = g_vPaintMark0A; }
		else if ( k == 1 ) { P = g_vPaintMark1P; N = g_vPaintMark1N; A = g_vPaintMark1A; }
		else if ( k == 2 ) { P = g_vPaintMark2P; N = g_vPaintMark2N; A = g_vPaintMark2A; }
		else if ( k == 3 ) { P = g_vPaintMark3P; N = g_vPaintMark3N; A = g_vPaintMark3A; }
		else if ( k == 4 ) { P = g_vPaintMark4P; N = g_vPaintMark4N; A = g_vPaintMark4A; }
		else if ( k == 5 ) { P = g_vPaintMark5P; N = g_vPaintMark5N; A = g_vPaintMark5A; }
		else if ( k == 6 ) { P = g_vPaintMark6P; N = g_vPaintMark6N; A = g_vPaintMark6A; }
		else if ( k == 7 ) { P = g_vPaintMark7P; N = g_vPaintMark7N; A = g_vPaintMark7A; }
		else if ( k == 8 ) { P = g_vPaintMark8P; N = g_vPaintMark8N; A = g_vPaintMark8A; }
		else if ( k == 9 ) { P = g_vPaintMark9P; N = g_vPaintMark9N; A = g_vPaintMark9A; }
		else if ( k == 10 ) { P = g_vPaintMark10P; N = g_vPaintMark10N; A = g_vPaintMark10A; }
		else if ( k == 11 ) { P = g_vPaintMark11P; N = g_vPaintMark11N; A = g_vPaintMark11A; }
		else if ( k == 12 ) { P = g_vPaintMark12P; N = g_vPaintMark12N; A = g_vPaintMark12A; }
		else if ( k == 13 ) { P = g_vPaintMark13P; N = g_vPaintMark13N; A = g_vPaintMark13A; }
		else if ( k == 14 ) { P = g_vPaintMark14P; N = g_vPaintMark14N; A = g_vPaintMark14A; }
		else { P = g_vPaintMark15P; N = g_vPaintMark15N; A = g_vPaintMark15A; }
	}

	/// Parallel scratch lines along q.x, `s` apart across q.y, each its own: there or not (`density`), where it starts
	/// and ends along the band (`u`, -1..1), how wide, how deep. Coverage; `depth` 0-1 of the line here; `side` -1..1
	/// across it (its groove's walls). A line under a pixel goes wider and fainter instead, or it shimmers.
	float PaintLines( float2 q, float u, float s, float width, float density, float wander, float seed, float px,
		out float depth, out float side )
	{
		float safeS = max( s, 1e-4 );
		float g = q.y / safeS;
		float cell = floor( g );
		float2 h = WetHash2( float2( cell, seed ) );
		float2 k = WetHash2( float2( cell + 37.0, seed + 11.0 ) );
		float o = 0.25 + 0.5 * h.x + wander * sin( q.x * ( 0.4 + h.y ) + k.x * 6.2832 );
		float dist = ( frac( g ) - o ) * safeS;

		float lw = max( width * lerp( 0.4, 1.6, k.y ), 1e-5 );
		float w = max( lw, px * 0.75 );
		float a = -1.0 + 0.8 * k.x;
		float b = 1.0 - 0.8 * h.y;
		float span = smoothstep( a, a + 0.25, u ) * ( 1.0 - smoothstep( b - 0.25, b, u ) );
		float there = WetHash1( float2( cell * 1.31, seed + 5.0 ) ) < density ? 1.0 : 0.0;

		depth = lerp( 0.35, 1.0, k.y ) * span;
		side = clamp( dist / w, -1.0, 1.0 );
		return ( 1.0 - smoothstep( w * 0.3, w, abs( dist ) ) ) * sqrt( lw / w ) * span * there;
	}

	/// One mark's share of this pixel: dmg.x the lacquer cut, .y down to the primer, .z down to the metal, .w the
	/// lacquer rubbed dull. `grooveOs` tilts the normal across a deep line (model space).
	void EvalPaintMark( float4 P, float4 N, float4 A, float3 posOs, float3 nOs, float px, inout float4 dmg, inout float3 grooveOs )
	{
		float3 n = CarSafeNormalize3( N.xyz, float3( 0.0, 0.0, 1.0 ) );
		float kind = floor( N.w );
		float seed = frac( N.w ) * 100.0;
		float force = saturate( A.w );
		float halfLen = max( length( A.xyz ), 0.05 );
		float3 side0 = abs( n.z ) < 0.9 ? cross( n, float3( 0.0, 0.0, 1.0 ) ) : cross( n, float3( 1.0, 0.0, 0.0 ) );
		float3 t = A.xyz - n * dot( A.xyz, n );
		t = CarSafeNormalize3( dot( t, t ) > 1e-6 ? t : side0, float3( 1.0, 0.0, 0.0 ) );
		float3 b = cross( n, t );
		float W = max( P.w, 0.05 );

		float3 d = posOs - P.xyz;
		float2 q = float2( dot( d, t ), dot( d, b ) );
		// on this mark's skin: near its plane and facing its way - not the panel's back, not the far side of the car.
		// Faded, not cut: a door's crease steps the skin back, and a cut drew a ruled edge along it.
		float tol = 2.0 + W;
		float here = ( 1.0 - smoothstep( tol * 0.6, tol, abs( dot( d, n ) ) ) ) * smoothstep( 0.2, 0.45, dot( nOs, n ) );
		// ragged edges: rubbed paint has no ruled outline
		float wob = WetValue( q * 0.7 + seed ) - 0.5;

		float4 m = float4( 0.0, 0.0, 0.0, 0.0 );
		float3 groove = float3( 0.0, 0.0, 0.0 );

		// the kind is the same for every pixel: a real branch, not a pixel's
		[branch]
		if ( kind > 0.5 )
		{
			// a scratch: a band along the slide, its lines running with it
			float u = q.x / halfLen;
			float env = ( 1.0 - smoothstep( 0.6, 1.0, abs( u ) + wob * 0.25 ) ) * ( 1.0 - smoothstep( 0.4, 1.0, abs( q.y / W ) + wob * 0.4 ) ) * here;

			// hairlines in the lacquer, many of them
			float dF, sF;
			float fine = PaintLines( q, u, 0.04, 0.005, 0.7, 0.03, seed, px, dF, sF ) * env;
			// fewer, wider lines, deeper as the force grows
			float dC, sC;
			float coarse = PaintLines( q, u, lerp( 0.45, 0.2, force ), lerp( 0.012, 0.04, force ), 0.6, 0.06, seed + 3.0, px, dC, sC ) * env;
			float deep = force * ( 0.4 + dC ) * lerp( 0.6, 1.0, env );

			// a hard scrape gouges the middle of the band: the paint goes in streaks along it
			float streak = WetValue( float2( q.y * 6.0, q.x * 0.25 ) + seed );
			float gouge = ( 1.0 - smoothstep( 0.15, 0.55, abs( q.y / W ) + wob * 0.3 ) ) * ( 1.0 - smoothstep( 0.5, 0.9, abs( u ) ) )
				* smoothstep( 0.5, 0.9, force ) * smoothstep( 0.35, 0.6, streak ) * here;

			m.x = max( max( fine, coarse ), gouge );
			m.y = max( coarse * smoothstep( 0.3, 0.4, deep ), gouge );
			m.z = max( coarse * smoothstep( 0.75, 0.85, deep ), gouge * smoothstep( 0.6, 0.8, streak ) * smoothstep( 0.7, 1.0, force ) );
			m.w = env * lerp( 0.2, 0.6, force );
			groove = b * sC * coarse * 0.5;
		}
		else
		{
			// a scuff: a blot where it pressed - the lacquer rubbed dull, short scratches every which way, and from a
			// hard blow the paint letting go in flakes
			float r = length( q ) / W + wob * 0.5;
			float env = ( 1.0 - smoothstep( 0.45, 1.0, r ) ) * here;
			float cut = 0.0;
			float lineDeep = 0.0;
			[unroll]
			for ( int f = 0; f < 3; f++ )
			{
				float ang = seed * 2.39 + f * 2.09;
				float2 dir = float2( cos( ang ), sin( ang ) );
				float2 qr = float2( dot( q, dir ), dot( q, float2( -dir.y, dir.x ) ) );
				float along = qr.x / 0.6 + f * 0.37;
				float dl, sl;
				float c = PaintLines( qr, frac( along ) * 2.0 - 1.0, 0.1, 0.006, 0.35, 0.05, seed + f * 13.0 + floor( along ) * 7.0, px, dl, sl ) * env;
				lineDeep = c > cut ? dl : lineDeep;
				cut = max( cut, c );
			}

			float flake = WetValue( q * 3.0 + seed * 1.7 ) * 0.65 + WetValue( q * 7.0 - seed ) * 0.35;
			float reach = env * sqrt( max( env, 0.0 ) ) * smoothstep( 0.35, 1.0, force ) * 0.6;
			float chip = 1.0 - smoothstep( reach - 0.03, reach, flake );
			float core = ( 1.0 - smoothstep( reach - 0.18, reach - 0.12, flake ) ) * smoothstep( 0.65, 1.0, force );

			m.x = max( cut, chip );
			m.y = max( cut * smoothstep( 0.45, 0.55, force * lineDeep ), chip );
			m.z = core;
			m.w = env * lerp( 0.3, 0.8, force );
		}

		dmg = max( dmg, m );
		grooveOs += groove;
	}

	//---- Contact & road dirt/mud (object-space procedural overlay) ------------------------------------------------
	// Shared SceneObject attribute contract with CarDamage.Dirt.cs: zero cost when clean (draw-uniform branch).
	float4 g_vDirtZonesA < Attribute( "DirtZonesA" ); Default4( 0, 0, 0, 0 ); >; // x=front (+X), y=rear (-X), z=left (+Y), w=right (-Y), each 0..1
	float4 g_vDirtZonesB < Attribute( "DirtZonesB" ); Default4( 0, 0, 0, 0 ); >; // x=roof (+Z), y=lower road spray, z=wetness 0..1, w=seed
	float4 g_vDirtColor  < Attribute( "DirtColor" );  Default4( 0.34, 0.27, 0.20, 1.0 ); >; // rgb linear soil/mud colour

	/// Triplanar WetValue blend in object space using pre-squared axis weights.
	float DirtTriplanarValue( float3 p, float3 w, float2 seedOff )
	{
		float nx = WetValue( p.yz + seedOff );
		float ny = WetValue( p.xz + seedOff + float2( 17.3, 9.1 ) );
		float nz = WetValue( p.xy + seedOff + float2( 31.7, 23.4 ) );
		return nx * w.x + ny * w.y + nz * w.z;
	}

	/// Object-space rally dirt/mud mask (lower road spray + directional crash/rollover smear), tonal variation,
	/// and subtle tangent-projected micro-bump in object space. Branchless; caller gates on draw-uniform zones.
	void EvalCarDirt( float3 posOs, float3 nOs, float inchesPerPixel,
		out float dirtMask, out float dirtTone, out float3 dirtBumpOs )
	{
		// Deterministic per-car noise offset from seed (bounded to avoid precision loss for large IDs).
		float seedRaw = g_vDirtZonesB.w;
		float2 seedOff = WetHash2( float2( seedRaw, seedRaw * 0.317 + 7.13 ) ) * 43.0;

		// Smooth triplanar weights from object-space normal.
		float3 nW = nOs * nOs;
		nW /= max( nW.x + nW.y + nW.z, 1e-5 );

		// Multi-scale procedural noise: broad mud blotches, airflow/slide streaks, and fine mud droplets.
		float nMacro = DirtTriplanarValue( posOs * 0.065, nW, seedOff );

		// Streaks sweep slightly upward toward the rear (-X) on flanks and follow airflow (+X/-X) on tops.
		float streakX = WetValue( float2( posOs.y * 0.18, posOs.z * 0.10 ) + seedOff + float2( 5.2, 14.7 ) );
		float streakY = WetValue( float2( posOs.x * 0.045, posOs.z * 0.24 + posOs.x * 0.05 ) + seedOff + float2( 21.4, 3.8 ) );
		float streakZ = WetValue( float2( posOs.x * 0.055, posOs.y * 0.20 ) + seedOff + float2( 11.9, 29.3 ) );
		float nStreak = streakX * nW.x + streakY * nW.y + streakZ * nW.z;

		float fineLod = 1.0 - smoothstep( 0.25, 0.85, inchesPerPixel );
		float nMid = DirtTriplanarValue( posOs * 0.36, nW, seedOff + float2( 13.1, 27.6 ) );
		float nFine = lerp( 0.5, DirtTriplanarValue( posOs * 0.88, nW, seedOff + float2( 41.3, 19.2 ) ), fineLod );
		float nSplatter = nMid * 0.55 + nFine * 0.45;

		//---- Lower road spray (g_vDirtZonesB.y) ----
		// Strongest on sills (Z=8..14), wheel-arch splash wakes (axles near X=+-49), and rear tail kick-up.
		float road = saturate( g_vDirtZonesB.y );
		float flankBias = smoothstep( 12.0, 26.0, abs( posOs.y ) );
		float dFront = ( posOs.x - 36.0 ) / 20.0;
		float dRear = ( posOs.x + 62.0 ) / 22.0;
		float frontArch = exp( -( dFront * dFront ) ) * flankBias;
		float rearArch = exp( -( dRear * dRear ) ) * flankBias;
		float wheelArc = saturate( max( frontArch, rearArch * 1.15 ) );
		float rearKick = saturate( smoothstep( 46.0, 76.0, -posOs.x ) * lerp( 0.55, 1.0, smoothstep( 0.10, 0.70, -nOs.x ) ) );
		float sprayFace = lerp( 1.0, 0.35, smoothstep( 0.45, 0.90, nOs.z ) );

		float sprayTopZ = lerp( 11.0, 24.0, road )
			+ wheelArc * lerp( 6.0, 14.0, road )
			+ rearKick * lerp( 8.0, 17.0, road );
		float zEff = posOs.z + ( nMacro - 0.5 ) * 11.0 + ( nStreak - 0.5 ) * 8.0;
		float sprayBand = 1.0 - smoothstep( 6.0, max( sprayTopZ, 8.0 ), zEff );
		float sillSolid = ( 1.0 - smoothstep( 9.0, 16.0, posOs.z + ( nMacro - 0.5 ) * 4.0 ) ) * lerp( 0.35, 0.55, nMacro );
		float sprayBody = saturate( sprayBand * lerp( 0.45, 1.25, nStreak * 0.6 + nMacro * 0.4 ) + sillSolid );

		float fleckReach = 1.0 - smoothstep( 10.0, max( sprayTopZ + 13.0, 14.0 ), posOs.z + ( nMacro - 0.5 ) * 6.0 );
		float roadFlecks = smoothstep( 0.56, 0.80, nSplatter ) * fleckReach * lerp( 0.55, 1.0, max( wheelArc, rearKick ) );
		float roadMask = saturate( max( sprayBody * smoothstep( 0.0, 0.85, road ), roadFlecks * smoothstep( 0.05, 0.70, road ) * 0.85 ) * sprayFace );

		//---- Directional contact smear (g_vDirtZonesA.xyzw + g_vDirtZonesB.x) ----
		// Weighted by facing normal and car-space position bias (beltline Z=32..35, roof Z=45..54).
		float wFront = smoothstep( 18.0, 62.0, posOs.x ) * lerp( 0.35, 1.0, smoothstep( 0.0, 0.65, nOs.x ) );
		float wRear  = smoothstep( 18.0, 62.0, -posOs.x ) * lerp( 0.35, 1.0, smoothstep( 0.0, 0.65, -nOs.x ) );
		float wLeft  = smoothstep( 8.0, 28.0, posOs.y ) * lerp( 0.30, 1.0, smoothstep( 0.0, 0.65, nOs.y ) );
		float wRight = smoothstep( 8.0, 28.0, -posOs.y ) * lerp( 0.30, 1.0, smoothstep( 0.0, 0.65, -nOs.y ) );
		float wRoof  = smoothstep( 30.0, 44.0, posOs.z )
			* lerp( 0.45, 1.0, smoothstep( 0.05, 0.70, nOs.z ) )
			* smoothstep( -0.30, 0.05, nOs.z );

		float contactDrive = max(
			max( saturate( g_vDirtZonesA.x ) * wFront, saturate( g_vDirtZonesA.y ) * wRear ),
			max( max( saturate( g_vDirtZonesA.z ) * wLeft, saturate( g_vDirtZonesA.w ) * wRight ),
				saturate( g_vDirtZonesB.x ) * wRoof )
		);

		float smearPattern = nMacro * 0.45 + nStreak * 0.35 + nSplatter * 0.20;
		float smearThresh = lerp( 0.88, 0.16, contactDrive );
		float smearBody = smoothstep( smearThresh - 0.14, smearThresh + 0.14, smearPattern ) * smoothstep( 0.0, 0.22, contactDrive );
		float smearFlecks = smoothstep( 0.60, 0.84, nSplatter ) * smoothstep( 0.05, 0.55, contactDrive ) * 0.75;
		float contactMask = saturate( max( smearBody, smearFlecks ) );

		// Combine road spray and directional contact smear smoothly.
		dirtMask = saturate( 1.0 - ( 1.0 - roadMask ) * ( 1.0 - contactMask ) );
		dirtTone = lerp( 0.86, 1.12, nMacro * 0.65 + nSplatter * 0.35 );

		// Subtle triplanar micro-bump (faded with pixel footprint to stay crisp without distant aliasing).
		float bumpFade = 1.0 - smoothstep( 0.15, 0.70, inchesPerPixel );
		float3 bumpPos = posOs * 0.55;
		float2 sx = WetValueSlope( bumpPos.yz + seedOff );
		float2 sy = WetValueSlope( bumpPos.xz + seedOff + float2( 17.3, 9.1 ) );
		float2 sz = WetValueSlope( bumpPos.xy + seedOff + float2( 31.7, 23.4 ) );
		float3 slopeOs = float3( 0.0, sx.x, sx.y ) * nW.x
			+ float3( sy.x, 0.0, sy.y ) * nW.y
			+ float3( sz.x, sz.y, 0.0 ) * nW.z;
		dirtBumpOs = ( slopeOs - nOs * dot( slopeOs, nOs ) ) * bumpFade;
	}

	[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
	{
		#if ( S_MODE_DEPTH )
			return DepthNormals::Output( float3( 0.0f, 0.0f, 1.0f ), 1.0f, 1.0f );
		#endif

		float3 vPositionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
		float3 vNormalWs = CarSafeNormalize3( i.vNormalWs, float3( 0.0, 0.0, 1.0 ) );
		float3 viewDir = CarSafeNormalize3( g_vCameraPositionWs - vPositionWs, float3( 0.0, 0.0, 1.0 ) );
		float ndotv = saturate( dot( vNormalWs, viewDir ) );

		// Pre-normalize object-space axes and normal once instead of repeating per effect.
		float3 vObjX = CarSafeNormalize3( i.vObjectXWs, float3( 1.0, 0.0, 0.0 ) );
		float3 vObjY = CarSafeNormalize3( i.vObjectYWs, float3( 0.0, 1.0, 0.0 ) );
		float3 vObjZ = CarSafeNormalize3( i.vObjectZWs, float3( 0.0, 0.0, 1.0 ) );
		float3 vNOs = CarSafeNormalize3( i.vNormalOs, float3( 0.0, 0.0, 1.0 ) );

		// the pixel's footprint in the car's inches, before any branch (derivatives need the whole quad)
		float3 posDxOs = ddx( i.vPositionOs );
		float3 posDyOs = ddy( i.vPositionOs );
		float flInchesPerPixel = max( length( posDxOs ), length( posDyOs ) );
		float3 vReceiverNormalWs = ComputeShadowReceiverNormal( i.vPositionWithOffsetWs.xyz );

		//---- Base coat ----------------------------------------------------------------------------------------
		// Per-instance colour: ModelRenderer.Tint arrives in vVertexColor - the core vertex stage writes it there
		// verbatim (vr_common_vs_code.fxc: o.vVertexColor = extraShaderData.vTint). NOT g_flTintColor: that is a
		// material PARAMETER from Material.CommonInputs, undefined here.
		float3 tint = i.vVertexColor.rgb;

		float3 baseCol = g_vPaintColor * tint;
		float3 shiftCol;
		if ( g_flTintAsBase )
		{
			shiftCol = saturate( lerp( HueRotate( baseCol, radians( g_flShiftHue ) ), float3( 1.0, 1.0, 1.0 ), g_flShiftBrighten ) );
			if ( g_bRefinedPaint )
			{
				// Hue rotation cannot colour the stock white renderer tint. Blend in the authored pearl only
				// for near-neutral tints; coloured overrides keep the hue-rotated result.
				float tintPeak = max( tint.r, max( tint.g, tint.b ) );
				float tintLow = min( tint.r, min( tint.g, tint.b ) );
				float chroma = ( tintPeak - tintLow ) / max( tintPeak, 1e-4 );
				shiftCol = lerp( g_vPaintShiftColor * tint, shiftCol, smoothstep( 0.02, 0.12, chroma ) );
			}
		}
		else
			shiftCol = g_vPaintShiftColor * tint;

		// pearlescent two-tone: face-on shows the base colour, silhouettes flip toward the shift colour
		float shiftBase = 1.0 - ndotv;
		float shift = ( shiftBase > 1e-5 ? pow( max( shiftBase, 1e-5 ), max( g_flShiftExponent, 0.01 ) ) : 0.0 ) * g_flShiftStrength;
		float3 paint = lerp( baseCol, shiftCol, shift ) * g_tColor.Sample( g_sDefault, i.vTextureCoords.xy ).rgb;

		Material base = Material::Init( i );
		base.Albedo = paint;
		base.Normal = vNormalWs;
		base.Roughness = g_flPaintRoughness;
		base.Metalness = g_flPaintMetalness;
		base.AmbientOcclusion = g_tAo.Sample( g_sDefault, i.vTextureCoords.xy ).r;
		base.TintMask = 1.0;
		base.Opacity = 1.0;
		base.Emission = float3( 0.0, 0.0, 0.0 );
		base.Transmission = 0;

		// flakes: tilted aluminium mirrors in the coat, faded out once a pixel holds more than a few of them
		float invFlakeSize = rcp( max( g_flFlakeSize, 1e-4 ) );
		float flFlakeFootprint = flInchesPerPixel * invFlakeSize;
		float flFlakeFade = 1.0 - saturate( ( flFlakeFootprint - 0.3 ) / 0.4 );
		// Derivatives (posDxOs/posDyOs) and texture samples were already evaluated above, so skipping invisible
		// sub-pixel flakes at distance avoids 3 triplanar projections + 6 hashes per pixel safely.
		[branch]
		if ( g_flFlakeDensity > 0.001 )
		{
			[branch]
			if ( g_bRefinedPaint )
			{
				if ( flFlakeFootprint < 1.25 )
				{
					float3 leanOs;
					float coverage = FilteredFlakeOs( i.vPositionOs * invFlakeSize, posDxOs * invFlakeSize, posDyOs * invFlakeSize,
						vNOs, leanOs );
					base.Normal = CarSafeNormalize3( base.Normal + ObjectToWorldDirAxes( vObjX, vObjY, vObjZ, leanOs ), vNormalWs );
					// A metallic glint, wider than the lacquer highlight; no brightening of the pigment.
					base.Roughness = lerp( base.Roughness, min( base.Roughness, 0.20 ), coverage );
					base.Metalness = lerp( base.Metalness, max( base.Metalness, 0.90 ), coverage );
				}
			}
			else if ( flFlakeFade > 0.001 )
			{
				float3 vLeanOs;
				float flFlake = FlakeOs( i.vPositionOs, vNOs, g_flFlakeSize, g_flFlakeDensity, g_flFlakeTilt, vLeanOs ) * flFlakeFade;
				base.Normal = CarSafeNormalize3( base.Normal + ObjectToWorldDirAxes( vObjX, vObjY, vObjZ, vLeanOs ) * flFlake, vNormalWs );
				base.Roughness = lerp( base.Roughness, 0.12, flFlake );
				base.Metalness = lerp( base.Metalness, 0.9, flFlake );
			}
		}

		//---- Clear lacquer ------------------------------------------------------------------------------------
		// Evaluated analytically on top of a single ShadingModelStandard::Shade call (EnvMap specular + direct
		// sun GGX) instead of invoking ShadingModelStandard::Shade a second time per pixel.
		float3 coatNormal = vNormalWs;
		float coatRough = g_flCoatRoughness;

		//---- Water: on the lacquer, never in the paint --------------------------------------------------------
		// the weather is the same for every pixel: the one branch the water gets
		[branch]
		if ( g_flWetness > 0.001 )
		{
			float flWet = saturate( g_flWetness ) * WetExposure( vNormalWs, 0.85 ) * WetSkyAccess( vPositionWs );

			// a film on varnish: a little glossier, no darker - the colour under the lacquer is sealed from it
			coatRough = lerp( coatRough, min( coatRough, 0.02 ), flWet );

			CarDrops drops = CarWaterDrops( i.vPositionOs, vNOs, flWet, g_flRainNow, g_flCarAirflowTime,
				CarWaterAirOs(), g_flDropSize, g_flDropCover, flInchesPerPixel );

			// A bead on the lacquer: its dome throws the reflection about - which is how drops on a glossy car read at
			// all - and its water is a mirror. Its rim catches the dark ground rather than the sky, which shows as the
			// colour beneath it going darker there.
			coatNormal = CarSafeNormalize3( coatNormal + ObjectToWorldDirAxes( vObjX, vObjY, vObjZ, drops.TiltOs ) * drops.Coverage, vNormalWs );
			coatRough = lerp( coatRough, 0.02, drops.Coverage );
			base.Albedo *= 1.0 - drops.Rim * drops.Coverage * g_flDropRim;
		}

		//---- Damage marks -------------------------------------------------------------------------------------
		// x: the lacquer cut, y: down to the primer, z: down to the metal, w: the lacquer rubbed dull. The count is the
		// same for every pixel, so the loop costs the compile nothing more than one mark does.
		float4 vDamage = float4( 0.0, 0.0, 0.0, 0.0 );
		float3 vGrooveOs = float3( 0.0, 0.0, 0.0 );
		[loop]
		for ( int k = 0; k < ( int )min( g_flPaintMarkCount, 16.0 ); k++ )
		{
			float4 P, N, A;
			PaintMarkSlot( k, P, N, A );
			EvalPaintMark( P, N, A, i.vPositionOs, vNOs, flInchesPerPixel, vDamage, vGrooveOs );
		}
		float flCut = vDamage.x;
		float flPrimer = vDamage.y;
		float flMetal = vDamage.z;
		float flHaze = vDamage.w;

		// rubbed or cut lacquer scatters the light: a pale haze, pale lines over the colour
		base.Albedo += g_flScratchLight * 0.2 * flHaze;
		base.Albedo = lerp( base.Albedo, base.Albedo * 0.6 + g_flScratchLight, flCut * ( 1.0 - flPrimer ) );
		base.Roughness = lerp( base.Roughness, 0.6, flCut );
		// through the colour: primer - no flake, matte
		base.Albedo = lerp( base.Albedo, g_vPrimerColor, flPrimer );
		base.Normal = CarSafeNormalize3( lerp( base.Normal, vNormalWs, flPrimer ), vNormalWs );
		base.Roughness = lerp( base.Roughness, g_flMarkRoughness, flPrimer );
		base.Metalness = lerp( base.Metalness, g_flMarkMetalness, flPrimer );
		// through the primer: bare steel, scraped bright
		base.Albedo = lerp( base.Albedo, g_vBareMetalColor, flMetal );
		base.Roughness = lerp( base.Roughness, g_flBareMetalRoughness, flMetal );
		base.Metalness = lerp( base.Metalness, 1.0, flMetal );
		// a deep line's walls: the light catches one side and not the other
		base.Normal = CarSafeNormalize3( base.Normal + ObjectToWorldDirAxes( vObjX, vObjY, vObjZ, vGrooveOs ), vNormalWs );

		// the lacquer: dull where it was rubbed, gone where it was cut through
		coatRough = lerp( coatRough, 0.35, flHaze );
		float flCoat = saturate( g_flCoatStrength * ( 1.0 - max( flCut * 0.85, flPrimer ) ) );

		//---- Contact & road dirt/mud (after paint marks, before ShadingModelStandard::Shade) ------------------
		// Zero cost when clean: gated strictly on draw-uniform dirt zone attributes.
		[branch]
		if ( max( max( g_vDirtZonesA.x, g_vDirtZonesA.y ), max( max( g_vDirtZonesA.z, g_vDirtZonesA.w ), max( g_vDirtZonesB.x, g_vDirtZonesB.y ) ) ) > 0.001 )
		{
			float dirtMask, dirtTone;
			float3 dirtBumpOs;
			EvalCarDirt( i.vPositionOs, vNOs, flInchesPerPixel, dirtMask, dirtTone, dirtBumpOs );

			float wet = saturate( g_vDirtZonesB.z );
			float3 mudColor = saturate( g_vDirtColor.rgb * lerp( 1.0, 0.58, wet ) * dirtTone );

			base.Albedo = lerp( base.Albedo, mudColor, dirtMask );
			base.Roughness = lerp( base.Roughness, lerp( 0.92, 0.42, wet ), dirtMask );
			base.Metalness = lerp( base.Metalness, 0.0, dirtMask );

			float3 dirtBumpWs = ObjectToWorldDirAxes( vObjX, vObjY, vObjZ, dirtBumpOs ) * ( dirtMask * lerp( 0.18, 0.12, wet ) );
			base.Normal = CarSafeNormalize3( base.Normal + dirtBumpWs, vNormalWs );
			coatNormal = CarSafeNormalize3( coatNormal + dirtBumpWs * 0.5, vNormalWs );

			flCoat *= ( 1.0 - dirtMask * lerp( 0.95, 0.65, wet ) );
			coatRough = lerp( coatRough, lerp( 0.55, 0.22, wet ), dirtMask );
		}

		// Single ShadingModelStandard::Shade call.
		float4 vBase = ShadingModelStandard::Shade( i, base );
		if ( ToolsVis::WantsToolsVis() || g_bWireframeMode )
			return vBase;

		// Gate clearcoat ONLY on draw-uniform g_flCoatStrength (never per-pixel flCoat) so EnvMap::From,
		// AmbientLight::From, and DirectionalLightShadow::GetVisibilityWithOffset stay wave-uniform across
		// scratch/primer edges where flCoat drops to 0 on individual pixels.
		[branch]
		if ( g_flCoatStrength <= 0.001 )
			return float4( max( vBase.rgb, 0.0 ), 1.0 );

		//---- Two layers (analytic clearcoat over shaded base) -------------------------------------------------
		// The lacquer reflects F of the light (EnvMap IBL + direct sun GGX) and passes (1 - F) to the base coat.
		// vBase already carries fog (baseLit * T + vFogLight); subtracting vFogLight leaves baseLit * T, and
		// Fog::Apply(vCoatSpec) yields vCoatSpec * T + vFogLight, so fog is applied once cleanly.
		float coatRoughClamped = clamp( coatRough, 0.02, 1.0 );
		float flCoatNdotV = saturate( dot( coatNormal, viewDir ) );
		float3 vCoatF = CalcBRDFReflectionFactor( flCoatNdotV, coatRoughClamped, 0.04 ) * flCoat;

		float3 vCoatEnv = EnvMap::From( vPositionWs, i.vPositionSs, coatNormal, float2( coatRoughClamped, coatRoughClamped ) );
		if ( dot( vCoatEnv, 1.0 ) <= 1e-5 )
			vCoatEnv = AmbientLight::From( vPositionWs, i.vPositionSs, reflect( -viewDir, coatNormal ) );
		float3 vCoatSpec = max( vCoatEnv, 0.0 ) * vCoatF * base.AmbientOcclusion;

		[branch]
		if ( g_DirectionalLightEnabled )
		{
			float3 sunDir = CarSafeNormalize3( -g_DirectionalLightDirection.xyz, float3( 0.0, 0.0, 1.0 ) );
			// Wave-uniform shadow & modulator fetch using pre-branch vReceiverNormalWs (no derivatives or WaveActive ops inside per-pixel branch).
			float sunVis = DirectionalLightShadow::GetVisibilityWithOffset( i.vPositionWithOffsetWs.xyz, vReceiverNormalWs, i.vPositionSs );
			float coatNdotL = saturate( dot( coatNormal, sunDir ) );
			if ( coatNdotL > 1e-4 && flCoat > 0.001 )
			{
				float3 sunColor = g_DirectionalLightColor.rgb;
				[branch]
				if ( LightModulators::Active() )
					sunColor *= LightModulators::EvaluateSun( vPositionWs, sunDir );

				float3 H = CarSafeNormalize3( sunDir + viewDir, coatNormal );
				float NdotH = saturate( dot( coatNormal, H ) );
				float VdotH = saturate( dot( viewDir, H ) );
				float a = coatRoughClamped * coatRoughClamped;
				float a2 = max( a * a, 1e-6 );
				float dDenom = NdotH * NdotH * ( a2 - 1.0 ) + 1.0;
				float D = a2 / max( 3.14159265 * dDenom * dDenom, 1e-6 );
				float visV = coatNdotL * sqrt( max( flCoatNdotV * flCoatNdotV * ( 1.0 - a2 ) + a2, 1e-6 ) );
				float visL = flCoatNdotV * sqrt( max( coatNdotL * coatNdotL * ( 1.0 - a2 ) + a2, 1e-6 ) );
				float Vis = 0.5 / max( visV + visL, 1e-5 );
				float omv = 1.0 - VdotH;
				float omv2 = omv * omv;
				float Fsun = 0.04 + 0.96 * ( omv2 * omv2 * omv );
				vCoatSpec += max( sunColor, 0.0 ) * saturate( sunVis ) * ( D * Vis * Fsun * coatNdotL * flCoat );
			}
		}

		float3 vColor;
		if ( g_bFogEnabled )
		{
			float3 vFogLight = Fog::Apply( vPositionWs, i.vPositionSs.xy, float3( 0.0, 0.0, 0.0 ) );
			float3 vFoggedCoat = Fog::Apply( vPositionWs, i.vPositionSs.xy, vCoatSpec );
			vColor = max( vBase.rgb - vFogLight, 0.0 ) * ( 1.0 - vCoatF ) + vFoggedCoat;
		}
		else
		{
			vColor = max( vBase.rgb, 0.0 ) * ( 1.0 - vCoatF ) + vCoatSpec;
		}

		vColor = any( isnan( vColor ) ) || any( isinf( vColor ) ) ? max( vBase.rgb, 0.0 ) : max( vColor, 0.0 );
		return float4( vColor, 1.0 );
	}
#endif // PS
