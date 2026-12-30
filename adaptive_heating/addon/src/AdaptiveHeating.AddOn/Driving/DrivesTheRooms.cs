using System.Collections.Concurrent;
using System.Globalization;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Integration;
using AdaptiveHeating.AddOn.Reporting;
using AdaptiveHeating.AddOn.Settings;
using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using AdaptiveLighting.Abstractions;
using AdaptiveLighting.Engine;

using ChangeOrigin = AdaptiveHeating.Planner.ChangeOrigin;

namespace AdaptiveHeating.AddOn.Driving;

/// <summary>What one pass decided, for the record and for a test to read.</summary>
/// <param name="Outdoor">The outdoor temperature the pass ran on, and where it came from.</param>
/// <param name="NextArrival">The arrival this pass planned against, or <c>null</c> where none is ahead.</param>
/// <param name="Recorded">How many finished warm-ups reached the record calendar on this pass.</param>
internal sealed record DrivingPass(
	HeatingMode Mode,
	HouseState House,
	int RoomsDriven,
	int Sent,
	OutdoorReading Outdoor,
	DateTimeOffset? NextArrival,
	int Recorded);

/// <summary>
/// One pass over the rooms: the mode in force resolved to an instruction per room, any warm-up that is due,
/// and what each room's own behaviour teaches.
/// </summary>
/// <remarks>
///     Nothing here decides a rule. The mode table, the precedence order, the warm-up
///     arithmetic and the two learning watchers all live in the planner; this reads the thermostats, hands the
///     planner numbers, and calls the actions its answers name.
/// </remarks>
internal sealed class DrivesTheRooms
{
	/// <summary>How far two temperatures may sit apart and still count as the same one. Half the thermostat's step.</summary>
	private const double SameTemperature = 0.25;

	/// <summary>How many rises one room keeps. A winter of them fits, and nothing reads the ones beyond it.</summary>
	private const int RisesKept = 400;

	/// <summary>What holds every room while the house is in a guest mode.</summary>
	internal const string GuestHold = "guest mode";

	internal const string OnTheRoomPage = "On the room page";

	private readonly ISettingsStore _store;
	private readonly Thermostats _thermostats;
	private readonly CoreApi _api;
	private readonly PlannerDefaults _defaults;
	private readonly TheHouseholdClock _household;
	private readonly Func<HeatingConfig> _document;
	private readonly ChangesAtTheThermostats _changes;
	private readonly ReportsWhatHappened _reports;
	private readonly TheArrivals _arrivals;
	private readonly RecordsTheWarmUps _record;
	private readonly TheHouseMode _houseMode;
	private readonly RoomHistory _history;
	private readonly IEntityLastSeen? _lastSeen;
	private readonly IStatePublisher? _publisher;
	private readonly ManualSetPoints _picked;
	private readonly ILogger _logger;
	private readonly Dictionary<string, RoomDriving> _driving = new(StringComparer.Ordinal);

	private HeatingMode? _modeReported;
	private bool _pausedLogged;
	private bool _reportedTheSensorsOut;
	private bool _reportedTheZone;

	// False at start, so a card left standing from before a restart is dismissed by the first pass that finds it gone.
	private bool _sensorsCardSettled;
	private bool _zoneCardSettled;
	private InForceRecord _inForce = InForceRecord.Empty;

	// What the last pass saw, so a period entering or the house mode moving is told from a steady pass.
	private GlobalConfig? _seenUnder;
	private string? _periodSeen;
	private ModeKind _kindSeen;
	private string? _modeValueSeen;

	// Lighting's keyed-by-value warning: once per preset name for the run.
	private readonly ConcurrentDictionary<string, byte> _unknownPresets = new(StringComparer.OrdinalIgnoreCase);

