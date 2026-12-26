using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Keeps headlight shadow casting to the nearest <see cref="MaxShadowCars"/> CARS, not lights - a
/// merged pair (see <see cref="CarLights.MergeHeadlights"/>) still spends exactly one car's worth of
/// budget, so the knob stays meaningful regardless of how many individual lamps happen to be lit.
///
/// Deliberately separate from <see cref="ShadowBudget"/>, which governs the level's static lamps: that
/// component captures its candidate list ONCE at OnStart because the track lighting never changes, but
/// traffic is a pool that spawns in over the first several seconds and gets re-seated constantly - a
/// one-shot snapshot would silently miss every car that did not exist yet when this ran. Rescanning
/// <see cref="Scene.GetAllComponents{T}"/> every <see cref="UpdateInterval"/> instead is the correct
/// trade here: the traffic pool caps at a few dozen cars, so a full rescan a few times a second costs
/// nothing next to a single shadow-casting light's own render pass.
///
/// The shadow you actually read while driving through traffic is the nearest car's, under whatever lamp
/// is right next to you - a third car's headlight shadow forty metres away is noise, not signal, so two
/// is plenty even in a busy scene.
/// </summary>
[Title( "Car Headlight Shadow Budget" )]
[Category( "Rendering" )]
[Icon( "wb_shade" )]
public sealed class CarHeadlightShadowBudget : Component
{
	/// <summary>How many cars' headlights may cast shadows at once, ranked by distance to camera.</summary>
	[Property, Range( 0, 8 )] public int MaxShadowCars { get; set; } = 2;

	/// <summary>Cars further than this from the camera never cast, even if the budget has room - the
	/// same reasoning as ShadowBudget.MaxDistance: a lone distant headlamp is not worth a shadow map.</summary>
	[Property] public float MaxDistance { get; set; } = 5000f;

	/// <summary>How often (seconds) the ranking is re-picked and the candidate list rescanned.</summary>
	[Property, Range( 0.05f, 1f )] public float UpdateInterval { get; set; } = 0.25f;

	/// <summary>Cars currently allowed to cast, read back so the budget can be tuned against reality.</summary>
	[Property, ReadOnly] public int ActiveCasters { get; private set; }

	/// <summary>How many cars were in range and carrying at least one active headlamp this scan.</summary>
	[Property, ReadOnly] public int CandidateCount { get; private set; }

	readonly List<(float distSq, CarLights car)> ranked = new();
	float nextUpdate;

	protected override void OnDisabled()
	{
		// Reveal the true, unbudgeted cost rather than silently leaving whatever the last ranking chose -
		// the same convention ShadowBudget itself follows on disable.
		foreach ( var cl in Scene.GetAllComponents<CarLights>() )
		{
			if ( !cl.IsValid() )
				continue;
			foreach ( var hl in cl.ActiveHeadlights )
				if ( hl.IsValid() && !hl.Shadows )
					hl.Shadows = true;
		}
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
		foreach ( var cl in Scene.GetAllComponents<CarLights>() )
		{
			if ( !cl.IsValid() )
				continue;

			var hasActive = false;
			foreach ( var _ in cl.ActiveHeadlights ) { hasActive = true; break; }
			if ( !hasActive )
				continue;

			var dSq = cl.WorldPosition.DistanceSquared( origin );
			if ( dSq > maxSq )
			{
				foreach ( var hl in cl.ActiveHeadlights )
					if ( hl.Shadows ) hl.Shadows = false;
				continue;
			}

			ranked.Add( (dSq, cl) );
		}

		CandidateCount = ranked.Count;
		ranked.Sort( ( a, b ) => a.distSq.CompareTo( b.distSq ) );

		var budget = MathX.Clamp( MaxShadowCars, 0, 8 );
		ActiveCasters = 0;

		for ( var i = 0; i < ranked.Count; i++ )
		{
			var want = i < budget;
			foreach ( var hl in ranked[i].car.ActiveHeadlights )
			{
				if ( hl.Shadows != want )
					hl.Shadows = want;
			}
			if ( want )
				ActiveCasters++;
		}
	}
}
