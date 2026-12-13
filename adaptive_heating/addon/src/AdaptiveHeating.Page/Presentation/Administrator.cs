using System.Security.Claims;

namespace AdaptiveHeating.Page.Presentation;

/// <summary>The role a Home Assistant administrator's session carries, which alone reaches Settings and Activity.</summary>
public static class Administrator
{
	public const string Role = "administrator";

	public static bool Is(ClaimsPrincipal? account) => account?.IsInRole(Role) == true;
}
