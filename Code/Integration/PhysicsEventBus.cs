using System;
using Sandbox;

/// <summary>
/// Центральный хаб событий физики. Делит ядро симуляции от слоя игры/экономии.
/// Все данные передаются по значению (struct), чтобы избежать аллокаций в OnFixedUpdate.
/// </summary>
public static class PhysicsEventBus
{
	// === COLLISIONS ===
	public static Action<ImpactData> OnHardCollision;
	public static Action<CarDamageReport> OnCarDamaged;

	// === TUNING & UPGRADS ===
	public static Func<GameObject, string, string, bool> PartInstallApproval;
	public static Action<TuningSnapshot> OnTuningChanged;
	public static Action<PartInstallation> OnUpgradeInstalled;

	// === ECONOMY / GAMEPLAY HOOKS ===
	public static Action<EconomyUpdate> OnEconomyUpdated;
	public static Action<GameObject, StyleEvent> StyleAwarded;

	// === MISC ===
	public static Func<Vector3, Vector3, (bool Success, Vector3 Position, Rotation Rotation)> FindRecoveryTransform;

	public struct ImpactData {
		public float ImpactSpeed;   // units/s
		public Vector3 Normal;      // contact normal
		public GameObject Other;    // null if wall/obstacle
	}

	public struct CarDamageReport {
		public float LossOfPoints;
		public int StreakBroken;
		public bool NearMiss;
		public float CollisionSeverity; // 0..1, вычисляется в Car.Collision
	}

	public struct TuningSnapshot {
		public float PeakTorque;
		public float RedlineRPM;
		public float BrakeForce;
		public float TopSpeedCap;
		public float HandlingRefSpeed;
		public float DriftMinSpeed;
		public float BurnoutMaxSpeed;
		// Добавьте остальные параметры, которые UI/Экономика будут читать для отображения
	}

	public struct PartInstallation {
		public GameObject Target;
		public string Slot;
		public string TierName;
		public float CostChange;     // delta к текущей стоимости апгрейда
		public bool RequiresReapply; // true если физика требует пересчета на лету
	}

	public struct EconomyUpdate {
		public enum EventType { PointsEarned, UpgradeAfforded, StatModified, CleanSectionBonus, NearMiss }
		public EventType Type;
		public int DeltaPoints;
		public string Reason;
	}
}
