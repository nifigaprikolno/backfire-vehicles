using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Procedural road spray and directional contact dirt/mud/snow layer rendered by <c>car_paint.shader</c>
/// without consuming the 16 <c>PaintMark0..15</c> scratch slots.
///
/// The car owner simulates accumulation from road surfaces, rain/puddles, off-road impacts/scrapes, and deep-water
/// rinsing into owner-authoritative <c>[Sync]</c> scalars; every machine uploads the matching <c>DirtZonesA</c>,
/// <c>DirtZonesB</c>, and <c>DirtColor</c> attributes to the car's painted <see cref="ModelRenderer"/>s.
/// </summary>
public sealed partial class CarDamage
{
	internal const float DefaultDirtR = 0.34f;
	internal const float DefaultDirtG = 0.27f;
	internal const float DefaultDirtB = 0.20f;

	// ---- inspector tuning ----
	/// <summary>Master toggle for procedural road spray and contact mud accumulation.</summary>
	[Property, Group( "Dirt" )] public bool DirtEnabled { get; set; } = true;

	/// <summary>Lower-body road spray accumulation per second at 100 km/h on dry gravel (Density = 1).</summary>
	[Property, Group( "Dirt" ), Range( 0f, 0.25f )] public float RoadDirtRate { get; set; } = 0.014f;

	/// <summary>Multiplier for directional soil/mud smeared on off-road impacts and scrapes.</summary>
	[Property, Group( "Dirt" ), Range( 0f, 3f )] public float ContactDirtScale { get; set; } = 1f;

	/// <summary>Rate per second at which deep standing water rinses lower and side dirt away.</summary>
	[Property, Group( "Dirt" ), Range( 0f, 1f )] public float WaterWashRate { get; set; } = 0.22f;

	// ---- synced state (owner simulates, proxies & late joiners read) ----
	[Sync] public float DirtFront { get; set; }
	[Sync] public float DirtRear { get; set; }
	[Sync] public float DirtLeft { get; set; }
	[Sync] public float DirtRight { get; set; }
	[Sync] public float DirtRoof { get; set; }
	[Sync] public float DirtLower { get; set; }
	[Sync] public float DirtWetness { get; set; }
	[Sync] public float DirtColorR { get; set; } = DefaultDirtR;
	[Sync] public float DirtColorG { get; set; } = DefaultDirtG;
	[Sync] public float DirtColorB { get; set; } = DefaultDirtB;

	// ---- exact public API (consumed by DevDamageBench & shader upload) ----
	public Vector4 DirtZonesA => new( DirtFront, DirtRear, DirtLeft, DirtRight );
	public Vector4 DirtZonesB => new( DirtRoof, DirtLower, DirtWetness, GetDirtSeed() );
	public Color DirtColor => new( DirtColorR, DirtColorG, DirtColorB, 1f );

	// ---- local caches (zero per-frame allocations) ----
	struct DirtRendererSlot
	{
		public ModelRenderer Renderer;
		public SceneObject LastSceneObject;
	}

	struct DebrisDirtSlot
	{
		public ModelRenderer Renderer;
		public SceneObject LastSceneObject;
		public Vector4 ZonesA;
		public Vector4 ZonesB;
		public Vector4 Color;
	}

	static readonly string[] DirtySurfaceTokens =
	{
		"gravel", "dirt", "mud", "sand", "grass", "snowbank", "snow",
	};

	readonly List<DirtRendererSlot> dirtRenderers = new( 32 );
	readonly List<DebrisDirtSlot> debrisDirt = new( 8 );

	ICarWaterState dirtWaterContact;
	string lastGroundedSurface = "";
	float dirtSeed;
	bool dirtSeedReady;
	bool dirtDirty = true;
	bool dirtUploadedOnce;
	Vector4 lastUploadedDirtA;
	Vector4 lastUploadedDirtB;
	Vector4 lastUploadedDirtColor;
	float nextDirtUploadAt;

