using AdaptiveLighting.Configuration;

namespace AdaptiveLighting.Web.Presentation;

/// <summary>One house mode as the House tab reads it: its name, its kind, and what it does as a sentence.</summary>
public sealed record ModeLine(string Name, ModeKind Kind, IReadOnlyList<Sentence> Sentences)
{
	/// <summary>What the mode does in a few words; the sentences carry the rest.</summary>
	public string Short { get; init; } = "";
}

/// <summary>The house's own behaviour written as prose: its modes.</summary>
public static class HouseSentences
{
	/// <summary>One sentence per house-mode option: what it does, what turns it on, and what ends it.</summary>
	public static IReadOnlyList<ModeLine> Modes(HouseModeConfig? houseMode, IReadOnlyList<TimePeriodConfig> periods, int boostMinutes)
	{
		ArgumentNullException.ThrowIfNull(periods);

		if (houseMode is not { Options.Count: > 0 })
			return [];

		List<ModeLine> lines = new(houseMode.Options.Count);

		// A Boost ends by the engine writing Normal back, never done where Home Assistant owns the dropdown or no Normal exists.
		int? boostLasts = houseMode.HomeAssistantDecides || houseMode.NormalOption is null ? null : boostMinutes;

		for (int index = 0; index < houseMode.Options.Count; index++)
		{
			HouseModeOptionConfig option = houseMode.Options[index];

			lines.Add(new ModeLine(Name(option), option.Kind, [Mode(option, periods, ReferenceEquals(option, houseMode.NormalOption), boostLasts, houseMode.HomeAssistantDecides)]) { Short = InShort(option, periods) });
		}

		return lines;
	}

	private static string InShort(HouseModeOptionConfig option, IReadOnlyList<TimePeriodConfig> periods) => option.Kind switch
	{
		ModeKind.Normal => "Everyday heating",
		ModeKind.Sleep => HouseModeConfig.SleepClampPeriodFor(option, periods) is { Name: { Length: > 0 } clamp } ? $"At most {clamp}" : "No upper limit",
		ModeKind.Away or ModeKind.PlannedToArrive => "Away temperature",
		ModeKind.Boost => "Boost temperature",
		ModeKind.Guest => "Nothing changes",
		ModeKind.OnTheWay => "Highest temperature of the day, or ready for a known arrival",
		_ => "Home temperature"
	};

	// Kind defaults to Normal, so a list can hold several; only the first is the reset target NormalOption returns.
	private static Sentence Mode(HouseModeOptionConfig option, IReadOnlyList<TimePeriodConfig> periods, bool isResetTarget, int? boostLasts, bool homeAssistantDecides)
	{
		SentenceBuilder builder = SentenceBuilder.Start();

		// Neither the switch nor the reset runs while Home Assistant owns the dropdown.
		if (option is { Kind: not ModeKind.Normal, ActivateAfterNoMotionMinutes: > 0 and int still } && !homeAssistantDecides)
			builder.Text($"switches on by itself after {TokenFormat.DurationInWords(still)} without movement, then ");

		switch (option.Kind)
		{
			case ModeKind.Normal:
				return builder
					.Text(isResetTarget
						? "is everyday heating; other modes end here."
						: "is everyday heating; modes end at the first Normal above.")
					.Build();

			case ModeKind.Sleep:
				builder.Text(HouseModeConfig.SleepClampPeriodFor(option, periods) is { Name: { Length: > 0 } clamp }
					? $"holds every room at or below its {clamp} temperature"
					: "holds every room — no period named, nothing held");
				break;

			case ModeKind.Away:
				builder.Text("holds every room at its away temperature");
				break;

			case ModeKind.Boost:
				builder.Text("holds every room at its boost temperature");
				BoostEnds(builder, option, periods, boostLasts);
				builder.Text(".");
				return builder.Build();

			case ModeKind.PlannedToArrive:
				builder.Text("holds every room at its away temperature");
				break;

			case ModeKind.Guest:
				builder.Text("holds every room, so nothing changes by itself");
				break;

			case ModeKind.OnTheWay:
				builder.Text("holds every room at the highest temperature it has over the day. With an arrival in the calendar it follows the periods, and warms every room to what the schedule gives it at that time");
				break;

			default:
				builder.Text("holds every room at its home temperature");
				break;
		}

		builder.Text(".");

		if (!homeAssistantDecides)
			Ends(builder, option, periods);

		return builder.Build();
	}

	private static void BoostEnds(SentenceBuilder builder, HouseModeOptionConfig option, IReadOnlyList<TimePeriodConfig> periods, int? boostLasts)
	{
		if (boostLasts is not { } minutes)
		{
			builder.Text(" until the house mode is changed");
			return;
		}

		builder.Text($" for {TokenFormat.DurationInWords(minutes)}");

		if (option.ResetOnPeriodStartId is { Length: > 0 } resetPeriod)
			builder.Text($", or until the {NameOf(periods, resetPeriod)} period starts");
	}

	/// <summary>What the engine ends a mode on. A mode it never ends says nothing about an end.</summary>
	private static void Ends(SentenceBuilder builder, HouseModeOptionConfig option, IReadOnlyList<TimePeriodConfig> periods)
	{
		List<string> ends = [];

		if (option.ResetOnPresence)
			ends.Add("on movement");

		if (option.ResetOnPeriodStartId is { Length: > 0 } resetPeriod)
			ends.Add($"when the {NameOf(periods, resetPeriod)} period starts");

		if (ends.Count == 0)
			return;

		builder.Text($" Ends {string.Join(", or ", ends)}.");

		if (option is { ResetOnPresence: true, ResetPresenceGraceMinutes: > 0 and int grace })
			builder.Text($" Not in the first {grace} min.");
	}

	private static string Name(HouseModeOptionConfig option) =>
		option.Value is { Length: > 0 } value ? value : "This option";

	private static string NameOf(IReadOnlyList<TimePeriodConfig> periods, string periodId) =>
		periods.ByKey(periodId)?.Name is { Length: > 0 } name
			? name
			: periodId.Trim();
}
