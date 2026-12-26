using System;
using System.Linq;
using Sandbox;

/// <summary>
/// Live paint respray and finish manager for <see cref="Car"/>. Integrates with
/// <see cref="CarConfig.Paint"/> and <see cref="Backfire.PaintFinishReader"/>/<see cref="Backfire.PaintFinishWriter"/>
/// for automatic save/restore, and supports optional economy charging via <see cref="ChargeHandler"/>.
/// </summary>
[Title( "Paint Shop" )]
[Category( "Vehicles" )]
[Icon( "format_paint" )]
public sealed class PaintShop : Component
{
	public static PaintShop Instance { get; private set; }

	/// <summary>
	/// Optional host billing delegate: <c>(price, description) => paid</c>.
	/// When null, resprays succeed for free.
	/// </summary>
	public static Func<long, string, bool> ChargeHandler { get; set; }

	/// <summary>Base cost of a respray.</summary>
	[Property, Group( "Economy" )] public long RespayPrice { get; set; } = 750;

	/// <summary>Charge for repainting at all. Off makes the paint shop free.</summary>
	[Property, Group( "Economy" )] public bool Charge { get; set; } = true;

	/// <summary>Paint finish presets supported by <c>car_paint.shader</c>.</summary>
	public enum Finish
	{
		/// <summary>Fine flake under a tight clearcoat, minimal hue shift.</summary>
		Metallic,
		/// <summary>Single-stage gloss lacquer with no flake or shift.</summary>
		Gloss,
		/// <summary>Chameleon flip shifting hue at grazing angles.</summary>
		Pearl,
		/// <summary>Coarse, bright metal flake with strong color shift.</summary>
		Flake,
		/// <summary>Rough base and satin/matte coat.</summary>
		Matte,
	}

	/// <summary>Material per finish and surcharge over the base respray price.</summary>
	public readonly record struct FinishInfo( Finish Finish, string Title, string Material, long Surcharge );

	public static readonly FinishInfo[] Finishes =
	{
		new( Finish.Metallic, "METALLIC", "materials/car_paint_base_metallic.vmat", 0 ),
		new( Finish.Gloss, "GLOSS", "materials/car_paint_base_gloss.vmat", 0 ),
		new( Finish.Pearl, "PEARL", "materials/car_paint_base.vmat", 900 ),
		new( Finish.Flake, "FLAKE", "materials/car_paint_base_flake.vmat", 1_400 ),
		new( Finish.Matte, "MATTE", "materials/car_paint_base_matte.vmat", 1_100 ),
	};

	/// <summary>Material slot hint for body paint.</summary>
	[Property, Group( "Paint" )] public string PaintMaterialSlot { get; set; } = "m_carpaint";

	public static FinishInfo InfoFor( Finish finish )
	{
		foreach ( var f in Finishes )
		{
			if ( f.Finish == finish )
				return f;
		}
		return Finishes[0];
	}

	/// <summary>Named stock colours.</summary>
	public readonly record struct Swatch( string Name, Color Color );

	public static readonly Swatch[] Palette =
	{
		new( "PEARL WHITE", new Color( 0.93f, 0.94f, 0.95f ) ),
		new( "MIDNIGHT", new Color( 0.05f, 0.06f, 0.09f ) ),
		new( "GUNMETAL", new Color( 0.28f, 0.30f, 0.33f ) ),
		new( "SILVER", new Color( 0.70f, 0.72f, 0.75f ) ),
		new( "RACING RED", new Color( 0.78f, 0.08f, 0.10f ) ),
		new( "SUNSET ORANGE", new Color( 0.95f, 0.42f, 0.06f ) ),
		new( "SIGNAL YELLOW", new Color( 0.96f, 0.80f, 0.08f ) ),
		new( "LIME", new Color( 0.55f, 0.88f, 0.12f ) ),
		new( "BRITISH GREEN", new Color( 0.06f, 0.32f, 0.16f ) ),
		new( "TEAL", new Color( 0.05f, 0.55f, 0.58f ) ),
		new( "ELECTRIC BLUE", new Color( 0.08f, 0.34f, 0.92f ) ),
		new( "DEEP PURPLE", new Color( 0.32f, 0.10f, 0.55f ) ),
		new( "MAGENTA", new Color( 0.86f, 0.10f, 0.55f ) ),
		new( "COPPER", new Color( 0.62f, 0.34f, 0.14f ) ),
	};

