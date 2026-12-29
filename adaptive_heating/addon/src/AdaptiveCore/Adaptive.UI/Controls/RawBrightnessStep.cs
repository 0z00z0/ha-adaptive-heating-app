using System.Globalization;

namespace Adaptive.UI;

/// <summary>Home Assistant's 0-255 brightness: how the fine handle writes and steps it.</summary>
public static class RawBrightnessStep
{
	/// <summary>The ceiling Home Assistant accepts, and the denominator the handle's readout names.</summary>
	public const int MaxRaw = 255;

	/// <summary>A raw value beside the handle, against the scale it is a step of.</summary>
	// Invariant: a raw byte is Home Assistant's own number, not a quantity to group or localise.
	public static string Text(int raw) =>
		$"( {Math.Clamp(raw, 0, MaxRaw).ToString(CultureInfo.InvariantCulture)} / {MaxRaw.ToString(CultureInfo.InvariantCulture)} )";

	/// <summary>The raw value a percentage lands on.</summary>
	// Away from zero, the same arithmetic Home Assistant applies to brightness_pct.
	public static int FromPercent(double percent) =>
		double.IsFinite(percent)
			? Math.Clamp((int)Math.Round(percent / 100.0 * MaxRaw, MidpointRounding.AwayFromZero), 0, MaxRaw)
			: 0;

	public static double ToPercent(int raw) => Math.Clamp(raw, 0, MaxRaw) / (double)MaxRaw * 100.0;

	public static int Nudge(int raw, int steps) => Math.Clamp(raw + steps, 0, MaxRaw);
}
