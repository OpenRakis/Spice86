namespace Spice86.Core.Emulator.OperatingSystem.Structures;

using Microsoft.Win32.SafeHandles;

using Spice86.Core.Emulator.Memory;

using System.Security.Cryptography;

/// <summary>
/// Represents a file that has been opened by DOS.
/// </summary>
public class DosFile : VirtualFileBase {
    private readonly int _descriptor;
    private readonly List<MemoryRange> _loadedMemoryRanges = new();
    private readonly Stream _randomAccessStream;

    /// <summary>
    /// Initializes a new instance of the <see cref="DosFile"/> class.
    /// </summary>
    /// <param name="name">The name of the file.</param>
    /// <param name="descriptor">The file descriptor used by DOS.</param>
    /// <param name="randomAccessFile">The stream used for random access to the file.</param>
    public DosFile(string name, int descriptor, Stream randomAccessFile) {
        Name = name;
        _descriptor = descriptor;
        _randomAccessStream = randomAccessFile;
    }

    /// <summary>
    /// Adds a memory range to the list of loaded memory ranges for the file.
    /// </summary>
    /// <param name="memoryRange">The memory range to add.</param>
    public void AddMemoryRange(MemoryRange memoryRange) {
        for (int i = 0; i < _loadedMemoryRanges.Count; i++) {
            MemoryRange loadMemoryRange = _loadedMemoryRanges[i];
            if (loadMemoryRange.StartAddress == memoryRange.StartAddress && loadMemoryRange.EndAddress == memoryRange.EndAddress) {
                // Same, nothing to do
                return;
            }

            if (loadMemoryRange.IsInRange(memoryRange.StartAddress, memoryRange.EndAddress)) {
                // Fuse
                loadMemoryRange.StartAddress = Math.Min(loadMemoryRange.StartAddress, memoryRange.StartAddress);
                loadMemoryRange.EndAddress = Math.Max(loadMemoryRange.EndAddress, memoryRange.EndAddress);
                return;
            }

            if (loadMemoryRange.EndAddress + 1 == memoryRange.StartAddress) {
                // We are the next block, extend
                loadMemoryRange.EndAddress = memoryRange.EndAddress;
                return;
            }
        }

        _loadedMemoryRanges.Add(memoryRange);
    }

    /// <summary>
    /// Gets the file descriptor used by DOS.
    /// </summary>
    public int Descriptor => _descriptor;

    /// <summary>
    /// Gets a list of memory ranges that have been loaded for the file.
    /// </summary>
    public IList<MemoryRange> LoadedMemoryRanges => _loadedMemoryRanges;

    /// <summary>
    /// Full path of the host file, or <see langword="null"/> when the content does not come from one.
    /// </summary>
    internal string? HostPath => (_randomAccessStream as FileStream)?.Name;

    /// <summary>
    /// Returns whether the host file at <see cref="HostPath"/> is still the open one. It can be another one after
    /// a rename or a deletion, which Windows refuses while the file is open and other systems allow. Linux tells
    /// the two files apart when /proc is available. Otherwise, only their sizes and times do.
    /// </summary>
    internal bool IsStillAtHostPath() {
        if (System.OperatingSystem.IsWindows() || _randomAccessStream is not FileStream fileStream) {
            return true;
        }
        // First, as it writes pending data, which changes the size and the times.
        SafeFileHandle handle = fileStream.SafeFileHandle;
        try {
            using SafeFileHandle current = File.OpenHandle(fileStream.Name, FileMode.Open,
                fileStream.CanRead ? FileAccess.Read : FileAccess.Write, FileShare.ReadWrite);
            if (System.OperatingSystem.IsLinux() && GetLinuxPath(handle) is { } path) {
                return GetLinuxPath(current) == path;
            }
            return RandomAccess.GetLength(current) == RandomAccess.GetLength(handle) &&
                File.GetLastWriteTimeUtc(current) == File.GetLastWriteTimeUtc(handle) &&
                File.GetCreationTimeUtc(current) == File.GetCreationTimeUtc(handle);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return false;
        }
    }

    /// <summary>
    /// Returns where Linux says the open file is now, or <see langword="null"/> when /proc is not available. The
    /// path of a deleted file ends with a mark.
    /// </summary>
    private static string? GetLinuxPath(SafeFileHandle handle) =>
        new FileInfo($"/proc/self/fd/{handle.DangerousGetHandle()}").LinkTarget;

    /// <summary>
    /// Returns the SHA-256 of a content held in memory, or <see langword="null"/> for a host file. The position
    /// does not change.
    /// </summary>
    internal string? ComputeContentHash() {
        if (_randomAccessStream is FileStream) {
            return null;
        }
        long position = _randomAccessStream.Position;
        _randomAccessStream.Position = 0;
        string hash = Convert.ToHexString(SHA256.HashData(_randomAccessStream));
        _randomAccessStream.Position = position;
        return hash;
    }

    public virtual bool IsOnReadOnlyMedium { get; }

    public ushort Time { get; set; }

    public ushort Date { get; set; }

    public byte Flags { get; set; }

    public byte Drive { get; set; } = 0xff; //unset
    public ushort DeviceInformation { get; set; }
    public override string Name { get; set; }
    public override bool CanRead => _randomAccessStream.CanRead;
    public override bool CanSeek => _randomAccessStream.CanSeek;
    public override bool CanWrite => _randomAccessStream.CanWrite;
    public override long Length => _randomAccessStream.Length;

    public override long Position {
        get => _randomAccessStream.Position;
        set => _randomAccessStream.Position = value;
    }
    /// <summary>
    /// Closes the file.
    /// </summary>
    public override void Close() {
        _randomAccessStream.Close();
    }

    public override void Flush() {
        _randomAccessStream.Flush();
    }

    public override int Read(byte[] buffer, int offset, int count) {
        return _randomAccessStream.Read(buffer, offset, count);
    }

    public override void SetLength(long value) {
        _randomAccessStream.SetLength(value);
    }

    public override void Write(byte[] buffer, int offset, int count) {
        _randomAccessStream.Write(buffer, offset, count);
    }

    public override long Seek(long offset, SeekOrigin origin) {
        return _randomAccessStream.Seek(offset, origin);
    }
}
