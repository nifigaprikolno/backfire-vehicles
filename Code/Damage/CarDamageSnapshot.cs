using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

/// <summary>Serializable snapshot of <see cref="CarCondition"/> across scene reloads.</summary>
public sealed class CarConditionSnapshot
{
	public float TireFl { get; set; }
	public float TireFr { get; set; }
	public float TireRl { get; set; }
	public float TireRr { get; set; }
	public float Brakes { get; set; }
	public float Suspension { get; set; }
	public float Engine { get; set; }
	public float Glass { get; set; }
	public float Body { get; set; }

	public int QuickBrakes { get; set; }
	public int QuickSuspension { get; set; }
	public int QuickEngine { get; set; }
	public int QuickBody { get; set; }

	public float WearMultBrakes { get; set; } = 1f;
	public float WearMultSuspension { get; set; } = 1f;
	public float WearMultEngine { get; set; } = 1f;
	public float WearMultBody { get; set; } = 1f;
}

/// <summary>Serializable dent imprint in car space.</summary>
public sealed class CarImprintSnapshot
{
	public Vector3 Point { get; set; }
	public Rotation Frame { get; set; }
	public float YMin { get; set; }
	public float YMax { get; set; }
	public float ZMin { get; set; }
	public float ZMax { get; set; }
	public float Depth { get; set; }
	public float Reach { get; set; }
	public Vector3 Push { get; set; }
	public bool Critical { get; set; }
}

/// <summary>One shader paint mark (scuff or scratch) in its renderer's model space.</summary>
public sealed class CarPaintMarkSnapshot
{
	public Vector3 Centre { get; set; }
	public Vector3 Normal { get; set; }
	public Vector3 Along { get; set; }
	public float HalfLength { get; set; }
	public float Width { get; set; }
	public float Force { get; set; }
	public float Seed { get; set; }
	public int Kind { get; set; }
}

/// <summary>Paint marks belonging to one <see cref="ModelRenderer"/> keyed by its path relative to the car root.</summary>
public sealed class CarPaintMarkGroupSnapshot
{
	public string RendererPath { get; set; } = "";
	public List<CarPaintMarkSnapshot> Marks { get; set; } = new();
}

/// <summary>One shader glass crack/chip/crazing entry keyed by its <see cref="CarGlassPane"/> relative path.</summary>
public sealed class CarGlassCrackSnapshot
{
	public string PanePath { get; set; } = "";
	public Vector3 Centre { get; set; }
	public Vector3 Normal { get; set; }
	public float Radius { get; set; }
	public int Kind { get; set; }
	public float Seed { get; set; }
	public float HalfU { get; set; }
	public float HalfV { get; set; }
}

/// <summary>Per-pane crack count and recorded bend threshold keyed by relative path.</summary>
public sealed class CarGlassPaneStateSnapshot
{
	public string PanePath { get; set; } = "";
	public bool Broken { get; set; }
	public int Cracks { get; set; }
	public float Bend { get; set; }
}

/// <summary>Serializable state of one <see cref="CarBodyPart"/> keyed by its path relative to the car root.</summary>
public sealed class CarBodyPartSnapshot
{
	public string PartPath { get; set; } = "";
	public float Damage { get; set; }
	public int State { get; set; }
	public Vector3 Hinge { get; set; }
	public Vector3 Axis { get; set; }
	public float Angle { get; set; }
	public float HoodFatigue { get; set; }
}

/// <summary>One visual quick-repair patch (tape strip or riveted sheet-metal plate) in car space.</summary>
public sealed class CarRepairPatchSnapshot
{
	public int Kind { get; set; }
	public Vector3 Position { get; set; }
	public Vector3 Normal { get; set; }
	public Vector3 Along { get; set; }
	public float Length { get; set; }
	public float Width { get; set; }
	public int Seed { get; set; }
	public bool Curved { get; set; } = true;
}

/// <summary>
/// Full cross-scene snapshot of a car's exterior damage, panels, paint marks, glass cracks/breaks,
/// quick-repair patches, detached tires, and mechanical wear (<see cref="CarCondition"/>).
/// </summary>
public sealed class CarDamageSnapshot
{
	public int Version { get; set; } = 1;

	// CarDamage synced scalars + chip baseline
	public float ZoneFront { get; set; }
	public float ZoneRear { get; set; }
	public float ZoneLeft { get; set; }
	public float ZoneRight { get; set; }
	public float ZoneRoof { get; set; }
	public float ZoneUnder { get; set; }
	public float Pull { get; set; }
	public bool IsWrecked { get; set; }
	public float GlassChipped { get; set; }
	public bool GlassLookBroken { get; set; }

