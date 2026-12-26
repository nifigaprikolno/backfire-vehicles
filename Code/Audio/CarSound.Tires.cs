using System;
using System.Text;
using Sandbox;

public sealed partial class CarSound
{
	public enum TireSurfaceKind
	{
		Tarmac = 0,
		WetTarmac = 1,
		Gravel = 2,
		Sand = 3,
		Mud = 4,
		Snow = 5,
		Ice = 6,
		Cobble = 7,
	}

	const int TireSurfaceCount = 8;
	const float TireWetnessStart = 0.12f;
	const float TireWetnessSpan = 0.55f;
	const float TireStopThreshold = 0.003f;
	const float TireStopFadeSeconds = 0.25f;
	const float TireAttackRate = 14f;
	const float TireReleaseRate = 5f;
	const float TireRollBaseGain = 0.55f;
	const float TireSkidBaseGain = 0.85f;
	const float TireLogIntervalSeconds = 0.25f;
	const float WetnessCacheIntervalSeconds = 0.5f;
	const string TireScrubTarmacPath = "sounds/tires/tire_scrub_tarmac.sound";

	static readonly string[] TireRollPaths =
	{
		"sounds/tires/tire_roll_tarmac.sound",
		"sounds/tires/tire_roll_wet.sound",
		"sounds/tires/tire_roll_gravel.sound",
		"sounds/tires/tire_roll_sand.sound",
		"sounds/tires/tire_roll_mud.sound",
		"sounds/tires/tire_roll_snow.sound",
		"sounds/tires/tire_roll_ice.sound",
		"sounds/tires/tire_roll_cobble.sound",
	};

	static readonly string[] TireSkidPaths =
	{
		null, // Tarmac uses existing SkidLoop in UpdateSkid
		"sounds/tires/tire_skid_wet.sound",
		"sounds/tires/tire_skid_gravel.sound",
		"sounds/tires/tire_skid_sand.sound",
		"sounds/tires/tire_skid_mud.sound",
		"sounds/tires/tire_skid_snow.sound",
		"sounds/tires/tire_skid_ice.sound",
		"sounds/tires/tire_skid_cobble.sound",
	};

	static readonly SoundEvent[] TireRollEvents = new SoundEvent[TireSurfaceCount];
	static readonly SoundEvent[] TireSkidEvents = new SoundEvent[TireSurfaceCount];
	static SoundEvent tireScrubTarmacEvent;

	readonly SoundHandle[] tireRollHandles = new SoundHandle[TireSurfaceCount];
	readonly SoundHandle[] tireSkidHandles = new SoundHandle[TireSurfaceCount];
	readonly float[] tireRollVols = new float[TireSurfaceCount];
	readonly float[] tireSkidVols = new float[TireSurfaceCount];
	SoundHandle tireScrubHandle;
	float tireScrubVol;
	float prevTotalSlip;
	float breakawayBoost;

	float dryTarmacSkidWeight = 1f;
	float cachedRoadWetness;
	float nextRoadWetnessLookup = float.MinValue;
	float nextTireAudioLogTime = float.MinValue;
	IRoadWetnessSource cachedWetnessSource;

	[ConVar( "backfire_tire_audio_log", Help = "Debug: log active per-surface tire roll and skid audio weights (0/1)" )]
	public static bool TireAudioLog { get; set; }

