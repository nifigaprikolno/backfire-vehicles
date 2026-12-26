using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

public partial class Car
{
	/// <summary>
	/// Full on/off blink cycles per second while the post-<see cref="Recover"/> ghost window is
	/// active - the universal "I'm respawn-invincible" signal, so the ghosting is readable instead
	/// of the car just silently ignoring other cars for a couple of seconds. 0 disables the blink
	/// (the ghost window itself is unaffected).
	/// </summary>
	[Property, Group( "Reset" )] public float RecoveryBlinkRate { get; set; } = 4f;

	/// <summary>
	/// Visual bump stop: how far above its REST position the wheel model may rise, in units.
	/// The physics can compress the spring to its full length (curb hits, climbing onto a road
	/// slab), and the anti-penetration clamp can lift the model even further - unbounded, both
	/// drew the wheel inside the body. The arch only has this much visual travel; the physics
	/// is unaffected.
	/// </summary>
	[Property, Group( "Suspension" )] public float WheelVisualMaxRise { get; set; } = 4.5f;

	bool recoveryBlinkActive;
	List<ModelRenderer> recoveryBlinkRenderers = new();

	/// <summary>
	/// Positions the (optional) wheel model GameObjects every render frame, based on the
	/// suspension/steer/spin state computed during the last <see cref="OnFixedUpdate"/>.
	/// Wheel models must be direct children of this GameObject. Also runs the recovery-ghost blink.
	/// </summary>
	
	protected override void OnStart()
	{
		base.OnStart();
		ApplyInertiaCalibration();
		InitWheelVisuals(FrontAxle);
		InitWheelVisuals(RearAxle);
	}

	/// <summary>
	/// How far the car's ORIGIN sits above the surface its tyres stand on, with the suspension at
	/// static rest. Spawn and podium markers are authored per MAP and cannot know which car will park
	/// on them, so a marker height measured against one car stages every other one floating or sunk by
	/// the difference in ride height. Trace the ground and add this instead of trusting the mark.
	/// </summary>
	public float RestRideHeight
	{
		get
		{
			var axle = FrontAxle ?? RearAxle;
			if ( axle is null )
				return 0f;

			// The same static sag PlaceWheel clamps its visual ceiling against - a quarter of the car's
			// weight on each spring.
			var restCompression = EffectiveSpringStrength > 0f
				? MathF.Min( Scene.PhysicsWorld.Gravity.Length * 0.25f / EffectiveSpringStrength, SpringLength )
				: 0f;

			return axle.WheelRadius - ( axle.MountHeight - SpringLength + restCompression );
		}
	}

	void InitWheelVisuals(CarAxle axle)
	{
		InitWheelVisualsForSide(axle.Left, axle.LeftRimModel, axle.LeftTireModel, axle.WidthScale, "Left");
		InitWheelVisualsForSide(axle.Right, axle.RightRimModel, axle.RightTireModel, axle.WidthScale, "Right");
	}

	void InitWheelVisualsForSide(WheelState state, Model rim, Model tire, float widthScale, string side)
	{
		if ( rim is null && tire is null )
			return;

		// ONE root per corner, both renderers on it: rim and tire always take identical transforms,
		// so sharing the GameObject halves the per-frame writes and makes disagreement impossible.
		state.WheelObject = new GameObject( true, $"{side}Wheel" );
		state.WheelObject.SetParent( GameObject );
		state.WheelObject.LocalScale = new Vector3( 1f, widthScale, 1f );

		if ( rim != null )
		{
			state.RimRenderer = state.WheelObject.Components.Create<ModelRenderer>();
			state.RimRenderer.Model = rim;
		}
		if ( tire != null )
		{
			state.TireRenderer = state.WheelObject.Components.Create<ModelRenderer>();
			state.TireRenderer.Model = tire;
		}
		RefreshTireStates();
	}

	protected override void OnUpdate()
	{
		CaptureControllerShifts();
		RefreshTireStates();
		PlaceWheel( FrontAxle, FrontAxle.Left, -1f );
		PlaceWheel( FrontAxle, FrontAxle.Right, 1f );
		PlaceWheel( RearAxle, RearAxle.Left, -1f );
		PlaceWheel( RearAxle, RearAxle.Right, 1f );

		UpdateRecoveryBlink();
	}

