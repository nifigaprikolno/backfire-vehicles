using System;
using Sandbox;

public partial class Car
{
	[Sync] public bool FrontLeftTireDetached { get; set; }
	[Sync] public bool FrontRightTireDetached { get; set; }
	[Sync] public bool RearLeftTireDetached { get; set; }
	[Sync] public bool RearRightTireDetached { get; set; }

	/// <summary>Index follows FL, FR, RL, RR - the order used by CarCondition.</summary>
	public bool IsTireDetached( int wheel ) => wheel switch
	{
		0 => FrontLeftTireDetached,
		1 => FrontRightTireDetached,
		2 => RearLeftTireDetached,
		_ => RearRightTireDetached,
	};

	/// <summary>Owner-side result of a hard hit to the wheel; synced on the car object.</summary>
	public void DetachTire( int wheel )
	{
		if ( IsProxy )
			return;

		switch ( wheel )
		{
			case 0: FrontLeftTireDetached = true; break;
			case 1: FrontRightTireDetached = true; break;
			case 2: RearLeftTireDetached = true; break;
			default: RearRightTireDetached = true; break;
		}

		RefreshTireStates();
	}

	/// <summary>Owner-side refit of one wheel (the service puts a new tyre on the rim).</summary>
	public void RefitTire( int wheel )
	{
		if ( IsProxy )
			return;

		switch ( wheel )
		{
			case 0: FrontLeftTireDetached = false; break;
			case 1: FrontRightTireDetached = false; break;
			case 2: RearLeftTireDetached = false; break;
			default: RearRightTireDetached = false; break;
		}

		RefreshTireStates();
	}

	/// <summary>Called when the car is rebuilt for a new stage.</summary>
	public void RefitTires()
	{
		if ( IsProxy )
			return;

		FrontLeftTireDetached = FrontRightTireDetached = RearLeftTireDetached = RearRightTireDetached = false;
		RefreshTireStates();
	}

	/// <summary>Silently restores all four detached-tire flags from a cross-scene snapshot (owner only).</summary>
	public void SetDetachedTires( bool fl, bool fr, bool rl, bool rr )
	{
		if ( IsProxy )
			return;

		FrontLeftTireDetached = fl;
		FrontRightTireDetached = fr;
		RearLeftTireDetached = rl;
		RearRightTireDetached = rr;
		RefreshTireStates();
	}

	public float WheelRadiusFor( CarAxle axle, WheelState wheel )
	{
		if ( axle is null )
			return 0f;
		if ( wheel is null || !wheel.TireDetached )
			return axle.WheelRadius;

		return axle.WheelRadius * Math.Clamp( axle.FlatRadiusScale, 0.5f, 1f );
	}

	void RefreshTireStates()
	{
		if ( FrontAxle is not null )
		{
			FrontAxle.Left.TireDetached = FrontLeftTireDetached;
			FrontAxle.Right.TireDetached = FrontRightTireDetached;
		}
		if ( RearAxle is not null )
		{
			RearAxle.Left.TireDetached = RearLeftTireDetached;
			RearAxle.Right.TireDetached = RearRightTireDetached;
		}
	}
}
