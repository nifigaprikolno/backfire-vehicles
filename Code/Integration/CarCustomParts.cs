using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Holds the game-authored <see cref="CustomCarPart"/>s installed on this car: spawns/despawns
/// their visuals and applies their stat modifiers.
///
/// The modifiers are applied from the END of <see cref="CarTuning.Apply"/> - the only ordering
/// that survives, because Apply re-derives and overwrites the Car's fields on every awake, slider
/// touch and part change. One multiplication per Apply, so the result is idempotent by
/// construction; mass is handled against a captured base for the same reason.
/// </summary>
[Title( "Car Custom Parts" )]
[Category( "Physics" )]
[Icon( "extension" )]
public class CarCustomParts : Component
{
	/// <summary>Installed parts, one per slot. Editable in the inspector for authored loadouts.</summary>
	[Property] public List<CustomCarPart> Installed { get; set; } = new();

	readonly Dictionary<CustomCarPart, GameObject> visuals = new();
	float baseMass;

	protected override void OnStart()
	{
		foreach ( var part in Installed.ToList() )
			SpawnVisual( part );

		// CarTuning's own awake-time Apply may have run before this component was ready - re-run the
		// chain once so authored loadouts count from the first frame.
		GetComponent<CarTuning>()?.Apply();
	}

	protected override void OnDestroy()
	{
		foreach ( var go in visuals.Values )
			go?.Destroy();
		visuals.Clear();
	}

	/// <summary>
	/// Economy-aware install, mirror of <see cref="CarParts.TryInstall"/>: the game's
	/// <see cref="Backfire.PartInstallApproval"/> can veto, a part already in this slot is
	/// replaced, and <see cref="Backfire.PartInstalled"/> fires on success.
	/// </summary>
	public bool TryInstall( CustomCarPart part )
	{
		if ( part is null )
			return false;

		var car = GetComponent<Car>();

		if ( Backfire.PartInstallApproval is { } approve && !approve( car, part.Slot, part.Title ) )
			return false;

		Install( part );
		Backfire.RaisePartInstalled( car, part.Slot, part.Title );
		return true;
	}

	/// <summary>Install without asking - the CarConfig-load path (the player already owns the setup).</summary>
	public void Install( CustomCarPart part )
	{
		if ( part is null )
			return;

		Remove( part.Slot );
		Installed.Add( part );
		SpawnVisual( part );
		GetComponent<CarTuning>()?.Apply();
	}

	/// <summary>Uninstall whatever occupies a slot.</summary>
	public void Remove( string slot )
	{
		var existing = Installed.FirstOrDefault( p => p is not null && p.Slot == slot );
		if ( existing is null )
			return;

		Installed.Remove( existing );

		if ( visuals.Remove( existing, out var go ) )
			go?.Destroy();

		GetComponent<CarTuning>()?.Apply();
	}

	void SpawnVisual( CustomCarPart part )
	{
		if ( part?.Model is null || visuals.ContainsKey( part ) )
			return;

		var parent = GameObject;
		if ( !string.IsNullOrEmpty( part.AttachPoint ) )
		{
			var found = GameObject.Children.FirstOrDefault( c => c.Name == part.AttachPoint );
			if ( found is not null )
				parent = found;
		}

		var go = new GameObject( parent, true, $"cpart {part.Slot}" );
		go.LocalPosition = part.LocalOffset;
		go.LocalRotation = Rotation.From( part.LocalAngles );

		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = part.Model;

		if ( part.UseCarPaint )
		{
			var body = GetComponent<ModelRenderer>();
			if ( body is not null )
				renderer.Tint = body.Tint;
		}

		visuals[part] = go;
	}

	/// <summary>
	/// Stat post-pass, called by <see cref="CarTuning.Apply"/> after it finishes writing the Car.
	/// Do not call directly - going through Apply keeps ordering and idempotency guaranteed.
	/// </summary>
	public void ApplyModifiers( Car car )
	{
		if ( !car.IsValid() )
			return;

		float torque = 1f, grip = 1f, brake = 1f, nitro = 1f, drag = 1f;
		float downFront = 0f, downRear = 0f, mass = 0f;

		foreach ( var part in Installed )
		{
			if ( part is null )
				continue;

			torque *= part.TorqueMultiplier;
			grip *= part.TireFrictionMultiplier;
			brake *= part.BrakeForceMultiplier;
			nitro *= part.NitroForceMultiplier;
			drag *= part.DragMultiplier;
			downFront += part.FrontDownforceDelta;
			downRear += part.RearDownforceDelta;
			mass += part.MassDelta;
		}

		car.PeakTorque *= torque;
		car.TireFriction *= grip;
		car.BrakeForce *= brake;
		if ( car.Nitro.IsValid() )
			car.Nitro.Force *= nitro;
		car.DragCoefficient *= drag;
		car.FrontDownforceStrength += downFront;
		car.RearDownforceStrength += downRear;

		if ( car.Rigidbody.IsValid() )
		{
			// The base to add deltas to is whatever CarTuning just wrote - the car AFTER its weight
			// reduction. Caching it (as this used to) meant a later strip was silently undone: the
			// next ApplyModifiers put the old, heavier base back. CarTuning runs immediately before
			// this, so the live MassOverride is always the right starting point; the local capture
			// only covers a car that has no CarTuning at all.
			var stripped = car.GetComponent<CarTuning>()?.StrippedMass ?? 0f;
			if ( stripped > 0f )
			{
				baseMass = stripped;
			}
			else if ( baseMass <= 0f )
			{
				baseMass = car.Rigidbody.MassOverride > 0f ? car.Rigidbody.MassOverride : car.Rigidbody.Mass;
			}

			car.Rigidbody.MassOverride = MathF.Max( 1f, baseMass + mass );
		}
	}
}
