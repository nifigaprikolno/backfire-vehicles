using System;
using System.Linq;
using Sandbox;

/// <summary>
/// NFS-style chase camera. The POSITION sits behind the car's own facing while gripping (so it
/// doesn't swing out to the side mid-turn), blending behind the actual travel direction while
/// drifting - handbrake OR powersliding, see <see cref="Car.IsDrifting"/> - so the slide stays
/// framed. The ROTATION looks along that same direction - following the car's back - with a short
/// <see cref="FollowDelay"/> ease and a small <see cref="SteerFollowStrength"/> lean into the
/// corner. Pitch is <see cref="FixedLookDownAngle"/> PLUS a damped blend
/// (<see cref="SlopeFollowStrength"/>) of the car's own pitch, so the view tilts up a climb and down
/// a crest instead of staying level while the road doesn't. A downward ground trace
/// (<see cref="GroundClearance"/>) keeps the camera from clipping into the terrain on steep slopes.
/// Put this on its own GameObject alongside a CameraComponent.
/// </summary>
[Title( "Car Camera" )]
[Category( "Physics" )]
[Icon( "videocam" )]
public class CarCamera : Component
{
	[RequireComponent] public CameraComponent Camera { get; set; }

	[Property] public GameObject Target { get; set; }

	[Property, Group( "Framing" )] public float Distance { get; set; } = 560f;

	/// <summary>
	/// Lets the mouse swing the view around the car without steering it - checking a mirror, eyeing a
	/// rival alongside, or looking back down the straight.
	///
	/// This ORBITS the camera about the car rather than turning it on the spot: the car stays in frame and
	/// the world swings past it, which is what makes the look read as glancing around from the driver's
	/// seat instead of the camera being knocked off its mount.
	/// </summary>
	[Property, Group( "Free Look" )] public bool FreeLookEnabled { get; set; } = true;

	/// <summary>Degrees of view swing per unit of mouse movement.</summary>
	[Property, Group( "Free Look" ), Range( 0.1f, 5f )] public float FreeLookSensitivity { get; set; } = 1f;

	/// <summary>How far the view can swing to either side. 160 rather than 180 so looking back still shows the car at an angle instead of edge-on down its own axis.</summary>
	[Property, Group( "Free Look" ), Range( 15f, 180f )] public float FreeLookMaxYaw { get; set; } = 160f;

	/// <summary>How far the view can swing up and down. Kept much tighter than yaw - the useful glances in a car are sideways, and steep angles put the camera through the road or the sky.</summary>
	[Property, Group( "Free Look" ), Range( 5f, 70f )] public float FreeLookMaxPitch { get; set; } = 28f;

	/// <summary>Seconds the view holds where it was left before it starts sliding back to centre. Without a hold, the smallest nudge of the mouse drifts the framing mid-corner.</summary>
	[Property, Group( "Free Look" ), Range( 0f, 3f )] public float FreeLookReturnDelay { get; set; } = 0.7f;

	/// <summary>How briskly the view returns to centre once the delay is up, 1/sec.</summary>
	[Property, Group( "Free Look" ), Range( 0.5f, 12f )] public float FreeLookReturnSpeed { get; set; } = 3.5f;

	/// <summary>
	/// Input action that must be HELD for the mouse to move the view. Defaults to LookAround, which the
	/// project binds to the right mouse button and to nothing on a pad.
	///
	/// A dedicated action rather than the stock Attack2: that one is already bound to the gamepad's LEFT
	/// TRIGGER, which on a wheel or pad is the brake - so braking would have swung the camera off the road.
	///
	/// Clearing this makes the mouse look all the time, which suits a keyboard-only setup where nothing
	/// else wants the mouse while driving.
	/// </summary>
	[Property, Group( "Free Look" )] public string FreeLookHoldAction { get; set; } = "LookAround";

	/// <summary>Height above the car. Combined with the shallow <see cref="FixedLookDownAngle"/>, the camera aims noticeably above the car's actual position rather than dead at it - the taller this is, the further that gap pushes the car toward the lower half of the frame.</summary>
	[Property, Group( "Framing" )] public float Height { get; set; } = 110f;

	/// <summary>Constant downward tilt (degrees) baked into the camera's look rotation ON TOP OF the slope pitch below - this is the base "looking slightly down at the car" angle, not a substitute for following the hill.</summary>
	[Property, Group( "Framing" )] public float FixedLookDownAngle { get; set; } = 2f;

	/// <summary>Minimum clearance (units) kept above whatever the camera's downward ground trace hits - the hard fix for clipping through steep slopes, since the fixed Height offset alone assumes flat ground behind the car.</summary>
	[Property, Group( "Framing" )] public float GroundClearance { get; set; } = 37f;

	/// <summary>
	/// How much the camera BOOM tilts with the road, 0..1. Separate from
	/// <see cref="SlopeFollowStrength"/>, which only aims the view.
	///
	/// The seat used to be placed with a world-space offset - straight back along the heading and
	/// straight UP by <see cref="Height"/> - so on a hill it kept its distance from the world's
	/// horizontal, not from the road. Climbing, that leaves the camera hanging high above a car
	/// that has driven up out from under it; the view followed the slope while the seat did not,
	/// which is exactly the "it rises too high and does not follow the car's angle" complaint.
	///
	/// At 1 the boom is rigid to the road plane: on a 10-degree climb a 265/74 boom drops to 27
	/// above the car, on the same descent it rises to 119, and in both cases the car sits where it
	/// does on the flat. Lower values keep some of the old world-up behaviour, which is steadier
	/// over choppy ground.
	/// </summary>
	[Property, Group( "Framing" ), Range( 0f, 1f )] public float SlopeBoomFollow { get; set; } = 1f;

	/// <summary>
	/// 0..1 blend of the car's own pitch (nose up a hill / down a decline) into the camera's look
	/// angle, on top of <see cref="FixedLookDownAngle"/> - this is what makes the view actually tilt
	/// with the car on a slope instead of staying level while the road climbs or drops away. 1 tracks
	/// the chassis pitch exactly; lower values follow the slope but damped, reading as less dizzying
	/// on rough terrain. Eased in over <see cref="SlopeFollowSmoothing"/>, and clamped by
	/// <see cref="MaxSlopeFollowAngle"/> so a crash/rollover can't snap the camera upside-down-ish.
	/// </summary>
	[Property, Group( "Framing" ), Range( 0f, 1f )] public float SlopeFollowStrength { get; set; } = 0.33f;

	/// <summary>Hard clamp (degrees) on how far up/down a slope the camera will pitch to follow - caps the effect of <see cref="SlopeFollowStrength"/> so a flipped car or a vertical wall-ride doesn't invert the view.</summary>
	[Property, Group( "Framing" )] public float MaxSlopeFollowAngle { get; set; } = 12f;

	/// <summary>How quickly the camera's slope-follow pitch eases toward the ROAD's pitch, in 1/sec - lower reads as a smoother, more damped climb/crest than snapping to every bump. At 5 (tau 0.2s) it passes road features longer than about 6 m at 110 km/h and rejects kerbs and potholes.</summary>
	[Property, Group( "Smoothing" )] public float SlopeFollowSmoothing { get; set; } = 5f;

