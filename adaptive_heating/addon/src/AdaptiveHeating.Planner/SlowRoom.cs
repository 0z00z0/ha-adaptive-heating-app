namespace AdaptiveHeating.Planner;

/// <summary>Per room: Fast is the paced or band room; Slow is held on a model of the room. The text is the id.</summary>
public static class RoomTypes
{
	public const string Fast = "Fast";
	public const string Slow = "Slow";

	public static IReadOnlyList<string> All { get; } = [Fast, Slow];

	public static bool IsSlow(string? roomType) => string.Equals(roomType, Slow, StringComparison.Ordinal);
}

/// <summary>A floor's type, which sets the floor limit sent to the room. The text is the id.</summary>
public static class FloorTypes
{
	public const string Wood = "Wood";
	public const string Tile = "Tile";
	public const string ByHand = "Typed";

	public static IReadOnlyList<string> All { get; } = [Wood, Tile, ByHand];

	public const double WoodLimit = 28.0;
	public const double TileLimit = 35.0;
	public const double LowestLimit = 15.0;
	public const double HighestLimit = 40.0;

	/// <summary>The limit a floor type stands for, or <c>null</c> where none is chosen or the typed figure is missing.</summary>
	public static double? LimitFor(string? floorType, double? typed) => floorType switch
	{
		Wood => WoodLimit,
		Tile => TileLimit,
		ByHand when typed is { } limit => Math.Clamp(limit, LowestLimit, HighestLimit),
		_ => null
	};
}

/// <summary>One quarter hour of a Slow room, as the integration publishes it: means, and the relays' closed share.</summary>
public sealed record SlowBlock(DateTimeOffset Start, double? Air, double? Outdoor, double? Floor, double Closed);

/// <summary>The model of a Slow room: how long heat takes to show, how slowly the air follows, how far full output lifts it.</summary>
public sealed record SlowFigures(TimeSpan DeadTime, TimeSpan Lag, double Rise)
{
	/// <summary>Degrees the floor sits above the air per degree the air sits above outdoors, where a floor is read.</summary>
	public double? FloorRisePerDegree { get; init; }

	/// <summary>The rises the integration's regulation action accepts.</summary>
	public const double LowestRise = 1.0;
	public const double HighestRise = 200.0;

	public DateTimeOffset FittedAt { get; init; }

	public bool AgreesWith(SlowFigures other, double within) =>
		Math.Abs((DeadTime.TotalSeconds / other.DeadTime.TotalSeconds) - 1.0) <= within;
}

/// <summary>Which of a Slow room's three figures a lock or a reset is about.</summary>
public enum SlowFigure
{
	DeadTime,
	Lag,
	Rise
}

public enum SlowFitRefusal
{
	None,

	/// <summary>Not enough of the record to fit from yet.</summary>
	TooLittleRecord,

	/// <summary>The relays never moved over the window, so nothing separates the heater from the weather.</summary>
	NoHeatSeen,

	/// <summary>The best fit runs to the longest dead time searched, so the true one lies beyond it.</summary>
	DeadTimeTooLong,

	/// <summary>A lag or a rise no room has.</summary>
	Implausible
}

/// <summary>What one fit made of the record, with the mean squared residual at each dead time searched, in quarter hours.</summary>
public sealed record SlowFitResult(SlowFigures? Figures, SlowFitRefusal Refusal, IReadOnlyDictionary<int, double> ResidualByDeadTime);

/// <summary>Least squares on quarter-hour means: air[k+1] - out[k] = a (air[k] - out[k]) + b closed[k - d].</summary>
/// <remarks>The relays' closed share is the regressor, so no heater power is needed: the rise is b / (1 - a).</remarks>
public static class SlowFit
{
	public static readonly TimeSpan Block = TimeSpan.FromMinutes(15);

	private const int FewestRows = 10;