	/// <summary>
	/// Blinks every renderer under the car on/off at <see cref="RecoveryBlinkRate"/> while
	/// <see cref="IsRecoveryInvincible"/>. The renderer set is captured once at blink start (only
	/// the ones currently ENABLED, so anything deliberately hidden stays hidden when the blink
	/// restores state), and the square wave is driven off the remaining invincibility time - at
	/// timer zero the phase lands on "visible", then the restore pass makes it explicit.
	/// </summary>
	void UpdateRecoveryBlink()
	{
		if ( IsRecoveryInvincible && RecoveryBlinkRate > 0f )
		{
			if ( !recoveryBlinkActive )
			{
				recoveryBlinkActive = true;
				recoveryBlinkRenderers = GameObject.Components.GetAll<ModelRenderer>( FindMode.EnabledInSelfAndDescendants ).ToList();
			}

			var visible = (int)( ResetInvincibilityTimer * RecoveryBlinkRate * 2f ) % 2 == 0;

			foreach ( var renderer in recoveryBlinkRenderers )
			{
				if ( renderer.IsValid() )
					renderer.Enabled = visible;
			}

			return;
		}

		if ( !recoveryBlinkActive )
			return;

		recoveryBlinkActive = false;

		foreach ( var renderer in recoveryBlinkRenderers )
		{
			if ( renderer.IsValid() )
				renderer.Enabled = true;
		}

		recoveryBlinkRenderers.Clear();
	}

	void PlaceWheel( CarAxle axle, WheelState wheel, float side )
	{
		if ( wheel.WheelObject is null )
			return;

		if ( wheel.TireRenderer.IsValid() )
			wheel.TireRenderer.Enabled = !wheel.TireDetached;
		if ( wheel.RimRenderer.IsValid() )
			wheel.RimRenderer.Enabled = true;

		var localMount = Vector3.Forward * axle.PositionForward
			+ Vector3.Right * side * axle.TrackWidth * 0.5f
			+ Vector3.Up * axle.MountHeight;

		var localCenter = localMount - Vector3.Up * ( SpringLength - wheel.Compression );

		// MIRROR THE RIGHT-HAND WHEELS.
		//
		// Both sides used to take the same rotation, which is only correct if the model is
		// symmetrical - and a wheel is not. It is authored with a face and a dish, so used as-is on
		// both sides the right-hand pair sits with its outer face pointing INTO the arch.
		//
		// Yawing that pair by 180 turns them the right way out. The spin has to be negated to match:
		// after the yaw the wheel's axis points the other way, so the same SpinAngle would roll it
		// backwards. Steering is unaffected - a wheel yawed to 190 degrees rolls in the same plane as
		// one yawed to 10, and only the plane is visible on a disc.
		var mirror = MirrorRightWheels && side > 0f;

		var rot = new Angles(
			mirror ? -wheel.SpinAngle : wheel.SpinAngle,
			mirror ? wheel.SteerAngle + 180f : wheel.SteerAngle,
			0f ).ToRotation();
		wheel.WheelObject.LocalRotation = rot;

		// Anti-penetration: on a hard landing off a crest the suspension bottoms out and the chassis
		// dips a few steps into the ground before the deliberately force-capped spring (see
		// MaxLandingForceFactor - a stronger push would reintroduce off-center-vertical yaw snaps)
		// arrests it, which briefly renders the wheel below the surface. Clamp the model so its
		// contact edge never draws below the ground the wheel last traced; the physics still recovers
		// over those steps, the eye just never catches the dip. Only while grounded - an airborne
		// wheel has no surface to sit on and hangs at full droop as usual.
		if ( !wheel.IsGrounded )
		{
			wheel.WheelObject.LocalPosition = localCenter;
			return;
		}

		// Anti-penetration correction strictly ALONG THE SUSPENSION AXIS (car up). The old
		// version pushed the model along the contact NORMAL - hitting the vertical face of a
		// road slab at speed gives a horizontal normal, which slid the wheel models sideways
		// through the body until both rears met in the middle of the axle. Ground-like
		// contacts (normal mostly up) lift the wheel vertically by the equivalent amount;
		// wall-like contacts don't move the visual at all.
		var worldCenter = WorldTransform.PointToWorld( localCenter );
		var upDot = Vector3.Dot( wheel.HitNormal, WorldRotation.Up );
		if ( upDot > 0.5f )
		{
			var lowestAllowed = wheel.HitPosition + wheel.HitNormal * WheelRadiusFor( axle, wheel );
			var penetration = Vector3.Dot( lowestAllowed - worldCenter, wheel.HitNormal );
			if ( penetration > 0f )
				worldCenter += WorldRotation.Up * ( penetration / upDot );
		}

		// Visual bump stop, and the wheel can ONLY slide along its suspension axis: X/Y are
		// pinned to the mount, Z clamped between full droop and rest + WheelVisualMaxRise.
		var local = WorldTransform.PointToLocal( worldCenter );
		var restCompression = EffectiveSpringStrength > 0f
			? MathF.Min( Scene.PhysicsWorld.Gravity.Length * 0.25f / EffectiveSpringStrength, SpringLength )
			: 0f;
		var ceiling = axle.MountHeight - ( SpringLength - restCompression ) + WheelVisualMaxRise;
		var z = Math.Clamp( local.z, axle.MountHeight - SpringLength, ceiling );

		wheel.WheelObject.LocalPosition = new Vector3( localMount.x, localMount.y, z );
	}
}





