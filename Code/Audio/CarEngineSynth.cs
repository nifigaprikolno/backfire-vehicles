using System;

/// <summary>
/// What the engine is doing, sampled at a frame boundary. Handed to <see cref="CarEngineSynth"/>,
/// which interpolates between the previous snapshot and this one ACROSS the buffer rather than
/// stepping to it - a frame is 16ms of audio and a step every 16ms is an audible staircase.
/// </summary>
public struct EngineState
{
	public float Rpm;

	/// <summary>Crank torque as a fraction of peak - see <see cref="Car.EngineLoad"/>. Sets how hard each combustion pulse hits.</summary>
	public float Load;

	/// <summary>Throttle plate opening, 0-1. Drives the intake tract, which is mostly a throttle noise.</summary>
	public float Throttle;

	/// <summary>Boost as a fraction of peak, 0-1.</summary>
	public float Boost;

	/// <summary>Fuel/spark cut - the engine spins but does not fire. See <see cref="Car.IsIgnitionCut"/>.</summary>
	public bool IgnitionCut;

	/// <summary>
	/// Bouncing off the rev limiter's interrupter. Takes priority over <see cref="IgnitionCut"/>,
	/// because the two sound opposite: this one is LOUDER than normal running, not quieter. See
	/// <see cref="Car.IsRevLimiting"/>.
	/// </summary>
	public bool RevLimiting;

	/// <summary>
	/// Unburnt fuel in the hot pipe, 0-1 - how much there is, not a chance per call. The synth turns
	/// it into pops per second (<see cref="EngineSynthSettings.AfterfireRate"/>) and decides on each
	/// exhaust stroke whether that cylinder's charge lights, so the rate does not depend on the frame
	/// rate or buffer size and every pop lands where an exhaust valve actually opened.
	/// </summary>
	public float Afterfire;

	/// <summary>Playback rate multiplier for doppler. 1 = listener at rest relative to the car.</summary>
	public float Doppler;

	/// <summary>
	/// Where the listener is, 0 = outside behind the car, 1 = sitting in the cabin.
	///
	/// Not a filter preset but a change of vantage point, and the two ends genuinely hear different
	/// engines: outside you are mostly hearing the tailpipe, while inside a closed cabin the exhaust
	/// arrives through steel and glass and what dominates is intake and mechanical noise coming
	/// through the bulkhead a metre away. Interpolated per sample, because a camera cut is otherwise
	/// a step change in the filters, and a step change in a filter is a click.
	/// </summary>
	public float Cabin;

	/// <summary>
	/// Per-tract level multipliers, set by the caller. 1 = the profile's own gain.
	///
	/// These carry the listening perspective, because "where the listener is" cannot be reduced to
	/// one number: a driver's seat, a bumper camera and a chase camera three metres back all want
	/// different proportions of pipe, intake and valvetrain, and they do not lie on a line between
	/// two extremes.
	/// </summary>
	public float ExhaustMix;
	public float IntakeMix;
	public float MechMix;

	/// <summary>Level of the engine-block path (see <see cref="EngineSynthSettings.BodyGain"/>). 0 = not set, treated as 1.</summary>
	public float BodyMix;

	/// <summary>Level of the compressor voice. 0 = not set, treated as 1 - set it to a tiny value to actually mute it.</summary>
	public float TurboMix;

	/// <summary>Mixes default to 1 when a caller does not set them, so a bare EngineState still produces the profile's own balance rather than silence.</summary>
	public void NormalizeMix()
	{
		if ( !float.IsFinite( Rpm ) ) Rpm = 0f;
		if ( !float.IsFinite( Load ) ) Load = 0f;
		if ( !float.IsFinite( Throttle ) ) Throttle = 0f;
		if ( !float.IsFinite( Boost ) ) Boost = 0f;
		if ( !float.IsFinite( Afterfire ) ) Afterfire = 0f;
		if ( !float.IsFinite( Doppler ) ) Doppler = 1f;
		if ( !float.IsFinite( Cabin ) ) Cabin = 0f;
		if ( !float.IsFinite( ExhaustMix ) ) ExhaustMix = 0f;
		if ( !float.IsFinite( IntakeMix ) ) IntakeMix = 0f;
		if ( !float.IsFinite( MechMix ) ) MechMix = 0f;
		if ( !float.IsFinite( BodyMix ) ) BodyMix = 0f;
		if ( !float.IsFinite( TurboMix ) ) TurboMix = 0f;

		if ( ExhaustMix <= 0f && IntakeMix <= 0f && MechMix <= 0f )
			ExhaustMix = IntakeMix = MechMix = 1f;
		if ( BodyMix <= 0f )
			BodyMix = 1f;
		if ( TurboMix <= 0f )
			TurboMix = 1f;
	}
}

/// <summary>
/// Tuning for one engine's voice. Plain class, no engine types - <see cref="EngineAudioProfile"/>
/// copies itself into one of these so the DSP core stays independent of the asset system and can be
/// exercised offline.
/// </summary>
public class EngineSynthSettings
{
	/// <summary>Number of cylinders. With <see cref="CycleDegrees"/> this sets the firing rate: rpm/60 x cylinders/2 for a four-stroke.</summary>
	public int Cylinders = 4;

	/// <summary>720 for a four-stroke (each cylinder fires once per two revolutions), 360 for a two-stroke.</summary>
	public float CycleDegrees = 720f;

	/// <summary>
	/// Crank angles at which each cylinder fires, in degrees. Leave empty for an evenly spaced
	/// engine. This is where engine CHARACTER lives: an even inline-four fires every 180 degrees,
	/// while a cross-plane V8's uneven bank pairing is what produces the burble, and a 90-degree
	/// V-twin's two closely spaced firings followed by a long gap is the whole reason it sounds
	/// like one. Same code, different numbers.
	/// </summary>
	public float[] FiringAngles = Array.Empty<float>();

	/// <summary>Resonant frequency of the exhaust tract, Hz. A long saloon pipe sits near 60, a short straight-through near 110.</summary>
	public float ExhaustResonanceHz = 78f;

	/// <summary>
	/// How much of the exhaust tract's energy survives one round trip, 0-0.98.
	///
	/// Keep this LOW. It is the reflection coefficient of the open end of a pipe, and a real
	/// tailpipe reflects little - most of the energy radiates out into the street, which is the
	/// entire point of having one. Values near 0.9 model a closed tube instead, which is an organ,
	/// and an organ excited by combustion pulses sounds exactly like a tin can: 0.87 here rang for
	/// over two seconds after the last firing and put a spectral peak 100x above the median.
	/// </summary>
	public float ExhaustFeedback = 0.42f;

	/// <summary>
	/// How much of each combustion pulse reaches the listener WITHOUT going round the pipe, 0-1.
	///
	/// Without this the only path to the output is through the resonator, so every sound the engine
	/// makes has been round the tract - which is the literal definition of listening from inside a
	/// can. Real exhaust noise is a hard edge radiating straight out of the pipe mouth PLUS the
	/// tract's colour behind it. The direct part is what makes it bark instead of boom.
	/// </summary>
	public float ExhaustDirect = 0.5f;

	/// <summary>Loss of high frequencies per round trip in the pipe, 0-1. High = dull and boomy, low = raspy.</summary>
	public float ExhaustDamping = 0.5f;

	public float ExhaustGain = 1.5f;

	/// <summary>
	/// Which exhaust bank each cylinder breathes into, 0 or 1, in the same order as
	/// <see cref="FiringAngles"/>. Leave empty for a single collector - an inline engine.
	///
	/// A V engine has two manifolds, and each one only hears its own bank. On a cross-plane V8 the
	/// engine as a whole fires evenly every 90 degrees, but each bank does not: one side gets two
	/// firings 90 degrees apart and then waits 270. Fed into one shared pipe the two halves add back
	/// up to an even train and the burble is gone; in two pipes of different length each side keeps
	/// its own lumpy rhythm and the two interfere where they meet. That is the V8 sound.
	///
	/// GM cross-plane, cylinders 1-8, firing order 1-8-4-3-6-5-7-2:
	/// FiringAngles = 0, 630, 270, 180, 450, 360, 540, 90 and CylinderBanks = 0, 1, 0, 1, 0, 1, 0, 1.
	///
	/// Not only V engines: a straight-six with two 3-into-1 headers (BMW S54 and most sporting sixes)
	/// is two three-cylinder engines into one pipe, and its recording put 60-80% of the exhaust's
	/// energy on half orders. Firing order 1-5-3-6-2-4:
	/// FiringAngles = 0, 480, 240, 600, 120, 360 and CylinderBanks = 0, 0, 0, 1, 1, 1.
	/// </summary>
	public int[] CylinderBanks = Array.Empty<int>();

	/// <summary>
	/// Length of the second bank's pipe against the first's, 0.7-1.5. At exactly 1 the two banks are
	/// the same pipe and sum straight back into a single collector, so the bank split does nothing;
	/// unequal header and pipe lengths are what let the two rhythms interfere instead of reassembling.
	/// </summary>
	public float BankLengthRatio = 1.06f;

	/// <summary>
	/// How much of each bank's reflected wave crosses into the other, 0-0.5. 0 is true dual exhaust,
	/// two sealed systems. Around 0.15 is an H-pipe - a balance tube, the American burble. 0.5 is an
	/// X-pipe merging the two into one: the banks' rhythms blend back into an even train, which is
	/// the smoother, raspier European sound.
	/// </summary>
	public float BankCoupling = 0.15f;

	/// <summary>
	/// Second exhaust cavity - the muffler - as a fraction of the pipe's resonance. 0 disables it.
	///
	/// One delay line resonates at every multiple of a single frequency and cancels exactly between
	/// them. That perfectly regular comb is what the ear calls tinny, and it is a separate fault from
	/// ringing: the tract can decay in 85ms and still sound like a can, because what makes it a can is
	/// the SHAPE of the spectrum, not the length of its tail. A real system is a chain of cavities -
	/// header, pipe, resonator, muffler - whose combs land on different frequencies and blur each
	/// other out. Feeding the pipe through a second, differently-tuned cavity does the same here.
	///
	/// Deliberately not a round fraction: an exact ratio like 0.5 shares every second peak with the
	/// pipe and reinforces the comb instead of breaking it.
	/// </summary>
	public float MufflerRatio = 0.63f;