	public static SlowFitResult Fit(IReadOnlyList<SlowBlock> blocks, DateTimeOffset now, PlannerDefaults defaults, bool shortestThatFits = true)
	{
		ArgumentNullException.ThrowIfNull(blocks);
		ArgumentNullException.ThrowIfNull(defaults);

		DateTimeOffset from = now - defaults.SlowFitWindow;
		List<SlowBlock> window = [.. blocks.Where(block => block.Start >= from && block.Start < now).OrderBy(block => block.Start)];
		Dictionary<int, double> residuals = [];

		if (window.Count == 0)
			return new SlowFitResult(null, SlowFitRefusal.TooLittleRecord, residuals);

		// Slots on a quarter-hour grid, so a block missing while Home Assistant was down breaks a row rather than shifting one.
		DateTimeOffset origin = window[0].Start;
		int slots = (int)((window[^1].Start - origin) / Block) + 1;
		double?[] air = new double?[slots];
		double?[] outdoor = new double?[slots];
		double?[] closed = new double?[slots];

		foreach (SlowBlock block in window)
		{
			int at = (int)Math.Round((block.Start - origin) / Block);
			air[at] = block.Air;
			outdoor[at] = block.Outdoor;
			closed[at] = block.Closed;
		}

		// A delay longer than a quarter of the record fits on too few rows: 48 h of cycling then fitted 2 h as 22.4 h.
		int longest = (int)(TimeSpan.FromTicks(Math.Min(defaults.SlowLongestDeadTime.Ticks, (Block * slots).Ticks / 4)) / Block);
		Dictionary<int, (double A, double B)> solved = [];

		for (int d = 0; d <= longest; d++)
		{
			double sxx = 0, sxz = 0, szz = 0, sxy = 0, szy = 0;
			int count = 0;

			for (int k = d; k < slots - 1; k++)
			{
				if (air[k] is not { } y || air[k + 1] is not { } next || outdoor[k] is not { } o || closed[k - d] is not { } z)
					continue;

				double x = y - o;
				double t = next - o;
				sxx += x * x;
				sxz += x * z;
				szz += z * z;
				sxy += x * t;
				szy += z * t;
				count++;
			}

			double det = (sxx * szz) - (sxz * sxz);

			if (count < FewestRows || Math.Abs(det) < 1e-12)
				continue;

			double a = ((sxy * szz) - (szy * sxz)) / det;
			double b = ((szy * sxx) - (sxy * sxz)) / det;
			double sse = 0;

			for (int k = d; k < slots - 1; k++)
			{
				if (air[k] is not { } y || air[k + 1] is not { } next || outdoor[k] is not { } o || closed[k - d] is not { } z)
					continue;

				double e = next - o - (a * (y - o)) - (b * z);
				sse += e * e;
			}

			residuals[d] = sse / count;
			solved[d] = (a, b);
		}

		if (residuals.Count == 0)
			return new SlowFitResult(null, SlowFitRefusal.NoHeatSeen, residuals);

		int best = residuals.MinBy(one => one.Value).Key;

		// A regular cycle repeats one period later, so a long record can fit a dead time several times too long.
		// The shortest dead time that fits nearly as well is the room's.
		if (shortestThatFits)
		{
			double nearly = residuals[best] * (1.0 + defaults.SlowShorterDeadTimeWithin);
			best = residuals.Where(one => one.Value <= nearly).Min(one => one.Key);
		}

		(double fittedA, double fittedB) = solved[best];

		if (best >= longest)
			return new SlowFitResult(null, SlowFitRefusal.DeadTimeTooLong, residuals);

		if (fittedA is <= 0 or >= 1 || fittedB <= 0)
			return new SlowFitResult(null, SlowFitRefusal.Implausible, residuals);

		// The delay counts whole blocks; half a block of averaging sits in it as well.
		TimeSpan dead = (Block * best) + (Block / 2);
		TimeSpan lag = TimeSpan.FromHours(-Block.TotalHours / Math.Log(fittedA));
		double rise = fittedB / (1 - fittedA);

		if (rise is < SlowFigures.LowestRise or > SlowFigures.HighestRise || lag > TimeSpan.FromDays(7))
			return new SlowFitResult(null, SlowFitRefusal.Implausible, residuals);

		return new SlowFitResult(
			new SlowFigures(dead, lag, rise) { FloorRisePerDegree = FloorRise(window), FittedAt = now },
			SlowFitRefusal.None,
			residuals);
	}

