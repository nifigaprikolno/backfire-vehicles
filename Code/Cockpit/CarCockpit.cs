using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Animates interior cabin gauges and the steering wheel from replicated vehicle state
/// (<see cref="Car"/> and <see cref="CarNetSync"/>): the steering wheel tracks front-wheel lock
/// and procedural dial needles display RPM, road speed, and engine temperature. Purely visual.
/// </summary>
[Title( "Car Cockpit" )]
[Category( "Vehicles" )]
[Icon( "speed" )]
public sealed class CarCockpit : Component
{
	// ---- steering wheel ----
	[Property, Title( "Wheel Model" ), Group( "Steering wheel" )] public Model WheelModel { get; set; }

	/// <summary>Centre of the steering wheel rim, car space.</summary>
	[Property, Group( "Steering wheel" )] public Vector3 WheelPivot { get; set; } = new Vector3( 13.37f, 12.43f, 25.08f );

	/// <summary>Direction of the steering column, car space (towards the driver). Does not need to be normalised.</summary>
	[Property, Group( "Steering wheel" )] public Vector3 WheelAxis { get; set; } = new Vector3( -0.888f, 0f, 0.459f );

	/// <summary>Degrees the steering wheel turns each way at full front-wheel lock.</summary>
	[Property, Group( "Steering wheel" ), Range( 90f, 900f )] public float LockDegrees { get; set; } = 135f;

	/// <summary>How quickly the wheel follows steering changes (1/s).</summary>
	[Property, Group( "Steering wheel" ), Range( 1f, 60f )] public float WheelResponse { get; set; } = 18f;

	[Property, Group( "Steering wheel" )] public bool InvertWheel { get; set; }

	// ---- dials ----
	[Property, Group( "Dials" )] public bool ShowNeedles { get; set; } = true;

	[Property, Group( "Dials" )] public Material WhiteMaterial { get; set; }
	[Property, Group( "Dials" )] public Material RedMaterial { get; set; }

	/// <summary>Full scale of the tachometer, RPM.</summary>
	[Property, Group( "Dials" )] public float TachMax { get; set; } = 7000f;

	/// <summary>Distance the needles float above the dial face, units.</summary>
	[Property, Group( "Dials" )] public float Lift { get; set; } = 0.12f;

	[Property, Group( "Dials" ), Range( 1f, 40f )] public float NeedleResponse { get; set; } = 14f;

	sealed class Dial
	{
		public Vector3 Pivot, U, V;
		public float Length, HalfWidth, ZeroAngle, PerUnit;
		public bool Red;
		public Func<float> Value;
		public float Min, Max;
		public GameObject Object;
		public float Shown;
		public bool Primed;
	}

	readonly List<Dial> dials = new();
	GameObject wheelObject;
	float wheelAngle;
	float lastWheelStepTime = -1f;

	/// <summary>Current visual rotation of the steering wheel, degrees (positive = counter-clockwise for the driver).</summary>
	public float WheelAngle => wheelAngle;

	/// <summary>Fastest angular speed the visual steering wheel turns, degrees per second.</summary>
	[Property, Group( "Steering wheel" ), Range( 90f, 2000f )] public float VisualMaxSpeed { get; set; } = 720f;

	static float? DevWheelDegrees;

	/// <summary>Dev: <c>backfire_wheel 120</c> holds the wheel at that angle (degrees), <c>backfire_wheel off</c> returns control to steering.</summary>
	[ConCmd( "backfire_wheel" )]
	public static void DevWheelCommand( string degrees = "off" )
	{
		DevWheelDegrees = float.TryParse( degrees, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d ) ? d : null;
		Log.Info( $"[Backfire] wheel: {(DevWheelDegrees.HasValue ? DevWheelDegrees.Value + " deg" : "free")}" );
	}

	Car car;
	CarNetSync sync;
	CarCondition condition;
	CarDamage damage;
	float temperature = 82f;

