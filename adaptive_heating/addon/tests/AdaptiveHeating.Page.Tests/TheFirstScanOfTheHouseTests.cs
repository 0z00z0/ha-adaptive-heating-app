using Adaptive.Engine;
using Adaptive.Settings;

using AdaptiveHeating.AddOn.Settings;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The scan that proposes rooms on a house that has none, and writes them under their area ids.</summary>
public sealed class TheFirstScanOfTheHouseTests
{
	[Fact]
	public void The_scan_writes_a_room_per_qualifying_Area_keyed_by_its_area_id_switched_off_with_its_own_away_and_boost()
	{
		ARecordedHouse house = AHouseOfThree();
		AHostedDocument document = ADocumentWithNoRooms();
		AreaDiscoveryScheduler scanning = Scanner(document);

		Assert.Equal(["bad", "stue"], scanning.ScanIfNeeded(1, house, house.Resolver()).Order(StringComparer.Ordinal));

		HeatingConfig written = document.Host.Store.Load();

		Assert.Equal(["bad", "stue"], written.Areas.Select(area => area.AreaId).Order(StringComparer.Ordinal));
		Assert.All(written.Areas, area => Assert.False(area.Enabled));

		// A proposal carries the key, the switch and the new room's away and boost, and no other number.
		Assert.All(written.Areas, area => Assert.Equal((5.0, 25.0), (area.AwayTemperature, area.BoostTemperature)));
		Assert.All(written.Areas, area => Assert.Null(area.Heaters));

		Assert.True(written.Global.AreasAutoDiscovered);
	}

	[Fact]
	public void One_connection_gets_one_scan()
	{
		ARecordedHouse house = AHouseOfThree();
		AreaDiscoveryScheduler scanning = Scanner(ADocumentWithNoRooms());

		Assert.NotEmpty(scanning.ScanIfNeeded(1, house, house.Resolver()));
		Assert.Empty(scanning.ScanIfNeeded(1, house, house.Resolver()));
	}

	[Fact]
	public void A_document_that_has_been_scanned_is_never_scanned_again()
	{
		ARecordedHouse house = AHouseOfThree();
		AHostedDocument document = ADocumentWithNoRooms();

		Assert.NotEmpty(Scanner(document).ScanIfNeeded(1, house, house.Resolver()));

		// A household that removes every room must find them still gone, whatever a later connection reads.
		HeatingConfig emptied = document.Host.Store.Load();
		emptied.Areas.Clear();
		Assert.True(document.Host.Save(emptied).Written);

		Assert.Empty(Scanner(document).ScanIfNeeded(2, house, house.Resolver()));
		Assert.Empty(document.Host.Store.Load().Areas);
	}

	[Fact]
	public void A_house_with_nothing_labelled_is_looked_at_again_on_the_next_connection()
	{
		ARecordedHouse bare = new(
			[ARecordedHouse.Area("stue")],
			[new RecordedEntity("switch.stue", "stue", [], ARecordedHouse.Theirs)]);

		AHostedDocument document = ADocumentWithNoRooms();
		AreaDiscoveryScheduler scanning = Scanner(document);

		Assert.Empty(scanning.ScanIfNeeded(1, bare, bare.Resolver()));
		Assert.False(document.Host.Store.Load().Global.AreasAutoDiscovered);

		ARecordedHouse labelled = AHouseOfThree();

		Assert.NotEmpty(scanning.ScanIfNeeded(2, labelled, labelled.Resolver()));
	}

	[Fact]
	public async Task A_first_scan_names_the_tracked_people_and_the_save_check_accepts_them()
	{
		ARecordedHouse house = AHouseOfThree();

		await using AnOpenConnection open = await AnOpenConnection.StartAsync(
			null,
			CoreUnderTest.State(AHostedDocument.Forecast, "sunny", "{ }"),
			CoreUnderTest.State("person.anna", "home", """{ "device_trackers": ["device_tracker.anna_phone"] }"""),
			CoreUnderTest.State("person.bo", "not_home", """{ "device_trackers": ["device_tracker.bo_phone"] }"""));

		// The save check reads the connection's house; the registry comes from the recorded one.
		AHostedDocument document = AHostedDocument.Holding(
			HeatingConfigDocument.Serialize(RunnableNoRooms()),
			config => WhatTheDocumentNames.CheckedAgainst(open.Model, config) with { KnownAreaIds = house.AreaIds });

		AreaDiscoveryScheduler scanning = Scanner(document);

		Assert.Equal(["bad", "stue"], scanning.ScanIfNeeded(1, house, house.Resolver(), open.Core.House).Order(StringComparer.Ordinal));

		HeatingConfig written = document.Host.Store.Load();

		Assert.Equal(["bad", "stue"], written.Areas.Select(area => area.AreaId).Order(StringComparer.Ordinal));
		Assert.Equal(["person.anna", "person.bo"], written.Global.Persons);
	}

