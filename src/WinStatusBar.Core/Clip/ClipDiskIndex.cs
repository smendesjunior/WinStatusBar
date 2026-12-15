using System.Runtime.InteropServices;
using System.Text;

namespace WinStatusBar.Core.Clip;

/// <summary>Índice local reconstruível. A fonte de verdade continua sendo o JSON de cada cartão.</summary>
public sealed class ClipDiskIndex : IDisposable
{
    public sealed record Entry(long Ticks, long Size, byte[] Header);
    private readonly string _path;
    private readonly Connection _db;
    private readonly object _gate = new();
    private bool _inBatch;
    private volatile bool _disposed;

    public ClipDiskIndex(string path)
    {
        _path = Path.GetFullPath(path);
        _db = new Connection(_path, readOnly: false);
        try
        {
            // O leitor da busca pode continuar na versão anterior enquanto uma cópia é gravada.
            // Os identificadores de cartões são ASCII e os nomes de arquivo ignoram caixa no Windows.
            _db.Exec("""
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                PRAGMA secure_delete=ON;
                PRAGMA wal_autocheckpoint=128;
                PRAGMA journal_size_limit=0;
                CREATE TABLE IF NOT EXISTS headers(
                    id TEXT PRIMARY KEY COLLATE NOCASE, ticks INTEGER NOT NULL,
                    size INTEGER NOT NULL, header BLOB NOT NULL) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS previews(
                    id TEXT PRIMARY KEY COLLATE NOCASE, value TEXT NOT NULL) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS texts(
                    id TEXT PRIMARY KEY COLLATE NOCASE, value TEXT NOT NULL) WITHOUT ROWID;
                """);
        }
        catch { _db.Dispose(); throw; }
    }

