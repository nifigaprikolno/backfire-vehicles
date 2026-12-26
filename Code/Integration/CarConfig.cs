using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// A car's complete user-editable configuration - installed parts, tuning sliders, paint - as a
/// plain serializable object. This is the SAVE FORMAT and the one canonical way to change a car's
/// setup from game code at runtime.
///
/// Why it must be the canonical way: <see cref="CarTuning.Apply"/> re-derives and OVERWRITES the
/// Car's drivetrain/grip/suspension fields from parts + sliders on every Awake and on every apply.
/// Poking Car fields directly therefore silently reverts; going through a CarConfig (or anything
/// else that ends in Apply) survives. This trap has bitten twice in this codebase's history -
/// hence the ceremony.
///
/// Storage is the GAME's business: <see cref="ToJson"/>/<see cref="FromJson"/> give a stable string,
/// keep it in FileSystem.Data, a network storage library, or a backend as you please. The field
/// names inside the dictionaries are the enum/property names - a public contract; add, don't rename.
/// </summary>
public class CarConfig
{
	/// <summary>Format version for forward migrations. Bump when the contract changes shape.</summary>
	public int Version { get; set; } = 1;

	/// <summary>Installed part per slot: slot name → tier name (enum names from <see cref="CarParts"/>).</summary>
	public Dictionary<string, string> Parts { get; set; } = new();

	/// <summary>Tuning slider values by property name (the Percent sliders, aero angles, tire pressure).</summary>
	public Dictionary<string, float> Tuning { get; set; } = new();

	/// <summary>Body paint - the tint-driven car_paint material reads this straight off the renderer.</summary>
	public Color Paint { get; set; } = Color.White;

	/// <summary>
	/// Paint FINISH, as the game's own name for it ("Metallic", "Pearl"...). A string rather than
	/// an enum because the finish list belongs to the game, not to Backfire: the library knows the
	/// shader has a flake layer and a colour shift, it does not know which combinations that game
	/// decided to sell. Empty means "whatever the car was authored with".
	/// </summary>
	public string PaintFinish { get; set; } = "";

	/// <summary>Installed game-authored parts (<see cref="CustomCarPart"/>), as resource paths.</summary>
	public List<string> CustomParts { get; set; } = new();

	public string ToJson() => Json.Serialize( this );

	public static CarConfig FromJson( string json )
		=> string.IsNullOrWhiteSpace( json ) ? null : Json.Deserialize<CarConfig>( json );

