using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// "Follow me" route guidance: a bright blip that runs ahead of the player along the racing line, and a
/// GATE that stands in the road at each stint checkpoint instead of the blip.
///
/// The blip does NOT fly straight at the next checkpoint any more. It rides a smoothed closed spline
/// built through the ordered <see cref="RaceCheckpoint"/>s - the same centripetal-ish Catmull-Rom the AI
/// drives - and simply sits a speed-dependent distance FURTHER ALONG
/// that spline than the car. Chasing a discrete checkpoint meant the blip travelled a straight chord and
/// swung sideways every time the target advanced; following the curve instead means it sweeps through
/// corners on the line the car actually wants to take, and there is nothing left to snap.
///
/// The visual is a runtime child flagged <see cref="GameObjectFlags.NotSaved"/> | <see
/// cref="GameObjectFlags.Hidden"/> so it never pollutes the saved scene - same discipline as
/// <see cref="CarContrails"/>'s pooled streaks. Drop it anywhere in the scene; it finds the player and
/// the checkpoints itself.
/// </summary>
[Title( "Guidance Marker" )]
[Category( "Racing" )]
[Icon( "navigation" )]
public sealed class GuidanceMarker : Component
{
	/// <summary>Resting height (units) the blip floats above the road.</summary>
	[Property, Group( "Placement" )] public float HoverHeight { get; set; } = 120f;

	/// <summary>Lead (units) along the route at a standstill - how far ahead the blip sits when parked.</summary>
	[Property, Group( "Placement" )] public float MinLead { get; set; } = 300f;

	/// <summary>Maximum lead (units) along the route at <see cref="LeadSpeedReference"/> and above.</summary>
	[Property, Group( "Placement" )] public float MaxLead { get; set; } = 1600f;

	/// <summary>Speed (units/s) at which the lead reaches <see cref="MaxLead"/>.</summary>
	[Property, Group( "Placement" )] public float LeadSpeedReference { get; set; } = 2000f;

	/// <summary>How fast the blip eases toward its point on the route, in 1/sec (frame-rate independent).</summary>
	[Property, Group( "Placement" ), Range( 0f, 20f )] public float Response { get; set; } = 6f;

	/// <summary>
	/// Resample spacing (units) of the smoothed route. Smaller = a finer curve for the blip to ride;
	/// this is only a visual path, so it can be much denser than the AI's 400-unit line.
	/// </summary>
	[Property, Group( "Routing" )] public float PathSpacing { get; set; } = 120f;

	/// <summary>Uniform scale of the blip model.</summary>
	[Property, Group( "Look" )] public float MarkerScale { get; set; } = 0.9f;

	/// <summary>Blip colour - bright so it reads as a HUD marker over the world.</summary>
	[Property, Group( "Look" )] public Color Tint { get; set; } = new( 0.2f, 0.85f, 1f, 1f );

	/// <summary>Model used for the blip.</summary>
	[Property, Group( "Look" )] public string MarkerModel { get; set; } = "models/dev/sphere.vmdl";

	/// <summary>Approximate radius of <see cref="MarkerModel"/> at scale 1, used for the camera-proximity check. The engine dev sphere is ~16 units.</summary>
	[Property, Group( "Look" )] public float ModelRadius { get; set; } = 16f;

	/// <summary>Extra margin (units) kept between the blip's surface and the camera before it's hidden.</summary>
	[Property, Group( "Look" )] public float CameraClearance { get; set; } = 60f;

	/// <summary>Box model the gate is built from. Its own size is given by <see cref="GateModelSize"/>.</summary>
	[Property, Group( "Gate" )] public string GateModel { get; set; } = "models/dev/box.vmdl";

	/// <summary>Edge length (units) of <see cref="GateModel"/> at scale 1, so the posts can be sized in real units.</summary>
	[Property, Group( "Gate" )] public float GateModelSize { get; set; } = 16f;

	/// <summary>Half-width (units) of the gate - the posts stand this far either side of the checkpoint.</summary>
	[Property, Group( "Gate" )] public float GateHalfWidth { get; set; } = 420f;

	/// <summary>Height (units) of the gate posts.</summary>
	[Property, Group( "Gate" )] public float GateHeight { get; set; } = 420f;

