using System;

namespace AiSniProxy.Core;

public enum SniParseStatus
{
    NeedMoreData,
    Success,
    NotTls
}

public sealed record SniParseResult(SniParseStatus Status, string? ServerName, int RecordLength);

public static class SniInspector
{
    public const int MaxRecordSize = 16384;

    private static readonly SniParseResult NeedMore = new(SniParseStatus.NeedMoreData, null, 0);

    public static SniParseResult Inspect(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 2)
        {
            return buffer.Length > 0 && buffer[0] != 0x16 ? NotTls() : NeedMore;
        }

        if (buffer[0] != 0x16 || buffer[1] != 3)
        {
            return NotTls();
        }

        if (buffer.Length < 5)
        {
            return NeedMore;
        }

        var recordLength = (buffer[3] << 8) | buffer[4];
        if (recordLength > MaxRecordSize || recordLength < 4)
        {
            return NotTls();
        }

        if (buffer.Length < 5 + recordLength)
        {
            return NeedMore;
        }

        var record = buffer.Slice(5, recordLength);
        if (record[0] != 0x01)
        {
            return NotTls();
        }

        var name = ReadClientHello(record.Slice(4));
        return new SniParseResult(SniParseStatus.Success, name, 5 + recordLength);
    }

    private static string? ReadClientHello(ReadOnlySpan<byte> body)
    {
        var offset = 2 + 32;
        if (body.Length < offset + 1)
        {
            return null;
        }

        offset += 1 + body[offset];
        if (body.Length < offset + 2)
        {
            return null;
        }

        offset += 2 + ((body[offset] << 8) | body[offset + 1]);
        if (body.Length < offset + 1)
        {
            return null;
        }

        offset += 1 + body[offset];
        if (body.Length < offset + 2)
        {
            return null;
        }

        var extensionsLength = (body[offset] << 8) | body[offset + 1];
        offset += 2;
        if (body.Length < offset + extensionsLength)
        {
            return null;
        }

        return ReadExtensions(body.Slice(offset, extensionsLength));
    }

    private static string? ReadExtensions(ReadOnlySpan<byte> extensions)
    {
        var offset = 0;
        string? serverName = null;

        while (offset + 4 <= extensions.Length)
        {
            var type = (extensions[offset] << 8) | extensions[offset + 1];
            var length = (extensions[offset + 2] << 8) | extensions[offset + 3];
            var dataStart = offset + 4;
            if (dataStart + length > extensions.Length)
            {
                break;
            }

            if (type == 0 && serverName is null)
            {
                serverName = ParseServerNameList(extensions.Slice(dataStart, length));
            }

            offset = dataStart + length;
        }

        return serverName;
    }

    private static string? ParseServerNameList(ReadOnlySpan<byte> list)
    {
        if (list.Length < 2)
        {
            return null;
        }

        var end = 2 + ((list[0] << 8) | list[1]);
        if (end > list.Length)
        {
            return null;
        }

        var offset = 2;
        while (offset + 3 <= end)
        {
            var nameType = list[offset];
            var nameLength = (list[offset + 1] << 8) | list[offset + 2];
            var dataStart = offset + 3;
            if (dataStart + nameLength > end)
            {
                return null;
            }

            if (nameType == 0)
            {
                return DecodeName(list.Slice(dataStart, nameLength));
            }

            offset = dataStart + nameLength;
        }

        return null;
    }

    private static string? DecodeName(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0 || bytes.Length > 253)
        {
            return null;
        }

        foreach (var b in bytes)
        {
            var c = (char)b;
            var valid = (c is >= 'a' and <= 'z') ||
                        (c is >= 'A' and <= 'Z') ||
                        (c is >= '0' and <= '9') ||
                        c is '.' or '-' or '_';
            if (!valid)
            {
                return null;
            }
        }

        return System.Text.Encoding.ASCII.GetString(bytes).ToLowerInvariant();
    }

    private static SniParseResult NotTls() => new(SniParseStatus.NotTls, null, 0);
}
