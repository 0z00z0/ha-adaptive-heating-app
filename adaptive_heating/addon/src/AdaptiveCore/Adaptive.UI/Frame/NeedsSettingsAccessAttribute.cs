namespace Adaptive.UI;

/// <summary>Closes a page to an account that may not change settings. <see cref="AdaptiveRouter"/> reads it.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class NeedsSettingsAccessAttribute : Attribute;
