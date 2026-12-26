//=========================================================================================================
// Morphological anti-aliasing in the SMAA 1x mould, driven by SmaaAntiAliasing.cs.
//
// Purely spatial three-pass AA (no history buffer, no reprojection, no motion vectors) with fixed cost
// independent of scene light count:
//   - Pass 0: luma edge detection with local contrast adaptation
//   - Pass 1: horizontal/vertical edge span search and analytic trapezoid coverage (table-free)
//   - Pass 2: 0.75-capped neighborhood blend
//=========================================================================================================
// HEADER: Description = "Morphological AA (SMAA 1x style, table-free)";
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

    Texture2D g_tColor   < Attribute( "ColorBuffer" ); SrgbRead( true ); >;
    Texture2D g_tEdges   < Attribute( "EdgesTex" );    SrgbRead( false ); >;
    Texture2D g_tWeights < Attribute( "WeightsTex" );  SrgbRead( false ); >;

    int   g_nPass       < Attribute( "Pass" );      Default( 0 ); >;

    // Luma difference between neighbours that counts as an edge (0.05-0.12 is the usable band).
    float g_flThreshold < Attribute( "Threshold" ); Default( 0.08f ); >;

    // Rejects edges whose contrast is small relative to the strongest neighbouring contrast.
    float g_flLocalContrast < Attribute( "LocalContrast" ); Default( 2.0f ); >;

    // Maximum pixels walked along an edge during span search.
    int   g_nSearchSteps < Attribute( "SearchSteps" ); Default( 12 ); >;

    // Diagnostics: 1 = edge mask, 2 = blend weights, 3 = pixel delta (x8).
    int   g_nDebugView  < Attribute( "DebugView" );  Default( 0 ); >;

    float Luma( float3 c ) { return dot( c, float3( 0.2126f, 0.7152f, 0.0722f ) ); }
    float LumaAt( int2 p ) { return Luma( g_tColor.Load( int3( clamp( p, int2( 0, 0 ), int2( g_vRenderTargetSize ) - 1 ), 0 ) ).rgb ); }

    // ---------------------------------------------------------------- pass 0: edge detection
    // .x = vertical edge on LEFT boundary, .y = horizontal edge on TOP boundary.
    float2 DetectEdges( int2 p )
    {
        float l  = LumaAt( p );
        float ll = LumaAt( p + int2( -1,  0 ) );
        float lt = LumaAt( p + int2(  0, -1 ) );

        float2 delta = abs( l - float2( ll, lt ) );
        float2 edges = step( g_flThreshold, delta );

        if ( dot( edges, 1.0f ) == 0.0f )
            return 0.0f;

        float lr = LumaAt( p + int2(  1,  0 ) );
        float lb = LumaAt( p + int2(  0,  1 ) );
        float lll = LumaAt( p + int2( -2,  0 ) );
        float ltt = LumaAt( p + int2(  0, -2 ) );

        float maxDelta = max( max( abs( l - lr ), abs( l - lb ) ),
                              max( abs( ll - lll ), abs( lt - ltt ) ) );
        maxDelta = max( maxDelta, max( delta.x, delta.y ) );

        edges *= step( maxDelta / g_flLocalContrast, delta );
        return edges;
    }

    // ---------------------------------------------------------------- span search
    float SearchSpan( int2 p, int2 dir, int chan )
    {
        int steps = clamp( g_nSearchSteps, 1, 64 );
        for ( int i = 1; i <= steps; i++ )
        {
            int2 s = p + dir * i;
            float e = g_tEdges.Load( int3( clamp( s, int2( 0, 0 ), int2( g_vRenderTargetSize ) - 1 ), 0 ) )[chan];
            if ( e < 0.5f )
                return (float)( i - 1 );
        }
        return (float)steps;
    }

    float EndTurn( int2 endPixel, int2 perpOffset, int chan )
    {
        int2 sz = int2( g_vRenderTargetSize ) - 1;
        float a = g_tEdges.Load( int3( clamp( endPixel, int2( 0, 0 ), sz ), 0 ) )[chan];
        float b = g_tEdges.Load( int3( clamp( endPixel + perpOffset, int2( 0, 0 ), sz ), 0 ) )[chan];
        return a > 0.5f ? 1.0f : ( b > 0.5f ? -1.0f : 0.0f );
    }

    float Coverage( float d1, float d2, float t1, float t2 )
    {
        float len = d1 + d2 + 1.0f;
        if ( len <= 1.0f || ( t1 == 0.0f && t2 == 0.0f ) )
            return 0.0f;

        if ( t1 == 0.0f || t2 == 0.0f )
        {
            float d = ( t1 == 0.0f ) ? d2 : d1;
            return 0.5f * ( 2.0f * d + 1.0f ) / ( 2.0f * len );
        }

        float half = len * 0.5f;
        float d = min( d1, d2 );

        float area = 0.5f * ( 2.0f * d + 1.0f ) / ( 2.0f * half );
        area = min( area, 0.5f );

        return ( t1 * t2 > 0.0f ) ? area : area * ( 1.0f - d / half );
    }

    // ---------------------------------------------------------------- pass 1: blend weights
    float4 BlendWeights( int2 p )
    {
        int2 sz = int2( g_vRenderTargetSize ) - 1;
        float4 w = 0.0f;

        float2 e     = g_tEdges.Load( int3( clamp( p, int2( 0, 0 ), sz ), 0 ) ).xy;
        float  eBelow = g_tEdges.Load( int3( clamp( p + int2( 0, 1 ), int2( 0, 0 ), sz ), 0 ) ).y;
        float  eRight = g_tEdges.Load( int3( clamp( p + int2( 1, 0 ), int2( 0, 0 ), sz ), 0 ) ).x;

        if ( e.y > 0.5f )
        {
            float d1 = SearchSpan( p, int2( -1, 0 ), 1 );
            float d2 = SearchSpan( p, int2(  1, 0 ), 1 );
            float t1 = EndTurn( p + int2( -(int)d1 - 1, 0 ), int2( 0, -1 ), 0 );
            float t2 = EndTurn( p + int2(  (int)d2 + 1, 0 ), int2( 0, -1 ), 0 );
            w.x = Coverage( d1, d2, t1, t2 );
        }

        if ( eBelow > 0.5f )
        {
            int2 q = p + int2( 0, 1 );
            float d1 = SearchSpan( q, int2( -1, 0 ), 1 );
            float d2 = SearchSpan( q, int2(  1, 0 ), 1 );
            float t1 = EndTurn( q + int2( -(int)d1 - 1, 0 ), int2( 0, -1 ), 0 );
            float t2 = EndTurn( q + int2(  (int)d2 + 1, 0 ), int2( 0, -1 ), 0 );
            w.y = Coverage( d1, d2, t1, t2 );
        }

        if ( e.x > 0.5f )
        {
            float d1 = SearchSpan( p, int2( 0, -1 ), 0 );
            float d2 = SearchSpan( p, int2( 0,  1 ), 0 );
            float t1 = EndTurn( p + int2( 0, -(int)d1 - 1 ), int2( -1, 0 ), 1 );
            float t2 = EndTurn( p + int2( 0,  (int)d2 + 1 ), int2( -1, 0 ), 1 );
            w.z = Coverage( d1, d2, t1, t2 );
        }

        if ( eRight > 0.5f )
        {
            int2 q = p + int2( 1, 0 );
            float d1 = SearchSpan( q, int2( 0, -1 ), 0 );
            float d2 = SearchSpan( q, int2( 0,  1 ), 0 );
            float t1 = EndTurn( q + int2( 0, -(int)d1 - 1 ), int2( -1, 0 ), 1 );
            float t2 = EndTurn( q + int2( 0,  (int)d2 + 1 ), int2( -1, 0 ), 1 );
            w.w = Coverage( d1, d2, t1, t2 );
        }

        return saturate( w );
    }

    [shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
    {
        int2 p = int2( i.vPositionSs.xy );

        if ( g_nPass == 0 )
            return float4( DetectEdges( p ), 0.0f, 1.0f );

        if ( g_nPass == 1 )
            return BlendWeights( p );

        // ---------------------------------------------------------------- pass 2: neighbourhood blend
        int2 sz = int2( g_vRenderTargetSize ) - 1;
        float4 w = g_tWeights.Load( int3( clamp( p, int2( 0, 0 ), sz ), 0 ) );
        float3 c = g_tColor.Load( int3( clamp( p, int2( 0, 0 ), sz ), 0 ) ).rgb;

        if ( g_nDebugView == 1 )
            return float4( g_tEdges.Load( int3( clamp( p, int2( 0, 0 ), sz ), 0 ) ).xy, 0.0f, 1.0f );
        if ( g_nDebugView == 2 )
            return float4( w.xyz, 1.0f );

        float sum = w.x + w.y + w.z + w.w;
        if ( sum <= 0.0005f )
            return float4( c, 1.0f );

        float scale = min( 1.0f, 0.75f / max( sum, 1e-5f ) );
        w *= scale;
        sum *= scale;

        float3 above = g_tColor.Load( int3( clamp( p + int2( 0, -1 ), int2( 0, 0 ), sz ), 0 ) ).rgb;
        float3 below = g_tColor.Load( int3( clamp( p + int2( 0,  1 ), int2( 0, 0 ), sz ), 0 ) ).rgb;
        float3 left  = g_tColor.Load( int3( clamp( p + int2( -1, 0 ), int2( 0, 0 ), sz ), 0 ) ).rgb;
        float3 right = g_tColor.Load( int3( clamp( p + int2(  1, 0 ), int2( 0, 0 ), sz ), 0 ) ).rgb;

        float3 outRgb = c * ( 1.0f - sum ) + above * w.x + below * w.y + left * w.z + right * w.w;

        if ( g_nDebugView == 3 )
            return float4( abs( outRgb - c ) * 8.0f, 1.0f );

        return float4( outRgb, 1.0f );
    }
#endif // PS