	/// <summary>How much of the muffler's output reaches the listener, against the pipe's own. 0 = pipe only.</summary>
	public float MufflerMix = 0.55f;

	public float MufflerFeedback = 0.35f;
	public float MufflerDamping = 0.6f;

	/// <summary>
	/// Diffusion in the exhaust path, 0-0.9. An allpass smears the comb's phase without moving its
	/// energy, which softens the metallic edge that survives the second cavity.
	/// </summary>
	public float ExhaustDiffusion = 0.4f;

	/// <summary>Resonant frequency of the intake tract, Hz. Much shorter than the exhaust, so much higher.</summary>
	public float IntakeResonanceHz = 430f;

	/// <summary>
	/// How much of the intake excitation is noise rather than pulse, 0-1.
	///
	/// This is the knob that decides whether the engine reads as TONE or as AIR. The intake is
	/// genuinely a rushing noise, but a wholly noisy intake carries no rev information at all - so
	/// when it is pushed up to make the engine audible over the exhaust, what actually gets louder
	/// is hiss. Keeping some pulse in it means raising the intake raises the note.
	/// </summary>
	public float IntakeNoise = 0.35f;

	public float IntakeFeedback = 0.5f;
	public float IntakeDamping = 0.25f;
	public float IntakeGain = 0.3f;

	/// <summary>
	/// Bandwidth of the intake's noise, 0.02-1, as a one-pole coefficient - the intake's own
	/// <see cref="PulseBrightness"/>. At 1 the noise is raw white, which is what made the intake read
	/// as hiss: the exhaust's noise was already band-limited while the intake's went in full-band, so
	/// pushing the intake up for a chase view pushed up air, not engine. Low keeps the induction roar
	/// and drops the sizzle.
	/// </summary>
	public float IntakeBrightness = 0.3f;

	/// <summary>Lower edge of the intake's output, Hz - keeps the firing fundamental in the exhaust, where it does not cancel. 0 disables.</summary>
	public float IntakeHighpassHz = 250f;

	/// <summary>
	/// The engine block's own voice: the firing pulse train itself, low-passed, heard through the
	/// body and the ground. Both tracts colour the combustion and both carry noise; this path carries
	/// only the firing rhythm, so it is the part that says "engine" at every camera and on every lift.
	/// 0 disables it.
	/// </summary>
	public float BodyGain = 0.25f;

	/// <summary>
	/// Upper edge of the body path, in multiples of the FIRING frequency rather than in Hz. A fixed
	/// cutoff delays the fundamental by a different amount at every engine speed, so against the
	/// exhaust's direct path the two summed at low revs and cancelled from ~5000 up - the engine got
	/// quieter exactly where it should be loudest. Tracking the firing rate keeps that phase constant.
	/// </summary>
	public float BodyHarmonics = 3f;

	/// <summary>
	/// Pulse strength the engine keeps on overrun at 7000 rpm, 0-1, scaled down with the square root
	/// of revs (see <see cref="OverrunFloor"/>). A closed throttle still pumps: every cylinder pushes
	/// out what little it drew, so a coasting engine at 6000 rpm is a loud, busy one. With only the idle
	/// floor (<see cref="IdleLoad"/>) the pipe went nearly silent on every lift and what was left was
	/// turbo and valvetrain hiss.
	///
	/// It used to be 0.22 scaled linearly, which was still a hole: a lift at 3000 rpm dropped the pulses
	/// to a tenth of full load, -20dB, and the car went quiet the moment the pedal came up. At 0.55 on
	/// the square root a lift costs ~9dB at 3000 and ~6dB at 6000.
	/// </summary>
	public float OverrunLoad = 0.55f;

	/// <summary>
	/// Pulse strength a closed throttle leaves at <paramref name="rpm"/> - see <see cref="OverrunLoad"/>.
	/// Faded out between 2000 and 1000 rpm so idle stays on <see cref="IdleLoad"/>: the square root is
	/// still 0.2 at 900 rpm, which would have made a car sitting still louder than it was.
	/// </summary>
	public float OverrunFloor( float rpm ) =>
		OverrunLoad * MathF.Sqrt( Math.Clamp( rpm / 7000f, 0f, 1f ) ) * Math.Clamp( ( rpm - 1000f ) / 1000f, 0f, 1f );

	/// <summary>Bandwidth of the valvetrain noise, 0.02-1. Low = ticking rumble, high = hiss.</summary>
	public float MechanicalBrightness = 0.15f;

	/// <summary>
	/// Length of one combustion pulse measured in CRANK DEGREES, not in seconds.
	///
	/// Seconds is the wrong unit, and using it is what makes a synthesized engine fall apart at the
	/// top of the rev range. Burning a charge takes roughly a fixed slice of the cycle - the piston
	/// has to travel - so at 900 rpm 45 degrees is 8ms and at 7000 rpm it is 1ms. Hold the pulse at
	/// a constant 13ms instead and by 6000 rpm each pulse is still at full strength when the next
	/// three arrive: the envelope stops falling between firings, the pulses smear into steady noise,
	/// and the engine loses the very beat that identifies it - loudest exactly where it matters most.
	/// In degrees the envelope drops by the same proportion between firings at every engine speed,
	/// so the character holds from idle to redline.
	/// </summary>
	public float PulseDecayDegrees = 60f;

	/// <summary>
	/// Floor and ceiling on the converted pulse length, seconds. Guards the extremes: near stall the
	/// degree figure would ring for a quarter second, past the redline it would fall below one sample.
	///
	/// The floor used to be 1.5ms, which is not "one sample" but 66 degrees at 7300 rpm - so a profile
	/// asking for a 15-degree pulse got four times that at the top of the range, the pulses ran into
	/// each other, and the intake noise stopped pulsing: measured against a recording, its 1-4kHz
	/// band pulsed with the firings by 0.07 at 7300 rpm against the real engine's 0.34. A steady noise
	/// band is a fan. 0.3ms is still 13 samples.
	/// </summary>
	public float PulseDecayMinSeconds = 0.0003f;
	public float PulseDecayMaxSeconds = 0.05f;

	/// <summary>How much of the excitation is noise vs a clean impulse, 0-1. Real combustion is mostly noise.</summary>
	public float PulseNoise = 0.72f;

	/// <summary>
	/// Bandwidth of the combustion noise, 0.02-1. Low is a soft muscular thump, high is a hard
	/// raspy crack. Not a tone control: it decides how sharp an edge the pipe is asked to carry,
	/// and pushed to 1 the excitation is white noise, which cracks rather than barks.
	/// </summary>
	public float PulseBrightness = 0.35f;

	/// <summary>
	/// Time for the combustion pulse to reach its peak, in CRANK DEGREES, before it starts to decay.
	/// Pressure rises fast after top dead centre and falls away slowly, so the front of a firing is
	/// steeper than its tail. Scaled by load (see <see cref="EngineState.Load"/>): a hard-loaded
	/// cylinder pushes harder and reaches its peak sooner. 0 disables the rise, which is the old
	/// instant-step excitation.
	/// </summary>
	public float PulseAttackDegrees = 12f;

	/// <summary>
	/// Cylinder-to-cylinder variation, 0-1: how unequal the cylinders are in strength and timing.
	/// Zero is a machine that does not exist - perfectly identical pulses read as a synthesizer.
	/// A few percent is what makes it sound built rather than computed.
	/// </summary>
	public float CylinderVariance = 0.07f;

	/// <summary>
	/// Spread of exhaust runner lengths, in MILLISECONDS of travel time from port to collector.
	///
	/// Measured on real recordings (order analysis of in-game sweeps, inline-4/6, V6, V8, flat-6),
	/// an even-firing four-cylinder puts 15-45% of its energy on HALF orders at 6000-7500 rpm and
	/// only a few percent at 2500. Half orders are what repeats every 720 degrees but not every
	/// firing: the cylinders do not sound alike. And it grows with revs because the difference is a
	/// fixed TIME - a longer runner - which is more crank degrees the faster the engine turns. The
	/// synth had none of it (1-2% at every speed), so its pulses were clones of each other.
	/// </summary>
	public float RunnerSpreadMs = 1.5f;

	/// <summary>
	/// Cycle-to-cycle combustion variation, 0-0.5: how much each firing differs from the last one of
	/// the same cylinder, in strength and in timing.
	///
	/// Real engines measure 0.04-0.2 (RMS of one cylinder's pulse, cycle to cycle). The synth measured
	/// 0.01-0.06 and its intake/valvetrain repeated almost exactly every cycle - 0.98 of the midrange
	/// energy identical from one cycle to the next, against 0.03-0.6 in the recordings. That
	/// sameness is the single most "synthetic" property it had.
	/// </summary>
	public float CombustionVariance = 0.12f;

	/// <summary>
	/// <see cref="CombustionVariance"/> multiplier at the bottom of the rev range, 1-3, easing to 1 by
	/// 3000 rpm. Measured over 335 sweeps of in-game recordings: a cylinder's pulse varies about twice
	/// as much cycle to cycle at 1750 rpm as at 3000, and from 3000 up it stays put. Held constant, the
	/// synth's idle and pull-away were as steady as its cruise.
	/// </summary>
	public float IdleCombustionScale = 2.3f;

	/// <summary>
	/// Noise bandwidths on overrun, as a fraction of their on-throttle value, 0.3-1. A coasting engine
	/// is not a quieter copy of a pulling one: against the same engine accelerating through the same
	/// revs, its spectral centroid sat 30-35% lower in the recordings. 1 = no change.
	/// </summary>
	public float OverrunBrightness = 0.45f;