	/// <summary>Thickness (units) of the posts and the lintel.</summary>
	[Property, Group( "Gate" )] public float GateThickness { get; set; } = 26f;

	/// <summary>Distance (units) at which a stint gate appears. Inside it the blip gives way to the gate.</summary>
	[Property, Group( "Gate" )] public float GateVisibleDistance { get; set; } = 6000f;

	/// <summary>Gate colour.</summary>
	[Property, Group( "Gate" )] public Color GateTint { get; set; } = new( 0.55f, 0.92f, 1f, 1f );

	// Runtime-only visuals - never serialized into the scene.
	GameObject markerObject;
	ModelRenderer markerRenderer;
	GameObject gateObject;
	readonly List<ModelRenderer> gateParts = new();

	// Smoothed route the blip rides, plus where each stint sits along it.
	List<Vector3> path;
	readonly List<int> stintIndices = new();
	int checkpointCount = -1;
	RaceCheckpoint cachedMarker;
	float nextRouteCheck;

	/// <summary>How often the checkpoint loop is re-examined for changes, seconds. It only changes in the editor, so this can be lazy.</summary>
	const float RouteRecheckSeconds = 2f;
	int pathIndex;

	protected override void OnEnabled()
	{
		EnsureVisuals();
	}

	protected override void OnDisabled()
	{
		if ( markerObject.IsValid() ) markerObject.Destroy();
		if ( gateObject.IsValid() ) gateObject.Destroy();

		markerObject = null;
		markerRenderer = null;
		gateObject = null;
		gateParts.Clear();
		path = null;
		checkpointCount = -1;
	}

	void EnsureVisuals()
	{
		if ( !markerObject.IsValid() )
		{
			var go = Scene.CreateObject();
			go.Name = "guidance_marker";
			go.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
			go.WorldRotation = Rotation.Identity;
			go.WorldScale = MarkerScale;

			var renderer = go.Components.Create<ModelRenderer>();
			renderer.Model = Model.Load( MarkerModel );
			renderer.Tint = Tint;
			renderer.Enabled = false;

			markerObject = go;
			markerRenderer = renderer;
		}

		if ( !gateObject.IsValid() )
		{
			var go = Scene.CreateObject();
			go.Name = "guidance_gate";
			go.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;

			gateParts.Clear();
			var model = Model.Load( GateModel );
			for ( var i = 0; i < 3; i++ )   // left post, right post, lintel
			{
				var part = Scene.CreateObject();
				part.Name = $"gate_part_{i}";
				part.Flags = GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
				part.SetParent( go );

				var r = part.Components.Create<ModelRenderer>();
				r.Model = model;
				r.Tint = GateTint;
				r.Enabled = false;
				gateParts.Add( r );
			}

			gateObject = go;
		}
	}

	protected override void OnUpdate()
	{
		EnsureVisuals();

		var car = ResolvePlayer();
		if ( !car.IsValid() || !BuildPathIfNeeded() )
		{
			HideAll();
			return;
		}

		var carPos = car.WorldPosition;

		// Where the car sits on the route, advanced monotonically over a forward window so a parallel
		// stretch of track on the other side of the circuit can never steal the projection.
		pathIndex = ProjectOntoPath( carPos );

		// Lead measured ALONG the curve, so the blip stays on the line through a corner instead of
		// cutting the chord toward a point the car will never drive through.
		var speedFrac = MathX.Clamp( car.Speed / MathF.Max( 1f, LeadSpeedReference ), 0f, 1f );
		var lead = MathX.Lerp( MinLead, MaxLead, speedFrac );
		var leadIdx = AdvanceAlongPath( pathIndex, lead );

		var desired = path[leadIdx] + Vector3.Up * HoverHeight;

		var t = MathF.Min( 1f, Time.Delta * Response );
		markerObject.WorldPosition = markerObject.WorldPosition == Vector3.Zero
			? desired
			: Vector3.Lerp( markerObject.WorldPosition, desired, t );

		// Face along the route rather than at a checkpoint - matters once the blip becomes an arrow.
		var ahead = path[AdvanceAlongPath( leadIdx, 200f )] - path[leadIdx];
		if ( ahead.Length > 1f )
			markerObject.WorldRotation = Rotation.Lerp( markerObject.WorldRotation, Rotation.LookAt( ahead.Normal, Vector3.Up ), t );

		markerObject.WorldScale = MarkerScale;

		var gateShown = UpdateGate( carPos );

		if ( markerRenderer.IsValid() )
		{
			markerRenderer.Tint = Tint;

			// HIDE THE BLIP WHEN IT'S ON TOP OF THE CAMERA. At low speed the lead shrinks and the marker
			// ends up close to the chase camera, where anything but a tiny blip swallows the view and
			// reads as "driving into an invisible object" - you end up inside the mesh.
			var cam = Scene.Camera;
			var tooClose = cam.IsValid()
				&& cam.WorldPosition.Distance( markerObject.WorldPosition ) < MarkerScale * ModelRadius + CameraClearance;

			// A stint gate replaces the blip outright - two objectives on screen at once reads as noise.
			markerRenderer.Enabled = !tooClose && !gateShown;
		}
	}

