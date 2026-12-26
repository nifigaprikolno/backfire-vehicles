using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Cycles between a car's camera GameObjects (chase cam, bumper cam, ...) on
/// <see cref="SwitchAction"/>, keeping exactly one enabled at a time - which is how the engine
/// decides what renders (an enabled CameraComponent with IsMainCamera). Also the single switch
/// point <see cref="CarEntryTrigger"/> uses to turn the whole rig on/off when entering/exiting,
/// so the rig remembers which view you had when you get back in.
/// </summary>
[Title( "Car Camera Switcher" )]
[Category( "Physics" )]
[Icon( "cameraswitch" )]
public class CarCameraSwitcher : Component
{
	/// <summary>Used to only react to the switch key while this car is actually being driven. Optional - left null, switching always works.</summary>
	[Property] public Car Car { get; set; }

	/// <summary>The camera GameObjects to cycle through, in order. Index 0 is the default view.</summary>
	[Property] public List<GameObject> Cameras { get; set; } = new();

	/// <summary>Action name that cycles to the next camera. Defaults to the engine's own "View" action (C on keyboard).</summary>
	[Property] public string SwitchAction { get; set; } = "View";

	int activeIndex;
	bool rigEnabled = true;

	protected override void OnStart()
	{
		ResolveMissingCameras();
		Apply();
	}

	/// <summary>
	/// Refills camera slots whose reference did not survive serialization.
	///
	/// This is not hypothetical: test_car.prefab carries all three references, but the playercar INSTANCE
	/// in url_track came back with slot 0 - the chase camera - as null. The old Apply() skipped nulls, so
	/// that camera was simply never written to. Selecting the hood or bumper view enabled the new camera
	/// and left the chase one enabled as well, and the whole scene was rendered TWICE per frame, each pass
	/// with its own post-process chain and its own light-trail buffers. That is the entire reason those two
	/// views ran at roughly half the chase camera's frame rate - nothing about what they were looking at.
	/// </summary>
	void ResolveMissingCameras()
	{
		var spare = Components.GetAll<CameraComponent>( FindMode.EverythingInSelfAndDescendants )
			.Select( c => c.GameObject )
			.Where( go => go.IsValid() )
			.ToList();

		foreach ( var go in Cameras )
		{
			if ( go.IsValid() )
				spare.Remove( go );
		}

		for ( var i = 0; i < Cameras.Count && spare.Count > 0; i++ )
		{
			if ( Cameras[i].IsValid() )
				continue;

			Log.Warning( $"{nameof( CarCameraSwitcher )} on '{GameObject.Name}': camera slot {i} lost its reference - filling it with '{spare[0].Name}'." );
			Cameras[i] = spare[0];
			spare.RemoveAt( 0 );
		}
	}

	protected override void OnUpdate()
	{
		if ( !rigEnabled || Cameras.Count < 2 )
			return;

		// AI-driven cars must never react to the player's view key - with several racers in the scene,
		// one press cycled EVERY car's switcher and enabled the bots' bumper cameras, which then won
		// the main-camera arbitration and "stole" the view from the player.
		if ( Car is not null && ( !Car.IsPlayerControlled || Car.IsAiControlled || Car.UsesSeats ) )
			return;

		if ( Input.Pressed( SwitchAction ) )
		{
			activeIndex = ( activeIndex + 1 ) % Cameras.Count;
			Apply();
		}
	}

	/// <summary>Which view is selected, 0-based - index 0 is the default (chase).</summary>
	public int ActiveIndex => activeIndex;

	/// <summary>How many views this rig offers, for a UI that wants to name or cycle them.</summary>
	public int CameraCount => Cameras.Count;

	/// <summary>Select a view by index (wraps). The menu's camera cycle drives this.</summary>
	public void SelectCamera( int index )
	{
		if ( Cameras.Count == 0 )
			return;

		activeIndex = ( index % Cameras.Count + Cameras.Count ) % Cameras.Count;
		Apply();
	}

	/// <summary>Turns the whole camera rig on/off without forgetting which view was selected.</summary>
	public void SetRigEnabled( bool enabled )
	{
		rigEnabled = enabled;
		Apply();
	}

	void Apply()
	{
		if ( Car.IsValid() && ( !Car.IsPlayerControlled || Car.IsAiControlled || Car.UsesSeats ) )
		{
			foreach ( var cam in Components.GetAll<CameraComponent>( FindMode.EverythingInSelfAndDescendants ) )
			{
				var go = cam.GameObject;
				if ( go.IsValid() )
					go.Enabled = false;
			}
			return;
		}

		var active = rigEnabled && activeIndex >= 0 && activeIndex < Cameras.Count
			? Cameras[activeIndex]
			: null;

		// Last resort, so a still-unresolved slot costs the CHOSEN view rather than the picture.
		if ( rigEnabled && !active.IsValid() )
			active = Cameras.FirstOrDefault( c => c.IsValid() );

		// Drive EVERY camera in the rig, not only the ones the list still remembers. Iterating the list
		// meant a forgotten reference left that camera running, and an extra enabled camera is not a
		// cosmetic bug - it is a second full render of the scene every frame. Sweeping the hierarchy makes
		// "exactly one enabled" true by construction instead of by bookkeeping.
		foreach ( var cam in Components.GetAll<CameraComponent>( FindMode.EverythingInSelfAndDescendants ) )
		{
			var go = cam.GameObject;
			if ( go.IsValid() )
				go.Enabled = go == active;
		}
	}
}
