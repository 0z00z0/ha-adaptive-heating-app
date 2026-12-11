using Adaptive.Settings;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>Something Home Assistant does not know warns, with the room it belongs to, and stops nothing.</summary>
public sealed class AMissingEntityWarnsTests
{
	[Fact]
	public void A_room_naming_an_unknown_sensor_or_gate_runs_and_warns_with_its_room()
	{
		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig
		{
			AreaId = "stue",
			TemperatureSensors = ["sensor.gone_temperature"],
			WindowSensor = "binary_sensor.gone_window",
			PowerSensor = "sensor.gone_power",
			PauseWhenOn = ["input_boolean.gone_pause"],
			HoldWhenOn = ["input_boolean.gone_hold"]
		});

		ValidationResult result = ConfigValidator.Validate(document, new ValidationContext
		{
			KnownEntityIds = [],
			KnownAreaIds = ["stue"]
		});

		Assert.Empty(result.AreaErrors);
		Assert.Equal(5, result.AreaWarnings.Count);
		Assert.All(result.AreaWarnings, warning => Assert.Equal("stue", warning.AreaId));
	}

	[Fact]
	public void A_room_switched_off_is_neither_skipped_nor_warned_about()
	{
		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig
		{
			AreaId = "loft",
			Enabled = false,
			Heaters = ["switch.gone"],
			TemperatureSensors = ["sensor.gone_temperature"]
		});

		ValidationResult result = ConfigValidator.Validate(document, new ValidationContext { KnownEntityIds = [], KnownAreaIds = [] });

		Assert.Empty(result.AreaErrors);
		Assert.Empty(result.AreaWarnings);
	}

	[Fact]
	public void An_unknown_person_warns_and_the_document_still_saves()
	{
		HeatingConfig document = ARecordedHouse.Document();
		document.Global.Persons = ["person.gone"];

		ValidationResult result = ConfigValidator.Validate(document, new ValidationContext { KnownEntityIds = [] });

		Assert.True(result.IsValid);
		Assert.Contains(result.Warnings, warning => warning.Contains("person.gone", StringComparison.Ordinal));
	}
}
