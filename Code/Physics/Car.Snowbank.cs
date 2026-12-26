using System;
using Sandbox;

/// <summary>
/// Viscous snowbank contact (Sweden / Nordic curated stages), soft snow shoulder/wall drag and flank cushioning:
/// a snowbank is soft, so
///  - a wheel ploughing through it is dragged back progressively with speed and harder still when it slides sideways
///    (slip angle), and a wheel embedded deep on the bank's face while heading steeply into it is pulled in a little -
///    the snow takes the car, it does not throw it back;
///  - the chassis or a wheel meeting the bank's flank is cushioned: the wheel-on-wall shove is cut, the rebound off the
///    flank is soaked up within a few steps and sliding along it scrapes speed off, so the driver can lean the car's
///    side on a bank through a corner instead of bouncing off it like concrete.
/// Matched by surface name: "snowbank" (surfaces/snowbank.surface) and any "deep_snow"/"deepsnow" surface. Tyre grip itself
/// still comes from <see cref="SurfaceGripOverrides"/> (the "snow" entry catches "snowbank" by substring).
/// </summary>
public partial class Car
{
	/// <summary>Master switch for the viscous snowbank response.</summary>
	[Property, Group( "Snowbank" )] public bool SnowbankPhysics { get; set; } = true;

	/// <summary>Drag of one wheel in the bank at walking pace, in g of a quarter of the car's mass.</summary>
	[Property, Group( "Snowbank" ), Range( 0f, 0.5f )] public float SnowbankBaseDrag { get; set; } = 0.02f;

	/// <summary>Extra drag of one wheel at <see cref="SnowbankDragSpeed"/>, g. Grows as speed^1.5 (progressive plough).</summary>
	[Property, Group( "Snowbank" ), Range( 0f, 1f )] public float SnowbankSpeedDrag { get; set; } = 0.22f;

	/// <summary>Speed (units/s) at which <see cref="SnowbankSpeedDrag"/> is fully reached: 1100 = ~100 km/h.</summary>
	[Property, Group( "Snowbank" )] public float SnowbankDragSpeed { get; set; } = 1100f;

	/// <summary>Extra drag of one wheel sliding fully sideways through the bank, g (times the sine of its slip angle).</summary>
	[Property, Group( "Snowbank" ), Range( 0f, 1f )] public float SnowbankSlipDrag { get; set; } = 0.28f;

	/// <summary>Pull into the bank of one deeply embedded wheel heading steeply into it, g. Mild by design.</summary>
	[Property, Group( "Snowbank" ), Range( 0f, 0.3f )] public float SnowbankPull { get; set; } = 0.06f;

	/// <summary>Share of the wheel-on-wall shove that survives against a snowbank flank (1 = concrete).</summary>
	[Property, Group( "Snowbank" ), Range( 0f, 1f )] public float SnowbankWallPush { get; set; } = 0.3f;

	/// <summary>How fast (1/s) the rebound off a snowbank flank is soaked up: 18 kills ~95% of it in 1/6 s.</summary>
	[Property, Group( "Snowbank" )] public float SnowbankCushion { get; set; } = 18f;

	/// <summary>Drag of the flank scraping along the bank, g, at <see cref="SnowbankDragSpeed"/>.</summary>
	[Property, Group( "Snowbank" ), Range( 0f, 1f )] public float SnowbankScrapeDrag { get; set; } = 0.16f;

	/// <summary>Wheels in a snowbank on the last physics step.</summary>
	public int SnowbankWheels { get; private set; }

	/// <summary>True while a wheel or the chassis is in, or leaning on, a snowbank.</summary>
	public bool InSnowbank => SnowbankWheels > 0 || snowbankFlankTime < SnowbankFlankHold;

	const float SnowbankFlankHold = 0.15f;
	TimeSince snowbankFlankTime = 999f;
	Vector3 snowbankFlankNormal;

	/// <summary>True for the soft-snow surfaces this response applies to.</summary>
	public static bool IsSnowbankSurface( string name )
		=> !string.IsNullOrEmpty( name )
			&& (name.Contains( "snowbank", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "deep_snow", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "deepsnow", StringComparison.OrdinalIgnoreCase ));

	public static bool IsSnowbankSurface( Surface surface ) => surface is not null && IsSnowbankSurface( surface.ResourceName );

	/// <summary>
	/// A wheel's suspension sweep met a snowbank's face steep enough to count as a wall: the shove it gets is cut to
	/// <see cref="SnowbankWallPush"/> and the contact counts as the flank leaning on the bank.
	/// </summary>
	float SnowbankWallScale( Surface surface, Vector3 hitPosition, Vector3 normal )
	{
		if ( !SnowbankPhysics || !IsSnowbankSurface( surface ) )
			return 1f;
		NoteSnowbankFlank( hitPosition, normal );
		return Math.Clamp( SnowbankWallPush, 0f, 1f );
	}

	/// <summary>Chassis contact (collision callbacks): remembers a snowbank flank the body is leaning on.</summary>
	void NoteSnowbankCollision( Collision collision )
	{
		if ( !SnowbankPhysics )
			return;
		Surface surface = null;
		try { surface = collision.Other.Shape?.Surface; } catch { }
		if ( !IsSnowbankSurface( surface ) )
			return;
		NoteSnowbankFlank( collision.Contact.Point, collision.Contact.Normal );
	}

	void NoteSnowbankFlank( Vector3 point, Vector3 normal )
	{
		// out of the bank, towards the car, and flattened: the cushion acts across the bank, the suspension owns vertical
		var n = normal.Normal;
		if ( Vector3.Dot( n, WorldPosition - point ) < 0f )
			n = -n;
		var h = n.WithZ( 0f );
		if ( h.Length < 0.3f )
			return; // the top of the bank: that is ground, the wheels handle it
		snowbankFlankNormal = h.Normal;
		snowbankFlankTime = 0f;
	}

