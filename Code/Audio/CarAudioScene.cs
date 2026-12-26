using System;
using Sandbox;

/// <summary>
/// Something in the scene that knows what the space sounds like at a point: a hand-placed
/// <see cref="SoundZone"/>, or a generator that reads its own layout (the stage, whose road is built at
/// runtime and has no place to put a zone by hand). <see cref="CarAudioSceneSystem"/> asks every one
/// of them each frame and takes the highest priority, then the strongest.
/// </summary>
public interface ISoundSpace
{
	/// <summary>False when this source has nothing to say at <paramref name="ear"/>.</summary>
	bool Sample( Vector3 ear, out string preset, out float wet, out int priority );
}

/// <summary>
/// A place with its own acoustics: a box in the world that puts a DSP preset (the engine's own
/// room, chamber, tunnel, duct, cavern and flanger-style presets, listed by <see cref="Sound.DspNames"/>
/// and printed in the log when the buses are built) on the vehicle and world audio buses while the
/// listener is inside it.
///
/// The box is the trigger, not a collider - what matters is where the EAR is, and the ear is
/// <see cref="CarAudioEar.ListenerPosition"/>, which is the camera or the authored ear, so a chase
/// camera outside a tunnel and a cockpit camera inside it give two different answers, as they
/// should. Overlapping zones resolve by <see cref="Priority"/>, then by depth.
/// </summary>
[Title( "Sound Zone" ), Category( "Audio" ), Icon( "surround_sound" )]
public sealed class SoundZone : Component, Component.ExecuteInEditor, ISoundSpace
{
	/// <summary>DSP preset name, one of Sound.DspNames. Empty = no processing (a hole in a bigger zone).</summary>
	[Property] public string Preset { get; set; } = "tunnel.medium";

	/// <summary>Wet share at full depth, 0-1. The preset replaces nothing: the dry signal stays.</summary>
	[Property, Range( 0f, 1f )] public float Wet { get; set; } = 0.5f;

	/// <summary>Half sizes of the box in the object's own space, units.</summary>
	[Property] public Vector3 Extents { get; set; } = new( 256f, 64f, 64f );

	/// <summary>Units from the wall over which the effect fades in. Zero = a hard edge, which is audible.</summary>
	[Property, Range( 0f, 512f )] public float Fade { get; set; } = 96f;

	/// <summary>Wins over lower numbers where zones overlap.</summary>
	[Property] public int Priority { get; set; }

	/// <summary>How deep inside the box a point is, 0-1, soft towards the walls over <see cref="Fade"/>.</summary>
	public float Depth( Vector3 world )
	{
		var local = WorldTransform.PointToLocal( world );
		var fade = MathF.Max( 1f, Fade );

		// Distance to the nearest wall measured inwards; negative outside.
		var inside = MathF.Min(
			Extents.x - MathF.Abs( local.x ),
			MathF.Min( Extents.y - MathF.Abs( local.y ), Extents.z - MathF.Abs( local.z ) ) );

		return Math.Clamp( inside / fade, 0f, 1f );
	}

	public bool Sample( Vector3 ear, out string preset, out float wet, out int priority )
	{
		preset = Preset;
		priority = Priority;
		wet = Wet * Depth( ear );
		return wet > 0f;
	}

	protected override void DrawGizmos()
	{
		if ( !Gizmo.IsSelected && !Gizmo.IsHovered )
			return;

		Gizmo.Draw.Color = Color.Cyan.WithAlpha( 0.6f );
		Gizmo.Draw.LineBBox( new BBox( -Extents, Extents ) );
	}
}

/// <summary>
/// Drives the space stage of <see cref="CarAudioMixers"/> from the zones in the scene. One pass per
/// frame: find the best zone at the ear, fade the current preset out before swapping to a new one
/// (a preset change under signal is a click), and fade the new one in.
/// </summary>
public sealed class CarAudioSceneSystem : GameObjectSystem<CarAudioSceneSystem>
{
	readonly System.Collections.Generic.List<ISoundSpace> cachedSpaces = new();
	float nextSpaceScan = float.MinValue;
	string active = "";
	float wet;

	public CarAudioSceneSystem( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 0, Tick, "CarAudioScene" );
	}

	void Tick()
	{
		if ( !Scene.IsValid() || Scene.IsEditor )
			return;

		var ear = CarAudioEar.ListenerPosition( Scene );

		if ( Time.Now >= nextSpaceScan )
		{
			nextSpaceScan = Time.Now + 0.5f;
			cachedSpaces.Clear();
			foreach ( var s in Scene.GetAll<ISoundSpace>() )
				cachedSpaces.Add( s );
		}

		var found = false;
		var wantPreset = "";
		var wantWet = 0f;
		var bestPriority = int.MinValue;
		for ( int i = 0; i < cachedSpaces.Count; i++ )
		{
			var source = cachedSpaces[i];
			if ( source is Component c && ( !c.IsValid() || !c.Active ) )
				continue;

			if ( !source.Sample( ear, out var preset, out var w, out var priority ) || w <= 0f )
				continue;

			if ( !found || priority > bestPriority || ( priority == bestPriority && w > wantWet ) )
			{
				found = true;
				wantPreset = preset ?? "";
				wantWet = string.IsNullOrEmpty( wantPreset ) ? 0f : w;
				bestPriority = priority;
			}
		}

		// A different preset: run the old one down to nothing first, then switch.
		var rate = Time.Delta * 4f;
		if ( wantPreset != active && wet > 0.01f )
			wantWet = 0f;
		else if ( wantPreset != active )
			active = wantPreset;

		wet = wet < wantWet ? MathF.Min( wantWet, wet + rate ) : MathF.Max( wantWet, wet - rate );
		CarAudioMixers.SetSpace( active, wet );
	}
}
