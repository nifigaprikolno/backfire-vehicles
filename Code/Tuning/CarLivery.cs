using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Applies a livery material to all painted body panels of a car, overriding only car-paint
/// material slots so glass, plastics, lights, and chrome remain intact while <see cref="CarDamage"/>
/// scratches and dents continue to work natively on <c>car_paint.shader</c>.
/// </summary>
[Title( "Car Livery" )]
[Category( "Vehicles" )]
[Icon( "palette" )]
public sealed class CarLivery : Component
{
	/// <summary>
	/// Optional host resolver mapping <c>(carId, liveryId) => paintMaterialPath</c>.
	/// When null or returning empty, <see cref="LiveryMaterialPath"/> is used directly.
	/// </summary>
	public static Func<string, string, string> ResolveLiveryMaterial { get; set; }

	/// <summary>Default car id when spawned without an explicit <see cref="CarId"/>.</summary>
	[Property] public string DefaultCarId { get; set; } = "";

	/// <summary>Direct material path override used when no <see cref="ResolveLiveryMaterial"/> hook supplies one.</summary>
	[Property] public string LiveryMaterialPath { get; set; } = "";

	/// <summary>When true, resets painted renderer tints to white while a livery material is active.</summary>
	[Property] public bool UseWhiteTint { get; set; } = true;

	/// <summary>Synced car id so network peers resolve the same livery.</summary>
	[Sync] public string CarId { get; set; } = "";

	/// <summary>Synced livery id within <see cref="CarId"/> (empty = factory default).</summary>
	[Sync] public string LiveryId { get; set; } = "";

	string appliedCarId;
	string appliedLiveryId;
	string appliedMaterialPath;
	readonly Dictionary<ModelRenderer, Color> originalTints = new();

	public void SetLivery( string carId, string liveryId )
	{
		CarId = string.IsNullOrWhiteSpace( carId ) ? DefaultCarId : carId;
		LiveryId = liveryId ?? "";
		ApplyIfNeeded();
	}

	public void SetLiveryMaterial( string materialPath )
	{
		LiveryMaterialPath = materialPath ?? "";
		ApplyIfNeeded();
	}

	protected override void OnStart()
	{
		if ( Scene.IsEditor )
			return;

		ApplyIfNeeded();
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor )
			return;

		ApplyIfNeeded();
	}

	void ApplyIfNeeded()
	{
		var targetCar = !string.IsNullOrWhiteSpace( CarId ) ? CarId : DefaultCarId;
		var targetLivery = LiveryId ?? "";
		var resolvedPath = ResolveLiveryMaterial?.Invoke( targetCar, targetLivery );
		if ( string.IsNullOrWhiteSpace( resolvedPath ) )
			resolvedPath = LiveryMaterialPath ?? "";

		if ( string.Equals( appliedCarId, targetCar, StringComparison.OrdinalIgnoreCase )
			&& string.Equals( appliedLiveryId, targetLivery, StringComparison.OrdinalIgnoreCase )
			&& string.Equals( appliedMaterialPath, resolvedPath, StringComparison.OrdinalIgnoreCase ) )
			return;

		appliedCarId = targetCar;
		appliedLiveryId = targetLivery;
		appliedMaterialPath = resolvedPath;

		Material liveryMat = null;
		if ( !string.IsNullOrWhiteSpace( resolvedPath ) )
		{
			liveryMat = Material.Load( resolvedPath );
			if ( liveryMat is null || liveryMat.IsError )
			{
				Log.Warning( $"[Backfire] livery: material '{resolvedPath}' failed to load for {targetCar}/{targetLivery}; keeping factory paint" );
				liveryMat = null;
			}
		}

		var swappedRenderers = 0;
		foreach ( var r in GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( !r.IsValid() || r.Model is null )
				continue;

			var count = r.Materials.Count;
			var matchedPaintSlot = false;
			for ( int mi = 0; mi < count; mi++ )
			{
				var orig = r.Materials.GetOriginal( mi );
				if ( orig is null || !IsCarPaintMaterial( orig.Name ) )
					continue;

				matchedPaintSlot = true;
				r.Materials.SetOverride( mi, liveryMat );
			}

			if ( !matchedPaintSlot )
				continue;

			if ( !originalTints.ContainsKey( r ) )
				originalTints[r] = r.Tint;

			r.Tint = liveryMat is not null && UseWhiteTint ? Color.White : originalTints[r];
			swappedRenderers++;
		}

		if ( liveryMat is not null )
			Log.Info( $"[Backfire] livery: applied '{resolvedPath}' to {swappedRenderers} renderers on '{GameObject.Name}'" );
	}

	static bool IsCarPaintMaterial( string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) )
			return false;
		return name.Contains( "car_paint", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "m_carpaint", StringComparison.OrdinalIgnoreCase );
	}
}
