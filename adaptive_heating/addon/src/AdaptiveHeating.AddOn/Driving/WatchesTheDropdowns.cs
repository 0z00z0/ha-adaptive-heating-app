using System.Collections.Concurrent;
using System.Reactive.Concurrency;

using Adaptive.Engine;
using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.Core;

using NetDaemon.HassModel;

namespace AdaptiveHeating.AddOn.Driving;

/// <summary>Notices when something else changes a dropdown the engine sets. Warns only; writes nothing.</summary>
// Every app runs as the Supervisor's one user, so the engine's own change is told by the option it wrote.
internal sealed class WatchesTheDropdowns
{
	/// <summary>How long one change is worth a warning.</summary>
	public static readonly TimeSpan StandsFor = TimeSpan.FromHours(24);

	/// <summary>How soon the engine sets a period dropdown back, its retry included.</summary>
	public static readonly TimeSpan SetBackWithin = TimeSpan.FromMinutes(1);

	/// <summary>A house mode moved later than this after the engine set it is the house's own next change.</summary>
	public static readonly TimeSpan Undoing = TimeSpan.FromMinutes(10);

	private readonly Func<HeatingConfig> _document;
	private readonly IScheduler _scheduler;
	private readonly ILogger _logger;
	private readonly ConcurrentDictionary<WatchedDropdown, ForeignChange> _changes = new();

	// Something else moved the period dropdown; a fight only once the engine sets it back.
	private volatile ForeignChange? _periodMoved;

	// Learnt from the echo of the engine's own writes, which carry it.
	private volatile string? _ownUser;

	public WatchesTheDropdowns(Func<HeatingConfig> document, IScheduler scheduler, ILogger logger)
	{
		_document = document ?? throw new ArgumentNullException(nameof(document));
		_scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	public IDisposable Over(IHaContext house)
	{
		ArgumentNullException.ThrowIfNull(house);

		return house.StateAllChanges().SubscribeSafe(Look, _logger);
	}

	/// <summary>The last foreign change to <paramref name="dropdown"/>, while it stands and the engine still sets that dropdown.</summary>
	public ForeignChange? To(WatchedDropdown dropdown) =>
		_changes.TryGetValue(dropdown, out ForeignChange? change)
		&& _scheduler.Now - change.At < StandsFor
		&& string.Equals(SetByTheEngine(dropdown), change.EntityId, StringComparison.OrdinalIgnoreCase)
			? change
			: null;

	private string? SetByTheEngine(WatchedDropdown dropdown)
	{
		GlobalConfig global = _document().Global;

		return dropdown is WatchedDropdown.Period
			? global.PeriodSelect is { Authority: PeriodAuthority.AdaptiveLighting } period ? period.EntityId : null
			: global.HouseMode is { HomeAssistantDecides: false } mode ? mode.EntityId : null;
	}

	private void Look(StateChange change)
	{
		if (change.New is not { } now)
			return;

		foreach (WatchedDropdown dropdown in Enum.GetValues<WatchedDropdown>())
		{
			if (!string.Equals(SetByTheEngine(dropdown), now.EntityId, StringComparison.OrdinalIgnoreCase)
				|| change.Old.AsUsableState() is not { } from
				|| now.AsUsableState() is not { } to
				|| string.Equals(from, to, StringComparison.Ordinal))
				continue;

			SelectWrite? wrote = SelectWrites.LastTo(now.EntityId);
			DateTimeOffset at = now.LastChanged is { } changed
				? new DateTimeOffset(DateTime.SpecifyKind(changed, DateTimeKind.Utc))
				: _scheduler.Now;

			if (SelectWrites.Explains(wrote, to, at))
			{
				_ownUser = now.Context?.UserId ?? _ownUser;

				if (dropdown is WatchedDropdown.Period
					&& _periodMoved is { } moved
					&& string.Equals(moved.To, from, StringComparison.Ordinal)
					&& at - moved.At < SetBackWithin)
					Note(dropdown, moved);

				continue;
			}

			if (ByAPerson(now.Context))
				continue;

			ForeignChange foreign = new(now.EntityId, from, to, at);

			// Another writer may reach the same period first, which is no fight.
			if (dropdown is WatchedDropdown.Period)
				_periodMoved = foreign;
			// A mode has other rightful movers, an automation included; undoing the engine's own is a fight.
			else if (wrote is not null
				&& string.Equals(wrote.Option.Trim(), from.Trim(), StringComparison.OrdinalIgnoreCase)
				&& at - wrote.At < Undoing)
				Note(dropdown, foreign);
		}
	}

	private void Note(WatchedDropdown dropdown, ForeignChange change)
	{
		_changes[dropdown] = change;
		_logger.LogWarning(
			"Something else changed {Select} from '{From}' to '{To}', and Adaptive Heating sets that dropdown.",
			change.EntityId, change.From, change.To);
	}

	private bool ByAPerson(Context? context) =>
		context is { UserId: { Length: > 0 } user, ParentId: null }
		&& !string.Equals(user, _ownUser, StringComparison.Ordinal);
}
