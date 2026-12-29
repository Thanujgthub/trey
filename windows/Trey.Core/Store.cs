using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace Trey.Core;

internal sealed class Peer
{
    public string Pin { get; set; } = "";
    public string Name { get; set; } = "";
    public int Port { get; set; } = Net.FirstPort;

    /// <summary>"ip:port", newest first.</summary>
    public List<string> Addresses { get; set; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public System.Net.IPEndPoint[] LiveAddresses { get; set; } = [];
}

/// <summary>Files under the data folder: atomic json, done ids, the log.</summary>
internal sealed class Store
{
    /// <summary>A scanner or a backup may hold a file for a moment: that long, 100 ms apart.</summary>
    public const int ReadTries = 20;
    const int DoneKept = 500;
    readonly Lock _gate = new();
    readonly List<string> _done;
    Task _settings = Task.CompletedTask;

    // Enqueued under the engine lock, always written in order.
    public void SaveSettings(TreySettings settings) =>
        _settings = _settings.ContinueWith(_ => Save("settings.json", settings), TaskScheduler.Default);

    public void FlushSettings() => _settings.GetAwaiter().GetResult();

    public void ClearDone()
    {
        lock (_gate)
        {
            _done.Clear();
            Delete("done.json");
        }
    }

    public Store(string root)
    {
        Root = Path.GetFullPath(root);
        foreach (var folder in (string[])[Root, Thumbs, Cache, Temp]) Directory.CreateDirectory(folder);
        OnlyOwner();
        _done = Load<List<string>>("done.json") ?? [];
    }

    /// <summary>Pictures from the phone lie here, and outside the user's profile a folder is open to every account of the laptop.</summary>
    void OnlyOwner()
    {
        try
        {
            var folder = new DirectoryInfo(Root);
            if (folder.GetAccessControl().AreAccessRulesProtected) return;
            using var me = WindowsIdentity.GetCurrent();
            var rights = new DirectorySecurity();
            rights.SetAccessRuleProtection(true, false);
            foreach (var who in (SecurityIdentifier[])[me.User!, new(WellKnownSidType.LocalSystemSid, null), new(WellKnownSidType.BuiltinAdministratorsSid, null)])
                rights.AddAccessRule(new(who, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            folder.SetAccessControl(rights);
        }
        // A stick or a share knows no such rights.
        catch (Exception e) { Log("rights", e); }
    }

    public string Root { get; }
    public string Thumbs => Path.Combine(Root, "thumbs");
    public string Cache => Path.Combine(Root, "cache");
    public string Temp => Path.Combine(Root, "temp");

    public T? Load<T>(string name) where T : class
    {
        var path = Path.Combine(Root, name);
        for (var tries = 1; ; tries++)
        {
            try
            {
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < ReadTries) { Thread.Sleep(100); }
            catch (Exception e)
            {
                Log("broken " + name, e);
                try { File.Move(path, path + ".bad", true); } catch (Exception x) { Log("set aside", x); }
                return null;
            }
        }
    }

    /// <param name="flush">On the disk before it takes the old one's place, so a power cut costs nothing.</param>
    public void Save<T>(string name, T value, bool flush = true)
    {
        lock (_gate)
        {
            try
            {
                var path = Path.Combine(Root, name);
                using (var file = File.Create(path + ".tmp"))
                {
                    JsonSerializer.Serialize(file, value);
                    file.Flush(flush);
                }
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

    public void MarkDone(params IEnumerable<string> ids)
    {
        lock (_gate)
        {
            var fresh = ids.Except(_done).ToArray();
            if (fresh.Length == 0) return;
            _done.AddRange(fresh);
            if (_done.Count > DoneKept) _done.RemoveRange(0, _done.Count - DoneKept);
            // Once for each file that arrives: a flush would slow down a batch of small ones.
            Save("done.json", _done, flush: false);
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

    /// <summary>What was dropped a moment ago may not be on the list yet, so new files stay.</summary>
    /// <param name="partials">Folder of unfinished downloads, each named after its id.</param>
    public void Clean(IEnumerable<string> keep, string partials, Func<string, bool> unfinished)
    {
        var kept = keep.ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            var settled = DateTime.UtcNow.AddHours(-1);
            var parts = new DirectoryInfo(partials);
            if (parts.Name == ".trey-partial" && parts.Exists && !parts.Attributes.HasFlag(FileAttributes.ReparsePoint))
                foreach (var file in parts.GetFiles("*.part"))
                {
                    var id = Path.GetFileNameWithoutExtension(file.Name);
                    if (file.Extension == ".part" && Wire.IsId(id) && file.LastWriteTimeUtc < settled && !unfinished(id))
                        TryDelete(file.FullName);
                }

            foreach (var file in new DirectoryInfo(Temp).GetFiles("*", SearchOption.AllDirectories))
                if (file.CreationTimeUtc < settled && !kept.Contains(file.FullName)) TryDelete(file.FullName);

            long total = 0;
            var old = DateTime.UtcNow.AddDays(-7);
            foreach (var file in new DirectoryInfo(Cache).GetFiles("*", SearchOption.AllDirectories).OrderByDescending(f => f.CreationTimeUtc))
            {
                if (kept.Contains(file.FullName)) continue;
                total += file.Length;
                // Never within the first hour: it may be on the clipboard right now.
                if (file.CreationTimeUtc < old || total > 2L << 30 && file.CreationTimeUtc < settled) TryDelete(file.FullName);
            }
        }
        catch (Exception e) { Log("clean", e); }
    }

    /// <summary>The phone is no longer this laptop's: nothing of it stays but what was received.</summary>
    public void Empty()
    {
        try
        {
            foreach (var file in new DirectoryInfo(Cache).GetFiles("*", SearchOption.AllDirectories)) TryDelete(file.FullName);
        }
        catch (Exception e) { Log("empty", e); }
    }

    public void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception e) { Log("delete", e); }
    }
}
