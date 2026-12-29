using YamlDotNet.Serialization;

namespace Adaptive.Settings;

/// <summary>
///     Root of the adaptive heating configuration document. One per add-on, bound from a YAML file whose
///     top-level key is the fully qualified name of this class.
/// </summary>
public class HeatingConfig
{
	public GlobalConfig Global { get; set; } = new();

	/// <summary>Baseline for every per-area knob. A <see cref="AreaConfig"/> overrides only what differs.</summary>
	public AreaSettings Defaults { get; set; } = new();

	/// <summary>The house-wide period table. Ordered by <see cref="TimePeriodConfig.Start"/> at resolution time, not here.</summary>
	public List<TimePeriodConfig> Periods { get; set; } = [];

	/// <summary>Areas are opt-in: a Home Assistant area absent from this list is never touched.</summary>
	public List<AreaConfig> Areas { get; set; } = [];

	/// <summary>How many areas the engine is meant to be commanding, which is the denominator of "n of m running".</summary>
	[YamlIgnore]
	public int ManagedAreaCount => Areas.Count(area => area.IsEnabled);

	/// <summary>The document a fresh installation starts from: no entity named, no room, no period.</summary>
	public static HeatingConfig CreateDefault() =>
		new()
		{
			Global = new GlobalConfig(),
			Defaults = new AreaSettings(),
			Periods = [],
			Areas = [],
		};
}

/// <summary>Settings that apply to the whole house, not to a single area.</summary>
public class GlobalConfig
{
	/// <summary>The master switch: <c>false</c> pauses every heating command in the house. No Home Assistant entity stands in for it.</summary>
	public bool Enabled { get; set; } = true;

	public HouseModeConfig? HouseMode { get; set; }

	public PeriodSelectConfig? PeriodSelect { get; set; }

	/// <summary>The house's outdoor temperature sensor. One house value: the same entity id goes to every room.</summary>
	public string? OutdoorSensor { get; set; }

	/// <summary>The weather entity a warm-up's forecast is read from.</summary>
	public string? ForecastEntity { get; set; }

	/// <summary>The calendar the planned arrivals are read from, by entity id, or <c>null</c> where none is chosen.</summary>
	public string? ArrivalCalendar { get; set; }

	/// <summary>The calendar each finished warm-up is written to, by entity id, or <c>null</c> where none is chosen.</summary>
	public string? RecordCalendar { get; set; }

	/// <summary>Whether a change carrying a parent context (another automation) counts as a hand.</summary>
	public bool TreatAutomationsAsManual { get; set; } = true;

	/// <summary>Whether every command to a thermostat is written to a file per thermostat under <c>log/commands</c> beside the document.</summary>
	public bool CommandLog { get; set; }

	/// <summary>The minimum log level, one of <see cref="LogLevelSetting.Accepted"/>; <c>null</c> keeps the host's own.</summary>
	/// <remarks>Any other text is a warning and is ignored.</remarks>
	public string? LogLevel { get; set; }

	/// <summary>The exclude label a document gets when nothing says otherwise.</summary>
	// Underscores, as in the label id Home Assistant generates: it slugs a hyphen to an underscore.
	public const string DefaultExcludeLabel = "adaptive_exclude";

	/// <summary>Id of the registry label marking an entity the engine must never touch.</summary>
	public string ExcludeLabel { get; set; } = DefaultExcludeLabel;

	/// <summary>
	///     Registry label id a heater or a temperature sensor must carry to be discovered; <c>null</c> is not picked
	///     yet and discovers nothing. The exclude label always wins over it.
	/// </summary>
	public string? IncludeLabel { get; set; }

	public string MotionLabel { get; set; } = string.Empty;

	public static readonly IReadOnlyList<string> DefaultMotionDeviceClasses = ["motion", "occupancy", "presence"];

	// Empty by default: the configuration binder appends to a non-empty default.
	public List<string> MotionDeviceClasses { get; set; } = [];

	// A view: serialised, it would write the fallback back as a choice.
	[YamlIgnore]
	public IReadOnlyList<string> EffectiveMotionDeviceClasses =>
		MotionDeviceClasses.Count > 0 ? MotionDeviceClasses : DefaultMotionDeviceClasses;

	/// <summary>How long any sensor, indoors or outdoors, may go without reporting before its reading is ignored.</summary>
	public int SensorStaleAfterMinutes { get; set; } = 240;

	/// <summary>Origins allowed to show this UI inside a frame. Empty leaves the framework's refusal untouched.</summary>
	public List<string> EmbedFrom { get; set; } = [];

	/// <summary>Whether the rooms have ever been proposed from the area registry.</summary>
	// Once set, the first setup never runs again; later passes only add new rooms.
	public bool AreasAutoDiscovered { get; set; }

	/// <summary>Area ids of rooms a person removed, which are never added again by themselves.</summary>
	public List<string> RemovedAreas { get; set; } = [];

	/// <summary>How long a Boost lasts, house mode or a room's card, before the room returns by itself.</summary>
	public int BoostMinutes { get; set; } = 60;

	/// <summary>How long each relay room's on-and-off cycle runs, sent to every room's thermostat.</summary>
	public int CycleMinutes { get; set; } = 15;
}

/// <summary>
///     Every knob an area can carry. <see cref="HeatingConfig.Defaults"/> supplies the baseline and
///     <see cref="AreaConfig"/> merges its nullable twins over it.
/// </summary>
public class AreaSettings
{
	/// <summary>How long a change made at the thermostat holds the room.</summary>
	public int OverrideDurationMinutes { get; set; } = 120;

	public double LowestNightTemperature { get; set; } = 15.0;

	/// <summary>What a room runs in Away where it sets nothing of its own, and the floor under a night setback.</summary>
	public double AwayTemperature { get; set; } = 5.0;

	/// <summary>What a room runs in Boost where it sets nothing of its own.</summary>
	public double BoostTemperature { get; set; } = 25.0;
}
