using System.Collections.Generic;
using Sandbox;

/// <summary>
/// The control surface a <see cref="TrafficCar"/> route navigator needs from whatever drives the
/// physical car along the route. Two implementations exist so they can be A/B compared:
/// <see cref="TrafficPathDriver"/> (the current Stanley cross-track tracker) and the legacy
/// <see cref="CarAIDriver"/> (pure-pursuit + governor, kept for debugging/reference).
/// </summary>
public interface ITrafficDriver
{
	/// <summary>Feed/replace the point-list route the car should follow (world space).</summary>
	void SetExternalRoute( List<Vector3> points );

	/// <summary>Route points still ahead of the car - the navigator tops it up before it runs dry.</summary>
	int RouteRemaining { get; }

	/// <summary>Take the car out of service the same way a disabling hit would (park it).</summary>
	void Disable();

	/// <summary>True once a hard hit has permanently taken this car out of service.</summary>
	bool IsDisabledByImpact { get; }

	/// <summary>Put a retired car back into service. The traffic pool is a FIXED set of rigs that
	/// get moved around the city rather than destroyed and rebuilt, so every state a crash left
	/// behind has to be cleared here.</summary>
	void Revive();

	// --- live introspection for the traffic debug overlay / [TrafDbg] logging ---
	Vector3 DebugAim { get; }
	float DebugGovernedLimit { get; }
	float DebugAimStep { get; }
	int DebugNavIndex { get; }
	bool DebugRecovering { get; }
}
