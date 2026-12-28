using Adaptive.Engine;

using AdaptiveLighting.Configuration;

namespace Adaptive.Settings;

/// <summary>The house-mode rules: structural problems are document-level errors, classification quirks warnings.</summary>
// Named for the section rather than for the house mode alone: AdaptiveLighting.Engine already has an internal
// HouseModeRules, and the two would be ambiguous wherever both namespaces are in scope.
internal static class HouseModeSectionRules
{
	internal static void Validate(
		HeatingConfig config,
		IReadOnlyCollection<string>? knownEntityIds,
		IReadOnlyCollection<string>? liveSelectOptions,
		ValidationResult result)
	{
		HouseModeConfig? houseMode = config.Global.HouseMode;
		List<TimePeriodConfig> periods = config.Periods;

		foreach (TimePeriodConfig? period in periods.Where(p => p.SetsModeId is { Length: > 0 }))
		{
			string setsMode = period.SetsModeId!;
			HouseModeOptionConfig? option = houseMode?.OptionWithKey(setsMode);

			// A live option the owner has not tagged yet is still legitimate, and has no id to be named by, so the
			// raw value is still matched. Erroring on it would deadlock the save, because tagging it is itself a save.
			bool isLiveOption = liveSelectOptions?.Any(live => live.SameName(setsMode)) ?? false;

			if (option is null && !isLiveOption)
				result.AddError($"Period '{period.Name}' switches the house mode to '{setsMode}', which matches no house-mode option — neither a configured one nor a live option of the select.");
			else if (option?.Kind == ModeKind.Normal)
				result.AddWarning($"Period '{period.Name}' changes the house mode to '{option.Value}', which is Normal, so its start ends any other mode.");
		}

		ValidateSleepPath(config, houseMode, result);

		if (houseMode is not null)
			ValidateAuthority(config, houseMode, result);

		if (houseMode?.Entity is not { Length: > 0 })
			return;

		// The "unknown to HA" half of the entity check is in GlobalSettingsRules.
		if (!houseMode.Entity.HasDomain("input_select"))
			result.AddError($"HouseMode.Entity '{houseMode.Entity}' is not an input_select. The house mode is a Home Assistant dropdown helper.");

		foreach (HouseModeOptionConfig option in houseMode.Options)
			if (string.IsNullOrWhiteSpace(option.Value))
				result.AddError("A HouseMode option has a blank Value.");

		IEnumerable<string> duplicateOptions = houseMode.Options
			.Where(o => !string.IsNullOrWhiteSpace(o.Value))
			.GroupBy(o => o.Value.Trim(), StringComparer.OrdinalIgnoreCase)
			.Where(g => g.Count() > 1)
			.Select(g => g.Key);

		foreach (string? value in duplicateOptions)
			result.AddError($"Duplicate HouseMode option value '{value}'.");

		ValidateNormalCount(houseMode, result);
		ValidateAwayReachable(houseMode, result);

		foreach (HouseModeOptionConfig? option in houseMode.Options.Where(o => !string.IsNullOrWhiteSpace(o.Value)))
			ValidateOption(config, option, knownEntityIds, result);

		if (liveSelectOptions is not null)
			WarnOnLiveOptionMismatch(houseMode, liveSelectOptions, result);
	}

