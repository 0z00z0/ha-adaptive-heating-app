using AdaptiveHeating.Core;
using AdaptiveHeating.Planner;

using SunTimes = Adaptive.Settings.SunTimes;

namespace AdaptiveHeating.Page.Settings;

public static class HouseModes
{
	/// <summary>The heating mode a house-mode kind runs every room in.</summary>
	public static HeatingMode HeatingModeFor(ModeKind kind) => kind switch
	{
		ModeKind.Normal => HeatingMode.Home,
		ModeKind.Sleep => HeatingMode.Night,
		ModeKind.Boost => HeatingMode.Boost,
		ModeKind.OnTheWay => HeatingMode.Home,
		ModeKind.TemporarilyAway => HeatingMode.Home,
		// Every room is held as it stands, so the mode's own temperatures never reach one.
		ModeKind.Guest => HeatingMode.Home,
		_ => HeatingMode.Away,
	};
}

/// <summary>What the schedule will ask of a room at each period start ahead, resolved as a pass would resolve it then.</summary>
// Covers the period, a period that sets the house mode and an option's reset on a period start. Not covered:
// a night setback, a hand change, a hold, a warm-up and the presence and no-motion rules, none of which is planned.
public static class PlannedAhead
{
	/// <summary>One entry per period start in the window; a null temperature means the room is held as it stands.</summary>
	public static IReadOnlyList<(DateTimeOffset At, double? Temperature)> Steps(
		HeatingDocument held,
		HeatingConfig document,
		string roomId,
		SunTimes sun,
		string? optionInForce,
		DateTimeOffset now,
		TimeSpan ahead,
		TimeZoneInfo zone) =>
		ForEveryRoom(held, document, sun, optionInForce, now, ahead, zone).GetValueOrDefault(roomId) ?? [];

	/// <summary><see cref="Steps"/> for every room that reads, with the house composed once per period start.</summary>
	public static IReadOnlyDictionary<string, List<(DateTimeOffset At, double? Temperature)>> ForEveryRoom(
		HeatingDocument held,
		HeatingConfig document,
		SunTimes sun,
		string? optionInForce,
		DateTimeOffset now,
		TimeSpan ahead,
		TimeZoneInfo zone)
	{
		ArgumentNullException.ThrowIfNull(held);
		ArgumentNullException.ThrowIfNull(document);

		Dictionary<string, List<(DateTimeOffset At, double? Temperature)>> steps = new(StringComparer.Ordinal);

		// The dropdown names the period, so no start ahead can be known.
		if (Schedule.HomeAssistantDecides(document.Global))
			return steps;

		foreach (RoomSlice room in held.Rooms.Where(room => !room.NoReadingAtAll))
			steps[room.Id] = [];

		if (steps.Count == 0)
			return steps;

		// Masked as the engine runs it, so a hidden setting left in the file plans nothing the engine would not do.
		HouseModeConfig? modes = HouseModeSettings.Masked(document.Global.HouseMode);
		HouseModeOptionConfig? option = modes?.OptionFor(optionInForce);

		foreach (PeriodSpan span in Schedule.CalculatorFor(document.Periods, document.Global, sun, null, zone).PeriodsAcross(now, now + ahead))
		{
			if (span.From <= now || span.From > now + ahead)
				continue;

			option = OptionAfter(span.Period, option, modes);

			HeatingDocument then = RoomTemperatures.Compose(held, document, span.Period, span.From, option?.Value);
			ModeKind kind = option?.Kind ?? ModeKind.Normal;

			foreach (RoomSlice room in then.Rooms)
			{
				if (!steps.TryGetValue(room.Id, out List<(DateTimeOffset At, double? Temperature)>? roomSteps))
					continue;

				// On the way with no known arrival holds the day's highest through every start, as a pass would.
				if (kind is ModeKind.OnTheWay && held.VerdictFor(room.Id) is { ArrivalKnown: false } && room.HighestPeriodTemperature is { } highest)
					roomSteps.Add((span.From, highest));
				else
					roomSteps.Add(kind is ModeKind.Guest
						? (span.From, null)
						: (span.From, ModeTable.For(HouseModes.HeatingModeFor(kind), true, room.ModeTemperatures, room.ModeSwitches)?.Value.Temperature));
			}
		}

		return steps;
	}

	// The period tracker's two writes at a period start: the mode the period sets, else the option's own reset.
	private static HouseModeOptionConfig? OptionAfter(TimePeriodConfig period, HouseModeOptionConfig? option, HouseModeConfig? modes)
	{
		if (modes is null || modes.HomeAssistantDecides)
			return option;

		if (period.SetsModeId is { Length: > 0 } sets && modes.OptionValueFor(sets) is { Length: > 0 } wanted)
			return modes.OptionFor(wanted);

		return option is { Kind: not ModeKind.Normal, ResetOnPeriodStartId: { Length: > 0 } reset } && reset.SameName(period.Key)
			? modes.NormalOption
			: option;
	}
}
