//=========================================================================================================
// Lamp lens with a faked interior: the reflector cup behind the glass, marched in tangent space so it has
// depth and its highlight travels as you move past it. Serves both headlights and tail lights - the only
// difference between them is which region of the lamp atlas the mask picks out.
//
// SCOPE, deliberately: this touches NOTHING outside the lens surface. No lights, no shadow maps, no AO, no
// post-process. It is a material effect on the pixels of the glass itself, so the scene's lighting
// pipeline neither knows nor cares that it exists.
//
// It is a LOOK, not a simulation. Real inter-reflection inside a reflector is a light-transport problem;
// this is a handful of parallax steps through a texture plus one mirrored bounce term. It reads correctly
// from the angles you actually see a car from, and it will not stand up to being studied from the side.
//=========================================================================================================
// HEADER: Description = "Lamp lens (parallax reflector interior)";
// HEADER: Version = 1;

#include "sbox/pass.slangh"

Mode( Forward );
Mode( Depth, S_MODE_DEPTH );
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
    #include "sbox/pixel.slangh"

    CreateInputTexture2D( TextureColor, Srgb, 8, "", "_color", "Material,10/10", Default4( 1.0, 1.0, 1.0, 1.0 ) );
    CreateInputTexture2D( TextureNormal, Linear, 8, "NormalizeNormals", "_normal", "Material,10/20", Default3( 0.5, 0.5, 1.0 ) );
    CreateInputTexture2D( TextureRoughness, Linear, 8, "", "_rough", "Material,10/30", Default( 0.5 ) );
    CreateInputTexture2D( TextureMetalness, Linear, 8, "", "_metal", "Material,10/40", Default( 0.0 ) );
    CreateInputTexture2D( TextureAmbientOcclusion, Linear, 8, "", "_ao", "Material,10/50", Default( 1.0 ) );
    CreateInputTexture2D( TextureTintMask, Linear, 8, "", "_tint", "Material,10/60", Default( 1.0 ) );

    Texture2D g_tColor < Channel( RGBA, Box( TextureColor ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
    Texture2D g_tNormal < Channel( RGB, Box( TextureNormal ), Linear ); Channel( A, Box( TextureTintMask ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
    Texture2D g_tRma < Channel( R, Box( TextureRoughness ), Linear ); Channel( G, Box( TextureMetalness ), Linear ); Channel( B, Box( TextureAmbientOcclusion ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
    float3 g_flTintColor < UiType( Color ); Default3( 1.0, 1.0, 1.0 ); UiGroup( "Material,10/90" ); >;
    SamplerState TextureFiltering < Filter( ANISOTROPIC ); MaxAniso( 8 ); >;
    #define MATERIAL_COMMON_INPUTS_HLSL

    // The lamp atlas' emissive channel - this is what stands in for the lit reflector.
    CreateInputTexture2D( TextureReflector, Srgb, 8, "", "_refl", "Lens,10/10", Default3( 0.0, 0.0, 0.0 ) );
    Texture2D g_tReflector < Channel( RGB, Box( TextureReflector ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;

    // Which lamp on the shared atlas this material is. The project already keeps per-lamp masks for exactly
    // this reason - one atlas, several lenses, and each must only light its own region.
    CreateInputTexture2D( TextureLampMask, Linear, 8, "", "_mask", "Lens,10/20", Default( 1.0 ) );
    Texture2D g_tLampMask < Channel( R, Box( TextureLampMask ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;

    float g_flInteriorDepth  < UiGroup( "Lens,10/30" ); Default( 0.06f ); Range( 0.0f, 0.3f ); >;
    int   g_nInteriorSteps   < UiGroup( "Lens,10/40" ); Default( 6 ); Range( 2, 16 ); >;
    // Default is high because the march DILUTES the source, not because the source is dim - an earlier note
    // here claiming the atlas peaks at 68/255 was wrong. Measured under the lamp masks it averages 161 (head)
    // and 113 (tail), peaking at 181 and 212. But the march averages across its steps, most of which land on
    // masked-out or unlit texels, so the accumulated term comes out several times below that peak. At a gain
    // near 1 it lands under the 1.1-1.3 the old self-illum delivered and the raw lens albedo shows through
    // instead of a glowing lamp.
    //
    // Calibrated against the sRGB-decoded read declared on TextureReflector below. That declaration is
    // arguably wrong for a channel-packed mask - but it is what this gain was tuned against, so changing one
    // means re-tuning the other.
    //
    // WATCH THE TOTAL, not this number. The interior ADDS to g_flBaseGlow, and at gain 4.5 with the base
    // still set to the old self-illum value the headlight totalled 3.08 against the 1.30 of the
    // complex.shader material it replaced - 2.4x. That is invisible looking straight at a lamp, which only
    // reads as "bright", and obvious in the SSR reflection of the lamp on a car's paint.
    float g_flInteriorGain   < UiGroup( "Lens,10/50" ); Default( 4.0f ); Range( 0.0f, 12.0f ); >;
    float g_flBounceFalloff  < UiGroup( "Lens,10/60" ); Default( 0.62f ); Range( 0.1f, 1.0f ); >;
    float g_flBounceGain     < UiGroup( "Lens,10/70" ); Default( 0.5f ); Range( 0.0f, 3.0f ); >;
    float g_flFresnelGain    < UiGroup( "Lens,10/80" ); Default( 0.35f ); Range( 0.0f, 2.0f ); >;
    float3 g_vLensTint       < UiGroup( "Lens,10/90" ); Default3( 1.0f, 0.96f, 0.88f ); >;

    // THE ALBEDO TINT, and the reason this swap lost the lamp colours twice.
    //
    // g_vColorTint is complex.shader's parameter. Material.CommonInputs.hlsl - which is where this shader
    // gets TextureColor and the rest - does NOT declare it; its own tint knob is g_flTintColor, modulated by
    // a tint mask packed into the normal map's alpha. So the g_vColorTint the lens materials have always
    // carried was read by nothing here and silently dropped.
    //
    // That tint is where the colour actually lives. The tail lens is [0.85 0.04 0.04] and the indicator
    // [1.0 0.45 0.05], both with g_flModelTintAmount at 0 - the amber indicator proves it applies
    // unconditionally rather than being gated by the model tint. Without it the lens sits at the raw grey of
    // the shared lamp atlas, and the track lighting washes what the emissive contributes straight out.
    //
    // g_flTintColor is deliberately NOT used instead: it is masked by the normal map's alpha, and this car's
    // _EX_N was not authored with a tint mask in it.
    float3 g_vColorTint      < UiGroup( "Lens,5/10" ); Default3( 1.0f, 1.0f, 1.0f ); UiType( Color ); >;

    // FLAT BASE GLOW, equivalent to the self-illum this shader replaces, kept underneath the interior
    // rather than replaced by it. The interior is an ADDITION on top of a lamp that already lights up, so
    // if the march contributes nothing the lamp still reads exactly as it did before - a bad march can
    // then only fail to improve things, never take the lights away.
    float3 g_vBaseGlowTint   < UiGroup( "Lens,20/10" ); Default3( 1.0f, 0.96f, 0.88f ); >;
    float g_flBaseGlow       < UiGroup( "Lens,20/20" ); Default( 1.3f ); Range( 0.0f, 4.0f ); >;

    //
    // SECOND LAMP, switched at runtime. The reverse lamp shares this material with the headlight - the source
    // model has one "clear" lens material for both (m_lightglassnormal_clear), so there is no separate slot to
    // give it - and that is why the head mask blacks its region out: a static emissive here would leave the
    // reverse lamp glowing while parked.
    //
    // Splitting it out instead of masking it away: its own mask, its own tint, and a strength that
    // CarLights drives through a render attribute. The attribute multiplies a region the head mask is zero
    // over, so switching it cannot touch the headlight.
    //
    CreateInputTexture2D( TextureLampMaskB, Linear, 8, "", "_maskb", "Lens,30/10", Default( 0.0 ) );
    Texture2D g_tLampMaskB   < Channel( R, Box( TextureLampMaskB ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;

    float3 g_vLampBTint      < UiGroup( "Lens,30/20" ); Default3( 1.0f, 1.0f, 0.95f ); >;
    float g_flLampBGlow      < UiGroup( "Lens,30/30" ); Default( 0.0f ); Range( 0.0f, 6.0f ); >;

    // 0 = off, 1 = lit. Written per-renderer from CarLights; defaults to 0 so a car with no such component
    // - AI traffic, the editor preview - simply never lights it rather than lighting it permanently.
    float g_flLampBSwitch    < Attribute( "LampBSwitch" ); Default( 0.0f ); >;

    //
    // BRAKE RESPONSE. Same idea as the switch above, with one complication: render attributes are written
    // per-RENDERER, and the headlight and tail lamp are different materials on the SAME renderer. An
    // attribute that simply scaled emission would brighten the headlights every time the car braked.
    //
    // So the attribute carries only how hard the brakes are on, and each material declares how much it
    // cares. The tail lens sets BrakeResponse to 1, the headlight leaves it at 0 and is untouched by the
    // exact same attribute value. One signal, per-material opt-in.
    //
    float g_flBrakeResponse  < UiGroup( "Lens,40/10" ); Default( 0.0f ); Range( 0.0f, 1.0f ); >;
    float g_flBrakeGlowGain  < UiGroup( "Lens,40/20" ); Default( 2.5f ); Range( 1.0f, 8.0f ); >;

    // 0..1, already smoothed by CarLights against its own TailResponse - so the lens and the light fixtures
    // ramp together instead of one snapping ahead of the other.
    float g_flBrakeAmount    < Attribute( "BrakeAmount" ); Default( 0.0f ); >;

    //
    // March into the lens. Each step walks the sample point further "behind" the glass along the view
    // direction expressed in tangent space, so the reflector slides against the glass exactly the way a
    // real one does when you move past it - that parallax IS the depth cue, more than any shading is.
    //
    // The reflector atlas is CHANNEL-PACKED MASKS, not a colour texture: measured under the lamp masks it
    // reads [1,161,1] for the headlight and [43,113,1] for the tail lamp - the lamps live in separate
    // channels, and the green is which channel, not what colour the lamp is. Sampling it as .rgb therefore
    // pipes green into the emission. The tail lamp hid it, because g_vLensTint [1, 0.09, 0.05] multiplies the
    // green away; the headlight's near-white [1, 0.96, 0.88] let it straight through, which is why the front
    // lamps came out wrong while the rear ones looked right.
    //
    // So: collapse the sample to a scalar INTENSITY and let the tint carry the colour. max over the channels
    // rather than a fixed one, matching how the per-lamp masks were themselves built (grayscale max(R,G,B)),
    // so this works whichever channel a lamp happens to occupy. Magnitude is unchanged - max picks the same
    // 161 the green channel had - so g_flInteriorGain stays calibrated.
    float ReflectorIntensity( float2 uv )
    {
        float3 c = Tex2DS( g_tReflector, g_sAniso, uv ).rgb;
        return max( max( c.r, c.g ), c.b );
    }

    // Which lamp's mask a march is confined to. Selected by flag rather than by passing the texture, so the
    // second lamp reuses the march verbatim instead of duplicating it.
    float LampMask( float2 uv, bool useB )
    {
        return useB ? Tex2DS( g_tLampMaskB, g_sAniso, uv ).r
                    : Tex2DS( g_tLampMask,  g_sAniso, uv ).r;
    }

    float Interior( float2 uv, float3 vViewTs, float mask, bool useB )
    {
        int steps = clamp( g_nInteriorSteps, 2, 16 );

        // Divide by the tangent-space Z so grazing views march further sideways, which is what makes the
        // interior stretch at shallow angles. Clamped, or a view along the glass sends it to infinity.
        float2 marchStep = -vViewTs.xy / max( 0.25f, abs( vViewTs.z ) ) * ( g_flInteriorDepth / (float)steps );

        float acc = 0.0f;
        float atten = 1.0f;
        float wsum = 0.0f;

        for ( int s = 0; s < steps; s++ )
        {
            float2 suv = uv + marchStep * ( (float)s + 0.5f );

            // MASK EVERY STEP, not just the total. The march walks the UV sideways, and this atlas packs
            // every lamp on the car - so an unmasked step happily samples the NEIGHBOURING lamp and drags
            // its intensity in, lighting a region this lens does not own.
            float m = LampMask( suv, useB );
            float lens = ReflectorIntensity( suv ) * m;

            acc += lens * atten;
            wsum += atten;
            atten *= g_flBounceFalloff;      // each notional bounce loses energy
        }

        acc /= max( 0.0001f, wsum );

        // ONE mirrored sample standing in for light crossing the cup and coming back off the far wall.
        // Mirroring about the lamp's own centre is crude, but it is what produces the second, dimmer
        // highlight on the opposite side of the reflector that makes a lamp read as a cup rather than a
        // flat picture - and it costs one tap instead of a second march.
        float2 mirrored = uv - marchStep * (float)steps * 2.0f;
        float bounce = ReflectorIntensity( mirrored ) * LampMask( mirrored, useB );

        return ( acc * g_flInteriorGain + bounce * g_flBounceGain ) * mask;
    }

    float3 LampSafeNormalize( float3 v, float3 fallback )
    {
        float l2 = dot( v, v );
        return l2 > 1e-12f ? v * rsqrt( l2 ) : fallback;
    }

    [shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
    {
        Material m = Material::From( i );

        #if S_MODE_DEPTH
        {
            return 1;
        }
        #endif

        if ( !i.face )
            m.Normal = -m.Normal;

        m.Albedo *= g_vColorTint;

        float2 uv = i.vTextureCoords.xy;
        float mask = Tex2DS( g_tLampMask, g_sAniso, uv ).r;

        // Tangent-space view vector. The interior has to be marched in the surface's own frame, or the
        // parallax slides the wrong way on any panel that is not facing the camera square on.
        float3 vPositionWs = i.vPositionWithOffsetWs.xyz + g_vHighPrecisionLightingOffsetWs.xyz;
        float3 V = LampSafeNormalize( g_vCameraPositionWs.xyz - vPositionWs, float3( 0.0f, 0.0f, 1.0f ) );

        float3 N = LampSafeNormalize( i.vNormalWs.xyz, float3( 0.0f, 0.0f, 1.0f ) );
        float3 T = LampSafeNormalize( i.vTangentUWs.xyz, float3( 1.0f, 0.0f, 0.0f ) );
        float3 B = LampSafeNormalize( i.vTangentVWs.xyz, float3( 0.0f, 1.0f, 0.0f ) );
        float3 vViewTs = float3( dot( V, T ), dot( V, B ), dot( V, N ) );

        // Scalar: the interior is an intensity, and g_vLensTint below is what makes it a colour.
        float interior = Interior( uv, vViewTs, mask, false );

        // Fresnel on the glass itself. A lens is a polished dielectric, so its rim should catch light
        // regardless of what the reflector behind it is doing - without this the glass reads as an open
        // hole with a picture in it rather than as something with a surface.
        float omf = saturate( 1.0f - abs( dot( N, V ) ) );
        float omf2 = omf * omf;
        float fresnel = omf2 * omf2;

        // Base glow first, interior on top. Order matters only for reading the code, but the principle
        // does not: the lamp's existing look is the floor, and this shader can only add to it.
        // Brakes brighten the WHOLE primary lamp - base glow, interior and rim alike - because a brake
        // filament lighting up inside the housing raises everything the lens shows, not just its flat glow.
        // Materials that opt out (g_flBrakeResponse 0, which is the default) land on lerp(...,0) = 1 and are
        // bit-for-bit unaffected. Lamp B is left out: the reverse lamp has no brake filament.
        float brake = lerp( 1.0f, g_flBrakeGlowGain, saturate( g_flBrakeAmount * g_flBrakeResponse ) );

        m.Emission += g_vBaseGlowTint * g_flBaseGlow * mask * brake;
        m.Emission += ( interior * g_vLensTint + fresnel * g_flFresnelGain * g_vLensTint * mask ) * brake;

        // Second lamp. Skipped entirely when it is off, which is nearly always - the branch is uniform
        // across the draw (it reads a render attribute, not the surface), so it costs nothing to take.
        if ( g_flLampBSwitch > 0.0f )
        {
            float maskB = LampMask( uv, true );
            float interiorB = Interior( uv, vViewTs, maskB, true );

            m.Emission += ( g_vLampBTint * g_flLampBGlow * maskB
                          + interiorB * g_vLampBTint ) * g_flLampBSwitch;
        }

        return ShadingModelStandard::Shade( m );
    }

#endif // PS

