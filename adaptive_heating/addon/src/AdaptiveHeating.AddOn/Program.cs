using System.Reactive.Concurrency;
using System.Reflection;

using Adaptive.Engine;
using Adaptive.HomeAssistant;
using Adaptive.Hosting;
using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.AddOn.Driving;
using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.AddOn.Reporting;
using AdaptiveHeating.AddOn.Settings;
using AdaptiveHeating.Page;
using AdaptiveHeating.Page.Presentation;
using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using AdaptiveLighting.Abstractions;
using AdaptiveLighting.Engine;
using AdaptiveLighting.Ha;
using AdaptiveLighting.Persistence;
using AdaptiveLighting.Web;
using AdaptiveLighting.Web.Services;

using Microsoft.Extensions.Localization;

using NetDaemon.HassModel;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// The settings document and the notes beside it live in the app's own persistent directory, which is the
// one thing on the box an update does not replace.
string documentPath = builder.Configuration[HeatingConfigPath.ConfigPathKey]
	?? throw new InvalidOperationException($"{HeatingConfigPath.ConfigPathKey} is not set in appsettings.json.");

// Sign-in, the connection to Home Assistant, the log, the notes, the command log and the languages. The
// household's zone comes back, and every time the app shows is read in it. The page's own words are English
// alone, so English is the one language offered.
TimeZoneInfo zone = builder.AddAdaptiveApp(
	new AdaptiveAppSettings
	{
		Name = "Adaptive Heating",
		Slug = "adaptive-heating",
		DocumentPath = documentPath,
		WhoMayChange = WhoMayChange.Administrators,
		IngressPort = WayIn.PortFrom(builder.Configuration["AdaptiveHeating:IngressPort"]),
		KeyRingPath = builder.Configuration["AdaptiveHeating:KeyRingPath"] ?? "/data/keys",
		Languages = ["en-GB"],
		CommandLogIsOn = services => services.GetRequiredService<HeatingDocumentHost>().Current.Global.CommandLog,
		FeedbackAddress = new Uri("https://github.com/0z00z0/ha-adaptive-heating/issues/new")
	},
	new HomeAssistantConnectionOptions
	{
		// What the heating reads: its thermostats, the calendars, the sun and what the document names, read from the
		// document each time so a changed entity choice takes effect without a restart.
		Watches = (services, entityId) =>
			WhatTheHeatingReads.Reads(entityId, services.GetRequiredService<HeatingDocumentHost>().Current.Global),
		HouseRead = (services, house) =>
		{
			// Read again once the registries answer, so a label stored by name is turned into its id, and the last-seen
			// cache is sampled from the model this connection filled.
			services.GetRequiredService<HeatingDocumentHost>().Reload();
			services.GetRequiredService<LastSeenService>().CameUp(house);
			services.GetRequiredService<ChangesAtTheThermostats>().CameUp(house);
			services.GetRequiredService<AreaSnapshotCache>().CameUp(house);
		},
		HouseGone = services =>
		{
			services.GetRequiredService<LastSeenService>().HasGone();
			services.GetRequiredService<ChangesAtTheThermostats>().HasGone();
			services.GetRequiredService<AreaSnapshotCache>().HasGone();
		}
	});

// The menu the frame draws.
builder.Services.AddSingleton(services =>
	HeatingMenu.Build(services.GetRequiredService<IStringLocalizer<AdaptiveHeating.Page.Resources.PageStrings>>()));

// The household's own clock: the one zone a boundary written as a wall time is decided on. The same zone as the
// log is stamped in; this one also says whether the zone was found, which the app raises a card about.
TheHouseholdClock household = TheHouseholdClock.From(CoreApi.SupervisorZone(), zone);

builder.Services.AddSingleton(household);

// A stamp made before this build was written to disk cannot have been made against a clock set from the
// network, because the software did not exist then.
NetworkSetClock stamps = new(TimeProvider.System, NetworkSetClock.BuiltAt(Assembly.GetExecutingAssembly()));

builder.Services.AddSingleton(stamps);
builder.Services.AddSingleton<IStampSource>(stamps);

