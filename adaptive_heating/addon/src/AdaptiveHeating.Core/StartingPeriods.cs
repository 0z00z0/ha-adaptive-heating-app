namespace AdaptiveHeating.Core;

/// <summary>The periods a new setup starts with.</summary>
public static class StartingPeriods
{
	// Fixed keys, so every new setup holds the same ones; a renamed period keeps its key.
	private static readonly (string Id, string Name, string Start, double Temperature)[] Day =
	[
		("morning", "Morning", "06:00", 21),
		("day", "Day", "09:00", 19),
		("evening", "Evening", "17:00", 21),
		("night", "Night", "23:00", 16),
	];

	/// <summary>Adds the starting periods to a document that holds none, and answers whether it did.</summary>
	// Any period at all, a lone "new period" included, is a schedule somebody has, and is never replaced.
	public static bool SeedInto(HeatingConfig config)
	{
		ArgumentNullException.ThrowIfNull(config);

		if (config.Periods.Count > 0)
			return false;

		foreach ((string id, string name, string start, double temperature) in Day)
			config.Periods.Add(new TimePeriodConfig
			{
				Id = id,
				Name = name,
				Start = start,
				Temperature = temperature
			});

		return true;
	}
}
