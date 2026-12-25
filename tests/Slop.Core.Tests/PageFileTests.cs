using Slop.Core.Common;
using Slop.Core.Hardware;

namespace Slop.Core.Tests;

[TestClass]
public class PageFileTests
{
    [TestMethod]
    [DataRow(@"C:\pagefile.sys 10000 15000", 15000)]
    [DataRow(@"?:\pagefile.sys", 65536)]
    [DataRow(@"C:\pagefile.sys 0 0", 65536)]
    public void MaximumOf_UsesWrittenSizeOrRuleOfWindows(string entry, int megabytes) =>
        Assert.AreEqual(megabytes * Bytes.Mebibyte, PageFile.MaximumOf(entry, 32 * Bytes.Gibibyte, 512 * Bytes.Gibibyte));
}
