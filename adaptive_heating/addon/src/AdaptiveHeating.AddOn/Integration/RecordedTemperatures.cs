using System.Text.Json;

using AdaptiveHeating.Page.Presentation;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>Each thermostat's last day as Home Assistant's recorder holds it, read over the one connection.</summary>
// Answers from what it holds and refreshes behind the answer: the dashboard asks every second and must never wait.
internal sealed class RecordedTemperatures : ITemperatureHistory
{
	private static readonly TimeSpan ReadAgainAfter = TimeSpan.FromMinutes(5);

	private readonly CoreConnection _core;
	private readonly TimeProvider _time;
	private readonly ILogger<RecordedTemperatures> _logger;
	private readonly Lock _gate = new();
	private readonly Dictionary<string, Held> _held = new(StringComparer.Ordinal);

	public RecordedTemperatures(CoreConnection core, TimeProvider time, ILogger<RecordedTemperatures> logger)
	{
		_core = core ?? throw new ArgumentNullException(nameof(core));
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

			if (!held.Reading && now - held.ReadAt >= ReadAgainAfter && _core.IsLive)
				_held[thermostat] = held with { Reading = true };
			else
				return held.Samples;
		}

		_ = ReadAsync(thermostat, from, now, held);

		return held.Samples;
	}

	private async Task ReadAsync(string thermostat, DateTimeOffset from, DateTimeOffset now, Held before)
	{
		Held after = before with { Reading = false };

		try
		{
			ReplyFromTheCore reply = await _core.AskForHistoryAsync(thermostat, from, now, CancellationToken.None).ConfigureAwait(false);

			if (reply is { Succeeded: true, Result: { } result })
				after = new Held(Read(result, thermostat), now, false);
			else
				_logger.LogDebug("No history for {Thermostat}: {Code} {Said}", thermostat, reply.Code, reply.Said);
		}
		catch (Exception failure)
		{
			_logger.LogDebug(failure, "Reading the history of {Thermostat} failed.", thermostat);
		}

		lock (_gate)
			_held[thermostat] = after;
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
