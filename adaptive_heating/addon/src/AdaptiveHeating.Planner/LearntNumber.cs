namespace AdaptiveHeating.Planner;

/// <summary>Which way a learnt number errs. The safe end is the one that costs electricity rather than a cold room.</summary>
public enum SafeDirection
{
	Lower,
	Higher,
}

/// <summary>A number the system works out for a room, with the rules that keep it from starving the room of heat.</summary>
public sealed record LearntNumber
{
	public required double StartingValue { get; init; }

	public required SafeDirection Safe { get; init; }

	public double? Ceiling { get; init; }

	public double? Floor { get; init; }

	public double SystemValue { get; init; }

	public double? ValueSetByAPerson { get; init; }

	public int MeasurementCount { get; init; }

	public int AgreementsSoFar { get; init; }

	public DateTimeOffset? LastChangedAt { get; init; }

	/// <summary>Whether <see cref="LastChangedAt"/> was read off a clock not yet set from the network.</summary>
	public bool ChangedBeforeTheClockWasSet { get; init; }

	public double Value => ValueSetByAPerson ?? SystemValue;

	public bool Measured => MeasurementCount > 0;

	public bool LockedByAPerson => ValueSetByAPerson.HasValue;

	public static LearntNumber Starting(double startingValue, SafeDirection safe, double? ceiling = null, double? floor = null) =>
		new()
		{
			StartingValue = startingValue,
			Safe = safe,
			Ceiling = ceiling,
			Floor = floor,
			SystemValue = startingValue,
		};

	/// <summary>Moves quickly towards the safe end and slowly away from it.</summary>
	public LearntNumber Observe(double fitted, DateTimeOffset at, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);

		double wanted = WithinBounds(fitted);
		LearntNumber counted = this with { MeasurementCount = MeasurementCount + 1 };

		if (wanted == SystemValue)
		{
			return counted with { AgreementsSoFar = 0 };
		}

		bool towardsSafe = Safe == SafeDirection.Lower ? wanted < SystemValue : wanted > SystemValue;
		if (towardsSafe)
		{
			return counted with { SystemValue = wanted, AgreementsSoFar = 0, LastChangedAt = at, ChangedBeforeTheClockWasSet = false };
		}

		int agreements = AgreementsSoFar + 1;
		return agreements < defaults.AgreementsBeforeRelaxing
			? counted with { AgreementsSoFar = agreements }
			: counted with { SystemValue = wanted, AgreementsSoFar = 0, LastChangedAt = at, ChangedBeforeTheClockWasSet = false };
	}

	/// <summary>A value a person sets locks the number. The system stops adjusting it and leaves the set value alone.</summary>
	public LearntNumber SetByHand(double value, DateTimeOffset at) =>
		this with { ValueSetByAPerson = WithinBounds(value), LastChangedAt = at, ChangedBeforeTheClockWasSet = false };

	/// <summary>Releases the lock, carrying on from the measurements already taken rather than from the starting value.</summary>
	public LearntNumber ClearTheSetValue() => this with { ValueSetByAPerson = null };

	/// <summary>Back to the safe starting value, with the measurements behind it dropped.</summary>
	public LearntNumber Reset(DateTimeOffset at) =>
		this with
		{
			SystemValue = StartingValue,
			MeasurementCount = 0,
			AgreementsSoFar = 0,
			LastChangedAt = at,
			ChangedBeforeTheClockWasSet = false,
		};

	/// <summary>A change stamped against an unset clock takes the moment the clock was set.</summary>
	public LearntNumber WhenTheClockIsSet(DateTimeOffset networkTime) =>
		ChangedBeforeTheClockWasSet ? this with { LastChangedAt = networkTime, ChangedBeforeTheClockWasSet = false } : this;

	/// <summary>The same number held inside another's bounds. One read from the settings file carries the bounds it was saved with.</summary>
	public LearntNumber BoundedAs(LearntNumber bounds)
	{
		ArgumentNullException.ThrowIfNull(bounds);

		return this with
		{
			Ceiling = bounds.Ceiling,
			Floor = bounds.Floor,
			SystemValue = bounds.WithinBounds(SystemValue),
			ValueSetByAPerson = ValueSetByAPerson is { } set ? bounds.WithinBounds(set) : null,
		};
	}

	private double WithinBounds(double value)
	{
		double bounded = value;
		if (Ceiling.HasValue)
		{
			bounded = Math.Min(bounded, Ceiling.Value);
		}

		if (Floor.HasValue)
		{
			bounded = Math.Max(bounded, Floor.Value);
		}

		return bounded;
	}
}

/// <summary>The three numbers a room learns, each starting at its cautious value.</summary>
public static class LearntNumbers
{
	/// <summary>Errs slow, so a warm-up starts early. Starts at the hand-set figure and reads as not measured.</summary>
	public static LearntNumber WarmingRate(double handSetDegreesPerHour)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(handSetDegreesPerHour);
		return LearntNumber.Starting(handSetDegreesPerHour, SafeDirection.Lower, floor: 0.01);
	}

	/// <summary>Errs high, so a room fires harder than it strictly needs rather than settling below its target.</summary>
	public static LearntNumber OutdoorHoldingTerm(PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);
		return LearntNumber.Starting(defaults.HoldingTermStartingPerDegree, SafeDirection.Higher, ceiling: defaults.HoldingTermCeiling, floor: 0.0);
	}

	/// <summary>Errs narrow, so the heat returns sooner. Never widens past its ceiling.</summary>
	public static LearntNumber Band(PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);
		return LearntNumber.Starting(defaults.BandStartingValue, SafeDirection.Lower, ceiling: defaults.BandCeiling, floor: defaults.BandFloor);
	}

	/// <summary>What the outdoor holding term takes from a fit, which is a margin above it.</summary>
	public static double FromTheHoldingFit(double fitted, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);
		return fitted * defaults.HoldingTermMargin;
	}
}
