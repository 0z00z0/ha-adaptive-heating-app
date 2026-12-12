using System.Collections.Concurrent;

namespace AdaptiveHeating.Page.Settings;

/// <summary>Temperatures picked on a room page, waiting for the next pass to command and hold as a manual change.</summary>
// The pass commands it: the app's own command would read as its own, not as a person's.
public sealed class ManualSetPoints
{
	private readonly ConcurrentDictionary<string, double> _picked = new(StringComparer.Ordinal);
	private readonly Action _wantsAPass;

	public ManualSetPoints(Action? wantsAPass = null) => _wantsAPass = wantsAPass ?? (() => { });

	public void Pick(string roomId, double celsius)
	{
		ArgumentException.ThrowIfNullOrEmpty(roomId);

		_picked[roomId] = celsius;
		_wantsAPass();
	}

	public double? Take(string roomId) => _picked.TryRemove(roomId, out double celsius) ? celsius : null;
}
