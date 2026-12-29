using YamlDotNet.Serialization;

namespace Adaptive.Settings;

/// <summary>One room. Every settings property is a nullable twin of <see cref="AreaSettings"/>: null inherits.</summary>
public class AreaConfig
{
	/// <summary>HA registry area id (the slug), not the display name. Drives discovery and keys every setting.</summary>
	public string? AreaId { get; set; }

	// A hand-picked list is the slot's whole set: no label, no discovery and no exclusion re-filters it, and it
	// reaches the integration too. Null lets discovery find them. An empty heater list reads as null; an empty
	// sensor list means the room has none.
	public List<string>? Heaters { get; set; }

	public List<string>? TemperatureSensors { get; set; }

	// Read by the house-mode rules only. As the temperature sensors: null discovers, an empty list is none.
	public List<string>? MotionSensors { get; set; }

	public string? WindowSensor { get; set; }

	public string? PowerSensor { get; set; }

	// True: no power sensor, even one discovery would find. Null is discovery.
	public bool? NoPowerSensor { get; set; }

	/// <summary>The room this one takes its reading from, by area id, where it has no sensor of its own.</summary>
	public string? Neighbour { get; set; }

	// Paused rooms are heated as in Away; held rooms keep their temperature through a mode or period change.
	public List<string>? PauseWhenOn { get; set; }

	public bool? PauseWhenOnInverted { get; set; }

	public List<string>? HoldWhenOn { get; set; }

	public bool? HoldWhenOnInverted { get; set; }

	public List<string>? ExcludeEntities { get; set; }

	public double? AwayTemperature { get; set; }

	public double? BoostTemperature { get; set; }

	// Written as the room's own, so a later House tab change does not reach a new room.
	public static AreaConfig NewRoom(string areaId) =>
		new() { AreaId = areaId, Enabled = false, AwayTemperature = 5.0, BoostTemperature = 25.0 };

	// No value is on wherever the room can be set back; only a room switched off holds one.
	public bool? NightSetback { get; set; }

	// Option texts, which are their own ids. No value is Fast.
	public string? RoomType { get; set; }

	public string? FloorSensor { get; set; }

	public string? FloorType { get; set; }

	public double? FloorLimit { get; set; }

	/// <inheritdoc cref="AreaSettings.LowestNightTemperature"/>
	public double? LowestNightTemperature { get; set; }

	/// <summary>What this room holds instead of the house value, period by period.</summary>
	public List<RoomPeriodTemperature> PeriodTemperatures { get; set; } = [];

	public int? OverrideDurationMinutes { get; set; }

	/// <summary>Whether the engine commands this room at all. A room switched off is still observed and published.</summary>
	// Null only until the document is loaded, which fills it in.
	public bool? Enabled { get; set; }

	[YamlIgnore]
	public bool IsEnabled => Enabled ?? true;

	// A key into the document, never shown to a person: it cannot consult Home Assistant.
	[YamlIgnore]
	public string DisplayName => AreaId ?? "(unnamed area)";

	/// <summary>Merges this room's overrides onto <paramref name="defaults"/>. Pure: neither argument is mutated.</summary>
	public AreaSettings Effective(AreaSettings defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);

		return new AreaSettings
		{
			OverrideDurationMinutes = OverrideDurationMinutes ?? defaults.OverrideDurationMinutes,
			LowestNightTemperature = LowestNightTemperature ?? defaults.LowestNightTemperature,
			AwayTemperature = AwayTemperature ?? defaults.AwayTemperature,
			BoostTemperature = BoostTemperature ?? defaults.BoostTemperature
		};
	}
}

/// <summary>One room's temperature for one period of the day, in place of the house value.</summary>
public class RoomPeriodTemperature
{
	public string? PeriodId { get; set; }

	public double? Temperature { get; set; }

	[YamlIgnore]
	public bool IsEmpty => Temperature is null;
}