	/// <summary>Home Assistant's authority stands the engine's own mode rules down; this names the ones gone quiet.</summary>
	/// <remarks>
	///     Warnings throughout. Each rule degrades to one that no longer fires, and an error would block the save from
	///     the page that hands the authority back. Resets are not named: whatever moves the dropdown also ends the modes.
	/// </remarks>
	private static void ValidateAuthority(
		HeatingConfig config,
		HouseModeConfig houseMode,
		ValidationResult result)
	{
		if (houseMode.Authority is not HouseModeAuthority.HomeAssistant)
			return;

		// HomeAssistantDecides is false without an entity, so the engine still decides and nothing below is dormant.
		if (!houseMode.HomeAssistantDecides)
		{
			result.AddWarning(
				"Home Assistant is set to decide the house mode, but no dropdown is picked, so Adaptive Heating still "
				+ "decides it. Pick the dropdown, or choose Adaptive Heating.");
			return;
		}

		List<string> setsMode = [.. config.Periods
			.Where(period => period.SetsModeId is { Length: > 0 })
			.Select(period => $"'{period.Name}'")];

		if (setsMode.Count > 0)
			result.AddWarning(
				$"Home Assistant decides the house mode, so Adaptive Heating does not change it when {string.Join(", ", setsMode)} "
				+ "starts. Clear the mode there, or let Adaptive Heating decide.");

		foreach (HouseModeOptionConfig option in houseMode.Options)
		{
			// The same predicates ModeMonitor stands down on, member for member. A rule that was never live under
			// either authority is not dormant, and saying it is sends somebody looking for an automation that
			// never ran: Normal is exempt from both no-motion and reset, and a zero minute count arms nothing.
			if (option.Kind != ModeKind.Normal && option.ActivateAfterNoMotionMinutes is > 0)
				result.AddWarning(
					$"Home Assistant decides the house mode, so Adaptive Heating does not turn on '{option.Value}' after a "
					+ "time without movement.");

			if (option.ActivateWhileOn.Count > 0)
				result.AddWarning(
					$"Home Assistant decides the house mode, so Adaptive Heating does not turn on '{option.Value}' while a "
					+ "listed entity is on.");
		}
	}

	/// <summary>One Normal, no more. With none the first option is treated as Normal; with several the first wins.</summary>
	private static void ValidateNormalCount(HouseModeConfig houseMode, ValidationResult result)
	{
		List<HouseModeOptionConfig> configured = houseMode.Options.Where(o => !string.IsNullOrWhiteSpace(o.Value)).ToList();
		if (configured.Count == 0)
			return;

		int normals = configured.Count(o => o.Kind == ModeKind.Normal);
		if (normals == 0)
			result.AddWarning($"No house mode is marked Normal, so Adaptive Heating treats '{configured[0].Value}' as Normal. Mark one as Normal.");
		else if (normals > 1)
			result.AddWarning("More than one house mode is marked Normal. Adaptive Heating uses the first.");
	}

	/// <summary>Warns when nothing is marked Away, which makes every away behaviour unreachable.</summary>
	// A warning, never an error: such a house runs perfectly well, it simply never goes away.
	private static void ValidateAwayReachable(HouseModeConfig houseMode, ValidationResult result)
	{
		if (houseMode.Options.All(o => string.IsNullOrWhiteSpace(o.Value)) || houseMode.HasAwayOption)
			return;

		result.AddWarning(
			"No house mode is marked Away, so Adaptive Heating never lowers the rooms for an empty house. Mark the one the household uses when leaving.");
	}

