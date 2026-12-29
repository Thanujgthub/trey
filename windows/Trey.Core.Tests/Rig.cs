using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Trey.Core.Tests;

/// <summary>One engine and one test phone in their own folders beside the tests.</summary>
internal sealed class Rig : IAsyncDisposable
{
    public readonly string Root = Path.Combine(AppContext.BaseDirectory, "t", Guid.NewGuid().ToString("N")[..12]);
    public readonly TestPhone Phone;
    public TreyEngine Engine = null!;
    public readonly List<string> Clipboard = [], Removed = [];
    public readonly List<BarItem> Changes = [];
    public readonly List<PhonePicture> Pictures = [];
    public readonly List<PhoneCode> Codes = [];

    public string Data => Path.Combine(Root, "data");
    public string Received => Path.Combine(Root, "received");
    public TreyOptions Options { get; private set; }

    public Rig(bool paired = true, Func<TreyOptions, TestPhone, TreyOptions>? tune = null)
    {
        Directory.CreateDirectory(Data);
        Phone = new TestPhone(Path.Combine(Root, "phone"));
        var options = new TreyOptions(Data, "TEST-LAPTOP", "1.0.0", Received)
        {
            OnlyEndpoints = [Phone.EndPoint],
            RoundGap = TimeSpan.FromMilliseconds(200),
            SlowGap = TimeSpan.FromMilliseconds(200),
            FindEvery = TimeSpan.FromMilliseconds(200),
        };
        Options = tune?.Invoke(options, Phone) ?? options;
        if (paired) Pair();
    }

    public void Pair()
    {
        using var mine = Identity.LoadOrCreate(Data);
        Phone.PairedPin = mine.Pin;
        File.WriteAllText(Path.Combine(Data, "peer.json"), JsonSerializer.Serialize(new Peer { Pin = Phone.Identity.Pin, Name = "Test phone", Port = Phone.EndPoint.Port }));
    }

    public TreyEngine Start()
    {
        Engine = new TreyEngine(Options);
        Engine.ClipboardArrived += (t, secret) => { lock (Clipboard) Clipboard.Add(secret ? "secret " + t : t); };
        Engine.ItemChanged += i => { lock (Changes) Changes.Add(i); };
        Engine.ItemRemoved += i => { lock (Removed) Removed.Add(i); };
        Engine.PictureArrived += p => { lock (Pictures) Pictures.Add(p); };
        Engine.CodeArrived += c => { lock (Codes) Codes.Add(c); };
        // xunit's own context posts in any order; without one the engine keeps events in order.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        Engine.Start();
        SynchronizationContext.SetSynchronizationContext(context);
        return Engine;
    }

    public async Task<TreyEngine> Connected()
    {
        Start();
        await Until(() => Engine.Phone.State == LinkState.Connected && Phone.Linked);
        return Engine;
    }

    public static async Task Until(Func<bool> done, int seconds = 15)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) throw new TimeoutException("condition not reached");
            await Task.Delay(10);
        }
    }

    public string Make(string name, byte[] data)
    {
        var path = Path.Combine(Root, "out", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    public static byte[] Bytes(int count) => RandomNumberGenerator.GetBytes(count);
    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    public async ValueTask DisposeAsync()
    {
        if (Engine is not null) await Engine.DisposeAsync();
        Phone.Dispose();
        Identity.Delete(Data);
        for (var i = 0; i < 5; i++)
        {
            try { Directory.Delete(Root, true); return; }
            catch (IOException) { await Task.Delay(100); }
            catch (UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }
}
