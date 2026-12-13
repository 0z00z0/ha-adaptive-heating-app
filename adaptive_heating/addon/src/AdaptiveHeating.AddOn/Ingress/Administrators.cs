using System.Text.Json;

namespace AdaptiveHeating.AddOn.Ingress;

/// <summary>Which Home Assistant accounts are administrators, as Home Assistant's own user list says.</summary>
/// <remarks>
///     The ingress headers name the person and carry no admin flag. An account is an administrator where Home
///     Assistant says so: the owner, or an active account in the system-admin group. No answer means not an
///     administrator.
/// </remarks>
public sealed class Administrators
{
	/// <summary>Home Assistant's list of users, readable by an administrator such as the Supervisor's own user.</summary>
	public const string Command = "config/auth/list";

	public const string AdminGroup = "system-admin";

	private static readonly TimeSpan HeldFor = TimeSpan.FromMinutes(1);

	// A failed answer is held too, briefly, so the requests queued behind it do not each wait out their own ask.
	private static readonly TimeSpan FailureHeldFor = TimeSpan.FromSeconds(5);

	// Every request asks, static files included, so a silent Home Assistant must not hold a page for long.
	private static readonly TimeSpan WaitAtMost = TimeSpan.FromSeconds(5);

	private readonly Func<CancellationToken, Task<JsonElement?>> _ask;
	private readonly TimeProvider _time;
	private readonly ILogger<Administrators> _logger;
	private readonly SemaphoreSlim _asking = new(1, 1);

	private IReadOnlySet<string>? _ids;
	private DateTimeOffset _readAt;
	private DateTimeOffset? _failedAt;

	/// <param name="ask">Asks Home Assistant for <see cref="Command"/>; <c>null</c> where no answer came.</param>
	/// <param name="time">The clock the held answer ages on.</param>
	/// <param name="logger">Where an account treated as ordinary for want of an answer is explained.</param>
	public Administrators(Func<CancellationToken, Task<JsonElement?>> ask, TimeProvider time, ILogger<Administrators> logger)
	{
		_ask = ask ?? throw new ArgumentNullException(nameof(ask));
		_time = time ?? throw new ArgumentNullException(nameof(time));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	public async Task<bool> IsAdministratorAsync(string userId, CancellationToken token)
	{
		ArgumentException.ThrowIfNullOrEmpty(userId);

		return (await IdsAsync(token).ConfigureAwait(false))?.Contains(userId) == true;
	}

	/// <summary>The administrators in Home Assistant's answer, where a row of the wrong shape is nobody.</summary>
	public static HashSet<string> In(JsonElement users)
	{
		HashSet<string> ids = new(StringComparer.Ordinal);

		if (users.ValueKind != JsonValueKind.Array)
			return ids;

		foreach (JsonElement user in users.EnumerateArray())
		{
			if (user.ValueKind != JsonValueKind.Object
				|| !user.TryGetProperty("id", out JsonElement id) || id.ValueKind != JsonValueKind.String
				|| id.GetString() is not { Length: > 0 } text)
				continue;

			bool owner = user.TryGetProperty("is_owner", out JsonElement isOwner) && isOwner.ValueKind == JsonValueKind.True;
			bool active = user.TryGetProperty("is_active", out JsonElement isActive) && isActive.ValueKind == JsonValueKind.True;
			bool inAdminGroup = user.TryGetProperty("group_ids", out JsonElement groups)
				&& groups.ValueKind == JsonValueKind.Array
				&& groups.EnumerateArray().Any(group => group.ValueKind == JsonValueKind.String && group.GetString() == AdminGroup);

			// Home Assistant's own rule, User.is_admin.
			if (owner || (active && inAdminGroup))
				ids.Add(text);
		}

		return ids;
	}

	private async Task<IReadOnlySet<string>?> IdsAsync(CancellationToken token)
	{
		if (_ids is { } held && _time.GetUtcNow() - _readAt < HeldFor)
			return held;

		if (FailedJustNow())
			return null;

		await _asking.WaitAsync(token).ConfigureAwait(false);

		try
		{
			if (_ids is { } fresh && _time.GetUtcNow() - _readAt < HeldFor)
				return fresh;

			if (FailedJustNow())
				return null;

			JsonElement? answer;

			using (CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(token))
			{
				waiting.CancelAfter(WaitAtMost);

				try
				{
					answer = await _ask(waiting.Token).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (!token.IsCancellationRequested)
				{
					answer = null;
				}
			}

			// The older list is never reused: no answer is no administrator.
			if (answer is not { } users)
			{
				_failedAt = _time.GetUtcNow();
				_logger.LogWarning("Home Assistant did not say who is an administrator, so Settings and Activity are hidden for now.");

				return null;
			}

			_ids = In(users);
			_readAt = _time.GetUtcNow();
			_failedAt = null;

			return _ids;
		}
		finally
		{
			_asking.Release();
		}
	}

	private bool FailedJustNow() => _failedAt is { } failed && _time.GetUtcNow() - failed < FailureHeldFor;
}
