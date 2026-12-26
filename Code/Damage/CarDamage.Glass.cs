using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Glass that breaks out. A crack is a decal on the pane; a hard hit on the pane (or the third crack on it) breaks the whole
/// pane instead: its cracks go, the glass is cut out of the car's mesh (car_glass.shader, the pane's box handed over as
/// attributes) and falls as shards. Before this the cracks just piled up until the screen was covered.
/// </summary>
public sealed partial class CarDamage
{
	/// <summary>A hit at least this strong (0..1, see <see cref="FullG"/>) on a pane, or right beside it, breaks the pane out.</summary>
	[Property, Group( "Glass" ), Range( 0.1f, 1f )] public float ShatterSeverity { get; set; } = 0.42f;

	/// <summary>A heavy blow to the frame (a nose-on hit or a roll) breaks the windscreen from this strength.</summary>
	[Property, Group( "Glass" ), Range( 0.1f, 1f )] public float ShatterFrameSeverity { get; set; } = 0.8f;

	/// <summary>The crack that breaks a pane out: a pane holds this many minus one, the next one shatters it.</summary>
	[Property, Group( "Glass" ), Range( 1, 10 )] public int ShatterCracks { get; set; } = 2;

	/// <summary>Shards a broken pane falls into, and how long they lie about.</summary>
	[Property, Group( "Glass" ), Range( 0, 60 )] public int ShardCount { get; set; } = 18;
	[Property, Group( "Glass" ), Range( 1f, 60f )] public float ShardSeconds { get; set; } = 10f;

	/// <summary>The sound of a pane breaking.</summary>
	[Property, Group( "Glass" )] public SoundEvent ShatterSound { get; set; }

	/// <summary>Material of the flying shards (inspector-assigned glass material).</summary>
	[Property, Title( "Shard Material" ), Group( "Glass" )] public Material ShardMaterialPath { get; set; }

	/// <summary>Most panes the glass shader can cut out (its attributes BrokenPane0..5).</summary>
	const int MaxBrokenPanes = 6;

	readonly Dictionary<int, int> paneCracks = new();
	readonly HashSet<int> brokenPanes = new();

	/// <summary>How far the body may bend a pane before it cracks there, units: how much one part of the pane is moved
	/// more than the rest. A pane carried along whole by its frame does not count - only its being bent.</summary>
	[Property, Group( "Glass" ), Range( 0.1f, 4f )] public float GlassBendCrack { get; set; } = 0.5f;

	/// <summary>
	/// A direct blow at least this strong (0..1) on a tempered pane (side, rear: every one but the windscreen) crazes it all
	/// over; lighter ones, and the shock of blows elsewhere, leave it whole - tempered glass holds or goes, it does not crack.
	/// </summary>
	[Property, Group( "Glass" ), Range( 0.1f, 1f )] public float TemperedCrazeSeverity { get; set; } = 0.24f;

	/// <summary>A pane bent this far is no longer glass in a frame: it breaks out, leaving a few teeth in the frame.</summary>
	[Property, Group( "Glass" ), Range( 0.5f, 10f )] public float GlassBendShatter { get; set; } = 1.75f;

	/// <summary>The bend each pane had at its last crack from bending: a new one only once it bends further.</summary>
	readonly Dictionary<int, float> paneBend = new();

	/// <summary>
	/// A crack in the glass, drawn by car_glass.shader itself - no decal. In car space, which is the glass model's own space
	/// (it sits at identity under the car), and the shader reads it against the model's rest-pose position: the crack stays
	/// on the glass where the body's folds bend it, which a decal - a box fixed to the car - could not.
	/// Kind: 0 = spider web (the laminated windscreen holds together round the blow), 1 = chip (a stone), 2 = crazing
	/// (tempered side and rear glass goes all at once into small cubes).
	/// </summary>
	struct GlassCrack
	{
		public int Pane;
		public Vector3 Centre;
		public Vector3 Normal;
		public float Radius;
		public int Kind;
		public float Seed;
		/// <summary>Crazing only: the pane's half width and height (along its left and up), the rectangle it fills.</summary>
		public float HalfU, HalfV;
	}

	/// <summary>Most cracks the glass shader draws (its attributes GlassCrack0..7); the oldest goes first.</summary>
	const int MaxGlassCracks = 8;

