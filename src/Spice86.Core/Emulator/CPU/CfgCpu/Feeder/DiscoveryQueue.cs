namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU.CfgCpu.Linker;
using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Shared.Emulator.Memory;

internal sealed class DiscoveryQueue(SpeculativeExplorer? explorer, NodeLinker nodeLinker) : ICallTargetRegistry {
    private abstract record Request(SegmentedAddress Target);

    private sealed record HandlerEntry(SegmentedAddress Target, byte? GuestVector, bool RegisterEntry) : Request(Target);

    private sealed record CallTarget(SegmentedAddress Source, SegmentedAddress Target) : Request(Target);

    private readonly Queue<Request> _requests = new();

    internal event Action<CfgInstruction, byte?>? EntryPointDecoded;

    /// <summary>Raised when the queue is cleared, so watchers can drop their partial state with it.</summary>
    internal event Action? Cleared;

    /// <summary>Queues a guest interrupt handler install a watched IVT cell completed with.
    /// <paramref name="registerEntry"/> marks machine-invocable vectors: the decoded entry becomes
    /// a generation root and the pair is reported.</summary>
    internal void QueueGuestHandler(byte vector, SegmentedAddress target, bool registerEntry) {
        if (explorer is not null) {
            Enqueue(new HandlerEntry(target, vector, registerEntry));
        }
    }

    internal void QueueKnownSafeHandlers(IReadOnlyList<SegmentedAddress> handlerAddresses) {
        if (explorer is null) {
            return;
        }
        foreach (SegmentedAddress address in handlerAddresses) {
            Enqueue(new HandlerEntry(address, GuestVector: null, RegisterEntry: true));
        }
    }

    /// <inheritdoc />
    public void RegisterCallTarget(SegmentedAddress callSite, SegmentedAddress target) {
        if (explorer is not null) {
            Enqueue(new CallTarget(callSite, target));
        }
    }

    private void Enqueue(Request request) {
        if (!_requests.Contains(request)) {
            _requests.Enqueue(request);
        }
    }

    internal void Drain() {
        if (_requests.Count != 0 && explorer is not null) {
            ProcessRequests(explorer);
        }
    }

    private void ProcessRequests(SpeculativeExplorer activeExplorer) {
        // A later request can discover an earlier call site. Stop after one full pass
        // without progress rather than carrying stale addresses into a future drain.
        int deferred = 0;
        while (deferred < _requests.Count) {
            Request request = _requests.Peek();
            switch (request) {
                case HandlerEntry handler:
                    ProcessHandler(activeExplorer, handler);
                    break;
                case CallTarget call:
                    if (!activeExplorer.TryProcessCallTarget(call.Source, call.Target)) {
                        _requests.Dequeue();
                        _requests.Enqueue(request);
                        deferred++;
                        continue;
                    }
                    break;
                default:
                    throw new NotSupportedException($"Unsupported discovery request: {request.GetType().Name}");
            }
            _requests.Dequeue();
            deferred = 0;
        }
        _requests.Clear();
    }

    private void ProcessHandler(SpeculativeExplorer activeExplorer, HandlerEntry handler) {
        HandlerTrust trust = handler.GuestVector.HasValue ? HandlerTrust.Guest : HandlerTrust.KnownSafe;
        CfgInstruction? entry = activeExplorer.SeedHandler(handler.Target, trust);
        if (entry is null) {
            return;
        }
        if (trust == HandlerTrust.Guest && (handler.RegisterEntry || entry.ContainingBlock is null)) {
            // A generation root must be the entry of its block: a hardware interrupt dispatches
            // there. AssignBlockForNext opens a fresh block for a standalone root and splits the
            // block of a root a previous software walk placed mid-block.
            nodeLinker.AssignBlockForNext(entry);
        }
        if (!handler.RegisterEntry || entry.ContainingBlock is null) {
            return;
        }
        EntryPointDecoded?.Invoke(entry, handler.GuestVector);
    }

    internal void Clear() {
        _requests.Clear();
        Cleared?.Invoke();
    }
}
