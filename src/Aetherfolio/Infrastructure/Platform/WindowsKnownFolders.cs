using System.Runtime.InteropServices;

namespace Aetherfolio.Infrastructure;

internal static class WindowsKnownFolders
{
    /// <summary>由Shell解析当前用户的真实下载目录，保留重定向/迁移设置，不拼接UserProfile猜路径。</summary>
    public static string Downloads()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();

        // Shell要求调用线程初始化COM；已由宿主设为STA时沿用现有模式，不能替换宿主线程模型。
        var initialized = CoInitializeEx(0, 0);
        const int changedMode = unchecked((int)0x80010106);
        if (initialized < 0 && initialized != changedMode)
            Marshal.ThrowExceptionForHR(initialized);

        var folderId = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        nint path = 0;
        try
        {
            // flags=0读取当前目录，token=NULL代表当前用户；失败也必须释放Shell分配的指针。
            Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref folderId, 0, 0, out path));
            var result = Marshal.PtrToStringUni(path);
            if (string.IsNullOrWhiteSpace(result) || !Path.IsPathFullyQualified(result))
                throw new InvalidOperationException("Downloads folder is unavailable.");
            return result;
        }
        finally
        {
            Marshal.FreeCoTaskMem(path);
            // S_OK和S_FALSE都需要配对；RPC_E_CHANGED_MODE没有增加COM引用，不反初始化宿主。
            if (initialized >= 0)
                CoUninitialize();
        }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint mode);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, nint token, out nint path);
}
