#ifndef SPACE_CAR_WATER_HLSL
#define SPACE_CAR_WATER_HLSL

//=========================================================================================================
// Water on a car: drops that stand, drops that run, the wet line a runner leaves, and rivulets.
// Used by car_glass.shader and car_paint.shader; include wet_common.hlsl first (hashes, weather attributes).
//
// WHY NOT UV, as WetPaint / WetGlass in wet_common.hlsl did. Automotive mesh UVs often vary wildly from ~70 to
// thousands of inches per unit (median ~200), so a "120 per UV" bead was 1-5 mm on one pane, a smear on the next, and
// a few pixels at best from the driver's seat - which is why the rain on the glass and the body read as nothing. And
// on the body the atlas islands lie every which way, so "+V is down" sent the water sideways and up.
//
// Here the drops live in the car's OWN space (object space: body parts sit at identity under the car, so it
// is the car's space too), sized in inches, and "down" is the car's -Z. Three planar projections (faces looking
// along X, along Y, along Z), each with the water's way across it: gravity along the face plus the air the car drives
// into. Where two overlap the drop with the higher weighted coverage wins outright - an average would show every drop
// of both at half strength, a ghost grid.
//
// NO BRANCHES ON PER-PIXEL VALUES - no continue, no early return, no [branch] on a pixel's data: everything is worked
// out and the winner picked with selects. The car glass's compile went from 20 s to five minutes as branches piled up
// in front of its lighting (the compiler checks every texture read in the engine's lighting for uniform control flow,
// once per way through the code that reaches it), and once it stalled the editor. A few more ALU per wet pixel is the
// cheaper side of that trade.
//=========================================================================================================

struct CarDrops
{
	float  Coverage; // 0..1 water on this pixel (drops, trails and streams)
	float  Rim;      // 0..1 near a drop's edge, where its surface is steepest
	float3 TiltOs;   // outward tilt of the water surface, object space, along the face (add to the normal)
	float  Radius;   // inches, of the drop this pixel is in - how far its lens reaches
	float  Haze;     // 0..1 the share of the field too fine for this pixel, to be shown as an even film
};

float3 CarSafeNormalize3( float3 v, float3 fallback )
{
	float lenSq = dot( v, v );
	return lenSq > 1e-12f ? v * rsqrt( lenSq ) : fallback;
}

/// Slope of a spherical cap at fractional radius rho, for a drop meeting the surface at asin( sinA ). Water on glass
/// sits at 60-90 degrees; the steep edge is what turns the image over inside a bead and darkens its rim.
float CarDropCap( float rho, float sinA )
{
	float s = saturate( rho ) * sinA;
	return s * rsqrt( max( 1.0f - s * s, 0.05f ) );
}

