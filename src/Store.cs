using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Shujian
{
    public sealed class BookEntry
    {
        public string Path, Quote, Chapter;
        public long Position;
        public int Encoding;
        public long FolderId { get; set; }
        public string Name { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } }
        public string Detail { get { return Chapter; } }
    }

    public sealed class ShelfFolder
    {
        public long Id { get; internal set; }
        public string Name { get; internal set; }
    }

    // Each operation owns its connection, including background cache reads and writes.
    public sealed class Store
    {
        readonly string file;
        public Store(string directory)
        {
            Directory.CreateDirectory(directory);
            file = Path.Combine(directory, "library.sqlite3");
            using (var c = new Connection(file))
            {
                c.Execute("PRAGMA journal_mode=WAL");
                c.Execute("BEGIN IMMEDIATE");
                c.Execute("CREATE TABLE IF NOT EXISTS folders(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE COLLATE NOCASE)");
                c.Execute("CREATE TABLE IF NOT EXISTS books(path TEXT PRIMARY KEY COLLATE NOCASE, pos INTEGER, quote TEXT, chapter TEXT, encoding INTEGER, touched INTEGER)");
                bool hasFolder = false;
                using (var q = c.Query("PRAGMA table_info(books)"))
                    while (q.Next()) if (q.Text(1) == "folder_id") hasFolder = true;
                if (!hasFolder) c.Execute("ALTER TABLE books ADD COLUMN folder_id INTEGER REFERENCES folders(id)");
                c.Execute("CREATE TABLE IF NOT EXISTS settings(name TEXT PRIMARY KEY, value TEXT)");
                c.Execute("CREATE TABLE IF NOT EXISTS cache(kind TEXT, path TEXT COLLATE NOCASE, stamp TEXT, data BLOB, PRIMARY KEY(kind,path))");
                c.Execute("COMMIT");
            }
        }
        public List<BookEntry> Books()
        {
            var list = new List<BookEntry>();
            using (var c = new Connection(file))
            using (var q = c.Query("SELECT path,pos,quote,chapter,encoding,folder_id FROM books ORDER BY touched DESC"))
                while (q.Next()) list.Add(new BookEntry { Path = q.Text(0), Position = q.Number(1), Quote = q.Text(2), Chapter = q.Text(3), Encoding = (int)q.Number(4), FolderId = q.Number(5) });
            return list;
        }
        public void Save(BookEntry b)
        {
            using (var c = new Connection(file))
                // Reopening an existing book keeps even an explicitly unfiled book in its current location.
                c.Execute(@"INSERT OR REPLACE INTO books(path,pos,quote,chapter,encoding,touched,folder_id)
                    VALUES(?1,?2,?3,?4,?5,?6,CASE WHEN EXISTS(SELECT 1 FROM books WHERE path=?1)
                        THEN (SELECT folder_id FROM books WHERE path=?1)
                        ELSE (SELECT id FROM folders WHERE id=?7) END)",
                    b.Path, b.Position, b.Quote ?? "", b.Chapter ?? "", b.Encoding, DateTime.UtcNow.Ticks, b.FolderId);
        }
        public void UpdateProgress(BookEntry b)
        {
            using (var c = new Connection(file))
                c.Execute("UPDATE books SET pos=?,quote=?,chapter=?,encoding=?,touched=? WHERE path=?",
                    b.Position, b.Quote ?? "", b.Chapter ?? "", b.Encoding, DateTime.UtcNow.Ticks, b.Path);
        }
        public List<ShelfFolder> Folders()
        {
            var folders = new List<ShelfFolder>();
            using (var c = new Connection(file))
            using (var q = c.Query("SELECT id,name FROM folders ORDER BY name COLLATE NOCASE"))
                while (q.Next()) folders.Add(new ShelfFolder { Id = q.Number(0), Name = q.Text(1) });
            return folders;
        }
        public ShelfFolder CreateFolder(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.IndexOf('\0') >= 0) throw new ArgumentException("请输入有效的目录名。");
            using (var c = new Connection(file))
            {
                c.Execute("INSERT OR IGNORE INTO folders(name) VALUES(?)", name);
                if (c.Changes == 0) throw new InvalidOperationException("已存在同名目录。");
                return new ShelfFolder { Id = c.LastInsertId, Name = name };
            }
        }
        public void MoveBook(string path, long folderId)
        {
            using (var c = new Connection(file))
            {
                c.Execute(@"UPDATE books SET folder_id=NULLIF(?2,0)
                    WHERE path=?1 AND (?2=0 OR EXISTS(SELECT 1 FROM folders WHERE id=?2))", path, folderId);
                if (c.Changes == 0) throw new InvalidOperationException("书籍或目标目录已不存在。");
            }
        }
        public void RemoveBook(string path)
        {
            using (var c = new Connection(file))
            {
                c.Execute("BEGIN IMMEDIATE");
                c.Execute("DELETE FROM cache WHERE path=?", path);
                c.Execute("DELETE FROM books WHERE path=?", path);
                c.Execute("COMMIT");
            }
        }
        public void RemoveEmptyFolder(long folderId)
        {
            using (var c = new Connection(file))
            {
                c.Execute("DELETE FROM folders WHERE id=?1 AND NOT EXISTS(SELECT 1 FROM books WHERE folder_id=?1)", folderId);
                if (c.Changes == 0) throw new InvalidOperationException("目录已不存在，或仍含有书籍。请先将书籍移出目录。");
            }
        }
        public static bool MatchesName(string name, string query)
        {
            return (name ?? "").IndexOf((query ?? "").Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
        }
        public string Get(string key, string fallback)
        {
            using (var c = new Connection(file))
            using (var q = c.Query("SELECT value FROM settings WHERE name=?", key)) return q.Next() ? q.Text(0) : fallback;
        }
        public void Set(string key, string value)
        {
            using (var c = new Connection(file)) c.Execute("INSERT OR REPLACE INTO settings VALUES(?,?)", key, value);
        }
        public byte[] LoadCache(string kind, string path, string stamp)
        {
            using (var c = new Connection(file))
            using (var q = c.Query("SELECT data FROM cache WHERE kind=? AND path=? AND stamp=?", kind, path, stamp))
                return q.Next() ? q.Bytes(0) : null;
        }
        public void Cache(string kind, string path, string stamp, byte[] bytes)
        {
            using (var c = new Connection(file)) c.Execute("INSERT OR REPLACE INTO cache VALUES(?,?,?,?)", kind, path, stamp, bytes);
        }

        sealed class Connection : IDisposable
        {
            internal IntPtr Handle;
            public Connection(string filename)
            {
                int rc = Native.sqlite3_open16(filename, out Handle);
                if (rc != 0) { string error = Message; Dispose(); throw new IOException(error); }
                Native.sqlite3_busy_timeout(Handle, 5000);
                try { Execute("PRAGMA foreign_keys=ON"); }
                catch { Dispose(); throw; }
            }
            public string Message { get { return Marshal.PtrToStringUni(Native.sqlite3_errmsg16(Handle)); } }
            public int Changes { get { return Native.sqlite3_changes(Handle); } }
            public long LastInsertId { get { return Native.sqlite3_last_insert_rowid(Handle); } }
            public Statement Query(string sql, params object[] args) { return new Statement(this, sql, args); }
            public void Execute(string sql, params object[] args) { using (var q = Query(sql, args)) while (q.Next()) { } }
            public void Dispose() { if (Handle != IntPtr.Zero) { Native.sqlite3_close(Handle); Handle = IntPtr.Zero; } }
        }
        sealed class Statement : IDisposable
        {
            readonly Connection connection;
            IntPtr handle;
            public Statement(Connection c, string sql, object[] args)
            {
                connection = c;
                try
                {
                    Check(Native.sqlite3_prepare16_v2(c.Handle, sql, -1, out handle, IntPtr.Zero));
                    for (int i = 0; i < args.Length; i++)
                    {
                        object v = args[i]; int n = i + 1;
                        if (v is byte[]) { var data = (byte[])v; Check(Native.sqlite3_bind_blob(handle, n, data, data.Length, new IntPtr(-1))); }
                        else if (v is string) { var s = (string)v; Check(Native.sqlite3_bind_text16(handle, n, s, s.Length * 2, new IntPtr(-1))); }
                        else Check(Native.sqlite3_bind_int64(handle, n, Convert.ToInt64(v)));
                    }
                }
                catch { Dispose(); throw; }
            }
            void Check(int rc) { if (rc != 0) throw new IOException(connection.Message); }
            public bool Next()
            {
                int rc = Native.sqlite3_step(handle);
                if (rc == 100) return true;
                if (rc == 101) return false;
                throw new IOException(connection.Message);
            }
            public long Number(int i) { return Native.sqlite3_column_int64(handle, i); }
            public string Text(int i) { return Marshal.PtrToStringUni(Native.sqlite3_column_text16(handle, i)) ?? ""; }
            public byte[] Bytes(int i)
            {
                int n = Native.sqlite3_column_bytes(handle, i);
                var result = new byte[n];
                if (n > 0) Marshal.Copy(Native.sqlite3_column_blob(handle, i), result, 0, n);
                return result;
            }
            public void Dispose() { if (handle != IntPtr.Zero) { Native.sqlite3_finalize(handle); handle = IntPtr.Zero; } }
        }
        static class Native
        {
            const string Dll = "winsqlite3.dll";
            [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)] internal static extern int sqlite3_open16(string path, out IntPtr db);
            [DllImport(Dll)] internal static extern int sqlite3_close(IntPtr db);
            [DllImport(Dll)] internal static extern int sqlite3_changes(IntPtr db);
            [DllImport(Dll)] internal static extern long sqlite3_last_insert_rowid(IntPtr db);
            [DllImport(Dll)] internal static extern int sqlite3_busy_timeout(IntPtr db, int ms);
            [DllImport(Dll)] internal static extern IntPtr sqlite3_errmsg16(IntPtr db);
            [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)] internal static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int length, out IntPtr stmt, IntPtr tail);
            [DllImport(Dll, CharSet=CharSet.Unicode, ExactSpelling=true)] internal static extern int sqlite3_bind_text16(IntPtr stmt, int n, string v, int size, IntPtr destroy);
            [DllImport(Dll)] internal static extern int sqlite3_bind_int64(IntPtr stmt, int n, long v);
            [DllImport(Dll)] internal static extern int sqlite3_bind_blob(IntPtr stmt, int n, byte[] data, int size, IntPtr destroy);
            [DllImport(Dll)] internal static extern int sqlite3_step(IntPtr stmt);
            [DllImport(Dll)] internal static extern int sqlite3_finalize(IntPtr stmt);
            [DllImport(Dll)] internal static extern long sqlite3_column_int64(IntPtr stmt, int col);
            [DllImport(Dll)] internal static extern IntPtr sqlite3_column_text16(IntPtr stmt, int col);
            [DllImport(Dll)] internal static extern IntPtr sqlite3_column_blob(IntPtr stmt, int col);
            [DllImport(Dll)] internal static extern int sqlite3_column_bytes(IntPtr stmt, int col);
        }
    }
}
