using Sandbox;

/// <summary>
/// Optional host contract for an articulated door leaf carrying its own glass pane
/// (e.g. a hinged passenger door controlled by a gameplay component). Consumed by
/// <see cref="CarDamage"/> and <see cref="CarBodyPart"/> when present on the car.
/// </summary>
public interface IDoorGlassHost : IValid
{
	/// <summary>Renderer for the door's glass pane.</summary>
	ModelRenderer DoorGlass { get; }

	/// <summary>Glass pane descriptor associated with this door.</summary>
	CarGlassPane DoorPane { get; }

	/// <summary>True once the door leaf has detached from the car.</summary>
	bool IsDoorLost { get; }

	/// <summary>Current outward opening angle of the door leaf, in degrees.</summary>
	float DoorOpenAngle { get; }

	/// <summary>Optional door leaf GameObject so <see cref="CarBodyPart"/> can sync glass visibility.</summary>
	GameObject DoorLeaf => null;
}
