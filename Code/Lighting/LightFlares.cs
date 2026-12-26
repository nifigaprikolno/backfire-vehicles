using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Screen-space glints ("блики") for the scene's light sources, and the data source that lets
/// <see cref="LightTrails"/> streak ONLY those lights instead of every bright pixel.
///
/// Why a separate list instead of a brightness threshold: after tonemapping the cores of the track
/// floodlights are already pure white (255), and so is anything else that clips - sun glare, bright
/// paint, headlight pools on the tarmac. No luminance threshold can separate "is a lamp" from "is
/// bright", which is why the old bright-pass smeared nothing useful. Here the lamps are identified in
/// C# from the actual <see cref="Light"/> components, projected to screen coordinates, and handed to
/// the shader as an explicit list - so the trails are lamps by construction.
///
/// Everything is computed CPU-side (position, radius, intensity, occlusion) and uploaded into a tiny
/// dynamic texture. The shader only draws blobs at the given UVs, so no view/projection matrix is
/// needed in the fullscreen pass - that matrix is NOT bound in the postprocess stage in 26.07.x.
///
/// Put on a camera alongside <see cref="LightTrails"/>.
/// </summary>
[Title( "Light Flares" )]
[Category( "Post Processing" )]
[Icon( "flare" )]
public sealed class LightFlares : Component, Component.ExecuteInEditor
{
	[RequireComponent] public CameraComponent Camera { get; set; }

	/// <summary>Maximum lights considered per frame. The nearest ones win; the shader loops over this many, so it is also the per-pixel cost knob.</summary>
	[Property, Group( "Selection" ), Range( 1, 64 )] public int MaxFlares { get; set; } = 24;

	/// <summary>Lights further than this (units) never produce a glint.</summary>
	[Property, Group( "Selection" )] public float MaxDistance { get; set; } = 20000f;

	/// <summary>
	/// Legacy CPU occlusion: trace from the camera to each light and drop the ones behind geometry.
	///
	/// OFF, because it was wrong AND expensive. A ray can only hit PHYSICS geometry, and the map's trees
	/// are a bare ModelRenderer with no collider at all (URLroad/URLwall/URLall carry a ModelCollider,
	/// URLtree does not) - so foliage occluded nothing and lamps shone straight through canopies. The
	/// shader now tests each flare against scene DEPTH instead, which every alpha-tested leaf writes,
	/// and does it per pixel rather than all-or-nothing. That also removes up to MaxFlares raycasts per
	/// frame per camera. Kept as a property only so the old behaviour can be compared against.
	/// </summary>
	[Property, Group( "Selection" )] public bool OccludeWithTrace { get; set; } = false;

	/// <summary>
	/// How much nearer than a lamp the scene must be before it counts as hiding it. Doubles as the stop
	/// distance for the legacy ray. Without it a fixture's own housing, which sits a few tens of units in
	/// front of the emitter, would occlude the glow it is supposed to be emitting.
	/// </summary>
	[Property, Group( "Selection" )] public float OcclusionMargin { get; set; } = 80f;

	/// <summary>
	/// How far behind a lamp the scene must be for its glint to count at full strength; below that it fades
	/// out proportionally. 0 disables the fade entirely and restores the previous all-or-nothing behaviour.
	///
	/// This is the dial for how hard lamps print onto nearby surfaces - specifically a car's own tail and
	/// reverse lamps, which sit at the depth of the bodywork around them and so were drawing a round blob
	/// onto the paint of any car in front. <see cref="OcclusionMargin"/> cannot express that: it asks what
	/// is in FRONT of the lamp, and for a tail lamp nothing is. Open space BEHIND the lamp is what actually
	/// distinguishes a fixture glinting against the sky from one sitting on a panel.
	///
	/// Deliberately a fade rather than a filter on car lights: the glint belongs there, it was only landing
	/// at the strength of a floodlight. At 300 a tail lamp keeps roughly a tenth of its glint and the track
	/// fixtures, which have hundreds of units of air behind them, are untouched.
	/// </summary>
	[Property, Group( "Selection" )] public float SurfaceFade { get; set; } = 300f;

