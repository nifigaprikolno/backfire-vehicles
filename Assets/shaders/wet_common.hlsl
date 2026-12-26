// Car airflow and speed attributes for aerodynamic rain dynamics
float2 g_vCarAirflow     < Attribute( "CarAirflow" );     Default2( 0.0f, 0.0f ); >;
float  g_flCarAirflowTime < Attribute( "CarAirflowTime" ); Default( 0.0f ); >;
float  g_flCarSpeedFrac   < Attribute( "CarSpeedFrac" );   Default( 0.0f ); >;

#ifndef HALOGEN_WET_COMMON_HLSL
#define HALOGEN_WET_COMMON_HLSL

//=========================================================================================================
// Shared wetness maths for HALOGEN's weather. Included by both the general surface shader
// (Assets/shaders/wet_surface.shader) and the car paint (Libraries/prikolno.backfire/.../car_paint.shader)
// so a wet road and a wet car agree about what water does, and so one set of attributes drives both.
//
// WHY A BLEND AND NOT A SWAP. The first version of wet surfaces could not do this at all: stock
// complex.shader packs roughness into its normal texture and exposes no runtime scalar, so the only lever
// was to REPLACE the whole normal map with a flat, smooth texel at a threshold - all the surface detail
// gone, in one step, at one moment. Owning the shader means wetness can be what it actually is: a
// continuous fill of the surface's own microrelief. At 0.3 the asphalt grain is still there and merely
// damp; at 1.0 the water has filled it and the reflection is unbroken.
//
// THE MODEL, in one line each:
//  - Water FILLS relief, so the normal lerps toward flat as wetness rises.
//  - Water SMOOTHS, so roughness lerps down - but never to a perfect mirror, or SSR strobes at the screen
//    edge (learned the hard way tuning the road).
//  - Water DARKENS, because light entering the film mostly does not come back out.
//  - Rain LANDS, so a wet surface under active rain carries a moving ripple on top of all that, and a
//    near-vertical one carries beads that run.
//
// Everything here is tangent-space slope; nothing needs a normal map, a tangent basis input, or an asset.
//=========================================================================================================

//---- Driven by WeatherController; defaults keep every surface bone dry if nothing drives them ----------

/// 0 = dry, 1 = soaked. The standing wetness of the world, which lingers after the rain stops.
float g_flWetness   < Attribute( "Wetness" );    Default( 0.0f ); >;

/// 0 = not raining, 1 = downpour. Drives only the MOVING part - ripples and running beads.
float g_flRainNow   < Attribute( "RainAmount" ); Default( 0.0f ); >;

/// Animation clock, seconds. Passed in rather than read from the engine so every wet surface in the frame
/// agrees, and so it can be paused or scrubbed.
float g_flWetTime   < Attribute( "WetTime" );    Default( 0.0f ); >;

//---- Safe math helpers (Vulkan SPIR-V NaN/Inf guards) ----------------------------------------------

float2 WetSafeNormalize2( float2 v, float2 fallback )
{
	float lenSq = dot( v, v );
	return lenSq > 1e-8f ? v * rsqrt( lenSq ) : fallback;
}

float3 WetSafeNormalize3( float3 v, float3 fallback )
{
	float lenSq = dot( v, v );
	return lenSq > 1e-8f ? v * rsqrt( lenSq ) : fallback;
}

//---- Noise -----------------------------------------------------------------------------------------

float WetHash1( float2 p )
{
	float3 p3 = frac( float3( p.xyx ) * 0.1031f );
	p3 += dot( p3, p3.yzx + 33.33f );
	return frac( ( p3.x + p3.y ) * p3.z );
}

float2 WetHash2( float2 p )
{
	float3 p3 = frac( float3( p.xyx ) * float3( 0.1031f, 0.1030f, 0.0973f ) );
	p3 += dot( p3, p3.yzx + 33.33f );
	return frac( ( p3.xx + p3.yz ) * p3.zy );
}

float WetValue( float2 p )
{
	float2 c = floor( p );
	float2 f = frac( p );
	f = f * f * ( 3.0f - 2.0f * f );

	float a = WetHash1( c );
	float b = WetHash1( c + float2( 1, 0 ) );
	float d = WetHash1( c + float2( 0, 1 ) );
	float e = WetHash1( c + float2( 1, 1 ) );

	return lerp( lerp( a, b, f.x ), lerp( d, e, f.x ), f.y );
}

/// Gradient noise with its derivative worked out exactly (quintic fade), about -0.7..0.7.
float WetGradient( float2 p, out float2 slope )
{
	float2 c = floor( p );
	float2 f = frac( p );
	float2 u = f * f * f * ( f * ( f * 6.0f - 15.0f ) + 10.0f );
	float2 du = 30.0f * f * f * ( f * ( f - 2.0f ) + 1.0f );

	float2 ga = WetHash2( c ) * 2.0f - 1.0f;
	float2 gb = WetHash2( c + float2( 1, 0 ) ) * 2.0f - 1.0f;
	float2 gc = WetHash2( c + float2( 0, 1 ) ) * 2.0f - 1.0f;
	float2 gd = WetHash2( c + float2( 1, 1 ) ) * 2.0f - 1.0f;

	float va = dot( ga, f );
	float vb = dot( gb, f - float2( 1, 0 ) );
	float vc = dot( gc, f - float2( 0, 1 ) );
	float vd = dot( gd, f - float2( 1, 1 ) );

	slope = ga + u.x * ( gb - ga ) + u.y * ( gc - ga ) + u.x * u.y * ( ga - gb - gc + gd )
		+ du * ( u.yx * ( va - vb - vc + vd ) + float2( vb, vc ) - va );
	return va + u.x * ( vb - va ) + u.y * ( vc - va ) + u.x * u.y * ( va - vb - vc + vd );
}

/// Slope of the noise field - a normal perturbation without ever building a height texture.
///
/// Was the slope of WetValue (value noise) by central differences. Value noise with a smoothstep fade is FLAT across
/// every lattice line - its derivative along x is zero wherever x is a whole number - so every road and the ground showed
/// a grid of thin lines, one cell (the bump scale) apart, where the grain vanished and the reflection snapped back to the
/// face's own. Gradient noise has a random slope at the lattice instead of none; the domain is also turned 37 degrees off
/// the world axes so whatever pattern is left does not run along a road that does.
float2 WetValueSlope( float2 p )
{
	const float2x2 turn = float2x2( 0.7986f, -0.6018f, 0.6018f, 0.7986f );
	float2 slope;
	WetGradient( mul( turn, p ), slope );
	// back to the caller's axes (the transpose undoes the turn); scaled to the strength the value-noise slope had
	return mul( slope, turn ) * 0.7f;
}

//---- Surface water ------------------------------------------------------------------------------------

/// Two crossing layers of chop, for a film with rain landing in it. Returns tangent-space slope.
/// Rain chop on standing water: two octaves whose tilings differ by 1.5, summed.
///
/// Uses a deliberately narrow 1.5x octave frequency ratio between the two chop layers.
/// The usual instinct is to double or triple the frequency per octave, which gives fine detail riding
/// on a coarse swell and reads as water in wind. 1.5 keeps the two scales close enough that they beat
/// against each other instead, which is what rain landing on a film actually looks like.
float2 WetRippleSlope( float2 uv, float time )
{
	float2 a = WetValueSlope( uv * 6.0f + float2( time * 0.7f, time * 0.5f ) );
	float2 b = WetValueSlope( uv * 9.0f - float2( time * 0.4f, time * 0.9f ) );
	return a + b;
}

