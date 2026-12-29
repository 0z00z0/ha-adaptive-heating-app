using System.Globalization;
using System.Text.Json.Serialization;

using Adaptive.HomeAssistant;

using NetDaemon.Client.HomeAssistant.Model;
using NetDaemon.Client.Internal.HomeAssistant.Commands;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>What the recorder holds for one entity, asked over the shared connection's own message call.</summary>
internal static class HistoryQuery
{
	/// <summary>The recorder's rows for one entity between two moments, the state at the start included.</summary>
	public static Task<ReplyFromTheCore> AskForHistoryAsync(
		this CoreConnection core,
		string entityId,
		DateTimeOffset from,
		DateTimeOffset to,
		CancellationToken token)
	{
		ArgumentNullException.ThrowIfNull(core);
		ArgumentException.ThrowIfNullOrWhiteSpace(entityId);

		return core.SendAsync(
			new AskForHistory
			{
				StartTime = from.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
				EndTime = to.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
				EntityIds = [entityId]
			},
			token);
	}

	// Every row with its attributes: a climate entity's readings are attributes, and minimal_response drops them.
	private sealed record AskForHistory : CommandMessage
	{
		public AskForHistory() => Type = "history/history_during_period";

		[JsonPropertyName("start_time")]
		public string StartTime { get; init; } = string.Empty;

		[JsonPropertyName("end_time")]
		public string EndTime { get; init; } = string.Empty;

		[JsonPropertyName("entity_ids")]
		public IReadOnlyList<string> EntityIds { get; init; } = [];

		[JsonPropertyName("include_start_time_state")]
		public bool IncludeStartTimeState { get; init; } = true;

		[JsonPropertyName("significant_changes_only")]
		public bool SignificantChangesOnly { get; init; }

		[JsonPropertyName("minimal_response")]
		public bool MinimalResponse { get; init; }

		[JsonPropertyName("no_attributes")]
		public bool NoAttributes { get; init; }
	}
}
