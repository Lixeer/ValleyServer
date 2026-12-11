using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewValley;
using StardewValley.Menus;

namespace SMAPI_to_ValleyServer;

/// <summary>
/// 一个简单的游戏内消息弹窗菜单，用于显示来自服务器（vls.core）的文本内容。
/// </summary>
public sealed class ServerMessageMenu : IClickableMenu
{
    private const int DefaultPanelWidth = 640;
    private const int MinPanelHeight = 260;
    private const int MaxPanelHeight = 520;
    private const int Padding = 36;
    private const int TitleHeight = 48;
    private const int FooterHeight = 36;

    private readonly string title;
    private readonly string rawMessage;
    private string[] wrappedLines = Array.Empty<string>();
    private int lineHeight;
    private int maxVisibleLines;
    private int scrollLineOffset;

    public ServerMessageMenu(string message, string title = "服务器消息")
        : base(0, 0, DefaultPanelWidth, MinPanelHeight, showUpperRightCloseButton: true)
    {
        this.title = title;
        this.rawMessage = string.IsNullOrWhiteSpace(message) ? "(空消息)" : message;
        this.RecalculateLayout();
    }

    private void RecalculateLayout()
    {
        this.width = Math.Min(DefaultPanelWidth, Math.Max(360, Game1.uiViewport.Width - 64));
        int contentWidth = this.width - Padding * 2;

        string wrapped = Game1.parseText(this.rawMessage, Game1.smallFont, contentWidth);
        this.wrappedLines = wrapped.Replace("\r\n", "\n").Split('\n');
        this.lineHeight = Math.Max(24, (int)Math.Ceiling(Game1.smallFont.MeasureString("A").Y) + 4);

        int totalTextHeight = this.wrappedLines.Length * this.lineHeight;
        int desiredHeight = Padding * 2 + TitleHeight + FooterHeight + totalTextHeight + 16;

        this.height = Math.Clamp(desiredHeight, MinPanelHeight, Math.Min(MaxPanelHeight, Game1.uiViewport.Height - 64));
        this.xPositionOnScreen = (Game1.uiViewport.Width - this.width) / 2;
        this.yPositionOnScreen = (Game1.uiViewport.Height - this.height) / 2;

        int visibleTextHeight = this.height - Padding * 2 - TitleHeight - FooterHeight;
        this.maxVisibleLines = Math.Max(1, visibleTextHeight / this.lineHeight);

        int maxScroll = Math.Max(0, this.wrappedLines.Length - this.maxVisibleLines);
        this.scrollLineOffset = Math.Clamp(this.scrollLineOffset, 0, maxScroll);

        this.initializeUpperRightCloseButton();
    }

    public override void gameWindowSizeChanged(Rectangle oldBounds, Rectangle newBounds)
    {
        base.gameWindowSizeChanged(oldBounds, newBounds);
        this.RecalculateLayout();
    }

    public override void receiveScrollWheelAction(int direction)
    {
        base.receiveScrollWheelAction(direction);
        int maxScroll = Math.Max(0, this.wrappedLines.Length - this.maxVisibleLines);
        if (maxScroll <= 0)
            return;

        int step = direction > 0 ? -1 : 1;
        this.scrollLineOffset = Math.Clamp(this.scrollLineOffset + step, 0, maxScroll);
    }

    public override void receiveLeftClick(int x, int y, bool playSound = true)
    {
        base.receiveLeftClick(x, y, playSound);

        // 点击面板外部区域也可以关闭
        if (!this.isWithinBounds(x, y) && this.readyToClose())
        {
            this.exitThisMenu(playSound);
        }
    }

    public override void receiveKeyPress(Keys key)
    {
        if (key == Keys.Escape && this.readyToClose())
        {
            this.exitThisMenu();
            return;
        }

        base.receiveKeyPress(key);
    }

    public override void draw(SpriteBatch b)
    {
        // 半透明遮罩背景
        b.Draw(
            Game1.fadeToBlackRect,
            new Rectangle(0, 0, Game1.uiViewport.Width, Game1.uiViewport.Height),
            Color.Black * 0.5f);

        // 面板主体（星露谷原生羊皮纸边框）
        IClickableMenu.drawTextureBox(
            b,
            Game1.menuTexture,
            new Rectangle(0, 256, 60, 60),
            this.xPositionOnScreen,
            this.yPositionOnScreen,
            this.width,
            this.height,
            Color.White);

        // 标题
        Vector2 titlePos = new(this.xPositionOnScreen + Padding, this.yPositionOnScreen + Padding - 4);
        Utility.drawTextWithShadow(b, this.title, Game1.dialogueFont, titlePos, Game1.textColor);

        // 分隔线
        int dividerY = this.yPositionOnScreen + Padding + TitleHeight - 8;
        b.Draw(
            Game1.staminaRect,
            new Rectangle(this.xPositionOnScreen + Padding, dividerY, this.width - Padding * 2, 2),
            Game1.textColor * 0.35f);

        // 正文（按行绘制，天然兼容任意 UI 缩放）
        int textStartX = this.xPositionOnScreen + Padding;
        int textStartY = dividerY + 12;
        int endLine = Math.Min(this.wrappedLines.Length, this.scrollLineOffset + this.maxVisibleLines);
        for (int i = this.scrollLineOffset; i < endLine; i++)
        {
            Vector2 linePos = new(textStartX, textStartY + (i - this.scrollLineOffset) * this.lineHeight);
            Utility.drawTextWithShadow(b, this.wrappedLines[i], Game1.smallFont, linePos, Game1.textColor);
        }

        // 底部提示
        bool canScroll = this.wrappedLines.Length > this.maxVisibleLines;
        string hint = canScroll
            ? "滚轮滚动查看全文 · 点击空白处或按 ESC 关闭"
            : "点击空白处或按 ESC 关闭";
        Vector2 hintSize = Game1.smallFont.MeasureString(hint);
        Vector2 hintPos = new(
            this.xPositionOnScreen + (this.width - hintSize.X) / 2f,
            this.yPositionOnScreen + this.height - Padding - hintSize.Y + 12);
        b.DrawString(Game1.smallFont, hint, hintPos, Game1.textColor * 0.65f);

        // 右上角关闭按钮 & 鼠标光标
        base.draw(b);
        this.drawMouse(b);
    }
}
