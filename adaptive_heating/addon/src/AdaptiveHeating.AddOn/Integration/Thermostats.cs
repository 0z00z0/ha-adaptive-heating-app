using AdaptiveHeating.Page.Settings;

using AdaptiveHeating.Planner;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>The five actions, each with its own fields, called against one room's thermostat.</summary>
/// <remarks>Every call is also written to the command log while its setting is on: one line per call, in the room's own file.</remarks>
internal sealed class Thermostats
{
	// Seconds are whole and anything else keeps two places, so a line reads as a person would say it.
	private static readonly HashSet<string> DurationFields = new(StringComparer.Ordinal)
	{
		HeatingActions.Duration,
		HeatingActions.CycleLength,
		HeatingActions.ShortestTimeBetweenRelayChanges,
		HeatingActions.SensorFreshness,
		HeatingActions.StuckReading,
		HeatingActions.WindowDelay,
		HeatingActions.DeadTime,
		HeatingActions.Lag,
		HeatingActions.WarmUpDeadTime,
		HeatingActions.WarmUpLag
	};

	// Read on the thread that sends, so a pass names itself once and every call it makes carries the words.
	private static readonly AsyncLocal<CommandContext?> Saying = new();

	private readonly CoreApi _api;
	private readonly CommandLog? _log;
	private readonly Func<string, RoomSlice?> _roomOf;
	private readonly Func<DateTimeOffset> _now;

	/// <param name="log">Where each call is written. Left out, nothing is.</param>
	/// <param name="roomOf">The room a thermostat belongs to, so a line goes in that room's file.</param>
	/// <param name="now">The household's wall clock.</param>
	public Thermostats(CoreApi api, CommandLog? log = null, Func<string, RoomSlice?>? roomOf = null, Func<DateTimeOffset>? now = null)
	{
		_api = api ?? throw new ArgumentNullException(nameof(api));
		_log = log;
		_roomOf = roomOf ?? (_ => null);
		_now = now ?? (() => DateTimeOffset.Now);
	}

	/// <summary>Names why the calls made inside the returned scope are sent, and what state the sender was in.</summary>
	public static IDisposable Because(string reason, string? state = null)
	{
		CommandContext? before = Saying.Value;
		Saying.Value = new CommandContext(reason, state);

		return new Restore(before);
	}

	private async Task<ActionOutcome> Send(
		string domain,
		string action,
		string? thermostat,
		IReadOnlyDictionary<string, object?> fields,
		CancellationToken token)
	{
		ActionOutcome outcome = await _api.CallAsync(domain, action, thermostat, fields, token).ConfigureAwait(false);

		Write(domain, action, thermostat, fields, outcome);

		return outcome;
	}

	private void Write(string domain, string action, string? thermostat, IReadOnlyDictionary<string, object?> fields, ActionOutcome outcome)
	{
		if (_log is null)
			return;

		RoomSlice? room = thermostat is null ? null : _roomOf(thermostat);
		RoomCommandLog line = _log.For(
			room?.Id ?? CommandLog.HouseFolder,
			room?.Name ?? "Whole house",
			_now,
			() => Saying.Value ?? new CommandContext(WhyOutsideAPass(action), null));

		line.Write(
			thermostat ?? action,
			$"{domain}.{action}",
			fields.Select(field => new KeyValuePair<string, object?>(field.Key, Rounded(field.Key, field.Value))),
			outcome.ToString().ToLowerInvariant());
	}

	// A call made outside a pass has one cause each: a person's save, or a learnt number being told.
	private static string WhyOutsideAPass(string action) => action switch
	{
		HeatingActions.MoveToArea => "room moved to another area on the page",
		HeatingActions.SetLabels => "labels saved on the House tab",
		HeatingActions.SetRegulation or HeatingActions.SetWarmingRate => "a setting or learnt number was changed",
		_ => "called from the page"
	};

	private static object? Rounded(string field, object? value) => value switch
	{
		double number => Math.Round(number, DurationFields.Contains(field) ? 0 : 2, MidpointRounding.AwayFromZero),
		_ => value
	};

	private sealed class Restore(CommandContext? before) : IDisposable
	{
		public void Dispose() => Saying.Value = before;
	}

	/// <summary>The room starts early enough to be at <paramref name="temperature"/> by <paramref name="byTime"/>.</summary>
	public Task<ActionOutcome> WarmRoomByAsync(string thermostat, double temperature, DateTimeOffset byTime, CancellationToken token) =>
		Send(HeatingActions.Domain, HeatingActions.WarmRoomBy, thermostat, new Dictionary<string, object?>(StringComparer.Ordinal)
		{
			[HeatingActions.Temperature] = temperature,
			[HeatingActions.ByTime] = CoreApi.AsTime(byTime)
		}, token);

