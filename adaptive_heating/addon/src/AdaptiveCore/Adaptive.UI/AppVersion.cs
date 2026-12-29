using System.Reflection;

namespace Adaptive.UI;

/// <summary>The running app's version, read from the entry assembly so that a copy of this library cannot freeze it.</summary>
public static class AppVersion
{
	private static readonly Assembly? App = Assembly.GetEntryAssembly();

	private static readonly string? Full =
		App?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
		?? App?.GetName().Version?.ToString();

	/// <summary>The number a person quotes: what stands before any '+'.</summary>
	public static string Text { get; } = Full?.Split('+')[0] ?? "unknown";

	/// <summary>What makes an asset address new: the commit after the '+', or the version where there is none.</summary>
	// The version number alone is bumped per release, so two builds of one version would share an address.
	public static string Token { get; } = Short(Full?[(Full.IndexOf('+') + 1)..] ?? "0");

	private static string Short(string token) => token.Length > 12 ? token[..12] : token;
}
