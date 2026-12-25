using Slop.Core.Common;
using Slop.Core.Fit;
using Slop.Core.Hardware;

namespace Slop.Core.Tests;

[TestClass]
public class FitAdvisorTests
{
    [TestMethod]
    public void Evaluate_SmallModelOnLargeCard_RecommendsComfortableWindowOnGpu()
    {
        var report = Evaluate(weightsGib: 2, vramGib: 16, ramGib: 32);

        Assert.AreEqual(FitLevel.Gpu, report.Level);
        Assert.AreEqual(32768, report.RecommendedContext);
        Assert.AreEqual(100, report.GpuPercent);
    }

    [TestMethod]
    public void Evaluate_ModelLargerThanCard_IsSplitWithShortWindow()
    {
        var report = Evaluate(weightsGib: 14, vramGib: 8, ramGib: 32);

        Assert.AreEqual(FitLevel.Split, report.Level);
        Assert.AreEqual(8192, report.RecommendedContext);
        Assert.IsInRange(30, 60, report.GpuPercent);
    }

    [TestMethod]
    public void Evaluate_PageFileTooSmall_ChoosesWindowThatWindowsAllows()
    {
        var report = Evaluate(weightsGib: 9, vramGib: 16, ramGib: 32, commitGib: 13);

        Assert.AreEqual(FitLevel.Gpu, report.Level);
        Assert.IsLessThanOrEqualTo(report.Budget.CommitAvailable, report.RequiredBytes);
        Assert.IsTrue(report.Settings.Any(advice => advice.Name == "Файл подкачки"));
    }

    [TestMethod]
    public void Evaluate_RequestedWindowAbovePageFile_IsRefusedWithReason()
    {
        var report = Evaluate(weightsGib: 9, vramGib: 16, ramGib: 32, commitGib: 11, requestedContext: 32768);

        Assert.AreEqual(FitLevel.No, report.Level);
        Assert.IsTrue(report.IsCommitLimited);
        Assert.Contains("файл подкачки", report.Explanation);
    }

    [TestMethod]
    [DataRow(@"c:\pagefile.sys 10000 15000", 15000)]
    [DataRow(@"?:\pagefile.sys", 96 * 1024)]
    [DataRow(@"D:\pagefile.sys 0 0", 96 * 1024)]
    public void PageFile_Entry_GivesLargestSize(string entry, int expectedMebibytes)
    {
        var maximum = PageFile.MaximumOf(entry, 32 * Bytes.Gibibyte, 1000 * Bytes.Gibibyte);

        Assert.AreEqual(expectedMebibytes * Bytes.Mebibyte, maximum);
    }

    [TestMethod]
    public void Evaluate_WithoutCard_UsesProcessor()
    {
        var report = Evaluate(weightsGib: 4, vramGib: 0, ramGib: 16);

        Assert.AreEqual(FitLevel.Cpu, report.Level);
        Assert.AreEqual(8192, report.RecommendedContext);
    }

    [TestMethod]
    public void Evaluate_ModelLargerThanAllMemory_DoesNotFit()
    {
        var report = Evaluate(weightsGib: 60, vramGib: 16, ramGib: 16);

        Assert.AreEqual(FitLevel.No, report.Level);
        Assert.IsEmpty(report.Profiles);
    }

    [TestMethod]
    public void Evaluate_MemoryTakenByOtherPrograms_WarnsThatCardWouldFitWhenFree()
    {
        var report = Evaluate(weightsGib: 9, vramGib: 16, ramGib: 32, vramUsedGib: 10);

        Assert.AreEqual(FitLevel.Split, report.Level);
        Assert.Contains("Другие программы", report.Warnings[0]);
    }

    [TestMethod]
    public void Evaluate_TightCard_SuggestsCompactCache()
    {
        var report = Evaluate(weightsGib: 9, vramGib: 12, ramGib: 32);

        Assert.IsTrue(report.Settings.Any(advice => advice.Value == "q8_0"));
    }

    [TestMethod]
    public void Evaluate_RequestedWindow_IsAddedToSteps()
    {
        var report = Evaluate(weightsGib: 2, vramGib: 16, ramGib: 32, requestedContext: 20000);

        Assert.AreEqual(20000, report.NumCtx);
        Assert.IsTrue(report.Steps.Any(step => step.NumCtx == 20000));
    }

    [TestMethod]
    public void Evaluate_RequestedWindowAboveModelLimit_IsReducedToLimit()
    {
        var report = Evaluate(weightsGib: 2, vramGib: 16, ramGib: 32, requestedContext: 500_000);

        Assert.AreEqual(131072, report.NumCtx);
    }

    [TestMethod]
    public void Evaluate_ModelLargerThanAllMemory_WorksOnlyFromDisk()
    {
        var usual = Evaluate(weightsGib: 40, vramGib: 8, ramGib: 32);
        Assert.AreEqual(FitLevel.No, usual.Level);
        Assert.IsTrue(usual.NeedsDisk);

        var report = Evaluate(weightsGib: 40, vramGib: 8, ramGib: 32, commitGib: 20, readsFromDisk: true);

        Assert.AreEqual(FitLevel.Disk, report.Level);
        Assert.IsGreaterThan(0, report.Steps[0].DiskBytes);
    }

    [TestMethod]
    public void Evaluate_ReadingFromDisk_NeedsLessCommit()
    {
        Assert.IsTrue(Evaluate(weightsGib: 14, vramGib: 8, ramGib: 32, commitGib: 14).IsCommitLimited);

        var report = Evaluate(weightsGib: 14, vramGib: 8, ramGib: 32, commitGib: 14, readsFromDisk: true);

        Assert.AreEqual(FitLevel.Split, report.Level);
        Assert.AreEqual(0, report.Steps[0].DiskBytes);
    }

    [TestMethod]
    public void Budget_MemoryOfLoadedModel_IsCountedAsAvailable()
    {
        var system = CreateSystem(vramGib: 16, ramGib: 32, vramUsedGib: 10);

        var budget = MemoryBudget.From(system, loadedVram: 9 * Bytes.Gibibyte, loadedRam: 0);

        Assert.AreEqual(1 * Bytes.Gibibyte, budget.VramUsedByOthers);
        Assert.IsGreaterThan(14 * Bytes.Gibibyte, budget.VramAvailable);
    }

    private static FitReport Evaluate(int weightsGib, int vramGib, int ramGib, int vramUsedGib = 0, int requestedContext = 0, int commitGib = 100, bool readsFromDisk = false)
    {
        var system = CreateSystem(vramGib, ramGib, vramUsedGib) with { CommitAvailable = commitGib * Bytes.Gibibyte };
        var architecture = new ModelArchitecture
        {
            WeightsBytes = weightsGib * Bytes.Gibibyte,
            MaxContext = 131072,
            LayerCount = 32,
            Layers = Enumerable.Repeat(new LayerCache(2048, LayerCache.WholeContext), 32).ToArray(),
        };
        return FitAdvisor.Evaluate(architecture, system, MemoryBudget.From(system, 0, 0), KvCacheType.F16, requestedContext, null, readsFromDisk);
    }

    private static SystemSnapshot CreateSystem(int vramGib, int ramGib, int vramUsedGib) => new()
    {
        CpuCores = 6,
        RamTotal = ramGib * Bytes.Gibibyte,
        RamAvailable = ramGib * Bytes.Gibibyte * 3 / 4,
        Gpus = vramGib == 0 ? [] : [new GpuSnapshot("GPU", vramGib * Bytes.Gibibyte, vramUsedGib * Bytes.Gibibyte, 0, 0)],
    };
}
