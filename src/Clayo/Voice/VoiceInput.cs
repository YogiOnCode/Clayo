using System.Diagnostics;

namespace CcxShell.Core;

/// <summary>
/// Dictation as the app uses it: does what VoiceFlow decides with the microphone and the model.
/// Made and called on the UI thread, and its events are raised there (post is how:
/// Dispatcher.BeginInvoke). The window types the text; the mic button and the island show the state.
/// </summary>
public sealed class VoiceInput : IDisposable
{
    private readonly VoiceFlow _flow = new();
    private readonly VoiceRecorder _recorder = new();
    private readonly VoiceTranscriber _transcriber;
    private readonly Action<Action> _post;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Timer _limit;

    // The words while you speak: what has been said since the last pause is transcribed again
    // and again, and typed once you pause after it. So a long take costs no more per round
    // than a short one, and when you stop only the last phrase is left to do.
    // No more of a phrase that is still going than the lines showing it have room for, and a
    // rest after each round as long as the round took: on a slow PC the words come later, and
    // the processor is never busy with this more than half the time.
    private static readonly TimeSpan FollowEvery = TimeSpan.FromMilliseconds(400);
    private const int FollowSeconds = 6;
    private int _take;
    // Where the phrase being spoken starts in the take, and whether an earlier one was typed.
    private int _from;
    private bool _typed;

    public VoiceInput(VoiceChoice model, Action<Action> post)
    {
        _post = post;
        _transcriber = new VoiceTranscriber(model);
        _limit = new Timer(_ => _post(() => Act(_flow.Tick(_clock.ElapsedMilliseconds))));
    }

    public VoiceState State => _flow.State;

    /// <summary>The session being dictated to (the pane), while not idle.</summary>
    public object? Target => _flow.Target;

    /// <summary>
    /// A phrase of the take that is still being spoken, for this target: you paused after it,
    /// so it will not change. To be typed like Heard's text, which then holds only the rest.
    /// </summary>
    public event Action<object, string>? Phrase;

    /// <summary>
    /// What has been heard of the phrase being spoken: not final, as the words can still
    /// change while more is heard. Empty until its first words, and again when idle.
    /// </summary>
    public string Partial { get; private set; } = "";

    /// <summary>Partial has new words.</summary>
    public event Action? PartialChanged;

    /// <summary>Listening started or ended, or the text is being made.</summary>
    public event Action? Changed;

    /// <summary>A take became text, for this target: what Phrase has not already given. Never empty.</summary>
    public event Action<object, string>? Heard;

    /// <summary>Something to tell the user in a few words: no microphone, silence, a model that won't load.</summary>
    public event Action<string>? Problem;

    /// <summary>The mic button or the hotkey: start listening for this target, or stop and transcribe.</summary>
    public void Toggle(object target) => Act(_flow.Toggle(target, _clock.ElapsedMilliseconds));

    /// <summary>Esc: stop listening and type nothing.</summary>
    public void Cancel() => Act(_flow.Cancel());

    /// <summary>What the microphone hears right now, per band (0..1, lowest tone first). Nothing unless listening.</summary>
    public void Spectrum(Span<float> bands)
    {
        if (_flow.State != VoiceState.Listening)
        {
            bands.Clear();
            return;
        }
        Span<float> recent = stackalloc float[VoiceSpectrum.Window];
        _recorder.Latest(recent);
        VoiceSpectrum.Bands(recent, bands);
    }

    /// <summary>Lets the model out of memory: its files are about to be removed.</summary>
    public void Unload() => _transcriber.Unload();

    /// <summary>Another model or language was picked. A take being spoken is dropped.</summary>
    public void Use(VoiceChoice model)
    {
        if (model == _transcriber.Model) return;
        Cancel();
        _transcriber.Use(model);
    }

