using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Keeps shadow casting to a fixed number of lights - the ones nearest the camera - instead of letting
/// every lamp that happens to be on screen render its own shadow map.
///
/// Why this exists: the track carries ~180 lights and 68-74 of them touch the frustum at any moment
/// (measured by projecting every light's volume onto a screen tile grid). A shadow-casting light costs a
/// whole extra render pass, so switching shadows on for the floodlights as a group is not a setting, it is
/// dozens of passes per frame. The payoff, though, is almost entirely local: the shadow you actually read
/// while driving is the car's own, under the lamp you are passing. A lamp two hundred metres up the road
/// contributes a shadow no one can see. Budgeting for the nearest few keeps that payoff at a cost that
/// does not scale with how many lamps are in view.
///
/// Candidates are the lights that had <c>Shadows</c> enabled when this component started - that is the
/// authored "this light wants shadows" intent. Everything else is left alone entirely.
/// </summary>
[Title( "Shadow Budget" )]
[Category( "Rendering" )]
[Icon( "wb_shade" )]
public sealed class ShadowBudget : Component
{
	/// <summary>How many lights may cast shadows at once. This is the cost knob: it caps shadow render passes per frame regardless of how many lamps are on screen.</summary>
	[Property, Range( 0, 32 )] public int MaxShadowCasters { get; set; } = 8;

	/// <summary>Lights further than this from the camera never cast, even if the budget has room. Stops a lone lamp on an empty stretch from paying for a shadow map nobody sees.</summary>
	[Property] public float MaxDistance { get; set; } = 6000f;

	/// <summary>How often (seconds) the set is re-picked. Shadow maps are allocated per casting light, so re-sorting every frame would churn them for no visible benefit.</summary>
	[Property, Range( 0.05f, 1f )] public float UpdateInterval { get; set; } = 0.25f;

	/// <summary>
	/// Shadow map size, in texels, for the lights that are currently casting. 0 hands the choice back to
	/// the engine.
	///
	/// This is the real fix for blurry shadows here. The <c>Light</c> COMPONENT exposes no resolution -
	/// only Shadows/ShadowBias/ShadowHardness - which is why it looks like there is no dial. The dial is on
	/// the underlying <see cref="SceneLight"/>, reached through <c>Scene.SceneWorld.SceneObjects</c>
	/// (<c>Light.SceneObject</c> itself is internal, so the world is the way in).
	///
	/// Why it matters more here than in most scenes: a fixed-size map is stretched across the light's whole
	/// frustum, so texel size scales with <c>radius * tan(cone)</c>. The stadium masts span ~44000 units at
	/// radius 6500 / cone 73.6 against ~15800 for a track floodlight - 2.8x the linear extent, so ~8x the
	/// ground area per texel. Cost is bounded by <see cref="MaxShadowCasters"/>, not by the light count:
	/// at 2048 each map is about 17 MB, so six casters cost roughly 100 MB of VRAM and six high-res
	/// shadow passes per frame. DEFAULTS TO 0 - the engine's own choice - because 2048 was introduced after
	/// the frame rate had already been measured as good, and is therefore the first thing to suspect when it
	/// drops. Raise it deliberately and re-measure, do not leave it high on faith.
	/// </summary>
	[Property] public int ShadowResolution { get; set; } = 0;

	/// <summary>
	/// Cascade shadow map size, in texels, for the SUN. 0 leaves the engine's own choice alone.
	///
	/// Separate from <see cref="ShadowResolution"/> because it is a different renderer entirely: that one
	/// sizes the per-light maps this component budgets, while the sun's cascades are not lights in the
	/// scene at all and no amount of budgeting reaches them. On a night city with one directional light
	/// this is nonetheless the single biggest shadow allocation there is - each cascade at 4096 is a 64 MB
	/// D32 target, and the engine keeps a cached copy of each for static geometry on top of the live one.
	///
	/// Set through the console variable rather than an API because there is no component-side property for
	/// it; <c>r.shadows.csm.maxresolution</c> is the dial the renderer actually reads.
	/// </summary>
	[Property, Group( "Sun Cascades" )] public int CascadeResolution { get; set; } = 0;

	/// <summary>How many cascades the sun splits its range into. 0 leaves the engine's choice. Each one is
	/// a full-size depth target, so this multiplies <see cref="CascadeResolution"/>'s cost directly.</summary>
	[Property, Group( "Sun Cascades" ), Range( 0, 5 ), Step( 1 )] public int MaxCascades { get; set; } = 0;

	/// <summary>What the cascade settings actually are right now, read back from the renderer - so a value
	/// that failed to apply is visible instead of assumed.</summary>
	[Property, ReadOnly, Group( "Sun Cascades" )] public string CascadeState { get; private set; } = "-";

