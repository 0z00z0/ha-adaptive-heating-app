namespace Adaptive.Hosting;

/// <summary>Everything one app says about itself. Two apps on one box may share none of the derived names.</summary>
public sealed record AdaptiveAppSettings
{
	/// <summary>The app's name as a person reads it.</summary>
	public required string Name { get; init; }

	/// <summary>Lower-case words joined by hyphens, such as <c>adaptive-example</c>. Never changed once released.</summary>
	public required string Slug { get; init; }

	/// <summary>The app's settings document. The notes and the logs go in folders beside it.</summary>
	public required string DocumentPath { get; init; }

	public WhoMayChange WhoMayChange { get; init; } = WhoMayChange.Administrators;

	/// <summary>The port the manifest names as <c>ingress_port</c>.</summary>
	public int IngressPort { get; init; } = WayIn.DefaultIngressPort;

	/// <summary>Where the keys behind open pages are kept. It has to survive an update.</summary>
	public string KeyRingPath { get; init; } = "/data/keys";

	/// <summary>The languages the app has text for. The first answers a browser that asks for none of them.</summary>
	public IReadOnlyList<string> Languages { get; init; } = ["en-GB", "nb-NO"];

	/// <summary>Whether every command is written to its room's file. Off where left out.</summary>
	public Func<IServiceProvider, bool>? CommandLogIsOn { get; init; }

	/// <summary>Where feedback is sent, or <c>null</c> where the app takes none.</summary>
	public Uri? FeedbackAddress { get; init; }

	/// <summary>Cookies are not scoped by port, so two apps with one name would overwrite each other's.</summary>
	public string CookieName { get => field ?? $"{Slug}.antiforgery"; init; }

	public string KeyRingName { get => field ?? Slug; init; }

	/// <summary>The type of the events the app raises in Home Assistant.</summary>
	public string EventType { get => field ?? $"{Underscored}_area"; init; }

	/// <summary>What the id of every notification the app raises starts with.</summary>
	public string NotificationPrefix { get => field ?? $"{Underscored}_"; init; }

	private string Underscored => Slug.Replace('-', '_');
}
