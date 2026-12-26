using System;
using Sandbox;

/// <summary>
/// One car's procedural engine, from the synth to a positioned voice in the scene.
///
/// Owns the <see cref="SoundStream"/> and the feeding discipline around it, which is where a
/// streamed voice normally goes wrong in one of two ways: fed too little it underruns and clicks,
/// fed too much it accumulates latency without bound until the engine is heard a second after the
/// car does it. So the queue is held at a target depth - never topped up past it, never allowed to
/// drain - and the stream is reopened if the engine drops it (which it does on scene reload and on
/// an audio device change).
/// </summary>
public sealed class EngineVoice
{
	readonly int sampleRate;
	readonly int frameSamples;
	readonly int targetQueue;

	CarEngineSynth synth;
	SoundStream stream;
	SoundHandle handle;
	short[] scratch;

	public EngineVoice( int sampleRate, float bufferedFrames = 3f )
	{
		this.sampleRate = Math.Clamp( sampleRate, 8000, 48000 );
		frameSamples = Math.Max( 64, this.sampleRate / 60 );
		targetQueue = frameSamples * Math.Max( 1, (int)MathF.Ceiling( bufferedFrames ) );
	}

	public bool IsOpen => stream is not null && handle.IsValid();

	/// <summary>Times the queue ran dry - a click each. Surfaced in the debug menu; should stay at zero.</summary>
	public int Underruns { get; private set; }

	/// <summary>Peak level of the last generated buffer, 0-1. Proves the voice is producing signal without anyone having to listen.</summary>
	public float Level => synth?.LastPeak ?? 0f;

	public void Open( EngineSynthSettings settings, GameObject parent, float volume, float distance, Vector3 sourceOffset = default )
	{
		Close();

		synth = new CarEngineSynth( sampleRate, settings );
		stream = new SoundStream( sampleRate );

		// Prefill with silence. Without it the very first frame is an underrun by definition - the
		// generator cannot have produced anything yet.
		stream.WriteData( new short[targetQueue].AsSpan() );

		handle = stream.Play();
		if ( !handle.IsValid() )
		{
			Close();
			return;
		}

		handle.Volume = volume;
		handle.SpacialBlend = 1f;
		handle.ListenLocal = false;
		handle.DistanceAttenuation = true;
		handle.Distance = distance;
		handle.OcclusionEnabled = true;
		handle.AirAbsorption = true;

		// Parented rather than position-written per frame: the engine then moves the voice with the
		// car at its own rate instead of ours, which matters for a fast car at a low frame rate.
		//
		// The offset matters as much as the parent. A voice with no local transform sits at the
		// car's ORIGIN, which is the middle of the floorpan - so both the "engine" and the
		// "exhaust" came out of the same point inside the bodyshell, and from outside the car they
		// were the same source. The engine lives in the front, the pipe is at the back, and the
		// distance between them is what makes the car read as a car in a chase view.
		if ( parent.IsValid() )
		{
			handle.Parent = parent;
			handle.FollowParent = true;
			handle.LocalTransform = new Transform( sourceOffset );
		}
	}

	public void Close()
	{
		handle?.Stop( 0f );
		handle = null;
		stream?.Dispose();
		stream = null;
		synth = null;
	}

	public void SetVolume( float v )
	{
		if ( handle.IsValid() )
			handle.Volume = v;
	}

	/// <summary>
	/// How point-like the voice is, 0 = everywhere, 1 = a point in space.
	///
	/// Full 3D is wrong for an engine you are sitting on top of. Panning laws assume a point source,
	/// and a point a metre to your left is panned hard left - so at close range the engine slams from
	/// side to side as the camera turns, which is the "squashed into the panorama" effect. A real
	/// engine at that distance is a large source radiating through a body that surrounds you, and it
	/// arrives from everywhere at once. Distant cars still want full 3D, because there the direction
	/// is the information.
	/// </summary>
	public void SetSpatial( float blend )
	{
		if ( handle.IsValid() )
			handle.SpacialBlend = Math.Clamp( blend, 0f, 1f );
	}

	/// <summary>
	/// Whether this voice gets quieter with distance.
	///
	/// Off for the car being driven. Distance attenuation answers "how far away is that car", which
	/// is the wrong question for your own: you are in it, and picking a camera is not moving away
	/// from it. With it on, a chase camera six metres back is several times quieter than a bonnet
	/// camera one metre out, so switching view changes how loud your engine is - and that is heard
	/// as the chase view simply being weak.
	/// </summary>
	public void SetDistanceAttenuation( bool on )
	{
		if ( !handle.IsValid() )
			return;

		handle.DistanceAttenuation = on;
		handle.AirAbsorption = on;
	}

	public void SetPaused( bool paused )
	{
		if ( handle.IsValid() )
			handle.Paused = paused;
	}

	/// <summary>
	/// Whether world geometry may occlude this voice.
	///
	/// Off for the car you are in. Its body is not an obstacle between you and its own engine -
	/// it is the thing the engine is bolted into - but the occlusion trace does not know that: from
	/// the chase camera it goes straight through the rear panel, and the result is a car whose own
	/// engine is muffled by its own shell, with the amount wandering as the body moves relative to
	/// the ear.
	/// </summary>
	public void SetOcclusion( bool on )
	{
		if ( handle.IsValid() )
			handle.OcclusionEnabled = on;
	}

	/// <summary>Assigns the mixer bus this voice feeds. Null leaves it on the default.</summary>
	public void SetMixer( Sandbox.Audio.Mixer mixer )
	{
		if ( mixer is not null && handle.IsValid() )
			handle.TargetMixer = mixer;
	}

	/// <summary>
	/// Generates and queues however much audio is needed to hold the target depth. Returns false if
	/// the stream died and could not be used - the caller reopens.
	/// </summary>
	public bool Feed( in EngineState state )
	{
		if ( stream is null || synth is null )
			return false;

		if ( !handle.IsValid() )
			return false;

		var queued = stream.QueuedSampleCount;
		if ( queued <= 0 )
			Underruns++;

		var want = targetQueue - queued;
		if ( want <= 0 )
			return true;

		// Never write more than the stream will take in one go.
		var max = stream.MaxWriteSampleCount;
		if ( max > 0 && want > max )
			want = max;

		if ( scratch is null || scratch.Length < want )
			scratch = new short[Math.Max( want, frameSamples * 8 )];

		var span = scratch.AsSpan( 0, want );
		synth.Generate( span, state );
		stream.WriteData( span );
		return true;
	}
}
