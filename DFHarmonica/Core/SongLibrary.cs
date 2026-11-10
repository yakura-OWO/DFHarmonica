using System.IO;
using System.Runtime.InteropServices;

namespace DFHarmonica.Core;

/// <summary>程式的曲庫：開啟的 MIDI 會複製一份到 Songs 資料夾。</summary>
public sealed class SongLibrary() : FileLibrary("Songs", ".mid", ".midi");

/// <summary>主介面背景圖庫：匯入的圖片都保留在 Backgrounds 資料夾，可隨時切換。</summary>
public sealed class BackgroundLibrary() : FileLibrary("Backgrounds", ".png", ".jpg", ".jpeg", ".bmp", ".webp");

/// <summary>
/// 程式自己管理的檔案資料夾：匯入時複製一份進來（同內容不重複存），
/// 刪除時只刪資料夾裡的這份，而且是丟到資源回收筒。
/// </summary>
public abstract class FileLibrary
{
    private readonly string[] _extensions;

    public string Folder { get; }

    protected FileLibrary(string folderName, params string[] extensions)
    {
        _extensions = extensions;
        // 優先放在程式旁邊（可攜）；資料夾不可寫入時改放使用者的 AppData
        Folder = TryPrepare(Path.Combine(AppContext.BaseDirectory, folderName))
                 ?? TryPrepare(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                     "DFHarmonica", folderName))
                 ?? Path.Combine(AppContext.BaseDirectory, folderName);
    }

    public IReadOnlyList<string> List() =>
        Directory.Exists(Folder)
            ? Directory.EnumerateFiles(Folder)
                .Where(f => _extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList()
            : Array.Empty<string>();

    public bool Contains(string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(Folder) + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 把檔案複製進來並回傳資料夾裡的路徑。已在資料夾內的檔案直接回傳；
    /// 同名且內容相同就沿用，同名但內容不同則另取「名稱 (2).副檔名」。
    /// </summary>
    public string Import(string source)
    {
        if (Contains(source)) return source;
        Directory.CreateDirectory(Folder);

        string name = Path.GetFileNameWithoutExtension(source);
        string ext = Path.GetExtension(source);
        var bytes = File.ReadAllBytes(source);
        for (int i = 1; ; i++)
        {
            string target = Path.Combine(Folder, i == 1 ? name + ext : $"{name} ({i}){ext}");
            if (!File.Exists(target))
            {
                File.WriteAllBytes(target, bytes);
                return target;
            }
            if (File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
                return target;
        }
    }

    /// <summary>把資料夾裡的檔案丟到資源回收筒（可以還原）；資料夾以外的檔案一律不動。</summary>
    public bool Delete(string path)
    {
        string full = Path.GetFullPath(path);
        string folder = Path.GetFullPath(Folder).TrimEnd(Path.DirectorySeparatorChar);
        if (!Contains(full) || !File.Exists(full)) return false;
        // 只刪直接放在資料夾裡的一般檔案。資料夾或檔案本身是連結（junction、符號連結）時，
        // 路徑字面上在資料夾內，實際位置卻可能在別處，所以一律不動。
        if (!string.Equals(Path.GetDirectoryName(full), folder, StringComparison.OrdinalIgnoreCase)) return false;
        if (IsLink(folder) || IsLink(full)) return false;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = full + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
    }

    private static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private static string? TryPrepare(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            string probe = Path.Combine(folder, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);
}
