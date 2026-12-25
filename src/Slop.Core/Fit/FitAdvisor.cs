using Slop.Core.Common;
using Slop.Core.Hardware;

namespace Slop.Core.Fit;

public enum FitLevel
{
    /// <summary>The whole model is in video memory.</summary>
    Gpu,

    /// <summary>Part of the model goes to RAM.</summary>
    Split,

    /// <summary>There is no video card, the model works from RAM.</summary>
    Cpu,

    /// <summary>Part of the model fits neither the card nor RAM and is read from the SSD again for every word.</summary>
    Disk,

    /// <summary>Not enough memory.</summary>
    No,
}

/// <param name="IsCommitLimited">There is enough memory, but the Windows page file is too small to promise it.</param>
/// <param name="DiskBytes">Part of the model that has no place in memory and is read from the SSD all the time.</param>
public sealed record ContextStep(
    int NumCtx,
    long RequiredBytes,
    long KvBytes,
    FitLevel Level,
    int GpuPercent,
    bool IsCommitLimited,
    long DiskBytes);

public sealed record ContextProfile(string Id, string Title, string Description, int NumCtx, FitLevel Level);

public sealed record SettingAdvice(string Name, string Value, string Reason);

public sealed record FitReport
{
    public FitLevel Level { get; init; }
    public int NumCtx { get; init; }
    public int RecommendedContext { get; init; }
    public int MaxContext { get; init; }
    public long WeightsBytes { get; init; }
    public long KvBytes { get; init; }
    public long OverheadBytes { get; init; }
    public long RequiredBytes { get; init; }
    public int GpuPercent { get; init; }
    public bool IsCommitLimited { get; init; }
    public bool IsApproximate { get; init; }

    /// <summary>Reading from the SSD would help this model: it does not fit the video card completely.</summary>
    public bool CanReadFromDisk { get; init; }

    /// <summary>The model works only if its weights are read from the SSD.</summary>
    public bool NeedsDisk { get; init; }
    public string Headline { get; init; } = "";
    public string Explanation { get; init; } = "";
    public IReadOnlyList<ContextStep> Steps { get; init; } = [];
    public IReadOnlyList<ContextProfile> Profiles { get; init; } = [];
    public IReadOnlyList<SettingAdvice> Settings { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public MemoryBudget Budget { get; init; } = new();
}

/// <summary>Decides whether a model fits this computer and which context window suits it.</summary>
public static class FitAdvisor
{
    private const int ComfortableContext = 32768;
    private const int FastContext = 8192;
    private const int SmallestUsefulContext = 4096;
    private const double BalancedLoad = 0.92;
    private const double BusyThreshold = 70;
    private const double RamPressure = 0.12;

    /// <summary>Keeps other programs working after the model has taken its part.</summary>
    private const long PageFileMargin = 3 * Bytes.Gibibyte;

    private static readonly int[] StandardSteps =
    [
        2048, 4096, 8192, 12288, 16384, 24576, 32768, 49152, 65536, 98304,
        131072, 196608, 262144, 524288, 1048576,
    ];

    /// <param name="requestedContext">Window to evaluate, or 0 to evaluate the recommended one.</param>
    /// <param name="readsFromDisk">The part outside the video card stays on the SSD instead of being copied to RAM.</param>
    public static FitReport Evaluate(
        ModelArchitecture architecture,
        SystemSnapshot system,
        MemoryBudget budget,
        KvCacheType kvCacheType,
        int requestedContext,
        MemoryMeasurement? measurement,
        bool readsFromDisk)
    {
        var steps = StepsFor(architecture.MaxContext, requestedContext)
            .Select(numCtx => CreateStep(architecture, budget, kvCacheType, numCtx, measurement, readsFromDisk))
            .ToArray();
        var recommended = Recommend(steps, budget);
        var selectedContext = requestedContext > 0 ? Math.Min(requestedContext, architecture.MaxContext) : recommended;
        var selected = steps.First(step => step.NumCtx == selectedContext);
        var estimate = MemoryEstimator.Estimate(architecture, selectedContext, kvCacheType, measurement);

        return new FitReport
        {
            Level = selected.Level,
            NumCtx = selectedContext,
            RecommendedContext = recommended,
            MaxContext = architecture.MaxContext,
            WeightsBytes = estimate.WeightsBytes,
            KvBytes = estimate.KvBytes,
            OverheadBytes = estimate.OverheadBytes,
            RequiredBytes = estimate.TotalBytes,
            GpuPercent = selected.GpuPercent,
            IsCommitLimited = selected.IsCommitLimited,
            IsApproximate = !architecture.IsKnown,
            NeedsDisk = selected.Level == FitLevel.No
                && CreateStep(architecture, budget, kvCacheType, selected.NumCtx, measurement, readsFromDisk: true).Level != FitLevel.No,
            CanReadFromDisk = budget.HasGpu && selected.RequiredBytes > budget.VramAvailable,
            Headline = Headline(selected),
            Explanation = Explain(selected, budget),
            Steps = steps,
            Profiles = CreateProfiles(steps, recommended, budget),
            Settings = Advise(architecture, system, budget, kvCacheType, steps, selected, recommended, measurement),
            Warnings = Warn(system, budget, selected),
            Budget = budget,
        };
    }