	/// <summary>
	/// Fraction of the BODY's own lean - dive under braking, squat under power, roll into a corner - that
	/// the camera copies. Separate from the slope follow above, and deliberately so.
	///
	/// The two used to be one signal, and that was wrong: the slope term read the chassis attitude, which is
	/// road slope AND weight transfer added together, so following the hill harder also meant nodding harder
	/// on every stop. They are split now - the wheel contact normals give the road, and what is left over
	/// after subtracting it is the body's own lean. Slope gets the slow filter it wants, this gets a fast one.
	/// </summary>
	[Property, Group( "Body Lean" ), Range( 0f, 1f )] public float BodyFollowStrength { get; set; } = 0.5f;

	/// <summary>Hard cap (degrees) on the body lean the camera copies, on BOTH pitch and roll. This is the knob that keeps it a hint rather than a motion - the clamp does the work, not the strength.</summary>
	[Property, Group( "Body Lean" )] public float MaxBodyFollowAngle { get; set; } = 2f;

	/// <summary>How fast (1/sec) the body lean is followed. Deliberately quick - a dive under braking is a sharp event, and filtering it as slowly as the road slope would turn it into a vague drift. At 12 the time constant is 0.083s.</summary>
	[Property, Group( "Body Lean" )] public float BodyFollowResponse { get; set; } = 12f;

	/// <summary>How far the camera's LOOK direction trails behind the car's heading changing, as an exponential time constant in seconds - after this long it has caught up ~63%, after 3x it's essentially aligned. Lower tracks the heading more tightly at the cost of a stiffer feel. Doesn't affect position.</summary>
	[Property, Group( "Smoothing" )] public float FollowDelay { get; set; } = 0.02f;

	/// <summary>
	/// How fast (1/sec) the HEADING the camera sits behind and looks along follows the car's actual
	/// heading. This is the one that governs how calmly the view answers the car changing direction.
	///
	/// It exists because FollowDelay could not do the job alone: FollowDelay lags only where the camera
	/// LOOKS, while the seat position was pinned rigidly behind the car's instantaneous heading. Slacken
	/// the look and the seat still snapped around with every flick of the wheel, which reads as the world
	/// swinging under a camera that is itself calm - worse than either being stiff.
	///
	/// Damping the heading itself instead means seat and look answer together, and the position lerp is
	/// left alone - so this adds no distance lag, and none of the launch/catch-up tuning below is disturbed.
	/// The cost is real and worth knowing: through a hard corner the camera sits behind where the car was
	/// pointing a moment ago, so the car rides further to the side of frame the lower this is. At the
	/// narrowed 50 FOV there is half as much frame to spend on that.
	///
	/// Was 3.5 (a 0.29s time constant) on the first pass at this and read as the camera being plainly lazy -
	/// 7 halves that to 0.14s, still damped where the camera used to answer instantly, but no longer
	/// trailing far enough to notice as lag rather than as smoothness.
	/// </summary>
	[Property, Group( "Smoothing" )] public float HeadingSmoothing { get; set; } = 30f;

	/// <summary>
	/// Extra yaw (degrees) the LOOK direction leans into the current steering direction, on top of
	/// just facing where the car points - scaled by <see cref="Car.SteeringInput"/> (-1..1). Kept
	/// small: this only tilts where the camera looks, not where it sits (position is rigidly behind
	/// the car regardless), so a large value here read as the view "pulling to the side" mid-turn.
	///
	/// The direction is right by construction rather than by tuning: this yaw is built exactly the way
	/// the front wheels' is - Rotation.FromAxis( Up, angle ) applied to the base rotation, off the same
	/// SteerInput with a positive coefficient - so the camera leans wherever the wheels point, whichever
	/// way round the coordinate handedness works out.
	/// </summary>
	[Property, Group( "Smoothing" )] public float SteerFollowStrength { get; set; } = 3f;

	/// <summary>
	/// How fast (1/sec) the steer lean eases toward what the wheels are doing.
	///
	/// Separate from <see cref="FollowDelay"/> on purpose. Steering input is the twitchiest signal the car
	/// produces - on a keyboard it is literally a step from 0 to 1 - and FollowDelay is now short enough
	/// (0.06s) that the lean would arrive with the keypress, which reads as the view flicking sideways
	/// rather than leaning into a corner. At 3.5 the lean takes about a third of a second to build, so it
	/// trails the turn-in slightly and settles once the car is actually cornering: the camera looks like it
	/// is following the driver's eyes into the bend instead of following the wheel.
	/// </summary>
	[Property, Group( "Smoothing" )] public float SteerLeanSmoothing { get; set; } = 3.5f;

	/// <summary>How quickly the view blends between facing-follow and velocity-follow when a drift starts/ends, in blend-fraction per second. This caps the RATE; how far the return is allowed to get is <see cref="AlignedSlipAngle"/>.</summary>
	[Property, Group( "Smoothing" )] public float DriftBlendSpeed { get; set; } = 1.5f;

	/// <summary>Slip angle (degrees) at or below which the car counts as running straight, and the drift framing is fully released. Not zero - a car tracking a fast corner always carries a couple of degrees, and demanding zero would hold the drift framing through every bend.</summary>
	[Property, Group( "Drift Action" )] public float AlignedSlipAngle { get; set; } = 3f;

	/// <summary>Slip angle (degrees) at or above which the car still counts as fully sideways, so the drift framing is held in full even though the drift input has ended.</summary>
	[Property, Group( "Drift Action" )] public float SidewaysSlipAngle { get; set; } = 15f;

	/// <summary>
	/// How fast the seat closes on its desired offset, 1/sec.
	///
	/// Raised from 8 with the move to Distance 560. This rate sets a time constant, and the lag it produces
	/// through a corner is that constant times how fast the desired position is MOVING - which for a seat
	/// swinging around the car at radius D is D times the yaw rate. Going 230 -> 560 multiplied that
	/// tangential speed by 2.43, so the identical rate started trailing 2.43x further through a turn without
	/// anything about the smoothing itself having changed. Holding the old lag exactly would need 19.5,
	/// which is stiff enough to read as rigid; 12 takes back a third of it and leaves the rest as the
	/// softness that was asked for.
	/// </summary>
	[Property, Group( "Smoothing" )] public float PositionSmoothing { get; set; } = 19f;
	/// <summary>
	/// Final slerp of the whole camera rotation, 1/sec.
	///
	/// Worth knowing what this actually was: at 6 its time constant is 0.167s, which was FORTY-NINE PERCENT
	/// of the total delay on a direction change - more than HeadingSmoothing and FollowDelay combined - and
	/// it is the one stage that went untouched through every pass of tuning the other two. Direction lag
	/// here is a CASCADE of three first-order filters (heading -> ChaseRotation slerp -> this), and their
	/// time constants add. A cascade also does not lag like a single filter does: it answers in an S-curve,
	/// slow to start and slow to arrive, which is what reads as springy rather than merely delayed.
	///
	/// Raised to 20 so the cascade totals ~0.10s instead of ~0.34s. If the camera ever needs damping again,
	/// prefer adding it in ONE stage and leaving the others quick - three moderate lags in series feel
	/// worse than one larger one.
	/// </summary>
	[Property, Group( "Smoothing" )] public float RotationSmoothing { get; set; } = 20f;

