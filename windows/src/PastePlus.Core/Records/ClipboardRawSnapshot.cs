using System.Buffers.Binary;
using System.Text;

namespace PastePlus.Core.Records;

[Flags]
public enum ClipboardRawFormatFlags : byte
{
    None = 0,
    UsesPreviewPng = 1 << 0,
    IsEnhMetaFile = 1 << 1,
}

public readonly record struct ClipboardFormatDescriptor(uint FormatId, string? Name);

public sealed record ClipboardRawFormatEntry(
    uint StandardFormatId,
    string? CustomFormatName,
    ClipboardRawFormatFlags Flags,
    byte[] Data);

/// <summary>
/// Windows 剪贴板原始多格式二进制快照（PPCS v1），用于保留 Illustrator / Figma / Affinity / CorelDRAW / Office 等应用的可编辑矢量与原生数据。
/// 纯 C# 零反射序列化，100% Native AOT 兼容。
/// </summary>
public sealed record ClipboardRawSnapshot(IReadOnlyList<ClipboardRawFormatEntry> Entries)
{
    private static ReadOnlySpan<byte> Magic => "PPCS"u8;
    public const uint FormatVersion = 1;
    public const int MaxFormatCount = 64;
    private const int HeaderSize = 12;
    private const int MinEntrySize = 13;
    private const int MaxFormatNameBytes = 1024;
    private const ClipboardRawFormatFlags KnownFlagsMask = ClipboardRawFormatFlags.UsesPreviewPng | ClipboardRawFormatFlags.IsEnhMetaFile;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static byte[] Encode(IReadOnlyList<ClipboardRawFormatEntry> entries, long maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count == 0)
            throw new ArgumentException("Snapshot must contain at least one format entry.", nameof(entries));
        if (entries.Count > MaxFormatCount)
            throw new ClipboardRejectedException(L("剪贴板格式数量超过上限", "Clipboard format count exceeds limit"));
        if (maximumBytes < HeaderSize)
            throw new ClipboardRejectedException(L("剪贴板原始数据超过单张图片上限", "Raw clipboard snapshot exceeds per-image size limit"));

