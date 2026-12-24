namespace Spice86.Tests.Emulator.Devices;

using FluentAssertions;

using Spice86.Core.Emulator.Devices.CdRom;
using Spice86.Core.Emulator.Devices.Cmos;
using Spice86.Core.Emulator.Devices.ExternalInput;
using Spice86.Core.Emulator.Devices.Timer;
using Spice86.Core.Emulator.InterruptHandlers.Dos.Ems;
using Spice86.Core.Emulator.InterruptHandlers.Dos.Xms;
using Spice86.Core.Emulator.InterruptHandlers.Input.Mouse;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.OperatingSystem.Enums;
using Spice86.Core.Emulator.VM;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Tests.Utility;

using Xunit;

/// <summary>
/// Checks <see cref="Machine.CaptureDeviceState" /> and <see cref="Machine.RestoreDeviceState" /> on a whole
/// machine: capture, change the devices through the machine's ports, restore, compare with the capture.
/// </summary>
public sealed class MachineDeviceStateTests {
    private const ushort PrimaryPicDataPort = 0x21;
    private const ushort PitChannel0Port = 0x40;
    private const ushort PitControlPort = 0x43;
    private const byte Channel0RateGenerator = 0x34;
    private const ushort DmaChannel1PagePort = 0x83;
    private const ushort KeyboardControllerCommandPort = 0x64;
    private const byte DisableA20 = 0xDD;
    private const byte EnableA20 = 0xDF;
    private const byte QueryA20Status = 2;
    private const byte AllocateExtendedMemoryBlock = 0x09;

    // 1234h PIT ticks last 3.9 ms. The clock runs at 333333 cycles per second, so 1000 cycles last 3 ms.
    private const int CyclesBeforeTheTimerTick = 1000;

    [Fact]
    public void RestoreAfterChangesThroughPortsGivesTheCapturedDeviceState() {
        // Arrange
        using Spice86Creator creator = new("externalint");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        MachineDeviceState captured = machine.CaptureDeviceState();

        // Act
        ChangeDevicesThroughPorts(machine);
        MachineDeviceState changed = machine.CaptureDeviceState();
        machine.RestoreDeviceState(captured);

        // Assert: the controllers are equal. The timer's times follow the machine's clock, which moved on
        // between capture and restore, so the timer is compared without them.
        MachineDeviceState restored = machine.CaptureDeviceState();
        changed.Pic.Should().NotBe(captured.Pic);
        restored.Pic.Should().Be(captured.Pic);
        captured.Vga.Should().NotBeNull();
        changed.Dma.Should().NotBe(captured.Dma);
        restored.Dma.Should().Be(captured.Dma);
        WithoutTimes(changed.Pit).Should().NotBe(WithoutTimes(captured.Pit));
        WithoutTimes(restored.Pit).Should().Be(WithoutTimes(captured.Pit));
    }

    [Fact]
    public void CaptureOfOneDeviceLeavesTheOtherOutAndRestoreLeavesItAsItIs() {
        // Arrange
        using Spice86Creator creator = new("externalint");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        MachineDeviceState picOnly = machine.CaptureDeviceState(MachineDevices.Pic);
        DualPicState picBefore = machine.DualPic.CaptureState();

        // Act
        ChangeDevicesThroughPorts(machine);
        PitTimerState pitAfterChange = machine.Timer.CaptureState();
        machine.RestoreDeviceState(picOnly);

        // Assert: the controllers are back, the timer keeps the change
        picOnly.Pit.Should().BeNull();
        picOnly.Vga.Should().BeNull();
        picOnly.Dos.Should().BeNull();
        picOnly.Pic.Should().NotBeNull();
        machine.DualPic.CaptureState().Should().Be(picBefore);
        machine.Timer.CaptureState().Channel0.Should().Be(pitAfterChange.Channel0);
    }