	/// <summary>Runs every physics step after the axles: wheel plough drag and pull, then the flank cushion and scrape.</summary>
	void ApplySnowbankContact()
	{
		SnowbankWheels = 0;
		if ( !SnowbankPhysics || Rigidbody is null || !Rigidbody.MotionEnabled )
			return;

		var dt = MathF.Max( Time.Delta, 1e-4f );
		var g = Scene.PhysicsWorld.Gravity.Length;
		var quarter = Rigidbody.Mass * 0.25f;

		SnowbankWheel( FrontAxle, FrontAxle.Left, g, quarter, dt );
		SnowbankWheel( FrontAxle, FrontAxle.Right, g, quarter, dt );
		SnowbankWheel( RearAxle, RearAxle.Left, g, quarter, dt );
		SnowbankWheel( RearAxle, RearAxle.Right, g, quarter, dt );

		if ( snowbankFlankTime < SnowbankFlankHold )
			SnowbankFlank( g, dt );
	}

	void SnowbankWheel( CarAxle axle, WheelState wheel, float g, float quarter, float dt )
	{
		if ( axle is null || wheel is null || !wheel.IsGrounded || !IsSnowbankSurface( wheel.SurfaceName ) )
			return;
		SnowbankWheels++;

		var n = wheel.HitNormal.LengthSquared > 1e-6f ? wheel.HitNormal.Normal : Vector3.Up;
		var v = Rigidbody.GetVelocityAtPoint( wheel.HitPosition );
		var vPlane = v - n * Vector3.Dot( v, n );
		var speed = vPlane.Length;
		if ( speed < 1f )
			return;
		var dir = vPlane / speed;

		// slip angle from the wheel's own steered lateral axis
		var right = wheel.ContactRight.LengthSquared > 1e-6f ? wheel.ContactRight : WorldRotation.Right;
		right -= n * Vector3.Dot( right, n );
		right = right.LengthSquared > 1e-6f ? right.Normal : WorldRotation.Right;
		var sinSlip = MathF.Abs( Vector3.Dot( dir, right ) );

		var speedT = Math.Clamp( speed / MathF.Max( SnowbankDragSpeed, 1f ), 0f, 1.6f );
		var lowSpeedScale = speed < 180f ? Math.Clamp( speed / 180f, 0.15f, 1f ) : 1f;
		var decel = g * (SnowbankBaseDrag
			+ SnowbankSpeedDrag * speedT * MathF.Sqrt( speedT )
			+ SnowbankSlipDrag * sinSlip * Math.Clamp( speed / 400f, 0f, 1f )) * lowSpeedScale;
		// drag only ever slows the contact: never more than half its speed in one step
		decel = MathF.Min( decel, speed / dt * 0.5f );

		// at the hub rather than the ground plane: the snow grabs the tyre's face, and less pitch moment under the CG
		var at = wheel.HitPosition + n * (WheelRadiusFor( axle, wheel ) * 0.6f);
		Rigidbody.ApplyForceAt( at, -dir * (decel * quarter) );

		// embedded deep on the bank's face and heading steeply into it: the bank pulls the car in a little
		if ( SnowbankPull <= 0f )
			return;
		var faceH = n.WithZ( 0f );
		var tilt = faceH.Length; // sine of the face's slope
		if ( tilt < 0.2f )
			return;
		var into = -faceH / tilt;
		var vH = v.WithZ( 0f );
		var vHLen = vH.Length;
		if ( vHLen < 60f )
			return;
		var heading = Vector3.Dot( vH / vHLen, into );
		var deep = Math.Clamp( (tilt - 0.2f) / 0.35f, 0f, 1f );
		var steep = Math.Clamp( (heading - 0.35f) / 0.5f, 0f, 1f );
		var pull = g * SnowbankPull * deep * steep;
		if ( pull > 0f )
			Rigidbody.ApplyForceAt( at, into * (pull * quarter) );
	}

	void SnowbankFlank( float g, float dt )
	{
		var nOut = snowbankFlankNormal;
		var vel = Rigidbody.Velocity;

		// cushion: soak up high-speed rebound off the bank (no concrete bounce), never trap slow escapes back to road
		var vn = Vector3.Dot( vel, nOut );
		if ( vn > 160f )
		{
			var excess = vn - 160f;
			var keep = MathF.Exp( -MathF.Max( SnowbankCushion, 0f ) * dt );
			vel -= nOut * (excess * (1f - keep));
			Rigidbody.Velocity = vel;
		}

		// scrape: sliding along the bank ploughs snow off its face (only above crawling speed)
		var along = vel - nOut * Vector3.Dot( vel, nOut );
		along = along.WithZ( 0f );
		var s = along.Length;
		if ( s > 120f && SnowbankScrapeDrag > 0f )
		{
			var scrapeT = Math.Clamp( (s - 120f) / 260f, 0f, 1f );
			var decel = g * SnowbankScrapeDrag * Math.Clamp( s / MathF.Max( SnowbankDragSpeed, 1f ), 0.25f, 1.2f ) * scrapeT;
			decel = MathF.Min( decel, s / dt * 0.5f );
			Rigidbody.ApplyForce( -along / s * (decel * Rigidbody.Mass) );
		}

		// a soft bank has no hard edge to lever the car into a spin or a roll: bleed the kick out of the body rates
		var w = Rigidbody.AngularVelocity;
		var up = WorldRotation.Up;
		var yaw = up * Vector3.Dot( w, up );
		var tumble = w - yaw;
		Rigidbody.AngularVelocity = yaw * MathF.Exp( -1.2f * dt ) + tumble * MathF.Exp( -4f * dt );
	}
}