	readonly List<GlassCrack> glassCracks = new();
	bool glassCracksDirty;

	/// <summary>A crack or a chip on the pane nearest <paramref name="position"/> (car space; every machine, from AddMark).</summary>
	void AddGlassCrack( bool chip, Vector3 position, Vector3 inward, float scale, int variant )
	{
		var world = WorldTransform;
		var at = world.PointToWorld( position );
		var best = -1;
		var bestDistance = float.MaxValue;
		for ( int k = 0; k < panes.Count; k++ )
		{
			if ( !panes[k].IsValid() || IsPaneUnavailable( k ) )
				continue;
			var d = (panes[k].Clamp( at ) - at).Length;
			if ( d < bestDistance )
			{
				bestDistance = d;
				best = k;
			}
		}
		if ( best < 0 )
			return;

		var pane = panes[best];
		var renderSpace = IsDoorGlass( pane ) && passengerDoor.DoorGlass.IsValid() ? passengerDoor.DoorGlass.WorldTransform : world;
		var crack = new GlassCrack
		{
			Pane = best,
			Centre = renderSpace.PointToLocal( at ),
			Normal = renderSpace.NormalToLocal( pane.WorldRotation.Forward ),
			Seed = (Math.Abs( variant ) % 9973) * 0.1f,
		};

		if ( chip )
		{
			crack.Kind = 1;
			crack.Radius = 0.35f + 0.45f * scale;
		}
		else if ( pane.Windscreen )
		{
			crack.Kind = 0;
			crack.Radius = 3f + 7f * scale;
		}
		else
		{
			// tempered glass does not crack, it goes - all of it, into cubes, from wherever it was hit
			if ( glassCracks.Any( c => c.Pane == best && c.Kind == 2 ) )
				return;
			// The whole pane, and only the pane: from its middle, filling its rectangle. It was a circle round the point of
			// the hit, as big as the pane - a hit by the pillar put half of it on the next window, which shares the plane.
			crack.Kind = 2;
			crack.Centre = renderSpace.PointToLocal( pane.WorldPosition );
			crack.HalfU = pane.Size.x * 0.5f + 0.5f;
			crack.HalfV = pane.Size.y * 0.5f + 0.5f;
			crack.Radius = MathF.Sqrt( crack.HalfU * crack.HalfU + crack.HalfV * crack.HalfV );
		}

		glassCracks.Add( crack );
		while ( glassCracks.Count > MaxGlassCracks )
			glassCracks.RemoveAt( 0 );
		glassCracksDirty = true;
		BumpExterior();
		Log.Info( $"[Backfire] damage: glass '{pane.GameObject.Name}' {(crack.Kind == 0 ? "cracked" : crack.Kind == 1 ? "chipped" : "crazed")} (radius {crack.Radius:F1})" );
	}

	/// <summary>Optional articulated door glass host (e.g. hinged door carrying its own glass pane).</summary>
	IDoorGlassHost passengerDoor;
	bool IsDoorGlass( CarGlassPane pane ) => pane.IsValid() && passengerDoor.IsValid() && pane == passengerDoor.DoorPane;

	static readonly string[] GlassCrackP = { "GlassCrack0P", "GlassCrack1P", "GlassCrack2P", "GlassCrack3P", "GlassCrack4P", "GlassCrack5P", "GlassCrack6P", "GlassCrack7P" };
	static readonly string[] GlassCrackN = { "GlassCrack0N", "GlassCrack1N", "GlassCrack2N", "GlassCrack3N", "GlassCrack4N", "GlassCrack5N", "GlassCrack6N", "GlassCrack7N" };
	static readonly string[] GlassCrackS = { "GlassCrack0S", "GlassCrack1S", "GlassCrack2S", "GlassCrack3S", "GlassCrack4S", "GlassCrack5S", "GlassCrack6S", "GlassCrack7S" };
	static readonly string[] BrokenPaneC = { "BrokenPane0C", "BrokenPane1C", "BrokenPane2C", "BrokenPane3C", "BrokenPane4C", "BrokenPane5C" };
	static readonly string[] BrokenPaneU = { "BrokenPane0U", "BrokenPane1U", "BrokenPane2U", "BrokenPane3U", "BrokenPane4U", "BrokenPane5U" };
	static readonly string[] BrokenPaneV = { "BrokenPane0V", "BrokenPane1V", "BrokenPane2V", "BrokenPane3V", "BrokenPane4V", "BrokenPane5V" };

