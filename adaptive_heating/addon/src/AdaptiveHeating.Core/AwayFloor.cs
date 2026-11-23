namespace AdaptiveHeating.Core;

/// <summary>Away is the frost protection, so a room never runs it below its frost limit.</summary>
public static class AwayFloor
{
	/// <summary>The Away temperature in force: never below the frost temperature while the limit is on.</summary>
	public static double Of(double away, bool frostProtection, double frostTemperature) =>
		frostProtection ? Math.Max(away, frostTemperature) : away;
}