/// One field of drops on a plane. p in inches; cell = inches per cell; fill = share of cells holding a drop; run =
/// share of those that have let go and slide; dir = unit way the water runs on this plane, flow = 0..1 how hard.
/// Returns the outward tilt in plane coordinates; coverage, rim and radius (inches) of the winning drop.
///
/// Reach: a standing drop sits within 0.25 of its cell centre with a radius up to 0.34 cells, a runner within 1.0 with
/// up to 0.36 - so the 3x3 neighbourhood holds every drop that can touch this pixel.
float2 CarDropField( float2 p, float cell, float fill, float run, float2 dir, float flow, float clock, float seed,
	out float coverage, out float rim, out float radius )
{
	coverage = 0.0f;
	rim = 0.0f;
	radius = 0.0f;
	float2 tilt = float2( 0.0f, 0.0f );

	float2 g = p / max( cell, 1e-4f );
	float2 c = floor( g );
	float2 f = g - c;

	[unroll]
	for ( int y = -1; y <= 1; y++ )
	{
		[unroll]
		for ( int x = -1; x <= 1; x++ )
		{
			float2 n = float2( x, y );
			float2 id = c + n + seed;
			float2 h = WetHash2( id );
			float2 k = WetHash2( id + 17.31f );
			float exists = k.x <= fill ? 1.0f : 0.0f;

			// many small, few big: water beads up in every size at once, and a field of equal drops reads as a texture
			float r = lerp( 0.09f, 0.34f, h.y * h.y * h.y );
			float2 at = n + 0.5f + ( h - 0.5f ) * 0.5f;

			// A runner: heavy enough to let go, it slides with the flow - slow at first, then faster - and a new one
			// gathers behind it. The clock is the car's airflow time (StageWeatherFx), which never jumps, so a change
			// of speed bends the slide instead of teleporting the drops.
			bool runner = k.y < run;
			float t = frac( clock * lerp( 0.18f, 0.45f, h.x ) + k.x * 13.7f );
			float travel = 1.5f * t * t * flow;
			at += runner ? dir * ( travel - 0.75f * flow ) : float2( 0.0f, 0.0f );
			float trail = runner ? travel : 0.0f;
			r = runner ? min( r, 0.24f ) : r;
			float stretch = runner ? 1.0f + 0.5f * t * flow : 1.0f;
			float fade = ( runner ? smoothstep( 0.0f, 0.1f, t ) * ( 1.0f - smoothstep( 0.8f, 1.0f, t ) ) : 1.0f ) * exists;

			float2 d = f - at;
			float along = dot( d, dir );
			float2 side = d - dir * along;

			// the wet line a runner leaves: thin, shallow, thinning out towards where it started
			float w = max( r * 0.3f, 1e-4f );
			float sideLen = length( side );
			float across = sideLen / w;
			float safeTrail = max( trail, 1e-4f );
			float inTrail = ( trail > 1e-4f && along < 0.0f && along > -trail ) ? 1.0f : 0.0f;
			float covT = ( 1.0f - smoothstep( 0.55f, 1.0f, across ) ) * smoothstep( -safeTrail, -safeTrail * 0.5f, along ) * fade * 0.8f * inTrail;
			bool takeT = covT > coverage;
			coverage = takeT ? covT : coverage;
			tilt = takeT ? side / max( sideLen, 1e-4f ) * CarDropCap( across, 0.5f ) : tilt;
			rim = takeT ? 0.5f * smoothstep( 0.5f, 1.0f, across ) : rim;
			radius = takeT ? w * cell : radius;

			// the drop itself, drawn out along the flow while it runs (nothing outside rho = 1: the smoothstep is 0 there)
			float2 q = ( side + dir * ( along / stretch ) ) / max( r, 1e-4f );
			float rho = length( q );
			float covD = ( 1.0f - smoothstep( 0.88f, 1.0f, rho ) ) * fade;
			bool takeD = covD > coverage;
			coverage = takeD ? covD : coverage;
			tilt = takeD ? q / max( rho, 1e-4f ) * CarDropCap( rho, 0.9f ) : tilt;
			rim = takeD ? smoothstep( 0.55f, 0.95f, rho ) : rim;
			radius = takeD ? r * cell : radius;
		}
	}

	return tilt;
}

/// Static fine spray layer (no runners/trails): cell centre sits in [0.25, 0.75] with radius <= 0.34, so a drop
/// can never cross beyond its nearest 2x2 quadrant (min distance from opposite cell >= 0.75 > 0.34).
/// Mathematically identical to a 3x3 CarDropField with run = 0, flow = 0 at ~4.5x lower ALU cost.
float2 CarSprayField( float2 p, float cell, float fill, float seed,
	out float coverage, out float rim, out float radius )
{
	coverage = 0.0f;
	rim = 0.0f;
	radius = 0.0f;
	float2 tilt = float2( 0.0f, 0.0f );

	float2 g = p / max( cell, 1e-4f );
	float2 c = floor( g );
	float2 f = g - c;
	float2 baseOff = float2( f.x < 0.5f ? -1.0f : 0.0f, f.y < 0.5f ? -1.0f : 0.0f );

	[unroll]
	for ( int y = 0; y <= 1; y++ )
	{
		[unroll]
		for ( int x = 0; x <= 1; x++ )
		{
			float2 n = baseOff + float2( x, y );
			float2 id = c + n + seed;
			float2 h = WetHash2( id );
			float2 k = WetHash2( id + 17.31f );
			float exists = k.x <= fill ? 1.0f : 0.0f;

			float r = lerp( 0.09f, 0.34f, h.y * h.y * h.y );
			float2 at = n + 0.5f + ( h - 0.5f ) * 0.5f;
			float2 q = ( f - at ) / max( r, 1e-4f );
			float rho = length( q );
			float covD = ( 1.0f - smoothstep( 0.88f, 1.0f, rho ) ) * exists;
			bool takeD = covD > coverage;
			coverage = takeD ? covD : coverage;
			tilt = takeD ? q / max( rho, 1e-4f ) * CarDropCap( rho, 0.9f ) : tilt;
			rim = takeD ? smoothstep( 0.55f, 0.95f, rho ) : rim;
			radius = takeD ? r * cell : radius;
		}
	}

	return tilt;
}