	float GetDirtSeed()
	{
		if ( !dirtSeedReady && GameObject.IsValid() )
		{
			dirtSeed = (unchecked((uint)GameObject.Id.GetHashCode()) % 9973u) * 0.01f;
			dirtSeedReady = true;
		}
		return dirtSeed;
	}

	static float Clamp01( float v ) => float.IsFinite( v ) ? Math.Clamp( v, 0f, 1f ) : 0f;

	void InitDirt()
	{
		GetDirtSeed();
		dirtWaterContact = GetComponent<ICarWaterState>();
		nextDirtUploadAt = 0f;
		dirtDirty = true;
		dirtUploadedOnce = false;
		RefreshDirtRenderers();
	}

	// ---------------------------------------------------------------- public API

	/// <summary>Adds directional contact dirt to a zone (owner-authoritative). Pass <paramref name="wetness"/> &gt;= 0 to blend mud wetness.</summary>
	public void AddContactDirt( CarZone zone, float amount, Color? color = null, float wetness = -1f )
	{
		if ( IsProxy || !float.IsFinite( amount ) || amount <= 0f )
			return;

		var existing = MaxDirtLevel();
		switch ( zone )
		{
			case CarZone.Front: DirtFront = Clamp01( DirtFront + amount ); break;
			case CarZone.Rear:  DirtRear  = Clamp01( DirtRear  + amount ); break;
			case CarZone.Left:  DirtLeft  = Clamp01( DirtLeft  + amount ); break;
			case CarZone.Right: DirtRight = Clamp01( DirtRight + amount ); break;
			case CarZone.Roof:  DirtRoof  = Clamp01( DirtRoof  + amount ); break;
			default:            DirtLower = Clamp01( DirtLower + amount ); break;
		}

		if ( color is Color c )
			BlendDirtColor( c, amount, existing );

		if ( wetness >= 0f )
		{
			var targetWet = Clamp01( wetness );
			if ( existing <= 0.005f )
			{
				DirtWetness = targetWet;
			}
			else
			{
				var t = Math.Clamp( amount / MathF.Max( 0.04f, existing + amount ), 0.15f, 1f );
				DirtWetness = Clamp01( MathX.Lerp( DirtWetness, targetWet, t ) );
			}
		}

		dirtDirty = true;
	}

	/// <summary>Sets all exterior dirt zones to <paramref name="amount"/> (owner-authoritative). Amount &lt;= 0 clears all dirt.</summary>
	public void SetDirtAll( float amount, Color? color = null, float wetness = -1f )
	{
		if ( IsProxy )
			return;

		var clamped = Clamp01( amount );
		if ( clamped <= 0f )
		{
			ClearDirt();
			return;
		}

		DirtFront = clamped;
		DirtRear = clamped;
		DirtLeft = clamped;
		DirtRight = clamped;
		DirtRoof = clamped;
		DirtLower = clamped;

		if ( color is Color c )
		{
			DirtColorR = Math.Clamp( float.IsFinite( c.r ) ? c.r : DefaultDirtR, 0.05f, 0.96f );
			DirtColorG = Math.Clamp( float.IsFinite( c.g ) ? c.g : DefaultDirtG, 0.05f, 0.96f );
			DirtColorB = Math.Clamp( float.IsFinite( c.b ) ? c.b : DefaultDirtB, 0.05f, 0.96f );
		}

		if ( wetness >= 0f )
			DirtWetness = Clamp01( wetness );

		dirtDirty = true;
	}

	/// <summary>Resets all dirt zones and colour back to clean defaults and pushes zeroed attributes to all renderers.</summary>
	public void ClearDirt()
	{
		if ( !IsProxy )
		{
			DirtFront = 0f;
			DirtRear = 0f;
			DirtLeft = 0f;
			DirtRight = 0f;
			DirtRoof = 0f;
			DirtLower = 0f;
			DirtWetness = 0f;
			DirtColorR = DefaultDirtR;
			DirtColorG = DefaultDirtG;
			DirtColorB = DefaultDirtB;
		}

		ClearDirtAttributes();
	}

