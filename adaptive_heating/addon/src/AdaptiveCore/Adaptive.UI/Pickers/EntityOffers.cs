using Adaptive.Engine;

using Microsoft.Extensions.DependencyInjection;

using NetDaemon.HassModel;
using NetDaemon.HassModel.Entities;

namespace Adaptive.UI;

/// <summary>What the pickers offer from the house as it stands: entities, their names and rooms, and labels.</summary>
/// <remarks>An unread house gives empty lists; <c>ConnectionNotice</c> is what says why.</remarks>
public sealed class EntityOffers
{
	private readonly IHaContext _ha;
	private readonly IHaRegistry _registry;

	// The room of every entity, by the registry's own listing, which counts an entity whose device is in the room.
	private Dictionary<string, (string Id, string Name)>? _rooms;

	public EntityOffers(IHaContext ha, IHaRegistry registry)
	{
		_ha = ha ?? throw new ArgumentNullException(nameof(ha));
		_registry = registry ?? throw new ArgumentNullException(nameof(registry));
		Lookup = new EntityLookup(NameOf, Knows);
	}

	/// <summary>The names and the known ids, for a control showing what is already chosen.</summary>
	public EntityLookup Lookup { get; }

	/// <param name="domains">Domains without the dot: <c>light</c>, <c>input_boolean</c>.</param>
	public IReadOnlyList<EntityOption> InDomains(params string[] domains)
	{
		ArgumentNullException.ThrowIfNull(domains);

		return Offer(entityId => domains.Contains(entityId.Domain() ?? "", StringComparer.Ordinal));
	}

	/// <param name="domain">The domain without the dot.</param>
	/// <param name="deviceClasses">The device classes that qualify. None offers the whole domain.</param>
	public IReadOnlyList<EntityOption> WithDeviceClass(string domain, params string[] deviceClasses)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(domain);
		ArgumentNullException.ThrowIfNull(deviceClasses);

		return Offer(entityId =>
			string.Equals(entityId.Domain(), domain, StringComparison.Ordinal)
			&& (deviceClasses.Length == 0
				|| deviceClasses.Contains(DeviceClassOf(entityId) ?? "", StringComparer.OrdinalIgnoreCase)));
	}

	/// <summary>Every device class in use in one domain, so a field offers what this house has.</summary>
	public IReadOnlyList<string> DeviceClassesIn(string domain)
	{
		try
		{
			return [.. _ha.GetAllEntities()
				.Select(entity => entity.EntityId)
				.Where(entityId => string.Equals(entityId.Domain(), domain, StringComparison.Ordinal))
				.Select(DeviceClassOf)
				.OfType<string>()
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.Order(StringComparer.Ordinal)];
		}
		catch (InvalidOperationException)
		{
			return [];
		}
	}

	/// <summary>Every label the house has. Empty is a real answer: most houses have none.</summary>
	public IReadOnlyList<LabelOption> Labels()
	{
		try
		{
			return [.. _registry.Labels
				.Where(label => label.Id is { Length: > 0 })
				.Select(label => new LabelOption(label.Id!, label.Name is { Length: > 0 } name ? name : label.Id!))
				.OrderBy(option => option.Name, StringComparer.CurrentCulture)];
		}
		catch (InvalidOperationException)
		{
			return [];
		}
	}

	/// <summary>An entity's friendly name, or its id where Home Assistant gives none.</summary>
	public string NameOf(string entityId) =>
		string.IsNullOrWhiteSpace(entityId) ? entityId : StateOf(entityId).AttrString("friendly_name") ?? entityId;

	/// <summary>Whether Home Assistant knows the entity.</summary>
	public bool Knows(string? entityId) => !string.IsNullOrWhiteSpace(entityId) && StateOf(entityId) is not null;

	private IReadOnlyList<EntityOption> Offer(Func<string, bool> wanted)
	{
		try
		{
			return [.. _ha.GetAllEntities()
				.Select(entity => entity.EntityId)
				.Where(wanted)
				.Select(OptionFor)
				.OrderBy(option => option.FriendlyName, StringComparer.CurrentCulture)];
		}
		catch (InvalidOperationException)
		{
			return [];
		}
	}

	private EntityOption OptionFor(string entityId) =>
		Rooms().TryGetValue(entityId, out (string Id, string Name) room)
			? new EntityOption(entityId, NameOf(entityId), room.Name, room.Id)
			: new EntityOption(entityId, NameOf(entityId), null);

	private Dictionary<string, (string Id, string Name)> Rooms()
	{
		if (_rooms is { } known)
			return known;

		Dictionary<string, (string Id, string Name)> rooms = new(StringComparer.Ordinal);

		try
		{
			foreach (string areaId in _registry.AreaIds())
				foreach (string entityId in _registry.EntityIdsInArea(areaId))
					rooms.TryAdd(entityId, (areaId, _registry.AreaNameOf(areaId) ?? areaId));
		}
		catch (InvalidOperationException)
		{
			return [];
		}

		// Never kept empty: the registry fills after the first question.
		if (rooms.Count > 0)
			_rooms = rooms;

		return rooms;
	}

	private string? DeviceClassOf(string entityId) => StateOf(entityId).AttrString("device_class");

	private EntityState? StateOf(string entityId)
	{
		try
		{
			return _ha.GetState(entityId);
		}
		catch (InvalidOperationException)
		{
			return null;
		}
	}
}

public static class AdaptiveOffersExtensions
{
	/// <summary>Registers <see cref="EntityOffers"/>, beside the Home Assistant connection it reads.</summary>
	public static IServiceCollection AddAdaptiveOffers(this IServiceCollection services) =>
		services.AddScoped<EntityOffers>();
}
