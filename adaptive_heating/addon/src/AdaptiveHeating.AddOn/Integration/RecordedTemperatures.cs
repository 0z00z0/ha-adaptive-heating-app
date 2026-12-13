using System.Text.Json;

using AdaptiveHeating.Page.Presentation;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>Each thermostat's last three days as Home Assistant's recorder holds it, read over the one connection.</summary>
// Answers from what it holds and refreshes behind the answer: the dashboard asks every second and must never wait.
internal sealed class RecordedTemperatures : ITemperatureHistory
{
	private static readonly TimeSpan ReadAgainAfter = TimeSpan.FromMinutes(5);

	// Always the widest window any graph may ask for: the cache is keyed by thermostat alone and RoomGraph trims.
	private static readonly TimeSpan Window = TimeSpan.FromHours(GraphSpan.MostBack);

	private readonly Func<string, DateTimeOffset, DateTimeOffset, Task<ReplyFromTheCore>> _ask;
	private readonly Func<bool> _isLive;
	private readonly TimeProvider _time;
	private readonly ILogger<RecordedTemperatures> _logger;
	private readonly Lock _gate = new();
	private readonly Dictionary<string, Held> _held = new(StringComparer.Ordinal);
	private bool _failureTold;

	public RecordedTemperatures(CoreConnection core, TimeProvider time, ILogger<RecordedTemperatures> logger)
		: this(
			(thermostat, from, to) => core.AskForHistoryAsync(thermostat, from, to, CancellationToken.None),
			() => core.IsLive,
			time,
			logger)
	{
		ArgumentNullException.ThrowIfNull(core);
	}

	internal RecordedTemperatures(
		Func<string, DateTimeOffset, DateTimeOffset, Task<ReplyFromTheCore>> ask,
		Func<bool> isLive,
		TimeProvider time,
		ILogger<RecordedTemperatures> logger)
	{
		_ask = ask ?? throw new ArgumentNullException(nameof(ask));
		_isLive = isLive ?? throw new ArgumentNullException(nameof(isLive));
		_time = time ?? throw new ArgumentNullException(nameof(time));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	public IReadOnlyList<TemperatureSample> Since(string thermostat, DateTimeOffset from)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(thermostat);

		DateTimeOffset now = _time.GetUtcNow();
		Held held;

		lock (_gate)
		{
			held = _held.GetValueOrDefault(thermostat) ?? new Held([], DateTimeOffset.MinValue, false);

			if (!held.Reading && now - held.ReadAt >= ReadAgainAfter && _isLive())
				_held[thermostat] = held with { Reading = true };
			else
				return held.Samples;
		}

		_ = ReadAsync(thermostat, now - Window, now, held);

		return held.Samples;
	}

	private async Task ReadAsync(string thermostat, DateTimeOffset from, DateTimeOffset now, Held before)
	{
		// Stamped on failure too, so a failed read waits out the same five minutes as a good one.
		Held after = before with { ReadAt = now, Reading = false };

		try
		{
			ReplyFromTheCore reply = await _ask(thermostat, from, now).ConfigureAwait(false);

			if (reply is { Succeeded: true, Result: { } result })
			{
				after = new Held(Read(result, thermostat), now, false);
				_failureTold = false;
			}
			else
			{
				Failed(thermostat, null, reply.Code, reply.Said);
			}
		}
		catch (Exception failure)
		{
			Failed(thermostat, failure, failure.GetType().Name, failure.Message);
		}

		lock (_gate)
			_held[thermostat] = after;
	}

	// The first failure at Warning, the rest at Debug until a read succeeds.
	private void Failed(string thermostat, Exception? failure, string? code, string? said)
	{
		LogLevel level = _failureTold ? LogLevel.Debug : LogLevel.Warning;
		_failureTold = true;

		_logger.Log(level, failure, "Reading the history of {Thermostat} failed: {Code} {Said}", thermostat, code, said);
	}

	/// <summary>The recorder's compressed rows: s the state, a the attributes, lu and lc in epoch seconds.</summary>
	internal static IReadOnlyList<TemperatureSample> Read(JsonElement result, string thermostat)
	{
		if (result.ValueKind != JsonValueKind.Object
			|| !result.TryGetProperty(thermostat, out JsonElement rows)
			|| rows.ValueKind != JsonValueKind.Array)
			return [];

		List<TemperatureSample> samples = [];

		foreach (JsonElement row in rows.EnumerateArray())
		{
			if ((Number(row, "lu") ?? Number(row, "lc")) is not { } seconds)
				continue;

			DateTimeOffset at = DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));
			bool answering = row.TryGetProperty("s", out JsonElement state)
				&& state.ValueKind == JsonValueKind.String
				&& state.GetString() is not ("unavailable" or "unknown");

			JsonElement attributes = row.TryGetProperty("a", out JsonElement found) ? found : default;

			samples.Add(answering
				? new TemperatureSample(at, Number(attributes, HeatingActions.CurrentTemperatureAttribute), Number(attributes, HeatingActions.TargetTemperatureAttribute))
				: new TemperatureSample(at, null, null));
		}

		return samples;
	}

	private static double? Number(JsonElement holder, string name) =>
		holder.ValueKind == JsonValueKind.Object
		&& holder.TryGetProperty(name, out JsonElement value)
		&& value.ValueKind == JsonValueKind.Number
			? value.GetDouble()
			: null;

	private sealed record Held(IReadOnlyList<TemperatureSample> Samples, DateTimeOffset ReadAt, bool Reading);
}
