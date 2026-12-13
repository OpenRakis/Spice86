namespace Spice86.Core.Emulator.InterruptHandlers.Dos;

using Microsoft.Extensions.Logging;

using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Function;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Shared.Interfaces;

using System;

/// <summary>Implements INT 27h, terminate and stay resident.</summary>
public class DosInt27Handler : InterruptHandler {
    private const ushort TerminateAndStayResidentFunction = 0x3100;
    private readonly DosInt21Handler _dosInt21Handler;

    /// <summary>Creates the handler using the DOS INT 21h services.</summary>
    public DosInt27Handler(IMemory memory, IFunctionHandlerProvider functionHandlerProvider, Stack stack,
        State state, ServiceCallEvents serviceCallEvents, DosInt21Handler dosInt21Handler, ILogger loggerService)
        : base(memory, functionHandlerProvider, stack, state, serviceCallEvents, loggerService) {
        _dosInt21Handler = dosInt21Handler;
    }

    /// <inheritdoc />
    public override byte VectorNumber => 0x27;

    /// <inheritdoc />
    [InterruptService(Reads = CpuValues.Dx | CpuValues.Ss | CpuValues.Sp, Writes = CpuValues.None,
        Memory = ServiceMemoryEffect.ReadWrite, Implementation = nameof(Terminate), Inputs = [CpuValues.Dx],
        Transfer = ServiceTransferKind.Terminates)]
    public override void Run() {
        PrepareTermination(State.DX);
        _dosInt21Handler.Run();
    }

    /// <summary>Terminates the current process with the requested bytes kept resident.</summary>
    public Action Terminate(ushort bytesToKeep) {
        PrepareTermination(bytesToKeep);
        _dosInt21Handler.NotifyTerminateAndStayResidentCall();
        return _dosInt21Handler.TerminateAndStayResident(0, State.DX);
    }

    private void PrepareTermination(ushort bytesToKeep) {
        State.DX = (ushort)((bytesToKeep + DosSysVars.ParagraphSizeInBytes - 1) / DosSysVars.ParagraphSizeInBytes);
        State.AX = TerminateAndStayResidentFunction;
    }
}
