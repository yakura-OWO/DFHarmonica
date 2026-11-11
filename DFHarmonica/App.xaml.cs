using System.Windows;
using DFHarmonica.Core;

namespace DFHarmonica;

public partial class App : Application
{
    private const string InstanceName = @"Local\DFHarmonica.SingleInstance";
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 同時開兩份會互搶全域熱鍵，也會互相覆寫設定檔
        if (!ClaimInstance())
        {
            Loc.SetLanguage(AppSettings.Load().Language);
            MessageBox.Show(Loc.T("app.alreadyRunning"), Loc.T("window.title"), MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        new MainWindow().Show();
    }

    /// <summary>登記「程式正在執行」；已經有另一份在執行時回傳 false。</summary>
    public bool ClaimInstance()
    {
        try
        {
            var mutex = new Mutex(false, InstanceName, out bool created);
            if (!created)
            {
                mutex.Dispose();
                return false;
            }
            _instance = mutex;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false; // 另一份以系統管理員身分執行，這邊沒有權限開啟它的登記
        }
    }

    /// <summary>取消登記，讓接手的新程序（以管理員身分重新啟動）可以啟動。</summary>
    public void ReleaseInstance()
    {
        _instance?.Dispose();
        _instance = null;
    }
}
