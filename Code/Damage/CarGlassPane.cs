using Sandbox;

/// <summary>
/// One window pane of a vehicle for shader glass cracks and shattering: the object sits at the centre
/// of the glass with its forward axis pointing outward; <see cref="Size"/> is the pane's width (along
/// local left) and height (along local up). <see cref="CarDamage"/> projects cracks, stone chips, and
/// shatter cutouts onto it.
/// </summary>
[Title( "Car Glass Pane" )]
[Category( "Vehicles" )]
[Icon( "window" )]
public sealed class CarGlassPane : Component
{
	[Property] public Vector2 Size { get; set; } = new( 40f, 20f );

	/// <summary>Marks this pane as the windscreen (receives stone chips, wiper projection, and frontal-frame cracks).</summary>
	[Property] public bool Windscreen { get; set; }

	/// <summary>Closest point on the glass to <paramref name="world"/>, kept <paramref name="inset"/> units inside the edges.</summary>
	public Vector3 Clamp( Vector3 world, float inset = 0f )
	{
		var local = WorldTransform.PointToLocal( world );
		var hy = System.MathF.Max( 0f, Size.x * 0.5f - inset );
		var hz = System.MathF.Max( 0f, Size.y * 0.5f - inset );
		local = new Vector3( 0f, System.Math.Clamp( local.y, -hy, hy ), System.Math.Clamp( local.z, -hz, hz ) );
		return WorldTransform.PointToWorld( local );
	}

	protected override void DrawGizmos()
	{
		var hy = Size.x * 0.5f;
		var hz = Size.y * 0.5f;
		Gizmo.Draw.Color = Gizmo.IsSelected ? Color.White : new Color( 0.5f, 0.85f, 1f, 0.6f );
		var a = new Vector3( 0f, -hy, -hz );
		var b = new Vector3( 0f, hy, -hz );
		var c = new Vector3( 0f, hy, hz );
		var d = new Vector3( 0f, -hy, hz );
		Gizmo.Draw.Line( a, b );
		Gizmo.Draw.Line( b, c );
		Gizmo.Draw.Line( c, d );
		Gizmo.Draw.Line( d, a );
		Gizmo.Draw.Color = Gizmo.Colors.Forward;
		Gizmo.Draw.Line( Vector3.Zero, Vector3.Forward * 4f );
	}
}
