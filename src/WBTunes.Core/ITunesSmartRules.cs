using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WBTunes.Core;

/// <summary>Decodes supported iTunes SLst smart criteria. Format informed by cvzi/itunes_smartplaylist (MIT); see THIRD-PARTY-NOTICES.md. Unknown semantics are rejected rather than silently broadened.</summary>
public static class ITunesSmartRules
{
    public static bool TryDecode(string infoBase64, string criteriaBase64, out TrackQuery? query, out string reason, string libraryId = "")
    {
        query = null;
        try
        {
            var info = Convert.FromBase64String(infoBase64);
            var data = Convert.FromBase64String(criteriaBase64);
            if (info.Length < 14 || data.Length < 140 || Encoding.ASCII.GetString(data, 0, 4) != "SLst") throw new InvalidDataException("Invalid smart playlist data.");
            if (info[0] == 0) throw new InvalidDataException("Live updating is disabled in iTunes.");
            var q = new TrackQuery();
            if (info[2] != 0)
            {
                // Bytes 3, 4-7 and 8-11 hold the limit unit, selection method and amount. iTunes defaults new playlists
                // to "25 items selected by random", which is how selection method 2 is identified as random.
                var unit = info[3] switch { 1 => "minutes", 2 => "MB", 3 => "items", 4 => "hours", 5 => "GB", _ => throw new InvalidDataException($"Unsupported iTunes limit unit {info[3]}.") };
                if (ReadUInt(info, 4) != 2) throw new InvalidDataException("Only limits selected by random are supported.");
                var amount = ReadUInt(info, 8);
                if (amount == 0) throw new InvalidDataException("Invalid smart playlist limit.");
                q.SelectionLimit = new SmartLimit { Unit = unit, Value = amount };
            }
            if (info[12] != 0) q.EnabledStates.Add(1);
            if (info[1] != 0)
            {
                var offset = 139;
                var count = ReadUInt(data, 8);
                q.RuleGroup = ReadGroup(data, ref offset, count, data[15], 0, libraryId);
                // Offsets point to the last byte of each four-byte field identifier.
                if (offset > data.Length + 3) throw new InvalidDataException("Truncated smart playlist rules.");
            }
            query = q; reason = ""; return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or OverflowException or ArgumentOutOfRangeException or IndexOutOfRangeException or DecoderFallbackException)
        { reason = ex.Message; return false; }
    }
    private static uint ReadUInt(byte[] data, int offset)
    {
        if (offset < 0 || offset + 4 > data.Length) throw new InvalidDataException("Truncated smart playlist data.");
        return BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
    }
    private static SmartRuleGroup ReadGroup(byte[] data, ref int offset, uint count, byte logic, int depth, string libraryId)
    {
        if (depth > 16 || count > 1000 || logic > 1) throw new InvalidDataException("Unsupported smart playlist group.");
        var group = new SmartRuleGroup { Match = logic == 0 ? "all" : "any" };
        for (var n = 0u; n < count; n++)
        {
            if (offset + 58 > data.Length) throw new InvalidDataException("Truncated smart playlist rule.");
            var id = data[offset];
            if (id == 0)
            {
                var childCount = ReadUInt(data, offset + 61); var childLogic = data[offset + 68];
                offset += 192;
                group.Groups.Add(ReadGroup(data, ref offset, childCount, childLogic, depth + 1, libraryId));
                continue;
            }
            if (id == 0x3c)
            {
                if (offset + 121 > data.Length || data[offset + 1] is not (0 or 2) || string.IsNullOrWhiteSpace(libraryId)) throw new InvalidDataException("Unsupported media-kind rule.");
                var mediaKind = ReadUInt(data, offset + 57);
                var action = data[offset + 4];
                if (action != 1 && !(action == 0 && ReadUInt(data, offset + 81) == mediaKind)) throw new InvalidDataException("Unsupported media-kind operator.");
                var negative = data[offset + 1] == 2;
                // iTunes builds its built-in lists from composite masks. See "Built-in list rules" in docs/ITUNES-RESEARCH.md for the evidence; each is only recognized in the form it was observed.
                var kind = mediaKind switch { 1 => "Music", 8 => "Audiobooks", 2 or 0x20 or 0x40 or 0x400 => "ExcludedVideo", 0x1021B1 when !negative => "Music", 0x208004 or 0x20A004 when negative => "ExcludedPodcast", _ => throw new InvalidDataException($"Unsupported iTunes media kind 0x{mediaKind:X}.") };
                group.Rules.Add(new SmartRule { Field = "MediaKind", Operator = data[offset + 1] == 0 ? "is" : "isNot", Value = kind, SourceLibraryId = libraryId });
                offset += 124; continue;
            }
            if (id == 0x85)
            {
                if (offset + 121 > data.Length || data[offset + 1] is not (0 or 2) || data[offset + 4] != 0) throw new InvalidDataException("Unsupported iTunes location rule.");
                var location = ReadUInt(data, offset + 57);
                if (location != 1 || ReadUInt(data, offset + 81) != location) throw new InvalidDataException($"Unsupported iTunes location 0x{location:X}.");
                group.Rules.Add(new SmartRule { Field = "Location", Operator = data[offset + 1] == 0 ? "is" : "isNot", Value = "Computer" });
                offset += 124; continue;
            }
            if (id == 0x28)
            {
                if (offset + 121 > data.Length || data[offset + 4] != 1 || data[offset + 1] is not (0 or 2) || string.IsNullOrWhiteSpace(libraryId))
                    throw new InvalidDataException("Unsupported playlist reference.");
                var persistentId = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset + 53, 8)).ToString("X16", CultureInfo.InvariantCulture);
                group.Rules.Add(new SmartRule { Field = "Playlist", Operator = data[offset + 1] == 0 ? "is" : "isNot", Value = persistentId, SourceLibraryId = libraryId });
                offset += 124; continue;
            }
            if (id is 0x10 or 0x17)
            {
                var fieldName = id == 0x10 ? "DateAdded" : "LastPlayed";
                var signByte = data[offset + 1]; var operationByte = data[offset + 4];
                string dateOperator, dateValue;
                if (operationByte is 0x10 or 0x40 && signByte == 0)
                {
                    dateOperator = operationByte == 0x10 ? "isAfter" : "isBefore";
                    dateValue = DateTimeOffset.FromUnixTimeSeconds((long)ReadUInt(data, offset + 57) - 2082844800L).ToString("O", CultureInfo.InvariantCulture);
                }
                else if (operationByte == 0 && data[offset + 3] == 2 && signByte is 0 or 2)
                {
                    dateOperator = signByte == 0 ? "withinLast" : "notWithinLast";
                    var unitCount = unchecked((uint)(0 - ReadUInt(data, offset + 65)));
                    var seconds = checked((long)unitCount * ReadUInt(data, offset + 73));
                    dateValue = seconds.ToString(CultureInfo.InvariantCulture);
                }
                else throw new InvalidDataException("Unsupported iTunes date rule operator.");
                group.Rules.Add(new SmartRule { Field = fieldName, Operator = dateOperator, Value = dateValue }); offset += 124; continue;
            }
            var (field, numeric) = id switch
            {
                0x02 => ("Title", false), 0x03 => ("Album", false), 0x04 => ("Artist", false), 0x47 => ("AlbumArtist", false),
                0x08 => ("Genre", false), 0x09 => ("Kind", false), 0x0e => ("Comments", false), 0x12 => ("Composer", false), 0x27 => ("Grouping", false),
                0x05 => ("BitRate", true), 0x06 => ("SampleRate", true), 0x23 => ("BPM", true), 0x1f => ("Compilation", true),
                0x07 => ("Year", true), 0x0b => ("TrackNumber", true), 0x0c => ("FileSizeBytes", true), 0x0d => ("DurationMs", true),
                0x16 => ("PlayCount", true), 0x18 => ("DiscNumber", true), 0x19 => ("Rating", true), 0x44 => ("SkipCount", true),
                _ => throw new InvalidDataException($"Unsupported iTunes smart field 0x{id:X2}.")
            };
            var sign = data[offset + 1]; var op = data[offset + 4];
            if (numeric)
            {
                if (sign is not (0 or 2)) throw new InvalidDataException("Unsupported numeric rule sign.");
                var operation = op switch { 1 when sign == 0 => "is", 1 when sign == 2 => "isNot", 0x10 when sign == 0 => "greaterThan", 0x40 when sign == 0 => "lessThan", _ => throw new InvalidDataException("Unsupported numeric rule operator.") };
                if (ReadUInt(data, offset + 53) != 0) throw new InvalidDataException("A 64-bit numeric smart value is not supported.");
                var value = ReadUInt(data, offset + 57);
                group.Rules.Add(new SmartRule { Field = field, Operator = operation, Value = value.ToString(CultureInfo.InvariantCulture) });
                offset += 124;
            }
            else
            {
                if (sign is not (1 or 3)) throw new InvalidDataException("Unsupported text rule sign.");
                var operation = (op, sign) switch { (1, 1) => "is", (1, 3) => "isNot", (2, 1) => "contains", (2, 3) => "doesNotContain", (4, 1) => "startsWith", (8, 1) => "endsWith", _ => throw new InvalidDataException("Unsupported text rule operator.") };
                var size = checked((int)ReadUInt(data, offset + 49));
                if (size < 0 || size % 2 != 0 || offset + 53 + size > data.Length) throw new InvalidDataException("Invalid smart playlist text length.");
                var value = new UnicodeEncoding(true, false, true).GetString(data, offset + 53, size).TrimEnd('\0');
                group.Rules.Add(new SmartRule { Field = field, Operator = operation, Value = value });
                offset += 56 + size;
            }
        }
        return group;
    }
}

