using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

using Adaptive.Settings;

using AdaptiveHeating.AddOn.Ingress;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

using NetDaemon.Client;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>Settings and Activity are an administrator's alone: absent from every page an ordinary account sees,
/// and a typed address leads to the dashboard. The add-on's own composition, over a real socket.</summary>
public sealed class OnlyAnAdministratorReachesSettingsTests
{
	private const string Owner = "owner-id";
	private const string Guest = "guest-id";
	private const string Room = "stue";
	private const string RemoveRoom = "Remove this room";
	private const string SetUpAgain = "Set this room up again";

	private const string Users = """
		[
			{ "id": "owner-id", "is_owner": true, "is_active": true, "group_ids": ["system-admin"] },
			{ "id": "guest-id", "is_owner": false, "is_active": true, "group_ids": ["system-users"] },
			{ "id": "retired-id", "is_owner": false, "is_active": false, "group_ids": ["system-admin"] }
		]
		""";

	[Fact]
	public void Home_Assistants_own_rule_decides_who_is_an_administrator()
	{
		using JsonDocument users = JsonDocument.Parse(Users);

		Assert.Equal([Owner], Administrators.In(users.RootElement));
	}

	[Fact]
	public async Task An_account_nobody_can_vouch_for_is_not_an_administrator()
	{
		Administrators silent = new(_ => Task.FromResult<JsonElement?>(null), TimeProvider.System, NullLogger<Administrators>.Instance);

		Assert.False(await silent.IsAdministratorAsync(Owner, CancellationToken.None));
	}

