using System.Globalization;
using System.Text.Json;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Driving;
using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.AddOn.Settings;
using AdaptiveHeating.Page.Presentation;
using AdaptiveHeating.Page.Settings;

using AdaptiveLighting.Abstractions;
using AdaptiveLighting.Engine;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The room page's slider: the app's own command is not a hand change, so the pick has to start the hold itself.</summary>
public sealed class TheRoomPageSliderTests
{
	private static readonly DateTimeOffset Morning = ACabin.Typed.AddHours(1);

	[Fact]
	public async Task A_pick_is_commanded_once_and_held_as_manual_for_the_rooms_hold()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", Morning)]);
		Published events = new();
		ManualSetPoints picks = new();
		DrivesTheRooms driver = ADrivenCabin.Over(
			open,
			new InMemorySettingsStore(ACabin.WithOneRoom(away: 4, home: 20)),
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			houseMode: TheRoomsFollowTheHouseModeTests.Cabin(),
			startsAt: Morning,
			publisher: events,
			picked: picks,
			rooms: new AreaConfig { AreaId = ACabin.RoomId, OverrideDurationMinutes = 90 }).Driver;

		await driver.RunAsync(States(Thermostat(20.0)), Morning, CancellationToken.None);
		picks.Pick(ACabin.RoomId, 23.5);
		await driver.RunAsync(States(Thermostat(20.0)), Morning.AddMinutes(1), CancellationToken.None);
		await driver.RunAsync(States(Thermostat(23.5, Morning.AddMinutes(1).AddSeconds(2))), Morning.AddMinutes(2), CancellationToken.None);

		SentCall called = Assert.Single(open.Core.Calls, call => call.Action.EndsWith(HeatingActions.SetTemperature, StringComparison.Ordinal));
		Assert.Contains("\"temperature\":23.5", called.Json, StringComparison.Ordinal);

		AreaSnapshot held = events.Seen[^1];
		Assert.Equal(AreaState.OverriddenOn, held.State);
		Assert.Equal(Morning.AddMinutes(1).AddMinutes(90), held.NextChangeAt);
	}

	[Theory]
	[InlineData(120, "Holds for 2 hours")]
	[InlineData(90, "Holds for 1 hour 30 minutes")]
	[InlineData(45, "Holds for 45 minutes")]
	public void The_hold_text_names_the_configured_hold(int minutes, string words) =>
		Assert.Equal(words, ManualHold.Words(minutes));

	private sealed class Published : IStatePublisher
	{
		public List<AreaSnapshot> Seen { get; } = [];

		public void Publish(AreaSnapshot snapshot) => Seen.Add(snapshot);
	}

	private static List<EntityState> States(params string[] entities) =>
		JsonSerializer.Deserialize<List<EntityState>>($"[{string.Join(",", entities)}]")!;

	private static string Thermostat(double target, DateTimeOffset? setAt = null) =>
		$$"""
		{
			"entity_id": "{{ACabin.Thermostat}}",
			"state": "heat",
			"attributes": {
				"room_id": "{{ACabin.RoomId}}", "area_id": "{{ACabin.RoomId}}",
				"integration_version": "0.1.0",
				"temperature": {{target.ToString(CultureInfo.InvariantCulture)}},
				"current_temperature": 19.0,
				"hvac_action": "idle",
				"target_set_at": "{{(setAt ?? new DateTimeOffset(2026, 9, 23, 8, 0, 0, TimeSpan.Zero)).ToString("O", CultureInfo.InvariantCulture)}}"
			},
			"context": { "id": "01JAPP", "parent_id": null, "user_id": null }
		}
		""";
}