	Color? original;
	Finish? originalFinish;

	/// <summary>Finish currently shown on the car.</summary>
	public Finish CurrentFinish { get; private set; } = Finish.Metallic;

	protected override void OnEnabled()
	{
		Instance = this;

		Backfire.PaintFinishReader = _ => CurrentFinishName;
		Backfire.PaintFinishWriter = ( car, name ) => ApplySavedFinish( car, name );
	}

	protected override void OnDisabled()
	{
		if ( Backfire.PaintFinishWriter is not null && Instance == this )
		{
			Backfire.PaintFinishReader = null;
			Backfire.PaintFinishWriter = null;
		}

		if ( Instance == this )
			Instance = null;
	}

	static Car PlayerCar( Scene scene ) => scene?.GetAllComponents<Car>()
		.FirstOrDefault( c => !c.IsAiControlled && !c.GameObject.Tags.Has( "traffic" ) );

	static ModelRenderer Body( Car car ) => car.IsValid() ? car.GetComponent<ModelRenderer>() : null;

	/// <summary>Colour currently on the car.</summary>
	public Color Current
	{
		get
		{
			var body = Body( PlayerCar( Scene ) );
			return body?.Tint ?? Color.White;
		}
	}

	/// <summary>Cost of respraying from the session baseline to the requested colour and finish.</summary>
	public long PriceFor( Color color, Finish finish )
	{
		if ( !Charge )
			return 0;

		var sameColour = SameColor( color, original ?? Current );
		var sameFinish = finish == (originalFinish ?? CurrentFinish);
		if ( sameColour && sameFinish )
			return 0;

		return RespayPrice + InfoFor( finish ).Surcharge;
	}

	/// <summary>Snapshot current colour and finish when opening the paint screen.</summary>
	public void BeginSession()
	{
		original = Current;
		originalFinish = CurrentFinish;
	}

	/// <summary>Preview a paint colour without charging.</summary>
	public void Preview( Color color )
	{
		var car = PlayerCar( Scene );
		if ( !car.IsValid() ) return;

		foreach ( var renderer in car.GetComponentsInChildren<ModelRenderer>() )
		{
			if ( !renderer.IsValid() ) continue;
			var goName = renderer.GameObject.Name;
			if ( goName.Contains( "wheel", StringComparison.OrdinalIgnoreCase ) ||
				 goName.Contains( "caliper", StringComparison.OrdinalIgnoreCase ) ||
				 goName.Contains( "tire", StringComparison.OrdinalIgnoreCase ) )
				continue;

			renderer.Tint = color;
		}
	}

	/// <summary>Preview a finish material without charging.</summary>
	public void PreviewFinish( Finish finish )
	{
		var car = PlayerCar( Scene );
		if ( !car.IsValid() )
			return;

		ApplyFinishToCar( car, finish );
		CurrentFinish = finish;
	}

	/// <summary>Apply a finish material to the paint slot of every body renderer on a car.</summary>
	public static void ApplyFinishToCar( Car car, Finish finish )
	{
		if ( !car.IsValid() )
			return;

		var material = Material.Load( InfoFor( finish ).Material );
		if ( material is null )
			return;

		foreach ( var renderer in car.GetComponentsInChildren<ModelRenderer>() )
		{
			if ( !renderer.IsValid() )
				continue;

			var goName = renderer.GameObject.Name;
			if ( goName.Contains( "wheel", StringComparison.OrdinalIgnoreCase ) ||
				 goName.Contains( "caliper", StringComparison.OrdinalIgnoreCase ) ||
				 goName.Contains( "tire", StringComparison.OrdinalIgnoreCase ) )
				continue;

			var materials = renderer.Materials;
			for ( var i = 0; i < materials.Count; i++ )
			{
				var originalMat = materials.GetOriginal( i );
				if ( originalMat is null )
					continue;

				if ( IsPaintSlot( originalMat.ResourcePath, originalMat.Name ) )
					materials.SetOverride( i, material );
			}
		}
	}

