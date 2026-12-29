namespace Adaptive.UI;

/// <summary>One entry in the theme picker.</summary>
// Id is stored in the browser and carried as data-theme: add themes, never rename them.
public sealed record AdaptiveTheme(string Id, string NameKey, bool IsDark);

/// <summary>The six palettes and the device-following default.</summary>
public static class AdaptiveThemes
{
	public static readonly AdaptiveTheme System = new("system", "ThemeFollowsDevice", false);

	public static readonly AdaptiveTheme WarmCharcoal = new("warm-charcoal", "ThemeWarmCharcoal", true);

	public static readonly AdaptiveTheme PlumDusk = new("plum-dusk", "ThemePlumDusk", true);

	public static readonly AdaptiveTheme Blackout = new("blackout", "ThemeBlackout", true);

	public static readonly AdaptiveTheme ZeroZero = new("0z0", "ThemeZeroZero", true);

	public static readonly AdaptiveTheme Paper = new("paper", "ThemePaper", false);

	public static readonly AdaptiveTheme Fern = new("fern", "ThemeFern", false);

	public static IReadOnlyList<AdaptiveTheme> All { get; } =
		[System, WarmCharcoal, PlumDusk, Blackout, ZeroZero, Paper, Fern];

	public static AdaptiveTheme DarkDefault => WarmCharcoal;

	public static AdaptiveTheme LightDefault => Paper;

	/// <summary>The head script's allow-list. System is the absence of a stored choice, not a value.</summary>
	public static string DataThemeIds { get; } =
		string.Join(' ', All.Where(theme => theme != System).Select(theme => theme.Id));

	/// <summary>The theme a stored id names, or <see cref="System"/> when it names nothing this build ships.</summary>
	public static AdaptiveTheme Resolve(string? storedId) =>
		All.FirstOrDefault(theme => string.Equals(theme.Id, storedId, StringComparison.Ordinal)) ?? System;
}
