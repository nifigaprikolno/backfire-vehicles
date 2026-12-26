using Sandbox;

/// <summary>
/// A tunable min/max band offered by an installed part (e.g. the ride-height range a
/// suspension tier allows). <see cref="CarTuning"/> clamps/interpolates its sliders
/// through these rather than letting a slider exceed what the installed part supports.
/// </summary>
public readonly struct PartRange
{
	public float Min { get; }
	public float Max { get; }

	public PartRange( float min, float max )
	{
		Min = min;
		Max = max;
	}

	/// <summary>Clamps an absolute value (e.g. a PSI figure) into this range.</summary>
	public float Clamp( float value ) => MathX.Clamp( value, Min, Max );

	/// <summary>Maps a 0-1 slider fraction onto this range.</summary>
	public float Lerp( float fraction ) => MathX.Lerp( Min, Max, fraction, true );

	public static implicit operator PartRange( (float min, float max) t ) => new( t.min, t.max );
}