	void HideAll()
	{
		if ( markerRenderer.IsValid() )
			markerRenderer.Enabled = false;

		foreach ( var p in gateParts )
			if ( p.IsValid() ) p.Enabled = false;
	}

	/// <summary>
	/// Stands the gate up at the next stint checkpoint ahead, squared across the road using the route
	/// tangent there. Returns true while the gate is showing, so the blip can stand down.
	/// </summary>
	bool UpdateGate( Vector3 carPos )
	{
		if ( stintIndices.Count == 0 || !gateObject.IsValid() )
			return false;

		// Nearest stint FORWARD along the route from where the car is - not nearest in space, or the one
		// just driven through would keep pulling the gate back behind the car.
		var n = path.Count;
		var bestAhead = int.MaxValue;
		var bestIdx = -1;
		foreach ( var s in stintIndices )
		{
			var ahead = ( s - pathIndex + n ) % n;
			if ( ahead < bestAhead )
			{
				bestAhead = ahead;
				bestIdx = s;
			}
		}

		if ( bestIdx < 0 )
			return false;

		var gatePos = path[bestIdx];
		if ( carPos.Distance( gatePos ) > GateVisibleDistance )
		{
			foreach ( var p in gateParts )
				if ( p.IsValid() ) p.Enabled = false;
			return false;
		}

		var tangent = ( path[( bestIdx + 1 ) % n] - path[bestIdx] ).WithZ( 0f );
		if ( tangent.Length < 0.01f )
			tangent = Vector3.Forward;
		tangent = tangent.Normal;

		var across = Vector3.Cross( Vector3.Up, tangent ).Normal;
		var rot = Rotation.LookAt( tangent, Vector3.Up );

		gateObject.WorldPosition = gatePos;
		gateObject.WorldRotation = rot;

		// Model space: the dev box is GateModelSize on a side, so scale = wanted / size.
		var unit = MathF.Max( 1f, GateModelSize );
		var postScale = new Vector3( GateThickness, GateThickness, GateHeight ) / unit;
		var barScale = new Vector3( GateThickness, GateHalfWidth * 2f + GateThickness, GateThickness ) / unit;

		if ( gateParts.Count >= 3 )
		{
			SetPart( gateParts[0], gatePos + across * GateHalfWidth + Vector3.Up * ( GateHeight * 0.5f ), rot, postScale );
			SetPart( gateParts[1], gatePos - across * GateHalfWidth + Vector3.Up * ( GateHeight * 0.5f ), rot, postScale );
			SetPart( gateParts[2], gatePos + Vector3.Up * GateHeight, rot, barScale );
		}

		return true;
	}

	static void SetPart( ModelRenderer r, Vector3 pos, Rotation rot, Vector3 scale )
	{
		if ( !r.IsValid() )
			return;

		r.GameObject.WorldPosition = pos;
		r.GameObject.WorldRotation = rot;
		r.GameObject.WorldScale = scale;
		r.Enabled = true;
	}

	/// <summary>The player's own car - controlled by the player and NOT driven by the AI.</summary>
	Car ResolvePlayer()
	{
		return Scene.GetAllComponents<Car>()
			.FirstOrDefault( c => c.IsValid() && c.IsPlayerControlled && !c.IsAiControlled );
	}