	// Through the origin: floor - air = r (air - outdoor), over blocks where the room sits clearly above the weather.
	private static double? FloorRise(IReadOnlyList<SlowBlock> window)
	{
		double above = 0, both = 0;
		int count = 0;

		foreach (SlowBlock block in window)
		{
			if (block is not { Floor: { } floor, Air: { } air, Outdoor: { } outdoor } || air - outdoor < 2.0)
				continue;

			both += (floor - air) * (air - outdoor);
			above += (air - outdoor) * (air - outdoor);
			count++;
		}

		return count < 8 || above <= 0 ? null : Math.Clamp(both / above, 0.0, 5.0);
	}
}

public enum SlowFitOutcome
{
	NotDue,
	Refused,

	/// <summary>Kept until the next fit agrees or not.</summary>
	Pending,

	Agreed,

	/// <summary>Far from the last agreed figures: those stay, and the room page says so.</summary>
	FarApart
}

/// <summary>Why the room page flags a Slow room's model.</summary>
public enum SlowFlag
{
	None,
	FitRefused,
	FitsFarApart
}

/// <summary>What the add-on keeps about one Slow room: the record, the fits, the locks and the learning test.</summary>
public sealed record SlowRoomRecord
{
	public static SlowRoomRecord Nothing { get; } = new();

	public IReadOnlyList<SlowBlock> Blocks { get; init; } = [];

	/// <summary>The figures two fits agreed on, which the room runs on.</summary>
	public SlowFigures? Agreed { get; init; }

	/// <summary>The newest fit, kept until another agrees with it or not.</summary>
	public SlowFigures? Pending { get; init; }

	public DateTimeOffset? LastFitAt { get; init; }

	public SlowFlag Flag { get; init; }

	public SlowFitRefusal LastRefusal { get; init; }

	/// <summary>Since when the room has been learning, for the day count; reset by a reset.</summary>
	public DateTimeOffset? LearningSince { get; init; }

	public TimeSpan? DeadTimeSetByAPerson { get; init; }

	public TimeSpan? LagSetByAPerson { get; init; }

	public double? RiseSetByAPerson { get; init; }

	public LearningTestRecord? Test { get; init; }

	public TimeSpan? DeadTime => DeadTimeSetByAPerson ?? Agreed?.DeadTime;

	public TimeSpan? Lag => LagSetByAPerson ?? Agreed?.Lag;

	public double? Rise => RiseSetByAPerson ?? Agreed?.Rise;

	/// <summary>The figures the room runs on, a person's lock winning over a fit, or <c>null</c> while one is missing.</summary>
	public SlowFigures? InForce =>
		DeadTime is { } dead && Lag is { } lag && Rise is { } rise
			? new SlowFigures(dead, lag, rise) { FloorRisePerDegree = Agreed?.FloorRisePerDegree, FittedAt = Agreed?.FittedAt ?? default }
			: null;

	public bool Learnt => InForce is not null;

	public bool IsLocked(SlowFigure figure) => figure switch
	{
		SlowFigure.DeadTime => DeadTimeSetByAPerson is not null,
		SlowFigure.Lag => LagSetByAPerson is not null,
		_ => RiseSetByAPerson is not null
	};

	/// <summary>What a warm-up is planned on: the figures in force, lengthened towards the safe end while the newest fit disagrees.</summary>
	public SlowFigures? ForWarmUps(PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);

		if (InForce is not { } held)
			return null;

		if (Pending is null && Flag is SlowFlag.None)
			return held;

		double longer = defaults.SlowUnagreedLengthening;

