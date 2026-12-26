using System.Collections.Generic;
using Sandbox;

/// <summary>
/// While nitro is firing, briefly pushes the camera post-process up a notch: a touch of motion blur, a
/// stronger bloom, and a longer/brighter Light Trails accumulation - the NFS "everything smears and glows
/// when you hit the NOS" look. Everything eases in and out with the nitro so it never pops. The base
/// (no-nitro) values are captured from whatever the components are authored at, so this only ADDS on top of
/// the tuned look and cleanly restores it when nitro stops. Put this on the car alongside <see cref="Car"/>.
///
/// Motion blur is driven through <see cref="CameraMotionBlur"/>, not the engine's MotionBlur. The note
/// that used to sit here - "constant motion blur read as too strong, min scale didn't help" - was the
/// engine component being a TOGGLE rather than an intensity: measured, its Scale gives identical smear at
/// 0.2 and at 1.0, and only 0 turns it off. There was no lower setting to find. With a blur that has a
/// real strength dial, blur can be always-on at a sane level and nitro simply pushes it further, which is
/// how the old games did it.
/// </summary>
[Title( "Nitro FX" )]
[Category( "Post Processing" )]
[Icon( "bolt" )]
public sealed class NitroFX : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>How fast the effect eases toward the nitro state, 1/sec.</summary>
	[Property, Range( 1f, 20f )] public float Response { get; set; } = 8f;

	/// <summary>Motion-blur strength multiplier at full nitro (x captured base). A multiplier rather than an absolute target, matching the bloom and trail boosts - the authored always-on strength is now a real value worth building on rather than the ~0 the engine component was pinned at.</summary>
	[Property, Group( "Boost" ), Range( 1f, 4f )] public float MotionBlurBoost { get; set; } = 1.35f;

	/// <summary>Bloom strength multiplier at full nitro (×captured base).</summary>
	[Property, Group( "Boost" ), Range( 1f, 3f )] public float BloomBoost { get; set; } = 1.5f;

	/// <summary>Light Trails strength multiplier at full nitro (×captured base) - the streaks add back harder.</summary>
	[Property, Group( "Boost" ), Range( 1f, 3f )] public float TrailStrengthBoost { get; set; } = 1.6f;

	/// <summary>Light Trails half-life multiplier at full nitro (×captured base) - streaks linger longer, so they read as longer light-smear.</summary>
	[Property, Group( "Boost" ), Range( 1f, 3f )] public float TrailHalfLifeBoost { get; set; } = 1.7f;

	readonly List<CameraMotionBlur> motionBlurs = new();
	readonly List<Sandbox.Bloom> blooms = new();
	readonly List<LightTrails> trails = new();

	readonly Dictionary<CameraMotionBlur, float> baseBlurStrength = new();
	readonly Dictionary<Sandbox.Bloom, float> baseBloomStrength = new();
	readonly Dictionary<LightTrails, (float strength, float halfLife)> baseTrail = new();

	float nitro;

	protected override void OnStart() => Capture();

	/// <summary>
	/// Finds every post-process this car owns (across ALL its cameras - chase, bumper, hood - even the
	/// disabled ones) and remembers their authored values so the boost is always relative to the tuned base.
	/// </summary>
	void Capture()
	{
		motionBlurs.Clear(); blooms.Clear(); trails.Clear();
		baseBlurStrength.Clear(); baseBloomStrength.Clear(); baseTrail.Clear();

		foreach ( var mb in Components.GetAll<CameraMotionBlur>( FindMode.EverythingInSelfAndDescendants ) )
		{
			motionBlurs.Add( mb );
			baseBlurStrength[mb] = mb.Strength;
		}

		foreach ( var b in Components.GetAll<Sandbox.Bloom>( FindMode.EverythingInSelfAndDescendants ) )
		{
			blooms.Add( b );
			baseBloomStrength[b] = b.Strength;
		}

		foreach ( var t in Components.GetAll<LightTrails>( FindMode.EverythingInSelfAndDescendants ) )
		{
			trails.Add( t );
			baseTrail[t] = (t.Strength, t.HalfLife);
		}
	}

	protected override void OnUpdate()
	{
		if ( !Car.IsValid() )
			return;

		// Only the local player's nitro should drive the screen effects; an AI car's NOS shouldn't smear
		// the player's view. (Its own cameras are disabled anyway, but skip the work.)
		if ( Car.IsAiControlled )
			return;

		if ( baseTrail.Count == 0 && baseBloomStrength.Count == 0 && baseBlurStrength.Count == 0 )
			Capture();

		var target = Car.IsNitroActive ? 1f : 0f;
		nitro = MathX.Approach( nitro, target, Response * Time.Delta );

		foreach ( var mb in motionBlurs )
		{
			if ( !mb.IsValid() ) continue;
			mb.Strength = baseBlurStrength[mb] * MathX.Lerp( 1f, MotionBlurBoost, nitro );
		}

		foreach ( var b in blooms )
		{
			if ( !b.IsValid() ) continue;
			b.Strength = baseBloomStrength[b] * MathX.Lerp( 1f, BloomBoost, nitro );
		}

		foreach ( var t in trails )
		{
			if ( !t.IsValid() ) continue;
			var (s, hl) = baseTrail[t];
			t.Strength = s * MathX.Lerp( 1f, TrailStrengthBoost, nitro );
			t.HalfLife = hl * MathX.Lerp( 1f, TrailHalfLifeBoost, nitro );
		}
	}

	protected override void OnDisabled()
	{
		// Restore authored values so a disabled component doesn't leave the post-fx stuck mid-boost.
		foreach ( var mb in motionBlurs )
			if ( mb.IsValid() && baseBlurStrength.TryGetValue( mb, out var s ) ) mb.Strength = s;

		foreach ( var b in blooms )
			if ( b.IsValid() && baseBloomStrength.TryGetValue( b, out var s ) ) b.Strength = s;

		foreach ( var t in trails )
			if ( t.IsValid() && baseTrail.TryGetValue( t, out var v ) ) { t.Strength = v.strength; t.HalfLife = v.halfLife; }

		nitro = 0f;
	}
}