        long totalBytes = HeaderSize;
        var encodedNames = new byte[entries.Count][];

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i] ?? throw new ArgumentException("Snapshot entry cannot be null.", nameof(entries));
            if ((entry.Flags & ~KnownFlagsMask) != 0)
                throw new ArgumentException($"Unknown raw format flags: {entry.Flags}", nameof(entries));

            var hasCustomName = !string.IsNullOrEmpty(entry.CustomFormatName);
            if (!hasCustomName && entry.StandardFormatId == 0)
                throw new ArgumentException("Format entry must have a non-zero standard format ID or custom format name.", nameof(entries));

            byte[]? nameBytes = null;
            if (hasCustomName)
            {
                if (entry.CustomFormatName!.Contains('\0'))
                    throw new ArgumentException("Custom format name cannot contain NUL characters.", nameof(entries));
                nameBytes = StrictUtf8.GetBytes(entry.CustomFormatName);
                if (nameBytes.Length > MaxFormatNameBytes)
                    throw new InvalidDataException("Custom format name exceeds maximum byte length.");
            }
            encodedNames[i] = nameBytes ?? [];

            var data = entry.Data ?? throw new ArgumentException("Format entry data cannot be null.", nameof(entries));
            if ((entry.Flags & ClipboardRawFormatFlags.UsesPreviewPng) != 0)
            {
                if ((entry.Flags & ClipboardRawFormatFlags.IsEnhMetaFile) != 0)
                    throw new ArgumentException("UsesPreviewPng cannot be combined with IsEnhMetaFile.", nameof(entries));
                if (data.Length != 0)
                    throw new ArgumentException("UsesPreviewPng entries must have empty data.", nameof(entries));
            }

            totalBytes += MinEntrySize + (long)encodedNames[i].Length + data.Length;
            if (totalBytes > maximumBytes || totalBytes > int.MaxValue)
                throw new ClipboardRejectedException(L("剪贴板原始数据超过单张图片上限", "Raw clipboard snapshot exceeds per-image size limit"));
        }

        var buffer = new byte[(int)totalBytes];
        var span = buffer.AsSpan();
        Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(4, 4), FormatVersion);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(8, 4), entries.Count);

        var offset = HeaderSize;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var nameBytes = encodedNames[i];
            var hasCustomName = !string.IsNullOrEmpty(entry.CustomFormatName);

            BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset, 4), entry.StandardFormatId);
            offset += 4;
            span[offset++] = (byte)entry.Flags;
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset, 4), hasCustomName ? nameBytes.Length : -1);
            offset += 4;
            if (hasCustomName)
            {
                nameBytes.CopyTo(span.Slice(offset, nameBytes.Length));
                offset += nameBytes.Length;
            }
            BinaryPrimitives.WriteInt32LittleEndian(span.Slice(offset, 4), entry.Data.Length);
            offset += 4;
            if (entry.Data.Length > 0)
            {
                entry.Data.CopyTo(span.Slice(offset, entry.Data.Length));
                offset += entry.Data.Length;
            }
        }

        return buffer;
    }

    public static ClipboardRawSnapshot Decode(ReadOnlySpan<byte> data, long maximumBytes = long.MaxValue)
    {
        if (maximumBytes < 0 || data.Length > maximumBytes)
            throw new InvalidDataException("Snapshot exceeds maximum allowed byte size.");
        if (data.Length < HeaderSize)
            throw new InvalidDataException("Snapshot header is truncated.");
        if (!data[..4].SequenceEqual(Magic))
            throw new InvalidDataException("Invalid snapshot magic header.");

        var version = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(4, 4));
        if (version != FormatVersion)
            throw new InvalidDataException($"Unsupported snapshot version: {version}.");

        var count = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8, 4));
        if (count <= 0 || count > MaxFormatCount)
            throw new InvalidDataException($"Invalid snapshot entry count: {count}.");

        var payloadBytes = data.Length - HeaderSize;
        if (count > payloadBytes / MinEntrySize)
            throw new InvalidDataException("Snapshot entry count exceeds remaining payload bounds.");

        var entries = new ClipboardRawFormatEntry[count];
        var offset = HeaderSize;

        for (var i = 0; i < count; i++)
        {
            if (data.Length - offset < MinEntrySize)
                throw new InvalidDataException("Snapshot entry header is truncated.");

            var standardFormatId = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;

            var rawFlags = data[offset++];
            if ((rawFlags & ~(byte)KnownFlagsMask) != 0)
                throw new InvalidDataException($"Snapshot entry contains unknown flags: 0x{rawFlags:X2}.");
            var flags = (ClipboardRawFormatFlags)rawFlags;

            var nameLength = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;

            string? customName;
            if (nameLength == -1)
            {
                customName = null;
            }
            else if (nameLength <= 0 || nameLength > MaxFormatNameBytes || nameLength > data.Length - offset - 4)
            {
                throw new InvalidDataException("Snapshot entry custom format name length is out of bounds.");
            }
            else
            {
                try
                {
                    customName = StrictUtf8.GetString(data.Slice(offset, nameLength));
                }
                catch (DecoderFallbackException ex)
                {
                    throw new InvalidDataException("Snapshot entry custom format name contains invalid UTF-8.", ex);
                }
                if (string.IsNullOrEmpty(customName) || customName.Contains('\0'))
                    throw new InvalidDataException("Snapshot entry custom format name is invalid.");
                offset += nameLength;
            }

            if (customName is null && standardFormatId == 0)
                throw new InvalidDataException("Snapshot entry has neither standard format ID nor custom format name.");

            if (data.Length - offset < 4)
                throw new InvalidDataException("Snapshot entry data length is truncated.");

            var dataLength = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset, 4));
            offset += 4;

            if (dataLength < 0 || dataLength > data.Length - offset)
                throw new InvalidDataException("Snapshot entry data length is out of bounds.");

            if ((flags & ClipboardRawFormatFlags.UsesPreviewPng) != 0)
            {
                if ((flags & ClipboardRawFormatFlags.IsEnhMetaFile) != 0 || dataLength != 0)
                    throw new InvalidDataException("UsesPreviewPng entry is malformed.");
            }

            var entryData = dataLength == 0 ? [] : data.Slice(offset, dataLength).ToArray();
            offset += dataLength;

            entries[i] = new ClipboardRawFormatEntry(standardFormatId, customName, flags, entryData);
        }

        if (offset != data.Length)
            throw new InvalidDataException("Snapshot contains trailing bytes.");

        return new ClipboardRawSnapshot(entries);
    }
}

/// <summary>
/// 判定 Windows 剪贴板格式是否属于瞬态/进程私有句柄、通用格式或可编辑原生设计格式。
/// </summary>
public static class ClipboardRawFormatPolicy
{
    public const uint CfText = 1;
    public const uint CfBitmap = 2;
    public const uint CfMetaFilePict = 3;
    public const uint CfTiff = 6;
    public const uint CfOemText = 7;
    public const uint CfDib = 8;
    public const uint CfPalette = 9;
    public const uint CfUnicodeText = 13;
    public const uint CfEnhMetaFile = 14;
    public const uint CfHDrop = 15;
    public const uint CfLocale = 16;
    public const uint CfDibV5 = 17;

