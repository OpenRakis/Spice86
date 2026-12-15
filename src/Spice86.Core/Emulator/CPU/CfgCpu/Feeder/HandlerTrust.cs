namespace Spice86.Core.Emulator.CPU.CfgCpu.Feeder;

/// <summary>How far a seeded handler entry point is trusted: emulator-installed handlers are
/// known-safe and get continuations past calls explored; guest-installed handlers do not.</summary>
internal enum HandlerTrust {
    KnownSafe,
    Guest
}
