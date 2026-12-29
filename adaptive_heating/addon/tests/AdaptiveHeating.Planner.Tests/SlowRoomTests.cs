using System.Globalization;
using System.Text.Json;

using AdaptiveHeating.Planner;
using Xunit;

namespace AdaptiveHeating.Planner.Tests;

public sealed class SlowRoomTests
{
	private static readonly PlannerDefaults Defaults = PlannerDefaults.Standard;
	private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

	[Fact]
	public void ACyclingWeekIsFittedWithTheShortestDelayThatFitsNearlyAsWell()
	{
		// The slow-control harness's room with a 2 h delay, run on today's cycling regulation for 168 h.
		(IReadOnlyList<SlowBlock> blocks, DateTimeOffset end) = Record("a-cycling-week-dead-time-2h.json");
		PlannerDefaults aWeek = Defaults with { SlowFitWindow = TimeSpan.FromHours(168) };

		SlowFitResult guarded = SlowFit.Fit(blocks, end, aWeek);

		Assert.NotNull(guarded.Figures);
		Assert.Equal(1.875, guarded.Figures.DeadTime.TotalHours, 3);
		Assert.InRange(guarded.Figures.Rise, 30.0, 37.0);

		// The first fit runs on 48 h, where a long delay fits on too few rows unless the search is bounded by the record.
		SlowFitResult first = SlowFit.Fit([.. blocks.Take(192)], blocks[0].Start + TimeSpan.FromHours(48), Defaults);
		Assert.Equal(1.875, first.Figures!.DeadTime.TotalHours, 3);
	}

	[Fact]
	public void ADelayAtTheEndOfTheSearchIsRefusedBecauseTheTrueOneMayLieBeyondIt()
	{
		(IReadOnlyList<SlowBlock> blocks, _) = Record("a-cycling-week-dead-time-2h.json");
		DateTimeOffset fourDays = blocks[0].Start + TimeSpan.FromHours(96);

		// The room's delay is 2 h, fitted best at 1.875 h; a search that stops there cannot tell it from a longer one.
		SlowFitResult cut = SlowFit.Fit(blocks, fourDays, Defaults with { SlowLongestDeadTime = TimeSpan.FromHours(1.75) });

		Assert.Null(cut.Figures);
		Assert.Equal(SlowFitRefusal.DeadTimeTooLong, cut.Refusal);
	}

	[Theory]
	[InlineData(0.9, 0.05)]
	[InlineData(0.9999, 0.002)]
	public void ALagOrARiseNoRoomHasIsRefused(double a, double b)
	{
		// Noise-free, so the fit recovers a and b: rise 0.5 °C in the first, lag 2500 h in the second.
		SlowFitResult fit = SlowFit.Fit(Exactly(a, b, delayBlocks: 2), Now, Defaults);

		Assert.Null(fit.Figures);
		Assert.Equal(SlowFitRefusal.Implausible, fit.Refusal);
	}

	[Fact]
	public void ANewDelayReplacesTheAgreedOneOnlyOnceTwoFitsAgree()
	{
		SlowFigures six = new(TimeSpan.FromHours(6), TimeSpan.FromHours(8), 30);

		(SlowRoomRecord first, SlowFitOutcome firstOutcome) = SlowRoomRecord.Nothing.Take(six, Now, Defaults);
		Assert.Equal(SlowFitOutcome.Pending, firstOutcome);
		Assert.False(first.Learnt);

		(SlowRoomRecord agreed, _) = first.Take(six with { DeadTime = TimeSpan.FromHours(6.5) }, Now.AddDays(1), Defaults);
		Assert.True(agreed.Learnt);
		Assert.Equal(6.5, agreed.InForce!.DeadTime.TotalHours, 6);

		// A fit far from the agreed one leaves the room on the agreed figures, flags it, and plans warm-ups longer.
		(SlowRoomRecord apart, SlowFitOutcome apartOutcome) = agreed.Take(six with { DeadTime = TimeSpan.FromHours(14) }, Now.AddDays(2), Defaults);
		Assert.Equal(SlowFitOutcome.FarApart, apartOutcome);
		Assert.Equal(6.5, apart.InForce!.DeadTime.TotalHours, 6);
		Assert.Equal(SlowFlag.FitsFarApart, apart.Flag);
		Assert.Equal(14, apart.ForWarmUps(Defaults)!.DeadTime.TotalHours, 6);

		// One disagreeing fit is not enough to move it.
		(SlowRoomRecord once, _) = agreed.Take(six with { DeadTime = TimeSpan.FromHours(9) }, Now.AddDays(2), Defaults);
		Assert.Equal(6.5, once.InForce!.DeadTime.TotalHours, 6);
	}

