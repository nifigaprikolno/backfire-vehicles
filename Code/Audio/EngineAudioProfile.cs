using System;
using Sandbox;

/// <summary>
/// An engine's voice, as an asset.
///
/// The old sound component carried forty-odd fields on every car and none of them could be shared,
/// so two cars with the same engine were two hand-tuned copies that drifted apart. Here the engine
/// is the thing being described - cylinders, firing pattern, the tracts it breathes through - and a
/// car simply points at one. Retune the profile and every car running that engine changes with it.
///
/// The numbers are physical rather than mixer-shaped on purpose: a firing pattern and a pipe
/// resonance are things you can reason about and look up, where "engine layer 3 volume" is only
/// meaningful to whoever set it.
/// </summary>
// [AssetType] with a SEVEN-CHARACTER extension, and that length is load-bearing.
//
// This was `engineaudio` - eleven characters - and the engine silently refuses anything over seven:
// the resource still RESOLVES (non-null, so the "no profile loaded" warning in CarSound never fired)
// but comes back EMPTY, every value at its class default. Measured on the live car: the synth ran
// OutputGain 2.2 / IntakeGain 0.3 / IntakeResonanceHz 430 where the asset says 3.655 / 0.14 / 890 -
// the golf profile had never been applied to anything, and editing the file changed nothing. The
// `.meta` GUID survives a rename, so references keep resolving. Keep this under eight characters.
[AssetType( Name = "Engine Audio Profile", Extension = "engaud", Category = "Audio" )]
[Icon( "graphic_eq" )]
public sealed class EngineAudioProfile : GameResource
{
	/// <summary>Number of cylinders. With the stroke count this sets the firing rate: rpm/60 x cylinders/2 for a four-stroke.</summary>
	[Property, Group( "Engine" ), Range( 1, 16 )] public int Cylinders { get; set; } = 4;

	/// <summary>Four-stroke fires each cylinder once per two revolutions; a two-stroke fires every revolution.</summary>
	[Property, Group( "Engine" )] public bool TwoStroke { get; set; } = false;

	/// <summary>
	/// Crank angles at which each cylinder fires, degrees. Leave empty for evenly spaced firing.
	///
	/// This is where an engine gets its identity. An even inline-four fires every 180 degrees and
	/// sounds like a sewing machine; a cross-plane V8's bank pairing is uneven, and that unevenness
	/// IS the burble; a 90-degree V-twin fires twice in quick succession and then waits, which is
	/// why nothing else sounds like one. Same code, different numbers.
	/// </summary>
	[Property, Group( "Engine" )] public float[] FiringAngles { get; set; } = Array.Empty<float>();

	/// <summary>
	/// Length of one combustion pulse in CRANK DEGREES - not in seconds, because burning a charge
	/// takes a slice of the cycle rather than a slice of the clock. Short is a hard crack, long is a
	/// soft thump.
	/// </summary>
	[Property, Group( "Engine" ), Range( 10f, 140f )] public float PulseDegrees { get; set; } = 60f;

	/// <summary>How much of each pulse is noise rather than a clean impulse. Real combustion is mostly noise.</summary>
	[Property, Group( "Engine" ), Range( 0f, 1f )] public float PulseNoise { get; set; } = 0.72f;

	/// <summary>Bandwidth of the combustion noise. Low is a muscular thump, high is a raspy crack.</summary>
	[Property, Group( "Engine" ), Range( 0.02f, 1f )] public float PulseBrightness { get; set; } = 0.35f;

	/// <summary>
	/// How unequal the cylinders are, in strength and timing. Zero is a machine that does not exist -
	/// perfectly identical pulses read as a synthesizer. A few percent is what makes it sound built.
	/// </summary>
	[Property, Group( "Engine" ), Range( 0f, 0.4f )] public float CylinderVariance { get; set; } = 0.07f;

	/// <summary>Cycle-to-cycle variation of each burn, strength and timing. Real engines measure 0.04-0.2; zero repeats every cycle exactly, which is what reads as synthetic.</summary>
	[Property, Group( "Engine" ), Range( 0f, 0.5f )] public float CombustionVariance { get; set; } = 0.12f;

