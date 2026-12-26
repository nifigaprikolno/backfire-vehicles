using System;
using Sandbox;
using Sandbox.Audio;

/// <summary>
/// The game's own audio bus tree, and the one place a level can be changed for a whole family of
/// sounds.
///
/// WHY THIS EXISTS. Every sound in the project used to land on the engine's default mixer, so
/// "turn the cars down" meant finding every handle, and there was nowhere to put a processor, a
/// duck or a volume slider. A bus tree gives one handle per family:
///
///   Master
///     └ Game            the game's own root - the honest place for a master volume slider
///         └ Vehicle     everything a car makes: tyres, scrapes, wind, impacts, gearbox
///             └ Engine  the engine voices themselves (synth front, synth exhaust, sampled loops)
///
/// Engine sits under Vehicle rather than beside it so pulling the car fader down moves the engine
/// too - a bus that escapes its parent's fader is a bus nobody remembers to set.
///
/// Built in code rather than as an asset: there is no mixer asset in the project, the tree is four
/// nodes, and creating it lazily means it exists in the editor, in Play and in a packaged build
/// without a scene reference to lose. <see cref="Mixer.FindMixerByName(string)"/> is the guard
/// against a second Play session building a second tree - the mixer list lives in the engine, not
/// in this static, so the statics dying on a hotload is harmless.
/// </summary>
public static class CarAudioMixers
{
	const string GameBusName = "Game";
	const string VehicleBusName = "Vehicle";
	const string EngineBusName = "Engine";
	const string WorldBusName = "World";

	static Scene owner;
	static Mixer game;
	static Mixer vehicle;
	static Mixer engine;
	static Mixer world;
	static LowPassProcessor worldLowpass;
	static DspProcessor vehicleSpace;
	static DspProcessor worldSpace;

	/// <summary>
	/// Weather, water and other beds that are the place rather than the car. A sibling of Vehicle,
	/// not a child, so the player's cabin can muffle the world without touching the engine voices
	/// and a tunnel can reverberate the two families independently.
	/// </summary>
	public static Mixer World { get { EnsureTree(); return world; } }

	/// <summary>The game's root bus. Everything the game plays should be routed under this.</summary>
	public static Mixer Game { get { EnsureTree(); return game; } }

	/// <summary>Everything a car makes.</summary>
	public static Mixer Vehicle { get { EnsureTree(); return vehicle; } }

	/// <summary>The engine voices - the one family the player will want on its own fader.</summary>
	public static Mixer Engine { get { EnsureTree(); return engine; } }

	/// <summary>One line describing where sounds are actually going - for the log, not for the UI.</summary>
	public static string Describe()
	{
		if ( Mixer.Master is null )
			return "no master mixer - sounds fall back to the default bus";

		return "Master > Game > Vehicle > Engine, volumes "
			+ Fmt( game ) + " / " + Fmt( vehicle ) + " / " + Fmt( engine );
	}

	static string Fmt( Mixer m )
		=> m is null ? "missing" : ( m.Volume.ToString( "F2" ) + ( m.Mute ? " muted" : "" ) );

	/// <summary>
	/// Rebuilds when the scene changes. A hotload wipes these statics anyway; this path is for the
	/// case where the process and the audio system outlive the scene, which is every stop/start.
	/// </summary>
	static void EnsureTree()
	{
		var scene = Sandbox.Game.ActiveScene;
		bool hasBuses = game is not null && vehicle is not null && engine is not null && world is not null;
		if ( hasBuses && owner == scene )
			return;

		// While a live Play scene owns the global bus tree, background Editor scene ticks
		// (or transient null ActiveScene) must not hijack owner and tear down the live buses.
		if ( hasBuses && owner.IsValid() && !owner.IsEditor && ( scene is null || scene.IsEditor ) )
			return;

		owner = scene;

		// Adopt the live Game bus (from Mixer.config / Mixer.Default) instead of destroying it:
		// destroying "Game" tears down Mixer.Default and breaks buses defined in Mixer.config.
		game = Mixer.FindMixerByName( GameBusName ) ?? Mixer.Default ?? Make( Mixer.Master, GameBusName );
		vehicle = AdoptOrMake( game, VehicleBusName );
		engine = AdoptOrMake( vehicle, EngineBusName );
		world = AdoptOrMake( game, WorldBusName );

		// THE ENGINE BUS CUTS ITS OWN HISS; THE WORLD BUS CARRIES THE CABIN MUFFLE.
		// Reuse processors already configured in Mixer.config instead of stacking duplicates.
		engineLowpass = FindOrAddLowPass( engine, EngineLowPassHz, resetFrequency: false );
		worldLowpass = FindOrAddLowPass( world, OpenAirHz, resetFrequency: true );

		// The space stage: one DSP processor per family, silent until a SoundZone asks for a room.
		// Mix is the wet share, so a zone fades in rather than switching.
		vehicleSpace = FindOrAddSpace( vehicle );
		worldSpace = FindOrAddSpace( world );
		LogDspNames();

		Log.Info( "[CarAudioMixers] " + Describe() );
	}

	static Mixer AdoptOrMake( Mixer parent, string name )
	{
		if ( parent is null )
			return null;

		foreach ( var child in parent.GetChildren() )
		{
			if ( string.Equals( child.Name, name, StringComparison.OrdinalIgnoreCase ) )
				return child;
		}

		// Clean up a detached bus with the same name if one lingered from a previous session.
		var stale = Mixer.FindMixerByName( name );
		if ( stale is not null && stale != Mixer.Master && stale != Mixer.Default )
			stale.Destroy();

		return Make( parent, name );
	}

