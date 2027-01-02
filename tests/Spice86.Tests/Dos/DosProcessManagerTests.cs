namespace Spice86.Tests.Dos;

using FluentAssertions;

using NSubstitute;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Devices.Sound;
using Spice86.Core.Emulator.Devices.Video;
using Spice86.Core.Emulator.InterruptHandlers.Mscdex;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.Memory.Indexable;
using Spice86.Core.Emulator.Memory.Mmu;
using Spice86.Core.Emulator.InterruptHandlers.Bios.Structures;
using Spice86.Core.Emulator.InterruptHandlers.VGA;
using Spice86.Core.Emulator.LoadableFile;
using Spice86.Core.Emulator.LoadableFile.Dos;
using Spice86.Core.Emulator.Memory.ReaderWriter;
using Spice86.Core.Emulator.OperatingSystem;
using Spice86.Core.Emulator.OperatingSystem.Batch;
using Spice86.Core.Emulator.OperatingSystem.Devices;
using Spice86.Core.Emulator.OperatingSystem.Enums;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Core.Emulator.ReverseEngineer;
using Spice86.Core.Emulator.IOPorts;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Emulator.Storage.CdRom;
using Spice86.Shared.Interfaces;
using Spice86.Shared.Utils;
using Spice86.Tests.Utility;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

using Xunit;

public class DosProcessManagerTests {
    private const ushort AdditionalEnvironmentStringsCount = 1;
    private const string ResourceDirectory = "DosProcessManagerTests";

    [Fact]
    public void CreateRootCommandComPsp_MatchesFreeDosLayout() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        DosProgramSegmentPrefix rootPsp = GetRootPsp(context);
        rootPsp.CurrentSize.Should().Be(
            (ushort)(DosProcessManager.CommandComSegment + DosProgramSegmentPrefix.PspSizeInParagraphs));
        rootPsp.EnvironmentTableSegment.Should().Be((ushort)(DosProcessManager.CommandComSegment + 8));