    private const uint CfOwnerDisplay = 0x0080;
    private const uint CfDspText = 0x0081;
    private const uint CfDspBitmap = 0x0082;
    private const uint CfDspMetaFilePict = 0x0083;
    private const uint CfDspEnhMetaFile = 0x008E;
    private const uint CfPrivateFirst = 0x0200;
    private const uint CfPrivateLast = 0x02FF;
    private const uint CfGdiObjFirst = 0x0300;
    private const uint CfGdiObjLast = 0x03FF;
    private const uint RegisteredFormatStart = 0xC000;

    private static readonly HashSet<string> EphemeralNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "ExcludeClipboardContentFromMonitorProcessing",
        "CanIncludeInClipboardHistory",
        "Clipboard Viewer Ignore",
        "CanUploadClipboardContentToCloud",
        "DataObject",
        "Ole Private Data",
        "Object Descriptor",
        "Link Source",
        "Link Source Descriptor",
        "Preferred DropEffect",
        "Performed DropEffect",
        "Logical Performed DropEffect",
        "Paste Succeeded",
        "InShellDragLoop",
        "DragImageBits",
        "DragContext",
        "DragSourceHelperFlags",
        "DragWindow",
        "IsShowingLayered",
        "IsComputingImage",
        "DisableDragText",
        "DropDescription",
        "UsingDefaultDragImage",
        "UntrustedDragDrop",
        "FileContents",
        "FileGroupDescriptor",
        "FileGroupDescriptorW",
        "Shell IDList Array",
        "Shell Object Offsets",
        "EnterpriseDataProtectionId",
    };

    private static readonly HashSet<string> CommodityNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "PNG",
        "JFIF",
        "GIF",
        "HTML Format",
        "UniformResourceLocator",
        "UniformResourceLocatorW",
        "Chromium Web Custom MIME Data Format",
        "org.chromium.source-url",
        "text/html",
        "text/plain",
        "image/png",
        "image/jpeg",
        "image/gif",
        "image/bmp",
        "image/webp",
    };

    private static readonly HashSet<string> RichTextOrSpreadsheetNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Rich Text Format",
        "Rich Text Format Without Objects",
        "RTF As Text",
        "Csv",
        "Biff",
        "Biff5",
        "Biff8",
        "Biff12",
        "XML Spreadsheet",
    };

    public static bool IsEphemeral(uint formatId, string? name)
    {
        if (formatId is CfBitmap or CfMetaFilePict or CfPalette)
            return true;

        if (formatId is CfOwnerDisplay or CfDspText or CfDspBitmap or CfDspMetaFilePict or CfDspEnhMetaFile)
            return true;

        if (formatId is (>= CfPrivateFirst and <= CfPrivateLast) or (>= CfGdiObjFirst and <= CfGdiObjLast))
            return true;

        if (formatId == 0 && string.IsNullOrWhiteSpace(name))
            return true;

        if (formatId >= RegisteredFormatStart && string.IsNullOrWhiteSpace(name))
            return true;

        return !string.IsNullOrEmpty(name) && EphemeralNames.Contains(name);
    }

    public static bool IsCommodity(uint formatId, string? name)
    {
        if (IsEphemeral(formatId, name))
            return false;

        if (formatId is CfText or CfTiff or CfOemText or CfDib or CfUnicodeText or CfHDrop or CfLocale or CfDibV5)
            return true;

        return !string.IsNullOrEmpty(name) && CommodityNames.Contains(name);
    }

    public static bool IsNativeEditable(uint formatId, string? name)
    {
        if (IsEphemeral(formatId, name) || IsCommodity(formatId, name))
            return false;

        if (formatId == CfEnhMetaFile)
            return true;

        // 已注册格式（>= 0xC000）或测试中显式传入的命名格式
        return formatId >= RegisteredFormatStart || (formatId == 0 && !string.IsNullOrWhiteSpace(name));
    }

    public static bool NeedsRawSnapshot(IReadOnlyList<ClipboardFormatDescriptor> formats, bool hasNonEmptyPlainText)
    {
        ArgumentNullException.ThrowIfNull(formats);

        foreach (var format in formats)
        {
            if (!IsNativeEditable(format.FormatId, format.Name))
                continue;

            if (!string.IsNullOrEmpty(format.Name) && RichTextOrSpreadsheetNames.Contains(format.Name))
                continue;

            // 若存在非空纯文本且剪贴板仅附加了 RTF/CSV/HTML/EMF（无设计/矢量注册格式），保持文本记录，不劫持为图片快照。
            if (hasNonEmptyPlainText && format.FormatId == CfEnhMetaFile)
                continue;

            return true;
        }

        return false;
    }
}
