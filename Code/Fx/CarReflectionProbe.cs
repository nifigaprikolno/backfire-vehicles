using Sandbox;

/// <summary>
/// A reflection probe that travels with the car, so its paint reflects where it actually IS rather
/// than where the nearest baked cubemap was captured.
///
/// The map's own probes are a lattice: one cubemap per district, captured once, correct for the
/// street it stands in and progressively wrong everywhere else in its bounds. On a static world
/// that is the right trade. On a car it is not - the whole point of clearcoat is that the
/// reflection MOVES, and a lattice probe pins it to a fixed point while the car drives away from
/// it. One probe parented to the car fixes that for the cost of one cubemap render every
/// <see cref="FrameInterval"/> frames.
///
/// Three things this has to get right, and each of them is a way it can look worse than no probe:
///
///   * IT MUST NOT SEE THE CAR. The probe sits inside the bodywork, so without an exclusion its
///     cubemap is mostly the underside of the roof and the inside of the doors, and the paint
///     reflects a dark box. There is no "exclude self" - the engine excludes by TAG - so this
///     excludes `car` wholesale. The cost is that other cars do not appear in the reflection
///     either, which is the standard trade and far cheaper than the alternative.
///   * ITS BOUNDS MUST BE TIGHT. A probe outranks the static ones inside its bounds (see
///     <see cref="Priority"/>), so a generous box means the ROAD around the car starts reflecting
///     the car's cubemap and slides with it. A couple of car lengths, feathered at the edge.
///   * IT MUST NOT RUN ON EVERY CAR. In a shared prefab this lands on all the traffic too, and a
///     cubemap is six scene renders: with TrafficSystem.MaxCars at 16 that is seventeen probes
///     against a renderer that bins 256 in total. <see cref="PlayerOnly"/> keeps it to the one car
///     anybody is looking at.
///
/// The probe itself is a runtime child flagged NotSaved | Hidden, so adding this component to a
/// prefab adds no authored objects and a hotload rebuilds it from nothing.
/// </summary>
[Title( "Car Reflection Probe" )]
[Category( "Physics" )]
[Icon( "blur_on" )]
public sealed class CarReflectionProbe : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>
	/// Run only on the car a human is in.
	///
	/// Keyed on <see cref="Car.IsAiControlled"/> and deliberately NOT on IsPlayerControlled: the
	/// launch freeze and the pause gate both work by clearing IsPlayerControlled, so a probe keyed
	/// on that would switch itself off on the starting grid - exactly where the car is sitting
	/// still in front of the camera and the reflection is most visible.
	/// </summary>
	[Property] public bool PlayerOnly { get; set; } = true;

	/// <summary>Frames between cubemap updates.
	///
	/// DOES NOT CONTROL THE COST, which is the surprise this knob hides. Measured driving through
	/// downtown on 2026-08-09: probe on, render 19.2 ms; probe off, render 3.1 ms; and the same
	/// 16 ms gap at FrameInterval 6, 16 and 540, with Resolution already at Small. Whatever a
	/// moving realtime probe costs the renderer, it is not the periodic cubemap render - the
	/// interval changes how often the reflection refreshes and nothing else. Use
	/// <see cref="MaxSpeed"/> to control the cost.</summary>
	[Property, Range( 1, 120 ), Step( 1 )] public int FrameInterval { get; set; } = 12;

	/// <summary>
	/// Speed (units/s) above which the probe is dropped entirely. 0 keeps it on at any speed.
	///
	/// This is the only lever that works, and it wants a SINGLE-DIGIT value - which is the whole
	/// surprise. The cost is not proportional to speed and it is not the periodic cubemap render:
	/// a realtime probe costs the renderer ~16 ms the moment its transform changes AT ALL, and
	/// nothing while the transform is still. Measured 2026-08-09, all with Resolution Small:
	///
	///   car asleep (ParkHold has it at exact zero)   render  4 ms
	///   car idling at 1.4 units/s (0.1 km/h)         render 16 ms
	///   car driving at 608 units/s (55 km/h)         render 16-19 ms
	///   probe dropped, same 55 km/h                  render  2.8 ms
	///
	/// So the useful threshold sits just above the idle creep, not at some fraction of driving
	/// speed. A first attempt at 200 units/s (~18 km/h) did nothing at all, because the car never
	/// got below it while rolling.
	///
	/// Dropping it while moving is also the right trade on looks: a reflection on a car crossing
	/// the frame is not read, while the same reflection parked in the garage, on the grid or under
	/// neon is exactly what the bodywork is for.
	/// </summary>
	[Property] public float MaxSpeed { get; set; } = 2f;

	/// <summary>Hysteresis on <see cref="MaxSpeed"/>, so crawling along the threshold does not
	/// build and destroy the probe every quarter second.</summary>
	[Property] public float SpeedMargin { get; set; } = 80f;

	/// <summary>Only update while the camera is this close, in units. Beyond it the probe holds its
	/// last cubemap instead of rendering one nobody can see.</summary>
	[Property] public float MaxDistance { get; set; } = 4000f;

	/// <summary>Half-size of the probe's box, in units. 0 measures the car's own model bounds and
	/// uses twice its length - about two car lengths of reach.</summary>
	[Property] public float Reach { get; set; } = 0f;

	/// <summary>Height of the probe above the car's origin - window level, where the reflections
	/// that read on the bodywork are captured from. 0 measures the car's own model instead, which
	/// is what a shared prefab wants: 30 units is window level on a hatchback and knee level on
	/// anything taller, and the roster is meant to run from a kei car to a muscle car.</summary>
	[Property] public float Height { get; set; } = 0f;

	/// <summary>Where in the car's height the probe sits when <see cref="Height"/> is 0. Glass sits
	/// in the upper half of the body, and a probe at the mid-point captures too much road.</summary>
	[Property, Range( 0.3f, 1f )] public float HeightFraction { get; set; } = 0.75f;

	/// <summary>Blend priority against the map's probes. Above theirs, or the lattice wins inside
	/// the car's own bounds and the whole component does nothing.</summary>
	[Property] public int Priority { get; set; } = 100;

	/// <summary>Edge softness of the blend back to the map's probes.</summary>
	[Property, Range( 0f, 1f )] public float Feathering { get; set; } = 0.5f;

	/// <summary>Cubemap resolution. This is the one knob to turn down first if the probe costs
	/// frames: it is a reflection on a moving surface, and the cost is paid six times per update.
	/// Medium matches the map's own probes so the blend between them does not change sharpness as
	/// the car crosses a boundary.</summary>
	[Property] public EnvmapProbe.CubemapResolution Resolution { get; set; } = EnvmapProbe.CubemapResolution.Medium;

	/// <summary>Tags kept OUT of the probe's capture. `car` is not optional - see the class note on
	/// why the probe must not see the car it is inside - and `proxy` keeps the streamed city's
	/// low-detail stand-ins out of the reflection when the real cells are already up.</summary>
	[Property] public string ExcludeTags { get; set; } = "car, proxy";

	EnvmapProbe probe;
	TimeSince sinceCheck;

	protected override void OnEnabled()
	{
		// Rebuilt rather than reused: a hotload destroys NotSaved children, and a component field
		// pointing at one of those comes back as a dead reference rather than null.
		Refresh();
	}

	protected override void OnDisabled()
	{
		probe?.GameObject?.Destroy();
		probe = null;
	}

	protected override void OnUpdate()
	{
		// The answer changes when a driver gets in or out, or when Backfire swaps the car - all
		// rare, none of them worth a per-frame scene query.
		if ( sinceCheck < 0.25f )
			return;

		sinceCheck = 0f;
		Refresh();
	}

	void Build()
	{
		if ( probe.IsValid() )
			return;

		var go = new GameObject( GameObject, true, "reflection probe" );
		go.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		go.LocalPosition = new Vector3( 0f, 0f, Height );

		probe = go.AddComponent<EnvmapProbe>();
		probe.Mode = EnvmapProbe.EnvmapProbeMode.Realtime;
		probe.UpdateStrategy = EnvmapProbe.CubemapDynamicUpdate.FrameInterval;
	}

	void Refresh()
	{
		// DESTROYED rather than disabled on a car nobody is driving. The component sits in the
		// shared prefab, so every traffic car carries it; leaving sixteen switched-off EnvmapProbes
		// in the scene means sixteen more objects the renderer has to consider against a cap of 256
		// binned probes, for nothing. Building it costs one GameObject the moment a driver gets in.
		// FAILS CLOSED. This used to read `|| !Car.IsValid()`, so a car whose Car reference did not
		// resolve got a probe - and the component ships in the shared prefab, so the failure mode
		// was every traffic car in the scene rendering its own realtime cubemap. One unreadable
		// reflection on the player's car is a far cheaper mistake than twenty-four hidden ones.
		var wanted = !PlayerOnly || (Car.IsValid() && !Car.IsAiControlled);

		// Speed gate - see MaxSpeed. Hysteresis both ways so a car creeping at the threshold does
		// not rebuild the probe on every check.
		if ( wanted && MaxSpeed > 0f && Car.IsValid() )
		{
			var speed = System.Math.Abs( Car.Speed );   // MathF is not available in the sandbox
			var limit = probe.IsValid() ? MaxSpeed + SpeedMargin : MaxSpeed;
			if ( speed > limit )
				wanted = false;
		}
		if ( !wanted )
		{
			if ( probe.IsValid() )
				probe.GameObject.Destroy();

			probe = null;
			return;
		}

		Build();
		if ( !probe.IsValid() )
			return;

		var reach = Reach > 0f ? Reach : CarReach();
		probe.GameObject.LocalPosition = new Vector3( 0f, 0f, Height > 0f ? Height : CarWindowLine() );
		probe.Bounds = new BBox( new Vector3( -reach ), new Vector3( reach ) );
		probe.Priority = Priority;
		probe.Feathering = Feathering;
		probe.Resolution = Resolution;
		probe.FrameInterval = System.Math.Max( 1, FrameInterval );
		probe.MaxDistance = MaxDistance;

		probe.RenderExcludeTags = new TagSet();
		foreach ( var tag in ExcludeTags.Split( ',' ) )
		{
			var trimmed = tag.Trim();
			if ( !string.IsNullOrEmpty( trimmed ) )
				probe.RenderExcludeTags.Add( trimmed );
		}
	}

	/// <summary>Two car lengths, measured off the body renderer rather than guessed - a kei car and
	/// a muscle car want different boxes, and the whole reason the bounds are tight is that an
	/// oversized one starts lending the car's cubemap to the road.</summary>
	float CarReach()
	{
		var renderer = Components.GetInChildren<ModelRenderer>();
		var length = renderer?.Model?.Bounds.Size.x ?? 0f;
		return length > 1f ? length : 300f;
	}

	/// <summary>Window line measured off the body, for when Height is left at 0 - see HeightFraction.
	/// Uses the model's bounds MINIMUM as the base rather than the object origin, because a car's
	/// origin sits at the axle line and the body hangs below it.</summary>
	float CarWindowLine()
	{
		var renderer = Components.GetInChildren<ModelRenderer>();
		var bounds = renderer?.Model?.Bounds;
		if ( bounds is null || bounds.Value.Size.z <= 1f )
			return 30f;                                    // the old hard-coded default, as a floor

		return bounds.Value.Mins.z + bounds.Value.Size.z * HeightFraction;
	}
}
