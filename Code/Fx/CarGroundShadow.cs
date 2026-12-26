using System;
using Sandbox;

/// <summary>
/// Soft dark blobs projected on the road under the car - one for the body and one under each of the
/// four wheels - each darkening as its own part of the car settles toward the ground. Put it on the car GameObject next
/// to <see cref="Car"/>.
///
/// Why this exists rather than leaning on SSAO: measured, the scene's entire ambient term is the sky at
/// 0.06-0.09 against floodlights at 76-105 and megalights at 2400 - roughly 1000:1. SSAO only ever
/// modulates that ambient, so at night it has essentially nothing to darken and the car reads as floating
/// above the tarmac. Shadow maps do land under the car, but only from whichever lamp is currently casting;
/// between lamps there is nothing at all.
///
/// A contact blob has neither problem: it needs no ambient to remove, and it does not blink out between
/// lamps. It is a cheat - the cheat every racing game uses - but it is driven by the real suspension state
/// rather than pinned at a constant.
///
/// Five blobs rather than one because they move independently: brake hard and the front pair darkens
/// while the rear lifts, and a wheel dropping into a dip takes its own patch with it. That is the whole
/// point of tying this to the suspension instead of stamping one sticker under the car.
/// </summary>
[Title( "Car Ground Shadow" )]
[Category( "Physics" )]
[Icon( "gradient" )]
// NOT ExecuteInEditor. It was, and that was worse than useless: neither OnUpdate nor OnPreRender
// actually fires for this component outside play - verified by moving SurfaceOffset from 1.5 to 40 and
// watching the blob not shift by a single unit - so all the editor ever showed was leftover holders
// frozen wherever the last play session left them, sitting in the middle of the body. Drawing nothing
// is honest; drawing something stale sends you hunting a bug that only exists in the editor.
public sealed class CarGroundShadow : Component
{
	[RequireComponent] public Car Car { get; set; }

	/// <summary>
	/// Body blob size in world units (width, length) at normal ride height.
	///
	/// Sized to the CHASSIS, not the body shell. It was the shell before - straight off the body collider,
	/// 146 x 64 - but the overhangs that make up the difference are the bumpers and the arches, and those
	/// sit high and well away from the road. What is actually close enough to the tarmac to darken it is
	/// the floor pan between the wheels.
	///
	/// Both figures come from the car's own geometry rather than being judged by eye:
	///   length = the wheelbase, FrontAxle.PositionForward - RearAxle.PositionForward = 46.9 - (-46.5) = 93.4
	///   width  = sill to sill, i.e. the track less a tire width, 52.91 - 8 = 45
	///
	/// Then divided by the VISIBLE fraction of the sprite - which for car_shadow_g is 0.625 of the frame on
	/// both axes, the alpha-0.05 contour. Width is carried a third past the bare chassis - 45 x 1.33 = 60 -
	/// so the blob reaches out under the sills instead of stopping at the floor pan, and a little further
	/// again because it was asked to read wider: 89 / 0.625 = 143, 103 / 0.625 = 165.
	///
	/// The contour to divide by is 0.05 and not 0.5 BECAUSE OF the AlphaCutoff fix in CreateBlob. While the
	/// engine was clipping at half alpha, the alpha-0.5 contour was the literal edge of the sprite and was
	/// the right thing to size against; with the clip gone the whole fade draws, and sizing against 0.5
	/// would put a blob half again too big on the road.
	///
	/// The sprite being wider than the chassis it stands for is the POINT, not waste: the fade occupies
	/// everything outside the flat core, so there is no radius at which it stops and therefore no edge to
	/// read as hard.
	/// </summary>
	[Property, Group( "Shape" )] public Vector2 BodySize { get; set; } = new( 143f, 165f );

