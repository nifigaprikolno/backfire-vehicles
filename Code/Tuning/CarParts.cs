using System;
using Sandbox;

/// <summary>
/// The aftermarket parts installed on a car - what's physically bolted on, Underground-2
/// style: every slot is an individual part chosen separately, so you can run Race pads on
/// stock rotors or Drift sway bars under Race springs. This only selects parts and exposes
/// the data they unlock; it doesn't touch <see cref="Car"/> itself. <see cref="CarTuning"/>
/// reads these and does the actual tuning.
/// </summary>
[Title( "Car Parts" )]
[Category( "Physics" )]
[Icon( "build" )]
public class CarParts : Component
{
	[Property, Group( "Engine" )] public AirIntakeTier AirIntake { get; set; } = AirIntakeTier.Stock;
	[Property, Group( "Engine" )] public ExhaustTier Exhaust { get; set; } = ExhaustTier.Stock;
	[Property, Group( "Engine" )] public CamshaftTier Camshaft { get; set; } = CamshaftTier.Stock;
	[Property, Group( "Engine" )] public EcuTier Ecu { get; set; } = EcuTier.Stock;
	[Property, Group( "Engine" )] public TurboTier Turbo { get; set; } = TurboTier.NaturallyAspirated;

	[Property, Group( "Brakes" )] public BrakePadTier BrakePads { get; set; } = BrakePadTier.Stock;
	[Property, Group( "Brakes" )] public BrakeRotorTier BrakeRotors { get; set; } = BrakeRotorTier.Stock;
	[Property, Group( "Brakes" )] public BrakeBiasTier BrakeBiasController { get; set; } = BrakeBiasTier.Fixed;

	[Property, Group( "Transmission" )] public ClutchTier Clutch { get; set; } = ClutchTier.Stock;
	[Property, Group( "Transmission" )] public GearboxTier Gearbox { get; set; } = GearboxTier.Stock;
	[Property, Group( "Transmission" )] public FlywheelTier Flywheel { get; set; } = FlywheelTier.Stock;
	[Property, Group( "Transmission" )] public DifferentialTier Differential { get; set; } = DifferentialTier.Open;

	[Property, Group( "Suspension" )] public SpringsTier Springs { get; set; } = SpringsTier.Stock;
	[Property, Group( "Suspension" )] public DampersTier Dampers { get; set; } = DampersTier.Stock;
	[Property, Group( "Suspension" )] public SwayBarTier SwayBars { get; set; } = SwayBarTier.Stock;

	/// <summary>How much of the car has been thrown away. Lives with the chassis parts because that
	/// is what it is - the shell, minus everything that was not holding it together.</summary>
	[Property, Group( "Suspension" )] public WeightReductionTier WeightReduction { get; set; } = WeightReductionTier.Stock;

	[Property, Group( "Wheels && Aero" )] public TireCompound Tires { get; set; } = TireCompound.Street;

	/// <summary>Section width - its own slot, see <see cref="TireWidthPartData"/>. Compound is what the rubber is made of; this is how much of it there is.</summary>
	[Property, Group( "Wheels && Aero" )] public TireWidthTier TireWidth { get; set; } = TireWidthTier.Stock185;
	[Property, Group( "Wheels && Aero" )] public FrontAeroTier FrontAero { get; set; } = FrontAeroTier.None;
	[Property, Group( "Wheels && Aero" )] public RearAeroTier RearAero { get; set; } = RearAeroTier.None;

	/// <summary>
	/// The ECONOMY-AWARE install path: asks the game's <see cref="Backfire.PartInstallApproval"/>
	/// (insufficient funds / not owned = false), sets the slot, re-applies the tuning and raises
	/// <see cref="Backfire.PartInstalled"/> so the wallet gets charged. Game UIs should install
	/// through THIS; direct property writes stay legal for editor work and for loading a saved
	/// <see cref="CarConfig"/>, which never asks (the player already owns that configuration).
	/// </summary>
	public bool TryInstall( string slot, string tier )
	{
		var car = GetComponent<Car>();

		if ( Backfire.PartInstallApproval is { } approve && !approve( car, slot, tier ) )
			return false;

		if ( !SetSlot( slot, tier ) )
			return false;

		Components.Get<CarTuning>()?.Apply();
		Backfire.RaisePartInstalled( car, slot, tier );
		return true;
	}

