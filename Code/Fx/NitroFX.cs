using System.Collections.Generic;
using Sandbox;

/// <summary>
/// While nitro is firing, briefly pushes the camera post-process up a notch: a stronger bloom and a
/// longer/brighter Light Trails accumulation - the NFS "everything smears and glows when you hit the
/// NOS" look. Everything eases in and out with the nitro so it never pops. The base (no-nitro) values
/// are captured from whatever the components are authored at, so this only ADDS on top of the tuned
/// look and cleanly restores it when nitro stops. Put this on the car alongside <see cref="Car"/>.
/// </summary>
[Title( "Nitro FX" )]
[Category( "Post Processing" )]
[Icon( "bolt" )]
public sealed class NitroFX : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>How fast the effect eases toward the nitro state, 1/sec.</summary>
	[Property, Range( 1f, 20f )] public float Response { get; set; } = 8f;

	/// <summary>Bloom strength multiplier at full nitro (×captured base).</summary>
	[Property, Group( "Boost" ), Range( 1f, 3f )] public float BloomBoost { get; set; } = 1.5f;

	/// <summary>Light Trails strength multiplier at full nitro (×captured base) - the streaks add back harder.</summary>
	[Property, Group( "Boost" ), Range( 1f, 3f )] public float TrailStrengthBoost { get; set; } = 1.6f;

	/// <summary>Light Trails half-life multiplier at full nitro (×captured base) - streaks linger longer, so they read as longer light-smear.</summary>
	[Property, Group( "Boost" ), Range( 1f, 3f )] public float TrailHalfLifeBoost { get; set; } = 1.7f;

	readonly List<Sandbox.Bloom> blooms = new();
	readonly List<LightTrails> trails = new();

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
		blooms.Clear(); trails.Clear();
		baseBloomStrength.Clear(); baseTrail.Clear();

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

		if ( baseTrail.Count == 0 && baseBloomStrength.Count == 0 )
			Capture();

		var target = Car.IsNitroActive ? 1f : 0f;
		nitro = MathX.Approach( nitro, target, Response * Time.Delta );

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
		foreach ( var b in blooms )
			if ( b.IsValid() && baseBloomStrength.TryGetValue( b, out var s ) ) b.Strength = s;

		foreach ( var t in trails )
			if ( t.IsValid() && baseTrail.TryGetValue( t, out var v ) ) { t.Strength = v.strength; t.HalfLife = v.halfLife; }

		nitro = 0f;
	}
}
