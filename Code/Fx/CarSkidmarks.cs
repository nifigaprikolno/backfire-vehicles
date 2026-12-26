using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Leaves rubber streaks on the ground while tires slip - one mark per wheel, sized off the
/// wheel's own <see cref="CarAxle.WheelWidth"/> via <see cref="WidthScale"/> so its edges line up
/// with the tire's. Reads each wheel's slip state / contact point straight off the sibling
/// <see cref="Car"/> every fixed update and renders each continuous skid as an engine
/// <see cref="LineRenderer"/> ribbon (world-space point list, flat-facing mode), colored per the
/// terrain it's laid on. Strips are anchored to the scene, not the car, so marks stay where they
/// were laid, and each self-destructs after <see cref="MarkLifetimeSeconds"/> via the same
/// <c>TemporaryEffect</c> the engine's own bullet impacts use.
/// </summary>
[Title( "Car Skidmarks" )]
[Category( "Physics" )]
[Icon( "gesture" )]
public class CarSkidmarks : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>Minimum travel distance between recorded points - lower is smoother curves but more geometry.</summary>
	[Property] public float MinSegmentLength { get; set; } = 6f;

	/// <summary>A strip is capped at this many points; a longer skid just continues in a fresh strip.</summary>
	[Property] public int MaxPointsPerStrip { get; set; } = 128;

	/// <summary>How long a laid mark stays in the world before its GameObject self-destructs.</summary>
	[Property] public float MarkLifetimeSeconds { get; set; } = 180f;

	/// <summary>
	/// The mark's width as a fraction of the wheel's <see cref="CarAxle.WheelWidth"/>. The rendered
	/// ribbon extends half its width to each side of the contact centerline, so 1 here means the
	/// mark's edges land exactly on the tire's edges; drop below 1 if the ribbon renders wider than
	/// the visual tire on your model.
	/// </summary>
	[Property, Range( 0.25f, 1.5f )] public float WidthScale { get; set; } = 0.5f;

	/// <summary>Fallback streak color for any surface not listed in <see cref="SurfaceColors"/> - pure black with alpha darkens whatever ground is underneath without glowing at night.</summary>
	[Property] public Color DefaultMarkColor { get; set; } = new( 0f, 0f, 0f, 0.4f );

	/// <summary>
	/// Per-terrain mark color, matched by the ground surface's resource name - same matching
	/// convention as <see cref="Car.SurfaceGripOverrides"/>. A wheel sliding across a boundary
	/// between two listed surfaces starts a fresh strip right at the boundary rather than the old
	/// strip continuing in a now-wrong color - see <see cref="UpdateWheel"/>.
	/// </summary>
	[Property] public List<SurfaceMarkColor> SurfaceColors { get; set; } = new()
	{
		new( "asphalt", new( 0f, 0f, 0f, 0.5f ) ),
		new( "concrete", new( 0f, 0f, 0f, 0.4f ) ),
		new( "dirt", new( 0f, 0f, 0f, 0.42f ) ),
		new( "grass", new( 0f, 0f, 0f, 0.36f ) ),
		new( "wood", new( 0f, 0f, 0f, 0.32f ) ),
		new( "metal", new( 0f, 0f, 0f, 0.28f ) ),
		new( "puddle", new( 0f, 0f, 0f, 0.18f ) ),
		new( "snow", new( 0.58f, 0.68f, 0.78f, 0.34f ) ),
		new( "ice", new( 0.78f, 0.88f, 0.96f, 0.22f ) ),
	};

	/// <summary>
	/// Lift off the surface along the contact normal. Must clear the ground by enough that the
	/// translucent ribbon isn't coplanar with the opaque floor - a coplanar translucent line gets
	/// depth-rejected and draws zero pixels (confirmed the hard way: at 0.5 the marks were created
	/// but invisible). ~2 units is comfortably clear without floating visibly.
	/// </summary>
	[Property] public float SurfaceOffset { get; set; } = 2f;

	sealed class PooledStrip
	{
		public GameObject Go;
		public LineRenderer Line;
		public float CreatedAt;
		public int Generation;
	}

	class WheelTrail
	{
		public PooledStrip Strip;
		public int Generation;
		public Vector3 LastPoint;
		public string SurfaceName;
	}

	readonly WheelTrail[] trails = { new(), new(), new(), new() };

	protected override void OnFixedUpdate()
	{
		if ( Car is null )
			return;

		UpdateWheel( trails[0], Car.FrontAxle, Car.FrontAxle.Left );
		UpdateWheel( trails[1], Car.FrontAxle, Car.FrontAxle.Right );
		UpdateWheel( trails[2], Car.RearAxle, Car.RearAxle.Left );
		UpdateWheel( trails[3], Car.RearAxle, Car.RearAxle.Right );
	}

	void UpdateWheel( WheelTrail trail, CarAxle axle, WheelState wheel )
	{
		if ( wheel.TireDetached || !wheel.IsGrounded || !wheel.IsSlipping )
		{
			// Skid over - the strip stays in the world until it expires or gets recycled.
			trail.Strip = null;
			return;
		}

		var point = wheel.HitPosition + wheel.HitNormal * SurfaceOffset;

		// A strip's color and width are fixed for its whole LineRenderer (not per-point), so
		// crossing onto a different surface mid-slide has to start a fresh strip rather than keep
		// extending one that was set up for the old terrain.
		var strip = trail.Strip;
		var validStrip = strip is not null
			&& strip.Generation == trail.Generation
			&& strip.Go.IsValid()
			&& strip.Go.Enabled
			&& strip.Line.IsValid();
		var surfaceChanged = validStrip && trail.SurfaceName != wheel.SurfaceName;

		if ( !validStrip || strip.Line.VectorPoints.Count >= MaxPointsPerStrip || surfaceChanged )
		{
			strip = CreateStrip( axle.WheelWidth * WidthScale, wheel.SurfaceName );
			trail.Strip = strip;
			trail.Generation = strip.Generation;
			trail.SurfaceName = wheel.SurfaceName;
			strip.Line.VectorPoints.Add( point );
			trail.LastPoint = point;
			return;
		}

		if ( point.Distance( trail.LastPoint ) < MinSegmentLength )
			return;

		strip.Line.VectorPoints.Add( point );
		trail.LastPoint = point;
	}

	Color GetMarkColor( string surfaceName )
	{
		foreach ( var entry in SurfaceColors )
		{
			if ( entry.SurfaceName == surfaceName )
				return entry.Color;
		}

		return DefaultMarkColor;
	}

	static Gradient GetGradient( Color markColor )
	{
		var rgb = markColor.WithAlpha( 1f );
		var alpha = Math.Clamp( markColor.a, 0f, 0.75f );
		int r = (int)MathF.Round( Math.Clamp( rgb.r, 0f, 1f ) * 255f );
		int g = (int)MathF.Round( Math.Clamp( rgb.g, 0f, 1f ) * 255f );
		int b = (int)MathF.Round( Math.Clamp( rgb.b, 0f, 1f ) * 255f );
		int aKey = (int)MathF.Round( alpha * 100f );
		int key = (r << 24) | (g << 16) | (b << 8) | aKey;
		if ( gradientCache.TryGetValue( key, out var cached ) )
			return cached;

		// Build the Gradient explicitly (colour and alpha live in separate tracks; assigning a plain Color
		// leaves the alpha track empty and renders the strip 100% opaque). Honor the surface's RGB tint
		// (pure black darkens asphalt/dirt without night glow; light snow/ice tints stay visible on bright
		// ground) and fade both ends to 0 so short slips don't leave harsh rectangular cutoffs.
		float a = aKey * 0.01f;
		var grad = new Gradient( new Gradient.ColorFrame( 0f, new Color( r / 255f, g / 255f, b / 255f, 1f ) ) );
		grad.AddAlpha( new Gradient.AlphaFrame( 0f, 0f ) );
		grad.AddAlpha( new Gradient.AlphaFrame( 0.06f, a ) );
		grad.AddAlpha( new Gradient.AlphaFrame( 0.94f, a ) );
		grad.AddAlpha( new Gradient.AlphaFrame( 1f, 0f ) );
		gradientCache[key] = grad;
		return grad;
	}

	void ExpireOldStrips()
	{
		var now = Time.Now;
		while ( liveStrips.Count > 0 )
		{
			var head = liveStrips.Peek();
			if ( !head.Go.IsValid() || !head.Line.IsValid() )
			{
				liveStrips.Dequeue();
				continue;
			}
			if ( head.Go.Scene != Scene )
			{
				liveStrips.Dequeue();
				head.Go.Destroy();
				continue;
			}
			if ( now - head.CreatedAt < MarkLifetimeSeconds )
				break;

			liveStrips.Dequeue();
			ReturnStrip( head );
		}
	}

	PooledStrip RentStripFromFreePool()
	{
		while ( freeStrips.Count > 0 )
		{
			var pooled = freeStrips.Pop();
			if ( !pooled.Go.IsValid() || !pooled.Line.IsValid() )
				continue;
			if ( pooled.Go.Scene != Scene )
			{
				pooled.Go.Destroy();
				continue;
			}
			return pooled;
		}
		return null;
	}

	void ReturnStrip( PooledStrip strip )
	{
		if ( !strip.Go.IsValid() )
			return;
		if ( strip.Go.Scene != Scene )
		{
			strip.Go.Destroy();
			return;
		}
		strip.Generation++;
		strip.Line?.VectorPoints?.Clear();
		strip.Go.Enabled = false;
		freeStrips.Push( strip );
	}

	PooledStrip CreateStrip( float width, string surfaceName )
	{
		ExpireOldStrips();

		var budget = Math.Max( 8, MaxLiveMarksGlobal );
		var strip = RentStripFromFreePool();
		while ( strip is null && liveStrips.Count >= budget )
		{
			var oldest = liveStrips.Dequeue();
			if ( !oldest.Go.IsValid() || !oldest.Line.IsValid() )
				continue;
			if ( oldest.Go.Scene != Scene )
			{
				oldest.Go.Destroy();
				continue;
			}
			oldest.Generation++;
			strip = oldest;
		}

		if ( strip is null )
		{
			// One world-anchored GameObject per strip - the LineRenderer re-transforms its VectorPoints
			// by the holder's WorldTransform, so this MUST be a true identity transform (not just zero
			// position) or the world-space points we feed it get double-transformed off-screen. With
			// AutoCalculateNormals off the ribbon's facing falls back to the holder's Up, so an upright
			// identity holder makes it lie flat on the ground. (Heavily banked surfaces break the
			// flat-ribbon assumption; accepted limit of this pass.)
			var go = Scene.CreateObject( false );
			go.Name = "skidmark";
			go.Flags |= GameObjectFlags.NotSaved;
			go.WorldPosition = Vector3.Zero;
			go.WorldRotation = Rotation.Identity;
			go.WorldScale = 1f;

			var line = go.Components.Create<LineRenderer>();
			line.UseVectorPoints = true;
			line.VectorPoints = new List<Vector3>( MaxPointsPerStrip );
			line.Face = SceneLineObject.FaceMode.Normal;
			line.AutoCalculateNormals = false;
			line.Opaque = false;
			line.CastShadows = false;
			// Unlit pure-black darkening (see above): LineRenderer's FaceMode.Normal negates vertex normals in
			// line_cs.shader and defaults to Metalness=1 in line.shader, so lit flat strips break on the ground.
			line.Lighting = false;

			strip = new PooledStrip { Go = go, Line = line };
		}
		else
		{
			strip.Line.VectorPoints.Clear();
			strip.Go.WorldPosition = Vector3.Zero;
			strip.Go.WorldRotation = Rotation.Identity;
			strip.Go.WorldScale = 1f;
		}

		var markColor = GetMarkColor( surfaceName );
		strip.Line.Width = width;
		strip.Line.Color = GetGradient( markColor );
		strip.Generation++;
		strip.CreatedAt = Time.Now;
		strip.Go.Enabled = true;

		liveStrips.Enqueue( strip );
		while ( liveStrips.Count > budget )
		{
			var excess = liveStrips.Dequeue();
			ReturnStrip( excess );
		}

		return strip;
	}

	// ---------------------------------------------------------------- global budget
	//
	// Lifetime alone does NOT bound this. Every car lays its own strips, so the live population is
	// (cars x rate x lifetime): measured during a 5-car race the LineRenderer count climbed past 280 in
	// the first two and a half minutes and was still going, heading for ~360 - which is what dragged the
	// GPU from 50% to 100% over the opening laps and then cost frames. A hard ceiling caps the cost no
	// matter how many cars are on track or how long the race runs; the oldest strip goes first, so what
	// disappears is always the least relevant.

	/// <summary>Ceiling on live skid strips across ALL cars. Oldest are recycled first once it's reached.</summary>
	[Property] public int MaxLiveMarksGlobal { get; set; } = 140;

	static readonly Queue<PooledStrip> liveStrips = new();
	static readonly Stack<PooledStrip> freeStrips = new();
	static readonly Dictionary<int, Gradient> gradientCache = new();

	/// <summary>Removes every skid strip laid so far, on every car. The cars start new strips on their own afterwards.</summary>
	public static void ClearAll()
	{
		while ( liveStrips.Count > 0 )
		{
			var strip = liveStrips.Dequeue();
			if ( strip.Go.IsValid() )
				strip.Go.Destroy();
		}
		while ( freeStrips.Count > 0 )
		{
			var strip = freeStrips.Pop();
			if ( strip.Go.IsValid() )
				strip.Go.Destroy();
		}
	}
}
