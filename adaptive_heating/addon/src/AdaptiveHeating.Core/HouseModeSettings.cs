using System.Reflection;

namespace AdaptiveHeating.Core;

/// <summary>Which of the optional house-mode settings a kind shows. A hidden one is held at its fixed value.</summary>
public sealed record ModeKindSettings(bool NoMovementSwitch, bool PeriodReset, bool MovementReset);

/// <summary>What "Reset on movement" is set to, read from and written to the stored option.</summary>
public enum MovementReset
{
	Never,

	AnySensor,

	SpecificSensor
}

/// <summary>The one table of house-mode kind against setting, read by the editor, the first setup and the engine.</summary>
public static class HouseModeSettings
{
	public const int DefaultGraceMinutes = 15;

	private static readonly ModeKindSettings Nothing = new(false, false, false);

	private static readonly Dictionary<ModeKind, ModeKindSettings> Table = new()
	{
		[ModeKind.Normal] = Nothing,
		[ModeKind.Sleep] = new(NoMovementSwitch: false, PeriodReset: true, MovementReset: false),
		[ModeKind.Away] = new(NoMovementSwitch: true, PeriodReset: false, MovementReset: true),
		[ModeKind.Boost] = new(NoMovementSwitch: false, PeriodReset: true, MovementReset: false),
		[ModeKind.PlannedToArrive] = new(NoMovementSwitch: false, PeriodReset: false, MovementReset: true),
		[ModeKind.OnTheWay] = new(NoMovementSwitch: false, PeriodReset: false, MovementReset: true),
		[ModeKind.TemporarilyAway] = new(NoMovementSwitch: true, PeriodReset: false, MovementReset: true),
		[ModeKind.Guest] = new(NoMovementSwitch: false, PeriodReset: true, MovementReset: false),
	};

	public static ModeKindSettings For(ModeKind kind) => Table.GetValueOrDefault(kind, Nothing);

	/// <summary>Writes the hidden values of the option's kind, and the visible defaults of settings <paramref name="previous"/> hid.</summary>
	public static void ApplyKind(HouseModeOptionConfig option, ModeKind previous)
	{
		ArgumentNullException.ThrowIfNull(option);

		ModeKindSettings now = For(option.Kind);
		ModeKindSettings before = For(previous);

		if (!now.NoMovementSwitch)
			option.ActivateAfterNoMotionMinutes = null;

		if (!now.PeriodReset)
			option.ResetOnPeriodStartId = null;

		if (!now.MovementReset)
			SetMovementReset(option, MovementReset.Never);
		else if (!before.MovementReset)
			SetMovementReset(option, MovementReset.AnySensor);

		if (now.MovementReset != before.MovementReset)
			option.ResetPresenceGraceMinutes = DefaultGraceMinutes;
	}

	/// <summary>The three-way choice the stored option holds: off, on with no list, or on with a list.</summary>
	public static MovementReset MovementResetOf(HouseModeOptionConfig option)
	{
		ArgumentNullException.ThrowIfNull(option);

		return !option.ResetOnPresence ? MovementReset.Never
			: option.ResetPresenceSensors.Count > 0 ? MovementReset.SpecificSensor
			: MovementReset.AnySensor;
	}

	/// <summary>Stores the choice. Never and any sensor clear the list, so no list comes back unseen.</summary>
	public static void SetMovementReset(HouseModeOptionConfig option, MovementReset choice)
	{
		ArgumentNullException.ThrowIfNull(option);

		option.ResetOnPresence = choice != MovementReset.Never;

		if (choice != MovementReset.SpecificSensor)
			option.ResetPresenceSensors = [];
	}

	/// <summary>The option as the engine runs it: every hidden setting at its fixed value. The stored row is not touched.</summary>
	public static HouseModeOptionConfig Masked(HouseModeOptionConfig option)
	{
		ArgumentNullException.ThrowIfNull(option);

		HouseModeOptionConfig masked = ShallowCopy(option);
		ApplyKind(masked, masked.Kind);

		return masked;
	}

	public static HouseModeConfig? Masked(HouseModeConfig? mode) =>
		mode is null
			? null
			: new HouseModeConfig { Entity = mode.Entity, Authority = mode.Authority, Options = [.. mode.Options.Select(Masked)] };

	/// <summary>The global settings with the house mode masked, for the engine. The stored document is not touched.</summary>
	public static GlobalConfig Masked(GlobalConfig global)
	{
		ArgumentNullException.ThrowIfNull(global);

		GlobalConfig masked = ShallowCopy(global);
		masked.HouseMode = Masked(global.HouseMode);

		return masked;
	}

	// Reflection, so a field added to either class is carried without a second list to keep in step.
	private static T ShallowCopy<T>(T source) where T : new()
	{
		T copy = new();

		foreach (PropertyInfo property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
		{
			if (property.CanRead && property.CanWrite && property.GetIndexParameters().Length == 0)
				property.SetValue(copy, property.GetValue(source));
		}

		return copy;
	}
}