	/// <summary>The room holds <paramref name="temperature"/> for <paramref name="lasts"/>, then falls back to its target.</summary>
	public Task<ActionOutcome> HoldTemperatureAsync(string thermostat, double temperature, TimeSpan lasts, CancellationToken token) =>
		Send(HeatingActions.Domain, HeatingActions.HoldTemperature, thermostat, new Dictionary<string, object?>(StringComparer.Ordinal)
		{
			[HeatingActions.Temperature] = temperature,
			[HeatingActions.Duration] = lasts.TotalSeconds
		}, token);

	/// <summary>The room works backwards from a deadline on <paramref name="degreesPerHour"/>; <c>null</c> puts it back to not measured.</summary>
	public Task<ActionOutcome> SetWarmingRateAsync(
		string thermostat,
		double? degreesPerHour,
		double? measuredAtOutdoor,
		CancellationToken token) =>
		Send(HeatingActions.Domain, HeatingActions.SetWarmingRate, thermostat, new Dictionary<string, object?>(StringComparer.Ordinal)
		{
			[HeatingActions.DegreesPerHour] = degreesPerHour,
			[HeatingActions.MeasuredAtOutdoor] = measuredAtOutdoor
		}, token);

	/// <summary>The loop runs on these numbers until it is given others. Anything left out is left as it was.</summary>
	public Task<ActionOutcome> SetRegulationAsync(
		string thermostat,
		string? behaviour = null,
		double? band = null,
		double? outdoorShiftPerDegree = null,
		TimeSpan? cycleLength = null,
		double? fullOutputBelow = null,
		TimeSpan? shortestTimeBetweenRelayChanges = null,
		string? switched = null,
		string? bandLearning = null,
		CancellationToken token = default) =>
		Send(HeatingActions.Domain, HeatingActions.SetRegulation, thermostat, new Dictionary<string, object?>(StringComparer.Ordinal)
		{
			[HeatingActions.Behaviour] = behaviour,
			[HeatingActions.Band] = band,
			[HeatingActions.BandLearning] = bandLearning,
			[HeatingActions.OutdoorShiftPerDegree] = outdoorShiftPerDegree,
			[HeatingActions.CycleLength] = cycleLength?.TotalSeconds,
			[HeatingActions.FullOutputBelow] = fullOutputBelow,
			[HeatingActions.ShortestTimeBetweenRelayChanges] = shortestTimeBetweenRelayChanges?.TotalSeconds,
			[HeatingActions.Switched] = switched
		}, token);

	/// <summary>The room's own settings, against its own thermostat. The action names no room: the room is the target.</summary>
	public Task<ActionOutcome> SendRoomSettingsAsync(RoomRegulation room, CancellationToken token)
	{
		ArgumentNullException.ThrowIfNull(room);

		Dictionary<string, object?> fields = new(StringComparer.Ordinal)
		{
			[HeatingActions.SensorFreshness] = room.FreshWindow.TotalSeconds,
			// The same for every room, and sent so that no room holds another value.
			[HeatingActions.StuckReading] = PlannerDefaults.Standard.StuckReading.TotalSeconds,
			[HeatingActions.SensorSpread] = PlannerDefaults.Standard.SensorSpread,
			[HeatingActions.WindowDelay] = PlannerDefaults.Standard.WindowDelay.TotalSeconds,
			[HeatingActions.Heaters] = room.Heaters,
			[HeatingActions.TemperatureSensors] = room.TemperatureSensors,
			[HeatingActions.WindowSensor] = room.WindowSensor ?? HeatingActions.NoEntity,
			[HeatingActions.PowerSensor] = room.PowerSensor ?? HeatingActions.NoEntity,
			[HeatingActions.Neighbour] = room.Neighbour ?? HeatingActions.NoEntity,
			[HeatingActions.OutdoorSensor] = room.OutdoorSensor ?? HeatingActions.NoEntity,
			// Never null: its presence tells the integration that an omitted slot is cleared, not kept.
			[HeatingActions.LeftOut] = room.LeftOut,
			[HeatingActions.CommandedByTheApp] = room.CommandedByTheApp,
			[HeatingActions.CycleLength] = room.CycleLength?.TotalSeconds,
			[HeatingActions.AwayTemperature] = room.AwayTemperature
		};

		if (room.Slow is { } slow)
		{
			fields[HeatingActions.RoomType] = slow.IsSlow ? HeatingActions.RoomTypeSlow : HeatingActions.RoomTypeFast;

			// A Fast room ignores the rest, so it is sent only for a Slow one. Learning drops the room to the band at once.
			if (slow.IsSlow)
			{
				fields[HeatingActions.SlowModel] = slow.Figures is null ? HeatingActions.SlowModelLearning : HeatingActions.SlowModelLearnt;
				fields[HeatingActions.DeadTime] = slow.Figures?.DeadTime.TotalSeconds;
				fields[HeatingActions.Lag] = slow.Figures?.Lag.TotalSeconds;
				fields[HeatingActions.FullOutputRise] = slow.Figures is { } figures ? Math.Round(figures.Rise, 1) : null;
				// Sent whenever the room is learnt, so figures that agree again replace the longer ones.
				fields[HeatingActions.WarmUpDeadTime] = slow.WarmUpFigures?.DeadTime.TotalSeconds;
				fields[HeatingActions.WarmUpLag] = slow.WarmUpFigures?.Lag.TotalSeconds;
				fields[HeatingActions.WarmUpFullOutputRise] = slow.WarmUpFigures is { } warmUp ? Math.Round(warmUp.Rise, 1) : null;
				fields[HeatingActions.FloorRisePerDegree] = slow.Figures?.FloorRisePerDegree is { } perDegree ? Math.Round(perDegree, 2) : null;
				fields[HeatingActions.FloorSensor] = slow.FloorSensor ?? HeatingActions.NoEntity;
				fields[HeatingActions.FloorLimit] = slow.FloorSensor is null ? null : slow.FloorLimit;
			}
		}

		return Send(HeatingActions.Domain, HeatingActions.SetRegulation, room.Thermostat, fields, token);
	}

