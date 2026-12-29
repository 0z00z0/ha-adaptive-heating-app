using Adaptive.UI;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Localization;

namespace AdaptiveHeating.Page.Presentation;

/// <summary>The frame's menu: the dashboard for anyone, Activity and Settings for an account that may change settings.</summary>
public static class HeatingMenu
{
	/// <summary>Titles are asked on every draw, so the page's language applies.</summary>
	public static AdaptiveMenu Build(IStringLocalizer<Resources.PageStrings> words) =>
		new(
			new MarkupString("<path d=\"M10 3c0 3-2 3-2 5.5S10 11 10 14\" /><path d=\"M15 6c0 2.5-1.6 2.5-1.6 4.5S15 13 15 15\" /><path d=\"M5 20h14\" stroke-width=\"1.2\" opacity=\".5\" />"),
			[
				new MenuItem("", () => words["NavDashboard"].Value, new MarkupString("<path d=\"M4 7h10M4 12h16M4 17h7\" />")),
				new MenuItem(
					"activity",
					() => words["NavActivity"].Value,
					new MarkupString("<path d=\"M8 6h12M8 12h12M8 18h12\" /><circle cx=\"4\" cy=\"6\" r=\"1\" /><circle cx=\"4\" cy=\"12\" r=\"1\" /><circle cx=\"4\" cy=\"18\" r=\"1\" />"),
					NeedsSettingsAccess: true),
				new MenuItem(
					"settings",
					() => words["NavSettings"].Value,
					new MarkupString("<circle cx=\"12\" cy=\"12\" r=\"3\" /><path d=\"M12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M5.6 18.4l2.1-2.1M16.3 7.7l2.1-2.1\" />"),
					NeedsSettingsAccess: true)
			]);
}
