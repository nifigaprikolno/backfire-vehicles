using System;
using Sandbox;

/// <summary>What has happened to a body part.</summary>
public enum BodyPartState
{
	/// <summary>On the car as built.</summary>
	Attached,

	/// <summary>One mount is gone: the part hangs from the other and flaps with the car's movement.</summary>
	Loose,

	/// <summary>Torn off (it lies on the stage as debris) or, for a lamp, broken.</summary>
	Lost,

	/// <summary>
	/// Still on its mounts but visibly hurt: the second stage of three (whole, damaged, gone). What that looks like is
	/// the part's own <see cref="CarBodyPart.DamagedModel"/>, material, tint, decal and dimmed lamp. Appended last:
	/// the numbers travel in RPCs.
	/// </summary>
	Damaged,
}

/// <summary>How a loose part moves.</summary>
public enum LooseMotion
{
	/// <summary>Hangs from the end that held and droops under its own weight (bumpers, spoiler lip, arch flares).</summary>
	Droop,

	/// <summary>Swings back around a vertical hinge (mirrors).</summary>
	Fold,

	/// <summary>
	/// A hood with its latch gone: hinged at the windscreen, it sits ajar and the air flowing over the car lifts it, the
	/// faster the more; wide open at speed it is torn off (<see cref="CarDamage.TearOff"/>).
	/// </summary>
	Hood,

	/// <summary>
	/// A side-hinged door with its latch gone: swings outward around its front hinge under cornering/braking inertia and
	/// airflow gently presses it back toward its ajar angle.
	/// </summary>
	Door,

	/// <summary>
	/// A top-hinged rear hatch / trunk lid with its latch gone: bounces and flutters upward in the car's rear wake.
	/// </summary>
	Hatch,
}

/// <summary>
/// A panel of the car that can work loose and come off: a bumper, a mirror, an arch flare, a lamp glass. The object
/// carries the part's model, which is modelled in car space (so the object sits at the car's origin). Hits near the
/// part wear its mounts (<see cref="CarDamage"/> works out how much from the distance to the hit); at
/// <see cref="LooseAt"/> it hangs from the end farther from the hit and flaps, at 1 it comes off and stays behind as
/// debris (a lamp just breaks: the glass disappears and its light goes out).
/// </summary>
[Title( "Car Body Part" )]
[Category( "Vehicles" )]
[Icon( "car_crash" )]
public sealed class CarBodyPart : Component, Component.ITriggerListener
{
	/// <summary>Short display name for the part.</summary>
	[Property] public string Label { get; set; } = "Part";

	/// <summary>How much the mounts take: 2 = twice as many hits as a normal part.</summary>
	[Property, Range( 0.2f, 4f )] public float Strength { get; set; } = 1f;

	/// <summary>Damage (0-1) at which the part works loose. Above 1 = never loose, it goes straight from on to off.</summary>
	[Property, Range( 0.1f, 1.5f )] public float LooseAt { get; set; } = 0.45f;

	/// <summary>A lamp glass breaks instead of coming off: it is hidden and <see cref="Lamp"/> goes out.</summary>
	[Property] public bool BreaksInPlace { get; set; }

	/// <summary>The light that dies with a broken lamp glass.</summary>
	[Property] public GameObject Lamp { get; set; }

	[Property, Group( "Loose" )] public LooseMotion Motion { get; set; } = LooseMotion.Droop;

	/// <summary>Optional override for <see cref="CarHullRegistry"/> lookup (e.g. "door_front_r" on "Passenger Door Leaf").</summary>
	[Property, Group( "Loose" )] public string HullKey { get; set; } = "";

	/// <summary>Explicit car-space hinge pivot override when non-zero (keeps door/hatch hinges aligned with mishap pivots).</summary>
	[Property, Group( "Loose" )] public Vector3 CustomHinge { get; set; } = Vector3.Zero;

	/// <summary>Maximum outward opening angle for a loose door, degrees.</summary>
	[Property, Group( "Loose" ), Range( 15f, 90f )] public float DoorMaxOpen { get; set; } = 55f;

	/// <summary>Maximum upward opening angle for a loose trunk/hatch lid, degrees.</summary>
	[Property, Group( "Loose" ), Range( 15f, 90f )] public float HatchMaxOpen { get; set; } = 62f;

	/// <summary>How far the loose part sags (or folds), degrees.</summary>
	[Property, Group( "Loose" ), Range( 0f, 80f )] public float LooseAngle { get; set; } = 10f;

	/// <summary>How much the car's movement throws the loose part around, degrees per g.</summary>
	[Property, Group( "Loose" ), Range( 0f, 40f )] public float Flap { get; set; } = 8f;

	/// <summary>
	/// Damage at which the part finally comes off. Below it a loose part only hangs and flaps: a bumper grinds along
	/// the road on its mounts for a while before it lets go, instead of leaving the car at the second hit.
	/// </summary>
	[Property, Group( "Loose" ), Range( 0.5f, 4f )] public float LostAt { get; set; } = 1.5f;

	/// <summary>
	/// The part's own trigger hull (via <see cref="CarHullRegistry"/> or model bounds fallback): a hanging part meets the road with
	/// its real shape, rests on it instead of sinking through, and throws dust while it drags.
	/// </summary>
	[Property, Group( "Loose" )] public bool Contacts { get; set; } = true;

	/// <summary>Surface of the part where it scrapes (rusty metal, plastic) - what its own grinding sounds and kicks up.</summary>
	[Property, Group( "Loose" )] public string SurfaceName { get; set; } = "metal.sheet";

