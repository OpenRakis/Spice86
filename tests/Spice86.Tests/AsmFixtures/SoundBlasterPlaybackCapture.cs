namespace Spice86.Tests.AsmFixtures;

using Spice86.Audio.Common;
using Spice86.Core.Emulator.VM;

/// <summary>
/// Records the left channel of the frames that the Sound Blaster makes during one block of DMA playback.
/// The capture holds the mixer lock, so the mixer thread never takes frames from the card, and empties the
/// card's output queue every millisecond of emulated time on the emulation thread. The block starts at the
/// first frame that is not silence and ends when the card requests its IRQ; the capture then releases the
/// mixer lock.
/// </summary>
internal sealed class SoundBlasterPlaybackCapture {
    private const double DrainIntervalMs = 1;
    private const int SoundBlasterIrq = 7;
    private const float SilenceLevel = 1;

    private readonly Machine _machine;
    private readonly List<float> _played = [];
    private AudioFrame[] _frames = [];

    /// <summary>Takes the mixer lock and starts to empty the card's output queue. Call it on the thread that
    /// runs the emulation, before the program runs.</summary>
    public SoundBlasterPlaybackCapture(Machine machine) {
        _machine = machine;
        machine.SoftwareMixer.LockMixerThread();
        // The lock stops the device queues. Only the mixer thread must stay out of the way, so run the card's again.
        machine.SoundBlaster.OutputQueue.Start();
        machine.EmulationLoopScheduler.AddEvent(Drain, DrainIntervalMs);
    }

    /// <summary>The left channel of the frames of the block, at the card's rate.</summary>
    public IReadOnlyList<float> Played => _played;

    /// <summary>Whether the card requested its IRQ, which ends the block.</summary>
    public bool BlockEnded { get; private set; }

    private void Drain(uint value) {
        int size = _machine.SoundBlaster.OutputQueue.Size;
        if (_frames.Length < size) {
            _frames = new AudioFrame[size];
        }
        if (size > 0) {
            _machine.SoundBlaster.OutputQueue.BulkDequeue(_frames, size);
        }
        foreach (AudioFrame frame in _frames.AsSpan(0, size)) {
            if (_played.Count > 0 || Math.Abs(frame.Left) >= SilenceLevel) {
                _played.Add(frame.Left);
            }
        }
        if ((_machine.DualPic.RequestedLines & (1 << SoundBlasterIrq)) == 0) {
            _machine.EmulationLoopScheduler.AddEvent(Drain, DrainIntervalMs);
            return;
        }
        BlockEnded = true;
        _machine.SoftwareMixer.UnlockMixerThread();
    }
}
