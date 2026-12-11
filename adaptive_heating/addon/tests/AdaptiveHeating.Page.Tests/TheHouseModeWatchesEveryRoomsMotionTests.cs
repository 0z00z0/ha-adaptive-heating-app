using System.Reactive.Concurrency;
using System.Text.Json;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Driving;

using AdaptiveLighting.Engine;

using Microsoft.Extensions.Logging.Abstractions;

using NetDaemon.HassModel.Entities;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The motion sensors in the rooms' Areas reach the house-mode rules, as lighting's rooms hand theirs over.</summary>
public sealed class TheHouseModeWatchesEveryRoomsMotionTests
{
	private const string Selector = "input_select.tilstedestatus";
	private const string Motion = "binary_sensor.stue_bevegelse";

	[Fact]
	public void Movement_in_a_room_ends_a_mode_that_resets_on_presence_with_no_list_of_its_own()
	{
		ARecordedHouse recorded = new(
			[ARecordedHouse.Area("stue")],
			[
				ARecordedHouse.Heater("switch.stue", "stue"),
				new RecordedEntity(Motion, "stue", [], ARecordedHouse.Theirs) { DeviceClass = "motion" }
			]);

		AHouseUnderTest house = (AHouseUnderTest)recorded.Context;
		house.Holds(SelectorOn("Midlertidig borte"), MotionSensor("off"));

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue" });
		document.Global.HouseMode = new HouseModeConfig
		{
			Entity = Selector,
			Options =
			[
				new HouseModeOptionConfig { Value = "Tilstede", Kind = ModeKind.Normal },
				new HouseModeOptionConfig
				{
					Value = "Midlertidig borte",
					Kind = ModeKind.TemporarilyAway,
					ResetOnPresence = true,
					ResetPresenceGraceMinutes = 0
				}
			]
		};

		HistoricalScheduler scheduler = new(DateTimeOffset.UtcNow);

		using TheHouseMode mode = new(
			() => house,
			recorded,
			recorded,
			() => document,
			scheduler,
			defaultGate: null,
			NullLoggerFactory.Instance,
			() => new SunTimes(null, null),
			lastPeriod: null,
			TimeZoneInfo.Utc);

		mode.Now();
		house.Calls.Clear();

		house.Reports(MotionSensor("on"));
		scheduler.AdvanceBy(TimeSpan.FromSeconds(5));

		ModelCall written = Assert.Single(house.Calls, call => call.Service == "select_option");
		Assert.Contains("Tilstede", JsonSerializer.Serialize(written.Data), StringComparison.Ordinal);
	}

	[Fact]
	public void A_quiet_house_on_Away_is_not_switched_to_another_mode_with_a_no_movement_span()
	{
		ARecordedHouse recorded = new(
			[ARecordedHouse.Area("stue")],
			[
				ARecordedHouse.Heater("switch.stue", "stue"),
				new RecordedEntity(Motion, "stue", [], ARecordedHouse.Theirs) { DeviceClass = "motion" }
			]);

		AHouseUnderTest house = (AHouseUnderTest)recorded.Context;
		house.Holds(SelectorOn("Borte"), MotionSensor("off"));

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue" });
		document.Global.HouseMode = new HouseModeConfig
		{
			Entity = Selector,
			Options =
			[
				new HouseModeOptionConfig { Value = "Tilstede", Kind = ModeKind.Normal },
				new HouseModeOptionConfig { Value = "Borte", Kind = ModeKind.Away },
				new HouseModeOptionConfig
				{
					Value = "Midlertidig borte",
					Kind = ModeKind.TemporarilyAway,
					ActivateAfterNoMotionMinutes = 60
				}
			]
		};

		HistoricalScheduler scheduler = new(DateTimeOffset.UtcNow);

		using TheHouseMode mode = new(
			() => house,
			recorded,
			recorded,
			() => document,
			scheduler,
			defaultGate: null,
			NullLoggerFactory.Instance,
			() => new SunTimes(null, null),
			lastPeriod: null,
			TimeZoneInfo.Utc);

		mode.Now();
		house.Calls.Clear();

		scheduler.AdvanceBy(TimeSpan.FromMinutes(61));

		Assert.DoesNotContain(house.Calls, call => call.Service == "select_option");
	}

	[Fact]
	public void A_sensor_unavailable_when_the_house_mode_starts_is_still_watched()
	{
		(AHouseUnderTest house, HistoricalScheduler scheduler, TheHouseMode mode) = Started(
			"Midlertidig borte",
			"unavailable",
			new HouseModeOptionConfig
			{
				Value = "Midlertidig borte",
				Kind = ModeKind.TemporarilyAway,
				ResetOnPresence = true,
				ResetPresenceGraceMinutes = 0
			});

		using (mode)
		{
			house.Reports(MotionSensor("on"));
			scheduler.AdvanceBy(TimeSpan.FromSeconds(5));

			ModelCall written = Assert.Single(house.Calls, call => call.Service == "select_option");
			Assert.Contains("Tilstede", JsonSerializer.Serialize(written.Data), StringComparison.Ordinal);
		}
	}

	[Fact]
	public void Every_sensor_unavailable_counts_no_quiet_time()
	{
		(AHouseUnderTest house, HistoricalScheduler scheduler, TheHouseMode mode) = Started(
			"Tilstede",
			"unavailable",
			new HouseModeOptionConfig
			{
				Value = "Midlertidig borte",
				Kind = ModeKind.TemporarilyAway,
				ActivateAfterNoMotionMinutes = 60
			});

		using (mode)
		{
			scheduler.AdvanceBy(TimeSpan.FromMinutes(61));

			Assert.DoesNotContain(house.Calls, call => call.Service == "select_option");
		}
	}

	private static (AHouseUnderTest House, HistoricalScheduler Scheduler, TheHouseMode Mode) Started(
		string selected,
		string motion,
		HouseModeOptionConfig rule)
	{
		ARecordedHouse recorded = new(
			[ARecordedHouse.Area("stue")],
			[
				ARecordedHouse.Heater("switch.stue", "stue"),
				new RecordedEntity(Motion, "stue", [], ARecordedHouse.Theirs) { DeviceClass = "motion" }
			]);

		AHouseUnderTest house = (AHouseUnderTest)recorded.Context;
		house.Holds(SelectorOn(selected), MotionSensor(motion));

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue" });
		document.Global.HouseMode = new HouseModeConfig
		{
			Entity = Selector,
			Options = [new HouseModeOptionConfig { Value = "Tilstede", Kind = ModeKind.Normal }, rule]
		};

		HistoricalScheduler scheduler = new(DateTimeOffset.UtcNow);

		TheHouseMode mode = new(
			() => house,
			recorded,
			recorded,
			() => document,
			scheduler,
			defaultGate: null,
			NullLoggerFactory.Instance,
			() => new SunTimes(null, null),
			lastPeriod: null,
			TimeZoneInfo.Utc);

		mode.Now();
		house.Calls.Clear();

		return (house, scheduler, mode);
	}

	private static EntityState SelectorOn(string option) =>
		CoreUnderTest.State(Selector, option, """{ "options": ["Tilstede", "Borte", "Midlertidig borte"] }""");

	private static EntityState MotionSensor(string state) =>
		CoreUnderTest.State(Motion, state, """{ "device_class": "motion" }""");
}
