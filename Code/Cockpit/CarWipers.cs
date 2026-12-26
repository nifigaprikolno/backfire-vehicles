using System;
using Sandbox;

/// <summary>
/// Controls windscreen wipers (physical blade meshes or shader-drawn blades) and uploads pane
/// projection, rain splash, condensation, and dirt uniforms to <c>car_glass.shader</c>.
/// Reads optional <see cref="ICarWaterState"/> and <see cref="IWindscreenHazardSource"/> components
/// when present on the vehicle.
/// </summary>
[Title( "Car Wipers" )]
[Category( "Vehicles" )]
[Icon( "water_drop" )]
public sealed class CarWipers : Component
{
	[Property] public bool DrawShaderBlades { get; set; } = true;
	[Property, Group( "Physical Blades" )] public ModelRenderer DriverBlade { get; set; }
	[Property, Group( "Physical Blades" )] public ModelRenderer PassengerBlade { get; set; }
	[Property, Group( "Physical Blades" )] public Vector3 DriverPivot { get; set; }
	[Property, Group( "Physical Blades" )] public Vector3 PassengerPivot { get; set; }
	[Property, Group( "Physical Blades" )] public float DriverSweepDegrees { get; set; }
	[Property, Group( "Physical Blades" )] public float PassengerSweepDegrees { get; set; }
	// Minimum / maximum radius and the two corresponding parked angles of the rubber strip, in the glass plane.
	[Property, Group( "Physical Blades" )] public Vector4 DriverContact { get; set; }
	[Property, Group( "Physical Blades" )] public Vector4 PassengerContact { get; set; }
	[Property, Range( 0.2f, 2f )] public float LowCyclesPerSec { get; set; } = 0.85f;
	[Property, Range( 0.4f, 3f )] public float HighCyclesPerSec { get; set; } = 1.48f;
	[Property, Range( 0.5f, 6f )] public float IntermittentPause { get; set; } = 2.2f;

	static int debugMode = -1;
	[ConCmd( "backfire_wipers" )]
	public static void WipersCommand( int mode = -1 )
	{
		debugMode = Math.Clamp( mode, -1, 3 );
		Log.Info( $"[Backfire] wipers: mode {debugMode} (-1 auto, 0 off, 1 intermittent, 2 low, 3 high)" );
	}

	public float Angle01 { get; private set; }
	public float SweepDirection { get; private set; } = 1f;
	public bool IsMoving { get; private set; }
	public int CurrentMode { get; private set; }

	Car car;
	ICarWaterState water;
	CarDamage damage;
	IWindscreenHazardSource hazards;
	float condensation;
	float dirt;
	CarGlassPane windscreenPane;
	ModelRenderer bodyRenderer;
	ModelRenderer glassRenderer;
	TimeUntil nextLookup;
	float strokePhase;
	bool inStroke;
	float dwellTimer = 120f;
	float carriedDwell = 120f;
	int emergencyStrokes;

	struct UploadState : IEquatable<UploadState>
	{
		public SceneObject Target;
		public Vector4 C, U, V, N, State, Splash, Visual, Dirt, DriverContact, PassengerContact;
		public Vector3 DriverPivot, PassengerPivot;
		public float Condensation;

		public bool Equals( UploadState o )
			=> Target == o.Target && C == o.C && U == o.U && V == o.V && N == o.N
			&& State == o.State && Splash == o.Splash && Visual == o.Visual && Dirt == o.Dirt
			&& DriverContact == o.DriverContact && PassengerContact == o.PassengerContact
			&& DriverPivot == o.DriverPivot && PassengerPivot == o.PassengerPivot
			&& Condensation == o.Condensation;
	}

	UploadState lastGlassUpload;
	UploadState lastBodyUpload;

