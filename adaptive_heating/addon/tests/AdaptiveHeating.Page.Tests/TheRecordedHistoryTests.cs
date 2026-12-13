using System.Text.Json;

using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.Page.Presentation;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

public sealed class TheRecordedHistoryTests
{
	private const string Thermostat = "climate.stue";

	private static readonly DateTimeOffset Noon = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

	[Fact]
	public void A_failed_read_is_not_asked_again_within_five_minutes()
	{
		ClockUnderTest clock = new(Noon);
		int asked = 0;

		RecordedTemperatures history = new(
			(_, _, _) =>
			{
				asked++;
				return Task.FromResult(new ReplyFromTheCore(false, ReplyFromTheCore.NoAnswer, null));
			},
			() => true,
			clock,
			NullLogger<RecordedTemperatures>.Instance);

		history.Since(Thermostat, Noon.AddHours(-24));
		clock.MoveTo(Noon.AddMinutes(1));
		history.Since(Thermostat, Noon.AddHours(-24));
		clock.MoveTo(Noon.AddMinutes(4));
		history.Since(Thermostat, Noon.AddHours(-24));

		Assert.Equal(1, asked);

		clock.MoveTo(Noon.AddMinutes(5));
		history.Since(Thermostat, Noon.AddHours(-24));

		Assert.Equal(2, asked);
	}

	[Fact]
	public void A_short_caller_first_still_leaves_three_days_for_a_long_caller()
	{
		ClockUnderTest clock = new(Noon);
		List<DateTimeOffset> askedFrom = [];

		RecordedTemperatures history = new(
			(_, from, to) =>
			{
				askedFrom.Add(from);
				return Task.FromResult(new ReplyFromTheCore(true, null, null) { Result = Rows(from, to) });
			},
			() => true,
			clock,
			NullLogger<RecordedTemperatures>.Instance);

		history.Since(Thermostat, Noon.AddHours(-24));

		IReadOnlyList<TemperatureSample> shortCaller = history.Since(Thermostat, Noon.AddHours(-24));
		IReadOnlyList<TemperatureSample> longCaller = history.Since(Thermostat, Noon.AddHours(-GraphSpan.MostBack));

		Assert.Equal([Noon.AddHours(-GraphSpan.MostBack)], askedFrom);
		Assert.Equal(Noon.AddHours(-GraphSpan.MostBack), shortCaller[0].At);
		Assert.Equal(Noon.AddHours(-GraphSpan.MostBack), longCaller[0].At);
	}

	// One row at each end of the window asked for.
	private static JsonElement Rows(DateTimeOffset from, DateTimeOffset to) =>
		JsonSerializer.Deserialize<JsonElement>(
			$$"""
			{ "{{Thermostat}}": [
				{ "s": "heat", "lu": {{from.ToUnixTimeSeconds()}}, "a": { "current_temperature": 20.5 } },
				{ "s": "heat", "lu": {{to.ToUnixTimeSeconds()}}, "a": { "current_temperature": 21.0 } }
			] }
			""");
}
