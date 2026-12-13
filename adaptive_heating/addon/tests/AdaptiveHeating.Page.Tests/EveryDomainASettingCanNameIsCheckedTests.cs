using System.Text.RegularExpressions;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Settings;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>An entity a page picker offers is one the save check knows, so a real entity is never refused as unknown.</summary>
public sealed class EveryDomainASettingCanNameIsCheckedTests
{
	[Fact]
	public void Every_domain_a_page_picker_offers_is_one_the_save_check_asks_the_house_for()
	{
		string sources = Path.Combine(RepositoryRoot(), "adaptive_heating", "addon", "src");
		HashSet<string> offered = new(StringComparer.Ordinal);

		foreach (string file in Directory.EnumerateFiles(sources, "*.*", SearchOption.AllDirectories)
			.Where(path => path.EndsWith(".cs", StringComparison.Ordinal) || path.EndsWith(".razor", StringComparison.Ordinal))
			.Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
		{
			string text = File.ReadAllText(file);

			foreach (Match call in Regex.Matches(text, @"EntitiesInDomains\(([^)]*)\)"))
				offered.UnionWith(Regex.Matches(call.Groups[1].Value, "\"([a-z_]+)\"").Select(domain => domain.Groups[1].Value));

			foreach (Match call in Regex.Matches(text, @"EntitiesWithDeviceClass\(""([a-z_]+)"""))
				offered.Add(call.Groups[1].Value);
		}

		Assert.NotEmpty(offered);
		Assert.Empty(offered.Except(WhatTheDocumentNames.Domains).Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task The_save_check_is_told_the_house_mode_dropdowns_live_options()
	{
		await using AnOpenConnection open = await AnOpenConnection.StartAsync(
			null, TheRoomsFollowTheHouseModeTests.SelectorOn("Normal", DateTimeOffset.UnixEpoch));

		HeatingConfig document = HeatingConfig.CreateDefault();
		document.Global.HouseMode = new HouseModeConfig { Entity = TheRoomsFollowTheHouseModeTests.Selector };

		Assert.Equal(["Normal", "Borte", "Sover"], WhatTheDocumentNames.CheckedAgainst(open.Model, document).LiveSelectOptions);
	}

	private static string RepositoryRoot()
	{
		DirectoryInfo? walking = new(AppContext.BaseDirectory);

		while (walking is not null && !Directory.Exists(Path.Combine(walking.FullName, "custom_components")))
			walking = walking.Parent;

		return walking?.FullName ?? throw new DirectoryNotFoundException($"No repository root above {AppContext.BaseDirectory}.");
	}
}
