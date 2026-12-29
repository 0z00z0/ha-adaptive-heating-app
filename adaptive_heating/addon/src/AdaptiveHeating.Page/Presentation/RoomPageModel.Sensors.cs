namespace AdaptiveLighting.Web.Presentation;

/// <summary>Where a room's heaters or one kind of sensor come from.</summary>
public enum SlotChoice
{
	None,
	Detected,
	Specific
}

/// <summary>The room's heaters and sensors as one None, Detected or Specific choice per category.</summary>
// Stored: heaters null or a list; sensors and motion null, [] for none, or a list; window null or one; power NoPowerSensor or one.
public sealed partial class RoomPageModel
{
	// Specific chosen with nothing picked yet stores nothing, so the page keeps the choice until a pick lands.
	private readonly HashSet<string> _specificWithNothingPicked = new(StringComparer.Ordinal);

	private const string HeatersSlot = "heaters";
	private const string SensorsSlot = "sensors";
	private const string MotionSlot = "motion";
	private const string WindowSlot = "window";
	private const string PowerSlot = "power";

	public SlotChoice HeatersChoice =>
		Area?.Heaters is { Count: > 0 } || _specificWithNothingPicked.Contains(HeatersSlot) ? SlotChoice.Specific : SlotChoice.Detected;

	public SlotChoice SensorsChoice => Area?.TemperatureSensors switch
	{
		{ Count: 0 } => SlotChoice.None,
		{ Count: > 0 } => SlotChoice.Specific,
		_ => _specificWithNothingPicked.Contains(SensorsSlot) ? SlotChoice.Specific : SlotChoice.Detected
	};

	public SlotChoice MotionChoice => Area?.MotionSensors switch
	{
		{ Count: 0 } => SlotChoice.None,
		{ Count: > 0 } => SlotChoice.Specific,
		_ => _specificWithNothingPicked.Contains(MotionSlot) ? SlotChoice.Specific : SlotChoice.Detected
	};

	public SlotChoice WindowChoice =>
		Area?.WindowSensor is { Length: > 0 } || _specificWithNothingPicked.Contains(WindowSlot) ? SlotChoice.Specific : SlotChoice.None;

	public SlotChoice PowerChoice =>
		Area?.NoPowerSensor is true ? SlotChoice.None
		: Area?.PowerSensor is { Length: > 0 } || _specificWithNothingPicked.Contains(PowerSlot) ? SlotChoice.Specific
		: SlotChoice.Detected;

	public Task ChooseHeaters(SlotChoice choice) => Choose(HeatersSlot, choice, room => room.Heaters = null);

	public Task ChooseSensors(SlotChoice choice) =>
		Choose(SensorsSlot, choice, room => room.TemperatureSensors = choice is SlotChoice.None ? [] : null);

	public Task ChooseMotion(SlotChoice choice) =>
		Choose(MotionSlot, choice, room => room.MotionSensors = choice is SlotChoice.None ? [] : null);

	public Task ChooseWindow(SlotChoice choice) => Choose(WindowSlot, choice, room => room.WindowSensor = null);

	public Task ChoosePower(SlotChoice choice) =>
		Choose(PowerSlot, choice, room =>
		{
			room.PowerSensor = null;
			room.NoPowerSensor = choice is SlotChoice.None ? true : null;
		});

	/// <summary>The entities left out by hand that belong to one category, for its Detected view.</summary>
	public IReadOnlyList<string> LeftOut(string slot)
	{
		HashSet<string> meters = new(PowerChoices.Select(option => option.EntityId), StringComparer.Ordinal);

		return [.. Excluded.Where(entityId => slot switch
		{
			PowerSlot => meters.Contains(entityId),
			SensorsSlot => !meters.Contains(entityId) && entityId.StartsWith("sensor.", StringComparison.Ordinal),
			MotionSlot => entityId.StartsWith("binary_sensor.", StringComparison.Ordinal),
			_ => !entityId.StartsWith("sensor.", StringComparison.Ordinal) && !entityId.StartsWith("binary_sensor.", StringComparison.Ordinal)
		})];
	}

	public IReadOnlyList<string> LeftOutHeaters => LeftOut(HeatersSlot);

	public IReadOnlyList<string> LeftOutSensors => LeftOut(SensorsSlot);

	public IReadOnlyList<string> LeftOutMotion => LeftOut(MotionSlot);

	public IReadOnlyList<string> LeftOutPower => LeftOut(PowerSlot);

	// The neighbour is read only when the room has no temperature sensor at all.
	public bool OffersBorrowing => Resolved is { TemperatureSensors.Count: 0 };

	private Task Choose(string slot, SlotChoice choice, Action<Adaptive.Settings.AreaConfig> clear)
	{
		if (Area is not { } room)
			return Task.CompletedTask;

		if (choice is SlotChoice.Specific)
		{
			_specificWithNothingPicked.Add(slot);

			// A sensor list of none, or no power sensor, is not a pick.
			if (slot == SensorsSlot && room.TemperatureSensors is { Count: 0 })
				room.TemperatureSensors = null;

			if (slot == MotionSlot && room.MotionSensors is { Count: 0 })
				room.MotionSensors = null;

			if (slot == PowerSlot)
				room.NoPowerSensor = null;

			return MarkDirty();
		}

		_specificWithNothingPicked.Remove(slot);
		clear(room);

		return MarkDirty();
	}
}
