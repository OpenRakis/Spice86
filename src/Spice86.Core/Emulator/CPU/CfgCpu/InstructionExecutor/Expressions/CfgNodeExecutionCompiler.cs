namespace Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor.Expressions;

using FastExpressionCompiler;

using Microsoft.Extensions.Logging;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.CPU.CfgCpu.Ast;
using Spice86.Core.Emulator.CPU.CfgCpu.ControlFlowGraph;
using Spice86.Core.Emulator.CPU.CfgCpu.InstructionExecutor;

using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Threading;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

/// <summary>
/// Compiles the execution AST of a <see cref="ICfgNode"/> into a <see cref="CfgNodeExecutionAction{T}"/> delegate
/// and assigns it to <see cref="ICfgNode.CompiledExecution"/>. Must be called at init time, not on the hot path.
/// The compilation strategy is controlled by <see cref="JitMode"/>:
/// <list type="bullet">
///   <item><term><see cref="JitMode.InterpretedThenCompiled"/></term><description>An interpreted delegate is assigned immediately; background threads swap in an optimized compiled delegate.</description></item>
///   <item><term><see cref="JitMode.InterpretedOnly"/></term><description>Only interpreted delegates are used; no background threads are started.</description></item>
///   <item><term><see cref="JitMode.CompiledOnly"/></term><description>Each instruction is compiled synchronously on first encounter; no interpreted phase.</description></item>
/// </list>
/// Each AST enqueues its own compilation task; compiled delegates are not shared.
/// </summary>
public class CfgNodeExecutionCompiler : IDisposable {
    private readonly JitMode _jitMode;
    private readonly IExecutionAstRewriter _rewriter;
    private readonly bool _inlineAluAndStackCalls;

    private readonly BlockingCollection<(Expression<CfgNodeExecutionAction<InstructionExecutionHelper>> Expression,
        ICfgNode Node, CfgNodeExecutionAction<InstructionExecutionHelper> Assigned)> _compilationQueue = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly Thread[] _backgroundThreads;
    private readonly CfgNodeExecutionCompilerMonitor _monitor;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of <see cref="CfgNodeExecutionCompiler"/> and, when the
    /// <paramref name="jitMode"/> requires it, starts the background compiler threads.
    /// </summary>
    /// <param name="rewriter">Rewrites each node's execution AST before it is compiled.</param>
    /// <param name="inlineAluAndStackCalls">When true, ALU and stack calls are compiled as their inline
    /// expansions instead of helper calls (see <see cref="AstExpressionBuilder(bool)"/>); PushAll keeps
    /// its helper.</param>
    public CfgNodeExecutionCompiler(CfgNodeExecutionCompilerMonitor monitor, ILogger logger, JitMode jitMode,
        IExecutionAstRewriter rewriter, bool inlineAluAndStackCalls) {
        _monitor = monitor;
        _logger = logger;
        _jitMode = jitMode;
        _rewriter = rewriter;
        _inlineAluAndStackCalls = inlineAluAndStackCalls;

        if (_inlineAluAndStackCalls) {
            _logger.LogInformation("CfgNodeExecutionCompiler: ALU and stack calls are executed as inline expansions");
        }

        if (_jitMode == JitMode.InterpretedThenCompiled) {
            int backgroundCompilerThreadCount = Math.Max(1, Environment.ProcessorCount - 2);
            _logger.LogInformation("CfgNodeExecutionCompiler: starting {ThreadCount} background compiler threads",
                backgroundCompilerThreadCount);
            CancellationToken token = _cts.Token;
            _backgroundThreads = new Thread[backgroundCompilerThreadCount];
            for (int i = 0; i < backgroundCompilerThreadCount; i++) {
                Thread thread = new Thread(() => RunBackgroundCompiler(token)) {
                    IsBackground = true,
                    Name = $"CfgNodeBackgroundCompiler-{i}"
                };
                _backgroundThreads[i] = thread;
                thread.Start();
            }
        } else {
            _backgroundThreads = Array.Empty<Thread>();
            _logger.LogInformation("CfgNodeExecutionCompiler: JitMode={JitMode}; no background compiler threads started", _jitMode);
        }
    }

    private void RunBackgroundCompiler(CancellationToken cancellationToken) {
        try {
            foreach ((Expression<CfgNodeExecutionAction<InstructionExecutionHelper>> Expression,
                ICfgNode Node, CfgNodeExecutionAction<InstructionExecutionHelper> Assigned) item
                in _compilationQueue.GetConsumingEnumerable(cancellationToken)) {
                try {
                    CfgNodeExecutionAction<InstructionExecutionHelper> optimized = CompileExpression(item.Expression);
                    if (item.Node.TryReplaceCompiledExecution(item.Assigned, Wrap(item.Node, optimized))) {
                        _monitor.RecordSwapped();
                    }
                } catch (InvalidOperationException ex) {
                    _logger.LogError(ex, "CfgNodeExecutionCompiler: background compile error: {Message}", ex.Message);
                } finally {
                    _monitor.RecordQueuePopped();
                }
            }
        } catch (OperationCanceledException) {
            // Shutdown requested; exit cleanly.
        }
    }

