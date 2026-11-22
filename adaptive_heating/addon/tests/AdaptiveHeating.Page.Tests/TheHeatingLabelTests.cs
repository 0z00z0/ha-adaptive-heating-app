using Adaptive.Settings;

using AdaptiveHeating.AddOn.Integration;

using AdaptiveLighting.Configuration;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The heating label is a label id. Its name is free text and finds nothing.</summary>
public sealed class TheHeatingLabelTests
{
	// The cabin's registry: the label the heaters carry has the id heat and the name heating.
	private static readonly RegistryLabel Heat = new("heat", "heating");

	[Fact]
	public void A_stored_name_matches_nothing_and_is_reported_while_the_id_matches()
	{
		Assert.False(AreaEntityResolver.Carries([Heat], "heating"));
		Assert.True(AreaEntityResolver.Carries([Heat], "heat"));

		(string setting, string value) = Assert.Single(LabelTranslation.NotIds(new GlobalConfig { IncludeLabel = "heating" }, [Heat.Id, GlobalConfig.DefaultExcludeLabel]));

		Assert.Equal((nameof(GlobalConfig.IncludeLabel), "heating"), (setting, value));
		Assert.Empty(LabelTranslation.NotIds(new GlobalConfig { IncludeLabel = "heat" }, [Heat.Id, GlobalConfig.DefaultExcludeLabel]));
	}

	[Fact]
	public void A_house_with_no_label_picked_takes_the_integrations_and_a_picked_one_is_never_replaced()
	{
		EntityState[] states = [Thermostat("heat")];

		Assert.Equal("heat", TheIntegrationsLabel.ToTake(new GlobalConfig(), states));
		Assert.Null(TheIntegrationsLabel.ToTake(new GlobalConfig { IncludeLabel = "varme" }, states));
	}

	private static EntityState Thermostat(string label) =>
		CoreUnderTest.State(
			"climate.stue",
			"heat",
			$$"""{ "room_id": "room_001", "area_id": "stue", "integration_version": "0.4.0", "include_label": "{{label}}" }""");
}