	/// <summary>
	/// Extra cycle-to-cycle variation on overrun, as a multiple of <see cref="CombustionVariance"/> added
	/// on top, 0-3. Lifting off made the recordings less coherent in the midrange (-0.11..-0.16) and put
	/// more energy on half orders (+0.07..+0.13): the scraps of charge a shut throttle lets in burn unevenly.
	/// </summary>
	public float OverrunRoughness = 1.2f;

	/// <summary>
	/// How far the noise bandwidths follow engine speed, 0-1. 0 = fixed, as before; 1 = proportional
	/// to rpm, centred on 3000.
	///
	/// Flow noise is turbulence, and its spectrum moves up with gas velocity. The recordings' exhaust
	/// spectral centroid goes ~100-190Hz at 2500 rpm to 550-940Hz at 7500; the synth went 118 to 290,
	/// so the top of the rev range sounded like the bottom, only faster.
	/// </summary>
	public float FlowTracking = 0.8f;

	/// <summary>
	/// Nonlinear steepening of the exhaust pulse at high flow, 0-4: how much the upper firing
	/// harmonics are lifted at full load near the redline. Scales with (rpm x load) squared, so
	/// part throttle and low revs are untouched.
	///
	/// A loud pressure wave does not travel at one speed: its crests outrun its troughs, so by the
	/// tailpipe the front of each pulse has sharpened towards a shock. In the recordings the 2nd-6th
	/// firing harmonics sat within -1..-14dB of the strongest one at 6000-7300 rpm, against
	/// -15..-27dB at 2500 - the engine's spectrum flattens as it is driven harder. A linear tract
	/// cannot do that (its filters only ever take treble away), and the synth stayed at -15..-27dB
	/// all the way up. Done as a shelf tracking the firing rate rather than as a waveshaper inside
	/// the pipe's feedback loop, which is bounded by construction and cannot run away.
	/// </summary>
	public float WaveSteepening = 3f;

	/// <summary>Valvetrain and accessory noise level - the part of an engine that is present even off throttle.</summary>
	public float MechanicalGain = 0.1f;

	/// <summary>Turbo compressor whine level at full boost.</summary>
	public float TurboGain = 0.12f;

	public float TurboMinHz = 1800f;
	public float TurboMaxHz = 7000f;

	/// <summary>
	/// Share of the compressor voice that is rushing air rather than whine, 0-1. Was a fixed 0.3 of
	/// raw white noise, which at full boost sat level with the exhaust and was all above 1.5kHz.
	/// </summary>
	public float TurboHiss = 0.12f;

	/// <summary>
	/// How much of the whine stays when the throttle is shut, 0-1. The compressor only sings loudly
	/// while it is being made to work; on a lift the boost bleeds off over a fraction of a second, and
	/// following boost alone left the whine (and the hiss) as the loudest thing on every overrun.
	/// </summary>
	public float TurboOffThrottle = 0.35f;

	/// <summary>
	/// How much the compressor's voice pulses with the exhaust, 0-1. The turbine is driven by the
	/// exhaust pulses, so the shaft and the air it moves pulse with them: a recorded turbo whine is a
	/// carrier with sidebands at the firing rate 12-16dB down, not a sine. A steady sine over steady
	/// hiss is the sound of a small fan.
	/// </summary>
	public float TurboPulseModulation = 0.35f;

	/// <summary>
	/// How much of the valvetrain noise comes as ticks on the valve events rather than as a steady
	/// hiss, 0-1. A steady noise that rises with rpm is the other fan in the engine bay.
	/// </summary>
	public float MechanicalTick = 0.08f;

	/// <summary>Master output level before saturation.</summary>
	public float OutputGain = 2.2f;

	/// <summary>
	/// In the cabin, upper edge of the exhaust as it comes through the floor and the rear bulkhead,
	/// Hz (two poles). A body panel's transmission loss rises 6dB per octave and more, so from inside
	/// the tailpipe is a low, round boom and its hiss and rasp are simply not there. The old cabin
	/// model was one gentle pole at ~1.7kHz over everything, which let the air straight through.
	/// </summary>
	public float CabinExhaustHz = 450f;

	/// <summary>In the cabin, upper edge of the intake, valvetrain, block and turbo coming through the firewall, Hz (two poles) - nearer the ear and through less steel than the exhaust, so higher.</summary>
	public float CabinFirewallHz = 1100f;

	/// <summary>The cabin's own air cavity resonance, Hz - the boom a closed car adds at one band of engine speed. Smaller cabin, higher.</summary>
	public float CabinBoomHz = 100f;

	/// <summary>How strongly the cabin cavity resonates, 0-2. 0 = no boom.</summary>
	public float CabinBoom = 0.5f;

	/// <summary>
	/// Cutoff of the radiation filter, 0.05-1, as a one-pole coefficient. Low is a distant muffled
	/// car, high is standing at the tailpipe. Not a taste control - it stands in for how badly a
	/// pipe mouth radiates treble and how fast air absorbs it, and without it the direct path hands
	/// near-Nyquist edges straight to the output.
	/// </summary>
	public float RadiationBrightness = 0.45f;

	/// <summary>
	/// Idle amplitude floor, 0-1. An idling engine makes almost no torque, so pulses driven by load
	/// alone would fade to nothing - but an idling engine is plainly audible. This is the fuel it
	/// burns just to keep turning.
	/// </summary>
	public float IdleLoad = 0.08f;

	/// <summary>
	/// Fraction of cylinders that still fire while the rev limiter is interrupting, 0-1.
	///
	/// Low is a hard, spitty, obviously-cutting limiter; high is a softer one that just flattens
	/// off. Never 0 - an interrupter that stops every cylinder is a stall, and it is the MIX of
	/// firing and missing cylinders that produces the ragged bounce.
	/// </summary>
	public float LimiterFireFraction = 0.55f;

	/// <summary>
	/// Pops per second while bouncing off the limiter, lit from the charges of skipped cylinders. A
	/// rate rather than a chance per skipped cylinder: at 7000 rpm a chance of 0.4 was ~45 pops a
	/// second on a four-cylinder and more on a V8, which is no longer a crackle but a wall.
	/// </summary>
	public float LimiterPopRate = 12f;

	/// <summary>
	/// Pops per second at full <see cref="EngineState.Afterfire"/>.
	///
	/// An afterfire is NOT a louder combustion pulse, which is how it used to be made, and why it
	/// sounded synthetic: a combustion pulse lasts a fixed slice of the cycle, so at 6000 rpm the
	/// "pop" was over in 1.5ms - a click - and it was locked to cylinder 0, so pops came on a grid.
	/// A pocket of fuel exploding in the pipe is its own event: a crack lasting a few milliseconds
	/// whatever the revs, a bang from the pipe behind it lasting tens, and a charge that lights often
	/// lights the next one behind it, so they come in ragged clusters.
	/// </summary>
	public float AfterfireRate = 25f;

	/// <summary>Size of an afterfire against a normal firing. 1 is already louder than combustion, as it is in life.</summary>
	public float AfterfireGain = 1f;

	/// <summary>Bandwidth of the pop's crack, 0.05-1, as a one-pole coefficient. Low is a dull thud, high is a sharp gunshot crack.</summary>
	public float AfterfireBrightness = 0.7f;

	/// <summary>Random seed for the per-cylinder variation. Same seed = same engine, every run.</summary>
	public int Seed = 20260817;
}

/// <summary>
/// Procedural engine voice: generates audio from the engine's combustion events instead of playing
/// back a recording of them.
///
/// WHY THIS EXISTS. A sampled engine is one recording stretched over a rev range. It cannot know
/// how hard the engine is working, so pulling up a hill at full throttle and coasting down it at
/// the same revs sound identical; it cannot skip a combustion event, so a rev limiter has to be
/// faked with a volume dip; and its harmonic structure slides up with pitch, which is the "chipmunk"
/// tell every pitch-shifted engine has. None of those are polish problems - they are consequences
/// of the model, and the only fix is a different model.
///
/// THE MODEL. One number drives everything: crank angle. Cylinders fire at their angles in the
/// cycle, each firing injecting a burst of energy whose strength is the fuel being burnt
/// (<see cref="EngineState.Load"/>). That energy is fed into two resonant delay lines standing in
/// for the exhaust and intake tracts. The pipe's resonance sets the timbre and the firing rate sets
/// the pitch, and because those two are INDEPENDENT the sound stays the same instrument across the
/// whole rev range - which is exactly what pitch-shifting a sample cannot do.
///
/// WHAT FALLS OUT FOR FREE. Because ignition is an event rather than a volume, not firing is simply
/// not firing: the rev limiter's interrupter, the torque cut of a gearshift and unburnt fuel
/// lighting in a hot pipe are all the same one-line mechanism, and they sound right because they
/// ARE right.
///
/// Everything here runs per sample and allocates nothing after construction.
/// </summary>
public sealed class CarEngineSynth
{
	/// <summary>Level above which peaks start being rounded off. Below it the voice is linear.</summary>
	const float SaturationKnee = 0.7f;

	/// <summary>Level compensation for <see cref="EngineSynthSettings.WaveSteepening"/>, fitted so full load at 6000-7500 rpm keeps its level.</summary>
	const float SteepNormK = 0.5f;

	/// <summary>Brings the turbo's band-passed air to the level the old low-passed hiss had, so TurboHiss keeps its meaning.</summary>
	const float TurboAirScale = 1.04f;

	readonly int sampleRate;
	readonly EngineSynthSettings s;

	readonly DelayLine exhaust;
	readonly DelayLine exhaustB;      // second bank's manifold - see CylinderBanks
	readonly DelayLine bankLag;       // holds back the longer bank's direct sound by the difference in pipe length
	readonly DelayLine muffler;
	readonly DelayLine diffuser;
	readonly DelayLine intake;
	readonly float[] fireAngle;       // absolute crank degrees at which each cylinder next fires
	readonly float[] cylAmp;          // per-cylinder strength, fixed at construction
	readonly float[] cylPhase;        // per-cylinder timing error, degrees
	readonly int[] runnerDelay;       // per-cylinder port-to-collector travel time, samples - see RunnerSpreadMs
	readonly float[] pendEx;          // exhaust pulse still travelling down its runner
	readonly int[] pendTimer;         // samples until it reaches the collector
	readonly bool[] cylBankB;         // true = this cylinder exhausts into the second bank
	readonly bool dualBank;           // both banks have cylinders; otherwise the second line is never touched