	/// <summary>
	/// Extra position-smoothing rate blended on top of <see cref="PositionSmoothing"/> as speed
	/// approaches <see cref="PositionCatchUpSpeedReference"/>. The base smoothing rate lags a FIXED
	/// time constant behind the desired offset - at low speed that lag is a couple of units and
	/// invisible, but the same time constant at high speed covers real distance every frame, so the
	/// camera visibly fell further and further behind the car (looked "too far away") the faster it
	/// went. This tightens the smoothing as speed rises so the trailing gap stays roughly constant.
	/// </summary>
	[Property, Group( "Smoothing" )] public float PositionCatchUpBonus { get; set; } = 16f;

	/// <summary>Speed (units/sec) at which <see cref="PositionCatchUpBonus"/> is fully applied.</summary>
	[Property, Group( "Smoothing" )] public float PositionCatchUpSpeedReference { get; set; } = 2000f;

	/// <summary>
	/// Extra heading-smoothing rate blended in as the car's heading swings far from where the camera
	/// is looking - the ROTATIONAL twin of <see cref="PositionCatchUpBonus"/>. Zero effect below
	/// ~35 degrees of error, so the cinematic lag survives ordinary corners; at a snap 180 it takes
	/// over and swings the view after the car before it leaves the frame. 0 disables.
	/// </summary>
	[Property, Group( "Smoothing" )] public float RotationCatchUpBonus { get; set; } = 40f;

	/// <summary>
	/// Extra position-smoothing rate blended in on top of everything else right as the car pulls
	/// away from a stop, fully faded out by <see cref="LaunchCatchUpSpeedReference"/> - the opposite
	/// curve to <see cref="PositionCatchUpBonus"/> (that one ramps IN with speed; this one ramps
	/// OUT). Without it the seat tracks a launch at the same lazy low-speed rate it uses for gentle
	/// cruising, which reads as the camera lagging the car off the line. This makes the camera's own
	/// transition into motion settle a beat quicker than the car's own acceleration builds up, while
	/// still being an eased lerp rather than a snap.
	/// </summary>
	[Property, Group( "Smoothing" )] public float LaunchCatchUpBonus { get; set; } = 14f;

	/// <summary>Speed (units/sec) above which <see cref="LaunchCatchUpBonus"/> has fully faded out, handing off to the normal cruising/high-speed smoothing curve.</summary>
	[Property, Group( "Smoothing" )] public float LaunchCatchUpSpeedReference { get; set; } = 350f;

	/// <summary>Below this speed the velocity direction is too noisy to mean anything - facing is used regardless of drift state.</summary>
	[Property, Group( "Smoothing" )] public float MinSpeedForVelocityFacing { get; set; } = 50f;

	// --- Drift Action (ported from the FH6 "JC Drift Action Camera": its Slip_Lateral layers turn
	// the camera to look INTO the slide, its Gs_Lateral layers roll/lean the view with cornering) ---

	/// <summary>Fraction of the car's slip (drift) angle fed into extra camera yaw, so the view turns to
	/// look INTO a slide on top of the seat already hanging behind travel. FH6's Slip_Lateral layers push
	/// the look up to ~35°; this stays tamer by default. Negative flips the direction.</summary>
	[Property, Group( "Drift Action" )] public float DriftYawStrength { get; set; } = 0.25f;

	/// <summary>Hard cap (degrees) on the yaw-into-slide, so a huge angle or a spin can't whip the view all the way around.</summary>
	[Property, Group( "Drift Action" )] public float MaxDriftYaw { get; set; } = 10f;

	/// <summary>How fast (1/sec) the drift yaw eases toward target - high reads as a snappy "whip" into the slide (FH6 uses a stiff spring, K≈600-750 here), lower is lazier.</summary>
	[Property, Group( "Drift Action" )] public float DriftYawResponse { get; set; } = 6f;

	/// <summary>
	/// Yaw rate (rad/s) past which the car counts as SPINNING rather than drifting, and the camera stops
	/// following the nose at all.
	///
	/// A spin is the case the drift framing does not cover: slip angle leaves the drift window partway
	/// round, IsDrifting drops out mid-rotation, and the seat snaps back onto a nose that is still turning
	/// - so the view whips around with the car at exactly the moment the driver most needs to see where
	/// they are actually going. Above this the camera just faces the direction of travel and lets the car
	/// rotate in front of it.
	/// </summary>
	[Property, Group( "Drift Action" ), Range( 0.5f, 8f )] public float SpinYawRate { get; set; } = 2.5f;

	/// <summary>How fast the framing swings over once a spin is detected. Far quicker than DriftBlendSpeed - a spin arrives in a fraction of the time a drift builds over, and arriving late is the same as not arriving.</summary>
	[Property, Group( "Drift Action" ), Range( 1f, 20f )] public float SpinBlendSpeed { get; set; } = 7f;

	/// <summary>Peak camera roll/lean (degrees) at <see cref="DriftRollAccelReference"/> of lateral acceleration - the banking FH6 drives off its Gs_Lateral layers. Kept small; big values read as seasickness.</summary>
	[Property, Group( "Drift Action" )] public float MaxDriftRoll { get; set; } = 5f;

	/// <summary>Lateral acceleration (units/sec², from how fast the travel heading is turning) that produces a full <see cref="MaxDriftRoll"/> lean.</summary>
	[Property, Group( "Drift Action" )] public float DriftRollAccelReference { get; set; } = 3000f;

	/// <summary>How fast (1/sec) the roll lean eases in/out - softer than the yaw (FH6's roll springs, K≈18-32, are much slacker than its slip-yaw springs).</summary>
	[Property, Group( "Drift Action" )] public float DriftRollResponse { get; set; } = 4f;

	/// <summary>VERTICAL field of view, degrees (the project convention - CameraFov pins FovAxis to
	/// Vertical, the horizontal follows the display). 29.4 vertical = the old 50 horizontal at 16:9.</summary>
	[Property, Group( "Field of View" )] public float BaseFieldOfView { get; set; } = 29.4f;

	/// <summary>Extra VERTICAL FOV (degrees) added while accelerating/driving - see <see cref="FovAttackRate"/>/<see cref="FovReleaseRate"/> for how it's paced.</summary>
	[Property, Group( "Field of View" )] public float AccelFovKick { get; set; } = 5.2f;

	/// <summary>How fast (deg/sec, vertical) the FOV kick ramps UP once you start accelerating - fast, so it punches in right away rather than creeping up with speed.</summary>
	[Property, Group( "Field of View" )] public float FovAttackRate { get; set; } = 58f;

	/// <summary>How fast (deg/sec, vertical) the FOV kick ramps back DOWN once you're no longer driving - slow, so it's held through coasting/lifting off rather than tracking speed moment to moment.</summary>
	[Property, Group( "Field of View" )] public float FovReleaseRate { get; set; } = 6.4f;

	/// <summary>Above this speed (or with any throttle applied below it) the FOV kick is considered "driving" and holds/ramps toward full - only decays once actually stopped.</summary>
	[Property, Group( "Field of View" )] public float FovHoldMinSpeed { get; set; } = 40f;

	/// <summary>Positional shake in units at full intensity (reached around <see cref="ShakeSpeedReference"/>). 0 disables shake entirely. Kept small on purpose - <see cref="ShakeIntensityMultiplier"/> and <see cref="ShakeMicroDetail"/> are what make the shake read as STRONG, not raw distance moved.</summary>
	[Property, Group( "Shake" )] public float ShakeAmplitude { get; set; } = 0.9f;

