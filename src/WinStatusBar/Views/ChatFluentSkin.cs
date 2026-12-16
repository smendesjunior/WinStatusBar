using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinStatusBar.Clip;
using WinStatusBar.Services;

namespace WinStatusBar.Views;

/// <summary>
/// O painel usa os modelos nativos do WinUI. Os botões de alternância recebem uma versão suave
/// da cor do Windows, reservando o destaque sólido para as ações principais.
/// </summary>
internal static class ChatFluentSkin
{
    private static Brush B(string key) => ThemeBrushes.Get(key);

    private static readonly AccessibilitySettings Accessibility = new();
    public static bool IsHighContrast => Accessibility.HighContrast;
    public static bool UseAnimations => AnimationGate.Allowed && !IsHighContrast;
    public const double CardRadius = 18;

    // Superfícies (pincéis de tema do WinUI 3).
    public static Brush ComposerFill => B("ControlFillColorDefaultBrush");
    public static Brush ComposerStroke => B("ControlStrokeColorDefaultBrush");
    public static Brush CardFill => B("CardBackgroundFillColorDefaultBrush");
    public static Brush CardStroke => B("CardStrokeColorDefaultBrush");
    public static Brush Hairline => B("DividerStrokeColorDefaultBrush");
    public static Brush AccentText => B("AccentTextFillColorPrimaryBrush");

    /// <summary>Botão de destaque nativo (AccentButtonStyle: cor de destaque do Windows), em cápsula.</summary>
    public static void StyleAccentButton(Button button)
    {
        button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.BorderThickness = new Thickness(IsHighContrast ? 1 : 0);
        button.Height = 32;
        button.MinHeight = 0;
        button.CornerRadius = new CornerRadius(16);
    }

    public static void StyleActionsButton(Button button)
    {
        StyleAccentButton(button);
        button.MinWidth = 0;
        button.Width = double.NaN;
        button.Padding = new Thickness(11, 0, 11, 0);
        button.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
    }

    /// <summary>O modelo nativo mantém o foco, a transição de fundo e os estados desabilitados.</summary>
    public static void StylePill(ToggleButton button)
    {
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        button.Height = 32;
        button.MinHeight = 0;
        button.MinWidth = 0;
        button.Padding = new Thickness(11, 0, 11, 0);
        button.CornerRadius = new CornerRadius(16);
        var accent = B("AccentFillColorDefaultBrush") as SolidColorBrush;
        if (IsHighContrast || accent is null)
        {
            foreach (string state in new[] { "", "PointerOver", "Pressed" })
            {
                button.Resources.Remove("ToggleButtonBackgroundChecked" + state);
                button.Resources.Remove("ToggleButtonForegroundChecked" + state);
                button.Resources.Remove("ToggleButtonBackground" + state);
            }
            return;
        }
        // O gradiente da borda padrão desenha uma linha mais escura na base. O próprio
        // preenchimento distingue os estados e mantém o raio contínuo em DPI fracionário.
        button.BorderThickness = new Thickness(0);
        button.Padding = new Thickness(12, 0, 12, 0);
        var ink = App.IsDarkTheme ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        var color = accent.Color;
        void Tone(string state, byte off, byte on)
        {
            button.Resources["ToggleButtonBackground" + state] = new SolidColorBrush(Color.FromArgb(off, ink.R, ink.G, ink.B));
            button.Resources["ToggleButtonBackgroundChecked" + state] = new SolidColorBrush(Color.FromArgb(on, color.R, color.G, color.B));
            button.Resources["ToggleButtonForegroundChecked" + state] = AccentText;
        }
        Tone("", 10, 40);
        Tone("PointerOver", 17, 54);
        Tone("Pressed", 22, 66);
    }

    /// <summary>Ícones secundários sem contorno em repouso, com realce nativo ao apontar.</summary>
    public static void StyleQuietButton(Button button)
    {
        button.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.ClearValue(Control.BorderThicknessProperty);
        button.Width = 32;
        button.Height = 32;
        button.CornerRadius = new CornerRadius(16); // redondo, como as pílulas e o enviar
    }

    /// <summary>Enviar: botão de destaque nativo (inclui o estado desabilitado do sistema quando o campo está vazio).</summary>
    public static void StyleSendButton(Button button)
    {
        button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.BorderThickness = new Thickness(IsHighContrast ? 1 : 0);
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.Width = 32; // mesma altura dos demais: cantos concêntricos com o campo
        button.Height = 32;
        button.Padding = new Thickness(0);
        button.CornerRadius = new CornerRadius(16);
    }

    /// <summary>
    /// O menu acompanha o raio do campo. A distância do item até a borda é de 5 nos dois eixos.
    /// Realce, seleção, foco e acrílico continuam os nativos do WinUI.
    /// </summary>
    public static void RoundMenu(MenuFlyout menu)
    {
        var style = new Style(typeof(MenuFlyoutPresenter)) { BasedOn = menu.MenuFlyoutPresenterStyle };
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(CardRadius)));
        menu.MenuFlyoutPresenterStyle = style;
        // Os itens são montados ao abrir (Opening); o arredondamento vem depois, em Opened.
        menu.Opened += (_, _) => RoundItems(menu.Items);
    }

    private static void RoundItems(System.Collections.Generic.IList<MenuFlyoutItemBase> items)
    {
        foreach (var item in items)
        {
            if (item is MenuFlyoutSeparator) continue;
            item.CornerRadius = new CornerRadius(CardRadius - 5);
            if (item is MenuFlyoutSubItem sub) RoundItems(sub.Items);
        }
    }

    /// <summary>Movimento curto e fade no compositor, sem medir ou alterar o layout a cada quadro.</summary>
    public static void Enter(UIElement element)
    {
        if (UseAnimations) ClipMotion.Slide(element, 0, 7, 180, fade: true);
    }

    /// <summary>Observa também os eventos que o ButtonBase consome ao capturar o ponteiro.</summary>
    public static void AttachHoverMotion(FrameworkElement element, FrameworkElement? content = null)
    {
        element.PointerEntered += (_, _) => AnimateScale(content ?? element, 1.025f, 140);
        element.PointerExited += (_, _) => AnimateScale(content ?? element, 1.0f, 160);
        element.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => AnimateScale(content ?? element, 0.965f, 80)), true);
        element.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => AnimateScale(content ?? element, 1.0f, 150)), true);
        element.PointerCaptureLost += (_, _) => AnimateScale(content ?? element, 1.0f, 120);
        element.PointerCanceled += (_, _) => AnimateScale(content ?? element, 1.0f, 120);
    }

    public static void ResetScale(FrameworkElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Scale");
        visual.Scale = Vector3.One;
    }

    private static void AnimateScale(FrameworkElement element, float target, int milliseconds)
    {
        if (!UseAnimations || element.ActualWidth < 1 || element.ActualHeight < 1)
        {
            ResetScale(element);
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.CenterPoint = new Vector3((float)element.ActualWidth / 2f, (float)element.ActualHeight / 2f, 0f);
        var anim = visual.Compositor.CreateVector3KeyFrameAnimation();
        anim.StopBehavior = AnimationStopBehavior.LeaveCurrentValue;
        var easing = visual.Compositor.CreateCubicBezierEasingFunction(new(.2f, .72f), new(.32f, 1));
        anim.InsertKeyFrame(1f, new Vector3(target, target, 1f), easing);
        anim.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation("Scale", anim);
    }
}