    [Fact]
    public void CaptureOfNoDeviceHoldsNothing() {
        // Arrange
        using Spice86Creator creator = new("externalint");
        using Spice86DependencyInjection dependencyInjection = creator.Create();

        // Act
        MachineDeviceState none = dependencyInjection.Machine.CaptureDeviceState(MachineDevices.None);

        // Assert
        none.Pic.Should().BeNull();
        none.Pit.Should().BeNull();
        none.Vga.Should().BeNull();
        none.Dos.Should().BeNull();
        none.MouseDevice.Should().BeNull();
        none.MouseDriver.Should().BeNull();
        none.Dma.Should().BeNull();
        none.SoundBlaster.Should().BeNull();
        none.A20Gate.Should().BeNull();
        none.Xms.Should().BeNull();
        none.Ems.Should().BeNull();
        none.Clock.Should().BeNull();
        none.DosOpenFiles.Should().BeNull();
        none.CdRom.Should().BeNull();
    }

    [Fact]
    public void RestoreGivesBackTheDiscChangeFlagAndRefusesAMachineWithoutTheCdDrive() {
        // Arrange
        using TempFile directory = new("MachineCdRom");
        directory.CreateTextFile("DISC.TXT", "disc");
        using Spice86Creator creator = new("externalint", installInterruptVectors: true);
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        machine.Dos.DosDriveManager.MountFolderAsCdRom('D', directory.Path);
        CdRomMediaState media = machine.Dos.Mscdex.Drives[0].Drive.MediaState;
        using Spice86Creator withoutCd = new("externalint");
        using Spice86DependencyInjection withoutCdInjection = withoutCd.Create();
        Machine machineWithoutCd = withoutCdInjection.Machine;
        MachineDeviceState captured = machine.CaptureDeviceState();
        ChangeDevicesThroughPorts(machineWithoutCd);
        DualPicState picBefore = machineWithoutCd.DualPic.CaptureState();

        // Act
        bool changedAtCapture = media.ReadAndClearMediaChanged();
        bool changedAfterRead = media.MediaChanged;
        machine.RestoreDeviceState(captured);
        Action restoreWithoutTheDrive = () => machineWithoutCd.RestoreDeviceState(
            captured with { Dos = null, Xms = null, Ems = null });

        // Assert
        changedAtCapture.Should().BeTrue();
        changedAfterRead.Should().BeFalse();
        media.MediaChanged.Should().BeTrue();
        restoreWithoutTheDrive.Should().Throw<KeyNotFoundException>();
        machineWithoutCd.DualPic.CaptureState().Should().Be(picBefore);
    }

    [Fact]
    public void AFileOpenOnACdIsOpenedAgainFromTheCapturedDiscAndARefusedOneLeavesTheDiscInTheDrive() {
        // Arrange
        using TempFile directory = new("MachineCdRomOpenFile");
        string firstDisc = directory.CreateDirectory("DISC1");
        File.WriteAllText(Path.Join(firstDisc, "FILE.DAT"), "0123456789");
        using Spice86Creator creator = new("externalint", installInterruptVectors: true);
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        machine.Dos.DosDriveManager.MountFolderAsCdRom('D', firstDisc);
        ICdRomDrive drive = machine.Dos.Mscdex.Drives[0].Drive;
        ICdRomImage firstImage = drive.Image;
        using VirtualIsoImage secondImage = new(directory.CreateDirectory("DISC2"), "DISC2");
        drive.AddImage(secondImage);
        DosFileManager files = machine.Dos.FileManager;
        ushort slot = (ushort)(files.OpenFileOrDevice("D:\\FILE.DAT", FileAccessMode.ReadOnly).Value ?? 0);
        files.MoveFilePointerUsingHandle(SeekOrigin.Begin, slot, 5);
        MachineDeviceState captured = machine.CaptureDeviceState(MachineDevices.CdRom | MachineDevices.DosOpenFiles);
        DosOpenFilesState openFiles = captured.DosOpenFiles ?? throw new InvalidOperationException("No open files.");
        MachineDeviceState refused = captured with {
            DosOpenFiles = openFiles with { DiskFiles = [openFiles.DiskFiles[0] with { Position = -1 }] }
        };

        // Act
        drive.SwapToNextDisc();
        Action restoreRefused = () => machine.RestoreDeviceState(refused);

        // Assert
        restoreRefused.Should().Throw<InvalidOperationException>();
        drive.Image.Should().BeSameAs(secondImage);
        machine.RestoreDeviceState(captured);
        drive.Image.Should().BeSameAs(firstImage);
        files.OpenFiles[slot]?.Position.Should().Be(5);
    }

