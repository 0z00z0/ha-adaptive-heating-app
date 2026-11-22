using Adaptive.Settings;
using Adaptive.UI;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

public sealed class TheHouseModeDriftTests
{
	[Fact]
	public void An_offered_option_left_as_plain_Normal_is_no_drift_and_a_stranded_row_is()
	{
		HouseModeConfig mode = new()
		{
			Entity = "input_select.tilstedestatus",
			Options = [new HouseModeOptionConfig { Value = "Tilstede", Kind = ModeKind.Normal }]
		};

		Assert.True(HouseModeSync.Compare(mode, ["Tilstede", "Planlagt"]).Matches);

		mode.Options.Add(new HouseModeOptionConfig { Value = "Hytta", Kind = ModeKind.Away });

		HouseModeOptionsDiff stranded = HouseModeSync.Compare(mode, ["Tilstede", "Planlagt"]);

		Assert.True(stranded.Differs);
		Assert.Contains("Hytta", HouseModeSync.Drift(stranded), StringComparison.Ordinal);
	}
}
