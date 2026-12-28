using System.Collections.Concurrent;
using System.Threading.Channels;

using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>Turns a number saved on the settings page into the action that writes it down in the room's thermostat.</summary>
/// <remarks>
///     A save must not wait on Home Assistant, so what to send is queued and a pump sends it. The queue keeps
///     the order the saves were made in, which is what stops two changes to one number arriving the wrong way round.
/// </remarks>
internal sealed class TellsTheThermostats : ISettingsStore
{
	private readonly ISettingsStore _inner;
	private readonly Thermostats _thermostats;
	private readonly ILogger<TellsTheThermostats> _logger;
	private readonly Channel<Func<CancellationToken, Task<ActionOutcome>>> _queue = Channel.CreateUnbounded<Func<CancellationToken, Task<ActionOutcome>>>();

	public TellsTheThermostats(ISettingsStore inner, Thermostats thermostats, ILogger<TellsTheThermostats> logger)
	{
		_inner = inner ?? throw new ArgumentNullException(nameof(inner));
		_thermostats = thermostats ?? throw new ArgumentNullException(nameof(thermostats));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));

		_inner.Changed += () => Changed?.Invoke();
	}

	/// <inheritdoc/>
	public event Action? Changed;

	/// <inheritdoc/>
	public HeatingDocument Read() => _inner.Read();

	/// <inheritdoc/>
	public void Receive(HeatingDocument document) => _inner.Receive(document);

	/// <inheritdoc/>
	// Nothing is sent: the reading came from the rooms, so sending it back would tell them what they just said.
	public void ReceiveWhatTheRoomsAreDoing(
		InForceRecord inForce,
		IReadOnlyDictionary<string, RoomNow> now,
		IReadOnlyDictionary<string, RoomVerdict>? verdicts = null) =>
		_inner.ReceiveWhatTheRoomsAreDoing(inForce, now, verdicts);

	/// <inheritdoc/>
	public SaveOutcome SaveModeStamps(string roomId, IReadOnlyCollection<HeatingMode> modes, Stamp stamp) =>
		_inner.SaveModeStamps(roomId, modes, stamp);

	/// <inheritdoc/>
	public SaveOutcome SaveModeSwitch(string roomId, HeatingMode mode, bool on, Stamp stamp) =>
		_inner.SaveModeSwitch(roomId, mode, on, stamp);

	/// <inheritdoc/>
	public SaveOutcome ResetLearnt(string roomId, LearntKind kind) =>
		Tell(roomId, kind, _inner.ResetLearnt(roomId, kind), HeatingActions.BandLearningReset);

	/// <inheritdoc/>
	public SaveOutcome SetLearntByHand(string roomId, LearntKind kind, double? value) =>
		Tell(roomId, kind, _inner.SetLearntByHand(roomId, kind, value), value is null ? HeatingActions.BandLearningResume : null);

	/// <inheritdoc/>
	// The next pass sends the model or the learning state with the room's other settings.
	public SaveOutcome SaveSlowRoom(string roomId, Func<SlowRoomRecord, SlowRoomRecord> change) =>
		_inner.SaveSlowRoom(roomId, change);

	private readonly ConcurrentDictionary<string, string> _areasLeft = new(StringComparer.Ordinal);

	/// <summary>The area a move from the page took each room out of, by room id, until its card names another.</summary>
	public IReadOnlyDictionary<string, string> AreasLeft => _areasLeft;

	public void ForgetTheAreaLeft(string roomId) => _areasLeft.TryRemove(roomId, out _);

	/// <inheritdoc/>
	// Awaited, not queued. The card changes before the call answers, by under a millisecond, so a pass can still
	// read the old area after it; AreasLeft keeps that pass from moving the room back.
	public async Task<SaveOutcome> CarryRoomAsync(string fromId, string toId, CancellationToken token = default)
	{
		if (_inner.Read().RoomIn(fromId) is { Thermostat: { Length: > 0 } thermostat } room)
		{
			(ActionOutcome outcome, string? said) = await _thermostats.MoveToAreaAsync(thermostat, toId, token).ConfigureAwait(false);

			if (outcome is not ActionOutcome.Called)
				return SaveOutcome.Refused(Refusal(outcome, said));

			_areasLeft[room.Id] = fromId;
		}

		return await _inner.CarryRoomAsync(fromId, toId, token).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public SaveOutcome LinkRoom(string fromId, string toId) => _inner.LinkRoom(fromId, toId);

	private static string Refusal(ActionOutcome outcome, string? said) => outcome switch
	{
		ActionOutcome.Refused when said is { Length: > 0 } => said,
		ActionOutcome.UnknownAction => "The integration cannot move a room. Update it first.",
		_ => "Home Assistant did not answer."
	};

	/// <inheritdoc/>
	public void ReceiveTheCalendarsOffered(IReadOnlyList<CalendarOnOffer> calendars) =>
		_inner.ReceiveTheCalendarsOffered(calendars);

	/// <inheritdoc/>
	// Nothing is sent: which calendar is read and which is written reaches no thermostat.
	public SaveOutcome SaveCalendars(string? arrivals, string? record) => _inner.SaveCalendars(arrivals, record);

	/// <summary>Sends what is queued, in order, until the token is cancelled.</summary>
	public async Task PumpAsync(CancellationToken token)
	{
		await foreach (Func<CancellationToken, Task<ActionOutcome>> call in _queue.Reader.ReadAllAsync(token).ConfigureAwait(false))
			await call(token).ConfigureAwait(false);
	}

	/// <summary>Sends whatever is queued now and stops. What the sends did, in the order they were made.</summary>
	public async Task<IReadOnlyList<ActionOutcome>> SendWhatIsWaitingAsync(CancellationToken token)
	{
		List<ActionOutcome> sent = [];

		while (_queue.Reader.TryRead(out Func<CancellationToken, Task<ActionOutcome>>? call))
			sent.Add(await call(token).ConfigureAwait(false));

		return sent;
	}

	// The starting value is a guess, and a rate sent would read as measured on the room's card.
	private static double? KnownRate(LearntNumber rate) => rate.Measured || rate.LockedByAPerson ? rate.Value : null;

	// A band cleared or reset sends `band_learning` and no number: the integration locks any band it receives.
	private SaveOutcome Tell(string roomId, LearntKind kind, SaveOutcome outcome, string? bandLearning = null)
	{
		if (!outcome.Written)
			return outcome;

		if (_inner.Read().Rooms.FirstOrDefault(room => room.Id == roomId) is not { Thermostat: { Length: > 0 } thermostat } room)
		{
			// A room the integration has not reported has no thermostat to write to. The number is held and
			// goes out when the room is found.
			_logger.LogDebug("No thermostat is known for {Room}, so {Number} was saved and not sent.", roomId, kind);

			return outcome;
		}

		_queue.Writer.TryWrite(kind switch
		{
			LearntKind.WarmingRate => token =>
				_thermostats.SetWarmingRateAsync(thermostat, KnownRate(room.Learnt.WarmingRate), measuredAtOutdoor: null, token),
			LearntKind.OutdoorTerm => token =>
				_thermostats.SetRegulationAsync(thermostat, outdoorShiftPerDegree: room.Learnt.OutdoorTerm.Value, token: token),
			_ when bandLearning is not null => token =>
				_thermostats.SetRegulationAsync(thermostat, bandLearning: bandLearning, token: token),
			_ => token =>
				_thermostats.SetRegulationAsync(thermostat, band: room.Learnt.Band.Value, token: token)
		});

		return outcome;
	}
}
