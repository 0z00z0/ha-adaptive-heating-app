namespace AdaptiveHeating.Page.Presentation;

/// <summary>How a tile arranges its heading: the dashboard stacks it, the dashboard card chooses one of the other two.</summary>
public enum TileHeader
{
	Stacked,
	OneLine,
	TwoLines
}

/// <summary>The hours a graph covers and whether it marks the set-points; the card page reads it from its address.</summary>
public sealed record GraphSpan(TimeSpan Behind, TimeSpan Ahead, bool Setpoints)
{
	public static readonly GraphSpan Default = new(TimeSpan.FromHours(24), TimeSpan.FromHours(6), false);

	public const double MostBack = 72;

	public const double MostAhead = 48;

	/// <summary>The span an address asks for; a missing or unreadable value keeps its default, a number is held to its range.</summary>
	public static GraphSpan From(string? back, string? ahead, string? setpoints) => new(
		Hours(back, 1, MostBack, Default.Behind),
		Hours(ahead, 1, MostAhead, Default.Ahead),
		string.Equals(setpoints, "true", StringComparison.OrdinalIgnoreCase));

	// Invariant: the address is written by a card, not typed by a person in the household's language.
	private static TimeSpan Hours(string? text, double least, double most, TimeSpan fallback) =>
		double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double hours) && double.IsFinite(hours)
			? TimeSpan.FromHours(Math.Clamp(hours, least, most))
			: fallback;

	/// <summary>The heading an address asks for; anything but "two_lines" is one line.</summary>
	public static TileHeader HeaderFrom(string? layout) =>
		string.Equals(layout, "two_lines", StringComparison.Ordinal) ? TileHeader.TwoLines : TileHeader.OneLine;
}
