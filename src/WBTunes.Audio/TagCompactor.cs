using System.Buffers.Binary;

namespace WBTunes.Audio;

/// <summary>
/// Gives back the space a smaller tag leaves behind. When TagLib writes a tag smaller than the one it replaces, it fills the difference with padding
/// (ID3v2 padding, a FLAC PADDING block, an MP4 <c>free</c> atom) so it needn't move the audio, which leaves the file as large as before.
/// This copies the file without that padding, keeping a little for later edits. It handles only layouts it fully understands and declines anything else.
/// </summary>
public static class TagCompactor
{
    /// <summary>Padding kept for later tag edits, as TagLib itself leaves.</summary>
    const int KeptPadding = 2048;
    /// <summary>Below this, rewriting the file isn't worth it.</summary>
    const int MinimumSaving = 4096;

    /// <summary>Writes <paramref name="source"/> to <paramref name="destination"/> without excess tag padding. False, with nothing written, when there is
    /// little to gain or the layout isn't one this handles: an MP3 starting with an ID3v2.3/2.4 tag, a FLAC file, or an MP4/M4A file.</summary>
    public static bool Compact(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var head = new byte[12];
        if (input.Read(head, 0, head.Length) < head.Length) return false;
        input.Position = 0;
        try
        {
            if (head[0] == 'I' && head[1] == 'D' && head[2] == '3') return Id3(input, destination);
            if (head[0] == 'f' && head[1] == 'L' && head[2] == 'a' && head[3] == 'C') return Flac(input, destination);
            if (head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p') return Mp4(input, destination);
            return false;
        }
        catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            try { File.Delete(destination); } catch (IOException) { }
            return false;
        }
    }

    static int Syncsafe(ReadOnlySpan<byte> b) => (b[0] & 0x7F) << 21 | (b[1] & 0x7F) << 14 | (b[2] & 0x7F) << 7 | b[3] & 0x7F;