	/// <summary>Damage per second of dragging on the road above <see cref="DragWearKmh"/>: a constant, not a
	/// property, so prefab data or a stale type cache cannot resurrect an older rate.</summary>
	public const float DragWearRate = 0.02f;

	/// <summary>Speed (km/h) a dragging part needs before it wears its mounts out.</summary>
	[Property, Group( "Loose" )] public float DragWearKmh { get; set; } = 15f;

	/// <summary>Extra drag of the car (fraction) while the part flaps (a hood: when wide open, less while ajar).</summary>
	[Property, Group( "Penalty" ), Range( 0f, 1f )] public float Drag { get; set; } = 0.02f;

	/// <summary>Extra drag once the part is gone (the gap it leaves); below 0 = half of <see cref="Drag"/>.</summary>
	[Property, Group( "Penalty" ), Range( -1f, 0.5f )] public float LostDrag { get; set; } = -1f;

	// ---- hood ----
	/// <summary>Opening push of the air at 100 km/h, degrees/s² (grows with the square of the speed and with the gap).</summary>
	[Property, Group( "Hood" )] public float HoodLift { get; set; } = 3000f;

	/// <summary>The hood's weight closing it, degrees/s² (when level).</summary>
	[Property, Group( "Hood" )] public float HoodGravity { get; set; } = 600f;

	/// <summary>How far the hood opens before it lies against the windscreen, degrees.</summary>
	[Property, Group( "Hood" ), Range( 20f, 110f )] public float HoodMaxOpen { get; set; } = 78f;

	/// <summary>Speed (km/h) at which a wide-open hood is torn off, after <see cref="TearSeconds"/> of it.</summary>
	[Property, Group( "Hood" )] public float TearKmh { get; set; } = 90f;
	[Property, Group( "Hood" )] public float TearSeconds { get; set; } = 0.8f;

	// ---- stages: whole -> damaged -> gone ----
	/// <summary>Damage (0-1) at which the part is shown damaged. Only used when the part has something to show (see <see cref="HasDamagedStage"/>).</summary>
	[Property, Group( "Stages" ), Range( 0.05f, 1f )] public float DamagedAt { get; set; } = 0.45f;

	/// <summary>A model of the part in its damaged state (bent, cracked); it replaces the whole one, keeping the dents the body pushes into it.</summary>
	[Property, Group( "Stages" )] public Model DamagedModel { get; set; }

	/// <summary>A material that replaces the part's own while it is damaged (a cracked lens, scraped plastic).</summary>
	[Property, Group( "Stages" )] public Material DamagedMaterial { get; set; }

	/// <summary>Multiplies the part's tint while damaged: grime and scrapes without a new model. White = unchanged.</summary>
	[Property, Group( "Stages" )] public Color DamagedTint { get; set; } = Color.White;

	/// <summary>A decal laid on the outer face of the part while damaged (a crack on a lens, a scrape on a bumper).</summary>
	[Property, Group( "Stages" )] public DecalDefinition DamagedDecal { get; set; }

	/// <summary>Size of <see cref="DamagedDecal"/>, units (it is square).</summary>
	[Property, Group( "Stages" ), Range( 2f, 60f )] public float DamagedDecalSize { get; set; } = 14f;

	/// <summary>A lamp keeps this fraction of its light while the glass is damaged, and flickers (1 = unchanged).</summary>
	[Property, Group( "Stages" ), Range( 0f, 1f )] public float LampDim { get; set; } = 1f;

	/// <summary>Weight of the part as debris, kg.</summary>
	[Property, Group( "Penalty" )] public float Mass { get; set; } = 4f;

	public float Damage { get; internal set; }
	public BodyPartState State { get; private set; }

	/// <summary>How open a loose part is, 0-1 (a hood, door, or hatch by its angle; anything else loose counts as fully).</summary>
	public float OpenFraction => State != BodyPartState.Loose ? 0f
		: Motion == LooseMotion.Hood ? Math.Clamp( angle / MathF.Max( 1f, HoodMaxOpen ), 0f, 1f )
		: Motion == LooseMotion.Door ? Math.Clamp( MathF.Max( angle, extAngle ) / MathF.Max( 1f, DoorMaxOpen ), 0f, 1f )
		: Motion == LooseMotion.Hatch ? Math.Clamp( angle / MathF.Max( 1f, HatchMaxOpen ), 0f, 1f )
		: 1f;

	/// <summary>Drag this part adds in its state (see <see cref="Drag"/> and <see cref="LostDrag"/>).</summary>
	public float DragNow => State switch
	{
		BodyPartState.Loose => Drag * (Motion == LooseMotion.Hood ? OpenFraction : 1f),
		BodyPartState.Lost => BreaksInPlace ? 0f : LostDrag >= 0f ? LostDrag : Drag * 0.5f,
		_ => 0f,
	};

	/// <summary>
	/// Where the metal this RIGID part sits on has moved to, car space (set by <c>CarDamage.MoveFixtures</c>). Only a piece
	/// that cannot bend - a lamp glass - is carried this way: any other panel carries its own copy of the fold instead, so
	/// nothing here floats ahead of metal that has been pushed in.
	/// </summary>
	public Vector3 CrushOffset
	{
		get => crushOffset;
		set
		{
			crushOffset = value;
			if ( State is BodyPartState.Attached or BodyPartState.Damaged )
				ResetPose();
		}
	}
	Vector3 crushOffset;
	float hoodFatigue;

