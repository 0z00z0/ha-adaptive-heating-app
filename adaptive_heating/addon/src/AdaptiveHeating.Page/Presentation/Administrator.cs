using System.Security.Claims;

namespace AdaptiveHeating.Page.Presentation;

/// <summary>The role a Home Assistant administrator's session carries. Settings and Activity are theirs alone.</summary>
public static class Administrator
{
	public const string Role = "administrator";

	public static bool Is(ClaimsPrincipal? account) => account?.IsInRole(Role) == true;
}