    static bool Id3(FileStream input, string destination)
    {
        var header = new byte[10]; input.ReadExactly(header);
        var version = header[3];
        // Unsynchronised tags, extended headers and footers are left alone.
        if (version is not (3 or 4) || (header[5] & 0xF0) != 0 || ((header[6] | header[7] | header[8] | header[9]) & 0x80) != 0) return false;
        var size = Syncsafe(header.AsSpan(6));
        var body = new byte[size]; input.ReadExactly(body);
        var end = 0;
        while (end + 10 <= size && body[end] != 0)
        {
            for (var i = 0; i < 4; i++) if (!(body[end + i] is >= (byte)'A' and <= (byte)'Z' or >= (byte)'0' and <= (byte)'9')) return false;
            var frame = version == 4 ? Syncsafe(body.AsSpan(end + 4)) : (int)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(end + 4));
            if (frame < 0 || end + 10 + frame > size) return false;
            end += 10 + frame;
        }
        // What follows the frames must be padding.
        if (body.AsSpan(end).IndexOfAnyExcept((byte)0) >= 0) return false;
        var padding = Math.Min(size - end, KeptPadding);
        if (size - end - padding < MinimumSaving) return false;
        var newSize = end + padding;
        header[6] = (byte)(newSize >> 21 & 0x7F); header[7] = (byte)(newSize >> 14 & 0x7F); header[8] = (byte)(newSize >> 7 & 0x7F); header[9] = (byte)(newSize & 0x7F);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        output.Write(header); output.Write(body, 0, end); output.Write(new byte[padding]);
        input.CopyTo(output);
        return true;
    }

    static bool Flac(FileStream input, string destination)
    {
        input.Position = 4;
        var blocks = new List<(byte Type, byte[] Data)>();
        long padding = 0;
        var header = new byte[4];
        for (var last = false; !last;)
        {
            input.ReadExactly(header);
            last = (header[0] & 0x80) != 0;
            var type = (byte)(header[0] & 0x7F);
            var length = header[1] << 16 | header[2] << 8 | header[3];
            if (type == 127 || blocks.Count == 0 && padding == 0 && type != 0) return false;
            if (type == 1) { padding += length + 4; input.Seek(length, SeekOrigin.Current); continue; }
            var data = new byte[length]; input.ReadExactly(data);
            blocks.Add((type, data));
        }
        if (padding - KeptPadding - 4 < MinimumSaving) return false;
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        output.Write("fLaC"u8);
        foreach (var (type, data) in blocks)
        {
            output.WriteByte(type); output.WriteByte((byte)(data.Length >> 16)); output.WriteByte((byte)(data.Length >> 8)); output.WriteByte((byte)data.Length);
            output.Write(data);
        }
        output.WriteByte(0x81); output.WriteByte(0); output.WriteByte(KeptPadding >> 8); output.WriteByte(KeptPadding & 0xFF);
        output.Write(new byte[KeptPadding]);
        input.CopyTo(output);
        return true;
    }

    readonly record struct Atom(string Type, int Offset, int Size, int[] Ancestors);
    static readonly HashSet<string> Containers = new() { "moov", "trak", "mdia", "minf", "stbl", "udta", "meta", "edts" };

    /// <summary>The atoms within <paramref name="moov"/>, depth first, each with the offsets of the containers around it.</summary>
    static List<Atom> Walk(byte[] moov)
    {
        var atoms = new List<Atom>();
        void Visit(int start, int end, int[] ancestors)
        {
            for (var p = start; p < end;)
            {
                if (p + 8 > end) throw new ArgumentException("Truncated atom.");
                var size = (int)BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(p));
                // 64-bit and to-the-end sizes don't occur inside moov in practice; decline them.
                if (size < 8 || p + size > end) throw new ArgumentException("Unsupported atom size.");
                var type = System.Text.Encoding.Latin1.GetString(moov, p + 4, 4);
                atoms.Add(new Atom(type, p, size, ancestors));
                if (Containers.Contains(type)) Visit(p + 8 + (type == "meta" ? 4 : 0), p + size, ancestors.Append(p).ToArray());
                p += size;
            }
        }
        Visit(8, moov.Length, new[] { 0 });
        return atoms;
    }

    /// <summary>Every chunk offset in the stco and co64 tables, with where each sits in <paramref name="moov"/> and its width.</summary>
    static IEnumerable<(int At, long Value, bool Wide)> ChunkOffsets(byte[] moov, List<Atom> atoms)
    {
        foreach (var atom in atoms.Where(a => a.Type is "stco" or "co64"))
        {
            var wide = atom.Type == "co64";
            var count = (int)BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(atom.Offset + 12));
            if (16L + (long)count * (wide ? 8 : 4) > atom.Size) throw new ArgumentException("Bad chunk offset table.");
            for (var i = 0; i < count; i++)
            {
                var at = atom.Offset + 16 + i * (wide ? 8 : 4);
                yield return (at, wide ? (long)BinaryPrimitives.ReadUInt64BigEndian(moov.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(at)), wide);
            }
        }
    }

    static bool Mp4(FileStream input, string destination)
    {
        // The top level: find moov, and refuse fragmented files.
        long moovAt = -1, moovSize = 0; var header = new byte[16];
        for (long p = 0; p < input.Length;)
        {
            input.Position = p; input.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = System.Text.Encoding.Latin1.GetString(header, 4, 4);
            if (size == 1) { input.ReadExactly(header, 8, 8); size = (long)BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8)); }
            else if (size == 0) size = input.Length - p;
            if (size < 8 || p + size > input.Length) return false;
            if (type == "moof") return false;
            if (type == "moov") { if (moovAt >= 0) return false; moovAt = p; moovSize = size; }
            p += size;
        }
        if (moovAt < 0 || moovSize > 256 << 20) return false;
        var moov = new byte[moovSize];
        input.Position = moovAt; input.ReadExactly(moov);
        if (BinaryPrimitives.ReadUInt32BigEndian(moov) != moovSize) return false;
        var atoms = Walk(moov);
        // The padding TagLib leaves is a free atom in moov, udta or meta.
        var removable = atoms.Where(a => a.Type is "free" or "skip" && System.Text.Encoding.Latin1.GetString(moov, a.Ancestors[^1] + 4, 4) is "moov" or "udta" or "meta").ToList();
        var removed = removable.Sum(a => (long)a.Size);
        if (removed < MinimumSaving) return false;
        var oldOffsets = ChunkOffsets(moov, atoms).ToList();
        foreach (var free in removable)
            foreach (var ancestor in free.Ancestors)
                BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(ancestor), BinaryPrimitives.ReadUInt32BigEndian(moov.AsSpan(ancestor)) - (uint)free.Size);
        var compact = new byte[moov.Length - removed];
        var write = 0; var read = 0;
        foreach (var free in removable.OrderBy(a => a.Offset))
        {
            moov.AsSpan(read, free.Offset - read).CopyTo(compact.AsSpan(write)); write += free.Offset - read; read = free.Offset + free.Size;
        }
        moov.AsSpan(read).CopyTo(compact.AsSpan(write));
        // Audio stored after moov moves up by what was removed, so its chunk offsets do too.
        var newAtoms = Walk(compact);
        var newOffsets = ChunkOffsets(compact, newAtoms).ToList();
        if (newOffsets.Count != oldOffsets.Count) return false;
        foreach (var (at, value, wide) in newOffsets)
        {
            if (value < moovAt + moovSize) { if (value >= moovAt) return false; continue; }
            if (wide) BinaryPrimitives.WriteUInt64BigEndian(compact.AsSpan(at), (ulong)(value - removed));
            else BinaryPrimitives.WriteUInt32BigEndian(compact.AsSpan(at), (uint)(value - removed));
        }
        using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16))
        {
            input.Position = 0; CopyBytes(input, output, moovAt);
            output.Write(compact);
            input.Position = moovAt + moovSize; input.CopyTo(output);
            // Check that every chunk is still found where its table says, holding the same audio as before.
            var adjusted = ChunkOffsets(compact, newAtoms).ToList();
            var before = new byte[16]; var after = new byte[16];
            for (var i = 0; i < oldOffsets.Count; i++)
            {
                input.Position = oldOffsets[i].Value; var a = input.Read(before);
                output.Position = adjusted[i].Value; var b = output.Read(after);
                if (a != b || !before.AsSpan(0, a).SequenceEqual(after.AsSpan(0, b))) throw new ArgumentException("Chunk offsets didn't line up.");
            }
        }
        return true;
    }

    static void CopyBytes(Stream input, Stream output, long count)
    {
        var buffer = new byte[1 << 16];
        while (count > 0)
        {
            var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, count));
            if (read == 0) throw new EndOfStreamException();
            output.Write(buffer, 0, read); count -= read;
        }
    }
}
