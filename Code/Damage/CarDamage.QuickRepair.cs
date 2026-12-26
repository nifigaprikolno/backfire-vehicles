using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>Material type for a visual quick-repair patch strip or riveted plate.</summary>
public enum RepairPatchKind
{
	AluminumTape = 0,
	DuctTape = 1,
	RacingTape = 2,
	SheetMetal = 3,
}

/// <summary>
/// DiRT-style quick bodywork repair: smart <see cref="ModelDeformer"/> fitting (remove shallow/lost/hinge-blocking
/// deformers, zone-aware dent hammering, offset away from missing-panel openings, wheel arches and lamp fixtures)
/// plus surface-conforming PBR repair patches (aluminum foil tape, woven duct tape, matte racing tape, and riveted
/// brushed-aluminum sheet-metal plates) synced across multiplayer and persisted in <see cref="CarDamageSnapshot"/>.
/// </summary>
public sealed partial class CarDamage
{
	const float QuickRepairMinKeepDepth = 0.45f;
	const int MaxRepairPatches = 42;

	const string PatchMatAluminum = "materials/car_patches/patch_aluminum_tape.vmat";
	const string PatchMatDuct = "materials/car_patches/patch_duct_tape.vmat";
	const string PatchMatRacing = "materials/car_patches/patch_racing_tape.vmat";
	const string PatchMatSheet = "materials/car_patches/patch_sheet_metal.vmat";

	readonly List<CarRepairPatchSnapshot> repairPatches = new();
	GameObject repairPatchesRoot;

	/// <summary>Number of visual quick-repair patches currently attached to the car.</summary>
	public int RepairPatchCount => repairPatches.Count;

	struct DentScar
	{
		public Vector3 Point;
		public Vector3 Outward;
		public Vector3 Along;
		public float OriginalDepth;
		public float FootprintY;
		public float FootprintZ;
		public bool Critical;
	}

	struct TriData
	{
		public Vector3 A, B, C;
		public Vector3 Normal;
		public BBox Bounds;
	}

	/// <summary>
	/// Owner-side entry point called from <see cref="QuickRepairBody"/>.
	/// Computes smart deformer fitting + patch layout, then broadcasts both to every peer.
	/// </summary>
	void PerformQuickRepairFitAndPatch( List<int> rehungPartIndices )
	{
		var rehungParts = new HashSet<CarBodyPart>();
		foreach ( var idx in rehungPartIndices )
		{
			if ( idx >= 0 && idx < parts.Count && parts[idx].IsValid() )
				rehungParts.Add( parts[idx] );
		}

		// Capture dent scars BEFORE removing/shrinking imprints so hammered-out dents still get tape/sheet-metal patches.
		var scars = new List<DentScar>( imprints.Count );
		foreach ( var imp in imprints )
		{
			if ( imp.Depth < QuickRepairMinKeepDepth )
				continue;
			var outward = (-imp.Frame.Forward).Normal;
			var along = MathF.Abs( outward.z ) < 0.75f
				? Vector3.Cross( outward, Vector3.Up ).Normal
				: Vector3.Forward;
			if ( along.LengthSquared < 0.01f )
				along = Vector3.Forward;
			scars.Add( new DentScar
			{
				Point = imp.Point,
				Outward = outward,
				Along = along,
				OriginalDepth = imp.Depth,
				FootprintY = MathF.Max( 4f, imp.YMax - imp.YMin ),
				FootprintZ = MathF.Max( 4f, imp.ZMax - imp.ZMin ),
				Critical = imp.Critical,
			} );
		}

		int removedCount = 0;
		int shrunkCount = 0;
		int shiftedCount = 0;
		var fittedList = new List<CarImprintSnapshot>( imprints.Count );

		foreach ( var imp in imprints )
		{
			// 1. Remove shallow imprints right away.
			if ( imp.Depth < QuickRepairMinKeepDepth )
			{
				removedCount++;
				continue;
			}

			// 2. Skip imprints that squarely straddle a freshly re-hung part's hinge/mount line (small-to-medium only).
			if ( !imp.Critical && BlocksRehungHinge( imp, rehungParts ) && imp.Depth < 3.6f )
			{
				removedCount++;
				continue;
			}

			// 3. Zone-aware hammering out (shrink depth & footprint, straighten aggressive diagonal shear).
			var zone = ZoneOf( imp.Point, imp.Frame.Forward );
			var depthScale = zone switch
			{
				CarZone.Roof => 0.25f,
				CarZone.Left or CarZone.Right => imp.Critical ? 0.36f : 0.30f,
				_ => imp.Critical ? 0.38f : 0.32f,
			};
			var fpScale = zone switch
			{
				CarZone.Roof => 0.72f,
				CarZone.Left or CarZone.Right => 0.76f,
				_ => 0.78f,
			};

			var newDepth = imp.Depth * depthScale;
			if ( newDepth < QuickRepairMinKeepDepth )
			{
				removedCount++;
				continue;
			}

			var cy = (imp.YMin + imp.YMax) * 0.5f;
			var cz = (imp.ZMin + imp.ZMax) * 0.5f;
			var halfY = MathF.Max( 2.5f, (imp.YMax - imp.YMin) * 0.5f * fpScale );
			var halfZ = MathF.Max( 2.5f, (imp.ZMax - imp.ZMin) * 0.5f * fpScale );

			// Straighten diagonal push toward the surface normal so ModelDeformer lateral shove stays strictly safe.
			var safePush = Vector3.Lerp( imp.Push.LengthSquared > 0.001f ? imp.Push.Normal : imp.Frame.Forward, imp.Frame.Forward, 0.60f ).Normal;

			// Clamp reach so depth <= MaxFoldFraction * reach (prevents negative det(J) / inverted normals).
			var minReach = MathF.Max( newDepth / MaxFoldFraction + 2f, newDepth + 4f );
			var newReach = MathF.Max( minReach, imp.Reach * 0.85f );

			// 4. Offset/shift surviving deformer away from missing-panel openings, wheel arches, and lamp fixtures.
			var origPoint = imp.Point;
			var newPoint = ComputeSafeOffsetPoint( imp.Point, imp.Frame, newDepth );
			if ( (newPoint - origPoint).LengthSquared > 0.04f )
				shiftedCount++;

			// Re-verify safe reach if the imprint moved closer to DashboardKeepOut or outer bulkhead.
			newPoint = ClampOutsideDashboard( newPoint, imp.Frame.Forward );

			fittedList.Add( new CarImprintSnapshot
			{
				Point = newPoint,
				Frame = imp.Frame,
				YMin = cy - halfY,
				YMax = cy + halfY,
				ZMin = cz - halfZ,
				ZMax = cz + halfZ,
				Depth = newDepth,
				Reach = newReach,
				Push = safePush,
				Critical = imp.Critical,
			} );
			shrunkCount++;
		}

		// 5. Build visual repair patch plan strictly from bodywork geometry (re-hung seams, dents, missing panels).
		var newPatches = BuildRepairPatchPlan( rehungParts, scars, fittedList );

		var fittedJson = Json.Serialize( fittedList );
		var patchesJson = Json.Serialize( newPatches );
		var rehungJson = Json.Serialize( rehungPartIndices );
		ApplyQuickRepairBroadcast( fittedJson, patchesJson, rehungJson, removedCount, shrunkCount, shiftedCount );
	}

