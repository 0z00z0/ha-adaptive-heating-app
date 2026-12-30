using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Driving;
using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.AddOn.Settings;
using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using AdaptiveLighting.Abstractions;

using Microsoft.Extensions.Logging;

using Xunit;

using ChangeOrigin = AdaptiveHeating.Planner.ChangeOrigin;

namespace AdaptiveHeating.Page.Tests;

/// <summary>A room's mode is the preset on its own card; the add-on writes one only when a period begins or the house mode moves.</summary>
public sealed class ARoomRunsThePresetOnItsCardTests
{
	private const string Kitchen = ACabin.Thermostat;
	private const string Stue = "climate.stue";

	// Home Assistant's TARGET_TEMPERATURE and PRESET_MODE flags; the integration publishes both.
	private const int WithPresets = 17;
	private const int WithoutPresets = 1;

	private static readonly DateTimeOffset ModeChosen = ACabin.Typed;
	private static readonly DateTimeOffset Start = ACabin.Typed.AddHours(2);

	[Fact]
	public async Task A_preset_chosen_on_one_card_runs_that_room_in_its_mode_and_no_other()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		DrivesTheRooms driver = Cabin(open, new InMemorySettingsStore(TwoRooms(home: 20))).Driver;

		// The kitchen was set by hand after the house went Normal and is still inside its hold; its card was then set to
		// away, which is the newer change. The living room carries no preset.
		await driver.RunAsync(
			States(
				Thermostat(Kitchen, ACabin.RoomId, 20, "away", Start.AddHours(-1), setAt: Start.AddMinutes(-90)),
				Thermostat(Stue, "stue", 20)),
			Start,
			CancellationToken.None);