    [Fact]
    public void OpenFilesAreCapturedOnlyWhenAskedForAndAFileThatCannotBeOpenedLeavesTheOtherDevicesAsTheyAre() {
        // Arrange
        using TempFile directory = new("MachineOpenFiles");
        string hostPath = directory.CreateTextFile("FILE.DAT", "0123456789");
        using Spice86Creator creator = new("externalint", installInterruptVectors: true,
            cDrive: directory.Path);
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        DosFileManager files = machine.Dos.FileManager;
        ushort slot = (ushort)(files.OpenFileOrDevice("FILE.DAT", FileAccessMode.ReadOnly).Value ?? 0);
        files.MoveFilePointerUsingHandle(SeekOrigin.Begin, slot, 5);

        // Act
        MachineDeviceState withoutOpenFiles = machine.CaptureDeviceState();
        MachineDeviceState captured = machine.CaptureDeviceState(MachineDevices.All | MachineDevices.DosOpenFiles);
        files.CloseFileOrDevice(slot);
        machine.RestoreDeviceState(captured);
        long? positionAfterRestore = files.OpenFiles[slot]?.Position;
        files.CloseFileOrDevice(slot);
        File.Delete(hostPath);
        ChangeDevicesThroughPorts(machine);
        MachineDeviceState changed = machine.CaptureDeviceState(MachineDevices.Pic);
        Action restoreWithoutTheFile = () => machine.RestoreDeviceState(captured);

        // Assert
        withoutOpenFiles.DosOpenFiles.Should().BeNull();
        positionAfterRestore.Should().Be(5);
        changed.Pic.Should().NotBe(captured.Pic);
        restoreWithoutTheFile.Should().Throw<InvalidOperationException>();
        machine.CaptureDeviceState(MachineDevices.Pic).Pic.Should().Be(changed.Pic);
    }

    [Fact]
    public void RestoreBringsBackTheA20LineAndTheXmsAndEmsAllocations() {
        // Arrange
        using Spice86Creator creator = new("externalint", enableXms: true, enableEms: true);
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        ExtendedMemoryManager xms = machine.Dos.Xms ?? throw new InvalidOperationException("XMS is off.");
        ExpandedMemoryManager ems = machine.Dos.Ems ?? throw new InvalidOperationException("EMS is off.");
        bool a20AtCapture = IsA20Enabled(machine);
        MachineDeviceState captured = machine.CaptureDeviceState();

        // Act
        ushort xmsHandle = AllocateXms(machine, xms);
        ushort emsHandle = ems.AllocatePageHandle(1, 0).dx;
        machine.IoPortDispatcher.WriteByte(KeyboardControllerCommandPort, a20AtCapture ? DisableA20 : EnableA20);
        bool a20AfterChange = IsA20Enabled(machine);
        machine.RestoreDeviceState(captured);

        // Assert
        a20AfterChange.Should().NotBe(a20AtCapture);
        IsA20Enabled(machine).Should().Be(a20AtCapture);
        AllocateXms(machine, xms).Should().Be(xmsHandle);
        ems.AllocatePageHandle(1, 0).dx.Should().Be(emsHandle);
    }