/// Beads that cling and run, using an optional shared drop normal/displacement texture when bound.
///
/// Reusing the same drop shape across bodywork and screen-space lens passes keeps bead optics consistent.
///
/// This replaced a radial smoothstep dome. The dome is not wrong, it is just featureless: its gradient
/// points straight out from the centre everywhere, so every bead bends light the same way and a panel of
/// them shimmers uniformly. A real drop is lopsided, and the per-drop quarter-turn below is what stops a
/// bonnet full of them shifting the reflection in one direction.
/// Organic micro-beading layer (hydrophobic wax coat)
float2 WetMicroBeadSlope( float2 uv, float density, out float coverage, out float meniscus )
{
	float2 grid = uv * density;
	float2 cell = floor( grid );
	float2 f = frac( grid ) - 0.5f;

	float2 h = WetHash2( cell );
	coverage = 0.0f;
	meniscus = 0.0f;

	// Micro-droplet inside cell
	float2 at = ( h - 0.5f ) * 0.72f;
	float2 d = f - at;
	float dist = length( d );
	float r = 0.065f + h.y * 0.075f;

	float bead = 1.0f - smoothstep( r * 0.15f, r, dist );
	if ( bead <= 0.0f || h.x > 0.65f )
		return float2( 0.0f, 0.0f );

	coverage = bead;
	float2 local = d / r;
	float localDistSq = dot( local, local );
	float domeZ = sqrt( max( 0.0f, 1.0f - localDistSq ) );
	float2 slope = -local * ( 1.4f + ( 1.0f - domeZ ) * 1.8f ) * bead;

	float normDist = dist / r;
	meniscus = smoothstep( 0.55f, 0.95f, normDist ) * ( 1.0f - smoothstep( 0.92f, 1.08f, normDist ) );

	return slope;
}

// Aerodynamic airflow direction vector based on car speed and steering/drift
float2 GetWindDirection()
{
	return WetSafeNormalize2( float2( -g_vCarAirflow.x * 0.8f, 1.0f + g_vCarAirflow.y * 2.0f ), float2( 0.0f, 1.0f ) );
}

/// Dynamic droplets that streak and elongate backwards with aerodynamic airflow
float2 WetBeadSlope( float2 uv, float time, float density, out float coverage, out float meniscus )
{
	// Organic domain warping breaks Cartesian alignment
	float2 warp = float2( sin( uv.y * 18.0f + uv.x * 11.0f ), cos( uv.x * 18.0f - uv.y * 13.0f ) ) * 0.035f;
	float2 wuv = uv + warp;

	float2 grid = wuv * density;
	float2 cell = floor( grid );
	float2 f = frac( grid ) - 0.5f;

	float2 slope = float2( 0.0f, 0.0f );
	coverage = 0.0f;
	meniscus = 0.0f;

	// Airflow direction vector (+V is backward on bodywork; +U is lateral)
	float speed = saturate( g_flCarSpeedFrac );
	float speedFrac = g_flCarSpeedFrac;
	float2 airDir = GetWindDirection();

	// High-speed aerodynamic flutter & droplet breakup regimes
	float flutter = saturate( ( speedFrac - 0.95f ) * 1.6f );
	float breakup = saturate( ( speedFrac - 1.35f ) * 2.0f );

	// Droplets stretch into elongated teardrops along the airflow direction at speed
	float stretch = 1.0f + speed * 2.8f;

	[unroll]
	for ( int y = -1; y <= 1; y++ )
	{
		[unroll]
		for ( int x = -1; x <= 1; x++ )
		{
			float2 n = float2( x, y );
			float2 h = WetHash2( cell + n );

			// Sparsity filter
			float2 hExist = WetHash2( cell + n + 41.7f );
			if ( hExist.x > 0.50f )
				continue;

			// Phase-decorrelated high-speed flutter (no uniform pulsing across droplets)
			float phaseA = time * lerp( 36.0f, 48.0f, h.y ) + h.x * 6.28318f;
			float phaseB = time * lerp( 44.0f, 58.0f, hExist.y ) + hExist.x * 6.28318f;
			float flutterAmp = flutter * ( 0.12f + 0.08f * breakup );
			float localStretch = max( 0.25f, stretch * ( 1.0f + flutterAmp * ( 0.6f * sin( phaseA ) + 0.4f * sin( phaseB ) ) ) );

			// Natural trickling that accelerates and streaks backward with car airflow
			float t = lerp( time, g_flCarAirflowTime, speed );
			float phase = frac( h.x + t * ( 0.06f + h.y * 0.28f ) );

			// Slide offset along the aerodynamic airflow vector
			float slideDist = phase * phase - 0.5f;
			float2 at = n + ( h - 0.5f ) * 0.85f + airDir * slideDist;

			float2 d = f - at;

			// Aerodynamic streak elongation (elliptical droplet profile along airflow)
			float dAlong = dot( d, airDir );
			float2 dCross = d - airDir * dAlong;
			float effectiveDist = sqrt( ( dAlong / localStretch ) * ( dAlong / localStretch ) + dot( dCross, dCross ) );

			float r = ( 0.052f + h.y * 0.070f );

			float bead = 1.0f - smoothstep( r * 0.12f, r, effectiveDist );
			bead *= 1.0f - smoothstep( 0.70f, 1.0f, phase );

			// Breakup: at extreme speed, high shear sheds tail droplets and pulses
			float shedPulse = 0.5f + 0.5f * sin( time * 55.0f + h.y * 6.28318f );
			float shed = step( 0.65f, h.x ) * breakup * shedPulse;
			bead = saturate( bead - shed * 0.25f * saturate( dAlong / r ) );

			if ( bead <= 0.0f )
				continue;

			if ( bead <= coverage )
				continue;

			coverage = bead;

			// Steep spherical/elliptical normal with high refractive curvature
			float2 local = float2( dCross.x + airDir.x * ( dAlong / localStretch ), dCross.y + airDir.y * ( dAlong / localStretch ) ) / r;
			float localDistSq = dot( local, local );
			float domeZ = sqrt( max( 0.0f, 1.0f - localDistSq ) );

			// Shear flattening: aerodynamic pressure slightly shears/flattens droplet against the panel
			float shearFlatten = lerp( 1.0f, 0.75f, breakup );
			float2 norm = -local * ( 1.6f + ( 1.0f - domeZ ) * 2.2f ) * shearFlatten;
			slope = norm * bead;

			float normDist = effectiveDist / r;
			meniscus = smoothstep( 0.50f, 0.95f, normDist ) * ( 1.0f - smoothstep( 0.90f, 1.10f, normDist ) );
		}
	}

	// Wind tilt spins and tilts droplet normal along aerodynamic flow
	float2 windTilt = WetSafeNormalize2( float2( -airDir.x * 0.4f, 1.0f + airDir.y * 0.3f ), float2( 0.0f, 1.0f ) );
	slope += windTilt * saturate( speed * 0.6f ) * coverage;

	coverage = saturate( coverage );
	meniscus = saturate( meniscus );
	return slope;
}