	/// <summary>Whether this part has anything to show in its damaged stage.</summary>
	public bool HasDamagedStage => DamagedModel is not null || DamagedMaterial is not null || DamagedDecal is not null
		|| DamagedTint != Color.White || (Lamp.IsValid() && LampDim < 0.999f);

	// what the part looked like whole, to put back
	Model wholeModel;
	Material wholeMaterial;
	Color wholeTint;
	bool wholeKept;
	GameObject decalObject;
	Light lampLight;
	Color lampColor;

	/// <summary>The part's extent in car space (from its model).</summary>
	public BBox Bounds => Renderer?.Model?.Bounds ?? default;

	ModelRenderer Renderer => GetComponent<ModelRenderer>( true ); // disabled too: a torn-off part hides its renderer

	// loose motion
	Vector3 hinge, axis;
	float angle, rate;
	Vector3 extHinge, extAxis;
	float extAngle;
	bool hasExtPose;
	Vector3 lastCarPos, lastCarVel, smoothVel, smoothAcc;
	bool primed;

	/// <summary>
	/// Supplies an external door opening pose (e.g. from an <see cref="IDoorGlassHost"/> component) so only
	/// <see cref="CarBodyPart"/> writes this GameObject's local transform and both systems never fight over the door leaf.
	/// </summary>
	public void SetExternalDoorPose( Vector3 externalHinge, Vector3 externalAxis, float externalAngle )
	{
		extHinge = externalHinge;
		extAxis = externalAxis.LengthSquared > 0.0001f ? externalAxis.Normal : Vector3.Up;
		extAngle = MathF.Max( 0f, externalAngle );
		hasExtPose = extAngle > 0.001f;

		if ( Scene.IsEditor || Backfire.IsReplayPlayback || State == BodyPartState.Lost )
			return;

		if ( State == BodyPartState.Loose )
			Pose();
		else
			ResetPose();
	}

	void SetChildGlassVisible( bool visible )
	{
		var doorHost = Components.GetInAncestors<IDoorGlassHost>();
		if ( doorHost.IsValid() && doorHost.DoorLeaf == GameObject && doorHost.DoorGlass.IsValid() )
			doorHost.DoorGlass.Enabled = visible;

		var selfRenderer = Renderer;
		foreach ( var r in GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( r.IsValid() && r != selfRenderer && r.GameObject.Tags.Has( "carglass" ) )
				r.Enabled = visible;
		}
	}

	// the part's own contact with the road
	GameObject contact;
	ModelCollider contactVolume;
	TimeSince sinceDust;
	bool triggerTouching;
	bool touchReported;

	/// <summary>How far under a loose part looks for the ground, units.</summary>
	const float TouchReach = 6f;

	/// <summary>Puts the part into a state (every machine, from <see cref="CarDamage"/>). <paramref name="from"/> is the hit, car space.</summary>
	internal void SetState( BodyPartState state, Vector3 from, Vector3 kick, Vector3 spin = default, bool spawnDebris = true )
	{
		if ( state == State )
			return;

		State = state;
		switch ( state )
		{
			case BodyPartState.Attached:
				ResetPose();
				RestoreWhole();
				if ( Renderer.IsValid() ) Renderer.Enabled = true;
				SetChildGlassVisible( true );
				if ( Lamp.IsValid() ) Lamp.Enabled = true;
				Components.GetInAncestors<CarDamage>()?.SetPartCopies( this, true );
				if ( contact.IsValid() ) contact.Enabled = true;
				angle = rate = 0f;
				hoodFatigue = 0f;
				primed = false;
				break;

			case BodyPartState.Damaged:
				ShowDamaged();
				break;

			case BodyPartState.Loose:
				ChooseHinge( from );
				angle = 0f;
				rate = Motion switch
				{
					LooseMotion.Hood => 25f,
					LooseMotion.Door or LooseMotion.Hatch => 20f,
					_ => 0f,
				};
				hoodFatigue = 0f;
				primed = false;
				break;

			case BodyPartState.Lost:
				ClearDecal();
				Components.GetInAncestors<CarDamage>()?.SetPartCopies( this, false );
				if ( contact.IsValid() ) contact.Enabled = false;
				if ( Lamp.IsValid() ) Lamp.Enabled = false;
				SetChildGlassVisible( false );
				foreach ( var childPart in GetComponentsInChildren<CarBodyPart>( true ) )
				{
					if ( childPart != this && childPart.IsValid() && childPart.State != BodyPartState.Lost )
					{
						childPart.Damage = MathF.Max( childPart.Damage, 1f );
						childPart.SetState( BodyPartState.Lost, from, Vector3.Zero, Vector3.Zero, spawnDebris: false );
					}
				}
				if ( !BreaksInPlace && spawnDebris )
					SpawnDebris( kick, spin );
				if ( Renderer.IsValid() ) Renderer.Enabled = false;
				ResetPose();
				break;
		}
	}

	/// <summary>Apply a saved replay state without spawning duplicate debris or advancing loose-part motion.</summary>
	public void ApplyReplayState( float damage, BodyPartState state, Vector3 localPosition, Rotation localRotation )
	{
		if ( State != state )
			SetState( state, Vector3.Zero, Vector3.Zero, spawnDebris: false );

		Damage = damage;
		GameObject.LocalPosition = localPosition;
		GameObject.LocalRotation = localRotation;
	}

	internal Vector3 SnapshotHinge => hinge;
	internal Vector3 SnapshotAxis => axis;
	internal float SnapshotAngle => angle;
	internal float SnapshotHoodFatigue => hoodFatigue;