	/// <summary>
	/// Physical radius (units) of the glint for a light whose own <c>Radius</c> equals
	/// <see cref="ReferenceLightRadius"/>. On-screen size follows from this and the distance, so glints
	/// shrink with range like real light sources.
	///
	/// Measured from the track's fixture geometry: the glowing lens of a regular floodlight is ~166 units
	/// across (radius 83) and the whole housing ~483 (radius ~240), so 240 makes the glint cover the
	/// fixture rather than just its lens.
	/// </summary>
	[Property, Group( "Look" )] public float WorldRadius { get; set; } = 240f;

	/// <summary>
	/// The light <c>Radius</c> that <see cref="WorldRadius"/> is quoted for; a light with twice this range
	/// gets twice the glint. The track floodlights sit at ~900, car tail lights at 80, so this keeps a
	/// tail light's glint small without needing per-light tagging. Headlights carry a huge range (4000)
	/// for their throw rather than their lens size, which is what <see cref="MaxWorldRadius"/> catches.
	/// </summary>
	[Property, Group( "Look" )] public float ReferenceLightRadius { get; set; } = 900f;

	/// <summary>Smallest glint radius (units), so tiny indicator lamps still register.</summary>
	[Property, Group( "Look" )] public float MinWorldRadius { get; set; } = 15f;

	/// <summary>Largest glint radius (units). Caps lights whose range far exceeds their physical lens - headlights above all.</summary>
	[Property, Group( "Look" )] public float MaxWorldRadius { get; set; } = 320f;

	/// <summary>Overall brightness written into the trail buffer. Multiplies with <see cref="LightTrails.Strength"/>, so the two together set how hot the glints read - keep the product well under 1 or the blobs clip flat.</summary>
	[Property, Group( "Look" ), Range( 0f, 4f )] public float Brightness { get; set; } = 0.16f;

	/// <summary>Smallest on-screen radius (as a fraction of screen width) a glint is allowed to shrink to, so distant lamps stay visible as sparks instead of vanishing into a sub-pixel.</summary>
	[Property, Group( "Look" ), Range( 0f, 0.05f )] public float MinScreenRadius { get; set; } = 0.004f;

	/// <summary>Largest on-screen radius (fraction of screen width), so driving up to a lamp doesn't fill the screen.</summary>
	[Property, Group( "Look" ), Range( 0.01f, 0.5f )] public float MaxScreenRadius { get; set; } = 0.05f;

	/// <summary>How strongly the glint fades with distance. 0 = no fade.</summary>
	[Property, Group( "Look" ), Range( 0f, 2f )] public float DistanceFade { get; set; } = 0.8f;

	/// <summary>The per-frame flare list: texel (k,0) = (u, v, radiusUv, intensity), texel (k,1) = (r, g, b, 0).</summary>
	public Texture Data { get; private set; }

	/// <summary>How many entries of <see cref="Data"/> are valid this frame.</summary>
	public int Count { get; private set; }

	// Scanning every Light in the scene each frame is wasteful - the track has a lot of them - so the
	// candidate list is refreshed on a timer and only the projection runs per frame.
	readonly List<Light> candidates = new();
	float nextScan;

	readonly List<(float dist, Vector4 place, Vector4 colour)> visible = new();
	Vector4[] upload;
	int uploadCapacity = -1;

