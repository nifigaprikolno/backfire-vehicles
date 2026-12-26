//=========================================================================================================
// Localised rotational (tangential) motion blur for spinning car wheels. Each wheel is described by a
// screen-space disc (centre + radius in pixels) and a 0..1 spin amount; inside that disc the frame is
// smeared ALONG the tangent (perpendicular to the radius), which reads as the wheel spokes blurring into
// a disc. Everything outside the wheel discs passes through untouched. Driven by WheelMotionBlur.cs.
//=========================================================================================================
// HEADER: Description = "Per-wheel rotational motion blur";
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

    Texture2D g_tColorBuffer < Attribute( "ColorBuffer" ); SrgbRead( true ); >;

    // Each wheel: xy = centre in normalised screen UV, z = radius as a fraction of screen height,
    // w = spin amount 0..1 (0 = no blur). Kept resolution-independent, converted to pixels below.
    float4 g_vWheel0 < Attribute( "Wheel0" ); Default4( 0, 0, 0, 0 ); >;
    float4 g_vWheel1 < Attribute( "Wheel1" ); Default4( 0, 0, 0, 0 ); >;
    float4 g_vWheel2 < Attribute( "Wheel2" ); Default4( 0, 0, 0, 0 ); >;
    float4 g_vWheel3 < Attribute( "Wheel3" ); Default4( 0, 0, 0, 0 ); >;

    float g_flWheelBlurScale < Attribute( "WheelBlurScale" ); Default( 1.4f ); >;

    #define WHEEL_SAMPLES 10

    float3 BlurWheel( float4 w, float2 fragPx, float2 rtSize, float3 color )
    {
        float radius = w.z * rtSize.y;          // fraction-of-height -> pixels
        if ( w.w <= 0.001f || radius < 1.0f )
            return color;

        float2 centerPx = w.xy * rtSize;        // normalised UV -> pixels
        float2 d = fragPx - centerPx;
        float dist = length( d );

        // Outside the disc, or right at the hub (tangent undefined) -> leave the pixel alone.
        if ( dist >= radius || dist < 1.0f )
            return color;

        // Tangent = perpendicular to the radius, so we smear the way the rim actually travels.
        float2 tangent = normalize( float2( -d.y, d.x ) );

        // A point at radius r sweeps an arc proportional to r, so the smear grows toward the rim and
        // vanishes at the hub - exactly how a real spinning wheel blurs.
        float maxOff = w.w * dist * g_flWheelBlurScale;

        float3 sum = 0.0f;
        [unroll]
        for ( int s = 0; s < WHEEL_SAMPLES; s++ )
        {
            float t = ( (float)s / ( WHEEL_SAMPLES - 1.0f ) ) * 2.0f - 1.0f; // -1..1 across the arc
            float2 suv = ( fragPx + tangent * ( t * maxOff ) ) / rtSize;
            sum += g_tColorBuffer.SampleLevel( g_sBilinearMirror, suv, 0 ).rgb;
        }
        sum /= (float)WHEEL_SAMPLES;

        // Soft edge so the disc doesn't cut a hard circle into the background around the tyre.
        float mask = 1.0f - smoothstep( radius * 0.55f, radius, dist );
        return lerp( color, sum, mask );
    }

    [shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
    {
        float2 fragPx = i.vPositionSs.xy;
        float2 uv = fragPx / g_vRenderTargetSize;

        float3 color = g_tColorBuffer.SampleLevel( g_sBilinearMirror, uv, 0 ).rgb;

        color = BlurWheel( g_vWheel0, fragPx, g_vRenderTargetSize, color );
        color = BlurWheel( g_vWheel1, fragPx, g_vRenderTargetSize, color );
        color = BlurWheel( g_vWheel2, fragPx, g_vRenderTargetSize, color );
        color = BlurWheel( g_vWheel3, fragPx, g_vRenderTargetSize, color );

        return float4( color, 1.0f );
    }
#endif // PS
