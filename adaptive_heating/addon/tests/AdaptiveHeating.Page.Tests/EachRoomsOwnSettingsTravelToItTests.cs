using Adaptive.Engine;
using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>What travels to a room, and the order the rooms are shown in.</summary>
public sealed class EachRoomsOwnSettingsTravelToItTests
{
	private const string OutdoorSensor = "sensor.outdoor_north";

	[Fact]
	public async Task A_hand_picked_heater_leaves_on_the_regulation_action()
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue")],
			[
				ARecordedHouse.Heater("switch.stue", "stue"),
				new RecordedEntity("switch.oven", "stue", [], ARecordedHouse.Theirs),
				ARecordedHouse.OurThermostat("climate.stue", "stue")
			]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Global.OutdoorSensor = OutdoorSensor;
		document.Areas.Add(new AreaConfig { AreaId = "stue", Heaters = ["switch.oven"] });

		IReadOnlyList<RoomRegulation> sending =
			RoomsFromTheAreas.Regulation(ACabin.WithOneRoom(), document, house.Resolver());

		RoomRegulation room = Assert.Single(sending);

		Assert.Equal("climate.stue", room.Thermostat);
		Assert.Equal(["switch.oven"], room.Heaters);
		Assert.Equal(OutdoorSensor, room.OutdoorSensor);

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		Assert.Equal(["climate.stue"], await open.RoomSettings.SendWhatChangedAsync(sending, CancellationToken.None));

		SentCall sent = Assert.Single(open.Core.Calls, call => call.Action == "adaptive_heating.set_regulation");

		Assert.Contains("switch.oven", sent.Json, StringComparison.Ordinal);
		Assert.Contains("climate.stue", sent.Json, StringComparison.Ordinal);
		Assert.Contains(OutdoorSensor, sent.Json, StringComparison.Ordinal);