	/// <summary>
	/// Size of the blob under ONE wheel (width, length).
	///
	/// Was a single slab per axle spanning the whole track. That was wrong in a way that only shows on
	/// screen: its dark core landed in the middle of the axle, between the wheels, where nothing is
	/// touching the road - so the darkening appeared where the car is emptiest. Four separate patches put
	/// it under the tires, which is where the contact actually is. Sized a little past the contact patch
	/// Anchored to the tire: 8 wide, 22.6 in diameter.
	///
	/// The falloff is ELLIPTICAL, not a rounded rectangle. A rounded rect still has corners - filleted ones
	/// - and they were the hard bits; an ellipse has none at any radius, so corner softness stops being a
	/// tuning problem and becomes a property of the shape. The fade is stretched fore and aft (0.95 against
	/// 0.62 across), so the patch dissolves along the car rather than ending.
	///
	/// The one deliberate edge left is the OUTBOARD wall, at 0.27 of the sprite. It exists so the cut-off
	/// hides under the tyre instead of poking out beside it, which is what was visible on screen. Its band
	/// is 0.11 wide - eased from a 0.06 step, but still far shorter than the 0.43 falloff around it, which
	/// is what keeps it reading as a deliberate edge rather than as another soft side.
	///
	/// The sprite is larger than the patch it draws because most of it is fade, not waste - but far less so
	/// than it was. It had been sized against the alpha-0.5 contour of the texture, because with the engine's
	/// default AlphaCutoff that contour WAS the edge (see CreateBlob). With the cutoff off, the visible edge
	/// is the alpha-0.05 contour instead, which sits 1.71x further out across and 1.95x further fore and aft
	/// - so the sprite shrinks by exactly that to keep the patch on screen the size it already was.
	/// </summary>
	[Property, Group( "Shape" )] public Vector2 WheelSize { get; set; } = new( 23f, 35f );

	/// <summary>How far above the road the blobs are drawn. Enough to clear z-fighting, small enough not to look detached.</summary>
	[Property, Group( "Shape" )] public float SurfaceOffset { get; set; } = 1.5f;

	/// <summary>Darkness of the body blob when the car is fully settled. 1 is black.</summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float BodyDarkness { get; set; } = 0.55f;

	/// <summary>Darkness of each wheel blob. Higher than the body's - the tires actually touch, so that contact is the hard one.</summary>
	[Property, Group( "Look" ), Range( 0f, 1f )] public float WheelDarkness { get; set; } = 0.78f;

	/// <summary>
	/// Floor height (units) at which a blob has faded out completely. A real contact shadow loses contrast
	/// as the occluder lifts, so this doubles as the airborne fade: drive off a crest and the shadows thin
	/// out by themselves instead of following the car through the air at full strength.
	/// </summary>
	[Property, Group( "Look" )] public float FadeHeight { get; set; } = 90f;

	/// <summary>How much a blob spreads at <see cref="FadeHeight"/>, as a fraction of its size. Light spreading past a rising occluder widens its penumbra; a fixed size reads as a sticker. Kept modest - at 0.55 the sprite grew enough for its own outline to become visible while airborne.</summary>
	[Property, Group( "Look" ), Range( 0f, 1.5f )] public float SpreadWithHeight { get; set; } = 0.2f;

	/// <summary>
	/// How sharply a blob fades as its part of the car lifts. Applied as (1 - height/FadeHeight) raised to
	/// this power.
	///
	/// Was fixed at 2. A real contact shadow loses contrast faster than its penumbra grows, and at 2 the
	/// blob was still substantial well into a jump - long enough for the spread to blow it up and show its
	/// own rectangular outline. 3.5 pulls it out of the air quickly and leaves the ground contact alone.
	/// </summary>
	/// <summary>
	/// Height (units) at which a WHEEL blob has faded out completely - far shorter than the body's.
	///
	/// A wheel patch stands for a tire's contact with the road, and in the air there is no contact. Sharing
	/// the body's 90 meant the wheel patches outlived the body blob during a jump and separated out into
	/// two distinct pools either side of it, so the shadow read as an assembly of sprites rather than one
	/// soft mass. At 30 they are gone within about a wheel diameter of lift, which is roughly where the
	/// contact they represent stops being believable.
	/// </summary>
	[Property, Group( "Look" )] public float WheelFadeHeight { get; set; } = 30f;

	[Property, Group( "Look" ), Range( 1f, 6f )] public float AirborneFalloff { get; set; } = 3.5f;

	/// <summary>Softens where a blob meets the road, hiding the seam on curbs and banking.</summary>
	[Property, Group( "Look" )] public float DepthFeather { get; set; } = 4f;