	/// <summary>Places the room's thermostat in another area, and carries back the sentence a refusal gave.</summary>
	public async Task<(ActionOutcome Outcome, string? Said)> MoveToAreaAsync(string thermostat, string area, CancellationToken token)
	{
		Dictionary<string, object?> fields = new(StringComparer.Ordinal) { [HeatingActions.Area] = area };

		(ActionOutcome Outcome, string? Said) answer =
			await _api.CallSayingWhyAsync(HeatingActions.Domain, HeatingActions.MoveToArea, thermostat, fields, token).ConfigureAwait(false);

		Write(HeatingActions.Domain, HeatingActions.MoveToArea, thermostat, fields, answer.Outcome);

		return answer;
	}

	/// <summary>The label ids the integration finds its rooms by.</summary>
	// No include label is left out of the call, so the integration keeps the one its first setup chose.
	public Task<ActionOutcome> SetLabelsAsync(string? includeLabel, string excludeLabel, CancellationToken token)
	{
		Dictionary<string, object?> fields = new(StringComparer.Ordinal) { [HeatingActions.ExcludeLabel] = excludeLabel };

		if (includeLabel is { Length: > 0 })
			fields[HeatingActions.IncludeLabel] = includeLabel;

		return Send(HeatingActions.Domain, HeatingActions.SetLabels, thermostat: null, fields, token);
	}

	/// <summary>The temperature the room holds now, through Home Assistant's own climate action rather than one of ours.</summary>
	/// <remarks>Nothing clamps it. The away mode's temperature is not a floor, so a
	/// temperature set below it is accepted and reaches the room.</remarks>
	public Task<ActionOutcome> SetTemperatureAsync(string thermostat, double temperature, CancellationToken token) =>
		Send(HeatingActions.ClimateDomain, HeatingActions.SetTemperature, thermostat,
			new Dictionary<string, object?>(StringComparer.Ordinal) { [HeatingActions.Temperature] = temperature }, token);

	/// <summary>The preset on the room's card, through Home Assistant's own climate action.</summary>
	public Task<ActionOutcome> SetPresetAsync(string thermostat, string preset, CancellationToken token) =>
		Send(HeatingActions.ClimateDomain, HeatingActions.SetPresetMode, thermostat,
			new Dictionary<string, object?>(StringComparer.Ordinal) { [HeatingActions.PresetMode] = preset }, token);

	/// <summary>A room with no reading takes on or off in a mode's place, and this is how it arrives.</summary>
	public Task<ActionOutcome> SwitchAsync(string thermostat, bool on, CancellationToken token) =>
		SetRegulationAsync(thermostat, switched: on ? HeatingActions.SwitchedOn : HeatingActions.SwitchedOff, token: token);

	/// <summary>Any warm-up and any timed hold end, and the room holds the temperature it was last set.</summary>
	public Task<ActionOutcome> ReturnToTargetAsync(string thermostat, CancellationToken token) =>
		Send(HeatingActions.Domain, HeatingActions.ReturnToTarget, thermostat,
			new Dictionary<string, object?>(StringComparer.Ordinal), token);
}
