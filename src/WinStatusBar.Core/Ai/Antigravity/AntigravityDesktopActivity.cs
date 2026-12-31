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
        if (_sessions.Length == 0 && !File.Exists(Database)) return;
        try
        {
            var start = DesktopStartedAt();
            Observe(start is { } since ? Read(Database, since) : []);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Observe(null);
        }
    }

    // null = a leitura falhou; vetor vazio = app fechado ou consulta completa sem tarefas.
    internal void Observe(AgentSession[]? sessions)
    {
        if (sessions is null)
        {
            if (_sessions.All(s => s.ObservationStale)) return;
            sessions = _sessions.Select(s =>
            {
                var old = s.Clone();
                old.State = AgentState.Unknown;
                old.ObservationStale = true;
                old.Caption = "Última leitura do Antigravity · estado atual indisponível";
                return old;
            }).ToArray();
        }
        if (_sessions.Length == sessions.Length && _sessions.Zip(sessions).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.Title == pair.Second.Title
            && pair.First.LastActivity == pair.Second.LastActivity && pair.First.ObservationStale == pair.Second.ObservationStale
            && pair.First.ActiveSubagents == pair.Second.ActiveSubagents && pair.First.ObservationSource == pair.Second.ObservationSource)) return;
        _sessions = sessions;
        SessionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static DateTimeOffset? DesktopStartedAt()
    {
        DateTimeOffset? earliest = null;
        bool inaccessible = false;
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
                catch (System.ComponentModel.Win32Exception) { inaccessible = true; }
            }
        }
        if (earliest is null && inaccessible) throw new InvalidOperationException("Não foi possível observar o Antigravity.");
        return earliest;
    }

    // A tarefa principal pode estar IDLE entre invocações enquanto os subagentes ainda trabalham.
    // Agrupa os filhos no resumo da tarefa em vez de mostrar uma linha para cada subagente.
    private const string ActiveQuery = """
        WITH RECURSIVE tree(leaf, id, title, parent, updated, seen, depth) AS (
            SELECT conversation_id, conversation_id, title, parent_conversation_id, last_modified_time,
                   '|' || conversation_id || '|', 0
            FROM conversation_summaries
            WHERE COALESCE(killed, 0) = 0
              AND (status = 'CASCADE_RUN_STATUS_RUNNING' OR not_fully_idle = 1)
              AND COALESCE(source, '') <> 'CORTEX_TRAJECTORY_SOURCE_CLI'
            UNION ALL
            SELECT tree.leaf, p.conversation_id, p.title, p.parent_conversation_id, tree.updated,
                   tree.seen || p.conversation_id || '|', tree.depth + 1
            FROM tree JOIN conversation_summaries p ON p.conversation_id = tree.parent
            WHERE COALESCE(p.killed, 0) = 0 AND tree.depth < 32 AND instr(tree.seen, '|' || p.conversation_id || '|') = 0
        )
        SELECT tree.id, tree.title, MAX(tree.updated), COUNT(DISTINCT CASE WHEN tree.leaf <> tree.id THEN tree.leaf END)
        FROM tree LEFT JOIN conversation_summaries p ON p.conversation_id = tree.parent
        WHERE p.conversation_id IS NULL
        GROUP BY tree.id, tree.title
        ORDER BY 3 DESC, 1
        LIMIT 33
        """;

    internal static AgentSession[]? Read(string database, DateTimeOffset desktopStartedAt)
    {
        const int readOnly = 1, ok = 0, row = 100, done = 101;
        IntPtr db = IntPtr.Zero, query = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(database, out db, readOnly, IntPtr.Zero) != ok
                || sqlite3_busy_timeout(db, 125) != ok
                || sqlite3_prepare_v2(db, ActiveQuery, -1, out query, IntPtr.Zero) != ok) return null;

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
                    ActiveSubagents = sqlite3_column_int(query, 3),
                    ObservationSource = "Resumo local do Antigravity",
                });
            }
            if (result != done) return null;
            if (sessions.Count > 32)
            {
                sessions.RemoveAt(32);
                foreach (var session in sessions) session.ObservationSource += " · exibição limitada a 32 tarefas";
            }
            return sessions.ToArray();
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
    private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_column_int(IntPtr query, int column);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern IntPtr sqlite3_column_text(IntPtr query, int column);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_finalize(IntPtr query);

    [DllImport("winsqlite3.dll", ExactSpelling = true)]
    private static extern int sqlite3_close(IntPtr db);
}
