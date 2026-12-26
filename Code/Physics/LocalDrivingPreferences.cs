using System;

/// <summary>Client preferences supplied by the game without a library dependency on game code.</summary>
public static class LocalDrivingPreferences
{
	public static bool Enabled { get; set; }
	public static bool Manual { get; set; }
	public static float Sensitivity { get; set; } = 0.5f;
	public static float Deadzone { get; set; } = 0.08f;
	public static float VerticalFov { get; set; } = 58.7f;
	public static float Shake { get; set; } = 0.6f;
	public static float NeckFxStrength { get; set; } = 1f;
	public static float ResponseScale => Math.Clamp( Sensitivity / 0.5f, 0.2f, 2f );
	public static float Steering( float input, bool controller )
	{
		if ( !controller ) return input;
		var zone = Math.Clamp( Deadzone, 0f, 0.3f );
		return MathF.Sign( input ) * Math.Clamp( (MathF.Abs( input ) - zone) / (1f - zone), 0f, 1f );
	}
}