builder.Services.AddSingleton(services =>
{
	DurableSettingsStore durable = DurableSettingsStore.Open(
		services.GetRequiredService<StateStoreRegistry>(),
		services.GetRequiredService<TimeProvider>(),
		// Nothing has been heard from the integration and no file was found, so the page opens on no rooms
		// and says so rather than showing an empty table as though it were a finished one.
		HeatingDocument.NothingHeardYet(),
		services.GetRequiredService<ILogger<DurableSettingsStore>>(),
		RoomTemperatures.FromTheDocument(
			() => services.GetRequiredService<HeatingDocumentHost>().Current,
			// Its own catalog: the page's is scoped to a circuit, and this store outlives every circuit.
			new HaCatalog(
				() => services.GetRequiredService<TheHouseAsItIs>().Context,
				() => services.GetRequiredService<TheHouseAsItIs>().Registry,
				services.GetRequiredService<ILoggerFactory>()),
			() =>
			{
				// The option actually in force, which an overlay entity can set without the select moving at all.
				HouseState house = services.GetRequiredService<TheHouseMode>().Now().State;

				return house.Forced?.OptionValue is { Length: > 0 } forced ? forced : house.ModeValue;
			},
			household.Zone,
			services.GetRequiredService<TimeProvider>()),
		stamps);

	stamps.ClockWasSet += durable.WhenTheClockIsSet;

	return durable;
});

// The document's own file, resolved once and server-side, so no request can influence what is written.
builder.Services.AddSingleton(services =>
	HeatingConfigPath.Resolve(
		builder.Configuration,
		builder.Environment.ContentRootPath,
		services.GetRequiredService<ILogger<HeatingConfigStore>>()));

builder.Services.AddSingleton(services =>
	new HeatingConfigStore(
		services.GetRequiredService<ConfigLocation>().Path,
		services.GetRequiredService<ILogger<HeatingConfigStore>>()));

// The one validated write path over that file: normalise, validate, refuse or write, read back, then ask for a
// pass. Every writer comes through it, and it carries the stamp check that refuses a write landing on a file
// another writer has moved on since.
builder.Services.AddSingleton(services =>
	new HeatingDocumentHost(
		services.GetRequiredService<HeatingConfigStore>(),
		document => WhatTheDocumentNames.CheckedAgainst(services.GetRequiredService<TheHouseAsItIs>(), document),
		() => services.GetRequiredService<ConnectionToTheIntegration>().OnePassPlease(),
		services.GetRequiredService<ILogger<HeatingDocumentHost>>(),
		services.GetRequiredService<ILogLevelControl>()));

// What the settings page's pickers offer, read from the app's own model of the house each time it is asked.
// A circuit's own IHaContext would have empty caches: only the model brought up per connection is filled.
builder.Services.AddScoped(services =>
{
	TheHouseAsItIs house = services.GetRequiredService<TheHouseAsItIs>();
	TheAreasOfTheHouse areas = services.GetRequiredService<TheAreasOfTheHouse>();

	return new HaCatalog(() => house.Context, () => house.Registry, services.GetRequiredService<ILoggerFactory>(), areas, areas);
});

// Lighting's mode service: the house card sets the house mode.
builder.Services.AddScoped(services =>
{
	TheHouseAsItIs house = services.GetRequiredService<TheHouseAsItIs>();

	return new ModeService(
		() => house.Context,
		services.GetRequiredService<HaCatalog>(),
		services.GetRequiredService<HeatingDocumentHost>(),
		services.GetRequiredService<ILogger<ModeService>>());
});

// The Areas as the engine asks them, and the two entity facts the area registry does not carry. The settings
// page reads this to group the rooms by floor, so it is registered under the interface as well.
builder.Services.AddSingleton<TheAreasOfTheHouse>();
builder.Services.AddSingleton<IAreaRegistry>(services => services.GetRequiredService<TheAreasOfTheHouse>());

builder.Services.AddSingleton(services =>
	new AreaDiscoveryScheduler(
		services.GetRequiredService<HeatingDocumentHost>(),
		services.GetRequiredService<ILogger<AreaDiscoveryScheduler>>()));

// Lighting's last-seen cache, in its last-seen folder beside the document: a sensor silent before a core restart
// stays silent after it.
builder.Services.AddEntityLastSeen();

// Who changed each thermostat, sorted as the change arrives; also the room event, which teaches it the app's own user.
builder.Services.AddSingleton(services =>
	new ChangesAtTheThermostats(
		new HaStatePublisher(
			() => services.GetRequiredService<TheHouseAsItIs>().Context,
			services.GetRequiredService<ILogger<HaStatePublisher>>()),
		services.GetRequiredService<ILogger<ChangesAtTheThermostats>>()));

