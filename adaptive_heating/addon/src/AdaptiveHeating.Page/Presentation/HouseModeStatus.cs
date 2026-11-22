using Adaptive.Settings;

namespace Adaptive.UI;

public enum HouseModeSetBy
{
	HomeAssistant,
	Engine,
	EngineAfterNoMovement,
	HeldByEntity
}

/// <summary>The house mode now, what set it, since when, and whether any rule can move it.</summary>
public sealed record HouseModeStatus(
	string Value,
	HouseModeSetBy SetBy,
	string? HeldBy,
	DateTimeOffset? Since,
	bool NothingMovesIt);

/// <summary>The engine's house mode; not registered where no engine runs.</summary>
public interface IHouseModeStatus
{
	HouseModeStatus? Now();
}

public static class HouseModeStuck
{
	/// <summary>Whether no rule the engine runs can move the house off <paramref name="value"/>.</summary>
	// Normal is where a house rests, and under Home Assistant's authority its own automations are unknown here.
	public static bool NothingMovesIt(
		HouseModeConfig mode,
		IReadOnlyList<TimePeriodConfig> periods,
		string? value,
		int motionSensors)
	{
		ArgumentNullException.ThrowIfNull(mode);
		ArgumentNullException.ThrowIfNull(periods);

		if (mode.HomeAssistantDecides || mode.OptionFor(value) is not { } option || option.Kind == ModeKind.Normal)
			return false;

		bool resets = mode.NormalOption is not null
			&& (option.ResetOnPeriodStartId is { Length: > 0 }
				|| (option.ResetOnPresence && (option.ResetPresenceSensors.Count > 0 || motionSensors > 0)));

		bool aPeriodSetsAnother = periods.Any(period =>
			period.SetsModeId?.Trim() is { Length: > 0 } target
			&& !string.Equals(target, option.Key, StringComparison.OrdinalIgnoreCase));

		bool quietSetsAnother = motionSensors > 0
			&& mode.Options.Any(other =>
				!ReferenceEquals(other, option) && other.Kind != ModeKind.Normal && other.ActivateAfterNoMotionMinutes is > 0);

		bool forcedByAnEntity = mode.Options.Any(other => other.ActivateWhileOn.Count > 0);

		return !(resets || aPeriodSetsAnother || quietSetsAnother || forcedByAnEntity);
	}
}