	void SetZoneDirt( CarZone zone, float amount, float wetness )
	{
		if ( IsProxy )
			return;

		var v = Clamp01( amount );
		switch ( zone )
		{
			case CarZone.Front: DirtFront = v; break;
			case CarZone.Rear:  DirtRear  = v; break;
			case CarZone.Left:  DirtLeft  = v; break;
			case CarZone.Right: DirtRight = v; break;
			case CarZone.Roof:  DirtRoof  = v; break;
			default:            DirtLower = v; break;
		}

		if ( wetness >= 0f )
			DirtWetness = Clamp01( wetness );

		dirtDirty = true;
	}

	/// <summary>Partial wipe on quick body repair (owner-only).</summary>
	void ReduceDirt( float scale )
	{
		if ( IsProxy )
			return;

		scale = Clamp01( scale );
		DirtFront *= scale;
		DirtRear *= scale;
		DirtLeft *= scale;
		DirtRight *= scale;
		DirtRoof *= scale;
		DirtLower *= scale;
		DirtWetness *= scale;
		dirtDirty = true;
	}

	/// <summary>Snapshot helper: clears local renderer dirt state without RPCs (and synced dirt on owner).</summary>
	void ClearDirtLocal()
	{
		if ( !IsProxy )
		{
			DirtFront = 0f;
			DirtRear = 0f;
			DirtLeft = 0f;
			DirtRight = 0f;
			DirtRoof = 0f;
			DirtLower = 0f;
			DirtWetness = 0f;
			DirtColorR = DefaultDirtR;
			DirtColorG = DefaultDirtG;
			DirtColorB = DefaultDirtB;
		}

		ClearDirtAttributes();
		dirtDirty = true;
	}

	/// <summary>Snapshot helper: restores synced dirt values on owner with safe defaults for older snapshots.</summary>
	void ApplyDirtSnapshot( CarDamageSnapshot snap )
	{
		if ( IsProxy || snap is null )
			return;

		DirtFront = Clamp01( snap.DirtFront );
		DirtRear = Clamp01( snap.DirtRear );
		DirtLeft = Clamp01( snap.DirtLeft );
		DirtRight = Clamp01( snap.DirtRight );
		DirtRoof = Clamp01( snap.DirtRoof );
		DirtLower = Clamp01( snap.DirtLower );
		DirtWetness = Clamp01( snap.DirtWetness );

		var hasColor = snap.DirtColorR > 0.0001f || snap.DirtColorG > 0.0001f || snap.DirtColorB > 0.0001f;
		DirtColorR = hasColor ? Math.Clamp( float.IsFinite( snap.DirtColorR ) ? snap.DirtColorR : DefaultDirtR, 0.05f, 1f ) : DefaultDirtR;
		DirtColorG = hasColor ? Math.Clamp( float.IsFinite( snap.DirtColorG ) ? snap.DirtColorG : DefaultDirtG, 0.05f, 1f ) : DefaultDirtG;
		DirtColorB = hasColor ? Math.Clamp( float.IsFinite( snap.DirtColorB ) ? snap.DirtColorB : DefaultDirtB, 0.05f, 1f ) : DefaultDirtB;
		dirtDirty = true;
	}

	// ---------------------------------------------------------------- accumulation (owner)

	ICarWaterState GetWaterContact()
	{
		if ( !dirtWaterContact.IsValid() )
			dirtWaterContact = GetComponent<ICarWaterState>();
		return dirtWaterContact;
	}

	float SampleWeatherWetness()
	{
		var attrs = Scene?.RenderAttributes;
		if ( attrs is not null && attrs.GetFloat( "Freezing" ) > 0.5f )
			return 0f;

		var attrWet = Clamp01( attrs?.GetFloat( "Wetness" ) ?? 0f );
		var providerWet = Backfire.RoadWetnessProvider is not null && Scene.IsValid()
			? Clamp01( Backfire.RoadWetnessProvider( Scene, WorldPosition ) )
			: 0f;
		return MathF.Max( attrWet, providerWet );
	}

