namespace AdaptiveHeating.Planner;

public enum LearningTestPhase
{
	None,
	Off,
	Full
}

/// <summary>A learning test someone started by hand: heater off, then full output, each half a timed hold.</summary>
public sealed record LearningTestRecord(DateTimeOffset StartedAt)
{
	/// <summary>The half whose hold the room has been asked for.</summary>
	public LearningTestPhase Asked { get; init; }

	public bool StopAsked { get; init; }

	public DateTimeOffset OffEndsAt(PlannerDefaults defaults) => StartedAt + defaults.LearningTestOff;

	public DateTimeOffset EndsAt(PlannerDefaults defaults) => OffEndsAt(defaults) + defaults.LearningTestFull;

	public LearningTestPhase PhaseAt(DateTimeOffset now, PlannerDefaults defaults) =>
		now >= EndsAt(defaults) ? LearningTestPhase.None
		: now >= OffEndsAt(defaults) ? LearningTestPhase.Full
		: LearningTestPhase.Off;
}

public enum LearningTestStep
{
	Nothing,

	/// <summary>Ask the room for this half's hold, for what is left of the half.</summary>
	AskHold,

	/// <summary>Both halves have run; the integration's own hold has already ended.</summary>
	Finished,

	/// <summary>A person stopped it: the hold is ended now.</summary>
	Stop,

	/// <summary>The hold went before its half ended, cancelled at the card or lost. The test ends there.</summary>
	HoldLost
}

public sealed record LearningTestDecision(LearningTestStep Step, LearningTestPhase Phase, TimeSpan For);

/// <summary>
/// Each half is a hold the integration ends by itself, so a room whose add-on stops mid-test is never left off.
/// </summary>
public static class LearningTest
{
	// A hold may end a moment before its half does; the gap is not a lost hold.
	private static readonly TimeSpan EndsTogetherWithin = TimeSpan.FromMinutes(2);

	public static LearningTestDecision Decide(LearningTestRecord test, DateTimeOffset now, DateTimeOffset? holdEndsAt, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(test);
		ArgumentNullException.ThrowIfNull(defaults);

		if (test.StopAsked)
			return new LearningTestDecision(LearningTestStep.Stop, LearningTestPhase.None, TimeSpan.Zero);

		LearningTestPhase phase = test.PhaseAt(now, defaults);

		if (phase is LearningTestPhase.None)
			return new LearningTestDecision(LearningTestStep.Finished, phase, TimeSpan.Zero);

		DateTimeOffset phaseEnds = phase is LearningTestPhase.Off ? test.OffEndsAt(defaults) : test.EndsAt(defaults);

		if (test.Asked != phase)
			return new LearningTestDecision(LearningTestStep.AskHold, phase, phaseEnds - now);

		bool holding = holdEndsAt is { } ends && ends > now;

		return holding || now >= phaseEnds - EndsTogetherWithin
			? new LearningTestDecision(LearningTestStep.Nothing, phase, TimeSpan.Zero)
			: new LearningTestDecision(LearningTestStep.HoldLost, phase, TimeSpan.Zero);
	}

	/// <summary>The off half's temperature: the frost temperature, never below what the room or the hold action accepts.</summary>
	public static double OffTemperature(double frostTemperature, double? thermostatMinimum, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);

		double lowest = Math.Max(defaults.LowestHoldTemperature, thermostatMinimum ?? defaults.LowestHoldTemperature);

		return Math.Clamp(Math.Max(frostTemperature, lowest), defaults.LowestHoldTemperature, defaults.LearningTestFullTemperature);
	}
}