	bool BlocksRehungHinge( Imprint imp, HashSet<CarBodyPart> rehungParts )
	{
		if ( rehungParts.Count == 0 )
			return false;

		foreach ( var part in rehungParts )
		{
			if ( !part.IsValid() )
				continue;
			var hingePos = GetPartMountLineCenter( part );
			var d = (imp.Point - hingePos).Length;
			if ( d < 12f )
				return true;
		}
		return false;
	}

	static Vector3 GetPartMountLineCenter( CarBodyPart part )
	{
		var b = part.Bounds;
		var c = b.Center;
		if ( part.Motion == LooseMotion.Hood )
			return new Vector3( b.Mins.x, c.y, b.Maxs.z );
		if ( part.Motion == LooseMotion.Door )
			return part.CustomHinge.LengthSquared > 0.001f
				? part.CustomHinge
				: new Vector3( b.Maxs.x, c.y >= 0f ? b.Maxs.y : b.Mins.y, c.z );
		if ( part.Motion == LooseMotion.Hatch )
			return part.CustomHinge.LengthSquared > 0.001f
				? part.CustomHinge
				: new Vector3( b.Maxs.x, c.y, b.Maxs.z );
		return c;
	}

	Vector3 ComputeSafeOffsetPoint( Vector3 point, Rotation frame, float depth )
	{
		var shifted = point;

		// A. Offset away from Lost (missing) panel openings so adjacent edges don't jut into empty bays.
		foreach ( var part in parts )
		{
			if ( !part.IsValid() || part.State != BodyPartState.Lost || part.BreaksInPlace )
				continue;
			var b = part.Bounds;
			if ( b.Size.LengthSquared < 0.01f )
				continue;
			var inflated = b.Grow( 10f );
			if ( !inflated.Contains( shifted ) )
				continue;

			var away = shifted - b.Center;
			// Bias push toward solid remaining chassis core rather than outward into air.
			if ( away.LengthSquared < 0.01f )
				away = -b.Center.WithZ( 0f );
			away = away.WithZ( away.z * 0.25f );
			if ( away.LengthSquared > 0.001f )
				shifted += away.Normal * MathF.Min( 5.5f, 2.5f + depth * 0.5f );
		}

		// B. Wheel-arch clearance zones: push fenders/quarters clear of rotating tires.
		if ( car.IsValid() )
		{
			shifted = ClearWheelArch( shifted, car.FrontAxle, 1f );
			shifted = ClearWheelArch( shifted, car.FrontAxle, -1f );
			shifted = ClearWheelArch( shifted, car.RearAxle, 1f );
			shifted = ClearWheelArch( shifted, car.RearAxle, -1f );
		}

		// C. Headlamp / taillight / fog-lamp fixture mounts: nudge away from rigid lamp bezels.
		foreach ( var part in parts )
		{
			if ( !part.IsValid() || !part.BreaksInPlace )
				continue;
			var b = part.Bounds;
			if ( b.Size.LengthSquared < 0.01f )
				continue;
			var lampCenter = b.Center;
			var d = shifted - lampCenter;
			var clearance = MathF.Max( 8f, b.Size.Length * 0.65f );
			if ( d.Length >= clearance )
				continue;

			// Slide laterally/inward off the fixture housing.
			var pushDir = d.LengthSquared > 0.01f ? d.Normal : new Vector3( -MathF.Sign( lampCenter.x ), -MathF.Sign( lampCenter.y ) * 0.4f, 0.3f ).Normal;
			shifted += pushDir * MathF.Min( 5.5f, clearance - d.Length );
		}

		// Cap total shift so no imprint wanders wildly across the car.
		var delta = shifted - point;
		if ( delta.Length > 10f )
			shifted = point + delta.Normal * 10f;

		// Keep slight anchor toward inward face so deformer box still intersects exterior skin.
		if ( Vector3.Dot( shifted - point, frame.Forward ) < -4f )
			shifted -= frame.Forward * (Vector3.Dot( shifted - point, frame.Forward ) + 4f);

		return shifted;
	}

	Vector3 ClearWheelArch( Vector3 p, CarAxle axle, float sideSign )
	{
		if ( axle is null )
			return p;

		var hubX = axle.PositionForward;
		var hubY = sideSign * axle.TrackWidth * 0.5f;
		var radius = MathF.Max( 8f, axle.WheelRadius );
		var halfWidth = MathF.Max( 4f, axle.WheelWidth * 0.5f );
		var springLen = car.IsValid() ? MathF.Max( 0f, car.SpringLength ) : 0f;
		var hubZ = MathF.Max( 10f, axle.MountHeight - springLen * 0.55f );

		if ( p.y * sideSign < 0f )
			return p;
		if ( MathF.Abs( p.y - hubY ) > halfWidth + 10f )
			return p;

		var dx = p.x - hubX;
		var dz = p.z - hubZ;
		var distXZ = MathF.Sqrt( dx * dx + dz * dz );
		var minArch = radius + 4.5f;
		if ( distXZ >= minArch )
			return p;

		// Lift upward and slightly away from wheel centerline so arch panel clears rotating tyre.
		var awayXZ = distXZ > 0.5f
			? new Vector3( dx / distXZ, 0f, MathF.Max( 0.55f, dz / distXZ ) ).Normal
			: Vector3.Up;
		return p + awayXZ * (minArch - distXZ);
	}

	static Vector3 ClampOutsideDashboard( Vector3 p, Vector3 inward )
	{
		if ( !DashboardKeepOut.Contains( p ) )
			return p;
		// Push back out along -inward to clear the dash gauge cluster.
		var outDir = inward.LengthSquared > 0.01f ? -inward.Normal : Vector3.Forward;
		return p + outDir * 6f;
	}