		SentCall called = Assert.Single(open.Core.Calls);
		Assert.Equal("climate.set_temperature", called.Action);
		Assert.Equal(Kitchen, EntityOf(called));
		Assert.Contains("\"temperature\":4", called.Json, StringComparison.Ordinal);
	}

	[Fact]
	public async Task No_pass_writes_a_preset_until_a_period_begins_and_none_after_it()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		InMemorySettingsStore store = new(TwoRooms(home: 20));
		DrivesTheRooms driver = Cabin(open, store).Driver;

		for (int minute = 0; minute < 4; minute++)
			await driver.RunAsync(BothOnTheirCards("away", 4), Start.AddMinutes(minute), CancellationToken.None);

		Assert.Empty(PresetsWritten(open));

		store.Receive(store.Read() with { PeriodKeyInForce = "evening" });

		for (int minute = 4; minute < 8; minute++)
			await driver.RunAsync(BothOnTheirCards("away", 4), Start.AddMinutes(minute), CancellationToken.None);

		Assert.Equal(2, PresetsWritten(open).Count);
	}

	[Fact]
	public async Task A_period_beginning_releases_every_card_and_tells_each_room_the_periods_temperature()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		InMemorySettingsStore store = new(TwoRooms(home: 20));
		DrivesTheRooms driver = Cabin(open, store).Driver;

		await driver.RunAsync(BothOnTheirCards("away", 4), Start, CancellationToken.None);
		Assert.Empty(open.Core.Calls);

		// The evening period holds 18 in both rooms.
		store.Receive(TwoRooms(home: 18) with { PeriodKeyInForce = "evening" });
		await driver.RunAsync(BothOnTheirCards("away", 4), Start.AddMinutes(1), CancellationToken.None);

		Assert.Equal(
			[
				("climate.set_preset_mode", Kitchen, "\"preset_mode\":\"home\""),
				("climate.set_temperature", Kitchen, "\"temperature\":18"),
				("climate.set_preset_mode", Stue, "\"preset_mode\":\"home\""),
				("climate.set_temperature", Stue, "\"temperature\":18")
			],
			open.Core.Calls.Select(Described));
	}

	[Fact]
	public async Task A_room_not_reporting_at_a_boundary_is_written_its_preset_once_it_reports_and_once_only()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		InMemorySettingsStore store = new(TwoRooms(home: 20));
		DrivesTheRooms driver = Cabin(open, store).Driver;

		await driver.RunAsync(BothOnTheirCards("away", 4), Start, CancellationToken.None);
		store.Receive(store.Read() with { PeriodKeyInForce = "evening" });

		await driver.RunAsync(States(Thermostat(Kitchen, ACabin.RoomId, 4, "away", ModeChosen)), Start.AddMinutes(1), CancellationToken.None);

		Assert.Equal([$"{Kitchen} home"], PresetsWritten(open));

		await driver.RunAsync(BothOnTheirCards("away", 4), Start.AddMinutes(2), CancellationToken.None);
		await driver.RunAsync(BothOnTheirCards("away", 4), Start.AddMinutes(3), CancellationToken.None);

		Assert.Equal([$"{Kitchen} home", $"{Stue} home"], PresetsWritten(open));
	}

	[Fact]
	public async Task A_learnt_number_set_on_the_page_while_a_pass_runs_is_not_overwritten_by_that_pass()
	{
		InMemorySettingsStore store = new(TwoRooms(home: 20));

		// The page writes while the pass is between reading the document and writing it back.
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(
			(_, call) =>
			{
				if (call.Action == "climate.set_temperature")
					store.SetLearntByHand(ACabin.RoomId, LearntKind.WarmingRate, 0.7);

				return CoreUnderTest.Worked(call.Id);
			},
			TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen));
		DrivesTheRooms driver = Cabin(open, store).Driver;

		await driver.RunAsync(
			States(Thermostat(Kitchen, ACabin.RoomId, 20, "away", Start.AddHours(-1)), Thermostat(Stue, "stue", 20)),
			Start,
			CancellationToken.None);

		RoomSlice kitchen = store.Read().Rooms.Single(room => room.Id == ACabin.RoomId);
		Assert.Equal(4, kitchen.Commanded);
		Assert.Equal(0.7, kitchen.Learnt.WarmingRate.ValueSetByAPerson);
	}

	[Fact]
	public async Task A_house_mode_change_writes_its_preset_to_every_room()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		DrivesTheRooms driver = Cabin(open, new InMemorySettingsStore(TwoRooms(home: 20))).Driver;

		await driver.RunAsync(BothOnTheirCards("home", 20), Start, CancellationToken.None);
		open.Core.Reports(TheRoomsFollowTheHouseModeTests.SelectorOn("Borte", Start.AddMinutes(1)));
		await driver.RunAsync(BothOnTheirCards("home", 20), Start.AddMinutes(2), CancellationToken.None);

		Assert.Equal(
			[$"{Kitchen} away", $"{Stue} away"],
			PresetsWritten(open));
	}

	// A fresh driver each time, so the end comes from the card's own preset_set_at and not from memory.
	[Theory]
	[InlineData(30, new string[0], 0.0)]
	[InlineData(90, new[] { "climate.kitchen home" }, 20.0)]
	public async Task A_boost_chosen_on_a_card_ends_by_itself_after_its_length(int minutesAgo, string[] presets, double told)
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		HeatingDocument rooms = TwoRooms(home: 20);
		RoomSlice kitchen = rooms.Rooms[0] with
		{
			ModeTemperatures = new Dictionary<HeatingMode, Stamped<double>>(rooms.Rooms[0].ModeTemperatures) { [HeatingMode.Boost] = ACabin.Held(25) }
		};
		DrivesTheRooms driver = Cabin(open, new InMemorySettingsStore(rooms with { Rooms = [kitchen, rooms.Rooms[1]] })).Driver;

		await driver.RunAsync(
			States(Thermostat(Kitchen, ACabin.RoomId, 25, "boost", Start.AddMinutes(-minutesAgo)), Thermostat(Stue, "stue", 20)),
			Start,
			CancellationToken.None);

		Assert.Equal(presets, PresetsWritten(open));
		Assert.Equal(
			told > 0 ? [told] : [],
			open.Core.Calls
				.Where(call => call.Action == "climate.set_temperature")
				.Select(call => JsonDocument.Parse(call.Json).RootElement.GetProperty("service_data").GetProperty("temperature").GetDouble()));
	}

	[Fact]
	public async Task A_card_cleared_manually_under_a_house_Boost_runs_Normal_from_that_moment_and_no_other_card_does()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		DrivesTheRooms driver = Cabin(open, new InMemorySettingsStore(TwoRooms(home: 20))).Driver;
		HouseState boost = new(ModeKind.Boost, false);
		DateTimeOffset began = Start.AddMinutes(-30);
		DateTimeOffset cleared = Start.AddMinutes(-10);
		TimeSpan lasts = TimeSpan.FromHours(1);

		// Cleared after the house Boost began: Normal from that moment.
		Assert.Equal((ModeKind.Normal, (DateTimeOffset?)cleared, false), driver.ModeOf(TheCard(null, cleared), boost, began, false, Start, lasts));
		Assert.Equal((ModeKind.Normal, (DateTimeOffset?)cleared, false), driver.ModeOf(TheCard("none", cleared), boost, began, false, Start, lasts));

		// Never stamped, or stamped before the house Boost began: the card follows the house Boost.
		Assert.Equal((ModeKind.Boost, (DateTimeOffset?)began, false), driver.ModeOf(TheCard(null, null), boost, began, false, Start, lasts));
		Assert.Equal((ModeKind.Boost, (DateTimeOffset?)began, false), driver.ModeOf(TheCard(null, began.AddMinutes(-5)), boost, began, false, Start, lasts));

		// A boundary, or a house mode that moved on, releases the room to the house.
		Assert.Equal((ModeKind.Boost, (DateTimeOffset?)began, false), driver.ModeOf(TheCard(null, cleared), boost, began, true, Start, lasts));
		Assert.Equal((ModeKind.Away, (DateTimeOffset?)Start, false), driver.ModeOf(TheCard(null, cleared), new HouseState(ModeKind.Away, false), Start, false, Start, lasts));
	}

	private static ThermostatNow TheCard(string? preset, DateTimeOffset? presetSetAt) =>
		new(ACabin.RoomId, Kitchen, 19, 20, false, false, null, null, false, null, null, false, null) { Preset = preset, PresetSetAt = presetSetAt };

	[Fact]
	public async Task A_room_whose_thermostat_takes_no_preset_is_never_written_one()

	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		InMemorySettingsStore store = new(TwoRooms(home: 20));
		DrivesTheRooms driver = Cabin(open, store).Driver;

		List<EntityState> states = States(
			Thermostat(Kitchen, ACabin.RoomId, 20, "home", ModeChosen),
			Thermostat(Stue, "stue", 20, features: WithoutPresets));

		await driver.RunAsync(states, Start, CancellationToken.None);
		store.Receive(store.Read() with { PeriodKeyInForce = "evening" });
		await driver.RunAsync(states, Start.AddMinutes(1), CancellationToken.None);

		Assert.Equal([$"{Kitchen} home"], PresetsWritten(open));
	}

	[Fact]
	public async Task A_preset_the_integration_does_not_know_is_warned_once_per_name_and_the_house_mode_applies()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		LogUnderTest<DrivesTheRooms> log = new();
		DrivesTheRooms driver = Cabin(open, new InMemorySettingsStore(TwoRooms(home: 20)), log).Driver;

		foreach ((int minute, string preset) in new[] { (0, "holiday"), (1, "holiday"), (2, "holiday"), (3, "cottage") })
		{
			await driver.RunAsync(
				States(Thermostat(Kitchen, ACabin.RoomId, 20, preset, ModeChosen), Thermostat(Stue, "stue", 20)),
				Start.AddMinutes(minute),
				CancellationToken.None);
		}

		Assert.Equal(
			["holiday", "cottage"],
			log.Lines.Where(line => line.Level == LogLevel.Warning).Select(line => Regex.Match(line.Said, "preset '([^']+)'").Groups[1].Value));
		Assert.Empty(open.Core.Calls);
	}

	[Fact]
	public async Task A_save_that_moves_the_period_is_no_boundary()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", ModeChosen)]);
		InMemorySettingsStore store = new(TwoRooms(home: 20));
		ADrivenCabin cabin = Cabin(open, store);

		await cabin.Driver.RunAsync(BothOnTheirCards("home", 20), Start, CancellationToken.None);

		cabin.SavesTheDocument();
		store.Receive(store.Read() with { PeriodKeyInForce = "evening" });
		await cabin.Driver.RunAsync(BothOnTheirCards("home", 20), Start.AddMinutes(1), CancellationToken.None);

		Assert.Empty(PresetsWritten(open));
	}

	private static ADrivenCabin Cabin(
		AnOpenConnection open,
		InMemorySettingsStore store,
		ILogger<DrivesTheRooms>? logger = null,
		IStatePublisher? publisher = null) =>
		ADrivenCabin.Over(
			open,
			store,
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			houseMode: TheRoomsFollowTheHouseModeTests.Cabin(),
			startsAt: Start,
			publisher: publisher,
			logger: logger);

	private static HeatingDocument TwoRooms(double home)
	{
		HeatingDocument one = ACabin.WithOneRoom(away: 4, home: home);
		RoomSlice kitchen = one.Rooms[0];
		RoomSlice stue = kitchen with { Id = "stue", Name = "Living room", Thermostat = Stue };

		return one with { Rooms = [kitchen, stue], PeriodKeyInForce = "morning" };
	}

	private static List<EntityState> BothOnTheirCards(string preset, double target) =>
		States(
			Thermostat(Kitchen, ACabin.RoomId, target, preset, ModeChosen),
			Thermostat(Stue, "stue", target, preset, ModeChosen));

	private static List<string> PresetsWritten(AnOpenConnection open) =>
		[
			.. open.Core.Calls
				.Where(call => call.Action == "climate.set_preset_mode")
				.Select(call => $"{EntityOf(call)} {JsonDocument.Parse(call.Json).RootElement.GetProperty("service_data").GetProperty("preset_mode").GetString()}")
		];

	private static (string Action, string Entity, string Field) Described(SentCall call) =>
		(call.Action, EntityOf(call), call.Action == "climate.set_preset_mode"
			? $"\"preset_mode\":\"{JsonDocument.Parse(call.Json).RootElement.GetProperty("service_data").GetProperty("preset_mode").GetString()}\""
			: $"\"temperature\":{JsonDocument.Parse(call.Json).RootElement.GetProperty("service_data").GetProperty("temperature").GetDouble().ToString(CultureInfo.InvariantCulture)}");

	private static string EntityOf(SentCall call) =>
		Regex.Match(call.Json, @"""entity_id"":\[?""([^""]+)""").Groups[1].Value;

	private static List<EntityState> States(params string[] entities) =>
		JsonSerializer.Deserialize<List<EntityState>>($"[{string.Join(",", entities)}]")!;

	private static string Thermostat(
		string entity,
		string room,
		double target,
		string? preset = null,
		DateTimeOffset? presetSetAt = null,
		int features = WithPresets,
		DateTimeOffset? setAt = null) =>
		$$"""
		{
			"entity_id": "{{entity}}",
			"state": "heat",
			"attributes": {
				"room_id": "{{room}}", "area_id": "{{room}}",
				"integration_version": "0.1.0",
				"temperature": {{target.ToString(CultureInfo.InvariantCulture)}},
				"current_temperature": 19.0,
				"hvac_action": "idle",
				"target_set_at": "{{(setAt ?? ACabin.Typed.AddHours(-1)).ToString("O", CultureInfo.InvariantCulture)}}",
				"supported_features": {{features}},
				"preset_mode": {{(preset is null ? "null" : $"\"{preset}\"")}},
				"preset_set_at": {{(presetSetAt is { } at ? $"\"{at.ToString("O", CultureInfo.InvariantCulture)}\"" : "null")}}
			},
			"context": { "id": "01JCARD", "parent_id": null, "user_id": null }
		}
		""";

	private sealed class Published : IStatePublisher
	{
		public List<AreaSnapshot> Seen { get; } = [];

		public void Publish(AreaSnapshot snapshot) => Seen.Add(snapshot);
	}
}
