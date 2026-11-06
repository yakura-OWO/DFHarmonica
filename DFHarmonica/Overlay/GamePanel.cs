using System.Windows;

namespace DFHarmonica.Overlay;

/// <summary>
/// 遊戲口琴面板（畫面下方中央的 Z~逗號）的位置與比例。
/// 以 2000×1125 遊戲截圖量測：8 個鍵中心為 763…1237（鍵距 67.7），面板左右緣 711–1289、上緣 y=792，水平置中。
/// 假設遊戲 UI 依螢幕高度縮放並水平置中。
/// </summary>
public static class GamePanel
{
    private const double RefHeight = 1125;
    private const double RefPitch = 67.714;
    private const double RefPanelWidth = 578;
    private const double RefPanelTop = 792;

    /// <summary>面板左右兩側到第一/最後一欄的留白，以「欄寬」為單位。</summary>
    public const double SideMarginInColumns = (RefPanelWidth - 8 * RefPitch) / 2 / RefPitch;

    /// <summary>懸浮窗預設高度佔螢幕高度的比例。</summary>
    public const double DefaultHeightRatio = 0.40;

    /// <summary>依目前寬度算出欄寬：寬度 = 8 欄 + 兩側留白。</summary>
    public static double ColumnWidth(double overlayWidth) => overlayWidth / (8 + 2 * SideMarginInColumns);

    /// <summary>算出貼在遊戲面板正上方、寬度與面板相同的懸浮窗位置。</summary>
    public static Rect AlignedBounds(double screenWidth, double screenHeight, double overlayHeight)
    {
        double scale = screenHeight / RefHeight;
        double width = RefPanelWidth * scale;
        double bottom = RefPanelTop * scale;
        double height = Math.Clamp(overlayHeight, 120, bottom);
        return new Rect((screenWidth - width) / 2, bottom - height, width, height);
    }
}