	[Rpc.Broadcast]
	void ApplyQuickRepairBroadcast( string fittedJson, string patchesJson, string rehungJson, int removedCount, int shrunkCount, int shiftedCount )
	{
		List<CarImprintSnapshot> fitted = null;
		List<CarRepairPatchSnapshot> patches = null;
		List<int> rehungIndices = null;
		try
		{
			if ( !string.IsNullOrEmpty( fittedJson ) )
				fitted = Json.Deserialize<List<CarImprintSnapshot>>( fittedJson );
			if ( !string.IsNullOrEmpty( patchesJson ) )
				patches = Json.Deserialize<List<CarRepairPatchSnapshot>>( patchesJson );
			if ( !string.IsNullOrEmpty( rehungJson ) )
				rehungIndices = Json.Deserialize<List<int>>( rehungJson );
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[Backfire] quick_repair: JSON decode failed: {ex.Message}" );
			return;
		}

		var rehungSet = new HashSet<CarBodyPart>();
		if ( rehungIndices is not null )
		{
			foreach ( var idx in rehungIndices )
			{
				if ( idx >= 0 && idx < parts.Count && parts[idx].IsValid() )
					rehungSet.Add( parts[idx] );
			}
		}

		// Rebuild imprints cleanly from the fitted list (ensures zero dangling deformers on Lost parts or stale LocalPositions).
		foreach ( var old in imprints )
			DestroyImprint( old );
		imprints.Clear();

		if ( fitted is not null )
		{
			foreach ( var entry in fitted )
			{
				if ( entry is null || entry.Depth < QuickRepairMinKeepDepth )
					continue;

				var imp = new Imprint
				{
					Point = entry.Point,
					Frame = entry.Frame,
					YMin = entry.YMin,
					YMax = entry.YMax,
					ZMin = entry.ZMin,
					ZMax = entry.ZMax,
					Depth = entry.Depth,
					Reach = MathF.Max( entry.Reach, entry.Depth / MaxFoldFraction + 2f ),
					Push = entry.Push.LengthSquared > 0.0001f ? entry.Push.Normal : entry.Frame.Forward,
					Critical = entry.Critical,
					Weight = 1f,
					Growing = false,
				};
				imp.Body = MakeDeformer( GameObject, imp, out imp.BodyDeformer );
				imprints.Add( imp );
				Shape( imp );
				StripPostShapeDeformers( imp, rehungSet );
			}
		}

		ShapeHoodBow();
		MoveFixtures();
		UpdateBrokenGlass();

		// Replace visual repair patches with exact synced layout.
		ClearRepairPatches();
		if ( patches is not null && patches.Count > 0 )
		{
			repairPatches.AddRange( patches.Take( MaxRepairPatches ) );
			RebuildRepairPatchMeshes();
		}

		BumpExterior();

		var cAlum = repairPatches.Count( p => p.Kind == (int)RepairPatchKind.AluminumTape );
		var cDuct = repairPatches.Count( p => p.Kind == (int)RepairPatchKind.DuctTape );
		var cRace = repairPatches.Count( p => p.Kind == (int)RepairPatchKind.RacingTape );
		var cSheet = repairPatches.Count( p => p.Kind == (int)RepairPatchKind.SheetMetal );
		var summary = $"removed={removedCount} shrunk={shrunkCount} shifted={shiftedCount} rehung={rehungSet.Count} patches={repairPatches.Count} (alum={cAlum} duct={cDuct} race={cRace} sheet={cSheet})";
		Log.Info( "[Backfire] quick_repair: " + summary );
	}

	/// <summary>
	/// Post-<see cref="Shape"/> cleanup pass: destroys panel deformer copies on <see cref="BodyPartState.Lost"/> parts
	/// and strips copies overlapping the mount/hinge line of freshly re-hung panels so seams sit flush.
	/// </summary>
	void StripPostShapeDeformers( Imprint imp, HashSet<CarBodyPart> rehungSet )
	{
		if ( imp.Panels.Count == 0 )
			return;

		List<CarBodyPart> drop = null;
		foreach ( var (part, def) in imp.Panels )
		{
			bool remove = !part.IsValid() || part.State == BodyPartState.Lost;
			if ( !remove && rehungSet.Contains( part ) )
			{
				var mountLine = GetPartMountLineCenter( part );
				if ( (imp.Point - mountLine).Length < 22f )
					remove = true;
			}

			if ( !remove )
				continue;

			if ( def.IsValid() )
				def.GameObject.Destroy();
			drop ??= new List<CarBodyPart>();
			drop.Add( part );
		}

		if ( drop is not null )
		{
			foreach ( var p in drop )
				imp.Panels.Remove( p );
		}
	}

	// ---------------------------------------------------------------- visual repair patch planning