	bool SetSlot( string slot, string tier ) => slot switch
	{
		nameof( AirIntake ) => TrySet<AirIntakeTier>( tier, v => AirIntake = v ),
		nameof( Exhaust ) => TrySet<ExhaustTier>( tier, v => Exhaust = v ),
		nameof( Camshaft ) => TrySet<CamshaftTier>( tier, v => Camshaft = v ),
		nameof( Ecu ) => TrySet<EcuTier>( tier, v => Ecu = v ),
		nameof( Turbo ) => TrySet<TurboTier>( tier, v => Turbo = v ),
		nameof( BrakePads ) => TrySet<BrakePadTier>( tier, v => BrakePads = v ),
		nameof( BrakeRotors ) => TrySet<BrakeRotorTier>( tier, v => BrakeRotors = v ),
		nameof( BrakeBiasController ) => TrySet<BrakeBiasTier>( tier, v => BrakeBiasController = v ),
		nameof( Clutch ) => TrySet<ClutchTier>( tier, v => Clutch = v ),
		nameof( Gearbox ) => TrySet<GearboxTier>( tier, v => Gearbox = v ),
		nameof( Flywheel ) => TrySet<FlywheelTier>( tier, v => Flywheel = v ),
		nameof( Differential ) => TrySet<DifferentialTier>( tier, v => Differential = v ),
		nameof( Springs ) => TrySet<SpringsTier>( tier, v => Springs = v ),
		nameof( Dampers ) => TrySet<DampersTier>( tier, v => Dampers = v ),
		nameof( SwayBars ) => TrySet<SwayBarTier>( tier, v => SwayBars = v ),
		nameof( WeightReduction ) => TrySet<WeightReductionTier>( tier, v => WeightReduction = v ),
		nameof( Tires ) => TrySet<TireCompound>( tier, v => Tires = v ),
		nameof( TireWidth ) => TrySet<TireWidthTier>( tier, v => TireWidth = v ),
		nameof( FrontAero ) => TrySet<FrontAeroTier>( tier, v => FrontAero = v ),
		nameof( RearAero ) => TrySet<RearAeroTier>( tier, v => RearAero = v ),
		_ => false,
	};

	static bool TrySet<T>( string name, Action<T> assign ) where T : struct, Enum
	{
		if ( !Enum.TryParse<T>( name, true, out var value ) )
			return false;

		assign( value );
		return true;
	}

	// The inspector only validates the component being edited - part swaps happen HERE, but the
	// sliders, tier-default logic, and the final push into Car all live on CarTuning. Without
	// this forward, changing a part in the inspector did nothing until something else happened
	// to re-run CarTuning.Apply (play start, slider touch...).
	protected override void OnValidate()
	{
		var tuning = Components.Get<CarTuning>();
		Log.Info( $"[Parts] OnValidate fired - forwarding to CarTuning: {( tuning is null ? "NOT FOUND" : "ok" )}" );
		tuning?.Apply();
	}

	// Guaranteed manual path: inspector buttons reliably invoke in this editor (unlike
	// OnValidate, whose editor-side firing for user components proved unreliable to verify).
	// Swap parts, press this - sliders snap to the new tiers' defaults and the car re-applies.
	[Button( "Apply Parts && Tune Defaults", "build" )]
	public void ApplyParts()
	{
		var tuning = Components.Get<CarTuning>();
		Log.Info( $"[Parts] Manual apply - CarTuning: {( tuning is null ? "NOT FOUND" : "ok" )}" );
		tuning?.Apply();
	}

	public EnginePartData AirIntakeData => CarPartsCatalog.AirIntake[AirIntake];
	public EnginePartData ExhaustData => CarPartsCatalog.Exhaust[Exhaust];
	public EnginePartData CamshaftData => CarPartsCatalog.Camshaft[Camshaft];
	public EcuPartData EcuData => CarPartsCatalog.Ecu[Ecu];
	public TurboPartData TurboData => CarPartsCatalog.Turbo[Turbo];

	public BrakePartData BrakePadData => CarPartsCatalog.BrakePads[BrakePads];
	public BrakePartData BrakeRotorData => CarPartsCatalog.BrakeRotors[BrakeRotors];
	public BrakeBiasPartData BrakeBiasData => CarPartsCatalog.BrakeBiasController[BrakeBiasController];

	public ClutchPartData ClutchData => CarPartsCatalog.Clutch[Clutch];
	public GearboxPartData GearboxData => CarPartsCatalog.Gearbox[Gearbox];
	public FlywheelPartData FlywheelData => CarPartsCatalog.Flywheel[Flywheel];
	public DifferentialPartData DifferentialData => CarPartsCatalog.Differential[Differential];

	public SpringsPartData SpringsData => CarPartsCatalog.Springs[Springs];
	public DampersPartData DampersData => CarPartsCatalog.Dampers[Dampers];
	public SwayBarPartData SwayBarData => CarPartsCatalog.SwayBars[SwayBars];
	public WeightPartData WeightData => CarPartsCatalog.WeightReduction[WeightReduction];

	public TirePartData TireData => CarPartsCatalog.Tires[Tires];
	public TireWidthPartData TireWidthData => CarPartsCatalog.TireWidth[TireWidth];
	public AeroPartData FrontAeroData => CarPartsCatalog.FrontAero[FrontAero];
	public AeroPartData RearAeroData => CarPartsCatalog.RearAero[RearAero];
}