	void Lookup()
	{
		if ( !nextLookup ) return;
		nextLookup = 1f;
		car = GetComponent<Car>();
		water = GetComponent<ICarWaterState>();
		damage = GetComponent<CarDamage>();
		hazards = GetComponent<IWindscreenHazardSource>();
		bodyRenderer = GetComponent<ModelRenderer>();
		if ( !windscreenPane.IsValid() )
			foreach ( var pane in GameObject.GetComponentsInChildren<CarGlassPane>( true ) )
				if ( pane.Windscreen ) { windscreenPane = pane; break; }
		if ( !glassRenderer.IsValid() )
			foreach ( var renderer in GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
				if ( renderer.GameObject.Tags.Has( "carglass" ) ) { glassRenderer = renderer; break; }
	}

	protected override void OnStart()
	{
		GetOrAddComponent<CarWindscreenRainMap>();
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor ) return;
		Lookup();
		var rain = Scene?.RenderAttributes?.GetFloat( "RainAmount" ) ?? 0f;
		var wetness = Scene?.RenderAttributes?.GetFloat( "Wetness" ) ?? 0f;
		var speedFrac = Scene?.RenderAttributes?.GetFloat( "CarSpeedFrac" ) ?? 0f;
		var splash = water.IsValid() ? water.SplashBurst : 0f;
		var splashSide = water.IsValid() ? water.SplashSide : 0f;
		var splashElapsed = water.IsValid() ? water.SplashElapsed : 99f;
		var wetHold = water.IsValid() ? water.WindscreenWetHold : 0f;
		if ( splash > 0.14f ) emergencyStrokes = Math.Max( emergencyStrokes, 3 );
		var effRain = rain * (1f + speedFrac * 0.25f);
		var targetMode = splash > 0.14f || emergencyStrokes > 0 || effRain >= 0.68f ? 3
			: effRain >= 0.24f ? 2 : effRain >= 0.025f || wetHold > 0.35f ? 1 : 0;
		if ( debugMode >= 0 && debugMode <= 3 ) targetMode = debugMode;
		var wash = hazards.IsValid() && hazards.Enabled && hazards.WindscreenWashing;
		if ( wash ) targetMode = 3;
		CurrentMode = targetMode;
		var cyclesPerSec = MathF.Max( 0.15f, CurrentMode >= 3 ? HighCyclesPerSec : LowCyclesPerSec );
		var dt = Time.Delta;
		if ( inStroke )
		{
			IsMoving = true;
			var prevPhase = strokePhase;
			strokePhase += dt * cyclesPerSec;
			if ( prevPhase < 0.5f && strokePhase >= 0.5f ) carriedDwell = 0f;
			if ( strokePhase >= 1f )
			{
				if ( emergencyStrokes > 0 ) emergencyStrokes--;
				if ( targetMode >= 2 )
				{
					strokePhase -= MathF.Floor( strokePhase );
					carriedDwell = 0f;
				}
				else
				{
					strokePhase = 0f;
					inStroke = false;
					IsMoving = false;
					dwellTimer = 0f;
					carriedDwell = 0f;
				}
			}
		}
		if ( !inStroke )
		{
			Angle01 = 0f;
			SweepDirection = 1f;
			IsMoving = false;
			dwellTimer = MathF.Min( dwellTimer + dt, 120f );
			carriedDwell = dwellTimer;
			if ( targetMode >= 2 || (targetMode == 1 && dwellTimer >= IntermittentPause) )
			{
				inStroke = true;
				strokePhase = 0f;
				carriedDwell = dwellTimer;
				dwellTimer = 0f;
			}
		}
		if ( inStroke )
		{
			IsMoving = true;
			SweepDirection = strokePhase < 0.5f ? 1f : -1f;
			var raw = strokePhase < 0.5f ? strokePhase * 2f : (1f - strokePhase) * 2f;
			Angle01 = MathX.Lerp( raw, 0.5f - 0.5f * MathF.Cos( raw * MathF.PI ), 0.35f );
		}
		var c = Vector4.Zero;
		var u = Vector4.Zero;
		var v = Vector4.Zero;
		var n = Vector4.Zero;
		var broken = damage.IsValid() && damage.IsWindscreenBroken;
		if ( windscreenPane.IsValid() && !broken )
		{
			var carTx = car.IsValid() ? car.WorldTransform : WorldTransform;
			var centreOs = carTx.PointToLocal( windscreenPane.WorldPosition );
			var halfU = MathF.Max( 4f, windscreenPane.Size.x * 0.5f + 0.5f );
			var halfV = MathF.Max( 4f, windscreenPane.Size.y * 0.5f + 0.5f );
			var leftOs = carTx.NormalToLocal( windscreenPane.WorldRotation.Left ).Normal;
			var upOs = carTx.NormalToLocal( windscreenPane.WorldRotation.Up ).Normal;
			var normalOs = carTx.NormalToLocal( windscreenPane.WorldRotation.Forward ).Normal;
			c = new Vector4( centreOs.x, centreOs.y, centreOs.z, 1f );
			u = new Vector4( leftOs.x / halfU, leftOs.y / halfU, leftOs.z / halfU, halfU );
			v = new Vector4( upOs.x / halfV, upOs.y / halfV, upOs.z / halfV, halfV );
			n = new Vector4( normalOs.x, normalOs.y, normalOs.z, 0f );
		}
		var isDryIdle = !inStroke && rain <= 0.001f && wetness <= 0.001f && splash <= 0.001f
			&& wetHold <= 0.001f && dwellTimer >= 25f;
		var reportedDwell = isDryIdle ? 120f : carriedDwell;
		var state = new Vector4( Angle01, SweepDirection, 0.5f / cyclesPerSec, reportedDwell );
		var splashState = new Vector4( splash, splashSide, (splash > 0.001f || wetHold > 0.001f) ? splashElapsed : 99f, wetHold );
		var visual = new Vector4( DrawShaderBlades ? 1f : 0f, inStroke || dwellTimer < 25f ? 1f : 0f, IsMoving ? 1f : 0f, 0f );
		var physical = DrivePhysicalBlades();
		if ( physical ) { visual.x = 0f; visual.w = 1f; }
		var driverPivot = ContactPivot( DriverPivot, DriverSweepDegrees, c, u, v );
		var passengerPivot = ContactPivot( PassengerPivot, PassengerSweepDegrees, c, u, v );
		var targetFog = c.w > 0f && hazards.IsValid() && hazards.Enabled ? hazards.FogLevel : 0f;
		condensation = targetFog > 0f && car.IsValid() && car.IsProxy
			? MathX.Approach( condensation, targetFog, dt * 0.7f ) : targetFog;
		var targetDirt = c.w > 0f && hazards.IsValid() && hazards.Enabled && !broken ? hazards.DirtAmount : 0f;
		dirt = targetDirt >= dirt || !(car.IsValid() && car.IsProxy)
			? targetDirt : MathX.Approach( dirt, targetDirt, dt * 2.2f );
		var dirtSeed = hazards.IsValid() ? hazards.DirtSeed : 0f;
		var dirtUniform = new Vector4( dirt, dirtSeed, 0f, 0f );
		WantsWaterShader = splashState.x > 0.001f || splashState.w > 0.001f || condensation > 0.001f
			|| (c.w > 0.5f && visual.x > 0.5f && visual.y > 0.5f);
		PaneC = c;
		PaneU = u;
		PaneV = v;
		PaneN = n;
		SplashState = splashState;
		Upload( glassRenderer, ref lastGlassUpload, c, u, v, n, state, splashState, visual, condensation, dirtUniform, driverPivot, passengerPivot );
		Upload( bodyRenderer, ref lastBodyUpload, c, u, v, n, state, splashState, visual, condensation, dirtUniform, driverPivot, passengerPivot );
	}