	/// <summary>CombustionVariance multiplier near idle, easing to 1 by 3000 rpm - recordings scatter about twice as much at 1750 as from 3000 up.</summary>
	[Property, Group( "Engine" ), Range( 1f, 3f )] public float IdleCombustionScale { get; set; } = 2.3f;

	/// <summary>Spread of exhaust runner lengths as travel time, ms. Makes the cylinders sound unalike, more so at high revs - the half-order growl of a real engine.</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 4f )] public float RunnerSpreadMs { get; set; } = 1.5f;

	/// <summary>How far the noise and tract bandwidths follow engine speed (gas velocity). 0 = fixed in Hz.</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 1f )] public float FlowTracking { get; set; } = 0.8f;

	/// <summary>Sharpening of the exhaust pulse when driven hard (rpm x load) - flattens the spectrum towards the redline, as a real pipe does.</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 4f )] public float WaveSteepening { get; set; } = 3f;

	/// <summary>Fuel burnt just to keep the engine turning - the reason an idling car is audible at all.</summary>
	[Property, Group( "Engine" ), Range( 0f, 0.5f )] public float IdleLoad { get; set; } = 0.08f;

	/// <summary>
	/// Fraction of cylinders that still fire while the rev limiter interrupts, 0-1. Low is a hard
	/// spitty limiter, high is one that just flattens off. Never 0 - it is the MIX of firing and
	/// missing cylinders that makes the bounce ragged, and the missed charge lights in the exhaust.
	/// </summary>
	[Property, Group( "Engine" ), Range( 0.1f, 1f )] public float LimiterFireFraction { get; set; } = 0.55f;

	/// <summary>Pops per second while bouncing off the rev limiter.</summary>
	[Property, Group( "Afterfire" ), Range( 0f, 40f )] public float LimiterPopRate { get; set; } = 12f;

	/// <summary>Pops per second with the pipe full of fuel. How much fuel there is comes from the car (CarSound.BackfireTendency).</summary>
	[Property, Group( "Afterfire" ), Range( 0f, 60f )] public float AfterfireRate { get; set; } = 25f;

	/// <summary>Size of a pop against a normal firing.</summary>
	[Property, Group( "Afterfire" ), Range( 0f, 2f )] public float AfterfireGain { get; set; } = 1f;

	/// <summary>Bandwidth of the pop's crack. Low is a dull thud, high a sharp gunshot.</summary>
	[Property, Group( "Afterfire" ), Range( 0.05f, 1f )] public float AfterfireBrightness { get; set; } = 0.7f;

	/// <summary>Same seed, same engine, every run - so a car does not sound different each time it spawns.</summary>
	[Property, Group( "Engine" )] public int Seed { get; set; } = 20260817;

	/// <summary>Resonance of the exhaust tract, Hz. A long saloon pipe sits near 60, a short straight-through near 110. This sets the TIMBRE; the firing rate sets the pitch, and keeping those two independent is what stops the engine sounding pitch-shifted.</summary>
	[Property, Group( "Exhaust" ), Range( 30f, 200f )] public float ExhaustResonanceHz { get; set; } = 78f;

	/// <summary>
	/// Energy surviving one round trip of the pipe. This is the reflection coefficient of an OPEN
	/// end, so keep it low - a real tailpipe radiates most of its energy into the street rather than
	/// sending it back. Near 0.9 models a closed tube, and a closed tube driven by combustion pulses
	/// is a tin can.
	/// </summary>
	[Property, Group( "Exhaust" ), Range( 0f, 0.97f )] public float ExhaustFeedback { get; set; } = 0.42f;

	/// <summary>
	/// How much of each pulse reaches the listener without going round the pipe, 0-1. This is what
	/// makes the exhaust bark instead of boom: with none of it, every sound the engine makes has
	/// been through the resonator, which is what listening from inside a can means.
	/// </summary>
	[Property, Group( "Exhaust" ), Range( 0f, 1f )] public float ExhaustDirect { get; set; } = 0.5f;

	/// <summary>High-frequency loss per round trip. High is dull and boomy, low is raspy.</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 0.95f )] public float ExhaustDamping { get; set; } = 0.5f;

