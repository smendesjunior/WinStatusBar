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
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;

namespace WinStatusBar.Clip;

public sealed partial class ClipWindow
{
    DesktopAcrylicController acrylic;
    SystemBackdropConfiguration acrylicConfig;
    ClipShelfShadow shelfShadow;
    ClipBarLayout bounds;
    int radiusPx;
    readonly ClipShelfMotion shelfMotion = new();
    DispatcherQueueTimer shelfDeadline;
    int shelfGeneration;
    long shelfStarted;
    Visual shelfVisual;

    void InitializeShelf()
    {
        shelfShadow = new ClipShelfShadow(hwnd);
        ElementCompositionPreview.SetIsTranslationEnabled(ShelfBody, true);
        shelfVisual = ElementCompositionPreview.GetElementVisual(ShelfBody);
        SetShelfPose(false);
        // Só para o caso de o compositor perder a superfície durante uma troca de monitor.
        shelfDeadline = DispatcherQueue.CreateTimer();
        shelfDeadline.IsRepeating = false;
        shelfDeadline.Tick += (_, _) =>
        {
            if (shelfMotion.Active && Stopwatch.GetElapsedTime(shelfStarted).TotalMilliseconds >= shelfMotion.DurationMs)
                FinishShelfMotion(shelfGeneration);
        };
        Closed += (_, _) =>
        {
            shelfDeadline.Stop();
            shelfMotion.Complete(shelfGeneration);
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

    void PositionShelf(ClipBarLayout next)
    {
        ApplyShelfTheme();
        bool visible = appWin.IsVisible;
        int nextRadius = next.Radius(monitorDpi);
        bool reshape = bounds.Width != next.Width || bounds.Height != next.Height || radiusPx != nextRadius;
        bounds = next;
        radiusPx = nextRadius;
        // O Windows pode ter redimensionado a janela oculta desde a última abertura.
        // A região em cache descreve o recorte, não o tamanho atual do HWND.
        if (!Interop.Win32.GetWindowRect(hwnd, out var actual) ||
            actual.Left != next.X || actual.Top != next.Y || actual.Width != next.Width || actual.Height != next.Height)
            appWin.MoveAndResize(new RectInt32(next.X, next.Y, next.Width, next.Height));

        if (reshape)
        {
            // O recorte binário do HWND termina antes do filete suavizado pela superfície com alfa.
            Shelf.CornerRadius = new CornerRadius(radiusPx * 96d / monitorDpi);
            var region = ShelfRegion(next.Width, next.Height, radiusPx);
            if (region != IntPtr.Zero && SetWindowRgn(hwnd, region, true) == 0)
                Interop.Win32.DeleteObject(region); // Em caso de sucesso, o Windows assume a região.
        }
        if (visible) PositionShadow();
        else if (reshape) shelfShadow.Position(next.X, next.Y, next.Width, next.Height, radiusPx, monitorDpi, show: false);
    }

    void PositionShadow() => shelfShadow.Position(bounds.X, bounds.Y, bounds.Width, bounds.Height, radiusPx, monitorDpi, show: true);

    static readonly Vector3 ShelfRest = new(0, ClipShelfMotion.Travel, 0);
    const float ShelfRestOpacity = .46f;

    void SetShelfPose(bool open)
    {
        shelfVisual.StopAnimation("Translation");
        shelfVisual.StopAnimation("Opacity");
        shelfVisual.Properties.InsertVector3("Translation", open ? Vector3.Zero : ShelfRest);
        shelfVisual.Opacity = open ? 1f : ShelfRestOpacity;
    }

    void RevealShelf()
    {
        if (!appWin.IsVisible)
        {
            if (!Views.AnimationGate.Allowed) SetShelfPose(true);
            appWin.Show(true);
        }
        PositionShadow();
        AnimateShelf(true);
    }

    // Uma única transação de composição. A moldura de acrílico e a sombra não se movem
    // nem pedem layout enquanto o conteúdo desliza em coordenadas fracionárias.
    void AnimateShelf(bool opening)
    {
        shelfDeadline.Stop();
        int generation = shelfGeneration = shelfMotion.Start(opening);
        if (!Views.AnimationGate.Allowed) { FinishShelfMotion(generation); return; }

        var compositor = shelfVisual.Compositor;
        var queue = DispatcherQueue;
        var duration = TimeSpan.FromMilliseconds(shelfMotion.DurationMs);
        var easing = opening
            ? compositor.CreateCubicBezierEasingFunction(new(.16f, .72f), new(.28f, 1f))
            : compositor.CreateCubicBezierEasingFunction(new(.32f, .02f), new(.72f, .55f));
        // Ao inverter, o compositor recebe a pose em andamento, sem estimar a posição pelo relógio.
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Duration = duration;
        slide.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        slide.InsertExpressionKeyFrame(0, "this.StartingValue");
        slide.InsertKeyFrame(1, opening ? Vector3.Zero : ShelfRest, easing);
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = duration;
        fade.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        fade.InsertExpressionKeyFrame(0, "this.StartingValue");
        fade.InsertKeyFrame(1, opening ? 1f : ShelfRestOpacity, easing);

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) => queue.TryEnqueue(() => FinishShelfMotion(generation));
        shelfStarted = Stopwatch.GetTimestamp();
        shelfVisual.StartAnimation("Translation", slide);
        shelfVisual.StartAnimation("Opacity", fade);
        batch.End();
        shelfDeadline.Interval = duration + TimeSpan.FromMilliseconds(75);
        shelfDeadline.Start();
    }

    void FinishShelfMotion(int generation)
    {
        if (!shelfMotion.Complete(generation)) return;
        shelfDeadline.Stop();
        if (panelVisible) SetShelfPose(true);
        else
        {
            shelfShadow.Hide();
            appWin.Hide();
            SetShelfPose(false);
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