	/// <summary>
	/// Builds the smoothed closed route through the ordered checkpoints, and records where the stint
	/// gates fall along it. Rebuilt only when the checkpoint count changes.
	/// </summary>
	bool BuildPathIfNeeded()
	{
		// CHEAP PATH FIRST. This used to scan every component in the scene and materialise a 49-element
		// list of checkpoints EVERY FRAME, and only then check whether the cached path was still valid -
		// so the work was done in full and thrown away 99.9% of the time. That is steady garbage, and
		// steady garbage is what wakes the collector every few seconds.
		if ( path is not null && Time.Now < nextRouteCheck )
			return true;

		nextRouteCheck = Time.Now + RouteRecheckSeconds;

		cachedMarker = cachedMarker.IsValid() ? cachedMarker : Scene.GetAllComponents<RaceCheckpoint>().FirstOrDefault();
		var marker = cachedMarker;
		if ( !marker.IsValid() )
			return false;

		var cps = marker.OrderedSiblings().ToList();
		if ( cps.Count < 3 )
			return false;

		if ( path is not null && checkpointCount == cps.Count )
			return true;

		var pts = cps.Select( c => c.WorldPosition ).ToList();
		var built = new List<Vector3>();
		var stints = new List<int>();

		var n = pts.Count;
		for ( var i = 0; i < n; i++ )
		{
			// Each checkpoint's own sample is the first of its segment, so its path index is known.
			if ( cps[i].Stint || i == 0 )
				stints.Add( built.Count );

			var p0 = pts[( i - 1 + n ) % n];
			var p1 = pts[i];
			var p2 = pts[( i + 1 ) % n];
			var p3 = pts[( i + 2 ) % n];

			var samples = Math.Max( 1, (int)MathF.Ceiling( p1.Distance( p2 ) / MathF.Max( 20f, PathSpacing ) ) );
			for ( var k = 0; k < samples; k++ )
			{
				var u = k / (float)samples;
				var u2 = u * u;
				var u3 = u2 * u;
				built.Add( 0.5f * ( 2f * p1
					+ ( p2 - p0 ) * u
					+ ( 2f * p0 - 5f * p1 + 4f * p2 - p3 ) * u2
					+ ( 3f * p1 - p0 - 3f * p2 + p3 ) * u3 ) );
			}
		}

		path = built;
		stintIndices.Clear();
		stintIndices.AddRange( stints );
		checkpointCount = cps.Count;
		pathIndex = 0;
		return path.Count >= 3;
	}

	/// <summary>
	/// Index of the route sample nearest the car, searched over a forward window from the last one so it
	/// advances monotonically around the lap and never jumps to a nearby parallel stretch. Falls back to
	/// a full scan when the car is far off route (respawn, teleport, driving backwards).
	/// </summary>
	int ProjectOntoPath( Vector3 from )
	{
		var n = path.Count;
		var best = pathIndex;
		var bestDist = float.MaxValue;

		var window = Math.Min( n, 220 );
		for ( var k = 0; k < window; k++ )
		{
			var i = ( pathIndex + k ) % n;
			var d = from.DistanceSquared( path[i] );
			if ( d < bestDist )
			{
				bestDist = d;
				best = i;
			}
		}

		// Off-route: re-acquire globally rather than dragging the blip along a stale stretch.
		if ( MathF.Sqrt( bestDist ) > 4000f )
		{
			for ( var i = 0; i < n; i++ )
			{
				var d = from.DistanceSquared( path[i] );
				if ( d < bestDist )
				{
					bestDist = d;
					best = i;
				}
			}
		}

		return best;
	}

	/// <summary>Walks <paramref name="distance"/> units forward along the route from <paramref name="start"/>.</summary>
	int AdvanceAlongPath( int start, float distance )
	{
		var n = path.Count;
		var travelled = 0f;
		var i = start;

		for ( var k = 0; k < n; k++ )
		{
			var next = ( i + 1 ) % n;
			travelled += path[i].Distance( path[next] );
			i = next;
			if ( travelled >= distance )
				break;
		}

		return i;
	}
}
