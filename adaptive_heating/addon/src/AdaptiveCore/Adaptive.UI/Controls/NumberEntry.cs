using System.Globalization;

namespace Adaptive.UI;

/// <summary>Why a typed number was not taken.</summary>
public enum NumberRefusal
{
	Nothing,
	NotANumber,
	TooLow,
	TooHigh
}

/// <param name="Number">The number read, also where it is out of range; 0 where none could be read.</param>
/// <param name="Refusal">Why it was not taken, or <c>null</c> where it was.</param>
public readonly record struct TypedNumber(double Number, NumberRefusal? Refusal)
{
	public double? Value => Refusal is null ? Number : null;
}

/// <summary>A number a person typed, and when one has to be typed and not stepped.</summary>
public static class NumberEntry
{
	/// <summary>Whether the range spans so many decades that no single step can serve it.</summary>
	public static bool SpansDecades(double min, double? max) =>
		max is { } ceiling && ceiling / Math.Max(min, 1) >= 1000;

	/// <summary>Reads a number in the unit the control shows. Out of range is refused, never clamped.</summary>
	public static TypedNumber Read(string? typed, double min, double? max)
	{
		string entered = typed?.Trim() ?? string.Empty;

		if (entered.Length == 0)
			return new TypedNumber(0, NumberRefusal.Nothing);

		// Invariant first and without thousands separators, or "1,5" is read as fifteen before nb-NO sees it.
		if (!double.TryParse(entered, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
			&& !double.TryParse(entered, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value))
		{
			return new TypedNumber(0, NumberRefusal.NotANumber);
		}

		if (value < min)
			return new TypedNumber(value, NumberRefusal.TooLow);

		if (max is { } ceiling && value > ceiling)
			return new TypedNumber(value, NumberRefusal.TooHigh);

		return new TypedNumber(value, null);
	}
}
