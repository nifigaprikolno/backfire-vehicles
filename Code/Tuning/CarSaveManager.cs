using System;
using System.Linq;
using Sandbox;

/// <summary>
/// Persists the player's <see cref="CarConfig"/> setup between sessions via <see cref="FileSystem.Data"/>.
/// Subscribes to <see cref="Backfire.PartInstalled"/>, <see cref="Backfire.RaceFinished"/>, and
/// <see cref="Backfire.CarSwapped"/> so changes are saved automatically at natural decision points.
/// </summary>
[Title( "Car Save Manager" )]
[Category( "Vehicles" )]
[Icon( "save" )]
public sealed class CarSaveManager : Component
{
	/// <summary>File under FileSystem.Data storing the serialized setup.</summary>
	[Property] public string SaveFile { get; set; } = "car_setup.json";

	/// <summary>Load the stored setup onto the car when the scene starts.</summary>
	[Property] public bool LoadOnStart { get; set; } = true;

	[Property, Group( "Debug" )] public bool LogSaves { get; set; } = true;

	Car car;

	Car Target
	{
		get
		{
			if ( !car.IsValid() )
			{
				car = Scene.GetAllComponents<Car>().FirstOrDefault( c => c.IsPlayerControlled && !c.IsAiControlled )
					?? Scene.GetAllComponents<Car>().FirstOrDefault( c => !c.IsAiControlled );
			}

			return car;
		}
	}

	protected override void OnEnabled()
	{
		Backfire.PartInstalled += OnPartInstalled;
		Backfire.RaceFinished += OnRaceFinished;
		Backfire.CarSwapped += OnCarSwapped;
	}

	protected override void OnDisabled()
	{
		Backfire.PartInstalled -= OnPartInstalled;
		Backfire.RaceFinished -= OnRaceFinished;
		Backfire.CarSwapped -= OnCarSwapped;
	}

	protected override void OnStart()
	{
		if ( LoadOnStart )
			Load();
	}

	void OnPartInstalled( Car c, string slot, string tier ) => Save( $"part {slot}={tier}" );
	void OnRaceFinished( RaceManager rm ) => Save( "race finished" );

	void OnCarSwapped( Car oldCar, Car newCar )
	{
		car = newCar;
		Save( "car swapped" );
	}

	/// <summary>Trigger a save on garage transitions or UI confirmations.</summary>
	public void SaveGarageState( string reason ) => Save( reason );

	public void Save( string reason = "manual" )
	{
		var target = Target;
		if ( !target.IsValid() )
			return;

		try
		{
			FileSystem.Data.WriteAllText( SaveFile, CarConfig.Capture( target ).ToJson() );

			if ( LogSaves )
				Log.Info( $"[Backfire] car setup written ({reason})" );
		}
		catch ( Exception e )
		{
			Log.Warning( $"[Backfire] could not write {SaveFile}: {e.Message}" );
		}
	}

	public void Load()
	{
		var target = Target;
		if ( !target.IsValid() || !FileSystem.Data.FileExists( SaveFile ) )
			return;

		try
		{
			var cfg = CarConfig.FromJson( FileSystem.Data.ReadAllText( SaveFile ) );
			cfg?.ApplyTo( target );

			if ( LogSaves )
				Log.Info( "[Backfire] car setup restored" );
		}
		catch ( Exception e )
		{
			Log.Warning( $"[Backfire] could not read {SaveFile}: {e.Message}" );
		}
	}
}