	static bool IsDirtySurface( string surfaceName )
	{
		if ( string.IsNullOrEmpty( surfaceName ) )
			return false;

		for ( int i = 0; i < DirtySurfaceTokens.Length; i++ )
		{
			if ( surfaceName.Contains( DirtySurfaceTokens[i], StringComparison.OrdinalIgnoreCase ) )
				return true;
		}
		return false;
	}

	static bool IsPavedSurface( string surfaceName )
	{
		if ( string.IsNullOrEmpty( surfaceName ) )
			return false;

		return surfaceName.Contains( "asphalt", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "concrete", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "cobblestone", StringComparison.OrdinalIgnoreCase )
			|| surfaceName.Contains( "tile", StringComparison.OrdinalIgnoreCase );
	}

	static bool IsSnowSurface( string surfaceName )
	{
		if ( string.IsNullOrEmpty( surfaceName ) )
			return false;

		return surfaceName.Contains( "snow", StringComparison.OrdinalIgnoreCase );
	}

	static Color ComputeSurfaceDirtColor( string surfaceName, SurfaceFx fx, float wetness )
	{
		if ( IsSnowSurface( surfaceName ) )
		{
			var wetSnow = FxSurfaces.Wet( fx, wetness * 0.25f ).Dust;
			return new Color(
				Math.Clamp( wetSnow.r * 0.94f, 0.68f, 0.95f ),
				Math.Clamp( wetSnow.g * 0.95f, 0.70f, 0.96f ),
				Math.Clamp( wetSnow.b * 0.96f, 0.72f, 0.98f ),
				1f );
		}

		if ( !string.IsNullOrEmpty( surfaceName ) && surfaceName.Contains( "mud", StringComparison.OrdinalIgnoreCase ) )
		{
			// Keep mud a rich linear soil brown rather than washing it toward neutral grey when soaked.
			var wetMud = FxSurfaces.Wet( fx, wetness * 0.30f ).Dust;
			var shade = MathX.Lerp( 0.92f, 0.72f, wetness );
			return new Color(
				Math.Clamp( wetMud.r * shade, 0.14f, 0.40f ),
				Math.Clamp( wetMud.g * shade * 0.94f, 0.10f, 0.30f ),
				Math.Clamp( wetMud.b * shade * 0.88f, 0.06f, 0.22f ),
				1f );
		}

		var dust = FxSurfaces.Wet( fx, wetness ).Dust;
		var settle = MathX.Lerp( 0.76f, 0.68f, wetness );
		return new Color(
			Math.Clamp( dust.r * settle, 0.10f, 0.78f ),
			Math.Clamp( dust.g * settle, 0.08f, 0.74f ),
			Math.Clamp( dust.b * settle, 0.06f, 0.66f ),
			1f );
	}

	float MaxDirtLevel()
		=> MathF.Max(
			MathF.Max( MathF.Max( DirtFront, DirtRear ), MathF.Max( DirtLeft, DirtRight ) ),
			MathF.Max( DirtRoof, DirtLower ) );

	void BlendDirtColor( Color target, float addedAmount, float existingDirt )
	{
		var r = Math.Clamp( float.IsFinite( target.r ) ? target.r : DefaultDirtR, 0.06f, 0.96f );
		var g = Math.Clamp( float.IsFinite( target.g ) ? target.g : DefaultDirtG, 0.06f, 0.96f );
		var b = Math.Clamp( float.IsFinite( target.b ) ? target.b : DefaultDirtB, 0.06f, 0.96f );

		var t = existingDirt <= 0.005f
			? 1f
			: Math.Clamp( addedAmount / MathF.Max( 0.04f, existingDirt + addedAmount ), 0.02f, 1f );

		var nr = MathX.Lerp( DirtColorR, r, t );
		var ng = MathX.Lerp( DirtColorG, g, t );
		var nb = MathX.Lerp( DirtColorB, b, t );

		if ( MathF.Abs( nr - DirtColorR ) > 0.0002f ) DirtColorR = nr;
		if ( MathF.Abs( ng - DirtColorG ) > 0.0002f ) DirtColorG = ng;
		if ( MathF.Abs( nb - DirtColorB ) > 0.0002f ) DirtColorB = nb;
	}