	[Fact]
	public void ARiseStaysInsideTheRangeTheRoomsThermostatAccepts()
	{
		Assert.Equal(1.0, SlowRoomRecord.Nothing.SetByHand(SlowFigure.Rise, 0).Rise);

		SlowRoomRecord disagreeing = SlowRoomRecord.Nothing with
		{
			Agreed = new SlowFigures(TimeSpan.FromHours(6), TimeSpan.FromHours(8), 1.1),
			Flag = SlowFlag.FitRefused,
		};

		Assert.Equal(1.0, disagreeing.ForWarmUps(Defaults)!.Rise);
	}

	[Fact]
	public void ALearningTestWhoseAddOnWasAwayResumesAndNeverLeavesTheHeaterOff()
	{
		LearningTestRecord started = new(Now);
		DateTimeOffset offEnds = Now + Defaults.LearningTestOff;

		LearningTestDecision ask = LearningTest.Decide(started, Now, null, Defaults);
		Assert.Equal(LearningTestStep.AskHold, ask.Step);
		Assert.Equal(LearningTestPhase.Off, ask.Phase);
		Assert.Equal(Defaults.LearningTestOff, ask.For);

		LearningTestRecord off = started with { Asked = LearningTestPhase.Off };
		Assert.Equal(LearningTestStep.Nothing, LearningTest.Decide(off, Now.AddHours(10), offEnds, Defaults).Step);

		// Away across the end of the off half: the integration's own hold ended it, and full output is asked next.
		LearningTestDecision back = LearningTest.Decide(off, offEnds.AddHours(2), null, Defaults);
		Assert.Equal(LearningTestStep.AskHold, back.Step);
		Assert.Equal(LearningTestPhase.Full, back.Phase);
		Assert.Equal(10, back.For.TotalHours, 6);

		// A hold gone before its half ends, cancelled at the card, ends the test rather than asking again.
		Assert.Equal(LearningTestStep.HoldLost, LearningTest.Decide(off, Now.AddHours(10), null, Defaults).Step);

		Assert.Equal(LearningTestStep.Finished, LearningTest.Decide(off, Now + Defaults.LearningTestOff + Defaults.LearningTestFull, null, Defaults).Step);
	}

	[Fact]
	public void AFinishedLearningTestIsFittedAtOnceRatherThanAtTheNextDailyTurn()
	{
		SlowRoomRecord fittedAnHourAgo = SlowRoomRecord.Nothing with
		{
			Blocks = Exactly(0.98, 0.05, 24),
			LastFitAt = Now - TimeSpan.FromHours(1),
			Test = new LearningTestRecord(Now - Defaults.LearningTestOff - Defaults.LearningTestFull)
		};

		Assert.False(fittedAnHourAgo.FitDue(Now, Defaults));
		Assert.True(fittedAnHourAgo.TestFinished().FitDue(Now, Defaults));
	}

	// 96 h of quarter hours from the fit's own model, outdoors at 0 °C, the relays on an irregular pattern.
	private static List<SlowBlock> Exactly(double a, double b, int delayBlocks)
	{
		List<SlowBlock> blocks = [];
		List<double> closed = [];
		double air = 5.0;
		DateTimeOffset start = Now - TimeSpan.FromHours(96);

		for (int k = 0; k < 384; k++)
		{
			closed.Add(((k / 7) + (k / 3) + (k / 11)) % 2);
			blocks.Add(new SlowBlock(start + (SlowFit.Block * k), air, 0.0, null, closed[k]));
			air = (a * air) + (b * (k >= delayBlocks ? closed[k - delayBlocks] : 0.0));
		}

		return blocks;
	}

	private static (IReadOnlyList<SlowBlock> Blocks, DateTimeOffset End) Record(string name)
	{
		using JsonDocument record = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Records", name)));
		List<SlowBlock> blocks = [];

		foreach (JsonElement block in record.RootElement.GetProperty("blocks").EnumerateArray())
		{
			blocks.Add(new SlowBlock(
				DateTimeOffset.Parse(block.GetProperty("start").GetString()!, CultureInfo.InvariantCulture),
				block.GetProperty("air").GetDouble(),
				block.GetProperty("outdoor").GetDouble(),
				null,
				block.GetProperty("closed").GetDouble()));
		}

		return (blocks, blocks[^1].Start + SlowFit.Block);
	}
}