        EnvironmentBlockInfo environment = ReadEnvironmentBlockInfo(context.Memory, rootPsp.EnvironmentTableSegment);
        environment.AdditionalStringCount.Should().Be(AdditionalEnvironmentStringsCount);
        environment.ProgramPath.Should().Be(@"C:\COMMAND.COM");
    }

    [Fact]
    public void CreateRootCommandComPsp_UsesSharedFilesLimit() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        DosProgramSegmentPrefix rootPsp = GetRootPsp(context);
        rootPsp.MaximumOpenFiles.Should().Be(DosFileManager.MaxOpenFilesPerProcess);
    }

    [Fact]
    public void LoadComChildPsp_ShouldClearUninitializedFields() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        DosProgramSegmentPrefix rootPsp = GetRootPsp(context);
        rootPsp.NNFlags = 0xABCD;

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "load_child.com", "nop_sled_ret_1.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        DosExecResult result = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadOnly,
            environmentSegment: 0);

        result.Success.Should().BeTrue();
        ushort childSegment = result.InitialCS;
        DosProgramSegmentPrefix childPsp = new(context.Memory, MemoryUtils.ToPhysicalAddress(childSegment, 0));
        childPsp.NNFlags.Should().Be(0);
    }

    [Fact]
    public void ExecLoadOnly_DoesNotAlterParentStackPointer() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        DosProgramSegmentPrefix rootPsp = GetRootPsp(context);
        rootPsp.StackPointer = new SegmentedAddress(0x1234, 0x5678);

        context.State.SS = 0x3000;
        context.State.SP = 0x00FE;

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_1.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        DosExecResult result = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadOnly,
            environmentSegment: 0);

        result.Success.Should().BeTrue();
        rootPsp.StackPointer.Should().Be(new SegmentedAddress(0x1234, 0x5678));
    }

    [Fact]
    public void TerminateProcess_RestoresParentStackPointer() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_1.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();
        DosExecResult parentExec = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadAndExecute,
            environmentSegment: 0);

        parentExec.Success.Should().BeTrue();
        ushort parentSegment = context.CurrentPspSegment;

        // Shrink parent's memory to PSP + small code, freeing space for child
        const ushort parentMinimumSize = DosProgramSegmentPrefix.PspSizeInParagraphs + 0x10;
        DosErrorCode shrinkResult = context.MemoryManager.TryModifyBlock(
            parentSegment,
            parentMinimumSize,
            out DosMemoryControlBlock _);
        shrinkResult.Should().Be(DosErrorCode.NoError, "parent must shrink memory before loading child");

        context.State.SS = 0xFFFD;
        context.State.SP = 0xFFFE;

        parameterBlock = CreateParameterBlock();

        DosExecResult childExec = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadAndExecute,
            environmentSegment: 0);

        childExec.Success.Should().BeTrue();

        context.State.SS = 0x3333;
        context.State.SP = 0x0100;

        context.ProcessManager.TerminateProcess(0, DosTerminationType.Normal);

        context.CurrentPspSegment.Should().Be(parentSegment);
        context.State.SS.Should().Be(0xFFFD);
        // SP is restored to the exact value it had before the EXEC call.
        // Spice86's CfgCpu has no GP register frame (unlike FreeDOS's PUSH$ALL),
        // so no IregsFrameSize subtraction is applied.
        context.State.SP.Should().Be(0xFFFE);
    }

    [Fact]
    public void TerminateProcess_TsrFreesEnvironmentBlock() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_200.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadAndExecute,
            environmentSegment: 0);

        execResult.Success.Should().BeTrue();

        ushort tsrSegment = context.CurrentPspSegment;
        DosProgramSegmentPrefix tsrPsp = new(context.Memory, MemoryUtils.ToPhysicalAddress(tsrSegment, 0));

        ushort environmentSegment = tsrPsp.EnvironmentTableSegment;
        environmentSegment.Should().NotBe(0);

        DosMemoryControlBlock environmentBlock = new(context.Memory, MemoryUtils.ToPhysicalAddress((ushort)(environmentSegment - 1), 0));
        environmentBlock.IsFree.Should().BeFalse();

        DosMemoryControlBlock residentBlock = new(context.Memory, MemoryUtils.ToPhysicalAddress((ushort)(tsrSegment - 1), 0));
        ushort requestedResidentSize = (ushort)(residentBlock.Size - 4);
        requestedResidentSize.Should().BeGreaterThan(DosProgramSegmentPrefix.PspSizeInParagraphs);

        DosErrorCode resizeResult = context.MemoryManager.TryModifyBlock(tsrSegment, requestedResidentSize, out DosMemoryControlBlock resizedBlock);
        resizeResult.Should().Be(DosErrorCode.NoError);
        resizedBlock.Size.Should().Be(requestedResidentSize);

        context.ProcessManager.TerminateProcess(0, DosTerminationType.TSR);

        environmentBlock = new(context.Memory, MemoryUtils.ToPhysicalAddress((ushort)(environmentSegment - 1), 0));
        environmentBlock.IsFree.Should().BeTrue("TSR termination should free the child environment block");
    }

    [Fact]
    public void TerminateProcess_TsrRetainsResidentBlockMetadata() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_200.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadAndExecute,
            environmentSegment: 0);

        execResult.Success.Should().BeTrue();

        ushort tsrSegment = context.CurrentPspSegment;

        ushort paragraphsToKeep = DosProgramSegmentPrefix.PspSizeInParagraphs + 0x10;
        DosErrorCode resizeResult = context.MemoryManager.TryModifyBlock(
            tsrSegment,
            paragraphsToKeep,
            out DosMemoryControlBlock resizedBlock);

        resizeResult.Should().Be(DosErrorCode.NoError);
        context.ProcessManager.TrackResidentBlock(resizedBlock);

        context.ProcessManager.TerminateProcess(0x00, DosTerminationType.TSR);

        DosMemoryControlBlock residentBlock = new(context.Memory, MemoryUtils.ToPhysicalAddress((ushort)(tsrSegment - 1), 0));
        residentBlock.Size.Should().Be(paragraphsToKeep);
        residentBlock.PspSegment.Should().Be(tsrSegment);
        residentBlock.Owner.Should().Be(resizedBlock.Owner);
    }

    [Fact]
    public void LoadAndExecute_Com_ClonesEnvironmentWithinDosLimits() {
        // The parent environment block holds MaximumEnvironmentScanLength bytes, so the context
        // starts below 1 MB: with the default entry point the block would sit at the top of
        // memory and the A20-off wrap would alias its tail over the swappable data area.
        DosProcessManagerTestContext context = CreateContext(programEntryPointSegment: 0x8000);
        context.ProcessManager.CreateRootCommandComPsp();

        DosProgramSegmentPrefix rootPsp = GetRootPsp(context);

        byte[] largeEnvironment = BuildLargeEnvironmentBytes(DosProcessManager.MaximumEnvironmentScanLength - 2);
        ushort paragraphsNeeded = (ushort)Math.Max(1, (largeEnvironment.Length + 15) / 16);
        DosMemoryControlBlock? parentEnvBlock = context.MemoryManager.AllocateMemoryBlock(paragraphsNeeded);
        parentEnvBlock.Should().NotBeNull();

        DosMemoryControlBlock envBlock = parentEnvBlock ?? throw new InvalidOperationException("Unable to allocate parent environment block.");

        context.Memory.LoadData(MemoryUtils.ToPhysicalAddress(envBlock.DataBlockSegment, 0), largeEnvironment);
        rootPsp.EnvironmentTableSegment = envBlock.DataBlockSegment;

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_1.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();
        string expectedDosFileName = comFilePath.Substring(comFilePath.LastIndexOf('\\') + 1).ToUpperInvariant();

        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadAndExecute,
            environmentSegment: 0);

        execResult.Success.Should().BeTrue();

        ushort childSegment = context.CurrentPspSegment;
        DosProgramSegmentPrefix childPsp = new(context.Memory, MemoryUtils.ToPhysicalAddress(childSegment, 0));

        byte[] firstEntry = context.Memory.ReadRam(11, MemoryUtils.ToPhysicalAddress(childPsp.EnvironmentTableSegment, 0));
        Encoding.ASCII.GetString(firstEntry).Should().Be("VAR0=VALUE0");

        EnvironmentBlockInfo environmentInfo = ReadEnvironmentBlockInfo(context.Memory, childPsp.EnvironmentTableSegment);
        environmentInfo.TotalLength.Should().Be(largeEnvironment.Length + 2 + environmentInfo.ProgramPath.Length + 1);
        environmentInfo.AdditionalStringCount.Should().Be(AdditionalEnvironmentStringsCount);
        environmentInfo.ProgramPath.Should().EndWith(expectedDosFileName);
    }

    [Fact]
    public void LoadAndExecute_Com_ChildEnvironmentProgramPathKeepsExecutableDirectory() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string hostPath = CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_1.com");
        context.ZDrive.AddFile(@"SUB\PROGRAM.COM", File.ReadAllBytes(hostPath));

        DosExecParameterBlock parameterBlock = CreateParameterBlock();
        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            @"Z:\SUB\PROGRAM.COM",
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadOnly,
            environmentSegment: 0);

        execResult.Success.Should().BeTrue();
        DosProgramSegmentPrefix childPsp = new(context.Memory, MemoryUtils.ToPhysicalAddress(execResult.InitialCS, 0));
        EnvironmentBlockInfo environment = ReadEnvironmentBlockInfo(context.Memory, childPsp.EnvironmentTableSegment);
        environment.ProgramPath.Should().Be(@"Z:\SUB\PROGRAM.COM");
    }

    [Fact]
    public void LoadAndExecute_Com_ExplicitEnvironmentWithLateTerminatorKeepsSuppliedVariables() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        byte[] environment = BuildLargeEnvironmentBytes(DosProcessManager.MaximumEnvironmentScanLength - 2);
        ushort paragraphsNeeded = (ushort)Math.Max(1, (environment.Length + 15) / 16);
        DosMemoryControlBlock suppliedEnvBlock = context.MemoryManager.AllocateMemoryBlock(paragraphsNeeded)
            ?? throw new InvalidOperationException("Unable to allocate the supplied environment block.");
        context.Memory.LoadData(MemoryUtils.ToPhysicalAddress(suppliedEnvBlock.DataBlockSegment, 0), environment);

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_1.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        // Act
        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadOnly,
            environmentSegment: suppliedEnvBlock.DataBlockSegment);

        // Assert
        execResult.Success.Should().BeTrue();
        DosProgramSegmentPrefix childPsp = new(context.Memory, MemoryUtils.ToPhysicalAddress(execResult.InitialCS, 0));
        childPsp.EnvironmentTableSegment.Should().NotBe(suppliedEnvBlock.DataBlockSegment);

        byte[] firstEntry = context.Memory.ReadRam(11, MemoryUtils.ToPhysicalAddress(childPsp.EnvironmentTableSegment, 0));
        Encoding.ASCII.GetString(firstEntry).Should().Be("VAR0=VALUE0");

        EnvironmentBlockInfo environmentInfo = ReadEnvironmentBlockInfo(context.Memory, childPsp.EnvironmentTableSegment);
        environmentInfo.TotalLength.Should().Be(environment.Length + 2 + environmentInfo.ProgramPath.Length + 1);
        environmentInfo.ProgramPath.Should().EndWith("PROGRAM.COM");
    }

    [Fact]
    public void LoadAndExecute_Com_ExplicitEnvironmentWithoutTerminatorFailsTheExec() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        byte[] environment = new byte[DosProcessManager.MaximumEnvironmentScanLength];
        Array.Fill(environment, (byte)'A');
        ushort paragraphsNeeded = (ushort)Math.Max(1, (environment.Length + 15) / 16);
        DosMemoryControlBlock suppliedEnvBlock = context.MemoryManager.AllocateMemoryBlock(paragraphsNeeded)
            ?? throw new InvalidOperationException("Unable to allocate the supplied environment block.");
        context.Memory.LoadData(MemoryUtils.ToPhysicalAddress(suppliedEnvBlock.DataBlockSegment, 0), environment);

        using TempFile tempFile = new("DosProcessManagerTests");
        string comFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.com", "nop_sled_ret_1.com"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        // Act
        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadOnly,
            environmentSegment: suppliedEnvBlock.DataBlockSegment);

        // Assert
        execResult.Success.Should().BeFalse();
        context.Registry.Images.Should().BeEmpty();
    }

    [Fact]
    public void LoadAndExecuteExe_SetsRegistersPerDosContract() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        context.State.DX = 0xFFFF;
        context.State.CX = 0x0000;
        context.State.BP = 0x0000;
        context.State.DI = 0xFFFF;

        using TempFile tempFile = new("DosProcessManagerTests");
        string exeFilePath = AddFileToZDrive(context, CreateFileFromResource(tempFile, "program.exe", "exe_image_0_ffff.bin"));
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            exeFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadAndExecute,
            environmentSegment: 0);

        execResult.Success.Should().BeTrue();

        ushort childPspSegment = context.CurrentPspSegment;

        context.State.DX.Should().Be(childPspSegment);
        context.State.CX.Should().Be(0x00FF);
        context.State.BP.Should().Be(0x091E);
        context.State.DI.Should().Be(0x0000);
    }

    [Fact]
    public void LoadOverlay_AppliesRelocationFactorToRelocationEntries() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        const ushort relocationTargetOffset = 0;
        const ushort relocationInitialValue = 0x0042;

        using TempFile tempFile = new("DosProcessManagerTests");
        string overlayHostPath =
            CreateFileFromResource(tempFile, "overlay.exe", "overlay_exe_image_with_relocation.bin");
        string overlayDosPath = AddFileToZDrive(context, overlayHostPath);

        const ushort loadSegment = 0x4000;
        const ushort relocationFactor = 0x1234;

        DosExecResult execResult = context.ProcessManager.LoadOverlay(
            overlayDosPath,
            loadSegment,
            relocationFactor);

        execResult.Success.Should().BeTrue();

        uint relocatedWordAddress = MemoryUtils.ToPhysicalAddress(loadSegment, relocationTargetOffset);
        ushort relocatedWord = context.Memory.UInt16[relocatedWordAddress];
        relocatedWord.Should().Be((ushort)(relocationInitialValue + relocationFactor));
        relocatedWord.Should().NotBe((ushort)(relocationInitialValue + loadSegment));
    }

    [Fact]
    public void LoadAndExecuteExe_WithSixHundredFortyKilobyteRequirement_Succeeds() {
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        // 640 KB expressed in paragraphs so we mirror the FreeDOS allocation threshold.
        const ushort desiredMinimumParagraphs = (ushort)(Machine.ConventionalMemorySizeKb * 64);
        const ushort programParagraphsFromHeader = 0x001C; // One 512-byte page minus the four header paragraphs of exe_image.inc.
        const ushort requiredMinAlloc = (ushort)(desiredMinimumParagraphs - (DosProgramSegmentPrefix.PspSizeInParagraphs + programParagraphsFromHeader));

        using TempFile tempFile = new("DosProcessManagerTests");
        string exeHostPath = CreateFileFromResource(tempFile, "program.exe", "exe_image_9fd4_9fd4.bin");
        byte[] exeImage = File.ReadAllBytes(exeHostPath);
        string exeFilePath = AddFileToZDrive(context, exeHostPath);
        BinaryPrimitives.ReadUInt16LittleEndian(exeImage.AsSpan(0x0A)).Should().Be(requiredMinAlloc,
            "the min extra paragraphs of exe_image_9fd4_9fd4.bin must match the 640 KB requirement");
        BinaryPrimitives.ReadUInt16LittleEndian(exeImage.AsSpan(0x0C)).Should().Be(requiredMinAlloc,
            "the max extra paragraphs of exe_image_9fd4_9fd4.bin must match the 640 KB requirement");
        DosExecParameterBlock parameterBlock = CreateParameterBlock();

        DosExecResult execResult = context.ProcessManager.LoadOrLoadAndExecute(
            exeFilePath,
            parameterBlock,
            string.Empty,
            DosExecLoadType.LoadAndExecute,
            environmentSegment: 0);

        execResult.Success.Should().BeTrue("EXEC should provide {0} paragraphs for the child process", desiredMinimumParagraphs);
    }

    [Fact]
    public void ComImageThatCannotFit_DoesNotConsumeTheLargestFreeBlock() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();
        DosMemoryControlBlock largestFree = context.MemoryManager.FindLargestFree();
        ushort originalLargestFreeSize = largestFree.Size;
        int paragraphsNeeded = largestFree.Size + 1;
        int fileLength = (paragraphsNeeded - DosProgramSegmentPrefix.PspSizeInParagraphs)
            * DosSysVars.ParagraphSizeInBytes;
        context.ZDrive.AddFile("TOOBIG.COM", new byte[fileLength]);
        ushort environmentSegment = GetRootPsp(context).EnvironmentTableSegment;

        // Act
        DosExecResult result = context.ProcessManager.LoadOrLoadAndExecute(
            "Z:\\TOOBIG.COM", CreateParameterBlock(), string.Empty,
            DosExecLoadType.LoadAndExecute, environmentSegment);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(DosErrorCode.InsufficientMemory);
        DosMemoryControlBlock remainingFree = context.MemoryManager.FindLargestFree();
        remainingFree.IsFree.Should().BeTrue();
        remainingFree.Size.Should().Be(originalLargestFreeSize);
    }

    [Fact]
    public void ExecLoadAndExecuteCom_RegistersDosProgramImage() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string comHostPath = CreateFileFromResource(tempFile, "child.com", "nop_sled_ret_1.com");
        string comFilePath = AddFileToZDrive(context, comHostPath);

        // Act
        DosExecResult result = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath, CreateParameterBlock(), string.Empty,
            DosExecLoadType.LoadAndExecute, environmentSegment: 0);

        // Assert
        result.Success.Should().BeTrue();
        LoadedImage image = context.Registry.Images.Should().ContainSingle().Subject;
        image.Kind.Should().Be(LoadedImageKind.DosProgram);
        image.Name.Should().Be(comFilePath);
        image.FirstSegment.Should().Be(result.InitialCS);
        image.StartAddress.Should().Be(
            MemoryUtils.ToPhysicalAddress(result.InitialCS, DosProgramSegmentPrefix.PspSize));
        image.SizeInBytes.Should().Be((uint)new FileInfo(comHostPath).Length);
    }

    [Fact]
    public void ExecLoadOnlyCom_RegistersDosProgramImage() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string comHostPath = CreateFileFromResource(tempFile, "child.com", "nop_sled_ret_1.com");
        string comFilePath = AddFileToZDrive(context, comHostPath);

        // Act
        DosExecResult result = context.ProcessManager.LoadOrLoadAndExecute(
            comFilePath, CreateParameterBlock(), string.Empty,
            DosExecLoadType.LoadOnly, environmentSegment: 0);

        // Assert
        result.Success.Should().BeTrue();
        LoadedImage image = context.Registry.Images.Should().ContainSingle().Subject;
        image.Kind.Should().Be(LoadedImageKind.DosProgram);
        image.Name.Should().Be(comFilePath);
        image.FirstSegment.Should().Be(result.InitialCS);
        image.StartAddress.Should().Be(
            MemoryUtils.ToPhysicalAddress(result.InitialCS, DosProgramSegmentPrefix.PspSize));
        image.SizeInBytes.Should().Be((uint)new FileInfo(comHostPath).Length);
    }

    [Fact]
    public void ExecLoadAndExecuteExe_RegistersDosProgramImage() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string exeHostPath = CreateFileFromResource(tempFile, "program.exe", "exe_image_0_ffff.bin");
        string exeFilePath = AddFileToZDrive(context, exeHostPath);

        // Act
        DosExecResult result = context.ProcessManager.LoadOrLoadAndExecute(
            exeFilePath, CreateParameterBlock(), string.Empty,
            DosExecLoadType.LoadAndExecute, environmentSegment: 0);

        // Assert
        result.Success.Should().BeTrue();
        DosExeFile exeFile = new(new ByteArrayReaderWriter(File.ReadAllBytes(exeHostPath)));
        LoadedImage image = context.Registry.Images.Should().ContainSingle().Subject;
        image.Kind.Should().Be(LoadedImageKind.DosProgram);
        image.Name.Should().Be(exeFilePath);
        image.FirstSegment.Should().Be(context.CurrentPspSegment);
        ushort loadImageSegment = (ushort)(result.InitialCS - exeFile.InitCS);
        image.StartAddress.Should().Be(MemoryUtils.ToPhysicalAddress(loadImageSegment, 0));
        image.SizeInBytes.Should().Be(exeFile.ProgramSize);
    }

    [Fact]
    public void LoadOverlay_LoadsFromAMountedCdImageWithoutAHostFile() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string isoPath = CreateOverlayCdImage(tempFile);
        context.DriveManager.MountImageAsCdRom('D', isoPath);

        // Act
        const ushort loadSegment = 0x4000;
        const ushort relocationFactor = 0x1234;
        DosExecResult result = context.ProcessManager.LoadOverlay("D:OVERLAY.EXE", loadSegment, relocationFactor);

        // Assert
        result.Success.Should().BeTrue();
        context.Memory.UInt16[MemoryUtils.ToPhysicalAddress(loadSegment, 0)].Should()
            .Be((ushort)(0x0042 + relocationFactor),
                "the overlay bytes read from the CD image must be relocated like a host-file overlay");
        LoadedImage image = context.Registry.Images.Should().ContainSingle().Subject;
        image.Kind.Should().Be(LoadedImageKind.DosOverlay);
        image.Name.Should().Be(@"D:\OVERLAY.EXE");
        image.FirstSegment.Should().Be(loadSegment);

        // The mounted image keeps the ISO file open until the drive is unmounted.
        context.DriveManager.Unmount('D');
    }

    private static string CreateOverlayCdImage(TempFile tempFile) {
        string sourceDirectory = tempFile.CreateDirectory("overlay_cd_source");
        byte[] overlayBytes = File.ReadAllBytes(
            Path.Join(AppContext.BaseDirectory, "Resources", ResourceDirectory, "overlay_exe_image_with_relocation.bin"));
        File.WriteAllBytes(Path.Join(sourceDirectory, "OVERLAY.EXE"), overlayBytes);
        using VirtualIsoImage virtualIsoImage = new VirtualIsoImage(sourceDirectory, "SPICE86");
        byte[] isoBytes = new byte[virtualIsoImage.TotalSectors * 2048];
        for (int lba = 0; lba < virtualIsoImage.TotalSectors; lba++) {
            int bytesRead = virtualIsoImage.Read(lba, isoBytes.AsSpan(lba * 2048, 2048), CdSectorMode.CookedData2048);
            bytesRead.Should().Be(2048, $"a full cooked sector must exist at LBA {lba}");
        }

        return tempFile.CreateFile("overlay_disc.iso", isoBytes);
    }

    [Fact]
    public void LoadOverlay_RegistersOverlayImage() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string overlayHostPath =
            CreateFileFromResource(tempFile, "overlay.exe", "overlay_exe_image_with_relocation.bin");
        string overlayDosPath = AddFileToZDrive(context, overlayHostPath);

        // Act
        const ushort loadSegment = 0x4000;
        DosExecResult result = context.ProcessManager.LoadOverlay(overlayDosPath, loadSegment, 0x1234);

        // Assert
        result.Success.Should().BeTrue();
        DosExeFile exeFile = new(new ByteArrayReaderWriter(File.ReadAllBytes(overlayHostPath)));
        LoadedImage image = context.Registry.Images.Should().ContainSingle().Subject;
        image.Kind.Should().Be(LoadedImageKind.DosOverlay);
        image.Name.Should().Be(overlayDosPath);
        image.FirstSegment.Should().Be(loadSegment);
        image.StartAddress.Should().Be(MemoryUtils.ToPhysicalAddress(loadSegment, 0));
        image.SizeInBytes.Should().Be(exeFile.ProgramSize);
    }

    [Fact]
    public void LoadInitialProgramFromBytes_RegistersInternalBatchProgramImage() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        // Act
        byte[] comBytes = [0x90, 0x90, 0xC3];
        DosExecResult result = context.ProcessManager.LoadInitialProgramFromBytes(comBytes, SegmentedAddress.ZERO);

        // Assert
        result.Success.Should().BeTrue();
        LoadedImage image = context.Registry.Images.Should().ContainSingle().Subject;
        image.Kind.Should().Be(LoadedImageKind.InternalBatchProgram);
        image.Name.Should().Be("BATCH$$$.COM");
        image.FirstSegment.Should().Be(result.InitialCS);
        image.StartAddress.Should().Be(
            MemoryUtils.ToPhysicalAddress(result.InitialCS, DosProgramSegmentPrefix.PspSize));
        image.SizeInBytes.Should().Be((uint)comBytes.Length);
    }

    [Fact]
    public void FailedExec_RegistersNoImage() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        // Act
        DosExecResult result = context.ProcessManager.LoadOrLoadAndExecute(
            "missing_program.com", CreateParameterBlock(), string.Empty,
            DosExecLoadType.LoadAndExecute, environmentSegment: 0);

        // Assert
        result.Success.Should().BeFalse();
        context.Registry.Images.Should().BeEmpty();
    }

    [Fact]
    public void ImageLoaded_FiresAfterRelocationsAreApplied() {
        // Arrange
        DosProcessManagerTestContext context = CreateContext();
        context.ProcessManager.CreateRootCommandComPsp();

        using TempFile tempFile = new("DosProcessManagerTests");
        string overlayHostPath =
            CreateFileFromResource(tempFile, "overlay.exe", "overlay_exe_image_with_relocation.bin");
        string overlayDosPath = AddFileToZDrive(context, overlayHostPath);

        const ushort loadSegment = 0x4000;
        const ushort relocationFactor = 0x1234;
        ushort? relocatedWordAtEvent = null;
        context.Registry.ImageLoaded += (_, _) =>
            relocatedWordAtEvent = context.Memory.UInt16[MemoryUtils.ToPhysicalAddress(loadSegment, 0)];

        // Act
        DosExecResult result = context.ProcessManager.LoadOverlay(overlayDosPath, loadSegment, relocationFactor);

        // Assert
        result.Success.Should().BeTrue();
        relocatedWordAtEvent.Should().Be((ushort)(0x0042 + relocationFactor));
    }

    private static DosProcessManagerTestContext CreateContext(ushort? programEntryPointSegment = null) {
        ILogger loggerService = Substitute.For<ILogger>();

        IMemoryDevice ram = new Ram(A20Gate.EndOfHighMemoryArea);
        AddressReadWriteBreakpoints memoryBreakpoints = new();
        AddressReadWriteBreakpoints ioPortBreakpoints = new();
        A20Gate a20Gate = new(enabled: false);
        State state = new(CpuModel.INTEL_80386);
        Memory memory = new(memoryBreakpoints, ram, a20Gate, new RealModeMmu386(), true);
        Stack stack = new(memory, state);
        IOPortDispatcher ioPortDispatcher = new(ioPortBreakpoints, state, loggerService, false);

        Configuration configuration = programEntryPointSegment.HasValue
            ? new Configuration { ProgramEntryPointSegment = programEntryPointSegment.Value, HttpApiPort = 0 }
            : new Configuration { HttpApiPort = 0 };

        // Calculate initial PSP segment and set it in the SDA
        ushort initialPspSegment = (ushort)(configuration.ProgramEntryPointSegment - 0x10);
        DosSwappableDataArea sda = new(memory, MemoryUtils.ToPhysicalAddress(DosSwappableDataArea.BaseSegment, 0));
        sda.CurrentProgramSegmentPrefix = initialPspSegment;
        BiosDataArea biosDataArea = new(memory, 640);
        InterruptVectorTable interruptVectorTable = new(memory);
        VgaRom vgaRom = new(loggerService);
        VgaFunctionality vgaFunctionality = new(memory, interruptVectorTable, ioPortDispatcher, biosDataArea, vgaRom, new VideoState(), true);

        DosDriveManager driveManager = DosTestHelpers.CreateDriveManager(loggerService, null);
        MemoryDrive zDrive = new MemoryDrive { DriveLetter = 'Z', Label = "MEMORY" };
        driveManager.MountMemoryDrive(zDrive);
        DosSysVars dosSysVars = DosTestHelpers.CreateDosSysVars(memory, loggerService,
            configuration.ProgramEntryPointSegment);
        DosMemoryManager memoryManager = new(memory, initialPspSegment, loggerService, dosSysVars, false, false);
        DosTables dosTables = new(memory);
        DosCodePageState dosCodePageState = DosCodePageState.Create(850, CountryId.UnitedStates);
        IEmulatedClock emulatedClock = Substitute.For<IEmulatedClock>();
        emulatedClock.CurrentDateTime.Returns(new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero));
        DosFileManager fileManager = new(memory, new DosStringDecoder(memory, state, dosCodePageState), driveManager, loggerService, new List<IVirtualDevice>(), emulatedClock);
        IBatchDisplayCommandHandler batchDisplayCommandHandler = new DosBatchDisplayCommandHandler(vgaFunctionality);
        Mscdex mscdex = new(state, memory, loggerService, new DriveActivityNotifier());
        DosDriveStatusProvider driveStatusProvider = new(driveManager, mscdex);

        ISoundChannelCreator channelCreator = Substitute.For<ISoundChannelCreator>();
        channelCreator.AddChannel(Arg.Any<Action<int>>(), Arg.Any<int>(), Arg.Any<string>(), Arg.Any<HashSet<ChannelFeature>>())
            .Returns(callInfo => {
                if (callInfo[0] is not Action<int> handler ||
                    callInfo[2] is not string name ||
                    callInfo[3] is not HashSet<ChannelFeature> features) {
                    throw new InvalidOperationException("CD audio channel registration arguments were invalid.");
                }

                return new SoundChannel(handler, name, features);
            });
        IDriveActivityNotifier activityNotifier = Substitute.For<IDriveActivityNotifier>();

        LoadedImageRegistry registry = new();
        DosProcessManager processManager = new(
            memory,
            stack,
            state,
            memoryManager,
            dosTables,
            fileManager,
            driveManager,
            driveStatusProvider,
            mscdex,
            channelCreator,
            activityNotifier,
            batchDisplayCommandHandler,
            registry,
            new RecordedRunFacts(),
            new Dictionary<string, string>(),
            new DosDateTime(emulatedClock, loggerService),
            emulatedClock,
            loggerService);

        return new DosProcessManagerTestContext(memory, processManager, state, memoryManager, registry, zDrive, driveManager);
    }

    private static DosProgramSegmentPrefix GetRootPsp(DosProcessManagerTestContext context) {
        return new DosProgramSegmentPrefix(context.Memory, MemoryUtils.ToPhysicalAddress(DosProcessManager.CommandComSegment, 0));
    }

    private static DosExecParameterBlock CreateParameterBlock() {
        ByteArrayBasedIndexable buffer = new(new byte[DosExecParameterBlock.Size]);
        return new DosExecParameterBlock(buffer.ReaderWriter, 0);
    }

    private static string CreateFileFromResource(TempFile tempFile, string targetFileName, string resourceFileName) {
        byte[] content = File.ReadAllBytes(Path.Join(AppContext.BaseDirectory, "Resources", ResourceDirectory, resourceFileName));
        return tempFile.CreateFile(targetFileName, content);
    }

    private static string AddFileToZDrive(DosProcessManagerTestContext context, string hostPath) {
        string dosName = Path.GetFileName(hostPath).ToUpperInvariant();
        context.ZDrive.AddFile(dosName, File.ReadAllBytes(hostPath));
        return $@"Z:\{dosName}";
    }

    private static byte[] BuildLargeEnvironmentBytes(int totalLength) {
        if (totalLength < 2) {
            totalLength = 2;
        }

        byte[] buffer = new byte[totalLength];
        int offset = 0;
        int variableIndex = 0;

        while (offset + 2 < totalLength - 2) {
            string entry = $"VAR{variableIndex}=VALUE{variableIndex}";
            byte[] entryBytes = Encoding.ASCII.GetBytes(entry);
            if (offset + entryBytes.Length + 1 > totalLength - 2) {
                break;
            }
            Array.Copy(entryBytes, 0, buffer, offset, entryBytes.Length);
            offset += entryBytes.Length;
            buffer[offset++] = 0;
            variableIndex++;
        }

        while (offset < totalLength - 2) {
            buffer[offset++] = (byte)'A';
        }

        buffer[totalLength - 2] = 0;
        buffer[totalLength - 1] = 0;
        return buffer;
    }

    private static EnvironmentBlockInfo ReadEnvironmentBlockInfo(Memory memory, ushort environmentSegment) {
        if (environmentSegment == 0) {
            return new EnvironmentBlockInfo(0, 0, string.Empty);
        }

        uint baseAddress = MemoryUtils.ToPhysicalAddress(environmentSegment, 0);
        int offset = 0;
        int guardLimit = DosProcessManager.MaximumEnvironmentScanLength * 2;
        bool doubleNullFound = false;

        while (offset + 1 < guardLimit) {
            byte current = memory.UInt8[baseAddress + (uint)offset];
            byte next = memory.UInt8[baseAddress + (uint)(offset + 1)];
            offset++;
            if (current == 0 && next == 0) {
                offset++;
                doubleNullFound = true;
                break;
            }
        }

        if (!doubleNullFound) {
            return new EnvironmentBlockInfo(offset, 0, string.Empty);
        }

        ushort additionalStringCount = memory.UInt16[baseAddress + (uint)offset];
        offset += 2;

        List<byte> pathBytes = new();
        while (offset < guardLimit) {
            byte value = memory.UInt8[baseAddress + (uint)offset];
            offset++;
            if (value == 0) {
                break;
            }
            pathBytes.Add(value);
        }

        string programPath = Encoding.ASCII.GetString(pathBytes.ToArray());
        return new EnvironmentBlockInfo(offset, additionalStringCount, programPath);
    }

    private sealed record EnvironmentBlockInfo(int TotalLength, ushort AdditionalStringCount, string ProgramPath);

    private sealed class DosProcessManagerTestContext {
        public DosProcessManagerTestContext(Memory memory, DosProcessManager processManager,
            State state, DosMemoryManager memoryManager, LoadedImageRegistry registry, MemoryDrive zDrive,
            DosDriveManager driveManager) {
            Memory = memory;
            ProcessManager = processManager;
            State = state;
            MemoryManager = memoryManager;
            Registry = registry;
            ZDrive = zDrive;
            DriveManager = driveManager;
        }

        public Memory Memory { get; }
        public DosProcessManager ProcessManager { get; }
        public State State { get; }
        public DosMemoryManager MemoryManager { get; }
        public LoadedImageRegistry Registry { get; }
        public MemoryDrive ZDrive { get; }
        public DosDriveManager DriveManager { get; }

        /// <summary>
        /// Gets the current PSP segment directly from the DOS SDA.
        /// </summary>
        public ushort CurrentPspSegment =>
            new DosSwappableDataArea(Memory, MemoryUtils.ToPhysicalAddress(DosSwappableDataArea.BaseSegment, 0)).CurrentProgramSegmentPrefix;
    }
}
