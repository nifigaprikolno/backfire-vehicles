using Sandbox;

/// <summary>
/// A skidmark color for a named <c>.surface</c> asset (matched by its
/// <see cref="Sandbox.Resource.ResourceName"/>, e.g. "grass" for "surfaces/grass.surface"), same
/// matching convention as <see cref="SurfaceGripOverride"/>.
/// </summary>
public struct SurfaceMarkColor
{
	public string SurfaceName { get; set; }
	public Color Color { get; set; }

	public SurfaceMarkColor( string surfaceName, Color color )
	{
		SurfaceName = surfaceName;
		Color = color;
	}
}