	// Detached tires (Car.Tires.cs)
	public bool TireFlDetached { get; set; }
	public bool TireFrDetached { get; set; }
	public bool TireRlDetached { get; set; }
	public bool TireRrDetached { get; set; }

	// Exterior dirt / mud accumulation (CarDamage.Dirt.cs)
	public float DirtFront { get; set; }
	public float DirtRear { get; set; }
	public float DirtLeft { get; set; }
	public float DirtRight { get; set; }
	public float DirtRoof { get; set; }
	public float DirtLower { get; set; }
	public float DirtWetness { get; set; }
	public float DirtColorR { get; set; } = CarDamage.DefaultDirtR;
	public float DirtColorG { get; set; } = CarDamage.DefaultDirtG;
	public float DirtColorB { get; set; } = CarDamage.DefaultDirtB;

	// Mechanical wear (CarCondition)
	public CarConditionSnapshot Condition { get; set; } = new();

	// Visual / structural collections
	public List<CarImprintSnapshot> Imprints { get; set; } = new();
	public List<CarPaintMarkGroupSnapshot> PaintMarks { get; set; } = new();
	public List<CarGlassCrackSnapshot> GlassCracks { get; set; } = new();
	public List<CarGlassPaneStateSnapshot> GlassPanes { get; set; } = new();
	public List<CarBodyPartSnapshot> BodyParts { get; set; } = new();
	public List<CarRepairPatchSnapshot> RepairPatches { get; set; } = new();
}

public sealed partial class CarDamage
{
	/// <summary>True once <see cref="OnStart"/> has discovered parts, panes, shell renderers, and sibling components.</summary>
	public bool IsDamageInitialized => random is not null;

	/// <summary>
	/// Stable hierarchy path of <paramref name="go"/> relative to this car root (<c>""</c> for the root itself).
	/// Used to match <see cref="CarBodyPart"/>, <see cref="CarGlassPane"/>, and <see cref="ModelRenderer"/> across scene reloads.
	/// </summary>
	string RelativePath( GameObject go )
	{
		if ( !go.IsValid() || go == GameObject )
			return "";

		var segments = new List<string>( 4 );
		for ( var cur = go; cur.IsValid() && cur != GameObject; cur = cur.Parent )
			segments.Add( cur.Name );

		segments.Reverse();
		return string.Join( "/", segments );
	}

