using Adaptive.Settings;
using Adaptive.UI;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

public sealed class TheHouseModeIsShownTests
{
	[Fact]
	public void An_option_with_no_way_out_is_flagged_and_one_with_a_movement_reset_is_not()
	{
		HouseModeOptionConfig onTheWay = new() { Value = "På vei", Kind = ModeKind.OnTheWay };
		HouseModeConfig mode = new()
		{
			Entity = "input_select.tilstedestatus",
			Options = [new HouseModeOptionConfig { Value = "Tilstede", Kind = ModeKind.Normal }, onTheWay]
		};

		Assert.True(HouseModeStuck.NothingMovesIt(mode, [], "På vei", motionSensors: 3));
		Assert.False(HouseModeStuck.NothingMovesIt(mode, [], "Tilstede", motionSensors: 3));

		onTheWay.ResetOnPresence = true;

		Assert.False(HouseModeStuck.NothingMovesIt(mode, [], "På vei", motionSensors: 3));
		Assert.True(HouseModeStuck.NothingMovesIt(mode, [], "På vei", motionSensors: 0));
	}
}
