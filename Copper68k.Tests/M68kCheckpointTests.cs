namespace Copper68k.Tests;

public sealed class M68kCheckpointTests
{
    private static Copper68kTestBus Program()
    {
        var bus = new Copper68kTestBus(65536);
        bus.WriteWords(0x1000, 0x7003, 0x7201, 0x5281, 0x5380, 0x66fa, 0x4e71, 0x60fe);
        bus.WriteWords(0x1100, 0x7409, 0x4e73);
        bus.WriteLong(0x68, 0x1100);
        return bus;
    }

    [Theory]
    [InlineData(M68kCpuModel.M68000)]
    [InlineData(M68kCpuModel.M68010)]
    [InlineData(M68kCpuModel.M68EC020)]
    [InlineData(M68kCpuModel.M68020)]
    [InlineData(M68kCpuModel.M68030)]
    [InlineData(M68kCpuModel.M68040)]
    [InlineData(M68kCpuModel.M68060)]
    public void FreshProcessorResumesAtTheSameCycleWithTheSamePipeline(M68kCpuModel model)
    {
        var originalBus = Program();
        using var original = M68kCoreFactory.Default.Create(model, originalBus);
        original.Reset(0x1000, 0xff00);
        original.State.StatusRegister = 0x2000;
        for (var i = 0; i < 6; i++) original.ExecuteInstruction();
        var image = M68kCheckpoint.Capture(original);
        Assert.Equal(image, M68kCheckpoint.Capture(original));
        var targetBus = Program();
        using var target = M68kCoreFactory.Default.Create(model, targetBus);
        target.Reset(0x1100, 0x8000);
        M68kCheckpoint.Restore(target, image);
        Assert.Equal(image, M68kCheckpoint.Capture(target));
        for (var step = 0; step < 32; step++)
        {
            if (step == 4)
            {
                original.RequestInterrupt(2, 0x68);
                target.RequestInterrupt(2, 0x68);
            }
            Assert.Equal(original.ExecuteInstruction(), target.ExecuteInstruction());
            Assert.Equal(original.State.ProgramCounter, target.State.ProgramCounter);
            Assert.Equal(original.State.Cycles, target.State.Cycles);
            Assert.Equal(original.State.NativeCycles, target.State.NativeCycles);
            Assert.Equal(original.State.D, target.State.D);
            Assert.Equal(original.State.A, target.State.A);
            Assert.Equal(original.State.StatusRegister, target.State.StatusRegister);
        }
        Assert.Equal(originalBus.Memory, targetBus.Memory);
        Assert.Equal(M68kCheckpoint.Capture(original), M68kCheckpoint.Capture(target));
    }

    [Theory]
    [InlineData(M68kCpuModel.M68EC020, true, false)]
    [InlineData(M68kCpuModel.M68020, true, true)]
    [InlineData(M68kCpuModel.M68030, false, true)]
    public void CacheControlSurvivesTransferToAColdProcessor(M68kCpuModel model, bool enabled, bool frozen)
    {
        using var original = M68kCoreFactory.Default.Create(model, Program());
        original.Reset(0x1000, 0xff00);
        var timing = Assert.IsAssignableFrom<M68kAdvancedTimingInterpreter>(original).Timing;
        timing.InstructionCache.ApplyControl(enabled, frozen, false, false, 0);
        timing.DataCache?.ApplyControl(!enabled, !frozen, false, false, 0);
        using var restored = M68kCoreFactory.Default.Create(model, Program());
        restored.Reset(0x1000, 0xff00);
        M68kCheckpoint.Restore(restored, M68kCheckpoint.Capture(original));
        var target = Assert.IsAssignableFrom<M68kAdvancedTimingInterpreter>(restored).Timing;
        Assert.Equal(enabled, target.InstructionCache.Enabled);
        Assert.Equal(frozen, target.InstructionCache.Frozen);
        Assert.Equal(timing.DataCache?.Enabled, target.DataCache?.Enabled);
        Assert.Equal(timing.DataCache?.Frozen, target.DataCache?.Frozen);
        for (var i = 0; i < 20; i++)
        {
            original.ExecuteInstruction();
            restored.ExecuteInstruction();
            Assert.Equal(original.State.Cycles, restored.State.Cycles);
        }
    }

    [Fact]
    public void PrefetchedInstructionSurvivesAChangeToBackingMemory()
    {
        var bus = Program();
        using var original = M68kCoreFactory.Default.Create(M68kCpuModel.M68000, bus);
        original.Reset(0x1000, 0xff00);
        original.ExecuteInstruction();
        var image = M68kCheckpoint.Capture(original);
        bus.WriteWord(0x1002, 0x7207);
        using var restored = M68kCoreFactory.Default.Create(M68kCpuModel.M68000, bus);
        restored.Reset(0x1002, 0xff00);
        M68kCheckpoint.Restore(restored, image);
        original.ExecuteInstruction();
        restored.ExecuteInstruction();
        Assert.Equal(1u, original.State.D[1]);
        Assert.Equal(original.State.D[1], restored.State.D[1]);
    }

    [Fact]
    public void InvalidImagesPreserveTheLiveProcessor()
    {
        using var original = M68kCoreFactory.Default.Create(M68kCpuModel.M68000, Program());
        using var different = M68kCoreFactory.Default.Create(M68kCpuModel.M68020, Program());
        original.Reset(0x1000, 0xff00);
        original.ExecuteInstruction();
        var saved = M68kCheckpoint.Capture(original);
        var broken = saved.ToArray();
        broken[100] ^= 0x40;
        Assert.Throws<InvalidDataException>(() => M68kCheckpoint.Restore(original, broken));
        Assert.Throws<InvalidDataException>(() => M68kCheckpoint.Restore(original, saved.AsSpan(0, 14)));
        Assert.Throws<InvalidDataException>(() => M68kCheckpoint.Restore(original, M68kCheckpoint.Capture(different)));
        Assert.Equal(saved, M68kCheckpoint.Capture(original));
    }
}