	protected override void OnStart()
	{
		if ( Scene.IsEditor )
			return;

		car = GetComponent<Car>();
		sync = GetComponent<CarNetSync>();
		condition = GetComponent<CarCondition>();
		damage = GetComponent<CarDamage>();
		if ( !car.IsValid() )
			return;

		DevWheelDegrees = null;
		BuildWheel();
		if ( ShowNeedles )
			BuildDials();
	}

	protected override void OnDestroy()
	{
		if ( wheelObject.IsValid() ) wheelObject.Destroy();
		foreach ( var d in dials )
			if ( d.Object.IsValid() )
				d.Object.Destroy();
		dials.Clear();
	}

	void BuildWheel()
	{
		var model = WheelModel;
		if ( model is null )
		{
			Log.Warning( "[Backfire] cockpit: steering wheel model not assigned" );
			return;
		}

		wheelObject = new GameObject( true, "Steering Wheel" );
		wheelObject.SetParent( GameObject, keepWorldPosition: false );
		wheelObject.NetworkMode = NetworkMode.Never;
		wheelObject.LocalPosition = Vector3.Zero;
		wheelObject.LocalRotation = Rotation.Identity;
		var wheelRenderer = wheelObject.Components.Create<ModelRenderer>();
		wheelRenderer.Model = model;
		wheelRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;
	}

	void BuildDials()
	{
		var white = WhiteMaterial;
		var red = RedMaterial;
		if ( white is null || red is null )
		{
			Log.Warning( "[Backfire] cockpit: needle materials not assigned" );
			return;
		}

		var u = new Vector3( 0f, -1f, 0f );
		var vCluster = new Vector3( 0.445f, 0f, 0.895f ).Normal;
		var vSmall = new Vector3( 0.416f, 0f, 0.909f ).Normal;

		// Tachometer
		dials.Add( new Dial
		{
			Pivot = new Vector3( 24.21f, 14.74f, 26.07f ), U = u, V = vCluster,
			Length = 1.5f, HalfWidth = 0.11f, ZeroAngle = 186f, PerUnit = -27.14f / 1000f,
			Value = () => car.EngineRPM, Min = 0f, Max = TachMax * 1.02f,
		} );

		// Speedometer
		dials.Add( new Dial
		{
			Pivot = new Vector3( 24.25f, 10.20f, 26.15f ), U = u, V = vCluster,
			Length = 2.0f, HalfWidth = 0.13f, ZeroAngle = 251f, PerUnit = -1.35f,
			Value = SpeedKmh, Min = 0f, Max = 240f,
		} );

		// Coolant temperature
		dials.Add( new Dial
		{
			Pivot = new Vector3( 22.41f, 1.55f, 12.95f ), U = u, V = vSmall,
			Length = 0.62f, HalfWidth = 0.05f, ZeroAngle = 139f + 0.96f * 50f, PerUnit = -0.96f, Red = true,
			Value = () => temperature, Min = 40f, Max = 160f,
		} );

		foreach ( var d in dials )
		{
			var go = new GameObject( true, d.Red ? "Needle Temp" : "Needle" );
			go.SetParent( GameObject, keepWorldPosition: false );
			go.NetworkMode = NetworkMode.Never;
			var needleRenderer = go.Components.Create<ModelRenderer>();
			needleRenderer.Model = NeedleModel( d, d.Red ? red : white );
			needleRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			d.Object = go;
			Place( d, d.ZeroAngle + d.PerUnit * d.Min );
		}
	}

