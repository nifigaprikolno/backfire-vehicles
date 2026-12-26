using System;
using Sandbox;

/// <summary>
/// The headlight flash, and the challenge it carries.
///
/// Two jobs that belong together because they are the same gesture seen from two sides. Holding the
/// headlight key puts the car on main beam; two quick taps is a FLASH, which in street-racing shorthand
/// means "race?" - and, answered with a flash, "you're on". Both sides of a duel use this same
/// component and the same signal: a bot proposing a race calls <see cref="Flash"/>, a player proposing
/// one double-taps, and each reads the other through <see cref="FlashedWithin"/>.
///
/// Deliberately knows nothing about duels. It publishes a timestamped gesture and drives the lamps;
/// what a flash MEANS is decided by whatever is watching. That is what lets the same code serve a
/// local player, a bot, and - since the state lives on the car rather than in an input handler - a
/// networked racer whose inputs this machine never sees.
/// </summary>
[Title( "Car Challenge Signal" )]
[Category( "Physics" )]
[Icon( "flash_on" )]
public sealed class CarChallengeSignal : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>Longest gap between two taps that still counts as one flash, seconds.</summary>
	[Property, Group( "Gesture" )] public float DoubleTapSeconds { get; set; } = 0.45f;

	/// <summary>Quiet time after a flash before another can be raised. Stops a held-down key or an
	/// excited triple tap reading as several separate challenges.</summary>
	[Property, Group( "Gesture" )] public float SignalCooldown { get; set; } = 1.5f;

	/// <summary>Lamp-on and lamp-off spans of a scripted flash, seconds - what a bot's flash looks like.
	/// A player's flash needs none of this: their taps drive the beams directly, which is exactly the
	/// look this is imitating.</summary>
	[Property, Group( "Gesture" )] public float PulseOn { get; set; } = 0.12f;

	[Property, Group( "Gesture" )] public float PulseOff { get; set; } = 0.1f;

	/// <summary>Hold main beam on. For cars nobody is steering - a bot cruising with its lights up.</summary>
	public bool HoldHighBeam { get; set; }

	/// <summary>When this car last flashed. Far in the past until it does.</summary>
	public float LastFlashTime { get; private set; } = -999f;

	/// <summary>Did this car flash within the last <paramref name="seconds"/>? The whole observable
	/// surface of the gesture - anything wanting to react to a challenge asks this.</summary>
	public bool FlashedWithin( float seconds ) => Time.Now - LastFlashTime <= seconds;

	/// <summary>Main beam right now, however it got there. Read by the duel HUD.</summary>
	public bool HighBeamOn { get; private set; }

	CarLights lights;

	float lastTap = -999f;
	float cooldown;

	int pulsesLeft;
	float pulseTimer;
	bool pulseLit;

	/// <summary>Flash the lamps and raise the challenge. What a bot calls when it wants a race, and
	/// what it calls again to accept one.</summary>
	public void Flash()
	{
		pulsesLeft = 2;
		pulseTimer = 0f;
		pulseLit = false;
		RaiseSignal();
	}

	void RaiseSignal()
	{
		if ( cooldown > 0f )
			return;

		cooldown = SignalCooldown;
		LastFlashTime = Time.Now;
	}

	protected override void OnUpdate()
	{
		cooldown = MathF.Max( 0f, cooldown - Time.Delta );

		lights ??= Components.Get<CarLights>();

		var beam = HoldHighBeam;

		// A scripted flash, for cars with nobody at the wheel. Runs on/off/on/off, one pulse per two
		// entries in pulsesLeft, and simply stops when it runs out.
		if ( pulsesLeft > 0 )
		{
			pulseTimer -= Time.Delta;
			if ( pulseTimer <= 0f )
			{
				pulseLit = !pulseLit;
				pulseTimer = pulseLit ? PulseOn : PulseOff;
				if ( !pulseLit )
					pulsesLeft--;
			}
			beam |= pulseLit;
		}

		// The player's own hands. Only for the car they are actually steering - a bot must never have
		// its beams driven by whatever the local player happens to be pressing.
		if ( Car.IsValid() && Car.IsPlayerControlled )
		{
			beam |= Input.Down( "Headlights" );

			if ( Input.Pressed( "Headlights" ) )
			{
				if ( Time.Now - lastTap <= DoubleTapSeconds )
				{
					RaiseSignal();
					lastTap = -999f;   // consumed: a third tap starts a fresh pair, not another flash
				}
				else
				{
					lastTap = Time.Now;
				}
			}
		}

		HighBeamOn = beam;
		if ( lights.IsValid() )
			lights.HighBeam = beam;
	}

	protected override void OnDisabled()
	{
		// Pool cars are recycled; a beam left up would be inherited by the next life.
		pulsesLeft = 0;
		HighBeamOn = false;
		if ( lights.IsValid() )
			lights.HighBeam = false;
	}
}
