using Microsoft.AspNetCore.Components;

namespace Adaptive.UI;

/// <summary>What an app puts in the frame. Registered as a singleton.</summary>
/// <param name="BrandIcon">The inside of a 24 by 24 SVG drawing, beside the app's name.</param>
/// <param name="Items">The pages, drawn in this order in the top bar and the tab bar.</param>
public sealed record AdaptiveMenu(MarkupString BrandIcon, IReadOnlyList<MenuItem> Items);

/// <param name="Address">Relative, such as <c>settings</c>; empty for the start page.</param>
/// <param name="Title">Asked on every draw, because the language differs from page to page.</param>
/// <param name="Icon">The inside of a 24 by 24 SVG drawing, as the brand icon is.</param>
public sealed record MenuItem(string Address, Func<string> Title, MarkupString Icon, bool NeedsSettingsAccess = false);
