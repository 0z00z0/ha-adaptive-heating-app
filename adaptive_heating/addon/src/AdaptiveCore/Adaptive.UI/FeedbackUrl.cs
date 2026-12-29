namespace Adaptive.UI;

/// <summary>The address of a prefilled "new issue" form. Nothing is sent from inside the app.</summary>
public static class FeedbackUrl
{
	/// <param name="address">The issue form, with no query of its own.</param>
	/// <param name="version">The running version, written into the body.</param>
	public static string Build(Uri address, string version)
	{
		ArgumentNullException.ThrowIfNull(address);

		string title = Uri.EscapeDataString("Feedback: ");
		string body = Uri.EscapeDataString($"Version: {version}\n\n");

		return $"{address.AbsoluteUri}?title={title}&body={body}";
	}
}
