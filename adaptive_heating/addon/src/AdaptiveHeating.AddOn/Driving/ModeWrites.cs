using System.Reactive.Linq;
using System.Text.Json;

using NetDaemon.HassModel;

namespace AdaptiveHeating.AddOn.Driving;

internal sealed record EngineWrite(string Option, DateTimeOffset At);

/// <summary>The house as the mode rules see it, noting each option they write to the house-mode dropdown.</summary>
internal sealed class ModeWrites : IHaContext
{
	private readonly IHaContext _house;
	private readonly string? _select;
	private readonly Action<string> _wrote;

	public ModeWrites(IHaContext house, string? select, Action<string> wrote)
	{
		_house = house ?? throw new ArgumentNullException(nameof(house));
		_select = select;
		_wrote = wrote ?? throw new ArgumentNullException(nameof(wrote));
	}

	public IObservable<Event> Events => _house.Events;

	public void CallService(string domain, string service, ServiceTarget? target = null, object? data = null)
	{
		_house.CallService(domain, service, target, data);

		if (_select is not null
			&& domain == "input_select"
			&& service == "select_option"
			&& target?.EntityIds?.Contains(_select, StringComparer.Ordinal) == true
			&& OptionIn(data) is { } option)
			_wrote(option);
	}

	public Task<JsonElement?> CallServiceWithResponseAsync(string domain, string service, ServiceTarget? target = null, object? data = null) =>
		_house.CallServiceWithResponseAsync(domain, service, target, data);

	public IReadOnlyList<Entity> GetAllEntities() => _house.GetAllEntities();

	public Area? GetAreaFromEntityId(string entityId) => _house.GetAreaFromEntityId(entityId);

	public EntityRegistration? GetEntityRegistration(string entityId) => _house.GetEntityRegistration(entityId);

	public EntityState? GetState(string entityId) => _house.GetState(entityId);

	public void SendEvent(string eventType, object? data = null) => _house.SendEvent(eventType, data);

	public IObservable<StateChange> StateAllChanges() => _house.StateAllChanges();

	private static string? OptionIn(object? data) =>
		data is null
			? null
			: JsonSerializer.SerializeToElement(data).TryGetProperty("option", out JsonElement option) ? option.GetString() : null;
}