	/// <summary>Rotational shake in degrees at full intensity - mostly roll, reads as engine/road vibration.</summary>
	[Property, Group( "Shake" )] public float ShakeAngularAmplitude { get; set; } = 0.16f;

	/// <summary>
	/// Extra flat multiplier on the combined shake intensity, applied AFTER speed/offroad/nitro are
	/// summed - turn this up for a shake that feels more violent overall without having to touch
	/// <see cref="ShakeAmplitude"/> (which controls how far it physically moves, not how strong it
	/// reads).
	/// </summary>
	[Property, Group( "Shake" )] public float ShakeIntensityMultiplier { get; set; } = 1.6f;

	/// <summary>Speed at which speed-based shake reaches full strength. Intensity ramps with the square of speed, so it's near-invisible at low speed. ~1900 u/s ≈ 174 km/h at true engine scale, just under the demo car's top speed.</summary>
	[Property, Group( "Shake" )] public float ShakeSpeedReference { get; set; } = 1900f;

	/// <summary>Below this speed (km/h) the SPEED-based shake term is fully gated off - no rattle at city speeds, only once you're genuinely going fast. Doesn't affect <see cref="OffroadShakeBonus"/>/<see cref="NitroShakeBonus"/>, which have their own reasons to fire at any speed.</summary>
	[Property, Group( "Shake" )] public float ShakeMinSpeedKmh { get; set; } = 160f;

	/// <summary>Width (km/h) of the smooth ease-in band just above <see cref="ShakeMinSpeedKmh"/> - avoids the shake popping in at full strength the instant the threshold is crossed.</summary>
	[Property, Group( "Shake" )] public float ShakeGateRangeKmh { get; set; } = 15f;

	/// <summary>Multiplies every shake sine's frequency - 1 is the tuned base rate, higher makes the shake visibly quicker/more jittery without touching how far it moves (<see cref="ShakeAmplitude"/>).</summary>
	[Property, Group( "Shake" )] public float ShakeFrequencyScale { get; set; } = 2.6f;

	/// <summary>
	/// 0..1 blend-in of an extra high-frequency, low-amplitude "buzz" layer on top of the normal
	/// shake waves - trades some of the smooth wide sway for a busier, more rapid vibration at a
	/// SMALLER per-wiggle scale, so the shake reads as more intense without moving the camera any
	/// further overall.
	/// </summary>
	[Property, Group( "Shake" ), Range( 0f, 1f )] public float ShakeMicroDetail { get; set; } = 0.6f;

	/// <summary>Extra intensity (scaled by speed) while driving on a low-grip surface (dirt/grass/etc - anything under 0.9x grip) - reads as unevenness. Kept tiny on purpose, just a hint of extra rattle rather than the dominant shake source.</summary>
	[Property, Group( "Shake" )] public float OffroadShakeBonus { get; set; } = 0.06f;

	/// <summary>Flat extra intensity while nitro is firing - kicks in even from low speed for that NFS lunge feel.</summary>
	[Property, Group( "Shake" )] public float NitroShakeBonus { get; set; } = 0.6f;

	/// <summary>Peak vertical shake (units) fired off the instant the car lands from being airborne - scaled by how hard it hit, see <see cref="LandingShakeFallSpeedReference"/>.</summary>
	[Property, Group( "Shake" )] public float LandingShakeAmplitude { get; set; } = 6f;

	/// <summary>How long the landing shake runs at full strength before it starts fading, in seconds - several quick little vertical bounces (see <see cref="LandingShakeFrequency"/>) rather than one smooth sway.</summary>
	[Property, Group( "Shake" )] public float LandingShakeHoldDuration { get; set; } = 0.3f;

	/// <summary>How long AFTER <see cref="LandingShakeHoldDuration"/> the shake takes to fade out completely, in seconds - kept short so it cuts off quickly rather than trailing on.</summary>
	[Property, Group( "Shake" )] public float LandingShakeFadeDuration { get; set; } = 0.12f;

	/// <summary>Oscillation speed (rad/sec) of the landing shake - how rapidly it bounces up and down. Higher reads as more, smaller individual bounces packed into the same hold time.</summary>
	[Property, Group( "Shake" )] public float LandingShakeFrequency { get; set; } = 110f;

	/// <summary>Downward fall speed (units/sec) that produces a FULL-strength landing shake - a gentle hop off a curb barely registers, a real jump landing maxes it out.</summary>
	[Property, Group( "Shake" )] public float LandingShakeFallSpeedReference { get; set; } = 700f;

	/// <summary>Last usable horizontal heading, reused when the car is pitched so vertically that its forward has no horizontal component to normalize.</summary>
	Vector3 lastFacingDirection = Vector3.Forward;

	/// <summary>
	/// Flattens a vector onto the ground plane and normalizes it, falling back when the result would be
	/// degenerate. Normalizing a zero vector yields NaN, and a NaN entering the camera's smoothing Lerps
	/// never leaves them - the transform stays NaN and the camera stops drawing the scene entirely.
	/// </summary>
	static Vector3 SafeHorizontal( Vector3 v, Vector3 fallback )
	{
		var flat = new Vector3( v.x, v.y, 0f );

		if ( flat.LengthSquared < 0.0001f )
			return fallback.IsNaN ? Vector3.Forward : fallback;

		return flat.Normal;
	}

	Rotation ChaseRotation = Rotation.Identity;
	Vector3 smoothedHeading = Vector3.Forward;
	float smoothedSteerLean;
	bool headingInitialized;
	Vector3 smoothedPosition;
	Rotation smoothedRotation = Rotation.Identity;
	bool smoothingInitialized;
	float smoothedSlopePitch;
	float smoothedBodyPitch;
	float smoothedBodyRoll;
	float driftBlend;
	float smoothedDriftYaw;
	float smoothedDriftRoll;
	float prevVelHeading;
	bool hasPrevHeading;
	float currentFovKick;
	Car targetCar;

	bool wasGrounded = true;
	float fallSpeed;
	float landingShakeElapsed;
	bool landingShakeActive;
	float landingShakeStrength;

	/// <summary>
	/// Frame-rate independent smoothing fraction for an exponential approach at <paramref name="rate"/>
	/// per second.
	///
	/// The camera used to use Min(1, dt * rate). That is not frame-rate independent: the share of the gap
	/// closed each frame rises with frame time and saturates at 1, so the camera smooths at 120 fps, snaps
	/// at 40, and - the part that actually shows - changes behaviour from frame to frame whenever frame
	/// time is uneven. That reads as judder exactly when the GPU has no headroom, which is when frame
	/// times vary most. 1 - exp(-dt * rate) closes the same PROPORTION per unit of time regardless of how
	/// the frames fall, so the motion is identical at any framerate and unaffected by a stutter.
	/// </summary>
	static float SmoothFrac( float rate ) => 1f - MathF.Exp( -Time.Delta * MathF.Max( 0f, rate ) );

