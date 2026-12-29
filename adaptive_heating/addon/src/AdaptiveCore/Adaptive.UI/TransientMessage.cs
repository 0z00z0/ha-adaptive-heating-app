namespace Adaptive.UI;

/// <summary>Something said for a moment, read against the page's clock so that no timer clears it.</summary>
/// <param name="Until">When the line stops being shown, or <c>null</c> where it stands until replaced.</param>
public readonly record struct TransientMessage(string Text, DateTimeOffset? Until)
{
	/// <summary>Nothing to say.</summary>
	public static TransientMessage None => new(string.Empty, null);

	/// <summary>A line that clears itself after <paramref name="lingers"/>.</summary>
	public static TransientMessage For(string text, DateTimeOffset from, TimeSpan lingers) =>
		new(text, from + lingers);

	/// <summary>A line that stands until something replaces it.</summary>
	public static TransientMessage Standing(string text) => new(text, null);

	/// <summary>Whether the line is still being said at this moment.</summary>
	public bool IsShownAt(DateTimeOffset now) =>
		Text.Length > 0 && (Until is not { } until || now < until);

	/// <summary>The line at this moment, or nothing once it has expired.</summary>
	public string TextAt(DateTimeOffset now) => IsShownAt(now) ? Text : string.Empty;
}
