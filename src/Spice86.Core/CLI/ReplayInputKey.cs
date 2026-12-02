namespace Spice86.Core.CLI;

/// <summary>
/// Selects which key schedules replayed input events.
/// </summary>
public enum ReplayInputKey {
    /// <summary>Schedule each replayed event at its recorded CPU cycle count.</summary>
    Cycle,

    /// <summary>Schedule each replayed event at its recorded emulated elapsed time in milliseconds.</summary>
    Time
}