	// The smoothing above runs in OnUpdate, but the RESULT is written to the transform here, in the last
	// hook before the frame is drawn. Assigning it during OnUpdate meant the camera was placed earlier in
	// the frame than the render that used it, so any physics or transform work happening in between
	// showed up as the view lagging the car by a fraction of a frame - invisible while frames are short
	// and even, plainly a judder once they are neither. Same reason CarCameraRig pins its views here.
	Vector3 pendingPosition;
	Rotation pendingRotation;
	bool hasPending;

	protected override void OnPreRender()
	{
		if ( !hasPending )
			return;

		// Applied here, at the very last moment, so it composes with whatever the frame produced - chase
		// framing, shake, drift roll and all - rather than being smoothed away by the follow logic or
		// fighting the heading lerp. Free look is a view offset, not an input to the framing.
		var (position, rotation) = ApplyFreeLook( pendingPosition, pendingRotation );

		WorldPosition = position;
		WorldRotation = rotation;
	}

	/// <summary>
	/// Reads the mouse into the look offset and decays it back to centre. Gated on the cursor being hidden,
	/// which is exactly the project's existing "driving, not in a menu" signal - the pause menu, lobby,
	/// settings and tuning screens all show the cursor, so none of them can be steered through by accident.
	/// </summary>
	void UpdateFreeLook()
	{
		if ( !FreeLookEnabled )
		{
			lookYaw = lookPitch = 0f;
			return;
		}

		var held = string.IsNullOrWhiteSpace( FreeLookHoldAction ) || Input.Down( FreeLookHoldAction );
		var driving = Mouse.Visibility == MouseVisibility.Hidden;

		if ( held && driving )
		{
			var look = Input.AnalogLook;
			if ( MathF.Abs( look.yaw ) > 0.001f || MathF.Abs( look.pitch ) > 0.001f )
			{
				lookYaw = MathX.Clamp( lookYaw + look.yaw * FreeLookSensitivity, -FreeLookMaxYaw, FreeLookMaxYaw );
				lookPitch = MathX.Clamp( lookPitch + look.pitch * FreeLookSensitivity, -FreeLookMaxPitch, FreeLookMaxPitch );
				sinceLookInput = 0f;
			}
		}

		// Releasing the hold key recentres at once; letting go of the mouse waits out the delay first.
		var recentring = !held || !driving || sinceLookInput > FreeLookReturnDelay;
		if ( !recentring )
			return;

		var frac = 1f - MathF.Exp( -Time.Delta * MathF.Max( 0.1f, FreeLookReturnSpeed ) );
		lookYaw = MathX.Lerp( lookYaw, 0f, frac );
		lookPitch = MathX.Lerp( lookPitch, 0f, frac );
	}

	/// <summary>Swings the finished camera transform around the car by the current look offset.</summary>
	(Vector3 Position, Rotation Rotation) ApplyFreeLook( Vector3 position, Rotation rotation )
	{
		if ( Target is null || ( MathF.Abs( lookYaw ) < 0.05f && MathF.Abs( lookPitch ) < 0.05f ) )
			return (position, rotation);

		// Yaw about WORLD up, not the camera's own, so a banked or rolling car cannot tip the horizon as
		// the view swings. Pitch then goes about the already-yawed right axis, which keeps the two from
		// interacting into roll.
		var yaw = Rotation.FromAxis( Vector3.Up, lookYaw );
		var pitch = Rotation.FromAxis( ( yaw * rotation ).Right, lookPitch );
		var orbit = pitch * yaw;

		var pivot = Target.WorldPosition;

		// The same clearance the chase position gets: orbiting downward aims the camera under the car, and
		// without this the view would end up inside the road surface.
		return (ApplyGroundClearance( pivot + orbit * ( position - pivot ) ), orbit * rotation);
	}

	float lookYaw, lookPitch;
	TimeSince sinceLookInput;