	// Monotonic crank angle in degrees. double because a float loses degree resolution after a few
	// minutes of running and the firing pattern drifts audibly.
	double crankAngle;

	float exhaustEnv;   // excitation envelopes - overlapping pulses sum into these naturally,
	float intakeEnv;    // which is why no pool of active grains is needed
	float exhaustRise;  // exhaust envelope after the attack stage - the pulse front, see PulseAttackDegrees
	float intakeRise;   // same for the intake: a step per firing was deterministic treble, repeated every cycle
	float intakeSm1, intakeSm2; // the intake's deterministic part, smoothed to the first few firing harmonics
	float steepLp, steepLpB;    // shelf state for WaveSteepening, per bank
	float exhaustEnvB, exhaustRiseB, exhaustLpB, exciteLpB; // second bank's copies of the exhaust state

	float exhaustLp;    // one-pole damping state inside each waveguide loop
	float mufflerLp;
	float intakeLp;
	float exciteLp;     // band-limits the combustion noise before it enters the pipe
	float exciteLp2;    // second pole: one pole is only 6dB/oct, which left the noise full-band (white-ish)
	float exciteLpB2;   // same for the second bank
	float intakeNoiseLp2, mechLp2;
	float cabinLp;      // body/glass lowpass applied as the listener moves inside
	float cabExA, cabExB, cabFwA, cabFwB; // in-cabin transmission: exhaust path and firewall path, two poles each
	float cabTb;                          // in-cabin turbo path, one pole - see the cabin section
	float boomLow, boomBand;              // cabin cavity resonance (state-variable band-pass)
	float radiationLp;  // stands in for how poorly a pipe mouth radiates treble

	float turboPhase;
	float turboPhase2;   // second blade row, at an inharmonic ratio to the first
	float turboHissLp;   // band-pass state for the compressor's air (low / band outputs of an SVF)
	float turboBand;
	float pulseMean;     // slow mean of the exhaust envelope - the reference the turbo's pulsing is measured against
	float mechLp;
	float mechTick, mechTickMean; // valve-event envelope for MechanicalTick, and its slow mean
	float intakeNoiseLp; // band-limits the intake's noise, as exciteLp does the exhaust's
	float intakeLow;     // highpass state on the intake output
	float bodyLp1, bodyLp2, bodyDc; // engine-block path: two-pole lowpass of the firing train, minus its own mean

	float dcX1, dcY1;   // DC blocker state

	// Afterfire. Pops are scheduled a few milliseconds after the exhaust stroke that carried the
	// fuel - the charge has to reach the hot section of the pipe - so they wait in a small queue.
	const int MaxPendingPops = 6;
	readonly int[] popTimer = new int[MaxPendingPops];     // samples until this one lights
	readonly float[] popSize = new float[MaxPendingPops];  // 0 = free slot
	int pendingPops;
	float boomEnv, boomRise, boomDecay; // the bang: overpressure into the pipe, tens of ms
	float crackEnv, crackDecay;         // the crack: the explosion's own broadband edge, a few ms
	float popBright, popLp, popLow;     // band-limited noise for the crack, per pop

	EngineState prev;
	bool primed;

	uint rng;

	public CarEngineSynth( int sampleRate, EngineSynthSettings settings )
	{
		this.sampleRate = Math.Max( 8000, sampleRate );
		s = settings ?? new EngineSynthSettings();

		var cyl = Math.Clamp( s.Cylinders, 1, 16 );

		// Longest delay we could ever need, plus headroom - the lines are allocated once and the
		// resonance is changed by reading at a different distance, never by reallocating.
		exhaust = new DelayLine( this.sampleRate / 20 );
		exhaustB = new DelayLine( this.sampleRate / 12 );   // room for BankLengthRatio up to 1.5
		bankLag = new DelayLine( this.sampleRate / 20 );
		muffler = new DelayLine( this.sampleRate / 12 );
		diffuser = new DelayLine( 512 );
		intake = new DelayLine( this.sampleRate / 20 );

		fireAngle = new float[cyl];
		cylAmp = new float[cyl];
		cylPhase = new float[cyl];
		cylBankB = new bool[cyl];
		runnerDelay = new int[cyl];
		pendEx = new float[cyl];
		pendTimer = new int[cyl];

		var banks = s.CylinderBanks;
		var anyA = false;
		var anyB = false;
		for ( var i = 0; i < cyl; i++ )
		{
			cylBankB[i] = banks is { Length: > 0 } && banks[i % banks.Length] != 0;
			anyA |= !cylBankB[i];
			anyB |= cylBankB[i];
		}

		// Every cylinder on one bank is just a single collector by another name - run it as one, so
		// an inline engine pays nothing for the second line and sounds exactly as it did.
		dualBank = anyA && anyB;
		if ( !dualBank )
			Array.Clear( cylBankB );

		rng = (uint)( s.Seed == 0 ? 1 : s.Seed );

		var variance = Math.Clamp( s.CylinderVariance, 0f, 1f );
		for ( var i = 0; i < cyl; i++ )
		{
			// Either the profile's firing pattern or an evenly spaced engine.
			var baseAngle = s.FiringAngles is { Length: > 0 }
				? s.FiringAngles[i % s.FiringAngles.Length]
				: s.CycleDegrees * i / cyl;

			cylAmp[i] = 1f + ( NextFloat() * 2f - 1f ) * variance;
			cylPhase[i] = ( NextFloat() * 2f - 1f ) * variance * 6f;   // up to a few degrees late/early
			// The phase error used to be computed and then dropped here, so every cylinder fired dead
			// on its nominal angle whatever CylinderVariance said.
			fireAngle[i] = baseAngle + cylPhase[i];
			runnerDelay[i] = (int)( NextFloat() * Math.Max( 0f, s.RunnerSpreadMs ) * 0.001f * this.sampleRate );
		}
	}

	/// <summary>Peak absolute output of the last buffer, 0-1. Lets a caller (or an offline dump) prove the voice is actually producing signal without having to listen to it.</summary>
	public float LastPeak { get; private set; }