	static string FileNameWithoutExtension( string path )
	{
		if ( string.IsNullOrEmpty( path ) )
			return "";

		var slash = Math.Max( path.LastIndexOf( '/' ), path.LastIndexOf( '\\' ) );
		var start = slash >= 0 ? slash + 1 : 0;
		var dot = path.LastIndexOf( '.' );
		var length = dot > start ? dot - start : path.Length - start;
		return length > 0 ? path.Substring( start, length ) : "";
	}

	static bool IsPaintSlot( string path, string name )
	{
		var file = FileNameWithoutExtension( path );
		var text = $"{file} {name}".ToLowerInvariant();

		if ( text.StartsWith( "int_" ) || text.Contains( " int_" ) )
			return false;

		if ( text.Contains( "trim" ) || text.Contains( "underbody" ) || text.Contains( "interior" ) || text.Contains( "glass" ) || text.Contains( "light" ) || text.Contains( "rim" ) || text.Contains( "advan" ) || text.Contains( "black_paint" ) )
			return false;

		return text.Contains( "paint" ) ||
			   text.Contains( "ext_body" ) ||
			   text.Contains( "livrea" ) ||
			   text.Contains( "body_color" ) ||
			   file.ToLowerInvariant() == "body" ||
			   name?.ToLowerInvariant() == "body";
	}

	/// <summary>Restore the colour and finish from the start of the session.</summary>
	public void Cancel()
	{
		if ( original is { } colour )
			Preview( colour );
		if ( originalFinish is { } finish )
			PreviewFinish( finish );
		original = null;
		originalFinish = null;
	}

	/// <summary>Confirm the previewed colour and finish, invoking <see cref="ChargeHandler"/> if assigned.</summary>
	public bool Confirm()
	{
		var car = PlayerCar( Scene );
		var body = Body( car );
		if ( body is null )
			return false;

		var price = PriceFor( body.Tint, CurrentFinish );
		if ( price > 0 && ChargeHandler is not null )
		{
			if ( !ChargeHandler( price, $"respray ({InfoFor( CurrentFinish ).Title})" ) )
			{
				Cancel();
				return false;
			}
		}

		original = body.Tint;
		originalFinish = CurrentFinish;

		Scene.GetAllComponents<CarSaveManager>().FirstOrDefault()?.SaveGarageState( "respray" );
		return true;
	}

	/// <summary>Apply a finish read back from a saved <see cref="CarConfig"/>.</summary>
	public void ApplySavedFinish( Car car, string name )
	{
		if ( string.IsNullOrWhiteSpace( name ) )
			return;
		if ( !Enum.TryParse<Finish>( name, true, out var finish ) )
			return;

		if ( !car.IsValid() )
			car = PlayerCar( Scene );

		if ( car.IsValid() )
		{
			ApplyFinishToCar( car, finish );
			CurrentFinish = finish;
			original = Current;
			originalFinish = finish;
		}
	}

	public void ApplySavedFinish( string name ) => ApplySavedFinish( PlayerCar( Scene ), name );

	/// <summary>Name of the current finish, for persistence.</summary>
	public string CurrentFinishName => CurrentFinish.ToString();

	static bool SameColor( Color a, Color b )
		=> MathF.Abs( a.r - b.r ) < 0.004f
		&& MathF.Abs( a.g - b.g ) < 0.004f
		&& MathF.Abs( a.b - b.b ) < 0.004f;

	/// <summary>Index of the palette entry matching a colour, or -1 for a custom mix.</summary>
	public static int PaletteIndexOf( Color color )
	{
		for ( var i = 0; i < Palette.Length; i++ )
		{
			if ( SameColor( Palette[i].Color, color ) )
				return i;
		}
		return -1;
	}
}
