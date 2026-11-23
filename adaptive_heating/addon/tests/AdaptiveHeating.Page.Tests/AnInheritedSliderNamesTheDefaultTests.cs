using System.Text.Json;
using System.Text.RegularExpressions;

using Adaptive.Settings;

using AdaptiveLighting.Web.Components;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>A slider dragged back to its default shows the house's value, never the room's own one it is leaving.</summary>
public sealed class AnInheritedSliderNamesTheDefaultTests
{
	// The schedule holds 20; the room holds 23 of its own. The pocket's words are what the browser shows during the drag.
	[Fact]
	public async Task The_default_stop_shows_the_houses_value_and_not_the_rooms_own()
	{
		AreaConfig room = new() { AreaId = "stue", PeriodTemperatures = [new RoomPeriodTemperature { PeriodId = "period_001", Temperature = 23 }] };

		string html = await Rendered(room);
		string pocket = JsonDocument.Parse(System.Net.WebUtility.HtmlDecode(Regex.Match(html, "data-psl-readouts=\"([^\"]*)\"").Groups[1].Value))
			.RootElement[0].GetProperty("t").GetString()!;
		string borrowed = System.Net.WebUtility.HtmlDecode(Regex.Match(html, "class=\"psl-borrowed\">([^<]*)<").Groups[1].Value);


		Assert.Equal(["20 °C", "20 °C"], [pocket, borrowed]);
		Assert.DoesNotContain("23", pocket + borrowed, StringComparison.Ordinal);
	}

	private static async
 Task<string> Rendered(AreaConfig room)
	{
		await using ServiceProvider services = new ServiceCollection().AddLogging().BuildServiceProvider();
		await using HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());

		return await renderer.Dispatcher.InvokeAsync(async () =>
		{
			HtmlRootComponent root = await renderer.RenderComponentAsync<LevelsEditor>(ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(LevelsEditor.Periods)] = new List<TimePeriodConfig> { new() { Id = "period_001", Name = "Morning", Start = "06:30", Temperature = 20 } },
				[nameof(LevelsEditor.Room)] = room
			}));

			return root.ToHtmlString();
		});
	}
}
