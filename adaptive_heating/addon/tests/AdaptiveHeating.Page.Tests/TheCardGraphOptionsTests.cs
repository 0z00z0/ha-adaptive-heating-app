using AdaptiveHeating.Page.Presentation;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>What the dashboard card's address asks of a graph, and where the set-point marks land.</summary>
public sealed class TheCardGraphOptionsTests
{
	private static readonly DateTimeOffset Now = new(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);

	[Theory]
	[InlineData(null, null, null, 24, 6, false)]
	[InlineData("48", "12", "true", 48, 12, true)]
	[InlineData("500", "500", "TRUE", 72, 48, true)]
	[InlineData("0", "-5", "false", 1, 1, false)]
	[InlineData("abc", "", "yes", 24, 6, false)]
	[InlineData("NaN", "Infinity", "1", 24, 6, false)]
	[InlineData("6.5", "6,5", null, 6.5, 6, false)]
	public void The_address_is_read_with_invariant_digits_and_held_to_its_range(
		string? back, string? ahead, string? setpoints, double hoursBack, double hoursAhead, bool marked)
	{
		GraphSpan span = GraphSpan.From(back, ahead, setpoints);

		Assert.Equal((hoursBack, hoursAhead, marked), (span.Behind.TotalHours, span.Ahead.TotalHours, span.Setpoints));
	}

	[Theory]
	[InlineData(null, TileHeader.OneLine)]
	[InlineData("one_line", TileHeader.OneLine)]
	[InlineData("two_lines", TileHeader.TwoLines)]
	[InlineData("Two_Lines", TileHeader.OneLine)]
	[InlineData("three", TileHeader.OneLine)]
	public void The_header_is_two_lines_only_when_asked(string? layout, TileHeader expected) =>
		Assert.Equal(expected, GraphSpan.HeaderFrom(layout));

	[Fact]
	public void A_set_point_mark_stands_where_the_plan_changes()
	{
		TemperatureSample[] history = [new(Now.AddHours(-6), 18, 16), new(Now.AddHours(-3), 18, 21)];
		TemperatureSample live = new(Now, 19, 21);
		(DateTimeOffset At, double? Temperature)[] ahead = [(Now.AddHours(2), 12)];

		RoomGraph marked = RoomGraph.Build(history, Now, live, ahead, rate: null, TimeZoneInfo.Utc, new GraphSpan(TimeSpan.FromHours(24), TimeSpan.FromHours(6), true));
		RoomGraph plain = RoomGraph.Build(history, Now, live, ahead, rate: null, TimeZoneInfo.Utc);

		// A 30 hour window: the change 3 hours back is 21 hours in, the one 2 hours ahead is 26 hours in. The axis runs 11 to 22 degrees.
		Assert.Equal(2, marked.Setpoints!.Count);
		Assert.Equal(21.0 / 30 * 100, marked.Setpoints[0].X, 6);
		Assert.Equal(1.0 / 11 * 100, marked.Setpoints[0].Y, 6);
		Assert.Equal(21, marked.Setpoints[0].Celsius);
		Assert.Equal(26.0 / 30 * 100, marked.Setpoints[1].X, 6);
		Assert.Equal(10.0 / 11 * 100, marked.Setpoints[1].Y, 6);
		Assert.Equal(12, marked.Setpoints[1].Celsius);
		Assert.Empty(plain.Setpoints ?? []);
	}

	[Fact]
	public void A_shorter_window_moves_the_marks_with_it()
	{
		TemperatureSample[] history = [new(Now.AddHours(-6), 18, 16), new(Now.AddHours(-3), 18, 21)];

		RoomGraph graph = RoomGraph.Build(history, Now, live: null, ahead: [], rate: null, TimeZoneInfo.Utc, new GraphSpan(TimeSpan.FromHours(6), TimeSpan.FromHours(6), true));

		// 3 hours into a 12 hour window.
		Assert.Equal(25, Assert.Single(graph.Setpoints!).X, 6);
	}

	[Theory]
	[InlineData(24, 6)]
	[InlineData(6, 6)]
	[InlineData(24, 24)]
	[InlineData(72, 48)]
	[InlineData(12, 1)]
	public void The_axis_names_two_to_three_places_whatever_the_span(double back, double ahead)
	{
		RoomGraph graph = RoomGraph.Build(
			[new TemperatureSample(Now.AddHours(-1), 19, 20)], Now, live: null, ahead: [], rate: null, TimeZoneInfo.Utc,
			new GraphSpan(TimeSpan.FromHours(back), TimeSpan.FromHours(ahead), false));

		Assert.InRange(graph.Ticks.Count, 2, 3);
		Assert.Equal(graph.Ticks.Count, graph.Ticks.Select(tick => tick.X).Distinct().Count());
	}

	// 18:00 in Oslo on the day of each change; the 30 hour window steps every 12 hours, across midnight and noon.
	[Theory]
	[InlineData(2026, 10, 25, 13)]
	[InlineData(2026, 3, 29, 11)]
	public void A_daylight_saving_change_keeps_every_label_on_the_wall_clocks_hour(int year, int month, int day, double hoursMidnightToNoon)
	{
		TimeZoneInfo oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
		DateTime evening = new(year, month, day, 18, 0, 0, DateTimeKind.Unspecified);
		DateTimeOffset now = new(TimeZoneInfo.ConvertTimeToUtc(evening, oslo));

		RoomGraph graph = RoomGraph.Build([new TemperatureSample(now.AddHours(-1), 19, 20)], now, live: null, ahead: [], rate: null, oslo);

		Assert.Equal(2, graph.Ticks.Count);
		Assert.All(graph.Ticks, tick => Assert.Matches(@"^(00|12)\D00$", tick.Label));
		Assert.Equal(hoursMidnightToNoon / 30 * 100, graph.Ticks[1].X - graph.Ticks[0].X, 6);
	}
}
