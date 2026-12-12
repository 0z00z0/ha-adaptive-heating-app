using AdaptiveLighting.Web.Presentation;

namespace AdaptiveHeating.Page.Presentation;

/// <summary>The room page slider's words and limits.</summary>
public static class ManualHold
{
	/// <summary>The configured hold, in whole words: "Holds for 2 hours", "Holds for 1 hour 30 minutes".</summary>
	public static string Words(int minutes)
	{
		int hours = minutes / 60;
		int rest = minutes % 60;

		List<string> parts = [];

		if (hours > 0)
			parts.Add(Count(hours, "hour"));

		if (rest > 0 || hours == 0)
			parts.Add(Count(rest, "minute"));

		return $"Holds for {string.Join(' ', parts)}";
	}

	public static string Until(DateTimeOffset ends, TimeZoneInfo zone) =>
		$"until {TimeZoneInfo.ConvertTime(ends, zone).ToString("HH:mm", CultureInfo.CurrentCulture)}";

	/// <summary>The thermostat's own range where it publishes one, else the page's temperature list.</summary>
	public static (double Lowest, double Highest) Range(double? minimum, double? maximum) =>
		(minimum ?? Presets.TemperatureCelsius[0].Value, maximum ?? Presets.TemperatureCelsius[^1].Value);

	private static string Count(int value, string unit) =>
		$"{value.ToString(CultureInfo.CurrentCulture)} {unit}{(value == 1 ? "" : "s")}";
}