	/// <summary>Snapshot a car's current setup.</summary>
	public static CarConfig Capture( Car car )
	{
		var cfg = new CarConfig();
		if ( !car.IsValid() )
			return cfg;

		var parts = car.GetComponent<CarParts>();
		if ( parts is not null )
		{
			cfg.Parts[nameof( parts.AirIntake )] = parts.AirIntake.ToString();
			cfg.Parts[nameof( parts.Exhaust )] = parts.Exhaust.ToString();
			cfg.Parts[nameof( parts.Camshaft )] = parts.Camshaft.ToString();
			cfg.Parts[nameof( parts.Ecu )] = parts.Ecu.ToString();
			cfg.Parts[nameof( parts.Turbo )] = parts.Turbo.ToString();
			cfg.Parts[nameof( parts.BrakePads )] = parts.BrakePads.ToString();
			cfg.Parts[nameof( parts.BrakeRotors )] = parts.BrakeRotors.ToString();
			cfg.Parts[nameof( parts.BrakeBiasController )] = parts.BrakeBiasController.ToString();
			cfg.Parts[nameof( parts.Clutch )] = parts.Clutch.ToString();
			cfg.Parts[nameof( parts.Gearbox )] = parts.Gearbox.ToString();
			cfg.Parts[nameof( parts.Flywheel )] = parts.Flywheel.ToString();
			cfg.Parts[nameof( parts.Differential )] = parts.Differential.ToString();
			cfg.Parts[nameof( parts.Springs )] = parts.Springs.ToString();
			cfg.Parts[nameof( parts.Dampers )] = parts.Dampers.ToString();
			cfg.Parts[nameof( parts.SwayBars )] = parts.SwayBars.ToString();
			cfg.Parts[nameof( parts.WeightReduction )] = parts.WeightReduction.ToString();
			cfg.Parts[nameof( parts.Tires )] = parts.Tires.ToString();
			cfg.Parts[nameof( parts.TireWidth )] = parts.TireWidth.ToString();
			cfg.Parts[nameof( parts.FrontAero )] = parts.FrontAero.ToString();
			cfg.Parts[nameof( parts.RearAero )] = parts.RearAero.ToString();
		}

		var tuning = car.GetComponent<CarTuning>();
		if ( tuning is not null )
		{
			cfg.Tuning[nameof( tuning.EngineTunePercent )] = tuning.EngineTunePercent;
			cfg.Tuning[nameof( tuning.BoostPercent )] = tuning.BoostPercent;
			cfg.Tuning[nameof( tuning.SpoolPercent )] = tuning.SpoolPercent;
			cfg.Tuning[nameof( tuning.BrakeBiasPercent )] = tuning.BrakeBiasPercent;
			cfg.Tuning[nameof( tuning.SpringStiffnessPercent )] = tuning.SpringStiffnessPercent;
			cfg.Tuning[nameof( tuning.SteerAnglePercent )] = tuning.SteerAnglePercent;
			cfg.Tuning[nameof( tuning.DamperPercent )] = tuning.DamperPercent;
			cfg.Tuning[nameof( tuning.AntiRollPercent )] = tuning.AntiRollPercent;
			cfg.Tuning[nameof( tuning.AccelLockPercent )] = tuning.AccelLockPercent;
			cfg.Tuning[nameof( tuning.DecelLockPercent )] = tuning.DecelLockPercent;
			cfg.Tuning[nameof( tuning.FinalDrivePercent )] = tuning.FinalDrivePercent;
			cfg.Tuning[nameof( tuning.OverdriveSpacingPercent )] = tuning.OverdriveSpacingPercent;
			cfg.Tuning[nameof( tuning.FrontAeroAngle )] = tuning.FrontAeroAngle;
			cfg.Tuning[nameof( tuning.RearAeroAngle )] = tuning.RearAeroAngle;
			cfg.Tuning[nameof( tuning.TirePressure )] = tuning.TirePressure;
		}

		var custom = car.GetComponent<CarCustomParts>();
		if ( custom is not null )
		{
			foreach ( var part in custom.Installed )
			{
				if ( part is not null )
					cfg.CustomParts.Add( part.ResourcePath );
			}
		}

		var body = car.GetComponent<ModelRenderer>();
		if ( body is not null )
			cfg.Paint = body.Tint;

		// The finish is the GAME's vocabulary, so it is fetched through a hook rather than read off
		// the renderer - see Backfire.PaintFinishReader.
		cfg.PaintFinish = Backfire.PaintFinishReader?.Invoke( car ) ?? "";

		return cfg;
	}