	/// <summary>Owner fixed-step road spray, puddle splash, deep-water rinsing, and drying.</summary>
	void UpdateDirt( float dt )
	{
		if ( !DirtEnabled || IsProxy || Scene.IsEditor || Backfire.IsReplayPlayback || !car.IsValid() || dt <= 0f )
			return;

		var speedKmh = MathF.Abs( car.SpeedKmh );
		var surface = car.CurrentSurfaceName ?? "";
		if ( !string.IsNullOrEmpty( surface ) && !string.Equals( surface, "Airborne", StringComparison.OrdinalIgnoreCase ) )
			lastGroundedSurface = surface;

		var weatherWet = SampleWeatherWetness();
		var water = GetWaterContact();
		var submersion = water.IsValid() ? Clamp01( water.SubmersionFraction ) : 0f;
		var inDeepWater = submersion > 0.001f;
		var puddle = water.IsValid() ? Clamp01( water.PuddleDepth ) : 0f;
		var splash = water.IsValid() ? Clamp01( water.SplashBurst ) : 0f;
		var surfaceWetness = MathF.Max( weatherWet, MathF.Max( puddle, splash * 0.85f ) );

		if ( inDeepWater )
		{
			var depthFrac = Math.Clamp( submersion, 0.15f, 1f );
			var washSpeed = 0.5f + Math.Clamp( speedKmh / 60f, 0f, 1.5f );
			var wash = WaterWashRate * depthFrac * washSpeed * dt;
			if ( wash > 0f )
			{
				var sideWash = wash * 0.65f;
				if ( DirtLower > 0f ) DirtLower = MathF.Max( 0f, DirtLower - wash );
				if ( DirtFront > 0f ) DirtFront = MathF.Max( 0f, DirtFront - sideWash );
				if ( DirtRear  > 0f ) DirtRear  = MathF.Max( 0f, DirtRear  - sideWash );
				if ( DirtLeft  > 0f ) DirtLeft  = MathF.Max( 0f, DirtLeft  - sideWash );
				if ( DirtRight > 0f ) DirtRight = MathF.Max( 0f, DirtRight - sideWash );
			}

			var nextWet = MathF.Min( 1f, DirtWetness + (0.65f + 0.85f * depthFrac) * dt );
			if ( nextWet > DirtWetness + 0.0002f )
				DirtWetness = nextWet;
			return;
		}

		var anyDirt = MaxDirtLevel();

		if ( speedKmh > 15f && RoadDirtRate > 0f )
		{
			if ( IsDirtySurface( surface ) )
			{
				var fx = FxSurfaces.Get( surface );
				if ( fx.Density > 0f )
				{
					var speedFactor = Math.Clamp( (speedKmh - 15f) / 85f, 0f, 1.8f );
					var wetBoost = 1f + surfaceWetness * 0.85f + splash * 0.65f;
					var delta = RoadDirtRate * speedFactor * fx.Density * wetBoost * dt;
					if ( delta > 0f )
					{
						var nextLower = MathF.Min( 1f, DirtLower + delta );
						if ( nextLower != DirtLower )
							DirtLower = nextLower;

						var targetColor = ComputeSurfaceDirtColor( surface, fx, surfaceWetness );
						BlendDirtColor( targetColor, delta * 1.8f, anyDirt );
						anyDirt = MathF.Max( anyDirt, nextLower );

						if ( surfaceWetness > DirtWetness )
						{
							var wetRate = 0.12f + 0.35f * surfaceWetness + 0.45f * splash;
							DirtWetness = MathX.Approach( DirtWetness, surfaceWetness, wetRate * dt );
						}
					}
				}
			}
			else if ( IsPavedSurface( surface ) && anyDirt > 0.01f && surfaceWetness > DirtWetness )
			{
				var wetRate = 0.08f + 0.25f * surfaceWetness + 0.40f * splash;
				DirtWetness = MathX.Approach( DirtWetness, surfaceWetness, wetRate * dt );
			}
		}

		// Wetness equilibrium: soak gradually in rain, dry gradually in dry air (faster at speed).
		if ( anyDirt > 0.01f && weatherWet > DirtWetness + 0.005f )
		{
			DirtWetness = MathX.Approach( DirtWetness, weatherWet, 0.06f * dt );
		}
		else if ( DirtWetness > weatherWet + 0.0005f && weatherWet < 0.25f && puddle < 0.10f && splash < 0.05f )
		{
			var dryRate = 0.018f + Math.Clamp( speedKmh / 140f, 0f, 1f ) * 0.022f;
			var dried = MathX.Approach( DirtWetness, weatherWet, dryRate * dt );
			DirtWetness = dried < 0.0005f ? 0f : dried;
		}
	}