	static Vector3 ContactPivot( Vector3 pivot, float sweep, Vector4 c, Vector4 u, Vector4 v )
	{
		var d = pivot - new Vector3( c.x, c.y, c.z );
		return new( d.Dot( new Vector3( u.x, u.y, u.z ) ) * u.w,
			d.Dot( new Vector3( v.x, v.y, v.z ) ) * v.w + v.w, -sweep * MathF.PI / 180f );
	}

	bool DrivePhysicalBlades()
	{
		if ( !windscreenPane.IsValid() || !DriverBlade.IsValid() || !PassengerBlade.IsValid()
			|| DriverBlade.Model is null or { IsError: true } || PassengerBlade.Model is null or { IsError: true } ) return false;
		var normal = WorldTransform.NormalToLocal( windscreenPane.WorldRotation.Forward ).Normal;
		PoseBlade( DriverBlade.GameObject, DriverPivot, normal, DriverSweepDegrees * Angle01 );
		PoseBlade( PassengerBlade.GameObject, PassengerPivot, normal, PassengerSweepDegrees * Angle01 );
		return true;
	}

	static void PoseBlade( GameObject blade, Vector3 pivot, Vector3 axis, float angle )
	{
		var turn = Rotation.FromAxis( axis, angle );
		blade.LocalPosition = pivot - turn * pivot;
		blade.LocalRotation = turn;
	}

