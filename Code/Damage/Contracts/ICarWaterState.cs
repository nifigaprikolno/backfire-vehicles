using Sandbox;

/// <summary>
/// Optional read-only water exposure contract implemented by a host water/puddle component
/// on a vehicle. Consumed by <see cref="CarDamage"/>, <see cref="CarCondition"/>,
/// <see cref="CarWipers"/>, and <see cref="CarGlassBehind"/> when present.
/// </summary>
public interface ICarWaterState : IValid
{
	/// <summary>Transient splash intensity hitting the windscreen (0..1).</summary>
	float SplashBurst { get; }

	/// <summary>Horizontal side bias of the splash (-1 left .. +1 right).</summary>
	float SplashSide { get; }

	/// <summary>Seconds elapsed since the last splash burst.</summary>
	float SplashElapsed { get; }

	/// <summary>Lingering windscreen wetness hold after a splash (0..1).</summary>
	float WindscreenWetHold { get; }

	/// <summary>Normalized road puddle exposure under the car (0..1).</summary>
	float PuddleDepth { get; }

	/// <summary>Normalized deep-water submersion above wade depth (0..1; 0 when not wading).</summary>
	float SubmersionFraction { get; }

	/// <summary>True when the engine is flooded, hydrolocked, or stalled by water.</summary>
	bool IsEngineDisabled => false;

	/// <summary>True when the water component owns per-wheel <see cref="CarAxle.ExternalGrip"/> scaling.</summary>
	bool ManagesWheelGrip => false;

	/// <summary>Optional reset hook invoked when restoring a vehicle damage snapshot.</summary>
	void Reset() { }
}
