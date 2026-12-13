using Adaptive.Settings;

namespace AdaptiveHeating.AddOn.Integration;

/// <summary>The label the integration's first setup chose, taken by a House tab that has none picked.</summary>
// Once only: a picked label is never replaced from here, so the House tab stays the one place it changes.
internal static class TheIntegrationsLabel
{
	/// <summary>The label id to take, or <c>null</c> where one is picked or no thermostat names one.</summary>
	public static string? ToTake(GlobalConfig global, IReadOnlyList<EntityState> states)
	{
		ArgumentNullException.ThrowIfNull(global);
		ArgumentNullException.ThrowIfNull(states);

		if (global.IncludeLabel is { Length: > 0 })
			return null;

		foreach (EntityState state in states)
			if (state.AttrString(HeatingActions.IntegrationVersionAttribute) is { Length: > 0 }
				&& state.AttrString(HeatingActions.IncludeLabelAttribute) is { Length: > 0 } label)
				return label;

		return null;
	}

	/// <summary>Writes the integration's label into the document where none is picked.</summary>
	/// <returns>The label taken, or <c>null</c> where nothing was written.</returns>
	public static string? TakeIfNonePicked(HeatingDocumentHost host, IReadOnlyList<EntityState> states)
	{
		ArgumentNullException.ThrowIfNull(host);

		// Off the held document: an unreadable file must cost this step only, never the pass.
		if (host.Fault is not null || ToTake(host.Current.Global, states) is null)
			return null;

		string? taken = null;

		// Behind the gate, so a page save cannot land between the read and the write.
		host.Exclusively(() =>
		{
			HeatingConfig config;

			try
			{
				config = host.Store.Load();
			}
			catch (HeatingConfigException)
			{
				return;
			}

			if (ToTake(config.Global, states) is not { } label)
				return;

			config.Global.IncludeLabel = label;

			if (host.Save(config).Written)
				taken = label;
		});

		return taken;
	}
}