	/// <summary>
	/// Texture for the BODY blob. Black, with the shape carried entirely in alpha.
	///
	/// A superellipse (exponent 5) rather than a rounded rectangle, so it reads rectangular without a
	/// rounded rect's filleted corners, around a flat core that keeps the darkening under the car even
	/// instead of concentrating it at one dark point.
	///
	/// Replaces car_shadow_f, which never fell below alpha 0.25 at the top and bottom of its own frame -
	/// its fade ran out of room and the frame chopped it. That was invisible while the engine's 0.5 alpha
	/// cutoff hid everything below half alpha, and would have become a hard rectangle the moment the cutoff
	/// came off. This one reaches exactly 0 inside the frame on every axis.
	/// </summary>
	[Property, Group( "Look" )] public string ShadowTexture { get; set; } = "textures/fx/car_shadow_g.png";

	/// <summary>
	/// Texture for the four WHEEL blobs. Separate from the body's on purpose.
	///
	/// The body texture is a rounded slab: its core fills most of the frame and the whole fade happens in
	/// the last third. Stretched down onto a 20-unit wheel patch that reads as a hard disc switching on and
	/// off. This one has no flat core at all - it falls from the centre outward across the entire radius -
	/// so the darkening under a tire arrives gradually. The cost is that the sprite has to be roughly twice
	/// the size of the part you can see, which is why WheelSize looks large next to the contact patch.
	/// </summary>
	[Property, Group( "Look" )] public string WheelShadowTexture { get; set; } = "textures/fx/wheel_shadow_e.png";

	/// <summary>How quickly a blob follows changes in height and ground angle, per second. Stops it snapping as a wheel crosses a curb.</summary>
	[Property, Group( "Advanced" )] public float FollowRate { get; set; } = 14f;

	/// <summary>
	/// Which pair of wheel sprites gets mirrored so the texture's hard edge faces OUTBOARD.
	///
	/// Which way round this needs to be depends on how the sprite's local axes fall out of the flat-on-the
	/// -ground rotation, and that is easier to flip once and look at than to reason about. It WAS false,
	/// and that put the hard cut-off on the inboard side of each wheel - the opposite of what it is for.
	/// </summary>
	[Property, Group( "Advanced" )] public bool MirrorLeftWheels { get; set; } = true;


	sealed class Blob
	{
		public GameObject Holder;
		public SpriteRenderer Sprite;
		public float Height;
		public Vector3 Normal = Vector3.Up;
	}

	Blob body, wFL, wFR, wRL, wRR;

	protected override void OnEnabled()
	{
		body = CreateBlob( "ground shadow body", ShadowTexture );
		wFL = CreateBlob( "ground shadow FL", WheelShadowTexture, MirrorLeftWheels );
		wFR = CreateBlob( "ground shadow FR", WheelShadowTexture, !MirrorLeftWheels );
		wRL = CreateBlob( "ground shadow RL", WheelShadowTexture, MirrorLeftWheels );
		wRR = CreateBlob( "ground shadow RR", WheelShadowTexture, !MirrorLeftWheels );
	}

	protected override void OnDisabled()
	{
		body?.Holder?.Destroy();
		wFL?.Holder?.Destroy();
		wFR?.Holder?.Destroy();
		wRL?.Holder?.Destroy();
		wRR?.Holder?.Destroy();
		body = wFL = wFR = wRL = wRR = null;
	}

