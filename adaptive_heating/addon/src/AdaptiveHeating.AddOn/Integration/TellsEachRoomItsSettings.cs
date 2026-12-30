using System.Globalization;

using Adaptive.Settings;

using AdaptiveHeating.Planner;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>One room's own settings, as they travel to that room's thermostat.</summary>
/// <param name="Thermostat">The climate entity the call targets. The action names no room: the room is the target.</param>
internal sealed record RoomRegulation(
	string Thermostat,
	TimeSpan FreshWindow,
	IReadOnlyList<string>? Heaters,
	IReadOnlyList<string>? TemperatureSensors,
	string? WindowSensor,
	string? PowerSensor,
	string? Neighbour,
	string? OutdoorSensor,
	double AwayTemperature)
{
	/// <summary>What the room page left out of this room, always sent so the call names every room slot.</summary>
	public IReadOnlyList<string> LeftOut { get; init; } = [];

	/// <summary>The room's switch and the master switch are on, which is what lets an outlet switched on manually start a boost.</summary>
	public bool CommandedByTheApp { get; init; }

	/// <summary>The house's relay cycle; <c>null</c> leaves the room's own as it is.</summary>
	public TimeSpan? CycleLength { get; init; }

	/// <summary>Fast or Slow, and for a Slow room its model and floor; <c>null</c> sends nothing about either.</summary>
	public SlowRegulation? Slow { get; init; }
}

/// <summary>What a Slow room is sent beside its sensors. Figures are <c>null</c> while the room is learning.</summary>
internal sealed record SlowRegulation(
	bool IsSlow,
	SlowFigures? Figures,
	string? FloorSensor,
	double? FloorLimit)
{
	/// <summary>What a warm-up's start is planned on: the figures, lengthened while the newest fit disagrees.</summary>
	public SlowFigures? WarmUpFigures { get; init; }
}

/// <summary>Sends each room its own settings, and only where they have moved since the last send.</summary>
// A pass runs every minute, so sending unconditionally is an action per room per minute for nothing.
internal sealed class TellsEachRoomItsSettings
{
	private readonly Thermostats _thermostats;
	private readonly ILogger<TellsEachRoomItsSettings> _logger;

	// Keyed by the thermostat, which is the target, and holding what was sent rather than what was asked for.
	private readonly Dictionary<string, string> _sent = new(StringComparer.Ordinal);

	private string? _labelsSent;

	public TellsEachRoomItsSettings(Thermostats thermostats, ILogger<TellsEachRoomItsSettings> logger)
	{
		_thermostats = thermostats ?? throw new ArgumentNullException(nameof(thermostats));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	/// <summary>Sends every room whose settings differ from what it was last sent.</summary>
	/// <returns>The thermostats written to, in the order they were written.</returns>
	public async Task<IReadOnlyList<string>> SendWhatChangedAsync(
		IReadOnlyList<RoomRegulation> rooms,
		CancellationToken token)
	{
		ArgumentNullException.ThrowIfNull(rooms);

		List<string> written = [];

		foreach (RoomRegulation room in rooms)
		{
			string asked = Fingerprint(room);

			if (_sent.TryGetValue(room.Thermostat, out string? already) && string.Equals(already, asked, StringComparison.Ordinal))
				continue;

			ActionOutcome outcome = await _thermostats.SendRoomSettingsAsync(room, token).ConfigureAwait(false);

			// Only a call that went through is remembered, so a lost one is sent again on the next pass.
			if (outcome is not ActionOutcome.Called)
			{
				_logger.LogDebug("{Thermostat} was not given its settings ({Outcome}); the next pass tries again.", room.Thermostat, outcome);

				continue;
			}

			_sent[room.Thermostat] = asked;
			written.Add(room.Thermostat);
		}

		return written;
	}

	/// <summary>Sends the House tab's two label ids, where they moved since the last send.</summary>
	/// <returns>Whether a call went through.</returns>
	public async Task<bool> SendLabelsAsync(GlobalConfig global, CancellationToken token)
	{
		ArgumentNullException.ThrowIfNull(global);

		string? include = global.IncludeLabel;
		string exclude = global.ExcludeLabel ?? "";
		string asked = $"{include}|{exclude}";

		if (string.Equals(_labelsSent, asked, StringComparison.Ordinal))
			return false;

		if (await _thermostats.SetLabelsAsync(include, exclude, token).ConfigureAwait(false) is not ActionOutcome.Called)
			return false;

		_labelsSent = asked;

		return true;
	}

	/// <summary>Forgets what was sent, so the next pass sends every room its settings again.</summary>
	// A core restart drops whatever the thermostats were holding.
	public void TheConnectionCameBack()
	{
		_sent.Clear();
		_labelsSent = null;
	}

	private static string Fingerprint(RoomRegulation room) =>
		string.Join(
			'|',
			Number(room.FreshWindow.TotalSeconds),
			string.Join(',', room.Heaters ?? []),
			// Null is "detected" and empty is "none": two different instructions to the room.
			room.TemperatureSensors is { } sensors ? string.Join(',', sensors) : "detected",
			room.WindowSensor ?? "",
			room.PowerSensor ?? "",
			string.Join(',', room.LeftOut),
			room.CommandedByTheApp,
			room.Neighbour ?? "",
			room.OutdoorSensor ?? "",
			Number(room.AwayTemperature),
			room.CycleLength is { } cycle ? Number(cycle.TotalSeconds) : "",
			room.Slow is not { } slow ? "" : string.Join(
				',',
				slow.IsSlow,
				slow.Figures is { } figures ? $"{Number(figures.DeadTime.TotalSeconds)}/{Number(figures.Lag.TotalSeconds)}/{Number(figures.Rise)}/{figures.FloorRisePerDegree}" : "learning",
				slow.WarmUpFigures is { } warmUp ? $"{Number(warmUp.DeadTime.TotalSeconds)}/{Number(warmUp.Lag.TotalSeconds)}/{Number(warmUp.Rise)}" : "",
				slow.FloorSensor ?? "",
				slow.FloorLimit is { } limit ? Number(limit) : ""));

	private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