/// Running water rivulets (meandering streams rushing backward with airflow)
float2 WetRivuletSlope( float2 uv, float time, float density, out float coverage, out float meniscus )
{
	float2 grid = uv * density;
	float col = floor( grid.x );
	float colFrac = frac( grid.x ) - 0.5f;

	float2 slope = float2( 0.0f, 0.0f );
	coverage = 0.0f;
	meniscus = 0.0f;

	float speed = saturate( g_flCarSpeedFrac );
	float t = lerp( time, g_flCarAirflowTime, speed );

	[unroll]
	for ( int i = -1; i <= 1; i++ )
	{
		float c = col + float( i );
		float2 h = WetHash2( float2( c, 37.19f ) );

		// Sparsity
		if ( h.x > 0.35f )
			continue;

		// Lateral airflow deflection during steering/drifting
		float airDeflect = -g_vCarAirflow.x * uv.y * 0.45f;

		// Meandering path along +V (backward across car panels)
		float meander = sin( uv.y * ( 18.0f + h.y * 16.0f ) + h.x * 24.0f ) * 0.18f;
		float trackX = ( float( i ) + ( h.y - 0.5f ) * 0.65f ) + meander + airDeflect;
		float dX = colFrac - trackX;

		// Head position moving down/backward
		float headSpeed = 0.12f + h.y * 0.25f;
		float headY = frac( h.y + t * headSpeed );

		// Rivulet trail runs behind the head
		float trailDist = frac( headY - uv.y * 0.65f );
		float trailFade = 1.0f - smoothstep( 0.0f, 0.75f, trailDist );

		// Width of the stream (thins at high speed into razor-sharp streamlines)
		float trailWidth = max( 1e-4f, ( 0.038f + h.x * 0.032f ) * lerp( 0.45f, 1.30f, smoothstep( 0.0f, 0.15f, trailDist ) ) / ( 1.0f + speed * 0.4f ) );
		float dist = abs( dX );

		float rivulet = ( 1.0f - smoothstep( trailWidth * 0.15f, trailWidth, dist ) ) * trailFade;
		if ( rivulet <= 0.0f )
			continue;

		if ( rivulet > coverage )
		{
			coverage = rivulet;
			float normX = clamp( dX / trailWidth, -1.0f, 1.0f );
			slope = float2( -normX * 1.8f, 0.20f + speed * 0.6f ) * rivulet;

			float normDist = dist / trailWidth;
			meniscus = smoothstep( 0.50f, 0.95f, normDist ) * ( 1.0f - smoothstep( 0.90f, 1.08f, normDist ) );
		}
	}

	coverage = saturate( coverage );
	meniscus = saturate( meniscus );
	return slope;
}

/// Tangent frame from screen-space derivatives. Works with no tangent basis on the vertex input, which
/// matters because PS_INPUT_HAS_TANGENT_BASIS is not guaranteed and a shader that silently loses its
/// tangents just stops perturbing.
#if ( PROGRAM != VFX_PROGRAM_CS )
float3x3 WetFrame( float3 normalWs, float3 positionWs, float2 uv )
{
	float3 dp1 = ddx( positionWs );
	float3 dp2 = ddy( positionWs );
	float2 duv1 = ddx( uv );
	float2 duv2 = ddy( uv );

	float3 dp2perp = cross( dp2, normalWs );
	float3 dp1perp = cross( normalWs, dp1 );

	float3 T = dp2perp * duv1.x + dp1perp * duv2.x;
	float3 B = dp2perp * duv1.y + dp1perp * duv2.y;

	float invmax = rsqrt( max( max( dot( T, T ), dot( B, B ) ), 1e-8f ) );
	return float3x3( T * invmax, B * invmax, normalWs );
}
#endif

/// A frame whose axes are world x and y laid on the surface: for slopes taken in world xy (the grain, the rings), so they
/// bend the normal the way the noise actually slopes. The UV frame above turns them with the road's heading instead.
float3x3 WetWorldFrame( float3 normalWs )
{
	float3 n = WetSafeNormalize3( normalWs, float3( 0.0f, 0.0f, 1.0f ) );
	float3 axis = abs( n.x ) < 0.95f ? float3( 1.0f, 0.0f, 0.0f ) : float3( 0.0f, 1.0f, 0.0f );
	float3 T = WetSafeNormalize3( axis - n * dot( axis, n ), float3( 0.0f, 1.0f, 0.0f ) );
	float3 B = cross( n, T );
	return float3x3( T, B, n );
}

/// Bend a world normal by a tangent-space slope.
float3 WetBend( float3 normalWs, float3x3 frame, float2 slope )
{
	return WetSafeNormalize3( normalWs - frame[0] * slope.x - frame[1] * slope.y, normalWs );
}

//---- Is the sky actually reachable from here ----------------------------------------------------------

/// The baked surface map: one RGBA image over the whole city, made offline by SurfaceMapBake.
///
///   R  sky openness   0 fully roofed, 1 open to the sky
///   G  traffic wear   how hard the traffic network covers this spot
///   B  drainage       how much this spot sits lower than what surrounds it
///   A  puddle mask    the three above resolved into "there should be standing water here"
///
/// Baked rather than rendered because the runtime version could not be aimed - see the header of
/// Code/Weather/SurfaceMapBake.cs for the three separate ways it failed, all of them silent.
Texture2D g_tSurfaceMap   < Attribute( "SurfaceMap" ); SrgbRead( false ); >;
float g_flSurfaceMapOn    < Attribute( "SurfaceMapValid" ); Default( 0.0f ); >;

/// World position to map UV, as two rows of an affine map. The grid is axis-aligned in world space, so
/// this is one divide per axis - there is no camera and no projection to get backwards.
float4 g_vSurfaceRowU < Attribute( "SurfaceMapRowU" ); Default4( 0.0f, 0.0f, 0.0f, -1.0f ); >;
float4 g_vSurfaceRowV < Attribute( "SurfaceMapRowV" ); Default4( 0.0f, 0.0f, 0.0f, -1.0f ); >;

/// World Z of the ROOF over each cell. Separate texture because eight bits cannot carry a height to the
/// precision this test needs.
Texture2D g_tSurfaceHeights < Attribute( "SurfaceHeights" ); SrgbRead( false ); >;

