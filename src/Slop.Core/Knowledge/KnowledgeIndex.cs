using Microsoft.Data.Sqlite;

namespace Slop.Core.Knowledge;

/// <summary>
/// Search index on disk (SQLite FTS5). The knowledge base may be far larger than the memory:
/// only the fragments that match a question are read from it.
/// </summary>
internal sealed class KnowledgeIndex : IDisposable
{
    /// <summary>A change of the tables or of the splitting needs a new number: the index is then built again.</summary>
    private const long Version = 1;

    private const string Tables = """
        CREATE TABLE files(path TEXT PRIMARY KEY, size INTEGER NOT NULL, changed INTEGER NOT NULL, error TEXT NOT NULL);
        CREATE TABLE fragments(id INTEGER PRIMARY KEY, path TEXT NOT NULL, heading TEXT NOT NULL, text TEXT NOT NULL);
        CREATE INDEX fragments_path ON fragments(path);
        CREATE TABLE state(folder TEXT NOT NULL);
        CREATE VIRTUAL TABLE words USING fts5(name, heading, text, content='', contentless_delete=1, tokenize="unicode61 remove_diacritics 0");
        """;

    private readonly Lock _lock = new();
    private readonly string _path;
    private SqliteConnection _connection;

    public KnowledgeIndex(string path)
    {
        _path = path;
        _connection = Open(path);
    }

    public long SizeBytes => new FileInfo(_path).Length;

    public void Dispose() => _connection.Dispose();

    /// <summary>The index describes one folder; for another one it starts from nothing.</summary>
    public void UseFolder(string folder)
    {
        lock (_lock)
        {
            var known = Query("SELECT folder FROM state", reader => reader.GetString(0)).FirstOrDefault() ?? "";
            if (known.Equals(folder, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            using var transaction = _connection.BeginTransaction();
            Execute("DELETE FROM words; DELETE FROM fragments; DELETE FROM files; DELETE FROM state;", transaction);
            Execute("INSERT INTO state(folder) VALUES ($folder)", transaction, ("$folder", folder));
            transaction.Commit();
        }
    }

    public IReadOnlyList<KnowledgeFile> GetFiles()
    {
        lock (_lock)
        {
            return Query(
                """
                SELECT files.path, files.size, files.changed, count(fragments.id), files.error
                FROM files LEFT JOIN fragments ON fragments.path = files.path
                GROUP BY files.path
                """,
                reader => new KnowledgeFile(
                    reader.GetString(0),
                    reader.GetInt64(1),
                    new DateTimeOffset(reader.GetInt64(2), TimeSpan.Zero),
                    reader.GetInt32(3),
                    reader.GetString(4)));
        }
    }

    public void Replace(KnowledgeFile file, IReadOnlyList<(string Heading, string Text)> fragments)
    {
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            Remove(file.Path, transaction);
            Execute(
                "INSERT INTO files(path, size, changed, error) VALUES ($path, $size, $changed, $error)",
                transaction,
                ("$path", file.Path),
                ("$size", file.SizeBytes),
                ("$changed", file.ChangedAt.UtcTicks),
                ("$error", file.Error));
            foreach (var (heading, text) in fragments)
            {
                Execute(
                    "INSERT INTO fragments(path, heading, text) VALUES ($path, $heading, $text)",
                    transaction,
                    ("$path", file.Path),
                    ("$heading", heading),
                    ("$text", text));
                Execute(
                    "INSERT INTO words(rowid, name, heading, text) VALUES (last_insert_rowid(), $name, $heading, $text)",
                    transaction,
                    ("$name", SearchTerms.Normalize(Path.GetFileNameWithoutExtension(file.Path))),
                    ("$heading", SearchTerms.Normalize(heading)),
                    ("$text", SearchTerms.Normalize(text)));
            }

            transaction.Commit();
        }
    }

    public void Remove(string path)
    {
        lock (_lock)
        {
            using var transaction = _connection.BeginTransaction();
            Remove(path, transaction);
            transaction.Commit();
        }
    }

    /// <summary>Best matches first. The name of the file and the headings weigh more than the text.</summary>
    public IReadOnlyList<KnowledgeFragment> Search(IReadOnlyList<string> terms, int limit)
    {
        // Terms contain only letters and digits, so quotes are enough to keep them from being read as commands.
        var query = string.Join(" OR ", terms.Select(term => $"\"{term}\"*"));
        lock (_lock)
        {
            return Query(
                """
                SELECT fragments.path, fragments.heading, fragments.text
                FROM words JOIN fragments ON fragments.id = words.rowid
                WHERE words MATCH $query ORDER BY bm25(words, 4.0, 3.0, 1.0) LIMIT $limit
                """,
                reader => new KnowledgeFragment(reader.GetString(0), reader.GetString(1), reader.GetString(2)),
                ("$query", query),
                ("$limit", limit));
        }
    }

    /// <summary>The whole document as models see it; nothing when there is no such file.</summary>
    public IReadOnlyList<KnowledgeFragment> ReadFile(string path)
    {
        lock (_lock)
        {
            return Query(
                "SELECT path, heading, text FROM fragments WHERE path = $path COLLATE NOCASE ORDER BY id",
                reader => new KnowledgeFragment(reader.GetString(0), reader.GetString(1), reader.GetString(2)),
                ("$path", path));
        }
    }

    private void Remove(string path, SqliteTransaction transaction)
    {
        Execute(
            """
            DELETE FROM words WHERE rowid IN (SELECT id FROM fragments WHERE path = $path);
            DELETE FROM fragments WHERE path = $path;
            DELETE FROM files WHERE path = $path;
            """,
            transaction,
            ("$path", path));
    }

    /// <summary>The index can always be built again from the files, so a damaged or old one is simply replaced.</summary>
    private static SqliteConnection Open(string path)
    {
        try
        {
            return Connect(path);
        }
        catch (SqliteException)
        {
            File.Delete(path);
            return Connect(path);
        }
    }

    private static SqliteConnection Connect(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            var version = (long)(command.ExecuteScalar() ?? 0L);
            if (version == Version)
            {
                return connection;
            }

            if (version != 0)
            {
                connection.Dispose();
                File.Delete(path);
                return Connect(path);
            }

            command.CommandText = $"{Tables} PRAGMA user_version = {Version};";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private void Execute(string text, SqliteTransaction transaction, params (string Name, object Value)[] values)
    {
        using var command = CreateCommand(text, values);
        command.Transaction = transaction;
        command.ExecuteNonQuery();
    }

    private List<T> Query<T>(string text, Func<SqliteDataReader, T> read, params (string Name, object Value)[] values)
    {
        using var command = CreateCommand(text, values);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private SqliteCommand CreateCommand(string text, (string Name, object Value)[] values)
    {
        var command = _connection.CreateCommand();
        command.CommandText = text;
        foreach (var (name, value) in values)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