	[Fact]
	public async Task A_failed_answer_is_held_a_few_seconds_and_then_asked_again()
	{
		ClockUnderTest clock = new(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
		int asked = 0;
		Administrators silent = new(
			_ =>
			{
				asked++;
				return Task.FromResult<JsonElement?>(null);
			},
			clock,
			NullLogger<Administrators>.Instance);

		await silent.IsAdministratorAsync(Owner, CancellationToken.None);
		await silent.IsAdministratorAsync(Owner, CancellationToken.None);
		await silent.IsAdministratorAsync(Guest, CancellationToken.None);

		Assert.Equal(1, asked);

		clock.MoveTo(clock.GetUtcNow().AddSeconds(5));
		await silent.IsAdministratorAsync(Owner, CancellationToken.None);

		Assert.Equal(2, asked);
	}

	[Fact]
	public async Task An_ordinary_account_is_sent_to_the_dashboard_and_never_shown_the_way_there()
	{
		await using Running addOn = await Running.StartAsync();

		foreach (string address in new[] { "settings", "activity", "settings?section=house" })
		{
			using HttpResponseMessage asGuest = await addOn.GetAsync(address, Guest);

			Assert.Equal(HttpStatusCode.Redirect, asGuest.StatusCode);
			Assert.Equal(addOn.Root, asGuest.Headers.Location);

			// The control: the same address opens for the owner, so the refusal is about the account.
			using HttpResponseMessage asOwner = await addOn.GetAsync(address, Owner);

			Assert.Equal(HttpStatusCode.OK, asOwner.StatusCode);
		}

		string dashboardForGuest = await addOn.ReadAsync("", Guest);
		string dashboardForOwner = await addOn.ReadAsync("", Owner);

		Assert.DoesNotContain("href=\"settings", dashboardForGuest, StringComparison.Ordinal);
		Assert.DoesNotContain("href=\"activity", dashboardForGuest, StringComparison.Ordinal);
		Assert.Contains("href=\"settings", dashboardForOwner, StringComparison.Ordinal);
		Assert.Contains("href=\"activity", dashboardForOwner, StringComparison.Ordinal);

		// Removing a room and setting it up again are an administrator's too. Not rendered means no handler to call.
		string roomForGuest = await addOn.ReadAsync($"room/{Room}", Guest);
		string roomForOwner = await addOn.ReadAsync($"room/{Room}", Owner);

		Assert.DoesNotContain(RemoveRoom, roomForGuest, StringComparison.Ordinal);
		Assert.DoesNotContain(SetUpAgain, roomForGuest, StringComparison.Ordinal);
		Assert.Contains(RemoveRoom, roomForOwner, StringComparison.Ordinal);
		Assert.Contains(SetUpAgain, roomForOwner, StringComparison.Ordinal);

		// The rest of the room page is an administrator's too; an ordinary account keeps only the hold time.
		Assert.DoesNotContain("What happened here", roomForGuest, StringComparison.Ordinal);
		Assert.DoesNotContain("Heaters and sensors", roomForGuest, StringComparison.Ordinal);
		Assert.Contains("Hold time", roomForGuest, StringComparison.Ordinal);
		Assert.Contains("What happened here", roomForOwner, StringComparison.Ordinal);
		Assert.Contains("Heaters and sensors", roomForOwner, StringComparison.Ordinal);
		Assert.DoesNotContain("Hold time", roomForOwner, StringComparison.Ordinal);
	}

	private sealed class Running : IAsyncDisposable
	{
		private readonly DirectoryInfo _data;
		private readonly WebApplicationFactory<Program> _factory;
		private readonly WebApplicationFactory<Program> _running;
		private readonly HttpClient _client;

		private Running(DirectoryInfo data, WebApplicationFactory<Program> factory, WebApplicationFactory<Program> running, Uri root)
		{
			_data = data;
			_factory = factory;
			_running = running;
			Root = root;
			_client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = root };
		}

		public Uri Root { get; }

		public static Task<Running> StartAsync()
		{
			DirectoryInfo data = Directory.CreateTempSubdirectory("adaptive-heating-accounts");
			int port = FreePort();
			WebApplicationFactory<Program> factory = new();

			HeatingConfig document = ARecordedHouse.Document();
			document.Areas = [new AreaConfig { AreaId = Room, Name = "Living room" }];
			File.WriteAllText(Path.Combine(data.FullName, "heating.json"), HeatingConfigDocument.Serialize(document));

			WebApplicationFactory<Program> running = factory.WithWebHostBuilder(host =>
			{
				host.UseSetting("AdaptiveHeating:DocumentPath", Path.Combine(data.FullName, "heating.json"));
				host.UseSetting("AdaptiveHeating:KeyRingPath", Path.Combine(data.FullName, "keys"));
				host.UseSetting("AdaptiveHeating:OptionsPath", Path.Combine(data.FullName, "options.json"));
				host.UseSetting("AdaptiveHeating:IngressPort", port.ToString(CultureInfo.InvariantCulture));

				host.ConfigureServices(services =>
				{
					// No Home Assistant: the connection never opens, and Home Assistant's user list is this one.
					services.RemoveAll<IHomeAssistantRunner>();
					services.AddSingleton<IHomeAssistantRunner>(new RunnerUnderTest());

					services.RemoveAll<Administrators>();
					services.AddSingleton(new Administrators(
						_ => Task.FromResult<JsonElement?>(JsonDocument.Parse(Users).RootElement),
						TimeProvider.System,
						NullLogger<Administrators>.Instance));
				});
			});

			running.UseKestrel();
			running.StartServer();

			return Task.FromResult(new Running(data, factory, running, new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/")));
		}

		public Task<HttpResponseMessage> GetAsync(string address, string userId)
		{
			HttpRequestMessage request = new(HttpMethod.Get, address);
			request.Headers.Add(IngressIdentity.UserIdHeader, userId);

			return _client.SendAsync(request);
		}

		public async Task<string> ReadAsync(string address, string userId)
		{
			using HttpResponseMessage response = await GetAsync(address, userId);

			Assert.Equal(HttpStatusCode.OK, response.StatusCode);

			return await response.Content.ReadAsStringAsync();
		}

		public async ValueTask DisposeAsync()
		{
			_client.Dispose();
			await _running.DisposeAsync();
			await _factory.DisposeAsync();

			// The durable log is released a moment after the host goes, so the directory is not free at once.
			for (int attempt = 0; attempt < 20; attempt++)
			{
				try
				{
					_data.Delete(recursive: true);
					break;
				}
				catch (IOException)
				{
					await Task.Delay(TimeSpan.FromMilliseconds(100));
				}
			}
		}

		private static int FreePort()
		{
			TcpListener probe = new(IPAddress.Loopback, 0);
			probe.Start();
			int port = ((IPEndPoint)probe.LocalEndpoint).Port;
			probe.Stop();

			return port;
		}
	}
}
