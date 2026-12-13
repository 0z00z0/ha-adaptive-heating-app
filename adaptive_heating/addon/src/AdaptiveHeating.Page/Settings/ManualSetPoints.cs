using System.Collections.Concurrent;

namespace AdaptiveHeating.Page.Settings;

/// <summary>Temperatures picked on a room page, and presses of Automatic, waiting for the next pass.</summary>
// The pass commands it: the app's own command would read as its own, not as a person's.
public sealed class ManualSetPoints
{
	private readonly ConcurrentDictionary<string, double> _picked = new(StringComparer.Ordinal);
	private readonly ConcurrentDictionary<string, bool> _automatic = new(StringComparer.Ordinal);
	private readonly Action _wantsAPass;

	public ManualSetPoints(Action? wantsAPass = null) => _wantsAPass = wantsAPass ?? (() => { });

	// The last press wins: a pick replaces a waiting Automatic and the other way round.
	public void Pick(string roomId, double celsius)
	{
		ArgumentException.ThrowIfNullOrEmpty(roomId);

		_automatic.TryRemove(roomId, out _);
		_picked[roomId] = celsius;
		_wantsAPass();
	}

	public void Automatic(string roomId)
	{
		ArgumentException.ThrowIfNullOrEmpty(roomId);

		_picked.TryRemove(roomId, out _);
		_automatic[roomId] = true;
		_wantsAPass();
	}

	public double? Take(string roomId) => _picked.TryRemove(roomId, out double celsius) ? celsius : null;

	public bool TakeAutomatic(string roomId) => _automatic.TryRemove(roomId, out _);

	// For a pass that does not hold the room: a press waiting there would otherwise land later as a fresh hold.
	public void Discard(string roomId)
	{
		_picked.TryRemove(roomId, out _);
		_automatic.TryRemove(roomId, out _);
	}
}
