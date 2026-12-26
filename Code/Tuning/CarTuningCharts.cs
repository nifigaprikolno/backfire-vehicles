using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Computes live telemetry chart series (gearing sawtooth, dyno crank torque, aero downforce,
/// nitrous tank drain) directly from a <see cref="Car"/> and its <see cref="CarNitro"/> component,
/// and converts normalized polylines into rotated percent-space segments for UI rendering.
/// </summary>
public static class CarTuningCharts
{
	/// <summary>One piece of a polyline in percent of the plot box (transform-origin: left center).</summary>
	public readonly record struct Seg( float Left, float Top, float Width, float Angle );

	/// <summary>A named, coloured line ready to render.</summary>
	public readonly record struct Series( string Label, string Color, IReadOnlyList<Seg> Segments );

	/// <summary>An axis tick: normalized position (0..1) and label.</summary>
	public readonly record struct Tick( float At, string Label );

	const float PlotLeft = 10f;
	const float PlotRight = 98f;
	const float PlotTop = 6f;
	const float PlotBottom = 88f;

	/// <summary>
	/// Converts normalized points (x and y in 0..1, y pointing up) into rotated segments with
	/// a small sub-pixel overlap so rasterization rounding leaves no gaps.
	/// </summary>
	public static List<Seg> Polyline( IReadOnlyList<Vector2> points, float aspect = 2.73f )
	{
		var segs = new List<Seg>();
		if ( points is null || points.Count < 2 )
			return segs;

		for ( var i = 0; i < points.Count - 1; i++ )
		{
			var a = ToBox( points[i] );
			var b = ToBox( points[i + 1] );

			var dx_pct = b.x - a.x;
			var dy_pct = b.y - a.y;

			var dx = dx_pct * aspect;
			var dy = dy_pct;
			var len = MathF.Sqrt( dx * dx + dy * dy );
			if ( len < 0.0001f )
				continue;

			var w_pct = (len / aspect) + 0.18f;
			var angle_deg = MathX.RadianToDegree( MathF.Atan2( dy, dx ) );

			segs.Add( new Seg(
				MathF.Round( a.x, 3 ),
				MathF.Round( a.y, 3 ),
				MathF.Round( w_pct, 3 ),
				MathF.Round( angle_deg, 2 ) ) );
		}

		return segs;
	}

	/// <summary>Normalized point to percent position inside the plot box (y flipped so 0 is bottom).</summary>
	public static Vector2 ToBox( Vector2 p ) => new(
		PlotLeft + MathX.Clamp( p.x, 0f, 1f ) * (PlotRight - PlotLeft),
		PlotBottom - MathX.Clamp( p.y, 0f, 1f ) * (PlotBottom - PlotTop) );

	// ---- DRIVETRAIN: road speed against engine speed, one line per gear -----------------------------

	static readonly string[] GearColors =
		{ "#ff6b6b", "#ffb24d", "#ffe14d", "#7dffb2", "#7dd6ff", "#b98cff", "#ff9ed2", "#9effc8" };

	public static List<Series> Gearing( Car car, out List<Tick> xTicks, out List<Tick> yTicks, out string yUnit )
	{
		xTicks = new List<Tick>();
		yTicks = new List<Tick>();
		yUnit = "km/h";

		var series = new List<Series>();
		if ( !car.IsValid() || car.GearRatios is null || car.GearRatios.Length == 0 )
			return series;

		var redline = MathF.Max( car.RedlineRPM, 1000f );
		var radius = WheelRadius( car );
		var final = MathF.Max( car.FinalDriveRatio, 0.01f );

		float SpeedAt( float rpm, float ratio )
		{
			var wheelRpm = rpm / MathF.Max( ratio * final, 0.001f );
			var metresPerMin = wheelRpm * MathF.Tau * (radius / 39.37f);
			return metresPerMin * 60f / 1000f;
		}

		var top = car.GearRatios.Select( r => SpeedAt( redline, r ) ).DefaultIfEmpty( 1f ).Max();
		if ( top < 1f )
			top = 1f;

		for ( var g = 0; g < car.GearRatios.Length; g++ )
		{
			var ratio = car.GearRatios[g];
			var pts = new List<Vector2>();

			for ( var rpm = car.IdleRPM; rpm <= redline; rpm += (redline - car.IdleRPM) / 16f )
				pts.Add( new Vector2( (rpm - car.IdleRPM) / (redline - car.IdleRPM), SpeedAt( rpm, ratio ) / top ) );

			series.Add( new Series( $"GEAR {g + 1} — {ratio:0.00}", GearColors[g % GearColors.Length],
				Polyline( pts ) ) );
		}

		for ( var k = 0; k <= 4; k++ )
		{
			var f = k / 4f;
			xTicks.Add( new Tick( f, $"{(car.IdleRPM + f * (redline - car.IdleRPM)) / 1000f:0.0}k" ) );
			yTicks.Add( new Tick( f, $"{top * f:0}" ) );
		}

		return series;
	}

	// ---- ECU: dyno crank torque ---------------------------------------------------------------------

	/// <summary>Crank torque across the rev range, evaluated directly from <see cref="Car.CrankTorqueAt"/>.</summary>
	public static Series Dyno( Car car, out List<Tick> xTicks, out List<Tick> yTicks, out float peakTorque, out float peakRpm )
	{
		xTicks = new List<Tick>();
		yTicks = new List<Tick>();
		peakTorque = 0f;
		peakRpm = 0f;

		if ( !car.IsValid() )
			return new Series( "TORQUE", "#beebff", Array.Empty<Seg>() );

		var redline = MathF.Max( car.RedlineRPM, 1000f );
		var idle = car.IdleRPM;

		var samples = new List<(float Rpm, float Torque)>();
		for ( var i = 0; i <= 24; i++ )
		{
			var rpm = idle + (redline - idle) * i / 24f;
			samples.Add( (rpm, car.CrankTorqueAt( rpm )) );
		}

		var max = samples.Max( s => s.Torque );
		if ( max <= 0.001f )
			max = 1f;

		var best = samples.OrderByDescending( s => s.Torque ).First();
		peakTorque = best.Torque;
		peakRpm = best.Rpm;

		var pts = samples
			.Select( s => new Vector2( (s.Rpm - idle) / (redline - idle), s.Torque / max ) )
			.ToList();

		for ( var k = 0; k <= 4; k++ )
		{
			var f = k / 4f;
			xTicks.Add( new Tick( f, $"{(idle + f * (redline - idle)) / 1000f:0.0}k" ) );
			yTicks.Add( new Tick( f, $"{max * f:0}" ) );
		}

		return new Series( "CRANK TORQUE", "#beebff", Polyline( pts ) );
	}

	// ---- AERO: downforce against speed --------------------------------------------------------------

	public static List<Series> Downforce( Car car, out List<Tick> xTicks, out List<Tick> yTicks )
	{
		xTicks = new List<Tick>();
		yTicks = new List<Tick>();

		var series = new List<Series>();
		if ( !car.IsValid() )
			return series;

		var maxSpeed = MathF.Max( car.MaxSpeed, 1f );
		var front = car.FrontDownforceStrength;
		var rear = car.RearDownforceStrength;
		var peak = MathF.Max( MathF.Max( front, rear ), 0.001f );

		float Shape( float frac ) => car.DownforceCurve.Length > 0
			? car.DownforceCurve.Evaluate( frac )
			: frac;

		var frontPts = new List<Vector2>();
		var rearPts = new List<Vector2>();
		for ( var i = 0; i <= 20; i++ )
		{
			var f = i / 20f;
			var shape = Shape( f );
			frontPts.Add( new Vector2( f, shape * front / peak ) );
			rearPts.Add( new Vector2( f, shape * rear / peak ) );
		}

		series.Add( new Series( "FRONT DOWNFORCE", "#beebff", Polyline( frontPts ) ) );
		series.Add( new Series( "REAR DOWNFORCE", "#ffbe3c", Polyline( rearPts ) ) );

		for ( var k = 0; k <= 4; k++ )
		{
			var f = k / 4f;
			xTicks.Add( new Tick( f, $"{maxSpeed * f / 39.37f * 3.6f:0}" ) );
			yTicks.Add( new Tick( f, $"{f * 100f:0}%" ) );
		}

		return series;
	}

	public static string AeroBalance( Car car )
	{
		if ( !car.IsValid() )
			return "—";

		var front = car.FrontDownforceStrength;
		var rear = car.RearDownforceStrength;
		var total = front + rear;
		if ( total <= 0.001f )
			return "NONE";

		var rearShare = rear / total;
		return rearShare > 0.58f ? "REAR HEAVY" : rearShare < 0.42f ? "FRONT HEAVY" : "NEUTRAL";
	}

	public static float AeroRearPercent( Car car )
	{
		if ( !car.IsValid() )
			return 50f;

		var total = car.FrontDownforceStrength + car.RearDownforceStrength;
		return total <= 0.001f ? 50f : car.RearDownforceStrength / total * 100f;
	}

	// ---- NITROUS: tank drain duration & shot force (via CarNitro) -----------------------------------

	public static List<Series> NitroDrain( Car car, out List<Tick> yTicks, out float seconds )
	{
		yTicks = new List<Tick>();
		seconds = 0f;
		var series = new List<Series>();

		var nitro = car.IsValid() ? car.Nitro : null;
		if ( !nitro.IsValid() || nitro.DrainRate <= 0.001f )
			return series;

		seconds = nitro.MaxCharge / nitro.DrainRate;

		var pts = new List<Vector2> { new( 0f, 1f ), new( 1f, 0f ) };
		series.Add( new Series( "TANK LEVEL", "#ff8c4b", Polyline( pts ) ) );

		var flowNorm = MathX.Clamp( (nitro.Force - 70f) / 70f, 0.2f, 1f );
		var thrustPts = new List<Vector2> { new( 0f, flowNorm ), new( 1f, flowNorm ) };
		series.Add( new Series( "SHOT POWER", "#7dd6ff", Polyline( thrustPts ) ) );

		for ( var k = 0; k <= 4; k++ )
			yTicks.Add( new Tick( k / 4f, $"{k / 4f * 100f:0}%" ) );

		return series;
	}

	static float WheelRadius( Car car )
	{
		var rear = car.RearAxle?.WheelRadius ?? 0f;
		var front = car.FrontAxle?.WheelRadius ?? 0f;
		var r = rear > 0.01f ? rear : front;
		return r > 0.01f ? r : 12f;
	}
}
