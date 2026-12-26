/// <summary>
/// Plain serializable snapshot of a vehicle tuning preset: suspension and geometry, gearing and
/// final drive, brakes and differential, tire pressure, aero, nitrous flow, and ECU/turbo curves.
/// Holds only plain floats and float arrays so it serializes cleanly in resources and JSON saves.
/// </summary>
public sealed class TuneSetup
{
	// Suspension
	public float SpringStiffnessPercent { get; set; } = 0.5f;
	public float SteerSmoothPercent { get; set; } = 0.5f;
	public float DamperPercent { get; set; } = 0.5f;
	public float AntiRollPercent { get; set; } = 0.5f;
	public float SteerAnglePercent { get; set; } = 0.5f;
	public float TirePressure { get; set; } = 30f;

	// Drivetrain, brakes, differential
	public float FinalDrivePercent { get; set; } = 0.5f;
	public float OverdriveSpacingPercent { get; set; } = 0.5f;
	public float AccelLockPercent { get; set; } = 0.5f;
	public float DecelLockPercent { get; set; } = 0.5f;
	public float BrakeBiasPercent { get; set; } = 0.5f;
	public float BrakePressurePercent { get; set; } = 0.5f;

	// Engine tuning sliders + curves
	public float BoostPercent { get; set; } = 0.5f;
	public float SpoolPercent { get; set; } = 0.5f;
	public float[] EcuMapNodes { get; set; } = new float[8];
	public float[] TurboMapNodes { get; set; } = new float[8];

	// Aero
	public float FrontAeroAngle { get; set; } = 0.5f;
	public float RearAeroAngle { get; set; } = 0.5f;

	// Nitrous
	public float NitroFlowPercent { get; set; } = 0.5f;
}
