namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

using Spice86.Core.Emulator.CPU.CfgCpu.ParsedInstruction;
using Spice86.Shared.Emulator.Memory;

using System.Linq;

internal sealed class DiscoveryQueue(SpeculativeExplorer? explorer, CfgNodeIndex nodeIndex) : ICallTargetRegistry {
    private abstract record Request(SegmentedAddress Target);

    private sealed record HandlerEntry(SegmentedAddress Target) : Request(Target);

    private sealed record CallTarget(SegmentedAddress Source, SegmentedAddress Target) : Request(Target);

    private readonly Queue<Request> _requests = new();

    internal event Action<CfgInstruction>? EntryPointDecoded;

    internal void QueueKnownSafeHandlers(IReadOnlyList<SegmentedAddress> handlerAddresses) {
        if (explorer is null) {
            return;
        }
        foreach (SegmentedAddress address in handlerAddresses) {
            Enqueue(new HandlerEntry(address));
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
                    activeExplorer.SeedKnownSafe(handler.Target);
                    ReportEntryPoint(handler.Target);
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

    private void ReportEntryPoint(SegmentedAddress address) {
        // A reloaded handler already has a block even when seeding creates no new node.
        if (nodeIndex.GetAtAddress(address).FirstOrDefault(node => node.ContainingBlock is not null) is { } entry) {
            EntryPointDecoded?.Invoke(entry);
        }
    }

    internal void Clear() => _requests.Clear();
}