// Each room's last change at its thermostat and who made it, in lighting's room-history note.
builder.Services.AddSingleton(services =>
	new RoomHistory(Placed(
		() => new RoomHistoryStore(services.GetRequiredService<StateStoreRegistry>(), services.GetRequiredService<ILoggerFactory>()),
		services,
		"Could not place the note recording each room's history, beside {Path}. Every room's history "
		+ "starts again as unknown after a restart.")));

// Each command sent to a thermostat is also written to the command log while the House tab's setting is on, in the
// file of the room that thermostat belongs to.
builder.Services.AddSingleton(services =>
{
	DurableSettingsStore settings = services.GetRequiredService<DurableSettingsStore>();

	return new Thermostats(
		services.GetRequiredService<CoreApi>(),
		services.GetRequiredService<CommandLog>(),
		thermostat => settings.Read().Rooms.FirstOrDefault(room => string.Equals(room.Thermostat, thermostat, StringComparison.Ordinal)),
		() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, household.Zone));
});

// Each room's own settings, sent against that room's own thermostat and only where they have moved.
builder.Services.AddSingleton<TellsEachRoomItsSettings>();

// Reading a calendar and adding an entry to one. Home Assistant offers nothing else for a calendar, which is
// what makes the record durable.
builder.Services.AddSingleton<Calendars>();

// Which integration keeps each calendar, read from the entity registry once per connection and only where the
// house reports a calendar at all.
builder.Services.AddSingleton(services =>
	new TheCalendarsOnOffer(services.GetRequiredService<TheHouseAsItIs>().About));

builder.Services.AddSingleton<TellsTheThermostats>(services =>
	new TellsTheThermostats(
		services.GetRequiredService<DurableSettingsStore>(),
		services.GetRequiredService<Thermostats>(),
		services.GetRequiredService<ILogger<TellsTheThermostats>>()));

builder.Services.AddSingleton<ISettingsStore>(services => services.GetRequiredService<TellsTheThermostats>());

// The dashboard tiles' last day, from Home Assistant's recorder.
builder.Services.AddSingleton<ITemperatureHistory>(services =>
	new RecordedTemperatures(
		services.GetRequiredService<CoreConnection>(),
		services.GetRequiredService<TimeProvider>(),
		services.GetRequiredService<ILogger<RecordedTemperatures>>()));

// The activity record: bounded, and journalled into a file beside the settings so a restart does not lose what
// the app did. Declared in the registry the settings file already uses, so one flusher covers both.
builder.Services.AddSingleton(services =>
	new ActivityJournal(
		services.GetRequiredService<StateStoreRegistry>(),
		services.GetRequiredService<TimeProvider>(),
		services.GetRequiredService<ILogger<ActivityJournal>>()));

builder.Services.AddSingleton<IActivityJournal>(services => services.GetRequiredService<ActivityJournal>());

builder.Services.AddSingleton(services =>
	new ActivityRecord(services.GetRequiredService<IActivityJournal>()));

builder.Services.AddSingleton<ITellsAPerson>(services =>
	new TellsAPerson(
		services.GetRequiredService<CoreApi>(),
		services.GetRequiredService<ILogger<TellsAPerson>>()));

// Home Assistant's own record of what happened in the house, which every report is written to as well.
builder.Services.AddSingleton<ITellsTheLogbook>(services =>
	new TellsTheLogbook(
		services.GetRequiredService<CoreApi>(),
		services.GetRequiredService<ILogger<TellsTheLogbook>>()));

builder.Services.AddSingleton(services =>
	new ReportsWhatHappened(
		services.GetRequiredService<ActivityRecord>(),
		services.GetRequiredService<ITellsAPerson>(),
		services.GetRequiredService<ITellsTheLogbook>(),
		// The record holds the room's id; what a person reads is looked up when the words are built, so a
		// rename shows at once and never splits one room's history in two.
		roomId => services.GetRequiredService<ISettingsStore>().Read().Rooms
			.FirstOrDefault(room => string.Equals(room.Id, roomId, StringComparison.Ordinal))?.Name ?? roomId,
		// The room's own entity, so the Activity panel beside a room shows that room's lines alone.
		roomId => services.GetRequiredService<ISettingsStore>().Read().Rooms
			.FirstOrDefault(room => string.Equals(room.Id, roomId, StringComparison.Ordinal))?.Thermostat,
		roomId => services.GetRequiredService<ISettingsStore>().Read().Rooms
			.FirstOrDefault(room => string.Equals(room.Id, roomId, StringComparison.Ordinal))?.AreaId,
		services.GetRequiredService<TheHouseholdClock>(),
		userId => services.GetRequiredService<ChangesAtTheThermostats>().PersonWords(userId),
		automation => services.GetRequiredService<ChangesAtTheThermostats>().AutomationWords(automation),
		services.GetRequiredService<ILogger<ReportsWhatHappened>>()));

