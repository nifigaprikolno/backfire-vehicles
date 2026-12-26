using System.Linq;
using Sandbox;

/// <summary>
/// Shared HUD visibility and fade coordinator so multiple HUD panels hide/dim together on pause
/// (zeroed <see cref="Scene.TimeScale"/>) or during <see cref="RaceManager"/> grid fades.
/// </summary>
public static class HudVeil
{
	static RaceManager manager;

	/// <summary>True while the scene is frozen via <see cref="Scene.TimeScale"/>.</summary>
	public static bool IsPaused( Scene scene ) => scene.IsValid() && scene.TimeScale < 0.01f;

	/// <summary>The active race fade, 0 clear to 1 fully black. 0 when no <see cref="RaceManager"/> is present.</summary>
	public static float Fade( Scene scene )
	{
		if ( !scene.IsValid() )
			return 0f;

		if ( !manager.IsValid() )
			manager = scene.GetAllComponents<RaceManager>().FirstOrDefault();

		return manager.IsValid() ? MathX.Clamp( manager.FadeAmount, 0f, 1f ) : 0f;
	}

	/// <summary>Inline CSS opacity style for a Razor HUD root; empty when fully visible.</summary>
	public static string RootStyle( Scene scene, bool dimOnFade = true )
	{
		if ( IsPaused( scene ) )
			return "opacity: 0;";

		if ( !dimOnFade )
			return "";

		var fade = Fade( scene );
		return fade > 0.001f ? $"opacity: {(1f - fade).ToString( "0.###" )};" : "";
	}

	/// <summary>Numeric HUD opacity multiplier (0..1) matching <see cref="RootStyle"/>.</summary>
	public static float RootOpacity( Scene scene, bool dimOnFade = true )
	{
		if ( IsPaused( scene ) )
			return 0f;

		return dimOnFade ? 1f - Fade( scene ) : 1f;
	}
}