	/// <summary>
	/// Maps a ground surface resource name and current road wetness (0..1) to a <see cref="TireSurfaceKind"/>
	/// and wet-tarmac blend factor (for hard sealed/stone surfaces).
	/// </summary>
	public static (TireSurfaceKind Kind, float WetBlend) ClassifySurface( string surfaceName, float roadWetness )
	{
		var wetBlend = roadWetness > TireWetnessStart
			? Math.Clamp( ( roadWetness - TireWetnessStart ) / TireWetnessSpan, 0f, 1f )
			: 0f;

		if ( string.IsNullOrEmpty( surfaceName ) || string.Equals( surfaceName, "Default", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Tarmac, wetBlend );

		if ( surfaceName.Contains( "puddle", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "water", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.WetTarmac, 0f );

		if ( surfaceName.Contains( "cobble", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Cobble, 0f );

		if ( surfaceName.Contains( "gravel", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "dirt", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Gravel, 0f );

		if ( surfaceName.Contains( "sand", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Sand, 0f );

		if ( surfaceName.Contains( "mud", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "grass", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Mud, 0f );

		if ( surfaceName.Contains( "snow", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Snow, 0f );

		if ( surfaceName.Contains( "asphalt", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "concrete", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "rock", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "granite", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "tile", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Tarmac, wetBlend );

		if ( surfaceName.Contains( "ice", StringComparison.OrdinalIgnoreCase ) )
			return ( TireSurfaceKind.Ice, 0f );

		return ( TireSurfaceKind.Tarmac, wetBlend );
	}

	void UpdateSurfaceTires( float dt, float cabin, bool mine )
	{
		var roadWetness = SampleRoadWetness();
		var cobbleWetBlend = roadWetness > TireWetnessStart
			? Math.Clamp( ( roadWetness - TireWetnessStart ) / TireWetnessSpan, 0f, 1f )
			: 0f;

		Span<float> rollShare = stackalloc float[TireSurfaceCount];
		Span<float> slipShare = stackalloc float[TireSurfaceCount];

		var speedKmh = MathF.Abs( Car.SpeedKmh );
		var groundedShare = 0f;
		var dryRollShare = 0f;
		var totalSlip = 0f;
		var drySlip = 0f;
		var dryScrubSlip = 0f;
		var maxEffectiveKmh = speedKmh;

		AccumulateWheelSurface( Car.FrontAxle, Car.FrontAxle?.Left, roadWetness, cobbleWetBlend, speedKmh,
			rollShare, slipShare, ref groundedShare, ref dryRollShare, ref totalSlip, ref drySlip, ref dryScrubSlip, ref maxEffectiveKmh );
		AccumulateWheelSurface( Car.FrontAxle, Car.FrontAxle?.Right, roadWetness, cobbleWetBlend, speedKmh,
			rollShare, slipShare, ref groundedShare, ref dryRollShare, ref totalSlip, ref drySlip, ref dryScrubSlip, ref maxEffectiveKmh );
		AccumulateWheelSurface( Car.RearAxle, Car.RearAxle?.Left, roadWetness, cobbleWetBlend, speedKmh,
			rollShare, slipShare, ref groundedShare, ref dryRollShare, ref totalSlip, ref drySlip, ref dryScrubSlip, ref maxEffectiveKmh );
		AccumulateWheelSurface( Car.RearAxle, Car.RearAxle?.Right, roadWetness, cobbleWetBlend, speedKmh,
			rollShare, slipShare, ref groundedShare, ref dryRollShare, ref totalSlip, ref drySlip, ref dryScrubSlip, ref maxEffectiveKmh );

		if ( totalSlip > 0.001f )
			dryTarmacSkidWeight = Math.Clamp( drySlip / totalSlip, 0f, 1f );
		else if ( groundedShare > 0.001f )
			dryTarmacSkidWeight = Math.Clamp( dryRollShare / groundedShare, 0f, 1f );
		else
			dryTarmacSkidWeight = 0f;

		var frameDelta = MathF.Max( 0f, Time.Delta );
		var deltaSlip = MathF.Max( 0f, totalSlip - prevTotalSlip );
		prevTotalSlip = totalSlip;
		if ( deltaSlip > 0.06f )
			breakawayBoost = MathF.Max( breakawayBoost, Math.Clamp( deltaSlip * 1.4f, 0f, 0.30f ) );
		breakawayBoost = MathF.Max( 0f, breakawayBoost - frameDelta * 1.15f );

		var exteriorScale = CabinExteriorScale( cabin );
		var spatialBlend = mine ? MathX.Lerp( 1f, CabinSpatial, cabin ) : 1f;

		var rollSpeed01 = MathX.Clamp( ( speedKmh - 1.5f ) / 95f, 0f, 1f );
		var rollEnvelope = MathF.Pow( rollSpeed01, 0.75f ) * TireRollBaseGain * exteriorScale;
		var rollPitchSpeed01 = MathX.Clamp( speedKmh / 180f, 0f, 1f );
		var rollPitchDefault = MathX.Lerp( 0.75f, 1.35f, rollPitchSpeed01 );
		var rollPitchCobble = MathX.Lerp( 0.70f, 1.45f, MathX.Clamp( speedKmh / 140f, 0f, 1f ) );

		var skidSpeed01 = MathX.Clamp( ( maxEffectiveKmh - 4f ) / 38f, 0f, 1f );
		var skidEnvelope = skidSpeed01 * TireSkidBaseGain * ( 1f + breakawayBoost ) * exteriorScale;
		var skidPitch = MathX.Lerp( 0.85f, 1.22f, MathX.Clamp( maxEffectiveKmh / 140f, 0f, 1f ) ) + breakawayBoost * 0.20f;

		// Dedicated dry-tarmac limit scrub/breakaway layer: speaks early on wheelspin and turn-in edge before full squeal.
		tireScrubTarmacEvent ??= ResourceLibrary.Get<SoundEvent>( TireScrubTarmacPath );
		var scrubTarget = dryScrubSlip * skidSpeed01 * 0.72f * ( 1f + breakawayBoost * 0.8f ) * exteriorScale;
		var scrubPitch = MathX.Lerp( 0.88f, 1.24f, MathX.Clamp( maxEffectiveKmh / 130f, 0f, 1f ) ) + breakawayBoost * 0.12f;
		UpdateTireChannel(
			tireScrubTarmacEvent,
			ref tireScrubHandle,
			ref tireScrubVol,
			scrubTarget,
			scrubPitch,
			spatialBlend,
			mine,
			frameDelta );

		for ( var i = 0; i < TireSurfaceCount; i++ )
		{
			var rollTarget = rollShare[i] * rollEnvelope;
			var rollPitch = i == (int)TireSurfaceKind.Cobble ? rollPitchCobble : rollPitchDefault;
			UpdateTireChannel(
				ResolveTireEvent( TireRollPaths, TireRollEvents, i ),
				ref tireRollHandles[i],
				ref tireRollVols[i],
				rollTarget,
				rollPitch,
				spatialBlend,
				mine,
				frameDelta );

			var skidPath = TireSkidPaths[i];
			if ( skidPath is not null )
			{
				var skidTarget = slipShare[i] * skidEnvelope;
				UpdateTireChannel(
					ResolveTireEvent( TireSkidPaths, TireSkidEvents, i ),
					ref tireSkidHandles[i],
					ref tireSkidVols[i],
					skidTarget,
					skidPitch,
					spatialBlend,
					mine,
					frameDelta );
			}
		}

		if ( TireAudioLog && mine && Time.Now >= nextTireAudioLogTime )
		{
			nextTireAudioLogTime = Time.Now + TireLogIntervalSeconds;
			LogTireAudioState( speedKmh, roadWetness, rollShare, slipShare );
		}
	}

	void AccumulateWheelSurface(
		CarAxle axle,
		WheelState wheel,
		float roadWetness,
		float cobbleWetBlend,
		float speedKmh,
		Span<float> rollShare,
		Span<float> slipShare,
		ref float groundedShare,
		ref float dryRollShare,
		ref float totalSlip,
		ref float drySlip,
		ref float dryScrubSlip,
		ref float maxEffectiveKmh )
	{
		if ( axle is null || wheel is null || !wheel.IsGrounded || wheel.TireDetached )
			return;

		const float wheelWeight = 0.25f;
		groundedShare += wheelWeight;

		var (kind, wetBlend) = ClassifySurface( wheel.SurfaceName, roadWetness );
		var kindIndex = (int)kind;

		if ( kind == TireSurfaceKind.Tarmac && wetBlend > 0f )
		{
			var dry = 1f - wetBlend;
			rollShare[(int)TireSurfaceKind.Tarmac] += wheelWeight * dry;
			rollShare[(int)TireSurfaceKind.WetTarmac] += wheelWeight * wetBlend;
			dryRollShare += wheelWeight * dry;
		}
		else
		{
			rollShare[kindIndex] += wheelWeight;
			if ( kind == TireSurfaceKind.Tarmac )
				dryRollShare += wheelWeight;
		}

		var latSlip = MathF.Max( Math.Clamp( axle.SlideFactor, 0f, 1f ), wheel.IsSlipping ? 0.55f : 0f );
		if ( Car.IsDrifting )
			latSlip = MathF.Max( latSlip, 0.5f );

		var longSlip = Math.Clamp( wheel.FreeSpin / 260f, 0f, 1f );
		var wheelSlip = Math.Clamp( MathF.Max( latSlip, longSlip ) + 0.25f * MathF.Min( latSlip, longSlip ), 0f, 1f );
		// Early breakaway scrub starts from ~0.12 slip (turning limit or wheelspin), softening slightly once deep drift squeal takes over.
		var scrubSlip = Math.Clamp( ( MathF.Max( latSlip, longSlip * 1.15f ) - 0.10f ) / 0.55f, 0f, 1f );
		if ( latSlip > 0.45f || Car.IsDrifting )
			scrubSlip *= 0.65f;

		var freeSpinKmh = MathF.Abs( wheel.FreeSpin ) * Car.MetersPerUnit * 3.6f * 0.6f;
		if ( freeSpinKmh > maxEffectiveKmh )
			maxEffectiveKmh = freeSpinKmh;

		if ( wheelSlip <= 0.001f && scrubSlip <= 0.001f )
			return;

		var weightedSlip = wheelWeight * wheelSlip;
		totalSlip += weightedSlip;

		if ( kind == TireSurfaceKind.Tarmac )
		{
			var dry = 1f - wetBlend;
			drySlip += weightedSlip * dry;
			dryScrubSlip += wheelWeight * scrubSlip * dry;
			slipShare[(int)TireSurfaceKind.WetTarmac] += weightedSlip * wetBlend;
		}
		else if ( kind == TireSurfaceKind.Cobble )
		{
			var dry = 1f - cobbleWetBlend;
			slipShare[(int)TireSurfaceKind.Cobble] += weightedSlip * dry;
			dryScrubSlip += wheelWeight * scrubSlip * dry * 0.35f;
			slipShare[(int)TireSurfaceKind.WetTarmac] += weightedSlip * cobbleWetBlend;
		}
		else
		{
			slipShare[kindIndex] += weightedSlip;
		}
	}

	void UpdateTireChannel(
		SoundEvent evt,
		ref SoundHandle handle,
		ref float currentVol,
		float targetVol,
		float pitch,
		float spatialBlend,
		bool mine,
		float frameDelta )
	{
		if ( evt is null )
		{
			if ( handle.IsValid() )
			{
				handle.Stop( TireStopFadeSeconds );
				handle = default;
			}
			currentVol = 0f;
			return;
		}

		var rate = targetVol > currentVol ? TireAttackRate : TireReleaseRate;
		var alpha = MathF.Min( 1f, frameDelta * rate );
		currentVol = MathX.Lerp( currentVol, targetVol, alpha );

		if ( currentVol < TireStopThreshold && targetVol < TireStopThreshold )
		{
			currentVol = 0f;
			if ( handle.IsValid() )
			{
				handle.Stop( TireStopFadeSeconds );
				handle = default;
			}
			return;
		}

		if ( !handle.IsValid() || !handle.IsPlaying )
		{
			if ( targetVol < TireStopThreshold )
			{
				currentVol = 0f;
				handle = default;
				return;
			}

			handle = Sound.Play( evt, WorldPosition );
			if ( !handle.IsValid() )
				return;
		}

		handle.TargetMixer = CarAudioMixers.Vehicle;
		handle.Volume = currentVol;
		handle.Pitch = pitch;
		handle.Position = WorldPosition;
		handle.OcclusionEnabled = !mine;
		handle.SpacialBlend = spatialBlend;
	}

	static SoundEvent ResolveTireEvent( string[] paths, SoundEvent[] cache, int index )
	{
		var path = paths[index];
		if ( path is null )
			return null;

		return cache[index] ??= ResourceLibrary.Get<SoundEvent>( path );
	}

	float SampleRoadWetness()
	{
		if ( Time.Now < nextRoadWetnessLookup )
			return cachedRoadWetness;

		nextRoadWetnessLookup = Time.Now + WetnessCacheIntervalSeconds;

		var scene = Scene;
		if ( scene is null )
		{
			cachedRoadWetness = 0f;
			return 0f;
		}

		if ( Backfire.RoadWetnessProvider is { } provider )
		{
			cachedRoadWetness = Math.Clamp( provider( scene, WorldPosition ), 0f, 1f );
			return cachedRoadWetness;
		}

		if ( cachedWetnessSource is Component cachedComp && ( !cachedComp.IsValid() || !cachedComp.Active ) )
			cachedWetnessSource = null;

		if ( cachedWetnessSource is null )
		{
			foreach ( var src in scene.GetAll<IRoadWetnessSource>() )
			{
				if ( src is Component comp && ( !comp.IsValid() || !comp.Active ) )
					continue;
				cachedWetnessSource = src;
				break;
			}
		}

		cachedRoadWetness = cachedWetnessSource is not null
			? Math.Clamp( cachedWetnessSource.GetRoadWetness( WorldPosition ), 0f, 1f )
			: 0f;

		return cachedRoadWetness;
	}

	void PauseSurfaceTires( bool paused )
	{
		if ( tireScrubHandle.IsValid() )
			tireScrubHandle.Paused = paused;

		for ( var i = 0; i < TireSurfaceCount; i++ )
		{
			if ( tireRollHandles[i].IsValid() )
				tireRollHandles[i].Paused = paused;
			if ( tireSkidHandles[i].IsValid() )
				tireSkidHandles[i].Paused = paused;
		}
	}

	void StopSurfaceTires()
	{
		if ( tireScrubHandle.IsValid() )
			tireScrubHandle.Stop( 0.1f );
		tireScrubHandle = default;
		tireScrubVol = 0f;
		prevTotalSlip = 0f;
		breakawayBoost = 0f;

		for ( var i = 0; i < TireSurfaceCount; i++ )
		{
			if ( tireRollHandles[i].IsValid() )
				tireRollHandles[i].Stop( 0.1f );
			tireRollHandles[i] = default;
			tireRollVols[i] = 0f;

			if ( tireSkidHandles[i].IsValid() )
				tireSkidHandles[i].Stop( 0.1f );
			tireSkidHandles[i] = default;
			tireSkidVols[i] = 0f;
		}

		dryTarmacSkidWeight = 1f;
	}

	void LogTireAudioState( float speedKmh, float roadWetness, ReadOnlySpan<float> rollShare, ReadOnlySpan<float> slipShare )
	{
		var sb = new StringBuilder();
		sb.Append( $"[CarSound.Tires] {GameObject?.Name}: {speedKmh:F0} km/h wet={roadWetness:F2} drySkid={dryTarmacSkidWeight:F2} skidLoop={skidVol:F2}" );

		for ( var i = 0; i < TireSurfaceCount; i++ )
		{
			if ( rollShare[i] > 0.001f || tireRollVols[i] > TireStopThreshold || slipShare[i] > 0.001f || tireSkidVols[i] > TireStopThreshold )
			{
				sb.Append( $" | {(TireSurfaceKind)i}: roll={rollShare[i]:F2}({tireRollVols[i]:F2})" );
				if ( slipShare[i] > 0.001f || tireSkidVols[i] > TireStopThreshold )
					sb.Append( $" skid={slipShare[i]:F2}({tireSkidVols[i]:F2})" );
			}
		}

		Log.Info( sb.ToString() );
	}
}
