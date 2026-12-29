namespace Adaptive.UI;

/// <param name="Id">The value a label field stores, since Home Assistant keeps the id through a rename.</param>
/// <param name="Name">The display name, which is all a person ever sees.</param>
public sealed record LabelOption(string Id, string Name);