	[Property, Group( "Exhaust" ), Range( 0f, 2f )] public float ExhaustGain { get; set; } = 1.5f;

	/// <summary>
	/// Muffler resonance, as a fraction of the pipe's. 0 turns the second cavity off and leaves a
	/// single delay line - which is what "tinny" is: one line combs the spectrum at exact multiples
	/// of one frequency, and that regularity is heard as sheet metal. A second cavity on a different
	/// length interleaves its own comb with the first and breaks the pattern. Avoid neat ratios like
	/// 0.5, which share peaks with the pipe instead of filling its gaps.
	/// </summary>
	[Property, Group( "Exhaust" ), Range( 0f, 1.2f )] public float MufflerRatio { get; set; } = 0.63f;

	[Property, Group( "Exhaust" ), Range( 0f, 1f )] public float MufflerMix { get; set; } = 0.55f;
	[Property, Group( "Exhaust" ), Range( 0f, 0.95f )] public float MufflerFeedback { get; set; } = 0.35f;
	[Property, Group( "Exhaust" ), Range( 0f, 0.99f )] public float MufflerDamping { get; set; } = 0.6f;

	/// <summary>Phase diffusion in the exhaust path - smears the comb without moving its energy, softening whatever metallic edge survives the second cavity.</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 0.9f )] public float ExhaustDiffusion { get; set; } = 0.4f;

	/// <summary>
	/// Which exhaust bank each cylinder feeds, 0 or 1, in the same order as FiringAngles. Empty is a
	/// single collector (an inline engine). A V engine's two manifolds each hear only their own bank,
	/// and on a cross-plane V8 that per-bank rhythm is uneven - which is the burble. See
	/// EngineSynthSettings.CylinderBanks for a worked V8.
	/// </summary>
	[Property, Group( "Exhaust" )] public int[] CylinderBanks { get; set; } = Array.Empty<int>();

	/// <summary>Second bank's pipe length against the first's. At exactly 1 the banks sum back into one collector and the split does nothing.</summary>
	[Property, Group( "Exhaust" ), Range( 0.7f, 1.5f )] public float BankLengthRatio { get; set; } = 1.06f;

	/// <summary>Crossover between the banks: 0 true duals, ~0.15 an H-pipe (burble), 0.5 an X-pipe (smooth, raspy).</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 0.5f )] public float BankCoupling { get; set; } = 0.15f;

	/// <summary>Crank degrees for a pulse to reach its peak - the steep pressure rise after ignition. Shortens with load. 0 = instant step.</summary>
	[Property, Group( "Engine" ), Range( 0f, 40f )] public float PulseAttackDegrees { get; set; } = 12f;

	/// <summary>Resonance of the intake tract, Hz - a far shorter path than the exhaust, so far higher.</summary>
	[Property, Group( "Intake" ), Range( 100f, 1200f )] public float IntakeResonanceHz { get; set; } = 430f;

	/// <summary>
	/// How much of the intake excitation is noise rather than pulse. This decides whether the engine
	/// reads as a NOTE or as AIR: a fully noisy intake carries no rev information, so turning it up
	/// to make the engine audible only adds hiss.
	/// </summary>
	[Property, Group( "Intake" ), Range( 0f, 1f )] public float IntakeNoise { get; set; } = 0.35f;

	[Property, Group( "Intake" ), Range( 0f, 0.97f )] public float IntakeFeedback { get; set; } = 0.5f;
	[Property, Group( "Intake" ), Range( 0f, 0.95f )] public float IntakeDamping { get; set; } = 0.25f;
	[Property, Group( "Intake" ), Range( 0f, 2f )] public float IntakeGain { get; set; } = 0.3f;

	/// <summary>Bandwidth of the intake's noise. Low = induction roar, high = hiss. See EngineSynthSettings.IntakeBrightness.</summary>
	[Property, Group( "Intake" ), Range( 0.02f, 1f )] public float IntakeBrightness { get; set; } = 0.3f;