    [Fact]
    public void RestoreOfAnXmsStateIntoAMachineWithoutXmsThrows() {
        // Arrange
        using Spice86Creator withXms = new("externalint", enableXms: true);
        using Spice86DependencyInjection withXmsInjection = withXms.Create();
        MachineDeviceState captured = withXmsInjection.Machine.CaptureDeviceState(MachineDevices.Xms);
        using Spice86Creator withoutXms = new("externalint");
        using Spice86DependencyInjection withoutXmsInjection = withoutXms.Create();

        // Act
        Action restore = () => withoutXmsInjection.Machine.RestoreDeviceState(captured);

        // Assert
        captured.Xms.Should().NotBeNull();
        restore.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("XMS driver", typeof(InvalidOperationException))]
    [InlineData("EMS driver", typeof(InvalidOperationException))]
    [InlineData("current drive", typeof(KeyNotFoundException))]
    [InlineData("allocation strategy", typeof(InvalidOperationException))]
    [InlineData("code page", typeof(InvalidOperationException))]
    public void RestoreOfAStateThisMachineCannotTakeLeavesTheOpenFilesAsTheyAre(string problem, Type exception) {
        // Arrange
        using TempFile directory = new("MachineOpenFilesDrivers");
        directory.CreateTextFile("FILE.DAT", "0123456789");
        using Spice86Creator withDrivers = new("externalint", enableXms: true, enableEms: true);
        using Spice86DependencyInjection withDriversInjection = withDrivers.Create();
        MachineDeviceState drivers = withDriversInjection.Machine.CaptureDeviceState(
            MachineDevices.Xms | MachineDevices.Ems);
        using Spice86Creator creator = new("externalint", installInterruptVectors: true, cDrive: directory.Path);
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        DosFileManager files = machine.Dos.FileManager;
        ushort slot = (ushort)(files.OpenFileOrDevice("FILE.DAT", FileAccessMode.ReadOnly).Value ?? 0);
        MachineDeviceState captured = machine.CaptureDeviceState(MachineDevices.Dos | MachineDevices.DosOpenFiles);
        DosState dos = captured.Dos ?? throw new InvalidOperationException("No DOS state.");
        MachineDeviceState changed = problem switch {
            "XMS driver" => captured with { Xms = drivers.Xms },
            "EMS driver" => captured with { Ems = drivers.Ems },
            "current drive" => captured with { Dos = dos with { CurrentDrive = 'Q' } },
            "allocation strategy" => captured with { Dos = dos with { AllocationStrategy = 0x3F } },
            _ => captured with { Dos = dos with { ActiveCodePage = 1 } }
        };
        files.MoveFilePointerUsingHandle(SeekOrigin.Begin, slot, 5);

        // Act
        Action restore = () => machine.RestoreDeviceState(changed);

        // Assert
        restore.Should().Throw<Exception>().Which.Should().BeOfType(exception);
        files.OpenFiles[slot].Should().NotBeNull();
        files.OpenFiles[slot]?.Position.Should().Be(5);
    }

    [Fact]
    public void RestoreOfAnInvalidDosStateLeavesTheOpenFilesAsTheyAre() {
        // Arrange
        using TempFile directory = new("MachineOpenFilesClock");
        directory.CreateTextFile("FILE.DAT", "0123456789");
        using Spice86Creator creator = new("externalint", installInterruptVectors: true, cDrive: directory.Path);
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        DosFileManager files = machine.Dos.FileManager;
        ushort slot = (ushort)(files.OpenFileOrDevice("FILE.DAT", FileAccessMode.ReadOnly).Value ?? 0);
        MachineDeviceState captured = machine.CaptureDeviceState(MachineDevices.Clock | MachineDevices.Dos | MachineDevices.DosOpenFiles);
        DosState dos = captured.Dos ?? throw new InvalidOperationException("No DOS state.");
        MachineDeviceState invalidDos = captured with {
            Dos = dos with { AllocationStrategy = 0x3F }
        };
        files.MoveFilePointerUsingHandle(SeekOrigin.Begin, slot, 5);

        // Act
        Action restore = () => machine.RestoreDeviceState(invalidDos);

        // Assert
        restore.Should().Throw<InvalidOperationException>();
        files.OpenFiles[slot]?.Position.Should().Be(5);
        files.OpenFiles[slot].Should().NotBeNull();
    }

