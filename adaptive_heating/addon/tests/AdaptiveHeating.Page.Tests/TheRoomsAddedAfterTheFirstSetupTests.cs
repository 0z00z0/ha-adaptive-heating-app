using Adaptive.Engine;
using Adaptive.Settings;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>An Area that gets a labelled heater after the first setup becomes a room, switched off, with its own away and boost.</summary>
public sealed class TheRoomsAddedAfterTheFirstSetupTests
{
	[Fact]
	public void A_new_Area_the_integration_has_a_room_in_is_added_switched_off_with_its_own_away_and_boost()
	{
		AHostedDocument document = SetUpWithTheLivingRoom();

		Assert.Equal(["bad"], Scanner(document).ScanIfNeeded(2, House(), House().Resolver(), null, ["bad"]));

		AreaConfig added = Assert.Single(document.Host.Store.Load().Areas, area => area.AreaId == "bad");
		Assert.Equal((false, 5.0, 25.0), (added.Enabled, added.AwayTemperature, added.BoostTemperature));
	}

	[Fact]
	public void The_rooms_a_person_set_up_and_the_first_setup_are_left_as_they_were()
	{
		AHostedDocument document = SetUpWithTheLivingRoom();

		Assert.NotEmpty(Scanner(document).ScanIfNeeded(2, House(), House().Resolver(), null, ["bad"]));

		HeatingConfig written = document.Host.Store.Load();
		AreaConfig stue = Assert.Single(written.Areas, area => area.AreaId == "stue");

		Assert.Equal((true, 15.0), (stue.Enabled, stue.AwayTemperature));
		Assert.Empty(written.Periods);
		Assert.Empty(written.Global.Persons);
	}

	[Fact]
	public void A_room_removed_in_the_app_is_not_added_again()
	{
		AHostedDocument document = SetUpWithTheLivingRoom();
		AreaDiscoveryScheduler scanning = Scanner(document);

		Assert.NotEmpty(scanning.ScanIfNeeded(2, House(), House().Resolver(), null, ["bad"]));

		RoomWriteResult removed = RoomWrite.Save(document.Host, RoomWrite.Open(document.Host.Store.Load(), "bad"), null);
		Assert.True(removed.Result.Written);

		Assert.Empty(scanning.ScanIfNeeded(3, House(), House().Resolver(), null, ["bad"]));
		Assert.DoesNotContain(document.Host.Store.Load().Areas, area => area.AreaId == "bad");
	}

	/// <summary>A first setup done, holding the living room switched on with a temperature a person typed.</summary>
	private static AHostedDocument SetUpWithTheLivingRoom()
	{
		HeatingConfig config = ARecordedHouse.Document();
		config.Global.ForecastEntity = AHostedDocument.Forecast;
		config.Global.AreasAutoDiscovered = true;
		config.Areas.Add(new AreaConfig { AreaId = "stue", Enabled = true, AwayTemperature = 15.0 });

		AHostedDocument document = AHostedDocument.Holding(HeatingConfigDocument.Serialize(config));
		document.Host.Reload();

		return document;
	}

	private static ARecordedHouse House() =>
		new(
			[ARecordedHouse.Area("stue"), ARecordedHouse.Area("bad")],
			[ARecordedHouse.Heater("switch.stue", "stue"), ARecordedHouse.Heater("climate.bad", "bad")]);

	private static AreaDiscoveryScheduler Scanner(AHostedDocument document) =>
		new(document.Host, NullLogger<AreaDiscoveryScheduler>.Instance);
}
