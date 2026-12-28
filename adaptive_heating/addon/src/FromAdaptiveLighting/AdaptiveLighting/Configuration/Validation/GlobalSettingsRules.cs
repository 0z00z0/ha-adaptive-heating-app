using Adaptive.Engine;

using AdaptiveLighting.Configuration;

namespace Adaptive.Settings;

/// <summary>The house-wide settings: the numbers, the entities they name, the labels, and the forecast.</summary>
internal static class GlobalSettingsRules
{
	internal static void Validate(GlobalConfig global, ValidationContext context, ValidationResult result)
	{
		IReadOnlyCollection<string>? knownEntityIds = context.KnownEntityIds;

		ValidateIncludeLabel(global, context.LabelsInUse, result);

		if (global.BoostMinutes is < 15 or > 1440)
			result.AddError($"Global.BoostMinutes {global.BoostMinutes} is outside 15–1440.");

		if (global.CycleMinutes is < 10 or > 60)
			result.AddError($"Global.CycleMinutes {global.CycleMinutes} is outside 10–60.");

		if (global.SensorStaleAfterMinutes is < 15 or > 1440)
			result.AddError($"Global.SensorStaleAfterMinutes {global.SensorStaleAfterMinutes} is outside 15–1440.");

		ValidateEmbedFrom(global, result);

		// A warning: an unrecognised word must never stop a house starting.
		if (global.LogLevel is { Length: > 0 } logLevel && LogLevelSetting.Read(logLevel) is null)
			result.AddWarning(
				$"Global.LogLevel '{logLevel}' is not one of {string.Join(", ", LogLevelSetting.Accepted)}, so the host's own level stays in force.");

		if (knownEntityIds is null)
			return;

		// The select stays an error: unreadable from the start, the house would run as Normal whatever mode it is in.
		if (global.HouseMode?.Entity is { Length: > 0 } houseMode && !knownEntityIds.Contains(houseMode))
			result.AddError($"Global.HouseMode.Entity refers to '{houseMode}', which Home Assistant does not know.");

		// Fails open: an unknown or non-sensor id leaves every room with no outdoor reading, which is the case the
		// staleness rule already covers, so refusing the save would block the page that fixes the id.
		if (global.OutdoorSensor is { Length: > 0 } outdoor)
		{
			if (outdoor.Domain() is not "sensor")
				result.AddWarning($"Global.OutdoorSensor '{outdoor}' is not a sensor entity; every room runs without an outdoor reading.");
			else if (!knownEntityIds.Contains(outdoor))
				result.AddWarning($"Global.OutdoorSensor '{outdoor}' is not known to Home Assistant; every room runs without an outdoor reading until it appears.");
		}

		if (global.ForecastEntity is { Length: > 0 } forecast)
		{
			if (forecast.Domain() is not "weather")
				result.AddWarning($"Global.ForecastEntity '{forecast}' is not a weather entity; no forecast can be read from it.");
			else if (!knownEntityIds.Contains(forecast))
				result.AddWarning($"Global.ForecastEntity '{forecast}' is not known to Home Assistant; no forecast can be read until it appears.");
		}
	}

	/// <summary>A warning where the forecast a warm-up is planned on has no entity.</summary>
	/// <remarks>
	///     Never an error: a document from the defaults names no entity, and refusing it would leave a fresh install
	///     unable to save. The warm-up plans on the outdoor measurement until an entity is named.
	/// </remarks>
	internal static void ValidateForecast(GlobalConfig global, ValidationResult result)
	{
		if (global.ForecastEntity is not { Length: > 0 })
			result.AddWarning("The forecast has no entity.");
	}

	// A warning: the unreadable entry is left out of the header, and refusing the save would block the fix.
	private static void ValidateEmbedFrom(GlobalConfig global, ValidationResult result)
	{
		for (int i = 0; i < global.EmbedFrom.Count; i++)
		{
			string entry = global.EmbedFrom[i];

			if (EmbedOrigin.TryRead(entry, out _))
				continue;

			result.AddWarning(string.IsNullOrWhiteSpace(entry)
				? $"Global.EmbedFrom has an empty address at position {i + 1}; remove it."
				: $"Global.EmbedFrom entry '{entry}' is not an address a browser can match, so it is left out. Write the scheme, host and port only, as in http://10.0.0.5:8123.");
		}
	}

	/// <summary>A label setting holding no label id the house knows, which matches nothing.</summary>
	internal static void ValidateLabelsAreIds(
		GlobalConfig global,
		IReadOnlyCollection<string>? knownLabelIds,
		ValidationResult result)
	{
		foreach ((string setting, string value) in LabelTranslation.NotIds(global, knownLabelIds))
			result.AddWarning(
				$"Global.{setting} is '{value}', which Home Assistant does not know as a label id, so it matches nothing. "
				+ "Pick the label again on the settings page.");
	}

	/// <summary>The include label, when nothing in Home Assistant carries it.</summary>
	/// <remarks>The filter fails closed room by room, so this says once that one typo at the top of the file is behind every per-room message.</remarks>
	private static void ValidateIncludeLabel(
		GlobalConfig global,
		IReadOnlyCollection<string>? labelsInUse,
		ValidationResult result)
	{
		if (labelsInUse is null || global.IncludeLabel is not { Length: > 0 } include)
			return;

		if (!labelsInUse.Contains(include, StringComparer.OrdinalIgnoreCase))
			result.AddWarning(
				$"Global.IncludeLabel is '{include}', which nothing in Home Assistant carries — with it set and unmatched, "
				+ "no room finds a heater to manage. Label the heaters in Home Assistant or pick their label; with no label, no room is managed.");
	}
}