/// Running water: rivulets that run the whole length of a panel, the head of each a fat bead sliding down, a wet
/// meandering line behind it.
///
/// The UV version (WetRivuletSlope) had these as its own layer; the first object-space version lost them - its runners
/// slid one cell and left a trail thinner than a pixel. Here they are columns across the flow (2.6 units apart, about
/// half of them holding a stream in a downpour), each meandering on two sines, its head going round a 60-unit loop at
/// 4-9 units a second with a 15-35 unit trail - so on a 15-30 unit window most streams cross the whole pane.
///
/// p: plane position, units; dir: unit way the water runs. Returns the outward tilt (plane coordinates), coverage, rim
/// and half-width (units).
float2 CarStreamField( float2 p, float2 dir, float clock, float seed, float density, out float coverage, out float rim, out float radius )
{
	coverage = 0.0f;
	rim = 0.0f;
	radius = 0.0f;
	float2 tilt = float2( 0.0f, 0.0f );

	float2 perp = float2( -dir.y, dir.x );
	float across = dot( p, perp );
	float along = dot( p, dir );

	const float column = 2.6f;
	const float period = 60.0f;
	float col = floor( across / column );

	[unroll]
	for ( int k = -1; k <= 1; k++ )
	{
		float c = col + float( k );
		float2 h = WetHash2( float2( c, seed ) );
		float2 g = WetHash2( float2( c + 0.5f, seed + 3.7f ) );
		float exists = h.x <= density ? 1.0f : 0.0f;

		// where the stream is across its column at this point down it: it wanders, as water finds its way
		float wob = sin( along * lerp( 0.25f, 0.45f, h.y ) + g.x * 6.2832f ) * 0.3f + sin( along * 1.3f + g.y * 6.2832f ) * 0.08f;
		float centre = ( c + 0.5f + ( h.y - 0.5f ) * 0.5f ) * column + wob;
		float d = across - centre;

		// how far the head has gone past this point (0 = the head is here), on a loop so a new stream follows
		float speed = lerp( 4.0f, 9.0f, g.x );
		float head = frac( clock * speed / period + h.y * 3.1f ) * period;
		float behind = frac( ( head - along ) / period ) * period;
		float trail = lerp( 15.0f, 35.0f, g.y );

		// thick at the head, thinning to a wet line towards where it started (none past its tail: t > 1)
		float t = behind / trail;
		float w = lerp( 0.07f, 0.14f, h.x / max( density, 0.01f ) ) * lerp( 1.0f, 0.55f, saturate( t ) );
		w *= 1.0f + 0.8f * ( 1.0f - smoothstep( 0.0f, 0.5f, behind ) );
		float x = abs( d ) / max( w, 1e-4f );
		float cov = ( 1.0f - smoothstep( 0.4f, 1.0f, x ) ) * ( 1.0f - smoothstep( 0.75f, 1.0f, t ) ) * 0.95f * exists;

		bool take = cov > coverage;
		coverage = take ? cov : coverage;
		tilt = take ? ( d >= 0.0f ? perp : -perp ) * CarDropCap( x, 0.6f ) : tilt;
		rim = take ? 0.6f * smoothstep( 0.5f, 1.0f, x ) : rim;
		radius = take ? w : radius;
	}

	return tilt;
}

