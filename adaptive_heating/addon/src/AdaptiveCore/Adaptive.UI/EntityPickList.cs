namespace Adaptive.UI;

/// <summary>One entity, as a picker offers it.</summary>
/// <param name="FriendlyName">Home Assistant's <c>friendly_name</c>, or the id when it has none.</param>
/// <param name="AreaName">The room's name, shown and searched.</param>
/// <param name="AreaId">The room's id, which is what groups a list.</param>
public sealed record EntityOption(string EntityId, string FriendlyName, string? AreaName, string? AreaId = null);

/// <summary>One room's entities in a list, or a list that has no rooms, whose <paramref name="Title"/> is <c>null</c>.</summary>
public sealed record EntityGroup(string? Title, IReadOnlyList<EntityOption> Options);

/// <summary>What an entity list shows for a search, and in which order.</summary>
public static class EntityPickList
{
	/// <summary>The matching entities by room: the current room first, the rest by name, the roomless last.</summary>
	/// <param name="search">Words that must all appear in the name, the room or the id. Blank matches all.</param>
	public static IReadOnlyList<EntityGroup> Groups(
		IEnumerable<EntityOption> options,
		string noRoom,
		string? search = null,
		string? currentAreaId = null)
	{
		ArgumentNullException.ThrowIfNull(options);

		List<EntityOption> matches = [.. options.Where(option => Matches(option, search))];

		if (matches.TrueForAll(option => RoomOf(option) is null))
			return matches.Count == 0 ? [] : [new EntityGroup(null, matches)];

		return
		[
			.. matches
				.GroupBy(RoomOf, StringComparer.Ordinal)
				.OrderBy(room => room.Key is null ? 2 : string.Equals(room.Key, currentAreaId, StringComparison.Ordinal) ? 0 : 1)
				.ThenBy(room => room.First().AreaName, StringComparer.CurrentCulture)
				.Select(room => new EntityGroup(
					room.Key is null ? noRoom : room.First().AreaName ?? room.Key,
					[.. room]))
		];
	}

	/// <summary><paramref name="others"/> without what <paramref name="options"/> already offers.</summary>
	public static IReadOnlyList<EntityOption> Beyond(IEnumerable<EntityOption> others, IEnumerable<EntityOption> options)
	{
		ArgumentNullException.ThrowIfNull(others);
		ArgumentNullException.ThrowIfNull(options);

		HashSet<string> offered = new(options.Select(option => option.EntityId), StringComparer.Ordinal);

		return [.. others.Where(option => !offered.Contains(option.EntityId))];
	}

	/// <summary>The id a search box holds when it names one no list has, or <c>null</c>.</summary>
	/// <param name="anyText">Whether any single word is an id here, as an area id is; otherwise one reads <c>domain.name</c>.</param>
	public static string? TypedId(string? search, IEnumerable<EntityOption> known, bool anyText = false)
	{
		ArgumentNullException.ThrowIfNull(known);

		string typed = search?.Trim() ?? string.Empty;

		if (typed.Length == 0 || typed.Any(char.IsWhiteSpace))
			return null;

		int dot = typed.IndexOf('.', StringComparison.Ordinal);

		if (!anyText && (dot <= 0 || dot == typed.Length - 1))
			return null;

		return known.Any(option => string.Equals(option.EntityId, typed, StringComparison.Ordinal)) ? null : typed;
	}

	private static string? RoomOf(EntityOption option) =>
		option.AreaId is { Length: > 0 } id ? id
		: option.AreaName is { Length: > 0 } name ? name
		: null;

	private static bool Matches(EntityOption option, string? search) =>
		(search ?? string.Empty)
			.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
			.All(word =>
				option.FriendlyName.Contains(word, StringComparison.CurrentCultureIgnoreCase)
				|| option.EntityId.Contains(word, StringComparison.OrdinalIgnoreCase)
				|| option.AreaName?.Contains(word, StringComparison.CurrentCultureIgnoreCase) is true);
}