	/// <param name="changes">Who changed each thermostat, sorted as the change arrived.</param>
	public DrivesTheRooms(
		ISettingsStore store,
		Thermostats thermostats,
		CoreApi api,
		PlannerDefaults defaults,
		TheHouseholdClock household,
		Func<HeatingConfig> document,
		ChangesAtTheThermostats changes,
		ReportsWhatHappened reports,
		TheArrivals arrivals,
		RecordsTheWarmUps record,
		TheHouseMode houseMode,
		ILogger<DrivesTheRooms> logger,
		RoomHistory? history = null,
		IEntityLastSeen? lastSeen = null,
		IStatePublisher? publisher = null,
		ManualSetPoints? picked = null)
	{
		_publisher = publisher;
		_picked = picked ?? new ManualSetPoints();
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_thermostats = thermostats ?? throw new ArgumentNullException(nameof(thermostats));
		_api = api ?? throw new ArgumentNullException(nameof(api));
		_defaults = defaults ?? throw new ArgumentNullException(nameof(defaults));
		_household = household ?? throw new ArgumentNullException(nameof(household));
		_document = document ?? throw new ArgumentNullException(nameof(document));
		_changes = changes ?? throw new ArgumentNullException(nameof(changes));
		_reports = reports ?? throw new ArgumentNullException(nameof(reports));
		_arrivals = arrivals ?? throw new ArgumentNullException(nameof(arrivals));
		_record = record ?? throw new ArgumentNullException(nameof(record));
		_houseMode = houseMode ?? throw new ArgumentNullException(nameof(houseMode));
		_history = history ?? new RoomHistory(store: null);
		_lastSeen = lastSeen;
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	/// <summary>What each room is being told to hold, which is what the settings page states beside a room's settings.</summary>
	public InForceRecord InForce => _inForce;

	private GlobalConfig House => _document().Global;

	public async Task<DrivingPass> RunAsync(IReadOnlyList<EntityState> states, DateTimeOffset now, CancellationToken token)
	{
		ArgumentNullException.ThrowIfNull(states);

		HeatingDocument document = _store.Read();
		(HouseState house, DateTimeOffset? modeSince) = _houseMode.Now();
		// Every command this pass sends is logged as the pass's, in the house mode it ran in.
		using IDisposable saying = Thermostats.Because("pass over the rooms", house.ActiveModeName);
		HeatingMode mode = HouseModes.HeatingModeFor(house.ActiveKind);

		if (_modeReported != mode)
		{
			_modeReported = mode;

			await _reports
				.ReportAsync(HeatingReport.About(WhatHappened.ModeInForce, now) with { Named = mode.ToString() }, token)
				.ConfigureAwait(false);
		}

		await ReportTheHouseholdClockAsync(now, token).ConfigureAwait(false);

		OutdoorReading outdoor = await TheOutdoorTemperature
			.ReadAsync(states, OutdoorChoice.From(House), _api, now, _defaults, token, _lastSeen)
			.ConfigureAwait(false);

		await ReportTheOutdoorSensorsAsync(outdoor, now, token).ConfigureAwait(false);

		Dictionary<string, ThermostatNow> reporting = new(StringComparer.Ordinal);

		foreach (EntityState state in states)
		{
			if (ThermostatNow.From(state, now) is { } thermostat)
				reporting[thermostat.RoomId] = thermostat;
		}

		// Read before the rooms are driven, so a room reached on this pass is planned against the same arrival as
		// every other. A reading is taken again on its own cadence and stands between.
		DateTimeOffset? arrival = await _arrivals.NextAsync(document, states, now, token).ConfigureAwait(false);

		List<RoomSlice> rooms = [];
		Dictionary<string, Stamped<double>> told = new(StringComparer.Ordinal);
		Dictionary<string, RoomVerdict> verdicts = new(StringComparer.Ordinal);
		HeatingConfig config = _document();
		Dictionary<string, EntityState> byId = new(StringComparer.Ordinal);

		foreach (EntityState state in states)
			byId[state.EntityId] = state;
		bool moved = false;
		int driven = 0;
		int sent = 0;

		LogThePause(house.KillSwitchActive);

		// The only moments a preset is written: between them a card's own choice holds its room.
		bool boundary = ABoundaryWentBy(document.PeriodKeyInForce, house);

		if (boundary)
			_logger.LogInformation("A new period or house mode: every room's card is set to '{Preset}'.", RoomPresets.For(house.ActiveKind));

		// A house Boost the engine cannot write back to Normal has no end to show; a card Boost under it ends with it.
		bool houseBoostHolds = house.ActiveKind is ModeKind.Boost
			&& (config.Global.HouseMode is not { } houseMode || houseMode.HomeAssistantDecides || houseMode.NormalOption is null);

		foreach (RoomSlice room in document.Rooms)
		{
			AreaConfig? area = config.Areas.FirstOrDefault(candidate => string.Equals(candidate.AreaId, room.AreaId, StringComparison.Ordinal));
			RoomGates gates = RoomGates.Of(area, config, byId);

			// Lighting's one order. The master switch and a disabled room stop every command; the rooms are still read.
			HouseGate gate = HouseGates.FirstClosed(
				new HouseGateState(house.KillSwitchActive, gates.Enabled, house.ActiveKind, () => gates.PausedBy),
				HouseGate.KillSwitch,
				HouseGate.EntityOn);

			// A guest mode holds the room as a hold-while entity does; a paused room is heated as in Away.
			RoomGates applied = gate is HouseGate.SceneHold ? gates with { HeldBy = gates.HeldBy ?? GuestHold, PausedBy = null } : gates;

			RoomDriving driving = DrivingOf(room.Id);

			// The add-on's last command from the note, so its own write is not read as a hand after a restart.
			if (driving.LastCommanded is null && room.Commanded is { } last)
			{
				driving.LastCommanded = last;
				driving.CommandedAt = room.CommandedAt;
			}

			// Owed until a write takes, so a thermostat that was not reporting or refused is written on a later pass.
			if (boundary)
				driving.PresetOwedSince = now;

			// A preset chosen on the card after the boundary is the room's own, and the owed write gives way to it.
			if (driving.PresetOwedSince is { } owedSince
				&& reporting.GetValueOrDefault(room.Id)?.PresetSetAt is { } chosen && chosen > owedSince)
				driving.PresetOwedSince = null;

			TimeSpan boostLasts = TimeSpan.FromMinutes(config.Global.BoostMinutes);
			(ModeKind kind, DateTimeOffset? since, bool cardBoostEnded) =
				ModeOf(reporting.GetValueOrDefault(room.Id), house, modeSince, driving.PresetOwedSince is not null, now, boostLasts);
			HeatingMode roomMode = HouseModes.HeatingModeFor(kind);
			DateTimeOffset? boostUntil = roomMode is HeatingMode.Boost && since is { } boosted && !houseBoostHolds ? boosted + boostLasts : null;

			if (gate is HouseGate.KillSwitch or HouseGate.Disabled
				|| room.Thermostat is not { Length: > 0 }
				|| !reporting.TryGetValue(room.Id, out ThermostatNow? thermostat))
			{
				_picked.Discard(room.Id);
				verdicts[room.Id] = VerdictOf(room, applied, house, driving) with
				{
					BoostUntil = boostUntil,
					NotEvaluatedSince = reporting.GetValueOrDefault(room.Id)?.NotEvaluatedSince
				};
				rooms.Add(room);
				Publish(room, reporting.GetValueOrDefault(room.Id), gate, applied, house, roomMode, document.PeriodInForce, document.PeriodKeyInForce, byId, now);
				continue;
			}

			// One room that throws costs that room this pass; the room is kept as it was, and the rest are driven.
			try
			{
				if (cardBoostEnded)
					driving.PresetOwedSince ??= now;

				if (driving.PresetOwedSince is not null)
				{
					// A thermostat that takes no preset has no card choice to release.
					int written = thermostat.TakesAPreset ? await WriteThePresetAsync(room, house.ActiveKind, token).ConfigureAwait(false) : 0;

					if (written == 1 || !thermostat.TakesAPreset)
						driving.PresetOwedSince = null;

					sent += written;
				}

				driven++;
				RoomOutcome outcome = await DriveAsync(
						room, thermostat, gate is HouseGate.EntityOn ? HeatingMode.Away : roomMode, applied, since, now, outdoor, arrival, told,
						new Tonight(area, area?.Effective(config.Defaults) ?? config.Defaults, document, gate is HouseGate.EntityOn),
						aimsAtHighest: kind is ModeKind.OnTheWay && gate is not HouseGate.EntityOn && !ArrivalKnown, config.Periods, token)
					.ConfigureAwait(false);
				verdicts[room.Id] = VerdictOf(room, applied, house, driving) with
				{
					BoostUntil = boostUntil,
					NotEvaluatedSince = thermostat.NotEvaluatedSince,
					Outdoor = OutdoorOf(outdoor, thermostat, driving, now)
				};
				rooms.Add(outcome.Room);
				Publish(room, thermostat, gate, applied, house, roomMode, document.PeriodInForce, document.PeriodKeyInForce, byId, now);
				moved |= outcome.Moved;
				sent += outcome.Sent;
			}
			catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException or StackOverflowException))
			{
				_logger.LogError(exception, "Room {Room} threw on this pass; it is tried again on the next.", room.Name);

				if (!rooms.Any(kept => string.Equals(kept.Id, room.Id, StringComparison.Ordinal)))
					rooms.Add(room);
			}
		}

		if (moved)
			_store.Receive(document with { Rooms = KeepWhatThePageChanged(document, rooms) });

		_history.KeepOnly([.. document.Rooms.Select(room => room.Id)]);

		KeepWhatIsInForce(mode, modeSince, told, now);

		_store.ReceiveWhatTheRoomsAreDoing(_inForce, ReadingsFrom(reporting, now), verdicts);

		// After the rooms, so a warm-up whose deadline fell during this pass is written down with what its room
		// reads now rather than with what it read a minute ago.
		int recorded = await _record
			.WriteDownWhatFinishedAsync(document, states, reporting, now, token)
			.ConfigureAwait(false);