/// The drops on this pixel of the car.
///
///  posOs, normalOs  object space (inches); the normal's sign does not matter.
///  wet              0..1 how soaked this face is (wetness x exposure x sky access): how many cells hold a drop. The
///                   drops stay on after the rain stops - only fresh rain keeps them running. 0 gives no water at all.
///  rain             0..1 rain falling now.
///  clock            seconds, the car's airflow time.
///  airOs            the air across the car, object xy, about 1 at 60 mph (StageWeatherFx's CarAirflow, negated).
///  size             inches per cell of the big drops; the fine spray between them is under half that.
///  cover            0..1 share of cells holding a drop when soaked.
///  inchesPerPixel   the pixel's footprint: drops it cannot resolve fade into Haze instead of shimmering.
CarDrops CarWaterDrops( float3 posOs, float3 normalOs, float wet, float rain, float clock, float2 airOs,
	float size, float cover, float inchesPerPixel )
{
	CarDrops o;
	o.Coverage = 0.0f;
	o.Rim = 0.0f;
	o.TiltOs = float3( 0.0f, 0.0f, 0.0f );
	o.Radius = 0.0f;
	o.Haze = 0.0f;

	float3 N = CarSafeNormalize3( normalOs, float3( 0.0f, 0.0f, 1.0f ) );
	size = max( size, 0.05f );

	// The water's way along this face: gravity, and the air the car drives into - its push grows with the square of
	// the speed, so it beats gravity on the windscreen at about 40-50 mph, as it does on a real one.
	float3 down = float3( 0.0f, 0.0f, -1.0f );
	float3 air = float3( airOs, 0.0f ) * length( airOs ) * 1.6f;
	float3 flow3 = ( down - N * dot( down, N ) ) + ( air - N * dot( air, N ) );

	float3 n2 = N * N;
	float3 w3 = n2 * n2 * n2;
	w3 /= max( w3.x + w3.y + w3.z, 1e-4f );

	float fill = cover * saturate( wet * 1.5f );
	float runBase = saturate( rain ) * 0.45f;

	float cellA = size;
	float cellB = size * 0.45f;
	// fully drawn at 8+ pixels a cell, gone into the haze at 3
	float lodA = saturate( ( inchesPerPixel / cellA - 0.12f ) / 0.21f );
	float lodB = saturate( ( inchesPerPixel / cellB - 0.12f ) / 0.21f );
	// a stream is ~0.1-0.2 wide: drawn while a pixel is under about a third of that, gone at twice it
	float lodS = saturate( ( inchesPerPixel - 0.03f ) / 0.15f );

	float best = 0.0f;

	[unroll]
	for ( int a = 0; a < 3; a++ )
	{
		float wa = a == 0 ? w3.x : ( a == 1 ? w3.y : w3.z );

		float3 e1 = a == 0 ? float3( 0.0f, 1.0f, 0.0f ) : float3( 1.0f, 0.0f, 0.0f );
		float3 e2 = a == 2 ? float3( 0.0f, 1.0f, 0.0f ) : float3( 0.0f, 0.0f, 1.0f );
		float2 p = float2( dot( posOs, e1 ), dot( posOs, e2 ) );

		float2 f2 = float2( dot( flow3, e1 ), dot( flow3, e2 ) );
		float flowLen = length( f2 );
		float2 dir = flowLen > 1e-3f ? f2 / flowLen : float2( 0.0f, -1.0f );
		float flow = saturate( flowLen );
		// on the flat (roof, bonnet) nothing pulls a drop until the air does
		float run = runBase * saturate( flowLen * 4.0f );

		// Water gathers in patches - where a run collected, where the air swirled - instead of an even coat: the share of
		// cells holding a drop rises and falls over a few units of the panel.
		float patch = smoothstep( 0.25f, 0.75f, WetValue( p / 6.0f + float( a ) * 7.7f ) );
		float fillHere = saturate( fill * lerp( 0.3f, 1.4f, patch ) );

		float covA, rimA, radA;
		float2 tA = CarDropField( p, cellA, fillHere, run, dir, flow, clock, float( a ) * 31.7f, covA, rimA, radA ) * ( 1.0f - lodA );
		covA *= 1.0f - lodA;

		float covB, rimB, radB;
		float2 tB = CarSprayField( p + 7.3f, cellB, saturate( fillHere * 1.3f ), float( a ) * 31.7f + 57.1f, covB, rimB, radB ) * ( 1.0f - lodB );
		covB *= 1.0f - lodB;

		// running water, while it rains, where the water actually runs: down a steep face, or blown along a flat one
		float streamOn = saturate( rain * 2.0f ) * saturate( ( flowLen - 0.25f ) * 3.0f ) * saturate( wet * 2.0f ) * ( 1.0f - lodS );
		float covS, rimS, radS;
		float2 tS = CarStreamField( p, dir, clock, float( a ) * 13.1f + 5.0f, 0.55f * saturate( rain * 1.5f ), covS, rimS, radS ) * streamOn;
		covS *= streamOn;

		// the most water here: a drop, the spray, or a stream - then the better of the projections, weighted, never averaged
		bool b = covB > covA;
		float cov = b ? covB : covA;
		float2 t = b ? tB : tA;
		float rimHere = b ? rimB : rimA;
		float radHere = b ? radB : radA;
		bool s = covS > cov;
		cov = s ? covS : cov;
		t = s ? tS : t;
		rimHere = s ? rimS : rimHere;
		radHere = s ? radS : radHere;

		float score = cov * wa;
		bool take = score > best;
		best = take ? score : best;
		o.Coverage = take ? cov * smoothstep( 0.02f, 0.25f, wa ) : o.Coverage;
		o.Rim = take ? rimHere : o.Rim;
		o.TiltOs = take ? e1 * t.x + e2 * t.y : o.TiltOs;
		o.Radius = take ? radHere : o.Radius;
	}

	// the projection's tilt laid onto the face itself
	o.TiltOs -= N * dot( o.TiltOs, N );

	o.Haze = saturate( fill * ( 0.3f * lodA + 0.25f * lodB ) );
	return o;
}

