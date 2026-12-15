#nullable disable
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics;
using WinRT;
using WinStatusBar.Core.Clip;
using WinStatusBar.Services;
using XamlFrames = Microsoft.UI.Xaml.Media.CompositionTarget;

namespace WinStatusBar.Clip;

public sealed partial class ClipWindow
{
    DesktopAcrylicController acrylic;
    SystemBackdropConfiguration acrylicConfig;
    ClipShelfShadow shelfShadow;
    ClipBarLayout bounds;
    int radiusPx, travelPx, offsetPx;
    DispatcherQueueTimer shelfDeadline;
    EventHandler<object> shelfFrameSignal;
    long shelfStarted;
    double shelfDuration;

    void InitializeShelf()
    {
        shelfShadow = new ClipShelfShadow(hwnd);
        // Este disparo único só conclui a transição se a composição deixar de produzir quadros.
        shelfDeadline = DispatcherQueue.CreateTimer();
        shelfDeadline.IsRepeating = false;
        shelfDeadline.Tick += (_, _) =>
        {
            if (shelfFrameSignal != null && Stopwatch.GetElapsedTime(shelfStarted).TotalMilliseconds >= shelfDuration)
                FinishShelfMotion();
        };
        Closed += (_, _) =>
        {
            StopShelfFrames();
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
        bool visible = appWin.IsVisible;
        travelPx = Math.Min(gap, (int)Math.Round(18 * monitorDpi / 96d));
        if (!visible)
            offsetPx = Views.AnimationGate.Allowed ? travelPx : 0;
        else
            offsetPx = Math.Min(offsetPx, travelPx);
        int nextRadius = next.Radius(monitorDpi);
        bool reshape = bounds.Width != next.Width || bounds.Height != next.Height || radiusPx != nextRadius;
        bounds = next;
        radiusPx = nextRadius;
        int y = next.Y + offsetPx;
        if (reshape)
        {
            appWin.MoveAndResize(new RectInt32(next.X, y, next.Width, next.Height));
            // O recorte binário do HWND termina antes do filete suavizado pela superfície com alfa.
            Shelf.CornerRadius = new CornerRadius(radiusPx * 96d / monitorDpi);
            var region = ShelfRegion(next.Width, next.Height, radiusPx);
            if (region != IntPtr.Zero && SetWindowRgn(hwnd, region, true) == 0)
                Interop.Win32.DeleteObject(region); // Em caso de sucesso, o Windows assume a região.
        }
        else
        {
            var position = appWin.Position;
            if (position.X != next.X || position.Y != y) appWin.Move(new PointInt32(next.X, y));
        }
        if (visible) PositionShadow();
        else if (reshape) shelfShadow.Position(next.X, y, next.Width, next.Height, radiusPx, monitorDpi, show: false);
    }

    void PositionShadow() => shelfShadow.Position(bounds.X, bounds.Y + offsetPx, bounds.Width, bounds.Height, radiusPx, monitorDpi, show: true);

    void RevealShelf()
    {
        if (!appWin.IsVisible) appWin.Show(true);
        PositionShadow();
        AnimateShelf(true);
    }

    // Mover a janela inteira mantém o acrílico, a sombra e o conteúdo juntos.
    // Uma reabertura durante a saída aproveita a posição corrente.
    void AnimateShelf(bool opening)
    {
        StopShelfFrames();
        var motion = ClipShelfMotion.Start(offsetPx, travelPx, opening);
        if (motion.DurationMs == 0 || !Views.AnimationGate.Allowed) { FinishShelfMotion(); return; }
        // O tempo inclui a espera pelo primeiro quadro. Uma lista pesada não deve atrasar toda a animação.
        shelfStarted = Stopwatch.GetTimestamp();
        shelfDuration = motion.DurationMs;
        var queue = DispatcherQueue;
        bool queued = false;
        EventHandler<object> signal = null;
        DispatcherQueueHandler advance = () =>
        {
            if (!ReferenceEquals(shelfFrameSignal, signal)) return; // transição cancelada ou invertida
            queued = false;
            double elapsed = Stopwatch.GetElapsedTime(shelfStarted).TotalMilliseconds;
            if (elapsed >= motion.DurationMs || !Views.AnimationGate.Allowed) { FinishShelfMotion(); return; }
            MoveShelf(Math.Min(travelPx, motion.OffsetAfter(elapsed)));
        };
        // Rendering ocorre dentro do WinUI. Aqui só agendar um passo por vez, sem mover HWNDs,
        // esconder a janela ou alterar a árvore de elementos enquanto o layout ainda está ativo.
        signal = (_, _) =>
        {
            if (!queued && ReferenceEquals(shelfFrameSignal, signal)) queued = queue.TryEnqueue(advance);
        };
        shelfFrameSignal = signal;
        XamlFrames.Rendering += signal;
        shelfDeadline.Interval = TimeSpan.FromMilliseconds(motion.DurationMs + 45);
        shelfDeadline.Start();
    }

    void StopShelfFrames()
    {
        var signal = shelfFrameSignal;
        if (signal == null) return;
        shelfFrameSignal = null;
        XamlFrames.Rendering -= signal;
        shelfDeadline.Stop();
    }

    void MoveShelf(int offset)
    {
        if (offset == offsetPx) return;
        offsetPx = offset;
        if (shelfShadow.TryMoveWithOwner(bounds.X, bounds.Y + offset)) return;
        appWin.Move(new PointInt32(bounds.X, bounds.Y + offset));
        PositionShadow();
    }

    void FinishShelfMotion()
    {
        StopShelfFrames();
        if (panelVisible) MoveShelf(0);
        else
        {
            shelfShadow.Hide();
            appWin.Hide();
            offsetPx = 0;
            ClosePreview();
            ScheduleHome();
        }
    }

    static IntPtr ShelfRegion(int width, int height, int radius)
    {
        // RGNDATAHEADER seguido de RECTs em ordem vertical. A faixa central é um único RECT.
        // CreateRoundRectRgn arredonda a seu critério e deixa degraus além dos pixels com cobertura parcial.
        const int header = 8, rectangle = 4;
        var data = new int[header + (2 * radius + 1) * rectangle];
        int index = header;
        void Add(int top, int bottom, int inset)
        {
            if (bottom <= top || width <= 2 * inset) return;
            data[index++] = inset;
            data[index++] = top;
            data[index++] = width - inset;
            data[index++] = bottom;
        }
        for (int y = 0; y < radius; y++) Add(y, y + 1, ClipShelfContour.Inset(y, radius));
        Add(radius, height - radius, 0);
        for (int y = radius - 1; y >= 0; y--) Add(height - y - 1, height - y, ClipShelfContour.Inset(y, radius));
        data[0] = header * sizeof(int);
        data[1] = 1; // RDH_RECTANGLES
        data[2] = (index - header) / rectangle;
        data[3] = (index - header) * sizeof(int);
        data[6] = width;
        data[7] = height;
        IntPtr region = ExtCreateRegion(IntPtr.Zero, (uint)(index * sizeof(int)), data);
        return region != IntPtr.Zero ? region :
            CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
    }

    [DllImport("gdi32.dll")] static extern IntPtr ExtCreateRegion(IntPtr transform, uint size, [In] int[] data);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x, int y, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
}
