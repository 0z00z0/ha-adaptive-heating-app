using System.Globalization;
using System.Text.Json;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Driving;
using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.AddOn.Settings;
using AdaptiveHeating.Page.Presentation;
using AdaptiveHeating.Page.Settings;

using AdaptiveLighting.Abstractions;
using AdaptiveLighting.Engine;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The room page's slider: the app's own command is not a hand change, so the pick has to start the hold itself.</summary>
public sealed class TheRoomPageSliderTests
{
	private static readonly DateTimeOffset Morning = ACabin.Typed.AddHours(1);

	[Fact]
	public async Task A_pick_is_commanded_once_and_held_as_manual_for_the_rooms_hold()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", Morning)]);
		Published events = new();
		ManualSetPoints picks = new();
		DrivesTheRooms driver = ADrivenCabin.Over(
			open,
			new InMemorySettingsStore(ACabin.WithOneRoom(away: 4, home: 20)),
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			houseMode: TheRoomsFollowTheHouseModeTests.Cabin(),
			startsAt: Morning,
			publisher: events,
			picked: picks,
			rooms: new AreaConfig { AreaId = ACabin.RoomId, OverrideDurationMinutes = 90 }).Driver;

		await driver.RunAsync(States(Thermostat(20.0)), Morning, CancellationToken.None);
		picks.Pick(ACabin.RoomId, 23.5);
		await driver.RunAsync(States(Thermostat(20.0)), Morning.AddMinutes(1), CancellationToken.None);
		await driver.RunAsync(States(Thermostat(23.5, Morning.AddMinutes(1).AddSeconds(2))), Morning.AddMinutes(2), CancellationToken.None);

		SentCall called = Assert.Single(open.Core.Calls, call => call.Action.EndsWith(HeatingActions.SetTemperature, StringComparison.Ordinal));
		Assert.Contains("\"temperature\":23.5", called.Json, StringComparison.Ordinal);

