using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace OddExplorer.Engine;

/// <summary>
/// The text inside files, in a SQLite FTS5 table of its own file. The table is "contentless": it only holds the
/// search structure, not a second copy of someone's documents. The text is folded the same way as names before it
/// goes in (lower case, no accents), so "resume" finds "Résumé" here too.
/// One connection writes (the background worker), another one reads (searches); WAL mode lets them overlap.
/// </summary>
internal sealed class ContentIndex : IDisposable
{
    /// <summary>What is read of one file at most. More than this is a log or a data dump, not something to search by word.</summary>
    internal const int MaxCharsPerFile = 2_000_000;
    private const int MaxResults = 200_000;
    private const int Schema = 1;

    internal const int Indexed = 1, Skipped = 2;

    private readonly string _file;
    private readonly bool _trigram;
    private readonly object _readGate = new(), _writeGate = new();
    private SqliteConnection? _read, _write;
    private SqliteTransaction? _transaction;
    private int _indexed, _skipped;

    public int IndexedCount => Volatile.Read(ref _indexed);
    public int SkippedCount => Volatile.Read(ref _skipped);
    public bool Trigram => _trigram;

    private ContentIndex(string file, bool trigram)
    {
        _file = file;
        _trigram = trigram;
    }

    /// <summary>
    /// Opens or makes the database. A damaged or outdated one is thrown away: it can be built again. One that is only
    /// held by somebody else at the moment is not: the words found in pictures would be gone, and only the app can
    /// read those again. Null when it cannot be opened.
    /// </summary>
    public static ContentIndex? Open(string file, bool trigram = true)
    {
        var index = new ContentIndex(file, trigram);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                index.Connect();
                return index;
            }
            catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                index.Close();
                if (e is InvalidOperationException || (e is SqliteException sqlite && IsDamage(sqlite.SqliteErrorCode))) DeleteFiles(file);
                else if (attempt == 0) Thread.Sleep(100);
            }
        }
        return null;
    }

    // SQLite's numbers for "no": no rights, busy, locked, no memory, read-only, interrupted, disk error, disk full,
    // cannot be opened. Everything else means that what is in the file is not what should be there.
    private static bool IsDamage(int code) => code is not (3 or 5 or 6 or 7 or 8 or 9 or 10 or 13 or 14);

    internal static void DeleteFiles(string file)
    {
        foreach (string path in new[] { file, file + "-wal", file + "-shm", file + "-journal" })
        {
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private SqliteConnection NewConnection()
    {
        // No pooling: a pooled connection would keep the file open after Dispose.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _file, Pooling = false }.ToString());
        try
        {
            connection.Open();
            Run(connection, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;");
            return connection;
        }
        catch
        {
            connection.Dispose(); // or the file stays open and cannot be replaced
            throw;
        }
    }

    private void Connect()
    {
        if (!File.Exists(_file)) SafeFile.CreateUserOnly(_file).Dispose();
        _write = NewConnection();
        string tokenizer = _trigram ? "trigram case_sensitive 1" : "unicode61 remove_diacritics 0";
        string wanted = Schema + "|" + tokenizer;
        Run(_write, "CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);");
        string? have = Scalar(_write, "SELECT value FROM meta WHERE key='schema'") as string;
        if (have is not null && have != wanted)
        {
            // Another layout or tokenizer: the old text cannot be searched the new way.
            Run(_write, "DROP TABLE IF EXISTS body; DROP TABLE IF EXISTS files; DELETE FROM meta;");
        }
        Run(_write,
            "CREATE TABLE IF NOT EXISTS files(id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE, size INTEGER NOT NULL, mtime INTEGER NOT NULL, state INTEGER NOT NULL);" +
            $"CREATE VIRTUAL TABLE IF NOT EXISTS body USING fts5(text, content='', contentless_delete=1, tokenize='{tokenizer}');" +
            $"INSERT OR REPLACE INTO meta(key, value) VALUES('schema', '{wanted}');");
        // Reading these also proves the file is a database in working order.
        _indexed = Convert.ToInt32(Scalar(_write, "SELECT count(*) FROM files WHERE state=1"));
        _skipped = Convert.ToInt32(Scalar(_write, "SELECT count(*) FROM files WHERE state=2"));
        Scalar(_write, "SELECT count(*) FROM body WHERE body MATCH '\"zzzqqqzzz\"'");
        _read = NewConnection();
    }

    private static void Run(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        object? value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    /// <summary>Every file the database knows, to compare with the index of names.</summary>
    public Dictionary<string, (long Id, long Size, long Mtime, int State)> LoadFiles(StringComparer comparer)
    {
        var map = new Dictionary<string, (long, long, long, int)>(comparer);
        lock (_writeGate)
        {
            if (_write is null) return map;
            using SqliteCommand command = _write.CreateCommand();
            command.CommandText = "SELECT id, path, size, mtime, state FROM files";
            command.Transaction = _transaction;
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read()) map[reader.GetString(1)] = (reader.GetInt64(0), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt32(4));
        }
        return map;
    }

    /// <summary>Stores what was read of one file. Null text: it could not be read; remembered so it is not tried again until it changes.</summary>
    public void Put(string path, long size, long mtime, string? text)
    {
        lock (_writeGate)
        {
            if (_write is null) return;
            _transaction ??= _write.BeginTransaction();
            int old = 0;
            long id;
            using (SqliteCommand find = _write.CreateCommand())
            {
                find.Transaction = _transaction;
                find.CommandText = "SELECT id, state FROM files WHERE path=$p";
                find.Parameters.AddWithValue("$p", path);
                using SqliteDataReader reader = find.ExecuteReader();
                if (reader.Read())
                {
                    id = reader.GetInt64(0);
                    old = reader.GetInt32(1);
                }
                else id = -1;
            }
            int state = text is null ? Skipped : Indexed;
            using (SqliteCommand put = _write.CreateCommand())
            {
                put.Transaction = _transaction;
                put.CommandText = id < 0
                    ? "INSERT INTO files(path, size, mtime, state) VALUES($p, $s, $m, $st); SELECT last_insert_rowid();"
                    : "UPDATE files SET size=$s, mtime=$m, state=$st WHERE id=$id; SELECT $id;";
                put.Parameters.AddWithValue("$p", path);
                put.Parameters.AddWithValue("$s", size);
                put.Parameters.AddWithValue("$m", mtime);
                put.Parameters.AddWithValue("$st", state);
                put.Parameters.AddWithValue("$id", id);
                id = Convert.ToInt64(put.ExecuteScalar());
            }
            if (old == Indexed)
            {
                using SqliteCommand delete = _write.CreateCommand();
                delete.Transaction = _transaction;
                delete.CommandText = "DELETE FROM body WHERE rowid=$id";
                delete.Parameters.AddWithValue("$id", id);
                delete.ExecuteNonQuery();
            }
            if (text is not null)
            {
                using SqliteCommand insert = _write.CreateCommand();
                insert.Transaction = _transaction;
                insert.CommandText = "INSERT INTO body(rowid, text) VALUES($id, $t)";
                insert.Parameters.AddWithValue("$id", id);
                insert.Parameters.AddWithValue("$t", Folding.FoldToString(text));
                insert.ExecuteNonQuery();
            }
            if (old == Indexed) _indexed--;
            else if (old == Skipped) _skipped--;
            if (state == Indexed) _indexed++; else _skipped++;
        }
    }

    public void Remove(IReadOnlyCollection<(long Id, int State)> entries)
    {
        if (entries.Count == 0) return;
        lock (_writeGate)
        {
            if (_write is null) return;
            _transaction ??= _write.BeginTransaction();
            using SqliteCommand body = _write.CreateCommand();
            body.Transaction = _transaction;
            body.CommandText = "DELETE FROM body WHERE rowid=$id";
            SqliteParameter bodyId = body.Parameters.Add("$id", SqliteType.Integer);
            using SqliteCommand files = _write.CreateCommand();
            files.Transaction = _transaction;
            files.CommandText = "DELETE FROM files WHERE id=$id";
            SqliteParameter filesId = files.Parameters.Add("$id", SqliteType.Integer);
            foreach ((long id, int state) in entries)
            {
                if (state == Indexed)
                {
                    bodyId.Value = id;
                    body.ExecuteNonQuery();
                    _indexed--;
                }
                else _skipped--;
                filesId.Value = id;
                files.ExecuteNonQuery();
            }
        }
    }

    /// <summary>Forgets the text of everything in a folder.</summary>
    public void RemoveBelow(string folder, bool caseSensitive)
    {
        StringComparison comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        var gone = new List<(long, int)>();
        foreach ((string path, (long id, long _, long _, int state)) in LoadFiles(StringComparer.Ordinal))
            if (path.StartsWith(prefix, comparison)) gone.Add((id, state));
        Remove(gone);
        Commit();
    }

    public void Commit()
    {
        lock (_writeGate)
        {
            SqliteTransaction? transaction = _transaction;
            _transaction = null;
            if (transaction is null) return;
            try { transaction.Commit(); }
            finally { transaction.Dispose(); }
        }
    }

    /// <summary>Paths of the files that hold every word of the text. Null with a notice when the question cannot be asked.</summary>
    public (IReadOnlyList<string>? Paths, ResultNotice Notice) Search(string text)
    {
        var words = new List<string>();
        bool tooShort = false;
        foreach (string word in Folding.FoldToString(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            // Three-letter pieces are all a trigram table knows: a shorter word cannot be looked up in it.
            if (_trigram && new StringInfo(word).LengthInTextElements < 3) { tooShort = true; continue; }
            words.Add(word);
        }
        if (words.Count == 0) return (tooShort ? null : [], tooShort ? ResultNotice.ContentNeedsThreeLetters : ResultNotice.None);
        var match = new StringBuilder();
        foreach (string word in words)
        {
            if (match.Length > 0) match.Append(' ');
            match.Append('"').Append(word.Replace("\"", "\"\"")).Append('"');
            if (!_trigram) match.Append('*'); // the start of a word is enough, as with names
        }
        var paths = new List<string>();
        try
        {
            lock (_readGate)
            {
                if (_read is null) return ([], ResultNotice.None);
                using SqliteCommand command = _read.CreateCommand();
                command.CommandText = "SELECT f.path FROM body JOIN files f ON f.id = body.rowid WHERE body MATCH $q LIMIT $n";
                command.Parameters.AddWithValue("$q", match.ToString());
                command.Parameters.AddWithValue("$n", MaxResults);
                using SqliteDataReader reader = command.ExecuteReader();
                while (reader.Read()) paths.Add(reader.GetString(0));
            }
        }
        catch (SqliteException)
        {
            // An odd query text or a database in trouble: no results rather than an error on every key.
            return ([], ResultNotice.None);
        }
        return (paths, ResultNotice.None);
    }

    public long DatabaseBytes
    {
        get
        {
            long total = 0;
            foreach (string path in new[] { _file, _file + "-wal" })
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists) total += info.Length;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return total;
        }
    }

    /// <summary>Moves what is in the write-ahead file into the database, so the size on disk is the real one.</summary>
    public void Checkpoint()
    {
        lock (_writeGate)
        {
            if (_write is null || _transaction is not null) return;
            try { Run(_write, "PRAGMA wal_checkpoint(TRUNCATE);"); }
            catch (SqliteException) { }
        }
    }

    private void Close()
    {
        lock (_writeGate)
        {
            try { _transaction?.Commit(); }
            catch (SqliteException) { }
            catch (InvalidOperationException) { }
            _transaction?.Dispose();
            _transaction = null;
            _write?.Dispose();
            _write = null;
        }
        lock (_readGate)
        {
            _read?.Dispose();
            _read = null;
        }
    }

    public void Dispose() => Close();
}
