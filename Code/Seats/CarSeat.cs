using System;
using Sandbox;
using Sandbox.Movement;
using static Sandbox.Component;

/// <summary>What a seat is for. Only the <see cref="Driver"/> seat ever hands driving input to the car.</summary>
public enum CarSeatRole
{
	/// <summary>Whoever sits here drives: the car reads input only on the occupant's own machine.</summary>
	Driver,
	/// <summary>Rides along. Never touches the car's input.</summary>
	Passenger,
}

/// <summary>
/// A seat in a <see cref="Car"/>, built on the engine's own chair system (<see cref="BaseChair"/>) so a
/// standard <see cref="PlayerController"/> sits in it with no custom movement code: pressing "use" on the
/// seat parents the player to <see cref="BaseChair.SeatPosition"/>, the controller switches to its
/// sit mode (body and colliders off), and its camera is driven from <see cref="BaseChair.EyePosition"/>.
///
/// The player's own camera is the only camera: a car that has seats switches its
/// <see cref="CarCameraRig"/> / <see cref="CarCameraSwitcher"/> off (<see cref="Car.UsesSeats"/>), and
/// <see cref="ForceFirstPerson"/> keeps the occupant in first person.
///
/// Occupancy is read the same way the engine reads it - the <see cref="PlayerController"/> parented
/// under this seat (<see cref="BaseChair.GetOccupant"/>) - and polled every frame, because the engine's
/// enter/eject RPCs are not virtual and parenting arrives over the network on the other machines. A
/// change is reported to the car (<see cref="Car.OnSeatOccupantChanged"/>), which decides who drives.
///
/// Keep <see cref="BaseChair.SeatPosition"/> a child of this seat's GameObject (or leave it empty):
/// an occupant parented anywhere else is invisible to <see cref="BaseChair.GetOccupant"/>.
/// </summary>
[Title( "Car Seat" )]
[Category( "Physics" )]
[Icon( "event_seat" )]
public sealed class CarSeat : BaseChair, IPressable
{
	/// <summary>Driver or passenger. Exactly one seat per car should be the driver's.</summary>
	[Property, Group( "Car" )] public CarSeatRole Role { get; set; } = CarSeatRole.Passenger;

	/// <summary>The car this seat belongs to. Left empty, it is the nearest <see cref="Car"/> up the hierarchy.</summary>
	[Property, Group( "Car" )] public Car Car { get; set; }

	/// <summary>Leaving is refused while the car moves faster than this (units/s; 150 ≈ 14 km/h).</summary>
	[Property, Group( "Car" )] public float MaxExitSpeed { get; set; } = 150f;

	/// <summary>Set by game logic to keep the occupant in the seat regardless of speed (a running stage).</summary>
	[Property, Group( "Car" )] public bool ExitLocked { get; set; }

	/// <summary>Turn the occupant's third-person camera off on entry and keep it off while seated.</summary>
	[Property, Group( "Car" )] public bool ForceFirstPerson { get; set; } = true;

	/// <summary>The player currently in this seat, as last observed. Null when empty.</summary>
	public PlayerController Occupant { get; private set; }

	/// <summary>True when the occupant is controlled from this machine (not a network proxy).</summary>
	public bool IsLocallyOccupied => Occupant.IsValid() && !Occupant.IsProxy && !SuppressLocalControls;

	/// <summary>Set for an AI occupant so local input and camera changes belong to the real player.</summary>
	public bool SuppressLocalControls { get; set; }

	/// <summary>
	/// Near clip plane of the local occupant's camera while seated. The template camera's 10 u is
	/// farther than the door glass and pillars are from a seated head, so they get cut away; it is
	/// put back when the player leaves the seat.
	/// </summary>
	[Property, Group( "Car" )] public float SeatedZNear { get; set; } = 1f;

	CameraComponent nearClipCamera;
	float savedZNear;