	/// <summary>
	/// Silently restores a body part from a cross-scene snapshot (no debris, no sounds, exact loose hinge/angle/fatigue).
	/// </summary>
	internal void ApplySnapshotState( float damage, BodyPartState state, Vector3 savedHinge, Vector3 savedAxis, float savedAngle, float savedHoodFatigue )
	{
		Damage = MathF.Max( 0f, damage );

		if ( State != state )
		{
			// Return to Attached first if switching between non-Attached states so wholeModel/decals/renderers stay consistent.
			if ( State != BodyPartState.Attached && state != BodyPartState.Attached )
				SetState( BodyPartState.Attached, Vector3.Zero, Vector3.Zero, spawnDebris: false );
			SetState( state, Vector3.Zero, Vector3.Zero, spawnDebris: false );
		}

		if ( state == BodyPartState.Loose )
		{
			if ( savedAxis.LengthSquared > 0.0001f )
			{
				hinge = savedHinge;
				axis = savedAxis.Normal;
			}
			angle = savedAngle;
			rate = 0f;
			hoodFatigue = MathF.Max( 0f, savedHoodFatigue );
			primed = false;
			Pose();
		}
		else
		{
			hoodFatigue = 0f;
		}
	}

	void ShowDamaged()
	{
		var r = Renderer;
		if ( r.IsValid() && !wholeKept )
		{
			wholeModel = r.Model;
			wholeMaterial = r.MaterialOverride;
			wholeTint = r.Tint;
			wholeKept = true;
		}

		if ( r.IsValid() )
		{
			if ( DamagedModel is not null ) r.Model = DamagedModel;
			if ( DamagedMaterial is not null ) r.MaterialOverride = DamagedMaterial;
			if ( DamagedTint != Color.White ) r.Tint = wholeTint * DamagedTint;
		}

		if ( Lamp.IsValid() && LampDim < 0.999f && lampLight is null )
		{
			lampLight = Lamp.GetComponent<Light>( true );
			if ( lampLight.IsValid() )
				lampColor = lampLight.LightColor;
		}

		LayDecal();
	}

	void RestoreWhole()
	{
		var r = Renderer;
		if ( wholeKept && r.IsValid() )
		{
			r.Model = wholeModel;
			r.MaterialOverride = wholeMaterial;
			r.Tint = wholeTint;
		}
		wholeKept = false;

		if ( lampLight.IsValid() )
			lampLight.LightColor = lampColor;
		lampLight = null;

		ClearDecal();
	}

	void ClearDecal()
	{
		if ( decalObject.IsValid() )
			decalObject.Destroy();
		decalObject = null;
	}

	/// <summary>The decal sits on the outer face of the part - the side the part is on: nose, tail or flank.</summary>
	void LayDecal()
	{
		if ( DamagedDecal is null || decalObject.IsValid() )
			return;

		var b = Bounds;
		if ( b.Size.LengthSquared < 0.01f )
			return;

		var c = b.Center;
		var onEnd = MathF.Abs( c.x ) / 72f >= MathF.Abs( c.y ) / 30f;
		var outward = onEnd ? new Vector3( c.x >= 0f ? 1f : -1f, 0f, 0f ) : new Vector3( 0f, c.y >= 0f ? 1f : -1f, 0f );
		var face = onEnd ? (c.x >= 0f ? b.Maxs.x : b.Mins.x) : (c.y >= 0f ? b.Maxs.y : b.Mins.y);
		var at = onEnd ? new Vector3( face, c.y, c.z ) : new Vector3( c.x, face, c.z );

		decalObject = new GameObject( true, "Damage Mark" );
		decalObject.Flags |= GameObjectFlags.NotSaved;
		decalObject.NetworkMode = NetworkMode.Never;
		decalObject.SetParent( GameObject, keepWorldPosition: false );
		decalObject.LocalPosition = at - outward * 0.5f;
		decalObject.LocalRotation = Rotation.LookAt( -outward, Vector3.Up );

		var decal = decalObject.AddComponent<Decal>();
		decal.Decals = new System.Collections.Generic.List<DecalDefinition> { DamagedDecal };
		decal.ColorTint = Color.White;
		decal.ColorMix = 1f;
		decal.Rotation = 0f;
		decal.Scale = DamagedDecalSize / MathF.Max( 1f, DamagedDecal.Width );
		decal.Depth = BreaksInPlace ? 1.5f : 3f;
		decal.AttenuationAngle = 0.7f;
		decal.SortLayer = 3u;
	}

	protected override void OnStart()
	{
		BuildContact();
	}