    public Dictionary<string, Entry> ReadHeaders()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            using var query = _db.Prepare("SELECT id,ticks,size,header FROM headers");
            while (query.Next())
                entries.Add(query.String(0), new(query.Number(1), query.Number(2), query.Bytes(3)));
            return entries;
        }
    }

    public void Put(string id, long ticks, long size, byte[] header, string preview, string text)
        => WriteBatch(() =>
        {
            using var row = _db.Prepare("INSERT OR REPLACE INTO headers(id,ticks,size,header) VALUES(?,?,?,?)");
            row.Bind(1, id);
            row.Bind(2, ticks);
            row.Bind(3, size);
            row.Bind(4, header);
            row.Execute();
            WriteValue("INSERT OR REPLACE INTO previews(id,value) VALUES(?,?)", id, preview);
            WriteValue("INSERT OR REPLACE INTO texts(id,value) VALUES(?,?)", id, text);
        });

    private void WriteValue(string sql, string id, string value)
    {
        using var row = _db.Prepare(sql);
        row.Bind(1, id);
        row.Bind(2, value);
        row.Execute();
    }

    public void Remove(string id)
        => WriteBatch(() =>
        {
            Delete("DELETE FROM headers WHERE id=?");
            Delete("DELETE FROM previews WHERE id=?");
            Delete("DELETE FROM texts WHERE id=?");

            void Delete(string sql)
            {
                using var row = _db.Prepare(sql);
                row.Bind(1, id);
                row.Execute();
            }
        });

    public string? Preview(string id) => Value("SELECT value FROM previews WHERE id=?", id);
    public string? Text(string id) => Value("SELECT value FROM texts WHERE id=?", id);

    private string? Value(string sql, string id)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var query = _db.Prepare(sql);
            query.Bind(1, id);
            return query.Next() ? query.String(0) : null;
        }
    }

    public void WriteBatch(Action write)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_inBatch) { write(); return; }
            _db.Exec("BEGIN IMMEDIATE");
            _inBatch = true;
            try
            {
                write();
                _db.Exec("COMMIT");
            }
            catch
            {
                try { _db.Exec("ROLLBACK"); } catch (IOException) { } // pode ter ocorrido rollback automático
                throw;
            }
            finally { _inBatch = false; }
        }
    }

    /// <summary>Busca apenas o texto dos cartões, na última versão confirmada. Não retém o conteúdo lido.</summary>
    public HashSet<string> Search(string term, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(term);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ct.ThrowIfCancellationRequested();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var reader = new Connection(_path, readOnly: true);
        using var query = reader.Prepare(term.Length == 0 ? "SELECT id FROM texts" : "SELECT id,value FROM texts");
        while (query.Next())
        {
            ct.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            // NOCASE/LIKE do SQLite só cobrem ASCII. O span é da linha atual e vence no próximo step.
            if (term.Length == 0 || query.Chars(1).Contains(term, StringComparison.OrdinalIgnoreCase))
                found.Add(query.String(0));
        }
        ct.ThrowIfCancellationRequested();
        return found;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_inBatch) throw new InvalidOperationException("Gravação do índice em andamento.");
            _disposed = true;
            _db.Dispose();
        }
    }

    private static void Check(int result)
    {
        if (result != 0) throw new IOException($"Erro no índice da área de transferência (SQLite {result}).");
    }

    /// <summary>Uma conexão por leitor e uma para a escrita. Só se guardam comandos SQL fixos, sem os valores.</summary>
    private sealed class Connection : IDisposable
    {
        private readonly Dictionary<string, nint> _prepared = new();
        private nint _handle;

        public Connection(string path, bool readOnly)
        {
            const int read = 1, write = 2, create = 4;
            try
            {
                Check(sqlite3_open_v2(path, out _handle, readOnly ? read : write | create, 0));
                Check(sqlite3_busy_timeout(_handle, 500));
                // Limite em KiB por conexão, sem mapear o arquivo inteiro no processo.
                Exec("PRAGMA cache_size=-512; PRAGMA mmap_size=0; PRAGMA trusted_schema=OFF;");
            }
            catch { Dispose(); throw; }
        }

        public void Exec(string sql) => Check(sqlite3_exec(_handle, sql, 0, 0, 0));

        public Statement Prepare(string sql)
        {
            if (!_prepared.TryGetValue(sql, out var stmt))
            {
                Check(sqlite3_prepare_v2(_handle, sql, -1, out stmt, 0));
                _prepared.Add(sql, stmt);
            }
            return new Statement(this, stmt);
        }

        ~Connection() => Close();
        public void Dispose() { Close(); GC.SuppressFinalize(this); }
        private void Close()
        {
            if (_handle == 0) return;
            foreach (var stmt in _prepared.Values) sqlite3_finalize(stmt);
            sqlite3_close(_handle);
            _handle = 0;
        }
    }

    private readonly ref struct Statement(Connection owner, nint handle)
    {
        private static readonly nint Transient = -1;
        public void Bind(int i, long value) => Check(sqlite3_bind_int64(handle, i, value));
        public void Bind(int i, string value)
            => Check(sqlite3_bind_text(handle, i, value, Encoding.UTF8.GetByteCount(value), Transient));
        public void Bind(int i, byte[] value)
            => Check(value.Length == 0 ? sqlite3_bind_zeroblob(handle, i, 0)
                : sqlite3_bind_blob(handle, i, value, value.Length, Transient));

        public bool Next()
        {
            int result = sqlite3_step(handle);
            if (result == 100) return true; // SQLITE_ROW
            if (result != 101) Check(result); // SQLITE_DONE
            return false;
        }
        public void Execute() { if (Next()) throw new InvalidDataException("Comando de gravação inesperado."); }
        public long Number(int i) => sqlite3_column_int64(handle, i);
        public unsafe ReadOnlySpan<char> Chars(int i)
        {
            nint data = sqlite3_column_text16(handle, i);
            if (data == 0) throw new InvalidDataException("Texto inválido no índice.");
            return new ReadOnlySpan<char>((void*)data, sqlite3_column_bytes16(handle, i) / sizeof(char));
        }
        public string String(int i) => new(Chars(i));
        public unsafe byte[] Bytes(int i)
        {
            nint data = sqlite3_column_blob(handle, i);
            return new ReadOnlySpan<byte>((void*)data, sqlite3_column_bytes(handle, i)).ToArray();
        }
        public void Dispose()
        {
            sqlite3_reset(handle);
            sqlite3_clear_bindings(handle);
            GC.KeepAlive(owner);
        }
    }

    private const string SQLite = "winsqlite3.dll";
    [DllImport(SQLite)] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DllImport(SQLite)] private static extern int sqlite3_close(nint db);
    [DllImport(SQLite)] private static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport(SQLite)] private static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint arg, nint error);
    [DllImport(SQLite)] private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint stmt, nint tail);
    [DllImport(SQLite)] private static extern int sqlite3_bind_int64(nint stmt, int i, long number);
    [DllImport(SQLite)] private static extern int sqlite3_bind_text(nint stmt, int i, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int bytes, nint destructor);
    [DllImport(SQLite)] private static extern int sqlite3_bind_blob(nint stmt, int i, byte[] value, int bytes, nint destructor);
    [DllImport(SQLite)] private static extern int sqlite3_bind_zeroblob(nint stmt, int i, int bytes);
    [DllImport(SQLite)] private static extern int sqlite3_column_bytes16(nint stmt, int i);
    [DllImport(SQLite)] private static extern nint sqlite3_column_text16(nint stmt, int i);
    [DllImport(SQLite)] private static extern long sqlite3_column_int64(nint stmt, int i);
    [DllImport(SQLite)] private static extern int sqlite3_column_bytes(nint stmt, int i);
    [DllImport(SQLite)] private static extern nint sqlite3_column_blob(nint stmt, int i);
    [DllImport(SQLite)] private static extern int sqlite3_step(nint stmt);
    [DllImport(SQLite)] private static extern int sqlite3_reset(nint stmt);
    [DllImport(SQLite)] private static extern int sqlite3_clear_bindings(nint stmt);
    [DllImport(SQLite)] private static extern int sqlite3_finalize(nint stmt);
}
