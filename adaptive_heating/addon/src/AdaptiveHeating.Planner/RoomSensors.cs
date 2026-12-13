namespace AdaptiveHeating.Planner;

public enum SensorExclusion
{
	None,
	Quiet,
	Stuck,
	FarFromTheOthers,
}

public sealed record SensorReading(string SensorId, double Temperature, DateTimeOffset ReportedAt, DateTimeOffset LastMovedAt);

public sealed record SensorVerdict(string SensorId, double Temperature, SensorExclusion Excluded);

/// <summary>What a room's sensors add up to, and which of them were left out and why.</summary>
public sealed record RoomReading(double? Temperature, int RestingOn, int SensorsInTheRoom, IReadOnlyList<SensorVerdict> Verdicts)
{
	public bool HasATemperature => Temperature.HasValue;

	public IEnumerable<SensorVerdict> LeftOut => Verdicts.Where(verdict => verdict.Excluded != SensorExclusion.None);
}

public static class RoomSensors
{
	// The same bounds as the integration's core/sensors.py.
	public const double LowestCredible = -40.0;
	public const double HighestCredible = 50.0;

	/// <summary>Whether a temperature is one a sensor can credibly read; anything else counts as no reading.</summary>
	public static bool Credible(double celsius) => celsius is >= LowestCredible and <= HighestCredible;

	/// <summary>The room's temperature from the sensors that have reported recently, with a verdict on every sensor.</summary>
	public static RoomReading Read(IReadOnlyList<SensorReading> sensors, DateTimeOffset asAt, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(sensors);
		ArgumentNullException.ThrowIfNull(defaults);

		Dictionary<string, SensorExclusion> excluded = new(StringComparer.Ordinal);
		List<SensorReading> live = [];

		foreach (SensorReading sensor in sensors)
		{
			if (asAt - sensor.ReportedAt > defaults.SensorFreshness)
			{
				excluded[sensor.SensorId] = SensorExclusion.Quiet;
			}
			else if (asAt - sensor.LastMovedAt >= defaults.StuckReading)
			{
				// A live sensor in a real room always wanders a little. A flat reading is a dying battery.
				excluded[sensor.SensorId] = SensorExclusion.Stuck;
			}
			else
			{
				live.Add(sensor);
			}
		}

		// Two live sensors stay in the average however far apart: one wrong sensor beats no reading at all.
		if (live.Count >= 3)
		{
			double middle = Median(live.Select(sensor => sensor.Temperature));
			foreach (SensorReading sensor in live.ToList())
			{
				if (Math.Abs(sensor.Temperature - middle) > defaults.SensorSpread)
				{
					excluded[sensor.SensorId] = SensorExclusion.FarFromTheOthers;
					live.Remove(sensor);
				}
			}
		}

		List<SensorVerdict> verdicts = [.. sensors.Select(sensor =>
			new SensorVerdict(sensor.SensorId, sensor.Temperature, excluded.GetValueOrDefault(sensor.SensorId, SensorExclusion.None)))];

		double? temperature = live.Count == 0 ? null : live.Average(sensor => sensor.Temperature);
		return new RoomReading(temperature, live.Count, sensors.Count, verdicts);
	}

	private static double Median(IEnumerable<double> values)
	{
		double[] sorted = [.. values.Order()];
		int middle = sorted.Length / 2;
		return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2.0;
	}
}
