using Installer.Core.Scanning;

namespace Installer.Core.Tests.Scanning;

public class MachineIndexTests
{
    static readonly List<SystemMachine> Rows = new()
    {
        new("A", "PC-1", "OEM123 | AA-AA-AA-AA-AA-01 | DISK1"),
        new("A", "PC-2", "OEM123 | BB-BB-BB-BB-BB-02 | DISK2"),   // a clone sharing the serial
        new("B", "PC-3", "S3"),                                   // serial only
        new("B", "PC-4", "| CC-CC-CC-CC-CC-04 |"),
    };

    [Theory]
    [InlineData("OEM123 | BB:BB:BB:BB:BB:02 | DISK2")]
    [InlineData("OEM123 | DD-DD-DD-DD-DD-09 | DISK9")]            // shares the serial only: a look-alike, not the same machine
    [InlineData("S3 | EE-EE-EE-EE-EE-05 | D5")]                   // fills a thinner row
    [InlineData("cc:cc:cc:cc:cc:04")]
    [InlineData("NOPE | | ")]
    public void Lookups_answer_exactly_like_a_linear_search(string ids)
    {
        var ix = new MachineIndex(Rows.ToList());
        Assert.Equal(Rows.FindIndex(m => MachineSystemCompare.Compatible(m.Ids, ids)), ix.FindCompatible(ids));
        Assert.Equal(Rows.FindIndex(m => MachineSystemCompare.SameMachine(m.Ids, ids)), ix.FindShared(ids));
    }

    [Fact]
    public void Added_and_replaced_rows_are_found()
    {
        var list = Rows.ToList();
        var ix = new MachineIndex(list);
        ix.Add(new("C", "PC-5", "S5 | FF-FF-FF-FF-FF-05 | D5"));
        Assert.Equal(4, ix.FindCompatible("S5"));
        ix.Replace(2, new("B", "PC-3", "S3 | 11-22-33-44-55-66 | D3"));
        Assert.Equal(2, ix.FindCompatible("11-22-33-44-55-66"));
        Assert.Equal(5, list.Count);
    }
}