	Blob CreateBlob( string name, string texture, bool flip = false )
	{
		var go = new GameObject( GameObject, true, name );
		var sprite = go.AddComponent<SpriteRenderer>();

		// The wheel texture is asymmetric - hard wall on one side, soft everywhere else - so the sprites on
		// one side of the car have to be mirrored for that wall to face outboard on both.
		sprite.FlipHorizontal = flip;

		sprite.Sprite = Sprite.FromTexture( Texture.Load( texture ) );
		sprite.Color = new Color( 0f, 0f, 0f, 0f );
		// Unlit on purpose: this stands IN for missing light, so shading it by the scene's lighting would
		// make it vanish exactly where it is needed - on the unlit stretches between lamps.
		sprite.Lighting = false;
		sprite.Shadows = false;
		sprite.Additive = false;
		sprite.Opaque = false;

		// THE reason every attempt to soften these blobs failed. SpriteRenderer defaults AlphaCutoff to 0.5,
		// and sprite_ps.shader ends its pixel shader with
		//     col.a = AdjustOpacityForAlphaToCoverage( col.a, alphaCutoff, 1.0f, i.vPositionSs.xy );
		//     if ( col.a < alphaCutoff ) discard;
		// which is NOT guarded by D_OPAQUE, despite the property's own documentation saying it is "only used
		// when Opaque is true". So a translucent sprite is hard-clipped at half alpha: the gradient below
		// that was never drawn, and the visible boundary was the texture's alpha-0.5 contour with the alpha
		// jumping from 0.5 straight to nothing. Authoring a softer texture cannot fix that - the softness
		// lives entirely in the half that gets discarded.
		//
		// (The A2C remap on the line above is harmless here: it is fed screen position, whose fwidth is ~1.4
		// per pixel, so its blend factor saturates to 1 and it returns the opacity untouched.)
		sprite.AlphaCutoff = 0f;
		sprite.DepthFeather = DepthFeather;
		sprite.FogStrength = 1f;
		sprite.Billboard = SpriteRenderer.BillboardMode.None;   // lies flat on the road, never turns toward the camera

		return new Blob { Holder = go, Sprite = sprite };
	}

	/// <summary>Averages the grounded contacts of a wheel pair. Returns false when neither wheel is down.</summary>
	static bool Contacts( WheelState a, WheelState b, out Vector3 point, out Vector3 normal )
	{
		point = Vector3.Zero;
		normal = Vector3.Zero;
		var n = 0;

		if ( a is not null && a.IsGrounded ) { point += a.HitPosition; normal += a.HitNormal; n++; }
		if ( b is not null && b.IsGrounded ) { point += b.HitPosition; normal += b.HitNormal; n++; }

		if ( n == 0 )
			return false;

		point /= n;
		normal = normal.Normal;
		return true;
	}

	float lastPlaced = -1f;

	// OnPreRender runs after physics and before the frame is drawn, so it is the right place: the blobs
	// cannot lag the car by a frame. OnUpdate is kept as a belt-and-braces second entry point, and the
	// timestamp guard stops the pair from stepping the smoothing twice in one frame - which would make
	// FollowRate mean two different things depending on which one ran.
	protected override void OnUpdate() => PlaceAll();
	protected override void OnPreRender() => PlaceAll();

	void PlaceAll()
	{
		if ( !Car.IsValid() || body is null )
			return;

		if ( lastPlaced == Time.Now )
			return;

		lastPlaced = Time.Now;

		var fa = Car.FrontAxle;
		var ra = Car.RearAxle;

		var rot = Car.WorldRotation;
		var fwd = rot.Forward;
		var right = rot.Right;
		var origin = Car.WorldPosition;

		// One blob per WHEEL, placed from the same geometry Car.Physics uses to build the wheel raycasts:
		// forward by the axle's PositionForward, sideways by half its TrackWidth. Reconstructed rather than
		// read off wheel.HitPosition, because that comes from a swept sphere and sits a sphere-radius short
		// of the surface.
		PlaceWheel( wFL, fa, origin, fwd, right, +1f );
		PlaceWheel( wFR, fa, origin, fwd, right, -1f );
		PlaceWheel( wRL, ra, origin, fwd, right, +1f );
		PlaceWheel( wRR, ra, origin, fwd, right, -1f );

		// The body sits on whatever is under it - both axles if it has them, otherwise whichever is down,
		// so it does not vanish with two wheels off in a corner.
		var haveFront = Contacts( fa?.Left, fa?.Right, out var fPoint, out var fNormal );
		var haveRear = Contacts( ra?.Left, ra?.Right, out var rPoint, out var rNormal );
		var havePlane = haveFront || haveRear;
		var bPoint = haveFront && haveRear ? ( fPoint + rPoint ) * 0.5f : ( haveFront ? fPoint : rPoint );
		var bNormal = haveFront && haveRear ? ( fNormal + rNormal ).Normal : ( haveFront ? fNormal : rNormal );

		// Centred on the WHEELBASE, not on the car's origin or the body collider - the blob now stands for
		// the floor pan, and the floor pan is the span between the axles. Computed from the axles rather
		// than hard-coded, so it stays right for any car whose wheels are not symmetric about its origin.
		var mid = ( ( fa?.PositionForward ?? 0f ) + ( ra?.PositionForward ?? 0f ) ) * 0.5f;
		Place( body, origin + fwd * mid, havePlane, bPoint, bNormal, BodySize, BodyDarkness, FadeHeight );
	}

