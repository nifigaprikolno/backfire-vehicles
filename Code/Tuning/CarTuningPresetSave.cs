using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sandbox;

/// <summary>
/// Persists a custom tuning preset slot (<see cref="TuneSetup"/>) per vehicle ID in
/// <see cref="FileSystem.Data"/>. Loaded lazily once into memory and written on save.
/// </summary>
public static class CarTuningPresetSave
{
	const string SaveFile = "tuning_presets_custom.json";

	static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = true,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	};

	static Dictionary<string, TuneSetup> slots;

	static Dictionary<string, TuneSetup> Slots
	{
		get
		{
			if ( slots is not null )
				return slots;

			if ( !FileSystem.Data.FileExists( SaveFile ) )
			{
				slots = new();
				return slots;
			}

			try
			{
				slots = JsonSerializer.Deserialize<Dictionary<string, TuneSetup>>(
					FileSystem.Data.ReadAllText( SaveFile ), JsonOptions ) ?? new();
			}
			catch ( Exception e )
			{
				Log.Warning( $"[Backfire] custom preset slots could not be read: {e.Message}" );
				slots = new();
			}

			return slots;
		}
	}

	/// <summary>This car's saved custom setup, or null if nothing has been saved for it yet.</summary>
	public static TuneSetup TryGet( string carId )
	{
		if ( string.IsNullOrEmpty( carId ) )
			return null;

		return Slots.TryGetValue( carId, out var setup ) ? setup : null;
	}

	/// <summary>Overwrite (or create) this car's custom slot and persist immediately.</summary>
	public static void Set( string carId, TuneSetup setup )
	{
		if ( string.IsNullOrEmpty( carId ) || setup is null )
			return;

		Slots[carId] = setup;

		try
		{
			FileSystem.Data.WriteAllText( SaveFile, JsonSerializer.Serialize( Slots, JsonOptions ) );
		}
		catch ( Exception e )
		{
			Log.Warning( $"[Backfire] custom preset slots could not be written: {e.Message}" );
		}
	}
}
