using Copper68k;

namespace Copper68k.Tests.Synthetic;

public sealed class Ec020PostedWriteTests
{
    [Theory]
    [InlineData(0x14C1, 1, 4)]
    [InlineData(0x14C1, 1, 12)]
    [InlineData(0x34C1, 2, 12)]
    [InlineData(0x24C1, 4, 12)]
    public void CachedStoresCannotRunMoreThanOneTransferAheadOfRetirement(
        ushort opcode, int width, int transferCycles)
    {
        var bus = new StoreBus(transferCycles);
        bus.Initialize(0x1000, 0x7C094E7B, 4); // Enable and clear I-cache via D6.
        bus.Initialize(0x1004, 0x6002, 2);
        bus.Initialize(0x1006, opcode, 2); // MOVE.B/W/L D1,(A2)+ twice
        bus.Initialize(0x1008, opcode, 2);
        bus.Initialize(0x100A, 0x51C8FFFA, 4); // DBF D0,$1006
        using var cpu = M68kCoreFactory.Default.CreateA1200Ec020(bus);
        cpu.Reset(0x1000, 0x8000);
        cpu.State.A[2] = 0x20000;
        cpu.State.D[0] = 60000;
        cpu.State.D[1] = 0x73737373;

        // A host executes to a field deadline using the CPU clock. Even a
        // continuously cached loop must not issue a second field of stores.
        const long deadline = 142102;
        var sawPostedWrite = false;
        while (cpu.State.Cycles < deadline)
        {
            var previousCompletion = bus.LastCompletion;
            var writes = bus.Writes;
            cpu.ExecuteInstruction();
            if (bus.Writes != writes)
                Assert.True(cpu.State.Cycles >= previousCompletion);
            sawPostedWrite |= bus.LastCompletion > cpu.State.Cycles;
            Assert.True(bus.LastCompletion <= cpu.State.Cycles + transferCycles);
        }

        Assert.True(bus.LastCompletion < 2 * deadline);
        Assert.True(bus.Writes > 0);
        Assert.Equal(0x20000u + (uint)(bus.Writes * width), cpu.State.A[2]);
        Assert.True(sawPostedWrite);
        // After warming the cache a second byte store can retire at the
        // preceding completion, without adding its internal work again.
        if (width == 1)
        {
            for (var i = 0; i < 2 && cpu.State.ProgramCounter != 0x1006; i++)
                cpu.ExecuteInstruction();
            Assert.Equal(0x1006u, cpu.State.ProgramCounter);
            cpu.ExecuteInstruction();
            var firstCompletion = bus.LastCompletion;
            cpu.ExecuteInstruction();
            Assert.Equal(2 * firstCompletion, cpu.State.NativeCycles);
            Assert.Equal(firstCompletion + transferCycles, bus.LastCompletion);
        }
    }

    private sealed class StoreBus(int duration) : SparseRecordingBus, IM68kBus
    {
        public long LastCompletion { get; private set; }
        public int Writes { get; private set; }

        private void Store(uint address, uint value, int width, ref long cycle)
        {
            Assert.True(cycle >= LastCompletion);
            Assert.Equal(0x20000u + (uint)(Writes * width), address);
            Initialize(address, value, width);
            Writes++;
            cycle += duration;
            LastCompletion = cycle;
        }

        void IM68kBus.WriteByte(uint address, byte value, ref long cycle, M68kBusAccessKind kind)
            => Store(address, value, 1, ref cycle);
        void IM68kBus.WriteWord(uint address, ushort value, ref long cycle, M68kBusAccessKind kind)
            => Store(address, value, 2, ref cycle);
        void IM68kBus.WriteLong(uint address, uint value, ref long cycle, M68kBusAccessKind kind)
            => Store(address, value, 4, ref cycle);
    }
}
