//=========================================================================================================
// One ball of tyre smoke - volumetric 3D mesh particle with directional lighting.
//
// WHY A BALL. Rendering each puff as real 3D spherical geometry gives a smooth normal per pixel,
// A ball has a normal per pixel, so it has a lit side, a shadowed side, and Mie forward scattering
// when backlit by headlights or streetlamps.
//=========================================================================================================
// HEADER: Description = "Volumetric tyre smoke puff with Mie forward scattering, age cooling, and soft depth fading";
// HEADER: Version = 1;

#include "sbox/pass.slangh"

Mode( Forward );

#include "sbox/features.slangh"
#include "sbox/shared.slangh"

struct VertexInput
{
	#include "sbox/common_vertex_input.slangh"
};

struct PixelInput
{
	#include "sbox/common_pixel_input.slangh"
};

#if ( PROGRAM == VFX_PROGRAM_VS )
	#include "sbox/vertex.slangh"

	[shader( "vertex" )] PixelInput MainVs( VS_INPUT i )
	{
		PixelInput o = ProcessVertex( i );
		return FinalizeVertex( o );
	}
#endif // VS

#if ( PROGRAM == VFX_PROGRAM_PS )
	#define S_TRANSLUCENT 1
	#define S_ALPHA_TEST 0

	#include "sbox/pixel.slangh"
	#include "sbox/classes/depth.slangh"
	#include "sbox/classes/light.slangh"

	RenderState( CullMode, BACK );

	/// Opacity looking straight through the middle of a puff.
	float g_flDensity < Attribute( "SmokeDensity" ); Default( 0.42f ); Range( 0.0f, 2.0f ); UiGroup( "Smoke,10/10" ); >;

	/// How sharply opacity falls off toward the silhouette rim.
	float g_flRimSoften < Attribute( "SmokeRimSoften" ); Default( 1.35f ); Range( 0.5f, 3.0f ); UiGroup( "Smoke,10/20" ); >;

	/// Base colour of the smoke when fresh (hot friction vapor).
	float3 g_vSmokeTint < Attribute( "SmokeTintColor" ); Default3( 0.84f, 0.83f, 0.82f ); UiGroup( "Smoke,10/30" ); >;

	/// Cooled tone as smoke ages and disperses.
	float3 g_vSmokeCooled < Attribute( "SmokeCooledColor" ); Default3( 0.48f, 0.44f, 0.40f ); UiGroup( "Smoke,10/40" ); >;

	/// Distance from the eye at which a puff is at full strength. Closer than this it fades out.
	float g_flNearFadeFar < Attribute( "SmokeNearFadeFar" ); Default( 240.0f ); >;

	/// Distance at which a puff has faded to nothing.
	float g_flNearFadeNear < Attribute( "SmokeNearFadeNear" ); Default( 60.0f ); >;

	/// Alpha below which a pixel is thrown away rather than blended.
	float g_flClip < Attribute( "SmokeClip" ); Default( 0.008f ); >;

	/// Light the smoke never loses in shadow.
	float3 g_vSmokeAmbient < Attribute( "SmokeAmbient" ); Default3( 0.20f, 0.22f, 0.25f ); >;

	/// How far a light wraps past the terminator.
	float g_flWrap < Attribute( "SmokeWrap" ); Default( 0.28f ); >;

	/// Ceiling on how many lights one smoke pixel evaluates.
	float g_flMaxLights < Attribute( "SmokeMaxLights" ); Default( 4.0f ); >;

	/// Forward scattering intensity when backlit by headlights or streetlights.
	float g_flForwardScatter < Attribute( "SmokeForwardScatter" ); Default( 0.70f ); Range( 0.0f, 2.0f ); UiGroup( "Smoke,10/50" ); >;

	/// Soft depth feather distance in world units against scene geometry.
	float g_flDepthFeather < Attribute( "SmokeDepthFeather" ); Default( 20.0f ); Range( 1.0f, 60.0f ); UiGroup( "Smoke,10/60" ); >;

	[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
	{
		float3 normalWs = normalize( i.vNormalWs.xyz );
		float3 positionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;

		float3 toEye = g_vCameraPositionWs - positionWs;
		float eyeDist = length( toEye );
		float3 viewWs = toEye / max( eyeDist, 1e-4f );

		// Volume depth through sphere: maximum at center, falling to zero at silhouette rim
		float through = saturate( dot( normalWs, viewWs ) );

		// Particle vertex color (rgb) and normalized life alpha (a = 1.0 at spawn -> 0.0 at death)
		float4 particle = i.vVertexColor;
		float age = 1.0f - saturate( particle.a );

		// Color shift over life: hot fresh vapor -> cooled dispersed rubber smoke
		float3 baseColor = lerp( g_vSmokeTint, g_vSmokeCooled, saturate( age * 1.5f ) ) * particle.rgb;

		// Multi-light diffuse + Mie forward scattering evaluation
		uint lightCount = min( Light::Count( i.vPositionSs ), (uint)g_flMaxLights );
		float3 lit = g_vSmokeAmbient;

		for ( uint l = 0; l < lightCount; l++ )
		{
			Light light = Light::From( positionWs, i.vPositionSs, l );

			// Wrapped Lambertian diffuse
			float ndotl = dot( normalWs, light.Direction );
			float wrapped = saturate( ( ndotl + g_flWrap ) / ( 1.0f + g_flWrap ) );

			// Forward Mie scattering (backlighting surge when looking towards light source through smoke)
			float vdotl = dot( -viewWs, light.Direction );
			float forwardScatter = pow( saturate( vdotl * 0.5f + 0.5f ), 3.5f ) * g_flForwardScatter;

			float lightScatter = wrapped + forwardScatter;

			lit += light.Color * light.Attenuation * light.Visibility * lightScatter;
		}

		float alpha = pow( through, g_flRimSoften ) * g_flDensity * particle.a;

		// Camera near fade
		alpha *= smoothstep( g_flNearFadeNear, g_flNearFadeFar, eyeDist );

		// Soft depth intersection with ground geometry
		#if S_TRANSLUCENT
		float sceneDepth = Depth::GetLinear( i.vPositionSs.xy );
		float particleDepth = eyeDist;
		if ( sceneDepth > 0.0f && g_flDepthFeather > 0.1f )
		{
			float depthDiff = max( 0.0f, sceneDepth - particleDepth );
			alpha *= saturate( depthDiff / g_flDepthFeather );
		}
		#endif

		clip( alpha - g_flClip );

		return float4( baseColor * lit, alpha );
	}
#endif // PS
