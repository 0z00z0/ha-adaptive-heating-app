using System.Security.Cryptography;
using System.Text.Json;

namespace Adaptive.Engine;

public enum DocumentWriteStatus
{
	Written,

	/// <summary>The file was changed after the caller read it. Nothing was written, and a retry cannot clear it.</summary>
	Conflicted,

	/// <summary>The app's own rule refused the document. Nothing was written.</summary>
	Refused,

	/// <summary>The file could not be read or written.</summary>
	Failed
}

/// <summary>How a write ended. <c>Detail</c> is for the log or the app's own refusal, never a finished sentence for a person.</summary>
public sealed record DocumentWriteResult(DocumentWriteStatus Status, string? Detail = null)
{
	public bool Written => Status is DocumentWriteStatus.Written;
}

/// <summary>One JSON settings document that several open pages may write, where nobody silently undoes another's change.</summary>
/// <remarks>
///     A page takes a stamp of what it was shown and hands it back with its write; the write is refused where that
///     part of the file has changed since. The file is read afresh inside the lock, so an edit made outside the app counts.
/// </remarks>
public sealed class JsonDocumentStore<TDocument>
	where TDocument : class
{
	private readonly JsonNoteFile _file;
	private readonly Func<TDocument> _whenThereIsNoFile;
	private readonly Func<TDocument, string?>? _refuse;
	private readonly JsonSerializerOptions _options;
	private readonly ILogger _logger;
	private readonly Lock _gate = new();

	/// <param name="path">The document, with its extension. Decided by the app, never taken from a request.</param>
	/// <param name="whenThereIsNoFile">The document of a first run, or of a file that cannot be parsed.</param>
	/// <param name="logger">Where a refusal or a failure is reported.</param>
	/// <param name="options">Serialiser options; the note options where left out.</param>
	/// <param name="refuse">Answers why a document may not be written, or <c>null</c> to accept it.</param>
	public JsonDocumentStore(
		string path,
		Func<TDocument> whenThereIsNoFile,
		ILogger logger,
		JsonSerializerOptions? options = null,
		Func<TDocument, string?>? refuse = null)
	{
		_whenThereIsNoFile = whenThereIsNoFile ?? throw new ArgumentNullException(nameof(whenThereIsNoFile));
		_logger = logger ?? throw new ArgumentNullException(nameof(logger));
		_options = options ?? JsonNoteFile.CreateSerializerOptions();
		_refuse = refuse;
		_file = new JsonNoteFile(path, Path.GetExtension(path), logger);
	}

	/// <summary>Raised after a write has reached the disk, on the writer's thread and outside the lock.</summary>
	public event Action? Changed;

	public string FilePath => _file.FilePath;

	/// <summary>Why the last read gave the first-run document although a file is there, or <c>null</c>.</summary>
	public string? Fault { get; private set; }

	/// <summary>A copy of the document as the file holds it now. Changing the copy changes nothing else.</summary>
	public TDocument Read()
	{
		lock (_gate)
		{
			if (!TryReadFile(out TDocument document, out Exception? failure))
				_logger.LogError(failure, "Could not read {Path}, so the app runs on its first-run settings.", FilePath);

			Fault = failure?.Message;

			return document;
		}
	}

	/// <summary>The stamp of a document, or of the part of it one page edits.</summary>
	public string StampOf(object? part) =>
		Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(part, _options)));

	/// <summary>Writes a whole document, refused where the file no longer holds what <paramref name="stamp"/> was taken from.</summary>
	public DocumentWriteResult Write(TDocument document, string stamp)
	{
		ArgumentNullException.ThrowIfNull(document);
		ArgumentNullException.ThrowIfNull(stamp);

		return Change(_ => document, stamp, whole => whole);
	}

	/// <summary>Changes one part of the document as the file holds it, leaving every other part to whoever wrote it.</summary>
	/// <param name="change">Takes a freshly read copy and answers the document to write, which may be the same object.</param>
	/// <param name="stamp">The stamp of the part as the page was shown it, or <c>null</c> to overwrite whatever stands.</param>
	/// <param name="part">The part <paramref name="stamp"/> was taken from; the whole document where left out.</param>
	public DocumentWriteResult Change(Func<TDocument, TDocument> change, string? stamp = null, Func<TDocument, object?>? part = null)
	{
		ArgumentNullException.ThrowIfNull(change);

		lock (_gate)
		{
			// A file that will not parse has nothing to protect, and this write is how it is repaired. One that
			// could not be opened may hold another's change, so it is left alone.
			if (!TryReadFile(out TDocument standing, out Exception? unreadable) && unreadable is not JsonException)
				return Failed(unreadable);

			if (stamp is not null && !string.Equals(StampOf(part is null ? standing : part(standing)), stamp, StringComparison.Ordinal))
			{
				_logger.LogWarning("Refused to write {Path}: it has changed since the page read it.", FilePath);

				return new DocumentWriteResult(DocumentWriteStatus.Conflicted);
			}

			TDocument wanted = change(standing);

			if (_refuse?.Invoke(wanted) is { Length: > 0 } refusal)
				return new DocumentWriteResult(DocumentWriteStatus.Refused, refusal);

			if (!_file.TryWrite(wanted, _options, out Exception? unwritten))
				return Failed(unwritten);

			// Reported as written only once the bytes on disk read back.
			if (!AtomicJsonFile.TryRead(FilePath, _options, out TDocument? _, out Exception? notBack))
				return Failed(notBack);

			Fault = null;
		}

		Changed?.Invoke();

		return new DocumentWriteResult(DocumentWriteStatus.Written);
	}

	private bool TryReadFile(out TDocument document, out Exception? failure)
	{
		bool read = _file.TryRead(_options, out TDocument? found, out _, out failure);

		document = found ?? _whenThereIsNoFile();

		return read;
	}

	private DocumentWriteResult Failed(Exception? failure)
	{
		_logger.LogError(failure, "Could not write {Path}, so nothing was saved.", FilePath);

		return new DocumentWriteResult(DocumentWriteStatus.Failed, failure?.Message);
	}
}