    private static IEnumerable<int> StepsFor(int maxContext, int requestedContext) =>
        StandardSteps
            .Append(maxContext)
            .Append(requestedContext)
            .Where(numCtx => numCtx > 0 && numCtx <= maxContext)
            .Distinct()
            .Order();

    private static ContextStep CreateStep(
        ModelArchitecture architecture,
        MemoryBudget budget,
        KvCacheType kvCacheType,
        int numCtx,
        MemoryMeasurement? measurement,
        bool readsFromDisk)
    {
        var estimate = MemoryEstimator.Estimate(architecture, numCtx, kvCacheType, measurement);
        var required = estimate.TotalBytes;

        // Weights outside the card can stay in the file: Windows does not have to promise memory for them.
        // Without a card Ollama copies most of the weights anyway, so nothing is saved there.
        var outsideCard = Math.Max(0, required - budget.VramAvailable);
        var inFile = readsFromDisk && budget.HasGpu ? Math.Min(outsideCard, estimate.WeightsBytes) : 0;
        var diskBytes = Math.Min(inFile, Math.Max(0, outsideCard - budget.RamAvailable));
        var level = LevelFor(required, required - diskBytes, required - inFile, budget);
        if (level == FitLevel.Split && diskBytes > 0)
        {
            level = FitLevel.Disk;
        }

        var percent = level switch
        {
            FitLevel.Gpu => 100,
            FitLevel.Split or FitLevel.Disk => (int)(100 * budget.VramAvailable / required),
            _ => 0,
        };
        var isCommitLimited = level == FitLevel.No && required <= budget.VramAvailable + budget.RamAvailable;
        return new ContextStep(numCtx, required, estimate.KvBytes, level, percent, isCommitLimited, level == FitLevel.Disk ? diskBytes : 0);
    }

    /// <param name="inMemory">What has to be in memory all the time.</param>
    /// <param name="commit">What Windows has to promise.</param>
    private static FitLevel LevelFor(long required, long inMemory, long commit, MemoryBudget budget)
    {
        if (budget.HasGpu && required <= budget.GpuRoom)
        {
            return FitLevel.Gpu;
        }

        var isAboveCommit = budget.HasGpu && commit > budget.CommitAvailable;
        if (isAboveCommit || inMemory > budget.VramAvailable + budget.RamAvailable)
        {
            return FitLevel.No;
        }

        return budget.HasGpu ? FitLevel.Split : FitLevel.Cpu;
    }

    private static int Recommend(IReadOnlyList<ContextStep> steps, MemoryBudget budget)
    {
        var onGpu = steps.Where(step => step.Level == FitLevel.Gpu).ToArray();
        var comfortable = onGpu
            .Where(step => step.NumCtx <= ComfortableContext && step.RequiredBytes <= budget.GpuRoom * BalancedLoad)
            .ToArray();
        if (comfortable.Length > 0 && comfortable[^1].NumCtx >= Math.Min(SmallestUsefulContext, steps[^1].NumCtx))
        {
            return comfortable[^1].NumCtx;
        }

        if (onGpu.Length > 0 && onGpu[^1].NumCtx >= SmallestUsefulContext)
        {
            return Math.Min(onGpu[^1].NumCtx, ComfortableContext);
        }

        // Slow memory: a long context would make every answer wait for minutes.
        var usable = steps.Where(step => step.Level != FitLevel.No && step.NumCtx <= FastContext).ToArray();
        return usable.Length > 0 ? usable[^1].NumCtx : steps[0].NumCtx;
    }

