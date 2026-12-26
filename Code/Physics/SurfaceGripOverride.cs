/// <summary>
/// A quick-tune terrain response for a named <c>.surface</c> asset (matched by its
/// <see cref="Sandbox.Resource.ResourceName"/>, e.g. "grass" for "surfaces/grass.surface"),
/// so terrain feel can be tuned without hand-editing/duplicating surface assets.
/// Matching is family-aware: a map surface that doesn't match directly is matched by name
/// substring, then up its <see cref="Sandbox.Surface.BaseSurface"/> inheritance chain - so a
/// blend layer's custom "grass.long" or a map-specific surface derived from dirt still gets
/// its family's feel.
/// </summary>
public struct SurfaceGripOverride
{
	public string SurfaceName { get; set; }
	public float GripMultiplier { get; set; }

	/// <summary>Rolling-resistance multiplier while driving this surface - soft ground
	/// (grass/dirt/sand) drags the car down even in a straight line. 1 = no extra drag.
	/// Above 1 also switches on the suspension's bump noise, so a value here is what makes a
	/// surface feel physically uneven rather than merely slippery.</summary>
	public float RollingDrag { get; set; }

	/// <summary>
	/// How far grip wanders either side of <see cref="GripMultiplier"/> across the map, 0 for a
	/// uniform surface. The patch field is deterministic value noise in world space, so the same
	/// spot always grips the same amount and every machine agrees - it is part of the track, not a
	/// random number the car rolls.
	///
	/// This used to exist for exactly one surface, spelled as a name comparison in the middle of
	/// the tyre model ("asphalt_worn" got a bespoke function, nothing else could have one). As data
	/// it costs nothing extra and any surface can be patchy: worn asphalt, polished stone paving
	/// that is smooth but never flat, a boardwalk with wet planks in it.
	/// </summary>
	public float GripVariance { get; set; }

	/// <summary>
	/// Size of one grip patch in units, 0 for the default ~4 m. Small cells read as nervousness
	/// under the tyre, large ones as long good and bad stretches of road.
	/// </summary>
	public float VarianceCell { get; set; }

	public SurfaceGripOverride( string surfaceName, float gripMultiplier, float rollingDrag = 1f,
		float gripVariance = 0f, float varianceCell = 0f )
	{
		SurfaceName = surfaceName;
		GripMultiplier = gripMultiplier;
		RollingDrag = rollingDrag;
		GripVariance = gripVariance;
		VarianceCell = varianceCell;
	}
}
