using System.Linq;
using Sandbox;

/// <summary>
/// Puts the point the world is HEARD from somewhere other than the point it is seen from.
///
/// THE PROBLEM THIS EXISTS FOR. A chase camera is a viewpoint, not a head. Sitting metres behind the
/// car it is a perfectly good place to watch from and a terrible place to listen from: the car you are
/// driving is far away, so it attenuates, its engine perspective crossfades to the most distant mix
/// available, and every rival, tyre and impact is heard from further back than the driver would hear
/// it. The result is a game that sounds thin in the exact view it is normally played in - and no amount
/// of turning the engine up fixes it, because the loss is in perspective and balance, not in level.
///
/// Moving the camera closer does not fix it either, and it is worth knowing why before trying: the
/// engine perspective crossfade in <see cref="CarSound"/> saturates at ChaseBalanceDistance, so once
/// the camera is past that the mix is already pinned at fully-distant and moving it anywhere in that
/// range changes nothing at all.
///
/// So the listener is separated from the camera instead. The ear rides a settable fraction of the way
/// from the car to the camera - <see cref="EarFraction"/> - which keeps some sense of watching from
/// behind without paying for it in every sound the game makes.
///
/// WHAT THIS AFFECTS. The <see cref="AudioListener"/> alongside this component moves the engine's own
/// 3D audio, so this reaches everything at once - tyres, collisions, world ambience, rivals - not just
/// the engine synth. <see cref="CarSound"/> additionally asks this class directly, via
/// <see cref="ListenerPosition"/>, because its perspective mixing reads distance itself rather than
/// going through the engine listener.
///
/// Drop it on an empty GameObject; parenting it to the car is convenient but not required, since the
/// position is written outright every frame.
/// </summary>
[Title( "Car Audio Ear" )]
[Category( "Audio" )]
[Icon( "hearing" )]
public sealed class CarAudioEar : Component
{
	/// <summary>The engine's listener. Its POSITION comes from this component; its direction stays with the camera - see <see cref="OnEnabled"/>.</summary>
	[RequireComponent] public AudioListener Listener { get; set; }

	/// <summary>
	/// The car to listen from. Left empty - which is the intended setup - the ear listens from whatever
	/// car the chase camera is currently following, so it needs no wiring and survives a car swap on its
	/// own (<see cref="Backfire"/> retargets the camera, and the ear follows the camera).
	/// </summary>
	[Property] public GameObject Car { get; set; }

	/// <summary>
	/// How far along the line from the car to the camera the ear sits. 0 is the driver's own position,
	/// 1 is the camera and reproduces the old behaviour exactly.
	///
	/// This is the one knob of taste here, and it is worth moving before touching anything in
	/// <see cref="CarSound"/>: it shifts every distance that component measures at once, so retuning the
	/// perspective thresholds first only to change this afterwards means doing the work twice. At the
	/// default chase framing 0.35 puts the ear a little outside the cabin - close enough to keep the
	/// engine present, far enough back that the chase mix is still recognisably a chase mix.
	/// </summary>
	[Property, Range( 0f, 1f )] public float EarFraction { get; set; } = 0.35f;

	static CarAudioEar current;
	static Scene lastSearchScene;
	static float lastSearchTime = float.MinValue;

	protected override void OnEnabled()
	{
		current = this;
		lastSearchScene = Scene;

		// Added explicitly rather than trusting [RequireComponent] to fire, because this component is
		// also addable from code and a missing listener fails HALF-silently: the
		// perspective mixing in CarSound would move to the ear while the engine's own 3D audio stayed
		// on the camera, which is a worse state than either end of the change.
		Listener ??= GameObject.GetOrAddComponent<AudioListener>();

		// Position from the ear, DIRECTION from the camera. Panning has to stay welded to the picture:
		// a sound on the left of the screen must be heard on the left, and orienting by the ear's own
		// transform would break that the moment the two disagree.
		if ( Listener.IsValid() )
			Listener.UseCameraDirection = true;
	}

