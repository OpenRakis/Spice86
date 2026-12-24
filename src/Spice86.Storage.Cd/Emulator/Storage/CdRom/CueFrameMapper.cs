using System.Collections.Generic;
using System.Linq;

namespace Spice86.Shared.Emulator.Storage.CdRom;

/// <summary>
/// Converts a parsed <see cref="CueSheet"/> into the disc position, length and file position of each track.
/// INDEX times count from the start of the FILE they follow. The files, and the gaps of PREGAP and POSTGAP
/// directives, follow each other on the disc, and LBA 0 is the first sector of the first file.
/// </summary>
public sealed class CueFrameMapper {
    /// <summary>
    /// Builds a sector-accurate layout for every track in <paramref name="sheet"/>.
    /// </summary>
    /// <param name="sheet">Parsed CUE sheet whose entries will be grouped per track.</param>
    /// <param name="fileLengthProvider">
    /// Delegate returning the byte length of a given file path. Invoked for the last track of each file.
    /// </param>
    /// <returns>One <see cref="CueTrackLayout"/> per declared track, in CUE order.</returns>
    public static IReadOnlyList<CueTrackLayout> BuildLayout(CueSheet sheet, Func<string, long> fileLengthProvider) {
        if (sheet == null) {
            throw new ArgumentNullException(nameof(sheet));
        }
        if (fileLengthProvider == null) {
            throw new ArgumentNullException(nameof(fileLengthProvider));
        }

        List<RawTrack> raws = CollectRawTracks(sheet);
        List<CueTrackLayout> resolved = new List<CueTrackLayout>(raws.Count);

        int fileStartLba = 0;
        long fileByteOffset = 0;

        for (int i = 0; i < raws.Count; i++) {
            RawTrack current = raws[i];
            int sectorSize = TrackModeSectorSize(current.TrackMode);
            int? index00Frames = current.Index00Frames;
            if (i == 0 || raws[i - 1].FileName != current.FileName) {
                // All sectors before the first INDEX 01 of a file are the gap of its first track.
                index00Frames = 0;
                fileByteOffset = (long)current.Index01Frames * sectorSize;
            }
            // The PREGAP of the first track lies before LBA 0.
            if (i > 0) {
                fileStartLba += current.Pregap;
            }
            int startLba = fileStartLba + current.Index01Frames;

            RawTrack? nextInFile = i + 1 < raws.Count && raws[i + 1].FileName == current.FileName ? raws[i + 1] : null;
            int lengthSectors = nextInFile != null
                ? (nextInFile.Index00Frames ?? nextInFile.Index01Frames) - current.Index01Frames
                : (int)((fileLengthProvider(current.FileName) - fileByteOffset) / sectorSize);
            lengthSectors = Math.Max(1, lengthSectors);

            CueTrackLayout layout = new CueTrackLayout(
                trackNumber: current.TrackNumber,
                fileName: current.FileName,
                fileType: current.FileType,
                trackMode: current.TrackMode,
                index01Frames: current.Index01Frames,
                index00Frames: index00Frames,
                startLba: startLba,
                lengthSectors: lengthSectors,
                fileByteOffset: fileByteOffset,
                sectorSize: sectorSize,
                pregapFrames: current.Pregap,
                postgapFrames: current.Postgap);
            resolved.Add(layout);

            fileStartLba += current.Postgap;
            if (nextInFile != null) {
                int gapSectors = nextInFile.Index01Frames - current.Index01Frames - lengthSectors;
                fileByteOffset += (long)lengthSectors * sectorSize
                    + (long)gapSectors * TrackModeSectorSize(nextInFile.TrackMode);
            } else {
                fileStartLba += current.Index01Frames + lengthSectors;
            }
        }

        return resolved;
    }

    private static List<RawTrack> CollectRawTracks(CueSheet sheet) {
        Dictionary<int, List<CueEntry>> byTrack = new Dictionary<int, List<CueEntry>>();
        foreach (CueEntry entry in sheet.Entries) {
            if (!byTrack.TryGetValue(entry.TrackNumber, out List<CueEntry>? bucket)) {
                bucket = new List<CueEntry>();
                byTrack[entry.TrackNumber] = bucket;
            }
            bucket.Add(entry);
        }

        List<int> trackNumbers = new List<int>(byTrack.Keys);
        trackNumbers.Sort();

        List<RawTrack> raws = new List<RawTrack>(trackNumbers.Count);
        foreach (int trackNum in trackNumbers) {
            List<CueEntry> entries = byTrack[trackNum];
            if (entries.Count == 0) {
                continue;
            }
            CueEntry? idx01 = entries.FirstOrDefault(e => e.IndexNumber == 1);
            CueEntry first = idx01 ?? entries[0];
            // Some sheets put INDEX 00 at the end of the previous file. That gap is part of the previous track.
            CueEntry? idx00 = entries.FirstOrDefault(e => e.IndexNumber == 0 && e.FileName == first.FileName);
            int index01 = idx01 != null ? idx01.IndexMsf : 0;
            int? index00 = idx00 != null ? idx00.IndexMsf : (int?)null;

            raws.Add(new RawTrack(
                trackNum,
                first.FileName,
                first.FileType,
                first.TrackMode,
                index01,
                index00,
                first.Pregap,
                first.Postgap));
        }

        return raws;
    }

    private static int TrackModeSectorSize(string trackMode) {
        if (trackMode.Equals("MODE1/2048", StringComparison.OrdinalIgnoreCase)) {
            return 2048;
        }
        if (trackMode.Equals("MODE2/2336", StringComparison.OrdinalIgnoreCase)) {
            return 2336;
        }
        return 2352;
    }

    private sealed class RawTrack {
        public int TrackNumber { get; }
        public string FileName { get; }
        public CueFileType FileType { get; }
        public string TrackMode { get; }
        public int Index01Frames { get; }
        public int? Index00Frames { get; }
        public int Pregap { get; }
        public int Postgap { get; }

        public RawTrack(
            int trackNumber,
            string fileName,
            CueFileType fileType,
            string trackMode,
            int index01Frames,
            int? index00Frames,
            int pregap,
            int postgap) {
            TrackNumber = trackNumber;
            FileName = fileName;
            FileType = fileType;
            TrackMode = trackMode;
            Index01Frames = index01Frames;
            Index00Frames = index00Frames;
            Pregap = pregap;
            Postgap = postgap;
        }
    }
}