	/// <summary>Per-option rules: reset triggers, and reset fields set on a Normal option.</summary>
	private static void ValidateOption(
		HeatingConfig config,
		HouseModeOptionConfig option,
		IReadOnlyCollection<string>? knownEntityIds,
		ValidationResult result)
	{
		bool isNormal = option.Kind == ModeKind.Normal;
		bool isAwayOrGuest = option.Kind is ModeKind.Away or ModeKind.Guest;
		// Whatever moves the dropdown under Home Assistant's authority also ends the modes.
		bool resetsAreOurs = config.Global.HouseMode?.HomeAssistantDecides is not true;

		// ClampPeriodId is load-bearing only on Sleep, so a dangling id errors only there.
		if (option.ClampPeriodId is { Length: > 0 } clamp)
		{
			if (option.Kind != ModeKind.Sleep)
				result.AddWarning($"House mode '{option.Value}' names a period as its upper limit, but it is {option.Kind} and only Sleep uses one. Nothing happens.");
			else if (ValidationRanges.PeriodWithKey(config.Periods, clamp) is null)
				result.AddError($"HouseMode option '{option.Value}' ClampPeriodId '{clamp.Trim()}' matches no configured period.");
		}

		if (option.NightSetback && option.Kind != ModeKind.Sleep)
			result.AddWarning($"House mode '{option.Value}' has night setback on, but it is {option.Kind} and only Sleep uses it. Nothing happens.");

		// Normal is the reset target, so a trigger on it is inert.
		if (resetsAreOurs && isNormal && option.HasResetTrigger)
			result.AddWarning($"House mode '{option.Value}' is Normal, the one Adaptive Heating goes back to, so its own reset does nothing.");

		if (resetsAreOurs && isAwayOrGuest && !option.HasResetTrigger)
			result.AddWarning($"House mode '{option.Value}' is {option.Kind} and has no reset, so it stays on until somebody changes it.");

		if (option.ResetOnPeriodStartId is { Length: > 0 } resetPeriod
			&& ValidationRanges.PeriodWithKey(config.Periods, resetPeriod) is null)
		{
			if (isNormal)
				result.AddWarning($"House mode '{option.Value}' resets when a period starts that does not exist. It is Normal, so nothing happens.");
			else
				result.AddError($"HouseMode option '{option.Value}' ResetOnPeriodStartId '{resetPeriod.Trim()}' matches no configured period.");
		}

		if (option.ResetPresenceGraceMinutes < 0)
			result.AddError($"HouseMode option '{option.Value}' ResetPresenceGraceMinutes must not be negative (is {option.ResetPresenceGraceMinutes}).");

		// Zero would fire the instant motion stops.
		if (option.ActivateAfterNoMotionMinutes is { } idleMinutes)
		{
			if (idleMinutes <= 0)
				result.AddError($"HouseMode option '{option.Value}' ActivateAfterNoMotionMinutes must be positive (is {idleMinutes}).");
			else if (isNormal)
				result.AddWarning($"House mode '{option.Value}' is Normal, so Adaptive Heating never turns it on after a time without movement.");
		}

		if (isNormal && option.ActivateWhileOn.Any(s => !string.IsNullOrWhiteSpace(s)))
			result.AddWarning($"House mode '{option.Value}' is Normal, so the entities listed to turn it on do nothing.");

		// Read as on/off, so only input_boolean, switch and binary_sensor can force the mode.
		foreach (string? sensor in option.ActivateWhileOn.Where(s => !isNormal && !string.IsNullOrWhiteSpace(s)))
		{
			if (sensor.Domain() is not ("input_boolean" or "switch" or "binary_sensor"))
				result.AddWarning($"House mode '{option.Value}' lists '{sensor}' to turn it on. Only an input_boolean, a switch or a binary_sensor can, so it does nothing.");

			if (knownEntityIds is not null && !knownEntityIds.Contains(sensor))
				result.AddWarning($"House mode '{option.Value}' lists '{sensor}' to turn it on, but Home Assistant does not know it, so it does nothing.");
		}

		// Presence is detected on binary_sensor turn-on, or person/device_tracker moving to home. Nothing else.
		foreach (string? sensor in option.ResetPresenceSensors.Where(s => resetsAreOurs && !string.IsNullOrWhiteSpace(s)))
		{
			if (sensor.Domain() is not ("binary_sensor" or "person" or "device_tracker"))
				result.AddWarning($"House mode '{option.Value}' lists '{sensor}' to end it. Only a binary_sensor, a person or a device_tracker can, so it does nothing.");

			if (knownEntityIds is not null && !knownEntityIds.Contains(sensor))
				result.AddWarning($"House mode '{option.Value}' lists '{sensor}' to end it, but Home Assistant does not know it, so it does nothing.");
		}
	}

	/// <summary>When any option is Sleep, the clamp chain must resolve: every room obeys sleep.</summary>
	private static void ValidateSleepPath(HeatingConfig config, HouseModeConfig? houseMode, ValidationResult result)
	{
		List<HouseModeOptionConfig> sleepOptions = houseMode?.Options.Where(o => o.Kind == ModeKind.Sleep).ToList() ?? [];

		foreach (HouseModeOptionConfig? option in sleepOptions)
		{
			if (HouseModeConfig.SleepClampPeriodFor(option, config.Periods) is null)
				result.AddError(
					$"Sleep option '{option.Value}' has no period to hold the rooms at or below: " +
					"pick one under the option on the House modes tab.");
		}
	}

	private static void WarnOnLiveOptionMismatch(
		HouseModeConfig houseMode,
		IReadOnlyCollection<string> liveSelectOptions,
		ValidationResult result)
	{
		foreach (HouseModeOptionConfig option in houseMode.Options)
			if (option.Value is { Length: > 0 }
				&& !liveSelectOptions.Any(live => live.SameName(option.Value)))
				result.AddWarning(
					$"House mode {HelperOrphan.NoLongerOffered(option.Value)}, so Adaptive Heating never sees it.");
	}
}