/// The car's air in object xy, from StageWeatherFx's CarAirflow (the local car's velocity in its own frame, as
/// (left, forward) over about 60 mph): the air moves the other way.
float2 CarWaterAirOs()
{
	return -float2( g_vCarAirflow.y, g_vCarAirflow.x );
}

// Branchless physical dual-wiper evaluation: all pixel-dependent decisions are selects/masks.
struct CarWiperArc
{
	float AgeSec;
	float InSector;
	float Ridge;
	float2 Push;
	float OuterBead;
	float Silhouette;
};

CarWiperArc EvalSingleWiper( float2 paneIn, float2 pivot, float R, float rMin,
	float thetaMin, float sweep, float parkedFar, float4 wiperState, float4 wiperVisual, float flInchesPerPixel )
{
	CarWiperArc o;
	float2 rel = paneIn - pivot;
	float r = length( rel );
	float theta = atan2( rel.y, dot( rel, rel ) > 1e-8f ? -rel.x : 1.0f );
	// The rubber strip is not quite radial. Account for the change in bearing along it.
	thetaMin = lerp( thetaMin, parkedFar, saturate( ( r - rMin ) / max( R - rMin, 1e-3f ) ) );
	float thetaMax = thetaMin + sweep;
	float t = ( theta - thetaMin ) / max( sweep, 1e-3f );
	o.InSector = smoothstep( rMin - 0.35f, rMin + 0.25f, r )
		* ( 1.0f - smoothstep( R - 0.30f, R + 0.20f, r ) )
		* smoothstep( -0.015f, 0.01f, t ) * ( 1.0f - smoothstep( 0.99f, 1.015f, t ) );
	float a = clamp( wiperState.x, 0.0f, 1.0f );
	float dir = wiperState.y;
	float halfSec = max( wiperState.z, 0.15f );
	float dwell = wiperState.w;
	float tc = saturate( t );
	float upAge = ( tc <= a ) ? ( a - tc ) * halfSec : ( ( tc + a ) * halfSec + dwell );
	float downAge = ( tc >= a ) ? ( tc - a ) * halfSec : ( 2.0f - tc - a ) * halfSec;
	float ageSec = ( dir >= 0.0f ) ? upAge : downAge;
	o.AgeSec = lerp( 99.0f, ageSec, o.InSector );
	float bladeTheta = lerp( thetaMin, thetaMax, a );
	float direction = dir >= 0.0f ? 1.0f : -1.0f;
	float arcSigned = ( theta - bladeTheta ) * direction * r;
	float radialMask = smoothstep( rMin, rMin + 0.8f, r )
		* ( 1.0f - smoothstep( R - 0.35f, R + 0.25f, r ) );
	o.Ridge = smoothstep( 0.0f, 0.14f, arcSigned )
		* ( 1.0f - smoothstep( 0.22f, 0.95f, arcSigned ) ) * radialMask * wiperVisual.z;
	o.Push = float2( sin( theta ), cos( theta ) ) * direction;
	float dRim = ( r - R ) / 0.28f;
	float rimArc = exp( -( dRim * dRim ) )
		* smoothstep( 0.0f, 0.04f, t ) * ( 1.0f - smoothstep( 0.98f, 1.03f, t ) );
	float dTop = ( theta - thetaMax ) * r / 0.32f;
	float topTurn = exp( -( dTop * dTop ) ) * radialMask;
	o.OuterBead = max( rimArc, topTurn ) * wiperVisual.y * 0.65f;
	float2 bladeDir = float2( -cos( bladeTheta ), sin( bladeTheta ) );
	float alongBlade = dot( rel, bladeDir );
	float perpBlade = abs( dot( rel, float2( -bladeDir.y, bladeDir.x ) ) );
	float hwBlade = max( 0.26f, flInchesPerPixel * 0.85f );
	float bladeMask = ( 1.0f - smoothstep( hwBlade * 0.55f, hwBlade, perpBlade ) )
		* smoothstep( rMin - 0.4f, rMin + 0.2f, alongBlade )
		* ( 1.0f - smoothstep( R - 0.2f, R + 0.3f, alongBlade ) );
	float hwArm = max( 0.17f, flInchesPerPixel * 0.75f );
	float armMask = ( 1.0f - smoothstep( hwArm * 0.55f, hwArm, perpBlade ) )
		* smoothstep( -0.5f, 0.4f, alongBlade )
		* ( 1.0f - smoothstep( rMin + 1.0f, rMin + 1.8f, alongBlade ) );
	o.Silhouette = max( bladeMask, armMask * 0.9f ) * wiperVisual.x;
	return o;
}