	/// <summary>Owner contact hook called from <see cref="Hit"/> on impacts and scrapes.</summary>
	void AccumulateContactDirt( CarZone zone, float severity, float slideKmh, string otherSurface )
	{
		if ( !DirtEnabled || IsProxy || Scene.IsEditor || ContactDirtScale <= 0f )
			return;

		var surface = !string.IsNullOrEmpty( otherSurface )
			? otherSurface
			: (car.IsValid() ? car.CurrentSurfaceName : "");
		if ( string.IsNullOrEmpty( surface ) || string.Equals( surface, "Airborne", StringComparison.OrdinalIgnoreCase ) )
			surface = lastGroundedSurface ?? "";

		if ( !IsDirtySurface( surface ) )
			return;

		var fx = FxSurfaces.Get( surface );
		var density = fx.Density > 0f ? Math.Clamp( fx.Density, 0.5f, 2f ) : 1f;
		var weatherWet = SampleWeatherWetness();
		var water = GetWaterContact();
		var puddle = water.IsValid() ? Clamp01( water.PuddleDepth ) : 0f;
		var wetness = MathF.Max( weatherWet, puddle );

		var impactTerm = Math.Clamp( severity, 0f, 1f ) * 0.65f;
		var slideTerm = Math.Clamp( slideKmh / 90f, 0f, 1f ) * 0.14f;
		var wetStick = 1f + wetness * 0.45f;
		var amount = (impactTerm + slideTerm) * density * wetStick * ContactDirtScale;
		if ( amount <= 0.002f )
			return;

		var color = ComputeSurfaceDirtColor( surface, fx, wetness );
		if ( zone == CarZone.Roof )
		{
			AddContactDirt( CarZone.Roof, amount, color, wetness );
			AddContactDirt( CarZone.Left, amount * 0.45f, color, wetness );
			AddContactDirt( CarZone.Right, amount * 0.45f, color, wetness );
			AddContactDirt( CarZone.Front, amount * 0.30f, color, wetness );
			AddContactDirt( CarZone.Rear, amount * 0.30f, color, wetness );
		}
		else
		{
			AddContactDirt( zone, amount, color, wetness );
			if ( zone is CarZone.Front or CarZone.Rear or CarZone.Left or CarZone.Right )
				AddContactDirt( CarZone.Under, amount * 0.25f, color, wetness );
		}
	}

	// ---------------------------------------------------------------- GPU upload & debris copy

	void RefreshDirtRenderers()
	{
		dirtRenderers.Clear();
		foreach ( var r in GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( !r.IsValid() || r.Model is null || r is SkinnedModelRenderer || r.GameObject.Tags.Has( "carglass" ) )
				continue;
			dirtRenderers.Add( new DirtRendererSlot { Renderer = r, LastSceneObject = null } );
		}
	}

	static void ApplyDirtAttributes( SceneObject so, Vector4 zonesA, Vector4 zonesB, Vector4 color )
	{
		var attributes = so.Attributes;
		attributes.Set( "DirtZonesA", zonesA );
		attributes.Set( "DirtZonesB", zonesB );
		attributes.Set( "DirtColor", color );
	}