	/// <summary>
	/// Renders one buffer, sweeping the engine state from the last call's target to <paramref name="state"/>.
	/// </summary>
	public void Generate( Span<short> output, in EngineState state )
	{
		var target = state;
		target.NormalizeMix();

		if ( !primed )
		{
			prev = target;
			primed = true;
		}

		var count = output.Length;
		if ( count <= 0 )
			return;

		var invCount = 1f / count;
		var peak = 0f;

		// Pre-resolve everything constant across the buffer.
		//
		// The pulse length follows the revs (see PulseDecayDegrees) but is resolved once per buffer
		// rather than per sample: an exp() per sample is not worth it when the revs move by a few
		// percent across 16ms, and the audible property - that the envelope falls the same amount
		// between one firing and the next - is preserved either way.
		var midRpm = Math.Clamp( ( prev.Rpm + target.Rpm ) * 0.5f, 200f, 20000f );
		var pulseSeconds = Math.Clamp( s.PulseDecayDegrees / ( midRpm * 6f ),
			s.PulseDecayMinSeconds, s.PulseDecayMaxSeconds );
		var pulseDecay = ExpCoefficient( pulseSeconds );

		// Attack: a one-pole rise on the exhaust envelope. Its time constant follows the revs (in
		// degrees, like the decay) and shortens with load, so a hard pull has a steeper front.
		var midLoad = Math.Clamp( ( prev.Load + target.Load ) * 0.5f, 0f, 2f );
		var attackSeconds = Math.Clamp( s.PulseAttackDegrees / ( midRpm * 6f * ( 0.5f + midLoad ) ),
			0.0002f, 0.01f );
		var attackCoef = s.PulseAttackDegrees > 0.01f
			? 1f - ExpCoefficient( attackSeconds )
			: 1f;

		var exhaustDelay = DelaySamples( s.ExhaustResonanceHz );
		var bankDelayB = Math.Clamp( exhaustDelay * Math.Clamp( s.BankLengthRatio, 0.7f, 1.5f ),
			2f, exhaustB.Capacity - 4f );
		var bankCoupling = Math.Clamp( s.BankCoupling, 0f, 0.5f );
		var bankBLonger = bankDelayB > exhaustDelay;
		var bankLagSamples = Math.Min( MathF.Abs( bankDelayB - exhaustDelay ), bankLag.Capacity - 4f );
		var intakeDelay = DelaySamples( s.IntakeResonanceHz );
		var exhaustFb = Math.Clamp( s.ExhaustFeedback, 0f, 0.98f );
		var intakeFb = Math.Clamp( s.IntakeFeedback, 0f, 0.98f );
		var exhaustDamp = Math.Clamp( s.ExhaustDamping, 0f, 0.99f );
		var exhaustDirect = Math.Clamp( s.ExhaustDirect, 0f, 1f );
		var mufflerDelay = s.MufflerRatio > 0.01f
			? DelaySamples( s.ExhaustResonanceHz * Math.Clamp( s.MufflerRatio, 0.2f, 1.5f ) )
			: 0f;
		var mufflerFb = Math.Clamp( s.MufflerFeedback, 0f, 0.95f );
		var mufflerDamp = Math.Clamp( s.MufflerDamping, 0f, 0.99f );
		var mufflerMix = Math.Clamp( s.MufflerMix, 0f, 1f );
		var diffusion = Math.Clamp( s.ExhaustDiffusion, 0f, 0.9f );
		var intakeDamp = Math.Clamp( s.IntakeDamping, 0f, 0.99f );
		// Noise bandwidths ride on gas velocity - see FlowTracking.
		var flow = Lerp( 1f, Math.Clamp( midRpm / 3000f, 0.35f, 3f ), Math.Clamp( s.FlowTracking, 0f, 1f ) );

		// OVERRUN - how far the pulses are being held up by the closed-throttle floor rather than by load
		// (see OverrunLoad), faded in above 1500 rpm so idle keeps its own sound. Darker and rougher, not
		// just quieter - see OverrunBrightness and OverrunRoughness.
		var overrunFloor = Math.Max( 1e-3f, s.OverrunFloor( midRpm ) );
		var overrun = ( 1f - Math.Clamp( midLoad / overrunFloor, 0f, 1f ) ) * Math.Clamp( ( midRpm - 1500f ) / 1500f, 0f, 1f );
		flow *= Lerp( 1f, Math.Clamp( s.OverrunBrightness, 0.3f, 1f ), overrun );

		var exciteBright = TrackBrightness( s.PulseBrightness, flow );
		var intakeBright = TrackBrightness( s.IntakeBrightness, flow );
		var mechBright = TrackBrightness( s.MechanicalBrightness, flow );

		// Cycle-to-cycle scatter: twice as wide near idle (see IdleCombustionScale), wider again on overrun.
		// Capped below 1 so a burn never comes out negative.
		var ccv = Math.Min( 0.9f, Math.Clamp( s.CombustionVariance, 0f, 0.5f )
			* Lerp( Math.Clamp( s.IdleCombustionScale, 1f, 3f ), 1f, Math.Clamp( ( midRpm - 1750f ) / 1250f, 0f, 1f ) )
			* ( 1f + Math.Clamp( s.OverrunRoughness, 0f, 3f ) * overrun ) );
		var cabExCoef = 1f - MathF.Exp( -2f * MathF.PI * Math.Clamp( s.CabinExhaustHz, 60f, 8000f ) / sampleRate );
		var cabFwCoef = 1f - MathF.Exp( -2f * MathF.PI * Math.Clamp( s.CabinFirewallHz, 60f, 8000f ) / sampleRate );
		var cabTbCoef = 1f - MathF.Exp( -2f * MathF.PI * Math.Clamp( s.CabinFirewallHz * 2.5f, 60f, 16000f ) / sampleRate );
		var boomF = 2f * MathF.Sin( MathF.PI * Math.Clamp( s.CabinBoomHz, 30f, 400f ) / sampleRate );
		var boomGain = Math.Clamp( s.CabinBoom, 0f, 2f );
		var turboMod = Math.Clamp( s.TurboPulseModulation, 0f, 1f );
		var mechTickAmount = Math.Clamp( s.MechanicalTick, 0f, 1f );
		// A valve seating is short, and like the burn it is a slice of the cycle: in degrees, so the ticks
		// keep the same shape against the firings at every speed (in milliseconds they were spikes at idle
		// and a smear at the redline - the opposite of the recordings, which pulse harder as revs rise).
		var tickDecay = ExpCoefficient( Math.Clamp( 20f / ( midRpm * 6f ), 0.0003f, 0.003f ) );
		var slowCoef = 1f - MathF.Exp( -1f / ( 0.03f * sampleRate ) );   // ~30ms running means
		var ccvJitter = ccv * 0.0015f * sampleRate;   // up to ~0.2ms of ignition-delay scatter at 0.12
		var turboHiss = Math.Clamp( s.TurboHiss, 0f, 1f );
		var turboOff = Math.Clamp( s.TurboOffThrottle, 0f, 1f );
		var firingHz = midRpm / 60f * fireAngle.Length * 360f / Math.Max( 90f, s.CycleDegrees );
		var bodyHz = Math.Clamp( firingHz * Math.Max( 0.5f, s.BodyHarmonics ), 60f, 3000f );
		var bodyCoef = 1f - MathF.Exp( -2f * MathF.PI * bodyHz / sampleRate );
		// Upper edge of the intake's REPEATING part - see the intake excitation below.
		var intakeSmoothCoef = 1f - MathF.Exp( -2f * MathF.PI * Math.Clamp( firingHz * 2f, 60f, 4000f ) / sampleRate );
		// The pipe's losses and the mouth's radiation follow gas velocity too: the faster the flow, the
		// steeper the pulses that reach the end (they sharpen as they travel - a loud pressure wave's
		// crests outrun its troughs) and the more jet noise comes out with them. Fixed in Hz, the tract
		// filters did the opposite of the recordings: they cut harder the higher the revs moved the
		// harmonics, so the redline was the dullest part of the range. See FlowTracking.
		var exLoopCoef = TrackBrightness( 1f - exhaustDamp, flow );

		// Steepening drive: how hard the gas is being pushed, normalised so 7000 rpm at full load is 1.
		var midLoad01 = Math.Clamp( ( prev.Load + target.Load ) * 0.5f, 0f, 1.5f );
		var drive = Math.Clamp( midRpm / 7000f * midLoad01, 0f, 1.5f );
		var steep = Math.Clamp( s.WaveSteepening, 0f, 4f ) * drive * drive;
		var steepCoef = 1f - MathF.Exp( -2f * MathF.PI * Math.Clamp( firingHz * 1.5f, 40f, 4000f ) / sampleRate );
		// Steepening moves energy from the fundamental into the harmonics rather than adding any, so the
		// shelf is normalised. Unnormalised it made full load at the redline 3-4dB louder than before.
		var steepNorm = 1f / ( 1f + steep * SteepNormK );
		var radBright = TrackBrightness( Math.Clamp( s.RadiationBrightness, 0.05f, 1f ), flow );
		var intakeHpCoef = 1f - MathF.Exp( -2f * MathF.PI * Math.Clamp( s.IntakeHighpassHz, 0f, 2000f ) / sampleRate );
		var cyl = fireAngle.Length;

		// Afterfire: fuel level -> chance per exhaust stroke, so pops/second stays what the setting
		// says at any revs and any cylinder count.
		var afterfire = Math.Clamp( target.Afterfire, 0f, 1f );
		var popChance = afterfire > 0f
			? Math.Min( 0.6f, s.AfterfireRate * afterfire / Math.Max( 1f, firingHz ) )
			: 0f;
		var limiterPopChance = Math.Min( 0.9f, Math.Max( 0f, s.LimiterPopRate )
			/ Math.Max( 1f, firingHz * ( 1f - Math.Clamp( s.LimiterFireFraction, 0f, 0.95f ) ) ) );

		// Per-tract active flags and linear buffer ramps. Skipping muted tracts (such as bay/turbo
		// on a rear-pipe split voice) avoids unnecessary Hermite delay reads, RNG calls, and filter
		// chains; ramping tract gains per sample prevents buffer-boundary zipper noise during cabin
		// and split-voice crossfades.
		var runIntake = ( prev.IntakeMix > 0.002f || target.IntakeMix > 0.002f ) && s.IntakeGain > 1e-4f;
		var runMech = ( prev.MechMix > 0.002f || target.MechMix > 0.002f ) && s.MechanicalGain > 1e-4f;
		var runBody = ( prev.BodyMix > 0.002f || target.BodyMix > 0.002f ) && s.BodyGain > 1e-4f;
		var runTurbo = ( prev.TurboMix > 0.002f || target.TurboMix > 0.002f ) && s.TurboGain > 1e-4f
			&& ( prev.Boost > 0.001f || target.Boost > 0.001f );
		var runCabin = prev.Cabin > 0.001f || target.Cabin > 0.001f;

		if ( !runCabin )
		{
			cabExA = cabExB = cabFwA = cabFwB = cabTb = boomLow = boomBand = 0f;
		}

		var exGain = s.ExhaustGain * prev.ExhaustMix;
		var exGainStep = s.ExhaustGain * ( target.ExhaustMix - prev.ExhaustMix ) * invCount;
		var inGain = s.IntakeGain * prev.IntakeMix;
		var inGainStep = s.IntakeGain * ( target.IntakeMix - prev.IntakeMix ) * invCount;
		var mechGain = s.MechanicalGain * prev.MechMix;
		var mechGainStep = s.MechanicalGain * ( target.MechMix - prev.MechMix ) * invCount;
		var bodyGain = s.BodyGain * prev.BodyMix;
		var bodyGainStep = s.BodyGain * ( target.BodyMix - prev.BodyMix ) * invCount;
		var turboMixCur = prev.TurboMix;
		var turboMixStep = ( target.TurboMix - prev.TurboMix ) * invCount;

		// Hoist turbo bandpass SVF tuning & level normalisation once per buffer (avoids calling
		// MathF.Sin and MathF.Pow 44,100 times/sec while keeping blade oscillator phase exact).
		var turboSvfF = 0f;
		var turboAirNorm = 0f;
		if ( runTurbo )
		{
			var midBoost = Math.Clamp( ( prev.Boost + target.Boost ) * 0.5f, 0f, 1f );
			var midTurboHz = Lerp( s.TurboMinHz, s.TurboMaxHz, midBoost );
			var turboCentre = Math.Clamp( midTurboHz * 0.6f, 600f, sampleRate * 0.2f );
			turboSvfF = 2f * MathF.Sin( MathF.PI * turboCentre / sampleRate );
			turboAirNorm = TurboAirScale * MathF.Pow( 4000f / Math.Max( 60f, turboCentre ), 0.81f );
		}

		var intakeNoiseShare = Math.Clamp( s.IntakeNoise, 0f, 1f );

		for ( var i = 0; i < count; i++ )
		{
			var t = i * invCount;

			var rpm = Lerp( prev.Rpm, target.Rpm, t );
			var load = Lerp( prev.Load, target.Load, t );
			var throttle = Lerp( prev.Throttle, target.Throttle, t );
			var boost = Lerp( prev.Boost, target.Boost, t );
			var doppler = Lerp( SafeDoppler( prev.Doppler ), SafeDoppler( target.Doppler ), t );
			var cabin = Math.Clamp( Lerp( prev.Cabin, target.Cabin, t ), 0f, 1f );

			rpm = Math.Clamp( rpm, 0f, 20000f );
			load = Math.Clamp( load, 0f, 2f );
			throttle = Math.Clamp( throttle, 0f, 1f );
			boost = Math.Clamp( boost, 0f, 1f );

			// ---- crank ----
			// Degrees per sample. Doppler is a change of playback rate, so it belongs here, on the
			// only clock the voice has - not on a pitch knob downstream.
			var degPerSample = rpm * 6f * doppler / sampleRate;
			crankAngle += degPerSample;

			// ---- ignition ----
			// while, not if: at the reduced sample rate used for distant cars one sample can span
			// several degrees, and a missed firing would put the cylinder a whole cycle behind.
			for ( var c = 0; c < cyl; c++ )
			while ( crankAngle >= fireAngle[c] )
			{
				fireAngle[c] += s.CycleDegrees;

				// Valves seat on every stroke whether or not anything burns - see MechanicalTick.
				if ( runMech )
					mechTick += 0.7f + NextFloat() * 0.6f;

				// The pulse goes down this cylinder's own runner before it reaches the collector (and
				// its bank's manifold - see CylinderBanks), so it is queued rather than added at once.
				// The scatter on top is ignition delay: no two burns light at exactly the same moment.
				if ( pendEx[c] <= 0f )
					pendTimer[c] = runnerDelay[c] + (int)( NextFloat() * ccvJitter ) + 1;
				ref var env = ref pendEx[c];

				// Fuel burnt this stroke. The idle floor is what an engine consumes just to keep
				// itself turning, so it never goes silent at a standstill.
				// Overrun pumping (see OverrunLoad): scales with revs, so idle is untouched.
				// Each burn differs from the last (CombustionVariance) - triangular, so mostly small.
				var floor = Math.Max( s.IdleLoad, s.OverrunFloor( rpm ) );
				var burn = 1f + ( NextFloat() + NextFloat() - 1f ) * ccv;
				var strength = Math.Max( floor, load ) * cylAmp[c] * burn;

				// REV LIMITER. Not a quieter engine - a raggeder one. Fuel keeps arriving while the
				// spark is interrupted, so a fraction of cylinders still light at full strength, and
				// the charge from the ones that did not goes out into a hot exhaust and lights
				// THERE. Bouncing off a limiter is among the loudest things a car does; modelling it
				// as ignition simply absent made the car fall silent exactly where it should shout.
				if ( target.RevLimiting )
				{
					if ( NextFloat() < s.LimiterFireFraction )
					{
						env += strength;                 // this one caught
						if ( runIntake )
							intakeEnv += strength * throttle * 0.8f;
					}
					else
					{
						// Missed: raw fuel into the pipe. The stroke still pushes gas out, and
						// some of those charges light a moment later as real pops - that is the
						// limiter crackle, not a louder copy of a firing.
						env += strength * 0.7f;
						if ( runIntake )
							intakeEnv += strength * 0.15f;
						if ( NextFloat() < limiterPopChance )
							SchedulePop( strength * ( 0.5f + NextFloat() * 0.5f ), 0.001f + NextFloat() * 0.005f );
					}

					continue;
				}

				if ( target.IgnitionCut )
				{
					// Fuel genuinely taken away - a gearshift, the speed limiter. The piston still
					// compresses and the valves still work, so there is a sound, but nothing is
					// burning behind it.
					env += strength * 0.06f;
					if ( runIntake )
						intakeEnv += strength * 0.12f;
					continue;
				}

				env += strength;

				// A closed throttle does not silence the intake - the engine is still pulling
				// against a shut plate, and that draw is audible. Gating it entirely on throttle
				// made the engine vanish on every lift, leaving only the pipe.
				if ( runIntake )
					intakeEnv += strength * ( 0.3f + throttle * 0.7f );

				// AFTERFIRE. Any exhaust stroke on overrun can carry fuel that lights in the pipe, a
				// few milliseconds later - see AfterfireRate. Bigger with more fuel, never the same twice.
				if ( popChance > 0f && NextFloat() < popChance )
					SchedulePop( ( 0.55f + NextFloat() * 0.6f ) * ( 0.6f + 0.4f * afterfire ), 0.0015f + NextFloat() * 0.006f );
			}

			// ---- runners ----
			// Pulses arriving at the collector, each after its own cylinder's travel time.
			for ( var c = 0; c < cyl; c++ )
			{
				if ( pendEx[c] <= 0f || --pendTimer[c] > 0 )
					continue;

				if ( cylBankB[c] )
					exhaustEnvB += pendEx[c];
				else
					exhaustEnv += pendEx[c];
				pendEx[c] = 0f;
			}

			// ---- excitation ----
			// At the top of the rev range firings arrive faster than one pulse decays, so the
			// envelopes stack. Some stacking is correct - that IS why an engine gets denser with
			// revs - but left unbounded it walks up until the saturator is the only thing left
			// shaping the sound, and everything above the knee turns to mush.
			exhaustEnv = Math.Min( exhaustEnv, 6f ) * pulseDecay;

			// Band-limit the excitation before it enters the pipe. Combustion is not white noise:
			// the charge burns over a finite time and the chamber and pipe walls are lowpasses, so
			// nothing that abrupt ever reaches the tailpipe. Feeding raw white noise in produces a
			// full-scale swing between adjacent samples, and that reads as a click - most audibly on
			// a backfire, which is exactly where the biggest excitation is.
			var noise = NextFloat() * 2f - 1f;
			exciteLp += ( noise - exciteLp ) * exciteBright;
			exciteLp2 += ( exciteLp - exciteLp2 ) * exciteBright;   // 12dB/oct

			exhaustRise += ( exhaustEnv - exhaustRise ) * attackCoef;
			var exExcite = exhaustRise * Lerp( 1f, exciteLp2, s.PulseNoise );

			// The second bank burns its own charges, so it gets its own noise: one shared noise
			// sample would make the two banks' combustion identical and they would only ever add up.
			var exExciteB = 0f;
			if ( dualBank )
			{
				exhaustEnvB = Math.Min( exhaustEnvB, 6f ) * pulseDecay;
				exhaustRiseB += ( exhaustEnvB - exhaustRiseB ) * attackCoef;
				exciteLpB += ( ( NextFloat() * 2f - 1f ) - exciteLpB ) * exciteBright;
				exciteLpB2 += ( exciteLpB - exciteLpB2 ) * exciteBright;
				exExciteB = exhaustRiseB * Lerp( 1f, exciteLpB2, s.PulseNoise );
			}

			// WAVE STEEPENING - see WaveSteepening. A high shelf just above the firing rate: the
			// fundamental keeps its level, everything above it is lifted as the flow gets violent.
			if ( steep > 1e-3f )
			{
				steepLp += ( exExcite - steepLp ) * steepCoef;
				exExcite = ( exExcite + ( exExcite - steepLp ) * steep ) * steepNorm;
				if ( dualBank )
				{
					steepLpB += ( exExciteB - steepLpB ) * steepCoef;
					exExciteB = ( exExciteB + ( exExciteB - steepLpB ) * steep ) * steepNorm;
				}
			}

			// ---- afterfire ----
			// Two parts with their own clocks, in seconds rather than crank degrees: the bang is
			// overpressure pushed into the pipe, which then rings it at its own resonance; the crack
			// is the explosion's broadband edge, radiated straight out of the tailpipe.
			if ( pendingPops > 0 )
			{
				for ( var p = 0; p < MaxPendingPops; p++ )
				{
					if ( popSize[p] <= 0f || --popTimer[p] > 0 )
						continue;

					TriggerPop( popSize[p] );
					popSize[p] = 0f;
					pendingPops--;
				}
			}

			var crack = 0f;
			if ( boomEnv > 1e-4f || crackEnv > 1e-4f )
			{
				boomEnv *= boomDecay;
				crackEnv *= crackDecay;

				// A steep front, but not a single-sample step - an explosion takes a fraction of a
				// millisecond to build, and a step hands the output a full-band edge.
				boomRise += ( boomEnv - boomRise ) * 0.35f;

				// Bandpass noise for the crack: lowpassed to the pop's brightness, minus its own
				// content below ~150Hz, which belongs to the bang.
				popLp += ( ( NextFloat() * 2f - 1f ) - popLp ) * popBright;
				popLow += ( popLp - popLow ) * 0.02f;
				crack = crackEnv * ( popLp - popLow ) * 2.2f;

				exExcite += boomRise * ( 0.75f + 0.25f * popLp );
			}

			// ---- exhaust waveguide ----
			// Read the pipe, damp it, feed it back with the new combustion energy. The delayed
			// signal IS the output: the tract's own resonance, excited by the firing rate.
			var exRing = exhaust.ReadHermite( exhaustDelay );
			exhaustLp += ( exRing - exhaustLp ) * exLoopCoef;

			if ( dualBank )
			{
				// TWO MANIFOLDS. Each bank rings in its own pipe; the crossover pipe returns part of
				// each one's reflection into the other. A convex mix, so coupling moves energy between
				// the banks without adding any and the loop stays exactly as stable as one pipe.
				var exRingB = exhaustB.ReadHermite( bankDelayB );
				exhaustLpB += ( exRingB - exhaustLpB ) * exLoopCoef;

				exhaust.Write( exExcite + ( exhaustLp * ( 1f - bankCoupling ) + exhaustLpB * bankCoupling ) * exhaustFb );
				exhaustB.Write( exExciteB + ( exhaustLpB * ( 1f - bankCoupling ) + exhaustLp * bankCoupling ) * exhaustFb );

				// The banks meet at the muffler. Summed, not averaged: each carries only its own half
				// of the firings, so the sum is the same level as one collector carrying all of them.
				exRing += exRingB;

				// The direct sound has to travel the pipe too, and the longer bank's arrives later.
				// Summed undelayed, the two halves of a cross-plane's firing train re-interleave into
				// an even 90-degree train at the tailpipe and the direct path - the loudest part of
				// the bark - loses the very unevenness the banks exist to keep.
				var directA = exExcite;
				var directB = exExciteB;
				if ( bankLagSamples >= 2f )
				{
					var late = bankLag.ReadHermite( bankLagSamples );
					bankLag.Write( bankBLonger ? directB : directA );
					if ( bankBLonger )
						directB = late;
					else
						directA = late;
				}

				exExcite = directA + directB;
			}
			else
			{
				exhaust.Write( exExcite + exhaustLp * exhaustFb );
			}

			// SECOND CAVITY. The pipe feeds a muffler tuned to a different length, so its comb sits
			// on other frequencies and the two interleave instead of reinforcing - see MufflerRatio.
			var exTract = exRing;
			if ( mufflerDelay >= 2f )
			{
				var mufOut = muffler.ReadHermite( mufflerDelay );
				mufflerLp += ( mufOut - mufflerLp ) * ( 1f - mufflerDamp );
				muffler.Write( exRing + mufflerLp * mufflerFb );
				exTract = exRing * ( 1f - mufflerMix ) + mufOut * mufflerMix;
			}

			// Diffusion: a first-order allpass scatters phase across the comb without moving where
			// the energy sits, which takes the hard metallic edge off what the cavities leave.
			if ( diffusion > 0.01f )
			{
				var dRead = diffuser.Read( 97 );
				var dIn = exTract + dRead * diffusion;
				diffuser.Write( dIn );
				exTract = dRead - dIn * diffusion;
			}

			// The pipe mouth radiates the pulse directly as well as reflecting it - see
			// ExhaustDirect. Summing the two is the difference between hearing the engine and
			// hearing the inside of its exhaust.
			var exOut = exTract * ( 1f - exhaustDirect ) + exExcite * exhaustDirect + crack;

			// ---- intake waveguide (skipped when tract is muted, e.g. rear split-exhaust voice) ----
			var inOut = 0f;
			if ( runIntake )
			{
				intakeEnv = Math.Min( intakeEnv, 6f ) * pulseDecay;

				// The intake gets its own band-limited noise rather than the raw white sample - see
				// IntakeBrightness. A separate filter, not exciteLp, so the two tracts stay independently tunable.
				intakeNoiseLp += ( noise - intakeNoiseLp ) * intakeBright;
				intakeNoiseLp2 += ( intakeNoiseLp - intakeNoiseLp2 ) * intakeBright;   // 12dB/oct
				intakeRise += ( intakeEnv - intakeRise ) * attackCoef;

				// Only the bottom of the intake repeats from cycle to cycle. In the recordings the engine-bay
				// midrange was 0.03-0.6 coherent (that share of its energy identical every cycle); the synth's
				// was 0.9, because the clean pulse carried its edges all the way up. So the repeating part is
				// smoothed to the first few firing harmonics, and the noise - pulsed by the same envelope -
				// carries everything above.
				intakeSm1 += ( intakeRise - intakeSm1 ) * intakeSmoothCoef;
				intakeSm2 += ( intakeSm1 - intakeSm2 ) * intakeSmoothCoef;
				var inExcite = intakeSm2 * ( 1f - intakeNoiseShare ) + intakeRise * intakeNoiseLp2 * intakeNoiseShare;

				var inRing = intake.ReadHermite( intakeDelay );
				intakeLp += ( inRing - intakeLp ) * ( 1f - intakeDamp );
				intake.Write( inExcite + intakeLp * intakeFb );

				inOut = inRing * 0.7f + inExcite * 0.3f;

				// Induction roar is a midrange sound; the firing fundamental belongs to the exhaust. Left
				// in, the intake's copy of it arrives through a tract of a different length - at high revs
				// close to half a period late - and cancels the exhaust's: adding the intake made the
				// engine QUIETER above ~5000 rpm. A highpass leaves the roar and drops the fight.
				intakeLow += ( inOut - intakeLow ) * intakeHpCoef;
				inOut -= intakeLow;
			}

			// ---- engine block ----
			var body = 0f;
			if ( runBody )
			{
				// The firing train itself, low-passed: no noise in it at all, only the rhythm. Its slow mean
				// is taken off here rather than left to the output DC blocker, because a one-sided pulse
				// train carries a large offset and the saturator sits before that blocker.
				bodyLp1 += ( exhaustEnv + exhaustEnvB - bodyLp1 ) * bodyCoef;
				bodyLp2 += ( bodyLp1 - bodyLp2 ) * bodyCoef;
				bodyDc += ( bodyLp2 - bodyDc ) * 0.004f;
				body = bodyLp2 - bodyDc;
			}

			// ---- mechanical ----
			var mech = 0f;
			if ( runMech )
			{
				// Valvetrain and accessories: broadband, tied to shaft speed rather than to firing, and
				// present whether or not the engine is burning anything.
				// Scaled from zero by shaft speed. It previously carried a constant floor, which meant a
				// stationary engine still hissed - an engine that is not turning makes no valvetrain
				// noise, and the floor also stopped the tail ever decaying to silence.
				var mechTarget = ( NextFloat() * 2f - 1f ) * ( rpm / 7000f );
				mechLp += ( mechTarget - mechLp ) * mechBright;
				mechLp2 += ( mechLp - mechLp2 ) * mechBright;   // 12dB/oct

				// Ticks on the valve events. Normalised by their own slow mean so the average level does not
				// depend on how many events a second there are - only the shape of the noise changes.
				mechTick *= tickDecay;
				mechTickMean += ( mechTick - mechTickMean ) * slowCoef;
				var mechGate = Lerp( 1f, Math.Clamp( mechTick / Math.Max( 1e-4f, mechTickMean ), 0f, 4f ), mechTickAmount );
				mech = mechLp2 * mechGate;
			}

			// ---- turbo ----
			var turbo = 0f;
			if ( runTurbo )
			{
				pulseMean += ( exhaustEnv + exhaustEnvB - pulseMean ) * slowCoef;
				if ( boost > 0.001f )
				{
					// The exhaust pulses drive the turbine: how far this moment's pulse is above or below the
					// average is what the shaft and the air feel. See TurboPulseModulation.
					var pm = Math.Clamp( ( exhaustEnv + exhaustEnvB ) / Math.Max( 1e-4f, pulseMean ) - 1f, -1f, 2f );

					var hz = Lerp( s.TurboMinHz, s.TurboMaxHz, boost ) * ( 1f + 0.003f * pm );
					turboPhase += hz / sampleRate;
					if ( turboPhase > 1f )
						turboPhase -= 1f;
					turboPhase2 += hz * 1.42f / sampleRate;
					if ( turboPhase2 > 1f )
						turboPhase2 -= 1f;

					// Blade tone: two rows of blades (main and splitter) give two lines, not one - recorded
					// whines show a pair at ~1:1.42 - and both pulse with the exhaust.
					var whine = ( MathF.Sin( turboPhase * MathF.PI * 2f ) + 0.3f * MathF.Sin( turboPhase2 * MathF.PI * 2f ) )
						* ( 1f + turboMod * pm ) * 0.9f;

					// The air is a band of noise around the blade tone, not broadband: in the recording the
					// rush sits in a hump around the whine and is 11-26dB down below 1kHz. A state-variable
					// band-pass centred below the tone (the recorded hump peaks an octave or so under the whine); it moves with the shaft.
					var hp = ( NextFloat() * 2f - 1f ) - turboHissLp - 0.8f * turboBand;
					turboBand += turboSvfF * hp;
					turboHissLp += turboSvfF * turboBand;
					var air = turboBand * ( 1f + turboMod * 0.4f * pm ) * turboAirNorm;

					turbo = ( whine * ( 1f - turboHiss ) + air * turboHiss )
						* boost * s.TurboGain * Lerp( turboOff, 1f, throttle );
				}
			}

			// ---- vantage point ----
			var exPart = exOut * exGain;
			var bayPart = inOut * inGain * ( 0.3f + throttle * 0.7f )
				+ mech * mechGain
				+ body * bodyGain;
			var turboPart = turbo * turboMixCur;
			var mix = exPart + bayPart + turboPart;

			exGain += exGainStep;
			inGain += inGainStep;
			mechGain += mechGainStep;
			bodyGain += bodyGainStep;
			turboMixCur += turboMixStep;

			// ---- cabin ----
			// From inside, each source arrives through its own wall: the exhaust through the floor and
			// rear bulkhead, everything under the bonnet through the firewall. Steel and glass let the
			// low end through and stop the top, steeply; then the cabin's own cavity booms on top.
			// See CabinExhaustHz.
			if ( runCabin && cabin > 0.001f )
			{
				cabExA += ( exPart - cabExA ) * cabExCoef;
				cabExB += ( cabExA - cabExB ) * cabExCoef;
				cabFwA += ( bayPart - cabFwA ) * cabFwCoef;
				cabFwB += ( cabFwA - cabFwB ) * cabFwCoef;

				// The compressor's whistle is a tone, and a tone carries through a wall where broadband
				// noise does not - it is one of the most audible things inside a turbo car. Through the
				// firewall's two poles it all but vanished; one gentler pole keeps it, a step back.
				cabTb += ( turboPart * 0.7f - cabTb ) * cabTbCoef;
				var inside = cabExB + cabFwB + cabTb;

				var boomHp = inside - boomLow - 0.4f * boomBand;
				boomBand += boomF * boomHp;
				boomLow += boomF * boomBand;
				inside += boomBand * boomGain;

				mix = Lerp( mix, inside, cabin );
			}

			mix *= s.OutputGain;

			// RADIATION FILTER. Nothing reaches a listener with the edges the excitation has: a pipe
			// mouth radiates high frequencies poorly and air absorbs what does escape. Skipping this
			// was survivable while everything went through the tract (the delay loop damped it), but
			// the direct path added above hands the raw pulse straight to the output, and at the
			// levels this now runs that produced swings of two thirds of full scale between adjacent
			// samples - near-Nyquist content, which is heard as a hard edge rather than as brightness.
			radiationLp += ( mix - radiationLp ) * radBright;
			mix = radiationLp;

			// DC blocker - the pulses are one-sided, so without this the whole mix drifts off centre
			// and eats headroom. BEFORE the saturator, not after: a highpass after it overshoots - a
			// one-sided bang came out of the blocker past full scale and was hard clipped by the final
			// clamp, which undid the whole point of a soft curve. It is also the right order anyway:
			// saturating a signal that sits off centre rounds one polarity harder than the other.
			var dcIn = mix;
			mix = dcIn - dcX1 + 0.995f * dcY1;
			dcX1 = dcIn;
			dcY1 = mix;

			// Saturation, but only above a knee. The previous form - x/(1+|x|) applied to everything -
			// compressed from the first sample up: a signal at 1.0 came out at 0.5, so the louder the
			// engine worked the harder it was squashed, and the whole voice ended up quiet AND
			// smeared. Now everything below the knee passes untouched and only peaks are rounded off,
			// which is what keeps a backfire from tearing the buffer without flattening the rest.
			//
			// The curve approaches exactly 1.0 and never reaches it. The previous one levelled off at
			// 1.2, so anything louder than ~1.45 in went past full scale and was cut flat by the clamp
			// at the end - a hard clip, on precisely the loudest events: every pop came out squared off.
			var mag = MathF.Abs( mix );
			if ( mag > SaturationKnee )
			{
				const float room = 1f - SaturationKnee;
				var over = ( mag - SaturationKnee ) / room;
				mix = MathF.Sign( mix ) * ( SaturationKnee + room * over / ( 1f + over ) );
			}

			var dcOut = mix;

			if ( !float.IsFinite( dcOut ) )
			{
				// A NaN in a feedback loop is permanent - it poisons the delay line and the voice
				// never recovers. Reset rather than stream silence forever.
				Reset();
				dcOut = 0f;
			}

			var a = MathF.Abs( dcOut );
			if ( a > peak )
				peak = a;

			output[i] = (short)( Math.Clamp( dcOut, -1f, 1f ) * 32000f );
		}

		// Keep the angle bounded so the double never loses resolution over a long session, moving
		// the pending firing angles with it so the pattern is not disturbed.
		if ( crankAngle > 1e7 )
		{
			crankAngle -= 1e7;
			for ( var c = 0; c < cyl; c++ )
				fireAngle[c] -= 1e7f;
		}

		// Flush denormals on recursive filter state once per buffer so decaying tails never stall
		// the FPU in subnormal mode.
		FlushDenormals();

		LastPeak = peak;
		prev = target;
	}