	SceneObject lastGlassCracksSo;
	SceneObject lastDoorGlassCracksSo;
	bool lastGlassCracksEnabled;
	bool brokenPanesDirty;
	SceneObject lastBodyBrokenPanesSo;
	SceneObject lastGlassBrokenPanesSo;
	SceneObject lastDoorGlassBrokenPanesSo;
	ModelRenderer cachedBodyRenderer;
	CarWipers cachedWipers;

	void UploadGlassCracks()
	{
		var enabled = Backfire.EnableGlassCracks;
		var dirty = glassCracksDirty || lastGlassCracksEnabled != enabled;
		var glass = GlassRenderer();
		var door = passengerDoor.IsValid() && !passengerDoor.IsDoorLost ? passengerDoor.DoorGlass : null;
		var glassSo = glass.IsValid() && glass.SceneObject.IsValid() ? glass.SceneObject : null;
		var doorSo = door.IsValid() && door.SceneObject.IsValid() ? door.SceneObject : null;

		if ( dirty || (glassSo is not null && glassSo != lastGlassCracksSo) )
			UploadGlassCracks( glass, false );
		if ( dirty || (doorSo is not null && doorSo != lastDoorGlassCracksSo) )
			UploadGlassCracks( door, true );

		lastGlassCracksSo = glassSo;
		lastDoorGlassCracksSo = doorSo;
		lastGlassCracksEnabled = enabled;
		glassCracksDirty = false;
	}

	void UploadGlassCracks( ModelRenderer glass, bool door )
	{
		if ( !glass.IsValid() || !glass.SceneObject.IsValid() ) return;
		var attributes = glass.SceneObject.Attributes;
		var slot = 0;
		if ( Backfire.EnableGlassCracks )
		{
			foreach ( var c in glassCracks )
			{
				if ( slot == MaxGlassCracks ) break;
				if ( c.Pane < 0 || c.Pane >= panes.Count || IsDoorGlass( panes[c.Pane] ) != door ) continue;
				attributes.Set( GlassCrackP[slot], new Vector4( c.Centre.x, c.Centre.y, c.Centre.z, c.Radius ) );
				attributes.Set( GlassCrackN[slot], new Vector4( c.Normal.x, c.Normal.y, c.Normal.z, c.Kind ) );
				attributes.Set( GlassCrackS[slot], new Vector4( c.Seed, c.HalfU, c.HalfV, 0f ) );
				slot++;
			}
		}
		attributes.Set( "GlassCrackCount", (float)slot );
		for ( ; slot < MaxGlassCracks; slot++ ) attributes.Set( GlassCrackP[slot], Vector4.Zero );
	}

	/// <summary>True when pane <paramref name="index"/> (of the car's <see cref="CarGlassPane"/>s) is broken out.</summary>
	public bool IsPaneBroken( int index ) => brokenPanes.Contains( index );

	/// <summary>True when pane <paramref name="index"/> is broken out or rode away with a detached door leaf.</summary>
	bool IsPaneUnavailable( int index )
		=> IsPaneBroken( index )
			|| (index >= 0 && index < panes.Count && IsDoorGlass( panes[index] ) && passengerDoor.IsValid() && passengerDoor.IsDoorLost);

	/// <summary>Whether any valid windscreen pane has been broken out.</summary>
	public bool IsWindscreenBroken
	{
		get
		{
			for ( int i = 0; i < panes.Count; i++ )
			{
				var pane = panes[i];
				if ( pane.IsValid() && pane.Windscreen && brokenPanes.Contains( i ) )
					return true;
			}
			return false;
		}
	}

