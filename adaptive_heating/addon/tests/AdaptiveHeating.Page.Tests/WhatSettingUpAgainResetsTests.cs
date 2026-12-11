using System.Collections;
using System.Globalization;
using System.Reflection;

using Adaptive.Engine;
using Adaptive.Settings;
using Adaptive.UI;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The lists the "set up again" confirmation shows, held against what the rebuild really does.</summary>
public sealed class WhatSettingUpAgainResetsTests
{
	private static IReadOnlyList<PropertyInfo> RoomProperties { get; } =
	[.. typeof(AreaConfig)
		.GetProperties(BindingFlags.Public | BindingFlags.Instance)
		.Where(property => property.CanWrite)
		.Where(property => property.Name is not nameof(AreaConfig.AreaId))];

	[Fact]
	public void Every_line_names_real_properties_and_none_twice()
	{
		HashSet<string> known = new(RoomProperties.Select(property => property.Name), StringComparer.Ordinal);
		List<string> named = [.. SetupAgainEffects.Reset.Concat(SetupAgainEffects.Unchanged).SelectMany(effect => effect.RoomFields)];

		Assert.All(named, name => Assert.Contains(name, known));
		Assert.Equal(named.Count, named.Distinct(StringComparer.Ordinal).Count());
	}

	// Fails when Apply starts keeping a property listed as reset, or stops keeping one listed as unchanged.
	[Fact]
	public void A_rebuild_resets_and_keeps_exactly_what_the_lists_say()
	{
		AreaConfig before = new() { AreaId = "stue" };

		foreach (PropertyInfo property in RoomProperties)
			property.SetValue(before, Filled(property.PropertyType));

		HeatingConfig config = new() { Areas = [before] };
		AreaSetupService.Apply(config, new SetupPlan([], [new AreaRebuildPlan("stue", 0, 0, false)], []));
		AreaConfig after = Assert.Single(config.Areas);

		HashSet<string> kept = new(SetupAgainEffects.Unchanged.SelectMany(effect => effect.RoomFields), StringComparer.Ordinal);

		foreach (PropertyInfo property in RoomProperties)
		{
			if (kept.Contains(property.Name))
				Assert.Equal(property.GetValue(before), property.GetValue(after));
			else
				Assert.Null(property.GetValue(after));
		}
	}

	// Any non-null value of the type; a shape nothing here can fill throws instead of being skipped.
	private static object Filled(Type declared)
	{
		Type type = Nullable.GetUnderlyingType(declared) ?? declared;

		if (type == typeof(string))
			return "switch.one";

		if (type.IsEnum)
			return Enum.GetValues(type).GetValue(0)!;

		if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
		{
			IList list = (IList)Activator.CreateInstance(type)!;
			Type element = type.GetGenericArguments()[0];
			list.Add(element == typeof(string) ? "switch.one" : Activator.CreateInstance(element));
			return list;
		}

		return Convert.ChangeType(1, type, CultureInfo.InvariantCulture);
	}
}