	static bool ApproximatelyEqual( Vector4 a, Vector4 b )
		=> MathF.Abs( a.x - b.x ) <= 0.0005f
		&& MathF.Abs( a.y - b.y ) <= 0.0005f
		&& MathF.Abs( a.z - b.z ) <= 0.0005f
		&& MathF.Abs( a.w - b.w ) <= 0.0005f;

	void ClearDirtAttributes()
	{
		var seed = GetDirtSeed();
		var zeroA = Vector4.Zero;
		var zeroB = new Vector4( 0f, 0f, 0f, seed );
		var defColor = new Vector4( DefaultDirtR, DefaultDirtG, DefaultDirtB, 1f );

		RefreshDirtRenderers();
		for ( int i = 0; i < dirtRenderers.Count; i++ )
		{
			var slot = dirtRenderers[i];
			if ( !slot.Renderer.IsValid() || slot.Renderer.SceneObject is not { } so )
				continue;
			ApplyDirtAttributes( so, zeroA, zeroB, defColor );
			slot.LastSceneObject = so;
			dirtRenderers[i] = slot;
		}

		lastUploadedDirtA = zeroA;
		lastUploadedDirtB = zeroB;
		lastUploadedDirtColor = defColor;
		dirtUploadedOnce = true;
		dirtDirty = false;
	}

	/// <summary>Torn-off body parts keep the car's current dirt/mud coating when spawned as debris.</summary>
	internal void CopyDirt( ModelRenderer to )
	{
		if ( !to.IsValid() || !DirtEnabled || MaxDirtLevel() <= 0.001f )
			return;

		var zonesA = DirtZonesA;
		var zonesB = DirtZonesB;
		var color = new Vector4( DirtColorR, DirtColorG, DirtColorB, 1f );

		SceneObject appliedSo = null;
		if ( to.SceneObject is { } so )
		{
			ApplyDirtAttributes( so, zonesA, zonesB, color );
			appliedSo = so;
		}

		debrisDirt.Add( new DebrisDirtSlot
		{
			Renderer = to,
			LastSceneObject = appliedSo,
			ZonesA = zonesA,
			ZonesB = zonesB,
			Color = color,
		} );
	}

	/// <summary>
	/// Uploads <c>DirtZonesA</c>, <c>DirtZonesB</c>, and <c>DirtColor</c> to every painted renderer when values change,
	/// when a renderer rebuilds its <see cref="SceneObject"/>, or once per second. Zero per-frame heap allocations.
	/// </summary>
	void UploadDirt( bool force = false )
	{
		// Keep detached debris coatings synced if their SceneObject was created or rebuilt after SpawnDebris.
		for ( int i = debrisDirt.Count - 1; i >= 0; i-- )
		{
			var d = debrisDirt[i];
			if ( !d.Renderer.IsValid() )
			{
				int last = debrisDirt.Count - 1;
				debrisDirt[i] = debrisDirt[last];
				debrisDirt.RemoveAt( last );
				continue;
			}

			var dso = d.Renderer.SceneObject;
			if ( dso is not null && dso != d.LastSceneObject )
			{
				ApplyDirtAttributes( dso, d.ZonesA, d.ZonesB, d.Color );
				d.LastSceneObject = dso;
				debrisDirt[i] = d;
			}
		}

		var seed = GetDirtSeed();
		var zonesA = DirtEnabled ? DirtZonesA : Vector4.Zero;
		var zonesB = DirtEnabled ? new Vector4( DirtRoof, DirtLower, DirtWetness, seed ) : new Vector4( 0f, 0f, 0f, seed );
		var color = new Vector4( DirtColorR, DirtColorG, DirtColorB, 1f );
		var hasDirt = MathF.Max( MathF.Max( zonesA.x, zonesA.y ), MathF.Max( MathF.Max( zonesA.z, zonesA.w ), MathF.Max( zonesB.x, zonesB.y ) ) ) > 0.0005f;

		var valuesChanged = force
			|| !dirtUploadedOnce
			|| dirtDirty
			|| !ApproximatelyEqual( zonesA, lastUploadedDirtA )
			|| !ApproximatelyEqual( zonesB, lastUploadedDirtB )
			|| !ApproximatelyEqual( color, lastUploadedDirtColor );

		var now = RealTime.Now;
		var periodic = now >= nextDirtUploadAt;
		if ( periodic )
			nextDirtUploadAt = now + 1f;

		// Only re-scan child renderers on startup, forced push, or periodic tick while dirty.
		if ( dirtRenderers.Count == 0 || force || (periodic && (hasDirt || valuesChanged)) )
			RefreshDirtRenderers();

		var pushAll = valuesChanged || (periodic && hasDirt);
		for ( int i = 0; i < dirtRenderers.Count; i++ )
		{
			var slot = dirtRenderers[i];
			if ( !slot.Renderer.IsValid() )
				continue;
			var so = slot.Renderer.SceneObject;
			if ( so is null )
				continue;
			if ( !pushAll && slot.LastSceneObject == so )
				continue;

			ApplyDirtAttributes( so, zonesA, zonesB, color );
			slot.LastSceneObject = so;
			dirtRenderers[i] = slot;
		}

		if ( valuesChanged )
		{
			lastUploadedDirtA = zonesA;
			lastUploadedDirtB = zonesB;
			lastUploadedDirtColor = color;
			dirtUploadedOnce = true;
			dirtDirty = false;
		}
	}

