using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Drives the car's rear lighting from the driving state: the red tail lights brighten under braking
/// (see <see cref="Car.IsBraking"/>), and a separate pair of white reverse lights turn on only while
/// Reverse is engaged (<see cref="Car.IsReversing"/>). Tail and reverse lights are resolved by child
/// object name (TaillightL/R, ReverseL/R) so this survives the car being copied between scenes, the same
/// way the wheel models are looked up. Put this on the car alongside <see cref="Car"/>.
/// </summary>
[Title( "Car Lights" )]
[Category( "Physics" )]
[Icon( "light_mode" )]
public sealed class CarLights : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>Tail-light color at rest (running lights / parked).</summary>
	[Property, Group( "Tail" )] public Color TailIdleColor { get; set; } = new( 0.34f, 0.011f, 0f );

	/// <summary>Tail-light color under braking - much brighter red (HDR) so the brake lights read.</summary>
	[Property, Group( "Tail" )] public Color TailBrakeColor { get; set; } = new( 2.6f, 0.06f, 0.03f );

	/// <summary>How fast the tail lights blend between idle and brake, 1/sec.</summary>
	[Property, Group( "Tail" ), Range( 1f, 40f )] public float TailResponse { get; set; } = 18f;

	/// <summary>White reverse-light color (HDR) while backing up.</summary>
	[Property, Group( "Reverse" )] public Color ReverseColor { get; set; } = new( 2.2f, 2.2f, 2.0f );

	/// <summary>
	/// Main beam on. Set by whoever drives the car - the player's headlight key, or a bot deciding to
	/// flash. This component only renders the state; it never decides it.
	/// </summary>
	public bool HighBeam { get; set; }

	/// <summary>How much brighter main beam is than dipped. Multiplies the intensity the prefab
	/// authored, so a car with dimmer lamps stays dimmer on main beam too.</summary>
	[Property, Group( "Headlights" ), Range( 1f, 6f )] public float HighBeamBrightness { get; set; } = 2.6f;

	/// <summary>How much further main beam throws, as a multiple of the authored radius.</summary>
	[Property, Group( "Headlights" ), Range( 1f, 4f )] public float HighBeamRange { get; set; } = 1.9f;

	/// <summary>How much main beam tightens the cone - a main beam is a longer, NARROWER throw, not
	/// simply a brighter one, and keeping the same spread just washes out the near foreground.</summary>
	[Property, Group( "Headlights" ), Range( 0.4f, 1f )] public float HighBeamConeScale { get; set; } = 0.72f;

	/// <summary>Blend rate between dipped and main, 1/sec. Fast, because the flash gesture has to read
	/// as a flash - but not instant, because a hard switch looks like a rendering glitch rather than a
	/// filament.</summary>
	[Property, Group( "Headlights" ), Range( 1f, 60f )] public float HighBeamResponse { get; set; } = 22f;

	// Night-stage headlight boost driven by StageLightingVariants (reset to neutral on non-night/exit).
	public static float NightHeadlightIntensityScale { get; set; } = 1f;
	public static float NightHeadlightRangeScale { get; set; } = 1f;
	public static float NightHeadlightFogStrength { get; set; } = 0f;

	public static void SetNightBoost( bool active, float intensityScale = 1.80f, float rangeScale = 1.35f, float fogStrength = 2.0f )
	{
		if ( active )
		{
			NightHeadlightIntensityScale = MathF.Max( 1f, intensityScale );
			NightHeadlightRangeScale = MathF.Max( 1f, rangeScale );
			NightHeadlightFogStrength = MathF.Max( 0f, fogStrength );
		}
		else
		{
			ResetNightBoost();
		}
	}

	public static void ResetNightBoost()
	{
		NightHeadlightIntensityScale = 1f;
		NightHeadlightRangeScale = 1f;
		NightHeadlightFogStrength = 0f;
	}

	// Headlamps, plus the dipped-beam values read off the prefab at resolve time. Those authored values
	// ARE the low beam - nothing is invented here, main beam is expressed as a multiple of them, so a
	// re-authored lamp keeps its character in both modes.
	readonly List<Light> headLights = new();
	public IReadOnlyList<Light> ActiveHeadlights => headLights;
	readonly List<Color> headLowColor = new();
	readonly List<float> headLowIntensity = new();
	readonly List<Light.FogInfluence> headLowFogMode = new();
	readonly List<float> headLowFogStrength = new();
	readonly List<float> headLowRadius = new();
	readonly List<float> headLowInner = new();
	readonly List<float> headLowOuter = new();

	/// <summary>
	/// Beyond this distance from the camera a headlamp stops illuminating, units.
	///
	/// The pool can hold fifty driving cars, and a headlamp is a 4000-unit spotlight - a hundred of
	/// those lighting the city at once is the single most expensive thing this feature could do, and
	/// the project already carries a distance tier for exactly this reason on the city's own lights.
	/// The lamp is SHRUNK rather than switched off: a disabled Light drops out of the flare pass too,
	/// and a car's headlights at 300 m should still read as two bright points - which is the flare's
	/// job, and the flare costs nothing extra.
	///
	/// Zero disables the tier, which is also what a hotload hands this field - so a hotloaded session
	/// shows the un-culled worst case rather than silently hiding the cost being measured.
	/// </summary>
	[Property, Group( "Headlights" )] public float HeadlightCullDistance { get; set; } = 12000f;

	/// <summary>Radius a culled headlamp keeps, units. Small enough to light nothing, large enough that
	/// the lamp still exists for the flare pass.</summary>
	[Property, Group( "Headlights" )] public float CulledHeadlightRadius { get; set; } = 120f;

	/// <summary>
	/// Merge the pair of headlamps into one central lamp once the car is far enough away.
	///
	/// The same trick CSP uses in Assetto Corsa, and it is exposed as a switch there for the same
	/// reason it is one here: it trades a fact nobody can see for half the lighting cost, and whether
	/// that trade is worth making depends on the machine. Past a hundred metres or so two headlamps
	/// resolve to a single blob on screen, so the second one is paid for and never perceived - but the
	/// pool can hold fifty driving cars, and halving their headlamp count is the largest saving
	/// available anywhere in this feature.
	///
	/// False - which is also what a hotload hands this field - keeps both lamps at every distance.
	/// </summary>
	[Property, Group( "Headlights" )] public bool MergeHeadlights { get; set; } = true;

	/// <summary>Distance at which the pair merges, units. 6000 is about 150 m.</summary>
	[Property, Group( "Headlights" )] public float HeadlightMergeDistance { get; set; } = 6000f;

	/// <summary>How much the surviving lamp's cone widens to cover what two lamps did.</summary>
	[Property, Group( "Headlights" ), Range( 1f, 3f )] public float MergedConeScale { get; set; } = 1.6f;

	// Authored local positions, so the merged lamp can move to the centre of the pair and back.
	readonly List<Vector3> headLowLocal = new();

	float beamBlend;
	float beamWritten = -1f;
	float nightIntensityWritten = -1f;
	float nightRangeWritten = -1f;
	float nightFogWritten = -1f;
	bool headCulled;
	bool headCullWritten;
	bool headMerged;
	bool headMergeWritten;

	/// <summary>
	/// Challenge beacon, 0..1: how hard the tail lamps are throwing a light trail as an invitation.
	///
	/// Driven by the duel system, never by this component. Deliberately NOT implemented by raising
	/// Light.LightColor: LightFlares takes only the HUE of a lamp and normalises it, handing intensity
	/// entirely to its own global Brightness (see the comment at LightFlares.cs:241), so a brighter
	/// LightColor would floodlight the road behind the car - the exact thing that makes this look wrong -
	/// and would not brighten the flare or the streak by one pixel. The flare gain does the opposite: it
	/// drives the flare and, through it, the trail (LightTrails reads flares.Data in FlaresOnly mode),
	/// while the light's contribution to the world stays exactly as authored.
	/// </summary>
	public float SignalGlow { get; set; }

	/// <summary>Flare gain at full <see cref="SignalGlow"/>. 1 is the ordinary flare every lamp gets.</summary>
	[Property, Group( "Signal" ), Range( 1f, 12f )] public float SignalFlareGain { get; set; } = 6f;

	/// <summary>Blend rate for the beacon, 1/sec - slow enough to read as a swell rather than a switch.</summary>
	[Property, Group( "Signal" ), Range( 0.5f, 20f )] public float SignalResponse { get; set; } = 5f;

	float signalBlend;
	float signalWritten = -1f;

	// Held as the base Light type so the fixtures can be PointLight or SpotLight (the tail lights are
	// SpotLights aimed backward out of the lens, the reverse lamps are point fills).
	readonly List<Light> tailLights = new();
	readonly List<Light> reverseLights = new();

	// The renderers carrying the lens material. The reverse LENS has to be switched separately from the
	// reverse LIGHT: the lamp glass shares one material with the headlight (the source model has a single
	// "clear" lens material for both), so it cannot simply be authored to glow - it would glow while parked.
	// lamp_lens.shader keeps a second masked lamp behind a LampBSwitch attribute, and this is what writes it.
	readonly List<ModelRenderer> lensRenderers = new();

	bool resolved;
	float brakeBlend;

	// -1 so the first update always writes, whichever way each resolves.
	float lampBSwitch = -1f;
	float brakeWritten = -1f;
	float tailColorWritten = -1f;
	bool reverseLightsInit;
	bool reverseLightsWritten;

	protected override void OnEnabled()
	{
		Resolve();
	}

	protected override void OnDisabled()
	{
		// The boost registry is keyed by Light and outlives this component - a recycled pool car whose
		// lamps stayed registered would keep blazing on whoever inherits them.
		foreach ( var tl in tailLights )
		{
			if ( tl.IsValid() )
				LightFlares.ClearBoost( tl );
		}
		signalWritten = -1f;
	}

	/// <summary>
	/// Collects the tail-light PointLights (children TaillightL/R) and any reverse lights (children
	/// ReverseL/R). Reverse lights may be PointLight or SpotLight, so they're held as the base Light type.
	/// </summary>
	void Resolve()
	{
		tailLights.Clear();
		reverseLights.Clear();
		headLights.Clear();
		headLowColor.Clear();
		headLowIntensity.Clear();
		headLowFogMode.Clear();
		headLowFogStrength.Clear();
		headLowRadius.Clear();
		headLowInner.Clear();
		headLowOuter.Clear();
		headLowLocal.Clear();

		foreach ( var child in GameObject.Children )
		{
			if ( !child.IsValid() )
				continue;

			var name = child.Name ?? "";

			if ( name.StartsWith( "Headlight" ) )
			{
				// The prefab ships these as SpotLights, lit, aimed down the road. Whatever they are set
				// to IS the dipped beam - captured once here so main beam can be expressed as a multiple
				// of the authored look instead of a second set of invented numbers.
				var hl = child.GetComponent<Light>( true );
				if ( !hl.IsValid() )
					continue;

				// Radius and cone live on SpotLight, not on the Light base - the prefab authors these as
				// spots aimed down the road. A headlamp that is some other Light type keeps its authored
				// throw and only changes colour, which is the safe degradation.
				var spot = hl as SpotLight;

				headLights.Add( hl );
				headLowColor.Add( hl.LightColor );
				headLowIntensity.Add( hl.Intensity );
				headLowFogMode.Add( hl.FogMode );
				headLowFogStrength.Add( hl.FogStrength );
				headLowRadius.Add( spot.IsValid() ? spot.Radius : 0f );
				headLowInner.Add( spot.IsValid() ? spot.ConeInner : 0f );
				headLowOuter.Add( spot.IsValid() ? spot.ConeOuter : 0f );
				headLowLocal.Add( child.LocalPosition );
			}
			else if ( name.StartsWith( "Taillight" ) )
			{
				var tl = child.GetComponent<Light>();
				if ( tl.IsValid() )
					tailLights.Add( tl );
			}
			else if ( name.StartsWith( "Reverse" ) )
			{
				// includeDisabled: the prefab ships these switched OFF so the editor preview matches the
				// parked car. Without the flag they'd never be found and reverse lamps would never light.
				var l = child.GetComponent<Light>( true );
				if ( l.IsValid() )
				{
					reverseLights.Add( l );
					l.Enabled = false; // off until we're actually in reverse
				}
			}
		}

		// Every renderer under the car, not just the body: which one carries the lens material depends on how
		// the model was split, and the attribute is inert on any material whose shader does not declare it.
		lensRenderers.Clear();
		lensRenderers.AddRange( GameObject.Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) );

		tailColorWritten = -1f;
		beamWritten = -1f;
		nightIntensityWritten = -1f;
		nightRangeWritten = -1f;
		nightFogWritten = -1f;
		reverseLightsInit = false;
		resolved = tailLights.Count > 0 || reverseLights.Count > 0 || headLights.Count > 0;
	}

	protected override void OnUpdate()
	{
		if ( !Car.IsValid() )
			return;

		if ( !resolved )
			Resolve();

		// Brake lights: blend the tail color toward the bright brake red while braking.
		// Write only when brakeBlend actually moves (steady idle/full-brake writes 0 times per frame).
		brakeBlend = MathX.Approach( brakeBlend, Car.IsBraking ? 1f : 0f, TailResponse * Time.Delta );
		if ( MathF.Abs( brakeBlend - tailColorWritten ) > 0.002f )
		{
			tailColorWritten = brakeBlend;
			var tailColor = Color.Lerp( TailIdleColor, TailBrakeColor, brakeBlend );

			// The tail lamps are running lights: they stay lit at all times, reverse included, and are never
			// switched off - the white reverse lamp lights up ALONGSIDE them, it doesn't replace them.
			foreach ( var tl in tailLights )
			{
				if ( !tl.IsValid() )
					continue;

				tl.LightColor = tailColor;
				tl.Enabled = true;
			}
		}

		// HEADLAMPS. Dipped is whatever the prefab authored; main beam scales that up, throws further and
		// narrows the cone. Narrowing matters: a main beam that only gets brighter at the same spread
		// washes out the near foreground instead of reaching down the road, which reads as a bug.
		// DISTANCE TIERS. One distance check per frame; the lamps themselves are written only when a
		// tier actually flips, so the steady state costs nothing but the check.
		//   near   - both lamps, as authored
		//   merged - one central lamp with a wider cone, the other switched off
		//   culled - whatever survives keeps a token radius so it still registers as a flare
		var camDist = float.MaxValue;
		if ( headLights.Count > 0 )
		{
			var cam = Scene.Camera;
			if ( cam.IsValid() )
				camDist = cam.WorldPosition.Distance( WorldPosition );
		}

		headCulled = HeadlightCullDistance > 1f && camDist > HeadlightCullDistance;
		headMerged = MergeHeadlights && headLights.Count > 1
			&& HeadlightMergeDistance > 1f && camDist > HeadlightMergeDistance;

		beamBlend = MathX.Approach( beamBlend, HighBeam ? 1f : 0f, HighBeamResponse * Time.Delta );
		var nightIntensity = MathF.Max( 0.1f, NightHeadlightIntensityScale );
		var nightRange = MathF.Max( 0.5f, NightHeadlightRangeScale );
		var nightFog = MathF.Max( 0f, NightHeadlightFogStrength );
		if ( MathF.Abs( beamBlend - beamWritten ) > 0.002f
			|| headCulled != headCullWritten || headMerged != headMergeWritten
			|| MathF.Abs( nightIntensity - nightIntensityWritten ) > 0.002f
			|| MathF.Abs( nightRange - nightRangeWritten ) > 0.002f
			|| MathF.Abs( nightFog - nightFogWritten ) > 0.002f )
		{
			beamWritten = beamBlend;
			headCullWritten = headCulled;
			headMergeWritten = headMerged;
			nightIntensityWritten = nightIntensity;
			nightRangeWritten = nightRange;
			nightFogWritten = nightFog;

			var gain = MathX.Lerp( 1f, HighBeamBrightness, beamBlend );
			var reach = MathX.Lerp( 1f, HighBeamRange, beamBlend );
			var cone = MathX.Lerp( 1f, HighBeamConeScale, beamBlend );

			// Where the merged lamp sits: the mean of the authored pair, which puts it on the car's
			// centreline at the right height and setback whatever body it was authored for.
			var centre = Vector3.Zero;
			if ( headMerged )
			{
				foreach ( var p in headLowLocal )
					centre += p;
				centre /= MathF.Max( 1, headLowLocal.Count );
			}

			for ( var i = 0; i < headLights.Count; i++ )
			{
				var hl = headLights[i];
				if ( !hl.IsValid() )
					continue;

				// Merged: lamp 0 survives and moves to the middle, the rest go dark.
				var lit = !headMerged || i == 0;
				hl.Enabled = lit;
				if ( !lit )
					continue;

				if ( i < headLowLocal.Count )
					hl.LocalPosition = headMerged ? centre : headLowLocal[i];

				var low = headLowColor[i];
				hl.LightColor = new Color( low.r * gain, low.g * gain, low.b * gain, low.a );
				hl.Intensity = headLowIntensity[i] * nightIntensity;

				if ( nightFog > 0.001f )
				{
					hl.FogMode = Light.FogInfluence.Enabled;
					hl.FogStrength = MathF.Max( headLowFogStrength[i], nightFog );
				}
				else
				{
					hl.FogMode = headLowFogMode[i];
					hl.FogStrength = headLowFogStrength[i];
				}

				// Throw and spread are SpotLight properties; the base Light carries neither.
				if ( hl is SpotLight spot && headLowRadius[i] > 0f )
				{
					spot.Radius = headCulled
						? MathF.Min( CulledHeadlightRadius, headLowRadius[i] )
						: headLowRadius[i] * reach * nightRange;

					var spread = cone * ( headMerged ? MergedConeScale : 1f );
					spot.ConeInner = headLowInner[i] * spread;
					spot.ConeOuter = headLowOuter[i] * spread;
				}
			}
		}

		// CHALLENGE BEACON. Only the flare gain moves - see SignalGlow for why touching LightColor here
		// would be both wrong-looking and ineffective.
		signalBlend = MathX.Approach( signalBlend, MathX.Clamp( SignalGlow, 0f, 1f ), SignalResponse * Time.Delta );
		if ( MathF.Abs( signalBlend - signalWritten ) > 0.004f )
		{
			signalWritten = signalBlend;

			var flareGain = MathX.Lerp( 1f, SignalFlareGain, signalBlend );
			foreach ( var tl in tailLights )
			{
				if ( tl.IsValid() )
					LightFlares.SetBoost( tl, flareGain );
			}
		}

		// Reverse lights: hard on/off with the reverse gear, added on top of the running tail lamps.
		var reverseOn = Car.IsReversing;
		if ( !reverseLightsInit || reverseOn != reverseLightsWritten )
		{
			reverseLightsInit = true;
			reverseLightsWritten = reverseOn;
			foreach ( var l in reverseLights )
			{
				if ( !l.IsValid() )
					continue;

				l.Enabled = reverseOn;
				if ( reverseOn )
					l.LightColor = ReverseColor;
			}
		}

		// And light the LENSES themselves, which the Light components above cannot do - they illuminate what
		// is around the car, they do not make the glass read as lit to a driver looking at it.
		//
		// Both attributes are written only when they actually change: this walks every renderer on the car.
		// The reverse switch is a rare, sticky state; the brake amount moves for the few frames of the blend
		// and then sits still, so the epsilon keeps it to those frames rather than every frame forever.
		var want = reverseOn ? 1f : 0f;
		var writeSwitch = want != lampBSwitch;
		var writeBrake = MathF.Abs( brakeBlend - brakeWritten ) > 0.002f;

		if ( writeSwitch || writeBrake )
		{
			if ( writeSwitch ) lampBSwitch = want;
			if ( writeBrake ) brakeWritten = brakeBlend;

			foreach ( var r in lensRenderers )
			{
				if ( !r.IsValid() )
					continue;

				// BrakeAmount is read only by materials that opted in with g_flBrakeResponse - the tail lens
				// does, the headlight sharing this renderer does not - so one attribute can drive the car's
				// lamps without brightening the wrong ones.
				if ( writeSwitch ) r.Attributes.Set( "LampBSwitch", want );
				if ( writeBrake ) r.Attributes.Set( "BrakeAmount", brakeBlend );
			}
		}
	}
}
