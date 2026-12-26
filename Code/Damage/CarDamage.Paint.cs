using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>
/// Scratches and scuffs drawn directly by <c>car_paint.shader</c> via its <c>PaintMark0..15</c>
/// attributes. Each renderer receives marks within its bounds in model rest space so only painted
/// surfaces render them without bleeding onto tyres, rims, or black trim.
/// </summary>
public sealed partial class CarDamage
{
	/// <summary>
	/// Lay scratches and scuffs as decals instead of shader marks (for cars not using <c>car_paint.shader</c>).
	/// </summary>
	[Property, Group( "Marks" )] public bool PaintMarkDecals { get; set; } = false;

	struct PaintMark
	{
		public Vector3 Centre, Normal, Along;
		public float HalfLength, Width, Force, Seed;
		public int Kind;
	}

	const int MaxPaintMarks = 16;
	const float MaxScratchHalfLength = 42f;
	const float MaxScuffRadius = 14f;

	readonly Dictionary<ModelRenderer, List<PaintMark>> paintMarks = new();
	readonly Dictionary<ModelRenderer, SceneObject> paintMarksUploaded = new();
	readonly HashSet<ModelRenderer> paintMarksDirty = new();
	TimeSince sincePaintMarksUpload;

	static readonly string[] PaintMarkP =
	{
		"PaintMark0P", "PaintMark1P", "PaintMark2P", "PaintMark3P",
		"PaintMark4P", "PaintMark5P", "PaintMark6P", "PaintMark7P",
		"PaintMark8P", "PaintMark9P", "PaintMark10P", "PaintMark11P",
		"PaintMark12P", "PaintMark13P", "PaintMark14P", "PaintMark15P"
	};
	static readonly string[] PaintMarkN =
	{
		"PaintMark0N", "PaintMark1N", "PaintMark2N", "PaintMark3N",
		"PaintMark4N", "PaintMark5N", "PaintMark6N", "PaintMark7N",
		"PaintMark8N", "PaintMark9N", "PaintMark10N", "PaintMark11N",
		"PaintMark12N", "PaintMark13N", "PaintMark14N", "PaintMark15N"
	};
	static readonly string[] PaintMarkA =
	{
		"PaintMark0A", "PaintMark1A", "PaintMark2A", "PaintMark3A",
		"PaintMark4A", "PaintMark5A", "PaintMark6A", "PaintMark7A",
		"PaintMark8A", "PaintMark9A", "PaintMark10A", "PaintMark11A",
		"PaintMark12A", "PaintMark13A", "PaintMark14A", "PaintMark15A"
	};

	[Rpc.Broadcast]
	void AddPaintMark( int kind, Vector3 position, Vector3 inward, Vector3 along, float scale, float force, int variant )
	{
		var world = WorldTransform;
		var scratch = kind == (int)MarkKind.Scratch;

		var rest = position - MetalShift( position );

		var at = world.PointToWorld( rest );
		var outWs = world.NormalToWorld( -inward.Normal );
		var alongWs = along.LengthSquared > 0.0001f ? world.NormalToWorld( along.Normal ) : Vector3.Zero;
		var halfLength = scratch ? 5f + 6.5f * scale : 0f;
		var width = scratch ? 1.4f + 2.1f * scale : 2.6f + 3.4f * scale;
		var reach = halfLength + width + 2f;

		var laid = 0;
		foreach ( var r in GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( !r.IsValid() || r.Model is null || r is SkinnedModelRenderer || r.GameObject.Tags.Has( "carglass" ) )
				continue;
			var t = r.WorldTransform;
			var local = t.PointToLocal( at );
			if ( !r.Model.Bounds.Grow( reach ).Contains( local ) )
				continue;

			var mark = new PaintMark
			{
				Kind = kind,
				Centre = local,
				Normal = t.NormalToLocal( outWs ).Normal,
				Along = alongWs.LengthSquared > 0f ? t.NormalToLocal( alongWs ).Normal : Vector3.Zero,
				HalfLength = halfLength,
				Width = width,
				Force = Math.Clamp( force, 0f, 1f ),
				Seed = (Math.Abs( variant ) % 9973) * 0.01f,
			};
			if ( !paintMarks.TryGetValue( r, out var list ) )
				paintMarks[r] = list = new List<PaintMark>();
			LayPaintMark( list, mark );
			paintMarksDirty.Add( r );
			laid++;
		}
		if ( laid > 0 )
			BumpExterior();
		Log.Info( $"[Backfire] damage: paint {(MarkKind)kind} at {position} force {force:F2} scale {scale:F2} on {laid} models" );
	}