	List<CarRepairPatchSnapshot> BuildRepairPatchPlan( HashSet<CarBodyPart> rehungParts, List<DentScar> scars, List<CarImprintSnapshot> survivingImprints )
	{
		var plan = new List<CarRepairPatchSnapshot>( MaxRepairPatches );
		var rng = new Random( unchecked(GameObject.Id.GetHashCode() ^ (int)(Time.Now * 10f)) );

		void AddPatch( RepairPatchKind kind, Vector3 pos, Vector3 normal, Vector3 along, float length, float width )
		{
			if ( plan.Count >= MaxRepairPatches )
				return;
			if ( normal.LengthSquared < 0.01f )
				return;
			normal = normal.Normal;
			along = along - normal * Vector3.Dot( along, normal );
			if ( along.LengthSquared < 0.01f )
				along = MathF.Abs( normal.z ) < 0.8f ? Vector3.Up : Vector3.Forward;
			along = along.Normal;

			// Skip patches whose center sits inside a wheel well.
			if ( IsInsideWheelExclusion( pos, 2.2f ) )
				return;

			// Skip patches whose center lands squarely inside the main windscreen glass.
			if ( IsInsideIntactGlass( pos ) )
				return;

			plan.Add( new CarRepairPatchSnapshot
			{
				Kind = (int)kind,
				Position = pos,
				Normal = normal,
				Along = along,
				Length = Math.Clamp( length, 6f, 26f ),
				Width = Math.Clamp( width, 2.8f, 14f ),
				Seed = rng.Next( 1, 999999 ),
				Curved = true,
			} );
		}

		// 1. Re-hung Loose panels: crossing angled tape strips bridging panel seams back to neighboring bodywork.
		foreach ( var part in rehungParts )
		{
			if ( !part.IsValid() || plan.Count >= MaxRepairPatches )
				continue;
			var b = part.Bounds;
			if ( b.Size.LengthSquared < 0.1f )
				continue;

			var c = b.Center;
			switch ( part.Motion )
			{
				case LooseMotion.Hood:
				{
					var n = new Vector3( 0.18f, 0f, 0.98f ).Normal;
					// Front latch seam crossing strips
					var frontX = b.Maxs.x - 1.8f;
					AddPatch( RepairPatchKind.DuctTape, new Vector3( frontX, -6f, b.Maxs.z - 1.5f ), n, Rotation.FromAxis( n, 24f ) * Vector3.Forward, 14f, 4.2f );
					AddPatch( RepairPatchKind.RacingTape, new Vector3( frontX, 6f, b.Maxs.z - 1.5f ), n, Rotation.FromAxis( n, -22f ) * Vector3.Forward, 14f, 4.2f );
					AddPatch( RepairPatchKind.AluminumTape, new Vector3( frontX, 0f, b.Maxs.z - 1.2f ), n, Vector3.Forward, 12f, 4.6f );
					// Left & right fender seams
					AddPatch( RepairPatchKind.DuctTape, new Vector3( c.x + 8f, b.Maxs.y - 0.8f, c.z + 1.5f ), new Vector3( 0f, 0.35f, 0.94f ), Rotation.FromAxis( Vector3.Up, 12f ) * Vector3.Right, 13f, 4.0f );
					AddPatch( RepairPatchKind.DuctTape, new Vector3( c.x + 8f, b.Mins.y + 0.8f, c.z + 1.5f ), new Vector3( 0f, -0.35f, 0.94f ), Rotation.FromAxis( Vector3.Up, -14f ) * Vector3.Right, 13f, 4.0f );
					break;
				}
				case LooseMotion.Door:
				{
					var side = c.y >= 0f ? 1f : -1f;
					var n = new Vector3( 0f, side, 0f );
					var latchX = b.Mins.x + 1.2f;
					// Latch seam crossing strips
					AddPatch( RepairPatchKind.DuctTape, new Vector3( latchX, side * (MathF.Abs( c.y ) + 1.2f), c.z + 3f ), n, Rotation.FromAxis( n, 18f ) * Vector3.Forward, 14f, 4.2f );
					AddPatch( RepairPatchKind.RacingTape, new Vector3( latchX, side * (MathF.Abs( c.y ) + 1.2f), c.z - 4f ), n, Rotation.FromAxis( n, -22f ) * Vector3.Forward, 13f, 4.0f );
					// Lower sill / hinge reinforcement strip
					AddPatch( RepairPatchKind.AluminumTape, new Vector3( b.Maxs.x - 1.5f, side * (MathF.Abs( c.y ) + 1.2f), b.Mins.z + 4f ), n, Rotation.FromAxis( n, -12f ) * Vector3.Forward, 12f, 4.0f );
					break;
				}
				case LooseMotion.Hatch:
				{
					var n = new Vector3( -0.65f, 0f, 0.76f ).Normal;
					AddPatch( RepairPatchKind.DuctTape, new Vector3( b.Mins.x + 1.5f, -7f, c.z ), n, Rotation.FromAxis( n, 20f ) * Vector3.Forward, 13f, 4.2f );
					AddPatch( RepairPatchKind.RacingTape, new Vector3( b.Mins.x + 1.5f, 7f, c.z ), n, Rotation.FromAxis( n, -20f ) * Vector3.Forward, 13f, 4.2f );
					break;
				}
				case LooseMotion.Fold:
				{
					var side = c.y >= 0f ? 1f : -1f;
					AddPatch( RepairPatchKind.RacingTape, c, new Vector3( -0.35f, side * 0.94f, 0f ), Vector3.Up, 8f, 3.2f );
					break;
				}
				default:
				{
					// Bumpers, lip, diffuser, wing, arch flares, mudflaps: anchor both ends to adjacent bodywork.
					var isEnd = MathF.Abs( c.x ) > 42f;
					if ( isEnd )
					{
						var endSign = MathF.Sign( c.x );
						var nEnd = new Vector3( endSign, 0f, 0.1f ).Normal;
						// Corner wrap strips where bumper meets fenders
						AddPatch( RepairPatchKind.DuctTape, new Vector3( endSign * (MathF.Abs( c.x ) - 4f), b.Maxs.y - 2f, b.Maxs.z - 1.5f ), new Vector3( endSign * 0.35f, 0.92f, 0.15f ).Normal, Rotation.FromAxis( Vector3.Left, 28f ) * Vector3.Up, 13f, 4.2f );
						AddPatch( RepairPatchKind.DuctTape, new Vector3( endSign * (MathF.Abs( c.x ) - 4f), b.Mins.y + 2f, b.Maxs.z - 1.5f ), new Vector3( endSign * 0.35f, -0.92f, 0.15f ).Normal, Rotation.FromAxis( Vector3.Left, -26f ) * Vector3.Up, 13f, 4.2f );
						// Center seam X-brace
						AddPatch( RepairPatchKind.RacingTape, new Vector3( endSign * (MathF.Abs( b.Maxs.x ) > MathF.Abs( b.Mins.x ) ? MathF.Abs( b.Maxs.x ) : MathF.Abs( b.Mins.x )), 0f, b.Maxs.z - 2.5f ), nEnd, Rotation.FromAxis( nEnd, 22f ) * Vector3.Right, 13f, 4.0f );
						AddPatch( RepairPatchKind.AluminumTape, new Vector3( endSign * (MathF.Abs( b.Maxs.x ) > MathF.Abs( b.Mins.x ) ? MathF.Abs( b.Maxs.x ) : MathF.Abs( b.Mins.x )), 0f, b.Maxs.z - 2.5f ), nEnd, Rotation.FromAxis( nEnd, -22f ) * Vector3.Right, 13f, 4.0f );
					}
					else
					{
						var side = c.y >= 0f ? 1f : -1f;
						var nSide = new Vector3( 0f, side, 0.25f ).Normal;
						AddPatch( RepairPatchKind.DuctTape, new Vector3( c.x - 4f, side * MathF.Max( MathF.Abs( b.Maxs.y ), MathF.Abs( b.Mins.y ) ), b.Maxs.z - 1f ), nSide, Rotation.FromAxis( nSide, 25f ) * Vector3.Up, 11f, 3.8f );
						AddPatch( RepairPatchKind.RacingTape, new Vector3( c.x + 4f, side * MathF.Max( MathF.Abs( b.Maxs.y ), MathF.Abs( b.Mins.y ) ), b.Maxs.z - 1f ), nSide, Rotation.FromAxis( nSide, -25f ) * Vector3.Up, 11f, 3.8f );
					}
					break;
				}
			}
		}

		// 2. Hammered-out dent scars: riveted sheet metal on deep dents, overlapping aluminum/duct tape on medium/light dents.
		foreach ( var scar in scars.OrderByDescending( s => s.OriginalDepth ) )
		{
			if ( plan.Count >= MaxRepairPatches )
				break;

			var angle1 = (float)(rng.NextDouble() * 48.0 - 24.0);
			var dir1 = Rotation.FromAxis( scar.Outward, angle1 ) * scar.Along;
			var angle2 = angle1 + (rng.Next( 2 ) == 0 ? 52f : -52f);
			var dir2 = Rotation.FromAxis( scar.Outward, angle2 ) * scar.Along;

			if ( scar.Critical || scar.OriginalDepth >= 4.2f )
			{
				// Severe dent / caved area -> riveted brushed-aluminum sheet-metal patch plate + corner reinforcement strip.
				var plateLen = Math.Clamp( scar.FootprintY * 0.65f, 14f, 22f );
				var plateWid = Math.Clamp( scar.FootprintZ * 0.52f, 8.5f, 12.5f );
				AddPatch( RepairPatchKind.SheetMetal, scar.Point, scar.Outward, dir1, plateLen, plateWid );
				var cornerOff = dir1 * (plateLen * 0.35f) + Vector3.Cross( scar.Outward, dir1 ).Normal * (plateWid * 0.30f);
				AddPatch( RepairPatchKind.AluminumTape, scar.Point + cornerOff, scar.Outward, dir2, 12f, 4.2f );
			}
			else if ( scar.OriginalDepth >= 1.8f )
			{
				// Medium hammered dent -> overlapping aluminum foil + cloth duct tape bandage.
				var stripLen = Math.Clamp( scar.FootprintY * 0.72f, 13f, 20f );
				AddPatch( RepairPatchKind.AluminumTape, scar.Point, scar.Outward, dir1, stripLen, 5.2f );
				AddPatch( RepairPatchKind.DuctTape, scar.Point + Vector3.Cross( scar.Outward, dir1 ).Normal * 1.4f, scar.Outward, dir2, stripLen * 0.9f, 4.6f );
			}
			else
			{
				// Shallow hammered dent -> single bright foil or silver duct tape strip.
				var kind = rng.Next( 3 ) == 0 ? RepairPatchKind.DuctTape : RepairPatchKind.AluminumTape;
				AddPatch( kind, scar.Point, scar.Outward, dir1, 13f, 4.4f );
			}
		}

		// 3. Missing (Lost) panels & broken lamps: cover exposed mounting brackets/edges on remaining bodywork.
		foreach ( var part in parts )
		{
			if ( !part.IsValid() || part.State != BodyPartState.Lost || plan.Count >= MaxRepairPatches )
				continue;

			var b = part.Bounds;
			if ( b.Size.LengthSquared < 0.01f )
				continue;
			var c = b.Center;

			if ( part.BreaksInPlace )
			{
				// Broken headlight / taillight: crossing matte racing tape across surrounding bezel edge.
				var endSign = c.x >= 0f ? 1f : -1f;
				var n = new Vector3( endSign * 0.92f, MathF.Sign( c.y ) * 0.38f, 0.1f ).Normal;
				var edgePos = new Vector3( c.x - endSign * 2.5f, c.y, b.Maxs.z + 1.0f );
				AddPatch( RepairPatchKind.RacingTape, edgePos, n, Rotation.FromAxis( n, 28f ) * Vector3.Right, 11f, 3.6f );
				continue;
			}

			// Major missing panel: nudge anchor inward onto solid adjacent bodywork.
			var inwardToCar = (-c.WithZ( 0f )).Normal;
			if ( part.Motion == LooseMotion.Hood )
			{
				AddPatch( RepairPatchKind.SheetMetal, new Vector3( b.Mins.x - 1.5f, -12f, b.Maxs.z - 0.5f ), Vector3.Up, Vector3.Right, 16f, 8.5f );
				AddPatch( RepairPatchKind.RacingTape, new Vector3( b.Mins.x - 1.5f, 12f, b.Maxs.z - 0.5f ), Vector3.Up, Rotation.FromAxis( Vector3.Up, 15f ) * Vector3.Right, 14f, 4.4f );
			}
			else if ( part.Motion == LooseMotion.Door )
			{
				var side = c.y >= 0f ? 1f : -1f;
				var n = new Vector3( 0f, side, 0f );
				// Front A-pillar & rear B-pillar bracket covers
				AddPatch( RepairPatchKind.SheetMetal, new Vector3( b.Maxs.x + 3.5f, c.y, c.z - 2f ), n, Vector3.Up, 13f, 8.0f );
				AddPatch( RepairPatchKind.RacingTape, new Vector3( b.Mins.x - 3.5f, c.y, c.z + 3f ), n, Rotation.FromAxis( n, 18f ) * Vector3.Up, 14f, 4.4f );
			}
			else if ( MathF.Abs( c.x ) > 42f )
			{
				// Missing bumper: riveted plate + duct tape over exposed crash bar corners.
				var endSign = MathF.Sign( c.x );
				var n = new Vector3( endSign, 0f, 0.1f ).Normal;
				var cornerLeft = new Vector3( c.x - endSign * 6f, MathF.Min( 26f, b.Maxs.y - 4f ), b.Maxs.z + 1.8f );
				var cornerRight = new Vector3( c.x - endSign * 6f, MathF.Max( -26f, b.Mins.y + 4f ), b.Maxs.z + 1.8f );
				AddPatch( RepairPatchKind.SheetMetal, cornerLeft, new Vector3( endSign * 0.4f, 0.9f, 0.1f ).Normal, Vector3.Forward, 15f, 8.5f );
				AddPatch( RepairPatchKind.DuctTape, cornerRight, new Vector3( endSign * 0.4f, -0.9f, 0.1f ).Normal, Rotation.FromAxis( Vector3.Left, 20f ) * Vector3.Forward, 15f, 4.6f );
				AddPatch( RepairPatchKind.RacingTape, new Vector3( c.x - endSign * 7f, 0f, b.Maxs.z + 1.5f ), n, Vector3.Right, 16f, 4.5f );
			}
			else
			{
				var n = (-inwardToCar).Normal;
				var anchor = c + inwardToCar * 3.5f + Vector3.Up * 1.5f;
				AddPatch( RepairPatchKind.DuctTape, anchor, n, Vector3.Forward, 13f, 4.4f );
			}
		}

		// 4. Fallback: if surviving imprints exist without scar duplicates, ensure every big surviving dent is visibly taped.
		if ( scars.Count == 0 && survivingImprints is not null )
		{
			foreach ( var imp in survivingImprints )
			{
				var outward = (-imp.Frame.Forward).Normal;
				var along = MathF.Abs( outward.z ) < 0.75f ? Vector3.Cross( outward, Vector3.Up ).Normal : Vector3.Forward;
				AddPatch( RepairPatchKind.AluminumTape, imp.Point, outward, along, 14f, 4.6f );
			}
		}

		return plan;
	}

