using Adaptive.Settings;

namespace Adaptive.UI;

/// <summary>One line in what "set up again" resets or leaves alone.</summary>
// RoomFields is empty for what lives outside a room; CoversTheRest stands for every property no other line names.
public sealed record SetupAgainEffect(string Label, IReadOnlyList<string> RoomFields, bool CoversTheRest = false);

/// <summary>What a rebuild resets and what it leaves alone, shown in the confirmation and in the (i) help.</summary>
// RoomFields pin each line to the model, so a test fails when Apply starts or stops keeping one.
public static class SetupAgainEffects
{
	public static IReadOnlyList<SetupAgainEffect> Reset { get; } =
	[
		new("Chosen heaters and sensors",
		[
			nameof(AreaConfig.Heaters), nameof(AreaConfig.TemperatureSensors), nameof(AreaConfig.WindowSensor),
			nameof(AreaConfig.PowerSensor), nameof(AreaConfig.NoPowerSensor), nameof(AreaConfig.FloorSensor)
		]),
		new("Pause and hold",
		[
			nameof(AreaConfig.PauseWhenOn), nameof(AreaConfig.PauseWhenOnInverted),
			nameof(AreaConfig.HoldWhenOn), nameof(AreaConfig.HoldWhenOnInverted)
		]),
		new("Neighbouring room", [nameof(AreaConfig.Neighbour)]),
		new("Excluded entities", [nameof(AreaConfig.ExcludeEntities)]),
		new("Room name", [nameof(AreaConfig.Name)]),
		new("Room settings", [], CoversTheRest: true)
	];

	public static IReadOnlyList<SetupAgainEffect> Unchanged { get; } =
	[
		new("Room on or off", [nameof(AreaConfig.Enabled)]),
		new("Temperatures per period", [nameof(AreaConfig.PeriodTemperatures)]),
		new("Unticked rooms", []),
		new("Periods and house settings", [])
	];
}