    private CfgNodeExecutionAction<InstructionExecutionHelper> CompileExpression(
        Expression<CfgNodeExecutionAction<InstructionExecutionHelper>> exprWithHelper) {
        Stopwatch sw = Stopwatch.StartNew();
        try {
            CfgNodeExecutionAction<InstructionExecutionHelper> compiled = exprWithHelper.CompileFast();
            RuntimeHelpers.PrepareDelegate(compiled);
            sw.Stop();
            long micros = (long)((double)sw.ElapsedTicks * 1_000_000 / Stopwatch.Frequency);
            _monitor.RecordCompileSuccess(micros);
            return compiled;
        } catch (InvalidOperationException ex) {
            sw.Stop();
            long micros = (long)((double)sw.ElapsedTicks * 1_000_000 / Stopwatch.Frequency);
            _monitor.RecordCompileFailure(micros);
            _logger.LogError(ex, "CfgNodeExecutionCompiler: compile error: {Message}", ex.Message);
            throw;
        }
    }

    /// <summary>
    /// Assigns an execution delegate to <see cref="ICfgNode.CompiledExecution"/> according to the
    /// configured <see cref="JitMode"/>. Compiled delegates are not shared; each AST produces its own task.
    /// Returns the delegate stored on the node.
    /// </summary>
    public CfgNodeExecutionAction<InstructionExecutionHelper> Compile(ICfgNode node) {
        IVisitableAstNode executionAst = _rewriter.Rewrite(node, node.ExecutionAst);
        AstExpressionBuilder expressionBuilder = new(_inlineAluAndStackCalls);
        Expression expression = executionAst.Accept(expressionBuilder);
        Expression<CfgNodeExecutionAction<InstructionExecutionHelper>> exprWithHelper =
            expressionBuilder.ToActionWithHelper(expression);

        if (_jitMode == JitMode.InterpretedOnly) {
            return CompileInterpreted(node, exprWithHelper);
        } else if (_jitMode == JitMode.CompiledOnly) {
            return CompileNow(node, exprWithHelper);
        } else {
            return CompileInterpretedThenBackground(node, exprWithHelper);
        }
    }

    private CfgNodeExecutionAction<InstructionExecutionHelper> CompileInterpreted(ICfgNode node,
        Expression<CfgNodeExecutionAction<InstructionExecutionHelper>> exprWithHelper) {
        CfgNodeExecutionAction<InstructionExecutionHelper> interpreted =
            exprWithHelper.Compile(preferInterpretation: true);
        node.IncrementCompilationGeneration();
        CfgNodeExecutionAction<InstructionExecutionHelper> stored = Wrap(node, interpreted);
        node.CompiledExecution = stored;
        return stored;
    }

    private CfgNodeExecutionAction<InstructionExecutionHelper> CompileNow(ICfgNode node,
        Expression<CfgNodeExecutionAction<InstructionExecutionHelper>> exprWithHelper) {
        CfgNodeExecutionAction<InstructionExecutionHelper> compiled = CompileExpression(exprWithHelper);
        node.IncrementCompilationGeneration();
        CfgNodeExecutionAction<InstructionExecutionHelper> stored = Wrap(node, compiled);
        node.CompiledExecution = stored;
        return stored;
    }

    private CfgNodeExecutionAction<InstructionExecutionHelper> CompileInterpretedThenBackground(ICfgNode node,
        Expression<CfgNodeExecutionAction<InstructionExecutionHelper>> exprWithHelper) {
        // Assign interpreted delegate immediately for low-latency first execution.
        // The stored delegate is used below to detect stale background compilations.
        CfgNodeExecutionAction<InstructionExecutionHelper> stored = CompileInterpreted(node, exprWithHelper);
        _monitor.RecordInterpreted();
        _monitor.RecordQueuePushed();
        _compilationQueue.TryAdd((exprWithHelper, node, stored));
        return stored;
    }

    private CfgNodeExecutionAction<InstructionExecutionHelper> Wrap(ICfgNode node, CfgNodeExecutionAction<InstructionExecutionHelper> action) {
#if DEBUG
        return WrapWithDebugContext(node, action);
#else
        return action;
#endif
    }

    /// <inheritdoc />
    public void Dispose() {
        _cts.Cancel();
        _compilationQueue.CompleteAdding();
        foreach (Thread thread in _backgroundThreads) {
            thread.Join();
        }
        _monitor.Dispose();
        _cts.Dispose();
        _compilationQueue.Dispose();
    }

#if DEBUG
    /// <summary>
    /// Wraps a compiled delegate so that arithmetic exceptions carry the node's address and identity.
    /// The description string is captured once at compile time (init path), never on the hot path.
    /// </summary>
    private static CfgNodeExecutionAction<InstructionExecutionHelper> WrapWithDebugContext(
        ICfgNode node,
        CfgNodeExecutionAction<InstructionExecutionHelper> compiled) {
        string nodeDescription = $"node {node.Address} (Id={node.Id}, Type={node.GetType().Name})";
        return helper => {
            try {
                compiled(helper);
            } catch (DivideByZeroException ex) {
                throw new InvalidOperationException(
                    $"DivideByZeroException in compiled expression for {nodeDescription}", ex);
            } catch (OverflowException ex) {
                throw new InvalidOperationException(
                    $"OverflowException in compiled expression for {nodeDescription}", ex);
            }
        };
    }
#endif
}