	/// <summary>
	/// Gives the part its own trigger hull, resolved from <see cref="CarHullRegistry"/> with a graceful fallback
	/// to the part renderer's local bounding box. The hull is a trigger on purpose so a hanging bumper finds
	/// the road and throws dust without snagging the chassis.
	/// </summary>
	void BuildContact()
	{
		if ( !Contacts || BreaksInPlace || contact.IsValid() )
			return;

		var key = !string.IsNullOrWhiteSpace( HullKey )
			? HullKey.Trim()
			: (GameObject.Name.StartsWith( "Part " ) ? GameObject.Name[5..] : GameObject.Name);
		var profile = Components.GetInAncestors<CarBodyColliders>()?.HullProfile;
		Vector3[] points = null;
		foreach ( var entry in CarHullRegistry.GetPartHulls( profile ) )
			if ( entry.Name == key )
				points = entry.Points;

		if ( points is null || points.Length < 4 )
		{
			var bounds = Bounds;
			if ( bounds.Size.LengthSquared < 0.01f )
				return;
			points = CarHullRegistry.BoxCorners( bounds );
		}

		var go = new GameObject( true, $"Part contact {key}" );
		go.Flags |= GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.SetParent( GameObject, keepWorldPosition: false );

		var model = Model.Builder.AddCollisionHull( points ).Create();
		if ( model?.Physics?.Parts is null || model.Physics.Parts.Count == 0 )
		{
			Log.Warning( $"[Backfire] part contact: the hull of '{GameObject.Name}' came out empty" );
			go.Destroy();
			return;
		}

		contactVolume = go.AddComponent<ModelCollider>();
		contactVolume.Model = model;
		contactVolume.IsTrigger = true;
		contactVolume.Surface = Surface.FindByName( SurfaceName );
		contact = go;
	}

	/// <summary>Every machine keeps its own trigger, so each one sees its own contacts (colliders are never synced).</summary>
	void Component.ITriggerListener.OnTriggerEnter( GameObject other )
	{
		if ( other.IsValid() && !other.Tags.Has( "car" ) )
			triggerTouching = true;
	}

	void Component.ITriggerListener.OnTriggerExit( GameObject other )
	{
		if ( other.IsValid() && !other.Tags.Has( "car" ) )
			triggerTouching = false;
	}

	/// <summary>A hit rocks a part that is already hanging: it swings from the blow, not only from the car's motion.</summary>
	internal void Nudge( float amount )
	{
		if ( State != BodyPartState.Loose || Scene.IsEditor || Backfire.IsReplayPlayback )
			return;
		if ( Motion == LooseMotion.Hood )
		{
			rate += 75f * Math.Clamp( amount, 0.2f, 1.5f );
			return;
		}
		if ( Motion is LooseMotion.Door or LooseMotion.Hatch )
		{
			rate += 55f * Math.Clamp( amount, 0.2f, 1.5f );
			return;
		}

		var wobble = MathF.Sin( Time.Now * 37.1f + Bounds.Center.x * 0.37f );
		rate += wobble * 45f * Math.Clamp( amount, 0.2f, 1.5f );
	}

	void ResetPose()
	{
		if ( State is BodyPartState.Attached or BodyPartState.Damaged && hasExtPose )
		{
			var turn = Rotation.FromAxis( extAxis, extAngle );
			GameObject.LocalRotation = turn;
			GameObject.LocalPosition = extHinge - turn * extHinge + crushOffset;
			return;
		}
		GameObject.LocalPosition = crushOffset;
		GameObject.LocalRotation = Rotation.Identity;
	}

	/// <summary>The mount that holds is the one farther from the hit; the part swings around it.</summary>
	void ChooseHinge( Vector3 from )
	{
		var b = Bounds;
		var c = b.Center;
		var size = b.Size;

		if ( Motion == LooseMotion.Hood )
		{
			// hinged along its back edge, at the windscreen; the front comes up
			hinge = new Vector3( b.Mins.x, c.y, b.Maxs.z );
			axis = Vector3.Left;
			if ( Vector3.Dot( Vector3.Cross( axis, c - hinge ), Vector3.Up ) < 0f )
				axis = -axis;
			return;
		}

		if ( Motion == LooseMotion.Door )
		{
			// hinged along the front outer edge; swings outward away from the cabin
			hinge = CustomHinge.LengthSquared > 0.001f
				? CustomHinge
				: new Vector3( b.Maxs.x, c.y >= 0f ? b.Maxs.y : b.Mins.y, c.z );
			var outward = new Vector3( 0f, c.y >= 0f ? 1f : -1f, 0f );
			axis = Vector3.Up;
			if ( Vector3.Dot( Vector3.Cross( axis, c - hinge ), outward ) < 0f )
				axis = -axis;
			return;
		}

		if ( Motion == LooseMotion.Hatch )
		{
			// hinged along its top forward edge; the rear lifts up
			hinge = CustomHinge.LengthSquared > 0.001f
				? CustomHinge
				: new Vector3( b.Maxs.x, c.y, b.Maxs.z );
			axis = Vector3.Left;
			if ( Vector3.Dot( Vector3.Cross( axis, c - hinge ), Vector3.Up ) < 0f )
				axis = -axis;
			return;
		}

		if ( Motion == LooseMotion.Fold )
		{
			// a mirror swings round its root, the end nearest the car's middle
			hinge = new Vector3( c.x, MathF.Abs( b.Mins.y ) < MathF.Abs( b.Maxs.y ) ? b.Mins.y : b.Maxs.y, c.z );
			axis = Vector3.Up;
			if ( Vector3.Dot( Vector3.Cross( axis, c - hinge ), Vector3.Backward ) < 0f )
				axis = -axis; // the free end goes back, into the wind
			return;
		}

		// long along y (bumpers, lip) or along x (arch flares): hangs from one end of its length
		var alongY = size.y >= size.x;
		var a = alongY ? new Vector3( c.x, b.Mins.y, c.z ) : new Vector3( b.Mins.x, c.y, b.Maxs.z );
		var e = alongY ? new Vector3( c.x, b.Maxs.y, c.z ) : new Vector3( b.Maxs.x, c.y, b.Maxs.z );
		hinge = (a - from).LengthSquared > (e - from).LengthSquared ? a : e;

		axis = Vector3.Cross( c - hinge, Vector3.Up ).Normal;
		if ( Vector3.Dot( Vector3.Cross( axis, c - hinge ), Vector3.Down ) < 0f )
			axis = -axis; // the free end goes down
	}

