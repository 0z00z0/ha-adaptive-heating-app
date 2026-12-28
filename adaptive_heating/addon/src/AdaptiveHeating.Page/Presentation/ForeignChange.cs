namespace Adaptive.UI;

public enum WatchedDropdown
{
	Period,
	HouseMode
}

/// <summary>A dropdown Adaptive Heating sets, last changed by something that is neither it nor a person.</summary>
public sealed record ForeignChange(string EntityId, string From, string To, DateTimeOffset At);

/// <summary>Not registered where no engine runs.</summary>
public interface IForeignChanges
{
	/// <summary>The change still worth a warning, or <c>null</c>.</summary>
	ForeignChange? To(WatchedDropdown dropdown);
}
