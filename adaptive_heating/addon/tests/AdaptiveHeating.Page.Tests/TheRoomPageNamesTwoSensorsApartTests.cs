using AdaptiveLighting.Web.Presentation;

using NetDaemon.HassModel.Entities;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

public sealed class TheRoomPageNamesTwoSensorsApartTests
{
	[Fact]
	public void TwoSensorsApartShowTheirAverageAndANoticeWithTheSpread()
	{
		EntityState thermostat = CoreUnderTest.State("climate.toalett", "heat",
			"""{ "current_temperature": 20.7, "temperature": 21, "reading_rests_on": 2, "sensors_left_out": { "sensor.window": "quiet" }, "sensors_apart": { "sensor.thermometer": 18.8, "sensor.water": 22.6 } }""");

		RoomCard card = RoomCard.From(thermostat, null, DateTimeOffset.UnixEpoch)!;
		IReadOnlyList<SensorWarning> warnings = RoomFacts.SensorWarnings(card, id => id);

		Assert.Equal(20.7, card.Temperature);
		Assert.Contains(warnings, warning => warning.Kind == SensorWarningKind.Quiet);
		SensorWarning apart = Assert.Single(warnings, warning => warning.Kind == SensorWarningKind.Apart);
		Assert.Contains(3.8.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture), apart.Text, StringComparison.Ordinal);
		Assert.Equal(2, apart.Names.Count);
	}

	[Fact]
	public void AHeaterAnotherIntegrationDrivesReachesTheRoomCard()
	{
		EntityState thermostat = CoreUnderTest.State("climate.stue", "heat",
			"""{ "current_temperature": 20.7, "temperature": 21, "driven_elsewhere": ["switch.panel"] }""");

		Assert.Equal(["switch.panel"], RoomCard.From(thermostat, null, DateTimeOffset.UnixEpoch)!.DrivenElsewhere);
	}
}
