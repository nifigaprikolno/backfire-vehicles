//=========================================================================================================
// Frame copy: the grabbed frame into a target of its own, as it is (CarGlassBehind.cs). The car glass's drops read
// it - the engine's frame-buffer copy and a grab kept for later both came back with the Bloom's blocks in them.
// Condensation only: box downsample, then a separable Gaussian in linear HDR at quarter resolution.
//=========================================================================================================

#include "sbox/pass.slangh"

Mode( Forward );

    #include "sbox/post/shared.slangh"

struct VertexInput
{
    float3 vPositionOs  : POSITION < Semantic( PosXyz ); >;
    float2 vTexCoord    : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
    float2 vTexCoord : TEXCOORD0;

    #if ( PROGRAM == VFX_PROGRAM_VS )
        float4 vPositionPs : SV_Position;
    #endif

    #if ( PROGRAM == VFX_PROGRAM_PS )
        float4 vPositionSs : SV_Position;
    #endif
};

#if ( PROGRAM == VFX_PROGRAM_VS )
    [shader( "vertex" )] PixelInput MainVs( VertexInput i )
    {
        PixelInput o;
        o.vPositionPs = float4( i.vPositionOs.xy, 0.0f, 1.0f );
        o.vTexCoord = i.vTexCoord;
        return o;
    }

#endif // VS

#if ( PROGRAM == VFX_PROGRAM_PS )
    #include "sbox/post/common.slangh"

    Texture2D g_tColorBuffer < Attribute( "ColorBuffer" ); SrgbRead( true ); >;

    Texture2D g_tSpcGlassFilterInput < Attribute( "SpcGlassFilterInput" ); SrgbRead( false ); >;
    float g_flSpcGlassFilterMode < Attribute( "SpcGlassFilterMode" ); Default( 0.0 ); >;
    float2 g_vSpcGlassFilterAxis < Attribute( "SpcGlassFilterAxis" ); Default2( 0.0, 0.0 ); >;

    float3 FilterSample( float2 uv )
    {
        return g_tSpcGlassFilterInput.SampleLevel( g_sBilinearClamp, uv, 0 ).rgb;
    }

    float3 GaussianPair( float2 uv, float2 axis, float offset, float weight )
    {
        return weight * ( FilterSample( uv - axis * offset ) + FilterSample( uv + axis * offset ) );
    }

    [shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
    {
        float2 uv = i.vTexCoord;
        float2 axis = g_vSpcGlassFilterAxis;
        if ( g_flSpcGlassFilterMode > 1.5 )
        {
            // Gaussian sigma = 4.5 texels, truncated at +/-10. Each bilinear read folds two neighbours.
            static const float GaussianCenter = 0.090405884;
            float3 blurred = GaussianCenter * FilterSample( uv );
            blurred += GaussianPair( uv, axis, 1.481489944, 0.170104654 );
            blurred += GaussianPair( uv, axis, 3.456897372, 0.133292254 );
            blurred += GaussianPair( uv, axis, 5.432513128, 0.085932583 );
            blurred += GaussianPair( uv, axis, 7.408451530, 0.045578881 );
            blurred += GaussianPair( uv, axis, 9.384820808, 0.019888686 );
            return float4( blurred, 1.0 );
        }
        if ( g_flSpcGlassFilterMode > 0.5 )
        {
            // At 4:1, four bilinear taps cover the 4x4 source footprint before filtering.
            float2 crossAxis = float2( axis.x, -axis.y );
            return float4( 0.25 * ( FilterSample( uv - axis ) + FilterSample( uv + axis )
                + FilterSample( uv - crossAxis ) + FilterSample( uv + crossAxis ) ), 1.0 );
        }
        return float4( g_tColorBuffer.SampleLevel( g_sBilinearMirror, uv, 0 ).rgb, 1.0 );
    }

#endif // PS