	bool IsInsideWheelExclusion( Vector3 p, float margin )
	{
		if ( !car.IsValid() )
			return false;
		var springLen = MathF.Max( 0f, car.SpringLength );
		return InWheelCyl( p, car.FrontAxle, 1f, springLen, margin )
			|| InWheelCyl( p, car.FrontAxle, -1f, springLen, margin )
			|| InWheelCyl( p, car.RearAxle, 1f, springLen, margin )
			|| InWheelCyl( p, car.RearAxle, -1f, springLen, margin );
	}

	static bool InWheelCyl( Vector3 p, CarAxle axle, float sideSign, float springLen, float margin )
	{
		if ( axle is null || p.y * sideSign < 0f )
			return false;
		var hubX = axle.PositionForward;
		var hubY = sideSign * axle.TrackWidth * 0.5f;
		var halfWidth = MathF.Max( 4f, axle.WheelWidth * 0.5f ) + margin;
		if ( MathF.Abs( p.y - hubY ) > halfWidth )
			return false;
		var hubZ = MathF.Max( 10f, axle.MountHeight - springLen * 0.55f );
		var dx = p.x - hubX;
		var dz = p.z - hubZ;
		var r = MathF.Max( 8f, axle.WheelRadius ) + margin;
		return (dx * dx + dz * dz) < (r * r);
	}