	void PlaceWheel( Blob blob, CarAxle axle, Vector3 origin, Vector3 fwd, Vector3 right, float side )
	{
		if ( axle is null )
			return;

		var wheel = side > 0f ? axle.Left : axle.Right;
		var centre = origin + fwd * axle.PositionForward + right * side * axle.TrackWidth * 0.5f;

		var grounded = wheel is not null && wheel.IsGrounded;
		Place( blob, centre, grounded, grounded ? wheel.HitPosition : Vector3.Zero,
			grounded ? wheel.HitNormal : Vector3.Up, WheelSize, WheelDarkness, WheelFadeHeight );
	}

	void Place( Blob blob, Vector3 centre, bool grounded, Vector3 point, Vector3 normal, Vector2 size, float darkness, float fadeHeight )
	{
		if ( blob is null || !blob.Sprite.IsValid() )
			return;

		// ALWAYS trace for the ground, grounded or not. The wheel contacts looked like the obvious source
		// - they are already traced every physics step - but wheel.HitPosition comes from a SWEPT SPHERE,
		// so it is the sphere's centre, not the surface: Car.Physics adds contactRadius back before using
		// it and this did not. Measured, that put the blobs up to 1.6 units UNDER the road instead of on
		// it. One ray per blob removes the whole class of error, and the car's own tag keeps it from
		// hitting the body it is supposed to be the shadow of.
		var from = centre + Vector3.Up * 24f;
		var tr = Scene.Trace.Ray( from, from + Vector3.Down * ( fadeHeight * 2f + 48f ) )
			.WithoutTags( "car", "race" )
			.Run();

		if ( !tr.Hit )
		{
			blob.Sprite.Color = new Color( 0f, 0f, 0f, 0f );
			return;
		}

		point = tr.HitPosition;

		// The wheel contacts are still the better NORMAL - averaged across an axle they follow banking and
		// curbs more steadily than a single ray, which snaps as it crosses a seam.
		if ( !grounded )
			normal = tr.Normal;

		var height = Vector3.Dot( centre - point, normal );

		var f = 1f - MathF.Exp( -Time.Delta * MathF.Max( 0.01f, FollowRate ) );
		blob.Height = MathX.Lerp( blob.Height, height, f );
		blob.Normal = Vector3.Lerp( blob.Normal, normal, f ).Normal;

		var t = MathX.Clamp( blob.Height / MathF.Max( 1f, fadeHeight ), 0f, 1f );

		// Darkness falls as a POWER of the gap - see AirborneFalloff. Linear kept the shadow heavy long
		// after the car had visibly lifted; a square was better but still let it survive far enough into a
		// jump for the spread to expose its own outline.
		var alpha = darkness * MathF.Pow( MathX.Clamp( 1f - t, 0f, 1f ), MathF.Max( 1f, AirborneFalloff ) );
		blob.Sprite.Color = new Color( 0f, 0f, 0f, alpha );

		if ( alpha <= 0.002f )
			return;

		blob.Sprite.Size = size * ( 1f + SpreadWithHeight * t );

		var forward = Vector3.VectorPlaneProject( Car.WorldRotation.Forward, blob.Normal ).Normal;
		if ( forward.LengthSquared < 0.01f )
			forward = Vector3.Forward;

		// Project the sample point onto the ground plane under this blob's own centre, so the axle blobs
		// sit under the axles rather than drifting to wherever the contact average happens to be.
		var onPlane = centre - blob.Normal * height;

		blob.Holder.WorldPosition = onPlane + blob.Normal * SurfaceOffset;
		blob.Holder.WorldRotation = Rotation.LookAt( -blob.Normal, forward );
	}
}
