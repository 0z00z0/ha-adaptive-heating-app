using System.Globalization;
using System.Text.Json;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Driving;
using AdaptiveHeating.AddOn.Settings;
using AdaptiveHeating.Page.Settings;

using AdaptiveLighting.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>A room that throws costs that room one pass; the pass ends, the room keeps its place, the next pass drives it.</summary>
public sealed class AnExceptionCostsOnePassTests
{
	private static readonly DateTimeOffset Morning = ACabin.Typed.AddHours(1);

	[Fact]
	public async Task A_room_that_throws_once_is_kept_and_driven_on_the_next_pass()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(house: [TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", Morning)]);
		ThrowsOnce events = new();
		InMemorySettingsStore store = new(ACabin.WithOneRoom(away: 4, home: 20));
		DrivesTheRooms driver = ADrivenCabin.Over(
			open,
			store,
			new AReporter().Reports,
			outdoor: OutdoorChoice.Nothing,
			houseMode: TheRoomsFollowTheHouseModeTests.Cabin(),
			startsAt: Morning,
			publisher: events,
			rooms: new AreaConfig { AreaId = ACabin.RoomId }).Driver;

		await driver.RunAsync(States(Thermostat(20.0)), Morning, CancellationToken.None);
		await driver.RunAsync(States(Thermostat(22.0, Morning.AddMinutes(1))), Morning.AddMinutes(1), CancellationToken.None);

		Assert.Single(events.Seen);
		Assert.Single(store.Read().Rooms);
	}

	private sealed class ThrowsOnce : IStatePublisher
	{
		private bool _thrown;

		public List<AreaSnapshot> Seen { get; } = [];

		public void Publish(AreaSnapshot snapshot)
		{
			if (!_thrown)
			{
				_thrown = true;
				throw new InvalidOperationException("A one-off fault.");
			}

			Seen.Add(snapshot);
		}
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
			"context": { "id": "01JCHANGE", "parent_id": null, "user_id": null }
		}
		""";
}
