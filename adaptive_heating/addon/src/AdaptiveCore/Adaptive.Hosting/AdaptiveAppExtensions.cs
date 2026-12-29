using System.Globalization;
using System.Reactive.Concurrency;
using System.Text.Json;

using Adaptive.Engine;
using Adaptive.HomeAssistant;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Localization;

namespace Adaptive.Hosting;

public static class AdaptiveAppExtensions
{
	/// <summary>Everything an app needs before its own services: port, sign-in, log, notes, languages and the connection.</summary>
	/// <returns>The household's zone, which every wall time the app shows is read in.</returns>
	public static TimeZoneInfo AddAdaptiveApp(
		this WebApplicationBuilder builder,
		AdaptiveAppSettings app,
		HomeAssistantConnectionOptions connection)
	{
		ArgumentNullException.ThrowIfNull(builder);
		ArgumentNullException.ThrowIfNull(app);
		ArgumentNullException.ThrowIfNull(connection);

		// A registration that cannot be satisfied fails the start rather than the first page that asks for it.
		builder.Host.UseDefaultServiceProvider(options =>
		{
			options.ValidateOnBuild = true;
			options.ValidateScopes = true;
		});

		builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(app.IngressPort));

		// The container's zone database can be missing, and .NET then runs on UTC without saying so.
		string? named = CoreApi.SupervisorZone();
		bool known = TryZone(named, out TimeZoneInfo household);

		builder.UseIsoTimestampLogging(
			household,
			Path.Combine(Path.GetDirectoryName(Path.GetFullPath(app.DocumentPath)) ?? ".", DurableLogFile.FolderName),
			Path.GetFileNameWithoutExtension(app.DocumentPath) is { Length: > 0 } stem ? stem : app.Slug);

		if (!known)
			builder.Services.AddHostedService(services => new SaysTheZoneIsUnknown(
				named, services.GetRequiredService<ILogger<SaysTheZoneIsUnknown>>()));

		IServiceCollection services = builder.Services;

		services.AddSingleton(app);
		services.AddSingleton(household);
		services.AddSingleton(new WayIn(app.IngressPort));
		services.AddSingleton<ILogLevelControl, SerilogLevelControl>();
		services.AddHomeAssistantConnection(connection);

		services.AddSingleton(provider => new StateStoreRegistry(
			app.DocumentPath,
			provider.GetRequiredService<ILogger<StateStoreRegistry>>(),
			provider.GetRequiredService<IScheduler>()));

		services.AddSingleton(provider => new CommandLog(
			CommandLog.DirectoryBeside(app.DocumentPath),
			() => app.CommandLogIsOn?.Invoke(provider) == true,
			provider.GetRequiredService<ILogger<CommandLog>>()));

		Directory.CreateDirectory(app.KeyRingPath);
		services.AddDataProtection()
			.PersistKeysToFileSystem(new DirectoryInfo(app.KeyRingPath))
			.SetApplicationName(app.KeyRingName);

		services.AddSingleton(provider => new Administrators(
			token => UsersAsync(provider.GetRequiredService<CoreConnection>(), token),
			provider.GetRequiredService<TimeProvider>(),
			provider.GetRequiredService<ILogger<Administrators>>()));

		services.AddAuthentication(IngressIdentity.Scheme)
			.AddScheme<AuthenticationSchemeOptions, IngressAuthenticationHandler>(IngressIdentity.Scheme, configureOptions: null);
		services.AddAuthorization();
		services.AddCascadingAuthenticationState();

		services.AddAdaptivePages(app);

		return household;
	}

	/// <summary>The part of an app its pages need, which a test host without Home Assistant registers alone.</summary>
	public static IServiceCollection AddAdaptivePages(this IServiceCollection services, AdaptiveAppSettings app)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(app);

		CultureInfo[] languages = [.. app.Languages.Select(CultureInfo.GetCultureInfo)];

		services.AddLocalization();
		services.Configure<RequestLocalizationOptions>(options =>
		{
			options.DefaultRequestCulture = new RequestCulture(languages[0]);
			options.SupportedCultures = languages;
			options.SupportedUICultures = languages;
			options.ApplyCurrentCultureToResponseHeaders = true;
			options.RequestCultureProviders = [new BrowserLanguage(languages)];
		});

		services.AddAntiforgery(options => options.Cookie.Name = app.CookieName);
		services.AddRazorComponents().AddInteractiveServerComponents();

		return services;
	}

	/// <summary>The request pipeline up to the pages. The app maps its own root component after it.</summary>
	public static WebApplication UseAdaptiveApp(this WebApplication app)
	{
		ArgumentNullException.ThrowIfNull(app);

		// First, so a request from anywhere but Home Assistant is answered before anything reads it.
		app.UseOnlyTheIngress(app.Services.GetRequiredService<WayIn>());
		app.UseRequestLocalization();

		// No path base: Home Assistant strips its prefix before the request arrives, and a second strip would
		// take a prefix that has already gone.
		app.UseAuthentication();
		app.UseAuthorization();
		app.UseAntiforgery();
		app.MapStaticAssets();

		return app;
	}

	private static async Task<JsonElement?> UsersAsync(CoreConnection core, CancellationToken token)
	{
		ReplyFromTheCore reply = await core.AskAsync(Administrators.Command, token).ConfigureAwait(false);

		return reply.Succeeded ? reply.Result : null;
	}

	private static bool TryZone(string? named, out TimeZoneInfo zone)
	{
		bool found = TimeZoneInfo.TryFindSystemTimeZoneById(named ?? string.Empty, out TimeZoneInfo? known);
		zone = known ?? TimeZoneInfo.Local;

		return found;
	}

	private sealed class SaysTheZoneIsUnknown(string? named, ILogger logger) : IHostedService
	{
		public Task StartAsync(CancellationToken cancellationToken)
		{
			logger.LogWarning(
				"The household's time zone ({Zone}) is not known here, so every time is read in {Fallback}. "
				+ "The image needs the tzdata package.",
				named ?? "not given", TimeZoneInfo.Local.Id);

			return Task.CompletedTask;
		}

		public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
	}
}
