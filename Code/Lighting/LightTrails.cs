using System;
using Sandbox;
using Sandbox.Rendering;

/// <summary>
/// NFSU2-style light trails: bright pixels (headlights, taillights, neon, street lights) accumulate in a
/// persistent buffer that decays over time, so moving lights smear into long-exposure streaks on screen.
/// Two command lists on adjacent orders: the first renders the accumulation into an offscreen target,
/// the second composites it additively over the frame (the pipeline rebinds the camera target between
/// lists, which sidesteps needing to restore it manually). Put on the chase camera GameObject.
/// </summary>
[Title( "Light Trails" )]
[Category( "Post Processing" )]
[Icon( "route" )]
public sealed class LightTrails : Component, Component.ExecuteInEditor
{
	[RequireComponent] public CameraComponent Camera { get; set; }

	/// <summary>Streak ONLY the lights listed by a <see cref="LightFlares"/> sibling. Off falls back to the legacy whole-frame <see cref="Threshold"/> bright-pass, which cannot tell a lamp from any other clipped white pixel.</summary>
	[Property] public bool FlaresOnly { get; set; } = true;

	/// <summary>Brightness (0..1, post-tonemap) a pixel needs to start leaving a trail. Only used when <see cref="FlaresOnly"/> is off.</summary>
	[Property, Range( 0.5f, 1f )] public float Threshold { get; set; } = 0.8f;

	/// <summary>Trail half-life in seconds - how long until a streak fades to half brightness.</summary>
	[Property, Range( 0.02f, 1f )] public float HalfLife { get; set; } = 0.08f;

	/// <summary>How strongly the accumulated trail - the tail behind a light - adds back into the frame.</summary>
	[Property, Range( 0f, 2f )] public float Strength { get; set; } = 0.85f;

	/// <summary>
	/// Brightness of the flare ITSELF, drawn fresh each frame on top of the trail. Separate from
	/// <see cref="Strength"/> on purpose: the source can be bright while the streak behind it stays
	/// faint. Both are still gated by speed, so a parked car shows neither.
	/// </summary>
	[Property, Range( 0f, 4f )] public float HeadGain { get; set; } = 1.2f;

	/// <summary>
	/// Speed (km/h) the car must exceed before any streaks appear. Below it the effect is switched off
	/// completely and its history is wiped, so a parked car has no smear hanging over it.
	/// </summary>
	[Property, Group( "Speed" )] public float MinSpeedKmh { get; set; } = 85f;

	/// <summary>
	/// Speed (km/h) at which the streaks reach full <see cref="Strength"/>. The ramp is measured FROM
	/// <see cref="MinSpeedKmh"/>, not from a standstill, so the effect starts at zero exactly where it
	/// switches on and fades in over this band instead of popping.
	///
	/// DELIBERATELY ABOVE THE CURRENT CARS' TOP SPEED - this is not a mistake to "fix". The Mk1 GTI tops
	/// out around 182 km/h (see Car.DragCoefficient) and the AI presets run 150-172, so today's cars reach
	/// roughly 55% of full strength at best. Full intensity is reserved as headroom for faster cars later
	/// in the roster; at this band the starter cars get a restrained streak rather than a blown-out one.
	/// </summary>
	[Property, Group( "Speed" )] public float FullSpeedKmh { get; set; } = 250f;

	/// <summary>Diagnostic view: 0 = normal, 1 = show the raw accumulation buffer, 2 = show a bright-pass computed inline from the live frame. Used to tell whether pass 0's frame grab survives its SetRenderTarget.</summary>
	[Property, Group( "Debug" )] public int DebugView { get; set; } = 0;

	LightFlares flares;
	Car car;
	Material material;
	CommandList accumList;
	CommandList compositeList;
	readonly RenderAttributes accumAttributes = new();
	readonly RenderAttributes compositeAttributes = new();
	Texture accumA;
	Texture accumB;
	bool flip;

	// Per-instance render-target names. The accumulation buffers persist across frames, so two LightTrails
	// sharing a name (e.g. one on each of the car's chase/bumper/hood cameras) alias the SAME GPU texture
	// and stomp each other's history every frame - which reads on screen as flickering, and lets one
	// camera's streaks show up in another camera's view.
	//
	// This used to be a static counter, which is NOT hotload-safe: statics reset on every code reload, so
	// components created afterwards restart at 1 and collide with the ids of components that survived.
	// Measured: with a counter, a camera limited to 3 flares still drew 20, the extra ones bled in from
	// another camera's buffer. The component's own Guid is unique and stable across hotloads.
	string TargetName( char slot ) => $"light_trails_{slot}_{Id}";

	protected override void OnEnabled()
	{
		material = Material.FromShader( "shaders/light_trails.shader" );

		accumList = new CommandList( "Light Trails Accum" );
		compositeList = new CommandList( "Light Trails Composite" );
		Camera.AddCommandList( accumList, Stage.AfterPostProcess, 850 );
		Camera.AddCommandList( compositeList, Stage.AfterPostProcess, 851 );
	}

	protected override void OnDisabled()
	{
		if ( Camera.IsValid() )
		{
			if ( accumList is not null ) Camera.RemoveCommandList( accumList );
			if ( compositeList is not null ) Camera.RemoveCommandList( compositeList );
		}

		accumList = null;
		compositeList = null;
		flares = null;
		car = null;
		accumA?.Dispose(); accumA = null;
		accumB?.Dispose(); accumB = null;
	}