	/// <summary>Input action that leaves the seat when the game runs without networking (see <see cref="OnUpdate"/>).</summary>
	[Property, Group( "Car" )] public string LeaveAction { get; set; } = "use";

	TimeSince sinceOccupied;

	/// <summary>Fires on every machine when this seat's occupant changes: (seat, previous, current).</summary>
	public event Action<CarSeat, PlayerController, PlayerController> OccupantChanged;

	protected override void OnAwake()
	{
		Car ??= GetComponentInParent<Car>();
	}

	protected override void OnEnabled()
	{
		Car ??= GetComponentInParent<Car>();
		Car?.RegisterSeat( this );
	}

	protected override void OnDisabled() => ReleaseSeatState();
	protected override void OnDestroy() => ReleaseSeatState();

	void ReleaseSeatState()
	{
		RestoreSeatedInput( Occupant );
		var previous = Occupant;
		Occupant = null;
		hasNeutralEye = false;
		neutralOccupant = null;
		neutralModel = null;
		lastEyeTime = -1f;
		if ( previous.IsValid() )
		{
			if ( Car.IsValid() ) Car.OnSeatOccupantChanged( this, previous, null );
			OccupantChanged?.Invoke( this, previous, null );
		}
		Car?.UnregisterSeat( this );
		SuppressLocalControls = false;
		inputControlsSaved = false;
		LeaveHold = 0f;
		sharedLeave = pendingLeave = false;

		if ( nearClipCamera.IsValid() )
			nearClipCamera.ZNear = savedZNear;
		nearClipCamera = null;
	}

	protected override void OnUpdate()
	{
		RefreshOccupant();
		UpdateSeatedInput();

		if ( ForceFirstPerson && IsLocallyOccupied && Occupant.ThirdPerson )
			Occupant.ThirdPerson = false;

		// "USE" IS SHARED WITH THE CAR'S RESET on a pad (Y), so the seat cannot take the press the moment
		// it happens: a TAP gets the driver out and a HOLD is the car's reset (Car.ResetHoldTime, fired
		// from Car.Input). The two are only distinguishable on RELEASE, when the length of the press is
		// known, so that is when the seat decides - and it decides against the SAME threshold the car
		// uses, read off the car, so the gestures can never overlap into one press doing both.
		//
		// Offline the engine's leave request (AskToLeave, a host RPC) is a no-op: it compares the
		// player's network owner - null when nothing is networked - with the local caller. Networked it
		// is the only path that survives the trip to the host, and nothing in the engine calls it for a
		// chair on its own, so the seat asks. The grace stops the press that sat us down from standing
		// us up again.
		if ( IsLocallyOccupied && !string.IsNullOrEmpty( LeaveAction ) )
			UpdateLeaveGesture( Input.Down( LeaveAction ), SharedResetDown, Time.Delta );
	}

	bool SharedResetDown => Role == CarSeatRole.Driver && Input.UsingController && Car.IsValid()
		&& !string.IsNullOrEmpty( LeaveAction ) && !string.IsNullOrEmpty( Car.ResetAction )
		&& Input.Down( LeaveAction ) && Input.Down( Car.ResetAction );
	bool sharedLeave, pendingLeave;
	float leaveDelay;
	void UpdateLeaveGesture( bool down, bool sharedReset, float delta )
	{
		if ( down )
		{
			LeaveHold += delta;
			sharedLeave |= sharedReset;
			pendingLeave = false;
			return;
		}
		if ( LeaveHold > 0f )
		{
			pendingLeave = LeaveHold < ResetHoldSeconds && sinceOccupied > 0.3f
				&& !(sharedLeave && (Car?.ResetHoldTriggered ?? false));
			LeaveHold = 0f;
			leaveDelay = sharedLeave ? 0.12f : 0f;
		}
		if ( !pendingLeave ) { sharedLeave = false; return; }
		leaveDelay -= delta;
		if ( leaveDelay > 0f ) return;
		pendingLeave = false;
		var reset = sharedLeave && (Car?.ResetHoldTriggered ?? false);
		sharedLeave = false;
		if ( !reset && CanLeave( Occupant ) ) LeaveSeat();
	}

