using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>Tire compound fitted to a rally vehicle.</summary>
public enum RallyTireCompound
{
	/// <summary>Standard all-surface rally tire (gravel/tarmac/wet).</summary>
	Standard = 0,

	/// <summary>Narrow studded winter rally tire for snow &amp; ice (high snow/ice bite, progressive drift plateau).</summary>
	StuddedSnow = 1,
}

/// <summary>
/// Manages switchable rally tire compounds (such as <see cref="RallyTireCompound.StuddedSnow"/>).
/// Applies surface grip overrides and handling balance non-destructively on top of the vehicle's
/// baseline physics without mutating shared prefab defaults.
/// </summary>
[Title( "Car Tire Compound" )]
[Category( "Vehicles" )]
[Icon( "tire_repair" )]
public sealed class CarTireCompound : Component
{
	[Sync] public int ActiveCompoundRaw { get; set; }
	[Sync] public string FitReason { get; set; } = "";

	public RallyTireCompound ActiveCompound => (RallyTireCompound)ActiveCompoundRaw;

	bool baselineCaptured;
	int appliedCompoundRaw = -1;

	// Captured baseline values from the car prefab
	List<SurfaceGripOverride> baseOverrides;
	float baseFrontPeakSlip;
	float baseRearPeakSlip;
	float baseGripFalloff;
	float baseKineticGrip;
	float baseBrakeForce;
	float baseCounterSteer;
	float baseStability;
	float baseSlipRelease;

	/// <summary>Fits the requested compound onto the vehicle and applies surface/handling overrides.</summary>
	public void SetCompound( RallyTireCompound compound, string reason = "" )
	{
		ActiveCompoundRaw = (int)compound;
		FitReason = reason ?? "";
		ApplyIfNeeded();
	}

	protected override void OnStart()
	{
		if ( Scene.IsEditor )
			return;

		ApplyIfNeeded();
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor )
			return;

		ApplyIfNeeded();
	}

	void CaptureBaseline( Car car )
	{
		if ( baselineCaptured )
			return;

		baselineCaptured = true;
		baseOverrides = car.SurfaceGripOverrides is not null
			? new List<SurfaceGripOverride>( car.SurfaceGripOverrides )
			: new List<SurfaceGripOverride>();
		baseFrontPeakSlip = car.FrontPeakSlipDeg;
		baseRearPeakSlip = car.RearPeakSlipDeg;
		baseGripFalloff = car.GripFalloffBand;
		baseKineticGrip = car.KineticGripFraction;
		baseBrakeForce = car.BrakeForce;
		baseCounterSteer = car.CounterSteerAssist;
		baseStability = car.StabilityAssist;
		baseSlipRelease = car.SlipReleaseFraction;
	}

	void ApplyIfNeeded()
	{
		if ( appliedCompoundRaw == ActiveCompoundRaw )
			return;

		var car = GetComponent<Car>();
		if ( !car.IsValid() )
			return;

		CaptureBaseline( car );
		appliedCompoundRaw = ActiveCompoundRaw;

		// Always rebuild from captured baseline so repeated switches never compound.
		var overrides = new List<SurfaceGripOverride>( baseOverrides );
		car.FrontPeakSlipDeg = baseFrontPeakSlip;
		car.RearPeakSlipDeg = baseRearPeakSlip;
		car.GripFalloffBand = baseGripFalloff;
		car.KineticGripFraction = baseKineticGrip;
		car.BrakeForce = baseBrakeForce;
		car.CounterSteerAssist = baseCounterSteer;
		car.StabilityAssist = baseStability;
		car.SlipReleaseFraction = baseSlipRelease;

		if ( ActiveCompound == RallyTireCompound.StuddedSnow )
		{
			UpsertOverride( overrides, new SurfaceGripOverride( "snow", 0.74f, 1.45f, 0.025f ) );
			UpsertOverride( overrides, new SurfaceGripOverride( "ice", 0.56f, 0.90f, 0.03f ) );
			UpsertOverride( overrides, new SurfaceGripOverride( "snowbank", 0.50f, 2.60f, 0.04f ) );
			UpsertOverride( overrides, new SurfaceGripOverride( "asphalt", 0.86f, 1.08f, 0f ) );
			UpsertOverride( overrides, new SurfaceGripOverride( "asphalt_worn", 0.80f, 1.10f, 0.06f ) );
			UpsertOverride( overrides, new SurfaceGripOverride( "concrete", 0.84f, 1.08f, 0f ) );

			car.FrontPeakSlipDeg = baseFrontPeakSlip + 2.5f;
			car.RearPeakSlipDeg = baseRearPeakSlip + 3.0f;
			car.GripFalloffBand = baseGripFalloff + 0.8f;
			car.KineticGripFraction = MathF.Min( 0.88f, baseKineticGrip + 0.06f );
			car.BrakeForce = baseBrakeForce * 0.88f;
			car.CounterSteerAssist = baseCounterSteer + 0.25f;
			car.StabilityAssist = baseStability + 0.35f;
			car.SlipReleaseFraction = MathF.Min( 0.85f, baseSlipRelease + 0.06f );

			Log.Info( $"[Backfire] tires: fitted StuddedSnow on '{GameObject.Name}' (reason: {FitReason}; snow=0.74, ice=0.56, brake={car.BrakeForce:F0}, slip={car.FrontPeakSlipDeg:F1}/{car.RearPeakSlipDeg:F1})" );
		}
		else
		{
			Log.Info( $"[Backfire] tires: fitted Standard on '{GameObject.Name}' (reason: {FitReason})" );
		}

		car.SurfaceGripOverrides = overrides;
	}

	static void UpsertOverride( List<SurfaceGripOverride> list, SurfaceGripOverride entry )
	{
		for ( int i = 0; i < list.Count; i++ )
		{
			if ( string.Equals( list[i].SurfaceName, entry.SurfaceName, StringComparison.OrdinalIgnoreCase ) )
			{
				list[i] = entry;
				return;
			}
		}
		list.Add( entry );
	}
}
