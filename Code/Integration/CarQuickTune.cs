using System;
using Sandbox;

/// <summary>
/// SIMPLIFIED tuning: two independent axes - POWER (мощность и скорость) and HANDLING
/// (управляемость) - each upgraded in whole stages that install a curated package of the
/// library's own preset parts. For games that don't want to surface 18 individual slots:
/// two buttons, three stages each, done. The full per-part system underneath stays untouched
/// and remains editable - a quick-tuned car can still be detailed by hand afterwards.
///
/// Economy integration mirrors the per-part path, but a stage is ONE purchase: a single
/// <see cref="Backfire.PartInstallApproval"/> ask and a single
/// <see cref="Backfire.PartInstalled"/> event with the pseudo-slot ("QuickTune.Power",
/// "Stage2") - so the game charges per stage, not per bolt.
/// </summary>
public static class CarQuickTune
{
	public const int MaxStage = 3;

	public const string PowerSlot = "QuickTune.Power";
	public const string HandlingSlot = "QuickTune.Handling";

	/// <summary>Install the POWER package for a stage (0 = back to stock). False if vetoed or invalid.</summary>
	public static bool UpgradePower( Car car, int stage ) => Upgrade( car, stage, PowerSlot, ApplyPower );

	/// <summary>Install the HANDLING package for a stage (0 = back to stock). False if vetoed or invalid.</summary>
	public static bool UpgradeHandling( Car car, int stage ) => Upgrade( car, stage, HandlingSlot, ApplyHandling );

	/// <summary>Highest power stage whose package is FULLY installed (hand-edits can drop it to a lower match).</summary>
	public static int PowerStage( Car car ) => DetectStage( car, MatchesPower );

	/// <summary>Highest handling stage whose package is fully installed.</summary>
	public static int HandlingStage( Car car ) => DetectStage( car, MatchesHandling );

	// ------------------------------------------------------------------ machinery ---------------

	static bool Upgrade( Car car, int stage, string slot, Action<CarParts, int> apply )
	{
		if ( !car.IsValid() || stage < 0 || stage > MaxStage )
			return false;

		var parts = car.GetComponent<CarParts>();
		if ( parts is null )
			return false;

		if ( Backfire.PartInstallApproval is { } approve && !approve( car, slot, $"Stage{stage}" ) )
			return false;

		apply( parts, stage );
		car.GetComponent<CarTuning>()?.Apply();
		Backfire.RaisePartInstalled( car, slot, $"Stage{stage}" );
		return true;
	}

	static int DetectStage( Car car, Func<CarParts, int, bool> matches )
	{
		var parts = car.IsValid() ? car.GetComponent<CarParts>() : null;
		if ( parts is null )
			return 0;

		for ( var s = MaxStage; s >= 1; s-- )
		{
			if ( matches( parts, s ) )
				return s;
		}

		return 0;
	}

	// ------------------------------------------------------------------ POWER packages ----------
	// Stage 1: full Sport street build. Stage 2: full Race build, first turbo. Stage 3: max turbo.

	static readonly AirIntakeTier[] PowerIntake = { AirIntakeTier.Stock, AirIntakeTier.Sport, AirIntakeTier.Race, AirIntakeTier.Race };
	static readonly ExhaustTier[] PowerExhaust = { ExhaustTier.Stock, ExhaustTier.Sport, ExhaustTier.Race, ExhaustTier.Race };
	static readonly CamshaftTier[] PowerCam = { CamshaftTier.Stock, CamshaftTier.Sport, CamshaftTier.Race, CamshaftTier.Race };
	static readonly EcuTier[] PowerEcu = { EcuTier.Stock, EcuTier.Sport, EcuTier.Race, EcuTier.Race };
	static readonly TurboTier[] PowerTurbo = { TurboTier.NaturallyAspirated, TurboTier.NaturallyAspirated, TurboTier.Stage1, TurboTier.Stage3 };
	static readonly ClutchTier[] PowerClutch = { ClutchTier.Stock, ClutchTier.Sport, ClutchTier.Race, ClutchTier.Race };
	static readonly GearboxTier[] PowerGearbox = { GearboxTier.Stock, GearboxTier.StreetFiveSpeed, GearboxTier.RaceSixSpeed, GearboxTier.RaceSixSpeed };
	static readonly FlywheelTier[] PowerFlywheel = { FlywheelTier.Stock, FlywheelTier.Lightweight, FlywheelTier.RaceLightweight, FlywheelTier.RaceLightweight };
	static readonly DifferentialTier[] PowerDiff = { DifferentialTier.Open, DifferentialTier.Sport, DifferentialTier.Race, DifferentialTier.Race };

