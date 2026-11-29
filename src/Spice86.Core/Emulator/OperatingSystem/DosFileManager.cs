using Microsoft.Extensions.Logging;
namespace Spice86.Core.Emulator.OperatingSystem;


using Spice86.Core.Emulator.CPU;
using Spice86.Core.Emulator.Memory;
using Spice86.Core.Emulator.OperatingSystem.Devices;
using Spice86.Core.Emulator.OperatingSystem.Enums;
using Spice86.Core.Emulator.OperatingSystem.Structures;
using Spice86.Core.Emulator.VM.Clock;
using Spice86.Shared.Emulator.Errors;
using Spice86.Shared.Emulator.Memory;
using Spice86.Shared.Interfaces;
using Spice86.Shared.Utils;

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text;

/// <summary>
/// The class that implements DOS file operations, such as finding files,
/// allocating file handles, and updating the Disk Transfer Area.
/// </summary>
public class DosFileManager {
    private const int ExtDeviceBit = 0x0200;
    public const ushort MaxOpenFilesPerProcess = 0x14;
    private static readonly char[] _directoryChars = {
        DosDriveManager.DirectorySeparatorChar,
        DosDriveManager.AltDirectorySeparatorChar };

    private readonly DosDriveManager _dosDriveManager;

    private readonly ILogger _loggerService;

    private ushort _diskTransferAreaAddressOffset;

    private ushort _diskTransferAreaAddressSegment;

    private readonly IMemory _memory;

    private readonly DosDriveManager _driveManager;

    private class FileSearchPrivateData {
        public FileSearchPrivateData(string fileSpec, int index, ushort searchAttributes, bool isFcbSearch) {
            FileSpec = fileSpec;
            Index = index;
            SearchAttributes = searchAttributes;
            IsFcbSearch = isFcbSearch;
        }

        public string FileSpec { get; set; }

        public int Index { get; set; }

        public ushort SearchAttributes { get; init; }

        public bool IsFcbSearch { get; init; }
    }

    private readonly Dictionary<uint, FileSearchPrivateData> _activeFileSearches = new();

    private readonly DosStringDecoder _dosStringDecoder;

    /// <summary>
    /// All the files opened by DOS.
    /// </summary>
    public VirtualFileBase?[] OpenFiles { get; } = new VirtualFileBase[0xFF];

    /// <summary>
    /// Closes every file DOS currently has open, releasing the host file handles
    /// so the host files can be deleted on Windows.
    /// </summary>
    public void CloseAllOpenFiles() {
        foreach (VirtualFileBase? openFile in OpenFiles) {
            if (openFile is not null) {
                openFile.Close();
            }
        }
    }

    private readonly byte[] _jobFileTableReferenceCounts = new byte[0xFF];
    private readonly uint[] _characterDevicePositions = new uint[0xFF];

    private readonly IList<IVirtualDevice> _dosVirtualDevices;
    private readonly IEmulatedClock _emulatedClock;

    /// <summary>
    /// Initializes a new instance.
    /// </summary>
    /// <param name="memory">The memory bus.</param>
    /// <param name="dosStringDecoder">A helper class to encode/decode DOS strings.</param>
    /// <param name="dosDriveManager">The class used to manage folders mounted as DOS drives.</param>
    /// <param name="loggerService">The logger service implementation.</param>
    /// <param name="dosVirtualDevices">The virtual devices from the DOS kernel.</param>
    /// <param name="emulatedClock">The emulated clock stamped on files the DOS creates.</param>
    public DosFileManager(IMemory memory, DosStringDecoder dosStringDecoder,
        DosDriveManager dosDriveManager, ILogger loggerService, IList<IVirtualDevice> dosVirtualDevices,
        IEmulatedClock emulatedClock) {
        _loggerService = loggerService;
        _dosStringDecoder = dosStringDecoder;
        _driveManager = dosDriveManager;
        _memory = memory;
        _dosDriveManager = dosDriveManager;
        _dosVirtualDevices = dosVirtualDevices;
        _emulatedClock = emulatedClock;
    }

    /// <summary>
    /// Gets the file or device at the stdout handle (1), respecting batch redirection.
    /// </summary>
    public VirtualFileBase? Stdout => OpenFiles[(ushort)DosStandardHandle.Stdout];

    /// <summary>
    /// Gets the file or device at the stdin handle (0), respecting batch redirection.
    /// </summary>
    public VirtualFileBase? Stdin => OpenFiles[(ushort)DosStandardHandle.Stdin];

    /// <summary>
    /// Checks whether input is available on a file handle.
    /// For character devices, checks the device information bits.
    /// For regular files, checks whether the file position is before the end.
    /// </summary>
    public bool IsInputAvailable(VirtualFileBase? file) {
        if (file is IVirtualDevice device && (device.Information & 0x8000) > 0) {
            return (device.Information & 0x40) == 0;
        }
        if (file != null) {
            return file.Position < file.Length;
        }
        return false;
    }

    /// <summary>
    /// Gets the device file handle of the first open character device with the specified attributes.
    /// </summary>
    /// <param name="attributes">The device attributes, such as <see cref="DeviceAttributes.CurrentStdin"/>. <br/>
    /// There can be several.</param>
    /// <param name="device">The DOS device if found, or <c>null</c> if not found.</param>
    /// <returns>Whether the DOS Device was found.</returns>
    public bool TryGetOpenDeviceWithAttributes<T>(DeviceAttributes attributes,
        [NotNullWhen(true)] out T? device) where T : IVirtualDevice {
        device = OpenFiles.OfType<T>().FirstOrDefault(x => x is
            CharacterDevice device &&
            device.Header.Attributes.HasFlag(attributes));
        return device is not null;
    }

