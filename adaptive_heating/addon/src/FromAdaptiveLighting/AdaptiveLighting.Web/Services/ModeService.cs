using AdaptiveLighting.Configuration;
using AdaptiveLighting.Engine;

using NetDaemon.HassModel.Entities;

namespace Adaptive.Engine;

/// <summary>One live option of the house-mode select, with the single kind and reset summary the config gave it.</summary>
public sealed record HouseModeOptionView(
	string Value,
	ModeKind Kind,
	bool IsCurrent,
	string? ClampPeriod,
	string? ResetSummary);

/// <summary>The derived house state the modes produce: the same <c>ActiveKind</c> the engine's <see cref="Engine.ModeMonitor"/> reads.</summary>
public sealed record HouseDerivedState(ModeKind ActiveKind, bool IsAvailable);

/// <summary>The house-mode select as the Modes page shows it: its options, current value, and Normal-fallback note.</summary>
public sealed record HouseModeView(
	string Entity,
	string? CurrentValue,
	IReadOnlyList<HouseModeOptionView> Options,
	bool NoNormalOption,
	string? NormalFallbackValue,
	bool IsAvailable);

/// <summary>One room the document names, as the dashboard counts it.</summary>
public sealed record RoomView(string? AreaId, string Name, bool IsEnabled);

/// <summary>Reads the house mode and the master switch, and sets the house mode.</summary>
// Every entity id is re-resolved from the document, never taken from a caller.
public sealed class ModeService
{
	// Asked on every read: the add-on's model of the house comes and goes with the connection.
	private readonly Func<IHaContext?> _ha;
	private readonly HaCatalog _catalog;
	private readonly HeatingDocumentHost _engine;
	private readonly ILogger<ModeService> _logger;

	/// <summary>Whether Home Assistant's state cache answered the last time this service asked.</summary>
	// Kestrel serves before NetDaemon connects, so false is a state to render, never an error.
	public bool IsHomeAssistantReady { get; private set; } = true;

