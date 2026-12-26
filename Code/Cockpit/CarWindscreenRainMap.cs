using System;
using Sandbox;

/// <summary>
/// Bakes procedural <c>CarWaterDrops</c> for the local car's windscreen into a 1024x512 RGBA16F texture
/// in pane space via <c>car_rain_map_cs.shader</c> so <c>car_glass.shader</c> samples one texel per windscreen
/// pixel inside <c>D_GLASS_WATER</c>. Side windows and unbaked frames stay on the live procedural path.
/// </summary>
[Title( "Car Windscreen Rain Map" )]
[Category( "Vehicles" )]
[Icon( "water_drop" )]
public sealed class CarWindscreenRainMap : Component
{
	const int Width = 1024;
	const int Height = 512;

	[Property, Range( 5f, 60f )] public float UpdateHz { get; set; } = 30f;
	[Property, Range( 0.2f, 3f )] public float DropSize { get; set; } = 0.5f;
	[Property, Range( 0f, 1f )] public float DropCover { get; set; } = 0.6f;

	Car car;
	CarWipers wipers;
	ComputeShader baker;
	Texture rainMap;
	SceneObject lastGlassSo;
	bool readyPublished;
	bool hasBaked;
	TimeSince sinceBake = 10f;

	protected override void OnAwake()
	{
		car = GetComponent<Car>();
		wipers = GetComponent<CarWipers>();
	}

	protected override void OnPreRender()
	{
		if ( !Scene.IsValid() || Scene.IsEditor || Application.IsHeadless )
			return;

		if ( !car.IsValid() ) car = GetComponent<Car>();
		if ( !wipers.IsValid() ) wipers = GetComponent<CarWipers>();

		var glass = wipers.IsValid() ? wipers.GlassForRain : null;
		var so = glass.IsValid() && glass.SceneObject.IsValid() ? glass.SceneObject : null;
		if ( so != lastGlassSo )
		{
			var prev = lastGlassSo;
			lastGlassSo = so;
			readyPublished = false;
			hasBaked = false;
			if ( prev.IsValid() )
				prev.Attributes?.Set( "RainMapReady", 0f );
		}

		if ( so is null )
			return;

		var sceneAttrs = Scene.RenderAttributes;
		float wetness = sceneAttrs?.GetFloat( "Wetness" ) ?? 0f;
		bool active = car.IsValid()
			&& car.IsLocallyDriven
			&& wipers.IsValid()
			&& wipers.PaneC.w > 0.5f
			&& (wipers.WantsWaterShader || wetness > 0.001f);

		if ( !active )
		{
			SetReady( so, false );
			return;
		}

		if ( !EnsureResources() )
		{
			SetReady( so, false );
			return;
		}

		float interval = 1f / MathF.Max( UpdateHz, 1f );
		if ( !hasBaked || sinceBake >= interval )
		{
			sinceBake = 0f;
			Bake( so, sceneAttrs, wetness );
		}
	}

	void Bake( SceneObject so, RenderAttributes sceneAttrs, float wetness )
	{
		float rain = sceneAttrs?.GetFloat( "RainAmount" ) ?? 0f;
		float clock = sceneAttrs?.GetFloat( "CarAirflowTime" ) ?? 0f;
		Vector3 airflow = sceneAttrs?.GetVector( "CarAirflow" ) ?? Vector3.Zero;

		Vector4 paneN = wipers.PaneN;
		float rmWet = MathF.Max( Math.Clamp( wetness, 0f, 1f ) * WetExposure( new Vector3( paneN.x, paneN.y, paneN.z ), 0.9f ), wipers.SplashState.w );
		var rmAir = new Vector2( -airflow.y, -airflow.x );

		var cs = baker.Attributes;
		cs.Set( "RmOut", rainMap );
		cs.Set( "RmC", wipers.PaneC );
		cs.Set( "RmU", wipers.PaneU );
		cs.Set( "RmV", wipers.PaneV );
		cs.Set( "RmN", paneN );
		cs.Set( "RmWet", rmWet );
		cs.Set( "RmRain", rain );
		cs.Set( "RmClock", clock );
		cs.Set( "RmDropSize", DropSize );
		cs.Set( "RmDropCover", DropCover );
		cs.Set( "RmAir", rmAir );
		cs.Set( "RmWidth", Width );
		cs.Set( "RmHeight", Height );
		baker.Dispatch( Width, Height, 1 );

		var attrs = so.Attributes;
		attrs.Set( "RainMap", rainMap );
		attrs.Set( "RainMapWet", rmWet );
		attrs.Set( "RainMapReady", 1f );
		readyPublished = true;
		hasBaked = true;
	}

	bool EnsureResources()
	{
		baker ??= new ComputeShader( "shaders/car_rain_map_cs.shader" );
		if ( !rainMap.IsValid() )
		{
			rainMap = Texture.Create( Width, Height, ImageFormat.RGBA16161616F )
				.WithUAVBinding()
				.WithMips( 1 )
				.WithName( "backfire_rainmap" )
				.Finish();
			hasBaked = false;
			readyPublished = false;
		}
		return rainMap.IsValid();
	}

	void SetReady( SceneObject so, bool ready )
	{
		if ( !ready && !readyPublished )
			return;
		readyPublished = ready;
		if ( so.IsValid() )
			so.Attributes?.Set( "RainMapReady", ready ? 1f : 0f );
	}

	static float WetExposure( Vector3 normal, float wallExposure )
	{
		float up = normal.z;
		float skyward = Math.Clamp( up * 1.5f + 0.25f, 0f, 1f );
		float notUnder = SmoothStep( -0.15f, 0.05f, up );
		return MathX.Lerp( wallExposure, 1f, skyward ) * notUnder;
	}

	static float SmoothStep( float edge0, float edge1, float x )
	{
		float t = Math.Clamp( (x - edge0) / MathF.Max( edge1 - edge0, 1e-6f ), 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	void Release()
	{
		var prev = lastGlassSo;
		lastGlassSo = null;
		readyPublished = false;
		hasBaked = false;
		if ( prev.IsValid() )
			prev.Attributes?.Set( "RainMapReady", 0f );
		rainMap?.Dispose();
		rainMap = null;
	}

	protected override void OnDisabled() => Release();
	protected override void OnDestroy() => Release();
}
