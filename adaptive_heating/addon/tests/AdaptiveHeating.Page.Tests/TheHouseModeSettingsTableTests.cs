using System.Reactive.Concurrency;
using System.Text.RegularExpressions;

using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.AddOn.Driving;
using AdaptiveHeating.Core;

using AdaptiveLighting.Engine;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>One table of house-mode kind against setting: the editor shows it, the first setup writes it, the engine runs it.</summary>
public sealed class TheHouseModeSettingsTableTests
{
	private const string Selector = "input_select.tilstedestatus";
	private const string Motion = "binary_sensor.stue_bevegelse";

	private static readonly ModeKind[] Kinds =
		[ModeKind.Sleep, ModeKind.Away, ModeKind.Boost, ModeKind.PlannedToArrive, ModeKind.OnTheWay, ModeKind.TemporarilyAway, ModeKind.Guest];

	[Fact]
	public void The_table_is_the_owners()
	{
		// No movement switch, period reset, movement reset: the owner's decision, 2026-11-22.
		Assert.Equal(new ModeKindSettings(false, true, false), HouseModeSettings.For(ModeKind.Sleep));
		Assert.Equal(new ModeKindSettings(true, false, true), HouseModeSettings.For(ModeKind.Away));
		Assert.Equal(new ModeKindSettings(false, true, false), HouseModeSettings.For(ModeKind.Boost));
		Assert.Equal(new ModeKindSettings(false, false, true), HouseModeSettings.For(ModeKind.PlannedToArrive));
		Assert.Equal(new ModeKindSettings(false, false, true), HouseModeSettings.For(ModeKind.OnTheWay));
		Assert.Equal(new ModeKindSettings(true, false, true), HouseModeSettings.For(ModeKind.TemporarilyAway));
		Assert.Equal(new ModeKindSettings(false, true, false), HouseModeSettings.For(ModeKind.Guest));
	}

	[Fact]
	public async Task The_editor_shows_what_the_table_shows_and_nothing_else()
	{
		// Every setting stored on every option, so only the table can decide what is drawn.
		HouseModeConfig mode = new()
		{
			Entity = Selector,
			Options =
			[
				new HouseModeOptionConfig { Value = "Normal", Kind = ModeKind.Normal },
				.. Kinds.Select(kind => new HouseModeOptionConfig
				{
					Value = kind.ToString(),
					Kind = kind,
					ActivateAfterNoMotionMinutes = 60,
					ResetOnPeriodStartId = "period_001",
					ResetOnPresence = true
				})
			]
		};

		string html = await Rendered(mode);

		foreach (ModeKind kind in Kinds)
		{
			string fold = Regex.Match(html, $"<details[^>]*>\\s*<summary[^>]*>\\s*<span class=\"housemode-summary-value\">{kind}</span>.*?</details>", RegexOptions.Singleline).Value;
			Assert.NotEmpty(fold);

			ModeKindSettings drawn = new(
				fold.Contains("data-setting=\"no-movement\"", StringComparison.Ordinal),
				fold.Contains("data-setting=\"period-reset\"", StringComparison.Ordinal),
				fold.Contains("data-setting=\"movement-reset\"", StringComparison.Ordinal));

			Assert.Equal(HouseModeSettings.For(kind), drawn);
		}
	}

	[Fact]
	public void The_engine_ignores_a_movement_reset_the_table_hides()
	{
		Assert.False(MovementResets(ModeKind.Sleep));

		// The control: the same stored reset on a kind that shows it fires.
		Assert.True(MovementResets(ModeKind.TemporarilyAway));
	}

	[Theory]
	[InlineData(MovementReset.Never, false, 0)]
	[InlineData(MovementReset.AnySensor, true, 0)]
	[InlineData(MovementReset.SpecificSensor, true, 1)]
	public void Each_movement_reset_choice_survives_the_stored_file(MovementReset choice, bool storedOn, int storedSensors)
	{
		HouseModeOptionConfig option = new() { Value = "Borte", Kind = ModeKind.Away, ResetPresenceSensors = [Motion] };
		HouseModeSettings.SetMovementReset(option, choice);

		HeatingConfig config = ARecordedHouse.Document();
		config.Global.HouseMode = new HouseModeConfig
		{
			Entity = Selector,
			Options = [new HouseModeOptionConfig { Value = "Hjemme", Kind = ModeKind.Normal }, option]
		};

		HouseModeOptionConfig read = HeatingConfigDocument.Deserialize(HeatingConfigDocument.Serialize(config)).Config
			.Global.HouseMode!.OptionFor("Borte")!;

		Assert.Equal(storedOn, read.ResetOnPresence);
		Assert.Equal(storedSensors, read.ResetPresenceSensors.Count);
		Assert.Equal(choice, HouseModeSettings.MovementResetOf(read));
	}

	private static async Task<string> Rendered(HouseModeConfig mode)
	{
		await using ServiceProvider services = new ServiceCollection().AddLogging().BuildServiceProvider();
		await using HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());

		return await renderer.Dispatcher.InvokeAsync(async () =>
		{
			HtmlRootComponent root = await renderer.RenderComponentAsync<HouseModeOptions>(ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(HouseModeOptions.HouseMode)] = mode,
				[nameof(HouseModeOptions.LiveOptions)] = (IReadOnlyList<string>)[.. mode.Options.Select(option => option.Value)],
				[nameof(HouseModeOptions.Periods)] = (IReadOnlyList<TimePeriodConfig>)[new TimePeriodConfig { Id = "period_001", Name = "Morning" }]
			}));

			return root.ToHtmlString();
		});
	}

	private static bool MovementResets(ModeKind kind)
	{
		ARecordedHouse recorded = new(
			[ARecordedHouse.Area("stue")],
			[
				ARecordedHouse.Heater("switch.stue", "stue"),
				new RecordedEntity(Motion, "stue", [], ARecordedHouse.Theirs) { DeviceClass = "motion" }
			]);

		AHouseUnderTest house = (AHouseUnderTest)recorded.Context;
		house.Holds(
			CoreUnderTest.State(Selector, "Borte", """{ "options": ["Hjemme", "Borte"] }"""),
			CoreUnderTest.State(Motion, "off", """{ "device_class": "motion" }"""));

		HeatingConfig document = ARecordedHouse.Document();
		document.Areas.Add(new AreaConfig { AreaId = "stue" });
		document.Global.HouseMode = new HouseModeConfig
		{
			Entity = Selector,
			Options =
			[
				new HouseModeOptionConfig { Value = "Hjemme", Kind = ModeKind.Normal },
				new HouseModeOptionConfig { Value = "Borte", Kind = kind, ResetOnPresence = true, ResetPresenceGraceMinutes = 0 }
			]
		};

		HistoricalScheduler scheduler = new(DateTimeOffset.UtcNow);

		using TheHouseMode mode = new(
			() => house,
			recorded,
			recorded,
			() => document,
			scheduler,
			defaultGate: null,
			NullLoggerFactory.Instance,
			() => new SunTimes(null, null),
			lastPeriod: null,
			TimeZoneInfo.Utc);

		mode.Now();
		house.Calls.Clear();

		house.Reports(CoreUnderTest.State(Motion, "on", """{ "device_class": "motion" }"""));
		scheduler.AdvanceBy(TimeSpan.FromSeconds(5));

		return house.Calls.Any(call => call.Service == "select_option");
	}
}