		return new DrivingPass(mode, house, driven, sent, outdoor, arrival, recorded);
	}

	// An entry that has begun and still runs counts: its arrival time is known, and the schedule holds from then on.
	private bool ArrivalKnown => _arrivals.Window.Arrivals.Count > 0;

	private RoomVerdict VerdictOf(RoomSlice room, RoomGates gates, HouseState house, RoomDriving driving) =>
		gates.Verdict with
		{
			MasterSwitchOff = house.KillSwitchActive,
			ArrivalKnown = ArrivalKnown,
			History = Shown(_history.For(room.Id)),
			CommandedAt = driving.CommandedAt,
			NightSetback = driving.SetbackWords,
			SetbackThermostatFloor = driving.SetbackThermostatFloor
		};

	// The same order DriveAsync and the integration fall back through.
	private (double Celsius, OutdoorSource From) OutdoorOf(OutdoorReading outdoor, ThermostatNow thermostat, RoomDriving driving, DateTimeOffset now)
	{
		double? seen = outdoor.From == OutdoorFrom.NothingChosen ? thermostat.Outdoor : outdoor.Temperature;

		if (seen is { } celsius)
			return (celsius, outdoor.From is OutdoorFrom.Forecast or OutdoorFrom.ForecastAhead ? OutdoorSource.Forecast : OutdoorSource.Sensor);

		return driving.LastOutdoor is { } last && now - last.At <= _defaults.LastOutdoorKeptFor
			? (last.Value, OutdoorSource.LastReading)
			: (_defaults.OutdoorNeverSeen, OutdoorSource.Assumed);
	}

	// A person is kept by user id and an automation by entity id, and named here, when shown, so a rename reads as the new name.
	private AreaHistory? Shown(AreaHistory? history) => history switch
	{
		{ ChangedByUserId: { Length: > 0 } userId } => history with { ChangedBy = _changes.PersonWords(userId) },
		{ ChangedByAutomationId: { Length: > 0 } automation } => history with { ChangedBy = _changes.AutomationWords(automation) },
		_ => history
	};

	/// <summary>Lighting's room event: fired when what the room is doing has changed, never on a steady pass.</summary>
	private void Publish(
		RoomSlice room,
		ThermostatNow? thermostat,
		HouseGate gate,
		RoomGates gates,
		HouseState house,
		HeatingMode roomMode,
		string? period,
		string? periodId,
		IReadOnlyDictionary<string, EntityState> states,
		DateTimeOffset now)
	{
		if (_publisher is null)
			return;

		RoomDriving driving = DrivingOf(room.Id);
		AreaState state = StateOf(thermostat, gate, gates, roomMode, driving, now);
		AreaHistory? history = Shown(_history.For(room.Id));

		AreaSnapshot snapshot = new(
			room.Name,
			state,
			TransitionReason.CircadianTick,
			house.ActiveKind,
			house.KillSwitchActive,
			period,
			thermostat?.Target,
			thermostat?.RoomTemperature,
			now,
			driving.CommandedAt,
			driving.HandChange is { } hand ? hand.Stamp.SetAt + gates.HandHoldsFor : null,
			driving.HandChange?.Stamp.SetAt,
			house.ModeValue,
			room.AreaId,
			gate switch
			{
				HouseGate.KillSwitch => AutoOnBlock.KillSwitch,
				HouseGate.Disabled => AutoOnBlock.Disabled,
				HouseGate.SceneHold => AutoOnBlock.SceneHold,
				HouseGate.EntityOn => AutoOnBlock.EntityOn,
				_ => AutoOnBlock.None
			},
			gates.PausedBy,
			room.LevelsFromRoom,
			house.Forced,
			gates.HeldBy is not null,
			gates.HeldBy,
			driving.LastSource?.ToString(),
			thermostat?.HeatersNotResponding,
			thermostat?.HeaterCount,
			history?.ChangedBy,
			history?.ChangedAt,
			LowBatteries(room, states),
			house.ActiveModeName,
			room.Id,
			periodId,
			history?.ChangedByUserId);

		if (snapshot.HasSameMeaningAs(driving.Published))
			return;

		snapshot = snapshot with { Reason = ReasonFor(driving.Published, snapshot) };
		driving.Published = snapshot;
		_publisher.Publish(snapshot);
	}

	private static AreaState StateOf(
		ThermostatNow? thermostat,
		HouseGate gate,
		RoomGates gates,
		HeatingMode roomMode,
		RoomDriving driving,
		DateTimeOffset now) =>
		gate switch
		{
			HouseGate.KillSwitch or HouseGate.Disabled => AreaState.Disabled,
			_ when thermostat is null => AreaState.NotReporting,
			HouseGate.SceneHold => AreaState.SceneHold,
			_ when gates.HeldBy is not null => AreaState.SceneHold,
			HouseGate.EntityOn => AreaState.Away,
			_ when thermostat.WarmUpRunning || thermostat.HoldUnexpiredAt(now) => AreaState.WarmingUp,
			_ when driving.HandChange is not null => AreaState.OverriddenOn,
			_ when roomMode is HeatingMode.Away => AreaState.Away,
			_ => AreaState.AutoActive
		};

	// What moved since the room's last event, in lighting's order of what matters most.
	private static TransitionReason ReasonFor(AreaSnapshot? before, AreaSnapshot now) =>
		before switch
		{
			null => TransitionReason.Startup,
			_ when (before.State is AreaState.Disabled) != (now.State is AreaState.Disabled) => TransitionReason.EnablementChanged,
			_ when before.Mode != now.Mode || before.HouseModeValue != now.HouseModeValue => TransitionReason.HouseModeChanged,
			_ when now.State is AreaState.OverriddenOn && before.State is not AreaState.OverriddenOn => TransitionReason.ManualOn,
			_ when before.State is AreaState.OverriddenOn && now.State is not AreaState.OverriddenOn => TransitionReason.OverrideExpired,
			_ when before.IsHeld != now.IsHeld => TransitionReason.SceneHold,
			_ when !(before.LowBatteries ?? []).SequenceEqual(now.LowBatteries ?? []) => TransitionReason.SensorBattery,
			_ => TransitionReason.CircadianTick
		};

	private static List<SensorBattery> LowBatteries(RoomSlice room, IReadOnlyDictionary<string, EntityState> states)
	{
		return
		[
			.. (room.Batteries ?? [])
				.Select(battery => battery.LowFrom(Read(battery.LowEntity), Read(battery.LevelEntity)))
				.OfType<SensorBattery>()
		];

		string? Read(string? entityId) =>
			entityId is not null && states.TryGetValue(entityId, out EntityState? state) ? state.State : null;
	}

	// Lighting's period entry, edge-triggered on the period's key with both known, or the house mode moving. The first
	// pass and the first after a save see no boundary: a save rebuilds the rules and is never a boundary that went by.
	private bool ABoundaryWentBy(string? period, HouseState house)
	{
		GlobalConfig global = House;
		bool steady = _seenUnder is not null && ReferenceEquals(_seenUnder, global);

		bool entered = period is { Length: > 0 }
			&& _periodSeen is { Length: > 0 }
			&& !string.Equals(period, _periodSeen, StringComparison.OrdinalIgnoreCase);
		bool houseMoved = house.ActiveKind != _kindSeen || !string.Equals(house.ModeValue, _modeValueSeen, StringComparison.Ordinal);

		_seenUnder = global;
		_periodSeen = period;
		_kindSeen = house.ActiveKind;
		_modeValueSeen = house.ModeValue;

		return steady && (entered || houseMoved);
	}

	/// <summary>The room's mode: the preset on its own card, else the house's; when that mode came into force; and
	/// whether a Boost chosen on the card has run its length.</summary>
	internal (ModeKind Kind, DateTimeOffset? Since, bool CardBoostEnded) ModeOf(
		ThermostatNow? thermostat,
		HouseState house,
		DateTimeOffset? modeSince,
		bool boundary,
		DateTimeOffset now,
		TimeSpan boostLasts)
	{
		// A boundary releases every held preset, so this pass runs the house's mode before the write echoes back.
		if (boundary || thermostat?.Preset is not { } preset || preset == RoomPresets.None)
		{
			// A card cleared manually under a house Boost runs Normal from that moment, until the house mode moves on.
			if (!boundary && house.ActiveKind is ModeKind.Boost && thermostat?.PresetSetAt is { } cleared && modeSince is { } began && cleared > began)
				return (ModeKind.Normal, cleared, false);

			return (house.ActiveKind, modeSince, false);
		}

		if (RoomPresets.KindOf(preset) is not { } kind)
		{
			if (_unknownPresets.TryAdd(preset, 0))
				_logger.LogWarning(
					"Thermostat {Entity} holds preset '{Value}', which the integration's preset list does not hold; the room follows the house mode.",
					thermostat.EntityId, preset);

			return (house.ActiveKind, modeSince, false);
		}

		// The card's Boost is timed from when it was chosen there, which the integration stores across a restart.
		if (kind is ModeKind.Boost && house.ActiveKind is not ModeKind.Boost
			&& thermostat.PresetSetAt is { } boosted && now >= boosted + boostLasts)
			return (house.ActiveKind, modeSince, true);

		// A preset chosen on the card is a change at the room, stamped when it was chosen.
		return (kind, thermostat.PresetSetAt is { } chosen && (modeSince is null || chosen > modeSince) ? chosen : modeSince, false);
	}

	/// <summary>The house's preset on a room's card, which releases whatever the card held.</summary>
	private async Task<int> WriteThePresetAsync(RoomSlice room, ModeKind kind, CancellationToken token)
	{
		ActionOutcome outcome = await _thermostats
			.SetPresetAsync(room.Thermostat!, RoomPresets.For(kind), token)
			.ConfigureAwait(false);

		return outcome == ActionOutcome.Called ? 1 : 0;
	}

	// The page writes a new Learnt or Slow instance, so a reference that moved since this pass read the document is a
	// change made on the page during the pass, and it wins over what the pass computed from the older one.
	private List<RoomSlice> KeepWhatThePageChanged(HeatingDocument started, List<RoomSlice> driven)
	{
		IReadOnlyList<RoomSlice> stored = _store.Read().Rooms;

		return
		[
			.. driven.Select(room =>
			{
				RoomSlice? before = started.Rooms.FirstOrDefault(candidate => string.Equals(candidate.Id, room.Id, StringComparison.Ordinal));
				RoomSlice? now = stored.FirstOrDefault(candidate => string.Equals(candidate.Id, room.Id, StringComparison.Ordinal));

				if (before is null || now is null)
					return room;

				RoomSlice kept = ReferenceEquals(now.Learnt, before.Learnt) ? room : room with { Learnt = now.Learnt };

				return ReferenceEquals(now.Slow, before.Slow) ? kept : kept with { Slow = now.Slow };
			})
		];
	}

	private void LogThePause(bool paused)
	{
		if (paused == _pausedLogged)
			return;

		_pausedLogged = paused;

		if (paused)
			_logger.LogInformation("The master switch pauses the heating: no thermostat is commanded until it is turned back on.");
		else
			_logger.LogInformation("The master switch lets the heating run again.");
	}

	private static Dictionary<string, RoomNow> ReadingsFrom(
		Dictionary<string, ThermostatNow> reporting,
		DateTimeOffset readAt)
	{
		Dictionary<string, RoomNow> readings = new(StringComparer.Ordinal);

		foreach (ThermostatNow thermostat in reporting.Values)
		{
			// A room publishing no target has no temperature line to show, and a zero here would read as one.
			if (thermostat.Target is not { } target)
				continue;

			readings[thermostat.RoomId] = new RoomNow(
				thermostat.RoomId,
				thermostat.RoomTemperature,
				target,
				thermostat.HeaterCommandedOn,
				readAt)
			{
				WarmingRate = thermostat.WarmingRate
			};
		}

		return readings;
	}

	/// <summary>Merges this pass's instructions into the record of what is in force, and says what it refused.</summary>
	private void KeepWhatIsInForce(
		HeatingMode mode,
		DateTimeOffset? modeSince,
		Dictionary<string, Stamped<double>> told,
		DateTimeOffset now)
	{
		_inForce = _inForce with
		{
			Mode = new Stamped<string>(mode.ToString(), Stamp.Certain(modeSince ?? now), ChangeOrigin.SettingsPage)
		};

		if (told.Count == 0)
			return;

		MergeOutcome merged = _inForce.Merge(told.Select(one => new ArrivingTemperature(one.Key, one.Value)));
		_inForce = merged.Record;

		foreach (RefusedChange refused in merged.Refused)
		{
			_logger.LogInformation(
				"{Room} keeps {Held} °C in force: {Arriving} °C was set earlier than that.",
				refused.RoomId, refused.TemperatureHeld, refused.ArrivingTemperature);
		}
	}

	/// <summary>A fresh connection to Home Assistant, after which whatever still holds is said again.</summary>
	/// <remarks>
	///     Home Assistant holds no cards after a core restart, and this side cannot see what it is still showing.
	///     Every card carries a stable id, so re-raising one replaces its own card rather than stacking a second.
	/// </remarks>
	public void TheConnectionCameBack()
	{
		_reportedTheSensorsOut = false;
		_arrivals.TheConnectionCameBack();
	}

	// Said once while it stays true, and again the next time it becomes true: a cabin whose outdoor sensors are
	// all dead would otherwise raise the same card every minute.
	/// <summary>Raises the card for a household zone that did not resolve, which nothing here can put right.</summary>
	private async Task ReportTheHouseholdClockAsync(DateTimeOffset now, CancellationToken token)
	{
		if (_household.Resolved)
		{
			if (!_zoneCardSettled)
				_zoneCardSettled = await _reports.SettledAsync(WhatHappened.HouseholdZoneNotResolved, null, token).ConfigureAwait(false);

			return;
		}

		_zoneCardSettled = false;

		if (_reportedTheZone)
			return;

		// Latched on the card arriving, never on the attempt. A card refused for want of a connection would
		// otherwise leave a household whose every wall time is wrong with no card at all.
		_reportedTheZone = await _reports
			.ReportAsync(
				HeatingReport.About(WhatHappened.HouseholdZoneNotResolved, now) with { Named = _household.Named },
				token)
			.ConfigureAwait(false);
	}

	private async Task ReportTheOutdoorSensorsAsync(OutdoorReading outdoor, DateTimeOffset now, CancellationToken token)
	{
		bool allOut = outdoor.From is OutdoorFrom.Forecast or OutdoorFrom.ForecastAhead or OutdoorFrom.Nothing;

		if (!allOut)
		{
			_reportedTheSensorsOut = false;

			if (!_sensorsCardSettled)
				_sensorsCardSettled = await _reports.SettledAsync(WhatHappened.OutdoorSensorsAllFailed, null, token).ConfigureAwait(false);

			return;
		}

		_sensorsCardSettled = false;

		if (_reportedTheSensorsOut)
			return;

		// Latched on the card arriving, never on the attempt. A card refused for want of a connection would
		// otherwise leave a cabin whose sensors were already out with no card at all.
		_reportedTheSensorsOut = await _reports
			.ReportAsync(
				HeatingReport.About(WhatHappened.OutdoorSensorsAllFailed, now) with
				{
					Named = outdoor.From is OutdoorFrom.Forecast or OutdoorFrom.ForecastAhead ? House.ForecastEntity : null,
					Against = outdoor.Temperature
				},
				token)
			.ConfigureAwait(false);
	}

	private sealed record RoomOutcome(RoomSlice Room, bool Moved, int Sent);

	/// <summary>What the night setback reads beyond the room itself.</summary>
	private sealed record Tonight(AreaConfig? Area, AreaSettings Settings, HeatingDocument Document, bool Paused);

	private async Task<RoomOutcome> DriveAsync(
		RoomSlice room,
		ThermostatNow thermostat,
		HeatingMode mode,
		RoomGates gates,
		DateTimeOffset? modeSince,
		DateTimeOffset now,
		OutdoorReading outdoor,
		DateTimeOffset? arrival,
		Dictionary<string, Stamped<double>> told,
		Tonight tonight,
		bool aimsAtHighest,
		IReadOnlyList<TimePeriodConfig> periods,
		CancellationToken token)
	{
		RoomDriving driving = DrivingOf(room.Id);
		Stamped<RoomInstruction>? asked = ModeTable.For(mode, !room.NoReadingAtAll, room.ModeTemperatures, room.ModeSwitches);

		// A held room keeps what it switched last; nothing new is asked of it until the hold lets go.
		if (room.NoReadingAtAll)
		{
			_picked.Discard(room.Id);

			return new RoomOutcome(
				room,
				false,
				gates.HeldBy is null ? await SwitchAsync(room, driving, asked, now, token).ConfigureAwait(false) : 0);
		}

		int sent = 0;
		RoomSlice before = room;
		double? outside = outdoor.From == OutdoorFrom.NothingChosen ? thermostat.Outdoor : outdoor.Temperature;

		if (outside is { } seen)
			driving.LastOutdoor = (now, seen);

		bool slow = RoomTypes.IsSlow(tonight.Area?.RoomType);

		// While a learning test runs it owns the room: no temperature, setback or warm-up is sent over its holds.
		if (room.Slow.Test is { } test)
		{
			(RoomSlice tested, bool running, int testSent) = await RunTheLearningTestAsync(room, thermostat, test, slow, tonight.Settings, now, token)
				.ConfigureAwait(false);

			room = tested;
			sent += testSent;

			if (running)
			{
				_picked.Discard(room.Id);
				RoomSlice learning = await LearnAsync(room, thermostat, driving, now, outside, slow, token).ConfigureAwait(false);

				return new RoomOutcome(learning, !ReferenceEquals(learning, before), sent);
			}
		}

		// The number moves under an unmoved stamp, so the record's entry is let go as a night setback's is.
		if (driving.AimsAtHighest != aimsAtHighest)
		{
			driving.AimsAtHighest = aimsAtHighest;
			Release(room.Id);
		}

		if (aimsAtHighest && asked is { } scheduled && room.HighestPeriodTemperature is { } highest)
			asked = new Stamped<RoomInstruction>(RoomInstruction.Holds(highest), scheduled.Stamp, scheduled.Origin);

		SetbackVerdict setback = mode is HeatingMode.Night && asked is { } night && !slow
			? NightSetback.Plan(SetbackInputs(room, thermostat, gates, tonight, night.Value.Temperature, outside, now), _defaults)
			: SetbackVerdict.None(slow ? NoSetback.SlowRoom : NoSetback.NotThisMode);
		bool wasSetBack = driving.SetbackTemperature is not null;

		// The setback keeps the night temperature's stamp, so a hand change wins as before; the record's entry is let
		// go where the number moves, or its own stamp would refuse the new one.
		if (driving.SetbackTemperature != setback.Plan?.Temperature)
		{
			driving.SetbackTemperature = setback.Plan?.Temperature;
			Release(room.Id);
		}

		bool setbackOn = tonight.Area is { NightSetback: not false };
		driving.SetbackWords = setbackOn ? StillToLearn(room, thermostat, setback) ?? SetbackWords(setback, now) : null;
		driving.SetbackThermostatFloor = setbackOn ? setback.ThermostatFloor : null;

		if (setback.Plan is { } plan && asked is { } nightly)
			asked = new Stamped<RoomInstruction>(RoomInstruction.Holds(plan.Temperature), nightly.Stamp, nightly.Origin);

		if (asked is { } instruction)
			sent += await HoldAsync(room, thermostat, driving, instruction, gates, modeSince, now, told, token).ConfigureAwait(false);
		else
			_picked.Discard(room.Id);

		if (room.CommandedAt != driving.CommandedAt)
			room = room with { Commanded = driving.LastCommanded, CommandedAt = driving.CommandedAt };

		RoomSlice after = await LearnAsync(room, thermostat, driving, now, outside, slow, token).ConfigureAwait(false);

		// Whatever mode is in force: an arrival is people coming to a cabin that has been standing cold, and the room
		// is warmed to what the schedule gives it when they are there. Where the dropdown decides, no period ahead is
		// known, so the one in force stands in.
		if (arrival is { } deadline)
		{
			double wanted = tonight.Area is { } area
				&& RoomTemperatures.ScheduledFor(area, tonight.Document.PeriodAt?.Invoke(deadline), periods) is { } atArrival
					? atArrival
					: after.TemperatureFor(HeatingMode.Home);

			sent += await WarmUpForTheArrivalAsync(after, thermostat, driving, deadline, wanted, now, outside, slow, token).ConfigureAwait(false);
		}

		// The restart is the arrival's own warm-up, aimed at the next period's start.
		if ((setback.Plan is not null || (wasSetBack && setback.Reason is NoSetback.TooLittleTime or NoSetback.TooLittleToGain))
			&& tonight.Document.NextPeriodStartsAt is { } periodStart
			&& after.NextPeriodTemperature is { } periodTemperature)
			sent += await WarmUpForTheArrivalAsync(after, thermostat, driving, periodStart, periodTemperature, now, outside, slow, token).ConfigureAwait(false);

		return new RoomOutcome(after, !ReferenceEquals(after, before), sent);
	}

	private NightSetbackInputs SetbackInputs(
		RoomSlice room,
		ThermostatNow thermostat,
		RoomGates gates,
		Tonight tonight,
		double night,
		double? outside,
		DateTimeOffset now) =>
		new()
		{
			SetbackOnForTheRoom = tonight.Area is { NightSetback: not false },
			MarkedModeInForce = tonight.Document.NightSetbackInForce,
			RoomEnabled = gates.Enabled,
			Paused = tonight.Paused,
			Held = gates.HeldBy is not null,
			HasOwnSensor = !room.NoReadingAtAll && !room.Borrows && tonight.Area?.Neighbour is not { Length: > 0 },
			HasAPowerMeter = thermostat.HasAPowerMeter,
			FaultReported = thermostat.ReportsAFault,
			RoomTemperature = thermostat.RoomTemperature,
			NightTemperature = night,
			PeriodTemperature = room.NextPeriodTemperature,
			LowestNightTemperature = tonight.Settings.LowestNightTemperature,
			AwayTemperature = tonight.Settings.AwayTemperature,
			ThermostatMinimum = thermostat.ThermostatMinimum,
			WarmingRate = room.RateMeasurements.Count > 0 ? Estimate(room, outside, now).DegreesPerHour : null,
			OutdoorTemperature = outside,
			HeatLoss = HeatLoss.Estimate(room.HeatLossMeasurements, now, _defaults),
			UntilThePeriodStarts = tonight.Document.NextPeriodStartsAt - now,
		};

	// Said by day too, or a room with nothing learnt reads as one that is set back tonight.
	private static string? StillToLearn(RoomSlice room, ThermostatNow thermostat, SetbackVerdict setback) =>
		!thermostat.HasAPowerMeter || setback.Reason is not (NoSetback.NotThisMode or NoSetback.RateNotLearnt or NoSetback.LossNotLearnt)
			? null
			: (room.RateMeasurements.Count > 0, room.HeatLossMeasurements.Count > 0) switch
			{
				(false, false) => "Waiting to learn the warming rate and the heat loss",
				(false, true) => "Waiting to learn the warming rate",
				(true, false) => "Waiting to learn the heat loss",
				_ => null
			};

	private string SetbackWords(SetbackVerdict setback, DateTimeOffset now) =>
		setback.Plan is { } plan
			? string.Create(
				CultureInfo.CurrentCulture,
				$"{plan.Temperature:0.#} °C{(setback.ThermostatFloor is { } floor && plan.Temperature - floor < _defaults.SetbackStep ? ", thermostat minimum" : "")}, heats from {TimeZoneInfo.ConvertTime(now + plan.RestartsAfter, _household.Zone):HH:mm}")
			: setback.Reason switch
			{
				NoSetback.NotThisMode => "Waiting for the night mode",
				NoSetback.MasterSwitchOff => "Master switch off",
				NoSetback.RoomSwitchedOff => "Room switched off",
				NoSetback.Paused => "Paused",
				NoSetback.Held => "Held",
				NoSetback.NoSensor => "No sensor of its own",
				NoSetback.NoReading => "No reading",
				NoSetback.NoPowerMeter => "No power meter",
				NoSetback.Fault => "Fault reported",
				NoSetback.RateNotLearnt => "Warming rate not learnt yet",
				NoSetback.LossNotLearnt => "Heat loss not learnt yet",
				NoSetback.NoOutdoorFigure => "No outdoor temperature",
				NoSetback.HeaterTooSmall => "Heater too small",
				NoSetback.NoPeriodAhead => "No next period",
				NoSetback.TooLittleTime => "Too close to the next period",
				NoSetback.SlowRoom => "Not in a Slow room",
				_ => "Nothing to gain now"
			};

	private void Release(string roomId) =>
		_inForce = _inForce with
		{
			Temperatures = _inForce.Temperatures
				.Where(entry => !string.Equals(entry.Key, roomId, StringComparison.Ordinal))
				.ToDictionary(StringComparer.Ordinal)
		};

	/// <summary>A room with no reading is switched on or off, and nothing else is done to it.</summary>
	private async Task<int> SwitchAsync(
		RoomSlice room,
		RoomDriving driving,
		Stamped<RoomInstruction>? asked,
		DateTimeOffset now,
		CancellationToken token)
	{
		if (asked is not { } instruction || driving.LastSwitched == instruction.Value.SwitchedOn)
			return 0;

		ActionOutcome outcome = await _thermostats
			.SwitchAsync(room.Thermostat!, instruction.Value.SwitchedOn, token)
			.ConfigureAwait(false);

		if (outcome != ActionOutcome.Called)
			return 0;

		driving.LastSwitched = instruction.Value.SwitchedOn;

		await _reports
			.ReportAsync(
				HeatingReport.About(WhatHappened.RoomSwitched, now, room.Id) with { SwitchedOn = instruction.Value.SwitchedOn },
				token)
			.ConfigureAwait(false);

		return 1;
	}

	/// <summary>One temperature per room, out of the mode, a hand change and whatever the room is running.</summary>
	private async Task<int> HoldAsync(
		RoomSlice room,
		ThermostatNow thermostat,
		RoomDriving driving,
		Stamped<RoomInstruction> asked,
		RoomGates gates,
		DateTimeOffset? modeSince,
		DateTimeOffset now,
		Dictionary<string, Stamped<double>> told,
		CancellationToken token)
	{
		// A room publishing no target holds nothing to weigh a candidate against, and takes on or off instead.
		if (thermostat.Target is not { } holding)
		{
			_picked.Discard(room.Id);

			return 0;
		}

		// Automatic on the room page ends any hand change now; the pass below commands the plan.
		if (_picked.TakeAutomatic(room.Id))
		{
			if (driving.HandChange is not null)
			{
				driving.HandChange = null;
				driving.ReleasedAt = now;
				Release(room.Id);

				await _reports
					.ReportAsync(HeatingReport.About(WhatHappened.HandChangeEnded, now, room.Id), token)
					.ConfigureAwait(false);
			}
		}
		// A room page pick is held as a hand change at the thermostat is; the pass below commands it.
		else if (_picked.Take(room.Id) is { } picked)
		{
			driving.HandChange = new Stamped<double>(picked, Stamp.Certain(now), ChangeOrigin.SettingsPage)
			{
				By = new SetBy(null, null, null, OnTheRoomPage, null)
			};

			_history.Changed(room.Id, now, OnTheRoomPage, null, null);

			await _reports
				.ReportAsync(
					HeatingReport.About(WhatHappened.HandChange, now, room.Id) with { Temperature = picked, Named = OnTheRoomPage },
					token)
				.ConfigureAwait(false);
		}
		else if (NoteAHandChange(thermostat, holding, asked.Value.Temperature, driving, now) is { } noted)
		{
			await _reports
				.ReportAsync(
					HeatingReport.About(WhatHappened.HandChange, noted.Stamp.SetAt, room.Id) with
					{
						Temperature = noted.Value,
						Named = noted.By.Words,
						ChangedByUserId = noted.By.UserId,
						ChangedByAutomationId = noted.By.AutomationId
					},
					token)
				.ConfigureAwait(false);
		}

		// A change at the thermostat holds the room for the room's hold length, then the mode takes it back.
		if (driving.HandChange is { } hand && now - hand.Stamp.SetAt >= gates.HandHoldsFor)
		{
			driving.HandChange = null;

			// The record holds the hand change's newer stamp, and would refuse the older mode taking the room back.
			Release(room.Id);

			await _reports
				.ReportAsync(HeatingReport.About(WhatHappened.HandChangeEnded, now, room.Id), token)
				.ConfigureAwait(false);
		}

		// A temperature picked on the room page since the warm-up started ends it, as one set on the card does.
		bool endsTheWarmUp = thermostat.WarmUpRunning
			&& driving.HandChange is { Origin: ChangeOrigin.SettingsPage } pick
			&& thermostat.WarmUpStartsAt <= pick.Stamp.SetAt;

		RoomTargetCandidates candidates = new()
		{
			ModeTemperature = new Stamped<double>(asked.Value.Temperature, NewerOf(asked.Stamp, modeSince), asked.Origin),
			HandChange = driving.HandChange,

			// A warm-up and an unexpired hold are the integration's to run, so they are offered here only to keep
			// this pass from writing over one. A warm-up is the add-on's own, asked for a planned arrival.
			TimedHold = thermostat.HoldUnexpiredAt(now)
				? new Stamped<double>(holding, Stamp.Certain(now), ChangeOrigin.Thermostat)
				: null,
			WarmUp = thermostat.WarmUpRunning && !endsTheWarmUp
				? new Stamped<double>(holding, Stamp.Certain(now), ChangeOrigin.SettingsPage)
				: null,
		};

		ResolvedTarget resolved = Precedence.Resolve(candidates);
		driving.LastSource = resolved.Source;

		// Held: a mode or a period does not move the room; a hand at the thermostat still does.
		if (gates.HeldBy is not null && resolved.Source is TargetSource.ModeTemperature)
			return 0;

		// A warm-up and an unexpired hold are the integration's, so what it is holding is what is in force.
		if (resolved.Source is TargetSource.WarmUp or TargetSource.TimedHold)
		{
			Offer(told, room.Id, resolved);

			return 0;
		}

		// A temperature the room is already holding replaces nothing, and nor does the one the last command landed as.
		// What a warm-up holds is its own number, so ending one is always sent.
		if (!endsTheWarmUp
			&& (Math.Abs(resolved.Temperature - holding) <= SameTemperature || LandedAsAsked(driving, resolved.Temperature, holding)))
		{
			driving.LastCommanded = resolved.Temperature;
			Offer(told, room.Id, resolved);

			return 0;
		}

		ActionOutcome outcome = await _thermostats
			.SetTemperatureAsync(room.Thermostat!, resolved.Temperature, token)
			.ConfigureAwait(false);

		if (outcome != ActionOutcome.Called)
			return 0;

		driving.LastCommanded = resolved.Temperature;
		driving.CommandedAt = now;
		driving.LandedAs = null;

		if (resolved.Source is not TargetSource.HandChange)
			driving.HandChange = null;

		Offer(told, room.Id, resolved);

		await _reports
			.ReportAsync(
				HeatingReport.About(WhatHappened.RoomHolds, now, room.Id) with
				{
					Temperature = resolved.Temperature,
					Named = resolved.Source.ToString()
				},
				token)
			.ConfigureAwait(false);

		return 1;
	}

	// Offered only where the number or where it came from moved: the record's stamp contest would refuse the same
	// temperature arriving again as a change, and every steady minute would then read as a refusal.
	private void Offer(Dictionary<string, Stamped<double>> told, string roomId, ResolvedTarget resolved)
	{
		if (_inForce.Temperatures.TryGetValue(roomId, out Stamped<double> held)
			&& held.Value == resolved.Temperature
			&& held.Origin == resolved.Origin)
			return;

		told[roomId] = new Stamped<double>(resolved.Temperature, resolved.Stamp, resolved.Origin) { By = resolved.By };
	}

	/// <summary>Starts the warm-up for a planned arrival, at the moment the planner says the heating has to begin.</summary>
	private async Task<int> WarmUpForTheArrivalAsync(
		RoomSlice room,
		ThermostatNow thermostat,
		RoomDriving driving,
		DateTimeOffset deadline,
		double wanted,
		DateTimeOffset now,
		double? outside,
		bool slow,
		CancellationToken token)
	{
		if (thermostat.RoomTemperature is not { } roomTemperature || thermostat.WarmUpRunning)
			return 0;

		// Asked once per arrival. A different arrival carries a different deadline, so the comparison tells the
		// two apart without anything having to name one.
		if (driving.ArrivalAsked == deadline)
			return 0;

		// A learnt Slow room starts full output when its model says; the integration solves the start again.
		WarmUpPlan? due = slow && room.Slow.ForWarmUps(_defaults) is { } figures
			? SlowWarmUp.DueNow(thermostat.Predicted ?? roomTemperature, wanted, deadline, now, outside ?? driving.OutdoorForTheModel(now, _defaults), figures)
			: WarmUp.DueNow(roomTemperature, wanted, deadline, now, Estimate(room, outside, now).DegreesPerHour, _defaults);

		if (due is not { } plan)
			return 0;

		ActionOutcome outcome = await _thermostats
			.WarmRoomByAsync(room.Thermostat!, wanted, deadline, token)
			.ConfigureAwait(false);

		if (outcome != ActionOutcome.Called)
			return 0;

		driving.ArrivalAsked = deadline;
		_record.Asked(room.Id, wanted, deadline, now);

		HeatingReport report = WarmUp.Report(room.Id, plan) is { } cannotReach
			? HeatingReport.About(WhatHappened.CannotWarmInTime, now, room.Id) with
			{
				Temperature = cannotReach.TemperatureWanted,
				Against = cannotReach.TemperatureItReaches,
				Deadline = deadline
			}
			: HeatingReport.About(WhatHappened.WarmUpStarted, now, room.Id) with
			{
				Temperature = wanted,
				Deadline = deadline
			};

		await _reports.ReportAsync(report, token).ConfigureAwait(false);

		// A warm-up that can reach its temperature takes the room's earlier cannot-reach card with it.
		if (report.What is WhatHappened.WarmUpStarted)
			await _reports.SettledAsync(WhatHappened.CannotWarmInTime, room.Id, token).ConfigureAwait(false);

		return 1;
	}

	/// <summary>Watches the room, and writes back what it has learnt from it.</summary>
	private async Task<RoomSlice> LearnAsync(
		RoomSlice room,
		ThermostatNow thermostat,
		RoomDriving driving,
		DateTimeOffset now,
		double? outside,
		bool slow,
		CancellationToken token)
	{
		// The warming rate and the outdoor term both mislearn in a Slow room; its model is learnt instead.
		if (slow)
			return LearnSlowly(room, thermostat, now);

		if (room.Slow is { LearningSince: not null, Learnt: false })
			room = room with { Slow = room.Slow with { LearningSince = null } };

		// Nothing is learnt from a room publishing no target: both watchers measure against the temperature it
		// was asked to hold, and it was asked for none.
		if (thermostat.Target is not { } holding)
			return room;

		RoomObservation observation = new(
			now,
			thermostat.RoomTemperature,
			holding,
			thermostat.HeaterCommandedOn,
			thermostat.WarmUpRunning,
			outside,
			thermostat.PowerWatts,
			thermostat.HasAPowerMeter);

		RoomSlice after = room;
		RiseOutcome rise = driving.Rises.Observe(observation);

		if (rise.Measurement is { } measurement)
		{
			List<WarmingRateMeasurement> kept = [.. after.RateMeasurements, measurement];

			if (kept.Count > RisesKept)
				kept.RemoveRange(0, kept.Count - RisesKept);

			after = after with { RateMeasurements = kept };

			WarmingRateEstimate estimate = Estimate(after, outside, now);
			LearntNumber rate = after.Learnt.WarmingRate.Observe(estimate.DegreesPerHour, now, _defaults);

			after = after with { Learnt = after.Learnt with { WarmingRate = rate } };

			await _thermostats
				.SetWarmingRateAsync(room.Thermostat!, rate.Value, measurement.OutdoorTemperature, token)
				.ConfigureAwait(false);

			await _reports
				.ReportAsync(
					HeatingReport.About(WhatHappened.WarmingRateLearnt, now, room.Id) with
					{
						DegreesPerHour = rate.Value,
						Against = measurement.OutdoorTemperature
					},
					token)
				.ConfigureAwait(false);
		}
		else if (rise.Verdict is RiseVerdict.NoPowerDrawn or RiseVerdict.HeaterNeverRan)
		{
			await _reports
				.ReportAsync(HeatingReport.About(WhatHappened.RoseWithoutHeating, now, room.Id), token)
				.ConfigureAwait(false);
		}

		LearntNumber held = after.Learnt.OutdoorTerm.BoundedAs(LearntNumbers.OutdoorHoldingTerm(_defaults));

		if (driving.Settling.Observe(observation, held.Value) is { } fit)
		{
			LearntNumber term = held.Observe(fit.PerDegree, now, _defaults);
			bool holds = true;

			if (Math.Abs(term.Value - after.Learnt.OutdoorTerm.Value) > 1e-9)
			{
				holds = await _thermostats
					.SetRegulationAsync(room.Thermostat!, outdoorShiftPerDegree: term.Value, token: token)
					.ConfigureAwait(false) is ActionOutcome.Called;

				if (holds)
					await _reports
						.ReportAsync(
							HeatingReport.About(WhatHappened.OutdoorTermLearnt, now, room.Id) with
							{
								Temperature = fit.MeanShortfall,
								Against = fit.OutdoorTemperature
							},
							token)
						.ConfigureAwait(false);
			}

			// A number the thermostat did not take is not learnt, so the next settled stretch sends it again.
			if (holds)
				after = after with { Learnt = after.Learnt with { OutdoorTerm = term } };
		}

		if (driving.Losses.Observe(observation) is { } loss)
		{
			List<HeatLossMeasurement> kept = [.. after.HeatLossMeasurements, loss];

			if (kept.Count > RisesKept)
				kept.RemoveRange(0, kept.Count - RisesKept);

			after = after with { HeatLossMeasurements = kept };
		}

		return after;
	}

	private RoomSlice LearnSlowly(RoomSlice room, ThermostatNow thermostat, DateTimeOffset now)
	{
		SlowRoomRecord record = room.Slow.LearningSince is null ? room.Slow with { LearningSince = now } : room.Slow;
		record = record.WithBlocks(thermostat.SlowBlocks, now, _defaults);

		(record, SlowFitOutcome outcome) = record.FitIfDue(now, _defaults);

		if (outcome is not SlowFitOutcome.NotDue)
		{
			SlowFigures? fitted = outcome is SlowFitOutcome.Agreed ? record.Agreed : record.Pending;

			_logger.LogInformation(
				"{Room}: a Slow room's fit was {Outcome}{Figures}.",
				room.Name,
				outcome is SlowFitOutcome.Refused ? $"refused ({record.LastRefusal})" : outcome.ToString().ToLowerInvariant(),
				fitted is null ? "" : string.Create(
					CultureInfo.InvariantCulture,
					$": delay {fitted.DeadTime.TotalHours:0.00} h, lag {fitted.Lag.TotalHours:0.00} h, rise {fitted.Rise:0.0} °C"));
		}

		return ReferenceEquals(record, room.Slow) ? room : room with { Slow = record };
	}

	/// <summary>One step of a running learning test, and whether it still owns the room.</summary>
	private async Task<(RoomSlice Room, bool Running, int Sent)> RunTheLearningTestAsync(
		RoomSlice room,
		ThermostatNow thermostat,
		LearningTestRecord test,
		bool slow,
		AreaSettings settings,
		DateTimeOffset now,
		CancellationToken token)
	{
		// A room turned back to Fast stops its test as a person stopping it would.
		LearningTestDecision decision = slow
			? LearningTest.Decide(test, now, thermostat.HoldEndsAt, _defaults)
			: new LearningTestDecision(LearningTestStep.Stop, LearningTestPhase.None, TimeSpan.Zero);

		switch (decision.Step)
		{
			case LearningTestStep.Nothing:
				return (room, true, 0);

			case LearningTestStep.AskHold:
			{
				double temperature = decision.Phase is LearningTestPhase.Off
					? LearningTest.OffTemperature(settings.AwayTemperature, thermostat.ThermostatMinimum, _defaults)
					: _defaults.LearningTestFullTemperature;

				ActionOutcome outcome = await _thermostats
					.HoldTemperatureAsync(room.Thermostat!, temperature, decision.For, token)
					.ConfigureAwait(false);

				if (outcome is ActionOutcome.Called)
				{
					_logger.LogInformation(
						"{Room}: the learning test holds {Temperature} °C until {Until:yyyy-MM-dd HH:mm}.",
						room.Name, temperature, TimeZoneInfo.ConvertTime(now + decision.For, _household.Zone));

					return (WithTest(room, test with { Asked = decision.Phase }), true, 1);
				}

				// A lost call is tried again next pass; a refusal ends the test, since asking again changes nothing.
				return outcome is ActionOutcome.Failed ? (room, true, 0) : (Ended(room, $"was refused ({outcome})"), false, 0);
			}

			case LearningTestStep.Stop:
			{
				if (test.Asked is not LearningTestPhase.None && thermostat.HoldUnexpiredAt(now)
					&& await _thermostats.ReturnToTargetAsync(room.Thermostat!, token).ConfigureAwait(false) is ActionOutcome.Failed)
				{
					return (room, true, 0);
				}

				return (Ended(room, "was stopped"), false, 1);
			}

			case LearningTestStep.HoldLost:
				return (Ended(room, "ended: its hold went before its half did"), false, 0);

			default:
			{
				RoomSlice ended = Ended(room, "finished");

				return (ended with { Slow = ended.Slow.TestFinished() }, false, 0);
			}
		}

		RoomSlice Ended(RoomSlice slice, string how)
		{
			_logger.LogInformation("{Room}: the learning test {How}.", slice.Name, how);

			return WithTest(slice, null);
		}

		static RoomSlice WithTest(RoomSlice slice, LearningTestRecord? running) => slice with { Slow = slice.Slow with { Test = running } };
	}

	private WarmingRateEstimate Estimate(RoomSlice room, double? outside, DateTimeOffset now) =>
		WarmingRate.Estimate(
			room.RateMeasurements,
			room.Learnt.WarmingRate.StartingValue,
			outside ?? 0.0,
			now,
			_defaults);

	/// <summary>A target this pass did not ask for, set by somebody the room yields to; answers it where it is new.</summary>
	private Stamped<double>? NoteAHandChange(
		ThermostatNow thermostat,
		double holding,
		double asked,
		RoomDriving driving,
		DateTimeOffset now)
	{
		// While a warm-up or a hold runs, the published target is theirs and says nothing about a person.
		if (thermostat.WarmUpRunning || thermostat.HoldUnexpiredAt(now))
			return null;

		// A reading from before a room page pick was commanded must not clear the pick as back on the plan.
		if (driving.HandChange is { Origin: ChangeOrigin.SettingsPage }
			&& thermostat.TargetSetAt is { } setAt
			&& driving.CommandedAt is { } commandedAt
			&& setAt < commandedAt)
			return null;

		if (driving.ReleasedAt is { } released && thermostat.TargetSetAt is { } targetSetAt && targetSetAt <= released)
			return null;

		// What the mode asks moves nothing whoever set it, so the room is back on the plan; without this every start
		// reads a steady room's standing target as somebody's.
		if (Math.Abs(holding - asked) <= SameTemperature)
		{
			driving.HandChange = null;
			return null;
		}

		bool ours = (driving.LastCommanded is { } commanded && Math.Abs(holding - commanded) <= SameTemperature)
			|| (driving.LandedAs is { } landed && Math.Abs(holding - landed) <= SameTemperature);
		bool alreadyKnown = driving.HandChange is { } standing && Math.Abs(holding - standing.Value) <= SameTemperature;

		if (ours || alreadyKnown)
			return null;

		// A target set within the echo window after this add-on's own command is that command landing, rounded or
		// clamped by the thermostat, never a person.
		if (IsOwnEcho(thermostat, driving))
		{
			driving.LandedAs = holding;
			return null;
		}

		ChangesAtTheThermostats.Who who = _changes.WhoSet(thermostat.EntityId, holding, thermostat.Context);

		// Lighting's rule: a person or a device always counts, another automation where the house says so.
		if (!new OverrideDetector(House).IsManual(who.Origin))
			return null;

		driving.HandChange = new Stamped<double>(
			holding,
			Stamp.Certain(thermostat.TargetSetAt ?? now),
			ChangeOrigin.Thermostat)
		{
			By = new SetBy(who.Context?.Id, who.Context?.ParentId, who.UserId, who.KeptWords, who.AutomationId)
		};

		_history.Changed(thermostat.RoomId, driving.HandChange.Value.Stamp.SetAt, who.KeptWords, who.UserId, who.AutomationId);

		return driving.HandChange;
	}

	private static bool LandedAsAsked(RoomDriving driving, double resolved, double holding) =>
		driving.LastCommanded is { } commanded
		&& Math.Abs(resolved - commanded) <= SameTemperature
		&& driving.LandedAs is { } landed
		&& Math.Abs(holding - landed) <= SameTemperature;

	/// <summary>How long after a command a change on the same thermostat is still read as the add-on's own.</summary>
	private static readonly TimeSpan OwnChangeWindow = TimeSpan.FromSeconds(8);

	private bool IsOwnEcho(ThermostatNow thermostat, RoomDriving driving) =>
		driving.CommandedAt is { } commandedAt
		&& thermostat.TargetSetAt is { } setAt
		&& setAt >= commandedAt
		&& setAt - commandedAt <= OwnChangeWindow;

	// The mode coming into force is itself a change, so its temperature is stamped at the later of the two: when
	// somebody typed the number, and when the mode it belongs to took over. Without that, a hand change made after
	// the number was typed would survive the house switching to away.
	private static Stamp NewerOf(Stamp typed, DateTimeOffset? modeSince) =>
		modeSince is { } since && since > typed.SetAt ? Stamp.Certain(since) : typed;

	private RoomDriving DrivingOf(string roomId)
	{
		if (!_driving.TryGetValue(roomId, out RoomDriving? driving))
		{
			driving = new RoomDriving(_defaults);
			_driving[roomId] = driving;
		}

		return driving;
	}

	/// <summary>What this process remembers about one room between passes. A restart costs one re-assertion.</summary>
	private sealed class RoomDriving
	{
		public RoomDriving(PlannerDefaults defaults)
		{
			Rises = new WarmingRateWatcher(defaults);
			Settling = new HoldingTermWatcher(defaults);
			Losses = new HeatLossWatcher(defaults);
		}

		public WarmingRateWatcher Rises { get; }

		public HoldingTermWatcher Settling { get; }

		public HeatLossWatcher Losses { get; }

		/// <summary>The setback the room was last given, or <c>null</c> where it holds none.</summary>
		public double? SetbackTemperature { get; set; }

		/// <summary>Whether the last pass aimed the room at its day's highest temperature.</summary>
		public bool AimsAtHighest { get; set; }

		public string? SetbackWords { get; set; }

		/// <summary>The thermostat's minimum where it is tonight's floor, which the room page explains.</summary>
		public double? SetbackThermostatFloor { get; set; }

		public double? LastCommanded { get; set; }

		/// <summary>When this process last sent the room a temperature, which the echo window is measured from.</summary>
		public DateTimeOffset? CommandedAt { get; set; }

		/// <summary>What the thermostat made of that command inside the echo window, rounded or clamped.</summary>
		public double? LandedAs { get; set; }

		public bool? LastSwitched { get; set; }

		public Stamped<double>? HandChange { get; set; }

		/// <summary>When Automatic last ended a hand change; a target set before it is that change, not a new one.</summary>
		public DateTimeOffset? ReleasedAt { get; set; }

		/// <summary>The arrival this room's warm-up was last asked for, so the same one is not asked for twice.</summary>
		public DateTimeOffset? ArrivalAsked { get; set; }

		public (DateTimeOffset At, double Value)? LastOutdoor { get; set; }

		/// <summary>When a boundary owed the room the house's preset, until a write of it takes.</summary>
		public DateTimeOffset? PresetOwedSince { get; set; }

		/// <summary>The integration's figure with no outdoor reading: the last one within a day, or the never-seen cold.</summary>
		public double OutdoorForTheModel(DateTimeOffset now, PlannerDefaults defaults) =>
			LastOutdoor is { } last && now - last.At <= defaults.LastOutdoorKeptFor ? last.Value : defaults.OutdoorNeverSeen;

		/// <summary>What chose the room's temperature on the last pass that weighed one.</summary>
		public TargetSource? LastSource { get; set; }

		/// <summary>The room's last event, which the next is compared against so a steady room stays quiet.</summary>
		public AreaSnapshot? Published { get; set; }
	}
}
