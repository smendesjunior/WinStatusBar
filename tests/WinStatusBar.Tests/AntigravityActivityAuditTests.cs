using System.Runtime.InteropServices;
using WinStatusBar.Core.Ai;
using WinStatusBar.Core.Ai.Antigravity;
using Xunit;

namespace WinStatusBar.Tests;

public class AntigravityActivityAuditTests
{
    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr arg, IntPtr error);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_close(IntPtr db);

    [Fact]
    public void SyntheticTreePreservesRootAndLastGoodStateAcrossBusy()
    {
        string file = Path.Combine(Path.GetTempPath(), $"activity-{Guid.NewGuid():N}.db");
        Assert.Equal(0, sqlite3_open_v2(file, out var db, 6, IntPtr.Zero));
        void Exec(string sql) => Assert.Equal(0, sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
        try
        {
            Exec("""
                CREATE TABLE conversation_summaries(conversation_id TEXT PRIMARY KEY, parent_conversation_id TEXT, title TEXT,
                    killed INTEGER, status TEXT, not_fully_idle INTEGER, source TEXT, last_modified_time TEXT DEFAULT '2026-12-20T12:00:00Z');
                INSERT INTO conversation_summaries(conversation_id,parent_conversation_id,title,not_fully_idle) VALUES
                    ('a',null,'Raiz',1),('b','a','Filho',0),('c','b','Neto',1),('d',null,'Outra',1),('e','absent','Órfão',1),
                    ('x','y','Ciclo 1',1),('y','x','Ciclo 2',0);
                """);
            var provider = new AntigravityDesktopActivity();
            void Poll() => provider.Observe(AntigravityDesktopActivity.Read(file, DateTimeOffset.UnixEpoch));
            Poll();
            var root = Assert.Single(provider.Sessions, s => s.Title == "Raiz");
            Assert.Equal(1, root.ActiveSubagents);
            Assert.DoesNotContain(provider.Sessions, s => s.Title == "Filho");
            Assert.Contains(provider.Sessions, s => s.Title == "Outra");
            Assert.Contains(provider.Sessions, s => s.Title == "Órfão");
            Assert.DoesNotContain(provider.Sessions, s => s.Title == "Ciclo 2");
            Exec("BEGIN EXCLUSIVE");
            Poll();
            var stale = Assert.Single(provider.Sessions, s => s.Id == root.Id);
            Assert.True(stale.ObservationStale);
            Assert.False(stale.ExecutionEnded);
            Assert.Equal(root.LastActivity, stale.LastActivity);
            Exec("ROLLBACK");
            Poll();
            Assert.True(Assert.Single(provider.Sessions, s => s.Id == root.Id).IsWorking);
            Exec("UPDATE conversation_summaries SET not_fully_idle=0 WHERE conversation_id='a'");
            Poll();
            Assert.True(Assert.Single(provider.Sessions, s => s.Id == root.Id).IsWorking);
            Exec("DELETE FROM conversation_summaries");
            Poll();
            Assert.Empty(provider.Sessions);
        }
        finally { sqlite3_close(db); File.Delete(file); }
    }

    [Fact]
    public void ExpiredWindowsAndFailedRefreshDoNotRenewQuota()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = new AntigravityQuota.Snapshot(null, null,
            [new("Gemini", "", "Five Hour Limit", 10, null, now), new("Gemini", "", "Weekly Limit", 50, null, now.AddDays(1))], now.AddMinutes(-1));
        Assert.Equal(50, Assert.Single(AntigravityQuota.FreshAt(snapshot, now)!.Groups).RemainingPercent);
        Assert.DoesNotContain("10 %", AntigravityQuota.MenuText(snapshot, true));
        Assert.Null(AntigravityQuota.FreshAt(snapshot with { Error = "falha" }, now));
        Assert.Null(AntigravityQuota.FreshAt(snapshot, now.AddHours(7)));
        Assert.Null(AntigravityQuota.FreshAt(snapshot with { Groups = [snapshot.Groups[0]] }, now));
    }

    private const string Panel = "Models & Quota\nGEMINI MODELS\nWeekly Limit Remaining\n60%\nFive Hour Limit Remaining\n20%\n";

    [Fact]
    public void TuiPairsEachLimitAndRejectsInvalidPercent()
    {
        var groups = AntigravityQuota.Parse(Panel)!.Groups;
        Assert.Equal(2, groups.Count);
        Assert.Equal(("Five Hour Limit", 20d), (groups[0].Limit, groups[0].RemainingPercent));
        Assert.Equal(("Weekly Limit", 60d), (groups[1].Limit, groups[1].RemainingPercent));
        Assert.Null(AntigravityQuota.Parse(Panel.Replace("60%", "999%").Replace("20%", "1001%")));
        Assert.Null(AntigravityQuota.Parse(Panel.Replace("60%", "-1%").Replace("20%", "109%")));
    }

    [Fact]
    public void IncompleteNewPanelCannotReuseAnOlderQuota()
    {
        Assert.Null(AntigravityQuota.Parse(Panel + "Models & Quota\nGEMINI MODELS\nWeekly Limit Remaining\n"));
        Assert.Null(AntigravityQuota.Parse(Panel + "Weekly Limit Remaining\n"));
        Assert.Null(AntigravityQuota.Parse(Panel + "OTHER MODELS\n"));
    }

    [Fact]
    public async Task CaptureDrainsButNeverParsesOverflowOrPreviousPanel()
    {
        var capture = new BoundedCapture();
        capture.Append(Panel);
        long start = capture.Position;
        capture.Append("aguardando...");
        Assert.Null(AntigravityQuota.Parse(capture.ReadFrom(start)!));
        string block = new('z', 8192);
        for (int i = 0; i < 4096; i++) capture.Append(block);
        Assert.True(capture.Truncated);
        Assert.InRange(capture.RetainedChars, 0, 1024 * 1024);
        Assert.Null(capture.ReadFrom(start));
        var reader = new StringReader(new string('x', 100_000));
        Assert.Null(await BoundedCapture.DrainAsync(reader, default, maxChars: 1024));
        Assert.Equal(-1, reader.Peek());
        Assert.Equal("{}", await BoundedCapture.DrainAsync(new StringReader("{}"), default));
    }
}
