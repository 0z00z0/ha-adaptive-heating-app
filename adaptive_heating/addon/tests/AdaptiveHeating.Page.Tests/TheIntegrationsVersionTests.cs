using System.Text.Json;

using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.Page.Presentation;
using AdaptiveHeating.Page.Settings;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The page shows the version the integration publishes now, and says what to do when the halves differ.</summary>
public sealed class TheIntegrationsVersionTests
{
	[Fact]
	public void An_updated_integration_shows_its_new_version_though_no_room_changed()
	{
		string path = Path.Combine(ACabin.ScratchDirectory(), "heating.yaml");
		HeatingConfig config = ARecordedHouse.Document();
		config.Areas = [new AreaConfig { AreaId = ACabin.RoomId, Name = "Kitchen" }];
		File.WriteAllText(path, HeatingConfigDocument.Serialize(config));

		HeatingDocumentHost host = new(
			new HeatingConfigStore(path, NullLogger<HeatingConfigStore>.Instance),
			_ => ValidationContext.None,
			() => { },
			NullLogger<HeatingDocumentHost>.Instance);
		host.Reload();

		ARecordedHouse registry = new([ARecordedHouse.Area(ACabin.RoomId)], []);
		InMemorySettingsStore store = new(ACabin.WithOneRoom());

		RoomsFromTheAreas.MergeInto(store, host, [Card("0.3.0")], registry, registry.Resolver());
		Assert.Equal("0.3.0", store.Read().Versions.Integration);

		RoomsFromTheAreas.MergeInto(store, host, [Card("0.5.0")], registry, registry.Resolver());
		Assert.Equal("0.5.0", store.Read().Versions.Integration);

		// A pass while the core restarts reports no card, and the version stays.
		RoomsFromTheAreas.MergeInto(store, host, [], registry, registry.Resolver());
		Assert.Equal("0.5.0", store.Read().Versions.Integration);
	}

	[Theory]
	[InlineData("0.6.0", "0.6.0", IntegrationFit.Matches)]
	[InlineData("0.5.0", "0.6.0", IntegrationFit.Older)]
	[InlineData("0.6.0-preview.9", "0.6.0-preview.10", IntegrationFit.Older)]
	[InlineData("0.6.0", "0.6.0-preview.4", IntegrationFit.Newer)]
	[InlineData(null, "0.6.0", IntegrationFit.NotHeardFrom)]
	public void The_integration_is_measured_against_the_apps_own_number(string? integration, string addOn, IntegrationFit fit) =>
		Assert.Equal(fit, new HalfVersions(addOn, integration, 1).Fit);

	private static EntityState Card(string version) =>
		JsonSerializer.Deserialize<EntityState>(
			$$"""
			{
				"entity_id": "{{ACabin.Thermostat}}",
				"state": "heat",
				"attributes": { "room_id": "{{ACabin.RoomId}}", "area_id": "{{ACabin.RoomId}}", "integration_version": "{{version}}", "vocabulary_version": 2 },
				"context": { "id": "01JCARD", "parent_id": null, "user_id": null }
			}
			""")!;
}