    [Fact]
    public void RestoreOfAnInvalidDosStateThrowsAndChangesNoDevice() {
        // Arrange
        using Spice86Creator creator = new("externalint");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        bool a20AtCapture = IsA20Enabled(machine);
        MachineDeviceState captured = machine.CaptureDeviceState();
        DosState dos = captured.Dos ?? throw new InvalidOperationException("No DOS state.");
        MachineDeviceState invalidDos = captured with {
            Dos = dos with { AllocationStrategy = 0x3F }
        };
        machine.IoPortDispatcher.WriteByte(KeyboardControllerCommandPort, a20AtCapture ? DisableA20 : EnableA20);

        // Act
        Action restore = () => machine.RestoreDeviceState(invalidDos);

        // Assert
        restore.Should().Throw<InvalidOperationException>();
        IsA20Enabled(machine).Should().Be(!a20AtCapture);
    }

    [Fact]
    public void RestoreGivesTheTimeServicesTheirAnswersAfterTheCaptureAndKeepsTheTimerEventOnTime() {
        // Arrange
        using Spice86Creator creator = new("externalint",
            clockStartTime: new DateTimeOffset(1993, 6, 1, 23, 59, 59, 900, TimeSpan.Zero));
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        machine.CpuState.Cycles = 1000;
        ProgramChannel0(machine);
        MachineDeviceState captured = machine.CaptureDeviceState();
        machine.CpuState.Cycles += CyclesBeforeTheTimerTick;
        TimeAnswers answersAfterCapture = ReadTimeAnswers(machine);

        // Act: 370 ms pass, with timer ticks and midnight, then the state is restored
        machine.CpuState.Cycles += 123457;
        machine.EmulationLoopScheduler.ProcessEvents();
        TimeAnswers answersBeforeRestore = ReadTimeAnswers(machine);
        machine.RestoreDeviceState(captured);
        machine.CpuState.Cycles += CyclesBeforeTheTimerTick;
        machine.EmulationLoopScheduler.ProcessEvents();
        TimeAnswers answersAfterRestore = ReadTimeAnswers(machine);
        bool tickedBeforeItsDelay = IsIrq0Requested(machine);
        machine.CpuState.Cycles += CyclesBeforeTheTimerTick;
        machine.EmulationLoopScheduler.ProcessEvents();

        // Assert
        answersBeforeRestore.Should().NotBe(answersAfterCapture);
        answersAfterRestore.Should().Be(answersAfterCapture);
        tickedBeforeItsDelay.Should().BeFalse();
        IsIrq0Requested(machine).Should().BeTrue();
    }

    private static void ProgramChannel0(Machine machine) {
        machine.IoPortDispatcher.WriteByte(PitControlPort, Channel0RateGenerator);
        machine.IoPortDispatcher.WriteByte(PitChannel0Port, 0x34);
        machine.IoPortDispatcher.WriteByte(PitChannel0Port, 0x12);
    }

    private static bool IsIrq0Requested(Machine machine) {
        return (machine.DualPic.CaptureState().Primary.InterruptRequestRegister & 1) != 0;
    }

    /// <summary>
    /// Reads the time through INT 21h AH=2Ch, INT 1Ah AH=02h and AH=04h, and the seconds register of the RTC.
    /// </summary>
    private static TimeAnswers ReadTimeAnswers(Machine machine) {
        return new TimeAnswers(machine.Dos.DosInt21Handler.ReadTime(),
            machine.SystemClockInt1AHandler.ReadTimeFromRTC(), machine.SystemClockInt1AHandler.ReadDateFromRTC(),
            machine.RealTimeClock.ReadRegister(CmosRegisterAddresses.Seconds));
    }

