using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace WinStatusBar.Core.Ai.Antigravity;

/// <summary>Estado publicado pelo aplicativo Antigravity no banco local de resumos.</summary>
public sealed class AntigravityDesktopActivity : IAgentActivityProvider
{
    private static readonly string Database = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini", "antigravity", "conversation_summaries.db");

    private volatile AgentSession[] _sessions = [];
    public AgentKind Kind => AgentKind.Api;
    public IReadOnlyList<AgentSession> Sessions => _sessions;
    public event EventHandler? SessionsChanged;

    public void Poll()
    {
        var start = File.Exists(Database) ? DesktopStartedAt() : null;
        var sessions = start is { } since ? Read(Database, since) : [];
        if (_sessions.Length == sessions.Length && _sessions.Zip(sessions).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.Title == pair.Second.Title
            && pair.First.LastActivity == pair.Second.LastActivity)) return;
        _sessions = sessions;
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static DateTimeOffset? DesktopStartedAt()
    {
        DateTimeOffset? earliest = null;
        foreach (var process in Process.GetProcessesByName("Antigravity"))
        {
            using (process)
            {
                try
                {
                    var start = new DateTimeOffset(process.StartTime);
                    if (earliest is null || start < earliest) earliest = start;
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return earliest;
    }

    // A tarefa principal pode estar IDLE entre invocações enquanto os subagentes ainda trabalham.
    // Agrupa os filhos no resumo da tarefa em vez de mostrar uma linha para cada subagente.
    private const string ActiveQuery = """
        SELECT COALESCE(parent.conversation_id, task.conversation_id),
               COALESCE(parent.title, task.title),
               MAX(task.last_modified_time)
        FROM conversation_summaries AS task
        LEFT JOIN conversation_summaries AS parent ON parent.conversation_id = task.parent_conversation_id
        WHERE COALESCE(task.killed, 0) = 0 AND COALESCE(parent.killed, 0) = 0
          AND (task.status = 'CASCADE_RUN_STATUS_RUNNING' OR task.not_fully_idle = 1)
          AND COALESCE(task.source, '') <> 'CORTEX_TRAJECTORY_SOURCE_CLI'
        GROUP BY 1, 2
        ORDER BY 3 DESC
        LIMIT 32
        """;

    internal static AgentSession[] Read(string database, DateTimeOffset desktopStartedAt)
    {
        const int readOnly = 1, ok = 0, row = 100, done = 101;
        IntPtr db = IntPtr.Zero, query = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(database, out db, readOnly, IntPtr.Zero) != ok
                || sqlite3_prepare_v2(db, ActiveQuery, -1, out query, IntPtr.Zero) != ok) return [];

            var sessions = new List<AgentSession>();
            int result;
            while ((result = sqlite3_step(query)) == row)
            {
                string? id = Column(query, 0);
                if (string.IsNullOrEmpty(id) || !DateTimeOffset.TryParse(Column(query, 2), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var updated) || updated < desktopStartedAt) continue;
                sessions.Add(new AgentSession
                {
                    Kind = AgentKind.Api,
                    Id = "antigravity-desktop:" + id,
                    TaskFile = TaskChecklist.AntigravityFile(id),
                    ProviderId = "antigravity",
                    AgentName = "Google Antigravity",
                    Title = Column(query, 1),
                    Caption = "Executando no aplicativo Antigravity",
                    State = AgentState.Running,
                    LastActivity = updated,
                    ObservationSource = "Resumo local do Antigravity",
                });
            }
            return result == done ? sessions.ToArray() : [];
        }
        finally
        {
            if (query != IntPtr.Zero) sqlite3_finalize(query);
            if (db != IntPtr.Zero) sqlite3_close(db);
        }
    }

    private static string? Column(IntPtr query, int index) => Marshal.PtrToStringUTF8(sqlite3_column_text(query, index));

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string filename, out IntPtr db, int flags, IntPtr vfs);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out IntPtr query, IntPtr tail);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_step(IntPtr query);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern IntPtr sqlite3_column_text(IntPtr query, int column);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_finalize(IntPtr query);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_close(IntPtr db);
}