	static void ApplyPower( CarParts p, int s )
	{
		p.AirIntake = PowerIntake[s];
		p.Exhaust = PowerExhaust[s];
		p.Camshaft = PowerCam[s];
		p.Ecu = PowerEcu[s];
		p.Turbo = PowerTurbo[s];
		p.Clutch = PowerClutch[s];
		p.Gearbox = PowerGearbox[s];
		p.Flywheel = PowerFlywheel[s];
		p.Differential = PowerDiff[s];
	}

	static bool MatchesPower( CarParts p, int s )
		=> p.AirIntake == PowerIntake[s] && p.Exhaust == PowerExhaust[s] && p.Camshaft == PowerCam[s]
		&& p.Ecu == PowerEcu[s] && p.Turbo == PowerTurbo[s] && p.Clutch == PowerClutch[s]
		&& p.Gearbox == PowerGearbox[s] && p.Flywheel == PowerFlywheel[s] && p.Differential == PowerDiff[s];

	// ------------------------------------------------------------------ HANDLING packages -------
	// Stage 1: Sport suspension/brakes/tires, first aero. Stage 2: Race hardware, semi-slicks.
	// Stage 3: full race aero on top.

	static readonly SpringsTier[] HandSprings = { SpringsTier.Stock, SpringsTier.Sport, SpringsTier.Race, SpringsTier.Race };
	static readonly DampersTier[] HandDampers = { DampersTier.Stock, DampersTier.Sport, DampersTier.Race, DampersTier.Race };
	static readonly SwayBarTier[] HandSway = { SwayBarTier.Stock, SwayBarTier.Sport, SwayBarTier.Race, SwayBarTier.Race };
	static readonly BrakePadTier[] HandPads = { BrakePadTier.Stock, BrakePadTier.Sport, BrakePadTier.Race, BrakePadTier.Race };
	static readonly BrakeRotorTier[] HandRotors = { BrakeRotorTier.Stock, BrakeRotorTier.Sport, BrakeRotorTier.Race, BrakeRotorTier.Race };
	static readonly BrakeBiasTier[] HandBias = { BrakeBiasTier.Fixed, BrakeBiasTier.Adjustable, BrakeBiasTier.RaceAdjustable, BrakeBiasTier.RaceAdjustable };
	static readonly TireCompound[] HandTires = { TireCompound.Street, TireCompound.Sport, TireCompound.SemiSlick, TireCompound.SemiSlick };
	static readonly FrontAeroTier[] HandFront = { FrontAeroTier.None, FrontAeroTier.Lip, FrontAeroTier.Splitter, FrontAeroTier.RaceSplitter };
	static readonly RearAeroTier[] HandRear = { RearAeroTier.None, RearAeroTier.DeckLid, RearAeroTier.Wing, RearAeroTier.GTWing };

	// Weight comes out with the handling package rather than the power one: it is a chassis
	// decision, and stripping a car you have not yet given springs to is the wrong order to build
	// in. Stage 1 leaves the interior alone - the first upgrade should not gut the car.
	static readonly WeightReductionTier[] HandWeight =
	{
		WeightReductionTier.Stock, WeightReductionTier.Stock,
		WeightReductionTier.Interior, WeightReductionTier.Glass,
	};

	static void ApplyHandling( CarParts p, int s )
	{
		p.Springs = HandSprings[s];
		p.Dampers = HandDampers[s];
		p.SwayBars = HandSway[s];
		p.BrakePads = HandPads[s];
		p.BrakeRotors = HandRotors[s];
		p.BrakeBiasController = HandBias[s];
		p.Tires = HandTires[s];
		p.FrontAero = HandFront[s];
		p.RearAero = HandRear[s];
		p.WeightReduction = HandWeight[s];
	}

	static bool MatchesHandling( CarParts p, int s )
		=> p.Springs == HandSprings[s] && p.Dampers == HandDampers[s] && p.SwayBars == HandSway[s]
		&& p.BrakePads == HandPads[s] && p.BrakeRotors == HandRotors[s] && p.BrakeBiasController == HandBias[s]
		&& p.Tires == HandTires[s] && p.FrontAero == HandFront[s] && p.RearAero == HandRear[s]
		&& p.WeightReduction == HandWeight[s];
}