		// No room is named: the room is the target, so the key never travels.
		Assert.DoesNotContain("\"room\"", sent.Json, StringComparison.Ordinal);
	}

	[Fact]
	public async Task The_House_tabs_label_reaches_the_integration_as_its_id()
	{
		GlobalConfig global = new() { IncludeLabel = "varmekabel" };

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		Assert.True(await open.RoomSettings.SendLabelsAsync(global, CancellationToken.None));
		Assert.False(await open.RoomSettings.SendLabelsAsync(global, CancellationToken.None));

		SentCall sent = Assert.Single(open.Core.Calls, call => call.Action == "adaptive_heating.set_labels");

		Assert.Contains("\"include_label\":\"varmekabel\"", sent.Json, StringComparison.Ordinal);
		Assert.Contains("\"exclude_label\":\"adaptive_exclude\"", sent.Json, StringComparison.Ordinal);
	}

	[Fact]
	public async Task Settings_that_have_not_moved_are_not_sent_again()
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue")],
			[ARecordedHouse.Heater("switch.stue", "stue"), ARecordedHouse.OurThermostat("climate.stue", "stue")]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue" });

		IReadOnlyList<RoomRegulation> sending =
			RoomsFromTheAreas.Regulation(ACabin.WithOneRoom(), document, house.Resolver());

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		Assert.Single(await open.RoomSettings.SendWhatChangedAsync(sending, CancellationToken.None));
		Assert.Empty(await open.RoomSettings.SendWhatChangedAsync(sending, CancellationToken.None));
	}

	[Theory]
	[InlineData(true, true, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	public async Task The_room_is_told_whether_the_app_commands_it_by_its_switch_and_the_master_switch(bool master, bool room, bool told)
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue")],
			[ARecordedHouse.Heater("switch.stue", "stue"), ARecordedHouse.OurThermostat("climate.stue", "stue")]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Global.Enabled = master;
		document.Areas.Add(new AreaConfig { AreaId = "stue", Enabled = room });

		IReadOnlyList<RoomRegulation> sending = RoomsFromTheAreas.Regulation(ACabin.WithOneRoom(), document, house.Resolver());

		Assert.Equal(told, Assert.Single(sending).CommandedByTheApp);

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		await open.RoomSettings.SendWhatChangedAsync(sending, CancellationToken.None);

		Assert.Contains(
			$"\"commanded_by_the_app\":{(told ? "true" : "false")}",
			Assert.Single(open.Core.Calls, call => call.Action == "adaptive_heating.set_regulation").Json,
			StringComparison.Ordinal);
	}

	[Fact]
	public void Only_left_out_entries_shaped_like_an_entity_id_travel()
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue")],
			[ARecordedHouse.Heater("switch.stue", "stue"), ARecordedHouse.OurThermostat("climate.stue", "stue")]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue", ExcludeEntities = ["switch.oven", "oven", "a.b.c", ".oven", "switch."] });

		RoomRegulation room = Assert.Single(RoomsFromTheAreas.Regulation(ACabin.WithOneRoom(), document, house.Resolver()));

		Assert.Equal(["switch.oven"], room.LeftOut);
	}

	[Fact]
	public async Task Detected_then_none_then_detected_sensors_are_sent_at_each_step()
	{
		RoomRegulation detected = new(
			"climate.stue", TimeSpan.FromHours(4), null, null, null, null, null, null, 5.0);
		RoomRegulation none = detected with { TemperatureSensors = [] };

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		Assert.Single(await open.RoomSettings.SendWhatChangedAsync([detected], CancellationToken.None));
		Assert.Single(await open.RoomSettings.SendWhatChangedAsync([none], CancellationToken.None));
		Assert.Single(await open.RoomSettings.SendWhatChangedAsync([detected], CancellationToken.None));
	}

	[Fact]
	public void A_room_discovery_refuses_keeps_its_name_and_loses_its_thermostat()
	{
		ARecordedHouse house = new([new RecordedArea("loft", []) { Name = "Loft" }], [ARecordedHouse.OurThermostat("climate.loft", "loft")]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "loft" });

		MergedRooms merged = RoomsFromTheAreas.Merge(
			HeatingDocument.NothingHeardYet(), document, new Dictionary<string, string> { ["loft"] = "room_001" }, house, house.Resolver(),
			PlannerDefaults.Standard);

		RoomSlice room = Assert.Single(merged.Document.Rooms);

		Assert.Equal("room_001", room.Id);
		Assert.Equal("Loft", room.Name);
		Assert.Null(room.Thermostat);
	}

	[Fact]
	public void A_room_is_keyed_by_its_room_id_and_named_by_the_registry()
	{
		ARecordedHouse house = new(
			[new RecordedArea("stue", []) { Name = "Living room" }],
			[ARecordedHouse.Heater("switch.stue", "stue"), ARecordedHouse.Sensor("sensor.stue", "stue")]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue" });

		MergedRooms merged = RoomsFromTheAreas.Merge(
			HeatingDocument.NothingHeardYet(), document, new Dictionary<string, string> { ["stue"] = "room_001" }, house, house.Resolver(),
			PlannerDefaults.Standard);

		RoomSlice room = Assert.Single(merged.Document.Rooms);

		Assert.Equal(("room_001", "stue"), (room.Id, room.AreaId));
		Assert.Equal("Living room", room.Name);
		Assert.False(room.NoReadingAtAll);
	}

	[Fact]
	public async Task The_away_temperature_the_house_sensor_limit_and_the_fixed_values_travel()
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue"), ARecordedHouse.Area("bad")],
			[
				ARecordedHouse.Heater("switch.stue", "stue"),
				ARecordedHouse.OurThermostat("climate.stue", "stue"),
				ARecordedHouse.Heater("switch.bad", "bad"),
				ARecordedHouse.OurThermostat("climate.bad", "bad")
			]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Defaults.AwayTemperature = 6.5;
		document.Global.SensorStaleAfterMinutes = 90;
		document.Areas.Add(new AreaConfig { AreaId = "stue" });
		document.Areas.Add(new AreaConfig { AreaId = "bad", AwayTemperature = 12 });

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		await open.RoomSettings.SendWhatChangedAsync(
			RoomsFromTheAreas.Regulation(ACabin.WithOneRoom(), document, house.Resolver()), CancellationToken.None);

		string stue = Assert.Single(open.Core.Calls, call => call.Json.Contains("climate.stue", StringComparison.Ordinal)).Json;
		string bad = Assert.Single(open.Core.Calls, call => call.Json.Contains("climate.bad", StringComparison.Ordinal)).Json;

		Assert.Contains("\"away_temperature\":6.5", stue, StringComparison.Ordinal);
		Assert.Contains("\"away_temperature\":12", bad, StringComparison.Ordinal);

		foreach (string sent in new[] { stue, bad })
		{
			Assert.DoesNotContain("frost", sent, StringComparison.Ordinal);
			Assert.Contains("\"sensor_freshness\":5400", sent, StringComparison.Ordinal);
			Assert.Contains("\"stuck_reading\":21600", sent, StringComparison.Ordinal);
			Assert.Contains("\"sensor_spread\":2", sent, StringComparison.Ordinal);
			Assert.Contains("\"window_delay\":120", sent, StringComparison.Ordinal);
		}
	}

	[Fact]
	public async Task The_house_s_heater_cycle_travels_to_every_room()
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue")],
			[ARecordedHouse.Heater("switch.stue", "stue"), ARecordedHouse.OurThermostat("climate.stue", "stue")]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Global.CycleMinutes = 30;
		document.Areas.Add(new AreaConfig { AreaId = "stue" });

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		await open.RoomSettings.SendWhatChangedAsync(
			RoomsFromTheAreas.Regulation(ACabin.WithOneRoom(), document, house.Resolver()), CancellationToken.None);

		Assert.Contains("\"cycle_length\":1800", Assert.Single(open.Core.Calls).Json, StringComparison.Ordinal);
	}

	[Fact]
	public async Task A_slot_with_nothing_in_it_travels_as_empty_text_so_the_integration_clears_it()
	{
		RoomRegulation room = new(
			"climate.stue", TimeSpan.FromHours(4), null, null, null, null, null, null, 5.0)
		{
			Slow = new SlowRegulation(true, null, null, null)
		};

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		await open.RoomSettings.SendWhatChangedAsync([room], CancellationToken.None);

		string sent = Assert.Single(open.Core.Calls, call => call.Action == "adaptive_heating.set_regulation").Json;

		foreach (string slot in new[] { "window_sensor", "power_sensor", "neighbour", "outdoor_sensor", "floor_sensor" })
			Assert.Contains($"\"{slot}\":\"\"", sent, StringComparison.Ordinal);
	}

	[Fact]
	public async Task A_learnt_slow_room_sends_the_figures_its_warm_ups_are_planned_on()
	{
		SlowFigures inForce = new(TimeSpan.FromHours(3), TimeSpan.FromHours(6), 33.0);
		RoomRegulation room = new(
			"climate.stue", TimeSpan.FromHours(4), null, null, null, null, null, null, 5.0)
		{
			Slow = new SlowRegulation(true, inForce, null, null)
			{
				WarmUpFigures = inForce with { DeadTime = TimeSpan.FromHours(3.9), Lag = TimeSpan.FromHours(7.8), Rise = 25.4 }
			}
		};

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();

		await open.RoomSettings.SendWhatChangedAsync([room], CancellationToken.None);

		string sent = Assert.Single(open.Core.Calls, call => call.Action == "adaptive_heating.set_regulation").Json;

		Assert.Contains("\"dead_time\":10800", sent, StringComparison.Ordinal);
		Assert.Contains("\"warm_up_dead_time\":14040", sent, StringComparison.Ordinal);
		Assert.Contains("\"warm_up_lag\":28080", sent, StringComparison.Ordinal);
		Assert.Contains("\"warm_up_full_output_rise\":25.4", sent, StringComparison.Ordinal);
	}

	[Fact]
	public void Two_floors_group_their_rooms_in_the_registrys_order()
	{
		AreaFloor ground = new("ground", "Ground floor", 0);
		AreaFloor upstairs = new("upstairs", "Upstairs", 1);

		ARecordedHouse house = new(
			[
				new RecordedArea("soverom", []) { Floor = upstairs },
				new RecordedArea("stue", []) { Floor = ground },
				new RecordedArea("bad", []) { Floor = upstairs },
				new RecordedArea("kjeller", [])
			],
			[]);

		IReadOnlyList<FloorGroup<string>> grouped =
			FloorGrouping.GroupOrFlat(["soverom", "stue", "bad", "kjeller"], areaId => areaId, house);

		Assert.Equal(3, grouped.Count);

		Assert.Equal("ground", grouped[0].Floor?.Id);
		Assert.Equal(["stue"], grouped[0].Items);

		Assert.Equal("upstairs", grouped[1].Floor?.Id);
		Assert.Equal(["soverom", "bad"], grouped[1].Items);

		// The floorless group trails them all, and carries no floor to put a header on.
		Assert.Null(grouped[2].Floor);
		Assert.Equal(["kjeller"], grouped[2].Items);
	}
}