	protected override void OnDisabled()
	{
		if ( current == this )
			current = null;
	}

	/// <summary>
	/// Placed in OnPreRender so it reads the camera AFTER the chase logic has moved it for this frame.
	/// Component order within the hook is not guaranteed, so in the worst case the ear trails the camera
	/// by a single frame - which at audio rates is inaudible, and far cheaper than coupling this
	/// directly to the camera component.
	/// </summary>
	protected override void OnPreRender()
	{
		var car = ResolveCar();
		if ( !car.IsValid() )
			return;

		var camera = Scene.Camera;
		if ( !camera.IsValid() )
		{
			WorldPosition = car.WorldPosition;
			return;
		}

		WorldPosition = Vector3.Lerp( car.WorldPosition, camera.WorldPosition, MathX.Clamp( EarFraction, 0f, 1f ) );
		WorldRotation = camera.WorldRotation;
	}

	CarCamera chase;

	/// <summary>
	/// Which car the world is being heard from.
	///
	/// The chase camera's own Target is asked first, and asked EVERY frame rather than cached, because
	/// that is the one piece of state that already tracks which car the player is in - it is what
	/// <see cref="Backfire"/> rewrites when a car is swapped. Following it means a swap needs no
	/// notification, no event and no re-wiring here.
	///
	/// There is deliberately no "nearest car" fallback: in traffic the nearest car is routinely not the
	/// player's, and an ear that occasionally listens from a passing bus is worse than one that falls
	/// back to the camera.
	/// </summary>
	GameObject ResolveCar()
	{
		if ( Car.IsValid() )
			return Car;

		if ( !chase.IsValid() )
			chase = Scene.GetAllComponents<CarCamera>().FirstOrDefault( c => c.Active );

		if ( chase.IsValid() && chase.Target.IsValid() )
			return chase.Target;

		return Scene.GetAllComponents<Car>().FirstOrDefault( c => c.IsPlayerControlled && !c.IsAiControlled )?.GameObject;
	}

	/// <summary>
	/// Where the world is being heard from: the active ear, or the camera when there is none.
	///
	/// The fallback is what makes this safe to call from <see cref="CarSound"/> unconditionally - a
	/// scene with no ear in it behaves exactly as it did before this component existed.
	///
	/// The static is re-acquired lazily rather than only on enable, because statics do not survive a
	/// hotload and this is called every frame by every audible car; the once-per-frame guard keeps a
	/// scene search from running per car when there genuinely is no ear.
	/// </summary>
	public static Vector3 ListenerPosition( Scene scene )
	{
		if ( !scene.IsValid() )
			return Vector3.Zero;

		var ear = EnsureEar( scene );

		if ( ear.IsValid() )
			return ear.WorldPosition;

		return scene.Camera.IsValid() ? scene.Camera.WorldPosition : Vector3.Zero;
	}

	/// <summary>
	/// Finds the scene's ear. F5 (S&amp;Pace): it no longer CREATES one - a car that needs no ear must not grow an
	/// "Audio Ear" object (and a second AudioListener) at runtime. An ear authored in the scene is still found and
	/// used; without one, <see cref="ListenerPosition"/> falls back to the camera.
	/// </summary>
	static CarAudioEar EnsureEar( Scene scene )
	{
		if ( current.IsValid() && current.Scene == scene )
			return current;

		// Called by every audible car every frame; throttle scene-wide miss scans to once per second per scene.
		if ( ReferenceEquals( scene, lastSearchScene ) && Time.Now - lastSearchTime < 1.0f )
			return null;

		lastSearchScene = scene;
		lastSearchTime = Time.Now;

		current = scene.GetAllComponents<CarAudioEar>().FirstOrDefault();
		return current;
	}

	/// <summary>Whether an ear is actually driving the listener - for diagnostics that want to say which mode the audio is in rather than guess.</summary>
	public static bool HasEar => current.IsValid();
}