	static void LayPaintMark( List<PaintMark> list, PaintMark m )
	{
		for ( int k = list.Count - 1; k >= 0; k-- )
		{
			var o = list[k];
			if ( o.Kind != m.Kind || Vector3.Dot( o.Normal, m.Normal ) < 0.8f )
				continue;

			var rel = m.Centre - o.Centre;
			if ( m.Kind == (int)MarkKind.Scratch )
			{
				if ( o.Along.LengthSquared < 0.5f || m.Along.LengthSquared < 0.5f || MathF.Abs( Vector3.Dot( o.Along, m.Along ) ) < 0.85f )
					continue;
				var a = Vector3.Dot( rel, o.Along );
				var across = (rel - o.Along * a - o.Normal * Vector3.Dot( rel, o.Normal )).Length;
				if ( across > o.Width * 0.6f + m.Width * 0.4f )
					continue;
				var lo = MathF.Min( -o.HalfLength, a - m.HalfLength );
				var hi = MathF.Max( o.HalfLength, a + m.HalfLength );
				if ( a - m.HalfLength > o.HalfLength + 4f || a + m.HalfLength < -o.HalfLength - 4f || hi - lo > 2f * MaxScratchHalfLength )
					continue;
				o.Centre += o.Along * ((lo + hi) * 0.5f);
				o.HalfLength = (hi - lo) * 0.5f;
				o.Width = MathF.Max( o.Width, m.Width );
			}
			else
			{
				var distance = rel.Length;
				if ( distance > o.Width * 0.7f )
					continue;
				o.Width = MathF.Min( MathF.Max( o.Width, distance + m.Width * 0.8f ), MaxScuffRadius );
			}

			o.Force = MathF.Min( 1f, MathF.Max( o.Force, m.Force ) + 0.15f * MathF.Min( o.Force, m.Force ) );
			list.RemoveAt( k );
			list.Add( o );
			return;
		}

		list.Add( m );
		while ( list.Count > MaxPaintMarks )
			list.RemoveAt( 0 );
	}

	internal void CopyPaintMarks( ModelRenderer from, ModelRenderer to )
	{
		if ( !from.IsValid() || !to.IsValid() || !paintMarks.TryGetValue( from, out var list ) || list.Count == 0 )
			return;
		paintMarks[to] = new List<PaintMark>( list );
		paintMarksDirty.Add( to );
	}

	void ClearPaintMarks()
	{
		foreach ( var r in paintMarks.Keys )
			if ( r.IsValid() && r.SceneObject is not null )
				r.SceneObject.Attributes.Set( "PaintMarkCount", 0f );
		paintMarks.Clear();
		paintMarksUploaded.Clear();
		paintMarksDirty.Clear();
	}

	void UploadPaintMarks()
	{
		if ( paintMarks.Count == 0 )
			return;

		var all = sincePaintMarksUpload > 1f;
		if ( all )
			sincePaintMarksUpload = 0;

		List<ModelRenderer> gone = null;
		foreach ( var (r, list) in paintMarks )
		{
			if ( !r.IsValid() )
			{
				(gone ??= new()).Add( r );
				continue;
			}
			var so = r.SceneObject;
			if ( so is null )
				continue;
			if ( !all && !paintMarksDirty.Contains( r ) && paintMarksUploaded.TryGetValue( r, out var last ) && last == so )
				continue;

			var attributes = so.Attributes;
			attributes.Set( "PaintMarkCount", (float)Math.Min( list.Count, MaxPaintMarks ) );
			for ( int k = 0; k < MaxPaintMarks; k++ )
			{
				if ( k >= list.Count )
				{
					attributes.Set( PaintMarkP[k], Vector4.Zero );
					continue;
				}
				var m = list[k];
				var along = m.Along * m.HalfLength;
				attributes.Set( PaintMarkP[k], new Vector4( m.Centre.x, m.Centre.y, m.Centre.z, m.Width ) );
				var shaderKind = m.Kind == (int)MarkKind.Scratch ? 1f : 0f;
				attributes.Set( PaintMarkN[k], new Vector4( m.Normal.x, m.Normal.y, m.Normal.z, shaderKind + m.Seed / 100f ) );
				attributes.Set( PaintMarkA[k], new Vector4( along.x, along.y, along.z, m.Force ) );
			}
			paintMarksUploaded[r] = so;
			paintMarksDirty.Remove( r );
		}

		if ( gone is not null )
			foreach ( var r in gone )
			{
				paintMarks.Remove( r );
				paintMarksUploaded.Remove( r );
				paintMarksDirty.Remove( r );
			}
	}

	/// <summary>Dev: <c>backfire_paintmarks</c> prints how many paint marks each model on the car holds.</summary>
	[ConCmd( "backfire_paintmarks" )]
	public static void PaintMarksCommand()
	{
		foreach ( var damage in Game.ActiveScene?.GetAllComponents<CarDamage>() ?? Enumerable.Empty<CarDamage>() )
			foreach ( var (r, list) in damage.paintMarks )
				Log.Info( $"[Backfire] paint marks: '{(r.IsValid() ? r.GameObject.Name : "-")}' {list.Count}: "
					+ string.Join( ", ", list.Select( m => $"{(MarkKind)m.Kind} f{m.Force:F2} w{m.Width:F1} l{m.HalfLength:F1}" ) ) );
	}
}
