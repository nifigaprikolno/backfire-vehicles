using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// RACING AI, built on the same corrected foundation as <see cref="TrafficPathDriver"/> (Stanley
/// cross-track tracking with the RIGHT steer sign, tanh tire in Car.Physics). Where traffic cruises
/// gently down the middle of the lane, the racer drives to WIN:
///   - Speed at the GRIP LIMIT, not a fixed cruise: v = sqrt(RaceGripFraction * mu * g * R), backed
///     off along a LATE braking curve so it arrives at each corner exactly at the limit. Brakes hard,
///     picks the throttle back up early on exit, and runs flat out on straights up to MaxRaceSpeedKmh.
///   - A dynamic RACING LINE: the tracked line is shifted toward the INSIDE of the upcoming corner
///     (apex cut) and toward the outside on the straight before it, so it takes the geometrically
///     faster line instead of hugging the centre.
///   - Lateral tracking is the proven Stanley controller so it stays glued to that line without the
///     aim-runaway / spiral the old pursuit controller had.
///
/// Drives the sibling <see cref="Car"/> through <see cref="Car.SetAiInput"/> - identical suspension,
/// tire and drivetrain physics as the player, just pushed to the edge. Implements
/// <see cref="ITrafficDriver"/> so it drops into the existing spawn/route plumbing for testing.
/// </summary>
[Title( "Race AI Driver" )]
[Category( "Physics" )]
[Icon( "sports_score" )]
public sealed class RaceAIDriver : Component, ITrafficDriver
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>CRUISE MODE: instead of the flat-out racing line, the racer FOLLOWS THE LANE (no apex
	/// cut, tracks the route directly) and holds it more AGGRESSIVELY (higher cross-track gain), at a
	/// steady <see cref="CruiseSpeedKmh"/> rather than the grip limit. Turn off for full-send racing.</summary>
	[Property, Group( "Cruise" )] public bool CruiseMode { get; set; } = true;

	/// <summary>Steady speed in cruise mode, km/h (still slows for genuinely tight bends). Set by the
	/// spawner from the spawn road's class: 100 on regular streets, 160 on highways.</summary>
	[Property, Group( "Cruise" )] public float CruiseSpeedKmh { get; set; } = 100f;

	/// <summary>Speed offset ADDED on top of <see cref="CruiseSpeedKmh"/> - cruisers run this much
	/// over the class limit (they're racers commuting, not law-abiding traffic).</summary>
	[Property, Group( "Cruise" )] public float CruiseSpeedOffsetKmh { get; set; } = 20f;

	/// <summary>Cross-track gain used in cruise - higher than the racing gain so cars stay glued to
	/// the centre of their lane.</summary>
	[Property, Group( "Cruise" )] public float CruiseStanleyGain { get; set; } = 2.8f;

	/// <summary>
	/// HARD top-speed override for the racer, km/h. 0 (the default for race events) means "whatever
	/// this car can actually do" - <see cref="Car.MaxSpeed"/>, which CarTuning recomputes from the
	/// real drivetrain model on every part change - scaled by <see cref="SpeedCeilingFraction"/>.
	/// Deriving it beats a hardcoded number: upgrade the engine and the AI uses the speed it just
	/// bought, with no preset to keep in sync.
	/// </summary>
	[Property, Group( "Racing" )] public float MaxRaceSpeedKmh { get; set; } = 0f;

	/// <summary>
	/// Share of the CAR's own top speed this driver is willing to use on a straight. 1 = runs it out;
	/// lower shades a tier off the pace without touching the car, which stays fully capable.
	/// </summary>
	[Property, Group( "Racing" ), Range( 0.7f, 1f )] public float SpeedCeilingFraction { get; set; } = 1f;

	/// <summary>The straight-line ceiling in units/s: the explicit override if set, otherwise the car's own top speed times <see cref="SpeedCeilingFraction"/>.</summary>
	float SpeedCeiling => MaxRaceSpeedKmh > 1f
		? MaxRaceSpeedKmh / 3.6f / Car.MetersPerUnit
		: Car.MaxSpeed * MathX.Clamp( SpeedCeilingFraction, 0.5f, 1f );

	/// <summary>
	/// Fraction of tire grip the planner budgets for cornering. Multiplied by TireFriction and gravity to
	/// get the lateral acceleration a corner is planned around.
	///
	/// 0.95 was far too optimistic: with TireFriction 1.55 and this scene's gravity (850 u/s^2) it told
	/// the planner the car holds 1.47 g laterally, so it carried ~20% too much speed into every bend,
	/// understeered wide and ended up on the grass - measured, cross-track error running past 450 units
	/// through the quick corners. 0.70 budgets a bit over 1 g, which is what the tires actually deliver.
	/// Raise it for grippier cars, but check the cars still hold the line before trusting a lap time.
	/// </summary>
	[Property, Group( "Racing" ), Range( 0.3f, 1.1f )] public float RaceGripFraction { get; set; } = 0.70f;

	/// <summary>
	/// Braking deceleration the speed planner counts on (units/s^2). It decides WHEN the brakes come on:
	/// the higher the figure, the later a corner starts limiting the target speed.
	///
	/// 1100 is roughly what the car manages braking in a STRAIGHT LINE - and it is the wrong number to
	/// plan with, because these brakes are applied on the way into a bend where most of the grip is
	/// already spent on turning. Measured at 1100 the planner only reacted within ~550 units of a corner,
	/// about four tenths of a second at racing speed, so the cars arrived far too hot and ran wide with
	/// cross-track error past 480 units.
	///
	/// BUT LOWERING IT MADE THINGS WORSE, not better: at 650 the cars fell apart again. Braking that
	/// early bleeds speed before the corner even arrives, and the driver then picks the throttle back up
	/// mid-bend, which upsets the car far more than arriving slightly hot. 1100 is the value the best
	/// measured lap came from (53.7 s vs 87-102 s before the grip fix), so it stays until something
	/// better is measured. Per-driver variation on top of this comes from BrakePointSpread.
	/// </summary>
	[Property, Group( "Racing" )] public float PlannedBrakeDecel { get; set; } = 1100f;

	// ------------------------------------------------------------------ rubber band -------------

	/// <summary>
	/// How strongly this driver responds to the race director's pace hints (see
	/// <see cref="RaceManager"/>, which feeds <see cref="SetPaceTarget"/> from the live gaps).
	/// 0 disables entirely. The correction itself is deliberately quiet on both ends:
	///
	///  - BEHIND the player, the driver spends its own nitro - a real press of the same button the
	///    player has, with the same force, the same charge drain and the same flames/sound, only on
	///    straights where a human would use it. No grip is added, no hidden thrust: an AI with an
	///    empty bottle catches nobody until it recharges.
	///  - AHEAD of the player, nitro simply stays untouched and the driver shaves at most
	///    <see cref="PaceEaseFraction"/> off its planned speed - lifting a touch earlier, nothing
	///    the eye can call out.
	///
	/// The hint is eased through <see cref="PaceResponse"/>, so the behaviour drifts in over tens of
	/// seconds rather than snapping the moment a gap crosses a threshold.
	/// </summary>
	[Property, Group( "Rubber Band" ), Range( 0f, 1f )] public float RubberBandStrength { get; set; } = 0.5f;

	/// <summary>Largest fraction of planned speed a LEADING driver gives up at full ease. 0.04 = 4% - about the spread two same-tier drivers already show from their skill rolls, so it hides in the noise.</summary>
	[Property, Group( "Rubber Band" ), Range( 0f, 0.1f )] public float PaceEaseFraction { get; set; } = 0.04f;

	/// <summary>How fast (1/sec) the smoothed pace hint may move. 0.25 means a full swing takes ~4 s - slow enough that no single frame ever shows a behaviour change.</summary>
	[Property, Group( "Rubber Band" ), Range( 0.05f, 1f )] public float PaceResponse { get; set; } = 0.25f;

	/// <summary>Smoothed pace hint actually in force: +1 = pushing (catching up), -1 = easing (leading). Exposed for the debug overlay.</summary>
	public float Pace { get; private set; }

	float paceTarget;

	/// <summary>Race director hook: desired pace hint, +1..-1, scaled and eased internally.</summary>
	public void SetPaceTarget( float target ) =>
		paceTarget = MathX.Clamp( target, -1f, 1f ) * MathX.Clamp( RubberBandStrength, 0f, 1f );

	// Nitro burst state: a press is committed for a human-length hold, then rests on a cooldown so
	// the same car doesn't strobe its bottle every straight.
	float nitroBurstTimer;
	float nitroCooldownTimer;

	/// <summary>
	/// Decides the nitro button for this step. A press starts only when everything a human would
	/// check is true - pushing hard (positive pace hint), foot flat, straight road under and ahead,
	/// wheels down, not rattled by a hit, meaningful charge in the bottle, and off cooldown - and
	/// then commits for 1.2-2.4 s so it reads as a decision, not a tic. It releases early the
	/// moment a corner arrives or the bottle runs low; the release path is what keeps a mistimed
	/// hint from carrying a car wide.
	/// </summary>
	bool UpdateRubberNitro( float drive )
	{
		nitroCooldownTimer -= Time.Delta;

		if ( nitroBurstTimer > 0f )
		{
			nitroBurstTimer -= Time.Delta;

			var abort = LocalCornerFraction() > 0.5f
				|| Car.NitroCharge < 0.1f
				|| impactStun > 0f
				|| drive < 0.5f;

			if ( abort || nitroBurstTimer <= 0f )
			{
				nitroBurstTimer = 0f;
				nitroCooldownTimer = Game.Random.Float( 3f, 6f );
				return false;
			}

			return true;
		}

		if ( Pace < 0.35f || nitroCooldownTimer > 0f )
			return false;

		if ( drive < 0.9f || impactStun > 0f || !Car.IsGrounded || Car.NitroCharge < 0.4f )
			return false;

		// Straight under the car and no corner limiting the plan just ahead.
		if ( LocalCornerFraction() > 0.25f || Car.Speed > SpeedCeiling * 0.97f )
			return false;

		// Per-second roll, weighted by how far behind the driver is - staggers the presses across
		// the field so three cars in a train don't all light up on the same frame.
		if ( Game.Random.Float( 0f, 1f ) > Pace * Time.Delta * 1.5f )
			return false;

		nitroBurstTimer = Game.Random.Float( 1.2f, 2.4f );
		return true;
	}

	/// <summary>How far ahead (route points) the corner-speed planner looks. Racing needs a long view
	/// to brake early enough for a corner it can see coming.</summary>
	[Property, Group( "Racing" )] public int SpeedLookahead { get; set; } = 12;

	/// <summary>
	/// How far inside the lane center the dynamic racing line pulls the car through the apex
	/// (units). Reduced from 100 to 45 to stop bots from hitting high inside curbs and launching into walls.
	/// </summary>
	[Property, Group( "Racing" )] public float RaceLineOffset { get; set; } = 45f;

	/// <summary>Turn angle (deg, summed over the racing-line preview) that earns the FULL apex cut.</summary>
	[Property, Group( "Racing" )] public float ApexReferenceAngle { get; set; } = 26f;

	/// <summary>
	/// Route radius (units) at the car's own position that counts as "fully in the corner". The apex cut
	/// is scaled by ApexLocalRadius / R, so a straight approach (huge R) takes almost none of it and the
	/// car only moves to the inside once the bend is actually under the wheels. Raise it to turn in
	/// earlier, lower it to hold the outside line longer.
	/// </summary>
	[Property, Group( "Racing" )] public float ApexLocalRadius { get; set; } = 1500f;

	[Property, Group( "Steering" )] public float StanleyGain { get; set; } = 1.2f;
	[Property, Group( "Steering" )] public float StanleySoftSpeed { get; set; } = 550f;
	[Property, Group( "Steering" )] public float HeadingGain { get; set; } = 1.0f;
	[Property, Group( "Steering" )] public float HeadingLookahead { get; set; } = 340f;
	[Property, Group( "Steering" )] public float HeadingSeconds { get; set; } = 1.5f;

	/// <summary>Impact speed (units/s) that counts as a hard hit worth rattling the driver.</summary>
	[Property, Group( "Collision" )] public float DisableImpactSpeed { get; set; } = 400f;

	/// <summary>How long (seconds) a hard hit unsettles the driver before it goes back to racing. It keeps steering but eases off, so a bump costs time rather than the whole race.</summary>
	[Property, Group( "Collision" )] public float ImpactStunSeconds { get; set; } = 1.1f;

	/// <summary>Logs the driver's state 3x/second: speed, off-route distance, recovery mode, corner
	/// preview sign/strength, cross-track error and the steer it commanded.</summary>
	[Property, Group( "Debug" )] public bool DebugLog { get; set; } = false;

	float debugLogTimer;

	/// <summary>
	/// CORNER-EXIT PATIENCE: the throttle ceiling while the bend is still under the car, 0..1. A
	/// cautious driver waits for the corner to open before committing; a confident one is already on
	/// the power at the apex. Blended by the curvature under the car, so it fades to full throttle
	/// exactly as the road straightens.
	///
	/// This is also what makes early braking (a low <see cref="PlannedBrakeDecel"/>) work. On its own,
	/// braking early used to make the cars WORSE: they bled speed before the corner arrived and then
	/// picked the throttle straight back up mid-bend, which upsets the car far more than arriving a
	/// little hot. Early braking plus a patient exit is the actual cautious-driver behaviour.
	/// </summary>
	[Property, Group( "Skill" ), Range( 0.3f, 1f )] public float ExitThrottleCeiling { get; set; } = 1f;

	/// <summary>Base chance this driver REACTS to and avoids traffic ahead (rolled per encounter).
	/// Each spawned racer's actual chance is this +/- <see cref="SkillVariance"/>. A failed roll = the
	/// driver doesn't back off and may rear-end the car ahead (a realistic mistake).</summary>
	[Property, Group( "Skill" ), Range( 0f, 1f )] public float TrafficAvoidBase { get; set; } = 0.65f;

	/// <summary>Base chance this driver takes the proper RACING LINE through a corner (rolled per
	/// corner). Actual chance is this +/- <see cref="SkillVariance"/>. A failed roll = a lazy line
	/// (barely clips the apex), so that corner is slower - a less skilled driver.</summary>
	[Property, Group( "Skill" ), Range( 0f, 1f )] public float RacingLineBase { get; set; } = 0.80f;

	/// <summary>Per-car spread applied to both base chances at spawn (+/-). 0.15 = +/-15 percentage
	/// points, so avoid 50-80% and line 65-95% across the field - every racer is a bit different.</summary>
	[Property, Group( "Skill" ), Range( 0f, 0.5f )] public float SkillVariance { get; set; } = 0.15f;

	/// <summary>
	/// Lateral wander of the tracked line, units (+/- roughly this much). A human never holds a
	/// geometrically exact line even on a straight; without this every driver traced the identical
	/// ideal arc and the field looked machine-perfect. Two incommensurate sine waves with per-driver
	/// phases, scaled up for sloppier drivers - deterministic per spawn, organic on screen. The grass
	/// guard still applies after it, so wandering never carries the cut off the racing surface.
	/// </summary>
	[Property, Group( "Skill" )] public float LineWander { get; set; } = 18f;

	/// <summary>
	/// Chance per corner that a driver deliberately takes the shortcut anyway - grass guard waived
	/// for that whole corner. Scaled x0.5 for timid drivers up to x1.5 for aggressive ones, so at
	/// 0.12 the field cuts roughly one corner in six to twelve. The cut still costs what the physics
	/// says it costs (grass grip and drag), which is the honest deterrent.
	/// </summary>
	[Property, Group( "Skill" ), Range( 0f, 1f )] public float GrassCutChance { get; set; } = 0.12f;

	/// <summary>
	/// How often a driver misjudges a corner, before skill is taken into account. The actual chance is
	/// this x (1 - racing-line skill), so the sharp ones blunder rarely and the scrappy ones regularly.
	/// 0 makes the field faultless, which is what it was.
	/// </summary>
	[Property, Group( "Skill" ), Range( 0f, 1f )] public float MistakeRate { get; set; } = 0.55f;

	/// <summary>How badly a misjudged corner is overcooked - 0.3 means believing in up to 30% more grip than there is, which is a wide exit and a real handful of lost time.</summary>
	/// <summary>
	/// How badly a misjudged corner is overcooked, as a fraction of the grip actually budgeted.
	///
	/// This has to clear the REAL limit to produce a real mistake. With RaceGripFraction at 0.70 a 30%
	/// overestimate only reaches 0.91 of what the tires deliver - the driver misjudged the corner and the
	/// physics forgave him, which is exactly why the field still looked faultless. 0.6 takes a blunder to
	/// 1.12 of the limit, past the point where the car genuinely runs out of grip.
	/// </summary>
	[Property, Group( "Skill" ), Range( 0f, 1f )] public float MistakeSeverity { get; set; } = 0.6f;

	/// <summary>Chance of a misjudged corner that applies to EVERY driver regardless of skill - even the sharp ones drop one occasionally.</summary>
	[Property, Group( "Skill" ), Range( 0f, 0.5f )] public float MistakeFloor { get; set; } = 0.08f;

	[Property, Group( "Traffic" )] public float FollowDistance { get; set; } = 500f;
	[Property, Group( "Traffic" )] public float ProbeRadius { get; set; } = 55f;

	/// <summary>
	/// How hard this driver races OTHER CARS, 0..1. It is deliberately separate from skill: skill is how
	/// well they drive the road, aggression is how willing they are to fight over it. Raising it makes the
	/// driver commit to more passes, sit closer alongside instead of yielding, lift less when a car is in
	/// the way (which is what a chop across the nose looks like from the other seat), and lean harder on
	/// the risky-but-quick line through corners. Rolled per opponent in RaceManager.ApplyOpponentPreset.
	/// </summary>
	[Property, Group( "Racecraft" ), Range( 0f, 1f )] public float Aggression { get; set; } = 0.5f;

	/// <summary>Gap (units) at which a car ahead becomes a passing opportunity worth committing to.</summary>
	[Property, Group( "Racecraft" )] public float OvertakeScanDistance { get; set; } = 950f;

	/// <summary>Lateral shift (units) taken to go round a car being passed.</summary>
	[Property, Group( "Racecraft" )] public float OvertakeOffset { get; set; } = 110f;

	/// <summary>
	/// Hard cap (units) on the TOTAL racecraft offset. Passing and not-yielding stack, and they stack on
	/// top of the apex cut - left unbounded the three together walked the car clean off the road, and an
	/// off-route car drops into NavMesh recovery at 70 km/h, which is where whole minutes go missing.
	/// </summary>
	[Property, Group( "Racecraft" )] public float MaxRacecraftOffset { get; set; } = 130f;

	/// <summary>
	/// How long (seconds) a committed pass may last before it is dropped and re-rolled. Without a limit
	/// the commitment never ends in a pack - there is always a car within scan range - so the driver
	/// would hold its offset line for the entire lap instead of returning to the racing line.
	/// </summary>
	[Property, Group( "Racecraft" )] public float OvertakeCommitSeconds { get; set; } = 5f;

	/// <summary>How far to the side (units) the car looks for room before pulling out or leaning away.</summary>
	[Property, Group( "Racecraft" )] public float SideProbeDistance { get; set; } = 430f;

	/// <summary>Side clearance (units) the driver tries to keep from whatever is alongside. Aggression eats into it.</summary>
	[Property, Group( "Racecraft" )] public float SideClearance { get; set; } = 145f;

	/// <summary>How fast the racecraft offset eases in and out, 1/sec - low enough that a pass is a lean, not a swerve.</summary>
	[Property, Group( "Racecraft" ), Range( 0.5f, 10f )] public float RacecraftResponse { get; set; } = 2.5f;

	/// <summary>Speed advantage (units/s) over the car ahead needed before a pass is considered worth it.</summary>
	[Property, Group( "Racecraft" )] public float OvertakeSpeedMargin { get; set; } = 40f;

	/// <summary>
	/// How far a driver's braking point may sit from the ideal, as a fraction of
	/// <see cref="PlannedBrakeDecel"/>. The DIRECTION comes from <see cref="Aggression"/> - a hard charger
	/// credits itself with more stopping power than it has and brakes late (and sometimes runs wide), a
	/// timid one under-credits itself and brakes early. The MAGNITUDE is governed by racing-line skill: a
	/// skilled driver lands near the true figure whatever its temperament, while a scrappy one misses by
	/// the full spread. 0 makes every driver brake at the same textbook point.
	/// </summary>
	[Property, Group( "Racecraft" ), Range( 0f, 0.5f )] public float BrakePointSpread { get; set; } = 0.18f;

	/// <summary>
	/// How steeply racing-line skill suppresses the aggression bias on the braking point. 1 = they trade
	/// off linearly; higher makes skill dominate at the top of the range, so a strong driver brakes near
	/// the real limit regardless of temperament while a weak one is ruled by it.
	/// </summary>
	[Property, Group( "Racecraft" ), Range( 1f, 4f )] public float SkillDominance { get; set; } = 1.8f;

	/// <summary>Floor on how much aggression still colours the braking point at maximum skill - so a top driver keeps a trace of character instead of becoming a metronome.</summary>
	[Property, Group( "Racecraft" ), Range( 0f, 0.5f )] public float MinAggressionInfluence { get; set; } = 0.12f;

	// Eased lateral offset from racecraft (passing + not-quite-yielding), road-right positive.
	/// <summary>Diagnostics from the last TargetSpeed() walk - what the planner actually saw.</summary>
	public float DebugMinRadius;
	public float DebugALat;
	public int DebugRoutePoints;

	float racecraftOffset;
	bool overtakeCommitted;
	float overtakeSide;
	float overtakeCommitTimer;

	// Shared per-frame forward probe: who is ahead and how far.
	Car aheadCar;
	float aheadGap;

	/// <summary>How far off the racing line (units, lateral) the car may drift before it stops chasing
	/// the line directly and asks the NavMesh for a drivable route back - without this, a car punted
	/// off-track beelines at the line through grass, kerbs or walls.</summary>
	[Property, Group( "Recovery" )] public float OffRouteDistance { get; set; } = 700f;

	/// <summary>Once back within this lateral distance of the racing line, nav recovery ends and normal
	/// line-tracking resumes.</summary>
	[Property, Group( "Recovery" )] public float RejoinDistance { get; set; } = 300f;

	/// <summary>Speed cap while driving a recovery path, km/h - slow enough that the simple aim-point
	/// steering used for recovery stays stable.</summary>
	[Property, Group( "Recovery" )] public float NavRecoverySpeedKmh { get; set; } = 70f;

	/// <summary>
	/// Seconds a car must be off the line AND making no progress along it before recovery takes over.
	///
	/// Distance alone used to be the whole test, and that made the road a rail: a driver who ran wide,
	/// cut a plaza or took a line the lane never had was, at 700 units, declared lost and handed to a
	/// 70 km/h rescue that bypassed the racing controller entirely until it had clawed back to within
	/// 300. Being somewhere unusual is a racing decision; being unable to get anywhere is the fault.
	/// Requiring both means a wide line costs nothing and a car buried in a courtyard is still rescued.
	///
	/// Zero restores the old distance-only behaviour, which is also what a hotload hands this field.
	/// </summary>
	[Property, Group( "Recovery" )] public float LostSeconds { get; set; } = 3f;

	List<Vector3> path;
	int idx;
	bool isDisabled;
	float impactStun;
	Vector3 lastAim;
	float stuckTime;

	// Progress tracking for the stuck watchdog: where the car was when it last covered ground, and
	// how long recoveries are barred for after one fires.
	Vector3 stuckAnchor;
	bool hasStuckAnchor;
	float recoverCooldown;

	/// <summary>
	/// Chance per corner that this driver takes a shortcut across it, before aggression weighting.
	///
	/// OPTIONAL, deliberately. The route stays the reference - what this adds is permission to leave it
	/// when the ground allows, not an obligation to find the fastest path. Zero disables shortcuts
	/// entirely, which is also what a hotload hands this field, so the behaviour only appears on a
	/// fresh play.
	/// </summary>
	[Property, Group( "Shortcuts" )] public float ShortcutChance { get; set; } = 0.25f;

	/// <summary>
	/// Furthest a shortcut may reach, in route points. Every end from three points ahead up to this is
	/// considered and the one that saves most is taken.
	///
	/// It searches rather than using one fixed reach because a fixed reach has to guess where the corner
	/// is. Measured 2026-08-14 with a reach of exactly 5: every single attempt was declined at ratios
	/// like "chord 3161 vs route 3177" - a 0.5% saving - because PreviewCorner looks six points ahead
	/// and fires the roll for a bend that sat just PAST the five-point window being measured. The window
	/// was straight road on both sides of nothing.
	/// </summary>
	[Property, Group( "Shortcuts" )] public int ShortcutLookahead { get; set; } = 10;

	/// <summary>A chord only counts as a shortcut if it is at most this fraction of the route it
	/// replaces. Stops the car "cutting" a straight, where the chord saves nothing and the only effect
	/// would be drifting off the road for no reason.</summary>
	[Property, Group( "Shortcuts" )] public float ShortcutGain { get; set; } = 0.85f;

	/// <summary>Half-width of the clearance probe along a candidate chord, units. Wider is safer and
	/// refuses more cuts.</summary>
	[Property, Group( "Shortcuts" )] public float ShortcutClearance { get; set; } = 60f;

	/// <summary>Seconds after a shortcut ends before another may start.</summary>
	[Property, Group( "Shortcuts" )] public float ShortcutCooldown { get; set; } = 5f;

	/// <summary>Seconds between free-space scans. The scan is what gives the driver any notion of the
	/// space around it - without one it knows only its route.</summary>
	[Property, Group( "Shortcuts" )] public float ShortcutProbeInterval { get; set; } = 2f;

	/// <summary>How far each scan ray reaches, units. Also the furthest a shortcut can usefully be
	/// judged: past this the driver has no idea what is there.</summary>
	[Property, Group( "Shortcuts" )] public float ShortcutProbeRange { get; set; } = 3000f;

	/// <summary>Height above the car's origin the scan rays are cast from, units - body height, so the
	/// rays clear kerbs and ground undulation and see walls, barriers and pillars.</summary>
	[Property, Group( "Shortcuts" )] public float ShortcutProbeHeight { get; set; } = 40f;

	/// <summary>
	/// Extra caution applied on top of the MEASURED surface speed of a shortcut - unfamiliar ground,
	/// no racing line, whatever the probe could not see.
	///
	/// The surface itself is sampled rather than assumed, because a single constant cannot be right for
	/// both a paved yard and a muddy verge. The first attempt used 0.55 flat - the grip of grass - and
	/// the arithmetic made shortcuts impossible: at that speed a chord has to be under 55% of the road
	/// merely to break even, while even a perfect right-angle cut is 71%. Twenty consecutive attempts
	/// were declined, all of them on time rather than on geometry.
	/// </summary>
	[Property, Group( "Shortcuts" )] public float ShortcutSpeedFraction { get; set; } = 0.9f;

	/// <summary>Seconds a shortcut must save before it is worth taking. Small on purpose: the comparison
	/// it guards is already conservative on both sides.</summary>
	[Property, Group( "Shortcuts" )] public float ShortcutMinTimeSaved { get; set; } = 0.15f;

	/// <summary>
	/// Speed the car can expect to carry across this chord, as a fraction of its road pace.
	///
	/// Sampled from the surface table at the middle and far end of the chord, worst of the two. Speed
	/// through a corner goes as sqrt(grip) - v = sqrt(mu*g*R) - so a surface with half the grip costs
	/// about 30% of the speed, not half of it. Using grip directly, as the first version did, roughly
	/// doubled the penalty and made every cut lose.
	/// </summary>
	float ShortcutSurfaceFactor( Vector3 from, Vector3 to )
	{
		var worst = 1f;
		for ( var i = 1; i <= 2; i++ )
		{
			var at = Vector3.Lerp( from, to, i * 0.5f );
			var tr = Scene.Trace.Ray( at + Vector3.Up * 80f, at - Vector3.Up * 160f )
				.IgnoreGameObjectHierarchy( GameObject )
				.WithoutTags( "traffic", "car" )
				.Run();

			// No ground under the chord at all is a hole, a drop or an unloaded cell - refuse outright.
			if ( !tr.Hit )
				return 0f;

			worst = MathF.Min( worst, Car.ResolveSurfaceResponse( tr.Surface ).Grip );
		}
		return MathF.Sqrt( MathX.Clamp( worst, 0f, 1f ) );
	}

	/// <summary>Last free-space scan: the eight directions probed and how far each was clear. Lazily
	/// allocated because a hotload hands reference fields null, not their initialiser.</summary>
	Vector3[] probeDir;
	float[] probeFree;
	float probeTimer;

	/// <summary>How much clear room the last scan found toward this direction, units. Eight rays means
	/// the answer is never more than 22.5 degrees off the direction asked about, which is close enough
	/// to decide whether a cut is WORTH considering - the chord's own swept probe then confirms the
	/// line actually driven.</summary>
	float FreeRoomToward( Vector3 dir )
	{
		if ( probeDir is null || probeFree is null )
			return 0f;

		var d = dir.WithZ( 0 ).Normal;
		var bestDot = -2f;
		var room = 0f;
		for ( var i = 0; i < probeDir.Length; i++ )
		{
			var dot = Vector3.Dot( d, probeDir[i] );
			if ( dot <= bestDot )
				continue;
			bestDot = dot;
			room = probeFree[i];
		}
		return room;
	}

	/// <summary>
	/// Feels out the space around the car: eight rays from the body, evenly spaced, once every couple
	/// of seconds.
	///
	/// Cheap on purpose. Eight traces at 0.5 Hz per racer is nothing next to what the car already casts
	/// per frame, and the result is a standing answer to "which way is open" that the shortcut search
	/// can consult without tracing per candidate. It is deliberately about GEOMETRY, not surface: a cut
	/// through a gap between buildings, along a service road or across a car park is as legitimate as
	/// one over grass, and the collider is the only thing that knows which of those exist.
	/// </summary>
	void ScanSurroundings()
	{
		if ( probeDir is null || probeDir.Length != 8 )
			probeDir = new Vector3[8];
		if ( probeFree is null || probeFree.Length != 8 )
			probeFree = new float[8];

		var range = MathF.Max( 1f, ShortcutProbeRange );
		var origin = WorldPosition + Vector3.Up * ShortcutProbeHeight;
		var fwd = WorldRotation.Forward.WithZ( 0 ).Normal;
		if ( fwd.LengthSquared < 0.5f )
			fwd = Vector3.Forward;

		for ( var i = 0; i < 8; i++ )
		{
			var dir = Rotation.FromYaw( i * 45f ) * fwd;
			probeDir[i] = dir;

			var tr = Scene.Trace.Ray( origin, origin + dir * range )
				.Radius( ShortcutClearance )
				.IgnoreGameObjectHierarchy( GameObject )
				.WithoutTags( "traffic", "car" )
				.Run();

			probeFree[i] = tr.Hit ? tr.Distance : range;
		}
	}

	// Active shortcut: the chord from where it was taken to the route point it rejoins.
	Vector3 cutStart, cutTarget;
	bool cutting;
	float cutRecheck, cutCooldownLeft;

	/// <summary>True while the car is deliberately off the route taking a shortcut.</summary>
	public bool IsShortcutting => cutting;

	// Progress along the line while off it, for the "lost, not merely wide" test - see LostSeconds.
	int lastLineIdx = -1;
	float noLineProgress;

	// off-route recovery: a short list of points from wherever the car ended up back to the line.
	// Built from the NavMesh when the scene has one, else from the road network - see TryStartRecovery.
	List<Vector3> navPath;
	int navIdx;
	float navRepathCooldown;

	/// <summary>
	/// Optional road-network recovery provider: given (carWorldPosition, routeTarget), returns a list of
	/// world-space waypoints leading back onto the road (or null/empty to fall back to direct steering).
	/// </summary>
	public static Func<Vector3, Vector3, List<Vector3>> RoadRecoveryProvider;

	// per-car skill, rolled once at spawn from the base +/- variance
	float trafficAvoidSkill;
	float racingLineSkill;
	float wanderPhaseA;
	float wanderPhaseB;

	// event-triggered decisions (held for the whole encounter / corner, not re-rolled every frame)
	bool carAheadPrev;
	bool avoidThisEncounter;
	bool inCornerPrev;
	bool apexThisCorner = true;
	bool grassCutThisCorner;
	float cornerMistake = 1f;

	public int RouteRemaining => path is null ? 0 : Math.Max( 0, path.Count - idx );
	public bool IsDisabledByImpact => isDisabled;

	public Vector3 DebugAim { get; private set; }
	public float DebugGovernedLimit { get; private set; }
	public float DebugAimStep { get; private set; }
	public int DebugNavIndex => idx;
	/// <summary>True while the car is driving a recovery path instead of racing. Used to report false
	/// unconditionally, which was harmless only because recovery could never start in Bayview - the
	/// navmesh is disabled there and that was the sole source of a path. Now that the road network can
	/// produce one, the flag has to say so, or the [TrafDbg] rec= column lies about the very thing it
	/// exists to show.</summary>
	public bool DebugRecovering => navPath is not null;

	public void SetExternalRoute( List<Vector3> points )
	{
		path = points;
		idx = 0;

		// A SHORTCUT SURVIVES A ROUTE REFILL. TrafficCar tops the route up every couple of seconds and
		// each top-up lands here, so cancelling outright meant no cut ever lived long enough to drive -
		// measured, IsShortcutting never once read true. The chord is stored as world positions, not
		// indices, so a refill that keeps the tail leaves it perfectly valid; only a route rebuilt
		// somewhere else invalidates it. Tell the two apart by asking whether the chord still ends near
		// the new route.
		if ( cutting && !RouteReaches( cutTarget ) )
			cutting = false;

		lastLineIdx = -1;
		noLineProgress = 0f;
	}

	/// <summary>Does the route pass near this point? Used to tell a route top-up (keeps the tail, so
	/// the answer is yes) from a route rebuilt somewhere else entirely.</summary>
	bool RouteReaches( Vector3 point )
	{
		if ( path is null )
			return false;
		foreach ( var p in path )
		{
			if ( p.Distance( point ) < 400f )
				return true;
		}
		return false;
	}

	public void Disable() => isDisabled = true;

	/// <summary>Racers are not pool stock and are never re-seated, but the traffic driver
	/// interface is shared - so a reset here just undoes the crash state.</summary>
	public void Revive()
	{
		isDisabled = false;
		if ( Car is not null )
			Car.IsAiControlled = true;
	}

	/// <summary>
	/// Re-points <see cref="idx"/> at the route point nearest the car, searching the WHOLE route. The
	/// normal tracker only scans a 12-point window ahead and never moves backward, so after a teleport
	/// (stuck recovery) it can't find where the car actually is - it would keep aiming at whatever it was
	/// last locked onto. Resetting to 0 was worse still: on a multi-lap route that sends the car back to
	/// the start line, out of the window's reach forever, which is what left recovered bots driving into a
	/// barrier and never leaving it.
	/// </summary>
	void ReseedRouteIndex()
	{
		if ( path is null || path.Count == 0 )
		{
			idx = 0;
			return;
		}

		var pos = Car.IsValid() ? Car.WorldPosition : WorldPosition;
		var best = 0;
		var bestDist = float.MaxValue;

		for ( var i = 0; i < path.Count; i++ )
		{
			var d = pos.DistanceSquared( path[i] );
			if ( d < bestDist )
			{
				bestDist = d;
				best = i;
			}
		}

		idx = best;
	}

	protected override void OnStart()
	{
		if ( Car is not null )
		{
			Car.IsAiControlled = true;
			Car.OnHardCollision += HandleHardCollision;
		}

		// roll THIS racer's skills once - a field of drivers each a little better or worse.
		// Cruise mode adds +10% traffic avoidance: a cruiser is commuting, not fighting for
		// position, so it backs off for traffic more reliably than a full-send racer would.
		var avoidBase = TrafficAvoidBase + ( CruiseMode ? 0.10f : 0f );
		trafficAvoidSkill = MathX.Clamp( avoidBase + Game.Random.Float( -SkillVariance, SkillVariance ), 0f, 1f );
		racingLineSkill = MathX.Clamp( RacingLineBase + Game.Random.Float( -SkillVariance, SkillVariance ), 0f, 1f );
		wanderPhaseA = Game.Random.Float( 0f, MathF.PI * 2f );
		wanderPhaseB = Game.Random.Float( 0f, MathF.PI * 2f );
	}

	/// <summary>
	/// Is this point on a surface worth racing on? Same resolver the tire model uses, so "road" here
	/// always agrees with what the car's grip will actually be. The 0.85 gate passes asphalt (1.0),
	/// worn asphalt and concrete kerbs (0.95), and rejects grass (0.55), dirt, gravel and sand.
	/// </summary>
	bool IsRacingSurface( Vector3 point )
	{
		var tr = Scene.Trace.Ray( point + Vector3.Up * 80f, point - Vector3.Up * 160f )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "car", "traffic", "trigger" )
			.Run();

		if ( !tr.Hit )
			return false;   // off the world entirely - certainly not road

		return Car.ResolveSurfaceResponse( tr.Surface ).Grip >= 0.85f;
	}

	protected override void OnDestroy()
	{
		if ( Car is not null )
			Car.OnHardCollision -= HandleHardCollision;
	}

	void HandleHardCollision( float impactSpeed, Car otherCar )
	{
		if ( impactSpeed < DisableImpactSpeed )
			return;

		// A BIG HIT NO LONGER RETIRES THE DRIVER. It used to set isDisabled, which coasted the car to a
		// stop and handed it to the parking lock - so one hard contact removed a bot from the race for
		// good and the field thinned out lap by lap. Now the hit just rattles them: a short spell of
		// reduced input while the car settles, then they carry on racing. isDisabled stays for the
		// explicit Disable() call, which is a deliberate retirement rather than a racing incident.
		impactStun = MathF.Max( impactStun, ImpactStunSeconds );
	}

	protected override void OnFixedUpdate()
	{
		if ( Car is null )
			return;

		if ( impactStun > 0f )
			impactStun -= Time.Delta;

		// STUCK / FLIPPED watchdog: reset onto the road exactly like the player (Car.Recover snaps to
		// the nearest following lane, facing forward). Fires when rolled over, or pushing the throttle
		// with almost no motion, for a few seconds. Also un-wrecks a disabled racer so it rejoins.
		var upright = Vector3.Dot( WorldRotation.Up, Vector3.Up );

		// Wedged = crawling when it should be racing. The old test also required throttle > 0.3, so a car
		// pinned against a barrier whose own corner planner had commanded the throttle down never counted
		// as stuck and sat there for the rest of the race. Being under 40 u/s at all is abnormal for a
		// racing line, so that alone is the signal now.
		// NO PROGRESS, not merely slow. Speed alone cannot tell a car wedged against a barrier from
		// one crawling in a queue, at a light, or nose-to-tail behind a slower racer - and this
		// watchdog TELEPORTS, so every false positive is a car vanishing out of the pack every three
		// seconds in full view. Measure the thing that actually matters instead: distance covered.
		// A car that has moved a car-length or two is going somewhere, however slowly.
		if ( recoverCooldown > 0f )
			recoverCooldown -= Time.Delta;

		if ( !hasStuckAnchor )
		{
			stuckAnchor = WorldPosition;
			hasStuckAnchor = true;
		}
		else if ( WorldPosition.Distance( stuckAnchor ) > 400f )
		{
			stuckAnchor = WorldPosition;
			stuckTime = 0f;
		}

		// Rolled over is still an instant qualifier - a car on its roof makes no progress by
		// definition and waiting for the distance test to notice only delays the inevitable.
		var wedged = upright < 0.4f || Car.Speed < 40f;

		// Never accumulate while the car isn't actually under AI control - at the grid the race freezes
		// every bot for the 3s countdown, which is exactly the watchdog's timeout, so it would "recover"
		// the whole field off the start line.
		if ( Car.IsAiControlled && wedged )
			stuckTime += Time.Delta;
		else
			stuckTime = 0f;

		if ( stuckTime > 3f && recoverCooldown <= 0f )
		{
			Car.Recover();
			Car.IsAiControlled = true;
			isDisabled = false;
			stuckTime = 0f;
			stuckAnchor = WorldPosition;

			// A recovery that did not help must not be retried on the next tick of the same three
			// seconds; give the car time to actually drive away before it can be picked up again.
			recoverCooldown = 6f;

			ReseedRouteIndex();   // NOT 0 - see ReseedRouteIndex
			lastAim = Vector3.Zero;
			return;
		}

		if ( isDisabled )
		{
			// a wrecked racer just coasts to a stop, then hands off to the car's parking lock
			if ( Car.Speed < Car.ParkingLockSpeed )
				Car.IsAiControlled = false;
			else
				Car.SetAiInput( -0.4f, 0f );
			return;
		}

		if ( path is null || path.Count < 2 || idx >= path.Count - 1 )
		{
			Car.SetAiInput( 0f, 0f );
			return;
		}

		var fwd = WorldRotation.Forward.WithZ( 0 ).Normal;
		var right = WorldRotation.Right.WithZ( 0 ).Normal;
		var frontOffset = Car.FrontAxle is not null ? Car.FrontAxle.PositionForward : 46.9f;
		var frontPos = WorldPosition + fwd * frontOffset;

		ClosestOnPath( frontPos, out var nearest, out var tangent );

		// OFF-ROUTE RECOVERY: knocked far off the racing line, chasing it directly means driving through
		// whatever lies between (grass, kerbs, walls). Ask for a drivable path back to a point ahead on
		// the line and follow that instead; normal racing resumes near the line. The path comes from the
		// NavMesh where the scene has one and from the road network otherwise - which is what makes this
		// work in Bayview at all, since that scene ships with the navmesh disabled.
		var offRouteDist = ( frontPos - nearest ).WithZ( 0 ).Length;
		navRepathCooldown -= Time.Delta;

		// LOST, OR JUST WIDE? ClosestOnPath only ever moves idx forward, so a rising idx means the car
		// is genuinely covering the route - across a field, down a side street, however it likes. A car
		// that is off the line and NOT advancing is the one in trouble. Timing only runs while off the
		// line, so a clean lap never accumulates it.
		if ( offRouteDist > OffRouteDistance )
		{
			if ( idx > lastLineIdx )
			{
				lastLineIdx = idx;
				noLineProgress = 0f;
			}
			else
			{
				noLineProgress += Time.Delta;
			}
		}
		else
		{
			lastLineIdx = idx;
			noLineProgress = 0f;
		}

		if ( navPath is not null )
		{
			if ( offRouteDist < RejoinDistance || !FollowRecoveryPath() )
			{
				navPath = null; // rejoined the line (or path exhausted) - back to racing
				noLineProgress = 0f;
			}
			else
			{
				return;
			}
		}
		else if ( !cutting && offRouteDist > OffRouteDistance && noLineProgress >= LostSeconds && navRepathCooldown <= 0f )
		{
			TryStartRecovery();
			if ( navPath is not null && FollowRecoveryPath() )
				return;
		}

		// RACING LINE: shift the tracked point toward the inside of the upcoming corner (apex cut).
		// racingSign is +1 for a right-hand corner ahead, -1 for left; the inside of a right corner is
		// to the right, so we offset along +right for a right corner. On a straight the preview turn is
		// ~0 and the offset collapses to the centre line.
		// ONE forward probe per frame, shared by racecraft and the follow logic below (it used to be
		// traced twice, with two different ranges, which could disagree about whether anyone was there).
		aheadCar = TryGetCarAhead( out var probeCar, out var probeGap ) ? probeCar : null;
		aheadGap = probeGap;

		// FREE-SPACE SCAN. Runs on its own clock rather than at the moment a cut is considered, so the
		// answer is already there when the question comes up - and so the cost is a fixed eight traces
		// every couple of seconds instead of a burst per candidate. Skipped entirely when shortcuts are
		// switched off, and while one is under way (the chord has its own re-probe).
		if ( ShortcutChance > 0f && !cutting )
		{
			probeTimer -= Time.Delta;
			if ( probeTimer <= 0f )
			{
				probeTimer = MathF.Max( 0.5f, ShortcutProbeInterval );
				ScanSurroundings();
			}
		}

		var (racingSign, apexFrac) = PreviewCorner();

		// SKILL: on entering each new corner, roll whether this driver nails the racing line. A muffed
		// roll clips only a fraction of the apex (a lazy, slower line) - held for the whole corner.
		var inCorner = apexFrac > 0.25f;
		if ( inCorner && !inCornerPrev )
		{
			apexThisCorner = Game.Random.Float( 0f, 1f ) < racingLineSkill;

			// ...and whether they fancy running wide onto the verge this time. Rolled per corner,
			// weighted by aggression - the guard below stands down for the corner when this lands.
			grassCutThisCorner = Game.Random.Float( 0f, 1f )
				< GrassCutChance * MathX.Lerp( 0.5f, 1.5f, Aggression );

			// ...and whether they take an actual SHORTCUT across it. Different thing from the line above:
			// that one widens the racing line by a few tens of units and stays on the road's shoulder,
			// this one leaves the route entirely for a chord. Offered, never required - the roll can
			// decline, the chord can turn out not to save anything, and the clearance probe can veto it.
			if ( !cutting && cutCooldownLeft <= 0f
				&& Game.Random.Float( 0f, 1f ) < ShortcutChance * MathX.Lerp( 0.5f, 1.5f, Aggression ) )
				TryStartShortcut( frontPos );

			// A REAL MISTAKE, not just a lazy line. The lazy-apex roll above costs almost nothing in
			// lap time, which is why the field never actually erred - they were simply fast and clean.
			// Here the driver misjudges the grip available for THIS corner and carries too much speed
			// in; the time loss then comes out of the physics as a wide exit and a correction, rather
			// than from an invented penalty. Weighted by how unskilled the driver is, so the quick ones
			// still rarely blunder.
			// A floor on the chance: weighting purely by (1 - skill) meant the quick drivers - which is
			// most of the field - erred on 3% of corners, i.e. never. Everyone blunders sometimes.
			var chance = MistakeFloor + MistakeRate * ( 1f - racingLineSkill );
			cornerMistake = Game.Random.Float( 0f, 1f ) < chance
				? MathX.Lerp( 1.10f, 1f + MistakeSeverity, Game.Random.Float( 0f, 1f ) )
				: 1f;
		}
		inCornerPrev = inCorner;
		// cruise mode kills the apex cut entirely -> track the lane (route) straight down the middle.
		// A muffed line roll still gets a bigger share of the apex the more aggressive the driver is -
		// they lean on it rather than settling for the tidy, slow line.
		var lazyLine = MathX.Lerp( 0.25f, 0.7f, Aggression );
		var lineQuality = CruiseMode ? 0f : ( apexThisCorner ? 1f : lazyLine );

		// Aggression also widens the cut itself: closer to the kerb is quicker and less forgiving.
		var apexReach = RaceLineOffset * MathX.Lerp( 1f, 1.25f, Aggression );

		// TURN-IN TIMING. PreviewCorner looks 6 route points (~2000+ units) ahead, and the offset it
		// produces was applied to the point the car is on RIGHT NOW - so the aim drifted toward the apex
		// while the car was still on the approach and it turned in far too early. The preview still picks
		// the SIDE and how hard the bend is; how much of that offset is actually taken is now gated on the
		// curvature under the car, so the line stays out wide until the corner genuinely starts.
		var apexHere = apexFrac * LocalCornerFraction();

		var lineRight = Vector3.Cross( tangent, Vector3.Up ).Normal; // road-right, from the tangent
		var apex = nearest + lineRight * ( racingSign * apexHere * apexReach * lineQuality );

		// Racecraft rides ON TOP of the racing line: pull out to pass, lean away from a car alongside.
		if ( !CruiseMode )
			apex += lineRight * UpdateRacecraft( frontPos, right, TargetSpeed(), apexFrac );

		// HUMAN HANDS: slow lateral wander of the aim, per-driver phases, sloppier drivers sway more.
		// Frequencies are incommensurate so the pattern never visibly repeats.
		var wanderAmp = LineWander * MathX.Lerp( 0.6f, 1.4f, 1f - racingLineSkill );
		var wander = MathF.Sin( Time.Now * 0.37f + wanderPhaseA ) + 0.5f * MathF.Sin( Time.Now * 1.13f + wanderPhaseB );
		apex += lineRight * ( wander * wanderAmp * ( CruiseMode ? 0.4f : 1f ) );

		// GRASS GUARD. The apex cut knows the geometry of the corner but nothing about where the
		// asphalt ends - RaceLineOffset is sized for "half a road width", and on narrow sections the
		// cut (plus aggression, racecraft and wander on top) landed the aim on the grass, which the
		// drivers then dutifully drove across. Ground-truth the aim with the same surface table the
		// tires use: kerbs and concrete pass, grass/dirt/sand do not. Try the full shift, then half,
		// then give up and track the lane centre.
		if ( !cutting && !grassCutThisCorner && apex != nearest && !IsRacingSurface( apex ) )
		{
			var half = nearest + ( apex - nearest ) * 0.5f;
			apex = IsRacingSurface( half ) ? half : nearest;
		}

		// SHORTCUT. Overrides the racing line outright rather than adding to it - a chord and an apex cut
		// are two answers to the same question, and summing them would aim somewhere neither intended.
		// The grass guard above is skipped while cutting for the same reason it exists: it enforces
		// "stay on the asphalt", which is exactly the rule a shortcut is choosing to set aside.
		cutCooldownLeft = MathF.Max( 0f, cutCooldownLeft - Time.Delta );
		if ( cutting )
		{
			cutRecheck -= Time.Delta;

			// Done when the chord's end is reached, or when the route pointer has caught up with it -
			// ClosestOnPath advances as the car passes points, so a cut that has been driven through
			// shows up as idx arriving rather than as a distance.
			if ( ( cutTarget - frontPos ).WithZ( 0 ).Length < 250f
				|| ( path is not null && idx >= path.Count - 1 ) )
			{
				EndShortcut();
			}
			else if ( cutRecheck <= 0f )
			{
				// The ground ahead is only known as of when the cut was taken; re-probe as the car
				// travels so a chord that turns out to be blocked is abandoned instead of driven into.
				cutRecheck = 0.25f;
				if ( !ShortcutClear( frontPos, cutTarget ) )
					EndShortcut();
			}

			if ( cutting )
				apex = nearest + lineRight * ShortcutOffset( nearest, lineRight );
		}

		DebugAim = apex;
		DebugAimStep = ( lastAim == Vector3.Zero ) ? 0f : apex.Distance( lastAim );
		lastAim = apex;

		// Stanley toward the racing-line point. Signs: crossTrack/headingErr are "+ = to the right";
		// Car.SetAiInput's steer sign is the OPPOSITE, so the final steer is NEGATED (this sign flip
		// was the root cause of AI cars steering off every bend - see TrafficPathDriver's note).
		var crossTrack = Vector3.Dot( apex - frontPos, right );
		var headingErr = MathF.Atan2( Vector3.Dot( tangent, right ), Vector3.Dot( tangent, fwd ) );
		var gain = CruiseMode ? CruiseStanleyGain : StanleyGain; // cruise holds the lane harder
		var stanley = MathF.Atan2( gain * crossTrack, StanleySoftSpeed + Car.Speed );
		var steerRad = HeadingGain * headingErr + stanley;
		var maxSteer = Car.MaxSteerAngle > 1f ? Car.MaxSteerAngle : 32f;
		var steer = -MathX.Clamp( steerRad * ( 180f / MathF.PI ) / maxSteer, -1f, 1f );

		// LOW-SPEED AUTHORITY RAMP: at a standstill the cross-track term commands full lock toward
		// the (laterally offset) racing line, its sign flips as the nose creeps, and the AI's
		// zero-ramp steering renders that as a lock-to-lock wig-wag on the grid (user-caught).
		// 25% authority when stopped, full by ~30 km/h - past that the soft-speed term governs
		// and racing behaviour is untouched.
		steer *= MathX.Clamp( 0.25f + Car.Speed / 350f, 0.25f, 1f );

		// SPEED at the limit, planned with late braking - capped to the steady cruise speed (class
		// cap + the over-the-limit offset) in cruise mode
		var desiredSpeed = TargetSpeed();
		if ( CruiseMode )
			desiredSpeed = MathF.Min( desiredSpeed, ( CruiseSpeedKmh + CruiseSpeedOffsetKmh ) / 3.6f / Car.MetersPerUnit );

		// RUBBER BAND, the quiet half: ease the smoothed pace hint toward its target, and while
		// LEADING give up at most PaceEaseFraction of the planned speed - a slightly earlier lift,
		// scaled into everything the planner already does (corner speeds included), so there is no
		// one place where the car visibly "brakes for no reason". The pushing half is nitro, below.
		Pace = MathX.Approach( Pace, paceTarget, PaceResponse * Time.Delta );
		if ( !CruiseMode && Pace < 0f )
			desiredSpeed *= 1f - MathX.Clamp( PaceEaseFraction, 0f, 0.1f ) * MathX.Clamp( -Pace, 0f, 1f );

		// TRAFFIC AVOIDANCE, gated by skill: on each NEW car appearing ahead, roll whether this driver
		// reacts. If yes, back off to keep a gap; if the roll failed, ignore it and keep racing speed
		// (a realistic mistake - a lower-skilled driver rear-ends slower cars). Decision held until the
		// car ahead clears, so it doesn't flicker frame to frame.
		var carAhead = aheadCar.IsValid() && aheadGap < FollowDistance;
		var gap = aheadGap;
		if ( carAhead && !carAheadPrev )
			avoidThisEncounter = Game.Random.Float( 0f, 1f ) < trafficAvoidSkill;
		carAheadPrev = carAhead;
		if ( carAhead && avoidThisEncounter && !overtakeCommitted )
		{
			// Scale the PLANNED speed, not the current one. Scaling Car.Speed made this a one-way
			// ratchet: the factor is always <= 1, so while anything sat within FollowDistance ahead the
			// target could never exceed the speed already being carried - the car could slow down but
			// never pick back up. In a pack every car has someone ahead, so the whole field wound itself
			// down and crawled. Scaling the planned speed still backs off when closing, but recovers as
			// soon as the gap opens.
			// MATCH THE CAR AHEAD - do not brake to a fraction of our own plan.
			//
			// The old form scaled the planned speed by gap/FollowDistance, so a car 200 units behind a
			// flat-out leader still aimed at 40% of racing pace. Every car then slowed the one behind it
			// and the field concertina'd into a queue that crawled - measured 93 s laps against a 52-55 s
			// target, with the whole field nose to tail. Pacing off the LEAD CAR's actual speed keeps a
			// follower at the leader's pace instead of dragging the whole train down.
			var closeness = MathX.Clamp( gap / MathF.Max( 1f, FollowDistance ), 0f, 1f );
			var allowance = MathX.Lerp( -60f, 400f, closeness );
			desiredSpeed = MathF.Min( desiredSpeed, aheadCar.Speed + allowance );
		}
		else if ( carAhead && overtakeCommitted )
		{
			// Committed to the move: keep the pace up so the pass actually completes. An aggressive
			// driver barely lifts at all, which is what being chopped feels like from the other car.
			// Enough is kept in hand that a committed pass can't become a blind ram from behind.
			var floorSpeed = aheadCar.Speed + MathX.Lerp( 40f, 260f, Aggression );
			desiredSpeed = MathF.Max( MathF.Min( desiredSpeed, floorSpeed ), aheadCar.Speed );
		}

		DebugGovernedLimit = desiredSpeed * Car.MetersPerUnit * 3.6f;

		// full-send throttle / hard brake. Wider accel band than traffic so it doesn't feather.
		var drive = MathX.Clamp( ( desiredSpeed - Car.Speed ) / 120f, -1f, 1f );

		// PATIENT EXIT: hold the power back while the bend is still under the wheels, easing to full
		// as it opens. Curvature at the car - not the steering angle - so a mid-corner correction does
		// not read as "still cornering" and choke the exit.
		if ( drive > 0f && ExitThrottleCeiling < 1f )
		{
			var underWheels = MathX.Clamp( LocalCornerFraction(), 0f, 1f );
			drive = MathF.Min( drive, MathX.Lerp( 1f, MathX.Clamp( ExitThrottleCeiling, 0.3f, 1f ), underWheels ) );
		}

		// FWD front is driven AND steered: only lift a little in a HARD corner so the front keeps the
		// grip to turn. Racing wants to stay on the power as much as the front will take.
		if ( drive > 0f && MathF.Abs( steer ) > 0.6f )
			drive = MathF.Min( drive, 0.55f );

		// Rattled by a hit: back off the power while the car settles, but keep steering so it stays on
		// the road. This is what replaced retiring the driver outright.
		if ( impactStun > 0f )
			drive = MathF.Min( drive, 0.25f );

		// RUBBER BAND, the loud half: a genuine nitro press when catching up. Same flag the player's
		// input path sets, so the force, the charge drain and every consumer of IsNitroActive - the
		// exhaust flames (NitroFX), the hiss (CarSound) and the full CarAirflow burst response
		// (FullOnNitro rate, burst tint/opacity crossfade) - fire identically to a player press.
		// See UpdateRubberNitro for the human-shaped gating.
		var nitro = UpdateRubberNitro( drive );

		Car.SetAiInput( drive, steer, nitroHeld: nitro );

		if ( DebugLog )
		{
			debugLogTimer -= Time.Delta;
			if ( debugLogTimer <= 0f )
			{
				debugLogTimer = 0.33f;
				// gov = the speed the governor is actually asking for, plan = what the corner planner alone
				// would allow. When gov << plan the car is being held back by traffic, not by the road.
				Log.Info( $"[ai {GameObject.Name}] v={Car.SpeedKmh:F0} gov={DebugGovernedLimit:F0} " +
					$"plan={TargetSpeed() * Car.MetersPerUnit * 3.6f:F0} ahead={( aheadCar.IsValid() ? $"{aheadGap:F0}" : "-" )} " +
					$"ovt={overtakeCommitted} lat={racecraftOffset:F0} " +
					$"offRoute={offRouteDist:F0} apex={apexFrac:F2} cross={crossTrack:F0} steer={steer:F2} drive={drive:F2} " +
					$"minR={( DebugMinRadius >= float.MaxValue ? -1f : DebugMinRadius ):F0} aLat={DebugALat:F0} pts={DebugRoutePoints} idx={idx}" );
			}
		}
	}

	/// <summary>
	/// Builds a path from wherever the car ended up back to a racing-line point AHEAD of its current
	/// route index. Tries the NavMesh first, then the road network. Leaves <see cref="navPath"/> null
	/// when neither can produce one - then the old direct-chase behavior applies unchanged. Re-path
	/// attempts are rate-limited by <see cref="navRepathCooldown"/> so a car stuck somewhere unroutable
	/// doesn't spam the query.
	/// </summary>
	void TryStartRecovery()
	{
		navRepathCooldown = 2f;

		if ( path is null )
			return;

		var target = path[Math.Min( idx + 6, path.Count - 1 )];

		if ( TryNavMeshRecovery( target ) )
		{
			navIdx = 0;
			if ( DebugLog )
				Log.Info( $"[ai {GameObject.Name}] recovery via navmesh, {navPath.Count} pts" );
		}
		else if ( TryRoadRecovery( target ) )
		{
			navIdx = 0;
			if ( DebugLog )
				Log.Info( $"[ai {GameObject.Name}] recovery via roadnet, {navPath.Count} pts, " +
					$"{WorldPosition.Distance( target ):F0}u to line" );
		}
	}

	/// <summary>
	/// Is the straight line between these two points free of anything solid?
	///
	/// Probes at roughly windscreen height so kerbs, verges and ordinary undulation pass underneath
	/// while walls, buildings, barriers and poles are caught. The trade is deliberate and one-sided: a
	/// steep rise across the chord reads as blocked and the cut is refused. Refusing a cut costs a
	/// racing line; taking one into a wall costs the race.
	/// </summary>
	bool ShortcutClear( Vector3 from, Vector3 to )
	{
		var lift = Vector3.Up * 70f;
		return !Scene.Trace.Ray( from + lift, to + lift )
			.Radius( ShortcutClearance )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "traffic", "car" )
			.Run().Hit;
	}

	/// <summary>Considers a chord from the car to a route point ahead, and takes it if it genuinely
	/// saves distance and nothing solid stands in the way.</summary>
	void TryStartShortcut( Vector3 from )
	{
		if ( path is null || ShortcutLookahead < 2 )
			return;

		var furthest = Math.Min( idx + ShortcutLookahead, path.Count - 1 );
		if ( furthest <= idx + 2 )
			return;

		// HOW MUCH TIME WOULD IT ACTUALLY SAVE? Walk every candidate end and keep the one that saves the
		// most SECONDS, not the most distance. The two disagree often enough to matter: leaving the road
		// costs speed, so a chord has to be shorter by more than it is slower before it is worth taking.
		// The reference is what the car is actually DOING, not what the planner would allow. TargetSpeed
		// is the corner planner's ceiling and reads far above the truth - measured at 258 km/h on a road
		// the governor was holding to 140 - and using it makes the road look faster than it is, so every
		// cut loses a comparison it should have won. Current speed is the honest number, floored so a
		// car crawling out of a corner does not think every chord is a bargain.
		var roadSpeed = MathF.Max( 200f, Car.Speed );

		var along = 0f;
		var best = -1;
		var bestSaved = ShortcutMinTimeSaved;
		var bestChord = 0f;
		var bestAlong = 0f;
		var blockedBy = 0f;   // worst shortfall between a candidate chord and the room the scan found

		for ( var i = idx; i < furthest; i++ )
		{
			along += path[i].Distance( path[i + 1] );
			if ( i + 1 < idx + 3 || along < 1f )
				continue; // too near to be a cut - the racing line already covers this much

			var end = path[i + 1];
			var candidateChord = from.Distance( end );

			// Cheap filter before the geometry question: a chord no shorter than the road cannot win,
			// whatever the surface.
			if ( candidateChord > along * ShortcutGain )
				continue;

			// Does the scan say this way is even open? The rays were cast up to ShortcutProbeRange, so a
			// candidate further than that is unknown ground and declines itself.
			var room = FreeRoomToward( end - from );
			if ( room < candidateChord )
			{
				blockedBy = MathF.Max( blockedBy, candidateChord - room );
				continue;
			}

			// Only now, once distance and clearance both pass, pay for the surface samples.
			var surface = ShortcutSurfaceFactor( from, end );
			if ( surface <= 0f )
				continue; // nothing to drive on

			var cutSpeed = MathF.Max( 1f, roadSpeed * surface * ShortcutSpeedFraction );
			var saved = along / roadSpeed - candidateChord / cutSpeed;
			if ( saved <= bestSaved )
				continue;

			bestSaved = saved;
			best = i + 1;
			bestChord = candidateChord;
			bestAlong = along;
		}

		if ( best < 0 )
		{
			if ( DebugLog )
				Log.Info( $"[ai {GameObject.Name}] cut declined: nothing over {furthest - idx} pts saves " +
					$"{ShortcutMinTimeSaved:F2}s (road {along:F0}u at {roadSpeed * Car.MetersPerUnit * 3.6f:F0}km/h" +
					$"{( blockedBy > 0f ? $", scan short by up to {blockedBy:F0}u" : "" )})" );
			return;
		}

		var last = best;
		if ( !ShortcutClear( from, path[last] ) )
		{
			if ( DebugLog )
				Log.Info( $"[ai {GameObject.Name}] cut blocked: {bestChord:F0}u chord obstructed" );
			return;
		}

		if ( DebugLog )
			Log.Info( $"[ai {GameObject.Name}] cut taken: {bestChord:F0}u chord over {last - idx} pts " +
				$"replaces {bestAlong:F0}u of road, saves {bestSaved:F2}s" );

		cutStart = from;
		cutTarget = path[last];
		cutting = true;
		cutRecheck = 0.25f;
	}

	void EndShortcut()
	{
		cutting = false;
		cutCooldownLeft = ShortcutCooldown;
	}

	/// <summary>
	/// Lateral offset of the shortcut chord from the route, at the car's current position along it.
	///
	/// Expressing the cut this way rather than as "aim at the far end" is what lets it ride the
	/// existing controller untouched: the racing line is already an offset from the route, Stanley
	/// already tracks it, and the corner planner still reads the route's curvature so the car arrives
	/// at a sane speed. The only difference from an ordinary apex cut is where the number comes from -
	/// chord geometry instead of a constant - and that it is not clamped, because the whole point is
	/// that a shortcut may go as far off the road as the ground it crosses allows.
	/// </summary>
	float ShortcutOffset( Vector3 nearest, Vector3 lineRight )
	{
		var span = ( cutTarget - cutStart ).WithZ( 0 );
		var lenSq = MathF.Max( 1f, span.LengthSquared );
		var t = MathX.Clamp( Vector3.Dot( ( nearest - cutStart ).WithZ( 0 ), span ) / lenSq, 0f, 1f );
		return Vector3.Dot( ( cutStart + span * t ) - nearest, lineRight );
	}

	/// <summary>NavMesh route back to the line. The better option where a navmesh exists, because it
	/// routes around obstacles; absent in Bayview, where the scene ships with NavMesh disabled.</summary>
	bool TryNavMeshRecovery( Vector3 target )
	{
		if ( Scene.NavMesh is null || !Scene.NavMesh.IsEnabled )
			return false;

		var result = Scene.NavMesh.CalculatePath( new Sandbox.Navigation.CalculatePathRequest
		{
			Start = WorldPosition,
			Target = target,
		} );
		if ( !result.IsValid || result.Points is null || result.Points.Count < 2 )
			return false;

		navPath = new List<Vector3>( result.Points.Count );
		foreach ( var p in result.Points )
			navPath.Add( p.Position );
		return true;
	}

	/// <summary>
	/// Route back to the line via an optional host road-network provider (<see cref="RoadRecoveryProvider"/>)
	/// for scenes without a NavMesh. Returns false when no provider is wired or no recovery path exists.
	/// </summary>
	bool TryRoadRecovery( Vector3 target )
	{
		var points = RoadRecoveryProvider?.Invoke( WorldPosition, target );
		if ( points is null || points.Count < 2 )
			return false;

		navPath = points;
		return true;
	}

	/// <summary>
	/// Drives along <see cref="navPath"/> with simple aim-point steering at <see cref="NavRecoverySpeedKmh"/> -
	/// stable at recovery speeds, no Stanley plumbing needed. Returns false once the path is exhausted.
	/// Steer sign matches the main controller: "+ = right" internally, negated into <see cref="Car.SetAiInput"/>.
	/// </summary>
	bool FollowRecoveryPath()
	{
		if ( navPath is null || navIdx >= navPath.Count )
			return false;

		// advance past points we've reached (2D - navmesh height and chassis height differ)
		while ( navIdx < navPath.Count && ( navPath[navIdx] - WorldPosition ).WithZ( 0 ).Length < 180f )
			navIdx++;

		if ( navIdx >= navPath.Count )
			return false;

		var fwd = WorldRotation.Forward.WithZ( 0 ).Normal;
		var right = WorldRotation.Right.WithZ( 0 ).Normal;
		var to = ( navPath[navIdx] - WorldPosition ).WithZ( 0 ).Normal;

		var steerRad = MathF.Atan2( Vector3.Dot( to, right ), MathF.Max( 0.1f, Vector3.Dot( to, fwd ) ) );
		var maxSteer = Car.MaxSteerAngle > 1f ? Car.MaxSteerAngle : 32f;
		var steer = -MathX.Clamp( steerRad * ( 180f / MathF.PI ) / maxSteer, -1f, 1f );

		var desiredSpeed = NavRecoverySpeedKmh / 3.6f / Car.MetersPerUnit;
		var drive = MathX.Clamp( ( desiredSpeed - Car.Speed ) / 120f, -1f, 1f );

		// sharp correction needed - ease off so the front keeps grip to actually turn
		if ( MathF.Abs( steer ) > 0.7f )
			drive = MathF.Min( drive, 0.4f );

		DebugAim = navPath[navIdx];
		// Rattled by a hit: back off the power while the car settles, but keep steering so it stays on
		// the road. This is what replaced retiring the driver outright.
		if ( impactStun > 0f )
			drive = MathF.Min( drive, 0.25f );

		Car.SetAiInput( drive, steer );
		return true;
	}

	/// <summary>Signed strength of the corner coming up, for the apex cut. Returns (sign, fraction):
	/// sign +1 = right-hander, -1 = left; fraction 0..1 scales with how sharp it is.</summary>
	/// <summary>
	/// How much of a corner is happening UNDER THE CAR right now, 0..1, from the route's curvature at the
	/// current index. Used to hold the apex cut back until the bend actually arrives: on the approach the
	/// radius is huge and this collapses toward 0, through the bend it saturates at 1.
	/// </summary>
	float LocalCornerFraction()
	{
		if ( path is null || path.Count < 3 )
			return 1f;

		var a = path[Math.Max( 0, idx - 1 )];
		var b = path[idx];
		var c = path[Math.Min( idx + 1, path.Count - 1 )];

		var r = Circumradius( a, b, c );
		if ( r >= float.MaxValue )
			return 0f;   // dead straight - no reason to be off the centre line

		return MathX.Clamp( ApexLocalRadius / MathF.Max( 1f, r ), 0f, 1f );
	}

	(float sign, float frac) PreviewCorner()
	{
		if ( path is null )
			return (0f, 0f);

		var totalSigned = 0f;
		var last = Math.Min( idx + 6, path.Count - 1 );

		// SAME TRAP AS TargetSpeed HAD: this used to seed prev = WorldPosition, so the first turn angle
		// was measured from the CAR to the route. Any cross-track error then read as "corner", the sum
		// blew past ApexReferenceAngle, and apexFrac pinned at 1.00 everywhere - full inside cut on every
		// metre of the lap. That drove the car further inside, which grew the error, which grew the angle:
		// a loop that ended with the bots diving into the inside wall. The corner belongs to the road.
		var prev = path[idx];
		for ( var i = idx + 1; i < last; i++ )
		{
			var d1 = ( path[i] - prev ).WithZ( 0 );
			var d2 = ( path[i + 1] - path[i] ).WithZ( 0 );
			if ( d1.Length < 1f || d2.Length < 1f ) { prev = path[i]; continue; }
			// signed turn: cross.z > 0 is a LEFT turn (CCW), < 0 is RIGHT
			var cross = d1.x * d2.y - d1.y * d2.x;
			var dot = d1.x * d2.x + d1.y * d2.y;
			totalSigned += MathF.Atan2( cross, dot ) * ( 180f / MathF.PI );
			prev = path[i];
		}

		var frac = MathX.Clamp( MathF.Abs( totalSigned ) / ApexReferenceAngle, 0f, 1f );
		var sign = totalSigned > 0f ? -1f : 1f; // LEFT turn (totalSigned>0) -> inside is LEFT -> -right
		return (sign, frac);
	}

	/// <summary>
	/// The braking deceleration THIS driver plans around, which is what decides where it hits the brakes:
	/// crediting yourself with more stopping power than you have means braking later.
	///
	/// Direction comes from <see cref="Aggression"/>, magnitude from racing-line skill (see
	/// <see cref="BrakePointSpread"/>). A skilled driver stays near the ideal whatever its temperament -
	/// the spread only opens up for the scrappy ones - so the field ends up with late-braking chargers,
	/// early-braking tidy drivers, and accurate quick ones, instead of everyone hitting the same mark.
	/// </summary>
	float BrakeDecelForThisDriver()
	{
		if ( BrakePointSpread <= 0.001f )
			return PlannedBrakeDecel;

		var bias = ( MathX.Clamp( Aggression, 0f, 1f ) - 0.5f ) * 2f;   // -1 timid .. +1 aggressive

		// SKILL OUTRANKS TEMPERAMENT, and increasingly so toward the top of the range. Skill is remapped
		// over 0.5..1 (the band the field is actually rolled in) and raised to SkillDominance, so the last
		// few points of ability pull the braking point in hard: a genuinely strong driver lands on the
		// real limit whether it is a charger or a tidy one, while a scrappy driver's temperament is what
		// you mostly see. A floor keeps a trace of character even at maximum skill.
		var accuracy = MathX.Clamp( racingLineSkill, 0f, 1f );
		var t = MathX.Clamp( ( accuracy - 0.5f ) / 0.5f, 0f, 1f );
		var aggressionWeight = 1f - MathF.Pow( t, SkillDominance );
		var spread = BrakePointSpread * MathX.Lerp( MinAggressionInfluence, 1f, aggressionWeight );

		return PlannedBrakeDecel * ( 1f + bias * spread );
	}

	/// <summary>Fastest speed (units/s) the car may run RIGHT NOW: the tightest upcoming bend's grip-
	/// limited corner speed, backed off along the braking curve, capped by the straight-line top speed.</summary>
	float TargetSpeed()
	{
		var top = SpeedCeiling;
		if ( path is null )
			return top;

		// cornerMistake > 1 means the driver believes there is more grip than there is - the corner gets
		// taken too fast and the car runs wide. 1 is a clean read of the corner.
		// reference gravity, and a bot planning against the world's would brake for corners it can take.
		// NOTE: Multiplied by 2.2f to account for the "Arcade Steering Grip Bonus" added in Car.Physics.cs, 
		// otherwise bots brake as if they are driving the old realistic model and fall far behind.
		var aLat = RaceGripFraction * cornerMistake * Car.TireFriction * Car.GripGravity * 2.2f;
		DebugALat = aLat;
		DebugMinRadius = float.MaxValue;
		DebugRoutePoints = path.Count;
		var limit = top;
		var last = Math.Min( idx + SpeedLookahead, path.Count - 1 );

		// CURVATURE IS A PROPERTY OF THE ROAD, NOT OF WHERE THE CAR HAPPENS TO BE.
		//
		// This used to seed the walk with prev = WorldPosition, so the first circumradius was measured
		// through the CAR. Any cross-track error bent that first triangle, and because its distance is ~0
		// there is no braking distance to soften it - the whole limit collapsed to that bogus radius.
		// Measured: with the car drifting 25 -> 74 units off line, the planned speed alternated
		// 63/87/64/92/69/95 on consecutive samples, so the bots spent every lap flipping between full
		// throttle and full brake. Starting from the route point makes the reading depend on the road
		// alone; the car's own position now only sets how far away the corner is.
		var prev = path[idx];
		var dist = WorldPosition.Distance( prev );

		for ( var i = idx + 1; i < last; i++ )
		{
			var cur = path[i];
			var next = path[i + 1];
			dist += prev.Distance( cur );

			var r = Circumradius( prev, cur, next );
			if ( r < DebugMinRadius ) DebugMinRadius = r;
			if ( r < float.MaxValue )
			{
				var vCorner = MathF.Sqrt( MathF.Max( 0f, aLat * r ) );
				// how fast may I be HERE and still brake down to vCorner by the time I reach it
				var vHere = MathF.Sqrt( vCorner * vCorner + 2f * BrakeDecelForThisDriver() * MathF.Max( 0f, dist ) );
				limit = MathF.Min( limit, vHere );
			}

			prev = cur;
		}

		return limit;
	}

	/// <summary>Nearest point on the route to <paramref name="from"/> over a forward window, plus a
	/// smoothed heading tangent; advances <see cref="idx"/> monotonically. Same proven logic as the
	/// traffic follower (see <see cref="TrafficPathDriver"/>).</summary>
	void ClosestOnPath( Vector3 from, out Vector3 point, out Vector3 tangent )
	{
		var bestDist = float.MaxValue;
		var bestIdx = idx;
		var bestPoint = path[idx];
		var bestTangent = ( path[Math.Min( idx + 1, path.Count - 1 )] - path[idx] ).WithZ( 0 ).Normal;

		var last = Math.Min( idx + 12, path.Count - 1 );
		for ( var i = idx; i < last; i++ )
		{
			var a = path[i];
			var ab = ( path[i + 1] - a ).WithZ( 0 );
			var abLenSq = MathF.Max( 1f, ab.LengthSquared );
			var t = MathX.Clamp( Vector3.Dot( ( from - a ).WithZ( 0 ), ab ) / abLenSq, 0f, 1f );
			var proj = a + ab * t;
			var d = ( from - proj ).WithZ( 0 ).Length;
			if ( d < bestDist )
			{
				bestDist = d;
				bestIdx = i;
				bestPoint = proj;
				bestTangent = ab.Normal;
			}
		}

		idx = Math.Max( idx, bestIdx );
		point = bestPoint;
		tangent = TangentAhead( bestIdx, bestPoint );
		if ( tangent.LengthSquared < 0.0001f )
			tangent = bestTangent.LengthSquared < 0.0001f ? WorldRotation.Forward.WithZ( 0 ).Normal : bestTangent;
	}

	Vector3 TangentAhead( int segIdx, Vector3 foot )
	{
		var remaining = MathF.Max( HeadingLookahead, Car.Speed * HeadingSeconds );
		var prev = foot;
		for ( var i = segIdx + 1; i < path.Count; i++ )
		{
			var seg = ( path[i] - prev ).WithZ( 0 );
			var len = seg.Length;
			if ( len < 1f ) { prev = path[i]; continue; }
			if ( remaining <= len )
				return ( ( prev + seg * ( remaining / len ) ) - foot ).WithZ( 0 ).Normal;
			remaining -= len;
			prev = path[i];
		}
		var end = ( path[^1] - foot ).WithZ( 0 );
		return end.Normal;
	}

	/// <summary>
	/// Racecraft: the lateral offset (road-right positive) this driver wants on top of the racing line in
	/// order to (a) not be sitting in someone's door and (b) go round a car it is catching.
	///
	/// Two separate urges, summed and then eased:
	///   AVOID  - anything alongside pushes the line away from it. How much room the driver insists on
	///            shrinks with <see cref="Aggression"/>, so a hard charger will happily run door to door
	///            where a meek one leaves a car's width.
	///   PASS   - a car ahead that is genuinely slower is a passing chance. Committing is a per-encounter
	///            roll weighted by aggression, and the side is chosen by which one actually has room, so
	///            they don't all pile onto the same line or dive into a wall.
	/// </summary>
	float UpdateRacecraft( Vector3 frontPos, Vector3 right, float desiredSpeed, float apexFrac )
	{
		var target = 0f;

		// --- AVOID: lean away from whatever is alongside ---
		var roomLeft = SideRoom( frontPos, -right );
		var roomRight = SideRoom( frontPos, right );

		// 1 = leaves the full clearance, ~0.25 = barely moves over.
		var yield = MathX.Lerp( 1f, 0.25f, Aggression );
		if ( roomLeft < SideClearance )
			target += ( SideClearance - roomLeft ) * yield;
		if ( roomRight < SideClearance )
			target -= ( SideClearance - roomRight ) * yield;

		// --- PASS: commit to going round a slower car ahead ---
		if ( overtakeCommitted )
			overtakeCommitTimer -= Time.Delta;

		if ( aheadCar.IsValid() && aheadGap < OvertakeScanDistance )
		{
			if ( !overtakeCommitted && overtakeCommitTimer <= 0f )
			{
				var quicker = desiredSpeed > aheadCar.Speed + OvertakeSpeedMargin;
				if ( quicker )
				{
					// Rolled ONCE per encounter, not per frame, or the car would twitch in and out of a
					// pass. A timid driver still passes sometimes; a maximal one nearly always tries.
					overtakeCommitted = Game.Random.Float( 0f, 1f ) < MathX.Lerp( 0.20f, 0.95f, Aggression );
					overtakeSide = roomLeft > roomRight ? -1f : 1f;
					overtakeCommitTimer = OvertakeCommitSeconds;
				}
			}

			if ( overtakeCommitted )
				target += overtakeSide * OvertakeOffset;
		}
		else
		{
			// Clear air - drop the commitment so the next encounter is rolled fresh.
			overtakeCommitted = false;
		}

		if ( overtakeCommitTimer <= 0f )
			overtakeCommitted = false;

		// Ease the urge off as the corner tightens - a lateral offset mid-bend fights the apex the line
		// planner just chose. The FLOOR matters though: apexFrac reads a pinned 1.00 almost everywhere on
		// this circuit (the preview sums past ApexReferenceAngle nearly all the time), so a low floor
		// silently scaled every pass down to a token few units and the field could never unstack itself.
		// Keeping it at 0.6 leaves a usable pass everywhere while still favouring the straights.
		target *= MathX.Clamp( 1f - apexFrac, 0.6f, 1f );

		// Bounded so racecraft can never stack with the apex cut into the scenery.
		target = MathX.Clamp( target, -MaxRacecraftOffset, MaxRacecraftOffset );

		racecraftOffset = MathX.Lerp( racecraftOffset, target, MathF.Min( 1f, Time.Delta * RacecraftResponse ) );
		return racecraftOffset;
	}

	/// <summary>
	/// Free distance (units) to the side before ANOTHER CAR blocks it, capped at
	/// <see cref="SideProbeDistance"/>.
	///
	/// Deliberately blind to walls and kerbs. Letting the probe see static geometry made the driver shy
	/// away from the barriers on a narrow circuit, which fights the apex cut and pins the whole field to
	/// the middle of the road - the racing line already decides how close to the edge to run, and
	/// <see cref="CarWallSmoothing"/> deals with actually touching one. This urge is only about not
	/// sitting in another car's door.
	/// </summary>
	float SideRoom( Vector3 from, Vector3 dir )
	{
		var tr = Scene.Trace.Ray( from, from + dir * SideProbeDistance )
			.Radius( ProbeRadius )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( !tr.Hit || tr.GameObject?.GetComponent<Car>( true ) is null )
			return SideProbeDistance;

		return tr.Distance;
	}

	/// <summary>Forward sphere-cast that also hands back the car it found, so its speed can be compared.</summary>
	bool TryGetCarAhead( out Car other, out float gap )
	{
		other = null;
		gap = float.MaxValue;

		var trace = Scene.Trace.Ray( WorldPosition, WorldPosition + WorldRotation.Forward * OvertakeScanDistance )
			.Radius( ProbeRadius )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( !trace.Hit )
			return false;

		other = trace.GameObject?.GetComponent<Car>( true );
		if ( !other.IsValid() )
			return false;

		gap = trace.Distance;
		return true;
	}

	/// <summary>Forward sphere-cast for another car within <see cref="FollowDistance"/>.</summary>
	bool TryGetGapAhead( out float gap )
	{
		gap = float.MaxValue;

		var trace = Scene.Trace.Ray( WorldPosition, WorldPosition + WorldRotation.Forward * FollowDistance )
			.Radius( ProbeRadius )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( !trace.Hit || trace.GameObject?.GetComponent<Car>( true ) is null )
			return false;

		gap = trace.Distance;
		return true;
	}

	static float Circumradius( Vector3 a, Vector3 b, Vector3 c )
	{
		var ab = ( b - a ).WithZ( 0 );
		var bc = ( c - b ).WithZ( 0 );
		var ac = ( c - a ).WithZ( 0 );
		var la = ab.Length;
		var lb = bc.Length;
		var lc = ac.Length;
		if ( la < 1f || lb < 1f || lc < 1f )
			return float.MaxValue;

		var cross = MathF.Abs( ab.x * bc.y - ab.y * bc.x );
		if ( cross < 0.01f )
			return float.MaxValue;

		return la * lb * lc / ( 2f * cross );
	}
}