	/// <summary>Lower edge of the intake, Hz: keeps the firing fundamental in the exhaust so the two tracts do not cancel at high revs.</summary>
	[Property, Group( "Intake" ), Range( 0f, 800f )] public float IntakeHighpassHz { get; set; } = 250f;

	/// <summary>Valvetrain and accessories - the part of an engine present whether or not it is burning anything.</summary>
	[Property, Group( "Mechanical" ), Range( 0f, 1f )] public float MechanicalGain { get; set; } = 0.1f;

	/// <summary>Bandwidth of the valvetrain noise. Low = ticking rumble, high = hiss.</summary>
	[Property, Group( "Mechanical" ), Range( 0.02f, 1f )] public float MechanicalBrightness { get; set; } = 0.15f;

	/// <summary>Share of the valvetrain noise that comes as ticks on the valve events instead of a steady hiss.</summary>
	[Property, Group( "Mechanical" ), Range( 0f, 1f )] public float MechanicalTick { get; set; } = 0.08f;

	/// <summary>The engine block: the firing pulse train with no noise in it - the part that says "engine" at every camera and on every lift.</summary>
	[Property, Group( "Block" ), Range( 0f, 1f )] public float BodyGain { get; set; } = 0.25f;

	/// <summary>Upper edge of the block path in firing harmonics (tracks the revs).</summary>
	[Property, Group( "Block" ), Range( 0.5f, 8f )] public float BodyHarmonics { get; set; } = 3f;

	/// <summary>Pulse strength kept on a closed throttle at 7000 rpm (square root of revs below) - overrun pumping, so a lift does not leave only hiss.</summary>
	[Property, Group( "Block" ), Range( 0f, 0.6f )] public float OverrunLoad { get; set; } = 0.55f;

	/// <summary>Noise bandwidths on overrun against on throttle - a coasting engine is darker, not only quieter. 1 = no change.</summary>
	[Property, Group( "Block" ), Range( 0.3f, 1f )] public float OverrunBrightness { get; set; } = 0.45f;

	/// <summary>Extra cycle-to-cycle scatter on overrun, in multiples of CombustionVariance - the shut throttle's scraps of charge burn unevenly.</summary>
	[Property, Group( "Block" ), Range( 0f, 3f )] public float OverrunRoughness { get; set; } = 1.2f;

	[Property, Group( "Turbo" ), Range( 0f, 1f )] public float TurboGain { get; set; } = 0.12f;
	[Property, Group( "Turbo" )] public float TurboMinHz { get; set; } = 1800f;
	[Property, Group( "Turbo" )] public float TurboMaxHz { get; set; } = 7000f;

	/// <summary>Share of the compressor voice that is air rather than whine.</summary>
	[Property, Group( "Turbo" ), Range( 0f, 1f )] public float TurboHiss { get; set; } = 0.12f;

	/// <summary>How much whine is left with the throttle shut - the compressor sings while it is loaded.</summary>
	[Property, Group( "Turbo" ), Range( 0f, 1f )] public float TurboOffThrottle { get; set; } = 0.35f;

	/// <summary>How much the whine and the air pulse with the exhaust that drives the turbine. 0 is a steady tone - a fan.</summary>
	[Property, Group( "Turbo" ), Range( 0f, 1f )] public float TurboPulseModulation { get; set; } = 0.35f;

	/// <summary>
	/// Cutoff of the radiation filter, as a one-pole coefficient. Stands in for how poorly a pipe
	/// mouth radiates treble and how quickly air absorbs it: low is a distant, muffled car, high is
	/// standing at the tailpipe.
	/// </summary>
	[Property, Group( "Output" ), Range( 0.05f, 1f )] public float RadiationBrightness { get; set; } = 0.45f;

	/// <summary>In the cabin: upper edge of the exhaust coming through the floor and rear bulkhead, Hz. Thin steel and little insulation - an old hatch - sits higher.</summary>
	[Property, Group( "Cabin" ), Range( 100f, 3000f )] public float CabinExhaustHz { get; set; } = 450f;

	/// <summary>In the cabin: upper edge of the intake, valvetrain and turbo coming through the firewall, Hz.</summary>
	[Property, Group( "Cabin" ), Range( 200f, 5000f )] public float CabinFirewallHz { get; set; } = 1100f;

