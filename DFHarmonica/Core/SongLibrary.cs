using System.IO;
using System.Runtime.InteropServices;

namespace DFHarmonica.Core;

/// <summary>程式的曲庫：開啟的 MIDI 會複製一份到 Songs 資料夾。</summary>
public sealed class SongLibrary() : FileLibrary("Songs", 16 * 1024 * 1024, ".mid", ".midi");

/// <summary>主介面背景圖庫：匯入的圖片都保留在 Backgrounds 資料夾，可隨時切換。</summary>
public sealed class BackgroundLibrary() : FileLibrary("Backgrounds", 50 * 1024 * 1024, ".png", ".jpg", ".jpeg", ".bmp", ".webp");

/// <summary>
/// 程式自己管理的檔案資料夾：匯入時複製一份進來（同內容不重複存），
/// 刪除時只刪資料夾裡的這份，而且是丟到資源回收筒。
/// </summary>
public abstract class FileLibrary
{
    private readonly string[] _extensions;
    private readonly long _maxBytes;

    public string Folder { get; }

    protected FileLibrary(string folderName, long maxBytes, params string[] extensions)
    {
        _extensions = extensions;
        _maxBytes = maxBytes;
        Folder = DataFolder(folderName);
    }

    /// <summary>
    /// 程式資料要放的資料夾：優先放在程式旁邊（可攜）；那裡不可寫入時改放使用者的 AppData。
    /// <paramref name="name"/> 是子資料夾名稱，空字串代表資料夾本身（設定檔用）。
    /// </summary>
    internal static string DataFolder(string name) =>
        TryPrepare(Path.Combine(AppContext.BaseDirectory, name))
        ?? TryPrepare(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DFHarmonica", name))
        ?? Path.Combine(AppContext.BaseDirectory, name);

    public IReadOnlyList<string> List() =>
        Directory.Exists(Folder)
            ? Directory.EnumerateFiles(Folder)
                .Where(f => _extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList()
            : Array.Empty<string>();

    /// <summary>路徑字面上是否在這個資料夾裡。只做字串判斷，不會去碰檔案系統或網路。</summary>
    public bool Contains(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            return Path.GetFullPath(path).StartsWith(Path.GetFullPath(Folder) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false; // 不合法的路徑字串
        }
    }

    /// <summary>
    /// 把檔案複製進來並回傳資料夾裡的路徑。已在資料夾內的檔案直接回傳；
    /// 同名且內容相同就沿用，同名但內容不同則另取「名稱 (2).副檔名」。
    /// 只接受這個資料夾支援的副檔名與大小；資料夾本身是連結時不寫入。
    /// </summary>
    public string Import(string source)
    {
        if (Contains(source)) return source;

        string name = Path.GetFileNameWithoutExtension(source);
        string ext = Path.GetExtension(source);
        if (!_extensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            throw new IOException(Loc.T("err.importRejected"));

        // 大小檢查和讀取用同一個開啟的檔案，檢查後檔案被換掉也不會讀進超量的資料
        byte[] bytes;
        using (var input = File.OpenRead(source))
        {
            if (input.Length > _maxBytes) throw new IOException(Loc.T("err.importRejected"));
            bytes = new byte[input.Length];
            input.ReadExactly(bytes);
        }

        Directory.CreateDirectory(Folder);
        if (IsLink(Folder)) throw new IOException(Loc.T("err.libraryLink"));

        for (int i = 1; i <= 1000; i++)
        {
            string target = Path.Combine(Folder, i == 1 ? name + ext : $"{name} ({i}){ext}");
            try
            {
                // CreateNew：檔案已存在就失敗，不會覆寫別的檔案
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                output.Write(bytes);
                return target;
            }
            catch (IOException) when (File.Exists(target))
            {
                if (new FileInfo(target).Length == bytes.Length && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
                    return target;
            }
        }
        throw new IOException(Loc.T("err.importRejected"));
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
            if (IsLink(folder)) return null; // 連結實際指向別處，不當成程式自己的資料夾
            // 用隨機檔名、只在不存在時建立、關閉時自動刪除：不會動到資料夾裡既有的任何檔案
            string probe = Path.Combine(folder, $".write-test-{Guid.NewGuid():N}");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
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
