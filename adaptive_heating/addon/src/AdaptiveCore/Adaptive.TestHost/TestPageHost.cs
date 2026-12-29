using System.Globalization;
using System.Security.Claims;

using Adaptive.HomeAssistant;
using Adaptive.Hosting;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Adaptive.TestHost;

/// <summary>Serves an app's pages on this machine with no Home Assistant under them, so a change can be looked at.</summary>
/// <remarks>
///     <c>--port 5300</c> another port than 5299, 0 for any free one; <c>--account ordinary</c> an account that may not
///     change settings; <c>--language nb-NO</c> that language whatever the browser asks for; <c>--wait starting</c> or
///     <c>unreachable</c> the page as it is before the house has been read.
/// </remarks>
public static class TestPageHost
{
	private const int DefaultPort = 5299;

	/// <summary>Runs until stopped. Answers the process's exit code.</summary>
	/// <param name="args">The process's own arguments, which the app may read its own from as well.</param>
	/// <param name="app">The app's settings. Its paths and its port are not used here.</param>
	/// <param name="configure">Registers the made-up house the pages are drawn from.</param>
	public static int Run<TRoot>(string[] args, AdaptiveAppSettings app, Action<WebApplicationBuilder>? configure = null)
		where TRoot : IComponent
	{
		ArgumentNullException.ThrowIfNull(app);

		WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

		if (!TryPort(builder.Configuration["port"], out int port))
		{
			Console.Error.WriteLine("--port takes a number from 0 to 65535.");

			return 1;
		}

		// Wired up automatically only in Development, and without it every stylesheet and blazor.web.js is missing.
		builder.WebHost.UseStaticWebAssets();

		// A dynamic port is refused on the localhost name, which stands for two addresses.
		builder.WebHost.UseUrls(port == 0
			? "http://127.0.0.1:0"
			: $"http://localhost:{port.ToString(CultureInfo.InvariantCulture)}");

		HomeAssistantLink link = new();

		if (builder.Configuration["wait"] is not { } wait)
			link.CameUp();
		else
			link.Refused(starting: wait == "starting");

		AdaptiveAppSettings shown = builder.Configuration["language"] is { Length: > 0 } language ? app with { Languages = [language] } : app;

		builder.Services.AddSingleton(shown);
		builder.Services.AddSingleton(TimeProvider.System);
		builder.Services.AddSingleton(TimeZoneInfo.Local);
		builder.Services.AddSingleton(link);
		builder.Services.AddCascadingAuthenticationState();
		builder.Services.AddAdaptivePages(shown);
		builder.Services.AddScoped<AuthenticationStateProvider>(_ =>
			new MadeUpAccount(mayChange: builder.Configuration["account"] != "ordinary"));

		configure?.Invoke(builder);

		WebApplication host = builder.Build();

		host.UseRequestLocalization();
		host.UseAntiforgery();
		host.MapStaticAssets();
		host.MapRazorComponents<TRoot>().AddInteractiveServerRenderMode();

		host.Lifetime.ApplicationStarted.Register(() => Console.WriteLine($"Pages on {string.Join(", ", host.Urls)}"));

		try
		{
			host.Run();
		}
		catch (IOException taken)
		{
			Console.Error.WriteLine($"Could not use port {port}: {taken.Message} Pass --port with another number.");

			return 1;
		}

		return 0;
	}

	private static bool TryPort(string? asked, out int port)
	{
		port = DefaultPort;

		return asked is null || (int.TryParse(asked, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port <= 65535);
	}

	private sealed class MadeUpAccount(bool mayChange) : AuthenticationStateProvider
	{
		private readonly Task<AuthenticationState> _state = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(
			new ClaimsIdentity(
				[
					new Claim(ClaimTypes.Name, "test"),
					new Claim("display_name", "Test"),
					.. mayChange ? [new Claim(ClaimTypes.Role, SettingsAccess.Role)] : Array.Empty<Claim>()
				],
				"test"))));

		public override Task<AuthenticationState> GetAuthenticationStateAsync() => _state;
	}
}