	protected override void OnUpdate()
	{
		// a damaged lamp glass: the filament is shaken, the light dims and drops out now and then
		if ( State == BodyPartState.Damaged && lampLight.IsValid() && !Scene.IsEditor )
		{
			var n = MathF.Sin( Time.Now * 41f ) * MathF.Sin( Time.Now * 13.7f + 1.3f );
			lampLight.LightColor = lampColor * (LampDim * (n > 0.72f ? 0.2f : 1f));
		}

		if ( State != BodyPartState.Loose || Scene.IsEditor || Backfire.IsReplayPlayback )
			return;

		var car = Components.GetInAncestors<Car>()?.GameObject;
		if ( !car.IsValid() )
			return;

		// the car's acceleration from its own movement (works on proxies too), car space. Position differences per frame
		// are noisy (physics steps and frames do not line up), so velocity and acceleration are both smoothed: raw, a
		// single uneven frame reads as tens of g and throws the part to its stop.
		var dt = MathF.Max( Time.Delta, 0.001f );
		var body = car.GetComponent<Rigidbody>();
		var vel = body.IsValid() && !IsProxy
			? body.GetVelocityAtPoint( car.WorldTransform.PointToWorld( Bounds.Center ) )
			: primed ? (car.WorldPosition - lastCarPos) / dt : Vector3.Zero;
		lastCarPos = car.WorldPosition;
		if ( !primed )
		{
			smoothVel = vel;
			lastCarVel = vel;
			primed = true;
		}
		smoothVel = Vector3.Lerp( smoothVel, vel, 1f - MathF.Exp( -12f * dt ) );
		var rawAcc = (smoothVel - lastCarVel) / dt;
		lastCarVel = smoothVel;
		smoothAcc = Vector3.Lerp( smoothAcc, rawAcc, 1f - MathF.Exp( -8f * dt ) );

		if ( Motion == LooseMotion.Hood )
		{
			UpdateHood( car, dt );
			return;
		}
		if ( Motion == LooseMotion.Door )
		{
			UpdateDoor( car, dt );
			return;
		}
		if ( Motion == LooseMotion.Hatch )
		{
			UpdateHatch( car, dt );
			return;
		}

		// a damped spring around the sag angle, nudged by the acceleration that pushes the free end along its swing. Soft
		// and lightly damped on purpose: a part on its last mounts should flap about, not sit at one angle.
		var swing = Vector3.Cross( axis, Bounds.Center - hinge ).Normal;
		var local = car.WorldRotation.Inverse * smoothAcc;
		var worldG = MathF.Max( 1f, Scene?.PhysicsWorld?.Gravity.Length ?? WorldGravitySystem.RealGravity );
		var push = Math.Clamp( -Vector3.Dot( local, swing ) / worldG * Flap, -LooseAngle, LooseAngle ); // Normalize chassis acceleration to world g.
		var target = LooseAngle + push;
		var accel = (target - angle) * 64f - rate * 3.2f;
		rate += accel * dt;
		angle = Math.Clamp( angle + rate * dt, LooseAngle * 0.3f, LooseAngle * 1.8f );

		Pose();
		Touch( dt );
	}

	/// <summary>
	/// The part meets the road with its own shape: the swing is capped so its lowest corner rests on the surface instead
	/// of sinking through it, dust goes up while it drags, and a long drag wears its mounts out.
	/// </summary>
	void Touch( float dt )
	{
		if ( !Contacts || !contact.IsValid() )
			return;

		var b = Bounds;
		if ( b.Size.LengthSquared < 0.01f )
			return;

		// the corner that hangs lowest after the swing
		var lowest = Vector3.Zero;
		var lowestZ = float.MaxValue;
		var corner = Vector3.Zero;
		for ( var i = 0; i < 8; i++ )
		{
			var c = new Vector3( (i & 1) == 0 ? b.Mins.x : b.Maxs.x, (i & 2) == 0 ? b.Mins.y : b.Maxs.y, (i & 4) == 0 ? b.Mins.z : b.Maxs.z );
			var w = GameObject.WorldTransform.PointToWorld( c );
			if ( w.z < lowestZ ) { lowestZ = w.z; lowest = w; corner = c; }
		}

		var parentWorld = GameObject.Parent.WorldTransform;
		var from = lowest + Vector3.Up * TouchReach * 0.5f;
		var tr = Scene.Trace.Ray( from, lowest + Vector3.Down * TouchReach )
			.WithoutTags( "car", "car_chassis" )
			.IgnoreGameObjectHierarchy( GameObject )
			.Run();

		if ( !tr.Hit )
			return;

		var gap = (from - tr.HitPosition).Length - TouchReach * 0.5f;   // height of the corner above the surface
		if ( gap > 1.5f )
			return;

		// rest on the surface: back the angle off until the corner is above it (a part cannot sink into the road)
		var guard = 0;
		while ( gap < 0.5f && angle > LooseAngle * 0.3f && guard++ < 40 )
		{
			angle = MathF.Max( LooseAngle * 0.3f, angle - 1f );
			var turn = Rotation.FromAxis( axis, angle );
			var posed = parentWorld.PointToWorld( hinge - turn * hinge + crushOffset + turn * corner );
			gap = posed.z - tr.HitPosition.z;
			rate *= 0.7f;
		}
		if ( gap < 0.5f )
			rate = -rate * 0.15f;   // it bounced off the road a little

		if ( !touchReported )
		{
			touchReported = true;
			Log.Info( $"[Backfire] part touch: {GameObject.Name} trigger={triggerTouching} ray=hit gap={gap:F1} angle={angle:F1}" );
		}

		var speed = smoothVel.Length;
		var kmh = speed * Car.MetersPerUnit * 3.6f;

		// dust and grit off the road it grinds along
		if ( sinceDust > 0.12f )
		{
			sinceDust = 0f;
			var fx = FxSurfaces.Get( tr.Surface?.ResourceName ?? "" );
			if ( fx.Density > 0f )
				FxSystem.Current?.Puff( tr.HitPosition, tr.Normal, fx, MathF.Max( speed, 60f ), Math.Clamp( speed / 500f, 0.15f, 1.3f ) );
		}

		// dragging it along the road at speed grinds the mounts out
		if ( kmh > DragWearKmh )
			Components.GetInAncestors<CarDamage>()?.DragWear( this, DragWearRate * dt );
	}