    private void Act(VoiceStep step)
    {
        switch (step)
        {
            case VoiceStep.Start:
                try { _recorder.Start(); }
                catch (Exception)
                {
                    _flow.Done();
                    Changed?.Invoke();
                    Problem?.Invoke(VoiceRecorder.HasMicrophone ? "Couldn't open the microphone" : "No microphone found");
                    return;
                }
                // Loaded while you speak, so the first take waits no longer than the others.
                _transcriber.Warm();
                _limit.Change(1000, 1000);
                Partial = "";
                _from = 0;
                _typed = false;
                _ = Follow(++_take, _flow.Target!);
                Changed?.Invoke();
                break;

            case VoiceStep.Stop:
                _limit.Change(Timeout.Infinite, Timeout.Infinite);
                var target = _flow.Target!;
                var (samples, _) = _recorder.Stop();
                _take++;
                Changed?.Invoke();
                _ = Transcribe(target, samples[Math.Min(_from, samples.Length)..]);
                break;

            case VoiceStep.Drop:
                _limit.Change(Timeout.Infinite, Timeout.Infinite);
                _recorder.Stop();
                _take++;
                Partial = "";
                Changed?.Invoke();
                break;
        }
    }

    /// <summary>
    /// While this take is listened to: transcribes what has been said since the last pause
    /// whenever there is more to hear. Still being spoken, it is shown (Partial); paused after,
    /// it is typed (Phrase). Called on the UI thread, where each await comes back.
    /// </summary>
    private async Task Follow(int take, object target)
    {
        int heard = 0;
        var rest = FollowEvery;
        while (true)
        {
            await Task.Delay(rest);
            if (take != _take) return;
            rest = FollowEvery;

            int count = _recorder.Count;
            if (count - heard < VoiceRecorder.Rate / 4) continue;
            heard = count;

            var (part, whole) = _recorder.Phrase(_from, FollowSeconds * VoiceRecorder.Rate);
            // Silence is not sent to the model: it has nothing to say and may make something up.
            if (Peak(part) < VoiceFlow.SilentPeak) continue;

            string text;
            long began = _clock.ElapsedMilliseconds;
            try { text = VoiceFlow.Clean(await _transcriber.Transcribe(part)); }
            catch (Exception) { return; }   // the take itself reports what is wrong, when it ends
            long took = _clock.ElapsedMilliseconds - began;
            if (took > FollowEvery.TotalMilliseconds) rest = TimeSpan.FromMilliseconds(took);
            // Stopped meanwhile: _from has not moved, so the end of the take covers this part.
            if (take != _take) return;

            if (whole)
            {
                _from += part.Length;
                Partial = "";
                if (text.Length > 0)
                {
                    _typed = true;
                    Phrase?.Invoke(target, text);
                }
                PartialChanged?.Invoke();
            }
            else if (text.Length > 0 && text != Partial)
            {
                Partial = text;
                PartialChanged?.Invoke();
            }
        }
    }

    private static float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0;
        foreach (float s in samples) peak = Math.Max(peak, Math.Abs(s));
        return peak;
    }

    /// <summary>The end of a take: what was said after the last phrase typed, or all of it.</summary>
    private async Task Transcribe(object target, float[] rest)
    {
        string text = "";
        string? problem = null;
        if (Peak(rest) < VoiceFlow.SilentPeak)
        {
            // Nothing after the last phrase is no fault when there was one.
            if (!_typed) problem = "Heard nothing: is the microphone on?";
        }
        else
        {
            try
            {
                text = VoiceFlow.Clean(await _transcriber.Transcribe(rest));
                if (text.Length == 0 && !_typed) problem = "Didn't catch that";
            }
            catch (Exception e)
            {
                problem = $"Voice couldn't start: {e.Message}";
            }
        }

        // Back on the UI thread: the await above resumes there, as this was called from it.
        // What it led to before Changed, so the island can show it where the listening pill was.
        _flow.Done();
        Partial = "";
        if (problem is not null) Problem?.Invoke(problem);
        else if (text.Length > 0) Heard?.Invoke(target, text);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _limit.Dispose();
        _recorder.Dispose();
        _transcriber.Dispose();
    }
}
