using System.Reactive.Concurrency;

using Microsoft.Extensions.DependencyInjection.Extensions;

using NetDaemon.Client;
using NetDaemon.Client.Extensions;
using NetDaemon.Client.Settings;
using NetDaemon.HassModel;

namespace Adaptive.HomeAssistant;

/// <summary>What the app tells the connection about itself.</summary>
public sealed class HomeAssistantConnectionOptions
{
	/// <summary>Which entities the app reads. Asked for every entity and every change, so it has to be cheap.</summary>
	public required Func<IServiceProvider, string, bool> Watches { get; init; }

	/// <summary>Runs once per connection, when the house has been read and before the pages are told.</summary>
	public Action<IServiceProvider, IHaContext>? HouseRead { get; init; }

	/// <summary>Runs when the connection the house was read over has gone.</summary>
	public Action<IServiceProvider>? HouseGone { get; init; }
}

public static class HomeAssistantConnectionExtensions
{
	/// <summary>One connection for the life of the process, over the Supervisor's proxy, with the entity model on it.</summary>
	public static IServiceCollection AddHomeAssistantConnection(this IServiceCollection services, HomeAssistantConnectionOptions options)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(options);

		services.TryAddSingleton(TimeProvider.System);
		services.TryAddSingleton<IScheduler>(Scheduler.Default);

		services.AddHomeAssistantClient();
		services.AddScopedHaContext();

		services.AddSingleton<HomeAssistantLink>();
		services.RemoveAll<IHomeAssistantRunner>();
		services.AddSingleton<IHomeAssistantRunner>(provider =>
			new TriesEveryFiveSeconds(
				provider.GetRequiredService<IHomeAssistantClient>(),
				(pause, token) => Task.Delay(pause, provider.GetRequiredService<TimeProvider>(), token),
				token => TriesEveryFiveSeconds.PortAnswersAsync(CoreConnection.CoreHost, CoreConnection.CorePort, token),
				provider.GetRequiredService<HomeAssistantLink>().Refused,
				provider.GetRequiredService<ILogger<TriesEveryFiveSeconds>>()));

		// The client's HTTP half is never called, and still builds an address and a header from these.
		services.Configure<HomeAssistantSettings>(settings =>
		{
			settings.Host = CoreConnection.SupervisorHost;
			settings.Port = CoreConnection.SupervisorPort;
			settings.Ssl = false;
			settings.WebsocketPath = CoreConnection.SupervisorWebsocketPath;
			settings.Token = CoreApi.SupervisorToken() ?? string.Empty;
		});

		services.AddSingleton(provider => new TheHouseAsItIs(entityId => options.Watches(provider, entityId)));
		services.AddSingleton<WhatIsHidden>();
		services.AddSingleton<CoreApi>();
		services.AddSingleton(provider =>
			new CoreConnection(
				provider.GetRequiredService<IHomeAssistantRunner>(),
				CoreApi.SupervisorToken,
				provider.GetRequiredService<TheHouseAsItIs>(),
				provider.GetRequiredService<TimeProvider>(),
				provider.GetRequiredService<ILogger<CoreConnection>>()));

		services.AddHostedService(provider => provider.GetRequiredService<CoreConnection>());
		services.AddHostedService(provider =>
			new StartsTheEntityModel(
				provider.GetRequiredService<CoreConnection>(),
				provider.GetRequiredService<TheHouseAsItIs>(),
				provider.GetRequiredService<WhatIsHidden>(),
				provider.GetRequiredService<IServiceScopeFactory>(),
				provider.GetRequiredService<ILogger<StartsTheEntityModel>>(),
				() =>
				{
					if (options.HouseRead is { } read && provider.GetRequiredService<TheHouseAsItIs>().Context is { } house)
						read(provider, house);

					// Last, so an open page re-reads a house that is complete.
					provider.GetRequiredService<HomeAssistantLink>().CameUp();
				},
				() =>
				{
					provider.GetRequiredService<HomeAssistantLink>().HasGone();
					options.HouseGone?.Invoke(provider);
				}));

		return services;
	}
}