	void FlushDenormals()
	{
		exhaustLp = Flush( exhaustLp );
		exhaustLpB = Flush( exhaustLpB );
		mufflerLp = Flush( mufflerLp );
		intakeLp = Flush( intakeLp );
		intakeLow = Flush( intakeLow );
		intakeNoiseLp = Flush( intakeNoiseLp );
		intakeNoiseLp2 = Flush( intakeNoiseLp2 );
		intakeSm1 = Flush( intakeSm1 );
		intakeSm2 = Flush( intakeSm2 );
		exciteLp = Flush( exciteLp );
		exciteLp2 = Flush( exciteLp2 );
		exciteLpB = Flush( exciteLpB );
		exciteLpB2 = Flush( exciteLpB2 );
		steepLp = Flush( steepLp );
		steepLpB = Flush( steepLpB );
		bodyLp1 = Flush( bodyLp1 );
		bodyLp2 = Flush( bodyLp2 );
		bodyDc = Flush( bodyDc );
		mechLp = Flush( mechLp );
		mechLp2 = Flush( mechLp2 );
		mechTick = Flush( mechTick );
		mechTickMean = Flush( mechTickMean );
		turboHissLp = Flush( turboHissLp );
		turboBand = Flush( turboBand );
		pulseMean = Flush( pulseMean );
		cabExA = Flush( cabExA );
		cabExB = Flush( cabExB );
		cabFwA = Flush( cabFwA );
		cabFwB = Flush( cabFwB );
		cabTb = Flush( cabTb );
		boomLow = Flush( boomLow );
		boomBand = Flush( boomBand );
		radiationLp = Flush( radiationLp );
		dcX1 = Flush( dcX1 );
		dcY1 = Flush( dcY1 );
	}