	/// <summary>
	/// Write this setup onto a car and make it real (<see cref="CarTuning.Apply"/>). Unknown or
	/// misspelled entries are skipped silently - an old save on a newer build applies what it can.
	/// </summary>
	public void ApplyTo( Car car )
	{
		if ( !car.IsValid() )
			return;

		var parts = car.GetComponent<CarParts>();
		if ( parts is not null && Parts is not null )
		{
			parts.AirIntake = GetPart( nameof( parts.AirIntake ), parts.AirIntake );
			parts.Exhaust = GetPart( nameof( parts.Exhaust ), parts.Exhaust );
			parts.Camshaft = GetPart( nameof( parts.Camshaft ), parts.Camshaft );
			parts.Ecu = GetPart( nameof( parts.Ecu ), parts.Ecu );
			parts.Turbo = GetPart( nameof( parts.Turbo ), parts.Turbo );
			parts.BrakePads = GetPart( nameof( parts.BrakePads ), parts.BrakePads );
			parts.BrakeRotors = GetPart( nameof( parts.BrakeRotors ), parts.BrakeRotors );
			parts.BrakeBiasController = GetPart( nameof( parts.BrakeBiasController ), parts.BrakeBiasController );
			parts.Clutch = GetPart( nameof( parts.Clutch ), parts.Clutch );
			parts.Gearbox = GetPart( nameof( parts.Gearbox ), parts.Gearbox );
			parts.Flywheel = GetPart( nameof( parts.Flywheel ), parts.Flywheel );
			parts.Differential = GetPart( nameof( parts.Differential ), parts.Differential );
			parts.Springs = GetPart( nameof( parts.Springs ), parts.Springs );
			parts.Dampers = GetPart( nameof( parts.Dampers ), parts.Dampers );
			parts.SwayBars = GetPart( nameof( parts.SwayBars ), parts.SwayBars );
			parts.WeightReduction = GetPart( nameof( parts.WeightReduction ), parts.WeightReduction );
			parts.Tires = GetPart( nameof( parts.Tires ), parts.Tires );
			parts.TireWidth = GetPart( nameof( parts.TireWidth ), parts.TireWidth );
			parts.FrontAero = GetPart( nameof( parts.FrontAero ), parts.FrontAero );
			parts.RearAero = GetPart( nameof( parts.RearAero ), parts.RearAero );
		}

		var tuning = car.GetComponent<CarTuning>();
		if ( tuning is not null && Tuning is not null )
		{
			tuning.EngineTunePercent = GetTune( nameof( tuning.EngineTunePercent ), tuning.EngineTunePercent );
			tuning.BoostPercent = GetTune( nameof( tuning.BoostPercent ), tuning.BoostPercent );
			tuning.SpoolPercent = GetTune( nameof( tuning.SpoolPercent ), tuning.SpoolPercent );
			tuning.BrakeBiasPercent = GetTune( nameof( tuning.BrakeBiasPercent ), tuning.BrakeBiasPercent );
			tuning.SpringStiffnessPercent = GetTune( nameof( tuning.SpringStiffnessPercent ), tuning.SpringStiffnessPercent );
			tuning.SteerAnglePercent = GetTune( nameof( tuning.SteerAnglePercent ), tuning.SteerAnglePercent );
			tuning.DamperPercent = GetTune( nameof( tuning.DamperPercent ), tuning.DamperPercent );
			tuning.AntiRollPercent = GetTune( nameof( tuning.AntiRollPercent ), tuning.AntiRollPercent );
			tuning.AccelLockPercent = GetTune( nameof( tuning.AccelLockPercent ), tuning.AccelLockPercent );
			tuning.DecelLockPercent = GetTune( nameof( tuning.DecelLockPercent ), tuning.DecelLockPercent );
			tuning.FinalDrivePercent = GetTune( nameof( tuning.FinalDrivePercent ), tuning.FinalDrivePercent );
			tuning.OverdriveSpacingPercent = GetTune( nameof( tuning.OverdriveSpacingPercent ), tuning.OverdriveSpacingPercent );
			tuning.FrontAeroAngle = GetTune( nameof( tuning.FrontAeroAngle ), tuning.FrontAeroAngle );
			tuning.RearAeroAngle = GetTune( nameof( tuning.RearAeroAngle ), tuning.RearAeroAngle );
			tuning.TirePressure = GetTune( nameof( tuning.TirePressure ), tuning.TirePressure );

			tuning.Apply();
		}

		var custom = car.GetComponent<CarCustomParts>();
		if ( custom is not null && CustomParts is not null )
		{
			// Replace the loadout wholesale with the saved one - direct installs, no economy asks.
			foreach ( var slot in custom.Installed.Where( p => p is not null ).Select( p => p.Slot ).Distinct().ToList() )
				custom.Remove( slot );

			foreach ( var path in CustomParts )
			{
				var part = ResourceLibrary.Get<CustomCarPart>( path );
				if ( part is not null )
					custom.Install( part );
			}
		}

		var body = car.GetComponent<ModelRenderer>();
		if ( body is not null )
			body.Tint = Paint;

		if ( !string.IsNullOrWhiteSpace( PaintFinish ) )
			Backfire.PaintFinishWriter?.Invoke( car, PaintFinish );
	}

	T GetPart<T>( string slot, T fallback ) where T : struct, Enum
		=> Parts.TryGetValue( slot, out var name ) && Enum.TryParse<T>( name, out var v ) ? v : fallback;

	float GetTune( string key, float fallback )
		=> Tuning.TryGetValue( key, out var v ) ? v : fallback;
}
