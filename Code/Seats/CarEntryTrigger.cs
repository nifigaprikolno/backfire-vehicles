using Sandbox;

/// <summary>
/// Walk-up-and-press-to-drive: put this on a trigger volume (a <see cref="Collider"/> with
/// <c>IsTrigger</c> on, sized to roughly the driver's door) near a <see cref="Car"/>. A nearby
/// <see cref="PlayerController"/> pressing <see cref="InteractAction"/> hands driving control to
/// the car and hides/freezes the player; pressing it again while driving reverses that.
///
/// This is a small, fully custom implementation rather than a wrapper around the engine's own
/// <c>BaseChair</c>/<c>IPressable</c> seat system - that system exists and could replace this, but
/// its actual seating/entry behavior isn't documented and has no real usage example anywhere in
/// the engine install to verify against, so this sticks to primitives (<c>ITriggerListener</c>,
/// <c>GameObject.Enabled</c>, <c>CameraComponent</c> selection) that are individually confirmed.
/// </summary>
[Title( "Car Entry Trigger" )]
[Category( "Physics" )]
[Icon( "directions_car" )]
public class CarEntryTrigger : Component, Component.ITriggerListener
{
	/// <summary>The car this trigger hands control to.</summary>
	[Property] public Car Car { get; set; }

	/// <summary>
	/// The modern car camera rig - enabled while driving, disabled otherwise. Preferred over
	/// legacy switcher and single-camera components.
	/// </summary>
	[Property] public CarCameraRig CameraRig { get; set; }

	/// <summary>
	/// The legacy camera switcher - enabled while driving, disabled otherwise.
	/// </summary>
	[Property] public CarCameraSwitcher CameraSwitcher { get; set; }

	/// <summary>The car's chase camera - its GameObject is enabled while driving, disabled otherwise. Fallback for single-camera cars; ignored when <see cref="CameraSwitcher"/> is set.</summary>
	[Property] public CarCamera CarCamera { get; set; }

	/// <summary>
	/// The on-foot camera's GameObject - enabled while walking, disabled while driving, the exact
	/// inverse of <see cref="CarCamera"/>. The engine's Player Controller template does NOT bring a
	/// camera of its own (it only drives whichever camera is already the scene's main one), so
	/// without this wired - and no other enabled camera - there's nothing to render while on foot.
	/// Parenting the camera under the player GameObject also works without wiring this (disabling
	/// the player disables the camera with it), but wiring it is explicit about the intent.
	/// </summary>
	[Property] public GameObject PlayerCamera { get; set; }

	/// <summary>Action name for entering/exiting. Defaults to "use", matching the engine's own PlayerController.UseButton default.</summary>
	[Property] public string InteractAction { get; set; } = "use";

	/// <summary>No bailing out at speed: Exit() refuses while the car moves faster than this (units/s).</summary>
	[Property, Group( "Exit" )] public float MaxExitSpeed { get; set; } = 150f;

	[Property, Group( "Exit" )] public float ExitOffsetRight { get; set; } = 40f;
	[Property, Group( "Exit" )] public float ExitOffsetUp { get; set; } = 10f;

	/// <summary>True while a player is occupying and driving the car.</summary>
	public bool IsOccupied { get; private set; }

	GameObject nearbyPlayer;
	GameObject drivingPlayer;

	protected override void OnStart()
	{
		Car ??= GetComponentInParent<Car>();
		CameraRig ??= Car?.GetComponent<CarCameraRig>() ?? GetComponentInParent<CarCameraRig>();
		CameraSwitcher ??= Car?.GetComponent<CarCameraSwitcher>() ?? GetComponentInParent<CarCameraSwitcher>();
		CarCamera ??= Car?.Components.GetInChildren<CarCamera>() ?? GetComponentInParent<CarCamera>();

		if ( Car is not null )
			Car.IsPlayerControlled = false;

		SetCameraActive( false );
	}

	void Component.ITriggerListener.OnTriggerEnter( GameObject other )
	{
		if ( !IsOccupied && other.GetComponent<PlayerController>( true ) is not null )
			nearbyPlayer = other;
	}

	void Component.ITriggerListener.OnTriggerExit( GameObject other )
	{
		if ( other == nearbyPlayer )
			nearbyPlayer = null;
	}

	protected override void OnUpdate()
	{
		// Seated cars are entered through CarSeat (the engine chair system); this trigger's
		// hide-the-player entry would fight it for the same "use" press.
		if ( Car.IsValid() && Car.UsesSeats )
			return;

		if ( !Input.Pressed( InteractAction ) )
			return;

		if ( IsOccupied )
			Exit();
		else if ( nearbyPlayer is not null )
			Enter( nearbyPlayer );
	}

	/// <summary>Put a player into the car from game logic - same path the "use" press takes.</summary>
	public void Enter( GameObject player )
	{
		if ( Car is null || IsOccupied || player is null )
			return;

		drivingPlayer = player;
		nearbyPlayer = null;
		IsOccupied = true;

		// Disabling the whole player GameObject freezes its Rigidbody, stops its PlayerController
		// from reading input, and hides its model, all in one step.
		player.Enabled = false;

		Car.IsPlayerControlled = true;
		SetCameraActive( true );
		Backfire.RaiseDriverEntered( Car );
	}

	/// <summary>Step out - refused above <see cref="MaxExitSpeed"/> so nobody bails at 150 km/h by accident.</summary>
	public void Exit()
	{
		if ( !IsOccupied )
			return;

		if ( Car.IsValid() && Car.Speed > MaxExitSpeed )
			return;

		if ( Car is not null )
			Car.IsPlayerControlled = false;

		SetCameraActive( false );

		if ( drivingPlayer is not null )
		{
			drivingPlayer.WorldPosition = WorldPosition + WorldRotation.Right * ExitOffsetRight + WorldRotation.Up * ExitOffsetUp;
			drivingPlayer.Enabled = true;
		}

		drivingPlayer = null;
		IsOccupied = false;

		Backfire.RaiseDriverExited( Car );
	}

	void SetCameraActive( bool active )
	{
		if ( CameraRig is not null )
			CameraRig.SetRigEnabled( active );
		else if ( CameraSwitcher is not null )
			CameraSwitcher.SetRigEnabled( active );
		else if ( CarCamera is not null )
			CarCamera.GameObject.Enabled = active;

		if ( PlayerCamera is not null )
			PlayerCamera.Enabled = !active;
	}
}
