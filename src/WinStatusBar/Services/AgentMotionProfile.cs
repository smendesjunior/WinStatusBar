using System.Numerics;

namespace WinStatusBar.Services;

/// <summary>Deslocamentos em frações do lado do símbolo. A mesma curva serve à barra e ao menu em qualquer escala.</summary>
internal static class AgentMotionProfile
{
    internal readonly record struct Pose(float X = 0, float Y = 0, float Angle = 0, float Scale = 1,
        float Opacity = 1, float Position = 0, float Light = 0, float Height = 1);

    internal static Matrix4x4 Transform(Pose pose, Vector2 size, float baseline = .5f)
    {
        var pivot = new Vector3(size.X / 2, size.Y * baseline, 0);
        return Matrix4x4.CreateScale(pose.Scale, pose.Scale * pose.Height, 1, pivot)
            * Matrix4x4.CreateRotationZ(pose.Angle * (MathF.PI / 180), pivot)
            * Matrix4x4.CreateTranslation(size.X * pose.X, size.Y * pose.Y, 0);
    }

    internal static string KindFor(string key) => (key.StartsWith("ai:", StringComparison.Ordinal) ? key[3..] : key) switch
    {
        "antigravity" => "mountain",
        "copilot" => "gather",
        "gemini" => "star",
        "deepseek" => "swim",
        "grok" => "vortex",
        "qira" => "orbit",
        _ => "breathe",
    };

    internal static double Seconds(string kind) => kind switch
    {
        "mountain" => 2.5, "gather" => 2.6, "star" => 6.4, "swim" => 2.9,
        "vortex" => 2.1, "orbit" => 2.8, _ => 2.2,
    };

    // Velocidade zero nas duas extremidades de cada trecho.
    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Três elipses inclinadas em torno do núcleo. A profundidade controla o tamanho e a luminosidade.
    internal static (float X, float Y, float Depth) Electron(int index, float phase)
    {
        var (sin, cos) = MathF.SinCos(MathF.Tau * phase);
        var (tilt, axis) = MathF.SinCos(MathF.Tau * index / 3);
        float x = .139f * sin, y = -.385f * cos;
        return (x * axis - y * tilt, y * axis + x * tilt, sin);
    }

    internal static Pose Sample(string kind, float phase)
    {
        float wave = MathF.Tau * phase;
        switch (kind)
        {
            case "mountain":
                // Só o pico ganha altura. As duas pontas inferiores permanecem apoiadas na base visível.
                float rise = Smooth(phase / .45f);
                float fall = Smooth((phase - .52f) / .48f);
                return new(Height: .52f + .53f * (rise - fall));
            case "gather":
                // As duas faixas correm para o centro. O símbolo se recolhe e se acomoda quando a luz chega.
                float gather = Smooth(phase / .59f);
                float light = Smooth(phase / .18f) * (1 - Smooth((phase - .53f) / .24f));
                float settle = Smooth((phase - .52f) / .18f) - Smooth((phase - .70f) / .19f);
                return new(Scale: 1 - .105f * gather * (1 - Smooth((phase - .50f) / .23f)) + .035f * settle,
                    Position: .5f * gather, Light: light);
            case "star":
                // Cada ponta ocupa o lugar da próxima sem um salto de cor ao reiniciar.
                float step = phase * 4;
                float turn = Smooth((step % 1) / .62f);
                return new(Angle: 90 * (MathF.Floor(step) + turn), Scale: 1 - .16f * MathF.Sin(MathF.PI * turn));
            case "swim":
                // A cabeça acompanha a inclinação da trajetória da baleia.
                return new(X: -.065f * MathF.Sin(wave * 2), Y: -.092f * MathF.Sin(wave),
                    Angle: 11f * MathF.Cos(wave) + 3f * MathF.Sin(wave * 2));
            case "vortex":
                return new(Position: phase);
            case "orbit":
                return new(Angle: 8 * MathF.Sin(wave), Position: phase);
            default:
                float pulse = .5f - .5f * MathF.Cos(wave);
                return new(Scale: 1 - .075f * pulse, Opacity: 1 - .34f * pulse);
        }
    }
}
