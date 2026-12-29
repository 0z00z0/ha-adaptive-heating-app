using Adaptive.Engine;
using Adaptive.HomeAssistant;
using Adaptive.Settings;

using AdaptiveHeating.AddOn.Integration;

using NetDaemon.HassModel;

namespace AdaptiveHeating.AddOn.Settings;

/// <summary>The entities the document points at, and what the document is checked against.</summary>
internal static class WhatTheDocumentNames
{
	// Every domain a setting can name. The validator asks the house for these and nothing else, so an id in a domain
	// missing here reads as unknown. A test fails for each domain a page picker offers that is not listed.
	internal static readonly string[] Domains =
	[
		"input_select", "input_boolean", "sensor", "binary_sensor", "weather", "calendar", "switch", "climate", "sun",
		"person", "device_tracker", "media_player", "input_datetime", "time", "datetime"
	];

	/// <summary>Whether the document names this entity, which is what the connection has to be watching.</summary>
	/// <remarks>Asked for every entity in the house and every change, so nothing here allocates.</remarks>
	public static bool Names(GlobalConfig global, string entityId)
	{
		ArgumentNullException.ThrowIfNull(global);

		return Is(global.HouseMode?.EntityId, entityId)
			|| Is(global.PeriodSelect?.EntityId, entityId)
			|| Is(global.OutdoorSensor, entityId)
			|| Is(global.ForecastEntity, entityId)
			|| Is(global.ArrivalCalendar, entityId)
			|| Is(global.RecordCalendar, entityId);
	}

	private static bool Is(string? named, string entityId) =>
		named is { Length: > 0 } && string.Equals(named, entityId, StringComparison.Ordinal);

	/// <summary>What the house knows, or nothing known while the entity model's caches are not filled.</summary>
	public static ValidationContext CheckedAgainst(TheHouseAsItIs house, HeatingConfig document)
	{
		ArgumentNullException.ThrowIfNull(house);
		ArgumentNullException.ThrowIfNull(document);

		return new ValidationContext
		{
			// Null and empty mean different things: null leaves every referential check unrun, empty would fail
			// each one. Only null says the question was never put.
			KnownEntityIds = house.IsUp ? [.. Domains.SelectMany(house.EntityIdsInDomain)] : null,
			KnownAreaIds = house.Registry is { } areas ? new HaAreaRegistry(areas).AreaIds : null,
			OurOwnEntityIds = house.IsUp ? OurOwn(house) : null,
			LiveSelectOptions = ReadSelectOptions(house.Context, document.Global.HouseMode?.EntityId),
			LivePeriodSelectOptions = ReadSelectOptions(house.Context, document.Global.PeriodSelect?.EntityId),
			KnownLabelIds = house.Registry is { } registry ? [.. registry.KnownLabels().Select(label => label.Id)] : null
		};
	}

	/// <summary>The live <c>options</c> of a select, or <c>null</c> when there is no select, no connection, or no readable attribute.</summary>
	private static IReadOnlyCollection<string>? ReadSelectOptions(IHaContext? ha, string? entityId)
	{
		if (ha is null || entityId is not { Length: > 0 })
			return null;

		try
		{
			IReadOnlyList<string> options = ha.GetState(entityId).AttrStringList("options");

			return options.Count > 0 ? options : null;
		}
		catch (InvalidOperationException)
		{
			// NetDaemon's state cache throws until its first connection to HA completes.
			return null;
		}
	}

	/// <summary>This integration's own thermostats, which are rooms and never a room's heater.</summary>
	private static IReadOnlyCollection<string> OurOwn(TheHouseAsItIs house) =>
		[.. house.EntityIdsInDomain(HeatingActions.ClimateDomain)
			.Where(id => string.Equals(house.About(id).Platform, HeatingActions.Domain, StringComparison.OrdinalIgnoreCase))];
}
