using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>One RPM-banded engine sample for the crossfade mode: a loop recorded at (or authored
/// for) <see cref="Rpm"/>. At runtime neighbouring samples crossfade as the engine sweeps through
/// their bands, each pitch-bent slightly toward the true RPM.</summary>
public class EngineSample
{
	[Property] public SoundEvent Sound { get; set; }

	/// <summary>The RPM this sample represents (its "natural" pitch point).</summary>
	[Property] public float Rpm { get; set; } = 3000f;
}

/// <summary>
/// Sound FOUNDATION for a car - all the plumbing (loops, pitch/volume tracking, one-shots,
/// distance gating) with every actual sound left as an assignable <see cref="SoundEvent"/>
/// property. Unassigned events are simply skipped, so the component is safe to ship on every
/// car now and light up piece by piece as sound assets appear.
///
/// Channels:
///  - ENGINE, two selectable systems (<see cref="EngineMode"/>):
///      PitchShift - ONE loop (<see cref="EngineLoop"/>) pitch-swept from idle to redline.
///      Crossfade  - SEVERAL rpm-banded loops (<see cref="EngineSamples"/>) crossfaded by RPM,
///                   each bent only a little toward the exact RPM - the classic racing-game rig
///                   that stays natural across the whole rev range.
///  - EXHAUST loop: its own voice - burble volume biased to off-throttle, opens up with revs.
///  - TURBO: spool whine loop (volume/pitch follow boost) + BLOW-OFF one-shot on throttle lift
///    at boost.
///  - SKID loop (slip/drift), WIND loop (speed).
///  - One-shots: gear shift, surface and body impacts, nitro engage.
///
/// Works for the player and AI traffic alike; everything pauses beyond
/// <see cref="MaxAudibleDistance"/> so a 70-car scene doesn't mix 70 engines.
/// </summary>
[Title( "Car Sound" )]
[Category( "Physics" )]
[Icon( "volume_up" )]
public sealed partial class CarSound : Component, Component.ICollisionListener
{
	public enum EngineAudioMode
	{
		/// <summary>One engine loop, pitch swept across the rev range. Cheap, one asset.</summary>
		PitchShift,
		/// <summary>Several RPM-banded loops crossfaded, each bent only slightly - natural top end.</summary>
		Crossfade,
		/// <summary>ONE recording of a full idle-to-redline pull, scrubbed by RPM - see UpdateEngineSweep.</summary>
		Sweep,
		/// <summary>
		/// NO recording at all - the engine is synthesized from its own combustion events. See
		/// <see cref="CarEngineSynth"/>.
		///
		/// The three modes above are all the same idea with different amounts of tape: a recording
		/// stretched over a rev range. That model cannot represent engine LOAD, so pulling up a hill
		/// and coasting down it at the same revs sound identical; it cannot skip a combustion event,
		/// so the rev limiter has to be faked with a volume dip; and its harmonics slide up with
		/// pitch, which is the tell every pitch-shifted engine has. This mode replaces the model
		/// rather than the samples, which is also why it needs no engine recordings to sound right.
		/// </summary>
		Procedural,
	}

	// Was PARKED while there were no sound assets at all - no loops started, no one-shots fired,
	// OnUpdate returned immediately. Woken up now that engine audio is being fitted. Nothing is
	// forced on by this: every channel is an assignable SoundEvent and an unassigned one is
	// skipped by EnsureLoop, so a car with no sounds set is exactly as silent as before.
	// static readonly (not const) so the compiler doesn't flag the code as unreachable when it is
	// switched back off.
	static readonly bool TempDisabled = false;

	[RequireComponent] public Car Car { get; set; }

	/// <summary>Which engine sound system drives the engine channel.</summary>
	[Property, Group( "Engine" )] public EngineAudioMode EngineMode { get; set; } = EngineAudioMode.PitchShift;

	/// <summary>PitchShift mode: the single looping engine sound.</summary>
	[Property, Group( "Engine" )] public SoundEvent EngineLoop { get; set; }

	/// <summary>Crossfade mode: RPM-banded loops, ordered by RPM (sorted automatically). Two to
	/// five samples (e.g. idle 900, low 2500, mid 4200, high 6500) cover a full sweep.</summary>
	[Property, Group( "Engine" )] public List<EngineSample> EngineSamples { get; set; } = new();

	/// <summary>Engine pitch at idle RPM (PitchShift mode).</summary>
	[Property, Group( "Engine" )] public float EnginePitchMin { get; set; } = 0.65f;

	/// <summary>Engine pitch at redline (PitchShift mode).</summary>
	[Property, Group( "Engine" )] public float EnginePitchMax { get; set; } = 1.7f;

	/// <summary>Crossfade mode: how far a sample may be bent from its natural pitch. 0.3 = ±30%.
	/// Small values stay natural; the crossfade covers the gap between bands.</summary>
	[Property, Group( "Engine" ), Range( 0.05f, 0.6f )] public float CrossfadeBendLimit { get; set; } = 0.3f;

	/// <summary>Sweep mode: the single recording of one continuous pull from idle to redline.</summary>
	[Property, Group( "Engine Sweep" )] public SoundEvent EngineSweep { get; set; }

	/// <summary>Seconds into <see cref="EngineSweep"/> where the engine is at idle - trim off the handling noise or the starter at the head of the take.</summary>
	[Property, Group( "Engine Sweep" )] public float SweepIdleTime { get; set; } = 0f;

	/// <summary>Seconds into <see cref="EngineSweep"/> where it reaches the redline. 0 means "to the end of the file", read from SoundFile.Duration once it is loaded.</summary>
	[Property, Group( "Engine Sweep" )] public float SweepRedlineTime { get; set; } = 0f;

	/// <summary>
	/// Longest the micro-loop may get, in seconds of tape - the ceiling on the window below, used
	/// at low RPM where a revolution is long.
	///
	/// At a steady throttle the RPM stops moving but the tape does not, so the playhead runs ahead
	/// and has to be pulled back; the distance it is allowed to run is the length of that loop.
	/// Too long and the engine audibly climbs while the needle sits still.
	/// </summary>
	[Property, Group( "Engine Sweep" ), Range( 0.03f, 0.5f )] public float SweepWindow { get; set; } = 0.12f;

	/// <summary>
	/// Micro-loop length measured in ENGINE REVOLUTIONS rather than in seconds, which is what
	/// makes it shrink as the revs rise.
	///
	/// A fixed window is the wrong unit. The seam of the loop is only inaudible when it lands at
	/// the same point in the firing cycle it started from, and one revolution lasts 60/rpm
	/// seconds - 60 ms at 1000 rpm, 8.6 ms at 7000. Hold that window at a constant 0.12s and the
	/// loop covers two revolutions at idle and fourteen at the redline, so the seam wanders around
	/// the cycle and turns into a flutter exactly where the engine is loudest. Four revolutions
	/// gives 240 ms at idle and 34 ms at the top end: the loop shortens itself by a factor of
	/// seven across the range and always cuts on the same phase.
	/// </summary>
	[Property, Group( "Engine Sweep" ), Range( 1f, 12f )] public float SweepLoopRevolutions { get; set; } = 4f;

	/// <summary>Shortest the micro-loop may get, in seconds. Guards the top of the rev range, where four revolutions is only a few milliseconds and the seek rate would climb into the audio band itself.</summary>
	[Property, Group( "Engine Sweep" ), Range( 0.01f, 0.1f )] public float SweepWindowMin { get; set; } = 0.03f;

	/// <summary>
	/// How hard playback speed is bent to chase the RPM between seeks, in pitch per second of drift.
	///
	/// The pitch trim is what keeps the seeks rare: while the car is accelerating at roughly the
	/// rate of the original take the tape needs no correction at all, and a mild speed change
	/// absorbs the rest. Seeking is the fallback for when it cannot - a gearshift, a hard lift.
	/// </summary>
	[Property, Group( "Engine Sweep" ), Range( 0f, 4f )] public float SweepChaseGain { get; set; } = 1.5f;

	/// <summary>Maximum pitch deviation the chase may use. Beyond ±20% the take stops sounding like the engine it was recorded from, which is the whole reason for using a sweep.</summary>
	[Property, Group( "Engine Sweep" ), Range( 0f, 0.5f )] public float SweepMaxBend { get; set; } = 0.2f;

	/// <summary>Procedural mode: which engine this car has. Unassigned falls back to a generic four-cylinder rather than silence.</summary>
	[Property, Group( "Engine Procedural" )] public EngineAudioProfile EngineProfile { get; set; }

	/// <summary>Procedural mode: output level of the synthesized voice.</summary>
	[Property, Group( "Engine Procedural" ), Range( 0f, 2f )] public float ProceduralVolume { get; set; } = 1f;

	/// <summary>
	/// How much the engine voice is lifted at the top of the rev range, as a multiplier.
	///
	/// MEASURED, not taste. Rendering the profile at fixed revs gives a level curve that peaks
	/// around 3000 rpm and loses 5.4 dB by 6000: the pipe resonance sits near the firing frequency
	/// there, and above it the pulses fall out of the resonance band. Heard in the car that is
	/// "audible at low revs, muffled at the top" - the engine gets quieter exactly where it should
	/// be shouting. This puts the level back (1.0 = no correction, 1.8 = +5 dB at the redline).
	/// </summary>
	[Property, Group( "Engine Procedural" ), Range( 1f, 2.5f )] public float HighRpmGain { get; set; } = 1.8f;

	/// <summary>
	/// Fraction of the redline where <see cref="HighRpmGain"/> starts coming in. Below it the
	/// voice is left exactly as the profile renders it, so idle and midrange keep their balance.
	/// </summary>
	[Property, Group( "Engine Procedural" ), Range( 0f, 1f )] public float HighRpmStart { get; set; } = 0.55f;

	/// <summary>
	/// How far the PIPE is pulled back at the redline, as a multiplier (1 = not at all).
	///
	/// The other half of the top-end balance, and the half that was wrong: lifting the engine alone
	/// left the pipe louder than the engine above the midrange, which is heard as "up top the
	/// exhaust wins". The pipe owns the bottom of the range - that boom is the engine's whole
	/// character down there - but above <see cref="HighRpmStart"/> it has to hand the lead to the
	/// intake and the block, or the car just gets louder instead of higher.
	/// </summary>
	[Property, Group( "Engine Procedural" ), Range( 0.2f, 1f )] public float ExhaustHighRpmCut { get; set; } = 0.55f;

	/// <summary>
	/// Where the engine noise comes from, in the car's own space (x forward, y left, z up, units).
	///
	/// Loud, and it is not decoration. Unset, the voice sits at the car's origin - the middle of the
	/// floorpan - which puts the engine inside the cabin it is supposed to be in front of. The
	/// default is the engine bay of this car: a little ahead of the front axle and a little under
	/// the bonnet line. Intake roar, valvetrain and the compressor all leave from here, because from
	/// outside a car they are in the same place.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public Vector3 EngineSourceOffset { get; set; } = new( 30f, 0f, 14f );

	/// <summary>
	/// Where the exhaust noise comes from: the tailpipe, in car space.
	///
	/// The pipe and the engine are two different sources metres apart, and collapsing them into one
	/// was most of why this sounded like a sound effect attached to a car rather than a car making a
	/// sound. In a chase view the pipe is the near source and the engine is far; from the driver's
	/// seat it is the other way round, with the pipe arriving through the floor.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public Vector3 ExhaustSourceOffset { get; set; } = new( -62f, 0f, 10f );

	/// <summary>
	/// How much of the exhaust goes to the second voice at <see cref="ExhaustSourceOffset"/>.
	///
	/// A SPLIT, not a move. Handing the pipe's whole tract to a voice standing at the tailpipe was
	/// measured and heard to be wrong: the profile's character is almost entirely the exhaust
	/// (ExhaustGain 1.5 against intake 0.16, mechanical 0.025 and block 0.04), so what was left at
	/// the engine bay was a whisper with a turbo whine on it - "you can't hear the engine at all,
	/// only the exhaust". The pipe gains a POSITION here, it does not take the sound away from the
	/// car. 1 = the whole tract moves to the tailpipe, 0 = no second voice at all.
	/// </summary>
	[Property, Group( "Engine Procedural" ), Range( 0f, 1f )] public float ExhaustPipeShare { get; set; } = 0.7f;

	/// <summary>
	/// Give the exhaust its own synthesized voice at <see cref="ExhaustSourceOffset"/> instead of
	/// sharing the engine's voice.
	///
	/// Costs a second synth for that car, so it is spent only where it pays: the car being driven,
	/// where the player hears the two ends separately. Other cars keep one voice - from across a
	/// street nobody can tell which end of a car a noise came from, and the CPU is better spent on
	/// the cars closer in.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public bool SplitExhaustVoice { get; set; } = true;

	/// <summary>
	/// Procedural mode: synthesis rate. 44100 for the car you are driving; the director drops
	/// distant cars to half that, which halves their cost and is inaudible at range.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public int ProceduralSampleRate { get; set; } = 44100;

	/// <summary>
	/// Procedural mode: how many frames of audio to keep queued. Lower is tighter to the picture,
	/// higher survives frame spikes without clicking. Three frames is 50ms - about the limit before
	/// a gearshift starts to feel late.
	/// </summary>
	[Property, Group( "Engine Procedural" ), Range( 1f, 8f )] public float ProceduralBuffering { get; set; } = 3f;

	/// <summary>
	/// Procedural mode: how readily unburnt fuel lights in the hot pipe after a throttle lift, 0-1.
	/// 0 is a clean stock exhaust, high is a car that spits every time you come off the gas.
	/// </summary>
	[Property, Group( "Engine Procedural" ), Range( 0f, 1f )] public float BackfireTendency { get; set; } = 0.35f;

	/// <summary>
	/// Recorded exhaust pop, played when unburnt fuel lights in the pipe.
	///
	/// Optional, and it REPLACES the synthesized pop rather than joining it: the synth can produce
	/// the event perfectly well on its own, so playing both would be one bang layered on another,
	/// slightly out of step. Leave it empty to keep the pop fully procedural.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public SoundEvent BackfireSound { get; set; }

	/// <summary>Procedural mode: apply doppler to other cars' engines. Off for the car you are in, where there is no relative motion to hear anyway.</summary>
	[Property, Group( "Engine Procedural" )] public bool ProceduralDoppler { get; set; } = true;

	/// <summary>
	/// Distance (units) at which the listener counts as fully INSIDE the car, so the mix shifts to
	/// intake and mechanical noise heard through the bulkhead.
	///
	/// Must be tight enough to mean "within the bodyshell", because that is the only place the
	/// balance actually changes. The default of 60 was too generous and it is what made the engine
	/// sit level with the exhaust: this car's hood camera is 43 units out and its bumper camera 73,
	/// so both were reading as cabin views and getting a cabin mix - but a camera on the bonnet has
	/// no steel between it and the tailpipe. 16 units is about 40cm, i.e. genuinely inboard.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public float CabinInsideDistance { get; set; } = 16f;

	/// <summary>Distance (units) past which the listener is fully outside. Between this and <see cref="CabinInsideDistance"/> the two mixes cross-fade.</summary>
	[Property, Group( "Engine Procedural" )] public float CabinOutsideDistance { get; set; } = 60f;

	/// <summary>
	/// The cabin as a box in the car's own space (x forward, y left, z up): centre and half sizes.
	/// Leave the size at zero to keep the distance test above.
	///
	/// The distance test measures from the car's origin, which sits well below and behind where anyone's
	/// head is: from the driver's seat it read the listener as only ~85% inside, and it counted the
	/// bonnet camera as nearly 40% inside. A box around the seats says what is meant - inside or not -
	/// and fades out only over <see cref="CabinFadeDistance"/> beyond its walls.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public Vector3 CabinCenter { get; set; } = new( -2f, 0f, 26f );

	/// <summary>Half sizes of the cabin box, units. Zero = use the distance test.</summary>
	[Property, Group( "Engine Procedural" )] public Vector3 CabinExtents { get; set; } = new( 18f, 22f, 30f );

	/// <summary>How far outside the cabin box the cabin sound fades to fully outside, units.</summary>
	[Property, Group( "Engine Procedural" )] public float CabinFadeDistance { get; set; } = 8f;

	/// <summary>
	/// How point-like the engine is allowed to become at close range. 1 keeps it a hard point
	/// source; lower spreads it across the stereo image.
	///
	/// Panning treats every voice as a point, and a point one metre to your left is panned hard
	/// left - so from a close camera the engine swings across the stereo field as the car turns,
	/// which is heard as the sound being squashed into one side. A car's engine at that range is a
	/// large source radiating through a body wrapped around you, so some widening is honest.
	///
	/// Some, not all. This sat at 0.25 and that was most of "the engine sounds like it is inside
	/// the cabin": three quarters of the voice was played flat, i.e. with no direction at all, so
	/// the engine had no place in the world and arrived from inside the listener's head no matter
	/// where the source actually was. 0.6 keeps it wide up close and still lets the front/rear
	/// split be heard for what it is.
	/// </summary>
	[Property, Group( "Engine Procedural" ), Range( 0f, 1f )] public float ProceduralMinSpatial { get; set; } = 0.6f;

	/// <summary>
	/// The same blend for the car you sit in, faded in by the cabin amount.
	///
	/// From the seat the engine does not reach you as a point in the bay: it comes through the
	/// bulkhead, the floor and the panels all round, and the cabin's own air rings with it. At
	/// <see cref="ProceduralMinSpatial"/> 0.6 the engine voice stayed a point half a metre in front of
	/// the dash, and the exhaust voice one at the tailpipe - heard as the sound coming out of the middle
	/// of the engine instead of filling the car. Lower spreads it round the listener. Not 0: the note
	/// on ProceduralMinSpatial is why - played fully flat it sits inside your head, not around it.
	/// </summary>
	[Property, Group( "Engine Perspective" ), Range( 0f, 1f )] public float CabinSpatial { get; set; } = 0.25f;

	/// <summary>
	/// How far (units) a camera can be and still count as attached to this car - the reach of the
	/// chase view, plus room for it to swing out.
	///
	/// Must comfortably clear the view rig's own framing, and 220 did not: the chase camera sits
	/// roughly 240 units back, so on the chase view the car being driven stopped counting as the
	/// player's. That cost it three things at once - it dropped to the half-rate voice meant for other
	/// cars, its panning stopped widening, and it started attenuating with distance, which is why the
	/// chase view sounded weak. Generous on purpose: being slightly wrong here is much cheaper than
	/// being wrong the other way.
	///
	/// Since the distance is now measured from the ear rather than the camera (see
	/// <see cref="CarAudioEar"/>), the margin here is larger than it looks - the ear sits a fraction of
	/// the way out, so the boom would have to grow several times over before this threshold mattered.
	/// </summary>
	[Property, Group( "Engine Procedural" )] public float ChaseWidenDistance { get; set; } = 450f;

	/// <summary>
	/// Distance (units) at which the CHASE balance is fully in effect.
	///
	/// A chase camera is a third vantage point, not a midpoint between the other two. Sitting behind
	/// the car it is the one place aimed straight down the tailpipe, so the pipe swamps everything -
	/// but it is also the view the game is normally played in, where the engine has a job to do:
	/// telling you the revs. So the pipe is pulled back and the intake and valvetrain pushed up,
	/// which is a deliberate departure from what a microphone there would pick up.
	/// </summary>
	/// <remarks>
	/// Measured to the EAR, not the camera - see <see cref="CarAudioEar"/>. That is why this is much
	/// smaller than the chase camera's own distance: with the default EarFraction the ear sits about
	/// a third of the way out, so 247 units of camera becomes 87 units of listener. Tuned against the
	/// camera it left the chase mix only ~38% applied in the very view it was tuned for.
	/// Changing EarFraction moves this too.
	/// </remarks>
	[Property, Group( "Engine Perspective" )] public float ChaseBalanceDistance { get; set; } = 85f;

	/// <summary>
	/// Overall level of the engine in the chase view, relative to the close cameras.
	///
	/// Separate from the tract mixes so loudness and balance can be set independently - which
	/// matters, because they were confused once already. The chase view first read as "too quiet",
	/// and it was: distance attenuation and the half-rate voice were both wrongly applied to the
	/// player's own car. But once those were fixed the remaining complaint was AIR, not level, and
	/// pushing the level further would have chased the wrong thing. With the noise taken out the
	/// engine reads more clearly at a lower level than it did at a higher one.
	/// </summary>
	[Property, Group( "Engine Perspective" ), Range( 0f, 1.5f )] public float ChaseVolume { get; set; } = 0.7f;

	[Property, Group( "Engine Perspective" ), Range( 0f, 2f )] public float ChaseExhaustMix { get; set; } = 0.6f;
	/// <summary>
	/// Was 5.2, and it was most of the "air" complaint: with the intake's noise unfiltered, multiplying it
	/// five times over put a rushing hiss above the pipe. The engine block path now carries the revs in
	/// this view, so the intake only has to add its roar.
	/// </summary>
	[Property, Group( "Engine Perspective" ), Range( 0f, 6f )] public float ChaseIntakeMix { get; set; } = 2.2f;
	[Property, Group( "Engine Perspective" ), Range( 0f, 6f )] public float ChaseMechMix { get; set; } = 1.4f;

	/// <summary>Engine-block level in the chase view - the firing rhythm with no air in it, which is what carries the revs from back there.</summary>
	[Property, Group( "Engine Perspective" ), Range( 0f, 3f )] public float ChaseBodyMix { get; set; } = 1.3f;

	/// <summary>Turbo level in the chase view, on top of <see cref="ChaseVolume"/>. The compressor is at the front of the car.</summary>
	[Property, Group( "Engine Perspective" ), Range( 0f, 2f )] public float ChaseTurboMix { get; set; } = 0.6f;

	/// <summary>Balance in the cabin - the pipe is outside a steel box, the intake and valvetrain are the other side of the bulkhead.</summary>
	[Property, Group( "Engine Perspective" ), Range( 0f, 2f )] public float CabinExhaustMix { get; set; } = 0.55f;
	[Property, Group( "Engine Perspective" ), Range( 0f, 6f )] public float CabinIntakeMix { get; set; } = 1.35f;
	[Property, Group( "Engine Perspective" ), Range( 0f, 6f )] public float CabinMechMix { get; set; } = 1.3f;

	/// <summary>Engine-block level in the cabin - it is bolted to the same shell you are sitting in.</summary>
	[Property, Group( "Engine Perspective" ), Range( 0f, 3f )] public float CabinBodyMix { get; set; } = 1.3f;
	[Property, Group( "Engine Perspective" ), Range( 0f, 2f )] public float CabinTurboMix { get; set; } = 1f;

	/// <summary>
	/// Dedicated cabin pass gain for the transmission / straight-cut gearbox whine. In a rally cockpit
	/// the gearbox is bolted to the steel tunnel beside the driver and leads the interior mix on both
	/// acceleration and overrun.
	/// </summary>
	[Property, Group( "Cabin Mix" ), Range( 0.5f, 4f )] public float CabinTransmissionGain { get; set; } = 1.85f;

	/// <summary>
	/// Dedicated cabin pass level for engine-bay layers (intake, block, mechanical, turbo) inside the
	/// cockpit. Kept warm and clearly audible underneath the transmission whine - never muted to zero.
	/// </summary>
	[Property, Group( "Cabin Mix" ), Range( 0.1f, 2f )] public float CabinEngineGain { get; set; } = 0.68f;

	/// <summary>
	/// Dedicated cabin pass level for exhaust rumble and overrun/limiter backfire pops heard through
	/// the floorpan and rear bulkhead. Clearly audible, never muted to zero.
	/// </summary>
	[Property, Group( "Cabin Mix" ), Range( 0.1f, 2f )] public float CabinExhaustGain { get; set; } = 0.58f;

	/// <summary>
	/// Dedicated cabin pass attenuation for exterior road/weather layers (tire skid, wind, world
	/// ambience). Reduces exterior wash inside the bodyshell while preserving clear surface feedback.
	/// </summary>
	[Property, Group( "Cabin Mix" ), Range( 0.1f, 1.5f )] public float CabinExteriorGain { get; set; } = 0.52f;

	/// <summary>Engine volume with the throttle released (coasting burble).</summary>
	[Property, Group( "Engine" ), Range( 0f, 1f )] public float EngineVolumeCoast { get; set; } = 0.35f;

	/// <summary>Engine volume at full throttle.</summary>
	[Property, Group( "Engine" ), Range( 0f, 1f )] public float EngineVolumeFull { get; set; } = 1f;

	/// <summary>Looping exhaust note - a separate voice from the engine, so the burble can sit
	/// behind the car while the intake/mechanical noise sits at the engine.</summary>
	[Property, Group( "Exhaust" )] public SoundEvent ExhaustLoop { get; set; }

	/// <summary>Exhaust volume off-throttle. Deliberately HIGHER than a naive mix - overrun burble
	/// is most of an exhaust's character.</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 1f )] public float ExhaustVolumeCoast { get; set; } = 0.55f;

	/// <summary>Exhaust volume at full throttle.</summary>
	[Property, Group( "Exhaust" ), Range( 0f, 1f )] public float ExhaustVolumeFull { get; set; } = 1f;

	/// <summary>Turbo spool whine loop - volume and pitch follow boost pressure.</summary>
	[Property, Group( "Turbo" )] public SoundEvent TurboWhineLoop { get; set; }

	/// <summary>Blow-off valve one-shot, fired on throttle lift while boost is up.</summary>
	[Property, Group( "Turbo" )] public SoundEvent BlowoffSound { get; set; }

	/// <summary>
	/// One-shot for the moment boost first comes up - the valve seating as the turbo reaches working
	/// pressure. A small mechanical detail, not an event in its own right, so it sits well below the
	/// blow-off in level.
	/// </summary>
	[Property, Group( "Turbo" )] public SoundEvent SpoolClickSound { get; set; }

	/// <summary>How far boost must fall, as a fraction of the trigger, before the click can fire again. Well below 1 on purpose - see UpdateSpoolClick.</summary>
	const float SpoolClickRearmFraction = 0.6f;

	/// <summary>Fraction of peak boost at which <see cref="SpoolClickSound"/> fires.</summary>
	[Property, Group( "Turbo" ), Range( 0.1f, 0.95f )] public float SpoolClickBoost { get; set; } = 0.5f;

	/// <summary>Whine pitch at zero boost.</summary>
	[Property, Group( "Turbo" )] public float TurboPitchMin { get; set; } = 0.8f;

	/// <summary>Whine pitch at peak boost.</summary>
	[Property, Group( "Turbo" )] public float TurboPitchMax { get; set; } = 1.6f;

	/// <summary>Boost fraction (of peak) required for a throttle lift to fire the blow-off.</summary>
	[Property, Group( "Turbo" ), Range( 0f, 1f )] public float BlowoffBoostFraction { get; set; } = 0.35f;

	/// <summary>Level of the blow-off one-shot at full boost. The recording is mastered loud; at 1 it sat above the engine on every lift.</summary>
	[Property, Group( "Turbo" ), Range( 0f, 1f )] public float BlowoffVolume { get; set; } = 0.45f;

	/// <summary>Gear whine loop - the transmission's own voice. Pitch follows ROAD speed (output
	/// shaft), not engine RPM, and it's loudest on engine-braking overrun - the classic straight-cut
	/// whine you hear when a rally car lifts off.</summary>
	[Property, Group( "Transmission" )] public SoundEvent TransmissionLoop { get; set; }

	/// <summary>Whine pitch at standstill / at <see cref="TransFullSpeedKmh"/>.</summary>
	[Property, Group( "Transmission" )] public float TransPitchMin { get; set; } = 0.75f;
	[Property, Group( "Transmission" )] public float TransPitchMax { get; set; } = 2.15f;

	/// <summary>
	/// Speed (km/h) at which the whine reaches its full pitch and presence.
	///
	/// Calibrated for rally stage speeds (~165-195 km/h) so the straight-cut gear whine builds
	/// decisively through mid-range and screams near 200 km/h while still climbing smoothly past it.
	/// </summary>
	[Property, Group( "Transmission" )] public float TransFullSpeedKmh { get; set; } = 185f;

	/// <summary>
	/// Shape of the build-up, as an exponent. 1 is a straight line; above 1 the whine holds back at
	/// low speed and gathers later, which is what makes it feel like it is winding up rather than
	/// simply being faded in.
	/// </summary>
	[Property, Group( "Transmission" ), Range( 0.5f, 3f )] public float TransBuildCurve { get; set; } = 1.1f;

	/// <summary>
	/// How much of the whine's PITCH comes from engine revs rather than road speed, 0-1.
	///
	/// Road speed alone is the output shaft, and it does not change when you shift - so the whine
	/// glides straight through a gearchange as if nothing happened. The gears that actually sing are
	/// driven off the input shaft, which follows the engine, so a real box drops its note on every
	/// upshift and jumps on every downshift. Mixing some revs in puts that back.
	/// </summary>
	[Property, Group( "Transmission" ), Range( 0f, 1f )] public float TransRpmInfluence { get; set; } = 0.3f;

	/// <summary>Whine volume under power.</summary>
	[Property, Group( "Transmission" ), Range( 0f, 1f )] public float TransVolumeAccel { get; set; } = 0.42f;

	/// <summary>Whine volume on overrun (throttle lifted, still rolling) - the signature moment.</summary>
	[Property, Group( "Transmission" ), Range( 0f, 1f )] public float TransVolumeDecel { get; set; } = 0.75f;

	/// <summary>Gearbox tunnel position in car local space (x forward, y left, z up, units).</summary>
	[Property, Group( "Transmission" )] public Vector3 TransmissionSourceOffset { get; set; } = new( 8f, 0f, 8f );

	/// <summary>Looping tire squeal, faded in while slipping/drifting.</summary>
	[Property, Group( "Loops" )] public SoundEvent SkidLoop { get; set; }

	/// <summary>Looping wind/road noise, volume follows speed.</summary>
	[Property, Group( "Loops" )] public SoundEvent WindLoop { get; set; }

	/// <summary>
	/// Looping metal-on-concrete scrape, faded in while the car is dragging along a wall.
	///
	/// Distinct from <see cref="CollisionSound"/>, which is the bang of arriving at a wall. Grinding
	/// down one is a continuous event lasting as long as the contact does, and firing one-shots for
	/// it would either machine-gun or fall silent between contacts.
	/// </summary>
	[Property, Group( "Loops" )] public SoundEvent ScrapeLoop { get; set; }

	/// <summary>Speed (km/h) at which the wall scrape reaches full volume.</summary>
	[Property, Group( "Loops" )] public float ScrapeFullSpeedKmh { get; set; } = 90f;

	/// <summary>Fallback one-shot for any gear change (used when the specific up/down slot is empty).</summary>
	[Property, Group( "One-shots" )] public SoundEvent ShiftSound { get; set; }

	/// <summary>One-shot on an UPSHIFT (clutch-kick / lever clack going up the box).</summary>
	[Property, Group( "One-shots" )] public SoundEvent ShiftUpSound { get; set; }

	/// <summary>One-shot on a DOWNSHIFT (rev-match blip character).</summary>
	[Property, Group( "One-shots" )] public SoundEvent ShiftDownSound { get; set; }

	/// <summary>One-shot on a hard collision - volume scales with impact speed.</summary>
	[Property, Group( "One-shots" )] public SoundEvent CollisionSound { get; set; }

	/// <summary>One-shot when nitro kicks in.</summary>
	[Property, Group( "One-shots" )] public SoundEvent NitroSound { get; set; }

	/// <summary>Speed (km/h) at which the wind loop reaches full volume.</summary>
	[Property, Group( "Mix" )] public float WindFullSpeedKmh { get; set; } = 140f;

	/// <summary>Loops beyond this distance (meters) from the listener are PAUSED outright -
	/// with a scene full of AI cars this is what keeps the mix (and the voice count) sane.</summary>
	[Property, Group( "Mix" )] public float MaxAudibleDistance { get; set; } = 120f;

	/// <summary>How fast loop volumes chase their targets, per second - smooths starts/stops so
	/// slip flicker or throttle stabs don't click.</summary>
	[Property, Group( "Mix" )] public float VolumeResponse { get; set; } = 8f;

	SoundHandle engine;                              // PitchShift mode voice
	readonly List<SoundHandle> engineBand = new();   // Crossfade mode voices, aligned to sortedSamples
	List<EngineSample> sortedSamples;
	SoundHandle exhaust;
	SoundHandle turbo;
	SoundHandle trans;
	SoundHandle skid;
	SoundHandle scrape;
	SoundHandle nitro;
	SoundHandle wind;

	EngineVoice voice;                  // Procedural mode, engine side (intake, mech, block, turbo)
	EngineVoice voiceExhaust;           // Procedural mode, pipe side - a second voice at the tailpipe
	Vector3 lastListenerPos;
	bool haveListenerPos;
	float listenerSpeedAlong;
	float backfireWindow;               // seconds left in which a lift can still spit
	float loadBeforeLift;
	float backfireLimiterCooldown;

	float engineVol;
	float exhaustVol;
	float turboVol;
	float transVol;
	float transPitch;
	float skidVol;
	float scrapeVol;
	float windVol;
	int lastGearNum;
	bool nitroWasActive;
	bool warnedNoProfile;
	bool spoolClicked;
	float prevThrottle;
	float cabinSmooth = 1f;              // slewed CabinAmount(), see CabinAmount
	float cabinSmoothTime = float.MinValue;
	bool publishingCabin;                // this car last spoke for the world bus's cabin - see PublishCabin
	bool audible = true;
	bool restoreCollisionSounds;

	// The car the camera rides in, and its transform in the frame the camera was last placed - see CameraFramePoint.
	static CarSound listenerCarrier;
	Transform cameraFrameTransform;
	bool haveCameraFrame;

	[ConVar( "backfire_cabin_debug", Help = "Debug: on-screen cabin amount and where the listener sits in the car (0/1)" )]
	public static bool CabinDebug { get; set; }

	protected override void OnStart()
	{
		lastGearNum = Car?.CurrentGear ?? 0;

		SilenceStrayListeners();

		// Where the voices are being routed, once, in the log. A bus that is missing, muted or
		// disconnected makes a working synth sound broken, and there is no way to tell from inside
		// the game which of those it is.
		Log.Info( $"[CarSound] {GameObject?.Name}: buses {( CarAudioMixers.Describe() )}" );

		// crossfade bands must be in RPM order for the neighbour search; don't trust hand entry
		sortedSamples = new List<EngineSample>( EngineSamples ?? new() );
		sortedSamples.RemoveAll( s => s?.Sound is null || s.Rpm <= 1f );
		sortedSamples.Sort( ( a, b ) => a.Rpm.CompareTo( b.Rpm ) );
		for ( var i = 0; i < sortedSamples.Count; i++ )
			engineBand.Add( default );
	}

	/// <summary>
	/// Takes the stray <see cref="AudioListener"/> out of the way so the mix listens from the CAMERA.
	///
	/// A listener is a promise about where the player's ears are, and a scene may only keep the one
	/// that is telling the truth. The car prefab carries a listener on its own camera object - a
	/// leftover from when that object was the view - and it sits at a fixed offset in the car's
	/// space, roughly four metres behind and a metre above the boot. Nothing moves it: the view is
	/// driven by a different camera entirely. The result was measured, not guessed: the rendering
	/// camera stood at the driver's eyes while the whole mix was spatialised from behind the
	/// tailgate, so in the cockpit you saw out of the windscreen and heard the engine from outside
	/// the back of the car.
	///
	/// With no listener alive the engine hears from the camera, which is the picture by definition -
	/// cockpit, bonnet, bumper or the chase boom, whichever is rendering. That also makes
	/// <see cref="CarAudioEar.ListenerPosition"/> agree with the spatialisation by construction
	/// instead of by luck, since its fallback is the same camera.
	/// </summary>
	void SilenceStrayListeners()
	{
		foreach ( var listener in Components.GetAll<AudioListener>( FindMode.EverythingInSelfAndDescendants ) )
		{
			if ( !listener.Enabled )
				continue;

			listener.Enabled = false;
			Log.Info( $"[CarSound] {GameObject?.Name}: disabled the AudioListener on '{listener.GameObject?.Name}' - the mix listens from the camera." );
		}
	}

	protected override void OnEnabled()
	{
		// The engine otherwise queues both surface sounds in addition to our impact.
		var body = GetComponent<Rigidbody>( true );
		restoreCollisionSounds = body.IsValid() && !body.RigidbodyFlags.HasFlag( RigidbodyFlags.DisableCollisionSounds );
		if ( restoreCollisionSounds )
			body.RigidbodyFlags |= RigidbodyFlags.DisableCollisionSounds;
	}

	protected override void OnDisabled()
	{
		if ( restoreCollisionSounds && GetComponent<Rigidbody>( true ) is { } body )
			body.RigidbodyFlags &= ~RigidbodyFlags.DisableCollisionSounds;
		restoreCollisionSounds = false;
		StopSurfaceTires();
	}

	protected override void OnDestroy()
	{
		StopSurfaceTires();

		if ( publishingCabin )
		{
			publishingCabin = false;
			CarAudioMixers.SetCabin( 0f );
		}
		if ( listenerCarrier == this )
			listenerCarrier = null;

		// Null-safe: when the component was never enabled (CarSound ships disabled on the prefab) the
		// sound handles were never created, so a plain .Stop() here threw an NRE on every teardown -
		// including every car the race system despawns to build its grid.
		voice?.Close();
		voice = null;
		voiceExhaust?.Close();
		voiceExhaust = null;

		engine?.Stop();
		exhaust?.Stop();
		turbo?.Stop();
		trans?.Stop();
		skid?.Stop();
		scrape?.Stop();
		nitro?.Stop();
		wind?.Stop();

		if ( engineBand is not null )
		{
			foreach ( var h in engineBand )
				h?.Stop();
		}
	}

	/// <summary>
	/// Remembers where the car stood while the camera was being placed for this frame.
	///
	/// Every view puts the camera at render time - the chase camera and the pinned views in their own
	/// OnPreRender, the seated player's view in the engine's camera pipeline - so in the next OnUpdate
	/// the camera is still where it was put against LAST frame's car, while the car has moved on.
	/// Measured in the car's current space, the listener therefore slid backwards by speed times frame
	/// time: ~26 units at 145 km/h and 60 fps, enough to carry a cockpit ear out through the back of the
	/// cabin box and switch the whole cabin mix off at speed. The car does not move during the render
	/// stage, so this transform is the one the camera was placed against, whichever runs first.
	/// </summary>
	protected override void OnPreRender()
	{
		if ( Car is null )
			return;

		cameraFrameTransform = WorldTransform;
		haveCameraFrame = true;

		var carries = Car.UsesSeats ? LocalPlayerSeated() : IsPlayerCar();
		if ( carries )
			listenerCarrier = this;
		else if ( listenerCarrier == this )
			listenerCarrier = null;
	}

	/// <summary>
	/// A point read from the camera during the update phase, moved to where it is NOW: kept at the same
	/// place in the space of the car the camera rides in. Unchanged when the camera rides in no car.
	/// See <see cref="OnPreRender"/>.
	/// </summary>
	public static Vector3 CameraFramePoint( Vector3 point )
	{
		var carrier = listenerCarrier;
		if ( !carrier.IsValid() || !carrier.haveCameraFrame )
			return point;

		return carrier.WorldTransform.PointToWorld( carrier.cameraFrameTransform.PointToLocal( point ) );
	}

	/// <summary>Where the world is heard from, in this frame - see <see cref="CameraFramePoint"/>.</summary>
	Vector3 ListenerPosition() => CameraFramePoint( CarAudioEar.ListenerPosition( Scene ) );

	protected override void OnUpdate()
	{
		if ( TempDisabled || Car is null )
			return;

		// distance gate: beyond earshot every loop pauses (not volume-zero - PAUSED, so the
		// mixer isn't even asked to consider it). One gate for every loop this car owns.
		var listener = ListenerPosition();
		var dist = listener.Distance( WorldPosition );
		var shouldBeAudible = dist < MaxAudibleDistance * 39.3701f;
		if ( shouldBeAudible != audible )
		{
			audible = shouldBeAudible;
			SetPaused( !audible );
		}
		if ( !audible )
			return;

		if ( CabinDebug && listenerCarrier == this )
			DrawCabinDebug();

		var throttle = MathF.Abs( Car.ThrottleInput );

		// Target engine volume based on throttle / load
		var targetVol = MathX.Lerp( EngineVolumeCoast, EngineVolumeFull, throttle );

		// Shifting dip (clutch disconnects engine momentarily).
		//
		// A dip, not a hole. At 0.6 the level fell by more than a third for as long as the shift
		// lasted, and on top of the synth's own fuel cut that read as the engine quitting between
		// gears rather than being cut for a moment. 0.8 is still plainly audible as a change of
		// state - which is the job, it tells you the box is working - without the silence.
		if ( Car.IsShifting )
		{
			targetVol *= 0.80f;
		}

		// Rev limiter staccato chop (~14 Hz pulsing bounce like Underground 2)
		if ( Car.IsRevLimiting )
		{
			float limiterPhase = MathF.Sin( Time.Now * 14f * MathF.PI * 2f );
			if ( limiterPhase > 0f )
				targetVol *= 0.48f;
		}

		// Asymmetric response: fast aggressive attack under throttle (16/s), smooth decay into coast (6/s)
		float attackDecayRate = targetVol > engineVol ? 16f : 6f;
		var dt = MathF.Min( 1f, Time.Delta * attackDecayRate );
		engineVol = MathX.Lerp( engineVol, targetVol, dt );

		var procedural = EngineMode == EngineAudioMode.Procedural;
		var mine = IsPlayerCar();
		var cabin = PublishCabin( CabinAmount() );

		// Switching modes at runtime is the whole point of keeping the sampled ones - it is how you
		// A/B the synth against the old sound. Without this the synthesized voice keeps playing
		// underneath after switching away from it, and you are comparing the sample against both.
		if ( !procedural && voice is not null )
		{
			voice.Close();
			voice = null;
			voiceExhaust?.Close();
			voiceExhaust = null;
		}

		if ( procedural )
			UpdateEngineProcedural( throttle, cabin, mine );
		else if ( EngineMode == EngineAudioMode.Crossfade && sortedSamples.Count > 0 )
			UpdateEngineCrossfade( cabin );
		else if ( EngineMode == EngineAudioMode.Sweep && EngineSweep is not null )
			UpdateEngineSweep( cabin );
		else
			UpdateEnginePitchShift( cabin );

		// The synth already produces the exhaust tract and the compressor whine - layering the
		// sampled versions on top would be the same sound twice, out of phase with itself.
		if ( !procedural )
		{
			UpdateExhaust( dt, throttle, cabin );
			UpdateTurbo( throttle, cabin, mine );
			UpdateBackfire( throttle, cabin, mine );
		}
		else
		{
			// Mirror of the switch-away case above: the sampled engine/exhaust/turbo loops are
			// simply no longer updated in this mode, but "not updated" is not "stopped" - a loop
			// left running keeps looping. Stop them once, here, rather than leaving the old engine
			// droning under the synthesized one.
			StopSampledEngineLoops();
			UpdateBlowoffOnly( throttle, cabin, mine );
		}

		UpdateTransmission( dt, throttle, cabin, mine );
		UpdateSurfaceTires( dt, cabin, mine );
		UpdateSkid( dt, cabin, mine );
		UpdateScrape( dt, cabin, mine );
		UpdateWind( dt, cabin, mine );
		UpdateOneShots( cabin, mine );

		prevThrottle = throttle;
	}

	// ---- engine system 1: one loop, wide pitch sweep ----

	void UpdateEnginePitchShift( float cabin )
	{
		if ( !EnsureLoop( EngineLoop, ref engine, CarAudioMixers.Engine ) )
			return;

		float pitchMod = 1f;
		if ( Car.IsRevLimiting )
		{
			pitchMod += MathF.Sin( Time.Now * 14f * MathF.PI * 2f ) * 0.035f;
		}

		engine.Pitch = MathX.Lerp( EnginePitchMin, EnginePitchMax, RpmFraction() ) * pitchMod;
		engine.Volume = engineVol * CabinEngineScale( cabin );
		engine.Position = SourceAt( EngineSourceOffset );
	}

	// ---- engine system 4: synthesized from the engine's own combustion events ----

	/// <summary>Cabin fraction by which split exhaust share finishes ramping to zero (leaves a brief silent tail before closing the second voice).</summary>
	const float CabinExhaustFadeEnd = 0.94f;

	/// <summary>Cabin threshold above which the dedicated single-pass cabin synth closes the second exhaust voice.</summary>
	const float CabinSinglePassThreshold = 0.98f;

	/// <summary>
	/// Feeds the procedural voice. This method does no DSP - it translates what the car is doing
	/// into the synth's terms and keeps the stream fed. The sound itself lives in
	/// <see cref="CarEngineSynth"/>, which knows nothing about the game.
	/// </summary>
	void UpdateEngineProcedural( float throttle, float cabin, bool mine )
	{
		// Voice budget. Synthesis costs per sample whether or not anyone is listening closely, so a
		// junction full of traffic has to be capped - see EngineVoiceBudget. The car being driven is
		// exempt: it is the one engine that must never drop out.
		if ( !EngineVoiceBudget.Claim( voice is not null && voice.IsOpen ) && !mine )
		{
			CloseProceduralVoices();
			return;
		}

		var settings = EngineProfile?.ToSettings() ?? EngineAudioProfile.Default;

		if ( voice is null || !voice.IsOpen )
		{
			// Also the recovery path: streams do not survive a scene reload or an audio device
			// change, and a dead voice is silent forever unless it is reopened.
			CloseProceduralVoices();

			// Say so, once, if the profile did not load. Falling back to the default is the right
			// behaviour - a car should make a noise rather than none - but it is also silent about
			// being wrong, and the fallback is a generic four-cylinder: an inline-three would come
			// out with the wrong firing rate and the wrong tracts while sounding entirely plausible.
			if ( EngineProfile is null && !warnedNoProfile )
			{
				warnedNoProfile = true;
				Log.Warning( $"[CarSound] {GameObject?.Name}: no EngineAudioProfile loaded - " +
					$"synthesizing with the built-in default (4-cylinder), not this car's engine." );
			}

			// LOD: the car you are in gets the full rate, everything else half. Halving the rate
			// halves the cost, and what it costs you is content above ~11kHz - which distance and
			// air absorption have already taken out of a car you are hearing from across a street.
			var rate = mine ? ProceduralSampleRate : ProceduralSampleRate / 2;

			voice = OpenVoice( settings, rate, EngineSourceOffset );

			if ( voice is null )
				return;
		}

		// DEDICATED SINGLE-PASS CABIN SYNTH vs EXTERIOR SPLIT EXHAUST.
		// Outside the car (3rd-person chase / close exterior), SplitExhaustVoice puts a second voice
		// at the tailpipe for front/rear spatial separation. Inside the cabin both voices already
		// collapse to CabinSpatial with no attenuation/occlusion, so running two 44.1 kHz synths on
		// the main thread doubles CPU cost (88,200 vs 44,100 samples/sec) for zero spatial payoff.
		// As `cabin` slews 0 -> 1 (~150ms), `pipeShare` finishes ramping to 0 by CabinExhaustFadeEnd
		// so `voiceExhaust` is silent before it closes at CabinSinglePassThreshold (click-free).
		var rawShare = SplitExhaustVoice && mine ? MathX.Clamp( ExhaustPipeShare, 0f, 1f ) : 0f;
		var split = SplitExhaustVoice && mine && cabin < CabinSinglePassThreshold;
		var pipeShare = split
			? rawShare * MathX.Clamp( 1f - cabin / CabinExhaustFadeEnd, 0f, 1f )
			: 0f;

		if ( split && ( voiceExhaust is null || !voiceExhaust.IsOpen ) )
		{
			voiceExhaust?.Close();
			voiceExhaust = OpenVoice( settings, ProceduralSampleRate, ExhaustSourceOffset );
			split = voiceExhaust is not null;
			if ( !split )
				pipeShare = 0f;
		}
		else if ( !split && voiceExhaust is not null )
		{
			voiceExhaust.Close();
			voiceExhaust = null;
		}

		// BACKFIRE. Lifting off with the engine hot and loaded leaves unburnt fuel in the pipe; it
		// lights a moment later. Also triggers pops on rev limiter and downshift.
		var chance = UpdateBackfire( throttle, cabin, mine );

		var peakBoost = Car.TurboPeakBoost;
		var (ex, intake, mech, body, turboMix) = PerspectiveMix( cabin );

		var rpmLoud = MathF.Max( 0.1f, RpmLoudness() );
		var exLoud = ExhaustLoudness();

		voice.SetVolume( ProceduralVolume * rpmLoud );
		voiceExhaust?.SetVolume( ProceduralVolume * exLoud );

		// Routing is re-applied every frame, not once at open. A voice opened before the audio
		// system has a master mixer (which is the normal case in OnStart / the first frames of a
		// scene) lands on the default bus and would stay there forever: the tree is built a moment
		// later, the voice already has its mixer, and nothing ever revisits it. Assigning a
		// property costs nothing, and the log line in OnStart names the tree so the case is visible
		// when it happens.
		voice.SetMixer( CarAudioMixers.Engine );
		voiceExhaust?.SetMixer( CarAudioMixers.Engine );

		// PANNING. The car being driven is widened all the way, by design; every other car is
		// widened only as it comes near.
		//
		// Panning treats a voice as a point, and at close range that point is too small to be
		// honest: a hard-panned point source a metre to one side is what a fly sounds like, not a
		// car you are sitting in. Lowering the blend spreads it across the image, so a car right
		// next to you wraps around you instead of snapping to one speaker. Other cars still fall
		// off to full 3D with distance, because for them the direction IS the information.
		var own = mine
			? 1f
			: MathX.Clamp( 1f - ListenerPosition().Distance( WorldPosition ) / ChaseWidenDistance, 0f, 1f );

		var spatial = MathX.Lerp( 1f, ProceduralMinSpatial, own );

		// Inside, the car you sit in fills the cabin rather than sounding from the bay - see CabinSpatial.
		if ( mine )
			spatial = MathX.Lerp( spatial, CabinSpatial, cabin );

		voice.SetSpatial( spatial );
		voiceExhaust?.SetSpatial( spatial );

		// Your own engine does not get quieter because you chose a camera further back. Every other
		// car still falls off normally - for them, distance is information.
		voice.SetDistanceAttenuation( !mine );
		voiceExhaust?.SetDistanceAttenuation( !mine );

		// And your own bodywork does not stand between you and your own engine. Measured: from the
		// chase camera the occlusion trace to the engine hit this car's own shell every frame, so
		// the engine was being muffled by the thing it is bolted into, by an amount that wandered
		// as the body moved under the listener.
		voice.SetOcclusion( !mine );
		voiceExhaust?.SetOcclusion( !mine );

		// Doppler belongs to OTHER cars. On your own there is no relative motion to hear, but the
		// camera rig is not rigidly attached to it - it lags, swings on the boom and cuts between
		// views - so a doppler computed against the camera reports motion that is not there and
		// bends the pitch while you drive at a steady speed.
		var doppler = ProceduralDoppler && !mine ? DopplerScale() : 1f;

		// Loudness-invariant exhaust transfer: the fraction of exhaust shifted off `voiceExhaust`
		// onto `voice` carries `exLoud / rpmLoud` so total high-RPM exhaust level stays continuous
		// with zero step across the 2-voice <-> 1-voice cabin handoff.
		var frontShare = 1f - pipeShare;
		var transferredShare = MathF.Max( 0f, rawShare - pipeShare );
		var unshiftedFrontShare = MathF.Max( 0f, frontShare - transferredShare );
		var frontExhaustFactor = unshiftedFrontShare + transferredShare * ( exLoud / rpmLoud );

		var state = new EngineState
		{
			Rpm = Car.EngineRPM,
			Load = Car.EngineLoad,
			Throttle = throttle,
			Boost = peakBoost > 0.01f ? MathX.Clamp( Car.CurrentBoost / peakBoost, 0f, 1f ) : 0f,
			// Two different silences, told apart. A shift closes the throttle and takes the fuel
			// away; the limiter's interrupter leaves fuel flowing and only kills the spark, which is
			// loud rather than quiet.
			//
			// A GEARSHIFT IS NOT AN IGNITION CUT. It used to be fed as one, and measured at the
			// output: every shift dropped the synth to a tenth of its level for 150-250ms, which is
			// not a gearshift being heard, it is the engine stopping. The level dip is what a shift
			// is supposed to sound like - the box already clacks over it.
			RevLimiting = Car.IsRevLimiting && !Car.IsShifting,
			IgnitionCut = Car.IsIgnitionCut && !Car.IsRevLimiting && !Car.IsShifting,
			Afterfire = chance,
			Doppler = doppler,
			Cabin = cabin,
			ExhaustMix = ex,
			IntakeMix = intake,
			MechMix = mech,
			// Never 0: the synth reads 0 as "not set" and plays it at 1.
			BodyMix = MathF.Max( 0.001f, body ),
			TurboMix = MathF.Max( 0.001f, turboMix ),
		};

		if ( !split )
		{
			var unified = state;
			unified.ExhaustMix = ex * frontExhaustFactor;
			voice.Feed( unified );
			return;
		}

		// Engine side: everything the bay makes, with the active pipe share pulled out of it.
		var front = state;
		front.ExhaustMix = ex * frontExhaustFactor;
		front.Afterfire = chance * frontShare;
		voice.Feed( front );

		// Pipe side: its share of the pipe, and its share of the fuel that lights in it.
		// Bay/turbo mixes stay at 0.001f so CarEngineSynth skips those tracts cleanly.
		var rear = state;
		rear.ExhaustMix = ex * pipeShare;
		rear.IntakeMix = 0.001f;
		rear.MechMix = 0.001f;
		rear.BodyMix = 0.001f;
		rear.TurboMix = 0.001f;
		rear.Afterfire = chance * pipeShare;
		voiceExhaust.Feed( rear );
	}

	/// <summary>
	/// Opens one synthesized voice at a point in the car's own space, on the game's engine bus.
	/// Returns null when the engine refused the stream, so the caller can decide rather than feed a
	/// dead handle.
	/// </summary>
	EngineVoice OpenVoice( EngineSynthSettings settings, int rate, Vector3 sourceOffset )
	{
		var v = new EngineVoice( rate, ProceduralBuffering );
		v.Open( settings, GameObject, ProceduralVolume, MaxAudibleDistance * 39.3701f, sourceOffset );

		if ( !v.IsOpen )
			return null;

		v.SetMixer( CarAudioMixers.Engine );
		return v;
	}

	void CloseProceduralVoices()
	{
		voice?.Close();
		voice = null;
		voiceExhaust?.Close();
		voiceExhaust = null;
	}

	float CabinEngineScale( float cabin )
		=> MathX.Lerp( 1f, Math.Clamp( CabinEngineGain, 0.1f, 2f ), cabin );

	float CabinExhaustScale( float cabin )
		=> MathX.Lerp( 1f, Math.Clamp( CabinExhaustGain, 0.1f, 2f ), cabin );

	float CabinExteriorScale( float cabin )
		=> MathX.Lerp( 1f, Math.Clamp( CabinExteriorGain, 0.1f, 1.5f ), cabin );

	/// <summary>
	/// Tract balance for where the listener actually is.
	///
	/// Three anchors, not a single axis: the cabin, a close external camera (bumper or bonnet), and
	/// the chase view. The close external camera is the neutral one - the profile's own gains - and
	/// the other two pull away from it in different directions, which no interpolation between two
	/// endpoints can produce. The chase anchor is the one that departs from physics on purpose:
	/// stood behind the car you would mostly hear the tailpipe, but that is the view the game is
	/// played in and the engine has to carry the revs.
	/// </summary>
	(float ex, float intake, float mech, float body, float turbo) PerspectiveMix( float cabin )
	{
		if ( cabin > 0.001f )
		{
			var engScale = CabinEngineScale( cabin );
			var exScale = CabinExhaustScale( cabin );

			return (
				MathX.Lerp( 1f, CabinExhaustMix, cabin ) * exScale,
				MathX.Lerp( 1f, CabinIntakeMix, cabin ) * engScale,
				MathX.Lerp( 1f, CabinMechMix, cabin ) * engScale,
				MathX.Lerp( 1f, CabinBodyMix, cabin ) * engScale,
				MathX.Lerp( 1f, CabinTurboMix, cabin ) * engScale );
		}

		// Between the close cameras and the chase anchor, fade from neutral to the chase balance.
		var dist = ListenerPosition().Distance( WorldPosition );
		var t = MathX.Clamp(
			( dist - CabinOutsideDistance ) / MathF.Max( 1f, ChaseBalanceDistance - CabinOutsideDistance ),
			0f, 1f );

		// Level rides on top of the balance rather than being folded into it, so the two stay
		// independently adjustable.
		var level = MathX.Lerp( 1f, ChaseVolume, t );

		return (
			MathX.Lerp( 1f, ChaseExhaustMix, t ) * level,
			MathX.Lerp( 1f, ChaseIntakeMix, t ) * level,
			MathX.Lerp( 1f, ChaseMechMix, t ) * level,
			MathX.Lerp( 1f, ChaseBodyMix, t ) * level,
			MathX.Lerp( 1f, ChaseTurboMix, t ) * level );
	}

	/// <summary>
	/// How far inside the car the listener is, 0-1.
	///
	/// A car with seats answers from whether the local player sits in it - see <see cref="RawCabinAmount"/>.
	/// The rest of this note is about cars without seats.
	///
	/// Derived from where the LISTENER actually is rather than from which camera is selected, so it
	/// works for the bumper and hood views and for anything added later without a table of camera
	/// names to maintain. It is also continuous, which matters: walking up to an idling car should
	/// gradually reveal the mechanical noise, not snap to it at a threshold.
	///
	/// Note this now measures from the ear, not the camera - see <see cref="CarAudioEar"/>. With an ear
	/// in the scene the close views reach the cabin mix sooner, because the ear sits nearer the car than
	/// the camera does by construction.
	/// </summary>
	float CabinAmount()
	{
		// Smoothed, because the raw answer is a step: sitting down or getting up, or switching
		// between 1st-person cockpit and 3rd-person chase cam. The slew makes either take ~150ms.
		//
		// Snap on the first frame so spawning directly inside the cockpit starts immediately on the
		// single-pass cabin voice without opening and closing a second voice on frame 1.
		if ( cabinSmoothTime == float.MinValue )
		{
			cabinSmoothTime = Time.Now;
			cabinSmooth = RawCabinAmount();
			return cabinSmooth;
		}

		// Once per frame: slewing on multiple calls would run the fade faster than written.
		if ( cabinSmoothTime != Time.Now )
		{
			cabinSmoothTime = Time.Now;
			cabinSmooth = MathX.Lerp( cabinSmooth, RawCabinAmount(), MathF.Min( 1f, Time.Delta * 6f ) );
		}

		return cabinSmooth;
	}

	/// <summary>Whether the local player sits in one of this car's seats, driver or passenger (zero-alloc).</summary>
	bool LocalPlayerSeated()
	{
		var seats = Car.Seats;
		for ( var i = 0; i < seats.Count; i++ )
		{
			if ( seats[i].IsLocallyOccupied )
				return true;
		}
		return false;
	}

	/// <summary>Whether the local player is seated AND viewing in 1st-person cockpit (not 3rd-person chase cam).</summary>
	bool LocalPlayerInCabin()
	{
		var seats = Car.Seats;
		for ( var i = 0; i < seats.Count; i++ )
		{
			var s = seats[i];
			if ( s.IsLocallyOccupied && !( s.Occupant?.ThirdPerson ?? false ) )
				return true;
		}
		return false;
	}

	/// <summary>
	/// <c>backfire_cabin_debug 1</c>: the cabin amount and where the listener sits in car space, both as heard
	/// (corrected to this frame) and as the camera was read (a frame behind) - the gap between the two is
	/// the slide <see cref="OnPreRender"/> takes out.
	/// </summary>
	void DrawCabinDebug()
	{
		var read = CarAudioEar.ListenerPosition( Scene );
		var heard = WorldTransform.PointToLocal( ListenerPosition() );
		var stale = WorldTransform.PointToLocal( read );
		var voices = ( voice is not null && voice.IsOpen ? 1 : 0 ) + ( voiceExhaust is not null && voiceExhaust.IsOpen ? 1 : 0 );

		var text =
			$"speed {Car.SpeedKmh:F0} km/h   dt {Time.Delta * 1000f:F1} ms   synth voices {voices}   transVol {transVol:F2}\n" +
			$"seated {( Car.UsesSeats ? $"{LocalPlayerSeated()} (1P cabin {LocalPlayerInCabin()})" : "no seats" )}   cabin raw {RawCabinAmount():F2}   smoothed {cabinSmooth:F2}   inside(box) {CabinInside01( ListenerPosition() ):F2}\n" +
			$"ear local  {heard.x:F1} {heard.y:F1} {heard.z:F1}\n" +
			$"stale read {stale.x:F1} {stale.y:F1} {stale.z:F1}   slide {( heard - stale ).Length:F1} u\n" +
			$"box {CabinCenter - CabinExtents} .. {CabinCenter + CabinExtents}  fade {CabinFadeDistance:F0}";

		DebugOverlay.ScreenText( new Vector2( 20f, 220f ), text, 14f, TextFlag.LeftTop, Color.Yellow );
	}

	/// <summary>
	/// Hands the player's cabin amount to the world bus so weather and water are heard through the
	/// shell too. Only the car the player is in speaks for the listener; another car's cabin box says
	/// nothing about where the ear is.
	///
	/// With seats that is the car the player sits in, and it keeps speaking after they get up until its
	/// cabin has faded out - otherwise the world bus stays muffled at whatever it held on the way out.
	/// </summary>
	float PublishCabin( float amount )
	{
		var worldGain = Math.Clamp( CabinExteriorGain + 0.2f, 0.35f, 1f );

		if ( !Car.UsesSeats )
		{
			if ( IsPlayerCar() )
				CarAudioMixers.SetCabin( amount, worldGain );

			return amount;
		}

		if ( listenerCarrier == this )
		{
			publishingCabin = true;
			CarAudioMixers.SetCabin( amount, worldGain );
		}
		else if ( publishingCabin )
		{
			publishingCabin = amount > 0.001f;
			CarAudioMixers.SetCabin( publishingCabin ? amount : 0f, worldGain );
		}

		return amount;
	}

	/// <summary>How far inside the CABIN a world point is, 0-1, with no smoothing. See <see cref="CabinAmount"/>.</summary>
	float CabinInside01( Vector3 worldPoint )
	{
		if ( CabinExtents.x <= 0f || CabinExtents.y <= 0f || CabinExtents.z <= 0f )
			return 0f;

		var local = WorldTransform.PointToLocal( worldPoint ) - CabinCenter;
		var outside = new Vector3(
			MathF.Max( 0f, MathF.Abs( local.x ) - CabinExtents.x ),
			MathF.Max( 0f, MathF.Abs( local.y ) - CabinExtents.y ),
			MathF.Max( 0f, MathF.Abs( local.z ) - CabinExtents.z ) ).Length;

		return 1f - MathX.Clamp( outside / MathF.Max( 0.5f, CabinFadeDistance ), 0f, 1f );
	}

	/// <summary>
	/// Whether a world point is inside this car's cabin, as a fraction - the SAME box the engine
	/// mix uses, exposed so the weather does not invent a second definition. Measured reason: the
	/// rain asked "is the camera within 45 units of the car's origin" while the audio asked about a
	/// box, so a cockpit camera 39.7 units out with suspension movement and pitch was inside for
	/// the rain and half outside for the engine - two answers, one frame, from one place.
	/// </summary>
	public float CabinInside( Vector3 worldPoint ) => CabinInside01( worldPoint );

	/// <summary>
	/// Inside or not, unsmoothed. A car with seats answers from the player's STATE: sitting in one of
	/// its seats in 1st-person is the cabin; 3rd-person chase cam or standing outside is exterior.
	/// A car without seats (the chase and pinned views) still measures where the listener is.
	/// </summary>
	float RawCabinAmount()
	{
		if ( Car.UsesSeats )
			return LocalPlayerInCabin() ? 1f : 0f;

		if ( CabinExtents.x > 0f && CabinExtents.y > 0f && CabinExtents.z > 0f )
		{
			// Distance from the box, 0 anywhere inside it.
			var local = WorldTransform.PointToLocal( ListenerPosition() ) - CabinCenter;
			var outside = new Vector3(
				MathF.Max( 0f, MathF.Abs( local.x ) - CabinExtents.x ),
				MathF.Max( 0f, MathF.Abs( local.y ) - CabinExtents.y ),
				MathF.Max( 0f, MathF.Abs( local.z ) - CabinExtents.z ) ).Length;
			return 1f - MathX.Clamp( outside / MathF.Max( 0.5f, CabinFadeDistance ), 0f, 1f );
		}

		var dist = ListenerPosition().Distance( WorldPosition );

		return 1f - MathX.Clamp(
			( dist - CabinInsideDistance ) / MathF.Max( 1f, CabinOutsideDistance - CabinInsideDistance ),
			0f, 1f );
	}

	/// <summary>
	/// Whether this is the car the local player is driving - the one voice that is never dropped for
	/// budget and always runs at full rate. Falls back to "closest to the camera" when there is no
	/// ownership to consult, which is the case in a solo editor playtest.
	/// </summary>
	bool IsPlayerCar()
	{
		if ( Car.UsesSeats && LocalPlayerSeated() )
			return true;

		if ( Network.Active )
			return !IsProxy;

		// Solo playtest: no ownership exists, so fall back to proximity. Deliberately NOT the cabin
		// amount - that is a tight 16-60 units, measuring "is the listener inside the shell", and
		// every external view on this car sits outside it. Using it here would have declared the car
		// you are driving to be somebody else's. "Is the view rig on this car" is the right question,
		// and that is what this asks.
		//
		// Measured from the ear rather than the camera, which only makes the test safer: the ear is
		// nearer the car than the camera by construction, so it cannot be the thing that pushes a car
		// you are actually driving past the threshold - which is exactly the failure this guards, since
		// crossing it costs the car its full-rate voice AND turns distance attenuation back on.
		return CarAudioEar.ListenerPosition( Scene ).Distance( WorldPosition ) < ChaseWidenDistance;
	}

	/// <summary>
	/// Doppler for the procedural voice, done as a change of the synth's own clock rather than as a
	/// pitch multiplier - which is the honest way round, since doppler IS a change of rate.
	///
	/// Only the radial component counts: a car crossing in front of you at speed is not shifted at
	/// all, and treating raw speed as shift is the usual mistake.
	/// </summary>
	float DopplerScale()
	{
		if ( Car.Rigidbody is null )
			return 1f;

		var listener = ListenerPosition();
		var toCar = WorldPosition - listener;
		var dist = toCar.Length;
		if ( dist < 1f )
			return 1f;

		var dir = toCar / dist;

		// The listener moves too - in a chase camera it moves with the car, which is exactly why
		// your own engine must not shift while you drive.
		if ( haveListenerPos && Time.Delta > 0f )
		{
			var listenerVel = ( listener - lastListenerPos ) / Time.Delta;
			listenerSpeedAlong = MathX.Lerp( listenerSpeedAlong, listenerVel.Dot( dir ), 0.3f );
		}

		lastListenerPos = listener;
		haveListenerPos = true;

		// Speed of sound in engine units: 343 m/s over 0.0254 m per unit.
		const float speedOfSound = 343f / Car.MetersPerUnit;

		var sourceAway = Car.Rigidbody.Velocity.Dot( dir );      // + = receding
		var closing = sourceAway - listenerSpeedAlong;

		return MathX.Clamp( speedOfSound / ( speedOfSound + closing ), 0.75f, 1.35f );
	}

	/// <summary>
	/// Fires the valve click once as boost comes up.
	///
	/// An EDGE, with hysteresis - it re-arms only well below the trigger, not at it. Holding the car
	/// right on the threshold otherwise makes boost cross it dozens of times a second and the click
	/// turns into a rattle. Same shape of mistake as treating nitrous (a held state) as an event,
	/// just the other way round: this one really is an event, but the condition that detects it is
	/// noisy, so the detector needs the memory rather than the sound.
	/// </summary>
	void UpdateSpoolClick( float boostFrac, float cabin, bool mine )
	{
		if ( SpoolClickSound is null )
			return;

		if ( !spoolClicked )
		{
			if ( boostFrac >= SpoolClickBoost )
			{
				spoolClicked = true;
				var vol = MathX.Lerp( 1f, MathF.Max( CabinExteriorScale( 1f ), 0.68f ), cabin );
				PlayOneShot( SpoolClickSound, vol, follow: true, sourceOffset: EngineSourceOffset, unoccluded: mine );
			}
			return;
		}

		// Re-arm well below the trigger, so a wobble around it cannot retrigger.
		if ( boostFrac < SpoolClickBoost * SpoolClickRearmFraction )
			spoolClicked = false;
	}

	/// <summary>
	/// Handles backfire pops across all audio modes (sampled and procedural).
	/// Returns the unburnt fuel in the pipe, 0-1, for the procedural synth when BackfireSound is null
	/// (<see cref="EngineState.Afterfire"/>) - an amount, not a chance per frame: the synth turns it
	/// into pops on actual exhaust strokes, so how often a car spits no longer depends on the frame rate.
	/// </summary>
	float UpdateBackfire( float throttle, float cabin, bool mine )
	{
		// 1. Throttle lift with engine loaded: leaves unburnt fuel in hot exhaust
		if ( prevThrottle > 0.4f && throttle < 0.15f )
		{
			backfireWindow = 0.75f;
			loadBeforeLift = MathX.Clamp( Car.EngineLoad, 0.2f, 1.5f );
		}

		backfireWindow = MathF.Max( 0f, backfireWindow - Time.Delta );
		backfireLimiterCooldown = MathF.Max( 0f, backfireLimiterCooldown - Time.Delta );

		var revs = RpmFraction();
		var fuel = 0f;
		var exScale = CabinExhaustScale( cabin );

		// Overrun lift pops
		if ( backfireWindow > 0f && revs > 0.35f )
		{
			fuel = BackfireTendency * loadBeforeLift * revs;
		}
		var chance = fuel * 0.35f;

		// 2. Rev limiter pops (staccato sparks at redline)
		if ( Car.IsRevLimiting && revs > 0.92f && backfireLimiterCooldown <= 0f )
		{
			backfireLimiterCooldown = 0.08f + Game.Random.Float() * 0.06f; // ~10-12 pops/sec on limiter
			if ( BackfireSound is not null && Game.Random.Float() < ( BackfireTendency * 0.85f + 0.15f ) )
			{
				PlayOneShot( BackfireSound, MathX.Clamp( 0.7f + Game.Random.Float() * 0.3f, 0.6f, 1f ) * exScale,
					follow: true, sourceOffset: ExhaustSourceOffset, unoccluded: mine );
			}
		}

		// 3. Downshift throttle blip pops
		if ( Car.IsShifting && Car.CurrentGear < lastGearNum && revs > 0.55f && backfireLimiterCooldown <= 0f )
		{
			backfireLimiterCooldown = 0.25f;
			if ( BackfireSound is not null && Game.Random.Float() < 0.5f )
			{
				PlayOneShot( BackfireSound, 0.85f * exScale,
					follow: true, sourceOffset: ExhaustSourceOffset, unoccluded: mine );
			}
			else if ( BackfireSound is null )
			{
				// The blip dumps fuel into a hot pipe: a short burst for the synth to light.
				backfireWindow = MathF.Max( backfireWindow, 0.3f );
				loadBeforeLift = MathF.Max( loadBeforeLift, 0.6f );
			}
		}

		// Fire sample for lift-off burble
		if ( BackfireSound is not null && chance > 0f )
		{
			if ( Game.Random.Float() < chance )
			{
				PlayOneShot( BackfireSound, MathX.Clamp( 0.5f + loadBeforeLift * 0.5f, 0.5f, 1f ) * exScale,
					follow: true, sourceOffset: ExhaustSourceOffset, unoccluded: mine );
				backfireWindow = MathF.Max( 0f, backfireWindow - 0.15f );
			}
			return 0f;
		}

		// The fuel burns off as the pipe cools, so the spitting thins out over the window instead
		// of stopping dead at its end.
		return MathX.Clamp( fuel * ( backfireWindow / 0.75f ), 0f, 1f );
	}

	/// <summary>
	/// Silences the sampled engine channels the synth replaces. Cheap to call every frame - the
	/// handles are null or already stopped after the first one.
	/// </summary>
	void StopSampledEngineLoops()
	{
		if ( engine.IsValid() ) { engine.Stop( 0.1f ); engine = null; }
		if ( exhaust.IsValid() ) { exhaust.Stop( 0.1f ); exhaust = null; }
		if ( turbo.IsValid() ) { turbo.Stop( 0.1f ); turbo = null; }

		for ( var i = 0; i < engineBand.Count; i++ )
		{
			if ( engineBand[i].IsValid() )
			{
				engineBand[i].Stop( 0.1f );
				engineBand[i] = default;
			}
		}
	}

	/// <summary>Procedural mode still wants the sampled blow-off - the synth models the compressor, not the valve dumping to atmosphere.</summary>
	void UpdateBlowoffOnly( float throttle, float cabin, bool mine )
	{
		var peak = Car.TurboPeakBoost;
		var boostFrac = peak > 0.01f ? MathX.Clamp( Car.CurrentBoost / peak, 0f, 1f ) : 0f;

		UpdateSpoolClick( boostFrac, cabin, mine );

		bool throttleLift = prevThrottle > 0.45f && throttle < 0.15f;
		bool shiftUnderBoost = Car.IsShifting && boostFrac > BlowoffBoostFraction && Car.CurrentGear > lastGearNum;

		if ( ( throttleLift || shiftUnderBoost ) && boostFrac > BlowoffBoostFraction )
		{
			var bovCabin = MathX.Lerp( 1f, MathF.Max( CabinExteriorScale( 1f ), 0.68f ), cabin );
			PlayOneShot( BlowoffSound, MathX.Clamp( boostFrac, 0.4f, 1f ) * BlowoffVolume * bovCabin,
				follow: true, sourceOffset: EngineSourceOffset, unoccluded: mine );
		}
	}

	// ---- engine system 3: ONE continuous pull, scrubbed by RPM ----

	/// <summary>
	/// Drives a single idle-to-redline recording by moving the PLAYHEAD instead of the pitch.
	///
	/// The other two modes both want steady-state loops, and a recording of one continuous pull is
	/// not that - cut a loop out of it and you have thrown away the thing that makes it worth
	/// having, which is that every RPM in it is the real engine at that RPM rather than one sample
	/// stretched. Here the take is left whole and the position in it becomes a function of RPM:
	/// idle sits at SweepIdleTime, the redline at SweepRedlineTime, everything between is linear.
	///
	/// Two mechanisms keep the playhead there, and the split matters:
	///
	///   PITCH CHASE, continuous. Playback speed is bent slightly toward the target, so while the
	///   car accelerates at roughly the rate of the original take the tape simply plays and needs
	///   no intervention at all. This is the case that sounds right, and the mode exists to make
	///   it the common one.
	///
	///   SEEK, discrete and rare. When the drift exceeds SweepWindow - a gearshift dropping 2000
	///   RPM in a tenth of a second, a hard lift, or the car simply holding a steady throttle
	///   while the tape runs on - the playhead is moved outright. Every seek is a discontinuity in
	///   the waveform, i.e. a click, which is why the window exists rather than seeking each frame.
	///
	/// Sandbox.SoundHandle.Time is writable (verified against the live type, 2026-08-04), which is
	/// the whole reason this mode is possible.
	/// </summary>
	void UpdateEngineSweep( float cabin )
	{
		if ( !EnsureLoop( EngineSweep, ref engine, CarAudioMixers.Engine ) )
			return;

		var idle = MathF.Max( 0f, SweepIdleTime );
		var engScale = CabinEngineScale( cabin );

		// The end of the take, unless one was given. Duration reads 0 until the file is loaded, so
		// this resolves itself on a later frame rather than being cached wrong at startup.
		var redline = SweepRedlineTime > idle + 0.05f
			? SweepRedlineTime
			: ( engine.SoundFile?.Duration ?? 0f );

		if ( redline <= idle + 0.05f )
		{
			// No usable length yet - hold at idle instead of scrubbing to nonsense.
			engine.Volume = engineVol * engScale;
			engine.Position = SourceAt( EngineSourceOffset );
			return;
		}

		var target = MathX.Lerp( idle, redline, MathX.Clamp( RpmFraction(), 0f, 1f ) );
		var drift = target - engine.Time;

		// The loop shortens itself with the revs - see SweepLoopRevolutions. One revolution is
		// 60/rpm seconds, so the same number of revolutions is a quarter of a second at idle and
		// a few hundredths at the redline, and the seam always falls on the same phase of the
		// firing cycle instead of wandering around it.
		var window = MathX.Clamp(
			SweepLoopRevolutions * 60f / MathF.Max( 200f, Car.EngineRPM ),
			MathF.Min( SweepWindowMin, SweepWindow ),
			SweepWindow );

		if ( Car.IsRevLimiting )
		{
			// Pulsing pitch bounce around redline
			engine.Pitch = 1f + MathF.Sin( Time.Now * 14f * MathF.PI * 2f ) * 0.045f;
		}
		else if ( MathF.Abs( drift ) > window )
		{
			engine.Time = target;
			engine.Pitch = 1f;
		}
		else
		{
			engine.Pitch = 1f + MathX.Clamp( drift * SweepChaseGain, -SweepMaxBend, SweepMaxBend );
		}

		engine.Volume = engineVol * engScale;
		engine.Position = SourceAt( EngineSourceOffset );
	}

	// ---- engine system 2: RPM-banded samples, crossfaded ----

	void UpdateEngineCrossfade( float cabin )
	{
		var rpm = Car.EngineRPM;
		var engScale = CabinEngineScale( cabin );
		float pitchMod = 1f;
		if ( Car.IsRevLimiting )
		{
			pitchMod += MathF.Sin( Time.Now * 14f * MathF.PI * 2f ) * 0.035f;
		}

		// triangular weights between the two samples bracketing the current RPM; everything
		// else is silent. Below the first / above the last band the nearest sample carries alone.
		for ( var i = 0; i < sortedSamples.Count; i++ )
		{
			var s = sortedSamples[i];
			var w = 0f;

			if ( i == 0 && rpm <= s.Rpm )
				w = 1f;
			else if ( i == sortedSamples.Count - 1 && rpm >= s.Rpm )
				w = 1f;
			else
			{
				if ( i > 0 && rpm > sortedSamples[i - 1].Rpm && rpm <= s.Rpm )
					w = ( rpm - sortedSamples[i - 1].Rpm ) / MathF.Max( 1f, s.Rpm - sortedSamples[i - 1].Rpm );
				else if ( i < sortedSamples.Count - 1 && rpm > s.Rpm && rpm < sortedSamples[i + 1].Rpm )
					w = ( sortedSamples[i + 1].Rpm - rpm ) / MathF.Max( 1f, sortedSamples[i + 1].Rpm - s.Rpm );
			}

			var h = engineBand[i];
			if ( w <= 0.001f )
			{
				// silent band: keep the voice alive but muted (restart-free crossfades)
				if ( h.IsValid() )
					h.Volume = 0f;
				continue;
			}

			if ( !h.IsValid() || !h.IsPlaying )
			{
				h = Sound.Play( s.Sound, SourceAt( EngineSourceOffset ) );
				engineBand[i] = h;
				if ( h.IsValid() )
					h.TargetMixer = CarAudioMixers.Engine;
				if ( !h.IsValid() )
					continue;
			}

			// bend the sample toward the TRUE rpm, but only within the limit - the crossfade
			// carries the rest, which is exactly what keeps this mode natural-sounding
			var bend = MathX.Clamp( rpm / s.Rpm, 1f - CrossfadeBendLimit, 1f + CrossfadeBendLimit );
			h.Pitch = bend * pitchMod;
			h.Volume = w * engineVol * engScale;
			h.Position = SourceAt( EngineSourceOffset );
		}
	}

	// ---- exhaust: its own voice with an off-throttle bias ----

	void UpdateExhaust( float dt, float throttle, float cabin )
	{
		if ( !EnsureLoop( ExhaustLoop, ref exhaust, CarAudioMixers.Engine ) )
			return;

		exhaustVol = MathX.Lerp( exhaustVol, MathX.Lerp( ExhaustVolumeCoast, ExhaustVolumeFull, throttle ), dt );
		// the note follows revs a little - much narrower sweep than the engine channel
		exhaust.Pitch = MathX.Lerp( 0.85f, 1.25f, RpmFraction() );
		exhaust.Volume = exhaustVol * CabinExhaustScale( cabin );
		exhaust.Position = SourceAt( ExhaustSourceOffset );
	}

	// ---- turbo: spool whine + blow-off on lift / upshift ----

	void UpdateTurbo( float throttle, float cabin, bool mine )
	{
		var peak = Car.TurboPeakBoost;
		var boostFrac = peak > 0.01f ? MathX.Clamp( Car.CurrentBoost / peak, 0f, 1f ) : 0f;

		UpdateSpoolClick( boostFrac, cabin, mine );

		if ( EnsureLoop( TurboWhineLoop, ref turbo, CarAudioMixers.Engine ) )
		{
			// whine tracks boost directly (no smoothing - spool IS the effect)
			turboVol = boostFrac * CabinEngineScale( cabin );
			turbo.Pitch = MathX.Lerp( TurboPitchMin, TurboPitchMax, boostFrac );
			turbo.Volume = turboVol;
			turbo.Position = SourceAt( EngineSourceOffset );
		}

		// blow-off: throttle LIFT while boost is up OR upshift under boost
		bool throttleLift = prevThrottle > 0.45f && throttle < 0.15f;
		bool shiftUnderBoost = Car.IsShifting && boostFrac > BlowoffBoostFraction && Car.CurrentGear > lastGearNum;

		if ( ( throttleLift || shiftUnderBoost ) && boostFrac > BlowoffBoostFraction )
		{
			var bovCabin = MathX.Lerp( 1f, MathF.Max( CabinExteriorScale( 1f ), 0.68f ), cabin );
			PlayOneShot( BlowoffSound, MathX.Clamp( boostFrac, 0.4f, 1f ) * BlowoffVolume * bovCabin,
				follow: true, sourceOffset: EngineSourceOffset, unoccluded: mine );
		}
	}

	// ---- transmission: gear whine keyed to ROAD speed, leading the rally cabin mix ----

	void UpdateTransmission( float dt, float throttle, float cabin, bool mine )
	{
		if ( !EnsureLoop( TransmissionLoop, ref trans ) )
			return;

		var speedFrac = TransFullSpeedKmh > 1f ? MathX.Clamp( Car.SpeedKmh / TransFullSpeedKmh, 0f, 1.25f ) : 0f;
		var volSpeedFrac = MathX.Clamp( speedFrac, 0f, 1f );
		var revFrac = MathX.Clamp( RpmFraction(), 0f, 1f );
		var load01 = MathX.Clamp( Car.EngineLoad, 0f, 1.2f );

		// Exterior keeps the steeper curve so passing/chase cars don't howl at walking pace.
		// Inside the cabin the straight-cut dogbox is bolted to the steel tunnel beside the driver,
		// so it builds earlier and stays clearly louder than engine, exhaust, and road wash on
		// both acceleration and overrun.
		var buildExt = MathF.Pow( volSpeedFrac, MathF.Max( 0.1f, TransBuildCurve ) );
		var buildCab = MathF.Pow( volSpeedFrac, MathF.Min( MathF.Max( 0.1f, TransBuildCurve ), 0.75f ) );
		var build = MathX.Lerp( buildExt, buildCab, cabin );

		// overrun = rolling with the throttle lifted (engine braking) - the whine's signature moment.
		// Blend smoothly around light throttle instead of a hard step so small pedal inputs never stutter.
		// In neutral the box is unloaded, so it stays near-silent regardless.
		var overrunBlend = volSpeedFrac > 0.04f ? MathX.Clamp( ( 0.22f - throttle ) / 0.17f, 0f, 1f ) : 0f;
		var baseExt = MathX.Lerp( TransVolumeAccel, TransVolumeDecel, overrunBlend );
		var accelCab = MathF.Max( TransVolumeAccel, 0.62f ) * ( 0.78f + 0.32f * load01 );
		var decelCab = MathF.Max( TransVolumeDecel, 0.95f );
		var baseCab = MathX.Lerp( accelCab, decelCab, overrunBlend );
		var baseVol = MathX.Lerp( baseExt, baseCab, cabin );

		var gearAbs = Math.Abs( Car.CurrentGear );
		var inGear = gearAbs > 0;
		var lowGearWeight = inGear ? 1f + 0.12f * MathX.Clamp( 1f - ( gearAbs - 1f ) / 4f, 0f, 1f ) * cabin : 0f;
		var shiftDip = Car.IsShifting ? 0.45f : 1f;
		var cabinBoost = MathX.Lerp( 1f, Math.Clamp( CabinTransmissionGain, 0.5f, 4f ), cabin );

		var target = inGear ? baseVol * build * lowGearWeight * shiftDip * cabinBoost : 0f;
		if ( !float.IsFinite( target ) )
			target = 0f;
		target = Math.Clamp( target, 0f, 2.5f );

		var transRate = MathX.Lerp( 10f, 14f, overrunBlend );
		transVol = MathX.Lerp( transVol, target, MathF.Min( 1f, Time.Delta * transRate ) );

		// Pitch from a blend of road speed and engine revs - see TransRpmInfluence. Revs alone would
		// make it a second engine voice; road speed alone ignores the gearbox entirely.
		// Decouple pitch buildup from the steeper volume curve so pitch rises briskly and keeps climbing past TransFullSpeedKmh.
		var pitchSpeed = MathF.Pow( volSpeedFrac, 0.85f ) + MathF.Max( 0f, speedFrac - 1f ) * 0.65f;
		var pitchFrac = MathX.Lerp( pitchSpeed, revFrac, MathX.Clamp( TransRpmInfluence, 0f, 1f ) );
		var targetPitch = Math.Clamp( MathX.Lerp( TransPitchMin, TransPitchMax, pitchFrac ), 0.5f, 2.45f );
		transPitch = transPitch <= 0.01f
			? targetPitch
			: MathX.Lerp( transPitch, targetPitch, MathF.Min( 1f, Time.Delta * 24f ) );
		trans.Pitch = transPitch;
		trans.Volume = transVol;
		trans.Position = SourceAt( TransmissionSourceOffset );
		trans.OcclusionEnabled = !mine;
		trans.DistanceAttenuation = !mine;
		trans.AirAbsorption = !mine;
		trans.SpacialBlend = mine ? MathX.Lerp( ProceduralMinSpatial, CabinSpatial, cabin ) : 1f;
	}

	void UpdateSkid( float dt, float cabin, bool mine )
	{
		if ( !EnsureLoop( SkidLoop, ref skid ) )
			return;

		// Count both lateral slip and longitudinal wheelspin so dry tarmac breakaway/drift squeals honestly,
		// ramping smoothly after the tarmac scrub layer introduces the limit.
		var total = 0f;
		total += WheelDrySquealWeight( Car.FrontAxle, Car.FrontAxle?.Left );
		total += WheelDrySquealWeight( Car.FrontAxle, Car.FrontAxle?.Right );
		total += WheelDrySquealWeight( Car.RearAxle, Car.RearAxle?.Left );
		total += WheelDrySquealWeight( Car.RearAxle, Car.RearAxle?.Right );

		var amount = total / 4f;
		if ( Car.IsDrifting )
			amount = MathF.Max( amount, 0.65f );

		var maxSpinKmh = MathF.Max(
			MathF.Max( MathF.Abs( Car.FrontAxle?.Left?.FreeSpin ?? 0f ), MathF.Abs( Car.FrontAxle?.Right?.FreeSpin ?? 0f ) ),
			MathF.Max( MathF.Abs( Car.RearAxle?.Left?.FreeSpin ?? 0f ), MathF.Abs( Car.RearAxle?.Right?.FreeSpin ?? 0f ) ) ) * Car.MetersPerUnit * 3.6f * 0.6f;
		var effectiveKmh = MathF.Max( MathF.Abs( Car.SpeedKmh ), maxSpinKmh );

		// A tire has to be moving over the road to squeal. Below a crawl it just scrubs.
		var speedFactor = MathX.Clamp( ( effectiveKmh - 6f ) / 40f, 0f, 1f );

		// Loose surfaces do not squeal - they spray. Grip stands in for how hard the road is.
		var surfaceGrip = MathX.Clamp( Car.CurrentSurfaceGripMultiplier, 0f, 1.2f );

		var target = amount * speedFactor * surfaceGrip * dryTarmacSkidWeight * ( 1f + breakawayBoost * 0.65f ) * CabinExteriorScale( cabin );
		skidVol = MathX.Lerp( skidVol, target, dt * 8f );
		skid.Volume = skidVol;

		// Rubber pitch rises as it is dragged faster.
		skid.Pitch = MathX.Lerp( 0.85f, 1.15f, speedFactor ) + breakawayBoost * 0.14f;
		skid.Position = WorldPosition;
		skid.OcclusionEnabled = !mine;
		skid.SpacialBlend = mine ? MathX.Lerp( 1f, CabinSpatial, cabin ) : 1f;
	}

	static float WheelDrySquealWeight( CarAxle axle, WheelState wheel )
	{
		if ( axle is null || wheel is null || !wheel.IsGrounded || wheel.TireDetached )
			return 0f;

		var lat = MathF.Max( Math.Clamp( ( axle.SlideFactor - 0.22f ) / 0.65f, 0f, 1f ), wheel.IsSlipping ? 0.72f : 0f );
		var lon = Math.Clamp( ( MathF.Abs( wheel.FreeSpin ) - 110f ) / 190f, 0f, 1f );
		return MathF.Max( lat, lon * 0.9f );
	}

	/// <summary>
	/// Metal dragging along a wall. Keyed to <see cref="Car.TimeSinceWallContact"/>, which the
	/// collision code already stamps on every contact whose normal reads as a wall rather than as
	/// ground - so this needs no trace of its own.
	/// </summary>
	void UpdateScrape( float dt, float cabin, bool mine )
	{
		if ( !EnsureLoop( ScrapeLoop, ref scrape ) )
			return;

		// A short grace window rather than an instant test: contacts along a rough wall stutter in
		// and out every few frames, and gating hard on them chops the scrape into fragments.
		var touching = Car.TimeSinceWallContact < 0.15f;

		// It is friction, so it needs sliding: a car resting against a wall at a standstill is
		// silent, and it gets louder the faster it is being dragged.
		var speedFrac = ScrapeFullSpeedKmh > 1f
			? MathX.Clamp( ( Car.SpeedKmh - 8f ) / ScrapeFullSpeedKmh, 0f, 1f )
			: 0f;

		var scrapeCabin = MathX.Lerp( 1f, MathF.Max( CabinExteriorScale( 1f ), 0.65f ), cabin );
		scrapeVol = MathX.Lerp( scrapeVol, touching ? speedFrac * scrapeCabin : 0f, dt );
		scrape.Volume = scrapeVol;
		scrape.Pitch = MathX.Lerp( 0.85f, 1.2f, speedFrac );
		scrape.Position = WorldPosition;
		scrape.OcclusionEnabled = !mine;
	}

	void UpdateWind( float dt, float cabin, bool mine )
	{
		if ( !EnsureLoop( WindLoop, ref wind ) )
			return;

		var target = WindFullSpeedKmh > 1f ? MathX.Clamp( Car.SpeedKmh / WindFullSpeedKmh, 0f, 1f ) : 0f;
		target *= CabinExteriorScale( cabin );
		windVol = MathX.Lerp( windVol, target, dt );
		wind.Volume = windVol;
		wind.Position = WorldPosition;
		wind.OcclusionEnabled = !mine;
		wind.DistanceAttenuation = !mine;
		wind.AirAbsorption = !mine;
	}

	void UpdateOneShots( float cabin, bool mine )
	{
		// gear change by NUMBER so we know the direction. Transitions touching neutral (0) fire
		// the generic clack only when ENTERING a gear - a reset/teleport drops the box to N and
		// must not clack, and automatics passing through mid-shift shouldn't double-trigger.
		var g = Car.CurrentGear;
		if ( g != lastGearNum )
		{
			var shiftGain = MathX.Lerp( 1f, MathF.Min( 1.35f, 0.7f + Math.Clamp( CabinTransmissionGain, 0.5f, 4f ) * 0.32f ), cabin );
			if ( g != 0 && lastGearNum != 0 )
				PlayOneShot( ( g > lastGearNum ? ShiftUpSound : ShiftDownSound ) ?? ShiftSound, shiftGain,
					follow: true, sourceOffset: TransmissionSourceOffset, unoccluded: mine );
			else if ( g != 0 )
				PlayOneShot( ShiftSound ?? ShiftUpSound, shiftGain,
					follow: true, sourceOffset: TransmissionSourceOffset, unoccluded: mine );
			lastGearNum = g;
		}

		// NITRO. A held state, not an event - so the sound has to be STOPPED when the driver lets
		// go, not merely started when they press.
		//
		// As a plain one-shot it ran to the end of its recording regardless: a half-second tap of
		// the button left the bottle roaring for however long the file happened to be, and stacking
		// taps layered copies of it. Keeping the handle is what makes releasing audible.
		if ( Car.IsNitroActive != nitroWasActive )
		{
			if ( Car.IsNitroActive )
			{
				// Restart from the top on each engage - the head of the sample is the hit.
				nitro?.Stop( 0f );
				nitro = null;

				if ( NitroSound is not null && audible )
				{
					nitro = Sound.Play( NitroSound, WorldPosition );
					if ( nitro.IsValid() )
					{
						nitro.Volume = MathX.Lerp( 1f, 0.85f, cabin );
						nitro.TargetMixer = CarAudioMixers.Vehicle;
						nitro.OcclusionEnabled = !mine;

						// Parented: at the speed nitrous is used, an unparented voice is left
						// several car lengths behind within its first second.
						if ( GameObject.IsValid() )
						{
							nitro.Parent = GameObject;
							nitro.FollowParent = true;
						}
					}
				}
			}
			else
			{
				// Short fade rather than a hard cut - the bottle shutting off is quick but not
				// instant, and a hard stop mid-waveform is a click.
				nitro?.Stop( 0.15f );
				nitro = null;
			}

			nitroWasActive = Car.IsNitroActive;
		}

		// The charge can run dry without the flag flipping through this block on the same frame the
		// handle finishes; drop the reference once it is done so it is not held forever.
		if ( nitro is not null && !nitro.IsValid() )
			nitro = null;
	}

	float nextImpactTime;
	float lastImpactPriority;

	void Component.ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( IsProxy || Scene.IsEditor )
			return;

		var other = collision.Other.GameObject;
		if ( other.IsValid() && (other.Tags.Has( "item" ) || other.Tags.Has( "debris" ) || other.Tags.Has( "player" )
			|| other.Components.GetInAncestorsOrSelf<PlayerController>() is not null) )
			return;

		var point = collision.Contact.Point;
		var kmh = MathF.Abs( collision.Contact.NormalSpeed ) * Car.MetersPerUnit * 3.6f;
		if ( other.IsValid() )
		{
			if ( Backfire.ImpactMaterialLookup is { } lookup
				&& lookup( other, out var customMat, out var customSolid ) )
			{
				Impact( customMat, point, kmh, customSolid );
				return;
			}

			if ( other.Components.GetInAncestorsOrSelf<ICarImpactSurface>() is { } impactSurface )
			{
				Impact( impactSurface.ImpactMaterial, point, kmh, impactSurface.IsSolidImpact );
				return;
			}
		}

		var surface = collision.Other.Surface ?? collision.Other.Collider?.Surface;
		var kind = surface?.ResourceName?.ToLowerInvariant() switch
		{
			_ when other.IsValid() && other.Tags.Has( "car" ) => CarImpactMaterial.Metal,
			"wood" or "wood.sheet" => CarImpactMaterial.Wood,
			"metal" or "metal.sheet" or "car_underbody" => CarImpactMaterial.Metal,
			"snow" or "snowbank" => CarImpactMaterial.Snow,
			"gravel" or "mud" or "grass" or "dirt" => CarImpactMaterial.Dirt,
			"sand" => CarImpactMaterial.Sand,
			"glass" => CarImpactMaterial.Glass,
			"plastic" or "plastic.sheet" => CarImpactMaterial.Plastic,
			_ => CarImpactMaterial.Concrete
		};
		Impact( kind, point, kmh );
	}

	/// <summary>
	/// Plays a networked material impact sound at <paramref name="worldPoint"/> from external game logic
	/// (for example, breakable roadside props or barrier tears that do not produce a solid physics contact).
	/// </summary>
	public void ReportImpact( CarImpactMaterial material, Vector3 worldPoint, float closingKmh, bool solid = true )
		=> Impact( material, worldPoint, closingKmh, solid );

	void Impact( CarImpactMaterial kind, Vector3 point, float kmh, bool solid = true )
	{
		if ( IsProxy || !Car.IsValid() || Car.ExternalFreeze )
			return;

		var canCrush = solid && kind is CarImpactMaterial.Concrete or CarImpactMaterial.Metal or CarImpactMaterial.Wood or CarImpactMaterial.Glass;
		var offset = WorldTransform.PointToLocal( point );
		if ( AcceptImpact( offset, kmh, canCrush ) )
			PlayImpact( kind, offset, kmh, canCrush );
	}

	bool AcceptImpact( Vector3 offset, float kmh, bool canCrush )
	{
		if ( !offset.IsFinite || offset.Length > 640f || !float.IsFinite( kmh ) || kmh < 3f )
			return false;

		// Several hulls can strike together. A light clip must not mask a harder hit just behind it.
		kmh = MathF.Min( kmh, 85f );
		var priority = kmh * (canCrush ? 1f : 0.5f);
		if ( Time.Now < nextImpactTime && priority < lastImpactPriority * 1.6f )
			return false;
		nextImpactTime = Time.Now + 0.12f;
		lastImpactPriority = priority;
		return true;
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly | NetFlags.Unreliable )]
	void PlayImpact( CarImpactMaterial kind, Vector3 offset, float kmh, bool canCrush )
	{
		if ( TempDisabled || !audible || !Enabled || (IsProxy && !AcceptImpact( offset, kmh, canCrush )) )
			return;

		const string blunt = "sounds/impacts/melee/impact-melee-";
		var path = kind switch
		{
			CarImpactMaterial.Plastic => "sounds/impacts/bullets/impact-bullet-plastic.sound",
			CarImpactMaterial.Straw => blunt + "cloth.sound",
			CarImpactMaterial.Wood => blunt + "wood.sound",
			CarImpactMaterial.Metal => blunt + "metal.sound",
			CarImpactMaterial.Glass => blunt + "glass.sound",
			CarImpactMaterial.Dirt => blunt + "dirt.sound",
			CarImpactMaterial.Sand => blunt + "sand.sound",
			CarImpactMaterial.Snow => blunt + "snow.sound",
			_ => blunt + "concrete.sound"
		};
		var material = ResourceLibrary.Get<SoundEvent>( path );
		var strength = Math.Clamp( kmh / 85f, 0f, 1f );
		var gain = MathX.Lerp( 1f, 0.85f, cabinSmooth );
		var pitch = MathX.Lerp( 1.04f, 0.72f, strength );
		PlayOneShot( material, (0.18f + 0.92f * strength) * gain, follow: false, sourceOffset: offset, pitch: pitch );

		var crush = Math.Clamp( (kmh - 25f) / 60f, 0f, 1f );
		if ( canCrush && crush > 0f )
			PlayOneShot( CollisionSound, crush * gain, follow: false, sourceOffset: offset );
	}

	float RpmFraction()
		=> Car.RedlineRPM > 1f ? MathX.Clamp( Car.EngineRPM / Car.RedlineRPM, 0f, 1.05f ) : 0f;

	/// <summary>
	/// How far up the top end we are, 0 at <see cref="HighRpmStart"/> and 1 at the redline. The one
	/// ramp both the engine's lift and the pipe's pull-back ride on, so they cannot disagree.
	/// </summary>
	float TopEndT()
	{
		var start = MathX.Clamp( HighRpmStart, 0f, 1f );
		var frac = RpmFraction();

		if ( frac <= start )
			return 0f;

		return MathX.Clamp( ( frac - start ) / MathF.Max( 0.05f, 1f - start ), 0f, 1f );
	}

	/// <summary>Level correction for the ENGINE voice at the top of the rev range - see <see cref="HighRpmGain"/>.</summary>
	float RpmLoudness() => MathX.Lerp( 1f, HighRpmGain, TopEndT() );

	/// <summary>
	/// Level correction for the PIPE voice at the top of the rev range - see
	/// <see cref="ExhaustHighRpmCut"/>.
	/// </summary>
	float ExhaustLoudness() => MathX.Lerp( 1f, ExhaustHighRpmCut, TopEndT() );

	/// <summary>
	/// A point in the car's own space, in world units. See <see cref="EngineSourceOffset"/>.
	/// </summary>
	Vector3 SourceAt( Vector3 offset ) => WorldTransform.PointToWorld( offset );

	/// <summary>Starts (or restarts after asset hot-swap) a loop for the given event. False when
	/// no event is assigned - that channel just stays silent until one is.</summary>
	bool EnsureLoop( SoundEvent evt, ref SoundHandle handle, Sandbox.Audio.Mixer bus = null )
	{
		if ( evt is null )
			return false;

		if ( handle.IsValid() && handle.IsPlaying )
		{
			handle.TargetMixer = bus ?? CarAudioMixers.Vehicle;
			return true;
		}

		handle = Sound.Play( evt, WorldPosition );
		if ( handle.IsValid() )
			handle.TargetMixer = bus ?? CarAudioMixers.Vehicle;

		return handle.IsValid();
	}

	/// <summary>
	/// Fires a one-shot at the car.
	///
	/// <paramref name="follow"/> decides whether the sound TRAVELS with the car or stays where it was
	/// triggered, and the two are genuinely different events. A collision happened at a place - the
	/// bang belongs to that piece of wall, and should fall behind you as you drive on. Nitrous and a
	/// blow-off valve are parts of the car making a noise; leaving those behind means a car at
	/// 200km/h drops its own turbo two car-lengths back, which is the artefact you hear as the sound
	/// staying put. Anything longer than an instant has to be parented.
	/// </summary>
	void PlayOneShot( SoundEvent evt, float volume, bool follow = true, Vector3? sourceOffset = null, bool unoccluded = false, float pitch = 1f )
	{
		if ( evt is null || !audible )
			return;

		var pos = sourceOffset.HasValue ? SourceAt( sourceOffset.Value ) : WorldPosition;
		var s = Sound.Play( evt, pos );
		if ( !s.IsValid() )
			return;

		s.Volume = float.IsFinite( volume ) ? Math.Clamp( volume, 0f, 2f ) : 0f;
		s.Pitch *= pitch;
		s.TargetMixer = CarAudioMixers.Vehicle;
		if ( unoccluded )
		{
			s.OcclusionEnabled = false;
			s.DistanceAttenuation = false;
			s.AirAbsorption = false;
		}

		if ( follow && GameObject.IsValid() )
		{
			s.Parent = GameObject;
			s.FollowParent = true;
			if ( sourceOffset.HasValue )
				s.LocalTransform = new Transform( sourceOffset.Value );
		}
	}

	void SetPaused( bool paused )
	{
		// The synth stops being fed while paused too, so a distant car costs nothing at all rather
		// than generating audio nobody can hear.
		voice?.SetPaused( paused );
		voiceExhaust?.SetPaused( paused );

		if ( engine.IsValid() ) engine.Paused = paused;
		if ( exhaust.IsValid() ) exhaust.Paused = paused;
		if ( turbo.IsValid() ) turbo.Paused = paused;
		if ( trans.IsValid() ) trans.Paused = paused;
		if ( skid.IsValid() ) skid.Paused = paused;
		if ( scrape.IsValid() ) scrape.Paused = paused;
		if ( nitro.IsValid() ) nitro.Paused = paused;
		if ( wind.IsValid() ) wind.Paused = paused;
		foreach ( var h in engineBand )
			if ( h.IsValid() ) h.Paused = paused;
		PauseSurfaceTires( paused );
	}
}
