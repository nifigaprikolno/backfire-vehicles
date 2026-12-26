//=========================================================================================================
// Light trails: long-exposure style streaks from bright light sources. Two passes driven by
// LightTrails.cs: pass 0 accumulates the current frame's bright pixels into a persistent buffer that
// decays over time; pass 1 composites the accumulated trails additively over the frame. Headlights,
// taillights, neon and street lights smear into arcade-racer light streaks as they move across the screen.
//=========================================================================================================
// HEADER: Description = "Light trails (temporal bright-pass accumulation)";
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
    // Scene depth, used to hide flares behind geometry. Include-guarded, so pulling it in directly is
    // safe even where the backend already provides it.
    #include "sbox/classes/depth.slangh"

    Texture2D g_tColorBuffer < Attribute( "ColorBuffer" ); SrgbRead( true ); >;
    Texture2D g_tAccum       < Attribute( "AccumBuffer" ); SrgbRead( false ); >;

    // Flare list built on the CPU by LightFlares.cs. Row 0: (u, v, radiusUv, intensity).
    // Row 1: (r, g, b, unused). Read with Load() - point sampled, no filtering wanted.
    Texture2D g_tFlares      < Attribute( "FlareData" );  SrgbRead( false ); >;

    int   g_nFlareCount  < Attribute( "FlareCount" );  Default( 0 ); >;

    // 0 = accumulate a brightness threshold of the whole frame (legacy), 1 = accumulate ONLY the
    // flare list. Mode 1 is what makes lamps streak while bright tarmac and clipped paint do not.
    int   g_nTrailSource < Attribute( "TrailSource" ); Default( 0 ); >;

    int   g_nPass       < Attribute( "Pass" );       Default( 0 ); >;
    float g_flThreshold < Attribute( "Threshold" );  Default( 0.80f ); >; // яркость, с которой пиксель считается источником света
    float g_flDecay     < Attribute( "Decay" );      Default( 0.90f ); >; // множитель затухания за кадр (задаётся из C# по dt)
    float g_flStrength  < Attribute( "Strength" );   Default( 0.85f ); >; // вклад шлейфа в кадр

    // The HEAD - the flare on this frame - is drawn straight into the composite on top of the trail, so
    // the source can be bright while the tail behind it stays dim. Sharing one value made them
    // inseparable: anything that lit the source lit the whole streak with it.
    float g_flHeadGain  < Attribute( "HeadGain" );   Default( 0.0f ); >;

    // Diagnostic views (0 = off). 1 shows the accumulation buffer raw, 2 shows a bright-pass computed
    // inline from the LIVE frame in pass 1 - where ColorBuffer is known good because the scene renders.
    // Comparing the two isolates whether pass 0's grab survives its SetRenderTarget.
    int   g_nDebugView  < Attribute( "DebugView" );  Default( 0 ); >;

    // How much nearer than a lamp the scene has to be before it counts as hiding it. The lamp's own
    // housing sits within a few tens of units of the emitter, so a strict test would let a fixture
    // occlude its own glow.
    float g_flOcclusionBias < Attribute( "OcclusionBias" ); Default( 80.0f ); >;

    // How far BEHIND a lamp the scene has to sit before its glint counts at full strength. 0 disables it.
    //
    // The bias above cannot do this job. It asks "is anything in FRONT of the lamp", and for a car's own
    // tail lamp the answer is no - the bodywork around it sits at essentially the lamp's own depth, well
    // inside 80 units - so the glint passed the test and painted a round blob straight onto the paint of
    // the car in front. What separates that from a floodlight against the sky is not what is in front of
    // the lamp but how much OPEN SPACE is behind it, so that is what this measures.
    float g_flSurfaceFade   < Attribute( "SurfaceFade" );   Default( 0.0f ); >;

    // Glint for every light on the CPU-built list, evaluated at this pixel. A tight exponential core
    // gives the hot centre, a wider linear falloff gives the halo around it. Circles are kept round by
    // correcting x for the aspect ratio - uv is 0..1 on both axes but the screen is not square.
    float3 SampleFlares( float2 uv, float2 screenPos )
    {
        float aspect = g_vRenderTargetSize.x / max( 1.0f, g_vRenderTargetSize.y );
        float3 sum = 0.0f;

        // ONE depth fetch for the whole pixel - every flare is tested against the same scene surface,
        // so sampling inside the loop would just repeat the same read.
        float sceneZ = Depth::GetLinear( screenPos );

        for ( int k = 0; k < g_nFlareCount; k++ )
        {
            // Load the PLACEMENT only, reject, and fetch the colour just for the few flares this pixel
            // is actually inside. Fetching both up front cost a texture read per light per pixel for
            // lights the pixel was nowhere near - and a pixel is outside almost every flare.
            float4 place = g_tFlares.Load( int3( k, 0, 0 ) );

            float2 d = uv - place.xy;
            d.x *= aspect;

            float r = length( d ) / max( 1e-5f, place.z );
            if ( r > 1.0f )
                continue;

            // Row 1 carries (r, g, b, view-space depth of the lamp).
            float4 colour = g_tFlares.Load( int3( k, 1, 0 ) );

            // OCCLUSION AGAINST SCENE DEPTH. This replaces a CPU raycast that could only ever hit
            // PHYSICS geometry - and the map's trees are a ModelRenderer with no collider at all
            // (visual-only foliage meshes have no collider), so leaves and branches occluded
            // nothing and lamps shone straight through canopies. Depth has no such blind spot:
            // anything that writes depth, alpha-tested leaves included, hides the flare behind it,
            // and it is per-pixel, so a lamp half behind a branch is half hidden instead of popping.
            if ( sceneZ < colour.w - g_flOcclusionBias )
                continue;

            float halo = saturate( 1.0f - r );
            halo = halo * halo * ( 3.0f - 2.0f * halo );

            // A TIGHT core, and deliberately kept well below 1. The composite is ADDITIVE, so a peak
            // near or above 1 clips the blob to flat white and it reads as an opaque sticker; holding
            // the peak low lets the sky and the mast stay visible through the glow.
            float core = exp( -r * r * 16.0f );

            // Multiplicative and opt-in: at 0 this is exactly 1 and the pass behaves as it always did.
            float open = g_flSurfaceFade > 0.0f
                       ? saturate( ( sceneZ - colour.w ) / g_flSurfaceFade )
                       : 1.0f;

            sum += colour.rgb * place.w * ( halo * 0.30f + core * 0.55f ) * open;
        }

        return sum;
    }

    [shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
    {
        float2 uv = CalculateViewportUv( i.vPositionSs.xy );

        if ( g_nPass == 0 )
        {
            float3 pass;

            if ( g_nTrailSource == 1 )
            {
                // Only the light sources streak. Nothing else in the frame is even looked at, so
                // clipped whites (tarmac under a floodlight, white paint, UI) cannot leave a trail.
                pass = SampleFlares( uv, i.vPositionSs.xy );
            }
            else
            {
                // legacy: brightness threshold of the whole frame
                float3 cur = g_tColorBuffer.Sample( g_sBilinearMirror, uv ).rgb;
                float lum = dot( cur, float3( 0.2126f, 0.7152f, 0.0722f ) );
                float bright = saturate( ( lum - g_flThreshold ) / max( 0.001f, 1.0f - g_flThreshold ) );
                pass = cur * bright;
            }

            float3 prev = g_tAccum.Sample( g_sBilinearMirror, uv ).rgb * g_flDecay;
            float3 outRgb = max( pass, prev );

            // HEAD/TAIL SPLIT WITHOUT A SECOND LOOP. The composite used to call SampleFlares again just
            // to draw the bright head, which doubled the per-pixel flare cost - the single most expensive
            // thing in this shader, since it walks every visible light for every pixel. The buffer's
            // alpha channel was unused, so it now carries "how much of this pixel is the CURRENT frame's
            // flare": ~1 on the head, falling to 0 along the decayed tail. Pass 1 reconstructs both from
            // that and never touches the flare list.
            float lumCur = dot( pass, float3( 0.2126f, 0.7152f, 0.0722f ) );
            float lumOut = dot( outRgb, float3( 0.2126f, 0.7152f, 0.0722f ) );
            float headMask = saturate( lumCur / max( 1e-4f, lumOut ) );

            return float4( outRgb, headMask );
        }

        // composite: additively over the untouched frame
        float3 scene = g_tColorBuffer.Sample( g_sBilinearMirror, uv ).rgb;
        float4 accum = g_tAccum.Sample( g_sBilinearMirror, uv );
        float3 trails = accum.rgb;
        float headMask = accum.a;

        if ( g_nDebugView == 1 )
            return float4( trails, 1.0f );

        if ( g_nDebugView == 2 )
        {
            float dlum = dot( scene, float3( 0.2126f, 0.7152f, 0.0722f ) );
            float dbright = saturate( ( dlum - g_flThreshold ) / max( 0.001f, 1.0f - g_flThreshold ) );
            return float4( scene * dbright, 1.0f );
        }

        // One buffer read gives both parts: the head is the share flagged in alpha, the rest is tail.
        float3 head = trails * headMask;
        float3 tail = trails - head;

        return float4( scene + tail * g_flStrength + head * g_flHeadGain, 1.0f );
    }
#endif // PS
