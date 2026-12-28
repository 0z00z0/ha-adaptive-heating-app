using System.Globalization;
using System.Net;

using Microsoft.AspNetCore.Http;

namespace AdaptiveHeating.AddOn.Ingress;

/// <summary>
/// Whether a request came from Home Assistant's ingress. Told by the socket, never by a header: a header is
/// something a caller writes and a socket is not.
/// </summary>
/// <remarks>
///     Every app on the Supervisor's network can open the port, so the sender is checked too. The ingress and the
///     watchdog both come from the Supervisor's address.
/// </remarks>
public sealed class WayIn
{
	/// <summary>The port Home Assistant's ingress reaches inside the container, named in the manifest.</summary>
	public const int DefaultIngressPort = 8099;

	/// <summary>The Supervisor's fixed address, the one Home Assistant requires an ingress page to accept.</summary>
	public static readonly IPAddress Supervisor = IPAddress.Parse("172.30.32.2");

	public WayIn(int ingressPort)
	{
		if (ingressPort is <= 0 or > 65535)
			throw new ArgumentOutOfRangeException(nameof(ingressPort), ingressPort, "A port is 1 to 65535.");

		IngressPort = ingressPort;
	}

	public int IngressPort { get; }

	/// <summary>Reads the configured port, falling back to the one the manifest names.</summary>
	public static int PortFrom(string? configured) =>
		int.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port is > 0 and <= 65535
			? port
			: DefaultIngressPort;

	/// <summary>True where the request landed on the ingress listener, from the Supervisor or from this machine itself.</summary>
	public bool IsIngress(HttpContext context)
	{
		ArgumentNullException.ThrowIfNull(context);

		return context.Connection.LocalPort == IngressPort && Accepts(context.Connection.RemoteIpAddress);
	}

	private static bool Accepts(IPAddress? sender)
	{
		if (sender is null)
			return false;

		// A dual-stack listener reports an IPv4 sender in its IPv6 form.
		IPAddress address = sender.IsIPv4MappedToIPv6 ? sender.MapToIPv4() : sender;

		return IPAddress.IsLoopback(address) || address.Equals(Supervisor);
	}
}

public static class OnlyTheIngress
{
	/// <summary>Answers every request from another sender with 403, before anything reads it.</summary>
	public static IApplicationBuilder UseOnlyTheIngress(this IApplicationBuilder app, WayIn wayIn)
	{
		ArgumentNullException.ThrowIfNull(app);
		ArgumentNullException.ThrowIfNull(wayIn);

		return app.Use((HttpContext context, RequestDelegate next) =>
		{
			if (wayIn.IsIngress(context))
				return next(context);

			context.Response.StatusCode = StatusCodes.Status403Forbidden;

			return Task.CompletedTask;
		});
	}
}