		AreaSnapshot held = events.Seen[^1];
		Assert.Equal(AreaState.OverriddenOn, held.State);
		Assert.Equal(Morning.AddMinutes(1).AddMinutes(90), held.NextChangeAt);
	}

	[Fact]
	public async Task Automatic_ends_the_hold_and_the_next_pass_commands_the_plan_once()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", Morning)]);
		Published events = new();
		ManualSetPoints picks = new();
		DrivesTheRooms driver = ADrivenCabin.Over(
			open,
			new InMemorySettingsStore(ACabin.WithOneRoom(away: 4, home: 20)),
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			houseMode: TheRoomsFollowTheHouseModeTests.Cabin(),
			startsAt: Morning,
			publisher: events,
			picked: picks,
			rooms: new AreaConfig { AreaId = ACabin.RoomId, OverrideDurationMinutes = 90 }).Driver;

		await driver.RunAsync(States(Thermostat(20.0)), Morning, CancellationToken.None);
		picks.Pick(ACabin.RoomId, 23.5);
		await driver.RunAsync(States(Thermostat(20.0)), Morning.AddMinutes(1), CancellationToken.None);
		await driver.RunAsync(States(Thermostat(23.5, Morning.AddMinutes(1).AddSeconds(2))), Morning.AddMinutes(2), CancellationToken.None);
		Assert.Equal(AreaState.OverriddenOn, events.Seen[^1].State);
		int before = open.Core.Calls.Count;

		picks.Automatic(ACabin.RoomId);

		// The pass that takes Automatic still reads the released 23.5.
		await driver.RunAsync(States(Thermostat(23.5, Morning.AddMinutes(1).AddSeconds(2))), Morning.AddMinutes(3), CancellationToken.None);

		SentCall called = Assert.Single(SetTemperatures(open, before));
		Assert.Matches("\"temperature\":20(\\.0)?[,}]", called.Json);
		Assert.NotEqual(AreaState.OverriddenOn, events.Seen[^1].State);

		// A later pass reading the released 23.5 again must not hold it as a new manual change.
		await driver.RunAsync(States(Thermostat(23.5, Morning.AddMinutes(1).AddSeconds(2))), Morning.AddMinutes(4), CancellationToken.None);
		Assert.NotEqual(AreaState.OverriddenOn, events.Seen[^1].State);
		int sent = SetTemperatures(open, before).Count;

		await driver.RunAsync(States(Thermostat(20.0, Morning.AddMinutes(3).AddSeconds(2))), Morning.AddMinutes(5), CancellationToken.None);
		await driver.RunAsync(States(Thermostat(20.0, Morning.AddMinutes(3).AddSeconds(2))), Morning.AddMinutes(6), CancellationToken.None);

		Assert.Equal(sent, SetTemperatures(open, before).Count);
		Assert.NotEqual(AreaState.OverriddenOn, events.Seen[^1].State);
	}

	[Fact]
	public async Task A_pick_made_while_the_thermostat_is_silent_is_dropped_not_held_later()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", Morning)]);
		ManualSetPoints picks = new();
		DrivesTheRooms driver = ADrivenCabin.Over(
			open,
			new InMemorySettingsStore(ACabin.WithOneRoom(away: 4, home: 20)),
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			houseMode: TheRoomsFollowTheHouseModeTests.Cabin(),
			startsAt: Morning,
			picked: picks).Driver;

		await driver.RunAsync(States(Thermostat(20.0)), Morning, CancellationToken.None);
		picks.Pick(ACabin.RoomId, 23.5);
		await driver.RunAsync(States(), Morning.AddMinutes(1), CancellationToken.None);
		await driver.RunAsync(States(Thermostat(20.0)), Morning.AddMinutes(2), CancellationToken.None);

		Assert.DoesNotContain(open.Core.Calls, call => call.Json.Contains("\"temperature\":23.5", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData(17)]
	[InlineData(21)]
	public async Task A_pick_during_a_warm_up_is_commanded_at_once_and_an_earlier_one_waits(double picked)
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", Morning)]);
		ManualSetPoints picks = new();
		DrivesTheRooms driver = ADrivenCabin.Over(
			open,
			new InMemorySettingsStore(ACabin.WithOneRoom(away: 4, home: 20)),
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			houseMode: TheRoomsFollowTheHouseModeTests.Cabin(),
			startsAt: Morning,
			picked: picks).Driver;
		string temperature = picked.ToString(CultureInfo.InvariantCulture);

		await driver.RunAsync(States(WarmingTo21(Morning)), Morning, CancellationToken.None);
		Assert.Empty(SetTemperatures(open, 0));

		picks.Pick(ACabin.RoomId, picked);
		await driver.RunAsync(States(WarmingTo21(Morning)), Morning.AddMinutes(1), CancellationToken.None);

		SentCall called = Assert.Single(SetTemperatures(open, 0));
		Assert.Matches($"\"temperature\":{temperature}(\\.0)?[,}}]", called.Json);

		// A warm-up that starts after the pick runs.
		await driver.RunAsync(States(WarmingTo21(Morning.AddMinutes(2))), Morning.AddMinutes(3), CancellationToken.None);
		Assert.Single(SetTemperatures(open, 0));
	}

	private static List<SentCall> SetTemperatures(AnOpenConnection open, int skip) =>
		[.. open.Core.Calls.Skip(skip).Where(call => call.Action.EndsWith(HeatingActions.SetTemperature, StringComparison.Ordinal))];

	[Theory]
	[InlineData(120, "2 hours")]
	[InlineData(90, "1 hour 30 minutes")]
	[InlineData(45, "45 minutes")]
	public void The_idle_hold_text_names_the_configured_hold_and_links_to_the_rooms_setting(int minutes, string duration)
	{
		Assert.Equal($"A changed temperature holds for {duration}", $"{ManualHold.IdleLead} {ManualHold.Duration(minutes)}");
		Assert.Equal("room/stue#settings", ManualHold.SettingHref("stue"));
	}

	[Fact]
	public void The_held_text_names_when_the_hold_ends() =>
		Assert.Equal(
			"Held until 10:30",
			ManualHold.Until(new DateTimeOffset(2026, 12, 12, 9, 30, 0, TimeSpan.Zero), TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo")));

	private sealed class Published : IStatePublisher
	{
		public List<AreaSnapshot> Seen { get; } = [];

		public void Publish(AreaSnapshot snapshot) => Seen.Add(snapshot);
	}

	private static List<EntityState> States(params string[] entities) =>
		JsonSerializer.Deserialize<List<EntityState>>($"[{string.Join(",", entities)}]")!;

	private static string WarmingTo21(DateTimeOffset since) =>
		Thermostat(21).Replace(
			"\"hvac_action\": \"idle\",",
			$$"""
			"hvac_action": "heating",
							"warm_up": { "starts_at": "{{since:O}}", "deadline": "{{since.AddHours(3):O}}" },
			""",
			StringComparison.Ordinal);

	private static string Thermostat(double target, DateTimeOffset? setAt = null) =>
		$$"""
		{
			"entity_id": "{{ACabin.Thermostat}}",
			"state": "heat",
			"attributes": {
				"room_id": "{{ACabin.RoomId}}", "area_id": "{{ACabin.RoomId}}",
				"integration_version": "0.1.0",
				"temperature": {{target.ToString(CultureInfo.InvariantCulture)}},
				"current_temperature": 19.0,
				"hvac_action": "idle",
				"target_set_at": "{{(setAt ?? new DateTimeOffset(2026, 9, 23, 8, 0, 0, TimeSpan.Zero)).ToString("O", CultureInfo.InvariantCulture)}}"
			},
			"context": { "id": "01JAPP", "parent_id": null, "user_id": null }
		}
		""";
}