	void Pose()
	{
		var effectiveAngle = Motion == LooseMotion.Door && hasExtPose ? MathF.Max( angle, extAngle ) : angle;
		var turn = Rotation.FromAxis( axis, effectiveAngle );
		GameObject.LocalRotation = turn;
		GameObject.LocalPosition = hinge - turn * hinge + crushOffset;
	}

	void UpdateDoor( GameObject car, float dt )
	{
		var swing = Vector3.Cross( axis, Bounds.Center - hinge ).Normal;
		var local = car.WorldRotation.Inverse * smoothAcc;
		var worldG = MathF.Max( 1f, Scene?.PhysicsWorld?.Gravity.Length ?? WorldGravitySystem.RealGravity );
		var push = Math.Clamp( -Vector3.Dot( local, swing ) / worldG * Flap, -LooseAngle * 0.6f, DoorMaxOpen - LooseAngle );
		var kmh = MathF.Max( 0f, Vector3.Dot( smoothVel, car.WorldRotation.Forward ) * Car.MetersPerUnit * 3.6f );
		var windClose = Math.Clamp( kmh / 120f, 0f, 1f ) * LooseAngle * 0.5f;
		var minAngle = MathF.Min( 3f, LooseAngle * 0.25f );
		var target = Math.Clamp( LooseAngle - windClose + push, minAngle, DoorMaxOpen );
		var accel = (target - angle) * 52f - rate * 3.8f;
		rate += accel * dt;
		angle = Math.Clamp( angle + rate * dt, minAngle, DoorMaxOpen );
		if ( angle <= minAngle )
			rate = MathF.Max( 0f, -rate * 0.2f );

		Pose();
		Touch( dt );
	}

	void UpdateHatch( GameObject car, float dt )
	{
		var kmh = MathF.Max( 0f, Vector3.Dot( smoothVel, car.WorldRotation.Forward ) * Car.MetersPerUnit * 3.6f );
		var localAcc = car.WorldRotation.Inverse * smoothAcc;
		var worldG = MathF.Max( 1f, Scene?.PhysicsWorld?.Gravity.Length ?? WorldGravitySystem.RealGravity );
		var bump = Math.Clamp( (-localAcc.z + localAcc.x * 0.6f) / worldG, -3f, 3f ) * Flap * 1.2f;
		var wake = Math.Clamp( (kmh / 100f) * (kmh / 100f), 0f, 2f ) * (4f + 3f * MathF.Sin( Time.Now * 14f ));
		var minAngle = MathF.Min( 2f, LooseAngle * 0.25f );
		var target = Math.Clamp( LooseAngle + bump + wake, minAngle, HatchMaxOpen );
		var accel = (target - angle) * 48f - rate * 3.4f;
		rate += accel * dt;
		angle = Math.Clamp( angle + rate * dt, minAngle, HatchMaxOpen );
		if ( angle <= minAngle )
			rate = MathF.Max( 0f, -rate * 0.2f );

		Pose();
		Touch( dt );
	}

	/// <summary>
	/// The air takes the hood: it pushes up under the gap (with the square of the speed, more the wider the gap), the
	/// hood's weight pulls it shut. Every machine moves its own copy; only the car's owner decides it is torn off.
	/// </summary>
	void UpdateHood( GameObject car, float dt )
	{
		var kmh = MathF.Max( 0f, Vector3.Dot( smoothVel, car.WorldRotation.Forward ) * Car.MetersPerUnit * 3.6f );
		var air = HoodLift * MathF.Min( 4f, (kmh / 100f) * (kmh / 100f) );
		var localAcc = car.WorldRotation.Inverse * smoothAcc;
		// The body rises and falls on its suspension; inertia at the free edge rocks the panel.
		var worldG = MathF.Max( 1f, Scene?.PhysicsWorld?.Gravity.Length ?? WorldGravitySystem.RealGravity );
		var inertia = Math.Clamp( -localAcc.z / worldG, -3f, 3f ) * 230f;
		var elapsed = MathF.Min( dt, 0.1f );
		var steps = Math.Max( 1, (int)MathF.Ceiling( elapsed / 0.01f ) );
		var step = elapsed / steps;
		for ( var i = 0; i < steps; i++ )
		{
			var a = angle * (MathF.PI / 180f);
			var flutter = air * 0.12f * MathF.Sin( Time.Now * 17f );
			var latchSpring = MathF.Max( 0f, LooseAngle - angle ) * 30f;
			var accel = air * (0.25f + 0.42f * MathF.Sin( a )) + flutter + latchSpring
				- HoodGravity * MathF.Cos( a ) + inertia - rate * 3f;
			rate = Math.Clamp( rate + accel * step, -240f, 240f );
			angle += rate * step;
			if ( angle < 0f ) { angle = 0f; rate = MathF.Max( 0f, -rate * 0.22f ); }
			if ( angle > HoodMaxOpen ) { angle = HoodMaxOpen; rate = MathF.Min( 0f, -rate * 0.3f ); }
		}
		Pose();

		if ( IsProxy )
			return;

		// Cumulative fatigue survives slowing down. Damage from later impacts leaves less strength.
		var exposure = 0.12f + 0.88f * OpenFraction;
		var windLoad = (kmh / MathF.Max( 10f, TearKmh )) * (kmh / MathF.Max( 10f, TearKmh ));
		var weakened = Math.Clamp( (Damage - LooseAt) / MathF.Max( 0.1f, LostAt - LooseAt ), 0f, 1f );
		hoodFatigue += elapsed * windLoad * exposure * (0.15f + weakened * 0.35f) / MathF.Max( 0.1f, TearSeconds );
		if ( hoodFatigue + weakened >= 1f )
		{
			Components.GetInAncestors<CarDamage>()?.TearOff( this );
		}
	}