	/// <summary>
	/// What a hit does to one pane: true when it broke out (no crack is laid then). <paramref name="direct"/>: the hit was on
	/// the pane or right beside it; <paramref name="frame"/>: the blow bent the frame round the windscreen.
	/// </summary>
	bool TryShatter( CarGlassPane pane, float severity, bool direct, bool frame, Vector3 hitWorld )
	{
		var index = panes.IndexOf( pane );
		if ( index < 0 )
			return false;

		var cracks = paneCracks.GetValueOrDefault( index ) + 1;
		paneCracks[index] = cracks;

		var breaks = (direct && severity >= ShatterSeverity)
			|| (frame && severity >= ShatterFrameSeverity)
			|| cracks >= ShatterCracks;
		if ( !breaks )
			return false;

		// the shards are thrown away from where the blow came
		var push = (pane.WorldPosition - hitWorld).Normal;
		if ( push.LengthSquared < 0.01f )
			push = -pane.WorldRotation.Forward;
		ShatterPane( index, push * (120f + 300f * severity) );
		return true;
	}

	[Rpc.Broadcast]
	void ShatterPane( int index, Vector3 throwWorld, float shardScale = 1f )
	{
		if ( index < 0 || index >= panes.Count || !panes[index].IsValid() || !brokenPanes.Add( index ) )
			return;

		var pane = panes[index];
		Log.Info( $"[Backfire] damage: glass '{pane.GameObject.Name}' broken out" );

		glassCracks.RemoveAll( c => c.Pane == index );
		glassCracksDirty = true;
		brokenPanesDirty = true;
		BumpExterior();

		// its cracks go with it
		for ( int i = glassMarks.Count - 1; i >= 0; i-- )
		{
			var mark = glassMarks[i];
			if ( !mark.IsValid() || (pane.Clamp( mark.WorldPosition ) - mark.WorldPosition).Length < 8f )
			{
				if ( mark.IsValid() )
					mark.Destroy();
				glassMarks.RemoveAt( i );
			}
		}

		var sound = ShatterSound ?? ResourceLibrary.Get<SoundEvent>( "sounds/glass_shatter.sound" );
		if ( sound is not null )
			Sound.Play( sound, pane.WorldPosition );

		FxSystem.Current?.GlassBurst( pane.WorldPosition, throwWorld, throwWorld.Length / 200f );
		SpawnShards( pane, throwWorld, shardScale );
		UpdateBrokenGlass();
	}

