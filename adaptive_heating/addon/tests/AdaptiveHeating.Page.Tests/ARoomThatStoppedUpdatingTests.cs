using System.Text.Json;

using AdaptiveHeating.AddOn.Driving;
using AdaptiveHeating.Page.Settings;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>A room the integration stopped evaluating looks like a healthy idle one unless the page says so.</summary>
public sealed class ARoomThatStoppedUpdatingTests
{
	private static readonly DateTimeOffset Morning = new(2026, 9, 25, 7, 0, 0, TimeSpan.Zero);

	[Theory]
	[InlineData("\"2026-09-25T06:41:30+00:00\"", true)]
	[InlineData("null", false)]
	public async Task The_last_evaluation_the_card_names_reaches_the_page(string published, bool told)
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(
			house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Borte", Morning)]);
		InMemorySettingsStore store = new(ACabin.WithOneRoom());
		DrivesTheRooms driver = ADrivenCabin.Over(
			open, store, new AReporter().Reports, houseMode: TheRoomsFollowTheHouseModeTests.Cabin(), startsAt: Morning).Driver;

		await driver.RunAsync(
			JsonSerializer.Deserialize<List<EntityState>>($$"""
				[{
					"entity_id": "{{ACabin.Thermostat}}", "state": "heat",
					"attributes": {
						"room_id": "{{ACabin.RoomId}}", "area_id": "{{ACabin.RoomId}}", "integration_version": "0.6.19",
						"temperature": 20, "current_temperature": 19, "hvac_action": "idle",
						"not_evaluated_since": {{published}}
					}
				}]
				""")!,
			Morning,
			CancellationToken.None);

		DateTimeOffset? since = store.Read().VerdictFor(ACabin.RoomId)!.NotEvaluatedSince;

		Assert.Equal(told ? new DateTimeOffset(2026, 9, 25, 6, 41, 30, TimeSpan.Zero) : null, since);
	}
}