	void Upload( ModelRenderer renderer, ref UploadState last, Vector4 c, Vector4 u, Vector4 v, Vector4 n, Vector4 state, Vector4 splash,
		Vector4 visual, float condensationVal, Vector4 dirtUniform, Vector3 driverPivot, Vector3 passengerPivot )
	{
		if ( !renderer.IsValid() || !renderer.SceneObject.IsValid() ) return;
		var next = new UploadState
		{
			Target = renderer.SceneObject,
			C = c, U = u, V = v, N = n, State = state, Splash = splash, Visual = visual, Dirt = dirtUniform,
			DriverContact = DriverContact, PassengerContact = PassengerContact,
			DriverPivot = driverPivot, PassengerPivot = passengerPivot, Condensation = condensationVal,
		};
		if ( last.Equals( next ) ) return;
		last = next;

		var attrs = renderer.SceneObject.Attributes;
		attrs.Set( "WindscreenC", c );
		attrs.Set( "WindscreenU", u );
		attrs.Set( "WindscreenV", v );
		attrs.Set( "WindscreenN", n );
		attrs.Set( "WiperState", state );
		attrs.Set( "WiperSplash", splash );
		attrs.Set( "WiperVisual", visual );
		attrs.Set( "WiperDriverPivot", driverPivot );
		attrs.Set( "WiperPassengerPivot", passengerPivot );
		attrs.Set( "WiperDriverContact", DriverContact );
		attrs.Set( "WiperPassengerContact", PassengerContact );
		attrs.Set( "WindscreenCondensation", condensationVal );
		renderer.Attributes.Set( "WindscreenDirt", dirtUniform );
	}

	/// <summary>True while this car's windscreen needs the <c>D_GLASS_WATER</c> shader variant.</summary>
	internal bool WantsWaterShader { get; private set; }
	internal Vector4 PaneC { get; private set; }
	internal Vector4 PaneU { get; private set; }
	internal Vector4 PaneV { get; private set; }
	internal Vector4 PaneN { get; private set; }
	internal Vector4 SplashState { get; private set; }
	internal ModelRenderer GlassForRain => glassRenderer;

	protected override void OnDisabled()
	{
		WantsWaterShader = false;
		PaneC = default;
		PaneU = default;
		PaneV = default;
		PaneN = default;
		SplashState = default;
		dirt = 0f;
		lastGlassUpload = default;
		lastBodyUpload = default;
		if ( glassRenderer.IsValid() ) glassRenderer.Attributes.Set( "WindscreenDirt", Vector4.Zero );
		if ( bodyRenderer.IsValid() ) bodyRenderer.Attributes.Set( "WindscreenDirt", Vector4.Zero );
	}
}