	/// <summary>Small pieces of the pane, falling and bouncing, thrown out by the blow and carried by the car's speed.</summary>
	void SpawnShards( CarGlassPane pane, Vector3 throwWorld, float shardScale = 1f )
	{
		var count = Math.Clamp( (int)MathF.Round( ShardCount * shardScale ), 0, ShardCount );
		if ( count <= 0 )
			return;

		var material = ShardMaterialPath;
		var carBody = car.IsValid() ? car.Rigidbody : null;
		var carVelocity = carBody.IsValid() ? carBody.Velocity : Vector3.Zero;
		var rot = pane.WorldRotation;

		for ( int i = 0; i < count; i++ )
		{
			var y = ((float)random.NextDouble() - 0.5f) * pane.Size.x;
			var z = ((float)random.NextDouble() - 0.5f) * pane.Size.y;
			var size = new Vector3( 0.25f, 1.5f + 3.5f * (float)random.NextDouble(), 1.5f + 3f * (float)random.NextDouble() );

			var go = new GameObject( true, "Glass Shard" );
			go.NetworkMode = NetworkMode.Never;   // every machine breaks its own copy
			go.Tags.Add( "debris" );
			go.Tags.Add( "item" );                // loose things are not ground or walls for the car
			go.WorldPosition = pane.WorldTransform.PointToWorld( new Vector3( 0f, y, z ) );
			go.WorldRotation = rot * Rotation.From( (float)random.NextDouble() * 360f, (float)random.NextDouble() * 360f, (float)random.NextDouble() * 360f );

			var r = go.AddComponent<ModelRenderer>();
			r.Model = MakeShardBoxModel( size, material );
			if ( material is not null )
				r.MaterialOverride = material;

			var box = go.AddComponent<BoxCollider>();
			box.Scale = size;
			box.Surface = Surface.FindByName( "glass" );

			var body = go.AddComponent<Rigidbody>();
			body.MassOverride = 0.05f;
			var scatter = new Vector3( (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() ) * 120f;
			body.Velocity = carVelocity + throwWorld * (0.5f + (float)random.NextDouble()) + scatter;
			body.AngularVelocity = new Vector3( (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f ) * 30f;

			go.AddComponent<CarDebris>().LifeSeconds = ShardSeconds * (0.7f + 0.6f * (float)random.NextDouble());
		}
	}

	/// <summary>
	/// What the body's folds do to the glass (owner, after every new or grown imprint). The glass bends with the body
	/// (it has its own deformer copies), but glass does not bend: each pane is sampled on a grid, and the part of its
	/// movement that is not the whole pane moving together is the bend. A little cracks it where it bends most, more
	/// breaks it out.
	/// </summary>
	void BendGlass()
	{
		var world = WorldTransform;
		for ( int index = 0; index < panes.Count; index++ )
		{
			var pane = panes[index];
			if ( !pane.IsValid() || IsPaneUnavailable( index ) )
				continue;

			const int nu = 5, nv = 3;
			var points = new Vector3[nu * nv];
			var moves = new Vector3[nu * nv];
			var mean = Vector3.Zero;
			for ( int a = 0; a < nu; a++ )
			{
				for ( int b = 0; b < nv; b++ )
				{
					var y = (a / (float)(nu - 1) - 0.5f) * pane.Size.x * 0.9f;
					var z = (b / (float)(nv - 1) - 0.5f) * pane.Size.y * 0.9f;
					var at = world.PointToLocal( pane.WorldTransform.PointToWorld( new Vector3( 0f, y, z ) ) );
					var move = MetalShift( at );
					points[a * nv + b] = at;
					moves[a * nv + b] = move;
					mean += move;
				}
			}
			mean /= nu * nv;

			var bend = 0f;
			var worst = 0;
			for ( int k = 0; k < moves.Length; k++ )
			{
				var off = (moves[k] - mean).Length;
				if ( off > bend )
				{
					bend = off;
					worst = k;
				}
			}

			// tempered glass takes twice the bend before it goes (into crazing): it does not crack a little
			var crackFrom = pane.Windscreen ? GlassBendCrack : GlassBendCrack * 2f;
			if ( bend < crackFrom || bend < paneBend.GetValueOrDefault( index ) + GlassBendCrack * 0.75f )
				continue;
			paneBend[index] = bend;

			// where it bends most, as the body has moved it
			var crackAt = points[worst] + moves[worst];

			if ( bend >= GlassBendShatter )
			{
				Log.Info( $"[Backfire] damage: glass '{pane.GameObject.Name}' bent {bend:F1} - breaks out" );
				var push = WorldRotation * (moves[worst] - mean);
				if ( push.LengthSquared < 0.01f )
					push = -pane.WorldRotation.Forward;
				ShatterPane( index, push.Normal * (120f + 60f * bend) );
				continue;
			}

			// a crack where it bends; enough of them break it out (the same count as hits, TryShatter)
			var cracks = paneCracks.GetValueOrDefault( index ) + 1;
			paneCracks[index] = cracks;
			if ( cracks >= ShatterCracks )
			{
				ShatterPane( index, -pane.WorldRotation.Forward * 150f );
				continue;
			}

			var maxCrack = MathF.Min( 0.8f, MathF.Min( pane.Size.x, pane.Size.y ) * 0.9f / 16f );
			var scale = Math.Clamp( 0.35f + 0.4f * bend / GlassBendShatter, 0.3f, maxCrack );
			var inward = world.NormalToLocal( -pane.WorldRotation.Forward );
			AddMark( (int)MarkKind.Crack, crackAt, inward, world.NormalToLocal( pane.WorldRotation.Up ), scale, random.Next() );
			Log.Info( $"[Backfire] damage: glass '{pane.GameObject.Name}' bent {bend:F1} - cracks" );
		}
	}

	/// <summary>Glass back in every pane (the car rebuilt, the glass replaced).</summary>
	void RestoreGlass()
	{
		brokenPanes.Clear();
		brokenPanesDirty = true;
		paneCracks.Clear();
		paneBend.Clear();
		glassCracks.Clear();
		glassCracksDirty = true;
		glassLookBroken = false;
		ApplyGlassLook();
		UpdateBrokenGlass();
		BumpExterior();
	}

	struct GlassBehindState
	{
		public SceneObject Target;
		public Texture Behind;
		public Texture Blurred;
		public bool WantsWater;
		public bool WantsCracks;
		public bool Initialized;
	}

	GlassBehindState mainGlassBehindState;
	GlassBehindState doorGlassBehindState;

	protected override void OnPreRender()
	{
		if ( brokenPanes.Count > 0 || brokenPanesDirty )
			UploadBrokenGlass();
		if ( glassCracks.Count > 0 || glassCracksDirty )
			UploadGlassCracks();
		UploadPaintMarks();
		UploadDirt();

		if ( !cachedWipers.IsValid() )
			cachedWipers = GetComponent<CarWipers>();
		var sceneWet = (Scene?.RenderAttributes?.GetFloat( "Wetness" ) ?? 0f) > 0.001f;
		var wipersWater = cachedWipers.IsValid() && cachedWipers.Enabled && cachedWipers.WantsWaterShader;
		var wantsCracks = (Backfire.EnableGlassCracks && glassCracks.Count > 0) || brokenPanes.Count > 0;

		// what the drops bend: the frame copied by CarGlassBehind (gated on wet/splash/condensation)
		BindGlassBehind( GlassRenderer(), true, sceneWet, wipersWater, wantsCracks, ref mainGlassBehindState );
		if ( passengerDoor.IsValid() ) BindGlassBehind( passengerDoor.DoorGlass, false, sceneWet, wipersWater, wantsCracks, ref doorGlassBehindState );
	}

	static void BindGlassBehind( ModelRenderer glass, bool windscreen, bool sceneWet, bool wipersWater, bool wantsCracks, ref GlassBehindState state )
	{
		if ( !glass.IsValid() || !glass.SceneObject.IsValid() )
			return;
		var so = glass.SceneObject;

		var behind = CarGlassBehind.Current;
		var blurred = windscreen ? CarGlassBehind.Blurred : null;
		var wantsWater = behind is not null || blurred is not null || sceneWet || (windscreen && wipersWater);

		if ( state.Initialized && state.Target == so && state.Behind == behind && state.Blurred == blurred
			&& state.WantsWater == wantsWater && state.WantsCracks == wantsCracks )
			return;

		state.Initialized = true;
		state.Target = so;
		state.Behind = behind;
		state.Blurred = blurred;
		state.WantsWater = wantsWater;
		state.WantsCracks = wantsCracks;

		so.Attributes.SetCombo( "D_GLASS_WATER", wantsWater );
		so.Attributes.SetCombo( "D_GLASS_CRACKS", wantsCracks );

		so.Attributes.Set( "CarGlassBehindOn", behind is null ? 0f : 1f );
		if ( behind is not null )
			so.Attributes.Set( "CarGlassBehindTexture", behind );

		so.Attributes.Set( "WindscreenBlurReady", blurred is null ? 0f : 1f );
		if ( blurred is not null )
			so.Attributes.Set( "WindscreenBlurTexture", blurred );
	}

	/// <summary>
	/// Hands the broken panes to the glass shader as rest-pose object-space boxes (centre; the pane's left and up axes
	/// over its half sizes), matching <see cref="GlassCrack"/> and <c>WindscreenC/U/V/N</c>. Re-uploaded only when
	/// <see cref="brokenPanes"/> changes or a target <see cref="SceneObject"/> is recreated.
	/// </summary>
	void UpdateBrokenGlass()
	{
		brokenPanesDirty = true;
		UploadBrokenGlass();
	}

	void UploadBrokenGlass()
	{
		if ( !cachedBodyRenderer.IsValid() )
			cachedBodyRenderer = GetComponent<ModelRenderer>();
		var glass = GlassRenderer();
		var door = passengerDoor.IsValid() && !passengerDoor.IsDoorLost ? passengerDoor.DoorGlass : null;

		var bodySo = cachedBodyRenderer.IsValid() && cachedBodyRenderer.SceneObject.IsValid() ? cachedBodyRenderer.SceneObject : null;
		var glassSo = glass.IsValid() && glass.SceneObject.IsValid() ? glass.SceneObject : null;
		var doorSo = door.IsValid() && door.SceneObject.IsValid() ? door.SceneObject : null;

		var dirty = brokenPanesDirty;
		if ( bodySo is not null && (dirty || bodySo != lastBodyBrokenPanesSo) )
			ApplyBrokenPanes( cachedBodyRenderer );
		if ( glassSo is not null && (dirty || glassSo != lastGlassBrokenPanesSo) )
			ApplyBrokenPanes( glass );
		if ( doorSo is not null && (dirty || doorSo != lastDoorGlassBrokenPanesSo) )
			ApplyBrokenPanes( door, true );

		lastBodyBrokenPanesSo = bodySo;
		lastGlassBrokenPanesSo = glassSo;
		lastDoorGlassBrokenPanesSo = doorSo;
		brokenPanesDirty = false;
	}

	/// <summary>A hit at least this strong (0..1) turns all the car's windows into broken glass (the panes stay in place).</summary>
	[Property, Group( "Glass" ), Range( 0.1f, 1f )] public float BrokenGlassSeverity { get; set; } = 0.32f;

	/// <summary>
	/// Swap the whole glass part to <see cref="BrokenGlassMaterialPath"/> at a hit of <see cref="BrokenGlassSeverity"/>.
	/// </summary>
	[Property, Group( "Glass" )] public bool UseBrokenGlassLook { get; set; } = true;

	/// <summary>Material of the broken glass: a separate look for the whole glass part, apart from panes that fall out.</summary>
	[Property, Title( "Broken Glass Material" ), Group( "Glass" )] public Material BrokenGlassMaterialPath { get; set; }

	bool glassLookBroken;

	/// <summary>The car's glass part (the object tagged "carglass"), its own model apart from the body.</summary>
	ModelRenderer GlassRenderer()
	{
		if ( !glassRenderer.IsValid() )
			glassRenderer = GetComponentsInChildren<ModelRenderer>( true ).FirstOrDefault( r => r.GameObject.Tags.Has( "carglass" ) );
		return glassRenderer;
	}

	ModelRenderer glassRenderer;

	[Rpc.Broadcast]
	void BreakGlassLook()
	{
		if ( glassLookBroken )
			return;

		glassLookBroken = true;
		ApplyGlassLook();
		Log.Info( "[Backfire] damage: glass is broken" );
	}

	void ApplyGlassLook()
	{
		var glass = GlassRenderer();
		if ( glass.IsValid() )
			glass.MaterialOverride = glassLookBroken ? BrokenGlassMaterialPath : null;

		if ( passengerDoor.IsValid() && passengerDoor.DoorGlass.IsValid() )
			passengerDoor.DoorGlass.MaterialOverride = glassLookBroken ? BrokenGlassMaterialPath : null;
	}

	void ApplyBrokenPanes( ModelRenderer renderer, bool door = false )
	{
		if ( !renderer.IsValid() || !renderer.SceneObject.IsValid() )
			return;

		var so = renderer.SceneObject;
		var renderSpace = renderer.WorldTransform;
		var slot = 0;
		foreach ( var index in brokenPanes )
		{
			if ( slot >= MaxBrokenPanes )
				break;
			if ( index < 0 || index >= panes.Count || !panes[index].IsValid() )
				continue;

			var p = panes[index];
			if ( IsDoorGlass( p ) != door ) continue;
			var rot = p.WorldRotation;
			var hu = p.Size.x * 0.5f + 2f;
			var hv = p.Size.y * 0.5f + 2f;
			// Rest-pose object space (matches GlassCrack and WindscreenC/U/V/N): stays locked to the glass under
			// ModelDeformer folds with zero speed lag and zero float32 origin precision loss at 300+ km/h.
			var c = renderSpace.PointToLocal( p.WorldPosition );
			var u = renderSpace.NormalToLocal( rot.Left ).Normal / hu;
			var v = renderSpace.NormalToLocal( rot.Up ).Normal / hv;
			so.Attributes.Set( BrokenPaneC[slot], new Vector4( c.x, c.y, c.z, 1f ) );
			so.Attributes.Set( BrokenPaneU[slot], new Vector4( u.x, u.y, u.z, 0f ) );
			so.Attributes.Set( BrokenPaneV[slot], new Vector4( v.x, v.y, v.z, 0f ) );
			slot++;
		}

		for ( ; slot < MaxBrokenPanes; slot++ )
			so.Attributes.Set( BrokenPaneC[slot], Vector4.Zero );
	}

	/// <summary>Builds a simple procedural box mesh for flying glass shards without external prop assets.</summary>
	static Model MakeShardBoxModel( Vector3 size, Material material )
	{
		var hx = size.x * 0.5f;
		var hy = size.y * 0.5f;
		var hz = size.z * 0.5f;

		var verts = new Vertex[24];
		var indices = new int[36];
		var v = 0;
		var idx = 0;

		void Face( Vector3 n, Vector3 t, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3 )
		{
			var baseV = v;
			verts[v++] = new Vertex( p0, n, t, new Vector4( 0f, 0f, 0f, 0f ) );
			verts[v++] = new Vertex( p1, n, t, new Vector4( 1f, 0f, 0f, 0f ) );
			verts[v++] = new Vertex( p2, n, t, new Vector4( 1f, 1f, 0f, 0f ) );
			verts[v++] = new Vertex( p3, n, t, new Vector4( 0f, 1f, 0f, 0f ) );
			indices[idx++] = baseV; indices[idx++] = baseV + 1; indices[idx++] = baseV + 2;
			indices[idx++] = baseV; indices[idx++] = baseV + 2; indices[idx++] = baseV + 3;
		}

		Face( Vector3.Forward,  Vector3.Right,   new( hx, -hy, -hz ), new( hx, hy, -hz ), new( hx, hy, hz ), new( hx, -hy, hz ) );
		Face( Vector3.Backward, Vector3.Left,    new( -hx, hy, -hz ), new( -hx, -hy, -hz ), new( -hx, -hy, hz ), new( -hx, hy, hz ) );
		Face( Vector3.Left,     Vector3.Forward, new( -hx, hy, -hz ), new( hx, hy, -hz ), new( hx, hy, hz ), new( -hx, hy, hz ) );
		Face( Vector3.Right,    Vector3.Backward,new( hx, -hy, -hz ), new( -hx, -hy, -hz ), new( -hx, -hy, hz ), new( hx, -hy, hz ) );
		Face( Vector3.Up,       Vector3.Right,   new( -hx, -hy, hz ), new( hx, -hy, hz ), new( hx, hy, hz ), new( -hx, hy, hz ) );
		Face( Vector3.Down,     Vector3.Right,   new( -hx, hy, -hz ), new( hx, hy, -hz ), new( hx, -hy, -hz ), new( -hx, -hy, -hz ) );

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( verts.Length, verts );
		mesh.CreateIndexBuffer( indices.Length, indices );
		mesh.Bounds = new BBox( new Vector3( -hx, -hy, -hz ), new Vector3( hx, hy, hz ) );
		return Model.Builder.AddMesh( mesh ).Create();
	}

	/// <summary>
	/// Dev: <c>backfire_dent x y z [severity]</c> hits the first car at a point in car space (inches; x forward, y left, z up),
	/// pushing in towards the middle - e.g. <c>backfire_dent 0 26 30 0.9</c> folds the left door under its window.
	/// </summary>
	[ConCmd( "backfire_dent" )]
	public static void DentCommand( float x, float y, float z, float severity = 0.8f )
	{
		var damage = Game.ActiveScene?.GetAllComponents<CarDamage>().FirstOrDefault();
		if ( damage is null )
		{
			Log.Info( "[Backfire] dent: no car" );
			return;
		}
		var point = new Vector3( x, y, z );
		var inward = -point.WithZ( 0f ).Normal;
		if ( inward.LengthSquared < 0.01f )
			inward = Vector3.Down;
		damage.SimulateHit( point, inward, severity );
	}

	/// <summary>Dev: <c>backfire_shatter [pane]</c> breaks a pane out (0 = the first, usually the windscreen).</summary>
	[ConCmd( "backfire_shatter" )]
	public static void ShatterCommand( int pane = 0 )
	{
		var damage = Game.ActiveScene?.GetAllComponents<CarDamage>().FirstOrDefault();
		if ( damage is null || pane < 0 || pane >= damage.panes.Count )
		{
			Log.Info( "[Backfire] shatter: no car or no such pane" );
			return;
		}
		damage.ShatterPane( pane, -damage.panes[pane].WorldRotation.Forward * 200f );
	}
}
