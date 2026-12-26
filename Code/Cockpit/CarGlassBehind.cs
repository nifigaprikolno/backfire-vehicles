using System;
using Sandbox;
using Sandbox.Rendering;

/// <summary>
/// Captures the lit opaque scene and sky behind car glass into a dedicated render target
/// (<c>CarGlassBehindTexture</c>, bound by <see cref="CarDamage"/>) so raindrops and interior
/// condensation refract cleanly without colliding with post-process bloom targets.
/// </summary>
[Title( "Car Glass Behind" )]
[Category( "Rendering" )]
[Icon( "water_drop" )]
public sealed class CarGlassBehind : Component
{
	/// <summary>The copied frame read by car glass shaders; null while inactive or headless.</summary>
	public static Texture Current { get; private set; }

	/// <summary>Gaussian-filtered background texture, exposed only during windscreen condensation.</summary>
	public static Texture Blurred { get; private set; }

	CommandList list;
	CameraComponent camera;
	Material copy;
	Texture target;
	Texture low, blurScratch;
	Car trackedCar;
	ICarWaterState water;
	IWindscreenHazardSource hazards;
	CarDamage damage;
	TimeUntil nextCarLookup;
	readonly RenderAttributes attributes = new();
	readonly RenderAttributes downsample = new();
	readonly RenderAttributes horizontal = new();
	readonly RenderAttributes vertical = new();

	protected override void OnAwake()
	{
		copy = Material.FromShader( "shaders/frame_copy.shader" );
		ResolveCarComponents();
	}

	void ResolveCarComponents()
	{
		Car best = null;
		foreach ( var candidate in Scene.GetAllComponents<Car>() )
		{
			if ( candidate.IsAiControlled ) continue;
			if ( !best.IsValid() ) best = candidate;
			if ( candidate.IsLocallyDriven ) { best = candidate; break; }
		}

		if ( best.IsValid() && best == trackedCar )
			return;

		trackedCar = best;
		if ( trackedCar.IsValid() )
		{
			water = trackedCar.GetComponent<ICarWaterState>();
			hazards = trackedCar.GetComponent<IWindscreenHazardSource>();
			damage = trackedCar.GetComponent<CarDamage>();
		}
		else
		{
			water = GetComponent<ICarWaterState>();
			hazards = GetComponent<IWindscreenHazardSource>();
			damage = GetComponent<CarDamage>();
		}
	}

	protected override void OnDisabled()
	{
		Detach();
		if ( Current == target )
			Current = null;
		target?.Dispose();
		target = null;
		if ( Blurred == low ) Blurred = null;
		low?.Dispose();
		blurScratch?.Dispose();
		low = blurScratch = null;
	}

	void Detach()
	{
		if ( camera.IsValid() && list is not null )
			camera.RemoveCommandList( list );
		camera = null;
	}

	protected override void OnUpdate()
	{
		if ( Application.IsHeadless || !copy.IsValid() )
			return;

		if ( nextCarLookup || !trackedCar.IsValid() )
		{
			nextCarLookup = 0.5f;
			ResolveCarComponents();
		}

		var wetness = Scene?.RenderAttributes?.GetFloat( "Wetness" ) ?? 0f;
		var hasSplash = water.IsValid() && (water.SplashBurst > 0.001f || water.WindscreenWetHold > 0.001f);
		var hasCondensation = hazards.IsValid() && hazards.Enabled && hazards.FogLevel > 0.001f
			&& (!damage.IsValid() || !damage.IsWindscreenBroken);
		var needsCopy = wetness > 0.001f || hasSplash || hasCondensation;

		if ( !needsCopy )
		{
			list?.Reset();
			if ( Current == target ) Current = null;
			if ( Blurred == low ) Blurred = null;
			return;
		}

		var main = Scene.Camera;
		if ( main != camera || !camera.IsValid() )
		{
			if ( Blurred == low ) Blurred = null;
			Detach();
			if ( !main.IsValid() )
				return;
			list ??= new CommandList( "Car Glass Behind" );
			main.AddCommandList( list, Stage.AfterSkybox, 100 );
			camera = main;
		}

		var size = Screen.Size;
		if ( size.x < 16f || size.y < 16f )
			return;
		if ( target is null || target.Size != size )
		{
			target?.Dispose();
			target = Texture.CreateRenderTarget( "car_glass_behind", ImageFormat.RGBA16161616F, size );
		}
		Current = target;

		list.Reset();
		list.Attributes.GrabFrameTexture( "ColorBuffer" );
		list.SetRenderTarget( RenderTarget.From( target ) );
		list.Blit( copy, attributes );
		list.ClearRenderTarget();

		if ( hasCondensation )
			QueueCondensation( size );
		else if ( Blurred == low )
			Blurred = null;
	}

	void QueueCondensation( Vector2 size )
	{
		var small = new Vector2Int( Math.Max( 1, (int)size.x / 4 ), Math.Max( 1, (int)size.y / 4 ) );
		if ( low is null || low.Size != small )
		{
			low?.Dispose();
			blurScratch?.Dispose();
			low = Texture.CreateRenderTarget( "car_glass_condensation", ImageFormat.RGBA16161616F, small );
			blurScratch = Texture.CreateRenderTarget( "car_glass_condensation_h", ImageFormat.RGBA16161616F, small );
		}

		list.ResourceBarrierTransition( target, ResourceState.PixelShaderResource );
		Filter( downsample, target, low, 1f, new Vector2( 0.25f / small.x, 0.25f / small.y ) );
		Filter( horizontal, low, blurScratch, 2f, new Vector2( 1f / small.x, 0f ) );
		Filter( vertical, blurScratch, low, 2f, new Vector2( 0f, 1f / small.y ) );
		Blurred = low;
	}

	void Filter( RenderAttributes settings, Texture source, Texture destination, float mode, Vector2 axis )
	{
		settings.Set( "SpcGlassFilterMode", mode );
		settings.Set( "SpcGlassFilterInput", source );
		settings.Set( "SpcGlassFilterAxis", axis );
		list.SetRenderTarget( RenderTarget.From( destination ) );
		list.Blit( copy, settings );
		list.ClearRenderTarget();
		list.ResourceBarrierTransition( destination, ResourceState.PixelShaderResource );
	}
}