	bool IsInsideIntactGlass( Vector3 p )
	{
		if ( panes.Count == 0 )
			return false;
		var worldP = WorldTransform.PointToWorld( p );
		for ( int i = 0; i < panes.Count; i++ )
		{
			var pane = panes[i];
			if ( !pane.IsValid() || IsPaneUnavailable( i ) )
				continue;
			var local = pane.WorldTransform.PointToLocal( worldP );
			if ( MathF.Abs( local.x ) < 2.5f && MathF.Abs( local.y ) < pane.Size.x * 0.42f && MathF.Abs( local.z ) < pane.Size.y * 0.42f )
				return true;
		}
		return false;
	}

	// ---------------------------------------------------------------- conformable strip mesh builder

	void ClearRepairPatches()
	{
		repairPatches.Clear();
		if ( repairPatchesRoot.IsValid() )
			repairPatchesRoot.Destroy();
		repairPatchesRoot = null;
	}

	void RebuildRepairPatchMeshes()
	{
		if ( repairPatchesRoot.IsValid() )
			repairPatchesRoot.Destroy();
		repairPatchesRoot = null;

		if ( repairPatches.Count == 0 )
			return;

		repairPatchesRoot = new GameObject( true, "Repair Patches" );
		repairPatchesRoot.Flags |= GameObjectFlags.NotSaved;
		repairPatchesRoot.NetworkMode = NetworkMode.Never;
		repairPatchesRoot.SetParent( GameObject, keepWorldPosition: false );

		// Build exterior car-space triangle cache ONCE (strictly body + attached panels + shell, NO wheels/glass/interior/road).
		var tris = CollectCarBodyTriangles();

		var matAlum = Material.Load( PatchMatAluminum );
		var matDuct = Material.Load( PatchMatDuct );
		var matRace = Material.Load( PatchMatRacing );
		var matSheet = Material.Load( PatchMatSheet );

		for ( int i = 0; i < repairPatches.Count; i++ )
		{
			var patch = repairPatches[i];
			if ( patch is null )
				continue;

			var kind = (RepairPatchKind)Math.Clamp( patch.Kind, 0, 3 );
			var mat = kind switch
			{
				RepairPatchKind.AluminumTape => matAlum,
				RepairPatchKind.DuctTape => matDuct,
				RepairPatchKind.RacingTape => matRace,
				_ => matSheet,
			};
			if ( mat is null )
				continue;

			var model = BuildConformablePatchModel( patch, kind, mat, tris, i );
			if ( model is null )
				continue;

			var go = new GameObject( true, "Repair Patch " + kind );
			go.Flags |= GameObjectFlags.NotSaved;
			go.NetworkMode = NetworkMode.Never;
			go.SetParent( repairPatchesRoot, keepWorldPosition: false );

			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			// Thin flat tape disables shadow casting to prevent acne; riveted sheet metal plates cast subtle contact shadows.
			renderer.RenderType = kind == RepairPatchKind.SheetMetal
				? ModelRenderer.ShadowRenderType.On
				: ModelRenderer.ShadowRenderType.Off;
		}
	}

	List<TriData> CollectCarBodyTriangles()
	{
		var tris = new List<TriData>( 8192 );
		var rootInv = WorldTransform;

		void AppendRenderer( ModelRenderer r, bool skipInteriorDash )
		{
			if ( !r.IsValid() || r.Model is null || r is SkinnedModelRenderer || r.GameObject.Tags.Has( "carglass" ) )
				return;
			var verts = r.Model.GetVertices();
			var indices = r.Model.GetIndices();
			if ( verts is null || indices is null || verts.Length == 0 || indices.Length < 3 )
				return;

			// Compute transform from renderer's local model space into car root space.
			var toCar = r.GameObject == GameObject ? global::Transform.Zero : rootInv.ToLocal( r.WorldTransform );
			var isIdentity = r.GameObject == GameObject;

			for ( int k = 0; k + 2 < indices.Length; k += 3 )
			{
				var i0 = indices[k];
				var i1 = indices[k + 1];
				var i2 = indices[k + 2];
				if ( i0 >= verts.Length || i1 >= verts.Length || i2 >= verts.Length )
					continue;

				var a = isIdentity ? verts[i0].Position : toCar.PointToWorld( verts[i0].Position );
				var b = isIdentity ? verts[i1].Position : toCar.PointToWorld( verts[i1].Position );
				var c = isIdentity ? verts[i2].Position : toCar.PointToWorld( verts[i2].Position );

				var triNorm = Vector3.Cross( b - a, c - a );
				if ( triNorm.LengthSquared < 0.0001f )
					continue;
				triNorm = triNorm.Normal;

				var bounds = new BBox(
					Vector3.Min( a, Vector3.Min( b, c ) ),
					Vector3.Max( a, Vector3.Max( b, c ) ) );
				// Skip dashboard interior triangles on the welded full-body mesh.
				if ( skipInteriorDash && DashboardKeepOut.Contains( bounds.Center ) )
					continue;
				// Skip underside belly triangles facing straight down at the road.
				if ( bounds.Maxs.z < 11f && triNorm.z < -0.6f )
					continue;

				tris.Add( new TriData { A = a, B = b, C = c, Normal = triNorm, Bounds = bounds } );
			}
		}

		// Main body shell.
		AppendRenderer( GetComponent<ModelRenderer>(), skipInteriorDash: true );

		// Attached / damaged solid panels (skip Lost parts and rigid lamp glass).
		foreach ( var part in parts )
		{
			if ( !part.IsValid() || part.State == BodyPartState.Lost || part.BreaksInPlace )
				continue;
			AppendRenderer( part.GetComponent<ModelRenderer>(), skipInteriorDash: false );
		}

		// Shell sub-pieces (e.g. front lip).
		foreach ( var r in shell )
			AppendRenderer( r, skipInteriorDash: false );

		return tris;
	}

