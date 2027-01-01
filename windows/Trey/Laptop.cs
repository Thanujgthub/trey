using System.Windows.Threading;
using Trey.Shell;

namespace Trey;

/// <summary>What this laptop does for the phone: tells it the battery and whether something plays, is quiet during its calls, and does what it asks for.</summary>
sealed class Laptop : IDisposable
{
    // After a pause it still counts as playing for this long, so the phone can go on with it.
    const int Remembered = 10 * 60_000;
    readonly ITrey trey;
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(5) };
    long played = long.MinValue / 2;
    string? currentId;
    bool inCall, paused;
    Task fading = Task.CompletedTask;

    public Laptop(ITrey trey)
    {
        this.trey = trey;
        currentId = (trey as TreyHub)?.ActiveDeviceId;
        poll.Tick += (_, _) => Report();
        trey.PhoneChanged += Phone;
        if (trey is TreyHub hub) hub.CallStateChanged += Phone;
        trey.PhoneCommandArrived += Do;
        Phone();
    }

    void Phone()
    {
        var phone = trey.Phone;
        var nextId = (trey as TreyHub)?.ActiveDeviceId;
        bool switched = nextId != currentId;
        currentId = nextId;
        bool wanted = phone.State == LinkState.Connected && phone.Supports("media-lock");
        if (wanted != poll.IsEnabled || (wanted && switched))
        {
            poll.IsEnabled = wanted;
            if (wanted) Report();
        }
        bool active = trey is TreyHub hub ? hub.AnyCallActive : phone.InCall || phone.Call is not null;
        if (inCall == active) return;
        inCall = active;
        if (inCall) Pause(); else Resume();
    }

    async void Report()
    {
        try
        {
            var ((battery, charging), playing, muted) = await Task.Run(() => (MediaControl.Power(), MediaControl.Peak() > MediaControl.Silence, MediaControl.IsMuted()));
            if (playing) played = Environment.TickCount64;
            if (poll.IsEnabled) trey.ReportLaptopState(battery, charging, Environment.TickCount64 - played < Remembered, playing, null, muted);
        }
        catch (Exception e) { App.Log(e); }
    }

    async void Pause()
    {
        if (!trey.Settings.PauseOnCalls || paused || !await Task.Run(MediaControl.IsPlaying) || !inCall || paused) return;
        MediaControl.PlayPause();
        paused = true;
        // Players fade out.
        var wait = Task.Delay(900);
        fading = wait;
        await wait;
        if (!paused || !inCall || !await Task.Run(MediaControl.IsPlaying) || !paused || !inCall) return;
        // The key is one for both: what makes the sound did not listen to it, and something else may have begun to play.
        paused = false;
        MediaControl.PlayPause();
    }

    async void Resume()
    {
        if (!paused) return;
        // Wait for any fade-out or dialer ringing->ongoing notification swap before sampling.
        await Task.WhenAll(fading, Task.Delay(400));
        if (inCall || !paused) return;
        paused = false;
        // Started again by the owner: the key would stop it.
        if (!await Task.Run(MediaControl.IsPlaying)) MediaControl.PlayPause();
    }

    async void Do(string command)
    {
        if (!trey.Settings.AllowPhoneControl) return;
        // The owner decides from here on.
        if (command == "play-pause") paused = false;
        Action? act = command switch
        {
            "play-pause" => MediaControl.PlayPause,
            "next" => MediaControl.Next,
            "mute" => MediaControl.ToggleMute,
            "lock" => MediaControl.Lock,
            "sleep" => MediaControl.Sleep,
            _ => null,
        };
        if (act is null) return;
        try
        {
            await Task.Run(act);
            await Task.Delay(500);
            Report();
        }
        catch (Exception e) { App.Log(e); }
    }

    public void Dispose()
    {
        poll.Stop();
        trey.PhoneChanged -= Phone;
        if (trey is TreyHub hub) hub.CallStateChanged -= Phone;
        trey.PhoneCommandArrived -= Do;
    }
}
