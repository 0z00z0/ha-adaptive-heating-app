using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using AdaptiveLighting.Web.Presentation;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The room page's None, Detected or Specific per category, as stored and as the thermostat is told.</summary>
public sealed class ARoomsHeatersAndSensorsTests
{
	[Fact]
	public async Task Each_choice_is_stored_and_reads_back_the_same_after_a_restart()
	{
		string path = Path.Combine(ACabin.ScratchDirectory(), "heating.yaml");
		HeatingConfig document = ARecordedHouse.Document();
		document.Areas = [new AreaConfig { AreaId = ACabin.RoomId, PowerSensor = "sensor.panel_power" }];
		File.WriteAllText(path, HeatingConfigDocument.Serialize(document));

		using (RoomPageModel page = Open(path))
		{
			await page.ChooseSensors(SlotChoice.None);
			await page.ChoosePower(SlotChoice.None);
			await page.ChooseWindow(SlotChoice.Specific);
			await page.SetWindowSensor("binary_sensor.kitchen_window");
			page.Commit();
		}

		AreaConfig stored = Assert.Single(new HeatingConfigStore(path, NullLogger<HeatingConfigStore>.Instance).Load().Areas);

		Assert.Equal([], stored.TemperatureSensors);
		Assert.Equal((null, true), (stored.PowerSensor, stored.NoPowerSensor));
		Assert.Equal("binary_sensor.kitchen_window", stored.WindowSensor);

		using (RoomPageModel page = Open(path))
		{
			Assert.Equal(
				(SlotChoice.Detected, SlotChoice.None, SlotChoice.Specific, SlotChoice.None),
				(page.HeatersChoice, page.SensorsChoice, page.WindowChoice, page.PowerChoice));

			await page.ChooseSensors(SlotChoice.Detected);
			await page.ChoosePower(SlotChoice.Detected);
			page.Commit();
		}

		AreaConfig back = Assert.Single(new HeatingConfigStore(path, NullLogger<HeatingConfigStore>.Instance).Load().Areas);

		Assert.Equal((null, null, null), (back.TemperatureSensors, back.PowerSensor, back.NoPowerSensor));
	}

	[Fact]
	public async Task A_heater_and_a_sensor_left_out_on_the_page_reach_the_thermostat()
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue")],
			[
				ARecordedHouse.Heater("switch.panel", "stue"),
				ARecordedHouse.Heater("switch.oven", "stue"),
				ARecordedHouse.Sensor("sensor.window_sill", "stue"),
				ARecordedHouse.OurThermostat("climate.stue", "stue")
			]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue", ExcludeEntities = ["switch.oven", "sensor.window_sill"] });

		string sent = await SentFor(house, document);

