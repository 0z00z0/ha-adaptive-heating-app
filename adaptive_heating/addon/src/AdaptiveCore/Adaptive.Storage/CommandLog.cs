using System.Collections;
using System.Globalization;
using System.Text;

namespace Adaptive.Engine;

/// <summary>Why a command was sent and what state its sender was in, in the app's own words.</summary>
public readonly record struct CommandContext(string? Reason, string? State);

/// <summary>Writes every command an app puts on a device: a folder per room, a file per device, a line per command.</summary>
/// <remarks>Files are appended to and never pruned, so the switch is for looking into something and not for leaving on.</remarks>
public sealed class CommandLog
{
	/// <summary>The folder beside the document that holds the durable log and this one.</summary>
	public const string LogFolderName = "log";

	public const string FolderName = "commands";

	/// <summary>Where a command that belongs to no one room is written.</summary>
	public const string HouseFolder = "_house";

	private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

	private readonly string _directory;
	private readonly Func<bool> _isOn;
	private readonly ILogger _logger;
	private readonly Lock _gate = new();
	private bool _failureReported;

	/// <param name="directory">Where the log goes, normally <see cref="DirectoryBeside"/> the app's document.</param>
	/// <param name="isOn">The app's own switch, read before every line, so a change takes effect at once.</param>
	/// <param name="logger">Where a line that could not be written is reported.</param>
	public CommandLog(string directory, Func<bool> isOn, ILogger logger)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(directory);

		_directory = directory;
		_isOn = isOn ?? throw new ArgumentNullException(nameof(isOn));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
	}

	/// <summary>The log's directory for the document at <paramref name="documentPath"/>: <c>log/commands</c> beside it.</summary>
	public static string DirectoryBeside(string documentPath) =>
		Path.Combine(Path.GetDirectoryName(Path.GetFullPath(documentPath)) ?? ".", LogFolderName, FolderName);

	/// <summary>Lower case, with everything outside <c>a-z 0-9 . _ -</c> as <c>_</c>.</summary>
	public static string SafeName(string name)
	{
		StringBuilder safe = new(name.Length);

		foreach (char c in name.ToLowerInvariant())
			safe.Append(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-' ? c : '_');

		// A name of dots alone would climb out of the folder.
		return safe.Length == 0 || safe.ToString().Trim('.').Length == 0 ? "_" : safe.ToString();
	}

	/// <summary>The log of one room, keyed by an id that a rename leaves alone.</summary>
	/// <param name="key">The room's id, which names the folder.</param>
	/// <param name="displayName">The room's name, written once at the top of each file.</param>
	/// <param name="now">The household's wall clock.</param>
	/// <param name="context">Read as the line is written, on the thread that sent the command.</param>
	public RoomCommandLog For(string key, string displayName, Func<DateTimeOffset> now, Func<CommandContext> context)
	{
		ArgumentNullException.ThrowIfNull(key);
		ArgumentNullException.ThrowIfNull(displayName);
		ArgumentNullException.ThrowIfNull(now);
		ArgumentNullException.ThrowIfNull(context);

		return new RoomCommandLog(this, SafeName(key), "# " + displayName.ReplaceLineEndings(" "), now, context);
	}

	// Everything the app hands in runs inside the catch, so nothing about a line can reach the command it describes.
	internal void Write(string folder, string target, string header, Func<string> line)
	{
		try
		{
			if (!_isOn())
				return;

			lock (_gate)
			{
				string directory = Path.Combine(_directory, folder);
				string path = Path.Combine(directory, SafeName(target) + ".log");
				string text = line() + "\n";

				if (!File.Exists(path))
				{
					Directory.CreateDirectory(directory);
					text = header + "\n" + text;
				}

				File.AppendAllText(path, text, Utf8NoBom);
				_failureReported = false;
			}
		}
		catch (Exception exception) when (exception is not (OutOfMemoryException or StackOverflowException))
		{
			if (_failureReported)
				return;

			_failureReported = true;
			_logger.LogWarning(
				exception,
				"Could not write the command log under {Directory}. The command itself is not affected; further failures "
				+ "are not reported until a line is written again.",
				_directory);
		}
	}
}

/// <summary>One room's command log. Never throws, and writes nothing while the switch is off.</summary>
public sealed class RoomCommandLog
{
	private readonly CommandLog _log;
	private readonly string _folder;
	private readonly string _header;
	private readonly Func<DateTimeOffset> _now;
	private readonly Func<CommandContext> _context;

	internal RoomCommandLog(CommandLog log, string folder, string header, Func<DateTimeOffset> now, Func<CommandContext> context)
	{
		_log = log;
		_folder = folder;
		_header = header;
		_now = now;
		_context = context;
	}

	/// <summary>Writes one command after the device has been asked.</summary>
	/// <param name="target">The entity id, which names the file.</param>
	/// <param name="action">The action called, such as <c>turn_on</c>.</param>
	/// <param name="fields">What was sent with it, written in the order given; a <c>null</c> value is left out.</param>
	/// <param name="outcome">One word for how it went.</param>
	public void Write(string target, string action, IEnumerable<KeyValuePair<string, object?>>? fields = null, string outcome = "sent") =>
		_log.Write(_folder, target, _header, () => Line(action, fields).Append(" outcome=").Append(outcome).ToString());

	/// <summary>Writes one command that threw.</summary>
	public void WriteFailure(string target, string action, IEnumerable<KeyValuePair<string, object?>>? fields, Exception exception) =>
		_log.Write(
			_folder,
			target,
			_header,
			() => Line(action, fields).Append(" outcome=failed exception=").Append(exception.GetType().Name).ToString());

	private StringBuilder Line(string action, IEnumerable<KeyValuePair<string, object?>>? fields)
	{
		CommandContext context = _context();

		StringBuilder line = new StringBuilder()
			.Append(_now().ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture))
			.Append(" reason=").Append(context.Reason ?? "unknown")
			.Append(" state=").Append(context.State ?? "none")
			.Append(" action=").Append(action);

		foreach ((string key, object? value) in fields ?? [])
			if (value is not null)
				line.Append(' ').Append(key).Append('=').Append(Text(value));

		return line.Replace('\r', ' ').Replace('\n', ' ');
	}

	private static string? Text(object value) => value switch
	{
		string text => text,
		IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
		IEnumerable items => string.Join(",", items.Cast<object?>().Select(item => item is null ? "" : Text(item))),
		_ => value.ToString()
	};
}