		return held with
		{
			DeadTime = DeadTimeSetByAPerson ?? Longest(held.DeadTime * longer, Pending?.DeadTime),
			Lag = LagSetByAPerson ?? Longest(held.Lag * longer, Pending?.Lag),
			Rise = RiseSetByAPerson ?? Math.Max(SlowFigures.LowestRise, Math.Min(held.Rise / longer, Pending?.Rise ?? double.MaxValue))
		};
	}

	/// <summary>Blocks the integration published, merged by start and kept for one fit window.</summary>
	public SlowRoomRecord WithBlocks(IEnumerable<SlowBlock> arriving, DateTimeOffset now, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(arriving);
		ArgumentNullException.ThrowIfNull(defaults);

		Dictionary<DateTimeOffset, SlowBlock> byStart = Blocks.ToDictionary(block => block.Start);
		bool moved = false;

		foreach (SlowBlock block in arriving)
		{
			if (byStart.TryGetValue(block.Start, out SlowBlock? held) && held == block)
				continue;

			byStart[block.Start] = block;
			moved = true;
		}

		DateTimeOffset keepFrom = now - defaults.SlowFitWindow;
		bool aged = byStart.Keys.Any(start => start < keepFrom);

		if (!moved && !aged)
			return this;

		return this with { Blocks = [.. byStart.Values.Where(block => block.Start >= keepFrom).OrderBy(block => block.Start)] };
	}

	public bool FitDue(DateTimeOffset now, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);

		if (LastFitAt is { } last)
			return now - last >= defaults.SlowFitEvery;

		DateTimeOffset needFrom = now - defaults.SlowFitNeeds;
		int wanted = (int)(defaults.SlowFitNeeds / SlowFit.Block * 0.8);

		return Blocks.Count > 0 && Blocks[0].Start <= needFrom && Blocks.Count(block => block.Start >= needFrom && block.Air is not null) >= wanted;
	}

	/// <summary>Fits once a day over the window. A new dead time replaces the agreed one only once two fits agree.</summary>
	public (SlowRoomRecord Record, SlowFitOutcome Outcome) FitIfDue(DateTimeOffset now, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(defaults);

		if (!FitDue(now, defaults))
			return (this, SlowFitOutcome.NotDue);

		SlowFitResult result = SlowFit.Fit(Blocks, now, defaults);

		return result.Figures is { } fitted
			? Take(fitted, now, defaults)
			: (this with { LastFitAt = now, LastRefusal = result.Refusal, Flag = SlowFlag.FitRefused }, SlowFitOutcome.Refused);
	}

	/// <summary>A new dead time replaces the agreed one only once two fits agree.</summary>
	public (SlowRoomRecord Record, SlowFitOutcome Outcome) Take(SlowFigures fitted, DateTimeOffset now, PlannerDefaults defaults)
	{
		ArgumentNullException.ThrowIfNull(fitted);
		ArgumentNullException.ThrowIfNull(defaults);

		SlowRoomRecord stamped = this with { LastFitAt = now, LastRefusal = SlowFitRefusal.None };
		double within = defaults.SlowFitsAgreeWithin;

		if ((Agreed is { } agreed && fitted.AgreesWith(agreed, within)) || (Pending is { } pending && fitted.AgreesWith(pending, within)))
			return (stamped with { Agreed = fitted, Pending = null, Flag = SlowFlag.None }, SlowFitOutcome.Agreed);

		if (Agreed is { } standing && FarApart(fitted, standing, defaults.SlowFitsFarApart))
			return (stamped with { Pending = fitted, Flag = SlowFlag.FitsFarApart }, SlowFitOutcome.FarApart);

		return (stamped with { Pending = fitted, Flag = SlowFlag.None }, SlowFitOutcome.Pending);
	}

	/// <summary>The test's record is fitted on the next pass, not at the next daily turn.</summary>
	public SlowRoomRecord TestFinished() => this with { Test = null, LastFitAt = null };

	/// <summary>Back to learning: the fits, the flag and the record behind them dropped. Locks stay, as on the other numbers.</summary>
	public SlowRoomRecord Reset(DateTimeOffset now) =>
		this with
		{
			Blocks = [],
			Agreed = null,
			Pending = null,
			LastFitAt = null,
			Flag = SlowFlag.None,
			LastRefusal = SlowFitRefusal.None,
			LearningSince = now
		};

	public SlowRoomRecord SetByHand(SlowFigure figure, double? value) => figure switch
	{
		SlowFigure.DeadTime => this with { DeadTimeSetByAPerson = value is { } hours ? TimeSpan.FromHours(hours) : null },
		SlowFigure.Lag => this with { LagSetByAPerson = value is { } hours ? TimeSpan.FromHours(hours) : null },
		_ => this with { RiseSetByAPerson = value is { } rise ? Math.Clamp(rise, SlowFigures.LowestRise, SlowFigures.HighestRise) : null }
	};

	private static TimeSpan Longest(TimeSpan one, TimeSpan? other) => other is { } two && two > one ? two : one;

	private static bool FarApart(SlowFigures fitted, SlowFigures agreed, double ratio)
	{
		double dead = fitted.DeadTime.TotalSeconds / agreed.DeadTime.TotalSeconds;
		double rise = fitted.Rise / agreed.Rise;

		return dead > ratio || dead < 1 / ratio || rise > ratio || rise < 1 / ratio;
	}
}