    private readonly record struct TimeAnswers(
        (ushort HourMinute, ushort SecondHundredths) DosTime,
        (ushort HourMinute, ushort SecondDst, bool Failed) RtcTime,
        (ushort CenturyYear, ushort MonthDay, bool Failed) RtcDate,
        byte RtcSeconds);

    private static bool IsA20Enabled(Machine machine) {
        return machine.SystemBiosInt15Handler.ToggleA20GateOrGetStatus(QueryA20Status).a20Enabled == 1;
    }

    private static ushort AllocateXms(Machine machine, ExtendedMemoryManager xms) {
        machine.CpuState.AH = AllocateExtendedMemoryBlock;
        machine.CpuState.DX = 1;
        xms.RunMultiplex();
        machine.CpuState.AX.Should().Be(1);
        return machine.CpuState.DX;
    }

    [Fact]
    public void RestoreOfTheDosMemberGivesBackTheDosState() {
        // Arrange
        using Spice86Creator creator = new("externalint");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        MachineDeviceState dosOnly = machine.CaptureDeviceState(MachineDevices.Dos);
        ushort dtaSegment = machine.Dos.FileManager.DiskTransferAreaAddressSegment;
        ushort dtaOffset = machine.Dos.FileManager.DiskTransferAreaAddressOffset;

        // Act
        machine.Dos.FileManager.SetDiskTransferAreaAddress((ushort)(dtaSegment + 1), (ushort)(dtaOffset + 2));
        machine.RestoreDeviceState(dosOnly);

        // Assert
        dosOnly.Dos.Should().NotBeNull();
        dosOnly.Pic.Should().BeNull();
        machine.Dos.FileManager.DiskTransferAreaAddressSegment.Should().Be(dtaSegment);
        machine.Dos.FileManager.DiskTransferAreaAddressOffset.Should().Be(dtaOffset);
    }

    [Fact]
    public void RestoreGivesBackTheMousePositionAndRangesSetThroughTheDriver() {
        // Arrange
        using Spice86Creator creator = new("externalint");
        using Spice86DependencyInjection dependencyInjection = creator.Create();
        Machine machine = dependencyInjection.Machine;
        machine.MouseDriver.CurrentMaxX = 300;
        machine.MouseDriver.SetCursorPosition(150, 20);
        MachineDeviceState captured = machine.CaptureDeviceState(MachineDevices.Mouse);
        MouseStatusRecord statusAtCapture = machine.MouseDriver.CurrentMouseStatus;

        // Act
        machine.MouseDriver.Reset();
        machine.RestoreDeviceState(captured);

        // Assert
        captured.Pic.Should().BeNull();
        machine.MouseDriver.CurrentMouseStatus.Should().Be(statusAtCapture);
        machine.MouseDriver.CurrentMaxX.Should().Be(300);
    }

    private static void ChangeDevicesThroughPorts(Machine machine) {
        machine.IoPortDispatcher.WriteByte(PrimaryPicDataPort, 0xA5);
        machine.IoPortDispatcher.WriteByte(PitControlPort, Channel0RateGenerator);
        machine.IoPortDispatcher.WriteByte(PitChannel0Port, 0x34);
        machine.IoPortDispatcher.WriteByte(PitChannel0Port, 0x12);
        machine.IoPortDispatcher.WriteByte(DmaChannel1PagePort, 0x42);
    }

    /// <summary>
    /// The timer state with every time set to zero, for comparisons across a clock that moved.
    /// </summary>
    private static PitTimerState WithoutTimes(PitTimerState? state) {
        PitTimerState value = state ?? throw new InvalidOperationException("The timer state was not captured.");
        return value with {
            Channel0 = value.Channel0 with { Start = 0 },
            Channel1 = value.Channel1 with { Start = 0 },
            Channel2 = value.Channel2 with { Start = 0 },
            CapturedAtMs = 0,
            Channel0EventDelayMs = null
        };
    }
}