	/// <summary>Lights currently allowed to cast. Read-only readout so <see cref="MaxShadowCasters"/> can be tuned against what is actually happening rather than guessed.</summary>
	[Property, ReadOnly] public int ActiveCasters { get; private set; }

	/// <summary>How many lights are in the pool at all - i.e. how many were authored with Shadows on. Worth watching: this is what would go live all at once if this component were disabled.</summary>
	[Property, ReadOnly] public int CandidateCount { get; private set; }

	// Captured once, at start: the lights whose Shadows flag was authored on. Held as a list rather than
	// re-scanned per update - the scan walks every light in the scene and this runs several times a second.
	readonly List<Light> candidates = new();
	readonly List<(float distSq, Light light)> ranked = new();
	float nextUpdate;

	protected override void OnStart()
	{
		candidates.Clear();

		foreach ( var l in Scene.GetAllComponents<SpotLight>() )
		{
			if ( l.IsValid() && l.Shadows )
				candidates.Add( l );
		}

		foreach ( var l in Scene.GetAllComponents<PointLight>() )
		{
			if ( l.IsValid() && l.Shadows )
				candidates.Add( l );
		}

		CandidateCount = candidates.Count;
		nextUpdate = 0f;

		ApplyCascades();
	}

	/// <summary>
	/// Push the cascade settings into the renderer and read back what stuck.
	///
	/// Read back rather than assumed: these are console variables, the renderer clamps them to its own
	/// range, and a value that quietly did not apply looks exactly like one that did. The readback is what
	/// turns this from a hopeful write into something you can check in the inspector.
	/// </summary>
	void ApplyCascades()
	{
		if ( CascadeResolution > 0 )
			ConsoleSystem.SetValue( "r.shadows.csm.maxresolution", CascadeResolution );

		if ( MaxCascades > 0 )
			ConsoleSystem.SetValue( "r.shadows.csm.maxcascades", MaxCascades );

		var res = ConsoleSystem.GetValue( "r.shadows.csm.maxresolution", "?" );
		var count = ConsoleSystem.GetValue( "r.shadows.csm.maxcascades", "?" );
		CascadeState = $"{res} texels x {count} cascade(s)";
	}

	protected override void OnDisabled()
	{
		// Hand the lights back the way they were authored, or disabling this component would silently
		// leave most of the track's shadows switched off.
		foreach ( var l in candidates )
		{
			if ( l.IsValid() )
				l.Shadows = true;
		}

		candidates.Clear();
		ActiveCasters = 0;
	}

	protected override void OnUpdate()
	{
		if ( Time.Now < nextUpdate )
			return;

		nextUpdate = Time.Now + MathX.Clamp( UpdateInterval, 0.05f, 1f );

		var camera = Scene.Camera;
		if ( !camera.IsValid() )
			return;

		var origin = camera.WorldPosition;
		var maxSq = MaxDistance * MaxDistance;

		ranked.Clear();
		foreach ( var l in candidates )
		{
			if ( !l.IsValid() )
				continue;

			var dSq = l.WorldPosition.DistanceSquared( origin );
			if ( dSq > maxSq )
			{
				// Out of range: off now, and it does not compete for a slot.
				if ( l.Shadows ) l.Shadows = false;
				continue;
			}

			ranked.Add( (dSq, l) );
		}

		ranked.Sort( ( a, b ) => a.distSq.CompareTo( b.distSq ) );

		var budget = MathX.Clamp( MaxShadowCasters, 0, 32 );
		ActiveCasters = 0;

		for ( var i = 0; i < ranked.Count; i++ )
		{
			var want = i < budget;

			// Only write when it actually changes - assigning Shadows re-provisions the light's shadow map.
			if ( ranked[i].light.Shadows != want )
				ranked[i].light.Shadows = want;

			if ( want )
				ActiveCasters++;
		}

		ApplyResolution();
	}

	/// <summary>
	/// Pushes <see cref="ShadowResolution"/> onto the lights that are actually casting. Walks the scene
	/// world rather than the components because the component's own SceneLight is internal - and walking
	/// it by <c>ShadowsEnabled</c> means no Light-to-SceneLight matching is needed: the set that has
	/// shadows on IS the set this component just chose.
	/// </summary>
	void ApplyResolution()
	{
		if ( ShadowResolution <= 0 )
			return;

		var world = Scene?.SceneWorld;
		if ( world is null )
			return;

		foreach ( var so in world.SceneObjects )
		{
			if ( so is not SceneLight sl || !sl.ShadowsEnabled )
				continue;

			if ( sl.ShadowTextureResolution != ShadowResolution )
				sl.ShadowTextureResolution = ShadowResolution;
		}
	}
}