	/// <summary>
	/// Per-lamp flare multipliers, for lamps that need to read far brighter than their neighbours
	/// WITHOUT lighting the world any harder.
	///
	/// Flare intensity here is <c>Brightness * fade</c> and takes nothing from the light itself - only
	/// its hue, normalised (see the note further down about why). That makes a lamp's glint impossible
	/// to single out by any authored property, which is a problem for anything that wants one specific
	/// car to blaze: raising its LightColor floodlights the road behind it and leaves the glint exactly
	/// as dim as before. This is the missing knob. It also drives the streak, because LightTrails reads
	/// this component's Data buffer when FlaresOnly is on.
	///
	/// Static because it is keyed by Light across whatever cameras exist, and lazily built because a
	/// hotload hands static reference fields null rather than their initialiser.
	/// </summary>
	static Dictionary<Light, float> boosts;

	/// <summary>Make this lamp's flare (and its streak) <paramref name="gain"/> times its normal strength.
	/// A gain of 1 or less removes the entry - there is no point paying for a lookup that does nothing.</summary>
	public static void SetBoost( Light light, float gain )
	{
		if ( !light.IsValid() )
			return;

		if ( gain <= 1.001f )
		{
			ClearBoost( light );
			return;
		}

		boosts ??= new Dictionary<Light, float>();
		boosts[light] = gain;
	}

	public static void ClearBoost( Light light )
	{
		if ( boosts is not null && light.IsValid() )
			boosts.Remove( light );
	}

	static float BoostFor( Light light )
		=> boosts is not null && boosts.TryGetValue( light, out var g ) ? g : 1f;

	protected override void OnEnabled()
	{
		nextScan = 0f;
		EnsureBuffers();
	}

	protected override void OnDisabled()
	{
		Data?.Dispose();
		Data = null;
		uploadCapacity = -1;
		Count = 0;
		candidates.Clear();
	}

	void EnsureBuffers()
	{
		var n = Math.Clamp( MaxFlares, 1, 64 );
		if ( uploadCapacity == n && Data.IsValid() )
			return;

		Data?.Dispose();
		// Two rows: row 0 carries placement, row 1 carries colour. Point-sampled with Load() in the
		// shader, so no filtering or mips are involved.
		Data = Texture.Create( n, 2 )
			.WithFormat( ImageFormat.RGBA32323232F )
			.WithDynamicUsage()
			.Finish();

		upload = new Vector4[n * 2];
		uploadCapacity = n;
	}

