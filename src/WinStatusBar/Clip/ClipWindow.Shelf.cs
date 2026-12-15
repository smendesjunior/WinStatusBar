#nullable disable
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.Graphics;
using WinRT;
using WinStatusBar.Core.Clip;
using WinStatusBar.Services;

namespace WinStatusBar.Clip;

public sealed partial class ClipWindow
{
    DesktopAcrylicController acrylic;
    SystemBackdropConfiguration acrylicConfig;
    ClipShelfShadow shelfShadow;
    ClipBarLayout bounds;
    int radiusPx, travelPx, offsetPx;
    DispatcherQueueTimer shelfTimer;
    int fromPx, toPx, durationMs;
    long startedMs;

    void InitializeShelf()
    {
        shelfShadow = new ClipShelfShadow(hwnd);
        shelfTimer = DispatcherQueue.CreateTimer();
        shelfTimer.Interval = TimeSpan.FromMilliseconds(15);
        shelfTimer.Tick += ShelfTick;
        Closed += (_, _) =>
        {
            shelfTimer.Stop();
            shelfShadow.Dispose();
            acrylic?.Dispose();
        };
        try
        {
            if (DesktopAcrylicController.IsSupported())
            {
                // Continuar mostrando o acrílico enquanto o usuário copia em outra janela.
                acrylicConfig = new SystemBackdropConfiguration { IsInputActive = true };
                acrylic = new DesktopAcrylicController { Kind = DesktopAcrylicKind.Base };
                ApplyShelfTheme();
                if (acrylic.AddSystemBackdropTarget(this.As<ICompositionSupportsSystemBackdrop>()))
                {
                    acrylic.SetSystemBackdropConfiguration(acrylicConfig);
                    return;
                }
            }
        }
        catch (Exception ex) { Log.Write($"Acrílico da área de transferência: {ex.Message}"); }
        acrylic?.Dispose();
        acrylic = null;
        ApplyShelfTheme();
    }

    void ApplyShelfTheme()
    {
        if (acrylic is null)
        {
            Root.Background = ThemeBrushes.Get("SolidBackgroundFillColorBaseBrush");
            return;
        }
        bool dark = App.IsDarkTheme;
        var theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        if (acrylicConfig.Theme == theme) return;
        acrylicConfig.Theme = theme;
        acrylic.TintColor = dark ? Windows.UI.Color.FromArgb(255, 30, 31, 36) : Windows.UI.Color.FromArgb(255, 244, 246, 250);
        acrylic.TintOpacity = dark ? .46f : .38f;
        acrylic.LuminosityOpacity = dark ? .56f : .62f;
    }

    void PositionShelf(ClipBarLayout next, int gap)
    {
        ApplyShelfTheme();
        travelPx = Math.Min(gap, (int)Math.Round(16 * monitorDpi / 96d));
        offsetPx = Math.Min(offsetPx, travelPx);
        int nextRadius = next.Radius(monitorDpi);
        bool reshape = bounds.Width != next.Width || bounds.Height != next.Height || radiusPx != nextRadius;
        bounds = next;
        radiusPx = nextRadius;
        appWin.MoveAndResize(new RectInt32(next.X, next.Y + offsetPx, next.Width, next.Height));
        if (reshape)
        {
            // Recortar o HWND também recorta o material do sistema e libera os cantos para cliques.
            Shelf.CornerRadius = new CornerRadius(radiusPx * 96d / monitorDpi);
            var region = CreateRoundRectRgn(0, 0, next.Width + 1, next.Height + 1, radiusPx * 2, radiusPx * 2);
            if (region != IntPtr.Zero && SetWindowRgn(hwnd, region, true) == 0)
                Interop.Win32.DeleteObject(region); // Em caso de sucesso, o Windows assume a região.
        }
        if (appWin.IsVisible) PositionShadow();
    }

    void PositionShadow() => shelfShadow.Show(bounds.X, bounds.Y + offsetPx, bounds.Width, bounds.Height, radiusPx, monitorDpi);

    void RevealShelf()
    {
        if (!appWin.IsVisible)
        {
            offsetPx = Views.AnimationGate.Allowed ? travelPx : 0;
            appWin.Move(new PointInt32(bounds.X, bounds.Y + offsetPx));
            appWin.Show(true);
        }
        PositionShadow();
        AnimateShelf(true);
    }

    // Mover a janela inteira mantém o acrílico, a sombra e o conteúdo juntos.
    // Uma reabertura durante a saída aproveita a posição corrente.
    void AnimateShelf(bool opening)
    {
        shelfTimer.Stop();
        fromPx = offsetPx;
        toPx = opening ? 0 : travelPx;
        durationMs = opening ? 180 : 115;
        startedMs = Environment.TickCount64;
        if (fromPx != toPx && Views.AnimationGate.Allowed) shelfTimer.Start();
        else FinishShelfMotion();
    }

    void ShelfTick(DispatcherQueueTimer sender, object args)
    {
        double t = (Environment.TickCount64 - startedMs) / (double)durationMs;
        if (t >= 1) { FinishShelfMotion(); return; }
        double k = panelVisible ? 1 - Math.Pow(1 - t, 3) : t * t;
        MoveShelf((int)Math.Round(fromPx + (toPx - fromPx) * k));
    }

    void MoveShelf(int offset)
    {
        if (offset == offsetPx) return;
        offsetPx = offset;
        appWin.Move(new PointInt32(bounds.X, bounds.Y + offset));
        PositionShadow();
    }

    void FinishShelfMotion()
    {
        shelfTimer.Stop();
        if (panelVisible) MoveShelf(0);
        else
        {
            shelfShadow.Hide();
            appWin.Hide();
            offsetPx = 0;
            ClosePreview();
        }
    }

    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x, int y, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
}
