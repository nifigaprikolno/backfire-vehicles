using Sandbox;

/// <summary>
/// A game-authored car part: create these as assets in the CONSUMING project (right-click →
/// New Custom Car Part) - no library changes needed to add content. A part can be purely visual
/// (a body kit model on an attach point), purely mechanical (stat modifiers), or both.
///
/// Slots are freeform strings: every installed part occupies its <see cref="Slot"/>, and
/// installing another part into the same slot replaces it - so "BodyKit", "Hood", "NitroBottle",
/// "Underglow" are all valid slots the moment a game invents them.
///
/// Stat modifiers ride ON TOP of the built-in parts + tuning: <see cref="CarTuning.Apply"/>
/// finishes deriving the car, then <see cref="CarCustomParts.ApplyModifiers"/> multiplies/adds
/// these. Neutral defaults (1 / 0) make a part visual-only.
/// </summary>
[AssetType( Name = "Custom Car Part", Extension = "cpart", Category = "Backfire" )]
public class CustomCarPart : GameResource
{
	[Category( "Identity" )] public string Slot { get; set; } = "Custom";
	/// <summary>Display name; also the tier name reported to the economy hooks.</summary>
	[Category( "Identity" )] public string Title { get; set; } = "Part";

	// ------------------------------------------------------------------ visual ------------------

	/// <summary>Optional model spawned on the car while installed.</summary>
	[Category( "Visual" )] public Model Model { get; set; }

	/// <summary>Child GameObject name to attach the model under (empty = the car's root).</summary>
	[Category( "Visual" )] public string AttachPoint { get; set; } = "";

	[Category( "Visual" )] public Vector3 LocalOffset { get; set; }
	[Category( "Visual" )] public Angles LocalAngles { get; set; }
	/// <summary>Tint the part with the car's paint (renderer Tint), e.g. painted body kits.</summary>
	[Category( "Visual" )] public bool UseCarPaint { get; set; }

	// ------------------------------------------------------------------ stats -------------------

	[Category( "Stats" )] public float TorqueMultiplier { get; set; } = 1f;
	[Category( "Stats" )] public float TireFrictionMultiplier { get; set; } = 1f;
	[Category( "Stats" )] public float BrakeForceMultiplier { get; set; } = 1f;
	[Category( "Stats" )] public float NitroForceMultiplier { get; set; } = 1f;
	[Category( "Stats" )] public float DragMultiplier { get; set; } = 1f;
	[Category( "Stats" )] public float FrontDownforceDelta { get; set; }
	[Category( "Stats" )] public float RearDownforceDelta { get; set; }
	/// <summary>Added to the chassis mass (kg). Heavier audio build vs carbon hood - both honest through MassRatio.</summary>
	[Category( "Stats" )] public float MassDelta { get; set; }
}