	protected override void OnUpdate()
	{
		UpdateFreeLook();

		if ( Target is null )
		{
			// Unwired Target otherwise fails silent - the camera just sits at its editor placement
			// forever while the car (which needs no Target to drive) moves normally off-screen,
			// which reads as "the game is frozen". Auto-find a Car so it at least works out of the
			// box; set Target explicitly to control which car this camera follows.
			var car = GetComponentInParent<Car>()
				?? Scene.GetAllComponents<Car>().FirstOrDefault( c => c.IsPlayerControlled )
				?? Scene.GetAllComponents<Car>().FirstOrDefault();

			if ( car is not null )
			{
				Target = car.GameObject;
				targetCar = car;
				Log.Warning( $"{GameObject.Name}: CarCamera.Target wasn't set - auto-following '{Target.Name}'. Set Target explicitly to avoid this." );
			}
		}

		if ( Target is null )
			return;

		targetCar ??= Target.GetComponent<Car>();

		var rigidbody = Target.GetComponent<Rigidbody>( true );
		var velocity = rigidbody is null ? Vector3.Zero : rigidbody.Velocity;
		var speed = velocity.Length;

		UpdateLandingShake( velocity );

		// Flattening to the ground plane can leave a ZERO vector - a car pitched dead vertical (big
		// jump, a barrel roll, a nose-in crash) has no horizontal forward at all, and Normal of a zero
		// vector is NaN. That NaN reaches smoothedPosition through the Lerp below and, because a Lerp
		// with a NaN input stays NaN forever, the camera transform is permanently poisoned: the frustum
		// goes invalid and the whole 3D scene stops drawing while the UI keeps rendering. Fall back to
		// the last good heading instead.
		var facingDirection = SafeHorizontal( Target.WorldRotation.Forward, lastFacingDirection );
		lastFacingDirection = facingDirection;

		var velocityDirection = speed > MinSpeedForVelocityFacing
			? SafeHorizontal( velocity, facingDirection )
			: facingDirection;

		// --- Drift Action: yaw into the slide (from the signed slip/drift angle) + roll with lateral
		// load. Ported from the FH6 drift cam's Slip_Lateral (yaw) and Gs_Lateral (roll) layers.
		//
		// Computed BEFORE driftBlend below, because the return out of the drift framing is driven by this
		// angle rather than by the drift flag.
		float slipAngleDeg = 0f;
		if ( speed > MinSpeedForVelocityFacing )
		{
			var slipDot = facingDirection.Dot( velocityDirection );
			if ( slipDot > 0f ) // ignore the reversing case, where travel is opposite the nose
			{
				var slipCross = facingDirection.Cross( velocityDirection ).z;
				slipAngleDeg = MathF.Atan2( slipCross, slipDot ) * (180f / MathF.PI);
			}
		}

		// lateral acceleration proxy: how fast the travel heading is turning, times speed (centripetal)
		var velHeading = MathF.Atan2( velocityDirection.y, velocityDirection.x );
		float lateralAccel = 0f;
		if ( hasPrevHeading && Time.Delta > 0.0001f && speed > MinSpeedForVelocityFacing )
		{
			var dHeading = MathF.Atan2( MathF.Sin( velHeading - prevVelHeading ), MathF.Cos( velHeading - prevVelHeading ) );
			lateralAccel = dHeading / Time.Delta * speed;
		}
		prevVelHeading = velHeading;
		hasPrevHeading = true;

		// ENTERING the drift framing is a decision - handbrake or a powerslide, Car.IsDrifting. LEAVING it
		// is not: the flag drops the instant the handbrake is released, while the car is still crossed up,
		// and returning the seat on that edge snapped the view across the car mid-slide.
		//
		// So the exit is governed by the car actually coming back to a straight line. Once the flag is gone
		// the target is how sideways the car still is, and taking the MIN with the current blend makes that
		// a one-way valve: the framing holds while the slip angle stays wide, unwinds as the car aligns, and
		// cannot re-engage on its own - a fast corner carrying a few degrees of slip is not a drift, and
		// without the min it would drag the seat off the nose without anyone asking for it.
		// Grounded and upright only. A roll or a launch off a jump carries a large yaw rate too, and neither
		// is a spin on the flat - forcing the drift framing there would fight the air-time handling instead
		// of helping it.
		var yawRate = MathF.Abs( targetCar?.Rigidbody?.AngularVelocity.z ?? 0f );
		var spinning = targetCar is not null
			&& targetCar.IsGrounded
			&& Target.WorldRotation.Up.z > 0.5f
			&& yawRate > SpinYawRate
			&& speed > MinSpeedForVelocityFacing;

		var wantsVelocityFollow = spinning
			|| ( targetCar is not null && targetCar.IsDrifting && speed > MinSpeedForVelocityFacing );

		var alignment = MathX.Clamp(
			( MathF.Abs( slipAngleDeg ) - AlignedSlipAngle ) / MathF.Max( 1f, SidewaysSlipAngle - AlignedSlipAngle ),
			0f, 1f );

		var driftTarget = wantsVelocityFollow ? 1f : MathF.Min( driftBlend, alignment );
		driftBlend = MathX.Approach( driftBlend, driftTarget, ( spinning ? SpinBlendSpeed : DriftBlendSpeed ) * Time.Delta );

		// Zeroed while spinning. This term leans the view by the slip angle, which is the right flourish for
		// a held slide - but through a spin the slip angle sweeps the full circle, so it would swing the
		// camera round the very axis this whole branch exists to stop it turning on.
		var driftYawTarget = spinning
			? 0f
			: MathX.Clamp( slipAngleDeg * DriftYawStrength, -MaxDriftYaw, MaxDriftYaw );
		var driftRollTarget = MathX.Clamp( lateralAccel / MathF.Max( 1f, DriftRollAccelReference ) * MaxDriftRoll, -MaxDriftRoll, MaxDriftRoll );
		smoothedDriftYaw = MathX.Lerp( smoothedDriftYaw, driftYawTarget, SmoothFrac( DriftYawResponse ) );
		smoothedDriftRoll = MathX.Lerp( smoothedDriftRoll, driftRollTarget, SmoothFrac( DriftRollResponse ) );

		if ( !smoothingInitialized )
		{
			smoothedPosition = WorldPosition;
			smoothedRotation = WorldRotation;
			smoothingInitialized = true;
		}

		// Smoothing runs on internal state and shake is added on top at the very end - if shake were
		// applied to WorldPosition and then fed back through the lerp next frame, the smoothing would
		// chase its own noise.
		//
		// POSITION sits behind the car's own facing while gripping (NOT ChaseRotation, whose steer
		// lean/follow lag are meant for where the camera LOOKS - offsetting position by those swung
		// the seat out to the side mid-turn), but blends toward the VELOCITY direction as a drift
		// builds (driftBlend). Without that blend the seat stays behind the nose during a drift while
		// the car slides sideways, walking it clean out of frame.
		// The heading the seat sits behind AND the look aims along - damped once, here, so both answer a
		// direction change together. SafeHorizontal guards the same degenerate case it always did: a car
		// spun near 180 degrees from the smoothed heading makes the lerp pass through zero, and normalizing
		// that is the NaN that permanently poisons every downstream Lerp.
		var targetHeading = Vector3.Lerp( facingDirection, velocityDirection, driftBlend ).Normal;

		if ( !headingInitialized )
		{
			smoothedHeading = targetHeading;
			headingInitialized = true;
		}

		// ANGULAR CATCH-UP, the rotational twin of PositionCatchUpBonus. The cinematic smoothing
		// rates are tuned for ordinary cornering, where the heading moves tens of degrees; a snap
		// 180 - handbrake reversal, a spin - moves it all the way round, and at those same lazy
		// rates the car simply leaves the frame until the cascade ambles after it. Scale the boost
		// by how far the smoothed heading has fallen behind: zero below ~35 degrees so normal
		// driving keeps its lag, full by ~130 so a reversal is chased down hard.
		var headingError = MathF.Acos( MathX.Clamp( Vector3.Dot( smoothedHeading, targetHeading ), -1f, 1f ) )
			* ( 180f / MathF.PI );
		var spinFrac = MathX.Clamp( ( headingError - 35f ) / 95f, 0f, 1f );

		smoothedHeading = SafeHorizontal(
			Vector3.Lerp( smoothedHeading, targetHeading,
				SmoothFrac( HeadingSmoothing + RotationCatchUpBonus * spinFrac ) ), targetHeading );

		// DRIFT YAW ORBITS THE SEAT, it does not steer the gaze. Applied to the view rotation (as it
		// used to be) it swung the LOOK away from the car, so mid-drift the car slid to the frame's
		// edge - the harder the slide, the closer to falling out of shot. Rotating the position
		// direction instead moves the camera AROUND the car by the same angle while the look below
		// keeps following that same direction - the side of the car comes into view exactly as
		// before, but the car itself stays pinned to the middle of the screen.
		var positionDirection = Rotation.FromAxis( Vector3.Up, smoothedDriftYaw ) * smoothedHeading;

		// THE BOOM RIDES THE ROAD, not the world horizontal - see SlopeBoomFollow. The offset is
		// built in the heading's own frame (x back, z up) and tilted by the road pitch before it is
		// taken to world space, so a climb lowers the seat behind the car instead of leaving it
		// hanging over a car that has driven up out from under it.
		//
		// smoothedSlopePitch is last frame's value: it is computed further down, after the look
		// rotation it primarily serves. Reordering the whole method to hoist it would buy one frame
		// of latency on a signal that is already smoothed over ~0.2s, which is nothing.
		var boomBasis = Rotation.LookAt( positionDirection, Vector3.Up );
		var boomTilt = Rotation.From( smoothedSlopePitch * SlopeBoomFollow, 0f, 0f );
		var desiredPosition = Target.WorldPosition
			+ boomBasis * boomTilt * new Vector3( -Distance, 0f, Height );
		var catchUpFrac = MathX.Clamp( speed / MathF.Max( 1f, PositionCatchUpSpeedReference ), 0f, 1f );
		var launchFrac = 1f - MathX.Clamp( speed / MathF.Max( 1f, LaunchCatchUpSpeedReference ), 0f, 1f );
		var effectivePositionSmoothing = PositionSmoothing + PositionCatchUpBonus * catchUpFrac + LaunchCatchUpBonus * launchFrac;
		var positionFrac = SmoothFrac( effectivePositionSmoothing );
		smoothedPosition = Vector3.Lerp( smoothedPosition, desiredPosition, positionFrac, true );
		smoothedPosition = ApplyGroundClearance( smoothedPosition );

		// Look along the same direction the seat sits behind (the car's heading, drift-blended toward
		// travel) - following the car's BACK rather than aiming at its position, so the view reads as
		// riding with the car instead of tracking it. Position-smoothing lag stops feeding into yaw
		// this way; the pitch treatment (FixedLookDownAngle base plus the damped slope follow below)
		// stays exactly as tuned. A small steer lean still nudges the framing into the turn.
		// Eased, not instant - see SteerLeanSmoothing. smoothedDriftYaw already has its own response
		// (DriftYawResponse) and is added after, so a slide still whips the view while turn-in stays gentle.
		var steerLeanTarget = ( targetCar?.SteeringInput ?? 0f ) * SteerFollowStrength;
		smoothedSteerLean = MathX.Lerp( smoothedSteerLean, steerLeanTarget, SmoothFrac( SteerLeanSmoothing ) );

		// Only the small steer lean stays a view offset - a few degrees of framing into the turn.
		// The drift yaw now lives in positionDirection above, where it recentres instead of panning.
		var steerYaw = smoothedSteerLean;
		var desiredChaseRotation = Rotation.FromAxis( Vector3.Up, steerYaw ) * Rotation.LookAt( positionDirection, Vector3.Up );

		// Exponential lag with a real time constant, so FollowDelay means the same thing at any frame
		// rate: the camera has closed ~63% of a heading change after FollowDelay seconds. The spin
		// catch-up shortens the delay too - all three cascade stages have to hurry or the slowest
		// one still loses the car on a snap reversal.
		var effectiveDelay = MathF.Max( 0.01f, FollowDelay ) / ( 1f + 3f * spinFrac );
		var followFrac = 1f - MathF.Exp( -Time.Delta / effectiveDelay );
		ChaseRotation = Rotation.Slerp( ChaseRotation, desiredChaseRotation, followFrac, true );

		// Slope follow: blend in the car's own pitch (Angles().pitch - positive is nose-down, same
		// convention FixedLookDownAngle already uses) so climbing a hill tilts the view up with the
		// road and cresting/diving does the opposite, instead of the camera staying level while the
		// ground moves away from it underneath. Clamped before smoothing so a rollover's momentary
		// extreme pitch can't yank the target angle past MaxSlopeFollowAngle even mid-ease.
		// Split the chassis attitude into ROAD and BODY. Expressing the ground normal in the car's own frame
		// gives the car's lean relative to the surface it is standing on directly: on flat ground a settled
		// car has the normal at local (0,0,1) and both terms are zero, and every departure from that is the
		// suspension, not the hill.
		var upLocal = Target.WorldRotation.Inverse * GroundNormal();
		var flat = MathF.Max( 0.1f, upLocal.z );                 // guard: a car on its side divides by ~0

		// Sign conventions, both inherited from terms already working rather than guessed:
		//   PITCH - the normal leaning toward the car's forward (+x) means the nose is down relative to the
		//   road, which is Source's positive pitch, matching FixedLookDownAngle and the slope term.
		//   ROLL  - turning left rolls the body right, which tilts the normal toward the car's left (+y).
		//   Turning left is also what makes smoothedDriftRoll positive (dHeading > 0 -> lateralAccel > 0),
		//   so upLocal.y carries the same sign as the roll term that is already tuned and correct.
		var bodyPitch = MathX.RadianToDegree( MathF.Atan2( upLocal.x, flat ) );
		var bodyRoll = MathX.RadianToDegree( MathF.Atan2( upLocal.y, flat ) );

		// Road slope is what is left of the chassis pitch once the body's own lean is taken out, so raising
		// SlopeFollowStrength no longer also means nodding harder under braking.
		var roadPitch = MathX.Clamp( Target.WorldRotation.Angles().pitch - bodyPitch, -MaxSlopeFollowAngle, MaxSlopeFollowAngle );
		var slopePitchFrac = SmoothFrac( SlopeFollowSmoothing );
		smoothedSlopePitch = MathX.Lerp( smoothedSlopePitch, roadPitch, slopePitchFrac );

		// The body lean, clamped hard and followed fast. The clamp is what keeps this a hint.
		var cap = MathF.Max( 0f, MaxBodyFollowAngle );
		var bodyFrac = SmoothFrac( BodyFollowResponse );
		smoothedBodyPitch = MathX.Lerp( smoothedBodyPitch, MathX.Clamp( bodyPitch * BodyFollowStrength, -cap, cap ), bodyFrac );
		smoothedBodyRoll = MathX.Lerp( smoothedBodyRoll, MathX.Clamp( bodyRoll * BodyFollowStrength, -cap, cap ), bodyFrac );

		var desiredRotation = ChaseRotation * Rotation.From(
			FixedLookDownAngle + smoothedSlopePitch * SlopeFollowStrength + smoothedBodyPitch, 0f, 0f );
		var rotationFrac = SmoothFrac( RotationSmoothing );
		smoothedRotation = Rotation.Slerp( smoothedRotation, desiredRotation, rotationFrac, true );

		var shakeIntensity = ComputeShakeIntensity( speed );
		ApplyShake( shakeIntensity );

		UpdateFieldOfView( speed );
	}


