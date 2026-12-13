using System.Globalization;

using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

namespace AdaptiveLighting.Web.Presentation;

/// <summary>Where each learnt number on the room page comes from.</summary>
public sealed partial class RoomPageModel
{
	// Both watchers measure against the target, and a rise needs a reading.
	public bool LearningNow => Card is { Target: not null, Temperature: not null };

	public string LearningWord => LearningNow ? "learning" : "not learning";

	public IReadOnlyList<string> LearntFacts(LearntKind kind, LearntNumber number) => LearntFactsLine.Parts(kind, number, _zone);
}

/// <summary>One short line under a learnt number: its origin, its measurements and its last change.</summary>
public static class LearntFactsLine
{
	public static string For(LearntKind kind, LearntNumber number, TimeZoneInfo zone) =>
		string.Join(" · ", Parts(kind, number, zone));

	// Separate parts, so a narrow screen wraps between them and never inside a timestamp.
	public static IReadOnlyList<string> Parts(LearntKind kind, LearntNumber number, TimeZoneInfo zone)
	{
		ArgumentNullException.ThrowIfNull(number);
		ArgumentNullException.ThrowIfNull(zone);

		string changed = number.ChangedBeforeTheClockWasSet
			? "changed, time not yet known"
			: number.LastChangedAt is { } at
			? $"changed {TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}"
			: "never changed";

		// The integration learns the band and tells the app only the value in force.
		if (kind == LearntKind.Band)
			return number.LockedByAPerson ? ["set manually", changed] : ["learnt by the integration"];

		string origin = number.LockedByAPerson ? "set manually" : number.Measured ? "measured" : "default";
		string count = number.MeasurementCount == 1 ? "1 measurement" : $"{number.MeasurementCount} measurements";

		return [origin, count, changed];
	}
}
