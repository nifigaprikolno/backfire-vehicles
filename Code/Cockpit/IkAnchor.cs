using System;
using Sandbox;

/// <summary>Which limb of a seated avatar an <see cref="IkAnchor"/> holds.</summary>
public enum IkLimb
{
	HandLeft,
	HandRight,
	FootLeft,
	FootRight,
}

/// <summary>When an anchor is used: always, or only while the right foot is on that pedal.</summary>
public enum IkAnchorUse
{
	Hold,
	Throttle,
	Brake,
}

/// <summary>
/// A transform anchor in a vehicle cabin where a seated avatar's hand or foot rests (steering wheel
/// grips, pedals, footrest, grab handles, or held items). External IK pose drivers subscribe to
/// <see cref="OnAnchorChanged"/> or read these anchors each frame.
/// </summary>
[Title( "IK Anchor" )]
[Category( "Vehicles" )]
[Icon( "back_hand" )]
public sealed class IkAnchor : Component
{
	/// <summary>Raised in editor gizmo previews when this anchor is selected or edited.</summary>
	public event Action OnAnchorChanged;

	[Property] public IkLimb Limb { get; set; } = IkLimb.HandRight;

	/// <summary>Whose limb: the driver's or the passenger's.</summary>
	[Property] public CarSeatRole Seat { get; set; } = CarSeatRole.Driver;

	[Property] public IkAnchorUse Use { get; set; } = IkAnchorUse.Hold;

	/// <summary>Turns with the steering wheel (around <see cref="CarCockpit.WheelPivot"/> / <see cref="CarCockpit.WheelAxis"/>).</summary>
	[Property] public bool FollowSteering { get; set; }

	/// <summary>Additional grip point along the steering wheel rim for hand-over-hand regripping.</summary>
	[Property] public bool Regrip { get; set; }

	/// <summary>When true, the limb continues along the arm/leg axis and the anchor's Up vector sets palm orientation.</summary>
	[Property] public bool AlignToLimb { get; set; }

	/// <summary>Extra rotation offset of the limb (pitch, yaw, roll).</summary>
	[Property] public Angles LimbRotation { get; set; }

	public bool IsHand => Limb is IkLimb.HandLeft or IkLimb.HandRight;
	public bool IsLeft => Limb is IkLimb.HandLeft or IkLimb.FootLeft;

	/// <summary>Name of the IK target in the citizen animgraph.</summary>
	public string IkName => Limb switch
	{
		IkLimb.HandLeft => "hand_left",
		IkLimb.HandRight => "hand_right",
		IkLimb.FootLeft => "foot_left",
		_ => "foot_right",
	};

	/// <summary>Notifies listeners that this anchor's transform or metadata changed.</summary>
	public void NotifyAnchorChanged() => OnAnchorChanged?.Invoke();

	protected override void DrawGizmos()
	{
		var color = IsLeft ? new Color( 0.3f, 0.75f, 1f ) : new Color( 1f, 0.55f, 0.25f );
		Gizmo.Draw.IgnoreDepth = true;
		Gizmo.Draw.Color = Gizmo.IsSelected ? Color.White : color;
		Gizmo.Draw.LineSphere( Vector3.Zero, IsHand ? 1.2f : 1.6f );

		// Forward (red) and up = palm / sole (blue)
		Gizmo.Draw.Color = Gizmo.Colors.Forward;
		Gizmo.Draw.Line( Vector3.Zero, Vector3.Forward * 3f );
		Gizmo.Draw.Color = Gizmo.Colors.Up;
		Gizmo.Draw.Line( Vector3.Zero, Vector3.Up * 3f );

		if ( Gizmo.IsSelected )
		{
			OnAnchorChanged?.Invoke();
			Gizmo.Draw.Color = Color.White;
			var label = Use == IkAnchorUse.Hold ? IkName : $"{IkName} ({Use})";
			Gizmo.Draw.Text( label, new Transform( Vector3.Up * 3.5f ), size: 14f );
		}
	}
}
