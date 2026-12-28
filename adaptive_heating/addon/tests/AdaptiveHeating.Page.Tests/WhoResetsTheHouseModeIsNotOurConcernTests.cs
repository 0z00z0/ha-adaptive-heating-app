using Adaptive.Settings;

using AdaptiveLighting.Configuration;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>Where Home Assistant decides the house mode, whatever moves the dropdown also ends the modes.</summary>
public sealed class WhoResetsTheHouseModeIsNotOurConcernTests
{
	[Theory]
	[InlineData(HouseModeAuthority.HomeAssistant, false)]
	[InlineData(HouseModeAuthority.AdaptiveLighting, true)]
	public void A_reset_and_a_missing_reset_are_told_only_where_the_app_decides(HouseModeAuthority authority, bool told)
	{
		IReadOnlyList<string> warnings = WarningsUnder(authority);

		Assert.Equal(told, warnings.Contains("House mode 'Guests' is Guest and has no reset, so it stays on until somebody changes it."));
		Assert.Equal(told, warnings.Any(warning => warning.Contains("sensor.not_presence", StringComparison.Ordinal)));
		Assert.DoesNotContain(warnings, warning => warning.Contains("reset trigger", StringComparison.Ordinal));
	}

	[Fact]
	public void The_rules_home_assistant_stands_down_are_still_told()
	{
		Assert.Contains(
			"Home Assistant decides the house mode, so Adaptive Heating does not turn on 'Away' after a time without movement.",
			WarningsUnder(HouseModeAuthority.HomeAssistant));
	}

	private static List<string> WarningsUnder(HouseModeAuthority authority)
	{
		HeatingConfig document = ARecordedHouse.Document();
		document.Global.HouseMode = new HouseModeConfig
		{
			Entity = "input_select.house_mode",
			Authority = authority,
			Options =
			[
				new HouseModeOptionConfig { Value = "Home", Kind = ModeKind.Normal },
				new HouseModeOptionConfig
				{
					Value = "Away",
					Kind = ModeKind.Away,
					ResetOnPresence = true,
					ResetPresenceSensors = ["sensor.not_presence"],
					ActivateAfterNoMotionMinutes = 60
				},
				new HouseModeOptionConfig { Value = "Guests", Kind = ModeKind.Guest }
			]
		};

		return [.. ConfigValidator.Validate(document, ValidationContext.None).Warnings];
	}
}