		Assert.Contains("\"left_out\":[\"switch.oven\",\"sensor.window_sill\"]", sent, StringComparison.Ordinal);
		// Detected: the integration's own discovery stands, less what was left out.
		Assert.DoesNotContain("\"heaters\"", sent, StringComparison.Ordinal);
	}

	[Fact]
	public async Task No_power_sensor_beats_a_found_one_and_a_room_with_no_temperature_sensor_says_so()
	{
		ARecordedHouse house = new(
			[ARecordedHouse.Area("stue")],
			[
				ARecordedHouse.Heater("switch.stue", "stue") with { DeviceId = "plug" },
				new RecordedEntity("sensor.plug_power", "stue", [], ARecordedHouse.Theirs) { DeviceId = "plug", DeviceClass = "power" },
				ARecordedHouse.Sensor("sensor.stue", "stue"),
				ARecordedHouse.OurThermostat("climate.stue", "stue")
			]);

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue", NoPowerSensor = true, TemperatureSensors = [] });

		string sent = await SentFor(house, document);

		Assert.DoesNotContain("sensor.plug_power", sent, StringComparison.Ordinal);
		Assert.Contains("\"temperature_sensors\":[]", sent, StringComparison.Ordinal);
		// Present, so the thermostat drops a power sensor it was sent before.
		Assert.Contains("\"left_out\":[]", sent, StringComparison.Ordinal);
	}

	private static async Task<string> SentFor(ARecordedHouse house, HeatingConfig document)
	{
		RoomRegulation room = Assert.Single(RoomsFromTheAreas.Regulation(ACabin.WithOneRoom(), document, house.Resolver()));

		await using AnOpenConnection open = await AnOpenConnection.StartAsync();
		await open.RoomSettings.SendWhatChangedAsync([room], CancellationToken.None);

		return Assert.Single(open.Core.Calls, call => call.Action == "adaptive_heating.set_regulation").Json;
	}

	[Theory]
	[InlineData("climate.panel", null)]
	[InlineData("switch.panel", "Slow")]
	public async Task Slow_is_refused_for_a_room_heated_by_a_thermostat(string heater, string? stored)
	{
		string path = Path.Combine(ACabin.ScratchDirectory(), "heating.yaml");
		HeatingConfig document = ARecordedHouse.Document();
		document.Areas = [new AreaConfig { AreaId = ACabin.RoomId, Heaters = [heater] }];
		File.WriteAllText(path, HeatingConfigDocument.Serialize(document));

		using (RoomPageModel page = Open(path))
		{
			await page.SetRoomType(RoomTypes.Slow);
			page.Commit();
		}

		Assert.Equal(stored, Assert.Single(new HeatingConfigStore(path, NullLogger<HeatingConfigStore>.Instance).Load().Areas).RoomType);
	}

	[Theory]
	[InlineData(true, true, null, true)]
	[InlineData(false, true, null, false)]
	[InlineData(true, false, null, false)]
	[InlineData(true, true, "Slow", false)]
	public async Task Night_setback_is_on_only_where_the_room_can_be_set_back_and_a_room_switched_off_stays_off(
		bool sensed, bool metered, string? type, bool on)
	{
		ARecordedHouse house = new(
			[new RecordedArea(ACabin.RoomId, [])],
			[
				new RecordedEntity("switch.panel", ACabin.RoomId, [], ARecordedHouse.Theirs),
				new RecordedEntity("sensor.air", ACabin.RoomId, [], ARecordedHouse.Theirs) { DeviceClass = "temperature" },
				new RecordedEntity("sensor.panel_power", ACabin.RoomId, [], ARecordedHouse.Theirs) { DeviceClass = "power" }
			]);
		string path = Path.Combine(ACabin.ScratchDirectory(), "heating.yaml");
		HeatingConfig document = ARecordedHouse.Document();
		document.Areas =
		[
			new AreaConfig
			{
				AreaId = ACabin.RoomId,
				Heaters = ["switch.panel"],
				TemperatureSensors = sensed ? ["sensor.air"] : [],
				PowerSensor = metered ? "sensor.panel_power" : null,
				NoPowerSensor = metered ? null : true,
				RoomType = type
			}
		];
		File.WriteAllText(path, HeatingConfigDocument.Serialize(document));

		using (RoomPageModel page = Open(path, house))
		{
			Assert.NotNull(page.Resolved);
			Assert.Equal((on, on), (page.OffersNightSetback, page.NightSetbackOn));

			await page.SetNightSetback(false);
			page.Commit();
		}

		using RoomPageModel again = Open(path, house);
		Assert.False(again.NightSetbackOn);
	}

	private static RoomPageModel Open(string path, ARecordedHouse? house = null)
	{
		HeatingDocumentHost host = new(
			new HeatingConfigStore(path, NullLogger<HeatingConfigStore>.Instance),
			_ => ValidationContext.None,
			() => { },
			NullLogger<HeatingDocumentHost>.Instance);
		host.Reload();

		HaCatalog catalog = new(() => house?.Context, () => null, NullLoggerFactory.Instance, house, house);
		ClockUnderTest clock = new(ACabin.Typed);

		RoomPageModel model = new(
			host,
			catalog,
			new ARecordedHouse([], []),
			new InMemorySettingsStore(
				ACabin.WithOneRoom(),
				RoomTemperatures.FromTheDocument(() => host.Current, catalog, () => null, TimeZoneInfo.Utc, clock)),
			new CertainStamps(clock),
			new NoRoomActivity(),
			TimeZoneInfo.Utc,
			NullLogger.Instance,
			work =>
			{
				work();

				return Task.CompletedTask;
			}) { IsAdministrator = true };

		model.Show(ACabin.RoomId);

		return model;
	}
}
