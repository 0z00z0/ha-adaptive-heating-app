using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.AddOn.Settings;
using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>A Fast room learns its warming rate and outdoor term from the passes over it; a Slow room learns neither.</summary>
public sealed class AFastRoomLearnsThroughAPassTests
{
	public static readonly DateTimeOffset Start = new(2026, 11, 17, 8, 0, 0, TimeSpan.Zero);

	[Theory]
	[InlineData(RoomTypes.Fast, 1)]
	[InlineData(RoomTypes.Slow, 0)]
	public async Task A_rise_to_the_target_is_learnt_as_a_warming_rate(string roomType, int learnt)
	{
		RoomSlice room = await LearntAfter(
			roomType,
			(Start, Thermostat(18.0, "heating")),
			(Start.AddHours(1), Thermostat(20.0, "heating")));

		Assert.Equal(learnt, room.Learnt.WarmingRate.MeasurementCount);
		Assert.Equal(learnt, room.RateMeasurements.Count);

		if (learnt > 0)
			Assert.Equal(2.0, room.RateMeasurements[0].DegreesPerHour, 3);
	}

	[Theory]
	[InlineData(RoomTypes.Fast, 1)]
	[InlineData(RoomTypes.Slow, 0)]
	public async Task A_room_settling_short_of_its_target_is_learnt_as_an_outdoor_term(string roomType, int learnt)
	{
		double starting = RoomLearntNumbers.Starting(PlannerDefaults.Standard).OutdoorTerm.Value;

		RoomSlice room = await LearntAfter(
			roomType,
			(Start, Thermostat(19.6, "idle")),
			(Start.AddMinutes(30), Thermostat(19.6, "idle")));

		Assert.Equal(learnt, room.Learnt.OutdoorTerm.MeasurementCount);
		Assert.Equal(learnt > 0, room.Learnt.OutdoorTerm.Value > starting);
	}

	[Fact]
	public async Task An_outdoor_term_saved_above_the_range_is_sent_at_the_highest_accepted_until_the_thermostat_takes_it()
	{
		int asked = 0;

		await using AnOpenConnection open = await AnOpenConnection.StartAsync((_, call) =>
			call.Json.Contains(HeatingActions.OutdoorShiftPerDegree, StringComparison.Ordinal) && ++asked == 1
				? CoreUnderTest.Refused(call.Id, "invalid_format", "not taken")
				: CoreUnderTest.Worked(call.Id));

		HeatingDocument document = ACabin.WithOneRoom();
		RoomLearntNumbers learnt = document.Rooms[0].Learnt;
		LearntNumber saved = learnt.OutdoorTerm with { SystemValue = 0.1236, Ceiling = null };
		InMemorySettingsStore store = new(document with { Rooms = [document.Rooms[0] with { Learnt = learnt with { OutdoorTerm = saved } }] });

		ADrivenCabin cabin = ADrivenCabin.Over(
			open, store, new AReporter().Reports, startsAt: Start, rooms: new AreaConfig { AreaId = ACabin.RoomId });

		foreach (int minutes in (int[])[0, 30, 60, 90])
		{
			List<EntityState> states = JsonSerializer.Deserialize<List<EntityState>>($"[{Thermostat(19.6, "idle")}]")!;
			await cabin.Driver.RunAsync(states, Start.AddMinutes(minutes), CancellationToken.None);
		}

		double[] sent = [.. open.Core.Calls
			.Select(call => Regex.Match(call.Json, "\"outdoor_shift_per_degree\":([0-9.]+)"))
			.Where(match => match.Success)
			.Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))];

		Assert.Equal([0.1, 0.1], sent);
		Assert.Equal(0.1, store.Read().Rooms[0].Learnt.OutdoorTerm.Value);
	}

	/// <summary>The room as the store holds it after one pass per state, in a room of the given type.</summary>
	internal static async Task<RoomSlice> LearntAfter(string roomType, params (DateTimeOffset At, string Thermostat)[] passes)
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync();
		InMemorySettingsStore store = new(ACabin.WithOneRoom());

		ADrivenCabin cabin = ADrivenCabin.Over(
			open,
			store,
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			startsAt: Start,
			rooms: new AreaConfig { AreaId = ACabin.RoomId, RoomType = roomType });

		foreach ((DateTimeOffset at, string thermostat) in passes)
		{
			List<EntityState> states = JsonSerializer.Deserialize<List<EntityState>>($"[{thermostat}]")!;
			await cabin.Driver.RunAsync(states, at, CancellationToken.None);
		}

		return Assert.Single(store.Read().Rooms);
	}

	/// <summary>The room's thermostat holding 20 °C with -5 °C outside, and a warm-up's window where one runs.</summary>
	internal static string Thermostat(double current, string action, string warmUp = "null") =>
		$$"""
		{
			"entity_id": "{{ACabin.Thermostat}}",
			"state": "heat",
			"attributes": {
				"room_id": "{{ACabin.RoomId}}", "area_id": "{{ACabin.RoomId}}",
				"integration_version": "0.1.0",
				"vocabulary_version": 1,
				"temperature": 20,
				"current_temperature": {{current.ToString(CultureInfo.InvariantCulture)}},
				"hvac_action": "{{action}}",
				"outdoor": -5,
				"warm_up": {{warmUp}},
				"target_set_at": "2026-11-16T08:00:00+00:00"
			}
		}
		""";
}
