using System.Security.Claims;

namespace Adaptive.Hosting;

/// <summary>Who an app lets change its settings.</summary>
public enum WhoMayChange
{
	/// <summary>Home Assistant's own administrators, asked for over the app's connection.</summary>
	Administrators,

	/// <summary>Every signed-in Home Assistant account.</summary>
	Everyone
}

/// <summary>The role a session carries when its account may change settings, whichever rule the app chose.</summary>
public static class SettingsAccess
{
	public const string Role = "may-change-settings";

	public static bool IsGranted(ClaimsPrincipal? account) => account?.IsInRole(Role) == true;
}
