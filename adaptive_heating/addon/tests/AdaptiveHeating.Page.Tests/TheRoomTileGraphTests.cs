using Adaptive.Settings;

using AdaptiveHeating.Page.Presentation;
using AdaptiveHeating.Page.Settings;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>What a room tile draws from its record and its plan, and when it says how fast the room warms.</summary>
public sealed class TheRoomTileGraphTests
{
	private static readonly DateTimeOffset Now = new(2026, 11, 23, 10, 0, 0, TimeSpan.Zero);

	[Fact]
	public void A_gap_in_the_record_breaks_the_line()
	{
		RoomGraph graph = Build(
			new TemperatureSample(Now.AddHours(-6), 19, 20),
			new TemperatureSample(Now.AddHours(-5), null, null),
			new TemperatureSample(Now.AddHours(-2), 20, 20));

		Assert.Equal(2, graph.Measured.Count);
		Assert.Equal(2, graph.PlannedBehind.Count);
	}

	[Fact]
	public void A_flat_day_and_a_single_reading_still_draw()
	{
		RoomGraph flat = Build(new TemperatureSample(Now.AddHours(-20), 20, 20), new TemperatureSample(Now.AddHours(-1), 20, 20));
		RoomGraph single = Build(new TemperatureSample(Now.AddHours(-1), 20, null));

		Assert.Equal((19, 21), (flat.Lowest, flat.Highest));
		Assert.All(flat.Measured[0], point => Assert.Equal(50, point.Y));
		Assert.Single(Assert.Single(single.Measured));
	}

	[Fact]
	public void A_target_change_inside_the_window_is_a_step_that_reaches_now()
	{
		RoomGraph graph = Build(new TemperatureSample(Now.AddHours(-6), 18, 16), new TemperatureSample(Now.AddHours(-3), 18, 21));

		IReadOnlyList<GraphPoint> plan = Assert.Single(graph.PlannedBehind);

		// 16 until the change, straight up at the same moment, then 21 to the present.
		Assert.Equal(4, plan.Count);
		Assert.Equal(plan[1].X, plan[2].X);
		Assert.NotEqual(plan[1].Y, plan[2].Y);
		Assert.Equal(graph.NowX, plan[^1].X);
	}

	[Fact]
	public void The_hours_ahead_follow_the_mode_a_period_sets()
	{
		HeatingConfig document = ARecordedHouse.Document();
		document.Periods =
		[
			new TimePeriodConfig { Id = "day", Name = "Day", Start = "00:00", Temperature = 20 },
			new TimePeriodConfig { Id = "out", Name = "Out", Start = "12:00", Temperature = 20, SetsModeId = "away" }
		];
		document.Areas = [new AreaConfig { AreaId = ACabin.RoomId, AwayTemperature = 12 }];
		document.Global.HouseMode = new HouseModeConfig
		{
			Entity = "input_select.house_mode",
			Options =
			[
				new HouseModeOptionConfig { Id = "home", Value = "Home", Kind = ModeKind.Normal },
				new HouseModeOptionConfig { Id = "away", Value = "Away", Kind = ModeKind.Away }
			]
		};

		IReadOnlyList<(DateTimeOffset At, double? Temperature)> steps = PlannedAhead.Steps(
			ACabin.WithOneRoom(), document, ACabin.RoomId, new SunTimes(null, null), "Home", Now, RoomGraph.Ahead, TimeZoneInfo.Utc);

		// The period's own 20 would be the answer under Home; the period puts the house in Away.
		Assert.Equal(new[] { (Now.AddHours(2), (double?)12) }, steps);
	}

	[Theory]
	[InlineData(19.0, 21.0, true, 1.2, 1.2)]
	[InlineData(19.0, 21.0, false, 1.2, null)]
	[InlineData(20.7, 21.0, true, 1.2, null)]
	[InlineData(19.0, 21.0, true, null, null)]
	public void The_rate_shows_only_while_heating_up(double measured, double target, bool heating, double? rate, double? shown) =>
		Assert.Equal(shown, HeatingUpLine.RateShown(measured, target, heating, rate));

	private static RoomGraph Build(params TemperatureSample[] history) =>
		RoomGraph.Build(history, Now, live: null, ahead: [], rate: null, TimeZoneInfo.Utc);
}
