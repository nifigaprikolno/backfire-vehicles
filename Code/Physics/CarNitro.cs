using System;
using Sandbox;

/// <summary>
/// Nitro, lifted out of <see cref="Car"/> into its own component: the bottle, the action, the force and the
/// recharge all live here, and a car without this component simply has no nitro - no charge, no FX, no
/// camera shake, nothing that has to be switched off somewhere else. That is the point of the split: nitro
/// is a bolt-on a project opts into, not a corner of the car's physics that everything else has to know
/// about.
///
/// It is still driven from the car's own fixed step (<see cref="Car"/> calls <see cref="TickPhysics"/> at
/// the exact spot the old UpdateNitro ran at), so the force lands in the same place in the step regardless
/// of component order. Nothing else about the physics changed.
///
/// Config moved off the car: NitroForce, NitroDrainRate, NitroRechargeRate, MaxNitroCharge,
/// NitroPerStylePoint, NitroRechargeDelay, NitroAction. Cars that had them serialized get them from the
/// prefab/scene as properties of THIS component now.
/// </summary>
[Title( "Car Nitro" )]
[Category( "Physics" )]
[Icon( "bolt" )]
public sealed class CarNitro : Component
{
	/// <summary>The car this bottle feeds. Left empty, the <see cref="Car"/> on this object.</summary>
	[Property] public Car Car { get; set; }

	/// <summary>Input action that fires it. Empty string = this car has no nitro button at all.</summary>
	[Property, Group( "Nitro" )] public string Action { get; set; } = "Nitro";

	[Property, Group( "Nitro" )] public float Force { get; set; } = 100f;
	[Property, Group( "Nitro" )] public float DrainRate { get; set; } = 0.5f;

	/// <summary>
	/// PASSIVE refill per second - the floor, not the path. It exists because a clean circuit race has
	/// almost no style to earn: there is no traffic to skim, drifting costs lap time, and deliberately
	/// backing off to sit in a slipstream to farm boost is a loop that eats itself. So idle regen stays,
	/// but slow: style is meant to be the fast way, this is the guarantee that nitro exists at all.
	///
	/// It fills to 1.0 ONLY. Everything above that is overcharge and has to be earned - see
	/// <see cref="MaxCharge"/>.
	/// </summary>
	[Property, Group( "Nitro" )] public float RechargeRate { get; set; } = 0.045f;

	/// <summary>
	/// OVERCHARGE ceiling, in tanks. The bottle holds 1.0 from idle regen; style banked while it is
	/// already full expands it toward this instead of being thrown away - hold your boost and keep
	/// driving well and you end up with a double reserve, spend it early and you run on the base tank.
	/// The Underground 2 idea: the reward for not using nitro is more nitro.
	/// </summary>
	[Property, Group( "Nitro" ), Range( 1f, 3f )] public float MaxCharge { get; set; } = 2f;

	/// <summary>Tanks of nitro per style point. 0.0004 makes a 500-point drift worth a fifth of a bottle.</summary>
	[Property, Group( "Nitro" )] public float PerStylePoint { get; set; } = 0.0004f;

	/// <summary>SUPERSEDED - drifting now pays nitro through the style system like every other trick
	/// (see <see cref="PerStylePoint"/>), so it is no longer a special case here. Left in place so
	/// serialized scenes keep loading; nothing reads it.</summary>
	[Property, Group( "Nitro" ), Hide] public float DriftGainRate { get; set; } = 0.15f;

	/// <summary>Seconds after letting off nitro before the tank starts refilling again - stops
	/// tap-tap-tap nitro use from recharging almost as fast as it drains.</summary>
	[Property, Group( "Nitro" )] public float RechargeDelay { get; set; } = 4f;

	/// <summary>Current charge, 0 - <see cref="MaxCharge"/>. Starts full so a fresh car can boost once.</summary>
	public float Charge { get; private set; } = 1f;

	/// <summary>True while it is actually firing (held with charge left) - drives camera shake and FX.</summary>
	public bool IsFiring { get; private set; }

	/// <summary>True while the button (or an AI) is asking for it, firing or not.</summary>
	public bool Held { get; private set; }

	bool aiHeld;
	float sinceReleased = 999f;

	protected override void OnAwake()
	{
		Car ??= GetComponent<Car>();
	}

	/// <summary>An AI driver's boost request - the same flag a human's button sets, so AI boost goes through
	/// the identical force, drain and FX path (see Car.SetAiInput).</summary>
	public void SetAiHeld( bool held ) => aiHeld = held;

	/// <summary>
	/// Style pays in nitro, and past a full bottle it pays in OVERCHARGE - the tank grows toward
	/// <see cref="MaxCharge"/> instead of the gain being discarded. Called through Car.AddStyleNitro for
	/// every award, so a drift, a near miss and a clean overtake all feed the same bottle.
	/// </summary>
	public void AddStylePoints( int points )
	{
		if ( points <= 0 || PerStylePoint <= 0f )
			return;

		Charge = MathF.Min( MathF.Max( 1f, MaxCharge ), Charge + points * PerStylePoint );
	}

	/// <summary>
	/// One fixed step of nitro, called from <see cref="Car"/>'s own OnFixedUpdate where this used to live.
	/// Reads the button itself, so the car's input code no longer carries a nitro flag at all.
	/// </summary>
	public void TickPhysics()
	{
		if ( Car is null || !Car.IsValid() || ( !Car.IsPlayerControlled && !Car.IsAiControlled ) )
		{
			Held = false;
			IsFiring = false;
			return;
		}

		Held = Car.IsAiControlled
			? aiHeld
			: !string.IsNullOrEmpty( Action ) && Input.Down( Action );

		IsFiring = Held && Charge > 0.02f;

		if ( IsFiring )
		{
			Car.Rigidbody.ApplyForce( Car.WorldRotation.Forward * Force * Car.ReferenceMass );
			Charge = MathF.Max( 0f, Charge - DrainRate * Time.Delta );
			sinceReleased = 0f;
		}
		else
		{
			// Idle regen waits out RechargeDelay after the LAST time nitro was actually firing, so
			// tapping it on and off doesn't refill nearly as fast as it drains. Capped at ONE tank:
			// passive fills the bottle, only style overcharges it (see AddStylePoints).
			sinceReleased += Time.Delta;

			if ( sinceReleased >= RechargeDelay && Charge < 1f )
				Charge = MathF.Min( 1f, Charge + RechargeRate * Time.Delta );
		}
	}
}
