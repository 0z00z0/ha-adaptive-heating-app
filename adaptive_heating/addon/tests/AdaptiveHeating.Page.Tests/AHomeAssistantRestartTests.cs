using System.Net.WebSockets;

using Adaptive.Settings;
using Adaptive.UI;

using AdaptiveHeating.AddOn.Integration;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using NetDaemon.Client;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>A Home Assistant restart ends by itself: the add-on comes back within five seconds, and so does an open page.</summary>
public sealed class AHomeAssistantRestartTests
{
	[Fact]
	public void A_page_that_read_during_the_outage_is_ready_again_once_Home_Assistant_answers()
	{
		AHouseUnderTest? house = null;
		HaCatalog catalog = new(() => house, () => house, NullLoggerFactory.Instance);
		GlobalConfig global = new HeatingConfig().Global;

		Assert.False(catalog.IsHomeAssistantResponding(global));

		house = new AHouseUnderTest(CoreUnderTest.State("input_boolean.away", "off", "{}"));

		Assert.True(catalog.IsHomeAssistantResponding(global), "One failed read held the page at waiting for good.");
	}

	[Fact]
	public async Task The_add_on_tries_every_five_seconds_and_stops_once_connected()
	{
		await using CoreUnderTest core = new();
		RefusesThenConnects client = new(refusals: 3, core);
		List<TimeSpan> pauses = [];
		LogUnderTest<TriesEveryFiveSeconds> log = new();

		await using TriesEveryFiveSeconds runner = new(
			client,
			(pause, _) =>
			{
				pauses.Add(pause);
				return Task.CompletedTask;
			},
			_ => Task.FromResult(false),
			_ => { },
			log);

		int opened = 0;
		using IDisposable watching = runner.OnConnect.Subscribe(_ => opened++);

		using CancellationTokenSource stop = new();
		// Off the test's thread: a runner that never yields must fail the count below, not hang the test.
		Task running = Task.Run(() => runner.RunAsync("supervisor", 80, false, "token", "core/websocket", TimeSpan.FromSeconds(5), stop.Token));

		Assert.True(await AnOpenConnection.UntilAsync(() => opened >= 1), "The connection never opened.");

		// Held open: a connected runner makes no further attempt.
		await Task.Delay(200);

		Assert.Equal(4, client.Attempts);
		Assert.Equal([TriesEveryFiveSeconds.BetweenAttempts, TriesEveryFiveSeconds.BetweenAttempts, TriesEveryFiveSeconds.BetweenAttempts], pauses);
		Assert.Equal(TimeSpan.FromSeconds(5), TriesEveryFiveSeconds.BetweenAttempts);
		Assert.Single(log.Lines, line => line.Level >= LogLevel.Information);
		Assert.Same(core, runner.CurrentConnection);

		await stop.CancelAsync();
		await running;
	}

	private sealed class RefusesThenConnects(int refusals, IHomeAssistantConnection connection) : IHomeAssistantClient
	{
		public int Attempts { get; private set; }

		public Task<IHomeAssistantConnection> ConnectAsync(string host, int port, bool ssl, string token, CancellationToken cancelToken) =>
			ConnectAsync(host, port, ssl, token, "api/websocket", cancelToken);

		public Task<IHomeAssistantConnection> ConnectAsync(
			string host,
			int port,
			bool ssl,
			string token,
			string websocketPath,
			CancellationToken cancelToken)
		{
			Attempts++;

			// What the Supervisor's proxy answers while Home Assistant is down or starting: a refused upgrade.
			return Attempts <= refusals
				? Task.FromException<IHomeAssistantConnection>(new WebSocketException("502"))
				: Task.FromResult(connection);
		}
	}
}
