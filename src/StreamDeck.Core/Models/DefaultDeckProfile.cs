namespace StreamDeck.Core.Models;

/// <summary>
/// Builds the default 15-key startup profile with distinct labels, harmonious accent colors,
/// and a mix of momentary and toggle keys so the Stream Deck lights up cleanly out of the box.
/// </summary>
public static class DefaultDeckProfile
{
    public static IReadOnlyList<KeyConfig> CreateDefaultKeys() =>
    [
        // Row 1 (Keys 1..5)
        new KeyConfig(0,  "Key 1",  "Action",  "#3B82F6", IsToggleMode: false),
        new KeyConfig(1,  "Key 2",  "Action",  "#06B6D4", IsToggleMode: false),
        new KeyConfig(2,  "Key 3",  "Toggle",  "#10B981", IsToggleMode: true),
        new KeyConfig(3,  "Key 4",  "Action",  "#8B5CF6", IsToggleMode: false),
        new KeyConfig(4,  "Key 5",  "Action",  "#EC4899", IsToggleMode: false),

        // Row 2 (Keys 6..10)
        new KeyConfig(5,  "Key 6",  "Action",  "#F59E0B", IsToggleMode: false),
        new KeyConfig(6,  "Key 7",  "Toggle",  "#22C55E", IsToggleMode: true),
        new KeyConfig(7,  "Key 8",  "Action",  "#6366F1", IsToggleMode: false),
        new KeyConfig(8,  "Key 9",  "Action",  "#14B8A6", IsToggleMode: false),
        new KeyConfig(9,  "Key 10", "Toggle",  "#F97316", IsToggleMode: true),

        // Row 3 (Keys 11..15)
        new KeyConfig(10, "Key 11", "Action",  "#0EA5E9", IsToggleMode: false),
        new KeyConfig(11, "Key 12", "Action",  "#A855F7", IsToggleMode: false),
        new KeyConfig(12, "Key 13", "Action",  "#EF4444", IsToggleMode: false),
        new KeyConfig(13, "Key 14", "Toggle",  "#EAB308", IsToggleMode: true),
        new KeyConfig(14, "Key 15", "Action",  "#64748B", IsToggleMode: false),
    ];
}