/// <summary>When a Slow room has to start full output to reach a temperature by a deadline, solved from its model.</summary>
public static class SlowWarmUp
{
	// predicted is the air one dead time ahead, or the reading where nothing predicts it.
	public static WarmUpPlan Plan(
		double predicted,
		double temperatureWanted,
		TimeSpan timeUntilTheDeadline,
		double outdoor,
		SlowFigures figures)
	{
		ArgumentNullException.ThrowIfNull(figures);

		if (predicted >= temperatureWanted)
			return new WarmUpPlan(temperatureWanted, 0.0, TimeSpan.Zero, TimeSpan.Zero, true, predicted, TimeSpan.Zero);

		double ceiling = outdoor + figures.Rise;

		if (temperatureWanted < ceiling)
		{
			TimeSpan needed = figures.DeadTime + (figures.Lag * Math.Log((ceiling - predicted) / (ceiling - temperatureWanted)));

			if (needed <= timeUntilTheDeadline)
				return new WarmUpPlan(temperatureWanted, 0.0, needed, needed, true, temperatureWanted, TimeSpan.Zero);

			double heating = Math.Max(0.0, (timeUntilTheDeadline - figures.DeadTime).TotalSeconds);
			double reached = ceiling - ((ceiling - predicted) * Math.Exp(-heating / figures.Lag.TotalSeconds));

			return new WarmUpPlan(temperatureWanted, 0.0, needed, timeUntilTheDeadline, false, reached, needed - timeUntilTheDeadline);
		}

		double heatingFor = Math.Max(0.0, (timeUntilTheDeadline - figures.DeadTime).TotalSeconds);
		double reaches = ceiling - ((ceiling - predicted) * Math.Exp(-heatingFor / figures.Lag.TotalSeconds));

		return new WarmUpPlan(temperatureWanted, 0.0, TimeSpan.MaxValue, timeUntilTheDeadline, false, reaches, TimeSpan.Zero);
	}

	/// <summary>The warm-up to ask for now, or <c>null</c> where its start is still ahead or no rise is needed.</summary>
	public static WarmUpPlan? DueNow(
		double predicted,
		double temperatureWanted,
		DateTimeOffset deadline,
		DateTimeOffset now,
		double outdoor,
		SlowFigures figures)
	{
		if (deadline <= now)
			return null;

		WarmUpPlan plan = Plan(predicted, temperatureWanted, deadline - now, outdoor, figures);

		return plan.NothingToDo || deadline - plan.StartsBeforeTheDeadline > now ? null : plan;
	}
}
