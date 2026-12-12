using Copper68k;

namespace Copper68k.Tests.Synthetic;

public sealed class Ec020WordReadTimingTests
{
    [Theory]
    [InlineData(0xB45C)]
    [InlineData(0xB454)]
    [InlineData(0x381C)]
    [InlineData(0x3814)]
    public void CachedWordReadIncludesBlockingTransferAndRetainsWaitStates(ushort opcode)
    {
        var baseline = Measure(0);
        Assert.Equal(3, baseline);
        Assert.Equal(baseline, Measure(2));
        Assert.Equal(9, Measure(9));

        int Measure(int wait)
        {
            var bus = new TimedBus(wait);
            bus.Initialize(0x1000, 0x7C094E7B, 4); // Enable and clear I-cache via D6.
            bus.Initialize(0x1004, 0x6002, 2);
            bus.Initialize(0x1006, opcode, 2);
            bus.Initialize(0x1008, 0x51C8FFFC, 4); // DBF D0,$1006
            using var cpu = M68kCoreFactory.Default.CreateA1200Ec020(bus);
            cpu.Reset(0x1000, 0x8000);
            cpu.State.A[4] = 0x2000;
            cpu.State.D[0] = 10;
            for (var i = 0; i < 6; i++) cpu.ExecuteInstruction();
            Assert.Equal(0x1006u, cpu.State.ProgramCounter);
            bus.Accesses.Clear();
            var cycles = cpu.ExecuteInstruction();
            var read = Assert.Single(bus.Accesses);
            Assert.Equal(M68kBusAccessKind.CpuDataRead, read.Kind);
            Assert.Equal(2, read.Width);
            Assert.Equal((opcode & 8) != 0 ? 0x2004u : 0x2000u, read.Address);
            return cycles;
        }
    }

    private sealed class TimedBus(int wait) : SparseRecordingBus, IM68kBus
    {
        ushort IM68kBus.ReadWord(uint address, ref long cycle, M68kBusAccessKind kind)
        {
            cycle += wait;
            return ReadWord(address, ref cycle, kind);
        }
    }
}
