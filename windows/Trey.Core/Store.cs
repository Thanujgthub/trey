using System.Text.Json;

namespace Trey.Core;

internal sealed class Peer
{
    public string Pin { get; set; } = "";
    public string Name { get; set; } = "";
    public int Port { get; set; } = Net.FirstPort;

    /// <summary>"ip:port", newest first.</summary>
    public List<string> Addresses { get; set; } = [];
}

/// <summary>Files under the data folder: atomic json, done ids, the log.</summary>
internal sealed class Store
{
    const int DoneKept = 500;
    readonly Lock _gate = new();
    readonly List<string> _done;

    public Store(string root)
    {
        Root = Path.GetFullPath(root);
        foreach (var folder in (string[])[Root, Thumbs, Cache, Temp]) Directory.CreateDirectory(folder);
        _done = Load<List<string>>("done.json") ?? [];
    }

    public string Root { get; }
    public string Thumbs => Path.Combine(Root, "thumbs");
    public string Cache => Path.Combine(Root, "cache");
    public string Temp => Path.Combine(Root, "temp");

    public T? Load<T>(string name) where T : class
    {
        var path = Path.Combine(Root, name);
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : null;
        }
        catch (Exception e)
        {
            Log("broken " + name, e);
            try { File.Move(path, path + ".bad", true); } catch (Exception x) { Log("set aside", x); }
            return null;
        }
    }

    public void Save<T>(string name, T value) => SaveBytes(name, JsonSerializer.SerializeToUtf8Bytes(value));

    public void SaveBytes(string name, byte[] json)
    {
        lock (_gate)
        {
            try
            {
                var path = Path.Combine(Root, name);
                File.WriteAllBytes(path + ".tmp", json);
                File.Move(path + ".tmp", path, true);
            }
            catch (Exception e) { Log("save " + name, e); }
        }
    }

    public void Delete(string name)
    {
        try { File.Delete(Path.Combine(Root, name)); } catch (Exception e) { Log("delete " + name, e); }
    }

    public bool IsDone(string id) { lock (_gate) return _done.Contains(id); }

    public void MarkDone(string id)
    {
        lock (_gate)
        {
            if (_done.Contains(id)) return;
            _done.Add(id);
            if (_done.Count > DoneKept) _done.RemoveRange(0, _done.Count - DoneKept);
            Save("done.json", _done);
        }
    }

    // Exception messages can hold file names, so only the type and code are written.
    public void Log(string what, Exception? e = null)
    {
        lock (_gate)
        {
            try
            {
                var path = Path.Combine(Root, "trey.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1 << 20) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.UtcNow:O} {what}{(e is null ? "" : $" {e.GetType().Name} {e.HResult:X8}")}\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Clean(IEnumerable<string> keep)
    {
        var kept = keep.ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.EnumerateFiles(Temp, "*", SearchOption.AllDirectories))
                if (!kept.Contains(file)) TryDelete(file);

            long total = 0;
            var old = DateTime.UtcNow.AddDays(-7);
            foreach (var file in new DirectoryInfo(Cache).GetFiles("*", SearchOption.AllDirectories).OrderByDescending(f => f.CreationTimeUtc))
                if (file.CreationTimeUtc < old || (total += file.Length) > 2L << 30) TryDelete(file.FullName);
        }
        catch (Exception e) { Log("clean", e); }
    }

    public void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) { Log("delete", e); }
    }
}