    private static List<ContextProfile> CreateProfiles(IReadOnlyList<ContextStep> steps, int recommended, MemoryBudget budget)
    {
        var bestLevel = steps[0].Level;
        var profiles = new List<ContextProfile>();
        if (bestLevel == FitLevel.No)
        {
            return profiles;
        }

        var fast = steps.Last(step => step.NumCtx <= Math.Min(FastContext, recommended));
        var balanced = steps.First(step => step.NumCtx == recommended);
        var widest = steps.Last(step => step.Level == balanced.Level);
        profiles.Add(new ContextProfile("fast", "Быстро", "Короткие вопросы, меньше памяти", fast.NumCtx, fast.Level));
        profiles.Add(new ContextProfile("balanced", "Оптимально", "Чат, файлы и агент с запасом памяти", balanced.NumCtx, balanced.Level));
        profiles.Add(new ContextProfile(
            "wide",
            "Максимум",
            budget.HasGpu ? "Длинные документы, видеопамять впритык" : "Длинные документы, ОЗУ впритык",
            widest.NumCtx,
            widest.Level));
        return profiles.DistinctBy(profile => profile.NumCtx).ToList();
    }

    private static string Headline(ContextStep step) => step.Level switch
    {
        FitLevel.No when step.IsCommitLimited => "Мал файл подкачки",
        FitLevel.Gpu => "Целиком на видеокарте",
        FitLevel.Split => "Частично в ОЗУ",
        FitLevel.Cpu => "Работает на процессоре",
        FitLevel.Disk => "Частично на SSD",
        _ => "Не поместится",
    };

    private static string Explain(ContextStep step, MemoryBudget budget)
    {
        var need = Bytes.Format(step.RequiredBytes);
        return step.Level switch
        {
            FitLevel.Gpu => $"Нужно {need}, в видеопамяти доступно {Bytes.Format(budget.VramAvailable)}.",
            FitLevel.Split => $"Нужно {need}, а в видеопамяти доступно {Bytes.Format(budget.VramAvailable)}. "
                + $"На видеокарту ляжет около {step.GpuPercent}%, остальное в ОЗУ, ответы будут заметно медленнее.",
            FitLevel.Cpu => $"Нужно {need}, в ОЗУ доступно {Bytes.Format(budget.RamAvailable)}. Без видеокарты ответы медленные.",
            FitLevel.Disk => $"Нужно {need}, это больше, чем есть памяти. {Bytes.Format(step.DiskBytes)} модель будет заново читать с SSD "
                + "для каждого слова, поэтому ответ придётся ждать очень долго. Подходит для редких важных задач.",
            FitLevel.No when step.IsCommitLimited => $"Нужно {need}, но Windows выделит модели не больше {Bytes.Format(budget.CommitAvailable)}. "
                + "Это общий лимит ОЗУ и файла подкачки, модель в видеопамяти тоже его расходует. "
                + "Уменьшите окно, закройте лишние программы или увеличьте файл подкачки.",
            _ => $"Нужно {need}, а доступно всего {Bytes.Format(budget.VramAvailable + budget.RamAvailable)}. "
                + "Выберите модель меньше или более сжатый вариант.",
        };
    }

