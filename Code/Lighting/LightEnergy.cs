using System;
using Sandbox;

/// <summary>
/// What a light actually emits in the engine's light model since 26.10.27: <c>LightColor</c> is only a TINT now, multiplied by
/// <c>Intensity</c> and by the colour of a blackbody at <c>Temperature</c> (6500 K neutral). Code that read LightColor as
/// "the light" reads this instead. The engine's own fit (Light.TemperatureColor) is not public, so the same kind of fit is
/// here.
/// </summary>
public static class LightEnergy
{
	/// <summary>The engine's neutral white: a light at this temperature shows its tint unchanged.</summary>
	public const float NeutralKelvin = 6500f;

	/// <summary>Tint x temperature x intensity: the light's colour and energy, linear.</summary>
	public static Color Radiance( Light light )
	{
		if ( !light.IsValid() )
			return Color.Black;

		var tint = light.LightColor;
		var k = KelvinColor( light.Temperature );
		return new Color( tint.r * k.r, tint.g * k.g, tint.b * k.b ) * light.Intensity;
	}

	/// <summary>The RGB of a blackbody at a temperature, linear, normalised so 6500 K is white.</summary>
	public static Color KelvinColor( float kelvin )
	{
		if ( MathF.Abs( kelvin - NeutralKelvin ) < 1f )
			return Color.White;

		var c = BlackbodySrgb( kelvin );
		var w = BlackbodySrgb( NeutralKelvin );
		return new Color( Linear( c.r ) / Linear( w.r ), Linear( c.g ) / Linear( w.g ), Linear( c.b ) / Linear( w.b ) );
	}

	/// <summary>Tanner Helland's fit of the blackbody locus, sRGB 0..1, valid 1000-40000 K.</summary>
	static Color BlackbodySrgb( float kelvin )
	{
		var t = Math.Clamp( kelvin, 1000f, 40000f ) / 100f;

		float r = t <= 66f ? 1f : Math.Clamp( 329.698727446f * MathF.Pow( t - 60f, -0.1332047592f ) / 255f, 0f, 1f );
		float g = t <= 66f
			? Math.Clamp( (99.4708025861f * MathF.Log( t ) - 161.1195681661f) / 255f, 0f, 1f )
			: Math.Clamp( 288.1221695283f * MathF.Pow( t - 60f, -0.0755148492f ) / 255f, 0f, 1f );
		float b = t >= 66f ? 1f : t <= 19f ? 0f : Math.Clamp( (138.5177312231f * MathF.Log( t - 10f ) - 305.0447927307f) / 255f, 0f, 1f );
		return new Color( r, g, b );
	}

	static float Linear( float s ) => s <= 0.04045f ? s / 12.92f : MathF.Pow( (s + 0.055f) / 1.055f, 2.4f );
}
