//=========================================================================================================
// Windscreen Rain Map Compute Baker (pane-space drop baking optimization).
// Bakes CarWaterDrops from car_water.hlsl into a 1024x512 RGBA16F texture in windscreen pane space at
// ~30 Hz so car_glass.shader replaces the live 3-plane 3x3 drop/spray/stream loops on windscreen pixels
// with a single SampleLevel tap inside D_GLASS_WATER.
//=========================================================================================================
// HEADER: Description = "Bakes procedural windscreen rain drops in pane space for car_glass.shader";
// HEADER: DevShader = true;

#include "sbox/pass.slangh"

Mode( Default );

#include "sbox/system.slangh"

#if ( PROGRAM == VFX_PROGRAM_CS )

	#include "wet_common.hlsl"
	#include "car_water.hlsl"

	RWTexture2D<float4> g_tRmOut < Attribute( "RmOut" ); >;

	float4 g_vRmC         < Attribute( "RmC" );         Default4( 0.0, 0.0, 0.0, 0.0 ); >;
	float4 g_vRmU         < Attribute( "RmU" );         Default4( 0.0, 1.0, 0.0, 24.8 ); >;
	float4 g_vRmV         < Attribute( "RmV" );         Default4( 0.0, 0.0, 1.0, 12.5 ); >;
	float4 g_vRmN         < Attribute( "RmN" );         Default4( 1.0, 0.0, 0.0, 0.0 ); >;
	float  g_flRmWet      < Attribute( "RmWet" );       Default( 0.0 ); >;
	float  g_flRmRain     < Attribute( "RmRain" );      Default( 0.0 ); >;
	float  g_flRmClock    < Attribute( "RmClock" );     Default( 0.0 ); >;
	float  g_flRmDropSize < Attribute( "RmDropSize" );  Default( 0.5 ); >;
	float  g_flRmDropCover < Attribute( "RmDropCover" ); Default( 0.6 ); >;
	float2 g_vRmAir       < Attribute( "RmAir" );       Default2( 0.0, 0.0 ); >;
	int    g_nRmWidth     < Attribute( "RmWidth" );     Default( 1024 ); >;
	int    g_nRmHeight    < Attribute( "RmHeight" );    Default( 512 ); >;

	[numthreads( 8, 8, 1 )]
	[shader( "compute" )]
	void MainCs( uint3 id : SV_DispatchThreadID )
	{
		uint w = (uint)max( g_nRmWidth, 1 );
		uint h = (uint)max( g_nRmHeight, 1 );
		if ( id.x >= w || id.y >= h )
			return;

		float2 uv01 = ( float2( id.xy ) + 0.5 ) / float2( w, h );
		float du = uv01.x * 2.0 - 1.0;
		float dv = uv01.y * 2.0 - 1.0;

		float3 leftUnit = CarSafeNormalize3( g_vRmU.xyz, float3( 0.0, 1.0, 0.0 ) );
		float3 upUnit = CarSafeNormalize3( g_vRmV.xyz, float3( 0.0, 0.0, 1.0 ) );
		float3 normUnit = CarSafeNormalize3( g_vRmN.xyz, float3( 1.0, 0.0, 0.0 ) );
		float3 posOs = g_vRmC.xyz + leftUnit * ( du * g_vRmU.w ) + upUnit * ( dv * g_vRmV.w );

		CarDrops d = CarWaterDrops( posOs, normUnit, g_flRmWet, g_flRmRain, g_flRmClock,
			g_vRmAir, g_flRmDropSize, g_flRmDropCover, 0.0 );

		g_tRmOut[id.xy] = float4( d.Coverage, d.Rim, dot( d.TiltOs, leftUnit ), dot( d.TiltOs, upUnit ) );
	}

#endif // VFX_PROGRAM_CS
