using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Drives ONE camera between several view anchors, instead of keeping a separate camera per view.
///
/// The rig used to be three full camera objects - chase, hood, bumper - each carrying its own copy of
/// the post-process stack (AO, SSR, bloom, contact shadows, motion blur, light trails and flares). That
/// cost nothing while a view was disabled, because those components release their buffers in OnDisabled,
/// but it did mean three sets of settings to keep in step (they had already drifted apart on ZFar), and
/// every switch tore down and rebuilt two full-screen HDR accumulation targets for the light trails.
///
/// Here the anchors are plain empty GameObjects marking where each view sits on the car, and a single
/// camera - with a single stack - is moved onto whichever anchor is selected. The chase view is the
/// exception: it is positioned by <see cref="CarCamera"/> in world space, so for that one the rig just
/// hands control back to that component instead of pinning the camera to an anchor.
///
/// NOTE ON COST: this removes duplication, not per-view expense. A low, wide-angle bumper view renders
/// more than the chase view does and will still do so from a shared camera - the cost belongs to the
/// view, not to the object it is rendered from.
/// </summary>
[Title( "Car Camera Rig" )]
[Category( "Physics" )]
[Icon( "videocam" )]
public sealed class CarCameraRig : Component
{
	/// <summary>One selectable view: where the camera sits and how it is framed.</summary>
	public sealed class View
	{
		/// <summary>Empty object marking the view's place on the car. Ignored when <see cref="UseChaseLogic"/> is set.</summary>
		public GameObject Anchor { get; set; }

		/// <summary>Hand positioning to <see cref="CarCamera"/> instead of pinning to the anchor - the follow/chase view.</summary>
		public bool UseChaseLogic { get; set; }

		/// <summary>VERTICAL field of view for this view, degrees (project convention - the horizontal
		/// follows the display). 50.5 vertical = the old 80 horizontal at 16:9.</summary>
		public float FieldOfView { get; set; } = 50.5f;
	}

	/// <summary>Only reacts to the switch key while this car is actually being driven.</summary>
	[Property] public Car Car { get; set; }

	/// <summary>The single camera every view renders through.</summary>
	[Property] public CameraComponent Camera { get; set; }

	/// <summary>The chase-follow component, enabled only for the view that asks for it.</summary>
	[Property] public CarCamera Chase { get; set; }

	/// <summary>The views to cycle through, in order. Index 0 is the default.</summary>
	[Property] public List<View> Views { get; set; } = new();

	/// <summary>Action that cycles to the next view. The engine's own "View" action is C on keyboard.</summary>
	[Property] public string SwitchAction { get; set; } = "View";

	int activeIndex;
	bool rigEnabled = true;

	/// <summary>Index of the view currently selected.</summary>
	public int ActiveIndex => activeIndex;

	protected override void OnAwake()
	{
		ResolveReferences();
	}

	void ResolveReferences()
	{
		Car ??= GetComponent<Car>();
		Camera ??= Components.GetInChildren<CameraComponent>();
		Chase ??= Components.GetInChildren<CarCamera>();

		if ( Views.Count == 0 )
		{
			Views.Add( new View { UseChaseLogic = true, FieldOfView = 50.5f } );
			var hood = GameObject.Children.FirstOrDefault( c => c.Name.Equals( "HoodCamera", System.StringComparison.OrdinalIgnoreCase ) );
			if ( hood.IsValid() )
				Views.Add( new View { Anchor = hood, UseChaseLogic = false, FieldOfView = 55.0f } );
			var bumper = GameObject.Children.FirstOrDefault( c => c.Name.Equals( "BumperCamera", System.StringComparison.OrdinalIgnoreCase ) );
			if ( bumper.IsValid() )
				Views.Add( new View { Anchor = bumper, UseChaseLogic = false, FieldOfView = 60.0f } );
		}
		else
		{
			for ( int i = 0; i < Views.Count; i++ )
			{
				var v = Views[i];
				if ( !v.UseChaseLogic && !v.Anchor.IsValid() )
				{
					var hood = GameObject.Children.FirstOrDefault( c => c.Name.Equals( "HoodCamera", System.StringComparison.OrdinalIgnoreCase ) );
					var bumper = GameObject.Children.FirstOrDefault( c => c.Name.Equals( "BumperCamera", System.StringComparison.OrdinalIgnoreCase ) );
					if ( i == 1 && hood.IsValid() ) v.Anchor = hood;
					else if ( i == 2 && bumper.IsValid() ) v.Anchor = bumper;
				}
			}
		}
	}

	public void SelectView( int index )
	{
		if ( Views.Count == 0 )
			return;

		activeIndex = index.UnsignedMod( Views.Count );
		Apply();
	}

	protected override void OnStart()
	{
		ResolveReferences();
		Apply();
	}

	protected override void OnUpdate()
	{
		if ( !rigEnabled || Views.Count < 2 )
			return;

		// An AI car must never react to the player's view key: with a field of racers, one press would
		// otherwise cycle every car's rig and a bot's camera could win the main-camera arbitration.
		if ( Car.IsValid() && ( !Car.IsPlayerControlled || Car.IsAiControlled || Car.UsesSeats ) )
			return;

		if ( Input.Pressed( SwitchAction ) )
		{
			activeIndex = ( activeIndex + 1 ) % Views.Count;
			Apply();
		}
	}

	/// <summary>Turns the rig on/off without forgetting the selected view (used when entering/leaving the car).</summary>
	public void SetRigEnabled( bool enabled )
	{
		rigEnabled = enabled;
		Apply();
	}

	protected override void OnPreRender()
	{
		// A pinned view must track the car every frame, and it has to happen AFTER the physics step has
		// moved the body - doing it in OnUpdate leaves the view a frame behind and the whole car jitters.
		if ( !rigEnabled || !Camera.IsValid() )
			return;

		var view = CurrentView();
		if ( view is null || view.UseChaseLogic || !view.Anchor.IsValid() )
			return;

		Camera.WorldPosition = view.Anchor.WorldPosition;
		Camera.WorldRotation = view.Anchor.WorldRotation;
	}

	View CurrentView() => Views.Count == 0 ? null : Views[activeIndex.UnsignedMod( Views.Count )];

	void Apply()
	{
		if ( !Camera.IsValid() )
			ResolveReferences();

		if ( !Camera.IsValid() )
			return;

		if ( Car.IsValid() && ( !Car.IsPlayerControlled || Car.IsAiControlled || Car.UsesSeats ) )
		{
			Camera.Enabled = false;
			if ( Chase.IsValid() )
				Chase.Enabled = false;
			return;
		}

		Camera.Enabled = rigEnabled;

		var view = CurrentView();
		if ( view is null )
			return;

		// Same rule as the chase camera: the per-view FOV is a VERTICAL angle and CameraFov pins the
		// axis, so bumper and bonnet views keep their vertical framing on every display shape.
		CameraFov.Apply( Camera, view.FieldOfView );

		// The chase component owns the camera transform for its own view and must stand down for the
		// pinned ones, or it would keep dragging the camera back behind the car.
		if ( Chase.IsValid() )
			Chase.Enabled = rigEnabled && view.UseChaseLogic;

		if ( !view.UseChaseLogic && view.Anchor.IsValid() )
		{
			Camera.WorldPosition = view.Anchor.WorldPosition;
			Camera.WorldRotation = view.Anchor.WorldRotation;
		}
	}
}
