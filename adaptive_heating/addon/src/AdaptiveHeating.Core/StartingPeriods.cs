namespace AdaptiveHeating.Core;

/// <summary>The periods a new setup starts with.</summary>
public static class StartingPeriods
{
	private static readonly (string Name, string Start, double Temperature)[] Day =
	[
		("Morning", "06:00", 21),
		("Day", "09:00", 19),
		("Evening", "17:00", 21),
		("Night", "23:00", 16),
	];

	/// <summary>Adds the starting periods to a document that holds none, and answers whether it did.</summary>
	// Any period at all, a lone "new period" included, is a schedule somebody has, and is never replaced.
	public static bool SeedInto(HeatingConfig config)
	{
		ArgumentNullException.ThrowIfNull(config);

		if (config.Periods.Count > 0)
			return false;

		HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase);

		foreach ((string name, string start, double temperature) in Day)
			config.Periods.Add(new TimePeriodConfig
			{
				Id = StableId.Create(name, taken),
				Name = name,
				Start = start,
				Temperature = temperature
			});

		return true;
	}
}