// The room page's log fold reads the same record the logbook is written from.
builder.Services.AddSingleton<IRoomActivity>(services => services.GetRequiredService<ReportsWhatHappened>());

// The activity page and the dashboard's summary read that record too.
builder.Services.AddSingleton<IActivityRecord>(services => services.GetRequiredService<ReportsWhatHappened>());

// Lighting's read of the room event back from Home Assistant, which the dashboard draws.
builder.Services.AddSingleton<AreaSnapshotCache>();

builder.Services.AddSingleton(services =>
	new TheArrivals(
		services.GetRequiredService<Calendars>(),
		services.GetRequiredService<ReportsWhatHappened>(),
		services.GetRequiredService<ILogger<TheArrivals>>()));

// The warm-ups asked for and not yet written down, in a file beside the settings: a warm-up cannot be seen
// finishing from outside, so what was asked for has to survive a restart or the entry is lost. Declared in the
// registry the settings file already uses, so one flusher and one start-up report cover all three.
builder.Services.AddSingleton(services =>
	new WarmUpNote(
		services.GetRequiredService<StateStoreRegistry>(),
		services.GetRequiredService<TimeProvider>(),
		services.GetRequiredService<ILogger<WarmUpNote>>()));

builder.Services.AddSingleton(services =>
	new RecordsTheWarmUps(
		services.GetRequiredService<WarmUpNote>(),
		services.GetRequiredService<Calendars>(),
		services.GetRequiredService<ReportsWhatHappened>(),
		// The row holds the room's id; what a person reads is looked up when the entry is written, so a rename
		// shows at once and never splits one room's record in two.
		roomId => services.GetRequiredService<ISettingsStore>().Read().Rooms
			.FirstOrDefault(room => string.Equals(room.Id, roomId, StringComparison.Ordinal))?.Name ?? roomId));

// The house mode every room runs, read by lighting's rules from the selector the document names.
builder.Services.AddSingleton(services =>
{
	HaCatalog sun = new(
		() => services.GetRequiredService<TheHouseAsItIs>().Context,
		() => services.GetRequiredService<TheHouseAsItIs>().Registry,
		services.GetRequiredService<ILoggerFactory>());

	return new TheHouseMode(
		() => services.GetRequiredService<TheHouseAsItIs>().Context,
		services.GetRequiredService<TheAreasOfTheHouse>(),
		services.GetRequiredService<TheAreasOfTheHouse>(),
		() => services.GetRequiredService<HeatingDocumentHost>().Current,
		services.GetRequiredService<IScheduler>(),
		services.GetRequiredService<ILoggerFactory>(),
		// The sun the page reads too, so the engine and the page agree on when a period begins.
		() =>
		{
			(TimeOnly? sunrise, TimeOnly? sunset) = sun.SunTimesToday(household.Zone);
			return new SunTimes(sunrise, sunset);
		},
		Placed(
			() => new LastPeriodStore(
				documentPath,
				services.GetRequiredService<ILogger<LastPeriodStore>>(),
				services.GetRequiredService<StateStoreRegistry>()),
			services,
			"Could not place the note recording which circadian period the engine is in, beside {Path}. A period's "
			+ "house mode will be applied only at a boundary the engine is running to see."),
		household.Zone);
});

builder.Services.AddSingleton<IHouseModeStatus>(services => services.GetRequiredService<TheHouseMode>());
builder.Services.AddSingleton<IForeignChanges>(services => services.GetRequiredService<TheHouseMode>());

