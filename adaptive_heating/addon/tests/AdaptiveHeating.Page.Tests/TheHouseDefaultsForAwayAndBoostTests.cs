using System.Reactive.Concurrency;
using System.Text.Json;

using Adaptive.Engine;
using Adaptive.Settings;

using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using AdaptiveLighting.Web.Presentation;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The house's Away and Boost reach every room that sets none, Away never runs below frost, and Boost ends by itself.</summary>
public sealed class TheHouseDefaultsForAwayAndBoostTests
{
	private const string HouseMode = "input_select.house_mode";

	private static readonly DateTimeOffset Chosen = new(2026, 11, 22, 16, 0, 0, TimeSpan.Zero);

	[Fact]
	public void A_room_with_no_away_or_boost_of_its_own_runs_the_houses_and_a_room_with_its_own_keeps_it()
	{
		HeatingConfig document = new() { Defaults = { AwayTemperature = 6, BoostTemperature = 24, FrostTemperature = 5 } };
		document.Areas.Add(new AreaConfig { AreaId = "own", AwayTemperature = 12, BoostTemperature = 23 });
		document.Areas.Add(new AreaConfig { AreaId = "inherits" });

		Dictionary<string, IReadOnlyDictionary<HeatingMode, Stamped<double>>> rooms = Composed(document);

		Assert.Equal(6, rooms["inherits"][HeatingMode.Away].Value);
		Assert.Equal(24, rooms["inherits"][HeatingMode.Boost].Value);
		Assert.Equal(12, rooms["own"][HeatingMode.Away].Value);
		Assert.Equal(23, rooms["own"][HeatingMode.Boost].Value);
	}

	// The room's own frost limit counts, own Away or inherited; with no limit Away is what was set.
	[Theory]
	[InlineData(5.0, null, 8.0, true, 8.0)]
	[InlineData(5.0, 4.0, 9.0, true, 9.0)]
	[InlineData(5.0, null, 8.0, false, 5.0)]
	public void Away_never_runs_below_the_frost_temperature(double houseAway, double? roomAway, double frost, bool limit, double expected)
	{
		HeatingConfig document = new() { Defaults = { AwayTemperature = houseAway } };
		document.Areas.Add(new AreaConfig { AreaId = "room", AwayTemperature = roomAway, FrostTemperature = frost, FrostProtection = limit });

		Assert.Equal(expected, Composed(document)["room"][HeatingMode.Away].Value);
	}

	// Started after the end, which is a restart: the end comes from the select's own last change, not from memory.
	[Theory]
	[InlineData(30, 29, false)]
	[InlineData(30, 31, true)]
	[InlineData(90, 0, true)]
	public void A_house_boost_returns_to_normal_once_it_has_run_its_length(int startedAfter, int watched, bool ended)
	{
		AHouseUnderTest house = new(SelectorOn("Boost", Chosen));
		HistoricalScheduler scheduler = new(Chosen.AddMinutes(startedAfter));

		using ModeMonitor monitor = new(
			house,
			new GlobalConfig
			{
				BoostMinutes = 60,
				HouseMode = new HouseModeConfig
				{
					Entity = HouseMode,
					Options =
					[
						new HouseModeOptionConfig { Id = "Hjemme", Value = "Hjemme", Kind = ModeKind.Normal },
						new HouseModeOptionConfig { Id = "Boost", Value = "Boost", Kind = ModeKind.Boost }
					]
				}
			},
			NullLogger.Instance,
			scheduler,
			[new TimePeriodConfig { Id = "period_001", Name = "Morning", Start = "06:00" }],
			() => new SunTimes(null, null),
			areaMotionSensors: [],
			zone: TimeZoneInfo.Utc);

		monitor.Start();
		scheduler.AdvanceBy(TimeSpan.FromMinutes(watched) + TimeSpan.FromSeconds(1));

		Assert.Equal(ended ? ["Hjemme"] : [], OptionsWritten(house));
		DateTimeOffset? endsAt = ended ? null : Chosen.AddMinutes(60);
		Assert.Equal(endsAt, monitor.BoostEndsAt);
	}

	// The House modes tab states the length the engine keeps, and promises no end where it cannot write Normal back.
	[Theory]
	[InlineData(false, 60, "holds every room at its boost temperature for 1 hour.")]
	[InlineData(false, 90, "holds every room at its boost temperature for 1 hour 30 minutes.")]
	[InlineData(true, 60, "holds every room at its boost temperature until the house mode is changed.")]
	public void The_boost_sentence_says_how_long_it_lasts_only_where_the_engine_ends_it(bool homeAssistantDecides, int minutes, string expected)
	{
		HouseModeConfig houseMode = new()
		{
			Entity = HouseMode,
			Authority = homeAssistantDecides ? HouseModeAuthority.HomeAssistant : HouseModeAuthority.AdaptiveLighting,
			Options =
			[
				new HouseModeOptionConfig { Id = "Hjemme", Value = "Hjemme", Kind = ModeKind.Normal },
				new HouseModeOptionConfig { Id = "Boost", Value = "Boost", Kind = ModeKind.Boost }
			]
		};

		ModeLine boost = HouseSentences.Modes(houseMode, [], minutes).Single(line => line.Kind == ModeKind.Boost);

		Assert.Equal(expected, Assert.Single(boost.Sentences).PlainText);
	}

	private static Dictionary<string, IReadOnlyDictionary<HeatingMode, Stamped<double>>> Composed(HeatingConfig document)
	{
		HeatingDocument held = ACabin.WithOneRoom() with
		{
			Rooms =
			[
				.. document.Areas.Select(area => ACabin.WithOneRoom().Rooms[0] with
				{
					Id = area.AreaId!,
					AreaId = area.AreaId,
					ModeTemperatures = new Dictionary<HeatingMode, Stamped<double>>()
				})
			]
		};

		return RoomTemperatures.Compose(held, document, null, null, null)
			.Rooms.ToDictionary(room => room.Id, room => room.ModeTemperatures, StringComparer.Ordinal);
	}

	private static NetDaemon.HassModel.Entities.EntityState SelectorOn(string option, DateTimeOffset changed) =>
		JsonSerializer.Deserialize<NetDaemon.HassModel.Entities.EntityState>(
			$$"""
			{
				"entity_id": "{{HouseMode}}",
				"state": "{{option}}",
				"attributes": { "options": ["Hjemme", "Boost"] },
				"last_changed": "{{changed.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}}"
			}
			""")!;

	private static string[] OptionsWritten(AHouseUnderTest house) =>
	[
		.. house.Calls
			.Where(call => call.Service == "select_option" && call.Target?.EntityIds?.Contains(HouseMode) == true)
			.Select(call => JsonSerializer.SerializeToElement(call.Data).GetProperty("option").GetString()!)
			.Distinct()
	];
}
