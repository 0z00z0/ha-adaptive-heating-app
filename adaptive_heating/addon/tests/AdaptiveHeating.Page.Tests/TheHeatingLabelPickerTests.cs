using Adaptive.UI;

using AdaptiveLighting.Web.Components;

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The heating label's picker on the House tab offers no way back to no label.</summary>
public sealed class TheHeatingLabelPickerTests
{
	private static readonly LabelOption[] Labels = [new("heating", "Heating"), new("varme", "Varme")];

	[Fact]
	public async Task A_picked_label_offers_no_empty_choice()
	{
		string html = await Rendered("heating");

		Assert.DoesNotMatch("<option value(=\"\")?[ >]", html);
		Assert.Contains("value=\"varme\"", html, StringComparison.Ordinal);
	}

	[Fact]
	public async Task An_unpicked_label_shows_the_prompt_but_cannot_pick_it()
	{
		string html = await Rendered(null);

		Assert.Matches("<option value(=\"\")? disabled>Pick a label</option>", html);
	}

	private static async Task<string> Rendered(string? value)
	{
		await using ServiceProvider services = new ServiceCollection().AddLogging().BuildServiceProvider();
		await using HtmlRenderer renderer = new(services, services.GetRequiredService<ILoggerFactory>());

		return await renderer.Dispatcher.InvokeAsync(async () =>
		{
			HtmlRootComponent root = await renderer.RenderComponentAsync<LabelPicker>(ParameterView.FromDictionary(new Dictionary<string, object?>
			{
				[nameof(LabelPicker.Value)] = value,
				[nameof(LabelPicker.Options)] = Labels,
				[nameof(LabelPicker.NoneLabel)] = "Pick a label",
				[nameof(LabelPicker.AllowNone)] = false,
			}));

			return root.ToHtmlString();
		});
	}
}