	static Model NeedleModel( Dial d, Material material )
	{
		float l = d.Length, w = d.HalfWidth, t = d.Length * 0.18f;
		var p = new[] { new Vector3( l, 0f, 0f ), new Vector3( 0f, w, 0f ), new Vector3( -t, 0f, 0f ), new Vector3( 0f, -w, 0f ) };
		var vertices = new Vertex[4];
		for ( int i = 0; i < 4; i++ )
			vertices[i] = new Vertex( p[i], Vector3.Forward, Vector3.Right, new Vector4( 0.5f, 0.5f, 0f, 0f ) );

		var index = new[] { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 };
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Length, vertices );
		mesh.CreateIndexBuffer( index.Length, index );
		mesh.Bounds = BBox.FromPoints( p );
		return Model.Builder.AddMesh( mesh ).Create();
	}

	float SpeedKmh()
	{
		if ( car.IsProxy && sync.IsValid() )
			return MathF.Abs( sync.ForwardSpeed ) * Car.MetersPerUnit * 3.6f;
		return car.SpeedKmh;
	}

	void Place( Dial d, float angle )
	{
		var a = angle * (MathF.PI / 180f);
		var dir = (d.U * MathF.Cos( a ) + d.V * MathF.Sin( a )).Normal;
		var normal = Vector3.Cross( d.U, d.V ).Normal;
		d.Object.LocalPosition = d.Pivot + normal * Lift;
		d.Object.LocalRotation = Rotation.LookAt( dir, normal );
	}

	/// <summary>Updates the visual steering wheel angle at most once per frame so external IK never lags a frame behind.</summary>
	public void SyncWheel( float dt )
	{
		if ( !wheelObject.IsValid() || !car.IsValid() || Time.Now == lastWheelStepTime )
			return;
		lastWheelStepTime = Time.Now;

		var steer = car.FrontAxle?.Left?.SteerAngle ?? 0f;
		if ( !float.IsFinite( steer ) ) steer = 0f;
		if ( !float.IsFinite( wheelAngle ) ) wheelAngle = 0f;
		var target = Math.Clamp( steer / MathF.Max( 1f, car.MaxSteerAngle ), -1f, 1f ) * LockDegrees * (InvertWheel ? -1f : 1f);
		if ( DevWheelDegrees.HasValue && float.IsFinite( DevWheelDegrees.Value ) )
			target = DevWheelDegrees.Value;

		var safeDt = Math.Clamp( dt, 0f, 0.25f );
		var smoothed = MathX.Lerp( wheelAngle, target, 1f - MathF.Exp( -WheelResponse * safeDt ) );
		wheelAngle += Math.Clamp( smoothed - wheelAngle, -VisualMaxSpeed * safeDt, VisualMaxSpeed * safeDt );
		if ( !float.IsFinite( wheelAngle ) ) wheelAngle = 0f;

		var axis = WheelAxis.LengthSquared > 1e-6f ? WheelAxis.Normal : new Vector3( -0.888f, 0f, 0.459f ).Normal;
		var rotation = Rotation.FromAxis( axis, wheelAngle );
		wheelObject.LocalRotation = rotation;
		wheelObject.LocalPosition = WheelPivot - rotation * WheelPivot;
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor || !car.IsValid() )
			return;

		var dt = Time.Delta;
		SyncWheel( dt );

		var wear = condition.IsValid() ? condition.Engine : 0f;
		var radiator = damage.IsValid() ? damage.ZoneFront : 0f;
		var goal = 82f + 22f * Math.Clamp( wear, 0f, 1f ) + 10f * Math.Clamp( car.EngineLoad, 0f, 1f ) + 25f * Math.Clamp( radiator, 0f, 1f );
		if ( float.IsFinite( goal ) )
			temperature = MathX.Lerp( temperature, goal, 1f - MathF.Exp( -0.15f * dt ) );

		foreach ( var d in dials )
		{
			if ( !d.Object.IsValid() )
				continue;

			var raw = d.Value();
			if ( !float.IsFinite( raw ) )
				raw = d.Min;
			var value = Math.Clamp( raw, d.Min, d.Max );
			if ( !d.Primed )
			{
				d.Shown = value;
				d.Primed = true;
			}
			d.Shown = MathX.Lerp( d.Shown, value, 1f - MathF.Exp( -NeedleResponse * dt ) );
			Place( d, d.ZeroAngle + d.PerUnit * d.Shown );
		}
	}
}
