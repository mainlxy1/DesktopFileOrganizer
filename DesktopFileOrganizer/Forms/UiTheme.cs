using System.Drawing;

namespace DesktopFileOrganizer.Forms;

public static class UiTheme
{
    public static readonly Color AppBack = ColorTranslator.FromHtml("#F4F6FA");
    public static readonly Color Card = Color.White;
    public static readonly Color Primary = ColorTranslator.FromHtml("#2563EB");
    public static readonly Color Success = ColorTranslator.FromHtml("#16A34A");
    public static readonly Color Danger = ColorTranslator.FromHtml("#DC2626");
    public static readonly Color Warning = ColorTranslator.FromHtml("#D97706");
    public static readonly Color Muted = ColorTranslator.FromHtml("#64748B");
    public static readonly Color Line = ColorTranslator.FromHtml("#E2E8F0");
    public static readonly Color Text = ColorTranslator.FromHtml("#182230");
    public static readonly Color Hover = ColorTranslator.FromHtml("#F1F5F9");
    public static readonly Color Selected = ColorTranslator.FromHtml("#EFF6FF");
    public static readonly Color Protect = ColorTranslator.FromHtml("#64748B");
    public static readonly Color Scan = ColorTranslator.FromHtml("#7C3AED");
    public static readonly Color Partial = ColorTranslator.FromHtml("#EA580C");

    public static Font Ui { get; } = Create(9.5f, FontStyle.Regular);
    public static Font UiBold { get; } = Create(9.5f, FontStyle.Bold);
    public static Font Title { get; } = Create(18f, FontStyle.Bold);
    public static Font Stat { get; } = Create(20f, FontStyle.Bold);

    public static Button PrimaryButton(string text)
    {
        return new RoundedButton
        {
            Text = text,
            AutoSize = true,
            Tone = ButtonTone.Primary,
            MinimumSize = new Size(96, 36),
            Margin = new Padding(0, 0, 8, 0)
        };
    }

    public static Button LightButton(string text)
    {
        return new RoundedButton
        {
            Text = text,
            AutoSize = true,
            Tone = ButtonTone.Neutral,
            MinimumSize = new Size(88, 36),
            Margin = new Padding(0, 0, 8, 0)
        };
    }

    public static Button SuccessButton(string text)
    {
        return new RoundedButton
        {
            Text = text,
            AutoSize = true,
            Tone = ButtonTone.Success,
            MinimumSize = new Size(96, 36),
            Margin = new Padding(0, 0, 8, 0)
        };
    }

    public static Panel CardPanel()
    {
        return new RoundedPanel { Margin = new Padding(0, 0, 8, 0), Height = 72 };
    }

    private static readonly FontFamily Family = ResolveFamily();

    private static FontFamily ResolveFamily()
    {
        var name = UiLanguageBoot.EffectiveName() == "zh-Hans" ? "Microsoft YaHei UI" : "Segoe UI";
        try
        {
            return new FontFamily(name);
        }
        catch (ArgumentException)
        {
            var fallback = SystemFonts.MessageBoxFont;
            return fallback?.FontFamily ?? FontFamily.GenericSansSerif;
        }
    }

    private static Font Create(float size, FontStyle style)
        => new(Family, size, style, GraphicsUnit.Point);
}