	/// <summary>Length of the current press of <see cref="LeaveAction"/>, seconds. Cleared on release.</summary>
	float LeaveHold;

	/// <summary>The car's reset hold, so a tap here can never be a hold there. Falls back to the car's own
	/// default when the seat has no car to ask.</summary>
	float ResetHoldSeconds => MathF.Max( Car.IsValid() ? Car.ResetHoldTime : 0.5f, 0.05f );

	/// <summary>Get the occupant out, by whichever path this session has.</summary>
	void LeaveSeat()
	{
		if ( Networking.IsActive )
			AskToLeave( Occupant );
		else
			Eject( Occupant );
	}

	/// <summary>
	/// Seat <paramref name="player"/> here if <see cref="CanEnter"/> allows it. Networked, this goes
	/// through the engine's host RPC (ownership-checked); offline that RPC rejects every player (its
	/// owner check compares a null owner with the local connection), so the seat sits the player
	/// directly with the engine's own <see cref="BaseChair.Sit"/>.
	/// </summary>
	public bool TryEnter( PlayerController player )
	{
		if ( !player.IsValid() || !CanEnter( player ) )
			return false;

		EnsureSitMode( player );
		sinceOccupied = 0;
		hasNeutralEye = false;
		lastEyeTime = -1f;

		if ( Networking.IsActive )
			return base.Press( new IPressable.Event( player ) );

		Sit( player );
		return true;
	}

	bool IPressable.Press( IPressable.Event e ) => TryEnter( e.Source as PlayerController );

	/// <summary>Lower the local camera's near plane while this machine's player sits here, restore it after.</summary>
	void UpdateNearClip()
	{
		var want = IsLocallyOccupied && SeatedZNear > 0f;

		if ( want && !nearClipCamera.IsValid() && Scene.Camera is { } cam )
		{
			nearClipCamera = cam;
			savedZNear = cam.ZNear;
			cam.ZNear = MathF.Min( cam.ZNear, SeatedZNear );
		}
		else if ( !want && nearClipCamera.IsValid() )
		{
			nearClipCamera.ZNear = savedZNear;
			nearClipCamera = null;
		}
	}

	bool savedInputControls;
	bool inputControlsSaved;

	/// <summary>
	/// A seated player does not walk, jump or duck. The sit mode zeroes his move and takes his body off, but the
	/// engine keeps running his control input, so the duck key still reaches
	/// <see cref="PlayerController.UpdateDucking"/>: his height drops, the sit eye follows the model, and the body is
	/// dragged about in the seat - the "jolt in the chair". Unducking from here does not help either, because
	/// <see cref="PlayerController.UpdateDucking"/> refuses to raise him while <see cref="PlayerController.Headroom"/>
	/// is short, and inside a car it always is. So his input is switched off for as long as he sits: the car reads
	/// driving input straight from <c>Input</c> (see <c>Car.Input</c>), and the seat's own leave key is read by this
	/// component, not by the controller. Restored the moment he leaves (see <see cref="RefreshOccupant"/>).
	/// </summary>
	void UpdateSeatedInput()
	{
		if ( !IsLocallyOccupied )
			return;

		if ( !inputControlsSaved )
		{
			savedInputControls = Occupant.UseInputControls;
			inputControlsSaved = true;
		}

		if ( Occupant.UseInputControls )
			Occupant.UseInputControls = false;

		if ( Occupant.IsDucking )
			Occupant.IsDucking = false;
	}

	/// <summary>Give a player who has just left this seat his controls, and his height, back.</summary>
	void RestoreSeatedInput( PlayerController player )
	{
		if ( !player.IsValid() )
			return;

		if ( inputControlsSaved )
		{
			inputControlsSaved = false;
			player.UseInputControls = savedInputControls;
		}

		if ( player.IsDucking )
			player.IsDucking = false;
	}