    /// <summary>
    /// Closes a file handle.
    /// </summary>
    /// <param name="fileHandle">The file handle to an open file.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    /// <exception cref="UnrecoverableException">If the host OS refuses to close the file.</exception>
    public DosFileOperationResult CloseFileOrDevice(ushort fileHandle) {
        if (GetOpenFile(fileHandle) is not DosFile file) {
            return FileNotOpenedError(fileHandle);
        }

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Closed {ClosedFileName}, file was loaded in ram in those addresses: {ClosedFileAddresses}",
                file.Name, file.LoadedMemoryRanges);
        }

        SetOpenFile(fileHandle, null);
        byte refCount = (byte)CountHandles(file);
        try {
            if (refCount == 0) {
                // Only close the file if no other handle to it exist.
                file.Close();
            }
        } catch (IOException e) {
            throw new UnrecoverableException("IOException while closing file", e);
        }

        return DosFileOperationResult.NoValueWithRefCount(refCount);
    }

    /// <summary>
    /// Flushes a file's buffered data without closing it or changing its position.
    /// Character devices have no file data to commit.
    /// </summary>
    /// <param name="fileHandle">The system file table handle.</param>
    /// <returns>The operation result, or an invalid-handle error if the handle is not open.</returns>
    /// <exception cref="UnrecoverableException">If the host OS refuses to flush the file.</exception>
    public DosFileOperationResult CommitFile(ushort fileHandle) {
        VirtualFileBase? file = GetOpenFile(fileHandle);
        if (file is null) {
            return FileNotOpenedError(fileHandle);
        }
        if (file is DosFile dosFile) {
            try {
                dosFile.Flush();
            } catch (IOException e) {
                throw new UnrecoverableException("IOException while committing file", e);
            }
        }
        return DosFileOperationResult.NoValue();
    }

    /// <summary>
    /// Creates a file and returns the handle to the file.
    /// </summary>
    /// <param name="fileName">The target file name.</param>
    /// <param name="fileAttribute">The file system attributes to set on the new file.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    /// <exception cref="UnrecoverableException"></exception>
    public DosFileOperationResult CreateFileUsingHandle(string fileName, ushort fileAttribute) {
        CharacterDevice? device = _dosVirtualDevices.OfType<CharacterDevice>()
            .FirstOrDefault(device => device.IsName(fileName));
        if (device is not null) {
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("Opening device {FileName}", fileName);
            }
            return OpenDevice(device);
        }

        if (IsReadOnlyDosPath(fileName)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        string? newHostFilePath = _driveManager.ResolveNewFilePath(fileName);
        if (string.IsNullOrWhiteSpace(newHostFilePath)) {
            return PathNotFoundError(fileName);
        }

        FileStream? testFileStream = null;
        try {
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("Creating file using handle: {PrefixedPath} with {Attributes}",
                    newHostFilePath, fileAttribute);
            }

            // PYRO2 opens a file and re-creates it again.
            // Ensure we close it if it was opened first,
            // in order to avoid an exception
            for (ushort i = 0; i < OpenFiles.Length; i++) {
                VirtualFileBase? virtualFile = OpenFiles[i];
                if (virtualFile is DosFile dosFile) {
                    string? openHostFilePath = _driveManager.GetFullHostPathFromDosOrDefault(dosFile.Name);
                    if (string.Equals(openHostFilePath, newHostFilePath, StringComparison.OrdinalIgnoreCase)) {
                        CloseFileOrDevice(i);
                    }
                }
            }

            testFileStream = File.Create(newHostFilePath);
            File.SetAttributes(newHostFilePath, (FileAttributes)fileAttribute);
            SetFileTimesToEmulatedClock(newHostFilePath);
        } catch (IOException e) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning(e, "Error while creating a file using a handle with {FileName} and {FileAttribute}",
                    fileName, fileAttribute);
            }
            return PathNotFoundError(fileName);
        } finally {
            testFileStream?.Dispose();
        }

        return OpenFileInternal(fileName, newHostFilePath, FileAccessMode.ReadWrite);
    }

    /// <summary>Stamps a host file the DOS just created with the emulated DOS clock, so DOS-visible
    /// file date and time follow the emulated time like a real DOS file timestamp.</summary>
    /// <param name="hostFilePath">Path of the host file to stamp.</param>
    private void SetFileTimesToEmulatedClock(string hostFilePath) {
        DateTime dosNow = _emulatedClock.CurrentDateTime.UtcDateTime;
        File.SetCreationTimeUtc(hostFilePath, dosNow);
        File.SetLastWriteTimeUtc(hostFilePath, dosNow);
    }

    /// <summary>
    /// Gets another file handle for the same file
    /// </summary>
    /// <param name="fileHandle">The handle to a file.</param>
    /// <param name="newHandle">The new handle to a file.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult ForceDuplicateFileHandle(ushort fileHandle, ushort newHandle) {
        if (fileHandle == newHandle) {
            return DosFileOperationResult.LogError(DosErrorCode.InvalidHandle);
        }
        // Out of range in our array
        if (!IsHandleInRange(newHandle)) {
            return DosFileOperationResult.LogError(DosErrorCode.InvalidHandle);
        }
        // New handle is already opened
        if (OpenFiles[newHandle] != null) {
            return DosFileOperationResult.LogError(DosErrorCode.InvalidHandle);
        }
        // Open it and assign it to a var named file.
        // Should always pass: we already called IsValidFileHandle for our own error code.
        if (GetOpenFile(fileHandle) is not VirtualFileBase file) {
            return FileNotOpenedError(fileHandle);
        }
        if (newHandle < OpenFiles.Length && OpenFiles[newHandle] != null) {
            CloseFileOrDevice(newHandle);
        }
        SetOpenFile(newHandle, file);
        return DosFileOperationResult.NoValue();
    }

    /// <summary>
    /// Gets another file handle for the same file
    /// </summary>
    /// <param name="fileHandle">The handle to a file.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult DuplicateFileHandle(ushort fileHandle) {
        if (GetOpenFile(fileHandle) is not VirtualFileBase file) {
            return FileNotOpenedError(fileHandle);
        }

        int? freeIndex = FindNextFreeFileIndex();
        if (freeIndex == null) {
            return NoFreeHandleError();
        }

        ushort dosIndex = (ushort)freeIndex.Value;
        SetOpenFile(dosIndex, file);
        return DosFileOperationResult.Value16(dosIndex);
    }

    /// <summary>
    /// Returns the first matching file in the DTA using the extended format (ASCIIZ 8.3 filename at offset 0x1E),
    /// according to the <paramref name="fileSpec"/>. Used by INT 21h AH=4Eh.
    /// </summary>
    /// <param name="fileSpec">a filename with ? when any character can match or * when multiple characters can match.
    /// Case is insensitive</param>
    /// <param name="searchAttributes">The MS-DOS file attributes, such as Directory.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult FindFirstMatchingFile(string fileSpec, ushort searchAttributes) {
        return FindFirstMatchingFileInternal(fileSpec, searchAttributes, isFcbSearch: false);
    }

    /// <summary>
    /// Returns the first matching file in the DTA using FCB format (drive + 8.3 space-padded name),
    /// according to the <paramref name="fileSpec"/>. Used by INT 21h AH=11h.
    /// </summary>
    /// <param name="fileSpec">a filename with ? when any character can match or * when multiple characters can match.
    /// Case is insensitive</param>
    /// <param name="searchAttributes">The MS-DOS file attributes, such as Directory.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult FcbFindFirstMatchingFile(string fileSpec, ushort searchAttributes) {
        return FindFirstMatchingFileInternal(fileSpec, searchAttributes, isFcbSearch: true);
    }

    private DosFileOperationResult FindFirstMatchingFileInternal(string fileSpec, ushort searchAttributes, bool isFcbSearch) {
        if (string.IsNullOrWhiteSpace(fileSpec)) {
            return PathNotFoundError(fileSpec);
        }

        DosDiskTransferArea dta = GetDosDiskTransferArea();
        dta.SearchId = GenerateNewKey();

        DosFileAttributes dosSearchAttributes = (DosFileAttributes)searchAttributes;
        if (dosSearchAttributes.HasFlag(DosFileAttributes.VolumeId)) {
            return FindVolumeLabel(dta, fileSpec, searchAttributes, isFcbSearch);
        }

        if (_dosVirtualDevices.OfType<CharacterDevice>().SingleOrDefault(
            x => x.IsName(fileSpec)) is { } characterDevice) {
            if (isFcbSearch) {
                UpdateDosTransferAreaWithFcbResult(dta, characterDevice.Name, 0, 0, 0, 0);
            } else {
                UpdateDosTransferAreaWithDeviceMatch(dta, characterDevice.Name);
            }
            _activeFileSearches.Add(dta.SearchId, new(characterDevice.Name, 1, searchAttributes, isFcbSearch));
            return DosFileOperationResult.NoValue();
        }

        if (IsOnlyADosDriveRoot(fileSpec)) {
            return DosFileOperationResult.LogError(DosErrorCode.NoMoreFiles);
        }

        if (TryGetVirtualMatches(fileSpec, searchAttributes, out List<DosContentEntry>? virtualMatches) &&
            virtualMatches is not null) {
            if (virtualMatches.Count == 0) {
                return DosFileOperationResult.LogError(DosErrorCode.NoMoreFiles);
            }
            if (isFcbSearch) {
                UpdateDosTransferAreaWithFcbContentMatch(dta, virtualMatches[0], fileSpec);
            } else {
                UpdateDosTransferAreaWithContentMatch(dta, virtualMatches[0]);
            }
            _activeFileSearches.Add(dta.SearchId, new(fileSpec, 1, searchAttributes, isFcbSearch));
            return DosFileOperationResult.NoValue();
        }

        if (!GetSearchFolder(fileSpec, out string? searchFolder)) {
            return DosFileOperationResult.LogError(DosErrorCode.PathNotFound);
        }

        EnumerationOptions enumerationOptions = GetEnumerationOptions(searchAttributes);

        try {
            string searchPattern = GetFileSpecWithoutSubFolderOrDriveInIt(fileSpec) ?? fileSpec;
            // DOS convention: bare * (no dot) is equivalent to *.* — match all files
            if (string.Equals(searchPattern, "*", StringComparison.Ordinal)) {
                searchPattern = "*.*";
            }

            string[] matchingPaths =
                _driveManager.FindFilesUsingWildCmp(searchFolder, searchPattern, enumerationOptions).ToArray();

            if (matchingPaths.Length == 0) {
                return DosFileOperationResult.LogError(DosErrorCode.NoMoreFiles);
            }

            if (isFcbSearch) {
                UpdateDosTransferAreaWithFcbFileMatch(dta, matchingPaths[0], searchFolder, fileSpec);
            } else {
                UpdateDosTransferAreaWithFileMatch(dta, fileSpec, matchingPaths[0], searchFolder);
            }

            _activeFileSearches.Add(dta.SearchId, new(fileSpec, 1, searchAttributes, isFcbSearch));
            return DosFileOperationResult.NoValue();

        } catch (Exception e) when (e is UnauthorizedAccessException or
            IOException or PathTooLongException or DirectoryNotFoundException
            or ArgumentException) {
            if (_loggerService.IsEnabled(LogLevel.Error)) {
                _loggerService.LogError(e, "Error while walking path {SearchFolder} or getting attributes",
                    searchFolder);
            }
        }
        return DosFileOperationResult.LogError(DosErrorCode.PathNotFound);
    }

    /// <summary>
    /// Lists the find first / find next searches that have not ended, in search ID order.
    /// </summary>
    internal ImmutableArray<DosFileSearchState> CaptureFileSearches() {
        return _activeFileSearches
            .OrderBy(static pair => pair.Key)
            .Select(static pair => new DosFileSearchState(pair.Key, pair.Value.FileSpec, pair.Value.Index,
                pair.Value.SearchAttributes, pair.Value.IsFcbSearch))
            .ToImmutableArray();
    }

    /// <summary>
    /// Replaces the searches that have not ended with the given ones.
    /// </summary>
    internal void RestoreFileSearches(ImmutableArray<DosFileSearchState> searches) {
        _activeFileSearches.Clear();
        foreach (DosFileSearchState search in searches) {
            _activeFileSearches.Add(search.SearchId, new FileSearchPrivateData(search.FileSpec, search.Index,
                search.SearchAttributes, search.IsFcbSearch));
        }
    }

    /// <summary>
    /// Captures the open file table: the device or disk file in each slot, the positions and the reference counts.
    /// </summary>
    /// <remarks>
    /// Data the program wrote and the host did not get yet is written to the host files, so a copy of them made
    /// after the capture is complete. Data read ahead is dropped, as a restored file has none. The state of batch
    /// files, such as their redirections, and the memory ranges the files were loaded in are not part of the state.
    /// </remarks>
    /// <returns>The captured state. It holds no host handle and no host path outside the mounted drives.</returns>
    /// <exception cref="InvalidOperationException">
    /// A slot holds a file that <see cref="RestoreOpenFiles"/> could not open again: it is closed, no path on a
    /// mounted drive leads to it (its disk was changed, or it was renamed or deleted), or it is neither a disk file
    /// nor a device of the DOS kernel.
    /// </exception>
    /// <exception cref="IOException">The host refused the data the program wrote.</exception>
    /// <exception cref="UnauthorizedAccessException">The host denied access to a file it had to write to.</exception>
    public DosOpenFilesState CaptureOpenFiles() {
        List<DosFile> diskFiles = new();
        ImmutableArray<DosDiskFileState>.Builder diskFileStates = ImmutableArray.CreateBuilder<DosDiskFileState>();
        ImmutableArray<DosOpenFileSlotState>.Builder slots = ImmutableArray.CreateBuilder<DosOpenFileSlotState>();
        for (int i = 0; i < OpenFiles.Length; i++) {
            if (OpenFiles[i] is not VirtualFileBase openFile) {
                continue;
            }
            byte slot = (byte)i;
            string? deviceName = null;
            int? diskFileIndex = null;
            if (openFile is DosFile diskFile) {
                int index = diskFiles.IndexOf(diskFile);
                if (index < 0) {
                    index = diskFiles.Count;
                    diskFiles.Add(diskFile);
                    diskFileStates.Add(CaptureDiskFile(slot, diskFile));
                }
                diskFileIndex = index;
            } else if (ReferenceEquals(FindDevice(openFile.Name), openFile)) {
                deviceName = openFile.Name;
            } else {
                throw new InvalidOperationException(
                    $"Slot {slot} of the open file table holds '{openFile.Name}', which is not a DOS device or disk file.");
            }
            slots.Add(new DosOpenFileSlotState(slot, deviceName, diskFileIndex, GetHandleReferenceCount(slot),
                _characterDevicePositions[slot]));
        }
        FlushDiskFiles();
        return new DosOpenFilesState(diskFileStates.ToImmutable(), slots.ToImmutable());
    }

    /// <summary>
    /// Replaces the open file table with a captured one. The captured disk files are opened again from the mounted
    /// drives, and all the disk files open before the call are closed.
    /// </summary>
    /// <remarks>
    /// The content of the files is not restored. A caller that restores host files calls
    /// <see cref="CloseAllOpenFiles"/>, then restores the host files, then calls this method, and runs no emulated
    /// code in between. Otherwise, data the program wrote and the host did not get yet is written over the restored
    /// content. Files are never created, and a file changed on the host is opened as it is. The same drives must
    /// be mounted as at capture.
    /// </remarks>
    /// <param name="state">State captured by <see cref="CaptureOpenFiles"/>.</param>
    /// <exception cref="InvalidOperationException">
    /// A captured file or device is missing, the content of a file from a disk image or a memory drive changed, the
    /// host refuses to open a file or to take the data written to one, or the state is not valid. The open file table and the files in it stay as they are, except that written
    /// data may have reached the host and data read ahead may have been dropped.
    /// </exception>
    public void RestoreOpenFiles(DosOpenFilesState state) {
        List<DosFile> diskFiles = new();
        VirtualFileBase[] slotFiles;
        bool isReady = false;
        try {
            CheckOpenFilesState(state);
            FlushDiskFiles();
            foreach (DosDiskFileState diskFile in state.DiskFiles) {
                DosFile reopened = ReopenDiskFile(diskFile);
                diskFiles.Add(reopened);
                reopened.Position = diskFile.Position;
            }
            slotFiles = state.Slots.Select(slot => GetSlotFile(slot, diskFiles)).ToArray();
            isReady = true;
        } catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException
            or UnauthorizedAccessException) {
            throw new InvalidOperationException($"The open files cannot be restored: {e.Message}", e);
        } finally {
            if (!isReady) {
                CloseDiskFiles(diskFiles);
            }
        }

        DosFile[] replacedFiles = OpenFiles.OfType<DosFile>().Distinct().ToArray();
        for (int i = 0; i < OpenFiles.Length; i++) {
            SetOpenFile((ushort)i, null);
        }
        for (int i = 0; i < slotFiles.Length; i++) {
            DosOpenFileSlotState slot = state.Slots[i];
            SetOpenFile(slot.Slot, slotFiles[i]);
            _jobFileTableReferenceCounts[slot.Slot] = slot.ReferenceCount;
            _characterDevicePositions[slot.Slot] = slot.DevicePosition;
        }
        CloseDiskFiles(replacedFiles);
    }

    private static void CheckOpenFilesState(DosOpenFilesState state) {
        if (state.DiskFiles.IsDefault || state.Slots.IsDefault) {
            throw new InvalidOperationException("The state has no list of disk files or no list of slots.");
        }
        if (state.DiskFiles.Any(diskFile => diskFile?.Name is null || diskFile.FullDosPath is null)) {
            throw new InvalidOperationException("A disk file of the state has no name or no path.");
        }
        if (state.Slots.DistinctBy(slot => slot.Slot).Count() != state.Slots.Length) {
            throw new InvalidOperationException("The state holds a slot twice.");
        }
        HashSet<int?> usedDiskFiles = state.Slots.Select(slot => slot.DiskFileIndex).ToHashSet();
        for (int i = 0; i < state.DiskFiles.Length; i++) {
            if (!usedDiskFiles.Contains(i)) {
                throw new InvalidOperationException($"No slot uses '{state.DiskFiles[i].FullDosPath}'.");
            }
        }
    }

    private static void CloseDiskFiles(IEnumerable<DosFile> diskFiles) {
        foreach (DosFile diskFile in diskFiles) {
            diskFile.Close();
        }
    }

    private void FlushDiskFiles() {
        foreach (DosFile diskFile in OpenFiles.OfType<DosFile>()) {
            if (diskFile.CanRead || diskFile.CanWrite) {
                diskFile.Flush();
            }
        }
    }

    private VirtualFileBase? FindDevice(string name) {
        return _dosVirtualDevices.OfType<VirtualFileBase>().FirstOrDefault(device => device.IsName(name));
    }

    private DosDiskFileState CaptureDiskFile(byte slot, DosFile diskFile) {
        FileAccess access = 0;
        if (diskFile.CanRead) {
            access |= FileAccess.Read;
        }
        if (diskFile.CanWrite) {
            access |= FileAccess.Write;
        }
        if (access == 0) {
            throw new InvalidOperationException(
                $"Slot {slot} of the open file table holds '{diskFile.Name}', which is closed.");
        }
        string fullDosPath = _dosDriveManager.GetDosPathToReopen(diskFile) ?? throw new InvalidOperationException(
            $"Slot {slot} of the open file table holds '{diskFile.Name}', which no path on a mounted drive leads to.");
        DosDiskFileState state = new(diskFile.Name, fullDosPath, access, diskFile.Position, diskFile.Descriptor,
            diskFile.Drive, diskFile.DeviceInformation, diskFile.Flags, diskFile.Date, diskFile.Time,
            diskFile.ComputeContentHash());
        if (state.ContentHash is not null) {
            // The disk in the drive can be another one, with a file of the same name.
            ReopenDiskFile(state).Close();
        }
        return state;
    }

    private DosFile ReopenDiskFile(DosDiskFileState state) {
        if (state.Position < 0) {
            throw new InvalidOperationException($"The position of '{state.FullDosPath}' is negative.");
        }
        Stream stream = _dosDriveManager.Reopen(state.FullDosPath, state.Access);
        DosFile diskFile = new(state.Name, state.Descriptor, stream) {
            Drive = state.Drive,
            DeviceInformation = state.DeviceInformation,
            Flags = state.Flags,
            Date = state.Date,
            Time = state.Time
        };
        if (diskFile.ComputeContentHash() != state.ContentHash) {
            diskFile.Close();
            throw new InvalidOperationException($"'{state.FullDosPath}' is not the file that was open.");
        }
        return diskFile;
    }

    private VirtualFileBase GetSlotFile(DosOpenFileSlotState slot, List<DosFile> diskFiles) {
        if (!IsHandleInRange(slot.Slot)) {
            throw new InvalidOperationException($"Slot {slot.Slot} is not in the open file table.");
        }
        if (slot is { DeviceName: { } deviceName, DiskFileIndex: null }) {
            return FindDevice(deviceName) ??
                throw new InvalidOperationException($"There is no DOS device '{deviceName}'.");
        }
        if (slot is { DeviceName: null, DiskFileIndex: { } index } && index >= 0 && index < diskFiles.Count) {
            return diskFiles[index];
        }
        throw new InvalidOperationException($"Slot {slot.Slot} does not name one device or one disk file of the state.");
    }

    private uint GenerateNewKey() {
        if (_activeFileSearches.Count == 0) {
            return 0;
        }

        return (uint)_activeFileSearches.Keys.Count;
    }

    private bool GetSearchFolder(string fileSpec, [NotNullWhen(true)] out string? searchFolder) {
        string subFolderName = GetSubFoldersInFileSpec(fileSpec) ?? ".";
        searchFolder = _driveManager.GetFullHostPathFromDosOrDefault(subFolderName);
        return searchFolder is not null;
    }

    private bool TryGetVirtualMatches(string fileSpec, ushort searchAttributes,
        out List<DosContentEntry>? matches) {
        matches = null;
        string subFolderName = GetSubFoldersInFileSpec(fileSpec) ?? ".";
        if (!_dosDriveManager.TryGetDirectoryEntries(subFolderName, out IReadOnlyList<DosContentEntry> entries)) {
            return false;
        }

        string searchPattern = GetFileSpecWithoutSubFolderOrDriveInIt(fileSpec) ?? fileSpec;
        if (string.Equals(searchPattern, "*", StringComparison.Ordinal)) {
            searchPattern = "*.*";
        }
        matches = entries
            .Where(entry => MatchesSearchAttributes(entry, searchAttributes))
            .Where(entry => DosDriveManager.WildFileCmp(entry.Name, searchPattern))
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return true;
    }

    private static bool MatchesSearchAttributes(DosContentEntry entry, ushort searchAttributes) {
        DosFileAttributes attributes = entry.Attributes;
        if (searchAttributes == 0) {
            return !entry.IsDirectory && !attributes.HasFlag(DosFileAttributes.Hidden) &&
                !attributes.HasFlag(DosFileAttributes.System);
        }
        DosFileAttributes requested = (DosFileAttributes)searchAttributes;
        if (entry.IsDirectory && !requested.HasFlag(DosFileAttributes.Directory)) {
            return false;
        }
        if (attributes.HasFlag(DosFileAttributes.Hidden) && !requested.HasFlag(DosFileAttributes.Hidden)) {
            return false;
        }
        if (attributes.HasFlag(DosFileAttributes.System) && !requested.HasFlag(DosFileAttributes.System)) {
            return false;
        }
        return true;
    }

    private static void UpdateDosTransferAreaWithContentMatch(DosDiskTransferArea dta, DosContentEntry entry) {
        dta.FileAttributes = (byte)entry.Attributes;
        dta.FileDate = ToDosDate(entry.CreationTimeUtc.ToLocalTime());
        dta.FileTime = ToDosTime(entry.CreationTimeUtc.ToLocalTime());
        dta.FileSize = entry.Size;
        string parentDir = !string.IsNullOrWhiteSpace(entry.HostPath) ? Path.GetDirectoryName(entry.HostPath) ?? string.Empty : string.Empty;
        dta.FileName = DosDriveManager.GetShortFileName(entry.Name, parentDir);
    }

    private static void UpdateDosTransferAreaWithFcbContentMatch(DosDiskTransferArea dta,
        DosContentEntry entry, string fileSpec) {
        string name = Path.GetFileNameWithoutExtension(entry.Name);
        string extension = Path.GetExtension(entry.Name).TrimStart('.');
        byte driveNumber = fileSpec.Length >= 2 && fileSpec[1] == DosDriveManager.VolumeSeparatorChar
            ? (byte)(DosDriveManager.GetDriveIndex(fileSpec[0]) + 1)
            : (byte)0;
        UpdateDosTransferAreaWithFcbResult(dta, name, extension, (byte)entry.Attributes,
            ToDosDate(entry.CreationTimeUtc.ToLocalTime()), ToDosTime(entry.CreationTimeUtc.ToLocalTime()),
            entry.Size, driveNumber);
    }

    private static string? GetSubFoldersInFileSpec(string fileSpec) {
        int index = fileSpec.LastIndexOfAny(_directoryChars);
        if (index != -1) {
            return fileSpec[..index];
        }
        return null;
    }


    private static string? GetFileSpecWithoutSubFolderOrDriveInIt(string fileSpec) {
        int index = fileSpec.LastIndexOfAny(_directoryChars);
        if (index == -1) {
            index = fileSpec.LastIndexOfAny([DosDriveManager.VolumeSeparatorChar]);
        }
        if (index != -1) {
            int indexIncludingDirChar = index + 1;
            return fileSpec[indexIncludingDirChar..];
        }
        return null;
    }

    private void UpdateActiveSearch(uint key, string fileSpec) {
        if (_activeFileSearches.TryGetValue(key, out FileSearchPrivateData? search)) {
            search.FileSpec = fileSpec;
            _activeFileSearches[key] = search;
        }
    }

    private static bool IsOnlyADosDriveRoot(string filePath) =>
        filePath.Length == 3 && (filePath[2] == DosDriveManager.DirectorySeparatorChar ||
        filePath[2] == DosDriveManager.AltDirectorySeparatorChar);

    private EnumerationOptions GetEnumerationOptions(ushort attributes) {
        EnumerationOptions enumerationOptions = new() {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            MatchCasing = MatchCasing.CaseInsensitive,
            MatchType = MatchType.Win32
        };

        if (attributes == 0) {
            enumerationOptions.AttributesToSkip = FileAttributes.System | FileAttributes.Hidden;
            return enumerationOptions;
        }

        DosFileAttributes attributesToInclude = (DosFileAttributes)attributes;

        FileAttributes attributesToSkip = 0;

        if (!attributesToInclude.HasFlag(DosFileAttributes.Directory)) {
            attributesToSkip |= FileAttributes.Directory;
        }
        if (!attributesToInclude.HasFlag(DosFileAttributes.System)) {
            attributesToSkip |= FileAttributes.System;
        }
        if (!attributesToInclude.HasFlag(DosFileAttributes.Hidden)) {
            attributesToSkip |= FileAttributes.Hidden;
        }

        enumerationOptions.AttributesToSkip = attributesToSkip;

        return enumerationOptions;
    }

    /// <summary>
    /// Returns the next matching file in the DTA, according to the stored file spec.
    /// </summary>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult FindNextMatchingFile() {
        DosDiskTransferArea dta = GetDosDiskTransferArea();
        uint key = dta.SearchId;
        if (!_activeFileSearches.TryGetValue(key, out FileSearchPrivateData? search)) {
            return FileOperationErrorWithLog($"Call FindFirst first to initiate a search.",
                DosErrorCode.NoMoreFiles);
        }

        DosFileAttributes dosSearchAttributes = (DosFileAttributes)search.SearchAttributes;
        if (dosSearchAttributes.HasFlag(DosFileAttributes.VolumeId)) {
            _activeFileSearches.Remove(key);
            dta.SearchId = 0;
            return DosFileOperationResult.LogError(DosErrorCode.NoMoreFiles);
        }

        if (TryGetVirtualMatches(search.FileSpec, search.SearchAttributes, out List<DosContentEntry>? virtualMatches) &&
            virtualMatches is not null) {
            DosContentEntry? contentMatch = virtualMatches.ElementAtOrDefault(search.Index);
            if (contentMatch is null) {
                _activeFileSearches.Remove(key);
                dta.SearchId = 0;
                return FileOperationErrorWithLog("No more virtual files match the search", DosErrorCode.NoMoreFiles);
            }
            search.Index++;
            if (search.IsFcbSearch) {
                UpdateDosTransferAreaWithFcbContentMatch(dta, contentMatch, search.FileSpec);
            } else {
                UpdateDosTransferAreaWithContentMatch(dta, contentMatch);
            }
            UpdateActiveSearch(key, search.FileSpec);
            return DosFileOperationResult.NoValue();
        }

        if (!GetSearchFolder(search.FileSpec, out string? searchFolder)) {
            return FileOperationErrorWithLog("Search in an invalid folder",
                DosErrorCode.NoMoreFiles);
        }

        string searchPattern = GetFileSpecWithoutSubFolderOrDriveInIt(search.FileSpec) ?? search.FileSpec;
        // DOS convention: bare * (no dot) is equivalent to *.* — match all files
        if (string.Equals(searchPattern, "*", StringComparison.Ordinal)) {
            searchPattern = "*.*";
        }

        EnumerationOptions enumerationOptions = GetEnumerationOptions(search.SearchAttributes);
        string[] matchingFiles =
            _driveManager.FindFilesUsingWildCmp(searchFolder, searchPattern, enumerationOptions).ToArray();

        string? fileMatch = matchingFiles.ElementAtOrDefault(search.Index);
        if (matchingFiles.Length == 0 || fileMatch is null) {
            return FileOperationErrorWithLog($"No more files matching for {search.FileSpec} in path {searchFolder}",
                DosErrorCode.NoMoreFiles);
        }

        search.Index++;

        if (search.IsFcbSearch) {
            UpdateDosTransferAreaWithFcbFileMatch(dta, fileMatch, searchFolder, search.FileSpec);
        } else {
            UpdateDosTransferAreaWithFileMatch(dta, search.FileSpec, fileMatch, searchFolder);
        }
        UpdateActiveSearch(key, search.FileSpec);

        return DosFileOperationResult.NoValue();
    }

    /// <summary>
    /// The offset part of the segmented address to the DTA.
    /// </summary>
    public ushort DiskTransferAreaAddressOffset => _diskTransferAreaAddressOffset;

    /// <summary>
    /// The segment part of the segmented address to the DTA.
    /// </summary>
    public ushort DiskTransferAreaAddressSegment => _diskTransferAreaAddressSegment;

    /// <summary>
    /// Gets the current Disk Transfer Area structure.
    /// </summary>
    public DosDiskTransferArea DiskTransferArea => new(_memory, GetDiskTransferAreaPhysicalAddress());

    /// <summary>
    /// Seeks to specified location in file.
    /// </summary>
    /// <param name="originOfMove">Can be one of those values: <br/>
    /// 00 = beginning of file plus offset  (SEEK_SET) <br/>
    /// 01 = current location plus offset	(SEEK_CUR) <br/>
    /// 02 = end of file plus offset  (SEEK_END)
    /// </param>
    /// <param name="fileHandle">The handle to the file.</param>
    /// <param name="offset">Number of bytes to move.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult MoveFilePointerUsingHandle(SeekOrigin originOfMove, ushort fileHandle, int offset) {
        if (GetOpenFile(fileHandle) is not VirtualFileBase file) {
            return FileNotOpenedError(fileHandle);
        }

        if ((int)originOfMove > (int)SeekOrigin.End) {
            return DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid);
        }

        if (file is CharacterDevice) {
            return SeekCharacterDevice(fileHandle, originOfMove, offset);
        }

        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("Moving in file {FileMove}", file.Name);
        }
        try {
            long currentPosition = file.Position;
            if (_loggerService.IsEnabled(LogLevel.Debug)) {
                _loggerService.LogDebug("DOS Seek handle {Handle} {Origin} offset=0x{Offset:X8} before=0x{Before:X8}",
                    fileHandle, originOfMove, offset, currentPosition);
            }
            long newOffset = file.Seek(offset, originOfMove);
            _loggerService.LogDebug("DOS Seek handle {Handle} after=0x{After:X8}", fileHandle, newOffset);
            return DosFileOperationResult.Value32((uint)newOffset);
        } catch (IOException e) {
            if (_loggerService.IsEnabled(LogLevel.Error)) {
                _loggerService.LogError(e, "An error occurred while seeking file {Error}", e);
            }
            return DosFileOperationResult.LogError(DosErrorCode.InvalidHandle);
        }
    }

    /// <summary>Moves the file position DOS keeps for a character device in its SFT entry. A device has
    /// size 0, so a move from the end is relative to 0, like a move from the start.</summary>
    private DosFileOperationResult SeekCharacterDevice(ushort systemFileTableIndex, SeekOrigin origin, int offset) {
        uint basePosition = origin == SeekOrigin.Current ? _characterDevicePositions[systemFileTableIndex] : 0;
        uint newPosition = unchecked(basePosition + (uint)offset);
        _characterDevicePositions[systemFileTableIndex] = newPosition;
        return DosFileOperationResult.Value32(newPosition);
    }

    /// <summary>Adds the transferred byte count to the file position DOS keeps for a character device
    /// in its SFT entry.</summary>
    private void AdvanceCharacterDevicePosition(ushort systemFileTableIndex, VirtualFileBase file, int byteCount) {
        if (file is CharacterDevice && byteCount > 0) {
            _characterDevicePositions[systemFileTableIndex] =
                unchecked(_characterDevicePositions[systemFileTableIndex] + (uint)byteCount);
        }
    }

    /// <summary>
    /// Opens a file and returns the file handle.
    /// </summary>
    /// <param name="fileName">The name of the file to open.</param>
    /// <param name="accessMode">The access mode (read, write, or read+write)</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult OpenFileOrDevice(string fileName, FileAccessMode accessMode) {
        CharacterDevice? device = _dosVirtualDevices.OfType<CharacterDevice>()
            .FirstOrDefault(device => device.IsName(fileName));
        if (device is not null) {
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                _loggerService.LogTrace("Opening device {FileName} with mode {OpenMode}", fileName, accessMode);
            }
            return OpenDevice(device);
        }

        DosFileOperationResult? memoryDriveResult = OpenMemoryDriveFile(fileName, accessMode);
        if (memoryDriveResult != null) {
            return memoryDriveResult;
        }

        if (accessMode == FileAccessMode.ReadOnly &&
            _driveManager.TryOpenRead(fileName, out string? fullDosPath, out Stream? contentStream) &&
            fullDosPath is not null && contentStream is not null) {
            return OpenReadStream(fileName, fullDosPath, contentStream);
        }

        string? hostFileName = _driveManager.GetFullHostPathFromDosOrDefault(fileName);
        if (string.IsNullOrWhiteSpace(hostFileName)) {
            if (_loggerService.IsEnabled(LogLevel.Error)) {
                _loggerService.LogError("DOS: File not found! {DosFilePathNotFound} {AccessMode}", fileName, accessMode);
            }
            return FileNotFoundError($"'{fileName}'");
        }

        if (_loggerService.IsEnabled(LogLevel.Debug)) {
            _loggerService.LogDebug("Opening file {HostFileName} with mode {OpenMode}", hostFileName, accessMode);
        }

        return OpenFileInternal(fileName, hostFileName, accessMode);
    }

    private DosFileOperationResult OpenReadStream(string dosFileName, string fullDosPath, Stream stream) {
        int? freeIndex = FindNextFreeFileIndex();
        if (freeIndex is null) {
            stream.Dispose();
            return NoFreeHandleError();
        }

        ushort dosIndex = (ushort)freeIndex.Value;
        DosFile dosFile = new(fullDosPath, dosIndex, stream) {
            Drive = (byte)DosDriveManager.GetDriveIndex(fullDosPath[0])
        };
        dosFile.DeviceInformation = ComputeDefaultDeviceInformation(dosFile);
        SetOpenFile(dosIndex, dosFile);
        return DosFileOperationResult.Value16(dosIndex);
    }

    /// <summary>
    /// Returns a handle to a DOS <see cref="CharacterDevice"/>
    /// </summary>
    /// <param name="device">The character device</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult OpenDevice(VirtualFileBase device) {
        int? freeIndex = FindNextFreeFileIndex();
        if (freeIndex == null) {
            return NoFreeHandleError();
        }

        ushort dosIndex = (ushort)freeIndex.Value;
        SetOpenFile(dosIndex, device);

        return DosFileOperationResult.Value16(dosIndex);
    }

    /// <summary>
    /// Opens a device at a requested DOS handle if that handle is available.
    /// This is used during initialization to ensure standard devices occupy fixed handles.
    /// </summary>
    /// <param name="device">The device to open.</param>
    /// <param name="requestedHandle">The DOS handle to open the device at.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult OpenDeviceAtHandle(VirtualFileBase device, ushort requestedHandle) {
        if (!IsHandleInRange(requestedHandle)) {
            return DosFileOperationResult.LogError(DosErrorCode.InvalidHandle);
        }

        if (OpenFiles[requestedHandle] != null) {
            // Slot already used
            return DosFileOperationResult.LogError(DosErrorCode.InvalidHandle);
        }

        SetOpenFile(requestedHandle, device);
        return DosFileOperationResult.Value16(requestedHandle);
    }

    /// <summary>
    /// Read a file using a handle
    /// </summary>
    /// <param name="fileHandle">The handle to the file.</param>
    /// <param name="readLength">The amount of data to read.</param>
    /// <param name="targetAddress">The start address of the receiving buffer.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult ReadFileOrDevice(ushort fileHandle, ushort readLength, uint targetAddress) {
        if (GetOpenFile(fileHandle) is not VirtualFileBase file) {
            return FileNotOpenedError(fileHandle);
        }

        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("Reading from file {FileName}", file.Name);
        }

        byte[] buffer = new byte[readLength];
        int actualReadLength;
        try {
            actualReadLength = file.Read(buffer, 0, readLength);
        } catch (IOException e) {
            throw new UnrecoverableException("IOException while reading file", e);
        }

        if (actualReadLength < 1) {
            // EOF
            return DosFileOperationResult.Value16(0);
        }

        if (actualReadLength > 0) {
            AdvanceCharacterDevicePosition(fileHandle, file, actualReadLength);
            _memory.LoadData(targetAddress, buffer, actualReadLength);
            if (file is DosFile actualFile) {
                actualFile.AddMemoryRange(new MemoryRange(targetAddress,
                    (uint)(targetAddress + actualReadLength - 1), file.Name));
            }
        }

        return DosFileOperationResult.Value16((ushort)actualReadLength);
    }

    /// <summary>
    /// Sets the current directory for the <see cref="DosFileManager"/>
    /// </summary>
    /// <param name="newPath">The new current directory path</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult SetCurrentDir(string newPath) => _driveManager.SetCurrentDir(newPath);

    /// <summary>
    /// Canonicalizes <paramref name="dosPath"/> into the fully qualified DOS path returned by
    /// INT 21h AH=60h: the drive comes from the path or from the current drive, the relative part
    /// is resolved against the current directory of that drive, and "." and ".." components are
    /// collapsed against the drive's root.
    /// </summary>
    /// <param name="dosPath">Source DOS path, possibly relative and without a drive specification.</param>
    /// <param name="fullDosPath">The canonical "X:\..." path on success, or <see langword="null"/> on error.</param>
    /// <returns>A success result with <paramref name="fullDosPath"/> set, a
    /// <see cref="DosErrorCode.FileNotFound"/> error for an empty path, or an
    /// <see cref="DosErrorCode.InvalidDrive"/> error for a drive that is not mounted.</returns>
    public DosFileOperationResult GetTrueName(string dosPath, out string? fullDosPath) {
        fullDosPath = null;
        string path = dosPath.Trim();
        if (path.Length == 0) {
            return DosFileOperationResult.LogError(DosErrorCode.FileNotFound);
        }
        char driveLetter;
        if (path.Length > 1 && path[1] == DosDriveManager.VolumeSeparatorChar) {
            driveLetter = char.ToUpperInvariant(path[0]);
            path = path[2..];
        } else {
            driveLetter = _driveManager.CurrentDrive.DriveLetter;
        }
        if (!_driveManager.TryGetDrive(driveLetter, out DosDriveBase? drive)) {
            return DosFileOperationResult.LogError(DosErrorCode.InvalidDrive);
        }
        fullDosPath = BuildTrueName(drive, path);
        return DosFileOperationResult.NoValue();
    }

    /// <summary>
    /// Builds the canonical path from the drive and its relative part: the drive's current
    /// directory followed by the relative part's components, collapsing empty, "." and ".."
    /// components, with ".." not able to go above the drive's root.
    /// </summary>
    /// <param name="drive">Drive the path belongs to.</param>
    /// <param name="relativePath">Path after the drive specification.</param>
    /// <returns>The canonical "X:\DIR\..." path.</returns>
    private static string BuildTrueName(DosDriveBase drive, string relativePath) {
        List<string> parts = new();
        foreach (string part in (drive.CurrentDosDirectory + relativePath).Split(_directoryChars)) {
            if (part.Length == 0 || part == ".") {
                continue;
            }
            if (part == "..") {
                if (parts.Count > 0) {
                    parts.RemoveAt(parts.Count - 1);
                }
                continue;
            }
            parts.Add(part);
        }
        if (parts.Count == 0) {
            return drive.DosVolume + "\\";
        }
        return drive.DosVolume + "\\" + string.Join("\\", parts);
    }

    /// <summary>
    /// Sets the segmented address to the DTA.
    /// </summary>
    /// <param name="diskTransferAreaAddressSegment">The segment part of the segmented address to the DTA.</param>
    /// <param name="diskTransferAreaAddressOffset">The offset part of the segmented address to the DTA.</param>
    public void SetDiskTransferAreaAddress(ushort diskTransferAreaAddressSegment, ushort diskTransferAreaAddressOffset) {
        _diskTransferAreaAddressSegment = diskTransferAreaAddressSegment;
        _diskTransferAreaAddressOffset = diskTransferAreaAddressOffset;
    }

    /// <summary>
    /// Writes data to a file using a file handle.
    /// </summary>
    /// <param name="fileHandle">The file handle to use.</param>
    /// <param name="writeLength">The length of the data to write.</param>
    /// <param name="bufferAddress">The address of the buffer containing the data to write.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> object representing the result of the operation.</returns>
    public DosFileOperationResult WriteToFileOrDevice(ushort fileHandle, ushort writeLength, uint bufferAddress) {
        if (!IsHandleInRange(fileHandle)) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning("Invalid or unsupported file handle {FileHandle}. Doing nothing", fileHandle);
            }
        }

        VirtualFileBase? file = GetOpenFile(fileHandle);
        if (file == null) {
            return FileNotOpenedError(fileHandle);
        }

        if (file is DosFile dosFile && (IsReadOnlyDrive(dosFile.Drive) || !dosFile.CanWrite)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        try {
            byte[] data = _memory.GetSlice((int)bufferAddress, writeLength).ToArray();
            if (_loggerService.IsEnabled(LogLevel.Trace)) {
                string valueAsString = _dosStringDecoder.ConvertDosChars(data);
                _loggerService.LogTrace("Writing to file or device content: {Name} {Bytes} {CodePage850String}",
                    file.Name, data.ToArray(), valueAsString);
            }

            file.Write(data);
        } catch (IOException e) {
            throw new UnrecoverableException("IOException while writing file", e);
        }

        AdvanceCharacterDevicePosition(fileHandle, file, writeLength);
        return DosFileOperationResult.Value16(writeLength);
    }

    private static void UpdateDosTransferAreaWithDeviceMatch(DosDiskTransferArea dta,
        string deviceName) {
        dta.FileAttributes = (byte)DosFileAttributes.Normal;
        dta.FileDate = 0;
        dta.FileTime = 0;
        dta.FileSize = 0;
        dta.FileName = deviceName.ToUpperInvariant();
    }

    private int CountHandles(DosFile openFileToCount) => OpenFiles.Count(openFile => openFile == openFileToCount);

    private DosFileOperationResult FileAccessDeniedError(string? filename) {
        return FileOperationErrorWithLog($"File {filename} already in use!", DosErrorCode.AccessDenied);
    }

    private bool IsReadOnlyDosPath(string dosPath) {
        if (!_driveManager.TryGetDosDriveIndexFromDosPath(dosPath.AsSpan(), out int driveIndex, out bool _)) {
            return false;
        }

        return IsReadOnlyDrive((byte)driveIndex);
    }

    private bool IsReadOnlyDrive(byte driveIndex) {
        if (!_dosDriveManager.TryGetDriveAtIndex(driveIndex, out DosDriveBase? drive)) {
            return false;
        }

        return drive.IsReadOnlyMedium;
    }

    private DosFileOperationResult FileNotFoundError(string? fileName) {
        return FileOperationErrorWithLog($"File {fileName} not found!", DosErrorCode.FileNotFound);
    }

    private DosFileOperationResult PathNotFoundError(string? path) {
        return FileOperationErrorWithLog($"File {path} not found!", DosErrorCode.PathNotFound);
    }

    private DosFileOperationResult RemoveCurrentDirError(string? path) {
        return FileOperationErrorWithLog($"Attempted to remove current dir {path}",
            DosErrorCode.AttemptedToRemoveCurrentDirectory);
    }

    private DosFileOperationResult FileOperationErrorWithLog(string message, DosErrorCode errorCode) {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            _loggerService.LogWarning("{FileNotFoundErrorWithLog}: {Message}", nameof(FileOperationErrorWithLog), message);
        }

        return DosFileOperationResult.LogError(errorCode);
    }

    private DosFileOperationResult FileNotOpenedError(int fileHandle) {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            _loggerService.LogWarning("File not opened: {FileHandle}", fileHandle);
        }
        return DosFileOperationResult.LogError(DosErrorCode.InvalidHandle);
    }

    private int? FindNextFreeFileIndex() {
        for (int i = 0; i < OpenFiles.Length; i++) {
            if (OpenFiles[i] == null) {
                return i;
            }
        }

        return null;
    }

    private DosFileOperationResult? OpenMemoryDriveFile(string dosFileName, FileAccessMode accessMode) {
        MemoryDrivePathContext? context = GetMemoryDrivePathContext(dosFileName);
        if (context == null) {
            return null;
        }

        if (accessMode != FileAccessMode.ReadOnly) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        if (!context.Value.MemoryDrive.FileExists(context.Value.RelativePath)) {
            return FileNotFoundError($"'{dosFileName}'");
        }

        int? freeIndex = FindNextFreeFileIndex();
        if (freeIndex == null) {
            return NoFreeHandleError();
        }

        ushort dosIndex = (ushort)freeIndex.Value;
        MemoryStream stream = new(context.Value.MemoryDrive.GetFile(context.Value.RelativePath), writable: false);
        DosFile dosFile = new(context.Value.FullDosPath, dosIndex, stream) {
            Drive = (byte)DosDriveManager.GetDriveIndex(context.Value.MemoryDrive.DriveLetter)
        };
        dosFile.DeviceInformation = ComputeDefaultDeviceInformation(dosFile);
        SetOpenFile(dosIndex, dosFile);
        return DosFileOperationResult.Value16(dosIndex);
    }

    private MemoryDrivePathContext? GetMemoryDrivePathContext(string dosPath) {
        string? fullDosPath = _driveManager.GetFullDosPathIncludingRoot(dosPath);
        if (string.IsNullOrWhiteSpace(fullDosPath) || fullDosPath.Length <= 3) {
            return null;
        }

        if (!_dosDriveManager.TryGetMemoryDrive(fullDosPath[0], out MemoryDrive? resolvedMemoryDrive)) {
            return null;
        }

        string relativePath = fullDosPath[3..];
        return new MemoryDrivePathContext(resolvedMemoryDrive, fullDosPath, relativePath);
    }

    /// <summary>
    /// Gets the physical address of the Disk Transfer Area (DTA).
    /// </summary>
    /// <returns>The physical address computed from DTA segment and offset.</returns>
    public uint GetDiskTransferAreaPhysicalAddress() => MemoryUtils.ToPhysicalAddress(
        _diskTransferAreaAddressSegment, _diskTransferAreaAddressOffset);

    private VirtualFileBase? GetOpenFile(ushort fileHandle) {
        if (!IsHandleInRange(fileHandle)) {
            return null;
        }
        return OpenFiles[fileHandle];
    }

    private bool IsHandleInRange(ushort fileHandle) => fileHandle < OpenFiles.Length;

    private DosFileOperationResult NoFreeHandleError() {
        if (_loggerService.IsEnabled(LogLevel.Warning)) {
            _loggerService.LogWarning("Could not find a free handle {MethodName}", nameof(NoFreeHandleError));
        }
        return DosFileOperationResult.LogError(DosErrorCode.TooManyOpenFiles);
    }

    internal string? GetFullHostPathFromDos(string dosPath) => _driveManager.
        GetFullHostPathFromDosOrDefault(dosPath);

    internal string? TryGetFullHostPathFromDos(string dosPath) => _driveManager.
        GetFullHostPathFromDosOrDefault(dosPath);

    internal string? GetFullHostExecutablePathFromDos(string dosPath) => _driveManager.
        GetFullHostExecutablePathFromDosOrDefault(dosPath);

    internal string? TryGetFullHostExecutablePathFromDos(string dosPath) => _driveManager.
        GetFullHostExecutablePathFromDosOrDefault(dosPath);

    internal bool FileOrDeviceExists(string dosPath) {
        CharacterDevice? device = _dosVirtualDevices.OfType<CharacterDevice>()
            .FirstOrDefault(characterDevice => characterDevice.IsName(dosPath));
        if (device is not null) {
            return true;
        }

        MemoryDrivePathContext? memoryDriveContext = GetMemoryDrivePathContext(dosPath);
        if (memoryDriveContext != null) {
            return memoryDriveContext.Value.MemoryDrive.FileExists(memoryDriveContext.Value.RelativePath);
        }

        if (_dosDriveManager.TryGetContentEntry(dosPath, out DosContentEntry? contentEntry)) {
            return contentEntry is not null;
        }

        string? hostFileName = _driveManager.GetFullHostPathFromDosOrDefault(dosPath);
        return !string.IsNullOrWhiteSpace(hostFileName) && File.Exists(hostFileName);
    }

    internal string[] FindMatchingFileNames(string dosFileSpec) {
        if (!GetSearchFolder(dosFileSpec, out string? searchFolder)) {
            return Array.Empty<string>();
        }

        string searchPattern = GetFileSpecWithoutSubFolderOrDriveInIt(dosFileSpec) ?? dosFileSpec;
        // DOS convention: bare * (no dot) is equivalent to *.* — match all files
        if (string.Equals(searchPattern, "*", StringComparison.Ordinal)) {
            searchPattern = "*.*";
        }

        EnumerationOptions options = new() { MatchCasing = MatchCasing.CaseInsensitive };
        string[] matchingPaths = _driveManager.FindFilesUsingWildCmp(searchFolder, searchPattern, options).ToArray();
        string[] fileNames = new string[matchingPaths.Length];
        for (int i = 0; i < matchingPaths.Length; i++) {
            fileNames[i] = Path.GetFileName(matchingPaths[i]).ToUpperInvariant();
        }

        Array.Sort(fileNames, StringComparer.OrdinalIgnoreCase);
        return fileNames;
    }

    /// <summary>
    /// Converts a DateTime to DOS packed date format.
    /// DOS date format: bits 15-9=year-1980, bits 8-5=month, bits 4-0=day.
    /// </summary>
    public static ushort ToDosDate(DateTime localDate) {
        int day = localDate.Day;
        int month = localDate.Month;
        int dosYear = localDate.Year - 1980;
        return (ushort)((day & 0b11111) | (month & 0b1111) << 5 | (dosYear & 0b1111111) << 9);
    }

    /// <summary>
    /// Converts a DateTime to DOS packed time format.
    /// DOS time format: bits 15-11=hour, bits 10-5=minute, bits 4-0=seconds/2.
    /// </summary>
    public static ushort ToDosTime(DateTime localTime) {
        int dosSeconds = localTime.Second / 2;
        int minutes = localTime.Minute;
        int hours = localTime.Hour;
        return (ushort)((dosSeconds & 0b11111) | (minutes & 0b111111) << 5 | (hours & 0b11111) << 11);
    }

    private ushort ComputeDefaultDeviceInformation(DosFile dosFile) {
        byte driveIndex = dosFile.Drive == 0xff ? _dosDriveManager.CurrentDriveIndex : dosFile.Drive;
        bool isRemovable = driveIndex <= 1;
        bool isRemote = false;
        if (_dosDriveManager.TryGetDriveAtIndex(driveIndex, out DosDriveBase? drive)) {
            isRemovable = drive.IsRemovable;
            isRemote = drive.IsRemote;
        }

        ushort info = (ushort)(driveIndex & 0x3F);
        if (!isRemovable) {
            info |= 0x0800;
        }

        if (isRemote) {
            info |= 0x1000;
            info |= 0x8000;
        }

        return info;
    }

    private readonly struct MemoryDrivePathContext {
        public MemoryDrivePathContext(MemoryDrive memoryDrive, string fullDosPath, string relativePath) {
            MemoryDrive = memoryDrive;
            FullDosPath = fullDosPath;
            RelativePath = relativePath;
        }

        public MemoryDrive MemoryDrive { get; }
        public string FullDosPath { get; }
        public string RelativePath { get; }
    }

    private DosFileOperationResult OpenFileInternal(string dosFileName, string? hostFileName, FileAccessMode openMode) {
        if (string.IsNullOrWhiteSpace(hostFileName)) {
            // Not found
            return FileNotFoundError(dosFileName);
        }

        if (openMode != FileAccessMode.ReadOnly && IsReadOnlyDosPath(dosFileName)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        int? freeIndex = FindNextFreeFileIndex();
        if (freeIndex == null) {
            return NoFreeHandleError();
        }

        ushort dosIndex = (ushort)freeIndex.Value;
        try {
            Stream? randomAccessFile = null;
            switch (openMode) {
                case FileAccessMode.ReadOnly: {
                        if (File.Exists(hostFileName)) {
                            randomAccessFile = File.Open(hostFileName,
                                FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                        } else {
                            return FileNotFoundError(dosFileName);
                        }

                        break;
                    }
                case FileAccessMode.WriteOnly:
                    bool created = !File.Exists(hostFileName);
                    randomAccessFile = File.Open(hostFileName, FileMode.OpenOrCreate,
                        FileAccess.Write, FileShare.ReadWrite);
                    if (created) {
                        SetFileTimesToEmulatedClock(hostFileName);
                    }
                    break;
                case FileAccessMode.ReadWrite: {
                        if (File.Exists(hostFileName)) {
                            randomAccessFile = File.Open(hostFileName, FileMode.Open,
                                FileAccess.ReadWrite, FileShare.ReadWrite);
                        } else {
                            return FileNotFoundError(dosFileName);
                        }
                        break;
                    }
            }

            if (randomAccessFile != null) {
                byte driveIndex = _dosDriveManager.CurrentDriveIndex;
                DosFile dosFile = new(dosFileName, dosIndex, randomAccessFile) {
                    Drive = driveIndex
                };
                dosFile.DeviceInformation = ComputeDefaultDeviceInformation(dosFile);
                SetOpenFile(dosIndex, dosFile);
            }
        } catch (FileNotFoundException) {
            return FileNotFoundError(dosFileName);
        } catch (IOException) {
            return FileAccessDeniedError(dosFileName);
        }

        return DosFileOperationResult.Value16(dosIndex);
    }

    private void SetOpenFile(ushort fileHandle, VirtualFileBase? openFile) {
        OpenFiles[fileHandle] = openFile;
        _characterDevicePositions[fileHandle] = 0;
        _jobFileTableReferenceCounts[fileHandle] = openFile is null ? (byte)0 : (byte)1;
    }

    /// <summary>
    /// Gets how many job file table entries reference a system file table entry.
    /// </summary>
    /// <param name="systemFileTableIndex">The index in <see cref="OpenFiles"/>.</param>
    /// <returns>0 when the entry is not open, at least 1 otherwise.</returns>
    public byte GetHandleReferenceCount(byte systemFileTableIndex) {
        if (!IsHandleInRange(systemFileTableIndex) || OpenFiles[systemFileTableIndex] is null) {
            return 0;
        }
        return Math.Max(_jobFileTableReferenceCounts[systemFileTableIndex], (byte)1);
    }

    /// <summary>
    /// Adds a job file table reference to an open system file table entry, as done by handle duplication and process inheritance.
    /// </summary>
    /// <param name="systemFileTableIndex">The index in <see cref="OpenFiles"/>.</param>
    /// <returns><c>true</c> when the entry is open and the reference was added.</returns>
    public bool AddHandleReference(byte systemFileTableIndex) {
        byte referenceCount = GetHandleReferenceCount(systemFileTableIndex);
        if (referenceCount is 0 or byte.MaxValue) {
            return false;
        }
        _jobFileTableReferenceCounts[systemFileTableIndex] = (byte)(referenceCount + 1);
        return true;
    }

    /// <summary>
    /// Releases a job file table reference to a system file table entry. The entry is closed when its last reference is released.
    /// </summary>
    /// <param name="systemFileTableIndex">The index in <see cref="OpenFiles"/>.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> holding the remaining reference count.</returns>
    public DosFileOperationResult ReleaseHandleReference(byte systemFileTableIndex) {
        byte referenceCount = GetHandleReferenceCount(systemFileTableIndex);
        if (referenceCount == 0) {
            return FileNotOpenedError(systemFileTableIndex);
        }
        if (referenceCount > 1) {
            _jobFileTableReferenceCounts[systemFileTableIndex] = (byte)(referenceCount - 1);
            return DosFileOperationResult.NoValueWithRefCount((byte)(referenceCount - 1));
        }
        if (OpenFiles[systemFileTableIndex] is DosFile) {
            return CloseFileOrDevice(systemFileTableIndex);
        }
        SetOpenFile(systemFileTableIndex, null);
        return DosFileOperationResult.NoValueWithRefCount(0);
    }

    private void UpdateDosTransferAreaWithFileMatch(DosDiskTransferArea dta, string fileSpec,
        string matchingFileSystemEntry, string searchFolder) {
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("Found matching file {MatchingFileSystemEntry}", matchingFileSystemEntry);
        }

        FileSystemInfo entryInfo = Directory.Exists(matchingFileSystemEntry) ?
            new DirectoryInfo(matchingFileSystemEntry) : new FileInfo(matchingFileSystemEntry);
        DateTime creationZonedDateTime = entryInfo.CreationTimeUtc;
        DateTime creationLocalDate = creationZonedDateTime.ToLocalTime();
        DateTime creationLocalTime = creationZonedDateTime.ToLocalTime();
        DosFileAttributes dosAttributes = (DosFileAttributes)entryInfo.Attributes;
        dta.FileAttributes = (byte)dosAttributes;
        dta.FileDate = ToDosDate(creationLocalDate);
        dta.FileTime = ToDosTime(creationLocalTime);
        if (entryInfo is FileInfo fileInfo) {
            dta.FileSize = (uint)fileInfo.Length;
        } else {
            // The FAT node entry size for a directory
            dta.FileSize = 4096;
        }
        dta.FileName = DosDriveManager.GetShortFileName(Path.GetFileName(matchingFileSystemEntry), searchFolder);
    }

    /// <summary>
    /// Extracts the drive letter from a DOS file specification and returns the corresponding
    /// <see cref="FolderDrive"/>. Falls back to <see cref="DosDriveManager.CurrentDrive"/>
    /// if no drive letter is present or the specified drive is not mounted.
    /// </summary>
    private DosDriveBase ResolveDriveFromFileSpec(string fileSpec) {
        if (fileSpec.Length >= 2 && fileSpec[1] == DosDriveManager.VolumeSeparatorChar) {
            char driveLetter = fileSpec[0];
            if (_dosDriveManager.TryGetDrive(driveLetter, out DosDriveBase? drive)) {
                return drive;
            }
        }
        return _dosDriveManager.CurrentDrive;
    }

    private DosFileOperationResult FindVolumeLabel(DosDiskTransferArea dta, string fileSpec,
        ushort searchAttributes, bool isFcbSearch) {
        DosDriveBase targetDrive = ResolveDriveFromFileSpec(fileSpec);
        string driveLabel = targetDrive.Label.ToUpperInvariant();
        if (isFcbSearch) {
            byte driveIndex = (byte)DosDriveManager.GetDriveIndexOrThrow(targetDrive.DriveLetter, nameof(fileSpec));
            WriteFcbVolumeLabelToDta(dta, driveLabel, driveIndex);
        } else {
            WriteExtendedVolumeLabelToDta(dta, driveLabel);
        }
        _activeFileSearches.Add(dta.SearchId, new(fileSpec, 1, searchAttributes, isFcbSearch));
        return DosFileOperationResult.NoValue();
    }

    /// <summary>
    /// Writes a volume label to the DTA in FCB format using the specified zero-based drive index.
    /// The drive index is converted to a one-based drive number for the FCB structure (0=A: becomes 1).
    /// </summary>
    private static void WriteFcbVolumeLabelToDta(DosDiskTransferArea dta, string driveLabel, byte driveIndex) {
        SplitLabelToFcbFields(driveLabel, out string name, out string ext);
        byte driveNumber = (byte)(driveIndex + 1);
        UpdateDosTransferAreaWithFcbResult(dta, name, ext,
            (byte)DosFileAttributes.VolumeId, 0, 0, 0, driveNumber);
    }

    private static void WriteExtendedVolumeLabelToDta(DosDiskTransferArea dta, string driveLabel) {
        dta.FileAttributes = (byte)DosFileAttributes.VolumeId;
        dta.FileDate = 0;
        dta.FileTime = 0;
        dta.FileSize = 0;
        dta.FileName = PackNameFromLabel(driveLabel);
    }

    /// <summary>
    /// Formats a volume label into 8.3 ASCIIZ format using the same PackName logic
    /// as MS-DOS uses for extended find (AH=4Eh). The first 8 bytes are treated as
    /// the filename portion and bytes 8-10 as the extension portion.
    /// </summary>
    internal static string PackNameFromLabel(string label) {
        string padded = label.PadRight(11);
        string namePart = padded[..8].TrimEnd();
        string extPart = padded[8..11].TrimEnd();
        if (extPart.Length > 0) {
            return $"{namePart}.{extPart}";
        }
        return namePart;
    }

    /// <summary>
    /// Splits a volume label into FCB name (8 chars) and extension (3 chars) fields,
    /// both space-padded. The first 8 characters become the name, the rest become the extension.
    /// </summary>
    internal static void SplitLabelToFcbFields(string label, out string name, out string ext) {
        string padded = label.PadRight(11);
        name = padded[..8];
        ext = padded[8..11];
    }

    private void UpdateDosTransferAreaWithFcbFileMatch(DosDiskTransferArea dta,
        string matchingFileSystemEntry, string searchFolder, string fileSpec) {
        if (_loggerService.IsEnabled(LogLevel.Trace)) {
            _loggerService.LogTrace("FCB: Found matching file {MatchingFileSystemEntry}", matchingFileSystemEntry);
        }

        DosFileEntryInfo entryInfo = _driveManager.GetDosFileEntryInfo(matchingFileSystemEntry, searchFolder);
        DateTime creationLocalDate = entryInfo.CreationTimeUtc.ToLocalTime();

        string nameOnly = Path.GetFileNameWithoutExtension(entryInfo.ShortName);
        string extOnly = Path.GetExtension(entryInfo.ShortName).TrimStart('.');

        DosDriveBase targetDrive = ResolveDriveFromFileSpec(fileSpec);
        byte driveNumber = (byte)(DosDriveManager.GetDriveIndexOrThrow(targetDrive.DriveLetter, nameof(fileSpec)) + 1);
        UpdateDosTransferAreaWithFcbResult(dta, nameOnly, extOnly, (byte)entryInfo.Attributes,
            ToDosDate(creationLocalDate), ToDosTime(creationLocalDate), entryInfo.FileSize, driveNumber);
    }

    private static void UpdateDosTransferAreaWithFcbResult(DosDiskTransferArea dta,
        string fileName, string fileExtension, byte attributes,
        ushort dosDate, ushort dosTime, uint fileSize, byte driveNumber) {
        DosFileControlBlock resultFcb = new(dta.ByteReaderWriter, dta.BaseAddress);
        resultFcb.DriveNumber = driveNumber;
        resultFcb.FileName = fileName.ToUpperInvariant().PadRight(DosFileControlBlock.FileNameSize);
        resultFcb.FileExtension = fileExtension.ToUpperInvariant().PadRight(DosFileControlBlock.FileExtensionSize);
        resultFcb.CurrentBlock = 0;
        resultFcb.RecordSize = 0;
        resultFcb.FileSize = fileSize;
        resultFcb.Date = dosDate;
        resultFcb.Time = dosTime;
    }

    private static void UpdateDosTransferAreaWithFcbResult(DosDiskTransferArea dta,
        string dosFileName, byte attributes, ushort dosDate, ushort dosTime, uint fileSize) {
        string nameOnly = Path.GetFileNameWithoutExtension(dosFileName);
        string extOnly = Path.GetExtension(dosFileName).TrimStart('.');
        UpdateDosTransferAreaWithFcbResult(dta, nameOnly, extOnly, attributes, dosDate, dosTime, fileSize, 0);
    }

    private DosDiskTransferArea GetDosDiskTransferArea() {
        uint diskTransferAreaPhysicalAddress = GetDiskTransferAreaPhysicalAddress();
        DosDiskTransferArea dosDiskTransferArea = new(_memory, diskTransferAreaPhysicalAddress);
        return dosDiskTransferArea;
    }

    /// <summary>
    /// Creates a directory on disk.
    /// </summary>
    /// <param name="dosDirectory">The directory name to create</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult CreateDirectory(string dosDirectory) {
        if (dosDirectory.Length == 0) {
            return PathNotFoundError(dosDirectory);
        }

        if (IsReadOnlyDosPath(dosDirectory)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        string? parentFolder = _driveManager.GetFullHostParentPathFromDosOrDefault(dosDirectory);
        if (string.IsNullOrWhiteSpace(parentFolder)) {
            return PathNotFoundError(dosDirectory);
        }

        if (_driveManager.AnyDosDirectoryOrFileWithTheSameName(dosDirectory, new DirectoryInfo(parentFolder))) {
            return FileAccessDeniedError(dosDirectory);
        }

        string? prefixedDosDirectory = _driveManager.PrefixWithHostDirectory(dosDirectory);
        if (prefixedDosDirectory is null) {
            return PathNotFoundError(dosDirectory);
        }

        try {
            Directory.CreateDirectory(prefixedDosDirectory);
            DateTime dosNow = _emulatedClock.CurrentDateTime.UtcDateTime;
            Directory.SetCreationTimeUtc(prefixedDosDirectory, dosNow);
            Directory.SetLastWriteTimeUtc(prefixedDosDirectory, dosNow);
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("Created dir: {CreatedDirPath}", prefixedDosDirectory);
            }
            return DosFileOperationResult.NoValue();
        } catch (IOException e) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning(e, "Error while creating directory {CaseInsensitivePath}: {Exception}",
                    prefixedDosDirectory, e);
            }
        }

        return PathNotFoundError(dosDirectory);
    }

    /// <summary>
    /// Removes a file on disk.
    /// </summary>
    /// <param name="dosFile">The file name to delete</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult RemoveFile(string dosFile) {
        if (IsReadOnlyDosPath(dosFile)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        string? fullHostPath = _driveManager.GetFullHostPathFromDosOrDefault(dosFile);
        if (string.IsNullOrWhiteSpace(fullHostPath)) {
            return PathNotFoundError(dosFile);
        }

        try {
            FileAttributes attrs = File.GetAttributes(fullHostPath);
            if ((attrs & FileAttributes.ReadOnly) != 0) {
                return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
            }

            File.Delete(fullHostPath);
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("Deleted file: {DeletedFilePath}", fullHostPath);
            }

            return DosFileOperationResult.NoValue();
        } catch (UnauthorizedAccessException e) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning(e, "Access denied while deleting file {Path}", fullHostPath);
            }
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        } catch (IOException e) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning(e, "Error while deleting file {CaseInsensitivePath}: {Exception}",
                    fullHostPath, e);
            }
        }

        return PathNotFoundError(dosFile);
    }

    /// <summary>
    /// Renames a file on disk.
    /// </summary>
    /// <param name="oldDosPath">The existing DOS file path to rename.</param>
    /// <param name="newDosName">The new file name (may be just a name, or a full path).</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult RenameFile(string oldDosPath, string newDosName) {
        if (IsReadOnlyDosPath(oldDosPath) || IsReadOnlyDosPath(newDosName)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        string? fullOldHostPath = _driveManager.GetFullHostPathFromDosOrDefault(oldDosPath);
        if (string.IsNullOrWhiteSpace(fullOldHostPath) || !File.Exists(fullOldHostPath)) {
            return PathNotFoundError(oldDosPath);
        }

        string? parentDir = Path.GetDirectoryName(fullOldHostPath);
        if (string.IsNullOrWhiteSpace(parentDir)) {
            return PathNotFoundError(oldDosPath);
        }

        // Extract only the file name from the DOS path using DOS-aware parsing.
        // Path.GetFileName does not treat '\' as a separator on Linux, so we
        // normalise separators first and take the segment after the last backslash.
        string normalizedNewDosName = newDosName.Replace('/', '\\');
        int lastSepIndex = normalizedNewDosName.LastIndexOf('\\');
        string newFileName = lastSepIndex >= 0
            ? normalizedNewDosName[(lastSepIndex + 1)..]
            : normalizedNewDosName;
        string fullNewHostPath = Path.Join(parentDir, newFileName);

        try {
            File.Move(fullOldHostPath, fullNewHostPath);
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("Renamed file: {OldPath} -> {NewPath}", fullOldHostPath, fullNewHostPath);
            }

            return DosFileOperationResult.NoValue();
        } catch (IOException e) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning(e, "Error while renaming file {OldPath} to {NewPath}: {Exception}",
                    fullOldHostPath, fullNewHostPath, e);
            }
        }

        return FileAccessDeniedError(oldDosPath);
    }

    /// <summary>
    /// Moves a file to a new DOS path (supports cross-directory moves).
    /// </summary>
    /// <param name="oldDosPath">The existing DOS file path to move.</param>
    /// <param name="newDosPath">The full destination DOS path.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult MoveFile(string oldDosPath, string newDosPath) {
        if (IsReadOnlyDosPath(oldDosPath) || IsReadOnlyDosPath(newDosPath)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        string? fullOldHostPath = _driveManager.GetFullHostPathFromDosOrDefault(oldDosPath);
        if (string.IsNullOrWhiteSpace(fullOldHostPath) || !File.Exists(fullOldHostPath)) {
            return PathNotFoundError(oldDosPath);
        }

        string? fullNewHostPath = _driveManager.ResolveNewFilePath(newDosPath);
        if (string.IsNullOrWhiteSpace(fullNewHostPath)) {
            return PathNotFoundError(newDosPath);
        }

        try {
            File.Move(fullOldHostPath, fullNewHostPath);
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("Moved file: {OldPath} -> {NewPath}", fullOldHostPath, fullNewHostPath);
            }

            return DosFileOperationResult.NoValue();
        } catch (IOException e) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning(e, "Error while moving file {OldPath} to {NewPath}: {Exception}",
                    fullOldHostPath, fullNewHostPath, e);
            }
        }

        return FileAccessDeniedError(oldDosPath);
    }

    /// <summary>
    /// Removes a directory on disk.
    /// </summary>
    /// <param name="dosDirectory">The directory name to delete</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult RemoveDirectory(string dosDirectory) {
        if (IsReadOnlyDosPath(dosDirectory)) {
            return DosFileOperationResult.LogError(DosErrorCode.AccessDenied);
        }

        string? hostDirToDelete = _driveManager.GetFullHostPathFromDosOrDefault(dosDirectory);

        if (string.IsNullOrWhiteSpace(hostDirToDelete) ||
            !Directory.Exists(hostDirToDelete)) {
            return PathNotFoundError(dosDirectory);
        }

        _driveManager.GetCurrentDosDirectory(_dosDriveManager.CurrentDriveIndex, out string currentDir);
        string? currentHostPath = _driveManager.GetFullHostPathFromDosOrDefault(currentDir);

        if (!string.IsNullOrWhiteSpace(currentHostPath) &&
            currentHostPath.StartsWith(hostDirToDelete, StringComparison.OrdinalIgnoreCase)) {
            return RemoveCurrentDirError(dosDirectory);
        }

        try {
            Directory.Delete(hostDirToDelete);
            if (_loggerService.IsEnabled(LogLevel.Information)) {
                _loggerService.LogInformation("Deleted dir: {DeletedDirPath}", hostDirToDelete);
            }

            return DosFileOperationResult.NoValue();
        } catch (IOException e) {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning(e, "Error while deleting directory {CaseInsensitivePath}: {Exception}",
                    hostDirToDelete, e);
            }
        }

        return PathNotFoundError(dosDirectory);
    }

    /// <summary>
    /// Gets the current DOS directory.
    /// </summary>
    /// <param name="driveNumber">The drive number (0x0: default, 0x1: A:, 0x2: B:, 0x3: C:, ...)</param>
    /// <param name="currentDir">The string variable receiving the current DOS directory.</param>
    /// <returns>A <see cref="DosFileOperationResult"/> with details about the result of the operation.</returns>
    public DosFileOperationResult GetCurrentDir(byte driveNumber, out string currentDir) =>
        _driveManager.GetCurrentDosDirectory(driveNumber, out currentDir);

    /// <summary>
    /// Tells whether an INT 21h AH=44h subfunction takes a file handle in BX.
    /// </summary>
    /// <param name="subfunction">The IOCTL subfunction in AL.</param>
    public static bool IsIoctlHandleSubfunction(byte subfunction) {
        return (IoctlSubfunction)subfunction is < IoctlSubfunction.ReadBlockControlChannel or
            IoctlSubfunction.GetInputStatus or IoctlSubfunction.GetOutputStatus or
            IoctlSubfunction.IsHandleRemote or IoctlSubfunction.GenericCharDeviceRequest or
            IoctlSubfunction.QueryIoctlHandle;
    }

    /// <summary>
    /// Executes an INT 21h AH=44h IOCTL subfunction. Handle subfunctions take a system file table index in BX.
    /// </summary>
    /// <param name="operation">The IOCTL subfunction (register AL).</param>
    /// <param name="cx">The IOCTL CX input (count / command for the control and block requests).</param>
    /// <param name="dx">The IOCTL DX input; the returned <c>dx</c> carries the DX output.</param>
    /// <param name="bx">The IOCTL BX input (system file table index or drive).</param>
    /// <param name="ds">The IOCTL DS input (buffer segment).</param>
    /// <returns>The operation result, the optional <c>AL</c> output and the <c>DX</c> output.</returns>
    public (DosFileOperationResult result, byte? al, ushort dx) IoControl(
        byte operation, ushort cx, ushort dx, ushort bx, ushort ds) {
        byte handle = 0;
        byte drive = 0;
        string operationName = $"IOCTL function 0x{operation:X2}";

        IoctlSubfunction subfunction = (IoctlSubfunction)operation;

        if (IsIoctlHandleSubfunction(operation)) {
            handle = (byte)bx;
            if (handle >= OpenFiles.Length || OpenFiles[handle] == null) {
                if (_loggerService.IsEnabled(LogLevel.Warning)) {
                    _loggerService.LogWarning("IOCTL: Invalid handle {Handle} for {Operation}", handle, operationName);
                }
                return (DosFileOperationResult.LogError(DosErrorCode.InvalidHandle), null, dx);
            }
        } else if (subfunction <= IoctlSubfunction.QueryIoctlDevice) {
            if (subfunction != IoctlSubfunction.SetSharingRetryCount) {
                drive = (byte)(bx == 0 ? _dosDriveManager.CurrentDriveIndex : (bx - 1));
                if (drive >= DosDriveManager.MaxDriveCount ||
                    (drive >= 2 && !_dosDriveManager.TryGetDriveAtIndex(drive, out _))) {
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Invalid drive {Drive} for {Operation}",
                            drive, operationName);
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.InvalidDrive), null, dx);
                }
            }
        } else {
            if (_loggerService.IsEnabled(LogLevel.Warning)) {
                _loggerService.LogWarning("IOCTL: Function number 0x{Function:X2} is invalid or unsupported", operation);
            }
            return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
        }

        DosDriveBase? mountedDrive;
        switch (subfunction) {
            case IoctlSubfunction.GetDeviceInformation:
                VirtualFileBase? fileOrDevice = OpenFiles[handle];
                if (fileOrDevice is IVirtualDevice virtualDevice) {
                    dx = (ushort)(virtualDevice.Information & ~ExtDeviceBit);
                } else if (fileOrDevice is DosFile dosFile) {
                    if (dosFile.Drive == 0xff) {
                        _loggerService.LogWarning("IOCTL: No drive set for file handle {FileHandle}, defaulting to C:",
                            handle);
                        dosFile.Drive = 0x2;
                    }

                    if (dosFile.DeviceInformation == 0) {
                        dosFile.DeviceInformation = ComputeDefaultDeviceInformation(dosFile);
                    }

                    dx = dosFile.DeviceInformation;
                    return (DosFileOperationResult.Value16(dosFile.DeviceInformation), null, dx);
                }
                return (DosFileOperationResult.Value16(dx), null, dx);

            case IoctlSubfunction.SetDeviceInformation:
                if ((dx >> 8) != 0) {
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Invalid data for Set Device Information - DH={DH:X2}", dx >> 8);
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.DataInvalid), null, dx);
                } else {
                    if (OpenFiles[handle] is IVirtualDevice device && (device.Information & 0x8000) > 0) {
                        return (DosFileOperationResult.NoValue(), device.GetStatus(true), dx);
                    }
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Device for handle {Handle} doesn't support Set Device Information", handle);
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
                }

            case IoctlSubfunction.ReadControlChannel:
                if (OpenFiles[handle] is IVirtualDevice readDevice &&
                    (readDevice.Information & 0xc000) > 0) {
                    if (readDevice is PrinterDevice printer && !printer.CanRead) {
                        if (_loggerService.IsEnabled(LogLevel.Warning)) {
                            _loggerService.LogWarning("IOCTL: Printer device {Device} doesn't support reading", printer.Name);
                        }
                        return (DosFileOperationResult.LogError(DosErrorCode.AccessDenied), null, dx);
                    }
                    uint buffer = MemoryUtils.ToPhysicalAddress(ds, dx);
                    if (readDevice.TryReadFromControlChannel(buffer, cx, out ushort? returnCode)) {
                        return (DosFileOperationResult.Value16(returnCode.Value), null, dx);
                    }
                }
                if (_loggerService.IsEnabled(LogLevel.Warning)) {
                    _loggerService.LogWarning("IOCTL: Device for handle {Handle} doesn't support reading from control channel", handle);
                }
                return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);

            case IoctlSubfunction.WriteControlChannel:
                if (OpenFiles[handle] is IVirtualDevice writtenDevice &&
                    (writtenDevice.Information & 0xc000) > 0) {
                    /* is character device with IOCTL support */
                    if (writtenDevice is PrinterDevice printer && !printer.CanWrite) {
                        if (_loggerService.IsEnabled(LogLevel.Warning)) {
                            _loggerService.LogWarning("IOCTL: Printer device {Device} doesn't support writing", printer.Name);
                        }
                        return (DosFileOperationResult.LogError(DosErrorCode.AccessDenied), null, dx);
                    }
                    uint buffer = MemoryUtils.ToPhysicalAddress(ds, dx);
                    if (writtenDevice.TryWriteToControlChannel(buffer, cx, out ushort? returnCode)) {
                        return (DosFileOperationResult.Value16(returnCode.Value), null, dx);
                    }
                }
                if (_loggerService.IsEnabled(LogLevel.Warning)) {
                    _loggerService.LogWarning("IOCTL: Device for handle {Handle} doesn't support writing to control channel", handle);
                }
                return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);

            case IoctlSubfunction.GetInputStatus:
                byte? inputStatus = null;
                if (OpenFiles[handle] is IVirtualDevice inputDevice) {
                    if ((inputDevice.Information & 0x8000) > 0) {
                        if (((inputDevice.Information & 0x40) > 0)) {
                            inputStatus = 0;
                        } else {
                            inputStatus = 0xFF;
                        }
                    }
                } else if (OpenFiles[handle] is VirtualFileBase file) {
                    long oldLocation = file.Position;
                    file.Seek(0, SeekOrigin.End);
                    long endLocation = file.Position;
                    if (oldLocation < endLocation) { //Still data available
                        inputStatus = 0xff;
                    } else {
                        inputStatus = 0x0; //EOF or beyond
                    }
                    file.Seek(oldLocation, SeekOrigin.Begin); //restore filelocation
                    if (_loggerService.IsEnabled(LogLevel.Trace)) {
                        _loggerService.LogTrace("IOCTL: Get input status on regular file with handle {Handle}, available={Available}",
                            handle, inputStatus != 0);
                    }
                }
                return (DosFileOperationResult.NoValue(), inputStatus, dx);

            case IoctlSubfunction.GetOutputStatus:
                if (OpenFiles[handle] is IVirtualDevice outputDevice &&
                    (outputDevice.Information & ExtDeviceBit) > 0) {
                    return (DosFileOperationResult.NoValue(), outputDevice.GetStatus(false), dx);
                }
                if (_loggerService.IsEnabled(LogLevel.Trace)) {
                    _loggerService.LogTrace("IOCTL: Get output status for handle {Handle}, reporting ready (0xFF)", handle);
                }
                return (DosFileOperationResult.NoValue(), 0xFF, dx);

            case IoctlSubfunction.IsDeviceRemovable:
                //* cdrom drives and drive A and B are removable */
                if (drive < 2) {
                    return (DosFileOperationResult.Value16(0), null, dx);
                }
                if (!_dosDriveManager.TryGetDriveAtIndex(drive, out mountedDrive)) {
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Unable to determine if drive {Drive} is removable", drive);
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
                }
                if (!mountedDrive.IsRemovable) {
                    return (DosFileOperationResult.Value16(1), null, dx);
                }
                if (_loggerService.IsEnabled(LogLevel.Warning)) {
                    _loggerService.LogWarning("IOCTL: Removable drive {Drive} does not support IsDeviceRemovable", drive);
                }
                return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);

            case IoctlSubfunction.IsDeviceRemote:
                if ((drive >= 2) && _dosDriveManager.TryGetDriveAtIndex(drive, out mountedDrive) && mountedDrive.IsRemote) {
                    dx = 0x1000;  // device is remote
                                  // undocumented bits always clear
                } else {
                    dx = 0x0802;  // Open/Close supported; 32bit access supported (any use? fixes Fable installer)
                                  // undocumented bits from device attribute word
                                  // TODO Set bit 9 on drives that don't support direct I/O
                }
                return (DosFileOperationResult.Value16(0x0300), null, dx);

            case IoctlSubfunction.SetSharingRetryCount:
                if (dx == 0) {
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Invalid retry count 0 for Set sharing retry count");
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
                }
                return (DosFileOperationResult.NoValue(), null, dx);

            case IoctlSubfunction.GenericBlockDeviceRequest:
                if (!_dosDriveManager.TryGetDriveAtIndex(drive, out mountedDrive)) {
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Access denied for drive {Drive} - drive not available", drive);
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.AccessDenied), null, dx);
                }
                if ((cx >> 8) != 0x08 || mountedDrive.IsRemovable) {
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Invalid or unsupported command 0x{Command:X2} for drive {Drive}",
                            cx >> 8, drive);
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
                }

                SegmentedAddress parameterBlock = new(ds, dx);

                switch ((IoctlGenericBlockCommand)(byte)cx) {
                    case IoctlGenericBlockCommand.GetDeviceParameters:
                        DosDeviceParameterBlock dosDeviceParameterBlock = new(_memory, parameterBlock.Linear);
                        dosDeviceParameterBlock.DeviceType = (byte)(drive >= 2 ? 0x05 : 0x07);
                        dosDeviceParameterBlock.DeviceAttributes = (ushort)(drive >= 2 ? 0x01 : 0x00);
                        dosDeviceParameterBlock.Cylinders = 0;
                        dosDeviceParameterBlock.MediaType = 0;
                        dosDeviceParameterBlock.BiosParameterBlock.BytesPerSector = 0x0200; // (Win3 File Mgr. uses it)
                        break;

                    case IoctlGenericBlockCommand.SetVolumeSerialNumber:
                        // TODO: pull new serial from DS:DX buffer and store it somewhere
                        if (_loggerService.IsEnabled(LogLevel.Warning)) {
                            _loggerService.LogWarning("IOCTL: Set Volume Serial Number called but not yet implemented for drive {Drive}", drive);
                        }
                        break;

                    case IoctlGenericBlockCommand.GetVolumeInformation: {
                            DosVolumeInfo dosVolumeInfo = new(_memory, parameterBlock.Linear);
                            dosVolumeInfo.SerialNumber = 0x1234;
                            dosVolumeInfo.VolumeLabel = mountedDrive.Label.ToUpperInvariant();
                            dosVolumeInfo.FileSystemType = drive < 2 ? "FAT12" : "FAT16";
                            break;
                        }

                    default:
                        if (_loggerService.IsEnabled(LogLevel.Error)) {
                            _loggerService.LogError(
                              "IOCTL: Unhandled Generic Block Device request CL=0x{Command:X2} for drive {Drive}",
                              (byte)cx, drive);
                        }
                        return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
                }
                return (DosFileOperationResult.Value16(0), null, dx);

            case IoctlSubfunction.GetLogicalDriveMap:
                byte mappedDrive;
                if (drive < 2) {
                    if (_dosDriveManager.HasDriveAtIndex(drive)) {
                        mappedDrive = (byte)(drive + 1);
                    } else {
                        mappedDrive = 1;
                    }
                } else if (_dosDriveManager.TryGetDriveAtIndex(drive, out mountedDrive) && mountedDrive.IsRemovable) {
                    if (_loggerService.IsEnabled(LogLevel.Warning)) {
                        _loggerService.LogWarning("IOCTL: Get Logical Drive Map not supported for removable drive {Drive}", drive);
                    }
                    return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
                } else { /* Only 1 logical drive assigned */
                    mappedDrive = 0;
                }
                return (DosFileOperationResult.Value16((ushort)(0x0700 | mappedDrive)), null, dx);

            default:
                if (_loggerService.IsEnabled(LogLevel.Error)) {
                    _loggerService.LogError("IOCTL: Invalid function number 0x{FunctionCode:X2}", operation);
                }
                return (DosFileOperationResult.LogError(DosErrorCode.FunctionNumberInvalid), null, dx);
        }
    }

    /// <summary>
    /// Gets the proper DOS path for the emulated program.
    /// </summary>
    /// <param name="programPath">The DOS or host path to the executable file.</param>
    /// <returns>A properly formatted DOS absolute path for the PSP env block.</returns>
    internal string GetDosProgramPath(string programPath) {
        string fileName = GetFileSpecWithoutSubFolderOrDriveInIt(programPath) ?? programPath;

        // Create a DOS path using the current drive and directory
        string currentDrive = _dosDriveManager.CurrentDrive.DosVolume;
        string currentDir = _dosDriveManager.CurrentDrive.CurrentDosDirectory;

        // Ensure current directory has trailing backslash
        if (!string.IsNullOrEmpty(currentDir) && !currentDir.EndsWith('\\')) {
            currentDir += '\\';
        }

        // Build the full DOS path
        string dosPath = $"{currentDrive}\\{currentDir}{fileName}";

        // Replace slashes and standardize
        dosPath = dosPath.Replace('/', '\\').ToUpperInvariant();

        // Clean up any double backslashes
        while (dosPath.Contains("\\\\")) {
            dosPath = dosPath.Replace("\\\\", "\\");
        }

        return dosPath;
    }
}
