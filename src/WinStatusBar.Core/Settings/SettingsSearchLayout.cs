namespace WinStatusBar.Core.Settings;

public readonly record struct SettingsSearchLayout(bool Below, double Width, double Caption)
{
    public static SettingsSearchLayout Measure(double width, double height)
    {
        const int minTitle = 52, buttons = 148, normalSearch = 214;
        double budget = width - minTitle - buttons;
        bool below = budget < normalSearch && (height >= 260 || budget < 128);
        double field = below ? Math.Clamp(width - 16, 0, 384)
            : Math.Min(budget, Math.Clamp(width - 390, normalSearch, 384));
        return new(below, field, Math.Clamp(width - minTitle, 0, buttons));
    }
}
