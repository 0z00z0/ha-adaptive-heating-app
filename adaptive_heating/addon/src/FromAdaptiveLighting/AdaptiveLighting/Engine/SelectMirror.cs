using NetDaemon.HassModel;
using NetDaemon.HassModel.Entities;

namespace Adaptive.Engine;

/// <summary>One <c>input_select</c> the engine may drive: whether it is the engine's to write, and the call itself.</summary>
// The rules stay with the callers; only the writing lives here, so a new rule cannot forget the ownership test
// or re-announce a write that never happened.
internal sealed class SelectMirror
{
	private const string SelectDomain = "input_select";
	private const string SelectOptionService = "select_option";

	// Another writer setting the select back turns every echo into a fresh write, at Home Assistant's round-trip
	// speed. A retry per tick (5 s or slower) never reaches the limit.
	internal const int BurstLimit = 3;
	internal static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);
	internal static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);

	private readonly IHaContext _ha;
	private readonly bool _ours;
	private readonly ILogger _logger;
	private readonly Func<DateTimeOffset> _now;

	// What the burst limit counts and until when it holds; touched from Home Assistant's thread and the tick's.
	private readonly Lock _gate = new();
	private readonly Queue<DateTimeOffset> _recentWrites = new();
	private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

	internal SelectMirror(IHaContext ha, string? entity, bool ours, ILogger logger, Func<DateTimeOffset> now)
	{
		_ha = ha ?? throw new ArgumentNullException(nameof(ha));
		Entity = entity?.Trim() is { Length: > 0 } trimmed ? trimmed : null;
		_ours = ours;
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
		_now = now ?? throw new ArgumentNullException(nameof(now));
	}

	/// <summary>The select's entity id, or <c>null</c> when the document names none.</summary>
	internal string? Entity { get; }

	/// <summary>Whether a write here reaches Home Assistant at all.</summary>
	internal bool Writes => _ours && Entity is not null;

	/// <summary>The option showing now, or <c>null</c> when absent, <c>unknown</c> or <c>unavailable</c>.</summary>
	internal string? CurrentValue() => Entity is null ? null : _ha.GetState(Entity).AsUsableState();

	internal bool AlreadyShows(string? option) =>
		option?.Trim() is { Length: > 0 } wanted
		&& string.Equals(CurrentValue(), wanted, StringComparison.OrdinalIgnoreCase);

	/// <summary>Points the select at <paramref name="option"/>, and answers whether it called.</summary>
	// announce runs only when the call is actually made, so a caller's log line can never describe a write that
	// did not happen.
	internal bool Ensure(string? option, Action<string>? announce = null)
	{
		if (!Writes || option?.Trim() is not { Length: > 0 } wanted || AlreadyShows(wanted))
			return false;

		if (!MayWriteNow(wanted))
			return false;

		announce?.Invoke(Entity!);
		SelectWrites.Record(Entity!, wanted, DateTimeOffset.UtcNow);

		_ha.CallService(SelectDomain, SelectOptionService,
			new ServiceTarget { EntityIds = [Entity!] }, new { option = wanted });

		return true;
	}

	// Counts this write, or starts a pause when the burst limit is already spent. Warns once per pause.
	private bool MayWriteNow(string wanted)
	{
		DateTimeOffset now = _now();

		lock (_gate)
		{
			// SelectWrites outlives this mirror, so a save inside the pause does not restart the burst.
			if (now < _pausedUntil || SelectWrites.IsPaused(Entity, now))
				return false;

			while (_recentWrites.TryPeek(out DateTimeOffset oldest) && now - oldest >= BurstWindow)
				_recentWrites.Dequeue();

			if (_recentWrites.Count < BurstLimit)
			{
				_recentWrites.Enqueue(now);
				return true;
			}

			_recentWrites.Clear();
			_pausedUntil = now + Pause;
		}

		SelectWrites.Pause(Entity!, now + Pause);

		_logger.LogWarning(
			"Something else is writing {Select}: it reads '{Reads}' after {Writes} writes of '{Wanted}' within {Window} s. "
			+ "Leaving it alone for {Pause} min.",
			Entity, CurrentValue() ?? "(nothing)", BurstLimit, wanted, BurstWindow.TotalSeconds, Pause.TotalMinutes);

		return false;
	}
}