	Model BuildConformablePatchModel( CarRepairPatchSnapshot patch, RepairPatchKind kind, Material mat, List<TriData> tris, int layerIndex )
	{
		var isPlate = kind == RepairPatchKind.SheetMetal;
		var nx = isPlate ? 6 : 8;
		var ny = isPlate ? 4 : 3;

		var normal = patch.Normal.LengthSquared > 0.001f ? patch.Normal.Normal : Vector3.Up;
		var along = patch.Along - normal * Vector3.Dot( patch.Along, normal );
		if ( along.LengthSquared < 0.001f )
			along = MathF.Abs( normal.z ) < 0.8f ? Vector3.Up : Vector3.Forward;
		along = along.Normal;
		var across = Vector3.Cross( normal, along ).Normal;

		var halfLen = MathF.Max( 3f, patch.Length * 0.5f );
		var halfWid = MathF.Max( 1.4f, patch.Width * 0.5f );

		// Pre-filter triangles within a generous bounding sphere around this patch for fast ray projection.
		var reachRadius = MathF.Sqrt( halfLen * halfLen + halfWid * halfWid ) + 14f;
		var patchBox = new BBox( patch.Position - Vector3.One * reachRadius, patch.Position + Vector3.One * reachRadius );
		var localTris = new List<TriData>( 256 );
		for ( int t = 0; t < tris.Count; t++ )
		{
			var tri = tris[t];
			if ( !patchBox.Overlaps( tri.Bounds ) )
				continue;
			if ( Vector3.Dot( tri.Normal, normal ) < 0.12f )
				continue;
			localTris.Add( tri );
		}

		var rng = new Random( patch.Seed == 0 ? 12345 + layerIndex : patch.Seed );
		var baseLift = isPlate
			? 0.52f + (layerIndex % 6) * 0.08f
			: 0.28f + (layerIndex % 10) * 0.07f;

		var positions = new Vector3[(nx + 1) * (ny + 1)];
		var normals = new Vector3[(nx + 1) * (ny + 1)];
		var hitFlags = new bool[(nx + 1) * (ny + 1)];
		var hitsCount = 0;

		var rayDir = -normal;
		for ( int iy = 0; iy <= ny; iy++ )
		{
			var v = iy / (float)ny;
			var yOff = (v - 0.5f) * 2f * halfWid;
			for ( int ix = 0; ix <= nx; ix++ )
			{
				var u = ix / (float)nx;
				var xOff = (u - 0.5f) * 2f * halfLen;
				var planePt = patch.Position + along * xOff + across * yOff;
				var origin = planePt + normal * 12f;

				Vector3 surfPt = planePt;
				Vector3 surfNorm = normal;
				bool found = false;

				if ( localTris.Count > 0 && RaycastTris( localTris, origin, rayDir, 26f, out var triHit, out var triN ) )
				{
					surfPt = triHit;
					surfNorm = triN;
					found = true;
				}
				else if ( RaycastCarBodyHullsFallback( origin, rayDir, 26f, out var hullHit, out var hullN ) )
				{
					surfPt = hullHit;
					surfNorm = hullN;
					found = true;
				}

				var idx = iy * (nx + 1) + ix;
				positions[idx] = surfPt;
				normals[idx] = surfNorm;
				hitFlags[idx] = found;
				if ( found ) hitsCount++;
			}
		}

		// Require at least a partial body hit so floating patches in empty air are never spawned.
		if ( hitsCount < 2 )
			return null;

		// Fill missed edge samples smoothly from nearest hit sample on the same strip so tape drapes cleanly over panel gaps.
		for ( int iy = 0; iy <= ny; iy++ )
		{
			for ( int ix = 0; ix <= nx; ix++ )
			{
				var idx = iy * (nx + 1) + ix;
				if ( hitFlags[idx] )
					continue;
				var bestDist = float.MaxValue;
				var bestIdx = -1;
				for ( int j = 0; j < hitFlags.Length; j++ )
				{
					if ( !hitFlags[j] ) continue;
					var d2 = (positions[j] - positions[idx]).LengthSquared;
					if ( d2 < bestDist ) { bestDist = d2; bestIdx = j; }
				}
				if ( bestIdx >= 0 )
				{
					var nBest = normals[bestIdx];
					var delta = positions[idx] - positions[bestIdx];
					// Project onto neighbor's tangent plane and clamp overhang to keep ends tucked tightly.
					var proj = delta - nBest * Vector3.Dot( delta, nBest );
					if ( proj.Length > 4.5f )
						proj = proj.Normal * 4.5f;
					positions[idx] = positions[bestIdx] + proj;
					normals[idx] = nBest;
				}
			}
		}

		// Conform every vertex to the live post-QuickRepair ModelDeformer surface + apply tactile lift/arch/crinkle.
		for ( int iy = 0; iy <= ny; iy++ )
		{
			var v = iy / (float)ny;
			for ( int ix = 0; ix <= nx; ix++ )
			{
				var u = ix / (float)nx;
				var idx = iy * (nx + 1) + ix;
				var n = normals[idx].LengthSquared > 0.01f ? normals[idx].Normal : normal;
				var restPos = positions[idx];
				var deformed = restPos + MetalShift( restPos );

				float relief;
				if ( isPlate )
				{
					// Physical plate arch with tucked outer bezel edges.
					var arch = MathF.Sin( MathF.PI * u ) * MathF.Sin( MathF.PI * v );
					relief = baseLift + 0.16f * arch;
				}
				else
				{
					// Subtle foil/cloth pillow + micro-wrinkle ripple so light catches realistic crinkles.
					var arch = MathF.Sin( MathF.PI * v ) * 0.08f;
					var crinkle = ((float)rng.NextDouble() - 0.5f) * (kind == RepairPatchKind.AluminumTape ? 0.07f : 0.035f);
					relief = baseLift + arch + crinkle;
				}

				positions[idx] = deformed + n * relief;
				normals[idx] = n;
			}
		}

		// Build vertex & index buffers.
		var verts = new List<Vertex>( positions.Length + (isPlate ? (nx + ny) * 4 : 0) );
		var indices = new List<int>( nx * ny * 6 + (isPlate ? (nx + ny) * 12 : 0) );

		for ( int iy = 0; iy <= ny; iy++ )
		{
			var v = iy / (float)ny;
			for ( int ix = 0; ix <= nx; ix++ )
			{
				var u = ix / (float)nx;
				var idx = iy * (nx + 1) + ix;
				var n = normals[idx];
				var tangent = (along - n * Vector3.Dot( along, n )).Normal;
				if ( tangent.LengthSquared < 0.01f )
					tangent = Vector3.Cross( n, across ).Normal;
				var t4 = new Vector4( tangent.x, tangent.y, tangent.z, 1f );
				verts.Add( new Vertex( positions[idx], n, t4, new Vector4( u, v, 0f, 0f ) ) { Color = Color32.White } );
			}
		}

		// Front face winding guaranteed aligned with outward normal.
		for ( int iy = 0; iy < ny; iy++ )
		{
			for ( int ix = 0; ix < nx; ix++ )
			{
				var i00 = iy * (nx + 1) + ix;
				var i10 = i00 + 1;
				var i01 = i00 + (nx + 1);
				var i11 = i01 + 1;

				var faceN = Vector3.Cross( positions[i10] - positions[i00], positions[i01] - positions[i00] );
				if ( Vector3.Dot( faceN, normal ) >= 0f )
				{
					indices.Add( i00 ); indices.Add( i10 ); indices.Add( i11 );
					indices.Add( i00 ); indices.Add( i11 ); indices.Add( i01 );
				}
				else
				{
					indices.Add( i00 ); indices.Add( i11 ); indices.Add( i10 );
					indices.Add( i00 ); indices.Add( i01 ); indices.Add( i11 );
				}
			}
		}

		// For riveted sheet-metal plates, add a beveled outer skirt down onto the car skin so the plate reads thick & bolted.
		if ( isPlate )
			AddPlateBevelSkirt( verts, indices, positions, normals, nx, ny, normal );

		var mesh = new Mesh( mat );
		mesh.CreateVertexBuffer( verts.Count, verts );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( verts.ConvertAll( vt => vt.Position ) ).Grow( 1.5f );
		return Model.Builder.AddMesh( mesh ).Create();
	}