	[Fact]
	public async Task A_first_scan_adopts_the_house_mode_dropdown_and_gives_each_option_its_kind()
	{
		ARecordedHouse house = AHouseOfThree();

		await using AnOpenConnection open = await AnOpenConnection.StartAsync(
			null,
			CoreUnderTest.State(AHostedDocument.Forecast, "sunny", "{ }"),
			CoreUnderTest.State("input_select.tilstedestatus", "Hjemme", """{ "options": ["Hjemme", "Borte"] }"""));

		AHostedDocument document = AHostedDocument.Holding(
			HeatingConfigDocument.Serialize(RunnableNoRooms()),
			config => WhatTheDocumentNames.CheckedAgainst(open.Model, config) with { KnownAreaIds = house.AreaIds });

		Assert.NotEmpty(Scanner(document).ScanIfNeeded(1, house, house.Resolver(), open.Core.House));

		HouseModeConfig? adopted = document.Host.Store.Load().Global.HouseMode;

		Assert.Equal("input_select.tilstedestatus", adopted?.Entity);
		Assert.Equal(ModeKind.Away, adopted?.OptionFor("Borte")?.Kind);

		// The defaults come from the same table the editor and the engine read.
		Assert.Equal(
			AdaptiveHeating.Core.HouseModeSettings.For(ModeKind.Away).MovementReset ? AdaptiveHeating.Core.MovementReset.AnySensor : AdaptiveHeating.Core.MovementReset.Never,
			AdaptiveHeating.Core.HouseModeSettings.MovementResetOf(adopted!.OptionFor("Borte")!));
	}

	[Fact]
	public void A_new_setup_starts_with_four_periods_in_time_order()
	{
		ARecordedHouse house = AHouseOfThree();
		AHostedDocument document = ADocumentWithNoRooms();

		Assert.NotEmpty(Scanner(document).ScanIfNeeded(1, house, house.Resolver()));

		List<TimePeriodConfig> periods = document.Host.Store.Load().Periods;

		Assert.Equal(
			["Morning 06:00 21", "Day 09:00 19", "Evening 17:00 21", "Night 23:00 16"],
			periods.Select(period => $"{period.Name} {period.Start} {period.Temperature}"));
		Assert.Equal(4, periods.Select(period => period.Id).Distinct(StringComparer.Ordinal).Count());
		Assert.DoesNotContain(periods, period => period.Name.StartsWith("new period", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("12:00", 20.0)]
	[InlineData("07:15", 18.5)]
	public void A_document_that_already_has_one_period_keeps_exactly_that_period(string start, double temperature)
	{
		ARecordedHouse house = AHouseOfThree();
		HeatingConfig held = RunnableNoRooms();
		TimePeriodConfig lone = Adaptive.UI.PeriodsEditor.NewPeriod();
		lone.Start = start;
		lone.Temperature = temperature;
		held.Periods.Add(lone);

		AHostedDocument document = AHostedDocument.Holding(HeatingConfigDocument.Serialize(held));

		Assert.NotEmpty(Scanner(document).ScanIfNeeded(1, house, house.Resolver()));

		List<TimePeriodConfig> periods = document.Host.Store.Load().Periods;

		TimePeriodConfig kept = Assert.Single(periods);
		Assert.Equal((lone.Id, "new period", start, temperature), (kept.Id, kept.Name, kept.Start, kept.Temperature));
		Assert.DoesNotContain(periods, period => period.Name is "Morning" or "Day" or "Evening" or "Night");
	}

	[Fact]
	public void A_schedule_emptied_after_the_first_setup_stays_empty()
	{
		ARecordedHouse house = AHouseOfThree();
		AHostedDocument document = ADocumentWithNoRooms();

		Assert.NotEmpty(Scanner(document).ScanIfNeeded(1, house, house.Resolver()));

		HeatingConfig emptied = document.Host.Store.Load();
		emptied.Periods.Clear();
		Assert.True(document.Host.Save(emptied).Written);

		Assert.Empty(Scanner(document).ScanIfNeeded(2, house, house.Resolver()));
		Assert.Empty(document.Host.Store.Load().Periods);
	}

	private static HeatingConfig RunnableNoRooms()
	{
		HeatingConfig config = HeatingConfig.CreateDefault();
		config.Global.ForecastEntity = AHostedDocument.Forecast;

		return config;
	}

	/// <summary>Two Areas holding a labelled heater, and one holding only this integration's own thermostat.</summary>
	private static ARecordedHouse AHouseOfThree() =>
		new(
			[ARecordedHouse.Area("stue"), ARecordedHouse.Area("bad"), ARecordedHouse.Area("loft")],
			[
				ARecordedHouse.Heater("switch.stue", "stue"),
				ARecordedHouse.Heater("climate.bad", "bad"),
				ARecordedHouse.OurThermostat("climate.loft", "loft")
			]);

	private static AHostedDocument ADocumentWithNoRooms() => AHostedDocument.Runnable();

	private static AreaDiscoveryScheduler Scanner(AHostedDocument document) =>
		new(document.Host, NullLogger<AreaDiscoveryScheduler>.Instance);
}
