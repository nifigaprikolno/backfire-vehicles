using Sandbox;

/// <summary>
/// Caps how many cars may run a procedural engine at once.
///
/// A synthesized voice costs real CPU per sample, so a street full of traffic cannot each have one -
/// and unlike a sampled loop it cannot simply be mixed down to nothing, because the cost is in
/// generating it, not in hearing it. The distance gate in <see cref="CarSound"/> already stops
/// distant cars, but a queue at a junction can put twenty cars inside earshot at once, and that is
/// the case this exists for.
///
/// Deliberately NOT a registry of every car. Holding one would mean static state that a hotload
/// wipes and that has to be kept in step with spawning and despawning - a whole class of bug for a
/// budget counter. Instead each car asks per frame, holders keep what they have, and the counter
/// rebuilds itself every frame from nothing. Worst case after a hotload is one frame of the wrong
/// answer.
///
/// The known limitation of doing it this way: claims are served in whatever order the scene walks
/// its components, so when the budget is full it is not necessarily the NEAREST car that got in -
/// it is whoever asked first and has not left earshot since. Cars leaving range free their slot,
/// so it self-corrects as the scene moves rather than staying wrong.
/// </summary>
public static class EngineVoiceBudget
{
	/// <summary>How many cars may synthesize at once. The player's car is not counted against this - it always plays.</summary>
	public static int MaxVoices { get; set; } = 6;

	static float frameStamp = -1f;
	static int claimed;

	/// <summary>Voices in use as of this frame - surfaced in the debug menu.</summary>
	public static int InUse => claimed;

	/// <summary>
	/// Asks for a synthesis slot. <paramref name="alreadyHolding"/> cars are always granted: taking
	/// a voice away from a car you can currently hear is far more noticeable than never giving one
	/// to a car further off.
	/// </summary>
	public static bool Claim( bool alreadyHolding )
	{
		// New frame - start counting again. RealTime rather than Time.Now so a paused or
		// time-scaled scene does not freeze the budget at whatever it happened to hold.
		if ( frameStamp != RealTime.Now )
		{
			frameStamp = RealTime.Now;
			claimed = 0;
		}

		if ( alreadyHolding )
		{
			claimed++;
			return true;
		}

		if ( claimed >= MaxVoices )
			return false;

		claimed++;
		return true;
	}
}