builder.Services.AddSingleton(services =>
	new DrivesTheRooms(
		services.GetRequiredService<ISettingsStore>(),
		services.GetRequiredService<Thermostats>(),
		services.GetRequiredService<CoreApi>(),
		PlannerDefaults.Standard,
		household,
		() => services.GetRequiredService<HeatingDocumentHost>().Current,
		services.GetRequiredService<ChangesAtTheThermostats>(),
		services.GetRequiredService<ReportsWhatHappened>(),
		services.GetRequiredService<TheArrivals>(),
		services.GetRequiredService<RecordsTheWarmUps>(),
		services.GetRequiredService<TheHouseMode>(),
		services.GetRequiredService<ILogger<DrivesTheRooms>>(),
		services.GetRequiredService<RoomHistory>(),
		services.GetRequiredService<IEntityLastSeen>(),
		services.GetRequiredService<ChangesAtTheThermostats>(),
		services.GetRequiredService<ManualSetPoints>()));

builder.Services.AddSingleton(services =>
	new ManualSetPoints(() => services.GetRequiredService<ConnectionToTheIntegration>().OnePassPlease()));

// A switched-on room that cannot be set up is told once, remembered across a restart in a note beside the settings.
builder.Services.AddSingleton(services =>
	new RoomsThatCannotBeSetUp(
		Placed(
			() => new AreaSetupMemoryStore(
				documentPath,
				services.GetRequiredService<ILogger<AreaSetupMemoryStore>>(),
				services.GetRequiredService<StateStoreRegistry>()),
			services,
			"Could not place the note recording which rooms have already been reported as impossible to set up, "
			+ "beside {Path}. Any such room will be reported again at every start."),
		services.GetRequiredService<ITellsAPerson>(),
		services.GetRequiredService<ILogger<RoomsThatCannotBeSetUp>>()));

// Lighting's recorder: the start and every save are rows of the record. No card: nothing here needs a person.
builder.Services.AddHostedService(services =>
	new EngineNoticeRecorder(
		services.GetRequiredService<HeatingDocumentHost>(),
		notice => _ = services.GetRequiredService<ReportsWhatHappened>().ReportAsync(
			notice.Kind is EngineNoticeKind.Started
				? HeatingReport.About(WhatHappened.Started, notice.At) with { Named = HalfVersions.AddOnVersion }
				: HeatingReport.About(WhatHappened.SettingsSaved, notice.At),
			CancellationToken.None),
		services.GetRequiredService<ILogger<EngineNoticeRecorder>>()));

builder.Services.AddSingleton<RoomsMovedInHomeAssistant>();
builder.Services.AddSingleton<ConnectionToTheIntegration>();
builder.Services.AddHostedService(services => services.GetRequiredService<ConnectionToTheIntegration>());

WebApplication app = builder.Build();

// Reading the settings is what opens the file, so it happens before the report rather than on the first
// request. Without the report a person cannot tell a restored setting from a fresh one after a deploy.
_ = app.Services.GetRequiredService<ISettingsStore>();

// Reading the record is what opens the journal, and it happens before the report for the same reason.
_ = app.Services.GetRequiredService<ActivityRecord>();

// The warm-ups awaiting the record open their own file the same way, so the report names all three.
_ = app.Services.GetRequiredService<RecordsTheWarmUps>();

// The room-history note and the last-seen cache are declared in the same registry, so the report names them too.
_ = app.Services.GetRequiredService<RoomHistory>();
_ = app.Services.GetRequiredService<LastSeenStore>();

// Reading the document opens its file and seeds it on a first run, and the resolve logs where that file is, so
// both happen before the start-up report rather than on the first request.
app.Services.GetRequiredService<HeatingDocumentHost>().Reload();

app.Services.GetRequiredService<StateStoreRegistry>().ReportRestored();

// The ingress guard, localization, sign-in, antiforgery and the static files.
app.UseAdaptiveApp();

// Lighting's frame rule: the document's embed list may show the page inside a dashboard card.
app.UseLightingFrameEmbedding();

app.MapRazorComponents<HeatingApp>().AddInteractiveServerRenderMode();

app.Run();

// Lighting's rule for the notes beside the document: a path one cannot be written beside costs that note, never the app.
T? Placed<T>(Func<T> open, IServiceProvider services, string warning) where T : class
{
	try
	{
		return open();
	}
	catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
	{
		services.GetRequiredService<ILoggerFactory>().CreateLogger("AdaptiveHeating.AddOn").LogWarning(exception, warning, documentPath);

		return null;
	}
}