	/// <summary>
	/// 0 below <see cref="MinSpeedKmh"/>, ramping to 1 at <see cref="FullSpeedKmh"/>. The ramp is
	/// normalised across the band between the two, so the effect starts from nothing at the threshold
	/// rather than carrying a step. A camera not mounted on a car is never gated.
	/// </summary>
	float SpeedFade()
	{
		car ??= Components.GetInAncestorsOrSelf<Car>();
		if ( !car.IsValid() )
			return 1f;

		var kmh = car.SpeedKmh;
		if ( kmh <= MinSpeedKmh )
			return 0f;

		var full = MathF.Max( MinSpeedKmh + 1f, FullSpeedKmh );
		return MathX.Clamp( ( kmh - MinSpeedKmh ) / ( full - MinSpeedKmh ), 0f, 1f );
	}

	void EnsureTargets()
	{
		var size = Screen.Size;
		if ( size.x < 16 || size.y < 16 )
			size = new Vector2( 1280, 720 );

		if ( accumA is null || accumA.Size != size )
		{
			accumA?.Dispose();
			accumB?.Dispose();
			accumA = Texture.CreateRenderTarget( TargetName( 'a' ), ImageFormat.RGBA16161616F, size );
			accumB = Texture.CreateRenderTarget( TargetName( 'b' ), ImageFormat.RGBA16161616F, size );
		}
	}

	protected override void OnUpdate()
	{
		if ( accumList is null || compositeList is null || !material.IsValid() )
			return;

		accumList.Reset();
		compositeList.Reset();

		if ( Strength <= 0.001f )
			return;

		EnsureTargets();

		// SPEED GATE. Below MinSpeedKmh the effect is off entirely - and the history is wiped, otherwise
		// the last frame's streaks sit frozen in the buffer and pop straight back the moment the car
		// picks up again.
		var speedFade = SpeedFade();
		if ( speedFade <= 0.001f )
		{
			accumList.Clear( accumA, Color.Black );
			accumList.Clear( accumB, Color.Black );
			return;
		}

		var src = flip ? accumA : accumB;
		var dst = flip ? accumB : accumA;
		flip = !flip;

		// per-frame decay from half-life so trail length is frame-rate independent
		var decay = MathF.Pow( 0.5f, Math.Clamp( Time.Delta, 0.001f, 0.1f ) / MathF.Max( 0.02f, HalfLife ) );

		// Trail source: the explicit light list when a LightFlares sibling is present, otherwise the
		// legacy whole-frame brightness threshold. See LightFlares for why a threshold cannot pick out
		// lamps on its own.
		flares ??= Components.Get<LightFlares>();
		var useFlares = FlaresOnly && flares.IsValid() && flares.Enabled && flares.Data.IsValid();

		// pass 0: trail source + decayed history -> dst
		if ( useFlares )
		{
			accumAttributes.Set( "FlareData", flares.Data );
			accumAttributes.Set( "FlareCount", flares.Count );
			// Depth occlusion happens in pass 0, where the flares are actually sampled; pass 1 only
			// reads back the accumulated buffer, so it needs nothing.
			accumAttributes.Set( "OcclusionBias", flares.OcclusionMargin );
			accumAttributes.Set( "SurfaceFade", flares.SurfaceFade );
		}
		else
		{
			// Only grab the frame when we actually sample it - the grab is a full-screen copy.
			accumList.Attributes.GrabFrameTexture( "ColorBuffer" );
		}

		accumAttributes.Set( "TrailSource", useFlares ? 1 : 0 );
		accumAttributes.Set( "AccumBuffer", src );
		accumAttributes.Set( "Pass", 0 );
		accumAttributes.Set( "Threshold", Threshold );
		accumAttributes.Set( "Decay", decay );
		accumList.SetRenderTarget( RenderTarget.From( dst ) );
		accumList.Blit( material, accumAttributes );

		// RESTORE THE CAMERA TARGET. The pipeline does NOT re-bind it between command lists - measured:
		// without this the composite blit below lands in 'dst' (the offscreen accumulation texture) instead
		// of the frame, so the trails were computed every frame and then thrown away. That was the whole
		// reason the effect was invisible at any Strength.
		accumList.ClearRenderTarget();

		// pass 1: composite trails over the frame
		compositeList.Attributes.GrabFrameTexture( "ColorBuffer" );
		compositeAttributes.Set( "AccumBuffer", dst );
		compositeAttributes.Set( "Pass", 1 );
		// Scale the value handed to the shader, NOT the Strength property: NitroFX rewrites Strength every
		// frame from the value it captured at OnStart, so anything written back here would be clobbered
		// (and would corrupt its captured base on the next Capture()).
		compositeAttributes.Set( "Strength", Strength * speedFade );
		compositeAttributes.Set( "Threshold", Threshold );   // debug view 2 needs it in this pass too

		// The head needs the flare list in THIS pass too, and it is gated by the same speed fade so it
		// cannot pop in while parked.
		if ( useFlares )
		{
			compositeAttributes.Set( "FlareData", flares.Data );
			compositeAttributes.Set( "FlareCount", flares.Count );
			compositeAttributes.Set( "OcclusionBias", flares.OcclusionMargin );
			compositeAttributes.Set( "SurfaceFade", flares.SurfaceFade );
			compositeAttributes.Set( "HeadGain", HeadGain * speedFade );
		}
		else
		{
			compositeAttributes.Set( "HeadGain", 0f );
		}
		compositeAttributes.Set( "DebugView", DebugView );
		compositeList.Blit( material, compositeAttributes );
	}
}
