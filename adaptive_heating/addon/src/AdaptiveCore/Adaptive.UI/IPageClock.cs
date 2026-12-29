namespace Adaptive.UI;

/// <summary>A page's per-second signal, for words that are only honest while they move.</summary>
public interface IPageClock
{
	/// <summary>The page's own moment, so every relative time on one render agrees.</summary>
	DateTimeOffset Now { get; }

	/// <summary>Raised once a second, already on the thread the interface renders on.</summary>
	event Action? Tick;
}