	/// <summary>The cabin's air cavity resonance, Hz - the boom of a closed car. Smaller cabin, higher.</summary>
	[Property, Group( "Cabin" ), Range( 50f, 200f )] public float CabinBoomHz { get; set; } = 100f;

	/// <summary>How strongly the cabin booms.</summary>
	[Property, Group( "Cabin" ), Range( 0f, 2f )] public float CabinBoom { get; set; } = 0.5f;

	/// <summary>Master level before saturation. Ranges past 2 because the voice is peaky by nature - a combustion pulse train has a high crest factor, so a healthy average level needs a gain that looks large.</summary>
	[Property, Group( "Output" ), Range( 0f, 4f )] public float OutputGain { get; set; } = 2.2f;

	/// <summary>Builds the DSP core's settings. The synth takes a plain object so it stays free of the asset system and can be run offline.</summary>
	public EngineSynthSettings ToSettings() => new()
	{
		Cylinders = Math.Clamp( Cylinders, 1, 16 ),
		CycleDegrees = TwoStroke ? 360f : 720f,
		FiringAngles = FiringAngles ?? Array.Empty<float>(),
		PulseDecayDegrees = PulseDegrees,
		PulseNoise = PulseNoise,
		PulseBrightness = PulseBrightness,
		CylinderVariance = CylinderVariance,
		CombustionVariance = CombustionVariance,
		IdleCombustionScale = IdleCombustionScale,
		RunnerSpreadMs = RunnerSpreadMs,
		FlowTracking = FlowTracking,
		WaveSteepening = WaveSteepening,
		IdleLoad = IdleLoad,
		LimiterFireFraction = LimiterFireFraction,
		LimiterPopRate = LimiterPopRate,
		AfterfireRate = AfterfireRate,
		AfterfireGain = AfterfireGain,
		AfterfireBrightness = AfterfireBrightness,
		Seed = Seed,
		ExhaustResonanceHz = ExhaustResonanceHz,
		ExhaustFeedback = ExhaustFeedback,
		ExhaustDirect = ExhaustDirect,
		ExhaustDamping = ExhaustDamping,
		ExhaustGain = ExhaustGain,
		MufflerRatio = MufflerRatio,
		MufflerMix = MufflerMix,
		MufflerFeedback = MufflerFeedback,
		MufflerDamping = MufflerDamping,
		ExhaustDiffusion = ExhaustDiffusion,
		CylinderBanks = CylinderBanks ?? Array.Empty<int>(),
		BankLengthRatio = BankLengthRatio,
		BankCoupling = BankCoupling,
		PulseAttackDegrees = PulseAttackDegrees,
		IntakeResonanceHz = IntakeResonanceHz,
		IntakeNoise = IntakeNoise,
		IntakeFeedback = IntakeFeedback,
		IntakeDamping = IntakeDamping,
		IntakeGain = IntakeGain,
		IntakeBrightness = IntakeBrightness,
		IntakeHighpassHz = IntakeHighpassHz,
		MechanicalGain = MechanicalGain,
		MechanicalBrightness = MechanicalBrightness,
		BodyGain = BodyGain,
		BodyHarmonics = BodyHarmonics,
		OverrunLoad = OverrunLoad,
		OverrunBrightness = OverrunBrightness,
		OverrunRoughness = OverrunRoughness,
		TurboGain = TurboGain,
		TurboMinHz = TurboMinHz,
		TurboMaxHz = TurboMaxHz,
		TurboHiss = TurboHiss,
		TurboOffThrottle = TurboOffThrottle,
		TurboPulseModulation = TurboPulseModulation,
		MechanicalTick = MechanicalTick,
		OutputGain = OutputGain,
		CabinExhaustHz = CabinExhaustHz,
		CabinFirewallHz = CabinFirewallHz,
		CabinBoomHz = CabinBoomHz,
		CabinBoom = CabinBoom,
		RadiationBrightness = RadiationBrightness,
	};

	/// <summary>Fallback so a car with no profile assigned still makes a plausible noise instead of silence.</summary>
	public static EngineSynthSettings Default => new();
}
