namespace BookHub.Core.Models;

public sealed record ThemePreset(
    string Name,
    string BgPrimary,
    string BgSecondary,
    string BgCard,
    string BgCardHover,
    string BorderSubtle,
    string Accent,
    string AccentHover,
    string TextPrimary,
    string TextSecondary,
    string TextMuted,
    string ReaderViewportBg,
    string ReaderPageBg,
    string ReaderPageText,
    uint PdfCanvasArgb,
    string? InputBackground = null,
    string? Border = null,
    bool IsLight = false)
{
    public uint PageBgArgb => ParseHexToArgb(ReaderPageBg, 0xFFFFFFFF);
    public uint PageTextArgb => ParseHexToArgb(ReaderPageText, 0xFF000000);

    private static uint ParseHexToArgb(string? hex, uint fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return fallback;

        ReadOnlySpan<char> span = hex.AsSpan().Trim();
        if (span.StartsWith("#"))
            span = span[1..];

        if (span.Length == 6 && uint.TryParse(span, System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
        {
            return 0xFF000000u | rgb;
        }
        if (span.Length == 8 && uint.TryParse(span, System.Globalization.NumberStyles.HexNumber, null, out uint argb))
        {
            return argb;
        }
        return fallback;
    }
}

public static class ThemeCatalog
{
    /// <summary>
    /// 20 унікальних тем оформлення: рівно 10 темних (50%) та 10 світлих (50%).
    /// </summary>
    public static readonly IReadOnlyList<ThemePreset> Presets =
    [
        // ==================== 10 ТЕМНИХ ТЕМ (50%) ====================
        new("Obsidian Dark",
            BgPrimary: "#161618", BgSecondary: "#1E1E22", BgCard: "#26262B", BgCardHover: "#303038",
            BorderSubtle: "#383842", Accent: "#8B5CF6", AccentHover: "#7C3AED",
            TextPrimary: "#DCDCDD", TextSecondary: "#9E9EA8", TextMuted: "#6E6E77",
            ReaderViewportBg: "#121214", ReaderPageBg: "#1E1E22", ReaderPageText: "#E4E4E7",
            PdfCanvasArgb: 0xFFF4F4F6,
            InputBackground: "#1F1F24", Border: "#383842", IsLight: false),

        new("Nord Dark",
            BgPrimary: "#2E3440", BgSecondary: "#3B4252", BgCard: "#434C5E", BgCardHover: "#4C566A",
            BorderSubtle: "#59647A", Accent: "#88C0D0", AccentHover: "#5E81AC",
            TextPrimary: "#ECEFF4", TextSecondary: "#D8DEE9", TextMuted: "#9BA6B8",
            ReaderViewportBg: "#242933", ReaderPageBg: "#2E3440", ReaderPageText: "#ECEFF4",
            PdfCanvasArgb: 0xFFECEFF4,
            InputBackground: "#3B4252", Border: "#59647A", IsLight: false),

        new("OLED Black",
            BgPrimary: "#000000", BgSecondary: "#08080C", BgCard: "#10121A", BgCardHover: "#191C28",
            BorderSubtle: "#222634", Accent: "#3B82F6", AccentHover: "#2563EB",
            TextPrimary: "#F9FAFB", TextSecondary: "#9CA3AF", TextMuted: "#6B7280",
            ReaderViewportBg: "#000000", ReaderPageBg: "#0A0B0F", ReaderPageText: "#E5E7EB",
            PdfCanvasArgb: 0xFFECEFF4,
            InputBackground: "#08080C", Border: "#222634", IsLight: false),

        new("Midnight Navy",
            BgPrimary: "#0A1124", BgSecondary: "#0F1932", BgCard: "#162447", BgCardHover: "#1E315E",
            BorderSubtle: "#283D70", Accent: "#38BDF8", AccentHover: "#0284C7",
            TextPrimary: "#F0F9FF", TextSecondary: "#94A3B8", TextMuted: "#64748B",
            ReaderViewportBg: "#070C1A", ReaderPageBg: "#111C38", ReaderPageText: "#E2E8F0",
            PdfCanvasArgb: 0xFFF1F5F9,
            InputBackground: "#0F1932", Border: "#283D70", IsLight: false),

        new("Dracula / Monokai",
            BgPrimary: "#1E1F29", BgSecondary: "#282A36", BgCard: "#343746", BgCardHover: "#44475A",
            BorderSubtle: "#52556C", Accent: "#BD93F9", AccentHover: "#FF79C6",
            TextPrimary: "#F8F8F2", TextSecondary: "#BFBFB8", TextMuted: "#6272A4",
            ReaderViewportBg: "#191A22", ReaderPageBg: "#282A36", ReaderPageText: "#F8F8F2",
            PdfCanvasArgb: 0xFFF8F8F2,
            InputBackground: "#282A36", Border: "#52556C", IsLight: false),

        new("Warm Sepia Dark",
            BgPrimary: "#1C1713", BgSecondary: "#251F19", BgCard: "#302820", BgCardHover: "#3C3228",
            BorderSubtle: "#4A3E32", Accent: "#D97706", AccentHover: "#B45309",
            TextPrimary: "#F3E5D0", TextSecondary: "#C4B299", TextMuted: "#8F7E68",
            ReaderViewportBg: "#16120E", ReaderPageBg: "#241E18", ReaderPageText: "#EAD8C0",
            PdfCanvasArgb: 0xFFF5E9D4,
            InputBackground: "#251F19", Border: "#4A3E32", IsLight: false),

        new("Forest Emerald Dark",
            BgPrimary: "#0D1714", BgSecondary: "#13221D", BgCard: "#1A2E27", BgCardHover: "#233C33",
            BorderSubtle: "#2D4D42", Accent: "#10B981", AccentHover: "#059669",
            TextPrimary: "#ECFDF5", TextSecondary: "#A7C4B8", TextMuted: "#6E8F82",
            ReaderViewportBg: "#09110E", ReaderPageBg: "#12201B", ReaderPageText: "#E2F5EC",
            PdfCanvasArgb: 0xFFF0FDF4,
            InputBackground: "#13221D", Border: "#2D4D42", IsLight: false),

        new("Tokyo Night",
            BgPrimary: "#1A1B26", BgSecondary: "#24283B", BgCard: "#292E42", BgCardHover: "#343B58",
            BorderSubtle: "#414868", Accent: "#7AA2F7", AccentHover: "#5A84E6",
            TextPrimary: "#C0CAF5", TextSecondary: "#9AA5CE", TextMuted: "#565F89",
            ReaderViewportBg: "#16161E", ReaderPageBg: "#1F2335", ReaderPageText: "#C0CAF5",
            PdfCanvasArgb: 0xFFEEF2FF,
            InputBackground: "#24283B", Border: "#414868", IsLight: false),

        new("Gruvbox Dark",
            BgPrimary: "#1D2021", BgSecondary: "#282828", BgCard: "#32302F", BgCardHover: "#3C3836",
            BorderSubtle: "#504945", Accent: "#FABD2F", AccentHover: "#D79921",
            TextPrimary: "#EBDBB2", TextSecondary: "#BDAE93", TextMuted: "#928374",
            ReaderViewportBg: "#17191A", ReaderPageBg: "#282828", ReaderPageText: "#EBDBB2",
            PdfCanvasArgb: 0xFFFBF1C7,
            InputBackground: "#282828", Border: "#504945", IsLight: false),

        new("Catppuccin Mocha",
            BgPrimary: "#1E1E2E", BgSecondary: "#26263A", BgCard: "#313244", BgCardHover: "#45475A",
            BorderSubtle: "#585B70", Accent: "#CBA6F7", AccentHover: "#B48EF0",
            TextPrimary: "#CDD6F4", TextSecondary: "#A6ADC8", TextMuted: "#7F849C",
            ReaderViewportBg: "#181825", ReaderPageBg: "#242436", ReaderPageText: "#CDD6F4",
            PdfCanvasArgb: 0xFFF5F5FA,
            InputBackground: "#26263A", Border: "#585B70", IsLight: false),

        // ==================== 10 СВІТЛИХ ТЕМ (50%) ====================
        new("Clean White",
            BgPrimary: "#F8FAFC", BgSecondary: "#F1F5F9", BgCard: "#FFFFFF", BgCardHover: "#E2E8F0",
            BorderSubtle: "#CBD5E1", Accent: "#2563EB", AccentHover: "#1D4ED8",
            TextPrimary: "#0F172A", TextSecondary: "#475569", TextMuted: "#64748B",
            ReaderViewportBg: "#E2E8F0", ReaderPageBg: "#FFFFFF", ReaderPageText: "#0F172A",
            PdfCanvasArgb: 0xFFFFFFFF,
            InputBackground: "#FFFFFF", Border: "#CBD5E1", IsLight: true),

        new("Nord Light",
            BgPrimary: "#ECEFF4", BgSecondary: "#E5E9F0", BgCard: "#FFFFFF", BgCardHover: "#D8DEE9",
            BorderSubtle: "#C8D0DF", Accent: "#5E81AC", AccentHover: "#4C6A92",
            TextPrimary: "#2E3440", TextSecondary: "#4C566A", TextMuted: "#7B88A1",
            ReaderViewportBg: "#D8DEE9", ReaderPageBg: "#FAFAFC", ReaderPageText: "#2E3440",
            PdfCanvasArgb: 0xFFFAFAFC,
            InputBackground: "#FFFFFF", Border: "#D8DEE9", IsLight: true),

        new("Warm Sepia",
            BgPrimary: "#F4ECD8", BgSecondary: "#EAE0C8", BgCard: "#FBF6E9", BgCardHover: "#E5D9BC",
            BorderSubtle: "#D1C3A3", Accent: "#B45309", AccentHover: "#92400E",
            TextPrimary: "#3B2F2F", TextSecondary: "#615049", TextMuted: "#87746B",
            ReaderViewportBg: "#E6D9BE", ReaderPageBg: "#FBF5E6", ReaderPageText: "#2E2421",
            PdfCanvasArgb: 0xFFFBF5E6,
            InputBackground: "#FAF4E6", Border: "#D1C3A3", IsLight: true),

        new("Solarized Light",
            BgPrimary: "#FDF6E3", BgSecondary: "#EEE8D5", BgCard: "#FAF2DC", BgCardHover: "#E4DEC9",
            BorderSubtle: "#D3CBB7", Accent: "#268BD2", AccentHover: "#1E6FA8",
            TextPrimary: "#073642", TextSecondary: "#586E75", TextMuted: "#839496",
            ReaderViewportBg: "#E8E2CF", ReaderPageBg: "#FDF6E3", ReaderPageText: "#073642",
            PdfCanvasArgb: 0xFFFDF6E3,
            InputBackground: "#FAF2DC", Border: "#D3CBB7", IsLight: true),

        new("Paper Parchment",
            BgPrimary: "#F7F3E8", BgSecondary: "#EDE7D6", BgCard: "#FFFDF7", BgCardHover: "#E4DCC6",
            BorderSubtle: "#D5CCB4", Accent: "#854D0E", AccentHover: "#713F12",
            TextPrimary: "#2C251E", TextSecondary: "#5C5144", TextMuted: "#857868",
            ReaderViewportBg: "#E8E0CC", ReaderPageBg: "#FFFCF2", ReaderPageText: "#26201A",
            PdfCanvasArgb: 0xFFFFFCF2,
            InputBackground: "#FFFDF7", Border: "#D5CCB4", IsLight: true),

        new("Mint Daylight",
            BgPrimary: "#F0F7F4", BgSecondary: "#E3F0EA", BgCard: "#FFFFFF", BgCardHover: "#D3E7DE",
            BorderSubtle: "#B9D8CA", Accent: "#059669", AccentHover: "#047857",
            TextPrimary: "#132A22", TextSecondary: "#3B5E52", TextMuted: "#64857A",
            ReaderViewportBg: "#DCECE5", ReaderPageBg: "#FAFEFC", ReaderPageText: "#132A22",
            PdfCanvasArgb: 0xFFFAFEFC,
            InputBackground: "#FFFFFF", Border: "#B9D8CA", IsLight: true),

        new("Lavender Mist",
            BgPrimary: "#F5F3FF", BgSecondary: "#EDE9FE", BgCard: "#FFFFFF", BgCardHover: "#DDD6FE",
            BorderSubtle: "#C4B5FD", Accent: "#7C3AED", AccentHover: "#6D28D9",
            TextPrimary: "#1E1B4B", TextSecondary: "#4C467A", TextMuted: "#7C76A6",
            ReaderViewportBg: "#E5E0FA", ReaderPageBg: "#FCFBFF", ReaderPageText: "#1E1B4B",
            PdfCanvasArgb: 0xFFFCFBFF,
            InputBackground: "#FFFFFF", Border: "#C4B5FD", IsLight: true),

        new("Rose Quartz Light",
            BgPrimary: "#FDF2F4", BgSecondary: "#FCE7EB", BgCard: "#FFFFFF", BgCardHover: "#F9D2DA",
            BorderSubtle: "#F3B6C3", Accent: "#E11D48", AccentHover: "#BE123C",
            TextPrimary: "#3B121D", TextSecondary: "#6E3A47", TextMuted: "#996572",
            ReaderViewportBg: "#F7DDE3", ReaderPageBg: "#FFFAFB", ReaderPageText: "#3B121D",
            PdfCanvasArgb: 0xFFFFFAFB,
            InputBackground: "#FFFFFF", Border: "#F3B6C3", IsLight: true),

        new("Sky Breeze Light",
            BgPrimary: "#F0F9FF", BgSecondary: "#E0F2FE", BgCard: "#FFFFFF", BgCardHover: "#BAE6FD",
            BorderSubtle: "#93C5FD", Accent: "#0284C7", AccentHover: "#0369A1",
            TextPrimary: "#0C2D48", TextSecondary: "#335C7A", TextMuted: "#6286A1",
            ReaderViewportBg: "#D6ECFA", ReaderPageBg: "#FAFDFE", ReaderPageText: "#0C2D48",
            PdfCanvasArgb: 0xFFFAFDFE,
            InputBackground: "#FFFFFF", Border: "#93C5FD", IsLight: true),

        new("Catppuccin Latte",
            BgPrimary: "#EFF1F5", BgSecondary: "#E6E9EF", BgCard: "#FFFFFF", BgCardHover: "#DCE0E8",
            BorderSubtle: "#CCD0DA", Accent: "#8839EF", AccentHover: "#7227D6",
            TextPrimary: "#4C4F69", TextSecondary: "#5C5F77", TextMuted: "#7C7F93",
            ReaderViewportBg: "#DCE0E8", ReaderPageBg: "#F9FAFC", ReaderPageText: "#4C4F69",
            PdfCanvasArgb: 0xFFF9FAFC,
            InputBackground: "#FFFFFF", Border: "#CCD0DA", IsLight: true)
    ];

    public static ThemePreset GetByName(string? themeName)
    {
        if (string.IsNullOrWhiteSpace(themeName))
            return Presets[0];

        // Зворотна сумісність зі старими аліасами тем
        string normalized = themeName.Trim() switch
        {
            "Nord Frost" => "Nord Dark",
            "Paper Sepia Classic" => "Warm Sepia",
            _ => themeName.Trim()
        };

        return Presets.FirstOrDefault(p => p.Name.Equals(normalized, StringComparison.OrdinalIgnoreCase))
               ?? Presets[0];
    }
}