	/// <summary>
	/// Average ground normal under the four wheels, or straight up when none are down. This is the ROAD,
	/// as distinct from the car sitting on it - the whole point of reading it is to be able to subtract it.
	/// </summary>
	Vector3 GroundNormal()
	{
		var sum = Vector3.Zero;
		var n = 0;

		void Add( WheelState w )
		{
			if ( w is not null && w.IsGrounded ) { sum += w.HitNormal; n++; }
		}

		Add( targetCar?.FrontAxle?.Left );
		Add( targetCar?.FrontAxle?.Right );
		Add( targetCar?.RearAxle?.Left );
		Add( targetCar?.RearAxle?.Right );

		// Airborne: no road to be relative to, so call it flat. The body lean then reads as zero rather than
		// as whatever attitude the car happens to be flying at, which is right - a car in the air is not
		// diving or rolling against anything.
		return n == 0 ? Vector3.Up : ( sum / n ).Normal;
	}

	/// <summary>
	/// Traces straight down from above the candidate position to find the actual terrain there and
	/// pushes the position up to keep <see cref="GroundClearance"/> above it - the fixed Height
	/// offset alone assumes flat ground behind the car, which clips into the hill the moment that
	/// assumption breaks on a steep slope.
	/// </summary>
	Vector3 ApplyGroundClearance( Vector3 position )
	{
		var trace = Scene.Trace.Ray( position + Vector3.Up * 300f, position - Vector3.Up * 600f )
			.IgnoreGameObjectHierarchy( Target )
			.Run();

		if ( !trace.Hit )
			return position;

		// A hit far ABOVE the camera is the top of a wall/arch/sign the camera is merely passing
		// beside or under - NOT ground it must clear. Treating it as ground teleported the camera
		// onto rooftops and lost the car (user-caught). Genuinely buried-in-hillside cases sit
		// within this margin and still get lifted.
		if ( trace.HitPosition.z > position.z + 120f )
			return position;

		// Converge upward instead of snapping - a one-frame teleport reads as the camera "flying
		// away"; a capped per-frame lift rides up a steep slope over a few frames unnoticed.
		var required = trace.HitPosition.z + GroundClearance;
		if ( position.z < required )
			position.z = MathF.Min( required, position.z + 90f );

		return position;
	}