	void SpawnDebris( Vector3 kick, Vector3 spin )
	{
		var renderer = Renderer;
		if ( !renderer.IsValid() || renderer.Model is null )
			return;

		var go = new GameObject( true, $"Debris {GameObject.Name}" );
		go.NetworkMode = NetworkMode.Never; // every machine tears its own copy off
		go.WorldTransform = GameObject.WorldTransform;
		if ( Motion == LooseMotion.Hood )
		{
			// The loose pose can already overlap the windscreen hull. Start just clear of it so
			// the first physics step does not trap the hood against the glass.
			var carRotation = Components.GetInAncestors<CarDamage>();
			go.WorldPosition += (carRotation.IsValid() ? carRotation.WorldRotation.Up : WorldRotation.Up) * 10f;
		}
		go.Tags.Add( "debris" );
		// Items ignore the car chassis, including its windscreen hull. A detached hood must
		// meet it; the wheel and wall-assist traces exclude debris separately.
		if ( Motion != LooseMotion.Hood )
			go.Tags.Add( "item" );

		var r = go.AddComponent<ModelRenderer>();
		r.Model = renderer.Model;
		r.MaterialGroup = renderer.MaterialGroup;
		r.Tint = renderer.Tint;
		var carDamage = Components.GetInAncestors<CarDamage>();
		carDamage?.CopyPaintMarks( renderer, r ); // its scratches go with it
		carDamage?.CopyDirt( r ); // its mud goes with it

		var b = renderer.Model.Bounds;
		var box = go.AddComponent<BoxCollider>();
		box.Center = b.Center;
		box.Scale = Motion == LooseMotion.Hood
			? new Vector3( b.Size.x, b.Size.y, MathF.Max( 2f, b.Size.z ) )
			: b.Size * 0.85f;

		// what the torn-off part is made of decides the sound when it hits the road
		var part = GameObject.Name;
		box.Surface = part.Contains( "headlight" ) || part.Contains( "glass" ) ? Surface.FindByName( "glass" )
			: part.Contains( "bumper" ) || part.Contains( "flare" ) ? Surface.FindByName( "plastic" )
			: Surface.FindByName( "metal.sheet" );

		var body = go.AddComponent<Rigidbody>();
		body.MassOverride = Mass;
		body.EnhancedCcd = Motion == LooseMotion.Hood;
		var carBody = Components.GetInAncestors<Rigidbody>();
		body.Velocity = (carBody.IsValid() ? carBody.Velocity : Vector3.Zero) + kick;
		body.AngularVelocity = spin.LengthSquared > 0f ? spin : new Vector3( kick.y, -kick.x, kick.z ) * 0.05f; // rad/s, world

		// a bent panel stays bent when it comes off: its own deformers go with it (skip child parts like mirror_r)
		foreach ( var d in GetComponentsInChildren<ModelDeformer>() )
		{
			if ( d.GameObject.Parent != GameObject )
				continue;
			var copy = new GameObject( true, d.GameObject.Name );
			copy.NetworkMode = NetworkMode.Never;
			copy.SetParent( go, keepWorldPosition: false );
			copy.LocalTransform = GameObject.WorldTransform.ToLocal( d.GameObject.WorldTransform );
			var c = copy.AddComponent<ModelDeformer>();
			c.Operation = d.Operation;
			c.TransformBlend = d.TransformBlend;
			c.SceneVolume = d.SceneVolume;
			c.Falloff = d.Falloff;
			c.Weight = d.Weight;
			c.Priority = d.Priority;
			c.ScaleFactor = d.ScaleFactor;
			c.Translation = d.Translation;
			c.RotationOffset = d.RotationOffset;
			c.Inflation = d.Inflation;
		}

		go.AddComponent<CarDebris>();
	}
}

/// <summary>A torn-off part lying on the stage; it goes after a while.</summary>
[Hide]
public sealed class CarDebris : Component
{
	public float LifeSeconds { get; set; } = 120f;
	TimeSince born;

	protected override void OnStart() => born = 0;

	protected override void OnUpdate()
	{
		if ( born > LifeSeconds )
			GameObject.Destroy();
	}
}