    private static List<SettingAdvice> Advise(
        ModelArchitecture architecture,
        SystemSnapshot system,
        MemoryBudget budget,
        KvCacheType kvCacheType,
        IReadOnlyList<ContextStep> steps,
        ContextStep selected,
        int recommended,
        MemoryMeasurement? measurement)
    {
        var advice = new List<SettingAdvice>
        {
            new("Окно контекста", Bytes.FormatContext(recommended), ReasonFor(recommended, architecture, selected)),
        };
        switch (selected.Level)
        {
            case FitLevel.Gpu:
                advice.Add(new("Слои на видеокарте", "все", "Модель помещается целиком"));
                break;
            case FitLevel.Split:
                advice.Add(new("Слои на видеокарте", "авто", $"Ollama сама разместит на ней около {selected.GpuPercent}%"));
                advice.Add(new("Потоки процессора", system.CpuCores.ToString(), "По числу физических ядер"));
                break;
            case FitLevel.Disk:
                advice.Add(new("Слои на видеокарте", "авто", $"Ollama сама разместит на ней около {selected.GpuPercent}%"));
                break;
            case FitLevel.Cpu:
                advice.Add(new("Потоки процессора", system.CpuCores.ToString(), "По числу физических ядер"));
                break;
        }

        var heldBack = steps.LastOrDefault(step => step.IsCommitLimited && step.RequiredBytes <= budget.VramAvailable);
        var needsPageFile = selected.IsCommitLimited ? selected : heldBack;
        if (needsPageFile != null)
        {
            advice.Add(AdvisePageFile(needsPageFile, budget));
        }

        if (kvCacheType == KvCacheType.F16 && budget.HasGpu)
        {
            var current = LargestOnGpu(architecture, budget, KvCacheType.F16, measurement);
            var compact = LargestOnGpu(architecture, budget, KvCacheType.Q8, null);
            if (compact > current)
            {
                advice.Add(new(
                    "Сжатие контекста",
                    "q8_0",
                    $"Окно на видеокарте вырастет до {Bytes.FormatContext(compact)}. Включается в настройках"));
            }
        }

        return advice;
    }

    private static SettingAdvice AdvisePageFile(ContextStep step, MemoryBudget budget)
    {
        var missing = step.RequiredBytes - budget.CommitAvailable;
        var gigabytes = (budget.PageFileMaximum + missing + PageFileMargin) / Bytes.Gibibyte;
        return new SettingAdvice(
            "Файл подкачки",
            $"до {gigabytes} ГБ",
            $"Для окна {Bytes.FormatContext(step.NumCtx)}, сейчас до {Bytes.Format(budget.PageFileMaximum)}. "
                + "Найдите в поиске Windows «Настройка представления и производительности системы», "
                + $"там «Дополнительно» → «Виртуальная память» → максимальный размер {gigabytes * 1024} МБ");
    }

    private static string ReasonFor(int recommended, ModelArchitecture architecture, ContextStep selected)
    {
        if (selected.Level == FitLevel.No)
        {
            return "Меньше нельзя, но и так модель не поместится";
        }

        if (recommended == architecture.MaxContext)
        {
            return "Это максимум модели";
        }

        return selected.Level == FitLevel.Gpu
            ? "Удобный размер для чата, файлов и агента, который помещается на видеокарту"
            : "Длиннее не стоит: модель частично в медленной памяти, и ждать придётся долго";
    }

    private static int LargestOnGpu(
        ModelArchitecture architecture,
        MemoryBudget budget,
        KvCacheType kvCacheType,
        MemoryMeasurement? measurement) =>
        StepsFor(architecture.MaxContext, 0)
            .Where(numCtx => MemoryEstimator.Estimate(architecture, numCtx, kvCacheType, measurement).TotalBytes <= budget.GpuRoom)
            .DefaultIfEmpty(0)
            .Max();

    private static List<string> Warn(SystemSnapshot system, MemoryBudget budget, ContextStep selected)
    {
        var warnings = new List<string>();
        var fitsEmptyCard = selected.RequiredBytes <= budget.VramWhenIdle;
        if (budget.HasGpu && selected.Level != FitLevel.Gpu && !selected.IsCommitLimited && fitsEmptyCard)
        {
            warnings.Add($"Другие программы заняли {Bytes.Format(budget.VramUsedByOthers)} видеопамяти. "
                + "Если закрыть их, модель поместится на видеокарту целиком.");
        }

        if (system.RamTotal > 0 && system.RamAvailable < system.RamTotal * RamPressure)
        {
            warnings.Add($"ОЗУ почти заполнена: свободно {Bytes.Format(system.RamAvailable)}. Закройте лишние программы.");
        }

        var usesCpu = selected.Level != FitLevel.Gpu && selected.Level != FitLevel.No;
        if (usesCpu && system.CpuLoad > BusyThreshold)
        {
            warnings.Add($"Процессор загружен на {system.CpuLoad:0}%, а часть модели считает он. Ответы будут ещё медленнее.");
        }

        return warnings;
    }
}
