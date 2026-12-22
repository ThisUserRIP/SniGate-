using System;
using System.Buffers.Binary;
using Xunit;

namespace AiSniProxy.Core.Tests;

public class SniInspectorTests
{
    [Fact]
    public void Inspect_ExtractsServerName()
    {
        var hello = BuildClientHello("claude.ai");

        var result = SniInspector.Inspect(hello);

        Assert.Equal(SniParseStatus.Success, result.Status);
        Assert.Equal("claude.ai", result.ServerName);
        Assert.Equal(hello.Length, result.RecordLength);
    }

    [Fact]
    public void Inspect_NormalizesCase()
    {
        var hello = BuildClientHello("Claude.AI");

        var result = SniInspector.Inspect(hello);

        Assert.Equal("claude.ai", result.ServerName);
    }

    [Fact]
    public void Inspect_NeedsMoreDataForTruncatedHeader()
    {
        var hello = BuildClientHello("claude.ai");

        for (var take = 1; take <= 4; take++)
        {
            var result = SniInspector.Inspect(hello.AsSpan(0, take));
            Assert.Equal(SniParseStatus.NeedMoreData, result.Status);
        }
    }

    [Fact]
    public void Inspect_NeedsMoreDataForTruncatedRecord()
    {
        var hello = BuildClientHello("chatgpt.com");

        for (var take = 5; take < hello.Length; take += 17)
        {
            var result = SniInspector.Inspect(hello.AsSpan(0, take));
            Assert.Equal(SniParseStatus.NeedMoreData, result.Status);
        }
    }

    [Fact]
    public void Inspect_HttpRequestIsNotTls()
    {
        var result = SniInspector.Inspect("GET / HTTP/1.1\r\nHost: claude.ai\r\n\r\n"u8.ToArray());

        Assert.Equal(SniParseStatus.NotTls, result.Status);
        Assert.Null(result.ServerName);
    }

    [Fact]
    public void Inspect_SshBannerIsNotTls()
    {
        var result = SniInspector.Inspect("SSH-2.0-OpenSSH_9.6\r\n"u8.ToArray());

        Assert.Equal(SniParseStatus.NotTls, result.Status);
    }

    [Fact]
    public void Inspect_OversizedRecordIsNotTls()
    {
        var bytes = new byte[] { 0x16, 0x03, 0x01, 0xFF, 0xFF };

        var result = SniInspector.Inspect(bytes);

        Assert.Equal(SniParseStatus.NotTls, result.Status);
    }

    [Fact]
    public void Inspect_HelloWithoutServerNameExtension()
    {
        var hello = BuildClientHello(null, (0x2B, new byte[] { 0x03, 0x04 }));

        var result = SniInspector.Inspect(hello);

        Assert.Equal(SniParseStatus.Success, result.Status);
        Assert.Null(result.ServerName);
        Assert.Equal(hello.Length, result.RecordLength);
    }

    [Fact]
    public void Inspect_FindsServerNameAmongManyExtensions()
    {
        var filler = new byte[60];
        new Random(7).NextBytes(filler);
        var hello = BuildClientHello("aistudio.google.com", (0x10, filler), (0x2B, new byte[] { 0x03, 0x04 }), (0x17, Array.Empty<byte>()));

        var result = SniInspector.Inspect(hello);

        Assert.Equal("aistudio.google.com", result.ServerName);
    }

    [Fact]
    public void Inspect_EmptyServerNameListYieldsNull()
    {
        var hello = BuildClientHello("xn--e1afmkfd.xn--p1ai");

        var result = SniInspector.Inspect(hello);

        Assert.Equal("xn--e1afmkfd.xn--p1ai", result.ServerName);
    }

    [Fact]
    public void Inspect_NonHostNameEntriesIgnored()
    {
        var hostName = "claude.ai"u8.ToArray();
        var extData = new byte[hostName.Length + 10];
        extData[0] = 0x00;
        extData[1] = (byte)(hostName.Length + 8);
        extData[2] = 0x01;
        extData[3] = 0x00;
        extData[4] = 0x02;
        extData[5] = 0xAA;
        extData[6] = 0xBB;
        extData[7] = 0x00;
        extData[8] = 0x00;
        extData[9] = (byte)hostName.Length;
        hostName.CopyTo(extData, 10);
        var hello = BuildClientHelloRaw(new System.Collections.Generic.List<(ushort Type, byte[] Data)> { (0x00, extData) });

        var result = SniInspector.Inspect(hello);

        Assert.Equal("claude.ai", result.ServerName);
    }

