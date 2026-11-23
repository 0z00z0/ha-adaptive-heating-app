using System.Reflection;

namespace AdaptiveHeating.Page.Presentation;

/// <summary>How the integration's version stands against the add-on's, which carries the same number when they match.</summary>
public enum IntegrationFit
{
	NotHeardFrom,
	Matches,
	Older,
	Newer
}

/// <summary>The version each half runs, which is what explains a setting somebody cannot find.</summary>
/// <param name="AddOn">The add-on's own version.</param>
/// <param name="Integration">What the integration reported, or <c>null</c> while nothing has been heard from it.</param>
/// <param name="Vocabulary">The vocabulary version this half states.</param>
public sealed record HalfVersions(string AddOn, string? Integration, int Vocabulary)
{
	/// <summary>The add-on's own version, taken from the assembly rather than written down twice.</summary>
	public static string AddOnVersion { get; } = Read(typeof(HalfVersions).Assembly);

	/// <summary>The integration against the add-on.</summary>
	public IntegrationFit Fit => Integration is not { Length: > 0 } integration
		? IntegrationFit.NotHeardFrom
		: Compare(integration, AddOn) switch
		{
			< 0 => IntegrationFit.Older,
			> 0 => IntegrationFit.Newer,
			_ => IntegrationFit.Matches
		};

	// Semantic versioning order: numbers first, then a release above any of its previews.
	private static int Compare(string left, string right)
	{
		(string leftCore, string? leftPreview) = Split(left);
		(string rightCore, string? rightPreview) = Split(right);

		int core = CompareParts(leftCore, rightCore);
		if (core != 0)
			return core;

		if (leftPreview is null || rightPreview is null)
			return (leftPreview is null ? 1 : 0) - (rightPreview is null ? 1 : 0);

		return CompareParts(leftPreview, rightPreview);
	}

	private static (string Core, string? Preview) Split(string version)
	{
		int dash = version.IndexOf('-', StringComparison.Ordinal);
		return dash >= 0 ? (version[..dash], version[(dash + 1)..]) : (version, null);
	}

	// preview.10 sorts above preview.9, so numeric parts compare as numbers.
	private static int CompareParts(string left, string right)
	{
		string[] leftParts = left.Split('.');
		string[] rightParts = right.Split('.');

		for (int i = 0; i < Math.Max(leftParts.Length, rightParts.Length); i++)
		{
			string a = i < leftParts.Length ? leftParts[i] : "0";
			string b = i < rightParts.Length ? rightParts[i] : "0";

			int order = int.TryParse(a, out int x) && int.TryParse(b, out int y)
				? x.CompareTo(y)
				: string.CompareOrdinal(a, b);

			if (order != 0)
				return Math.Sign(order);
		}

		return 0;
	}

	private static string Read(Assembly assembly)
	{
		string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
			?? assembly.GetName().Version?.ToString()
			?? "unknown";

		int plus = version.IndexOf('+', StringComparison.Ordinal);
		return plus >= 0 ? version[..plus] : version;
	}
}