	protected override void OnUpdate()
	{
		EnsureBuffers();

		Count = 0;
		if ( !Camera.IsValid() || !Data.IsValid() )
			return;

		if ( Time.Now >= nextScan )
		{
			nextScan = Time.Now + 0.5f;
			candidates.Clear();
			// Only lights that actually emit a visible point: directional lights have no position to
			// glint at, so they are skipped by taking Point/Spot explicitly.
			foreach ( var l in Scene.GetAllComponents<PointLight>() )
				if ( l.IsValid() ) candidates.Add( l );
			foreach ( var l in Scene.GetAllComponents<SpotLight>() )
				if ( l.IsValid() ) candidates.Add( l );
		}

		var camPos = Camera.WorldPosition;
		var rot = Camera.WorldRotation;
		Vector3 fwd = rot.Forward, right = rot.Right, up = rot.Up;

		var size = Screen.Size;
		var aspect = size.y > 1f ? size.x / size.y : 16f / 9f;

		// The project's lenses are authored VERTICAL (CameraFov pins FovAxis); VerticalDegrees is
		// axis-aware, so a stray camera still left on Horizontal projects correctly too.
		var tanY = MathF.Tan( MathX.DegreeToRadian( CameraFov.VerticalDegrees( Camera ) ) * 0.5f );
		var tanX = tanY * MathF.Max( 0.01f, aspect );

		var maxDistSq = MaxDistance * MaxDistance;

		// Reused across frames - allocating this list every frame, on every camera, was a steady drip
		// into the managed heap for no reason.
		visible.Clear();

		foreach ( var light in candidates )
		{
			if ( !light.IsValid() || !light.Active )
				continue;

			var p = light.WorldPosition - camPos;

			var z = Vector3.Dot( p, fwd );
			if ( z <= 1f )                       // behind the camera / on the near plane
				continue;

			var distSq = p.LengthSquared;
			if ( distSq > maxDistSq )
				continue;

			var u = 0.5f + 0.5f * ( Vector3.Dot( p, right ) / ( z * tanX ) );
			var v = 0.5f - 0.5f * ( Vector3.Dot( p, up ) / ( z * tanY ) );

			// A generous margin keeps a glint alive slightly off-screen so it slides in smoothly
			// instead of popping at the edge.
			if ( u < -0.25f || u > 1.25f || v < -0.25f || v > 1.25f )
				continue;

			var dist = MathF.Sqrt( distSq );

			if ( OccludeWithTrace )
			{
				var stop = MathF.Max( 1f, dist - OcclusionMargin );
				var tr = Scene.Trace.Ray( camPos, camPos + p.Normal * stop ).Run();
				if ( tr.Hit )
					continue;
			}

			// Physical glint size scales with the light's own range, so one setting covers both a
			// stadium floodlight and a tail light. See ReferenceLightRadius for the numbers behind it.
			var lightRange = light is PointLight pl ? pl.Radius : ( light is SpotLight sl ? sl.Radius : ReferenceLightRadius );
			var glintRadius = WorldRadius * ( lightRange / MathF.Max( 1f, ReferenceLightRadius ) );
			glintRadius = MathX.Clamp( glintRadius, MinWorldRadius, MaxWorldRadius );

			// Angular size -> UV. u spans 2*tanX of tangent, hence the 2x.
			var radiusUv = ( glintRadius / dist ) / ( 2f * tanX );
			radiusUv = MathX.Clamp( radiusUv, MinScreenRadius, MaxScreenRadius );

			// Inverse-square would make near lamps blinding and far ones invisible; a gentle power
			// keeps the whole row of floodlights readable at once.
			var fade = MathF.Pow( MathX.Clamp( 1f - dist / MaxDistance, 0f, 1f ), DistanceFade );
			var intensity = Brightness * fade * BoostFor( light );
			if ( intensity <= 0.001f )
				continue;

			// TAKE THE HUE, NOT THE INTENSITY. Light colours here are HDR and wildly different in
			// magnitude - the track floodlights sit at (6.5, 6.5, 6.0) while a tail light is
			// (0.34, 0.011, 0). Multiplying those straight into the glint made every lamp clip to pure
			// white (6.5 x gain lands far past 1, and its channels are near-neutral anyway) while the
			// red lights were too dim to see at all. Normalising to the brightest channel keeps the
			// colour and hands intensity entirely to Brightness, so a tail light finally reads red.
			var c = LightEnergy.Radiance( light );   // tint x temperature x intensity (26.10.27 light model)
			var peak = MathF.Max( c.r, MathF.Max( c.g, c.b ) );
			var hue = peak > 0.001f
				? new Vector4( c.r / peak, c.g / peak, c.b / peak, 0f )
				: new Vector4( 1f, 1f, 1f, 0f );

			// The w channel was spare, and the shader needs a depth to compare the scene against. Hand it
			// the VIEW-SPACE depth (z, the distance along the camera's forward axis) - not the 3D distance
			// in `dist` - because that is what Depth::GetLinear returns for the pixel it is tested against.
			hue.w = z;

			visible.Add( (dist, new Vector4( u, v, radiusUv, intensity ), hue) );
		}

		visible.Sort( ( a, b ) => a.dist.CompareTo( b.dist ) );

		var n = Math.Min( visible.Count, uploadCapacity );
		Array.Clear( upload, 0, upload.Length );
		for ( var i = 0; i < n; i++ )
		{
			upload[i] = visible[i].place;                    // row 0
			upload[uploadCapacity + i] = visible[i].colour;  // row 1
		}

		Data.Update<Vector4>( upload, 0, 0, uploadCapacity, 2 );
		Count = n;
	}
}