    [Fact]
    public void Inspect_TooLongNameYieldsNull()
    {
        var longName = new string('a', 300);
        var hello = BuildClientHello(longName);

        var result = SniInspector.Inspect(hello);

        Assert.Null(result.ServerName);
        Assert.Equal(SniParseStatus.Success, result.Status);
    }

    [Fact]
    public void Inspect_TrailingGarbageAfterRecordIgnored()
    {
        var hello = BuildClientHello("claude.ai");
        var withGarbage = Concat(hello, new byte[] { 0x17, 0x03, 0x03, 0x00, 0x04, 1, 2, 3, 4 });

        var result = SniInspector.Inspect(withGarbage);

        Assert.Equal("claude.ai", result.ServerName);
        Assert.Equal(hello.Length, result.RecordLength);
    }

    [Fact]
    public void Inspect_GarbageHandshakeBodyIsNotTls()
    {
        var bytes = new byte[] { 0x16, 0x03, 0x01, 0x00, 0x04, 0x02, 0x00, 0x01, 0x00 };

        var result = SniInspector.Inspect(bytes);

        Assert.Equal(SniParseStatus.NotTls, result.Status);
    }

    private static byte[] BuildClientHello(string? serverName, params (ushort Type, byte[] Data)[] extraExtensions)
    {
        var extensions = new System.Collections.Generic.List<(ushort Type, byte[] Data)>();
        if (serverName is not null)
        {
            var host = System.Text.Encoding.ASCII.GetBytes(serverName);
            var list = new byte[host.Length + 5];
            BinaryPrimitives.WriteUInt16BigEndian(list, (ushort)(host.Length + 3));
            list[2] = 0x00;
            BinaryPrimitives.WriteUInt16BigEndian(list.AsSpan(3), (ushort)host.Length);
            host.CopyTo(list, 5);
            extensions.Add((0x00, list));
        }

        extensions.AddRange(extraExtensions);
        return BuildClientHelloRaw(extensions);
    }

    private static byte[] BuildClientHelloRaw(System.Collections.Generic.List<(ushort Type, byte[] Data)> extensions)
    {
        var extensionBytes = new byte[2 + extensions.Sum(e => 4 + e.Data.Length)];
        var cursor = 2;
        foreach (var (type, data) in extensions)
        {
            BinaryPrimitives.WriteUInt16BigEndian(extensionBytes.AsSpan(cursor), type);
            BinaryPrimitives.WriteUInt16BigEndian(extensionBytes.AsSpan(cursor + 2), (ushort)data.Length);
            data.CopyTo(extensionBytes, cursor + 4);
            cursor += 4 + data.Length;
        }

        BinaryPrimitives.WriteUInt16BigEndian(extensionBytes, (ushort)(extensionBytes.Length - 2));

        using var body = new MemoryStream();
        body.Write(new byte[] { 0x03, 0x03 });
        body.Write(new byte[32]);
        body.WriteByte(0);
        BinaryPrimitives.WriteUInt16BigEndian(new byte[2], 0);
        body.Write(new byte[] { 0x00, 0x02, 0x13, 0x01 });
        body.WriteByte(0x01);
        body.WriteByte(0x00);
        body.Write(extensionBytes);

        var handshake = new byte[4 + body.Length];
        handshake[0] = 0x01;
        WriteUInt24(handshake.AsSpan(1), (int)body.Length);
        body.Position = 0;
        body.Read(handshake, 4, (int)body.Length);

        var record = new byte[5 + handshake.Length];
        record[0] = 0x16;
        record[1] = 0x03;
        record[2] = 0x01;
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(3), (ushort)handshake.Length);
        handshake.CopyTo(record, 5);
        return record;
    }

    private static void WriteUInt24(Span<byte> destination, int value)
    {
        destination[0] = (byte)(value >> 16);
        destination[1] = (byte)(value >> 8);
        destination[2] = (byte)value;
    }

    private static byte[] Concat(byte[] first, byte[] second)
    {
        var result = new byte[first.Length + second.Length];
        Buffer.BlockCopy(first, 0, result, 0, first.Length);
        Buffer.BlockCopy(second, 0, result, first.Length, second.Length);
        return result;
    }
}
