using System.Runtime.InteropServices;
using System.Text;

namespace PastePlus.Native.Windowing;

/// <summary>
/// 传统系统打开文件对话框（<c>GetOpenFileNameW</c>）：不依赖 WinRT 集合封送，100% 兼容 Native AOT。
/// 在 Windows 10/11 下配合 <c>OFN_EXPLORER</c> 自动呈现现代资源管理器样式并支持图片缩略图预览。
/// </summary>
public static partial class OpenFileDialog
{
    private const uint OfnReadOnlyHide = 0x00000004;
    private const uint OfnNoChangeDir = 0x00000008;
    private const uint OfnPathMustExist = 0x00000800;
    private const uint OfnFileMustExist = 0x00001000;
    private const uint OfnExplorer = 0x00080000;
    private const int BufferCharCapacity = 32768;

    /// <summary>打开常见图片选择框（PNG / JPG / JPEG / WebP / BMP）。用户取消时返回 null。</summary>
    public static string? ChooseImage(nint owner, string? title = null, string? initialDirectory = null)
    {
        var filters = new (string Label, string Pattern)[]
        {
            (L("图片文件（PNG / JPG / WebP / BMP）", "Image Files (PNG, JPG, WebP, BMP)"), "*.png;*.jpg;*.jpeg;*.webp;*.bmp"),
            ("PNG (*.png)", "*.png"),
            ("JPEG (*.jpg;*.jpeg)", "*.jpg;*.jpeg"),
            ("WebP (*.webp)", "*.webp"),
            ("BMP (*.bmp)", "*.bmp"),
        };
        var startDir = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
            ? initialDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return Choose(owner, title ?? L("选择图片", "Choose Image"), filters, startDir);
    }

    /// <summary>按指定筛选器列表打开单个文件选择框；用户取消时返回 null。</summary>
    public static string? Choose(
        nint owner,
        string title,
        IReadOnlyList<(string Label, string Pattern)> filters,
        string? initialDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(filters);
        if (filters.Count == 0)
            throw new ArgumentException("至少需要一个文件筛选器", nameof(filters));

        var filterBuilder = new StringBuilder();
        foreach (var (label, pattern) in filters)
        {
            if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(pattern) ||
                label.Contains('\0') || pattern.Contains('\0'))
            {
                throw new ArgumentException("文件筛选器格式无效", nameof(filters));
            }
            filterBuilder.Append(label).Append('\0').Append(pattern).Append('\0');
        }
        filterBuilder.Append('\0');
        var filterBytes = Encoding.Unicode.GetBytes(filterBuilder.ToString());

        nint buffer = 0, filterPtr = 0, caption = 0, initialDir = 0;
        try
        {
            var bufferBytes = BufferCharCapacity * sizeof(char);
            buffer = Marshal.AllocHGlobal(bufferBytes);
            unsafe { NativeMemory.Clear((void*)buffer, (nuint)bufferBytes); }

            filterPtr = Marshal.AllocHGlobal(filterBytes.Length);
            Marshal.Copy(filterBytes, 0, filterPtr, filterBytes.Length);

            caption = Marshal.StringToHGlobalUni(title);
            if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
                initialDir = Marshal.StringToHGlobalUni(initialDirectory);

            var data = new OpenFileName
            {
                Size = Marshal.SizeOf<OpenFileName>(),
                Owner = owner,
                Filter = filterPtr,
                FilterIndex = 1,
                File = buffer,
                MaxFile = BufferCharCapacity,
                InitialDirectory = initialDir,
                Title = caption,
                Flags = OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnReadOnlyHide | OfnNoChangeDir,
            };

            if (GetOpenFileName(ref data))
                return Marshal.PtrToStringUni(buffer);

            var error = CommDlgExtendedError();
            if (error != 0)
                throw new InvalidOperationException($"打开文件对话框失败（0x{error:X}）");
            return null;
        }
        finally
        {
            if (buffer != 0) Marshal.FreeHGlobal(buffer);
            if (filterPtr != 0) Marshal.FreeHGlobal(filterPtr);
            if (caption != 0) Marshal.FreeHGlobal(caption);
            if (initialDir != 0) Marshal.FreeHGlobal(initialDir);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenFileName
    {
        public int Size;
        public nint Owner, Instance, Filter, CustomFilter;
        public int MaxCustomFilter, FilterIndex;
        public nint File;
        public int MaxFile;
        public nint FileTitle;
        public int MaxFileTitle;
        public nint InitialDirectory, Title;
        public uint Flags;
        public ushort FileOffset, FileExtension;
        public nint DefaultExtension, CustomData, Hook, TemplateName, Reserved;
        public uint ReservedValue, FlagsEx;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetOpenFileName(ref OpenFileName value);

    [LibraryImport("comdlg32.dll")]
    private static partial uint CommDlgExtendedError();
}
