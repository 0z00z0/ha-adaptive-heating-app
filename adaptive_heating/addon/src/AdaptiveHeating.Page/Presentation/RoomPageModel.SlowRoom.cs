using AdaptiveHeating.Planner;

namespace AdaptiveLighting.Web.Presentation;

/// <summary>Heating's own part of the room page: the room type, the floor, a Slow room's model and its learning test.</summary>
public sealed partial class RoomPageModel
{
	public bool IsSlow => RoomTypes.IsSlow(Area?.RoomType);

	public string RoomType => IsSlow ? RoomTypes.Slow : RoomTypes.Fast;

	/// <summary>Whether Slow can be chosen: it paces relays, so a thermostat among the heaters rules it out.</summary>
	public bool SlowIsOffered =>
		!(Resolved?.Heaters ?? Area?.Heaters ?? []).Any(heater => heater.StartsWith("climate.", StringComparison.Ordinal));

	// Fast is stored as nothing, so a room never set reads the same as one set back to Fast.
	public Task SetRoomType(string? type) =>
		RoomTypes.IsSlow(type) && !SlowIsOffered
			? Task.CompletedTask
			: Set(() => Area!.RoomType = RoomTypes.IsSlow(type) ? RoomTypes.Slow : null);

	public string? FloorSensor => Area?.FloorSensor;

	public Task SetFloorSensor(string? value) => Set(() => Area!.FloorSensor = string.IsNullOrWhiteSpace(value) ? null : value);

	public string FloorType => Area?.FloorType is { } chosen && FloorTypes.All.Contains(chosen) ? chosen : FloorTypes.Wood;

	public Task SetFloorType(string? type) => Set(() => Area!.FloorType = FloorTypes.All.Contains(type ?? "") ? type : null);

	public double FloorLimit => FloorTypes.LimitFor(FloorType, Area?.FloorLimit) ?? FloorTypes.WoodLimit;

	public Task SetFloorLimit(double value) => Set(() => Area!.FloorLimit = Math.Clamp(value, FloorTypes.LowestLimit, FloorTypes.HighestLimit));

	public IReadOnlyList<EntityOption> FloorSensorChoices => [.. SensorChoices, .. SensorOthers];

	public SlowRoomRecord SlowRecord => Slice?.Slow ?? SlowRoomRecord.Nothing;

	/// <summary>One word for a Slow room's model, with the day count while it learns.</summary>
	public string SlowState => SlowRecord.Learnt
		? "Learnt"
		: $"Learning, day {Math.Max(1, (int)((Now - (SlowRecord.LearningSince ?? Now)).TotalDays) + 1)}";

	/// <summary>Whether a Slow room is held above what a period or a night setback would give it.</summary>
	public bool HoldsItsHighest =>
		IsSlow && Area is { } room
		&& (RoomLevels.Rows(Periods, room).Select(row => row.Temperature).Distinct().Count() > 1 || (IsSensedAndMetered && room.NightSetback is not false));

	public string? SlowRefused { get; private set; }

	/// <summary>The whole model back to learning: the three figures fit together, so one reset drops all three.</summary>
	public void ResetSlowModel() => Slowly(record => record.Reset(Now));

	/// <summary>A value locks the figure; <c>null</c> releases it. Delay and lag are in hours.</summary>
	public void SetSlowFigureByHand(SlowFigure figure, double? value) => Slowly(record => record.SetByHand(figure, value));

	public bool LearningTestOffered => IsSlow && Slice is { NoReadingAtAll: false };

	public void StartLearningTest() =>
		Slowly(record => record.Test is null ? record with { Test = new LearningTestRecord(Now) } : record);

	public void StopLearningTest() =>
		Slowly(record => record.Test is { } test ? record with { Test = test with { StopAsked = true } } : record);

	/// <summary>What the test is doing now, in a few words, or <c>null</c> where none runs.</summary>
	public string? LearningTestNow
	{
		get
		{
			if (SlowRecord.Test is not { } test)
				return null;

			if (test.StopAsked)
				return "Stopping";

			PlannerDefaults defaults = PlannerDefaults.Standard;

			return test.PhaseAt(Now, defaults) switch
			{
				LearningTestPhase.Off => $"Off until {Clock(test.OffEndsAt(defaults))}",
				LearningTestPhase.Full => $"Full output until {Clock(test.EndsAt(defaults))}",
				_ => "Ending"
			};
		}
	}

	private string Clock(DateTimeOffset at) =>
		TimeZoneInfo.ConvertTime(at, _zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture);

	private void Slowly(Func<SlowRoomRecord, SlowRoomRecord> change)
	{
		if (!IsAdministrator)
			return;

		SaveOutcome outcome = _stamps.SaveSlowRoom(RoomId, change);
		SlowRefused = outcome.Written ? null : outcome.Message;
		Changed?.Invoke();
	}
}
