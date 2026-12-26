using System;
using System.Linq;

/// <summary>
/// ECU and turbo curve tuning model and budget math — pure C# with no UI dependencies.
/// Works in percent (0..100) across <see cref="NodeCount"/> normalized RPM nodes and enforces
/// per-part floor/ceiling bands plus constant-area budget redistribution when editing curves.
/// </summary>
public static class EcuTuning
{
	/// <summary>
	/// One ECU or turbo part's floor/ceiling band, in percent, at the two ends of the rev range.
	/// <see cref="BoundsAt"/> interpolates between them with the part kind's shape curve.
	/// <see cref="Key"/> matches <c>EcuTier</c>/<c>TurboTier</c> enum names ("Stock", "Sport", "Stage2", ...).
	/// </summary>
	public sealed class PartLimits
	{
		public string Key { get; set; } = "";
		public string Name { get; set; } = "";
		public float FloorStart { get; set; }
		public float FloorEnd { get; set; }
		public float CeilStart { get; set; }
		public float CeilEnd { get; set; }
		public bool Locked { get; set; }
	}

	/// <summary>8 evenly spaced control points across the normalized rev range (i / 7).</summary>
	public const int NodeCount = 8;

	/// <summary>Saturating ECU response curve across normalized RPM fraction <paramref name="t"/>.</summary>
	public static float ShapeEcu( float t ) => 1f - MathF.Exp( -3.2f * t );

	/// <summary>S-curve turbo boost response across normalized RPM fraction <paramref name="t"/>.</summary>
	public static float ShapeTurbo( float t ) => 1f / (1f + MathF.Exp( -9f * (t - 0.5f) ));

	static float Shape( bool turbo, float t ) => turbo ? ShapeTurbo( t ) : ShapeEcu( t );

	/// <summary>
	/// Hardware band at rev-fraction <paramref name="t"/> for <paramref name="lim"/>.
	/// The ECU mid-range floor bonus is added after shape interpolation, then <c>Min(floor, ceil - 2)</c> is applied last.
	/// </summary>
	public static (float floor, float ceil) BoundsAt( bool turbo, float t, PartLimits lim )
	{
		var k = Shape( turbo, t );

		const float spoolStart = (2500f - 1000f) / 6500f; // 0.2308
		var spoolT = turbo ? MathF.Max( 0f, (t - spoolStart) / (1f - spoolStart) ) : t;
		var kFloor = turbo ? ShapeTurbo( spoolT ) : k;

		var floor = lim.FloorStart + (lim.FloorEnd - lim.FloorStart) * kFloor;
		var ceil = lim.CeilStart + (lim.CeilEnd - lim.CeilStart) * k;

		if ( !turbo )
			floor += MathF.Sin( MathF.PI * t ) * 40f + MathF.Pow( t, 3f ) * 15f;

		return (MathF.Min( floor, ceil - 2f ), ceil);
	}

	static float NeutralFill( bool turbo ) => turbo ? 0.58f : 0.62f;

	/// <summary>Fixed curve sum budget for the given part so tuning shifts torque rather than inflating everything to ceiling.</summary>
	public static float CurveBudget( bool turbo, int n, PartLimits lim )
	{
		var fill = NeutralFill( turbo );
		var sum = 0f;
		for ( var i = 0; i < n; i++ )
		{
			var b = BoundsAt( turbo, i / (float)(n - 1), lim );
			sum += b.floor + (b.ceil - b.floor) * fill;
		}
		return sum;
	}

	/// <summary>
	/// Clamps every node into its band and redistributes the delta across unlocked nodes so the total
	/// matches <see cref="CurveBudget"/>. Pass <paramref name="lockedIdx"/> = -1 to allow all nodes to move.
	/// </summary>
	public static float[] ApplyBudget( bool turbo, float[] arr, int lockedIdx, PartLimits lim )
	{
		var n = arr.Length;
		var budget = CurveBudget( turbo, n, lim );
		var bounds = new (float floor, float ceil)[n];
		for ( var i = 0; i < n; i++ )
			bounds[i] = BoundsAt( turbo, i / (float)(n - 1), lim );

		var outv = new float[n];
		for ( var i = 0; i < n; i++ )
			outv[i] = Math.Clamp( arr[i], bounds[i].floor, bounds[i].ceil );

		for ( var pass = 0; pass < 6; pass++ )
		{
			var diff = outv.Sum() - budget;
			if ( MathF.Abs( diff ) < 0.05f )
				break;

			var room = new float[n];
			for ( var i = 0; i < n; i++ )
				room[i] = i == lockedIdx ? 0f
					: diff > 0 ? outv[i] - bounds[i].floor
					: bounds[i].ceil - outv[i];

			var total = room.Sum();
			if ( total < 0.05f )
				break;

			for ( var i = 0; i < n; i++ )
				outv[i] = Math.Clamp( outv[i] - diff * (room[i] / total), bounds[i].floor, bounds[i].ceil );
		}

		return outv;
	}

	/// <summary>Point-wise clamp into the current band followed by an unlocked budget pass.</summary>
	public static float[] ClampCurve( bool turbo, float[] arr, PartLimits lim ) =>
		ApplyBudget( turbo, arr, -1, lim );

	/// <summary>
	/// Evaluates a single drag sample against a fixed snapshot <paramref name="dragBase"/> taken at grab time,
	/// pulling immediate neighbors along and counter-leaning distant points before enforcing the curve budget.
	/// </summary>
	public static float[] DragTo( bool turbo, float[] dragBase, int draggedIndex, float targetValue, PartLimits lim )
	{
		var n = dragBase.Length;
		var maxDist = n - 1;
		var bi = BoundsAt( turbo, draggedIndex / (float)maxDist, lim );
		var target = Math.Clamp( targetValue, bi.floor, bi.ceil );
		var delta = target - dragBase[draggedIndex];

		var next = new float[n];
		for ( var j = 0; j < n; j++ )
		{
			if ( j == draggedIndex )
			{
				next[j] = target;
				continue;
			}

			var d = Math.Abs( j - draggedIndex );
			var weight = d == 1 ? 0.55f
				: d == 2 ? 0f
				: -0.36f * ((d - 2) / MathF.Max( 1, maxDist - 2 ));

			var b = BoundsAt( turbo, j / (float)maxDist, lim );
			next[j] = Math.Clamp( dragBase[j] + delta * weight, b.floor, b.ceil );
		}

		return ApplyBudget( turbo, next, draggedIndex, lim );
	}
}
