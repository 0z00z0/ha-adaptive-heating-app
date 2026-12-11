using Adaptive.Settings;

namespace Adaptive.Engine;

/// <summary>Sets the rooms up from the Home Assistant area registry on a house that has none, then adds each new one.</summary>
/// <remarks>The rules live in <see cref="AreaSetupService"/>; the timing and the once-only part live here.</remarks>
public sealed class AreaDiscoveryScheduler
{
	private readonly HeatingDocumentHost _host;
	private readonly ILogger<AreaDiscoveryScheduler> _logger;

	// Once per connection. The scan runs from the ordinary pass over the rooms, which runs every minute, so
	// without this a house whose Areas hold no labelled heater would propose nothing once a minute for ever.
	private int _scannedOnConnection = -1;

	private int _warnedOnConnection = -1;

	public AreaDiscoveryScheduler(HeatingDocumentHost host, ILogger<AreaDiscoveryScheduler> logger)
	{
		_host = host ?? throw new ArgumentNullException(nameof(host));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	/// <summary>Lets the next pass scan again on this connection, after the label it scans by was picked.</summary>
	public void LookAgain() => _scannedOnConnection = -1;

	/// <summary>Sets the rooms up on a document that has none, or adds the new ones to one that has, and writes them.</summary>
	/// <param name="timesOpened">Which connection this is, so one connection gets one first scan.</param>
	/// <param name="registry">The house's Areas.</param>
	/// <param name="resolver">What each Area holds.</param>
	/// <param name="ha">The house's entities, which name the people the first scan seeds.</param>
	/// <param name="newOnTheIntegration">Areas the integration has a room in that this app holds no room for.</param>
	/// <returns>The rooms proposed and written, empty where nothing was.</returns>
	// Never throws: the caller is a hosted service whose death would take the Home Assistant connection with it.
	public IReadOnlyList<string> ScanIfNeeded(
		int timesOpened,
		IAreaRegistry registry,
		AreaEntityResolver resolver,
		IHaContext? ha = null,
		IReadOnlyCollection<string>? newOnTheIntegration = null)
	{
		ArgumentNullException.ThrowIfNull(registry);
		ArgumentNullException.ThrowIfNull(resolver);

		try
		{
			HeatingConfig held = _host.Current;

			if (held.Global.AreasAutoDiscovered || held.Areas.Count > 0)
				return AddNew(timesOpened, registry, resolver, newOnTheIntegration ?? []);

			if (_scannedOnConnection == timesOpened)
				return [];

			return Scan(timesOpened, registry, resolver, ha);
		}
		catch (Exception failure) when (failure is not (OutOfMemoryException or StackOverflowException))
		{
			// The pass runs every minute; one warning per connection.
			if (_warnedOnConnection == timesOpened)
				return [];

			_warnedOnConnection = timesOpened;

			_logger.LogWarning(
				failure,
				"Room discovery failed and was abandoned; the document is unchanged and the rooms are proposed again on the next connection.");

			return [];
		}
	}

	private IReadOnlyList<string> Scan(int timesOpened, IAreaRegistry registry, AreaEntityResolver resolver, IHaContext? ha)
	{
		// Re-read, never the document a caller is holding: a save may have landed since.
		HeatingConfig config = _host.Store.Load();

		if (config.Global.AreasAutoDiscovered || config.Areas.Count > 0)
		{
			_scannedOnConnection = timesOpened;

			return [];
		}

		// Empty scope: this path only runs on a document with no rooms, so the plan is entirely NewAreas.
		SetupPlan plan = AreaSetupService.Plan(config, registry, resolver, []);

		if (plan.NewAreas.Count == 0)
		{
			// The flag stays unset, so the next connection looks again.
			_scannedOnConnection = timesOpened;

			_logger.LogInformation(
				"No Home Assistant area holds a heater carrying the discovery label yet. Label one heater per room, then restart to look again.");

			return [];
		}

		AreaSetupService.Apply(config, plan);
		config.Global.AreasAutoDiscovered = true;

		// First setup only, never a re-run: an emptied list must stay empty next start.
		IReadOnlyList<string> seeded = ha is null ? [] : AreaSetupService.SeedPersons(config, ha);
		bool periodsSeeded = AdaptiveHeating.Core.StartingPeriods.SeedInto(config);

		// Never overwrites a select the household has already chosen.
		if (ha is not null && config.Global.HouseMode?.Entity is not { Length: > 0 })
		{
			config.Global.HouseMode = HouseModeAutoDetect.Detect(ha, _logger);

			foreach (HouseModeOptionConfig option in config.Global.HouseMode?.Options ?? [])
				AdaptiveHeating.Core.HouseModeSettings.ApplyKind(option, ModeKind.Normal);
		}

		SaveResult saved = _host.Save(config);

		if (!saved.Written)
		{
			_logger.LogWarning(
				"The {Count} rooms discovered were not written: {Message}", plan.NewAreas.Count, saved.Message);

			return [];
		}

		_scannedOnConnection = timesOpened;

		IReadOnlyList<string> proposed = [.. plan.NewAreas.Select(area => area.AreaId!)];

		_logger.LogInformation(
			"Discovered {Count} rooms from the area registry ({Rooms}), all switched off. Switch the ones to run on under Rooms.",
			proposed.Count, string.Join(", ", proposed.Select(Described)));

		if (periodsSeeded)
			_logger.LogInformation(
				"The schedule starts with {Count} periods: {Periods}. Change them on the Schedule tab.",
				config.Periods.Count, string.Join(", ", config.Periods.Select(period => $"{period.Name} {period.Start}")));

		if (seeded.Count > 0)
			_logger.LogInformation(
				"The house will show who is home from {Count} people ({Persons}); the house-mode dropdown is what "
				+ "decides whether the house is away. Change who under Configuration → House.",
				seeded.Count, string.Join(", ", seeded));

		return proposed;
	}

	// Waits for the integration's own room, so a heater moved to another Area moves its room instead of adding one.
	private IReadOnlyList<string> AddNew(
		int timesOpened,
		IAreaRegistry registry,
		AreaEntityResolver resolver,
		IReadOnlyCollection<string> newOnTheIntegration)
	{
		if (newOnTheIntegration.Count == 0)
			return [];

		// Against the held document first, so a pass with nothing new reads no file and writes nothing.
		if (NotHeld(_host.Current, AreaSetupService.Plan(_host.Current, registry, resolver, []), newOnTheIntegration).Count == 0)
			return [];

		HeatingConfig config = _host.Store.Load();
		List<AreaConfig> adding = NotHeld(config, AreaSetupService.Plan(config, registry, resolver, []), newOnTheIntegration);

		if (adding.Count == 0)
			return [];

		// The plan "set up rooms again" carries out, holding only the new rooms and rebuilding none.
		AreaSetupService.Apply(config, new SetupPlan(adding, [], []));

		SaveResult saved = _host.Save(config);

		if (!saved.Written)
		{
			if (_warnedOnConnection != timesOpened)
			{
				_warnedOnConnection = timesOpened;
				_logger.LogWarning("The {Count} new rooms were not written: {Message}", adding.Count, saved.Message);
			}

			return [];
		}

		IReadOnlyList<string> added = [.. adding.Select(area => area.AreaId!)];

		_logger.LogInformation(
			"Added {Count} new rooms ({Rooms}), switched off.", added.Count, string.Join(", ", added.Select(Described)));

		return added;
	}

	// A room a person removed stays removed.
	private static List<AreaConfig> NotHeld(HeatingConfig config, SetupPlan plan, IReadOnlyCollection<string> newOnTheIntegration) =>
		[.. plan.NewAreas.Where(area =>
			newOnTheIntegration.Contains(area.AreaId!)
			&& !config.Global.RemovedAreas.Contains(area.AreaId!, StringComparer.Ordinal))];

	private static string Described(string areaId) =>
		AreaAutoDiscovery.RoleOf(areaId) is { } role ? $"{areaId} ({role})" : areaId;
}
