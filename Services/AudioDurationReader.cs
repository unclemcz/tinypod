namespace tinypod.Services;

/// <summary>
/// Reads the exact length of an audio file.
///
/// The duration a feed publishes is an estimate: publishers compute it from the size of
/// the file and the bitrate they aimed for. When the size in the feed is wrong, the
/// duration is wrong with it — and nothing in the feed says so. The Daily is an example:
/// its length attribute is a megabyte short of the file it points at, which makes every
/// episode look two minutes shorter than it is.
///
/// The file itself knows how long it is, so once it is on disk the app can measure it.
/// </summary>
public static class AudioDurationReader
{
    /// <summary>The length of the file, or null when it cannot be read.</summary>
    public static TimeSpan? ReadDuration(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);

            var head = new byte[12];
            var read = stream.Read(head, 0, head.Length);
            if (read < 4)
            {
                return null;
            }

            // "ftyp" at offset 4 → an mp4 container (m4a, mp4).
            if (read >= 8 && head[4] == (byte)'f' && head[5] == (byte)'t' &&
                head[6] == (byte)'y' && head[7] == (byte)'p')
            {
                return Mp4Duration.Read(stream);
            }

            // An ID3 tag or a frame sync → mp3.
            if (head[0] == (byte)'I' || (head[0] == 0xFF && (head[1] & 0xE0) == 0xE0))
            {
                return Mp3Duration.Read(stream);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// Counts the frames of an mp3 to find out how long it plays.
///
/// Every frame says how many samples it holds and which sample rate the file uses, so
/// the length follows from the frames themselves — no matter what the feed claims, and
/// no matter whether the file is a constant or a variable bitrate.
/// </summary>
internal static class Mp3Duration
{
    /// <summary>
    /// The bitrates in kbps, by group and by index. The groups are: MPEG1 Layer I,
    /// MPEG1 Layer II, MPEG1 Layer III, MPEG2 Layer I and MPEG2 Layer II and III.
    /// </summary>
    private static readonly int[,] Bitrates =
    {
        { 0, 32, 64, 96, 128, 160, 192, 224, 256, 288, 320, 352, 384, 416, 448, 0 },
        { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 0 },
        { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 },
        { 0, 32, 48, 56, 64, 80, 96, 112, 128, 144, 160, 176, 192, 224, 256, 0 },
        { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 },
    };

    /// <summary>The sample rates, by version (MPEG1, MPEG2, MPEG2.5) and by index.</summary>
    private static readonly int[,] SampleRates =
    {
        { 44100, 48000, 32000, 0 },
        { 22050, 24000, 16000, 0 },
        { 11025, 12000, 8000, 0 },
    };

    /// <summary>Reads the length of an mp3.</summary>
    public static TimeSpan? Read(Stream stream)
    {
        stream.Seek(0, SeekOrigin.Begin);
        SkipTag(stream);

        var header = new byte[4];
        var seconds = 0d;
        var frames = 0;

        while (frames < 4_000_000)
        {
            if (!ReadHeader(stream, header))
            {
                break;
            }

            // The version: 3 is MPEG1, 2 is MPEG2 and 0 is MPEG2.5. The layer: 3 is
            // Layer I, 2 is Layer II and 1 is Layer III.
            var version = (header[1] >> 3) & 0x03;
            var layer = (header[1] >> 1) & 0x03;

            if (version == 1 || layer == 0)
            {
                // Reserved values — this is not a frame after all.
                continue;
            }

            var bitrateIndex = (header[2] >> 4) & 0x0F;
            var rateIndex = (header[2] >> 2) & 0x03;
            var padding = (header[2] >> 1) & 0x01;

            if (bitrateIndex is 0 or 15 || rateIndex == 3)
            {
                // Free, bad or reserved.
                continue;
            }

            var group = version == 3
                ? layer == 3 ? 0 : layer == 2 ? 1 : 2
                : layer == 3 ? 3 : 4;

            var rateVersion = version == 3 ? 0 : version == 2 ? 1 : 2;
            var bitrate = Bitrates[group, bitrateIndex] * 1000;
            var sampleRate = SampleRates[rateVersion, rateIndex];

            if (bitrate <= 0 || sampleRate <= 0)
            {
                continue;
            }

            var samples = layer == 3 ? 384 : layer == 2 ? 1152 : version == 3 ? 1152 : 576;

            var length = layer == 3
                ? (12 * bitrate / sampleRate + padding) * 4
                : samples / 8 * bitrate / sampleRate + padding;

            // A frame without a checksum carries two extra bytes.
            if ((header[1] & 0x01) == 0)
            {
                length += 2;
            }

            if (length < 4)
            {
                continue;
            }

            seconds += samples / (double)sampleRate;
            frames++;

            // The four header bytes are already read.
            stream.Seek(length - 4, SeekOrigin.Current);
        }

        return frames == 0 ? null : TimeSpan.FromSeconds(seconds);
    }

    /// <summary>Skips the ID3 tag at the start of the file, if there is one.</summary>
    private static void SkipTag(Stream stream)
    {
        var tag = new byte[10];
        if (stream.Read(tag, 0, 10) < 10)
        {
            stream.Seek(0, SeekOrigin.Begin);
            return;
        }

        if (tag[0] != (byte)'I' || tag[1] != (byte)'D' || tag[2] != (byte)'3')
        {
            stream.Seek(0, SeekOrigin.Begin);
            return;
        }

        // The size is stored as four bytes of seven bits each.
        var size = ((tag[6] & 0x7F) << 21) | ((tag[7] & 0x7F) << 14) |
                   ((tag[8] & 0x7F) << 7) | (tag[9] & 0x7F);

        var length = 10L + size;

        // The footer of the tag is another ten bytes.
        if ((tag[5] & 0x10) != 0)
        {
            length += 10;
        }

        stream.Seek(length, SeekOrigin.Begin);
    }

    /// <summary>Reads the next frame header, skipping whatever is not a frame.</summary>
    private static bool ReadHeader(Stream stream, byte[] header)
    {
        while (true)
        {
            var first = stream.ReadByte();
            if (first < 0)
            {
                return false;
            }

            if (first != 0xFF)
            {
                continue;
            }

            var second = stream.ReadByte();
            if (second < 0)
            {
                return false;
            }

            if ((second & 0xE0) != 0xE0)
            {
                // The byte after the marker may be the start of the next one.
                stream.Seek(-1, SeekOrigin.Current);
                continue;
            }

            header[0] = 0xFF;
            header[1] = (byte)second;

            if (stream.Read(header, 2, 2) < 2)
            {
                return false;
            }

            return true;
        }
    }
}

/// <summary>
/// Reads the length of an mp4 container (m4a, mp4) from its header box.
/// </summary>
internal static class Mp4Duration
{
    /// <summary>Reads the length of an mp4 file.</summary>
    public static TimeSpan? Read(Stream stream)
    {
        stream.Seek(0, SeekOrigin.Begin);

        while (true)
        {
            var size = ReadUInt32(stream);
            var type = ReadType(stream);

            if (size < 8)
            {
                return null;
            }

            if (type == "moov")
            {
                var end = stream.Position + size - 8;

                while (stream.Position < end)
                {
                    var childSize = ReadUInt32(stream);
                    var childType = ReadType(stream);

                    if (childSize < 8)
                    {
                        return null;
                    }

                    if (childType == "mvhd")
                    {
                        return ReadHeaderBox(stream);
                    }

                    stream.Seek(childSize - 8, SeekOrigin.Current);
                }

                return null;
            }

            stream.Seek(size - 8, SeekOrigin.Current);
        }
    }

    /// <summary>Reads the movie header box, which holds the timescale and the length.</summary>
    private static TimeSpan? ReadHeaderBox(Stream stream)
    {
        var version = stream.ReadByte();
        if (version < 0)
        {
            return null;
        }

        // The three flags follow the version.
        if (Skip(stream, 3) != 3)
        {
            return null;
        }

        uint timescale;
        long duration;

        if (version == 1)
        {
            // The creation and modification times take eight bytes each.
            if (Skip(stream, 16) != 16)
            {
                return null;
            }

            timescale = ReadUInt32(stream);
            duration = (long)ReadUInt64(stream);
        }
        else
        {
            if (Skip(stream, 8) != 8)
            {
                return null;
            }

            timescale = ReadUInt32(stream);
            duration = ReadUInt32(stream);
        }

        if (timescale == 0)
        {
            return null;
        }

        return TimeSpan.FromSeconds(duration / (double)timescale);
    }

    /// <summary>Skips a number of bytes; returns how many were skipped.</summary>
    private static int Skip(Stream stream, int count)
    {
        if (stream.Seek(count, SeekOrigin.Current) != stream.Position)
        {
            return 0;
        }

        return count;
    }

    private static uint ReadUInt32(Stream stream)
    {
        var buffer = new byte[4];
        if (stream.Read(buffer, 0, 4) < 4)
        {
            return 0;
        }

        return (uint)((buffer[0] << 24) | (buffer[1] << 16) | (buffer[2] << 8) | buffer[3]);
    }

    private static ulong ReadUInt64(Stream stream)
    {
        var buffer = new byte[8];
        if (stream.Read(buffer, 0, 8) < 8)
        {
            return 0;
        }

        ulong value = 0;
        foreach (var b in buffer)
        {
            value = (value << 8) | b;
        }

        return value;
    }

    private static string ReadType(Stream stream)
    {
        var buffer = new byte[4];
        if (stream.Read(buffer, 0, 4) < 4)
        {
            return string.Empty;
        }

        return System.Text.Encoding.ASCII.GetString(buffer);
    }
}