	static float Flush( float v ) => MathF.Abs( v ) < 1e-20f ? 0f : v;

	public void Reset()
	{
		exhaust.Clear();
		intake.Clear();
		exhaustEnv = intakeEnv = exhaustRise = intakeRise = 0f;
		Array.Clear( pendEx );
		exhaustB.Clear();
		bankLag.Clear();
		Array.Clear( popSize );
		pendingPops = 0;
		boomEnv = boomRise = crackEnv = popLp = popLow = 0f;
		exhaustEnvB = exhaustRiseB = exhaustLpB = exciteLpB = 0f;
		exhaustLp = intakeLp = exciteLp = cabinLp = radiationLp = mufflerLp = 0f;
		cabExA = cabExB = cabFwA = cabFwB = cabTb = boomLow = boomBand = 0f;
		muffler.Clear();
		diffuser.Clear();
		exciteLp2 = exciteLpB2 = intakeNoiseLp2 = mechLp2 = 0f;
		mechLp = turboHissLp = turboBand = pulseMean = mechTick = mechTickMean = intakeNoiseLp = intakeLow = intakeSm1 = intakeSm2 = steepLp = steepLpB = 0f;
		bodyLp1 = bodyLp2 = bodyDc = 0f;
		dcX1 = dcY1 = 0f;
	}

