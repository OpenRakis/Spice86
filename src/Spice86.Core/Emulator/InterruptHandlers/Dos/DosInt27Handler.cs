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
    /// <summary>The interrupt vector INT 27h answers.</summary>
    public const byte InterruptVector = 0x27;

    private const ushort TerminateAndStayResidentFunction = 0x3100;

    /// <summary>Smallest resident size INT 27h keeps: the terminate path pushes an interrupt frame,
    /// so the resized block must hold at least this many paragraphs even when DX asks for none.</summary>
    private const ushort MinimumResidentParagraphs = 6;

    private readonly DosInt21Handler _dosInt21Handler;

    /// <summary>Creates the handler using the DOS INT 21h services.</summary>
    public DosInt27Handler(IMemory memory, IFunctionHandlerProvider functionHandlerProvider, Stack stack,
        State state, ServiceCallEvents serviceCallEvents, DosInt21Handler dosInt21Handler, ILogger loggerService)
        : base(memory, functionHandlerProvider, stack, state, serviceCallEvents, loggerService) {
        _dosInt21Handler = dosInt21Handler;
    }

    /// <inheritdoc />
    public override byte VectorNumber => InterruptVector;

    /// <summary>
    /// Whether the terminate path raises the nested INT 21h AH=31h service call event. Generated code
    /// produced with the <c>ServiceCallNotifications</c> option sets it to true before it calls
    /// <see cref="Terminate"/>, so the generated run raises the same events as the interpreted run. A
    /// default build leaves it false: like every other direct service call, INT 27h raises no event.
    /// </summary>
    public bool NotifyNestedServiceCall { get; set; }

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
        if (NotifyNestedServiceCall) {
            _dosInt21Handler.NotifyTerminateAndStayResidentCall();
        }
        return _dosInt21Handler.TerminateAndStayResident(0, State.DX);
    }

    private void PrepareTermination(ushort bytesToKeep) {
        ushort paragraphsToKeep =
            (ushort)((bytesToKeep + DosSysVars.ParagraphSizeInBytes - 1) / DosSysVars.ParagraphSizeInBytes);
        State.DX = (ushort)Math.Max(paragraphsToKeep, MinimumResidentParagraphs);
        State.AX = TerminateAndStayResidentFunction;
    }
}