struct CarWindscreen
{
	float OnPane;
	float MinAgeSec;
	float InAnyArc;
	float Regrow;
	float FilmTrail;
	float Ridge;
	float OuterBead;
	float BladeAlpha;
	float SheetMask;
	float3 RidgeTiltOs;
	float3 SplashTiltOs;
};

// Pure helper with an explicit CarWipers attribute contract; car_paint needs no new uniforms.
CarWindscreen CarWindscreenFx( float3 posOs, float3 outNormalOs,
	float4 windscreenC, float4 windscreenU, float4 windscreenV, float4 windscreenN,
	float4 wiperState, float4 wiperSplash, float4 wiperVisual,
	float3 driverPivot, float3 passengerPivot, float4 driverContact, float4 passengerContact,
	float rainNow, float clock, float flInchesPerPixel )
{
	CarWindscreen o;
	o.OnPane = 0.0f;
	o.MinAgeSec = 99.0f;
	o.InAnyArc = 0.0f;
	o.Regrow = 1.0f;
	o.FilmTrail = 0.0f;
	o.Ridge = 0.0f;
	o.OuterBead = 0.0f;
	o.BladeAlpha = 0.0f;
	o.SheetMask = 0.0f;
	o.RidgeTiltOs = float3( 0, 0, 0 );
	o.SplashTiltOs = float3( 0, 0, 0 );
	// The only early-out is the draw-uniform pane validity flag.
	if ( windscreenC.w < 0.5f )
		return o;
	float3 d = posOs - windscreenC.xyz;
	float du = dot( d, windscreenU.xyz );
	float dv = dot( d, windscreenV.xyz );
	float dn = abs( dot( d, windscreenN.xyz ) );
	float3 nOutSafe = CarSafeNormalize3( outNormalOs, float3( 1.0f, 0.0f, 0.0f ) );
	float3 nPaneSafe = CarSafeNormalize3( windscreenN.xyz, float3( 1.0f, 0.0f, 0.0f ) );
	float faceAlign = abs( dot( nOutSafe, nPaneSafe ) );
	float onPane = step( abs( du ), 1.03f ) * step( abs( dv ), 1.03f )
		* step( dn, 6.5f ) * smoothstep( 0.55f, 0.72f, faceAlign );
	float halfU = max( windscreenU.w, 8.0f );
	float halfV = max( windscreenV.w, 6.0f );
	float fullH = halfV * 2.0f;
	float xIn = du * halfU;
	float yIn = ( dv + 1.0f ) * halfV;
	float3 axisLeftOs = CarSafeNormalize3( windscreenU.xyz, float3( 0.0f, 1.0f, 0.0f ) );
	float3 axisUpOs = CarSafeNormalize3( windscreenV.xyz, float3( 0.0f, 0.0f, 1.0f ) );
	if ( wiperVisual.w < 0.5f )
	{
		driverPivot = float3( 0.82f * halfU, -0.09f * fullH, 1.50f );
		passengerPivot = float3( -0.06f * halfU, -0.09f * fullH, 1.56f );
		driverContact = float4( 0.14f * halfU, 0.91f * halfU, 0.06f, 0.06f );
		passengerContact = float4( 0.14f * halfU, 0.89f * halfU, 0.06f, 0.06f );
	}
	CarWiperArc w0 = EvalSingleWiper( float2( xIn, yIn ), driverPivot.xy,
		driverContact.y, driverContact.x, driverContact.z, driverPivot.z, driverContact.w, wiperState, wiperVisual, flInchesPerPixel );
	CarWiperArc w1 = EvalSingleWiper( float2( xIn, yIn ), passengerPivot.xy,
		passengerContact.y, passengerContact.x, passengerContact.z, passengerPivot.z, passengerContact.w, wiperState, wiperVisual, flInchesPerPixel );
	float minAgeSec = min( w0.AgeSec, w1.AgeSec );
	float inAnyArc = max( w0.InSector, w1.InSector );
	float2 push = w0.Ridge >= w1.Ridge ? w0.Push : w1.Push;
	o.OnPane = onPane;
	o.MinAgeSec = minAgeSec;
	o.InAnyArc = inAnyArc;
	o.Ridge = max( w0.Ridge, w1.Ridge ) * onPane;
	o.RidgeTiltOs = ( axisLeftOs * push.x + axisUpOs * push.y ) * o.Ridge;
	o.OuterBead = max( w0.OuterBead, w1.OuterBead )
		* ( 1.0f - saturate( 1.0f - minAgeSec * 0.5f ) * 0.3f ) * onPane;
	o.BladeAlpha = max( w0.Silhouette, w1.Silhouette ) * onPane;
	float rainRegrow = lerp( 0.08f, 1.35f, saturate( rainNow ) );
	o.Regrow = lerp( 1.0f, saturate( minAgeSec * rainRegrow ), onPane * inAnyArc * wiperVisual.y );
	o.FilmTrail = exp( -minAgeSec * 11.0f ) * inAnyArc * wiperVisual.y * 0.18f * onPane;
	float sideWeight = saturate( 1.0f + wiperSplash.y * du * 0.45f );
	float unwipedSplash = lerp( 1.0f,
		smoothstep( wiperSplash.z - 0.03f, wiperSplash.z + 0.05f, minAgeSec ), inAnyArc * wiperVisual.y );
	float fingerNoise = WetValue( float2( xIn * 0.55f, yIn * 0.18f + clock * 1.9f ) ) * 0.65f
		+ WetValue( float2( xIn * 1.35f + 7.1f, yIn * 0.42f + clock * 3.1f ) ) * 0.35f;
	float slumpTop = fullH * ( 1.18f - 0.32f * saturate( wiperSplash.z * 0.55f ) + ( fingerNoise - 0.5f ) * 0.45f );
	o.SheetMask = saturate( wiperSplash.x * 1.35f * sideWeight )
		* ( 1.0f - smoothstep( slumpTop - 4.0f, slumpTop + 3.5f, yIn ) ) * unwipedSplash * onPane;
	float2 waveUv1 = float2( xIn / 2.2f, ( yIn + wiperSplash.z * 16.0f ) / 3.0f );
	float2 waveUv2 = float2( xIn / 0.95f + 4.3f, ( yIn + wiperSplash.z * 23.0f ) / 1.35f );
	float2 s1 = WetValueSlope( waveUv1 );
	float2 s2 = WetValueSlope( waveUv2 );
	float2 sheetSlope = ( s1 * 0.65f + s2 * 0.45f ) * ( 0.85f + 1.35f * wiperSplash.x );
	o.SplashTiltOs = ( axisLeftOs * sheetSlope.x + axisUpOs * sheetSlope.y ) * o.SheetMask;
	return o;
}

#endif