	static void AddPlateBevelSkirt( List<Vertex> verts, List<int> indices, Vector3[] positions, Vector3[] normals, int nx, int ny, Vector3 patchNormal )
	{
		void EmitEdge( int i0, int i1, float u0, float v0, float u1, float v1 )
		{
			var p0 = positions[i0];
			var p1 = positions[i1];
			var n0 = normals[i0];
			var n1 = normals[i1];
			var b0 = p0 - n0 * 0.42f;
			var b1 = p1 - n1 * 0.42f;
			var edgeN = Vector3.Cross( p1 - p0, b0 - p0 ).Normal;
			if ( Vector3.Dot( edgeN, patchNormal ) < -0.5f )
				edgeN = -edgeN;
			var t = (p1 - p0).Normal;
			var t4 = new Vector4( t.x, t.y, t.z, 1f );
			var start = verts.Count;
			verts.Add( new Vertex( p0, edgeN, t4, new Vector4( u0, v0, 0f, 0f ) ) { Color = Color32.White } );
			verts.Add( new Vertex( p1, edgeN, t4, new Vector4( u1, v1, 0f, 0f ) ) { Color = Color32.White } );
			verts.Add( new Vertex( b1, edgeN, t4, new Vector4( u1, v1, 0f, 0f ) ) { Color = Color32.White } );
			verts.Add( new Vertex( b0, edgeN, t4, new Vector4( u0, v0, 0f, 0f ) ) { Color = Color32.White } );
			indices.Add( start ); indices.Add( start + 1 ); indices.Add( start + 2 );
			indices.Add( start ); indices.Add( start + 2 ); indices.Add( start + 3 );
		}

		for ( int ix = 0; ix < nx; ix++ )
		{
			var u0 = ix / (float)nx;
			var u1 = (ix + 1) / (float)nx;
			EmitEdge( ix, ix + 1, u0, 0f, u1, 0f );
			var top = ny * (nx + 1) + ix;
			EmitEdge( top + 1, top, u1, 1f, u0, 1f );
		}
		for ( int iy = 0; iy < ny; iy++ )
		{
			var v0 = iy / (float)ny;
			var v1 = (iy + 1) / (float)ny;
			var left0 = iy * (nx + 1);
			var left1 = (iy + 1) * (nx + 1);
			EmitEdge( left1, left0, 0f, v1, 0f, v0 );
			EmitEdge( left0 + nx, left1 + nx, 1f, v0, 1f, v1 );
		}
	}

	static bool RaycastTris( List<TriData> tris, Vector3 origin, Vector3 dir, float maxDist, out Vector3 hitPoint, out Vector3 hitNormal )
	{
		var bestT = maxDist;
		var hit = false;
		hitPoint = default;
		hitNormal = Vector3.Up;

		for ( int i = 0; i < tris.Count; i++ )
		{
			var tri = tris[i];
			var e1 = tri.B - tri.A;
			var e2 = tri.C - tri.A;
			var pvec = Vector3.Cross( dir, e2 );
			var det = Vector3.Dot( e1, pvec );
			if ( det > -1e-6f && det < 1e-6f )
				continue;

			var invDet = 1f / det;
			var tvec = origin - tri.A;
			var u = Vector3.Dot( tvec, pvec ) * invDet;
			if ( u < 0f || u > 1f )
				continue;

			var qvec = Vector3.Cross( tvec, e1 );
			var v = Vector3.Dot( dir, qvec ) * invDet;
			if ( v < 0f || u + v > 1f )
				continue;

			var t = Vector3.Dot( e2, qvec ) * invDet;
			if ( t < 0f || t >= bestT )
				continue;

			bestT = t;
			hitPoint = origin + dir * t;
			hitNormal = tri.Normal;
			hit = true;
		}

		return hit;
	}

	bool RaycastCarBodyHullsFallback( Vector3 localOrigin, Vector3 localDir, float maxDist, out Vector3 localHit, out Vector3 localNorm )
	{
		localHit = default;
		localNorm = Vector3.Up;
		if ( !Scene.IsValid() )
			return false;

		var world = WorldTransform;
		var wStart = world.PointToWorld( localOrigin );
		var wEnd = world.PointToWorld( localOrigin + localDir * maxDist );
		var tr = Scene.Trace.Ray( wStart, wEnd )
			.WithoutTags( "wheel", "player", "debris", "item", "carglass" )
			.Run();

		if ( !tr.Hit || !tr.GameObject.IsValid() )
			return false;
		if ( tr.GameObject.Root != GameObject.Root )
			return false;
		if ( !tr.GameObject.Name.StartsWith( "Body hull" ) )
			return false;

		localHit = world.PointToLocal( tr.HitPosition );
		localNorm = world.NormalToLocal( tr.Normal ).Normal;
		return true;
	}

	// ---------------------------------------------------------------- dev command

	/// <summary>
	/// Dev: <c>backfire_quick_repair [demo|clear]</c>. Runs rally-style quick repair (deformer fitting + PBR tape/sheet-metal
	/// patches). Pass <c>demo</c> on a clean car to inflict representative front/side/hood hits first; pass <c>clear</c>
	/// for a full bodywork repair.
	/// </summary>
	[ConCmd( "backfire_quick_repair" )]
	public static void QuickRepairCommand( string mode = "" )
	{
		var damage = Game.ActiveScene?.GetAllComponents<CarDamage>().FirstOrDefault();
		if ( damage is null )
		{
			Log.Info( "[Backfire] quick_repair: no car damage component" );
			return;
		}

		if ( string.Equals( mode, "clear", StringComparison.OrdinalIgnoreCase ) )
		{
			damage.FullRepairBody();
			Log.Info( "[Backfire] quick_repair: full repair cleared all dents and patches" );
			return;
		}

		if ( string.Equals( mode, "demo", StringComparison.OrdinalIgnoreCase ) && damage.imprints.Count == 0 )
		{
			damage.SimulateHit( new Vector3( 72f, 12f, 18f ), new Vector3( -0.95f, -0.3f, 0f ), 0.85f );
			damage.SimulateHit( new Vector3( 6f, 32f, 22f ), new Vector3( 0f, -1f, 0f ), 0.65f );
			damage.SimulateHit( new Vector3( -40f, -26f, 24f ), new Vector3( 0.25f, 0.96f, 0f ), 0.45f );
		}

		damage.QuickRepairBody();
	}
}
