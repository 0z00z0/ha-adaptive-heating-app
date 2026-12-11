using System.Security.Claims;
using System.Text.Encodings.Web;

using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

using AdaptiveHeating.Page.Presentation;

namespace AdaptiveHeating.AddOn.Ingress;

/// <summary>
/// Resolves who is signed in, once per request, behind one scheme. Every page and every endpoint asks this
/// principal, and none of them asks which way the request came in.
/// </summary>
public sealed class IngressAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
	private readonly WayIn _wayIn;
	private readonly Administrators _administrators;

	public IngressAuthenticationHandler(
		IOptionsMonitor<AuthenticationSchemeOptions> options,
		ILoggerFactory logger,
		UrlEncoder encoder,
		WayIn wayIn,
		Administrators administrators)
		: base(options, logger, encoder)
	{
		_wayIn = wayIn ?? throw new ArgumentNullException(nameof(wayIn));
		_administrators = administrators ?? throw new ArgumentNullException(nameof(administrators));
	}

	/// <inheritdoc/>
	protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
	{
		// The socket first, always. The identity headers are worth nothing on any other listener, because
		// only Home Assistant's gateway strips incoming copies of them before it sets its own.
		if (!_wayIn.IsIngress(Context))
			return AuthenticateResult.NoResult();

		if (IngressIdentity.Read(Context.Request) is not { } principal)
			return AuthenticateResult.NoResult();

		if (principal.FindFirst(ClaimTypes.NameIdentifier)?.Value is { } id
			&& await _administrators.IsAdministratorAsync(id, Context.RequestAborted).ConfigureAwait(false))
			((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(ClaimTypes.Role, Administrator.Role));

		return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name));
	}
}

/// <summary>What the page knows about the person reading it.</summary>
public static class SignedIn
{
	/// <summary>The display name, or <c>null</c> where nobody was named.</summary>
	public static string? DisplayName(ClaimsPrincipal? principal) =>
		principal?.FindFirst("display_name")?.Value;
}