	// Fractional: a length of pipe is not a whole number of samples. Rounding it to an int moved the
	// resonance in steps, which is audible as a wobble when the revs or temperature move slowly.
	// Clamped with room for the four taps ReadHermite reads.
	float DelaySamples( float hz ) =>
		Math.Clamp( sampleRate / Math.Max( 20f, hz ), 2f, exhaust.Capacity - 4f );

	/// <summary>
	/// Moves a one-pole coefficient's cutoff by <paramref name="flow"/>. A coefficient c is
	/// 1 - exp(-w) with w the cutoff in radians per sample, so scaling w scales the cutoff in Hz.
	/// </summary>
	static float TrackBrightness( float coef, float flow )
	{
		coef = Math.Clamp( coef, 0.02f, 1f );
		if ( coef >= 0.999f || MathF.Abs( flow - 1f ) < 1e-3f )
			return coef;

		return Math.Clamp( 1f - MathF.Exp( MathF.Log( 1f - coef ) * flow ), 0.02f, 1f );
	}

	float ExpCoefficient( float seconds ) =>
		MathF.Exp( -1f / Math.Max( 1f, seconds * sampleRate ) );

	/// <summary>Queues a pop to light <paramref name="delaySeconds"/> from now. Dropped if the queue is full - a pipe can only hold so many.</summary>
	void SchedulePop( float size, float delaySeconds )
	{
		if ( size <= 0.01f )
			return;

		for ( var p = 0; p < MaxPendingPops; p++ )
		{
			if ( popSize[p] > 0f )
				continue;

			popSize[p] = size;
			popTimer[p] = Math.Max( 1, (int)( delaySeconds * sampleRate ) );
			pendingPops++;
			return;
		}
	}

	/// <summary>
	/// Lights one pop. Every one gets its own length and brightness - identical pops are the clearest
	/// tell of a synthesized (or a three-sample) backfire - and a big one may light the fuel behind
	/// it, which is what turns single pops into a crackle.
	/// </summary>
	void TriggerPop( float size )
	{
		var g = size * Math.Max( 0f, s.AfterfireGain );

		boomEnv += g * 1.4f;
		crackEnv += g * ( 0.6f + NextFloat() * 0.6f );
		boomDecay = ExpCoefficient( 0.008f + NextFloat() * 0.022f );    // 8-30ms: the pipe's bang
		crackDecay = ExpCoefficient( 0.0015f + NextFloat() * 0.004f );  // 1.5-5.5ms: the crack itself
		popBright = Math.Clamp( s.AfterfireBrightness * ( 0.7f + NextFloat() * 0.6f ), 0.05f, 1f );

		if ( size > 0.2f && NextFloat() < 0.5f )
			SchedulePop( size * ( 0.3f + NextFloat() * 0.4f ), 0.004f + NextFloat() * 0.025f );
	}

	static float SafeDoppler( float d ) => d <= 0.01f ? 1f : Math.Clamp( d, 0.4f, 2.5f );

	static float Lerp( float a, float b, float t ) => a + ( b - a ) * t;

	/// <summary>
	/// xorshift, 0-1. Deterministic and self-contained on purpose: the same seed must produce the
	/// same engine every run, and an offline dump must match what the game plays.
	/// </summary>
	float NextFloat()
	{
		rng ^= rng << 13;
		rng ^= rng >> 17;
		rng ^= rng << 5;
		return ( rng & 0xFFFFFF ) / (float)0x1000000;
	}

	/// <summary>Fixed-size circular buffer standing in for a length of pipe.</summary>
	sealed class DelayLine
	{
		readonly float[] buf;
		int write;

		public DelayLine( int capacity )
		{
			Capacity = Math.Max( 16, capacity );
			buf = new float[Capacity];
		}

		public int Capacity { get; }

		public float Read( int delay )
		{
			var i = write - delay;
			if ( i < 0 )
				i += Capacity;
			return buf[i];
		}

		public void Write( float v )
		{
			buf[write] = v;
			if ( ++write >= Capacity )
				write = 0;
		}

		/// <summary>
		/// Reads a fractional delay with 4-point Catmull-Rom (Hermite) interpolation between the two
		/// samples either side of it. Needs <paramref name="delay"/> of at least 2 and room for two
		/// taps past it, so callers clamp to that range.
		/// </summary>
		public float ReadHermite( float delay )
		{
			var n = (int)delay;
			var t = delay - n;
			var x0 = Tap( n - 1 );
			var x1 = Tap( n );
			var x2 = Tap( n + 1 );
			var x3 = Tap( n + 2 );

			var c1 = 0.5f * ( x2 - x0 );
			var c2 = x0 - 2.5f * x1 + 2f * x2 - 0.5f * x3;
			var c3 = 0.5f * ( x3 - x0 ) + 1.5f * ( x1 - x2 );
			return ( ( c3 * t + c2 ) * t + c1 ) * t + x1;
		}

		float Tap( int delay )
		{
			var i = write - delay;
			if ( i < 0 )
				i += Capacity;
			return buf[i];
		}

		public void Clear() => Array.Clear( buf );
	}
}