	// ---------------------------------------------------------------- dev command

	static CarDamage FindActiveCarDamage()
	{
		var scene = Game.ActiveScene;
		if ( scene is null )
			return null;

		CarDamage ownedFallback = null;
		CarDamage anyFallback = null;
		foreach ( var damage in scene.GetAllComponents<CarDamage>() )
		{
			if ( !damage.IsValid() )
				continue;
			anyFallback ??= damage;
			if ( !damage.IsProxy )
				ownedFallback ??= damage;
			var c = damage.GetComponent<Car>();
			if ( c.IsValid() && c.IsLocallyDriven )
				return damage;
		}
		return ownedFallback ?? anyFallback;
	}

	/// <summary>
	/// Dev: <c>backfire_dirt [amount 0..1] [zone: all|front|rear|left|right|roof|lower] [wetness 0..1]</c>.
	/// Passing amount &lt;= 0 clears all dirt.
	/// </summary>
	[ConCmd( "backfire_dirt" )]
	public static void DirtCommand( float amount = 0.8f, string zone = "all", float wetness = -1f )
	{
		var damage = FindActiveCarDamage();
		if ( !damage.IsValid() )
		{
			Log.Info( "[Backfire] dirt: no car" );
			return;
		}
		if ( damage.IsProxy )
		{
			Log.Info( "[Backfire] dirt: car is proxy (run on owner)" );
			return;
		}

		if ( amount <= 0f )
		{
			damage.ClearDirt();
			Log.Info( "[Backfire] dirt: cleared" );
			return;
		}

		var clamped = Clamp01( amount );
		var key = (zone ?? "all").Trim().ToLowerInvariant();
		switch ( key )
		{
			case "" or "all":
				damage.SetDirtAll( clamped, wetness: wetness );
				break;
			case "front":
				damage.SetZoneDirt( CarZone.Front, clamped, wetness );
				break;
			case "rear":
				damage.SetZoneDirt( CarZone.Rear, clamped, wetness );
				break;
			case "left":
				damage.SetZoneDirt( CarZone.Left, clamped, wetness );
				break;
			case "right":
				damage.SetZoneDirt( CarZone.Right, clamped, wetness );
				break;
			case "roof":
				damage.SetZoneDirt( CarZone.Roof, clamped, wetness );
				break;
			case "lower":
				damage.SetZoneDirt( CarZone.Under, clamped, wetness );
				break;
			default:
				Log.Info( $"[Backfire] dirt: unknown zone '{zone}' (use all|front|rear|left|right|roof|lower)" );
				return;
		}

		damage.UploadDirt( force: true );
		Log.Info( $"[Backfire] dirt: {key}={clamped:F2} wet={damage.DirtWetness:F2} A={damage.DirtZonesA} B={damage.DirtZonesB}" );
	}
}
