namespace AdaptiveHeating.Page.Settings;

/// <summary>What the page is waiting for, while it waits.</summary>
public enum HomeAssistantWait
{
	/// <summary>The add-on has read the house over an open connection.</summary>
	None,

	Unreachable,

	/// <summary>Home Assistant's own process answers, and it has not finished starting.</summary>
	Starting
}

/// <summary>Whether the add-on has the house, told to every open page the moment that changes.</summary>
public sealed class HomeAssistantLink
{
	private readonly Lock _gate = new();
	private bool _up;
	private bool _starting;

	/// <summary>Raised on a background thread whenever <see cref="Wait"/> changes.</summary>
	public event Action? Changed;

	public HomeAssistantWait Wait
	{
		get
		{
			lock (_gate)
				return Of(_up, _starting);
		}
	}

	/// <summary>The house has been read over a fresh connection.</summary>
	public void CameUp() => Set(up: true, starting: false);

	public void HasGone() => Set(up: false, starting: null);

	/// <summary>A refused attempt, and whether Home Assistant answered as still starting.</summary>
	public void Refused(bool starting) => Set(up: null, starting);

	private void Set(bool? up, bool? starting)
	{
		bool moved;

		lock (_gate)
		{
			HomeAssistantWait before = Of(_up, _starting);
			_up = up ?? _up;
			_starting = starting ?? _starting;
			moved = Of(_up, _starting) != before;
		}

		if (moved)
			Changed?.Invoke();
	}

	private static HomeAssistantWait Of(bool up, bool starting) =>
		up ? HomeAssistantWait.None : starting ? HomeAssistantWait.Starting : HomeAssistantWait.Unreachable;
}
