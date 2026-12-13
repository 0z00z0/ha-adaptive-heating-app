using System.Net.Sockets;
using System.Reactive.Subjects;

using NetDaemon.Client;
using NetDaemon.Client.Exceptions;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>Holds the connection and retries every five seconds; the client's own runner doubles to a fixed 80 s.</summary>
internal sealed class TriesEveryFiveSeconds : IHomeAssistantRunner
{
	public static readonly TimeSpan BetweenAttempts = TimeSpan.FromSeconds(5);

	/// <summary>How long one attempt may take, the handshake and the running check included.</summary>
	public static readonly TimeSpan OneAttempt = TimeSpan.FromSeconds(15);

	private readonly IHomeAssistantClient _client;
	private readonly Func<TimeSpan, CancellationToken, Task> _wait;
	private readonly Func<CancellationToken, Task<bool>> _coreAnswers;
	private readonly Action<bool> _starting;
	private readonly ILogger<TriesEveryFiveSeconds> _logger;
	private readonly Subject<IHomeAssistantConnection> _opened = new();
	private readonly Subject<DisconnectReason> _closed = new();
	private readonly CancellationTokenSource _disposing = new();

	// After every refused attempt, coreAnswers is asked and starting is told whether Home Assistant is up but not ready.
	public TriesEveryFiveSeconds(
		IHomeAssistantClient client,
		Func<TimeSpan, CancellationToken, Task> wait,
		Func<CancellationToken, Task<bool>> coreAnswers,
		Action<bool> starting,
		ILogger<TriesEveryFiveSeconds> logger)
	{
		_client = client ?? throw new ArgumentNullException(nameof(client));
		_wait = wait ?? throw new ArgumentNullException(nameof(wait));
		_coreAnswers = coreAnswers ?? throw new ArgumentNullException(nameof(coreAnswers));
		_starting = starting ?? throw new ArgumentNullException(nameof(starting));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	public IObservable<IHomeAssistantConnection> OnConnect => _opened;

	public IObservable<DisconnectReason> OnDisconnect => _closed;

	public IHomeAssistantConnection? CurrentConnection { get; private set; }

	public Task RunAsync(string host, int port, bool ssl, string token, TimeSpan timeout, CancellationToken cancelToken) =>
		RunAsync(host, port, ssl, token, "api/websocket", timeout, cancelToken);

	/// <remarks>The timeout argument is ignored: the pause is always <see cref="BetweenAttempts"/>.</remarks>
	public async Task RunAsync(
		string host,
		int port,
		bool ssl,
		string token,
		string websocketPath,
		TimeSpan timeout,
		CancellationToken cancelToken)
	{
		using CancellationTokenSource running = CancellationTokenSource.CreateLinkedTokenSource(cancelToken, _disposing.Token);
		CancellationToken stopping = running.Token;

		// One disconnect and one log line per outage, however many attempts it takes.
		bool toldDown = false;
		bool logged = false;

		while (!stopping.IsCancellationRequested)
		{
			try
			{
				IHomeAssistantConnection connection;

				using (CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(stopping))
				{
					attempt.CancelAfter(OneAttempt);
					connection = await _client.ConnectAsync(host, port, ssl, token, websocketPath, attempt.Token).ConfigureAwait(false);
				}

				CurrentConnection = connection;
				toldDown = false;
				logged = false;

				// Listening before the connection is handed over, as the client's own runner does.
				Task closed = connection.WaitForConnectionToCloseAsync(stopping);
				Safely(() => _opened.OnNext(connection));
				await closed.ConfigureAwait(false);

				await DropAsync().ConfigureAwait(false);
				toldDown = true;
				Tell(DisconnectReason.Remote);
			}
			catch (HomeAssistantConnectionException refused) when (refused.Reason == DisconnectReason.Unauthorized)
			{
				// The caller reads the token afresh and starts again.
				await DropAsync().ConfigureAwait(false);
				_logger.LogError("Home Assistant did not accept the app's token.");
				Tell(DisconnectReason.Unauthorized);
				return;
			}
			catch (OperationCanceledException) when (stopping.IsCancellationRequested)
			{
				await DropAsync().ConfigureAwait(false);
				Tell(DisconnectReason.Client);
				return;
			}
			catch (Exception refused)
			{
				await DropAsync().ConfigureAwait(false);

				bool notReady = refused is HomeAssistantConnectionException { Reason: DisconnectReason.NotReady };

				// Told before the probe, so nothing sends on a dead connection while the probe waits.
				if (!toldDown)
				{
					toldDown = true;
					Tell(notReady ? DisconnectReason.NotReady : DisconnectReason.Error);
				}

				_starting(notReady || await CoreAnswersAsync(stopping).ConfigureAwait(false));

				if (!logged)
				{
					logged = true;
					_logger.LogWarning(
						"Home Assistant is not answering ({Type}: {Reason}). Trying again every {Seconds} seconds.",
						refused.GetType().Name,
						refused.Message,
						BetweenAttempts.TotalSeconds);
				}

				_logger.LogDebug(refused, "One attempt to reach Home Assistant was refused.");
			}

			try
			{
				await _wait(BetweenAttempts, stopping).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				return;
			}
		}
	}

	private void Tell(DisconnectReason reason) => Safely(() => _closed.OnNext(reason));

	// DisposeAsync can dispose the subjects while the loop is still between an await and its OnNext.
	private static void Safely(Action tell)
	{
		try
		{
			tell();
		}
		catch (ObjectDisposedException)
		{
		}
	}

	public async ValueTask DisposeAsync()
	{
		await _disposing.CancelAsync().ConfigureAwait(false);
		await DropAsync().ConfigureAwait(false);

		_opened.OnCompleted();
		_closed.OnCompleted();
		_opened.Dispose();
		_closed.Dispose();
		_disposing.Dispose();
	}

	/// <summary>Whether something answers on a port: Home Assistant's own answers while the Supervisor still refuses.</summary>
	public static async Task<bool> PortAnswersAsync(string host, int port, CancellationToken token)
	{
		using CancellationTokenSource briefly = CancellationTokenSource.CreateLinkedTokenSource(token);
		briefly.CancelAfter(TimeSpan.FromSeconds(2));

		try
		{
			using TcpClient probe = new();
			await probe.ConnectAsync(host, port, briefly.Token).ConfigureAwait(false);

			return true;
		}
		catch (Exception failure) when (failure is SocketException or OperationCanceledException && !token.IsCancellationRequested)
		{
			return false;
		}
	}

	private async Task<bool> CoreAnswersAsync(CancellationToken stopping)
	{
		try
		{
			return await _coreAnswers(stopping).ConfigureAwait(false);
		}
		catch (Exception failure) when (failure is not OperationCanceledException)
		{
			return false;
		}
	}

	private async Task DropAsync()
	{
		if (CurrentConnection is not { } connection)
			return;

		CurrentConnection = null;

		try
		{
			await connection.DisposeAsync().ConfigureAwait(false);
		}
		catch (Exception failure)
		{
			_logger.LogDebug(failure, "The old connection did not close cleanly.");
		}
	}
}