	/// <summary>
	/// The engine only poses a seated player (sit animation, seat eye, no movement) through
	/// <see cref="SitMoveMode"/>, picked like any move mode from the components on the player. A player
	/// prefab without it is parented into the car but stays in its walk mode: body off, so it plays
	/// the airborne animation and keeps the walking eye. Add it on demand.
	/// </summary>
	static void EnsureSitMode( PlayerController player )
	{
		if ( player.IsValid() && !player.IsProxy )
			player.GetOrAddComponent<SitMoveMode>();
	}

	/// <summary>
	/// Model attachment the seated player's camera is placed at, so the view stays at the sitting
	/// model's eyes - wherever the sit pose puts the head - instead of at a hand-placed anchor.
	/// Empty, or a model without it, falls back to <see cref="BaseChair.EyePosition"/>.
	/// </summary>
	[Property, Group( "Car" )] public string EyeAttachment { get; set; } = "eyes";

	/// <summary>
	/// Forward shift of the seated camera (and interaction ray) from <see cref="EyeAttachment"/> along the seat's
	/// forward axis, units. Replaces moving the head bone in code so AnimGraph 2 keeps owning the head pose.
	/// </summary>
	[Property, Group( "Car" ), Range( 0f, 20f )] public float EyeForwardOffset { get; set; } = 0f;

	/// <summary>Share of fast head motion retained by the seated camera.</summary>
	[Property, Group( "Car" ), Range( 0f, 1f )] public float EyeMotionScale { get; set; } = 0.3f;

	/// <summary>Maximum camera drift from the slowly adapting seated eye position, units.</summary>
	[Property, Group( "Car" ), Range( 0f, 10f )] public float EyeMaxDrift { get; set; } = 1.5f;

	Vector3 neutralEyeLocal;
	bool hasNeutralEye;
	PlayerController neutralOccupant;
	Model neutralModel;
	float lastEyeTime = -1f;

	/// <summary>
	/// The engine's seated eye (look clamped to the seat's ranges, rotation relative to the seat),
	/// moved onto the occupant model's <see cref="EyeAttachment"/>. Runs inside the player's own
	/// camera pass, after bones are posed; the player controller keeps owning the camera.
	/// </summary>
	public override Transform CalculateEyeTransform( PlayerController controller )
	{
		var eye = base.CalculateEyeTransform( controller );

		var renderer = controller.Renderer;
		var seatedGraphReady = true;
		if ( renderer.IsValid() && renderer.Animation is { IsValid: true, Graph: not null } anim )
		{
			var sitState = anim.Parameters.GetString( "sit" );
			seatedGraphReady = !string.IsNullOrEmpty( sitState ) && sitState != "not_sitting";
		}

		if ( seatedGraphReady
			&& !string.IsNullOrEmpty( EyeAttachment )
			&& renderer.IsValid()
			&& renderer.GetAttachment( EyeAttachment, false ) is Transform modelAttachment )
		{
			// SceneModel's world transform is still at the last rendered frame during OnUpdate (~18 u behind the car
			// at 135 km/h). Read the attachment in model space (worldspace: false) and place it with the renderer's
			// live GameObject transform of THIS frame so camera position never lags behind the seat with speed.
			var worldEyeNow = renderer.WorldTransform.PointToWorld( modelAttachment.Position );
			var localEye = WorldTransform.PointToLocal( worldEyeNow );
			var occupantModel = renderer.Model;
			if ( controller != neutralOccupant || occupantModel != neutralModel
				|| (localEye - neutralEyeLocal).LengthSquared > 64f )
				hasNeutralEye = false;

			if ( !hasNeutralEye )
			{
				neutralEyeLocal = localEye;
				neutralOccupant = controller;
				neutralModel = occupantModel;
				hasNeutralEye = true;
				lastEyeTime = Time.Now;
			}
			else if ( Time.Now != lastEyeTime )
			{
				lastEyeTime = Time.Now;
				if ( Time.Delta > 0f )
				{
					var rate = sinceOccupied < 0.25f ? 12f : 0.8f;
					var blend = 1f - MathF.Exp( -rate * Time.Delta );
					neutralEyeLocal = new Vector3(
						MathX.Lerp( neutralEyeLocal.x, localEye.x, blend ),
						MathX.Lerp( neutralEyeLocal.y, localEye.y, blend ),
						MathX.Lerp( neutralEyeLocal.z, localEye.z, blend ) );
				}
			}

			var drift = localEye - neutralEyeLocal;
			var scaled = drift * EyeMotionScale;
			// Never push the seated camera backward behind the headrest under acceleration.
			if ( scaled.x < 0f ) scaled.x = 0f;
			var maxDrift = MathF.Max( 0f, EyeMaxDrift );
			if ( scaled.Length > maxDrift ) scaled = scaled.Normal * maxDrift;
			eye.Position = WorldTransform.PointToWorld( neutralEyeLocal + scaled );
		}

		if ( EyeForwardOffset != 0f )
			eye.Position += WorldRotation.Forward * EyeForwardOffset;

		return eye;
	}

