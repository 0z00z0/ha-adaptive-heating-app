namespace AdaptiveHeating.Page.Presentation;

/// <summary>One recorded moment of a room's thermostat, where null is a gap while it was unavailable.</summary>
public sealed record TemperatureSample(DateTimeOffset At, double? Measured, double? Target);

/// <summary>What a room's thermostat recorded, oldest first, as far back as the source holds it.</summary>
public interface ITemperatureHistory
{
	IReadOnlyList<TemperatureSample> Since(string thermostat, DateTimeOffset from);
}

/// <summary>A host with no history to read: every graph draws only the present and what is planned.</summary>
public sealed class NoTemperatureHistory : ITemperatureHistory
{
	public IReadOnlyList<TemperatureSample> Since(string thermostat, DateTimeOffset from) => [];
}

/// <summary>A point on the graph, both axes in percent of the drawing; Y runs downwards.</summary>
public readonly record struct GraphPoint(double X, double Y);

public sealed record GraphTick(double X, string Label);

/// <summary>A point where the planned set-point changes, with the new set-point in degrees.</summary>
public sealed record GraphSetpoint(double X, double Y, double Celsius);

/// <summary>A room's recent and next hours ready to draw, each list in a list of runs one unbroken line.</summary>
public sealed record RoomGraph(
	IReadOnlyList<IReadOnlyList<GraphPoint>> Measured,
	IReadOnlyList<IReadOnlyList<GraphPoint>> PlannedBehind,
	IReadOnlyList<GraphPoint> PlannedAhead,
	IReadOnlyList<GraphPoint> Estimate,
	double NowX,
	double Lowest,
	double Highest,
	IReadOnlyList<GraphTick> Ticks,
	IReadOnlyList<GraphSetpoint>? Setpoints = null)
{
	public static readonly TimeSpan Behind = TimeSpan.FromHours(24);

	public static readonly TimeSpan Ahead = TimeSpan.FromHours(6);

	// Steps a label can be a multiple of, shortest first; the first that leaves at most MostLabels is used.
	private static readonly int[] TickStepsInHours = [1, 2, 3, 4, 6, 12, 24, 48];

	private const int MostLabels = 3;

	// Labels nearer an edge than this share of the width are left out; they would run into the axis text.
	private const double EdgeMargin = 6;

	public bool IsEmpty => Measured.Count == 0 && PlannedBehind.Count == 0 && PlannedAhead.Count == 0;

	/// <summary>The graph for one room; a null temperature in <paramref name="ahead"/> holds what came before it.</summary>
	// rate is null unless the room is heating up, and only then is the estimate drawn.
	public static RoomGraph Build(
		IReadOnlyList<TemperatureSample> history,
		DateTimeOffset now,
		TemperatureSample? live,
		IReadOnlyList<(DateTimeOffset At, double? Temperature)> ahead,
		double? rate,
		TimeZoneInfo zone,
		GraphSpan? span = null)
	{
		ArgumentNullException.ThrowIfNull(history);
		ArgumentNullException.ThrowIfNull(ahead);
		ArgumentNullException.ThrowIfNull(zone);

		GraphSpan window = span ?? GraphSpan.Default;
		DateTimeOffset start = now - window.Behind;
		DateTimeOffset end = now + window.Ahead;

		List<TemperatureSample> behind = [.. history.Where(sample => sample.At >= start && sample.At <= now).OrderBy(sample => sample.At)];

		// A recorded state holds until the next one, so the last before the window is the value at its left edge.
		if (history.Where(sample => sample.At < start).MaxBy(sample => sample.At) is { } before && (behind.Count == 0 || behind[0].At > start))
			behind.Insert(0, before with { At = start });

		if (live is { } read && read.At >= start && read.At <= now && (behind.Count == 0 || read.At >= behind[^1].At))
			behind.Add(read);

		List<List<(DateTimeOffset At, double Value)>> measured = Runs(behind, sample => sample.Measured, stepped: false, until: null);
		List<List<(DateTimeOffset At, double Value)>> planned = Runs(behind, sample => sample.Target, stepped: true, until: now);

		List<(DateTimeOffset At, double Value)> forward = [];
		double? holding = live?.Target ?? behind.LastOrDefault(sample => sample.Target is not null)?.Target;

		if (holding is { } first)
		{
			forward.Add((now, first));

			foreach ((DateTimeOffset at, double? temperature) in ahead.Where(step => step.At > now && step.At <= end).OrderBy(step => step.At))
			{
				double next = temperature ?? forward[^1].Value;
				forward.Add((at, forward[^1].Value));
				forward.Add((at, next));
			}

			forward.Add((end, forward[^1].Value));
		}

		List<(DateTimeOffset At, double Value)> estimate = [];

		if (rate is > 0 && live is { Measured: { } from, Target: { } goal } && goal > from)
		{
			DateTimeOffset reaches = now + TimeSpan.FromHours((goal - from) / rate.Value);
			DateTimeOffset stops = reaches < end ? reaches : end;

			estimate.Add((now, from));
			estimate.Add((stops, from + (rate.Value * (stops - now).TotalHours)));
		}

		IEnumerable<double> values = measured.SelectMany(run => run).Concat(planned.SelectMany(run => run)).Concat(forward).Concat(estimate)
			.Select(point => point.Value);

		if (!values.Any())
			return new RoomGraph([], [], [], [], Percent(now, start, end), 0, 0, []);

		// Half a degree of air above and below, so a flat day still draws a line between two labels.
		double lowest = Math.Floor(values.Min() - 0.5);
		double highest = Math.Ceiling(values.Max() + 0.5);

		GraphPoint At((DateTimeOffset At, double Value) point) =>
			new(Percent(point.At, start, end), (highest - point.Value) / (highest - lowest) * 100);

		return new RoomGraph(
			[.. measured.Select(run => (IReadOnlyList<GraphPoint>)[.. run.Select(At)])],
			[.. planned.Select(run => (IReadOnlyList<GraphPoint>)[.. run.Select(At)])],
			[.. forward.Select(At)],
			[.. estimate.Select(At)],
			Percent(now, start, end),
			lowest,
			highest,
			ClockTicks(start, end, zone),
			window.Setpoints ? [.. planned.SelectMany(Changes).Concat(Changes(forward)).Select(point => new GraphSetpoint(At(point).X, At(point).Y, point.Value))] : []);
	}

	// A step is two points at one moment with two values; the second is the new set-point.
	private static IEnumerable<(DateTimeOffset At, double Value)> Changes(IReadOnlyList<(DateTimeOffset At, double Value)> line)
	{
		for (int index = 1; index < line.Count; index++)
		{
			if (line[index].At == line[index - 1].At && line[index].Value != line[index - 1].Value)
				yield return line[index];
		}
	}

	// A gap ends a run and the next value starts a new one; nothing is drawn across it.
	private static List<List<(DateTimeOffset At, double Value)>> Runs(
		IReadOnlyList<TemperatureSample> samples,
		Func<TemperatureSample, double?> value,
		bool stepped,
		DateTimeOffset? until)
	{
		List<List<(DateTimeOffset At, double Value)>> runs = [];
		List<(DateTimeOffset At, double Value)>? run = null;

		foreach (TemperatureSample sample in samples)
		{
			if (value(sample) is not { } celsius)
			{
				run = null;
				continue;
			}

			if (run is null)
			{
				run = [];
				runs.Add(run);
			}
			else if (stepped)
			{
				run.Add((sample.At, run[^1].Value));
			}

			run.Add((sample.At, celsius));
		}

		// A target holds until it is replaced, so the last one reaches the present.
		if (stepped && until is { } present && run is { Count: > 0 } open && open[^1].At < present)
			open.Add((present, open[^1].Value));

		return runs;
	}

	private static double Percent(DateTimeOffset at, DateTimeOffset start, DateTimeOffset end) =>
		Math.Clamp((at - start) / (end - start) * 100, 0, 100);

	// On the household's own clock, so the labels read as the wall does; the step is the shortest that leaves few enough labels.
	private static List<GraphTick> ClockTicks(DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone)
	{
		List<GraphTick> ticks = [];

		foreach (int hours in TickStepsInHours)
		{
			ticks = ClockTicksEvery(TimeSpan.FromHours(hours), start, end, zone);

			if (ticks.Count <= MostLabels)
				break;
		}

		return ticks;
	}

	// Stepped on the wall clock and each step taken back through the zone, so a DST change moves no label off the hour.
	private static List<GraphTick> ClockTicksEvery(TimeSpan step, DateTimeOffset start, DateTimeOffset end, TimeZoneInfo zone)
	{
		DateTime local = TimeZoneInfo.ConvertTime(start, zone).DateTime;
		DateTime wall = local.Date + (step * Math.Floor((local - local.Date) / step));
		List<GraphTick> ticks = [];

		for (wall += step; ; wall += step)
		{
			// The hour the spring change skips is on no clock.
			if (zone.IsInvalidTime(wall))
				continue;

			DateTimeOffset tick = new(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(wall, DateTimeKind.Unspecified), zone));

			if (tick >= end)
				break;

			double x = Percent(tick, start, end);

			if (x < EdgeMargin || x > 100 - EdgeMargin)
				continue;

			// A whole-day step names the day; the clock would read 00:00 every time.
			ticks.Add(new GraphTick(x, wall.ToString(step >= TimeSpan.FromHours(24) ? "ddd" : "HH:mm", CultureInfo.CurrentCulture)));
		}

		return ticks;
	}
}

/// <summary>The one line a tile shows while its room is heating up to a new target.</summary>
public static class HeatingUpLine
{
	/// <summary>How far below its target a room has to be before it counts as heating up, past a thermostat's own cycling.</summary>
	public const double Gap = 0.5;

	/// <summary>The rate to show, or null: only a measured rate, only while the heater runs and the room is well short of its target.</summary>
	public static double? RateShown(double? measured, double? target, bool heatingNow, double? rate) =>
		rate is > 0 && heatingNow && measured is { } air && target is { } goal && goal - air >= Gap ? rate : null;

	public static string Words(double rate) =>
		$"+{rate.ToString("0.0", CultureInfo.CurrentCulture)} °C per hour";
}
