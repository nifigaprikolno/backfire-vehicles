using System;
using Sandbox;

public enum CarGravityPreset
{
	[Title( "s&box — 850" )] Sbox850 = 0,
	[Title( "Earth — 9.81 m/s² (386.22)" )] Earth386 = 1
}

public partial class Car
{
	/// <summary>
	/// Calibration of the car's forces. Select the preset matching the world gravity.
	/// Suspension settings and upgrade tables are authored at Earth gravity.
	/// This does not change scene gravity or Rigidbody.GravityScale.
	/// </summary>
	[Property, Group( "Basics" ), Title( "Gravity Preset" )]
	public CarGravityPreset GravityPreset { get; set; } = CarGravityPreset.Earth386;

	public const float EarthGravity = 386.22047f;
	public const float SboxNativeGravity = 850f;
	public float PresetGravity => GravityPreset == CarGravityPreset.Earth386 ? EarthGravity : SboxNativeGravity;
	public float SuspensionGravityScale => PresetGravity / EarthGravity;
	public float SuspensionDampingScale => MathF.Sqrt( SuspensionGravityScale );
	public float EffectiveSpringStrength => SpringStrength * SuspensionGravityScale;
	public float EffectiveAntiRollStiffness => AntiRollStiffness * SuspensionGravityScale;
	public float EffectiveBumpStopStrength => BumpStopStrength * SuspensionGravityScale;
	public float EffectiveSpringDamper => SpringDamper * SuspensionDampingScale;
	// Compatibility aliases: capability forces are already authored in true inches/s².
	public float GravityForceScale => 1f;
	public float GravityDampingScale => SuspensionDampingScale;
	public float CapabilityScale => MassRatio;
	float GravityCapabilityScale => CapabilityScale;
}
