namespace Adaptive.UI;

/// <summary>One section of a settings page. The id is what <c>?section=</c> carries.</summary>
public sealed record SettingsTab(string Id, string Title);