	/// <summary>Creates the service over the document host the page writes through.</summary>
	public ModeService(Func<IHaContext?> ha, HaCatalog catalog, HeatingDocumentHost engine, ILogger<ModeService> logger)
	{
		ArgumentNullException.ThrowIfNull(engine);

		_ha = ha ?? throw new ArgumentNullException(nameof(ha));
		_catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
		_engine = engine;
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	/// <summary>The live configuration document, as the host last read or wrote it.</summary>
	private HeatingConfig Config => _engine.Current;

	/// <summary>The master switch as the document holds it.</summary>
	public bool AdaptiveHeatingOn => Config.Global.Enabled;

	/// <summary>The house-mode select's live options and current value, or <c>null</c> when none is configured.</summary>
	/// <remarks>The options are the live ones unioned with the configured, so a disconnected HA cannot blank a known one.</remarks>
	public HouseModeView? GetHouseMode()
	{
		// Before the return, or a stale false never clears in a house without a select. Nothing else resets it.
		IsHomeAssistantReady = true;

		HouseModeConfig? houseMode = Config.Global.HouseMode;
		if (houseMode?.Entity is not { Length: > 0 } entity)
			return null;

		EntityState? state = TryGetState(entity);
		var current = state.AsUsableState();

		var values = _catalog.SelectOptionsOf(entity)
			.Concat(houseMode.Options.Select(option => option.Value))
			.Where(value => !string.IsNullOrWhiteSpace(value))
			.Select(value => value.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();

		var options = values
			.Select(value =>
			{
				HouseModeOptionConfig? option = houseMode.OptionFor(value);
				ModeKind kind = option?.Kind ?? ModeKind.Normal;

				var clamp = kind == ModeKind.Sleep
					? HouseModeConfig.SleepClampPeriodFor(option ?? new HouseModeOptionConfig { Value = value }, Config.Periods)?.Name
					: null;
				var resetSummary = kind == ModeKind.Normal ? null : ResetSummary(option, houseMode, Config.Periods, Config.Global.BoostMinutes);

				return new HouseModeOptionView(
					value,
					kind,
					current is not null && string.Equals(value, current, StringComparison.OrdinalIgnoreCase),
					clamp,
					resetSummary);
			})
			.ToList();

		// No Normal option means no reset target at all; the engine no-ops instead of falling back to a tagged one.
		// Sourced from NormalOption so the banner, the cards and the engine agree.
		var noNormal = values.Count > 0 && houseMode.NormalOption is null;

		return new HouseModeView(
			entity,
			current,
			options,
			noNormal,
			houseMode.NormalOption?.Value,
			IsAvailable: state is not null);
	}

	private const string StaysUntilSwitchedBack = "stays until you switch the house back yourself";

	private static string ResetSummary(
		HouseModeOptionConfig? option,
		HouseModeConfig houseMode,
		IReadOnlyList<TimePeriodConfig> periods,
		int boostMinutes)
	{
		// Asked off the trigger fields, so an early return builds no sentence it throws away. This runs per option
		// on a page that ticks once a second.
		string? periodId = Blank(option?.ResetOnPeriodStartId);
		var onPresence = option?.ResetOnPresence == true;

		if (option?.Kind is ModeKind.Boost)
		{
			if (houseMode.HomeAssistantDecides || houseMode.NormalOption?.Value is not { Length: > 0 } back)
				return "stays until the house mode is changed";

			string after = $"switches back to {back} after {AdaptiveLighting.Web.Presentation.TokenFormat.DurationInWords(boostMinutes)}";

			return periodId is null ? after : $"{after}, or when '{periods.ByKey(periodId)?.Name ?? periodId}' starts";
		}

		if (periodId is null && !onPresence)
			return StaysUntilSwitchedBack;

		// ModeAuthority.Dormant counts these same triggers as stood down, so describing them as live would have the
		// card and the dormant-rules notice contradict each other on one page.
		if (houseMode.HomeAssistantDecides)
			return $"{StaysUntilSwitchedBack} — its automatic reset rules are paused while Home Assistant decides the mode";

		var parts = new List<string>(2);

		if (periodId is not null)
		{
			string named = periods.ByKey(periodId)?.Name ?? periodId;

			parts.Add($"when '{named}' starts");
		}

		if (onPresence)
		{
			var where = option!.ResetPresenceSensors.Count > 0
				? $"{option.ResetPresenceSensors.Count} chosen {(option.ResetPresenceSensors.Count == 1 ? "sensor" : "sensors")}"
				: "any room's motion";
			parts.Add($"on presence ({where}, after {option.ResetPresenceGraceMinutes} min)");
		}

		// With no Normal option the engine has nothing to reset to and the trigger will not fire.
		return houseMode.NormalOption?.Value is { Length: > 0 } normal
			? $"switches back to {normal} {string.Join("; ", parts)}"
			: $"would switch back {string.Join("; ", parts)}, but no option is marked Normal — fix this under Configuration → House modes";
	}

	private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

	/// <summary>The derived house state the live hero shows.</summary>
	// Only downgrades IsHomeAssistantReady, so a call after GetHouseMode cannot mask a disconnection.
	public HouseDerivedState GetHouseState()
	{
		HouseModeConfig? houseMode = Config.Global.HouseMode;

		HouseModeOptionConfig? currentOption = null;
		if (houseMode?.Entity is { Length: > 0 } entity)
			currentOption = houseMode.OptionFor(TryGetState(entity).AsUsableState());

		return new HouseDerivedState(currentOption?.Kind ?? ModeKind.Normal, IsHomeAssistantReady);
	}

	/// <summary>The rooms the document names, in document order, so a room a disconnected Home Assistant never reported still counts.</summary>
	public IReadOnlyList<RoomView> GetRooms()
	{
		HeatingConfig config = Config;

		return
		[
			.. config.Areas.Select(area => new RoomView(
				area.AreaId,
				AreaNaming.DisplayName(area, _catalog.AreaRegistry),
				area.IsEnabled))
		];
	}

	/// <summary>Sets the house mode, re-resolving the entity from config and checking the option against the select's live options.</summary>
	/// <returns><c>true</c> when the call was dispatched; <c>false</c> when refused or HA is not connected.</returns>
	public bool SelectHouseMode(string option)
	{
		ArgumentNullException.ThrowIfNull(option);

		if (Config.Global.HouseMode?.Entity is not { Length: > 0 } entity)
		{
			_logger.LogWarning("Refused to set the house mode: no HouseMode.Entity is configured.");
			return false;
		}

		if (!string.Equals(entity.Domain(), "input_select", StringComparison.Ordinal))
		{
			_logger.LogWarning("Refused to set the house mode: {Entity} is not an input_select.", entity);
			return false;
		}

		if (!_catalog.SelectOptionsOf(entity).Any(live => live.SameName(option)))
		{
			_logger.LogWarning("Refused to set the house mode to '{Option}': it is not one of {Entity}'s live options.", option, entity);
			return false;
		}

		try
		{
			Ha.CallService("input_select", "select_option", ServiceTarget.FromEntity(entity), new { option = option.Trim() });
			_logger.LogInformation("Set the house mode {Entity} to {Option} from the heating web UI.", entity, option);
			return true;
		}
		catch (InvalidOperationException exception)
		{
			_logger.LogWarning(exception, "Could not set the house mode {Entity}: no connection to Home Assistant.", entity);
			return false;
		}
	}

	// IHaContext.GetState throws until NetDaemon's initial connection completes, which is no state, not a fault.
	private EntityState? TryGetState(string entityId)
	{
		try
		{
			return Ha.GetState(entityId);
		}
		catch (InvalidOperationException)
		{
			IsHomeAssistantReady = false;
			return null;
		}
	}

	private IHaContext Ha => _ha() ?? throw new InvalidOperationException("Home Assistant has not answered yet.");
}
