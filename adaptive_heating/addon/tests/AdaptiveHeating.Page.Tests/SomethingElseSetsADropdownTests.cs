using System.Reactive.Concurrency;
using System.Text.Json;

using Adaptive.Engine;
using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.AddOn.Driving;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>Two writers on one dropdown is a fight nobody sees; a person choosing a mode is not one.</summary>
public sealed class SomethingElseSetsADropdownTests
{
	private const string Period = "input_select.period_with_two_writers";
	private const string Mode = "input_select.mode_with_two_writers";

	private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow;

	// (user, parent) of a change: a person's own, a person's through a script, an automation's, another app's.
	[Theory]
	[InlineData("alex", null, false)]
	[InlineData("alex", "script", true)]
	[InlineData(null, "trigger", true)]
	[InlineData(null, null, true)]
	[InlineData("supervisor", null, true)]
	public void Undoing_the_mode_the_app_just_set_warns_unless_a_person_did_it(string? user, string? parent, bool warns)
	{
		using AHouse house = new();

		house.TheAppSets(Mode, "Night", Start);
		house.Changes(Mode, "Home", Start.AddMinutes(9), user, parent);

		Assert.Equal(warns ? ("Night", "Home") : null, Seen(house.Watching.To(WatchedDropdown.HouseMode)));
		Assert.Null(house.Watching.To(WatchedDropdown.Period));
	}

	[Fact]
	public void An_automation_choosing_a_mode_the_app_did_not_just_set_is_the_houses_own()
	{
		using AHouse house = new();

		house.Changes(Mode, "Away", Start.AddMinutes(-20), null, "trigger");
		Assert.Null(house.Watching.To(WatchedDropdown.HouseMode));

		house.TheAppSets(Mode, "Night", Start);
		house.Changes(Mode, "Home", Start.AddMinutes(11), null, "trigger");
		Assert.Null(house.Watching.To(WatchedDropdown.HouseMode));
	}

	[Fact]
	public void A_period_dropdown_warns_once_the_app_has_to_set_it_back_and_for_a_day()
	{
		using AHouse house = new();

		// Another writer reaches the same period first, and the app has nothing to set back.
		house.Changes(Period, "Evening", Start, null, "trigger");
		house.TheAppSets(Period, "Night", Start.AddHours(6));
		Assert.Null(house.Watching.To(WatchedDropdown.Period));

		house.Changes(Period, "Morning", Start.AddHours(7), null, "trigger");
		Assert.Null(house.Watching.To(WatchedDropdown.Period));
		house.TheAppSets(Period, "Night", Start.AddHours(7).AddSeconds(5));
		Assert.Equal(("Night", "Morning"), Seen(house.Watching.To(WatchedDropdown.Period)));

		house.Clock.AdvanceTo(Start.AddHours(31).AddMinutes(-1));
		Assert.NotNull(house.Watching.To(WatchedDropdown.Period));
		house.Clock.AdvanceTo(Start.AddHours(31));
		Assert.Null(house.Watching.To(WatchedDropdown.Period));
	}

	[Fact]
	public void Nothing_is_said_of_a_dropdown_home_assistant_decides()
	{
		using AHouse house = new(HouseModeAuthority.HomeAssistant, PeriodAuthority.HomeAssistant);

		house.TheAppSets(Mode, "Night", Start);
		house.Changes(Mode, "Home", Start.AddMinutes(1), null, "trigger");
		house.Changes(Period, "Morning", Start.AddMinutes(1), null, "trigger");
		house.TheAppSets(Period, "Night", Start.AddMinutes(1).AddSeconds(5));

		Assert.Null(house.Watching.To(WatchedDropdown.HouseMode));
		Assert.Null(house.Watching.To(WatchedDropdown.Period));
	}

	private static (string From, string To)? Seen(ForeignChange? change) => change is null ? null : (change.From, change.To);

	/// <summary>The rules over a house, with the app's own writes put in where the engine would make them.</summary>
	private sealed class AHouse : IDisposable
	{
		private readonly AHouseUnderTest _house = new(State(Mode, "Home", Start, null, null), State(Period, "Day", Start, null, null));
		private readonly TheHouseMode _rules;

		public AHouse(
			HouseModeAuthority mode = HouseModeAuthority.AdaptiveLighting,
			PeriodAuthority period = PeriodAuthority.AdaptiveLighting)
		{
			ARecordedHouse areas = new([], []);
			HeatingConfig document = new()
			{
				Global = new GlobalConfig
				{
					HouseMode = new HouseModeConfig { Entity = Mode, Authority = mode },
					PeriodSelect = new PeriodSelectConfig { Entity = Period, Authority = period }
				}
			};

			_rules = new TheHouseMode(
				() => _house, areas, areas, () => document, Clock, NullLoggerFactory.Instance,
				() => new SunTimes(null, null), lastPeriod: null, TimeZoneInfo.Utc);
			_rules.Now();
		}

		public HistoricalScheduler Clock { get; } = new(Start);

		public IForeignChanges Watching => _rules;

		public void TheAppSets(string select, string option, DateTimeOffset at)
		{
			SelectWrites.Record(select, option, at);
			Changes(select, option, at, "supervisor", null);
		}

		public void Changes(string select, string option, DateTimeOffset at, string? user, string? parent)
		{
			if (at > Clock.Now)
				Clock.AdvanceTo(at);

			_house.Reports(State(select, option, at, user, parent));
		}

		public void Dispose() => _rules.Dispose();

		private static EntityState State(string select, string option, DateTimeOffset at, string? user, string? parent) =>
			JsonSerializer.Deserialize<EntityState>(JsonSerializer.Serialize(new
			{
				entity_id = select,
				state = option,
				last_changed = at.UtcDateTime,
				last_updated = at.UtcDateTime,
				attributes = new { },
				context = new { id = Guid.NewGuid().ToString("N"), parent_id = parent, user_id = user }
			}))!;
	}
}
