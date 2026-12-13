using AdaptiveHeating.Page.Settings;
using AdaptiveHeating.Planner;

using AdaptiveLighting.Web.Presentation;

using Xunit;

namespace AdaptiveHeating.Page.Tests;

/// <summary>The line under each learnt number is how a person tells a measured number from a default or a typed one.</summary>
public sealed class TheLearntFactsTests
{
	private static readonly PlannerDefaults Defaults = PlannerDefaults.Standard;

	[Fact]
	public void A_number_reads_default_then_measured_then_set_manually()
	{
		LearntNumber fresh = LearntNumbers.WarmingRate(0.5);
		LearntNumber measured = fresh.Observe(0.3, ACabin.Typed, Defaults);
		LearntNumber typed = measured with { ValueSetByAPerson = 0.8 };

		Assert.Equal("default · 0 measurements · never changed", LearntFactsLine.For(LearntKind.WarmingRate, fresh, TimeZoneInfo.Utc));
		Assert.Equal("measured · 1 measurement · changed 2026-09-24 08:00", LearntFactsLine.For(LearntKind.OutdoorTerm, measured, TimeZoneInfo.Utc));
		Assert.StartsWith("set manually · 1 measurement", LearntFactsLine.For(LearntKind.WarmingRate, typed, TimeZoneInfo.Utc), StringComparison.Ordinal);
	}

	[Fact]
	public void The_band_is_the_integrations_unless_typed_in_the_app()
	{
		LearntNumber band = LearntNumbers.Band(Defaults);

		Assert.Equal("learnt by the integration", LearntFactsLine.For(LearntKind.Band, band, TimeZoneInfo.Utc));
		Assert.Equal(
			"set manually · changed 2026-09-24 08:00",
			LearntFactsLine.For(LearntKind.Band, band.SetByHand(0.4, ACabin.Typed), TimeZoneInfo.Utc));
	}

	[Fact]
	public void A_measurement_counts_and_stamps_only_when_the_number_moves()
	{
		LearntNumber rate = LearntNumbers.WarmingRate(0.5).Observe(0.3, ACabin.Typed, Defaults);
		LearntNumber agreeing = rate.Observe(0.3, ACabin.Typed.AddHours(1), Defaults);

		Assert.Equal(1, rate.MeasurementCount);
		Assert.Equal(ACabin.Typed, rate.LastChangedAt);
		Assert.Equal(2, agreeing.MeasurementCount);
		Assert.Equal(ACabin.Typed, agreeing.LastChangedAt);
	}

	[Fact]
	public void A_value_set_on_the_page_is_stamped_with_the_time_it_was_set()
	{
		ClockUnderTest clock = new(ACabin.Typed.AddDays(2));
		InMemorySettingsStore store = new(ACabin.WithOneRoom(), stamps: new CertainStamps(clock));

		Assert.True(store.SetLearntByHand(ACabin.RoomId, LearntKind.OutdoorTerm, 0.02).Written);

		Assert.Equal(ACabin.Typed.AddDays(2), store.Read().Rooms[0].Learnt.OutdoorTerm.LastChangedAt);
	}

	[Fact]
	public void A_value_set_before_the_clock_is_set_takes_the_network_time_once_it_is()
	{
		DateTimeOffset hardware = ACabin.Typed.AddYears(-3);
		DateTimeOffset network = ACabin.Typed.AddDays(2);
		InMemorySettingsStore store = new(ACabin.WithOneRoom(), stamps: new UnsetStamps(hardware));

		Assert.True(store.SetLearntByHand(ACabin.RoomId, LearntKind.OutdoorTerm, 0.02).Written);
		LearntNumber before = store.Read().Rooms[0].Learnt.OutdoorTerm;
		store.Receive(store.Read().WhenTheClockIsSet(network));
		LearntNumber after = store.Read().Rooms[0].Learnt.OutdoorTerm;

		Assert.Contains("changed, time not yet known", LearntFactsLine.Parts(LearntKind.OutdoorTerm, before, TimeZoneInfo.Utc));
		Assert.Equal(network, after.LastChangedAt);
		Assert.DoesNotContain("changed, time not yet known", LearntFactsLine.Parts(LearntKind.OutdoorTerm, after, TimeZoneInfo.Utc));
	}

	private sealed class UnsetStamps(DateTimeOffset at) : IStampSource
	{
		public Stamp Take() => Stamp.AgainstAnUnsetClock(at);
	}
}
