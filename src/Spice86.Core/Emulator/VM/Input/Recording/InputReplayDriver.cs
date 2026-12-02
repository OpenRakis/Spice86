namespace Spice86.Core.Emulator.VM.Input.Recording;

using Spice86.Core.CLI;
using Spice86.Core.Emulator.VM.Breakpoint;
using Spice86.Core.Emulator.VM.DeviceScheduler;
using Spice86.Shared.Emulator.VM.Breakpoint;

/// <summary>
/// Schedules recorded input events through a CPU cycle breakpoint or the emulation loop scheduler.
/// Only one batch is armed at a time: applying a batch arms the next, so a long recording neither fills
/// the scheduler queue nor leaves a breakpoint per event.
/// </summary>
public sealed class InputReplayDriver {
    private readonly InputReplay _replay;
    private readonly ReplayInputKey _key;
    private readonly InputEventHub _hub;
    private readonly EmulatorBreakpointsManager _breakpoints;
    private readonly DeviceScheduler _emulationLoopScheduler;

    /// <summary>
    /// Initializes a new instance of the <see cref="InputReplayDriver"/> class.
    /// </summary>
    public InputReplayDriver(
        InputReplay replay,
        ReplayInputKey key,
        InputEventHub hub,
        EmulatorBreakpointsManager breakpoints,
        DeviceScheduler emulationLoopScheduler) {
        _replay = replay;
        _key = key;
        _hub = hub;
        _breakpoints = breakpoints;
        _emulationLoopScheduler = emulationLoopScheduler;
    }

    /// <summary>Arms the first recorded batch, if any events are queued for replay.</summary>
    public void Start() => ScheduleNext();

    private void ScheduleNext() {
        if (!_replay.IsReplaying) {
            return;
        }
        RecordedInputEvent next = _replay.Next;
        if (_key == ReplayInputKey.Cycle) {
            _breakpoints.ToggleBreakPoint(new AddressBreakPoint(BreakPointType.CPU_CYCLES, next.Cycle,
                (_, _) => ApplyGroup(next), isRemovedOnTrigger: true), true);
        } else {
            _emulationLoopScheduler.AddEvent(_ => ApplyGroup(next), next.TimeMs - _emulationLoopScheduler.EventTimeMs);
        }
    }

    private void ApplyGroup(RecordedInputEvent first) {
        while (_replay.IsReplaying && _replay.Next.Cycle == first.Cycle) {
            _hub.ApplyAndRecord(_replay.TakeNext().Event);
        }
        ScheduleNext();
    }
}