	void RefreshOccupant()
	{
		var current = GetOccupant();
		if ( current == Occupant )
			return;

		var previous = Occupant;
		Occupant = current.IsValid() ? current : null;
		if ( previous.IsValid() && previous != Occupant )
			SuppressLocalControls = false;
		hasNeutralEye = false;
		lastEyeTime = -1f;
		sinceOccupied = 0;
		LeaveHold = 0f;
		sharedLeave = pendingLeave = false;

		// the man who just left gets his own controls back, and stops being ducked: the unduck request is refused
		// inside the car (no headroom), so a player left ducked would have stood up crouched beside it
		RestoreSeatedInput( previous );

		// Seated by the networked path (host RPC) rather than TryEnter: same guarantee.
		EnsureSitMode( Occupant );

		UpdateNearClip();

		Car?.OnSeatOccupantChanged( this, previous, Occupant );
		OccupantChanged?.Invoke( this, previous, Occupant );
	}

	public override bool CanEnter( PlayerController player )
	{
		if ( !base.CanEnter( player ) || !Car.IsValid() )
			return false;

		// Moving between seats is leaving one: a locked seat (running stage) cannot be swapped out of.
		var current = player.GetComponentInParent<CarSeat>();
		if ( current.IsValid() && current != this && !current.CanLeave( player ) )
			return false;

		return true;
	}

	/// <summary>
	/// F4 (S&Pace): "use" is both "leave the seat" and "pick something up". A component on the PLAYER object that
	/// implements <see cref="IUseConsumer"/> answers true while the player's "use" press means something else (a
	/// dropped item in front of them); the seat then keeps the player seated for that press. Looked up on the
	/// occupant each time, so there is no static registry for a hotload to wipe.
	/// </summary>
	public interface IUseConsumer
	{
		bool WantsUse( PlayerController player );
	}

	static bool UseIsConsumed( PlayerController player )
	{
		if ( !player.IsValid() )
			return false;

		foreach ( var consumer in player.GameObject.Components.GetAll<IUseConsumer>() )
		{
			if ( consumer.WantsUse( player ) )
				return true;
		}

		return false;
	}

	public override bool CanLeave( PlayerController player )
	{
		// The native chair may ask on key-down, before OnUpdate has measured the gesture.
		// Refuse that early path on the shared pad button; the released tap uses the buffered path above.
		if ( IsLocallyOccupied && Role == CarSeatRole.Driver && (pendingLeave || sharedLeave && LeaveHold > 0f
			|| SharedResetDown) )
			return false;
		if ( UseIsConsumed( player ) )
			return false;

		if ( ExitLocked )
			return false;

		return !Car.IsValid() || Car.Speed <= MaxExitSpeed;
	}
}
