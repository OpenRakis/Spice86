namespace Spice86.Core.Emulator.Devices.Sound.Blaster;

using Spice86.Audio.Common;

/// <summary>
/// Helpers for the Sound Blaster code on a clock that does not follow host time. On such a clock, the mixer
/// thread must not change what the program sees, so frame generation follows only the emulated clock. On a clock
/// that follows host time, the card runs its code from before #2562, which matches DOSBox Staging. These helpers
/// live here so that the other files keep that code line by line.
/// </summary>
public partial class SoundBlaster {
    /// <summary>
    /// Takes the frames the newest mixer pull did not find. Only a clock that follows host time uses them: on any
    /// other clock the value is discarded, so the mixer thread cannot change DMA progress or IRQ timing, and a
    /// value left over from before a clock change is never used.
    /// </summary>
    private int TakeFramesNeeded() {
        int needed = System.Threading.Interlocked.Exchange(ref _framesNeeded, 0);
        return _clock.FollowsHostTime ? needed : 0;
    }

    private void EnqueueSilence(int frames) {
        if (_emptyFrames.Length < frames) {
            _emptyFrames = new AudioFrame[frames];
        }
        EnqueueFrames(_emptyFrames.AsSpan(0, frames));
    }

    private partial class SbInfo {
        public partial class DacState {
            // Matches the mixer's default sleep delay (SoundChannel DefaultWaitMs).
            private const double DacIdleResetMs = 500;

            // True when no direct DAC write happened for long enough that the rate measurement
            // should start over. A fresh state counts as idle at a later time.
            public bool IsIdle(double nowMs) => nowMs - _lastWriteMs > DacIdleResetMs;
        }
    }
}