SamplerState g_sSurfaceMap < Filter( BILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

/// Optional drop shape texture shared across paint and lens rain passes.
/// G encodes the horizontal optical gradient and B encodes the vertical gradient: (gb - 0.5) * 2.
Texture2D g_tWetDropShape < Attribute( "WetDropShape" ); SrgbRead( false ); >;
SamplerState g_sWetDropShape < Filter( BILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

/// POINT, unlike the channels above. Heights are a step function - the street and the deck over it are
/// different cells with a cliff between them - and interpolating across that cliff invents ground that is
/// at neither level, right where the test has to be sharpest.
SamplerState g_sSurfaceHeights < Filter( POINT ); AddressU( CLAMP ); AddressV( CLAMP ); >;

/// All four baked channels at a world position, or "open, untravelled, flat, dry" where there is no map.
float4 WetSurfaceData( float3 positionWs )
{
	if ( g_flSurfaceMapOn < 0.5f )
		return float4( 1.0f, 0.0f, 0.0f, 0.0f );

	float4 ws = float4( positionWs, 1.0f );
	float2 uv = float2( dot( g_vSurfaceRowU, ws ), dot( g_vSurfaceRowV, ws ) );

	if ( any( uv < 0.0f ) || any( uv > 1.0f ) )
		return float4( 1.0f, 0.0f, 0.0f, 0.0f );

	return g_tSurfaceMap.SampleLevel( g_sSurfaceMap, uv, 0 );
}

/// 1 = open to the sky, 0 = something solid overhead.
///
/// Falls back to 1 wherever it cannot answer - no map, or outside it - because "assume it is raining on
/// you" is the safe default: a surface that should have been dry merely looks wet, whereas the opposite
/// dries out the whole world the moment the map goes missing. That is not hypothetical; it is exactly
/// what the runtime version did twice.
float WetSkyAccess( float3 positionWs )
{
	if ( g_flSurfaceMapOn < 0.5f )
		return 1.0f;

	float4 ws = float4( positionWs, 1.0f );
	float2 uv = float2( dot( g_vSurfaceRowU, ws ), dot( g_vSurfaceRowV, ws ) );

	if ( any( uv < 0.0f ) || any( uv > 1.0f ) )
		return 1.0f;

	float openness = g_tSurfaceMap.SampleLevel( g_sSurfaceMap, uv, 0 ).r;
	float roofWs = g_tSurfaceHeights.SampleLevel( g_sSurfaceHeights, uv, 0 ).r;

	// Is there something above THIS pixel? That is the whole question, and asking it against the roof is
	// what lets one value per column serve two levels at once: the road inside a tunnel has the tunnel
	// over it and comes out dry, while the deck that forms somebody else's tunnel has nothing over itself
	// and stays wet. Asking instead whether the pixel sat near the bottom of the column - which is what
	// this did first - marked every tunnel road as an elevated deck and handed it back its open sky.
	float sheltered = smoothstep( positionWs.z + 60.0f, positionWs.z + 260.0f, roofWs );

	return lerp( 1.0f, openness, sheltered );
}

//---- Which way is the sky --------------------------------------------------------------------------

/// How much falling rain a surface actually catches, from which way it faces.
///
/// Rain arrives from above, so this is not a detail - it is the difference between a wet world and a world
/// dipped in varnish. The underside of a bridge deck, a soffit, the roof of a tunnel and the inside of an
/// arch are all bone dry in the heaviest storm, and they all share their material with a top face that is
/// soaking. Only the shader can tell them apart, because only the shader knows the normal.
///
/// Vertical walls sit in between: wind-driven rain and runoff do wet them, just less and more streakily,
/// which is what `wallExposure` is for. The smoothstep across horizontal keeps a bevel or a rounded kerb
/// from showing a hard line where wet meets dry.
float WetExposure( float3 normalWs, float wallExposure )
{
	float up = normalWs.z;

	// Hoods, boots, and fenders are sloped 15-35 deg - give them full 1.0 rain catchment
	float skyward = saturate( up * 1.5f + 0.25f );
	float notUnder = smoothstep( -0.15f, 0.05f, up );

	return lerp( wallExposure, 1.0f, skyward ) * notUnder;
}


//---- The stage road ----------------------------------------------------------------------------------
//
// Techniques adapted from Screen Space Shaders by Ascii1457 (S.T.A.L.K.E.R. Anomaly addon, moddb.com/mods/
// stalker-anomaly/addons/screen-space-shaders): "IMPROVED GLOSS & WET SURFACES" (rain_patch_normal.ps and the gloss
// rebuild), "Rain - Puddles" (deffer_impl_flat.ps) and the ripples of screenspace_common_ripples.h, which in turn
// follow Sebastien Lagarde, "Water drop 2b - Dynamic rain and its effects" (2013). Used with the author's
// permission (credit required). Re-written for s&box; no textures from SSS.

/// One ring of a rain drop landing, in a cell of the plane: Lagarde's ring, with the drop mask and the time offset
/// hashed per cell instead of read from a texture. Returns the slope (world xy).
float2 WetRingLayer( float2 uv, float time )
{
	float2 cell = floor( uv );
	float2 f = frac( uv ) - 0.5f;
	float2 h = WetHash2( cell );                                 // 0..1
	float2 centre = ( h - 0.5f ) * 0.4f;                         // the drop lands somewhere in the middle of the cell
	float2 d = f - centre;
	float r = length( d );
	float mask = saturate( 1.0f - r / 0.45f );                   // Lagarde's R: 1 at the impact, 0 at the edge
	float t = frac( WetHash1( cell + 7.13f ) + time );
	float x = clamp( ( t - 1.0f + mask ) * 8.0f, 0.0f, 4.0f );  // the ring travels out as t grows
	float amp = saturate( 0.7f - t ) * mask * sin( x * 3.14159265f ) * ( 1.0f - smoothstep( 0.0f, 4.0f, x ) );
	return ( r > 1e-4f ? d / r : float2( 0, 0 ) ) * amp;
}

/// Three layers of rings at unrelated scales and rates, so no grid shows.
float2 WetRings( float2 uv, float time )
{
	return WetRingLayer( uv, time * 1.05f )
		+ WetRingLayer( uv * 0.61f + float2( 0.31f, 0.57f ), time * 1.31f )
		+ WetRingLayer( uv * 0.87f + float2( 0.73f, 0.19f ), time * 1.58f );
}

/// Distance-LOD rain rings: smoothly drops the 3rd layer beyond 400u (~10m) and 2nd layer beyond 540u (~14m).
float2 WetRingsLod( float2 uv, float time, float dist )
{
	float2 slope = WetRingLayer( uv, time * 1.05f );
	float w2 = 1.0f - smoothstep( 360.0f, 540.0f, dist );
	if ( w2 > 0.001f )
		slope += WetRingLayer( uv * 0.61f + float2( 0.31f, 0.57f ), time * 1.31f ) * w2;
	float w3 = 1.0f - smoothstep( 220.0f, 400.0f, dist );
	if ( w3 > 0.001f )
		slope += WetRingLayer( uv * 0.87f + float2( 0.73f, 0.19f ), time * 1.58f ) * w3;
	return slope;
}

/// Wet a road surface that has real detail maps.
///
///  - The film comes on at half the wetness (SSS); standing water lags behind it.
///  - Water fills the relief FROM BELOW: the cavity (AO) is a height proxy, so the pores and joints fill first and
///    turn to mirror while the stone tops stay matt and keep their shape. Not a varnish over everything.
///  - Wet roughness is the dry one raised to a power (SSS's gloss rebuild): rough texels stay rough, smooth ones
///    get smoother, so the material keeps its contrast.
///  - Puddles on the flat, where a noise rises above a level that falls as the ground soaks; on loose ground they
///    sit in the hollows. Darker, near-mirror, rippled by the rain.
///  - Porous ground darkens more than sealed ground (Lagarde): asphalt a little, sand a lot.
///  - Ring ripples where rain lands on water (pores, film, puddles), faded out with distance.
#if ( PROGRAM != VFX_PROGRAM_CS )
void WetRoad( float3 positionWs, float3 geoNormalWs, float cavity, float wetness, float rainNow, float time,
	float flatten, float waterLevel, float puddles, float porosity, float gloss,
	inout float3 albedo, inout float3 normalWs, inout float roughness )
{
	if ( wetness <= 0.001f )
		return;

	float3 geoN = WetSafeNormalize3( geoNormalWs, float3( 0.0f, 0.0f, 1.0f ) );
	float exposure = WetExposure( geoN, 0.3f ) * WetSkyAccess( positionWs );
	float wRaw = saturate( wetness ) * exposure;
	if ( wRaw <= 0.001f )
		return;
	float film = saturate( wRaw * 2.0f );

	// the pores fill from below
	float hgt = saturate( ( cavity - 0.6f ) / 0.4f );
	float fill = saturate( ( wRaw * 0.6f * waterLevel - hgt ) * 4.0f );   // SSS: only the low half of the relief floods

	float dist = length( g_vCameraPositionWs - positionWs );

	// puddles: on the flat only, where the noise rises above a level that falls as the ground soaks
	float p = 0.0f;
	float tilt = max( abs( geoN.x ), abs( geoN.y ) );
	if ( puddles > 0.001f && tilt < 0.1f )
	{
		float fineLod = 1.0f - smoothstep( 1600.0f, 2800.0f, dist );
		float nFine = 0.5f;
		if ( fineLod > 0.001f )
			nFine = lerp( 0.5f, WetValue( positionWs.xy / 53.0f + 11.3f ), fineLod );
		float n = WetValue( positionWs.xy / 140.0f ) * 0.65f + nFine * 0.35f;
		float level = 1.0f - 0.45f * puddles * wRaw;
		p = saturate( ( n - level ) * 8.0f );
		p *= saturate( ( 0.1f - tilt ) * 13.0f );
		p *= lerp( 1.0f, 1.0f - hgt, saturate( 1.0f - flatten ) );   // loose ground: water stands in the hollows
		p = smoothstep( 0.0f, 0.3f, p );
	}

	// water flattens: the filled pores and the puddles take the face's own normal
	normalWs = WetSafeNormalize3( lerp( normalWs, geoN, saturate( max( fill * flatten, p ) ) ), geoN );

	// rings where the rain lands on water, faded with distance (which also keeps them from shimmering far off)
	float rain = rainNow > 0.01f ? clamp( rainNow * 1.4f, 0.7f, 2.0f ) : 0.0f;
	float flatFace = smoothstep( 0.75f, 0.8f, geoN.z );
	float ringAmp = rain * flatFace * ( 1.0f - smoothstep( 300.0f, 590.0f, dist ) ) * ( 0.25f * film + 0.6f * max( fill, p ) );
	if ( ringAmp > 0.001f )
	{
		float3 axis = abs( geoN.x ) < 0.95f ? float3( 1.0f, 0.0f, 0.0f ) : float3( 0.0f, 1.0f, 0.0f );
		float3 T = WetSafeNormalize3( axis - geoN * dot( axis, geoN ), float3( 0.0f, 1.0f, 0.0f ) );
		float3 B = cross( geoN, T );
		float2 s = WetRingsLod( positionWs.xy / 5.0f, time, dist ) * ringAmp;
		normalWs = WetSafeNormalize3( normalWs - T * s.x - B * s.y, normalWs );
	}

	// roughness: the dry value to a power, then the filled pores and the puddles to a mirror (never below what
	// SSR holds steady)
	float dry = roughness;
	float r = pow( max( saturate( dry ), 1e-4f ), lerp( 1.0f, 2.0f, film ) );
	r = lerp( r, 0.10f, fill );
	r = lerp( r, 0.07f, p );
	roughness = max( lerp( dry, r, gloss ), 0.06f );

	// porous ground drinks the light; a puddle is darker still
	albedo *= lerp( 1.0f, lerp( 1.0f, 0.45f, porosity ), film );
	albedo *= lerp( float3( 1, 1, 1 ), float3( 0.66f, 0.63f, 0.60f ), p );
}

// CPU StageRoadPuddles.Sample parity: road grade, crossfall, ruts and crown drainage.
float RoadPuddleFactor( float2 worldXY, float3 geoNormalWs, float2 forward2D, float2 right2D,
	float signedLat, float halfWidth, float alongDist, float wetness, float puddles )
{
	if ( wetness <= 0.35f || geoNormalWs.z <= 0.72f )
		return 0.0f;
	float hw = max( halfWidth, 60.0f );
	float u = clamp( signedLat / hw, -1.25f, 1.25f );
	float absU = abs( u );
	if ( absU >= 1.18f )
		return 0.0f;
	float grade = abs( geoNormalWs.x * forward2D.x + geoNormalWs.y * forward2D.y );
	if ( grade >= 0.085f )
		return 0.0f;
	float crossDown = geoNormalWs.x * right2D.x + geoNormalWs.y * right2D.y;
	float gradeHold = saturate( ( 0.085f - grade ) / 0.055f );
	float flatBonus = saturate( ( 0.028f - grade ) / 0.028f ) * 0.07f;
	float camberMag = abs( crossDown );
	float camberAlign = crossDown * u;
	float camberPool = saturate( camberAlign * 14.0f ) * smoothstep( 0.20f, 0.82f, absU ) * 0.16f;
	float camberDrain = saturate( -camberAlign * 14.0f ) * 0.35f;
	float rutArg = ( absU - 0.48f ) / 0.17f;
	float rut = exp( -rutArg * rutArg ) * 0.10f * saturate( 1.0f - camberMag * 10.0f );
	float crownArg = absU / 0.20f;
	float crownDrain = exp( -crownArg * crownArg ) * 0.08f * saturate( 1.0f - camberMag * 12.0f );
	float vergeFade = 1.0f - smoothstep( 0.92f, 1.18f, absU );
	float nBroad = WetValue( worldXY / 410.0f ) * 0.62f + WetValue( worldXY / 155.0f + 11.3f ) * 0.38f;
	float nRut = WetValue( float2( alongDist / 340.0f, u * 3.2f + 5.7f ) );
	float basin = lerp( nBroad, nRut, 0.35f ) + flatBonus + camberPool + rut - camberDrain - crownDrain;
	float thresh = lerp( 0.78f, 0.56f, saturate( puddles ) );
	float raw = saturate( ( basin - thresh ) * 5.0f );
	float p = raw * raw * ( 3.0f - 2.0f * raw );
	p *= gradeHold * vergeFade * smoothstep( 0.35f, 0.88f, saturate( wetness ) ) * smoothstep( 0.72f, 0.90f, geoNormalWs.z );
	return saturate( p );
}

// Stage road variant; WetRoad above remains unchanged for its other callers.
void WetStageRoad( float3 posWs, float3 geoNormalWs, float2 forward2D, float2 right2D,
	float signedLat, float halfWidth, float alongDist, float ao, float wetness, float rainNow, float time,
	float flatten, float waterLevel, float puddles, float porosity, float gloss,
	inout float3 albedo, inout float3 normalWs, inout float roughness )
{
	if ( wetness <= 0.001f )
		return;
	float3 geoN = WetSafeNormalize3( geoNormalWs, float3( 0.0f, 0.0f, 1.0f ) );
	float sky = WetSkyAccess( posWs );
	float w = saturate( wetness ) * WetExposure( geoN, 0.35f ) * sky;
	if ( w <= 0.001f )
		return;
	float film = saturate( w * 2.0f );
	float hgt = saturate( ( ao - 0.6f ) / 0.4f );
	float fill = saturate( ( w * 0.6f * waterLevel - hgt ) * 4.0f );
	float p = RoadPuddleFactor( posWs.xy, geoN, forward2D, right2D,
		signedLat, halfWidth, alongDist, w, puddles ) * sky;
	normalWs = WetSafeNormalize3( lerp( normalWs, geoN, saturate( max( fill * flatten, p * 0.96f ) ) ), geoN );
	if ( rainNow > 0.01f )
	{
		float dist = length( g_vCameraPositionWs - posWs );
		float rain = clamp( rainNow * 1.4f, 0.7f, 2.0f );
		float ringAmp = rain * smoothstep( 0.72f, 0.85f, geoN.z )
			* ( 1.0f - smoothstep( 300.0f, 590.0f, dist ) ) * ( 0.25f * film + 0.85f * max( fill, p ) );
		if ( ringAmp > 0.001f )
		{
			float3 axis = abs( geoN.x ) < 0.95f ? float3( 1.0f, 0.0f, 0.0f ) : float3( 0.0f, 1.0f, 0.0f );
			float3 T = WetSafeNormalize3( axis - geoN * dot( axis, geoN ), float3( 0.0f, 1.0f, 0.0f ) );
			float3 B = cross( geoN, T );
			float2 slope = WetRingsLod( posWs.xy / 5.0f, time, dist ) * ringAmp;
			normalWs = WetSafeNormalize3( normalWs - T * slope.x - B * slope.y, normalWs );
		}
	}
	float dry = roughness;
	float rWet = lerp( dry, pow( max( saturate( dry ), 1e-4f ), lerp( 1.0f, 2.0f, film ) ), gloss );
	roughness = max( lerp( rWet, lerp( 0.16f, 0.06f, gloss ), max( fill, p ) ), 0.06f );
	albedo *= lerp( 1.0f, lerp( 1.0f, 0.45f, porosity ), film );
	albedo *= lerp( 1.0f, 0.82f, p );
}

//---- The two entry points --------------------------------------------------------------------------

/// Wet a GROUND-ish surface that has its own normal map and roughness.
///
/// `flatten` is how completely water fills this material's relief at full wetness - 1 for smooth asphalt,
/// lower for something coarse like cobbles that still shows its shape when soaked.
///
/// `wallExposure` is how wet a VERTICAL face of this material gets relative to a horizontal one; downward
/// faces are always dry. See <see cref="WetExposure"/>.
void WetSurface( float2 uv, float3 positionWs, float wetness, float rainNow, float time, float flatten,
	float wallExposure, inout float3 albedo, inout float3 normalWs, inout float roughness )
{
	if ( wetness <= 0.001f )
		return;

	// Decided from the surface normal BEFORE the film flattens it - otherwise a soaked face would pull its
	// own normal upright and then claim it was facing the sky all along.
	float w = saturate( wetness ) * WetExposure( normalWs, wallExposure ) * WetSkyAccess( positionWs );
	if ( w <= 0.001f )
		return;

	float3x3 frame = WetFrame( normalWs, positionWs, uv );

	// Water fills the relief: pull the normal toward the geometric face as the film deepens.
	normalWs = WetSafeNormalize3( lerp( normalWs, frame[2], w * flatten ), normalWs );

	// ...then put the film's own surface on top, but only while rain is actually falling into it.
	// Amplitude rides on the active rain rate: a
	// road that is merely still wet after the shower has a flat film, not a chopping one.
	float3 toCamWs = g_vCameraPositionWs - positionWs;
	float dist = length( toCamWs );
	float rippleFade = 1.0f - smoothstep( 300.0f, 650.0f, dist );
	if ( rainNow > 0.01f && rippleFade > 0.001f )
	{
		float2 ripple = WetRippleSlope( uv, time ) * ( 0.014f * w * saturate( rainNow ) * rippleFade );
		normalWs = WetBend( normalWs, frame, ripple );
	}

	// Film reflection falloff shaped for readable wet tarmac at driving angles:
	//
	// pow( |NdotV|, 0.2 ) peaks looking down at nearby tarmac and softens gently towards the horizon
	// instead of blowing out into a solid mirror strip, so the wet road stays readable
	// rather than a sheet of glass stretching away. The exponent is tiny, so it is a lean, not a mask.
	//
	// Using a per-pixel normal rather than a flat projection keeps wet specular breakup consistent
	// across banked and uneven road surfaces while preserving readability at distance.
	float3 viewWs = WetSafeNormalize3( toCamWs, float3( 0.0f, 0.0f, 1.0f ) );
	float facing = pow( saturate( abs( dot( normalWs, viewWs ) ) ) + 1e-4f, 0.2f );
	float mirror = w * facing;

	// Smooth, but never a perfect mirror - below about 0.08 SSR starts strobing off the screen edge.
	roughness = lerp( roughness, max( roughness * 0.16f, 0.13f ), mirror );

	// Light that enters the film mostly does not come back - but not as much as physics would have
	// it. Pulling the albedo darkening back from 0.55 to 0.72 keeps night-time neon and streetlamp
	// reflections readable instead of sinking wet asphalt to near-black.
	albedo *= lerp( 1.0f, 0.72f, w );
}

/// Wet a PAINTED surface - a car body. No relief to fill, so this is beads and sheen only.
///
/// Beads are placed in UV space and run "down" in +V, which is close enough to down on a car body that it
/// reads correctly without needing the world-space gravity direction.
///
/// A car keeps more water on its flanks than a wall does - a vertical panel is smooth, sheds slowly and is
/// constantly re-wetted by its own spray - so the wall exposure here is high rather than a token amount.
/// The floorpan and wheel-arch roofs still come out dry, which is the point.
void WetPaint( float2 uv, float3 positionWs, float wetness, float rainNow, float time, float beadDensity,
	inout float3 albedo, inout float3 normalWs, inout float roughness )
{
	if ( wetness <= 0.001f )
		return;

	float w = saturate( wetness ) * WetExposure( normalWs, 0.85f ) * WetSkyAccess( positionWs );
	if ( w <= 0.001f )
		return;

	float3x3 frame = WetFrame( normalWs, positionWs, uv );

	// Deep glossy clearcoat wet look
	roughness = lerp( roughness, max( roughness * 0.12f, 0.018f ), w );
	albedo *= lerp( 1.0f, 0.80f, w );

	float rain = saturate( rainNow );
	if ( rain > 0.01f )
	{
		// Layer 0: High-density hydrophobic micro-beading
		float covMicro, menMicro;
		float2 slopeMicro = WetMicroBeadSlope( uv, beadDensity * 2.4f, covMicro, menMicro );

		// Layer 1: Medium active trickling droplets
		float cov1, men1, cov2, men2, covRiv, menRiv;
		float2 slope1 = WetBeadSlope( uv, time, beadDensity, cov1, men1 );

		// Layer 2: Rotated secondary droplet field
		const float cos41 = 0.7547f;
		const float sin41 = 0.6560f;
		float2 rotUv = float2( uv.x * cos41 - uv.y * sin41, uv.x * sin41 + uv.y * cos41 ) * 1.618f + 13.37f;
		float2 slope2 = WetBeadSlope( rotUv, time * 1.25f, beadDensity * 0.75f, cov2, men2 );

		// Layer 3: Running rivulets (meandering water streams streaming backwards with airflow)
		float verticality = saturate( 1.0f - normalWs.z * normalWs.z * 0.7f );
		float2 slopeRiv = WetRivuletSlope( uv, time, beadDensity * 0.22f, covRiv, menRiv );
		covRiv *= verticality;

		float beadCov = max( covMicro * 0.85f, max( cov1, cov2 * 0.75f ) );
		float beadMen = max( menMicro * 0.85f, max( men1, men2 * 0.75f ) );
		float2 beadSlope = slope1;
		if ( cov2 * 0.75f > cov1 && cov2 * 0.75f > covMicro * 0.85f )
			beadSlope = slope2;
		else if ( covMicro * 0.85f > cov1 )
			beadSlope = slopeMicro;

		float coverage = max( beadCov, covRiv );
		float meniscus = max( beadMen, menRiv );
		float2 slope = ( beadCov >= covRiv ? beadSlope : slopeRiv );

		// Horizontal water sheeting on roof, hood and trunk/boot
		float horizonFactor = saturate( normalWs.z * normalWs.z );
		if ( horizonFactor > 0.65f )
		{
			float2 airDir = GetWindDirection();
			float2 sheetDir = WetSafeNormalize2( airDir + float2( 0.0f, 0.5f ), float2( 0.0f, 1.0f ) );
			slope += sheetDir * saturate( time * 0.8f + saturate( g_flCarSpeedFrac ) * 1.5f ) * 0.3f * coverage;
		}

		// Steep 3D normal curvature that breaks direct spotlight highlights into crisp bead crescents
		normalWs = WetBend( normalWs, frame, slope * 1.65f * rain * w );

		// Water drops and rivulets are ultra-glossy mirror water
		roughness = lerp( roughness, 0.001f, coverage * rain * w );

		// Contact meniscus darkens paint around droplet edge, giving strong 3D contrast in bright spotlights
		albedo *= ( 1.0f - meniscus * coverage * rain * w * 0.60f );

		// Crystalline specular sparkle in droplet apex
		albedo += coverage * ( 1.0f - meniscus ) * rain * w * 0.18f;
	}
}

//---- Windshield Wipers (Static Arc Cleared Mask, Boundary Ridge & Infiltration Breakup) ----

void WiperArcMask( float2 uv, float time, float speed, out float cleared, out float ridge, out float leak )
{
	// Dual-wiper geometric sweep coverage (driver arc + passenger arc)
	float2 dDriver = uv - float2( 0.22f, -0.06f );
	float rDriver = length( dDriver );
	float thDriver = 0.0f;
	if ( rDriver > 1e-5f )
		thDriver = atan2( dDriver.y, dDriver.x );
	float inDriver = ( 1.0f - smoothstep( 0.94f, 0.98f, rDriver ) ) * smoothstep( 0.04f, 0.12f, rDriver )
	               * smoothstep( 0.25f, 0.38f, thDriver ) * ( 1.0f - smoothstep( 2.62f, 2.75f, thDriver ) );

	float2 dPass = uv - float2( 0.65f, -0.06f );
	float rPass = length( dPass );
	float thPass = 0.0f;
	if ( rPass > 1e-5f )
		thPass = atan2( dPass.y, dPass.x );
	float inPass = ( 1.0f - smoothstep( 0.91f, 0.95f, rPass ) ) * smoothstep( 0.04f, 0.12f, rPass )
	             * smoothstep( 0.25f, 0.38f, thPass ) * ( 1.0f - smoothstep( 2.52f, 2.65f, thPass ) );

	cleared = saturate( inDriver + inPass );

	// Heavy water accumulation ridge along the wiper turnaround arc boundaries
	float distDriver = ( rDriver - 0.95f ) * 35.0f;
	float distPass = ( rPass - 0.92f ) * 35.0f;
	float ridgeDriver = exp( -( distDriver * distDriver ) ) * inDriver;
	float ridgePass = exp( -( distPass * distPass ) ) * inPass;
	ridge = saturate( max( ridgeDriver, ridgePass ) * 1.2f );

	// Periodic cycle of water trickling into the cleared sector and getting swept/broken up
	float cycle = frac( time * speed );
	// Periodic wipe pulse sweeps water away
	float wipePulse = smoothstep( 0.0f, 0.15f, cycle ) * ( 1.0f - smoothstep( 0.15f, 0.40f, cycle ) );

	// Organic meandering water leak from the roof down into the top edge of the arc
	float leakNoise = sin( uv.x * 32.0f + sin( uv.y * 18.0f ) * 4.0f ) * 0.025f;
	float leakReach = ( 0.065f + leakNoise ) * smoothstep( 0.0f, 0.60f, cycle );
	float inLeak = 0.0f;
	if ( leakReach > 1e-4f )
		inLeak = ( 1.0f - smoothstep( 0.96f - leakReach, 0.96f, rDriver ) ) * inDriver;

	// Infiltrating leak collapses and breaks up sharply when the wipe pulse arrives
	leak = inLeak * ( 1.0f - wipePulse * 0.92f );
}

/// Wet a CAR GLASS / WINDSHIELD surface: beads, rivulets, wipers, and transparent refraction.
void WetGlass( float2 uv, float3 positionWs, float wetness, float rainNow, float time, float beadDensity,
	bool hasWipers, float wiperSpeed,
	inout float3 albedo, inout float3 normalWs, inout float roughness, inout float opacity )
{
	if ( wetness <= 0.001f )
		return;

	// Car glass is exposed to rain
	float w = saturate( wetness ) * WetSkyAccess( positionWs );
	if ( w <= 0.001f )
		return;

	float3x3 frame = WetFrame( normalWs, positionWs, uv );

	// Glass gets ultra-glossy under rain
	roughness = lerp( roughness, 0.004f, w );

	float rain = saturate( rainNow );
	if ( rain > 0.01f )
	{
		// Fine micro-beads
		float covMicro, menMicro;
		float2 slopeMicro = WetMicroBeadSlope( uv, beadDensity * 2.2f, covMicro, menMicro );

		float cov1, men1, cov2, men2, covRiv, menRiv;
		float2 slope1 = WetBeadSlope( uv, time, beadDensity, cov1, men1 );

		const float cos37 = 0.7986f;
		const float sin37 = 0.6018f;
		float2 rotUv = float2( uv.x * cos37 - uv.y * sin37, uv.x * sin37 + uv.y * cos37 ) * 1.45f + 8.13f;
		float2 slope2 = WetBeadSlope( rotUv, time * 1.3f, beadDensity * 0.7f, cov2, men2 );

		// Running rivulets streaming down windshield & side windows
		float2 slopeRiv = WetRivuletSlope( uv, time, beadDensity * 0.25f, covRiv, menRiv );

		float beadCov = max( covMicro * 0.8f, max( cov1, cov2 * 0.7f ) );
		float beadMen = max( menMicro * 0.8f, max( men1, men2 * 0.7f ) );
		float2 beadSlope = ( cov1 >= cov2 * 0.7f ? slope1 : slope2 );
		if ( covMicro * 0.8f > max( cov1, cov2 * 0.7f ) )
			beadSlope = slopeMicro;

		float coverage = max( beadCov, covRiv );
		float meniscus = max( beadMen, menRiv );
		float2 slope = ( beadCov >= covRiv ? beadSlope : slopeRiv );

		// Optional dual windshield wipers (only when enabled on windshields, disabled on headlights)
		if ( hasWipers )
		{
			float cleared, ridge, leak;
			WiperArcMask( uv, time, wiperSpeed, cleared, ridge, leak );

			// Droplets rapidly disappear inside cleared arc (leaving clear glass)
			// But allow small periodic infiltration streams (leak) to trickle down and break up
			float keepMask = saturate( ( 1.0f - cleared * 0.94f ) + leak * 0.85f );
			coverage *= keepMask;

			// Dense refractive water ridge along the top boundary
			coverage = saturate( coverage + ridge * 0.85f );
			slope += float2( 0.0f, 2.2f ) * ridge * rain * w;
		}

		// Windshield sheeting at speed
		float horizonFactor = saturate( normalWs.z * normalWs.z );
		if ( horizonFactor > 0.45f )
		{
			float2 airDir = GetWindDirection();
			float2 sheetDir = WetSafeNormalize2( airDir + float2( 0.0f, 0.5f ), float2( 0.0f, 1.0f ) );
			slope += sheetDir * saturate( time * 0.8f + saturate( g_flCarSpeedFrac ) * 1.5f ) * 0.25f * coverage;
		}

		// Strong 3D normal curvature across droplets and running streams
		normalWs = WetBend( normalWs, frame, slope * 2.8f * rain * w );
		roughness = lerp( roughness, 0.001f, coverage * rain * w );

		// Water droplets on glass catch white specular glints and light scattering
		albedo += coverage * float3( 0.55f, 0.60f, 0.68f ) * ( 1.0f - meniscus * 0.5f ) * rain * w;

		// Water droplets blur transparency slightly
		opacity = saturate( opacity + coverage * 0.35f * rain * w );
	}
}

// Fallback overload for 10-parameter callers
void WetGlass( float2 uv, float3 positionWs, float wetness, float rainNow, float time, float beadDensity,
	inout float3 albedo, inout float3 normalWs, inout float roughness, inout float opacity )
{
	WetGlass( uv, positionWs, wetness, rainNow, time, beadDensity, false, 0.85f, albedo, normalWs, roughness, opacity );
}

/// Wet a 3D stage prop, boulder, barrier, bench or steel guard rail with full complex-shader parity:
///  - Sky-access and normal-exposure gated (undersides and sheltered service bays remain bone dry).
///  - AO cavity pore-fill: crevices fill and turn glossy before high spots, preserving relief contrast.
///  - Upward-facing horizontal tops collect thin puddles and animated raindrop impact rings (distance-LOD faded).
///  - Vertical walls catch subtle running sheen and darkened porous absorption without looking varnished.
void WetPropSurface( float3 positionWs, float3 geoNormalWs, float cavity, float wetness, float rainNow, float time,
	float porosity, float gloss, float puddles, float wallExposure,
	inout float3 albedo, inout float3 normalWs, inout float roughness )
{
	if ( wetness <= 0.001f )
		return;

	float3 geoN = WetSafeNormalize3( geoNormalWs, float3( 0.0f, 0.0f, 1.0f ) );
	float wRaw = saturate( wetness ) * WetExposure( geoN, wallExposure ) * WetSkyAccess( positionWs );
	if ( wRaw <= 0.001f )
		return;

	float film = saturate( wRaw * 1.8f );
	float hgt = saturate( ( cavity - 0.55f ) / 0.45f );
	float fill = saturate( ( wRaw * 0.65f - hgt ) * 3.5f );

	float dist = length( g_vCameraPositionWs - positionWs );
	float upFace = smoothstep( 0.65f, 0.90f, geoN.z );

	// Thin standing water on flat upward-facing prop tops (barriers, boulders, crates, benches)
	float p = 0.0f;
	if ( puddles > 0.001f && upFace > 0.001f )
	{
		float n = WetValue( positionWs.xy / 42.0f + float2( 3.7f, 8.1f ) );
		float level = 1.0f - 0.48f * puddles * wRaw;
		p = smoothstep( 0.0f, 0.35f, saturate( ( n - level ) * 6.0f ) ) * upFace;
	}

	// Water flattens normal in filled crevices and pooled tops
	float flatten = saturate( max( fill * 0.55f * upFace, p * 0.85f ) );
	normalWs = WetSafeNormalize3( lerp( normalWs, geoN, flatten ), geoN );

	// Raindrop impact rings on wet upward faces during active rain (distance-LOD faded)
	float rain = rainNow > 0.01f ? clamp( rainNow * 1.35f, 0.6f, 1.8f ) : 0.0f;
	float ringAmp = rain * upFace * ( 1.0f - smoothstep( 260.0f, 520.0f, dist ) ) * ( 0.22f * film + 0.55f * max( fill, p ) );
	if ( ringAmp > 0.001f )
	{
		float3 axis = abs( geoN.x ) < 0.95f ? float3( 1.0f, 0.0f, 0.0f ) : float3( 0.0f, 1.0f, 0.0f );
		float3 T = WetSafeNormalize3( axis - geoN * dot( axis, geoN ), float3( 0.0f, 1.0f, 0.0f ) );
		float3 B = cross( geoN, T );
		float2 s = WetRingsLod( positionWs.xy / 4.5f, time, dist ) * ringAmp;
		normalWs = WetSafeNormalize3( normalWs - T * s.x - B * s.y, normalWs );
	}

	// Running-water vertical streak modulation during active rain on exposed walls/posts/rails
	float wallMask = saturate( 1.0f - abs( geoN.z ) ) * smoothstep( -0.1f, 0.1f, geoN.z );
	float wallStreak = 0.0f;
	if ( rain > 0.01f && wallMask > 0.05f )
	{
		float streakLod = 1.0f - smoothstep( 300.0f, 700.0f, dist );
		if ( streakLod > 0.001f )
		{
			float2 wallUv = float2( ( positionWs.x + positionWs.y ) * 0.14f, positionWs.z * 0.035f + time * 0.45f );
			wallStreak = smoothstep( 0.52f, 0.88f, WetValue( wallUv ) ) * wallMask * streakLod * rain * wRaw;
		}
	}

	// Gloss rebuild: rough materials stay contrasty, wet film/pores/puddles drop roughness safely above SSR strobe floor
	float dry = saturate( roughness );
	float r = pow( max( dry, 1e-4f ), lerp( 1.0f, 1.85f, film ) );
	r = lerp( r, max( 0.11f, dry * 0.35f ), fill );
	r = lerp( r, 0.08f, p );
	r = lerp( r, max( 0.10f, r * 0.55f ), wallStreak * 0.7f );
	roughness = max( lerp( dry, r, saturate( gloss ) ), 0.06f );

	// Porous darkening (wood/stone/concrete/mud darken noticeably; sealed paint/metal barely darken)
	albedo *= lerp( 1.0f, lerp( 1.0f, 0.48f, saturate( porosity ) ), film );
	albedo *= lerp( 1.0f, 0.72f, p );
}
#endif

/// Per-channel finite & non-negative HDR radiance clamp so no stage shader can emit NaN, +Inf, or negative
/// radiance into RGBA16F EnvmapProbe captures (where envmap_filtering.slangh applies pow(x, 1/2.2) with
/// negative mip 5/6 filter weights).
float3 WetSanitizeRadiance( float3 c, float maxVal )
{
	return float3(
		( isnan( c.x ) || isinf( c.x ) ) ? 0.0f : clamp( c.x, 0.0f, maxVal ),
		( isnan( c.y ) || isinf( c.y ) ) ? 0.0f : clamp( c.y, 0.0f, maxVal ),
		( isnan( c.z ) || isinf( c.z ) ) ? 0.0f : clamp( c.z, 0.0f, maxVal )
	);
}

#endif
