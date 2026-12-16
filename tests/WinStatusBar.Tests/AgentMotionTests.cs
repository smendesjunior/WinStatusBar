using System.Numerics;
using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

public class AgentMotionTests
{
    private static AgentMotionProfile.Pose[] Cycle(string key)
    {
        string kind = AgentMotionProfile.KindFor(key);
        return Enumerable.Range(0, 101).Select(i => AgentMotionProfile.Sample(kind, i / 100f)).ToArray();
    }

    [Theory]
    [InlineData(17, .95f)]
    [InlineData(20, 20f / 24)]
    public void AntigravityRaisesThePeakWithBothFeetPlanted(float size, float baseline)
    {
        var frames = Cycle("ai:antigravity");
        Assert.Equal(Cycle("antigravity"), frames);
        var left = new Vector3(0, size * baseline, 0);
        var right = left + new Vector3(size, 0, 0);
        var peak = new Vector3(size / 2, size * .08f, 0);
        var heights = frames.Select(p =>
        {
            var transform = AgentMotionProfile.Transform(p, new Vector2(size), baseline);
            Assert.True(Vector3.Distance(left, Vector3.Transform(left, transform)) < .001f);
            Assert.True(Vector3.Distance(right, Vector3.Transform(right, transform)) < .001f);
            var tip = Vector3.Transform(peak, transform);
            Assert.Equal(peak.X, tip.X);
            return left.Y - tip.Y;
        }).ToArray();
        Assert.True(heights[50] - heights[0] > .35f * size);
        Assert.Equal(heights[0], heights[^1], 4);
    }

    [Fact]
    public void GrokTurnsOnlyTheHorizonKeepingTheSymbolAndCoreFixed()
    {
        var frames = Cycle("ai:grok");
        Assert.Equal(1f, frames[^1].Position - frames[0].Position);
        Assert.All(frames, p => Assert.Equal(Matrix4x4.Identity, AgentMotionProfile.Transform(p, new Vector2(17))));
        for (int i = 1; i < frames.Length; i++)
            Assert.True(frames[i].Position > frames[i - 1].Position);
    }

    [Fact]
    public void QiraMovesItsElectronsWhileTheNucleusStaysCentered()
    {
        var frames = Cycle("ai:qira");
        Assert.All(frames, p => Assert.InRange(Math.Abs(p.Angle), 0, 12));
        Assert.Equal(.5f, frames[50].Position);
        Assert.All(frames, p => Assert.Equal((0f, 0f), (p.X, p.Y)));
        foreach (var pose in frames)
        {
            var points = Enumerable.Range(0, 3).Select(i => AgentMotionProfile.Electron(i, pose.Position)).ToArray();
            Assert.Equal(3, points.Distinct().Count());
            Assert.All(points, p => Assert.InRange(MathF.Sqrt(p.X * p.X + p.Y * p.Y), .13f, .39f));
        }
        for (int i = 0; i < 3; i++)
        {
            var electron = frames.Select(p => AgentMotionProfile.Electron(i, p.Position)).ToArray();
            Assert.True(electron[25].Depth > .9f && electron[75].Depth < -.9f);
            Assert.Equal(electron[0].X, electron[^1].X, 4);
            Assert.Equal(electron[0].Y, electron[^1].Y, 4);
        }
    }

    [Fact]
    public void CopilotHighlightsMeetInTheMiddleAndFadeBeforeRepeating()
    {
        var frames = Cycle("ai:copilot");
        var lit = frames.Where(p => p.Light > .25f).ToArray();
        Assert.NotEmpty(lit);
        Assert.True(lit[0].Position < .1f && lit[^1].Position > .45f);
        Assert.All(lit, p => Assert.InRange(p.Position, 0f, .5f));
        Assert.Equal(0f, frames[0].Light);
        Assert.Equal(0f, frames[^1].Light);
    }

    [Theory]
    [InlineData("gemini")]
    [InlineData("antigravity")]
    [InlineData("copilot")]
    [InlineData("grok")]
    [InlineData("deepseek")]
    [InlineData("qira")]
    [InlineData("local")]
    [InlineData("custom")]
    public void MovementStaysInsideThePillAndLoopsWithoutJumping(string key)
    {
        var frames = Cycle(key);
        Assert.True(frames.Distinct().Count() > 35);
        Assert.All(frames, p =>
        {
            Assert.InRange(p.Opacity, .55f, 1f);
            Assert.InRange(p.Scale, .8f, 1.15f);
            Assert.InRange(Math.Abs(p.X), 0f, .15f);
            Assert.InRange(Math.Abs(p.Y), 0f, .15f);
            Assert.InRange(p.Light, 0f, 1f);
        });
        var start = frames[0];
        var end = frames[^1];
        Assert.Equal(start.X, end.X, 4);
        Assert.Equal(start.Y, end.Y, 4);
        Assert.Equal(start.Scale, end.Scale, 4);
        Assert.Equal(start.Opacity, end.Opacity, 4);
        Assert.Equal(start.Angle, end.Angle % 360, 4);
    }
}
