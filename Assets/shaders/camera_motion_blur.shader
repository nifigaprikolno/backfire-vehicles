//=========================================================================================================
// Camera motion blur, driven by CameraMotionBlur.cs.
//
// Velocity comes from the engine's Motion helper, which reprojects each pixel's world position through
// the previous frame's view-projection (plus per-object motion when enabled). For a racing camera the
// dominant screen motion is the static world flowing past, and depth reprojection handles that cleanly.
//
// NearFade fades blur out on the nearest slice of depth where the player's own car sits, preventing
// camera reprojection from smearing a vehicle moving with the camera.
//=========================================================================================================
// HEADER: Description = "Camera motion blur (reprojected, near-field guarded)";
// HEADER: DevShader = true;

#include "sbox/pass.slangh"

Mode( Default );
Mode( Forward );

#include "sbox/post/shared.slangh"

struct VertexInput
{
    float3 vPositionOs : POSITION < Semantic( PosXyz ); >;
    float2 vTexCoord : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
    float2 uv : TEXCOORD0;

    #if ( PROGRAM == VFX_PROGRAM_VS )
        float4 vPositionPs : SV_Position;
    #endif

    #if ( ( PROGRAM == VFX_PROGRAM_PS ) )
        float4 vPositionSs : SV_Position;
    #endif
};

#if ( PROGRAM == VFX_PROGRAM_VS )
    [shader( "vertex" )] PixelInput MainVs( VertexInput i )
    {
        PixelInput o;
        o.vPositionPs = float4( i.vPositionOs.xy, 0.0f, 1.0f );
        o.uv = i.vTexCoord;
        return o;
    }
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
    #include "sbox/post/common.slangh"
    #include "sbox/classes/depth.slangh"
    #include "sbox/classes/motion.slangh"

    Texture2D g_tColor < Attribute( "ColorBuffer" ); SrgbRead( true ); >;

    // Multiplier on reprojected pixel travel.
    float g_flStrength  < Attribute( "Strength" );   Default( 0.5f ); >;

    // Hard ceiling on smear length in pixels. Without it a fast pan drags the whole frame into paste.
    float g_flMaxBlur   < Attribute( "MaxBlur" );    Default( 24.0f ); >;

    int   g_nSamples    < Attribute( "Samples" );    Default( 8 ); >;

    // Depth (world units) below which blur is faded out - the player's own car sits here.
    float g_flNearFade  < Attribute( "NearFade" );   Default( 400.0f ); >;

    // 1 = show the velocity magnitude instead of the frame.
    int   g_nDebugView  < Attribute( "DebugView" );  Default( 0 ); >;

    [shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
    {
        float2 pix = i.vPositionSs.xy;
        int2 ipix = int2( pix );
        int2 hi = int2( g_vRenderTargetSize ) - 1;

        float3 here = g_tColor.Load( int3( clamp( ipix, int2( 0, 0 ), hi ), 0 ) ).rgb;

        float sceneZ = Depth::GetLinear( pix );
        if ( sceneZ > 200000.0f )
            return float4( here, 1.0f );            // sky: nothing meaningful to reproject

        // Where this pixel was last frame, from its world position through the previous view-projection.
        float2 prev = Motion::Get( pix ).xy;
        float2 velocity = ( pix - prev ) * g_flStrength;

        float len = length( velocity );
        if ( len > g_flMaxBlur )
            velocity *= g_flMaxBlur / len;

        // Fade the near field. Squared so the car's own body stays clear while the road immediately
        // behind it still picks up motion.
        float near = saturate( sceneZ / max( 1.0f, g_flNearFade ) );
        velocity *= near * near;

        if ( g_nDebugView == 1 )
            return float4( saturate( length( velocity ) / max( 1.0f, g_flMaxBlur ) ).xxx, 1.0f );

        if ( length( velocity ) < 0.5f )
            return float4( here, 1.0f );

        int samples = clamp( g_nSamples, 2, 32 );
        float3 sum = here;

        // Sample backwards along travel only so bright objects trail behind rather than glowing ahead.
        for ( int s = 1; s < samples; s++ )
        {
            float t = (float)s / (float)( samples - 1 );
            int2 sp = clamp( int2( pix - velocity * t ), int2( 0, 0 ), hi );
            sum += g_tColor.Load( int3( sp, 0 ) ).rgb;
        }

        return float4( sum / (float)samples, 1.0f );
    }
#endif // PS
