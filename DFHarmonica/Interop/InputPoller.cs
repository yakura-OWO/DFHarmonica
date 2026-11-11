using DFHarmonica.Core;

namespace DFHarmonica.Interop;

/// <summary>
/// 每幀用 GetAsyncKeyState 讀取 8 個音鍵與滑鼠三鍵的狀態（唯讀，不送出輸入）。
/// </summary>
public sealed class InputPoller
{
    private readonly bool[] _prev = new bool[GameKeyMap.LaneCount];

    public bool[] LaneDown { get; } = new bool[GameKeyMap.LaneCount];
    public Mods ModsDown { get; private set; }

    /// <summary>
    /// 音鍵剛被按下：(軌道, 當下按住的修飾鍵, 是否為新的按鍵)。
    /// 按住音鍵時改變滑鼠鍵也會觸發，此時第三個參數為 false。
    /// </summary>
    public event Action<int, Mods, bool>? LanePressed;

    /// <summary>自程式啟動以來偵測到的音鍵按下次數，用來診斷是否讀得到按鍵。</summary>
    public int PressCount { get; private set; }

    public void Poll()
    {
        var mods = Mods.None;
        if (IsDown(Native.VK_LBUTTON)) mods |= Mods.Low;
        if (IsDown(Native.VK_RBUTTON)) mods |= Mods.High;
        if (IsDown(Native.VK_MBUTTON)) mods |= Mods.Sharp;
        bool modsChanged = mods != ModsDown;
        ModsDown = mods;

        bool pressedThisPoll = false;
        for (int lane = 0; lane < GameKeyMap.LaneCount; lane++)
        {
            short s = Native.GetAsyncKeyState(GameKeyMap.LaneVirtualKeys[lane]);
            bool down = (s & 0x8000) != 0;
            bool tappedSinceLastPoll = (s & 0x0001) != 0; // 兩次讀取之間按下又放開
            LaneDown[lane] = down;
            if (!_prev[lane] && (down || tappedSinceLastPoll))
            {
                _lastLane = lane;
                pressedThisPoll = true;
                PressCount++;
                LanePressed?.Invoke(lane, mods, true);
            }
            _prev[lane] = down;
        }

        // 按住音鍵時改變滑鼠鍵，遊戲會以新的音重新觸發；
        // 這也讓「音鍵比滑鼠鍵早按一點點」的情況能被判定為正確。
        if (modsChanged && !pressedThisPoll && _lastLane >= 0 && LaneDown[_lastLane])
            LanePressed?.Invoke(_lastLane, mods, false);
    }

    /// <summary>
    /// 重新開始讀鍵前呼叫：把系統記下的「上次讀取後按過」標記讀掉，
    /// 停止讀鍵期間（例如在主視窗打字）按過的鍵才不會被當成新的按鍵。
    /// </summary>
    public void Flush()
    {
        foreach (int vk in GameKeyMap.LaneVirtualKeys) Native.GetAsyncKeyState(vk);
    }

    public void Clear()
    {
        Array.Clear(_prev);
        Array.Clear(LaneDown);
        ModsDown = Mods.None;
        _lastLane = -1;
    }

    private int _lastLane = -1;

    private static bool IsDown(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
}
