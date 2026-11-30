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
        public string Name { get { return System.IO.Path.GetFileNameWithoutExtension(Path); } }
        public string Detail { get { return Chapter; } }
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
                c.Execute("CREATE TABLE IF NOT EXISTS books(path TEXT PRIMARY KEY COLLATE NOCASE, pos INTEGER, quote TEXT, chapter TEXT, encoding INTEGER, touched INTEGER)");
                c.Execute("CREATE TABLE IF NOT EXISTS settings(name TEXT PRIMARY KEY, value TEXT)");
                c.Execute("CREATE TABLE IF NOT EXISTS cache(kind TEXT, path TEXT COLLATE NOCASE, stamp TEXT, data BLOB, PRIMARY KEY(kind,path))");
            }
        }
        public List<BookEntry> Books()
        {
            var list = new List<BookEntry>();
            using (var c = new Connection(file))
            using (var q = c.Query("SELECT path,pos,quote,chapter,encoding FROM books ORDER BY touched DESC"))
                while (q.Next()) list.Add(new BookEntry { Path = q.Text(0), Position = q.Number(1), Quote = q.Text(2), Chapter = q.Text(3), Encoding = (int)q.Number(4) });
            return list;
        }
        public void Save(BookEntry b)
        {
            using (var c = new Connection(file))
                c.Execute("INSERT OR REPLACE INTO books VALUES(?,?,?,?,?,?)", b.Path, b.Position, b.Quote, b.Chapter, b.Encoding, DateTime.UtcNow.Ticks);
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
            }
            public string Message { get { return Marshal.PtrToStringUni(Native.sqlite3_errmsg16(Handle)); } }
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