	/// <summary>Captures all damage, dents, paint marks, glass state, panel states, detached tires, and mechanical wear.</summary>
	public CarDamageSnapshot CaptureSnapshot()
	{
		var activeCar = car.IsValid() ? car : GetComponent<Car>();
		var activeCondition = condition.IsValid() ? condition : GetComponent<CarCondition>();

		var snap = new CarDamageSnapshot
		{
			ZoneFront = ZoneFront,
			ZoneRear = ZoneRear,
			ZoneLeft = ZoneLeft,
			ZoneRight = ZoneRight,
			ZoneRoof = ZoneRoof,
			ZoneUnder = ZoneUnder,
			Pull = Pull,
			IsWrecked = IsWrecked,
			GlassChipped = glassChipped,
			GlassLookBroken = glassLookBroken,
			TireFlDetached = activeCar.IsValid() && activeCar.FrontLeftTireDetached,
			TireFrDetached = activeCar.IsValid() && activeCar.FrontRightTireDetached,
			TireRlDetached = activeCar.IsValid() && activeCar.RearLeftTireDetached,
			TireRrDetached = activeCar.IsValid() && activeCar.RearRightTireDetached,
			DirtFront = DirtFront,
			DirtRear = DirtRear,
			DirtLeft = DirtLeft,
			DirtRight = DirtRight,
			DirtRoof = DirtRoof,
			DirtLower = DirtLower,
			DirtWetness = DirtWetness,
			DirtColorR = DirtColorR,
			DirtColorG = DirtColorG,
			DirtColorB = DirtColorB,
			Condition = activeCondition.IsValid() ? activeCondition.CaptureSnapshot() : new CarConditionSnapshot(),
		};

		foreach ( var i in imprints )
		{
			snap.Imprints.Add( new CarImprintSnapshot
			{
				Point = i.Point,
				Frame = i.Frame,
				YMin = i.YMin,
				YMax = i.YMax,
				ZMin = i.ZMin,
				ZMax = i.ZMax,
				Depth = i.Depth,
				Reach = i.Reach,
				Push = i.Push,
				Critical = i.Critical,
			} );
		}

		foreach ( var (renderer, list) in paintMarks )
		{
			if ( !renderer.IsValid() || list is null || list.Count == 0 )
				continue;
			// Skip detached debris copies (they are not descendants of this car).
			if ( renderer.GameObject != GameObject && !IsDescendantOfCar( renderer.GameObject ) )
				continue;

			var group = new CarPaintMarkGroupSnapshot { RendererPath = RelativePath( renderer.GameObject ) };
			foreach ( var m in list )
			{
				group.Marks.Add( new CarPaintMarkSnapshot
				{
					Centre = m.Centre,
					Normal = m.Normal,
					Along = m.Along,
					HalfLength = m.HalfLength,
					Width = m.Width,
					Force = m.Force,
					Seed = m.Seed,
					Kind = m.Kind,
				} );
			}
			snap.PaintMarks.Add( group );
		}

		foreach ( var c in glassCracks )
		{
			if ( c.Pane < 0 || c.Pane >= panes.Count || !panes[c.Pane].IsValid() )
				continue;
			snap.GlassCracks.Add( new CarGlassCrackSnapshot
			{
				PanePath = RelativePath( panes[c.Pane].GameObject ),
				Centre = c.Centre,
				Normal = c.Normal,
				Radius = c.Radius,
				Kind = c.Kind,
				Seed = c.Seed,
				HalfU = c.HalfU,
				HalfV = c.HalfV,
			} );
		}

		for ( int k = 0; k < panes.Count; k++ )
		{
			var pane = panes[k];
			if ( !pane.IsValid() )
				continue;

			var broken = brokenPanes.Contains( k );
			var cracks = paneCracks.GetValueOrDefault( k );
			var bend = paneBend.GetValueOrDefault( k );
			if ( !broken && cracks == 0 && bend <= 0f )
				continue;

			snap.GlassPanes.Add( new CarGlassPaneStateSnapshot
			{
				PanePath = RelativePath( pane.GameObject ),
				Broken = broken,
				Cracks = cracks,
				Bend = bend,
			} );
		}

		foreach ( var part in parts )
		{
			if ( !part.IsValid() )
				continue;
			if ( part.State == BodyPartState.Attached && part.Damage <= 0.0001f )
				continue;

			snap.BodyParts.Add( new CarBodyPartSnapshot
			{
				PartPath = RelativePath( part.GameObject ),
				Damage = part.Damage,
				State = (int)part.State,
				Hinge = part.SnapshotHinge,
				Axis = part.SnapshotAxis,
				Angle = part.SnapshotAngle,
				HoodFatigue = part.SnapshotHoodFatigue,
			} );
		}

		foreach ( var patch in repairPatches )
		{
			if ( patch is null )
				continue;
			snap.RepairPatches.Add( new CarRepairPatchSnapshot
			{
				Kind = patch.Kind,
				Position = patch.Position,
				Normal = patch.Normal,
				Along = patch.Along,
				Length = patch.Length,
				Width = patch.Width,
				Seed = patch.Seed,
				Curved = patch.Curved,
			} );
		}

		return snap;
	}

	bool IsDescendantOfCar( GameObject go )
	{
		for ( var cur = go; cur.IsValid(); cur = cur.Parent )
		{
			if ( cur == GameObject )
				return true;
		}
		return false;
	}