	/// <summary>
	/// Detects the airborne-to-grounded transition and arms the landing shake, scaled by how fast
	/// the car was actually falling right before it hit - tracked every airborne frame since by the
	/// moment IsGrounded flips true, the suspension has already partly arrested the fall and the
	/// post-impact velocity alone would understate a hard landing. <see cref="landingShakeElapsed"/>
	/// counts UP from the moment of impact so <see cref="ApplyShake"/> can tell hold-phase (several
	/// quick little bounces) from fade-phase (rapid cutoff) apart.
	/// </summary>
	void UpdateLandingShake( Vector3 velocity )
	{
		var grounded = targetCar?.IsGrounded ?? true;

		if ( !grounded )
			fallSpeed = MathF.Max( fallSpeed, -velocity.z );

		if ( grounded && !wasGrounded )
		{
			landingShakeStrength = MathX.Clamp( fallSpeed / MathF.Max( 1f, LandingShakeFallSpeedReference ), 0f, 1.5f );
			landingShakeElapsed = 0f;
			landingShakeActive = true;
			fallSpeed = 0f;
		}

		wasGrounded = grounded;

		if ( landingShakeActive )
		{
			landingShakeElapsed += Time.Delta;

			if ( landingShakeElapsed >= LandingShakeHoldDuration + LandingShakeFadeDuration )
				landingShakeActive = false;
		}
	}

	void UpdateFieldOfView( float speed )
	{
		if ( Camera is null )
			return;

		var throttleInput = targetCar?.ThrottleInput ?? 0f;
		var wantsFovKick = speed > FovHoldMinSpeed || MathF.Abs( throttleInput ) > 0.05f;
		var targetKick = wantsFovKick ? AccelFovKick : 0f;
		var rate = targetKick > currentFovKick ? FovAttackRate : FovReleaseRate;
		currentFovKick = MathX.Approach( currentFovKick, targetKick, rate * Time.Delta );

		// Authored as VERTICAL degrees; CameraFov pins the camera's axis so an ultrawide
		// display gains sides instead of losing the road ahead. On 16:9 this is the identity.
		CameraFov.Apply( Camera, (LocalDrivingPreferences.Enabled ? LocalDrivingPreferences.VerticalFov : BaseFieldOfView) + currentFovKick );
	}

	/// <summary>
	/// 0..~2.5: speed ramps quadratically to 1 at <see cref="ShakeSpeedReference"/> (quadratic so
	/// city speeds stay calm), low-grip surfaces add a speed-scaled bonus (rattling over rough
	/// ground gets worse the faster you go), nitro adds a flat kick the moment it fires.
	/// </summary>
	float ComputeShakeIntensity( float speed )
	{
		if ( targetCar is null )
			return 0f;

		var speedFrac = MathX.Clamp( speed / MathF.Max( 1f, ShakeSpeedReference ), 0f, 1.2f );
		var speedKmh = speed * Car.MetersPerUnit * 3.6f;
		var gate = MathX.Clamp( ( speedKmh - ShakeMinSpeedKmh ) / MathF.Max( 1f, ShakeGateRangeKmh ), 0f, 1f );
		var intensity = speedFrac * speedFrac * gate;

		if ( targetCar.IsGrounded && targetCar.CurrentSurfaceGripMultiplier < 0.9f )
			intensity += speedFrac * OffroadShakeBonus;

		if ( targetCar.IsNitroActive )
			intensity += NitroShakeBonus;

		return intensity;
	}

	void ApplyShake( float intensity )
	{
		var hasRegularShake = intensity > 0.001f && ShakeAmplitude > 0f;
		var hasLandingShake = landingShakeActive && LandingShakeAmplitude > 0f;

		if ( !hasRegularShake && !hasLandingShake )
		{
			pendingPosition = smoothedPosition;
			pendingRotation = smoothedRotation * Rotation.From( 0f, 0f, smoothedDriftRoll + smoothedBodyRoll );
			hasPending = true;
			return;
		}

		// Layered incommensurate sines instead of per-frame random: smooth, frame-rate
		// independent, and never repeats visibly - no noise API needed.
		var t = Time.Now * ShakeFrequencyScale;
		var offset = Vector3.Zero;
		var roll = 0f;
		var pitch = 0f;

		if ( hasRegularShake )
		{
			var scaledIntensity = intensity * ShakeIntensityMultiplier;

			// Base + mid waves carry most of the physical travel; the micro layer runs at a much
			// higher frequency but a small, fixed weight, so blending it in (ShakeMicroDetail) adds
			// a fast buzzy texture without meaningfully widening how far the camera actually moves -
			// "stronger" comes from ShakeIntensityMultiplier and this layer's rate, not distance.
			var micro = ShakeMicroDetail * 0.35f;

			var x = MathF.Sin( t * 37.3f ) * 0.6f + MathF.Sin( t * 23.1f + 1.3f ) * 0.4f
				+ MathF.Sin( t * 91.0f + 0.9f ) * micro;
			var y = MathF.Sin( t * 41.7f + 2.1f ) * 0.6f + MathF.Sin( t * 19.3f + 0.7f ) * 0.4f
				+ MathF.Sin( t * 103.0f + 2.7f ) * micro;
			var z = MathF.Sin( t * 47.9f + 4.2f ) * 0.5f + MathF.Sin( t * 29.7f + 2.9f ) * 0.5f
				+ MathF.Sin( t * 113.0f + 5.1f ) * micro;

			offset += ( smoothedRotation.Right * x + smoothedRotation.Up * z + smoothedRotation.Forward * y * 0.3f )
				* ShakeAmplitude * scaledIntensity;

			roll += ( MathF.Sin( t * 33.9f + 0.5f ) + MathF.Sin( t * 97.0f + 1.7f ) * micro ) * ShakeAngularAmplitude * scaledIntensity;
			pitch += ( MathF.Sin( t * 27.7f + 3.3f ) + MathF.Sin( t * 107.0f + 4.4f ) * micro ) * ShakeAngularAmplitude * 0.5f * scaledIntensity;
		}

		if ( hasLandingShake )
		{
			// Two-phase envelope: full strength through LandingShakeHoldDuration - the sine still
			// runs at LandingShakeFrequency during that hold, so it reads as several quick little
			// bounces, not one smooth sway - then an eased-out (squared) fade over
			// LandingShakeFadeDuration so it cuts off quickly rather than ringing down.
			var fadeElapsed = MathF.Max( 0f, landingShakeElapsed - LandingShakeHoldDuration );
			var envelope = 1f - MathX.Clamp( fadeElapsed / MathF.Max( 0.001f, LandingShakeFadeDuration ), 0f, 1f );
			envelope *= envelope;

			var landingWave = MathF.Sin( landingShakeElapsed * LandingShakeFrequency );

			// Vertical only - a landing should read as the camera bouncing up/down with the chassis,
			// not swaying sideways.
			offset += smoothedRotation.Up * landingWave * envelope * LandingShakeAmplitude * landingShakeStrength;
		}

		var preferenceShake = LocalDrivingPreferences.Enabled ? LocalDrivingPreferences.Shake : 1f;
		offset *= preferenceShake;
		roll *= preferenceShake;
		pitch *= preferenceShake;
		pendingPosition = smoothedPosition + offset;
		pendingRotation = smoothedRotation * Rotation.From( pitch, 0f, roll + smoothedDriftRoll + smoothedBodyRoll );
		hasPending = true;
	}
}