	/// <summary>
	/// Creates one node and writes the settings that are cheap to get wrong. The simulation
	/// switches are the defaults, written out because they are also the knobs that would explain a
	/// whole family of sounds going flat or directionless one day.
	/// </summary>
	static Mixer Make( Mixer parent, string name )
	{
		if ( parent is null )
			return null;

		var mixer = parent.AddChild();
		if ( mixer is null )
			return null;

		mixer.Name = name;
		mixer.Volume = 1f;

		// Occlusion and air absorption stay ON for the tree: other cars' engines and every world
		// sound must still be occluded by the world. The car you are inside is exempted per voice
		// in CarSound, not by a bus, because that exception is about one car, not one sound.
		mixer.Spatializing = 1f;
		mixer.DistanceAttenuation = 1f;
		mixer.Occlusion = 1f;
		mixer.AirAbsorption = 1f;

		return mixer;
	}

	static LowPassProcessor FindOrAddLowPass( Mixer bus, float defaultHz, bool resetFrequency )
	{
		if ( bus is null )
			return null;

		foreach ( var p in bus.GetProcessors() )
		{
			if ( p is LowPassProcessor existing )
			{
				if ( resetFrequency )
					existing.Frequency = defaultHz;
				return existing;
			}
		}

		var lowpass = new LowPassProcessor { Frequency = defaultHz, Resonance = 0.707f };
		bus.AddProcessor( lowpass );
		return lowpass;
	}

	static DspProcessor FindOrAddSpace( Mixer bus )
	{
		if ( bus is null )
			return null;

		foreach ( var p in bus.GetProcessors() )
		{
			if ( p is DspProcessor existing )
			{
				existing.Mix = 0f;
				existing.Enabled = false;
				return existing;
			}
		}

		var space = new DspProcessor { Mix = 0f, Enabled = false };
		bus.AddProcessor( space );
		return space;
	}

	/// <summary>World lowpass with the player outside, Hz - above hearing for the weather, i.e. open.</summary>
	public const float OpenAirHz = 18000f;

	/// <summary>World lowpass with the player fully inside the cabin, Hz.</summary>
	public const float CabinWorldHz = 3200f;

	/// <summary>Default world bus volume multiplier when fully inside the cabin (keeps rain/water audible behind glass, never zero).</summary>
	public const float CabinWorldVolume = 0.72f;

	/// <summary>
	/// Muffles the world bus by how much the listener is inside a car, 0-1. Called by the car the
	/// player is in; the bus is shared, so one caller is the correct number of callers.
	/// </summary>
	public static void SetCabin( float amount, float worldGain = CabinWorldVolume )
	{
		var t = float.IsFinite( amount ) ? MathX.Clamp( amount, 0f, 1f ) : 0f;
		var g = float.IsFinite( worldGain ) ? Math.Clamp( worldGain, 0.15f, 1f ) : CabinWorldVolume;

		if ( worldLowpass is not null )
		{
			// Exponential interpolation: frequency is perceived in octaves, a linear blend would spend
			// nearly all the audible change in the first few percent.
			worldLowpass.Frequency = OpenAirHz * MathF.Pow( CabinWorldHz / OpenAirHz, t );
		}

		if ( world is not null )
			world.Volume = MathX.Lerp( 1f, g, t );
	}

	/// <summary>
	/// Puts a space on the vehicle and world families: a DSP preset by name (the list is in
	/// <see cref="Sound.DspNames"/>) at a wet share 0-1. Returns false when the name is unknown.
	/// </summary>
	public static bool SetSpace( string preset, float wet )
	{
		EnsureTree();
		if ( vehicleSpace is null || worldSpace is null )
			return false;

		wet = MathX.Clamp( wet, 0f, 1f );
		if ( wet > 0.001f && !string.IsNullOrEmpty( preset ) )
		{
			DspPresetHandle handle = preset;
			if ( vehicleSpace.Effect != handle )
			{
				vehicleSpace.Effect = handle;
				worldSpace.Effect = handle;
			}
		}

		vehicleSpace.Mix = worldSpace.Mix = wet;
		vehicleSpace.Enabled = worldSpace.Enabled = wet > 0.001f;
		return true;
	}

	/// <summary>The preset currently loaded in the space stage, for a diagnostic.</summary>
	public static string CurrentSpace => vehicleSpace?.Effect.ToString() ?? "";

	static bool dspNamesLogged;

	static void LogDspNames()
	{
		if ( dspNamesLogged )
			return;
		dspNamesLogged = true;
		try
		{
			Log.Info( "[CarAudioMixers] DSP presets available for SoundZone: " + string.Join( ", ", Sound.DspNames ) );
		}
		catch ( System.Exception e )
		{
			Log.Warning( "[CarAudioMixers] could not list DSP presets: " + e.Message );
		}
	}

	/// <summary>
	/// Cutoff of the engine bus's lowpass, Hz. Above this the take is hiss rather than engine.
	///
	/// Read off the recording, not chosen by ear: above 2.5 kHz there is 3% of the energy in a
	/// 10-second engine take, and it is the layer that is audible between firing events. 4.8 kHz
	/// keeps the upper edge of the intake and the turbo whistle and removes the tape layer.
	/// </summary>
	public const float EngineLowPassHz = 4800f;

	static LowPassProcessor engineLowpass;

	/// <summary>The engine bus's hiss filter, for a diagnostic to read back its cutoff.</summary>
	public static float EngineLowPassCutoff => engineLowpass?.Frequency ?? 0f;
}
