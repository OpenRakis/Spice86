namespace Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration;

using Spice86.Core.Emulator.CPU.CfgCpu.Ast.Instruction;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.InterruptHandlers.Common.Contracts;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ast;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Data;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir.Memory;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Ir.Ssa;
using Spice86.Core.Emulator.ReverseEngineer.CfgCodeGeneration.Model.Plan;

/// <summary>What emitting one method produced: its censuses and its constant-offset memory
/// accesses, the latter always collected for the globals the generator will address.</summary>
internal sealed record MethodEmission(MethodCensus Census, ConstantMemoryAccessTable ConstantMemoryAccesses);

/// <summary>A method whose IR was lifted, passed and structured, ready to print once the global
/// property names of the whole program are resolved.</summary>
/// <param name="LiftedWrites">The values the method itself could write before the passes ran, as
/// <see cref="IrExitReliability.WritesOf"/> gives them.</param>
internal sealed record PreparedMethod(
    MethodPlan Method,
    IrMethod IrMethod,
    IrSsa Ssa,
    IReadOnlyDictionary<ICfgNode, DosCallRecord> DosCalls,
    BlockNode EntryDispatch,
    BlockNode Body,
    GotoTargets Targets,
    MethodEmission Emission,
    Ir.Memory.FrameSlotPlan? FramePlan,
    SaveRestorePairs.SavedPairPlan SavedPairs,
    Ir.Memory.IrSegmentFacts EntryFacts,
    IrStackSlots StackSlots,
    CpuValues LiftedWrites);