	/// <summary>
	/// Silently restores a captured snapshot onto a freshly spawned car with zero impact sounds,
	/// zero glass shards, zero loose-part debris, and zero camera shake.
	/// Call on every peer for local visuals (<paramref name="applySyncedOwnerFields"/> = <c>!IsProxy</c>).
	/// </summary>
	public void ApplySnapshot( CarDamageSnapshot snap, bool applySyncedOwnerFields = true )
	{
		if ( snap is null )
			return;

		car = car.IsValid() ? car : GetComponent<Car>();
		condition = condition.IsValid() ? condition : GetComponent<CarCondition>();
		tuning = tuning.IsValid() ? tuning : GetComponent<CarTuning>();
		passengerDoor = passengerDoor.IsValid() ? passengerDoor : GetComponent<IDoorGlassHost>();

		// 1. Clean any prior local visual state silently (no RPCs).
		ClearVisualStateLocal();

		// 2. Restore body part states BEFORE imprints so Shape(imprint) skips Lost parts cleanly.
		var partByPath = new Dictionary<string, CarBodyPart>( parts.Count, StringComparer.Ordinal );
		foreach ( var part in parts )
		{
			if ( part.IsValid() )
				partByPath[RelativePath( part.GameObject )] = part;
		}

		foreach ( var part in parts )
		{
			if ( part.IsValid() )
				part.ApplySnapshotState( 0f, BodyPartState.Attached, Vector3.Zero, Vector3.Zero, 0f, 0f );
		}

		if ( snap.BodyParts is not null )
		{
			foreach ( var p in snap.BodyParts )
			{
				if ( p is null || string.IsNullOrEmpty( p.PartPath ) )
					continue;
				if ( !partByPath.TryGetValue( p.PartPath, out var part ) || !part.IsValid() )
					continue;

				var state = p.State is >= (int)BodyPartState.Attached and <= (int)BodyPartState.Damaged
					? (BodyPartState)p.State
					: BodyPartState.Attached;
				part.ApplySnapshotState( p.Damage, state, p.Hinge, p.Axis, p.Angle, p.HoodFatigue );
			}
		}

		// 3. Restore dents / imprints silently at Weight = 1 (never Growing, never calling BendGlass/PlayWreck).
		if ( snap.Imprints is not null )
		{
			foreach ( var entry in snap.Imprints )
			{
				if ( entry is null || entry.Depth <= 0.05f )
					continue;

				var imprint = new Imprint
				{
					Point = entry.Point,
					Frame = entry.Frame,
					YMin = entry.YMin,
					YMax = entry.YMax,
					ZMin = entry.ZMin,
					ZMax = entry.ZMax,
					Depth = entry.Depth,
					Reach = entry.Reach,
					Push = entry.Push.LengthSquared > 0.0001f ? entry.Push.Normal : entry.Frame.Forward,
					Critical = entry.Critical,
					Weight = 1f,
					Growing = false,
				};
				imprint.Body = MakeDeformer( GameObject, imprint, out imprint.BodyDeformer );
				imprints.Add( imprint );
				Shape( imprint );
			}
		}

		ShapeHoodBow();
		MoveFixtures();

		// 3b. Restore quick-repair patches AFTER parts & fitted imprints so meshes conform accurately.
		if ( snap.RepairPatches is not null && snap.RepairPatches.Count > 0 )
		{
			foreach ( var rp in snap.RepairPatches )
			{
				if ( rp is null || repairPatches.Count >= MaxRepairPatches )
					continue;
				repairPatches.Add( new CarRepairPatchSnapshot
				{
					Kind = rp.Kind,
					Position = rp.Position,
					Normal = rp.Normal,
					Along = rp.Along,
					Length = rp.Length,
					Width = rp.Width,
					Seed = rp.Seed,
					Curved = rp.Curved,
				} );
			}
			RebuildRepairPatchMeshes();
		}

		// 4. Restore shader paint marks by relative renderer path and trigger GPU upload.
		if ( snap.PaintMarks is not null && snap.PaintMarks.Count > 0 )
		{
			var renderersByPath = new Dictionary<string, ModelRenderer>( StringComparer.Ordinal );
			foreach ( var r in GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( !r.IsValid() || r.Model is null || r is SkinnedModelRenderer || r.GameObject.Tags.Has( "carglass" ) )
					continue;
				renderersByPath[RelativePath( r.GameObject )] = r;
			}

			foreach ( var group in snap.PaintMarks )
			{
				if ( group?.Marks is null || group.Marks.Count == 0 )
					continue;
				if ( !renderersByPath.TryGetValue( group.RendererPath ?? "", out var r ) || !r.IsValid() )
					continue;

				var list = new List<PaintMark>( Math.Min( group.Marks.Count, MaxPaintMarks ) );
				foreach ( var m in group.Marks )
				{
					if ( m is null || list.Count >= MaxPaintMarks )
						continue;
					list.Add( new PaintMark
					{
						Centre = m.Centre,
						Normal = m.Normal,
						Along = m.Along,
						HalfLength = m.HalfLength,
						Width = m.Width,
						Force = Math.Clamp( m.Force, 0f, 1f ),
						Seed = m.Seed,
						Kind = m.Kind,
					} );
				}

				if ( list.Count > 0 )
				{
					paintMarks[r] = list;
					paintMarksDirty.Add( r );
				}
			}

			sincePaintMarksUpload = 10f;
			UploadPaintMarks();
		}

		// 5. Restore glass state silently (NO ShatterPane -> zero sound, zero shard physics, zero burst FX).
		var paneIndexByPath = new Dictionary<string, int>( panes.Count, StringComparer.Ordinal );
		for ( int k = 0; k < panes.Count; k++ )
		{
			if ( panes[k].IsValid() )
				paneIndexByPath[RelativePath( panes[k].GameObject )] = k;
		}

		if ( snap.GlassPanes is not null )
		{
			foreach ( var gp in snap.GlassPanes )
			{
				if ( gp is null || string.IsNullOrEmpty( gp.PanePath ) )
					continue;
				if ( !paneIndexByPath.TryGetValue( gp.PanePath, out var idx ) )
					continue;

				if ( gp.Broken )
					brokenPanes.Add( idx );
				if ( gp.Cracks > 0 )
					paneCracks[idx] = gp.Cracks;
				if ( gp.Bend > 0f )
					paneBend[idx] = gp.Bend;
			}
		}

		if ( snap.GlassCracks is not null )
		{
			foreach ( var gc in snap.GlassCracks )
			{
				if ( gc is null || glassCracks.Count >= MaxGlassCracks )
					continue;
				if ( !paneIndexByPath.TryGetValue( gc.PanePath ?? "", out var idx ) )
					continue;
				if ( brokenPanes.Contains( idx ) )
					continue;

				glassCracks.Add( new GlassCrack
				{
					Pane = idx,
					Centre = gc.Centre,
					Normal = gc.Normal,
					Radius = gc.Radius,
					Kind = gc.Kind,
					Seed = gc.Seed,
					HalfU = gc.HalfU,
					HalfV = gc.HalfV,
				} );
			}
		}

		glassLookBroken = snap.GlassLookBroken;
		glassCracksDirty = true;
		ApplyGlassLook();
		UpdateBrokenGlass();
		UploadGlassCracks();

		// 6. Owner-authoritative [Sync] fields & physics/tuning convergence.
		if ( applySyncedOwnerFields && !IsProxy )
		{
			ZoneFront = Math.Clamp( snap.ZoneFront, 0f, 1f );
			ZoneRear = Math.Clamp( snap.ZoneRear, 0f, 1f );
			ZoneLeft = Math.Clamp( snap.ZoneLeft, 0f, 1f );
			ZoneRight = Math.Clamp( snap.ZoneRight, 0f, 1f );
			ZoneRoof = Math.Clamp( snap.ZoneRoof, 0f, 1f );
			ZoneUnder = Math.Clamp( snap.ZoneUnder, 0f, 1f );
			ApplyDirtSnapshot( snap );
			Pull = Math.Clamp( snap.Pull, -MaxPull, MaxPull );
			IsWrecked = snap.IsWrecked;
			glassChipped = MathF.Max( snap.GlassChipped, snap.Condition?.Glass ?? 0f );

			// Suppress false collision measurement on the spawn frame and converge steering/drag right away.
			sinceTeleport = 0f;
			pending = null;
			tearBrakeLeft = 0f;
			lastStepPosition = WorldPosition;
			stepVelocity = Vector3.Zero;
			sinceApply = 10f;
			appliedDrag = -1f;
			appliedPull = float.NaN;

			if ( car.IsValid() )
			{
				car.SetDetachedTires( snap.TireFlDetached, snap.TireFrDetached, snap.TireRlDetached, snap.TireRrDetached );
				car.SteerTrim = Pull;
				appliedPull = Pull;
			}

			if ( condition.IsValid() && snap.Condition is not null )
				condition.ApplySnapshot( snap.Condition );

			GetComponent<ICarWaterState>()?.Reset();
		}

		UploadDirt( force: true );
		BumpExterior();
	}

	void ClearVisualStateLocal()
	{
		foreach ( var go in marks )
			if ( go.IsValid() )
				go.Destroy();
		marks.Clear();

		ClearPaintMarks();
		ClearDirtLocal();
		ClearRepairPatches();

		foreach ( var imprint in imprints )
			DestroyImprint( imprint );
		imprints.Clear();

		if ( hoodBow.IsValid() )
			hoodBow.GameObject.Destroy();
		hoodBow = null;

		brokenPanes.Clear();
		paneCracks.Clear();
		paneBend.Clear();
		glassCracks.Clear();
		glassCracksDirty = true;
		glassLookBroken = false;

		foreach ( var go in glassMarks )
			if ( go.IsValid() )
				go.Destroy();
		glassMarks.Clear();
	}
}
